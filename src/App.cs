// 程序入口与全局状态：单实例、配置、托盘菜单、设置窗口、全屏检测
// 作者：HenryWu
using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CosmicDeskPet
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool autostart = false;
#if SELFTEST
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run(args);
#endif
            foreach (var a in args) if (string.Equals(a, Autostart.Arg, StringComparison.OrdinalIgnoreCase)) autostart = true;

            bool created;
            using (var mutex = new Mutex(true, @"Local\CosmicDeskPet.SingleInstance", out created))
            {
                if (!created)
                {
                    // 已有实例在运行：通知它打开设置窗口
                    var h = Native.FindWindow(TrayIcon.WindowClass, null);
                    if (h != IntPtr.Zero) Native.PostMessage(h, TrayIcon.ShowSettingsMessage, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                var app = new App(autostart);
                app.Run();
                GC.KeepAlive(mutex);
            }
            return 0;
        }
    }

    internal sealed class App : Application
    {
        private readonly bool _autostart;
        public static App Instance { get; private set; }

        /// <summary>当前生效的配置（设置窗口实时修改它）</summary>
        public Config Live;
        /// <summary>打开设置窗口时的配置快照，用于“取消”撤销；设置窗口关闭时为 null</summary>
        public Config Snapshot;
        public PetController Pet;
        private TrayIcon _tray;
        private SettingsWindow _settings;
        private DispatcherTimer _fullscreenTimer;
        private ContextMenu _menu;
        private MenuItem _miPass;

        public App(bool autostart)
        {
            _autostart = autostart;
            Instance = this;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // 界面很简单，用软件渲染即可；硬件渲染会让显卡驱动额外占用上百 MB 内存
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            DispatcherUnhandledException += (s, e) => { ReportError(e.Exception); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ReportError(e.ExceptionObject as Exception);
            LoadTheme(this);
        }

        public static void LoadTheme(Application app)
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/CosmicDeskPet;component/Theme.xaml", UriKind.Absolute)
            });
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
#if SELFTEST
            if (SelfTest.Dir != null)
            {
                SelfTest.Execute(this);
                IsExiting = true;
                if (Pet != null) Pet.Dispose();
                Shutdown();
                return;
            }
#endif

            // 配置：首次启动（配置文件不存在）时，程序目录有 pet.gif 就默认用它
            bool first = !Config.Exists();
            Live = first ? new Config() : Config.Load();
            if (first)
            {
                Live.Source = Config.FindPetGif() != null ? ImageSource.PetGif : ImageSource.Custom;
                Live.Save();
            }

            Pet = new PetController(Live);
            Pet.RequestSettings += ShowSettings;
            Pet.UserGeometryChanged += OnPetGeometryChanged;
            Pet.ImageChanged += OnPetImageChanged;
            Pet.ApplyConfig();

            _tray = new TrayIcon();
            _tray.LeftDoubleClick += ShowSettings;
            _tray.RightClick += ShowTrayMenu;
            _tray.ShowSettingsRequested += ShowSettings;
            _tray.DisplayChanged += () => Pet.OnDisplayChanged();

            _fullscreenTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _fullscreenTimer.Tick += (s, a) => Pet.SetFullscreenHidden(FullscreenDetector.IsFullscreenOn(Pet.MonitorHandle));
            _fullscreenTimer.Start();

            // 开机自启动且图片可用时直接待在托盘，否则打开设置窗口
            if (!_autostart || Live.ResolveImagePath() == null) ShowSettings();
        }

        // ---------------------------------------------------------------------

        public void ShowSettings()
        {
            if (_settings == null) _settings = new SettingsWindow();
            if (_settings.IsVisible)
            {
                if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
                _settings.Activate();
                return;
            }
            Snapshot = Live.Clone();
            _settings.LoadFromConfig();
            _settings.Show();
            _settings.Activate();
        }

        /// <summary>保存配置：设置窗口打开时保存快照（未确认的改动不写入），否则保存当前配置</summary>
        public void Persist()
        {
            (Snapshot ?? Live).Save();
        }

        private void OnPetGeometryChanged()
        {
            // 拖动和拉伸属于设置窗口以外的改动：同步到快照，立即保存，取消时不撤销
            if (Snapshot != null)
            {
                Snapshot.PosX = Live.PosX; Snapshot.PosY = Live.PosY; Snapshot.HasPosition = Live.HasPosition;
                Snapshot.ScaleValue = Live.ScaleValue; Snapshot.Monitor = Live.Monitor;
            }
            Persist();
            if (_settings != null && _settings.IsVisible) _settings.RefreshGeometry();
        }

        private void OnPetImageChanged()
        {
            if (_settings != null && _settings.IsVisible) _settings.OnImageChanged();
            else if (Pet.State == ImageState.Error) ShowSettings();
        }

        public void TogglePassThrough()
        {
            Pet.SetPassThrough(!Live.PassThrough);
            if (Snapshot != null) Snapshot.PassThrough = Live.PassThrough;
            Persist();
            if (_settings != null && _settings.IsVisible) _settings.RefreshPassThrough();
        }

        private void ShowTrayMenu()
        {
            if (_menu == null)
            {
                _menu = new ContextMenu { Placement = PlacementMode.MousePoint };
                var miSettings = new MenuItem { Header = "设置" };
                miSettings.Click += (s, e) => ShowSettings();
                _miPass = new MenuItem();
                _miPass.Click += (s, e) => TogglePassThrough();
                var miAbout = new MenuItem { Header = "关于" };
                miAbout.Click += (s, e) => MessageDialog.ShowAbout();
                var miExit = new MenuItem { Header = "退出" };
                miExit.Click += (s, e) => ExitApp();
                _menu.Items.Add(miSettings);
                _menu.Items.Add(_miPass);
                _menu.Items.Add(new Separator());
                _menu.Items.Add(miAbout);
                _menu.Items.Add(miExit);
                _menuWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
                _menuWatch.Tick += OnMenuWatch;
                _menu.Opened += (s, e) => { _menuButtonsDown = AnyButtonDown(); _menuWatch.Start(); };
                _menu.Closed += (s, e) => _menuWatch.Stop();
            }
            _miPass.Header = Live.PassThrough ? "关闭鼠标穿透" : "开启鼠标穿透";
            // 托盘回调时系统允许本程序切到前台；先切换前台再打开菜单，菜单才能正常捕获鼠标
            Native.SetForegroundWindow(_tray.Handle);
            _menu.IsOpen = false;
            _menu.IsOpen = true;
        }

        private DispatcherTimer _menuWatch;
        private bool _menuButtonsDown;

        private static bool AnyButtonDown()
        {
            return (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;
        }

        /// <summary>兜底：程序不在前台时菜单拿不到鼠标捕获，点击菜单外部时手动关闭</summary>
        private void OnMenuWatch(object sender, EventArgs e)
        {
            bool down = AnyButtonDown();
            if (down && !_menuButtonsDown)
            {
                var src = PresentationSource.FromVisual(_menu) as HwndSource;
                Native.POINT p; Native.RECT r;
                if (src != null && Native.GetCursorPos(out p) && Native.GetWindowRect(src.Handle, out r))
                {
                    if (p.X < r.Left || p.X >= r.Right || p.Y < r.Top || p.Y >= r.Bottom) _menu.IsOpen = false;
                }
            }
            _menuButtonsDown = down;
        }

        public bool IsExiting { get; private set; }

        public void ExitApp()
        {
            IsExiting = true;
            try
            {
                if (_fullscreenTimer != null) _fullscreenTimer.Stop();
                if (_tray != null) _tray.Dispose();
                if (Pet != null) Pet.Dispose();
            }
            catch { }
            Shutdown();
        }

        // ---------------------------------------------------------------------

        private static readonly object _logLock = new object();

        [System.Diagnostics.Conditional("SELFTEST")]
        public static void Trace(string s)
        {
            try { File.AppendAllText(Path.Combine(Config.Dir, "trace.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine); } catch { }
        }

        public static void ReportError(Exception ex)
        {
            if (ex == null) return;
            try
            {
                lock (_logLock)
                {
                    Directory.CreateDirectory(Config.Dir);
                    var file = Path.Combine(Config.Dir, "error.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024) File.Delete(file);
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + Environment.NewLine + Environment.NewLine,
                        System.Text.Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
