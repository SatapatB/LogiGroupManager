using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Resources;
using System.Windows.Threading;
using LogiGroupManager.Interop;
using LogiGroupManager.Services;

namespace LogiGroupManager;

public partial class MainWindow : Window
{
    private const int WM_SETICON = 0x0080;
    private static readonly IntPtr ICON_SMALL = new(0);
    private static readonly IntPtr ICON_BIG = new(1);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private readonly DirectShowCameraController _camera = new();
    private readonly CoreAudioController _audio = new();
    private readonly DispatcherTimer _audioTimer;
    private readonly DispatcherTimer _zoomHoldTimer;

    private IntPtr _hIconBig = IntPtr.Zero;
    private IntPtr _hIconSmall = IntPtr.Zero;

    private AppConfigData _config;
    private bool _suppressEvents;
    private int _selectedPresetSlot = 1;
    private int _frameBusy;
    private WriteableBitmap? _previewBitmap;

    // PTZ Motor State (Supports both Absolute Coordinates & Logitech Relative Motor Drive)
    private bool _hasRelativePan;
    private bool _hasRelativeTilt;
    private int _stepPulseMs = 190;
    private int _activePanDir;
    private int _activeTiltDir;
    private int _activeZoomDir;
    private readonly Stopwatch _panHoldSw = new();
    private readonly Stopwatch _tiltHoldSw = new();
    private CancellationTokenSource? _panPulseCts;
    private CancellationTokenSource? _tiltPulseCts;
    private CancellationTokenSource? _presetMoveCts;
    private int _estPanMs;
    private int _estTiltMs;

    private CameraPropertyRange _panRange = new();
    private CameraPropertyRange _tiltRange = new();
    private CameraPropertyRange _zoomRange = new();
    private CameraPropertyRange _focusRange = new();
    private CameraPropertyRange _exposureRange = new();
    private CameraPropertyRange _brightnessRange = new();
    private CameraPropertyRange _contrastRange = new();
    private CameraPropertyRange _wbRange = new();
    private CameraPropertyRange _gainRange = new();
    private CameraPropertyRange _saturationRange = new();
    private CameraPropertyRange _sharpnessRange = new();
    private CameraPropertyRange _backlightRange = new();

    public MainWindow()
    {
        InitializeComponent();

        _config = PresetStore.Load();
        _camera.FrameArrived += OnCameraFrameArrived;

        _audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _audioTimer.Tick += AudioTimer_Tick;

        _zoomHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _zoomHoldTimer.Tick += ZoomHoldTimer_Tick;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        ApplyNativeTaskbarIcons();
    }

    private void ApplyNativeTaskbarIcons()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            StreamResourceInfo? sri = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app_icon.png"));
            if (sri?.Stream == null) return;

            using var srcBmp = new System.Drawing.Bitmap(sri.Stream);
            using var bigBmp = new System.Drawing.Bitmap(srcBmp, new System.Drawing.Size(256, 256));
            using var smallBmp = new System.Drawing.Bitmap(srcBmp, new System.Drawing.Size(32, 32));

            _hIconBig = bigBmp.GetHicon();
            _hIconSmall = smallBmp.GetHicon();

            SendMessage(hwnd, WM_SETICON, ICON_BIG, _hIconBig);
            SendMessage(hwnd, WM_SETICON, ICON_SMALL, _hIconSmall);

            // Refresh Explorer icon cache once so overwritten EXE paths update immediately
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x0000, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Ignore GDI+ handle issues on headless servers
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _suppressEvents = true;
        StartupAutoCheck.IsChecked = PresetStore.IsAutoApplyStartupEnabled();
        _suppressEvents = false;

        RefreshPresetButtonsUi();
        SelectPresetSlotForEdit(1);
        ScanAndConnectDevices();
        _audioTimer.Start();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        StopAllPtzMotion();
        _audioTimer.Stop();
        _zoomHoldTimer.Stop();
        _camera.Dispose();
        _audio.Dispose();

        if (_hIconBig != IntPtr.Zero) { DestroyIcon(_hIconBig); _hIconBig = IntPtr.Zero; }
        if (_hIconSmall != IntPtr.Zero) { DestroyIcon(_hIconSmall); _hIconSmall = IntPtr.Zero; }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        StopAllPtzMotion();
    }

    #region Device Discovery & Connection

    private void ScanAndConnectDevices()
    {
        StopAllPtzMotion();
        _suppressEvents = true;
        try
        {
            List<CameraDeviceInfo> cameras = DirectShowCameraController.EnumerateCameras();
            CameraCombo.ItemsSource = cameras;

            if (cameras.Count > 0)
            {
                CameraDeviceInfo chosen = cameras.FirstOrDefault(c => c.IsLogitechGroup)
                    ?? cameras.FirstOrDefault(c => !string.IsNullOrEmpty(_config.LastCameraPath) &&
                                                   string.Equals(c.DevicePath, _config.LastCameraPath, StringComparison.OrdinalIgnoreCase))
                    ?? cameras[0];

                CameraCombo.SelectedItem = chosen;
                ConnectToSelectedCamera(chosen);
            }
            else
            {
                SetFrequencyState("ไม่พบอุปกรณ์กล้อง USB", isActiveLock: false);
                SetStatus("ไม่พบกล้องวิดีโอในระบบ กรุณาเสียบสาย USB ของชุด Logi GROUP แล้วกด 'รีเฟรช'", isAttention: true);
                DisableAllCameraControls();
            }

            List<AudioEndpointInfo> mics = CoreAudioController.EnumerateEndpoints(AudioFlow.Capture);
            MicCombo.ItemsSource = mics;
            if (mics.Count > 0)
            {
                AudioEndpointInfo chosenMic = mics.FirstOrDefault(m => m.IsLogitechGroup)
                    ?? mics.FirstOrDefault(m => m.Id == _config.LastMicId)
                    ?? mics.FirstOrDefault(m => m.IsDefault)
                    ?? mics[0];
                MicCombo.SelectedItem = chosenMic;
                AttachSelectedMic(chosenMic);
            }

            List<AudioEndpointInfo> speakers = CoreAudioController.EnumerateEndpoints(AudioFlow.Render);
            SpeakerCombo.ItemsSource = speakers;
            if (speakers.Count > 0)
            {
                AudioEndpointInfo chosenSpk = speakers.FirstOrDefault(s => s.IsLogitechGroup)
                    ?? speakers.FirstOrDefault(s => s.Id == _config.LastSpeakerId)
                    ?? speakers.FirstOrDefault(s => s.IsDefault)
                    ?? speakers[0];
                SpeakerCombo.SelectedItem = chosenSpk;
                AttachSelectedSpeaker(chosenSpk);
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ConnectToSelectedCamera(CameraDeviceInfo dev)
    {
        StopAllPtzMotion();
        bool wasPreviewing = _camera.IsPreviewRunning;
        if (!_camera.Connect(dev))
        {
            SetFrequencyState("เชื่อมต่อกล้องไม่สำเร็จ", isActiveLock: false);
            SetStatus($"ไม่สามารถเชื่อมต่อกับกล้อง '{dev.Name}' ได้", isAttention: true);
            DisableAllCameraControls();
            return;
        }

        _config.LastCameraPath = dev.DevicePath;
        _config.LastCameraName = dev.Name;
        PresetStore.Save(_config);

        IdleCameraTitle.Text = $"{dev.Name.ToUpperInvariant()} · DIRECT UVC READY";
        LoadAllCameraCapabilities();

        if (wasPreviewing)
            StartLivePreview();
        else
            UpdatePreviewUiState(running: false);
    }

    private void LoadAllCameraCapabilities()
    {
        _suppressEvents = true;
        try
        {
            if (_camera.TryGetPowerLineFrequency(out PowerLineFreqValue freq, out string method))
            {
                Freq50Btn.IsEnabled = Freq60Btn.IsEnabled = FreqAutoBtn.IsEnabled = FreqOffBtn.IsEnabled = true;
                Freq50Btn.IsChecked = freq == PowerLineFreqValue.Hz50;
                Freq60Btn.IsChecked = freq == PowerLineFreqValue.Hz60;
                FreqAutoBtn.IsChecked = freq == PowerLineFreqValue.Auto;
                FreqOffBtn.IsChecked = freq == PowerLineFreqValue.Disabled;

                string label = freq switch
                {
                    PowerLineFreqValue.Hz50 => "ล็อกความถี่ 50 Hz แล้ว (ป้องกันภาพลายสำหรับระบบไฟประเทศไทย)",
                    PowerLineFreqValue.Hz60 => "ตั้งไว้ที่ 60 Hz — แนะนำให้สลับเป็น 50 Hz หากภาพเกิดเส้นลาย",
                    PowerLineFreqValue.Auto => "โหมดคำนวณความถี่ไฟอัตโนมัติ (Auto)",
                    _ => "ปิดระบบชดเชยความถี่ไฟ (Off)"
                };
                SetFrequencyState(label, isActiveLock: freq == PowerLineFreqValue.Hz50 || freq == PowerLineFreqValue.Auto);
                SetStatus($"เชื่อมต่อ '{_camera.CurrentDevice?.Name}' สำเร็จ ({method})", isAttention: false);
            }
            else
            {
                Freq50Btn.IsEnabled = Freq60Btn.IsEnabled = FreqAutoBtn.IsEnabled = FreqOffBtn.IsEnabled = true;
                Freq50Btn.IsChecked = Freq60Btn.IsChecked = FreqAutoBtn.IsChecked = FreqOffBtn.IsChecked = false;

                SetFrequencyState("พร้อมส่งคำสั่ง — กดปุ่ม 50 Hz · ไทย เพื่อตั้งค่ากันภาพลายเมื่อต่อกล้องจริง", isActiveLock: false);
                SetStatus($"เชื่อมต่อ '{_camera.CurrentDevice?.Name}' แล้ว", isAttention: false);
            }

            // Detect both Absolute PTZ and Logitech UVC Relative PTZ Motors
            _panRange = _camera.GetCameraControlRange(CameraControlProperty.Pan);
            _tiltRange = _camera.GetCameraControlRange(CameraControlProperty.Tilt);
            _hasRelativePan = _camera.SupportsRelativePan();
            _hasRelativeTilt = _camera.SupportsRelativeTilt();

            _zoomRange = _camera.GetCameraControlRange(CameraControlProperty.Zoom);
            _focusRange = _camera.GetCameraControlRange(CameraControlProperty.Focus);
            _exposureRange = _camera.GetCameraControlRange(CameraControlProperty.Exposure);

            BindZoomSlider();
            BindAutoSlider(FocusSlider, FocusValText, FocusAutoCheck, _focusRange);
            BindAutoSlider(ExposureSlider, ExposureValText, ExposureAutoCheck, _exposureRange);

            bool useRelativePanel = (_hasRelativePan || _hasRelativeTilt) && !_panRange.Supported && !_tiltRange.Supported;
            RelativePtzPanel.Visibility = useRelativePanel ? Visibility.Visible : Visibility.Collapsed;
            AbsolutePtzPanel.Visibility = useRelativePanel ? Visibility.Collapsed : Visibility.Visible;

            if (!useRelativePanel)
            {
                BindSlider(PanSlider, PanValText, _panRange, "°");
                BindSlider(TiltSlider, TiltValText, _tiltRange, "°");
            }

            bool canPan = _panRange.Supported || _hasRelativePan;
            bool canTilt = _tiltRange.Supported || _hasRelativeTilt;

            PanLeftBtn.IsEnabled = PanRightBtn.IsEnabled = canPan;
            TiltUpBtn.IsEnabled = TiltDownBtn.IsEnabled = canTilt;
            PtzHomeBtn.IsEnabled = canPan || canTilt || _zoomRange.Supported;
            ZoomInBtn.IsEnabled = ZoomOutBtn.IsEnabled = _zoomRange.Supported;

            _brightnessRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.Brightness);
            _contrastRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.Contrast);
            _wbRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.WhiteBalance);
            _gainRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.Gain);
            _saturationRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.Saturation);
            _sharpnessRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.Sharpness);
            _backlightRange = _camera.GetVideoProcAmpRange(VideoProcAmpProperty.BacklightCompensation);

            BindSlider(BrightnessSlider, BrightnessValText, _brightnessRange, "");
            BindSlider(ContrastSlider, ContrastValText, _contrastRange, "");
            BindAutoSlider(WbSlider, WbValText, WbAutoCheck, _wbRange, "K");
            BindSlider(GainSlider, GainValText, _gainRange, "");
            BindSlider(SaturationSlider, SaturationValText, _saturationRange, "");
            BindSlider(SharpnessSlider, SharpnessValText, _sharpnessRange, "");
            BindSlider(BacklightSlider, BacklightValText, _backlightRange, "");
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void BindZoomSlider()
    {
        if (!_zoomRange.Supported || _zoomRange.Max <= _zoomRange.Min)
        {
            ZoomSlider.IsEnabled = false;
            ZoomSlider.Minimum = 100;
            ZoomSlider.Maximum = 1000;
            ZoomSlider.Value = 100;
            ZoomValText.Text = "—";
            return;
        }

        ZoomSlider.IsEnabled = true;
        ZoomSlider.Minimum = _zoomRange.Min;
        ZoomSlider.Maximum = _zoomRange.Max;
        ZoomSlider.SmallChange = _zoomRange.Step;
        ZoomSlider.LargeChange = Math.Max(_zoomRange.Step, (_zoomRange.Max - _zoomRange.Min) / 10.0);
        ZoomSlider.Value = Math.Max(_zoomRange.Min, Math.Min(_zoomRange.Max, _zoomRange.CurrentValue));
        ZoomValText.Text = FormatZoomReadout(_zoomRange.CurrentValue);
    }

    private string FormatZoomReadout(int raw)
    {
        if (_zoomRange.Min == 100 && _zoomRange.Max >= 400)
            return $"{raw / 100.0:0.0}×";
        return raw.ToString();
    }

    private void DisableAllCameraControls()
    {
        Freq50Btn.IsEnabled = Freq60Btn.IsEnabled = FreqAutoBtn.IsEnabled = FreqOffBtn.IsEnabled = false;
        PanLeftBtn.IsEnabled = PanRightBtn.IsEnabled = TiltUpBtn.IsEnabled = TiltDownBtn.IsEnabled = PtzHomeBtn.IsEnabled = false;
        ZoomInBtn.IsEnabled = ZoomOutBtn.IsEnabled = false;
        PanSlider.IsEnabled = TiltSlider.IsEnabled = ZoomSlider.IsEnabled = FocusSlider.IsEnabled = FocusAutoCheck.IsEnabled = false;
        ExposureSlider.IsEnabled = ExposureAutoCheck.IsEnabled = BrightnessSlider.IsEnabled = ContrastSlider.IsEnabled = false;
        WbSlider.IsEnabled = WbAutoCheck.IsEnabled = GainSlider.IsEnabled = SaturationSlider.IsEnabled = SharpnessSlider.IsEnabled = BacklightSlider.IsEnabled = false;
    }

    private static void BindSlider(Slider slider, TextBlock label, CameraPropertyRange range, string unit)
    {
        if (!range.Supported || range.Max <= range.Min)
        {
            slider.IsEnabled = false;
            slider.Minimum = 0;
            slider.Maximum = 100;
            slider.Value = 0;
            label.Text = "—";
            return;
        }

        slider.IsEnabled = true;
        slider.Minimum = range.Min;
        slider.Maximum = range.Max;
        slider.SmallChange = range.Step;
        slider.LargeChange = Math.Max(range.Step, (range.Max - range.Min) / 10.0);
        slider.TickFrequency = range.Step;
        slider.IsSnapToTickEnabled = range.Step > 1;
        slider.Value = Math.Max(range.Min, Math.Min(range.Max, range.CurrentValue));
        label.Text = $"{range.CurrentValue}{unit}";
    }

    private static void BindAutoSlider(Slider slider, TextBlock label, CheckBox autoBox, CameraPropertyRange range, string unit = "")
    {
        if (!range.Supported)
        {
            slider.IsEnabled = false;
            autoBox.IsEnabled = false;
            autoBox.IsChecked = false;
            label.Text = "—";
            return;
        }

        autoBox.IsEnabled = range.SupportsAuto;
        autoBox.IsChecked = range.IsAuto;

        slider.Minimum = range.Min;
        slider.Maximum = Math.Max(range.Min + 1, range.Max);
        slider.SmallChange = range.Step;
        slider.TickFrequency = range.Step;
        slider.IsSnapToTickEnabled = range.Step > 1;
        slider.Value = Math.Max(range.Min, Math.Min(slider.Maximum, range.CurrentValue));
        slider.IsEnabled = !range.IsAuto;
        label.Text = range.IsAuto ? string.Empty : $"{range.CurrentValue}{unit}";
    }

    #endregion

    #region 50Hz / 60Hz Anti-Flicker Actions

    private void ApplyPowerLineFrequency(PowerLineFreqValue freq)
    {
        if (_suppressEvents) return;

        bool ok = _camera.TrySetPowerLineFrequency(freq, out string msg);
        if (ok)
        {
            _config.PreferredPowerLineHz = (int)freq;
            PresetStore.Save(_config);

            string stateText = freq switch
            {
                PowerLineFreqValue.Hz50 => "ล็อกความถี่ 50 Hz สำเร็จ (ไฟประเทศไทย)",
                PowerLineFreqValue.Hz60 => "ตั้งความถี่ 60 Hz แล้ว",
                PowerLineFreqValue.Auto => "ตั้งความถี่ Auto แล้ว",
                _ => "ปิด Anti-Flicker แล้ว"
            };
            SetFrequencyState(stateText, isActiveLock: freq == PowerLineFreqValue.Hz50 || freq == PowerLineFreqValue.Auto);
            SetStatus(msg, isAttention: false);
        }
        else
        {
            SetFrequencyState("อุปกรณ์ปัจจุบันไม่รับคำสั่ง UVC 50/60 Hz", isActiveLock: false);
            SetStatus(msg, isAttention: true);
        }
    }

    private void Freq50Btn_Click(object sender, RoutedEventArgs e) => ApplyPowerLineFrequency(PowerLineFreqValue.Hz50);
    private void Freq60Btn_Click(object sender, RoutedEventArgs e) => ApplyPowerLineFrequency(PowerLineFreqValue.Hz60);
    private void FreqAutoBtn_Click(object sender, RoutedEventArgs e) => ApplyPowerLineFrequency(PowerLineFreqValue.Auto);
    private void FreqOffBtn_Click(object sender, RoutedEventArgs e) => ApplyPowerLineFrequency(PowerLineFreqValue.Disabled);

    private void NativeDriverBtn_Click(object sender, RoutedEventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        bool ok = _camera.ShowNativeDriverDialog(hwnd, out string msg);
        SetStatus(msg, isAttention: !ok);
        if (ok) LoadAllCameraCapabilities();
    }

    private void StartupAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        bool enable = StartupAutoCheck.IsChecked == true;
        if (PresetStore.SetAutoApplyStartup(enable))
        {
            SetStatus(enable
                ? "เปิดระบบส่งคำสั่ง 50 Hz อัตโนมัติทุกครั้งที่เปิดเครื่องแล้ว"
                : "ปิดระบบส่งคำสั่งอัตโนมัติเมื่อเปิดเครื่องแล้ว", isAttention: false);
        }
        else
        {
            SetStatus("ไม่สามารถบันทึกค่า Startup ลง Windows Registry ได้", isAttention: true);
        }
    }

    #endregion

    #region Live Preview Engine

    private void TogglePreviewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_camera.IsPreviewRunning)
        {
            _camera.StopPreview();
            UpdatePreviewUiState(running: false);
            SetStatus("ปิดพรีวิวภาพสดแล้ว — สตรีมวิดีโอว่างพร้อมใช้สำหรับ Zoom / Teams", isAttention: false);
        }
        else
        {
            StartLivePreview();
        }
    }

    private void StartLivePreview()
    {
        if (_camera.StartPreview(out string err))
        {
            _previewBitmap = null;
            UpdatePreviewUiState(running: true);
            SetStatus($"เปิดพรีวิวภาพสด '{_camera.CurrentDevice?.Name}' ({_camera.FrameWidth}×{_camera.FrameHeight})", isAttention: false);
        }
        else
        {
            UpdatePreviewUiState(running: false);
            SetStatus(err, isAttention: true);
        }
    }

    private void UpdatePreviewUiState(bool running)
    {
        PreviewIdleOverlay.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        TogglePreviewBtnText.Text = running ? "ปิดพรีวิว (คืนกล้อง)" : "เปิดพรีวิวภาพสด";

        if (running)
        {
            ViewfinderTallyDot.Fill = (Brush)FindResource("Gold");
            ViewfinderHudText.Text = _camera.FrameWidth > 0
                ? $"LIVE · {_camera.FrameWidth}×{_camera.FrameHeight}"
                : "LIVE PREVIEW";
            ViewfinderHudText.Foreground = (Brush)FindResource("Gold");
            ResolutionText.Text = _camera.FrameWidth > 0
                ? $"ความละเอียดพรีวิว: {_camera.FrameWidth} × {_camera.FrameHeight} px"
                : "กำลังรับสัญญาณภาพสด...";
        }
        else
        {
            ViewfinderTallyDot.Fill = (Brush)FindResource("RosyGranite");
            ViewfinderHudText.Text = "STANDBY · STREAM FREE";
            ViewfinderHudText.Foreground = (Brush)FindResource("RosyGranite");
            ResolutionText.Text = "สตรีมวิดีโอ: ปล่อยว่างสำหรับโปรแกรมประชุม";
        }
    }

    private void OnCameraFrameArrived(byte[] rgb24, int width, int height, bool topDown)
    {
        if (Interlocked.Exchange(ref _frameBusy, 1) == 1) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            try
            {
                if (!_camera.IsPreviewRunning || width <= 0 || height <= 0) return;

                if (_previewBitmap == null || _previewBitmap.PixelWidth != width || _previewBitmap.PixelHeight != height)
                {
                    _previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr24, null);
                    PreviewImage.Source = _previewBitmap;
                    ViewfinderHudText.Text = $"LIVE · {width}×{height}";
                    ResolutionText.Text = $"ความละเอียดพรีวิว: {width} × {height} px";
                }

                int stride = width * 3;
                _previewBitmap.Lock();
                try
                {
                    IntPtr backBuffer = _previewBitmap.BackBuffer;
                    int backStride = _previewBitmap.BackBufferStride;

                    if (topDown && backStride == stride)
                    {
                        Marshal.Copy(rgb24, 0, backBuffer, rgb24.Length);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                        {
                            int srcRow = topDown ? y : (height - 1 - y);
                            IntPtr destRow = IntPtr.Add(backBuffer, y * backStride);
                            Marshal.Copy(rgb24, srcRow * stride, destRow, stride);
                        }
                    }
                    _previewBitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
                }
                finally
                {
                    _previewBitmap.Unlock();
                }
            }
            finally
            {
                Interlocked.Exchange(ref _frameBusy, 0);
            }
        }));
    }

    private void GridToggleCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (GridOverlay != null)
            GridOverlay.Visibility = GridToggleCheck.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    #endregion

    #region PTZ Motor Engine (Press-and-Hold Continuous + Tap Micro-Step + Keyboard)

    private void RackTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PtzPanel == null || ImagePanel == null) return;
        bool showPtz = TabPtzBtn.IsChecked == true;
        PtzPanel.Visibility = showPtz ? Visibility.Visible : Visibility.Collapsed;
        ImagePanel.Visibility = showPtz ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StepSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && int.TryParse(rb.Tag?.ToString(), out int ms))
        {
            _stepPulseMs = ms;
        }
    }

    private void SetZeroHomeBtn_Click(object sender, RoutedEventArgs e)
    {
        _estPanMs = 0;
        _estTiltMs = 0;
        SetStatus("บันทึกมุมกล้องปัจจุบันเป็นจุดอ้างอิง HOME (0, 0) เรียบร้อยแล้ว", isAttention: false);
    }

    private void StartPanMotion(int dir, UIElement? captureSource = null)
    {
        _presetMoveCts?.Cancel();
        _panPulseCts?.Cancel();

        if (_panRange.Supported)
        {
            NudgeAbsoluteSlider(_panRange, PanSlider, dir);
            return;
        }

        if (!_hasRelativePan || _activePanDir == dir) return;

        _activePanDir = dir;
        _panHoldSw.Restart();
        PtzDialRing.Stroke = (Brush)FindResource("DuskBlue");
        _camera.SetRelativePan(dir);
        captureSource?.CaptureMouse();
    }

    private void ReleasePanMotion(UIElement? captureSource = null)
    {
        if (captureSource?.IsMouseCaptured == true)
            captureSource.ReleaseMouseCapture();

        if (_activePanDir == 0) return;

        int dir = _activePanDir;
        _activePanDir = 0;
        _panHoldSw.Stop();
        long heldMs = _panHoldSw.ElapsedMilliseconds;

        if (heldMs >= _stepPulseMs)
        {
            _camera.SetRelativePan(0);
            _estPanMs = ClampMotorTravel(_estPanMs + dir * (int)heldMs);
            UpdateDialRingHighlight();
        }
        else
        {
            int remaining = Math.Max(35, _stepPulseMs - (int)heldMs);
            _panPulseCts?.Cancel();
            var cts = new CancellationTokenSource();
            _panPulseCts = cts;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(remaining, cts.Token);
                    _camera.SetRelativePan(0);
                    _estPanMs = ClampMotorTravel(_estPanMs + dir * _stepPulseMs);
                    _ = Dispatcher.BeginInvoke(new Action(UpdateDialRingHighlight));
                }
                catch (OperationCanceledException)
                {
                }
            });
        }
    }

    private void StartTiltMotion(int dir, UIElement? captureSource = null)
    {
        _presetMoveCts?.Cancel();
        _tiltPulseCts?.Cancel();

        if (_tiltRange.Supported)
        {
            NudgeAbsoluteSlider(_tiltRange, TiltSlider, dir);
            return;
        }

        if (!_hasRelativeTilt || _activeTiltDir == dir) return;

        _activeTiltDir = dir;
        _tiltHoldSw.Restart();
        PtzDialRing.Stroke = (Brush)FindResource("DuskBlue");
        _camera.SetRelativeTilt(dir);
        captureSource?.CaptureMouse();
    }

    private void ReleaseTiltMotion(UIElement? captureSource = null)
    {
        if (captureSource?.IsMouseCaptured == true)
            captureSource.ReleaseMouseCapture();

        if (_activeTiltDir == 0) return;

        int dir = _activeTiltDir;
        _activeTiltDir = 0;
        _tiltHoldSw.Stop();
        long heldMs = _tiltHoldSw.ElapsedMilliseconds;

        if (heldMs >= _stepPulseMs)
        {
            _camera.SetRelativeTilt(0);
            _estTiltMs = ClampMotorTravel(_estTiltMs + dir * (int)heldMs);
            UpdateDialRingHighlight();
        }
        else
        {
            int remaining = Math.Max(35, _stepPulseMs - (int)heldMs);
            _tiltPulseCts?.Cancel();
            var cts = new CancellationTokenSource();
            _tiltPulseCts = cts;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(remaining, cts.Token);
                    _camera.SetRelativeTilt(0);
                    _estTiltMs = ClampMotorTravel(_estTiltMs + dir * _stepPulseMs);
                    _ = Dispatcher.BeginInvoke(new Action(UpdateDialRingHighlight));
                }
                catch (OperationCanceledException)
                {
                }
            });
        }
    }

    private void StopAllPtzMotion()
    {
        _panPulseCts?.Cancel();
        _tiltPulseCts?.Cancel();
        _presetMoveCts?.Cancel();
        _activePanDir = 0;
        _activeTiltDir = 0;
        _activeZoomDir = 0;
        _zoomHoldTimer.Stop();
        _camera.StopAllRelativeMotors();
        UpdateDialRingHighlight();
    }

    private void UpdateDialRingHighlight()
    {
        if (PtzDialRing != null)
        {
            PtzDialRing.Stroke = (_activePanDir != 0 || _activeTiltDir != 0)
                ? (Brush)FindResource("DuskBlue")
                : (Brush)FindResource("RosyGranite");
        }
    }

    private static int ClampMotorTravel(int ms) => Math.Max(-7000, Math.Min(7000, ms));

    private async Task DriveRelativeToTargetAsync(int targetPanMs, int targetTiltMs)
    {
        _presetMoveCts?.Cancel();
        _panPulseCts?.Cancel();
        _tiltPulseCts?.Cancel();
        _camera.StopAllRelativeMotors();

        var cts = new CancellationTokenSource();
        _presetMoveCts = cts;

        int deltaPan = targetPanMs - _estPanMs;
        int deltaTilt = targetTiltMs - _estTiltMs;

        try
        {
            if (_hasRelativePan && Math.Abs(deltaPan) >= 40)
            {
                int dir = deltaPan > 0 ? 1 : -1;
                int dur = Math.Min(7500, Math.Abs(deltaPan));
                _camera.SetRelativePan(dir);
                await Task.Delay(dur, cts.Token);
                _camera.SetRelativePan(0);
                _estPanMs = targetPanMs;
            }

            if (_hasRelativeTilt && Math.Abs(deltaTilt) >= 40)
            {
                int dir = deltaTilt > 0 ? 1 : -1;
                int dur = Math.Min(5500, Math.Abs(deltaTilt));
                _camera.SetRelativeTilt(dir);
                await Task.Delay(dur, cts.Token);
                _camera.SetRelativeTilt(0);
                _estTiltMs = targetTiltMs;
            }
        }
        catch (OperationCanceledException)
        {
            _camera.StopAllRelativeMotors();
        }
    }

    // Dial Mouse Events
    private void PanLeftBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartPanMotion(-1, sender as UIElement);
    private void PanRightBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartPanMotion(+1, sender as UIElement);
    private void PanBtn_MouseUp(object sender, MouseButtonEventArgs e) => ReleasePanMotion(sender as UIElement);
    private void PanBtn_LostCapture(object sender, MouseEventArgs e) => ReleasePanMotion(null);

    private void TiltUpBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartTiltMotion(+1, sender as UIElement);
    private void TiltDownBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartTiltMotion(-1, sender as UIElement);
    private void TiltBtn_MouseUp(object sender, MouseButtonEventArgs e) => ReleaseTiltMotion(sender as UIElement);
    private void TiltBtn_LostCapture(object sender, MouseEventArgs e) => ReleaseTiltMotion(null);

    // Zoom Hold & Click Events
    private void ZoomInBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartZoomHold(+1, sender as UIElement);
    private void ZoomOutBtn_MouseDown(object sender, MouseButtonEventArgs e) => StartZoomHold(-1, sender as UIElement);

    private void StartZoomHold(int dir, UIElement? src)
    {
        if (!_zoomRange.Supported) return;
        _activeZoomDir = dir;
        StepZoomBy(dir * Math.Max(_zoomRange.Step, (_zoomRange.Max - _zoomRange.Min) / 25));
        src?.CaptureMouse();
        _zoomHoldTimer.Start();
    }

    private void ZoomBtn_MouseUp(object sender, MouseEventArgs e)
    {
        if (sender is UIElement el && el.IsMouseCaptured)
            el.ReleaseMouseCapture();
        _activeZoomDir = 0;
        _zoomHoldTimer.Stop();
    }

    private void ZoomHoldTimer_Tick(object? sender, EventArgs e)
    {
        if (_activeZoomDir == 0 || !_zoomRange.Supported)
        {
            _zoomHoldTimer.Stop();
            return;
        }
        StepZoomBy(_activeZoomDir * Math.Max(_zoomRange.Step, (_zoomRange.Max - _zoomRange.Min) / 36));
    }

    private void StepZoomBy(int delta)
    {
        double next = Math.Max(_zoomRange.Min, Math.Min(_zoomRange.Max, ZoomSlider.Value + delta));
        ZoomSlider.Value = next;
    }

    // Keyboard Arrow PTZ Support
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox)
            return;

        switch (e.Key)
        {
            case Key.Left:
                if (!e.IsRepeat) StartPanMotion(-1);
                e.Handled = true;
                break;
            case Key.Right:
                if (!e.IsRepeat) StartPanMotion(+1);
                e.Handled = true;
                break;
            case Key.Up:
                if (!e.IsRepeat) StartTiltMotion(+1);
                e.Handled = true;
                break;
            case Key.Down:
                if (!e.IsRepeat) StartTiltMotion(-1);
                e.Handled = true;
                break;
            case Key.Add:
            case Key.OemPlus:
                StepZoomBy(Math.Max(_zoomRange.Step, (_zoomRange.Max - _zoomRange.Min) / 25));
                e.Handled = true;
                break;
            case Key.Subtract:
            case Key.OemMinus:
                StepZoomBy(-Math.Max(_zoomRange.Step, (_zoomRange.Max - _zoomRange.Min) / 25));
                e.Handled = true;
                break;
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;

        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                ReleasePanMotion();
                e.Handled = true;
                break;
            case Key.Up:
            case Key.Down:
                ReleaseTiltMotion();
                e.Handled = true;
                break;
        }
    }

    private static void NudgeAbsoluteSlider(CameraPropertyRange range, Slider slider, int direction)
    {
        if (!range.Supported) return;
        int step = Math.Max(range.Step, (range.Max - range.Min) / 18);
        int target = Math.Max(range.Min, Math.Min(range.Max, (int)Math.Round(slider.Value) + direction * step));
        slider.Value = target;
    }

    private async void PtzHomeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_zoomRange.Supported) ZoomSlider.Value = _zoomRange.Default;

        if (_panRange.Supported) PanSlider.Value = _panRange.Default;
        if (_tiltRange.Supported) TiltSlider.Value = _tiltRange.Default;

        if ((_hasRelativePan || _hasRelativeTilt) && !_panRange.Supported && !_tiltRange.Supported)
        {
            SetStatus("กำลังหมุนกล้องกลับตำแหน่ง HOME และรีเซ็ตซูม 1.0×...", isAttention: false);
            await DriveRelativeToTargetAsync(0, 0);
        }

        SetStatus("รีเซ็ตตำแหน่งกล้องกลับจุด HOME เรียบร้อย", isAttention: false);
    }

    private void PanSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_panRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _panRange);
        _camera.SetCameraControl(CameraControlProperty.Pan, v, auto: false);
        PanValText.Text = $"{v}°";
    }

    private void TiltSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_tiltRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _tiltRange);
        _camera.SetCameraControl(CameraControlProperty.Tilt, v, auto: false);
        TiltValText.Text = $"{v}°";
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_zoomRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _zoomRange);
        _camera.SetCameraControl(CameraControlProperty.Zoom, v, auto: false);
        ZoomValText.Text = FormatZoomReadout(v);
    }

    private void FocusAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_focusRange.Supported) return;
        bool isAuto = FocusAutoCheck.IsChecked == true;
        int v = SnapToStep((int)Math.Round(FocusSlider.Value), _focusRange);
        _camera.SetCameraControl(CameraControlProperty.Focus, v, isAuto);
        FocusSlider.IsEnabled = !isAuto;
        FocusValText.Text = isAuto ? string.Empty : v.ToString();
    }

    private void FocusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_focusRange.Supported || FocusAutoCheck.IsChecked == true) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _focusRange);
        _camera.SetCameraControl(CameraControlProperty.Focus, v, auto: false);
        FocusValText.Text = v.ToString();
    }

    private void ExposureAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_exposureRange.Supported) return;
        bool isAuto = ExposureAutoCheck.IsChecked == true;
        int v = SnapToStep((int)Math.Round(ExposureSlider.Value), _exposureRange);
        _camera.SetCameraControl(CameraControlProperty.Exposure, v, isAuto);
        ExposureSlider.IsEnabled = !isAuto;
        ExposureValText.Text = isAuto ? string.Empty : v.ToString();
    }

    private void ExposureSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_exposureRange.Supported || ExposureAutoCheck.IsChecked == true) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _exposureRange);
        _camera.SetCameraControl(CameraControlProperty.Exposure, v, auto: false);
        ExposureValText.Text = v.ToString();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_brightnessRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _brightnessRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.Brightness, v, auto: false);
        BrightnessValText.Text = v.ToString();
    }

    private void ContrastSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_contrastRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _contrastRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.Contrast, v, auto: false);
        ContrastValText.Text = v.ToString();
    }

    private void WbAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_wbRange.Supported) return;
        bool isAuto = WbAutoCheck.IsChecked == true;
        int v = SnapToStep((int)Math.Round(WbSlider.Value), _wbRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.WhiteBalance, v, isAuto);
        WbSlider.IsEnabled = !isAuto;
        WbValText.Text = isAuto ? string.Empty : $"{v}K";
    }

    private void WbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_wbRange.Supported || WbAutoCheck.IsChecked == true) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _wbRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.WhiteBalance, v, auto: false);
        WbValText.Text = $"{v}K";
    }

    private void GainSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_gainRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _gainRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.Gain, v, auto: false);
        GainValText.Text = v.ToString();
    }

    private void SaturationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_saturationRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _saturationRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.Saturation, v, auto: false);
        SaturationValText.Text = v.ToString();
    }

    private void SharpnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_sharpnessRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _sharpnessRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.Sharpness, v, auto: false);
        SharpnessValText.Text = v.ToString();
    }

    private void BacklightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_backlightRange.Supported) return;
        int v = SnapToStep((int)Math.Round(e.NewValue), _backlightRange);
        _camera.SetVideoProcAmp(VideoProcAmpProperty.BacklightCompensation, v, auto: false);
        BacklightValText.Text = v.ToString();
    }

    private void ResetDefaultsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_exposureRange.Supported) _camera.SetCameraControl(CameraControlProperty.Exposure, _exposureRange.Default, _exposureRange.SupportsAuto);
        if (_focusRange.Supported) _camera.SetCameraControl(CameraControlProperty.Focus, _focusRange.Default, _focusRange.SupportsAuto);
        if (_brightnessRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.Brightness, _brightnessRange.Default, false);
        if (_contrastRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.Contrast, _contrastRange.Default, false);
        if (_wbRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.WhiteBalance, _wbRange.Default, _wbRange.SupportsAuto);
        if (_gainRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.Gain, _gainRange.Default, false);
        if (_saturationRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.Saturation, _saturationRange.Default, false);
        if (_sharpnessRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.Sharpness, _sharpnessRange.Default, false);
        if (_backlightRange.Supported) _camera.SetVideoProcAmp(VideoProcAmpProperty.BacklightCompensation, _backlightRange.Default, false);

        _camera.TrySetPowerLineFrequency(PowerLineFreqValue.Hz50, out _);
        LoadAllCameraCapabilities();
        SetStatus("คืนค่าแสงมาตรฐานโรงงาน พร้อมคงค่าความถี่ 50 Hz แล้ว", isAttention: false);
    }

    private static int SnapToStep(int val, CameraPropertyRange range)
    {
        int clamped = Math.Max(range.Min, Math.Min(range.Max, val));
        if (range.Step <= 1) return clamped;
        int offset = clamped - range.Min;
        int steps = (int)Math.Round((double)offset / range.Step);
        return Math.Max(range.Min, Math.Min(range.Max, range.Min + steps * range.Step));
    }

    #endregion

    #region Memory Presets (M1-M5)

    private void RefreshPresetButtonsUi()
    {
        Button[] btns = { PresetBtn1, PresetBtn2, PresetBtn3, PresetBtn4, PresetBtn5 };
        for (int i = 0; i < btns.Length; i++)
        {
            int slot = i + 1;
            CameraPreset preset = _config.Presets.First(p => p.Slot == slot);
            bool active = slot == _selectedPresetSlot;

            btns[i].BorderBrush = active
                ? (Brush)FindResource("CarbonBlack")
                : (Brush)FindResource("RosyGranite");

            btns[i].Background = active
                ? (Brush)FindResource("CarbonBlack")
                : (Brush)FindResource("Parchment");

            var headerPanel = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 2) };
            var slotLabel = new TextBlock
            {
                Text = $"M{slot}",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = active ? (Brush)FindResource("Gold") : (Brush)FindResource("DuskBlue")
            };
            DockPanel.SetDock(slotLabel, Dock.Left);
            headerPanel.Children.Add(slotLabel);

            if (preset.HasSavedData)
            {
                var savedDot = new System.Windows.Shapes.Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = active ? (Brush)FindResource("Gold") : (Brush)FindResource("DuskBlue"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(savedDot, Dock.Right);
                headerPanel.Children.Add(savedDot);
            }

            btns[i].HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btns[i].Content = new StackPanel
            {
                Children =
                {
                    headerPanel,
                    new TextBlock
                    {
                        Text = preset.Title,
                        FontSize = 11.5,
                        FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = active ? (Brush)FindResource("Parchment") : (Brush)FindResource("CarbonBlack"),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        HorizontalAlignment = HorizontalAlignment.Left
                    }
                }
            };
        }
    }

    private void SelectPresetSlotForEdit(int slot)
    {
        _selectedPresetSlot = slot;
        CameraPreset preset = _config.Presets.First(p => p.Slot == slot);
        PresetNameBox.Text = preset.Title;
        RefreshPresetButtonsUi();
    }

    private async void PresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int slot)) return;

        SelectPresetSlotForEdit(slot);
        CameraPreset preset = _config.Presets.First(p => p.Slot == slot);
        if (!preset.HasSavedData)
        {
            SetStatus($"เลือกช่อง M{slot} ({preset.Title}) — จัดมุมกล้องแล้วกด 'บันทึกทับช่องนี้' เพื่อจำค่า", isAttention: false);
            return;
        }

        _camera.TrySetPowerLineFrequency((PowerLineFreqValue)preset.PowerLineFrequency, out _);
        if (_panRange.Supported && preset.Pan.HasValue) _camera.SetCameraControl(CameraControlProperty.Pan, preset.Pan.Value, false);
        if (_tiltRange.Supported && preset.Tilt.HasValue) _camera.SetCameraControl(CameraControlProperty.Tilt, preset.Tilt.Value, false);
        if (_zoomRange.Supported && preset.Zoom.HasValue) _camera.SetCameraControl(CameraControlProperty.Zoom, preset.Zoom.Value, false);
        if (_focusRange.Supported && preset.Focus.HasValue) _camera.SetCameraControl(CameraControlProperty.Focus, preset.Focus.Value, preset.FocusAuto);
        if (_exposureRange.Supported && preset.Exposure.HasValue) _camera.SetCameraControl(CameraControlProperty.Exposure, preset.Exposure.Value, preset.ExposureAuto);
        if (_brightnessRange.Supported && preset.Brightness.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.Brightness, preset.Brightness.Value, false);
        if (_contrastRange.Supported && preset.Contrast.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.Contrast, preset.Contrast.Value, false);
        if (_wbRange.Supported && preset.WhiteBalance.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.WhiteBalance, preset.WhiteBalance.Value, preset.WhiteBalanceAuto);
        if (_gainRange.Supported && preset.Gain.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.Gain, preset.Gain.Value, false);
        if (_saturationRange.Supported && preset.Saturation.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.Saturation, preset.Saturation.Value, false);
        if (_sharpnessRange.Supported && preset.Sharpness.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.Sharpness, preset.Sharpness.Value, false);
        if (_backlightRange.Supported && preset.Backlight.HasValue) _camera.SetVideoProcAmp(VideoProcAmpProperty.BacklightCompensation, preset.Backlight.Value, false);

        LoadAllCameraCapabilities();

        if ((_hasRelativePan || _hasRelativeTilt) && !_panRange.Supported && !_tiltRange.Supported &&
            (preset.RelPanMs.HasValue || preset.RelTiltMs.HasValue))
        {
            SetStatus($"กำลังหมุนกล้องไปยังพรีเซ็ต M{slot}: '{preset.Title}'...", isAttention: false);
            await DriveRelativeToTargetAsync(preset.RelPanMs ?? _estPanMs, preset.RelTiltMs ?? _estTiltMs);
        }

        SetStatus($"เรียกพรีเซ็ต M{slot}: '{preset.Title}' แล้ว", isAttention: false);
    }

    private void SavePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        CameraPreset preset = _config.Presets.First(p => p.Slot == _selectedPresetSlot);
        string title = PresetNameBox.Text.Trim();
        if (!string.IsNullOrEmpty(title)) preset.Title = title;

        preset.HasSavedData = true;
        preset.PowerLineFrequency = _config.PreferredPowerLineHz;
        if (_panRange.Supported) preset.Pan = (int)Math.Round(PanSlider.Value);
        if (_tiltRange.Supported) preset.Tilt = (int)Math.Round(TiltSlider.Value);
        preset.RelPanMs = _estPanMs;
        preset.RelTiltMs = _estTiltMs;
        if (_zoomRange.Supported) preset.Zoom = (int)Math.Round(ZoomSlider.Value);
        if (_focusRange.Supported) { preset.Focus = (int)Math.Round(FocusSlider.Value); preset.FocusAuto = FocusAutoCheck.IsChecked == true; }
        if (_exposureRange.Supported) { preset.Exposure = (int)Math.Round(ExposureSlider.Value); preset.ExposureAuto = ExposureAutoCheck.IsChecked == true; }
        if (_brightnessRange.Supported) preset.Brightness = (int)Math.Round(BrightnessSlider.Value);
        if (_contrastRange.Supported) preset.Contrast = (int)Math.Round(ContrastSlider.Value);
        if (_wbRange.Supported) { preset.WhiteBalance = (int)Math.Round(WbSlider.Value); preset.WhiteBalanceAuto = WbAutoCheck.IsChecked == true; }
        if (_gainRange.Supported) preset.Gain = (int)Math.Round(GainSlider.Value);
        if (_saturationRange.Supported) preset.Saturation = (int)Math.Round(SaturationSlider.Value);
        if (_sharpnessRange.Supported) preset.Sharpness = (int)Math.Round(SharpnessSlider.Value);
        if (_backlightRange.Supported) preset.Backlight = (int)Math.Round(BacklightSlider.Value);

        PresetStore.Save(_config);
        RefreshPresetButtonsUi();
        SetStatus($"บันทึกค่าลงช่อง M{_selectedPresetSlot}: '{preset.Title}' เรียบร้อย", isAttention: false);
    }

    #endregion

    #region Conference Speakerphone Audio Controls

    private void AttachSelectedMic(AudioEndpointInfo mic)
    {
        _config.LastMicId = mic.Id;
        PresetStore.Save(_config);

        if (_audio.AttachMicrophone(mic.Id))
        {
            var (vol, muted) = _audio.GetMicState();
            _suppressEvents = true;
            MicVolSlider.IsEnabled = true;
            MicMuteBtn.IsEnabled = true;
            MicVolSlider.Value = vol;
            MicVolText.Text = $"{Math.Round(vol)}%";
            UpdateMuteButtonUi(MicMuteBtn, muted, isMic: true);
            _suppressEvents = false;
        }
    }

    private void AttachSelectedSpeaker(AudioEndpointInfo spk)
    {
        _config.LastSpeakerId = spk.Id;
        PresetStore.Save(_config);

        if (_audio.AttachSpeaker(spk.Id))
        {
            var (vol, muted) = _audio.GetSpeakerState();
            _suppressEvents = true;
            SpeakerVolSlider.IsEnabled = true;
            SpeakerMuteBtn.IsEnabled = true;
            SpeakerVolSlider.Value = vol;
            SpeakerVolText.Text = $"{Math.Round(vol)}%";
            UpdateMuteButtonUi(SpeakerMuteBtn, muted, isMic: false);
            _suppressEvents = false;
        }
    }

    private void AudioTimer_Tick(object? sender, EventArgs e)
    {
        float peak = _audio.GetMicPeak();
        if (MicMeterFill.Parent is FrameworkElement track)
        {
            double maxW = Math.Max(0, track.ActualWidth);
            MicMeterFill.Width = Math.Min(maxW, maxW * Math.Min(1.0, peak * 1.35));
        }
    }

    private void MicCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || MicCombo.SelectedItem is not AudioEndpointInfo mic) return;
        AttachSelectedMic(mic);
    }

    private void SpeakerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || SpeakerCombo.SelectedItem is not AudioEndpointInfo spk) return;
        AttachSelectedSpeaker(spk);
    }

    private void MicVolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents) return;
        _audio.SetMicVolume((float)e.NewValue);
        MicVolText.Text = $"{Math.Round(e.NewValue)}%";
    }

    private void SpeakerVolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents) return;
        _audio.SetSpeakerVolume((float)e.NewValue);
        SpeakerVolText.Text = $"{Math.Round(e.NewValue)}%";
    }

    private void MicMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        var (_, muted) = _audio.GetMicState();
        bool next = !muted;
        _audio.SetMicMute(next);
        UpdateMuteButtonUi(MicMuteBtn, next, isMic: true);
        SetStatus(next ? "ปิดไมโครโฟนโต๊ะประชุม (MUTED)" : "เปิดไมโครโฟนโต๊ะประชุมแล้ว", isAttention: next);
    }

    private void SpeakerMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        var (_, muted) = _audio.GetSpeakerState();
        bool next = !muted;
        _audio.SetSpeakerMute(next);
        UpdateMuteButtonUi(SpeakerMuteBtn, next, isMic: false);
    }

    private void UpdateMuteButtonUi(Button btn, bool muted, bool isMic)
    {
        if (muted)
        {
            btn.Content = isMic ? "MUTED" : "ปิดอยู่";
            btn.Background = (Brush)FindResource("CarbonBlack");
            btn.BorderBrush = (Brush)FindResource("CarbonBlack");
            btn.Foreground = (Brush)FindResource("Gold");
        }
        else
        {
            btn.Content = isMic ? "MUTE" : "ปิดเสียง";
            btn.ClearValue(Control.BackgroundProperty);
            btn.ClearValue(Control.BorderBrushProperty);
            btn.ClearValue(Control.ForegroundProperty);
        }
    }

    private void TestChimeBtn_Click(object sender, RoutedEventArgs e)
    {
        CoreAudioController.PlayConferenceTestChime();
        SetStatus("ส่งสัญญาณเสียงทดสอบลำโพง...", isAttention: false);
    }

    #endregion

    #region Top Toolbar & Status Helpers

    private void CameraCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || CameraCombo.SelectedItem is not CameraDeviceInfo dev) return;
        ConnectToSelectedCamera(dev);
    }

    private void RefreshDevicesBtn_Click(object sender, RoutedEventArgs e)
    {
        ScanAndConnectDevices();
    }

    private void SetFrequencyState(string text, bool isActiveLock)
    {
        FreqStatusText.Text = text;
        FreqStatePill.Background = isActiveLock
            ? (Brush)FindResource("CarbonBlack")
            : (Brush)FindResource("DuskBlue");
    }

    private void SetStatus(string message, bool isAttention)
    {
        StatusBarText.Text = $"{DateTime.Now:HH:mm:ss}   {message}";
        StatusDot.Fill = isAttention
            ? (Brush)FindResource("Gold")
            : (Brush)FindResource("RosyGranite");
    }

    #endregion
}
