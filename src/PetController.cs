// 桌宠控制器：尺寸与位置、GIF 播放、渲染、鼠标交互、移动模式、点击效果
// 作者：HenryWu
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CosmicDeskPet
{
    internal enum ImageState { None, Loading, Ready, Error }

    internal sealed class PetController : IDisposable
    {
        public const int MinSide = 50;
        public const int MaxSide = 1024;
        private const double HoverDelay = 0.5;
        private const double LeaveDelay = 3.0;
        private const double AnimDuration = 1.0;

        private readonly Config _cfg;           // 当前生效的配置（与 App.Live 是同一个对象）
        private Config _applied;                // 上一次应用的配置，用于判断哪些项变了
        private readonly LayeredWindow _win;
        private readonly Dispatcher _dispatcher;

        // ---------- 图片 ----------
        private PetImage _image;
        private int _loadToken;
        private string _loadedPath;
        public ImageState State { get; private set; }
        public string LastError { get; private set; }
        public bool IsAnimated { get { return _image != null && _image.Animated; } }
        public string LoadedPath { get { return _loadedPath; } }

        // ---------- 播放 ----------
        private int _frameIndex;
        private PetFrame _streamFrame;          // 流式模式下的当前帧
        private double _frameAcc;               // 当前帧已播放的时间（毫秒，已乘播放速度）
        private readonly Stopwatch _frameClock = new Stopwatch();
        private readonly DispatcherTimer _frameTimer;
        private double _boostUntil;             // “加速一下”结束时刻（秒，基于 _clock）

        // ---------- 显示缓存（已缩放、已翻转，尺寸 = 显示尺寸） ----------
        private byte[][] _disp;
        private int _dispW, _dispH;
        private bool _dispMirror;
        private long _dispBytes;

        // ---------- 几何 ----------
        private List<MonitorInfo> _monitors = new List<MonitorInfo>();
        private MonitorInfo _mon;
        private double _defW, _defH;            // 默认尺寸（滑块中间值对应的尺寸）
        private double _sMin = 1, _sMax = 1;    // 相对默认尺寸的最小、最大缩放
        private int _w, _h;                     // 当前显示尺寸
        private double _x, _y;                  // 当前左上角（物理像素）

        // ---------- 计时 ----------
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly DispatcherTimer _motionTimer;
        private double _lastTick;

        // ---------- 点击效果 ----------
        private ClickEffect _anim = ClickEffect.None;
        private double _animStart;

        // ---------- 左右移动 ----------
        private int _lrDir;                     // -1 向左，+1 向右
        private double _lrMin, _lrMax;          // 移动范围（左上角 X）
        private int _lrStartDir;                // 开始移动时的方向，触边翻转以它为基准
        private bool _lrReady;

        // ---------- 跟随鼠标 ----------
        private double _vx, _vy;
        private bool _followRight;              // 正在向右移动（图像水平翻转）

        // ---------- 鼠标交互 ----------
        private bool _overlay;
        private double _hoverStart = -1, _leaveStart = -1;
        private readonly DispatcherTimer _uiTimer;  // 悬停/离开计时
        private enum Drag { None, Pending, Move, Resize }
        private Drag _drag;
        private int _edgeX, _edgeY;             // 拉伸的边：-1 左/上，+1 右/下，0 无
        private Native.POINT _downPt;
        private double _downX, _downY;
        private int _downW, _downH;

        // ---------- 可见性 ----------
        private bool _fullscreenHidden;
        private bool _lastContentValid;
        private int _lastWinW, _lastWinH, _lastOffX, _lastOffY;

        // ---------- WPF 渲染 ----------
        private RenderTargetBitmap _rtb;
        private readonly DrawingVisual _visual = new DrawingVisual();
        private BitmapSource _srcBitmap;        // 当前帧的 BitmapSource（缓存帧尺寸）
        private object _srcBitmapKey;

        // ---------- 事件 ----------
        public event Action RequestSettings;
        /// <summary>拖动或拉伸结束（位置或尺寸已写入配置）</summary>
        public event Action UserGeometryChanged;
        /// <summary>图片加载状态变化</summary>
        public event Action ImageChanged;

        public PetController(Config cfg)
        {
            _cfg = cfg;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _win = new LayeredWindow();
            _win.MouseMove += OnMouseMove;
            _win.LeftDown += OnLeftDown;
            _win.LeftUp += OnLeftUp;
            _win.RightUp += (x, y) => { if (_drag == Drag.None && RequestSettings != null) RequestSettings(); };
            _win.MouseLeave += OnMouseLeave;
            _win.CaptureLost += OnCaptureLost;
            _win.QueryCursor = CursorAt;

            RenderOptions.SetBitmapScalingMode(_visual, BitmapScalingMode.HighQuality);
            RenderOptions.SetEdgeMode(_visual, EdgeMode.Unspecified);

            _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
            _frameTimer.Tick += OnFrameTick;
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _motionTimer.Tick += OnMotionTick;
            _uiTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += OnUiTick;

            _monitors = Monitors.All();
            _win.SetPassThrough(_cfg.PassThrough);
        }

        private double Now { get { return _clock.Elapsed.TotalSeconds; } }

        // =====================================================================
        // 配置应用
        // =====================================================================

        /// <summary>按当前配置刷新桌宠（设置窗口每次改动后调用）</summary>
        public void ApplyConfig()
        {
            var old = _applied;
            _applied = _cfg.Clone();
            EnsureMonitor();

            if (old == null || old.PassThrough != _cfg.PassThrough) SetPassThroughInternal(_cfg.PassThrough);

            // 图片
            string path = _cfg.ResolveImagePath();
            if (path == null)
            {
                _loadToken++;
                _image = null; _loadedPath = null;
                State = ImageState.None; LastError = null;
                ClearDisplayCache();
                UpdateTimers();
                UpdateVisibility();
                RaiseImageChanged();
                return;
            }
            if (!string.Equals(path, _loadedPath, StringComparison.OrdinalIgnoreCase) || State == ImageState.None)
            {
                LoadImage(path);
                if (_image == null) { UpdateVisibility(); return; }
            }

            bool geometry = old == null || old.ScaleValue != _cfg.ScaleValue || old.Monitor != _cfg.Monitor
                || old.HasPosition != _cfg.HasPosition || old.PosX != _cfg.PosX || old.PosY != _cfg.PosY;
            if (geometry) UpdateGeometry(old != null && old.ScaleValue != _cfg.ScaleValue && old.Monitor == _cfg.Monitor);

            if (old == null || old.Move != _cfg.Move || old.MoveRange != _cfg.MoveRange || geometry)
            {
                if (old != null && old.Move != _cfg.Move) OnMoveModeChanged(old.Move);
                _lrReady = false;
            }
            if (old == null || old.Mirror != _cfg.Mirror || old.EdgeFlip != _cfg.EdgeFlip) _lastContentValid = false;
            if (old == null || old.Speed != _cfg.Speed) RescheduleFrame();

            UpdateTimers();
            UpdateVisibility();
            Present(true);
        }

        private void OnMoveModeChanged(MoveMode oldMode)
        {
            _vx = _vy = 0;
            _followRight = false;
            // 切换移动模式时回到锚点（开启移动模式之前的位置）
            _x = _cfg.PosX; _y = _cfg.PosY;
            _lastContentValid = false;
        }

        public void SetPassThrough(bool on)
        {
            _cfg.PassThrough = on;
            if (_applied != null) _applied.PassThrough = on;
            SetPassThroughInternal(on);
        }

        private void SetPassThroughInternal(bool on)
        {
            _win.SetPassThrough(on);
            if (on)
            {
                _drag = Drag.None;
                _hoverStart = _leaveStart = -1;
                if (_overlay) { _overlay = false; _lastContentValid = false; Present(true); }
                _uiTimer.Stop();
            }
        }

        public void SetFullscreenHidden(bool hidden)
        {
            if (_fullscreenHidden == hidden) return;
            _fullscreenHidden = hidden;
            UpdateVisibility();
            UpdateTimers();
            if (!hidden) Present(true);
        }

        public IntPtr MonitorHandle { get { return _mon != null ? _mon.Handle : IntPtr.Zero; } }
        public int MonitorCount { get { return _monitors.Count; } }
        public int DisplayWidth { get { return _w; } }
        public int DisplayHeight { get { return _h; } }

        /// <summary>切换到下一台显示器，放在右下角</summary>
        public void SwitchMonitor()
        {
            _monitors = Monitors.All();
            if (_monitors.Count < 2) return;
            int i = _mon == null ? -1 : _monitors.FindIndex(m => m.Device == _mon.Device);
            var next = _monitors[(i + 1) % _monitors.Count];
            _cfg.Monitor = next.Device;
            _cfg.HasPosition = false;
            ApplyConfig();
        }

        /// <summary>显示设置变化（分辨率、显示器插拔、任务栏）</summary>
        public void OnDisplayChanged()
        {
            _monitors = Monitors.All();
            _applied = null;    // 强制全部重新计算
            ApplyConfig();
        }

        /// <summary>位置微调（设置窗口调用），dx/dy 为物理像素</summary>
        public void Nudge(double dx, double dy)
        {
            if (_mon == null || _image == null) return;
            // 微调的是锚点；跟随鼠标模式下桌宠位置由鼠标决定，微调结果在关闭跟随后生效
            double nx = _cfg.PosX + dx, ny = _cfg.PosY + dy;
            Clamp(ref nx, ref ny, _w, _h);
            _cfg.PosX = (int)Math.Round(nx); _cfg.PosY = (int)Math.Round(ny);
            _cfg.HasPosition = true;
            ApplyConfig();
        }

        // =====================================================================
        // 图片加载
        // =====================================================================

        private void LoadImage(string path)
        {
            int token = ++_loadToken;
            _loadedPath = path;
            State = ImageState.Loading;
            LastError = null;
            RaiseImageChanged();
            PetImage.LoadAsync(path, _dispatcher, () => token == _loadToken,
                img => SetImage(img),
                img => { SetImage(img); State = ImageState.Ready; RaiseImageChanged(); },
                err =>
                {
                    State = ImageState.Error;
                    LastError = err;
                    RaiseImageChanged();
                });
        }

        private void SetImage(PetImage img)
        {
            bool sizeChanged = _image == null || _image.SourceWidth != img.SourceWidth || _image.SourceHeight != img.SourceHeight;
            bool same = _image != null && _image.Path == img.Path && _image.SourceWidth == img.SourceWidth;
            _image = img;
            if (!same || img.Complete == false) { _frameIndex = 0; _frameAcc = 0; }
            if (_frameIndex >= img.FrameCount) _frameIndex = 0;
            _streamFrame = img.Stream != null ? img.Frames[0] : null;
            if (img.Stream != null)
            {
                // 流式模式第一帧已由预览给出，合成器从第二帧开始
                img.Stream.Next(img.CacheWidth, img.CacheHeight);
                _frameIndex = 0;
            }
            ClearDisplayCache();
            _srcBitmapKey = null;
            if (sizeChanged || _w == 0) UpdateGeometry(false);
            _lrReady = false;
            _frameClock.Restart();
            UpdateTimers();
            UpdateVisibility();
            Present(true);
        }

        private void RaiseImageChanged() { if (ImageChanged != null) ImageChanged(); }

        // =====================================================================
        // 尺寸与位置
        // =====================================================================

        /// <summary>确定桌宠所在显示器；配置中的显示器不存在时回到主屏右下角</summary>
        private void EnsureMonitor()
        {
            if (_monitors.Count == 0) _monitors = Monitors.All();
            var mon = Monitors.Find(_monitors, _cfg.Monitor);
            if (mon == null)
            {
                mon = Monitors.Primary(_monitors);
                if (mon == null) return;
                if (!string.IsNullOrEmpty(_cfg.Monitor)) _cfg.HasPosition = false;
                _cfg.Monitor = mon.Device;
                if (_applied != null) { _applied.Monitor = _cfg.Monitor; _applied.HasPosition = _cfg.HasPosition; }
            }
            _mon = mon;
        }

        /// <summary>当前显示器序号（从 0 开始）</summary>
        public int MonitorIndex
        {
            get { return _mon == null ? 0 : Math.Max(0, _monitors.FindIndex(m => m.Device == _mon.Device)); }
        }

        private void UpdateGeometry(bool keepCorner)
        {
            EnsureMonitor();
            if (_mon == null || _image == null) return;

            int oldW = _w, oldH = _h;
            ComputeDefault();
            double s = ScaleFromValue(_cfg.ScaleValue);
            _w = Math.Max(1, (int)Math.Round(_defW * s));
            _h = Math.Max(1, (int)Math.Round(_defH * s));

            var wa = _mon.Work;
            double x, y;
            if (!_cfg.HasPosition)
            {
                x = wa.Right - _w; y = wa.Bottom - _h;
            }
            else
            {
                x = _cfg.PosX; y = _cfg.PosY;
                if (x < wa.Left || x >= wa.Right || y < wa.Top || y >= wa.Bottom)
                {
                    // 位置异常：回到右下角
                    x = wa.Right - _w; y = wa.Bottom - _h;
                }
                else if (keepCorner && oldW > 0)
                {
                    // 尺寸改变时，保持靠近工作区角落的那一侧不动
                    double cx = x + oldW / 2.0, cy = y + oldH / 2.0;
                    if (cx > wa.Left + wa.Width / 2.0) x = x + oldW - _w;
                    if (cy > wa.Top + wa.Height / 2.0) y = y + oldH - _h;
                }
            }
            Clamp(ref x, ref y, _w, _h);
            _cfg.PosX = (int)Math.Round(x); _cfg.PosY = (int)Math.Round(y);
            _cfg.HasPosition = true;
            if (_applied != null)
            {
                _applied.PosX = _cfg.PosX; _applied.PosY = _cfg.PosY;
                _applied.HasPosition = true; _applied.Monitor = _cfg.Monitor;
            }
            if (_cfg.Move != MoveMode.FollowMouse || oldW == 0) { _x = _cfg.PosX; _y = _cfg.PosY; }
            else Clamp(ref _x, ref _y, _w, _h);
            _lrReady = false;
            _lastContentValid = false;
        }

        private void ComputeDefault()
        {
            var wa = _mon.Work;
            double maxW = Math.Min(MaxSide, wa.Width), maxH = Math.Min(MaxSide, wa.Height);
            double w = Math.Max(1, _image.SourceWidth), h = Math.Max(1, _image.SourceHeight);
            double s0 = 1;
            if (w > maxW || h > maxH) s0 = Math.Min(maxW / w, maxH / h);
            else if (w < MinSide || h < MinSide)
            {
                s0 = Math.Max(MinSide / w, MinSide / h);
                if (w * s0 > maxW || h * s0 > maxH) s0 = Math.Min(maxW / w, maxH / h);   // 优先满足上限
            }
            _defW = w * s0; _defH = h * s0;
            _sMax = Math.Max(1, Math.Min(maxW / _defW, maxH / _defH));
            _sMin = Math.Min(1, Math.Max(MinSide / _defW, MinSide / _defH));
        }

        private double ScaleFromValue(double v)
        {
            if (v < 100) return Math.Pow(_sMin, (100 - v) / 100.0);
            if (v > 100) return Math.Pow(_sMax, (v - 100) / 100.0);
            return 1;
        }

        private double ValueFromScale(double s)
        {
            if (s < 1)
            {
                double l = Math.Log(_sMin);
                return Math.Abs(l) < 1e-9 ? 100 : Math.Max(0, 100 - 100 * Math.Log(s) / l);
            }
            if (s > 1)
            {
                double l = Math.Log(_sMax);
                return Math.Abs(l) < 1e-9 ? 100 : Math.Min(200, 100 + 100 * Math.Log(s) / l);
            }
            return 100;
        }

        /// <summary>给定滑块值时的显示尺寸（设置窗口显示用）</summary>
        public void SizeForValue(double v, out int w, out int h)
        {
            if (_image == null || _mon == null) { w = h = 0; return; }
            double s = ScaleFromValue(v);
            w = Math.Max(1, (int)Math.Round(_defW * s));
            h = Math.Max(1, (int)Math.Round(_defH * s));
        }

        private void Clamp(ref double x, ref double y, int w, int h)
        {
            if (_mon == null) return;
            var wa = _mon.Work;
            x = Math.Max(wa.Left, Math.Min(x, wa.Right - w));
            y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - h));
        }

        // =====================================================================
        // 计时器
        // =====================================================================

        private bool Active { get { return _image != null && _mon != null && !_fullscreenHidden; } }

        private void UpdateVisibility()
        {
            if (Active) _win.Show(); else _win.Hide();
        }

        private void UpdateTimers()
        {
            bool playing = Active && _image.Animated && _image.Complete && _image.FrameCount > 1;
            if (playing) { if (!_frameTimer.IsEnabled) { _frameClock.Restart(); _frameTimer.Start(); } }
            else _frameTimer.Stop();

            bool motion = Active && (_cfg.Move != MoveMode.None || _anim != ClickEffect.None);
            if (motion) { if (!_motionTimer.IsEnabled) { _lastTick = Now; _motionTimer.Start(); } }
            else _motionTimer.Stop();
        }

        private double SpeedFactor
        {
            get { return _cfg.Speed * (Now < _boostUntil ? 2 : 1); }
        }

        private void RescheduleFrame()
        {
            if (!_frameTimer.IsEnabled || _image == null || _image.Delays == null) return;
            double remain = (_image.Delays[_frameIndex] - _frameAcc) / SpeedFactor;
            _frameTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(10, Math.Min(10000, remain)));
        }

        private void OnFrameTick(object sender, EventArgs e)
        {
            if (_image == null || _image.Delays == null) { _frameTimer.Stop(); return; }
            double elapsed = _frameClock.Elapsed.TotalMilliseconds;
            _frameClock.Restart();
            _frameAcc += Math.Min(elapsed, 2000) * SpeedFactor;
            bool changed = false;
            int guard = 0;
            while (_frameAcc >= _image.Delays[_frameIndex] && guard++ < 1000)
            {
                _frameAcc -= _image.Delays[_frameIndex];
                _frameIndex = (_frameIndex + 1) % _image.FrameCount;
                if (_image.Stream != null) _streamFrame = _image.Stream.Next(_image.CacheWidth, _image.CacheHeight);
                changed = true;
            }
            if (changed) { _lastContentValid = false; Present(true); }
            RescheduleFrame();
        }

        private void OnMotionTick(object sender, EventArgs e)
        {
            double now = Now;
            double dt = Math.Min(0.1, Math.Max(0, now - _lastTick));
            _lastTick = now;
            bool content = false;

            if (_anim != ClickEffect.None)
            {
                content = _anim == ClickEffect.Flip || _anim == ClickEffect.ZoomUp;
                if (now - _animStart >= AnimDuration)
                {
                    _anim = ClickEffect.None;
                    content = true;
                }
            }

            if (_drag != Drag.Move && _drag != Drag.Resize)
            {
                if (_cfg.Move == MoveMode.LeftRight) content |= StepLeftRight(dt);
                else if (_cfg.Move == MoveMode.FollowMouse) content |= StepFollow(dt);
            }

            if (content) _lastContentValid = false;
            Present(content);
            UpdateTimers();
        }

        // =====================================================================
        // 移动模式
        // =====================================================================

        private void InitLeftRight()
        {
            var wa = _mon.Work;
            double ax = _cfg.PosX;
            double center = ax + _w / 2.0, mid = wa.Left + wa.Width / 2.0;
            _lrDir = center >= mid ? -1 : 1;
            _lrStartDir = _lrDir;
            double span = _cfg.MoveRange / 100.0 * Math.Max(0, wa.Width - _w);
            if (_lrDir < 0) { _lrMax = ax; _lrMin = Math.Max(wa.Left, ax - span); }
            else { _lrMin = ax; _lrMax = Math.Min(wa.Right - _w, ax + span); }
            _x = ax; _y = _cfg.PosY;
            _lrReady = true;
        }

        /// <summary>返回朝向是否改变（需要重绘）</summary>
        private bool StepLeftRight(double dt)
        {
            if (!_lrReady) { InitLeftRight(); return true; }
            if (_lrMax - _lrMin < 0.5) return false;
            double speed = _cfg.MoveSpeed / 100.0 * _mon.Work.Width / 2.0;
            double nx = _x + _lrDir * speed * dt;
            bool flipped = false;
            if (nx <= _lrMin) { nx = _lrMin; _lrDir = 1; flipped = true; }
            else if (nx >= _lrMax) { nx = _lrMax; _lrDir = -1; flipped = true; }
            _x = nx;
            return flipped && _cfg.EdgeFlip;
        }

        /// <summary>返回朝向是否改变（需要重绘）</summary>
        private bool StepFollow(double dt)
        {
            bool wasRight = _followRight;
            StepFollowMove(dt);
            // 向右移动时水平翻转，向左移动或停下时恢复（带阈值，避免抖动）
            const double threshold = 30;
            if (_vx == 0 && _vy == 0) _followRight = false;
            else if (_vx > threshold) _followRight = true;
            else if (_vx < -threshold) _followRight = false;
            return wasRight != _followRight;
        }

        private void StepFollowMove(double dt)
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return;
            double tx = p.X + 32, ty = p.Y + 32;
            Clamp(ref tx, ref ty, _w, _h);
            double dx = tx - _x, dy = ty - _y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double maxSpeed = _cfg.FollowSpeed / 100.0 * 1000.0;
            if (dist < 0.5 && Math.Abs(_vx) + Math.Abs(_vy) < 5) { _x = tx; _y = ty; _vx = _vy = 0; return; }

            // 目标速度随距离减小（减速），并限制加速度（加速），得到平滑的起停
            double want = Math.Min(maxSpeed, dist * 6.0);
            double wvx = dist > 0 ? dx / dist * want : 0, wvy = dist > 0 ? dy / dist * want : 0;
            double accel = maxSpeed * 4.0 * dt;
            double ax = wvx - _vx, ay = wvy - _vy;
            double al = Math.Sqrt(ax * ax + ay * ay);
            if (al > accel) { ax = ax / al * accel; ay = ay / al * accel; }
            _vx += ax; _vy += ay;
            double nx = _x + _vx * dt, ny = _y + _vy * dt;
            Clamp(ref nx, ref ny, _w, _h);
            if (nx == _x) _vx = 0;
            if (ny == _y) _vy = 0;
            _x = nx; _y = ny;
        }

        private bool Mirrored
        {
            get
            {
                bool turned = false;
                if (_cfg.Move == MoveMode.LeftRight) turned = _cfg.EdgeFlip && _lrReady && _lrDir != _lrStartDir;
                else if (_cfg.Move == MoveMode.FollowMouse) turned = _followRight;
                return _cfg.Mirror ^ turned;
            }
        }

        // =====================================================================
        // 点击效果
        // =====================================================================

        private void TriggerClick()
        {
            if (_anim != ClickEffect.None) return;
            switch (_cfg.Click)
            {
                case ClickEffect.None: return;
                case ClickEffect.SpeedUp:
                    _boostUntil = Now + AnimDuration;
                    RescheduleFrame();
                    return;
                default:
                    _anim = _cfg.Click;
                    _animStart = Now;
                    _lastTick = Now;
                    UpdateTimers();
                    return;
            }
        }

        // =====================================================================
        // 渲染
        // =====================================================================

        private int Margin { get { return (int)Math.Round(10 * (_mon != null ? _mon.Scale : 1)); } }

        /// <summary>计算窗口相对于桌宠左上角的偏移和窗口尺寸</summary>
        private void Layout(out int offX, out int offY, out int winW, out int winH, out bool complex)
        {
            double t = _anim != ClickEffect.None ? Math.Min(1, (Now - _animStart) / AnimDuration) : 0;
            double l = 0, tp = 0, r = _w, b = _h;
            complex = false;
            if (_anim == ClickEffect.Jump)
            {
                double off = JumpOffset(t);
                tp += off; b += off;
            }
            else if (_anim == ClickEffect.Flip)
            {
                double d = Math.Ceiling(Math.Sqrt((double)_w * _w + (double)_h * _h)) + 2;
                double cx = _w / 2.0, cy = _h / 2.0;
                l = cx - d / 2; r = cx + d / 2; tp = cy - d / 2; b = cy + d / 2;
                complex = true;
            }
            else if (_anim == ClickEffect.ZoomUp)
            {
                double cx = _w / 2.0;
                l = cx - _w; r = cx + _w; tp = _h - 2.0 * _h; b = _h;   // 按最大 200% 预留，避免每帧改变窗口大小
                complex = true;
            }
            bool overlay = _overlay && _anim != ClickEffect.Flip && _anim != ClickEffect.ZoomUp;
            if (overlay)
            {
                int m = Margin;
                l -= m; tp -= m; r += m; b += m;
                complex = true;
            }
            offX = (int)Math.Floor(l); offY = (int)Math.Floor(tp);
            winW = Math.Max(1, (int)Math.Ceiling(r) - offX);
            winH = Math.Max(1, (int)Math.Ceiling(b) - offY);
        }

        /// <summary>输出到窗口。content=false 且布局未变时只移动窗口</summary>
        private void Present(bool content)
        {
            if (!Active || _w <= 0) return;
            int offX, offY, winW, winH; bool complex;
            Layout(out offX, out offY, out winW, out winH, out complex);
            int wx = (int)Math.Round(_x) + offX, wy = (int)Math.Round(_y) + offY;
            byte alpha = (byte)Math.Max(1, Math.Min(255, Math.Round(_cfg.Opacity * 2.55)));

            // 简单模式下窗口内容与偏移无关，只要尺寸不变就只需移动窗口
            bool sameLayout = _lastContentValid && winW == _lastWinW && winH == _lastWinH
                && (!complex || (offX == _lastOffX && offY == _lastOffY)) && complex == _lastComplex;
            if (!content && sameLayout && _lastAlpha == alpha)
            {
                _win.MoveTo(wx, wy);
                return;
            }

            IntPtr buf = _win.GetBuffer(winW, winH);
            if (!complex) DrawSimple(buf, winW, winH);
            else DrawComplex(buf, winW, winH, offX, offY);
            _win.Present(wx, wy, winW, winH, alpha);
            _lastContentValid = true;
            _lastWinW = winW; _lastWinH = winH; _lastOffX = offX; _lastOffY = offY; _lastAlpha = alpha; _lastComplex = complex;
        }
        private byte _lastAlpha;
        private bool _lastComplex;

        /// <summary>跳跃的垂直偏移（整数像素，抛物线：上升减速、下落加速）</summary>
        private double JumpOffset(double t) { return Math.Round(-_h * 4 * t * (1 - t)); }

        private PetFrame CurrentSourceFrame
        {
            get
            {
                if (_image == null) return null;
                if (_image.Stream != null && _streamFrame != null) return _streamFrame;
                if (_image.Frames.Count == 0) return null;
                return _image.Frames[Math.Min(_frameIndex, _image.Frames.Count - 1)];
            }
        }

        private void ClearDisplayCache()
        {
            _disp = null; _dispBytes = 0; _dispW = _dispH = 0;
        }

        /// <summary>普通显示：直接输出缩放好的显示帧（有缓存时只是一次内存复制）</summary>
        private void DrawSimple(IntPtr buf, int w, int h)
        {
            var src = CurrentSourceFrame;
            if (src == null) return;
            bool mirror = Mirrored;
            int n = _image.Stream != null ? 0 : _image.Frames.Count;
            if (_disp == null || _dispW != w || _dispH != h || _dispMirror != mirror || _disp.Length != n)
            {
                _disp = new byte[n][];
                _dispW = w; _dispH = h; _dispMirror = mirror; _dispBytes = 0;
            }
            int idx = Math.Min(_frameIndex, Math.Max(0, n - 1));
            byte[] px = n > 0 ? _disp[idx] : null;
            if (px == null)
            {
                if (src.Width == w && src.Height == h && !mirror) px = src.Pixels;
                else px = RenderScaled(src, w, h, mirror);
                long size = (long)w * h * 4;
                if (n > 0 && _image.CacheBytes + _dispBytes + size <= PetImage.MemoryLimit)
                {
                    _disp[idx] = px; _dispBytes += size;
                }
            }
            Marshal.Copy(px, 0, buf, Math.Min(px.Length, w * h * 4));
        }

        private BitmapSource SourceBitmap(PetFrame f)
        {
            if (!ReferenceEquals(_srcBitmapKey, f))
            {
                var bs = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Pbgra32, null, f.Pixels, f.Width * 4);
                bs.Freeze();
                _srcBitmap = bs; _srcBitmapKey = f;
            }
            return _srcBitmap;
        }

        private RenderTargetBitmap Target(int w, int h)
        {
            if (_rtb == null || _rtb.PixelWidth != w || _rtb.PixelHeight != h)
                _rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            else _rtb.Clear();
            return _rtb;
        }

        private byte[] RenderScaled(PetFrame src, int w, int h, bool mirror)
        {
            using (var dc = _visual.RenderOpen())
            {
                if (mirror) dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, w, 0));
                dc.DrawImage(SourceBitmap(src), new Rect(0, 0, w, h));
                if (mirror) dc.Pop();
            }
            var rtb = Target(w, h);
            rtb.Render(_visual);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            return px;
        }

        private static readonly Color GlowColor = Color.FromRgb(0xD4, 0xDA, 0x7B);

        /// <summary>带变换或外框的显示：用 WPF 绘制整帧</summary>
        private void DrawComplex(IntPtr buf, int winW, int winH, int offX, int offY)
        {
            var src = CurrentSourceFrame;
            if (src == null) return;
            double t = _anim != ClickEffect.None ? Math.Min(1, (Now - _animStart) / AnimDuration) : 0;
            double px = -offX, py = -offY;   // 桌宠左上角在窗口中的位置
            bool mirror = Mirrored;
            double sc = _mon != null ? _mon.Scale : 1;

            using (var dc = _visual.RenderOpen())
            {
                double jump = _anim == ClickEffect.Jump ? JumpOffset(t) : 0;
                var pet = new Rect(px, py + jump, _w, _h);

                bool overlay = _overlay && _anim != ClickEffect.Flip && _anim != ClickEffect.ZoomUp;
                if (overlay)
                {
                    int m = Margin;
                    var outer = new Rect(pet.X - m, pet.Y - m, pet.Width + 2 * m, pet.Height + 2 * m);
                    double rad = 8 * sc;
                    // 半透明白色背景：让透明像素也能响应鼠标
                    dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)), null, outer, rad, rad);
                    // 发光外框：外圈柔光 + 内圈亮线
                    var ring = new Rect(pet.X - m / 2.0, pet.Y - m / 2.0, pet.Width + m, pet.Height + m);
                    dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x30, GlowColor.R, GlowColor.G, GlowColor.B)), m * 0.9), ring, rad, rad);
                    dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x70, GlowColor.R, GlowColor.G, GlowColor.B)), m * 0.45), ring, rad, rad);
                    dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), Math.Max(1, 1.5 * sc)), ring, rad, rad);
                }

                var mat = Matrix.Identity;
                if (mirror) { mat.Scale(-1, 1); mat.Translate(_w, 0); }
                if (_anim == ClickEffect.Flip)
                {
                    double e = t * t * (3 - 2 * t);   // 平滑起停
                    mat.RotateAt((mirror ? -360 : 360) * e, _w / 2.0, _h / 2.0);
                }
                else if (_anim == ClickEffect.ZoomUp)
                {
                    double s = 1 + Math.Sin(Math.PI * t);
                    mat.ScaleAt(s, s, _w / 2.0, _h);
                }
                mat.Translate(pet.X, pet.Y);
                dc.PushTransform(new MatrixTransform(mat));
                dc.DrawImage(SourceBitmap(src), new Rect(0, 0, _w, _h));
                dc.Pop();
            }
            var rtb = Target(winW, winH);
            rtb.Render(_visual);
            rtb.CopyPixels(new Int32Rect(0, 0, winW, winH), buf, winW * winH * 4, winW * 4);
        }

        // =====================================================================
        // 鼠标交互（非穿透模式）
        // =====================================================================

        private Rect PetRect { get { return new Rect(Math.Round(_x), Math.Round(_y), _w, _h); } }

        /// <summary>判断鼠标位置：0 内部，或返回拉伸边（edgeX/edgeY）</summary>
        private bool HitEdge(int sx, int sy, out int ex, out int ey)
        {
            ex = ey = 0;
            if (!_overlay) return false;
            var r = PetRect;
            int band = Math.Max(4, (int)Math.Round(4 * (_mon != null ? _mon.Scale : 1)));
            if (sx < r.Left + band) ex = -1; else if (sx >= r.Right - band) ex = 1;
            if (sy < r.Top + band) ey = -1; else if (sy >= r.Bottom - band) ey = 1;
            return ex != 0 || ey != 0;
        }

        private int CursorAt(int sx, int sy)
        {
            if (_cfg.PassThrough) return Native.IDC_ARROW;
            int ex, ey;
            if (_drag == Drag.Resize) { ex = _edgeX; ey = _edgeY; }
            else if (!HitEdge(sx, sy, out ex, out ey)) return _overlay || _drag == Drag.Move ? Native.IDC_HAND : Native.IDC_ARROW;
            if (ex != 0 && ey != 0) return ex == ey ? Native.IDC_SIZENWSE : Native.IDC_SIZENESW;
            return ex != 0 ? Native.IDC_SIZEWE : Native.IDC_SIZENS;
        }

        private bool AnimBusy { get { return _anim == ClickEffect.Flip || _anim == ClickEffect.ZoomUp; } }

        private void OnMouseMove(int sx, int sy)
        {
            if (_cfg.PassThrough) return;
            _leaveStart = -1;
            if (_drag == Drag.None)
            {
                if (!_overlay && _hoverStart < 0) { _hoverStart = Now; _uiTimer.Start(); }
                return;
            }
            Native.POINT p; Native.GetCursorPos(out p);
            int dx = p.X - _downPt.X, dy = p.Y - _downPt.Y;
            if (_drag == Drag.Pending)
            {
                if (Math.Abs(dx) <= Native.GetSystemMetrics(Native.SM_CXDRAG) && Math.Abs(dy) <= Native.GetSystemMetrics(Native.SM_CYDRAG)) return;
                _drag = _edgeX != 0 || _edgeY != 0 ? Drag.Resize : Drag.Move;
            }
            if (_drag == Drag.Move) DoMove(dx, dy);
            else DoResize(dx, dy);
        }

        private void DoMove(int dx, int dy)
        {
            double nx = _downX + dx, ny = _downY + dy;
            Clamp(ref nx, ref ny, _w, _h);
            _x = nx; _y = ny;
            Present(false);
        }

        private void DoResize(int dx, int dy)
        {
            var wa = _mon.Work;
            double aspect = _defW / _defH;
            // 两个方向分别求宽度，取变化较大的那个
            double w1 = _edgeX != 0 ? _downW + _edgeX * dx : double.NaN;
            double w2 = _edgeY != 0 ? (_downH + _edgeY * dy) * aspect : double.NaN;
            double nw;
            if (double.IsNaN(w1)) nw = w2;
            else if (double.IsNaN(w2)) nw = w1;
            else nw = Math.Abs(w1 - _downW) >= Math.Abs(w2 - _downW) ? w1 : w2;

            double s = nw / _defW;
            s = Math.Max(_sMin, Math.Min(_sMax, s));
            // 固定点：拖动边的对边（上下边拖动时左边固定，左右边拖动时上边固定）
            double fx = _edgeX < 0 ? 1 : 0, fy = _edgeY < 0 ? 1 : 0;
            double ax = _downX + fx * _downW, ay = _downY + fy * _downH;
            // 不超出工作区
            if (fx > 0) s = Math.Min(s, (ax - wa.Left) / fx / _defW); else s = Math.Min(s, (wa.Right - ax) / _defW);
            if (fy > 0) s = Math.Min(s, (ay - wa.Top) / fy / _defH); else s = Math.Min(s, (wa.Bottom - ay) / _defH);
            s = Math.Max(_sMin, s);

            int w = Math.Max(1, (int)Math.Round(_defW * s)), h = Math.Max(1, (int)Math.Round(_defH * s));
            _w = w; _h = h;
            _x = ax - fx * w; _y = ay - fy * h;
            Clamp(ref _x, ref _y, _w, _h);
            _cfg.ScaleValue = ValueFromScale(s);
            if (_applied != null) _applied.ScaleValue = _cfg.ScaleValue;
            _lastContentValid = false;
            Present(true);
        }

        private void OnLeftDown(int sx, int sy)
        {
            if (_cfg.PassThrough || AnimBusy || _image == null) return;
            Native.GetCursorPos(out _downPt);
            _downX = Math.Round(_x); _downY = Math.Round(_y);
            _downW = _w; _downH = _h;
            HitEdge(sx, sy, out _edgeX, out _edgeY);
            _drag = Drag.Pending;
            _win.Capture();
        }

        private void OnLeftUp(int sx, int sy)
        {
            var d = _drag;
            _drag = Drag.None;
            _win.Release();
            if (d == Drag.Pending)
            {
                if (_edgeX == 0 && _edgeY == 0) TriggerClick();
                return;
            }
            if (d == Drag.Move || d == Drag.Resize) CommitGeometry();
        }

        private void OnCaptureLost()
        {
            if (_drag == Drag.Move || _drag == Drag.Resize) { _drag = Drag.None; CommitGeometry(); }
            else _drag = Drag.None;
        }

        private void CommitGeometry()
        {
            _cfg.PosX = (int)Math.Round(_x); _cfg.PosY = (int)Math.Round(_y);
            _cfg.HasPosition = true;
            if (_applied != null) { _applied.PosX = _cfg.PosX; _applied.PosY = _cfg.PosY; _applied.HasPosition = true; }
            _lrReady = false;   // 新位置成为锚点，重新判断方向
            if (UserGeometryChanged != null) UserGeometryChanged();
        }

        private void OnMouseLeave()
        {
            _hoverStart = -1;
            if (_drag != Drag.None) return;
            if (_overlay) { _leaveStart = Now; _uiTimer.Start(); }
        }

        private void OnUiTick(object sender, EventArgs e)
        {
            double now = Now;
            if (_hoverStart >= 0 && now - _hoverStart >= HoverDelay)
            {
                _hoverStart = -1;
                if (!_cfg.PassThrough && !_overlay) { _overlay = true; _lastContentValid = false; Present(true); }
            }
            if (_leaveStart >= 0 && now - _leaveStart >= LeaveDelay && _drag == Drag.None)
            {
                _leaveStart = -1;
                if (_overlay) { _overlay = false; _lastContentValid = false; Present(true); }
            }
            if (_hoverStart < 0 && _leaveStart < 0) _uiTimer.Stop();
        }

        public void Dispose()
        {
            _frameTimer.Stop(); _motionTimer.Stop(); _uiTimer.Stop();
            _win.Dispose();
        }

#if SELFTEST
        /// <summary>自测：左右移动的朝向（中途开关触边翻转）</summary>
        public string SelfTestOrientation()
        {
            var sb = new System.Text.StringBuilder();
            _cfg.Move = MoveMode.LeftRight; _cfg.MoveRange = 20; _cfg.MoveSpeed = 100; _cfg.EdgeFlip = true;
            _lrReady = false;
            StepLeftRight(0);
            sb.Append("start dir=" + _lrDir + " mirrored=" + Mirrored + "; ");
            int ends = 0; int lastDir = _lrDir;
            for (int i = 0; i < 2000 && ends < 3; i++)
            {
                StepLeftRight(0.016);
                if (_lrDir != lastDir)
                {
                    ends++; lastDir = _lrDir;
                    sb.Append("end" + ends + " dir=" + _lrDir + " mirrored=" + Mirrored + "; ");
                    if (ends == 1) { _cfg.EdgeFlip = false; sb.Append("edgeflip off mirrored=" + Mirrored + "; "); }
                    if (ends == 2) { _cfg.EdgeFlip = true; sb.Append("edgeflip on mirrored=" + Mirrored + "; "); }
                }
            }
            _cfg.Move = MoveMode.None;
            return sb.ToString();
        }

        /// <summary>自测：把当前画面（含外框）渲染为 PNG</summary>
        public void SelfTestSnapshot(string file, bool overlay, ClickEffect anim, double t)
        {
            bool o = _overlay; var a = _anim; double st = _animStart;
            _overlay = overlay; _anim = anim; _animStart = Now - t;
            int offX, offY, winW, winH; bool complex;
            Layout(out offX, out offY, out winW, out winH, out complex);
            var buf = Marshal.AllocHGlobal(winW * winH * 4);
            try
            {
                if (complex) DrawComplex(buf, winW, winH, offX, offY); else DrawSimple(buf, winW, winH);
                var bs = BitmapSource.Create(winW, winH, 96, 96, PixelFormats.Pbgra32, null, buf, winW * winH * 4, winW * 4);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bs));
                using (var fs = System.IO.File.Create(file)) enc.Save(fs);
            }
            finally { Marshal.FreeHGlobal(buf); }
            _overlay = o; _anim = a; _animStart = st;
        }
#endif
    }
}
