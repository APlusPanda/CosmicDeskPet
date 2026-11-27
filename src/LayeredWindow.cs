// 自绘分层窗口：用 UpdateLayeredWindow 输出预乘 Alpha 像素，转发鼠标消息
// 作者：HenryWu
using System;
using System.Runtime.InteropServices;

namespace CosmicDeskPet
{
    internal sealed class LayeredWindow : IDisposable
    {
        private const string ClassName = "CosmicDeskPetWindow";
        private static Native.WndProc _procKeep;   // 防止委托被回收
        private static LayeredWindow _instance;

        public IntPtr Handle { get; private set; }
        public int X { get; private set; }
        public int Y { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public bool Visible { get; private set; }

        private IntPtr _memDC, _bitmap, _oldBitmap, _bits;
        private int _dibW, _dibH;
        private bool _tracking;
        private bool _passThrough;

        // 鼠标事件（参数为屏幕物理坐标）
        public event Action<int, int> MouseMove;
        public event Action<int, int> LeftDown;
        public event Action<int, int> LeftUp;
        public event Action<int, int> RightUp;
        public event Action MouseLeave;
        public event Action CaptureLost;
        /// <summary>返回要显示的光标 ID（Native.IDC_*）</summary>
        public Func<int, int, int> QueryCursor;

        public LayeredWindow()
        {
            _instance = this;
            var hInst = Native.GetModuleHandle(null);
            if (_procKeep == null)
            {
                _procKeep = StaticWndProc;
                var wc = new Native.WNDCLASSEX
                {
                    cbSize = Marshal.SizeOf(typeof(Native.WNDCLASSEX)),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_procKeep),
                    hInstance = hInst,
                    hCursor = Native.LoadCursor(IntPtr.Zero, new IntPtr(Native.IDC_ARROW)),
                    lpszClassName = ClassName
                };
                Native.RegisterClassEx(ref wc);
            }
            Handle = Native.CreateWindowEx(
                Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE,
                ClassName, "宇宙桌宠", Native.WS_POPUP, 0, 0, 1, 1,
                IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
        }

        public void SetPassThrough(bool on)
        {
            _passThrough = on;
            long ex = (long)Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE);
            if (on) ex |= Native.WS_EX_TRANSPARENT; else ex &= ~(long)Native.WS_EX_TRANSPARENT;
            Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(ex));
            if (on && Native.GetCapture() == Handle) Native.ReleaseCapture();
        }

        public void Show()
        {
            if (Visible) return;
            Visible = true;
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        public void Hide()
        {
            if (!Visible) return;
            Visible = false;
            if (Native.GetCapture() == Handle) Native.ReleaseCapture();
            Native.ShowWindow(Handle, Native.SW_HIDE);
        }

        /// <summary>取得指定尺寸的像素缓冲区（自上而下，BGRA 预乘），用于填充后调用 Present</summary>
        public IntPtr GetBuffer(int w, int h)
        {
            if (w != _dibW || h != _dibH || _bits == IntPtr.Zero)
            {
                FreeDib();
                var screen = Native.GetDC(IntPtr.Zero);
                _memDC = Native.CreateCompatibleDC(screen);
                var bmi = new Native.BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER)),
                    biWidth = w,
                    biHeight = -h,     // 负数表示自上而下
                    biPlanes = 1,
                    biBitCount = 32
                };
                _bitmap = Native.CreateDIBSection(screen, ref bmi, 0, out _bits, IntPtr.Zero, 0);
                Native.ReleaseDC(IntPtr.Zero, screen);
                _oldBitmap = Native.SelectObject(_memDC, _bitmap);
                _dibW = w; _dibH = h;
            }
            return _bits;
        }

        /// <summary>把缓冲区内容输出到窗口</summary>
        public void Present(int x, int y, int w, int h, byte alpha)
        {
            var pt = new Native.POINT(x, y);
            var size = new Native.SIZE(w, h);
            var src = new Native.POINT(0, 0);
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA
            };
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref pt, ref size, _memDC, ref src, 0, ref blend, Native.ULW_ALPHA);
            X = x; Y = y; Width = w; Height = h;
        }

        /// <summary>只改变整体透明度，不重绘</summary>
        public void SetAlpha(byte alpha)
        {
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = alpha, AlphaFormat = Native.AC_SRC_ALPHA
            };
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, Native.ULW_ALPHA);
        }

        /// <summary>只移动位置，不重绘</summary>
        public void MoveTo(int x, int y)
        {
            if (x == X && y == Y) return;
            Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
            X = x; Y = y;
        }

        public void Capture() { Native.SetCapture(Handle); }
        public void Release() { if (Native.GetCapture() == Handle) Native.ReleaseCapture(); }
        public bool HasCapture { get { return Native.GetCapture() == Handle; } }

        private static IntPtr StaticWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            var w = _instance;
            if (w != null && (w.Handle == hWnd || w.Handle == IntPtr.Zero))
            {
                try
                {
                    IntPtr r;
                    if (w.WndProc(msg, wParam, lParam, out r)) return r;
                }
                catch (Exception ex) { App.ReportError(ex); }
            }
            return Native.DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private bool WndProc(uint msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
        {
            result = IntPtr.Zero;
            switch (msg)
            {
                case Native.WM_MOUSEACTIVATE:
                    result = new IntPtr(Native.MA_NOACTIVATE);
                    return true;
                case Native.WM_SETCURSOR:
                    if (Native.LoWord(lParam) == Native.HTCLIENT && QueryCursor != null)
                    {
                        Native.POINT p; Native.GetCursorPos(out p);
                        int id = QueryCursor(p.X, p.Y);
                        Native.SetCursor(Native.LoadCursor(IntPtr.Zero, new IntPtr(id)));
                        result = new IntPtr(1);
                        return true;
                    }
                    return false;
                case Native.WM_MOUSEMOVE:
                    if (_passThrough) return false;
                    if (!_tracking)
                    {
                        var tme = new Native.TRACKMOUSEEVENT
                        {
                            cbSize = Marshal.SizeOf(typeof(Native.TRACKMOUSEEVENT)),
                            dwFlags = Native.TME_LEAVE, hwndTrack = Handle
                        };
                        _tracking = Native.TrackMouseEvent(ref tme);
                    }
                    if (MouseMove != null) MouseMove(X + Native.LoWord(lParam), Y + Native.HiWord(lParam));
                    return true;
                case Native.WM_MOUSELEAVE:
                    _tracking = false;
                    if (MouseLeave != null) MouseLeave();
                    return true;
                case Native.WM_LBUTTONDOWN:
                    if (LeftDown != null) LeftDown(X + Native.LoWord(lParam), Y + Native.HiWord(lParam));
                    return true;
                case Native.WM_LBUTTONUP:
                    if (LeftUp != null) LeftUp(X + Native.LoWord(lParam), Y + Native.HiWord(lParam));
                    return true;
                case Native.WM_RBUTTONUP:
                    if (RightUp != null) RightUp(X + Native.LoWord(lParam), Y + Native.HiWord(lParam));
                    return true;
                case Native.WM_RBUTTONDOWN:
                    return true;
                case Native.WM_CAPTURECHANGED:
                    if (CaptureLost != null) CaptureLost();
                    return false;
            }
            return false;
        }

        private void FreeDib()
        {
            if (_memDC != IntPtr.Zero)
            {
                Native.SelectObject(_memDC, _oldBitmap);
                Native.DeleteDC(_memDC);
                _memDC = IntPtr.Zero;
            }
            if (_bitmap != IntPtr.Zero) { Native.DeleteObject(_bitmap); _bitmap = IntPtr.Zero; }
            _bits = IntPtr.Zero; _dibW = _dibH = 0;
        }

        public void Dispose()
        {
            FreeDib();
            if (Handle != IntPtr.Zero) { Native.DestroyWindow(Handle); Handle = IntPtr.Zero; }
        }
    }
}
