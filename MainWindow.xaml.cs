using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LogiGroupManager.Interop;
using LogiGroupManager.Services;

namespace LogiGroupManager;

public partial class MainWindow : Window
{
    private readonly DirectShowCameraController _camera = new();
    private readonly CoreAudioController _audio = new();
    private readonly DispatcherTimer _audioTimer;

    private AppConfigData _config;
    private bool _suppressEvents;
    private int _selectedPresetSlot = 1;
    private int _frameBusy;
    private WriteableBitmap? _previewBitmap;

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

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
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
        _audioTimer.Stop();
        _camera.Dispose();
        _audio.Dispose();
    }

    #region Device Discovery & Connection

    private void ScanAndConnectDevices()
    {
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
                SetFrequencyState("ไม่พบอุปกรณ์กล้อง USB", isOk: false);
                SetStatus("ไม่พบกล้องวิดีโอในระบบ กรุณาเสียบสาย USB ของชุด Logi GROUP แล้วกด 'รีเฟรช'", isWarning: true);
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
        bool wasPreviewing = _camera.IsPreviewRunning;
        if (!_camera.Connect(dev))
        {
            SetFrequencyState("เชื่อมต่อกล้องไม่สำเร็จ", isOk: false);
            SetStatus($"ไม่สามารถเชื่อมต่อกับกล้อง '{dev.Name}' ได้", isWarning: true);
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
                    PowerLineFreqValue.Hz50 => "ล็อกความถี่ 50 Hz (ป้องกันภาพลายสำหรับไฟประเทศไทย)",
                    PowerLineFreqValue.Hz60 => "ตั้งไว้ที่ 60 Hz — แนะนำให้สลับเป็น 50 Hz หากภาพเป็นเส้นลาย",
                    PowerLineFreqValue.Auto => "โหมดคำนวณความถี่ไฟอัตโนมัติ (Auto)",
                    _ => "ปิดระบบชดเชยความถี่ไฟ (Off)"
                };
                SetFrequencyState(label, isOk: freq == PowerLineFreqValue.Hz50 || freq == PowerLineFreqValue.Auto);
                SetStatus($"เชื่อมต่อ '{_camera.CurrentDevice?.Name}' สำเร็จ ({method})", isWarning: false);
            }
            else
            {
                Freq50Btn.IsEnabled = Freq60Btn.IsEnabled = FreqAutoBtn.IsEnabled = FreqOffBtn.IsEnabled = true;
                Freq50Btn.IsChecked = Freq60Btn.IsChecked = FreqAutoBtn.IsChecked = FreqOffBtn.IsChecked = false;

                SetFrequencyState("กล้องจำลองไม่ส่งค่า Hz คืน — กดปุ่ม 50 Hz · ไทย เพื่อสั่งงานเมื่อต่อกล้องจริง", isOk: false);
                SetStatus($"เชื่อมต่อ '{_camera.CurrentDevice?.Name}' แล้ว · เมื่อเสียบชุด Logi GROUP จริงจะอ่านและสลับ 50/60 Hz ได้ทันที", isWarning: true);
            }

            _panRange = _camera.GetCameraControlRange(CameraControlProperty.Pan);
            _tiltRange = _camera.GetCameraControlRange(CameraControlProperty.Tilt);
            _zoomRange = _camera.GetCameraControlRange(CameraControlProperty.Zoom);
            _focusRange = _camera.GetCameraControlRange(CameraControlProperty.Focus);
            _exposureRange = _camera.GetCameraControlRange(CameraControlProperty.Exposure);

            BindSlider(PanSlider, PanValText, _panRange, "°");
            BindSlider(TiltSlider, TiltValText, _tiltRange, "°");
            BindSlider(ZoomSlider, ZoomValText, _zoomRange, "");
            BindAutoSlider(FocusSlider, FocusValText, FocusAutoCheck, _focusRange);
            BindAutoSlider(ExposureSlider, ExposureValText, ExposureAutoCheck, _exposureRange);

            PanLeftBtn.IsEnabled = PanRightBtn.IsEnabled = _panRange.Supported;
            TiltUpBtn.IsEnabled = TiltDownBtn.IsEnabled = _tiltRange.Supported;
            PtzHomeBtn.IsEnabled = _panRange.Supported || _tiltRange.Supported || _zoomRange.Supported;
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
            BindAutoSlider(WbSlider, WbValText, WbAutoCheck, _wbRange);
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

    private static void BindAutoSlider(Slider slider, TextBlock label, CheckBox autoBox, CameraPropertyRange range)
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
        label.Text = range.IsAuto ? "Auto" : range.CurrentValue.ToString();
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
            SetFrequencyState(stateText, isOk: freq == PowerLineFreqValue.Hz50 || freq == PowerLineFreqValue.Auto);
            SetStatus(msg, isWarning: false);
        }
        else
        {
            SetFrequencyState("อุปกรณ์ปัจจุบันไม่รับคำสั่ง UVC 50/60 Hz", isOk: false);
            SetStatus(msg, isWarning: true);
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
        SetStatus(msg, isWarning: !ok);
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
                : "ปิดระบบส่งคำสั่งอัตโนมัติเมื่อเปิดเครื่องแล้ว", isWarning: false);
        }
        else
        {
            SetStatus("ไม่สามารถบันทึกค่า Startup ลง Windows Registry ได้", isWarning: true);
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
            SetStatus("ปิดพรีวิวภาพสดแล้ว — สตรีมวิดีโอว่างพร้อมใช้สำหรับ Zoom / Teams", isWarning: false);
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
            SetStatus($"เปิดพรีวิวภาพสด '{_camera.CurrentDevice?.Name}' ({_camera.FrameWidth}×{_camera.FrameHeight})", isWarning: false);
        }
        else
        {
            UpdatePreviewUiState(running: false);
            SetStatus(err, isWarning: true);
        }
    }

    private void UpdatePreviewUiState(bool running)
    {
        PreviewIdleOverlay.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        TogglePreviewBtnText.Text = running ? "ปิดพรีวิว (คืนกล้อง)" : "เปิดพรีวิวภาพสด";

        if (running)
        {
            ViewfinderTallyDot.Fill = (Brush)FindResource("TallyOrange");
            ViewfinderHudText.Text = _camera.FrameWidth > 0
                ? $"LIVE · {_camera.FrameWidth}×{_camera.FrameHeight}"
                : "LIVE PREVIEW";
            ViewfinderHudText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF3, 0xEE));
            ResolutionText.Text = _camera.FrameWidth > 0
                ? $"ความละเอียดพรีวิว: {_camera.FrameWidth} × {_camera.FrameHeight} px"
                : "กำลังรับสัญญาณภาพสด...";
        }
        else
        {
            ViewfinderTallyDot.Fill = new SolidColorBrush(Color.FromRgb(0x6E, 0x6B, 0x64));
            ViewfinderHudText.Text = "STANDBY · STREAM FREE";
            ViewfinderHudText.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xA4, 0x9B));
            ResolutionText.Text = "สตรีมวิดีโอ: ว่างสำหรับโปรแกรมประชุม";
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
                        System.Runtime.InteropServices.Marshal.Copy(rgb24, 0, backBuffer, rgb24.Length);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                        {
                            int srcRow = topDown ? y : (height - 1 - y);
                            IntPtr destRow = IntPtr.Add(backBuffer, y * backStride);
                            System.Runtime.InteropServices.Marshal.Copy(rgb24, srcRow * stride, destRow, stride);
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

    #region PTZ & Image Sliders

    private void RackTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PtzPanel == null || ImagePanel == null) return;
        bool showPtz = TabPtzBtn.IsChecked == true;
        PtzPanel.Visibility = showPtz ? Visibility.Visible : Visibility.Collapsed;
        ImagePanel.Visibility = showPtz ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NudgeCameraControl(CameraPropertyRange range, Slider slider, int direction)
    {
        if (!range.Supported) return;
        int step = Math.Max(range.Step, (range.Max - range.Min) / 18);
        int target = Math.Max(range.Min, Math.Min(range.Max, (int)Math.Round(slider.Value) + direction * step));
        slider.Value = target;
    }

    private void PanLeftBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_panRange, PanSlider, -1);
    private void PanRightBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_panRange, PanSlider, +1);
    private void TiltUpBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_tiltRange, TiltSlider, +1);
    private void TiltDownBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_tiltRange, TiltSlider, -1);
    private void ZoomInBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_zoomRange, ZoomSlider, +1);
    private void ZoomOutBtn_Click(object sender, RoutedEventArgs e) => NudgeCameraControl(_zoomRange, ZoomSlider, -1);

    private void PtzHomeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_panRange.Supported) PanSlider.Value = _panRange.Default;
        if (_tiltRange.Supported) TiltSlider.Value = _tiltRange.Default;
        if (_zoomRange.Supported) ZoomSlider.Value = _zoomRange.Default;
        SetStatus("รีเซ็ตตำแหน่งกล้องกลับจุดกึ่งกลาง (Home)", isWarning: false);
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
        ZoomValText.Text = v.ToString();
    }

    private void FocusAutoCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_focusRange.Supported) return;
        bool isAuto = FocusAutoCheck.IsChecked == true;
        int v = SnapToStep((int)Math.Round(FocusSlider.Value), _focusRange);
        _camera.SetCameraControl(CameraControlProperty.Focus, v, isAuto);
        FocusSlider.IsEnabled = !isAuto;
        FocusValText.Text = isAuto ? "Auto" : v.ToString();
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
        ExposureValText.Text = isAuto ? "Auto" : v.ToString();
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
        WbValText.Text = isAuto ? "Auto" : $"{v}K";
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
        SetStatus("คืนค่าแสงมาตรฐานโรงงาน พร้อมคงค่าความถี่ 50 Hz แล้ว", isWarning: false);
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
                ? (Brush)FindResource("InkPrimary")
                : (Brush)FindResource("SeamLine");

            btns[i].Background = active
                ? new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))
                : (Brush)FindResource("SurfaceControl");

            var headerPanel = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 2) };
            var slotLabel = new TextBlock
            {
                Text = $"M{slot}",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = active ? (Brush)FindResource("TallyOrange") : (Brush)FindResource("InkMuted")
            };
            DockPanel.SetDock(slotLabel, Dock.Left);
            headerPanel.Children.Add(slotLabel);

            if (preset.HasSavedData)
            {
                var savedDot = new System.Windows.Shapes.Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = (Brush)FindResource("TallyGreen"),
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
                        FontWeight = active ? FontWeights.Bold : FontWeights.Medium,
                        Foreground = (Brush)FindResource("InkPrimary"),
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

    private void PresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int slot)) return;

        SelectPresetSlotForEdit(slot);
        CameraPreset preset = _config.Presets.First(p => p.Slot == slot);
        if (!preset.HasSavedData)
        {
            SetStatus($"เลือกช่อง M{slot} ({preset.Title}) — จัดมุมกล้องแล้วกด 'บันทึกทับ' เพื่อจำค่า", isWarning: false);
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
        SetStatus($"เรียกพรีเซ็ต M{slot}: '{preset.Title}' แล้ว", isWarning: false);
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
        SetStatus($"บันทึกค่าลงช่อง M{_selectedPresetSlot}: '{preset.Title}' เรียบร้อย", isWarning: false);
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
            MicMeterFill.Background = peak > 0.85
                ? (Brush)FindResource("TallyOrange")
                : (Brush)FindResource("InkPrimary");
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
        SetStatus(next ? "ปิดไมโครโฟนโต๊ะประชุม (MUTED)" : "เปิดไมโครโฟนโต๊ะประชุมแล้ว", isWarning: next);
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
            btn.Background = (Brush)FindResource("TallyOrange");
            btn.BorderBrush = (Brush)FindResource("TallyOrange");
            btn.Foreground = new SolidColorBrush(Colors.White);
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
        SetStatus("ส่งสัญญาณเสียงทดสอบลำโพง...", isWarning: false);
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

    private void SetFrequencyState(string text, bool isOk)
    {
        FreqStatusText.Text = text;
        FreqLedDot.Fill = isOk
            ? (Brush)FindResource("TallyGreen")
            : (Brush)FindResource("TallyOrange");
    }

    private void SetStatus(string message, bool isWarning)
    {
        StatusBarText.Text = $"{DateTime.Now:HH:mm:ss}   {message}";
        StatusDot.Fill = isWarning
            ? (Brush)FindResource("TallyOrange")
            : (Brush)FindResource("TallyGreen");
    }

    #endregion
}
