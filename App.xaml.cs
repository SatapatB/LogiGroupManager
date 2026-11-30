using System;
using System.Linq;
using System.Windows;
using LogiGroupManager.Interop;
using LogiGroupManager.Services;

namespace LogiGroupManager;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0)
        {
            string arg = e.Args[0].Trim().ToLowerInvariant();
            if (arg is "--apply-startup" or "--50hz" or "--60hz")
            {
                RunHeadlessApply(arg);
                Shutdown(0);
                return;
            }
            if (arg == "--render-ui" && e.Args.Length > 1)
            {
                RenderSelfTestPng(e.Args[1]);
                Shutdown(0);
                return;
            }
        }

        var win = new MainWindow();
        MainWindow = win;
        win.Show();
    }

    private static void RunHeadlessApply(string mode)
    {
        try
        {
            var cfg = PresetStore.Load();
            var cameras = DirectShowCameraController.EnumerateCameras();
            if (cameras.Count == 0) return;

            CameraDeviceInfo? target = cameras.FirstOrDefault(c =>
                !string.IsNullOrEmpty(cfg.LastCameraPath) &&
                string.Equals(c.DevicePath, cfg.LastCameraPath, StringComparison.OrdinalIgnoreCase))
                ?? cameras.FirstOrDefault(c => c.IsLogitechGroup)
                ?? cameras[0];

            PowerLineFreqValue freq = mode switch
            {
                "--50hz" => PowerLineFreqValue.Hz50,
                "--60hz" => PowerLineFreqValue.Hz60,
                _ => (PowerLineFreqValue)cfg.PreferredPowerLineHz
            };

            using var ctrl = new DirectShowCameraController();
            if (ctrl.Connect(target))
            {
                ctrl.TrySetPowerLineFrequency(freq, out _);
            }
        }
        catch
        {
            // Headless startup apply must never block Windows login
        }
    }

    private static void RenderSelfTestPng(string outputPath)
    {
        var win = new MainWindow
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -3000,
            Top = -3000
        };
        win.Show();
        win.Measure(new Size(1220, 790));
        win.Arrange(new Rect(0, 0, 1220, 790));
        win.UpdateLayout();

        if (win.Content is FrameworkElement root)
        {
            root.Measure(new Size(1204, 750));
            root.Arrange(new Rect(0, 0, 1204, 750));
            root.UpdateLayout();

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                1204, 750, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(win.Background, null, new Rect(0, 0, 1204, 750));
                var vb = new System.Windows.Media.VisualBrush(root);
                dc.DrawRectangle(vb, null, new Rect(0, 0, 1204, 750));
            }
            rtb.Render(dv);

            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = System.IO.File.Create(outputPath);
            encoder.Save(fs);
        }
        win.Close();
    }
}
