// 托盘图标：Shell_NotifyIcon + 隐藏的顶层消息窗口（同时接收显示变化、二次启动通知）
// 作者：HenryWu
using System;
using System.Runtime.InteropServices;

namespace CosmicDeskPet
{
    internal sealed class TrayIcon : IDisposable
    {
        public const string WindowClass = "CosmicDeskPetTrayWindow";
        private const uint CallbackMessage = Native.WM_APP + 1;
        private const uint SPI_SETWORKAREA = 0x002F;

        private static Native.WndProc _procKeep;
        private static TrayIcon _instance;
        private readonly uint _taskbarCreated;
        public static readonly uint ShowSettingsMessage = Native.RegisterWindowMessage("CosmicDeskPet.ShowSettings");

        public IntPtr Handle { get; private set; }
        private IntPtr _hIcon;
        private bool _added;

        public event Action LeftDoubleClick;
        public event Action RightClick;
        public event Action DisplayChanged;
        public event Action ShowSettingsRequested;

        public TrayIcon()
        {
            _instance = this;
            _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
            var hInst = Native.GetModuleHandle(null);
            if (_procKeep == null)
            {
                _procKeep = StaticWndProc;
                var wc = new Native.WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_procKeep),
                    hInstance = hInst,
                    lpszClassName = WindowClass
                };
                Native.RegisterClassEx(ref wc);
            }
            // 普通的隐藏顶层窗口（不是 HWND_MESSAGE），这样才能收到 TaskbarCreated 和显示变化广播
            Handle = Native.CreateWindowEx(Native.WS_EX_TOOLWINDOW, WindowClass, "宇宙桌宠", Native.WS_POPUP,
                0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            _hIcon = LoadAppIcon(Native.GetSystemMetrics(Native.SM_CXSMICON), Native.GetSystemMetrics(Native.SM_CYSMICON));
            Add();
        }

        /// <summary>从 exe 自身的图标资源加载指定尺寸的图标</summary>
        public static IntPtr LoadAppIcon(int cx, int cy)
        {
            var hInst = Native.GetModuleHandle(null);
            IntPtr h;
            // C# 编译器把 ApplicationIcon 写成 ID 为 32512 的图标组
            if (Native.LoadIconWithScaleDown(hInst, new IntPtr(32512), cx, cy, out h) == 0 && h != IntPtr.Zero) return h;
            IntPtr[] large = new IntPtr[1], small = new IntPtr[1];
            ExtractIconEx(System.Reflection.Assembly.GetExecutingAssembly().Location, 0, large, small, 1);
            if (small[0] != IntPtr.Zero) { if (large[0] != IntPtr.Zero) Native.DestroyIcon(large[0]); return small[0]; }
            return large[0];
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint n);

        private Native.NOTIFYICONDATA Data()
        {
            return new Native.NOTIFYICONDATA
            {
                cbSize = Marshal.SizeOf(typeof(Native.NOTIFYICONDATA)),
                hWnd = Handle,
                uID = 1,
                uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP,
                uCallbackMessage = CallbackMessage,
                hIcon = _hIcon,
                szTip = "宇宙桌宠",
                szInfo = "", szInfoTitle = ""
            };
        }

        private void Add()
        {
            var d = Data();
            _added = Native.Shell_NotifyIcon(Native.NIM_ADD, ref d);
        }

        private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            var t = _instance;
            if (t != null && t.Handle == hWnd)
            {
                try { t.WndProc(msg, wParam, lParam); }
                catch (Exception ex) { App.ReportError(ex); }
            }
            return Native.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void WndProc(uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == CallbackMessage)
            {
                uint ev = (uint)((long)lParam & 0xFFFF);
                if (ev == Native.WM_LBUTTONDBLCLK) { if (LeftDoubleClick != null) LeftDoubleClick(); }
                else if (ev == Native.WM_RBUTTONUP) { if (RightClick != null) RightClick(); }
            }
            else if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                // 资源管理器重启后重新添加图标
                Add();
            }
            else if (msg == ShowSettingsMessage && ShowSettingsMessage != 0)
            {
                if (ShowSettingsRequested != null) ShowSettingsRequested();
            }
            else if (msg == Native.WM_DISPLAYCHANGE || (msg == Native.WM_SETTINGCHANGE && (uint)(long)wParam == SPI_SETWORKAREA))
            {
                if (DisplayChanged != null) DisplayChanged();
            }
        }

        public void Dispose()
        {
            if (_added)
            {
                var d = Data();
                Native.Shell_NotifyIcon(Native.NIM_DELETE, ref d);
                _added = false;
            }
            if (_hIcon != IntPtr.Zero) { Native.DestroyIcon(_hIcon); _hIcon = IntPtr.Zero; }
            if (Handle != IntPtr.Zero) { Native.DestroyWindow(Handle); Handle = IntPtr.Zero; }
        }
    }

    /// <summary>全屏程序检测</summary>
    internal static class FullscreenDetector
    {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        private static readonly uint _pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>指定显示器上是否有全屏（含无边框全屏）程序在前台</summary>
        public static bool IsFullscreenOn(IntPtr monitor)
        {
            if (monitor == IntPtr.Zero) return false;
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Native.GetShellWindow()) return false;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == _pid) return false;
            var cls = Native.ClassNameOf(fg);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd"
                || cls == "NotifyIconOverflowWindow" || cls == "Windows.UI.Core.CoreWindow" || cls == "XamlExplorerHostIslandWindow")
                return false;
            if (!Native.IsWindowVisible(fg) || Native.IsIconic(fg)) return false;
            if (Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST) != monitor) return false;

            int state;
            try
            {
                if (Native.SHQueryUserNotificationState(out state) == 0 && state == QUNS_RUNNING_D3D_FULL_SCREEN) return true;
            }
            catch { }

            Native.RECT r;
            bool ok = false;
            try { ok = Native.DwmGetWindowAttribute(fg, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(Native.RECT))) == 0; }
            catch { r = new Native.RECT(); }
            if (!ok && !Native.GetWindowRect(fg, out r)) return false;

            var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX)) };
            if (!Native.GetMonitorInfo(monitor, ref mi)) return false;
            var b = mi.rcMonitor;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
        }
    }

    /// <summary>开机自启动（HKCU Run，不需要管理员权限）</summary>
    internal static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "CosmicDeskPet";
        public const string Arg = "--autostart";

        private static string ExePath { get { return System.Reflection.Assembly.GetExecutingAssembly().Location; } }
        private static string Command { get { return "\"" + ExePath + "\" " + Arg; } }

        /// <summary>注册表中的启动项是否指向当前 exe</summary>
        public static bool IsEnabled()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    var v = k == null ? null : k.GetValue(ValueName) as string;
                    if (string.IsNullOrEmpty(v)) return false;
                    return string.Equals(v.Trim(), Command, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static bool Set(bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(ValueName, Command);
                    else if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
                return true;
            }
            catch { return false; }
        }
    }
}
