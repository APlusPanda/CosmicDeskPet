// 自测（仅 Debug 编译）：离屏渲染设置窗口和桌宠画面为 PNG，检查解码与基础功能
// 作者：HenryWu
#if SELFTEST
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CosmicDeskPet
{
    internal static class SelfTest
    {
        public static string Dir;
        private static readonly StringBuilder Log = new StringBuilder();

        public static int Run(string[] args)
        {
            Dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "CosmicDeskPetTest");
            Directory.CreateDirectory(Dir);
            var app = new App(false);
            app.Run();
            return 0;
        }

        private static void L(string s) { Log.AppendLine(s); }

        private static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
        }

        private static void WaitUntil(Func<bool> cond, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (!cond() && sw.ElapsedMilliseconds < ms) { Pump(); Thread.Sleep(10); }
        }

        private static void SaveVisual(FrameworkElement fe, string name)
        {
            fe.UpdateLayout();
            int w = (int)Math.Ceiling(fe.ActualWidth), h = (int)Math.Ceiling(fe.ActualHeight);
            var rtb = new RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(fe);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(Path.Combine(Dir, name))) enc.Save(fs);
            L("saved " + name + " " + w + "x" + h);
        }

        private static string MakeTestGif()
        {
            var enc = new GifBitmapEncoder();
            var colors = new[] { Colors.Red, Colors.Orange, Colors.Green, Colors.Blue };
            for (int i = 0; i < colors.Length; i++)
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawEllipse(new SolidColorBrush(colors[i]), null, new Point(20 + i * 12, 30), 16, 16);
                }
                var rtb = new RenderTargetBitmap(80, 60, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                enc.Frames.Add(BitmapFrame.Create(rtb));
            }
            var path = Path.Combine(Dir, "测试动图.gif");
            using (var fs = File.Create(path)) enc.Save(fs);
            return path;
        }

        public static void Execute(App app)
        {
            try
            {
                L("monitors:");
                foreach (var m in Monitors.All())
                    L("  " + m.Device + " primary=" + m.Primary + " bounds=" + m.Bounds.Left + "," + m.Bounds.Top + "," + m.Bounds.Width + "x" + m.Bounds.Height
                      + " work=" + m.Work.Width + "x" + m.Work.Height + " scale=" + m.Scale);
                var hi = TrayIcon.LoadAppIcon(16, 16);
                L("app icon 16: " + (hi != IntPtr.Zero));
                if (hi != IntPtr.Zero) Native.DestroyIcon(hi);
                L("autostart enabled: " + Autostart.IsEnabled());

                // ---------- 静态 PNG ----------
                var png = Path.Combine(Config.ExeDir, "..", "..", "..", "..", "1.png");
                png = Path.GetFullPath(png);
                if (!File.Exists(png)) png = Path.Combine(Dir, "1.png");
                app.Live = new Config { Source = ImageSource.Custom, CustomPath = png, PassThrough = false };
                app.Pet = new PetController(app.Live);
                app.Pet.ApplyConfig();
                WaitUntil(() => app.Pet.State != ImageState.Loading, 5000);
                L("png state=" + app.Pet.State + " animated=" + app.Pet.IsAnimated + " size=" + app.Pet.DisplayWidth + "x" + app.Pet.DisplayHeight
                  + " pos=" + app.Live.PosX + "," + app.Live.PosY + " err=" + app.Pet.LastError);
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "pet_plain.png"), false, ClickEffect.None, 0);
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "pet_overlay.png"), true, ClickEffect.None, 0);
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "pet_flip.png"), false, ClickEffect.Flip, 0.4);
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "pet_zoom.png"), false, ClickEffect.ZoomUp, 0.5);
                app.Live.Mirror = true; app.Pet.ApplyConfig();
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "pet_mirror.png"), false, ClickEffect.None, 0);
                app.Live.Mirror = false;
                app.Live.ScaleValue = 0; app.Pet.ApplyConfig();
                L("scale 0 -> " + app.Pet.DisplayWidth + "x" + app.Pet.DisplayHeight);
                app.Live.ScaleValue = 200; app.Pet.ApplyConfig();
                L("scale 200 -> " + app.Pet.DisplayWidth + "x" + app.Pet.DisplayHeight + " pos=" + app.Live.PosX + "," + app.Live.PosY);
                app.Live.ScaleValue = 100; app.Pet.ApplyConfig();

                // ---------- 动图 ----------
                var gif = MakeTestGif();
                app.Live.CustomPath = gif; app.Pet.ApplyConfig();
                WaitUntil(() => app.Pet.State != ImageState.Loading, 5000);
                L("gif state=" + app.Pet.State + " animated=" + app.Pet.IsAnimated + " size=" + app.Pet.DisplayWidth + "x" + app.Pet.DisplayHeight + " err=" + app.Pet.LastError);
                WaitUntil(() => false, 400);
                app.Pet.SelfTestSnapshot(Path.Combine(Dir, "gif_frame.png"), false, ClickEffect.None, 0);

                // ---------- 左右移动 ----------
                app.Live.Move = MoveMode.LeftRight; app.Live.MoveSpeed = 100; app.Pet.ApplyConfig();
                WaitUntil(() => false, 300);
                L("leftright after 0.3s: anchor=" + app.Live.PosX + " (window moved, see pet window)");
                app.Live.Move = MoveMode.None; app.Pet.ApplyConfig();

                // ---------- 损坏图片 ----------
                var bad = Path.Combine(Dir, "坏图片.png");
                File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4, 5 });
                app.Live.CustomPath = bad; app.Pet.ApplyConfig();
                WaitUntil(() => app.Pet.State != ImageState.Loading, 5000);
                L("bad state=" + app.Pet.State + " err=" + app.Pet.LastError);
                app.Live.CustomPath = png; app.Pet.ApplyConfig();
                WaitUntil(() => app.Pet.State != ImageState.Loading, 5000);

                L("orientation: " + app.Pet.SelfTestOrientation());
                app.Pet.ApplyConfig();

                // ---------- 关于窗口 ----------
                MessageDialog.ShowAbout();
                WaitUntil(() => false, 300);
                foreach (Window w in app.Windows)
                    if (w is MessageDialog) { SaveVisual((FrameworkElement)w.Content, "about.png"); w.Close(); }

                // ---------- 设置窗口 ----------
                app.Snapshot = app.Live.Clone();
                var sw = new SettingsWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0, ShowActivated = false };
                sw.LoadFromConfig();
                sw.Show();
                WaitUntil(() => false, 300);
                SaveVisual((FrameworkElement)sw.Content, "settings.png");
                sw.Hide();
                L("fullscreen on pet monitor: " + FullscreenDetector.IsFullscreenOn(app.Pet.MonitorHandle));
            }
            catch (Exception ex)
            {
                L("EXCEPTION: " + ex);
            }
            File.WriteAllText(Path.Combine(Dir, "result.txt"), Log.ToString(), Encoding.UTF8);
        }
    }
}
#endif
