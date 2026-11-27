// 设置窗口逻辑：所有改动实时预览，确定保存，取消/× 撤销
// 作者：HenryWu
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace CosmicDeskPet
{
    public partial class SettingsWindow : Window
    {
        private bool _loading;
        private bool _pendingPickCheck;        // 刚选了新图片，等待加载结果
        private ImageSource _pickPrevSource;
        private string _pickPrevPath;

        // 长按微调
        private readonly DispatcherTimer _nudgeTimer;
        private readonly Stopwatch _nudgeClock = new Stopwatch();
        private int _nudgeDx, _nudgeDy;
        private double _nudgeLast, _nudgeAcc;

        private static App A { get { return App.Instance; } }
        private static Config C { get { return App.Instance.Live; } }

        public SettingsWindow()
        {
            InitializeComponent();
            _nudgeTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
            _nudgeTimer.Tick += OnNudgeTick;

            SetTitleIcon();
            var v = typeof(SettingsWindow).Assembly.GetName().Version;
            TitleText.Text = "宇宙桌宠 V" + v.Major + "." + v.Minor + " 设置";
            Title = TitleText.Text;
            TitleBar.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            BtnClose.Click += (s, e) => DoCancel();
            BtnOk.Click += (s, e) => DoOk();
            BtnCancel.Click += (s, e) => DoCancel();
            BtnExit.Click += (s, e) => A.ExitApp();

            RbPetGif.Checked += (s, e) => { if (_loading) return; C.Source = ImageSource.PetGif; Apply(); };
            RbCustom.Checked += (s, e) => { if (_loading) return; C.Source = ImageSource.Custom; Apply(); };
            BtnPick.Click += (s, e) => PickImage();
            CbMirror.Click += (s, e) => { C.Mirror = CbMirror.IsChecked == true; Apply(); };

            BtnSpdM001.Click += (s, e) => AddSpeed(-0.01);
            BtnSpdM01.Click += (s, e) => AddSpeed(-0.1);
            BtnSpdP01.Click += (s, e) => AddSpeed(0.1);
            BtnSpdP001.Click += (s, e) => AddSpeed(0.01);

            HookNudge(BtnLeft, -1, 0);
            HookNudge(BtnRight, 1, 0);
            HookNudge(BtnUp, 0, -1);
            HookNudge(BtnDown, 0, 1);

            SlScale.ValueChanged += (s, e) => { if (_loading) return; C.ScaleValue = SlScale.Value; Apply(); UpdateScaleText(); };
            CbPass.Click += (s, e) => { C.PassThrough = CbPass.IsChecked == true; Apply(); };

            RbClickNone.Checked += (s, e) => SetClick(ClickEffect.None);
            RbClickJump.Checked += (s, e) => SetClick(ClickEffect.Jump);
            RbClickFlip.Checked += (s, e) => SetClick(ClickEffect.Flip);
            RbClickSpeed.Checked += (s, e) => SetClick(ClickEffect.SpeedUp);
            RbClickZoom.Checked += (s, e) => SetClick(ClickEffect.ZoomUp);

            RbMoveNone.Checked += (s, e) => SetMove(MoveMode.None);
            RbMoveLR.Checked += (s, e) => SetMove(MoveMode.LeftRight);
            RbMoveFollow.Checked += (s, e) => SetMove(MoveMode.FollowMouse);

            SlFollow.ValueChanged += (s, e) => { if (_loading) return; C.FollowSpeed = (int)SlFollow.Value; TbFollow.Text = C.FollowSpeed + "%"; Apply(); };
            SlRange.ValueChanged += (s, e) => { if (_loading) return; C.MoveRange = (int)SlRange.Value; TbRange.Text = C.MoveRange + "%"; Apply(); };
            SlMoveSpeed.ValueChanged += (s, e) => { if (_loading) return; C.MoveSpeed = (int)SlMoveSpeed.Value; TbMoveSpeed.Text = C.MoveSpeed + "%"; Apply(); };
            CbEdgeFlip.Click += (s, e) => { C.EdgeFlip = CbEdgeFlip.IsChecked == true; Apply(); };
            SlOpacity.ValueChanged += (s, e) => { if (_loading) return; C.Opacity = (int)SlOpacity.Value; TbOpacity.Text = C.Opacity + "%"; Apply(); };

            BtnMonitor.Click += (s, e) => { A.Pet.SwitchMonitor(); RefreshGeometry(); };
        }

        private void SetTitleIcon()
        {
            try
            {
                var h = TrayIcon.LoadAppIcon(32, 32);
                if (h == IntPtr.Zero) return;
                var bs = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bs.Freeze();
                Native.DestroyIcon(h);
                TitleIcon.Source = bs;
            }
            catch { }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            MaxHeight = SystemParameters.WorkArea.Height;
        }

        protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            MaxHeight = SystemParameters.WorkArea.Height;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Alt+F4 等同于“取消”，窗口只隐藏不销毁
            if (App.Instance.IsExiting) return;
            e.Cancel = true;
            DoCancel();
        }

        // =====================================================================
        // 界面与配置同步
        // =====================================================================

        public void LoadFromConfig()
        {
            _loading = true;
            try
            {
                bool hasPetGif = Config.FindPetGif() != null;
                RbPetGif.IsEnabled = hasPetGif;
                if (!hasPetGif && C.Source == ImageSource.PetGif) C.Source = ImageSource.Custom;
                RbPetGif.IsChecked = C.Source == ImageSource.PetGif;
                RbCustom.IsChecked = C.Source == ImageSource.Custom;
                CbMirror.IsChecked = C.Mirror;
                SlScale.Value = C.ScaleValue;
                CbPass.IsChecked = C.PassThrough;
                RbClickNone.IsChecked = C.Click == ClickEffect.None;
                RbClickJump.IsChecked = C.Click == ClickEffect.Jump;
                RbClickFlip.IsChecked = C.Click == ClickEffect.Flip;
                RbClickSpeed.IsChecked = C.Click == ClickEffect.SpeedUp;
                RbClickZoom.IsChecked = C.Click == ClickEffect.ZoomUp;
                RbMoveNone.IsChecked = C.Move == MoveMode.None;
                RbMoveLR.IsChecked = C.Move == MoveMode.LeftRight;
                RbMoveFollow.IsChecked = C.Move == MoveMode.FollowMouse;
                SlFollow.Value = C.FollowSpeed; TbFollow.Text = C.FollowSpeed + "%";
                SlRange.Value = C.MoveRange; TbRange.Text = C.MoveRange + "%";
                SlMoveSpeed.Value = C.MoveSpeed; TbMoveSpeed.Text = C.MoveSpeed + "%";
                CbEdgeFlip.IsChecked = C.EdgeFlip;
                SlOpacity.Value = C.Opacity; TbOpacity.Text = C.Opacity + "%";
                CbAutostart.IsChecked = Autostart.IsEnabled();
            }
            finally { _loading = false; }
            UpdateSpeedText();
            UpdateEnabled();
            UpdateImageText();
            RefreshGeometry();
            Scroller.ScrollToTop();
        }

        private void Apply()
        {
            if (_loading) return;
            A.Pet.ApplyConfig();
            UpdateEnabled();
            UpdateImageText();
        }

        private void UpdateEnabled()
        {
            BtnPick.IsEnabled = C.Source == ImageSource.Custom;
            RowSpeed.IsEnabled = A.Pet.IsAnimated;
            RowClick.IsEnabled = !C.PassThrough;   // 穿透时点不到桌宠，点击效果无意义
            RowFollow.IsEnabled = C.Move == MoveMode.FollowMouse;
            RowRange.IsEnabled = C.Move == MoveMode.LeftRight;
            RowMoveSpeed.IsEnabled = C.Move == MoveMode.LeftRight;
            RowEdgeFlip.IsEnabled = C.Move == MoveMode.LeftRight;
            RowMonitor.IsEnabled = A.Pet.MonitorCount > 1;
        }

        private void UpdateSpeedText() { TbSpeed.Text = C.Speed.ToString("0.00") + "x"; }

        private void UpdateScaleText()
        {
            int w, h;
            A.Pet.SizeForValue(C.ScaleValue, out w, out h);
            TbScale.Text = w > 0 ? w + " × " + h : "";
        }

        private void UpdateImageText()
        {
            var pet = A.Pet;
            string path = C.ResolveImagePath();
            string text;
            if (C.Source == ImageSource.Custom && string.IsNullOrEmpty(C.CustomPath)) text = "尚未选择图片";
            else if (path == null) text = C.Source == ImageSource.PetGif ? "程序目录下找不到 pet.gif" : "图片文件不存在：" + C.CustomPath;
            else if (pet.State == ImageState.Loading) text = "正在加载：" + Path.GetFileName(path);
            else if (pet.State == ImageState.Error) text = "加载失败：" + Path.GetFileName(path);
            else text = Path.GetFileName(path) + (pet.IsAnimated ? "（动图）" : "（静态图）");
            TbImage.Text = text;
            TbImage.ToolTip = path;
        }

        /// <summary>拖动、拉伸或切换显示器后刷新缩放滑块和显示器信息</summary>
        public void RefreshGeometry()
        {
            _loading = true;
            try { SlScale.Value = C.ScaleValue; }
            finally { _loading = false; }
            UpdateScaleText();
            int n = A.Pet.MonitorCount;
            if (n > 1) TbMonitor.Text = "当前第 " + (A.Pet.MonitorIndex + 1) + " 台，共 " + n + " 台";
            else TbMonitor.Text = "只检测到一台显示器";
            UpdateEnabled();
        }

        public void RefreshPassThrough()
        {
            _loading = true;
            try { CbPass.IsChecked = C.PassThrough; }
            finally { _loading = false; }
            UpdateEnabled();
        }

        /// <summary>桌宠图片加载状态变化</summary>
        public void OnImageChanged()
        {
            UpdateEnabled();
            UpdateImageText();
            RefreshGeometry();
            var pet = A.Pet;
            if (!_pendingPickCheck || pet.State == ImageState.Loading) return;
            _pendingPickCheck = false;
            if (pet.State == ImageState.Error)
            {
                MessageDialog.Show(this, "图片加载失败，已恢复为原来的图片。\n\n" + pet.LastError);
                C.Source = _pickPrevSource;
                C.CustomPath = _pickPrevPath;
                LoadFromConfig();
                A.Pet.ApplyConfig();
                UpdateImageText();
            }
            else if (pet.State == ImageState.Ready && !pet.IsAnimated)
            {
                MessageDialog.Show(this, "您选择的图片非动图，部分动画效果将不可用");
            }
        }

        // =====================================================================
        // 各设置项
        // =====================================================================

        private void PickImage()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择桌宠图片",
                Filter = "图片文件 (*.gif;*.png;*.jpg;*.jpeg)|*.gif;*.png;*.jpg;*.jpeg",
                CheckFileExists = true,
                Multiselect = false
            };
            try
            {
                if (!string.IsNullOrEmpty(C.CustomPath)) dlg.InitialDirectory = Path.GetDirectoryName(C.CustomPath);
            }
            catch { }
            if (dlg.ShowDialog(this) != true) return;
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if (ext != ".gif" && ext != ".png" && ext != ".jpg" && ext != ".jpeg")
            {
                MessageDialog.Show(this, "只能选择 gif / png / jpg / jpeg 格式的图片");
                return;
            }
            _pickPrevSource = C.Source;
            _pickPrevPath = C.CustomPath;
            _pendingPickCheck = true;
            C.Source = ImageSource.Custom;
            C.CustomPath = dlg.FileName;
            _loading = true;
            try { RbCustom.IsChecked = true; }
            finally { _loading = false; }
            Apply();
        }

        private void AddSpeed(double d)
        {
            C.Speed = Math.Round(Math.Max(0.01, Math.Min(10.0, C.Speed + d)), 2);
            UpdateSpeedText();
            Apply();
        }

        private void SetClick(ClickEffect c)
        {
            if (_loading) return;
            C.Click = c;
            Apply();
        }

        private void SetMove(MoveMode m)
        {
            if (_loading) return;
            C.Move = m;
            Apply();
        }

        // ---------- 长按微调：单击 1 像素；按住 1 秒后每秒 10 像素，3 秒内加速到每秒 40 像素 ----------
        private void HookNudge(Button b, int dx, int dy)
        {
            b.PreviewMouseLeftButtonDown += (s, e) =>
            {
                _nudgeDx = dx; _nudgeDy = dy;
                A.Pet.Nudge(dx, dy);
                _nudgeClock.Restart();
                _nudgeLast = 0; _nudgeAcc = 0;
                _nudgeTimer.Start();
            };
            b.PreviewMouseLeftButtonUp += (s, e) => StopNudge();
            b.LostMouseCapture += (s, e) => StopNudge();
            b.MouseLeave += (s, e) => { if (Mouse.LeftButton != MouseButtonState.Pressed) StopNudge(); };
        }

        private void StopNudge()
        {
            if (!_nudgeTimer.IsEnabled) return;
            _nudgeTimer.Stop();
            _nudgeClock.Stop();
        }

        private void OnNudgeTick(object sender, EventArgs e)
        {
            if (Mouse.LeftButton != MouseButtonState.Pressed) { StopNudge(); return; }
            double t = _nudgeClock.Elapsed.TotalSeconds;
            double dt = t - _nudgeLast;
            _nudgeLast = t;
            if (t < 1.0) return;
            double speed = 10 + 30 * Math.Min(1.0, (t - 1.0) / 3.0);
            _nudgeAcc += speed * dt;
            int step = (int)_nudgeAcc;
            if (step <= 0) return;
            _nudgeAcc -= step;
            A.Pet.Nudge(_nudgeDx * step, _nudgeDy * step);
        }

        // =====================================================================
        // 确定 / 取消
        // =====================================================================

        private bool HasUsableImage(Config c)
        {
            if (c.ResolveImagePath() == null) return false;
            if (ReferenceEquals(c, C)) return A.Pet.State == ImageState.Ready || A.Pet.State == ImageState.Loading;
            return true;
        }

        private void DoOk()
        {
            if (!HasUsableImage(C))
            {
                MessageDialog.Show(this, "请先设置一张可用的桌宠图片。");
                return;
            }
            bool auto = CbAutostart.IsChecked == true;
            if (auto != Autostart.IsEnabled() && !Autostart.Set(auto))
                MessageDialog.Show(this, "开机启动设置失败，请检查是否有权限修改注册表。");
            A.Snapshot = null;
            C.Save();
            CloseToTray();
        }

        private void DoCancel()
        {
            var snap = A.Snapshot;
            if (snap == null) { Hide(); return; }
            if (!HasUsableImage(snap))
            {
                MessageDialog.Show(this, "还没有可用的桌宠图片，请先选择一张图片。\n如果要退出程序，请点击“退出”按钮。");
                return;
            }
            C.CopyFrom(snap);
            A.Snapshot = null;
            A.Pet.ApplyConfig();
            C.Save();
            CloseToTray();
        }

        private void CloseToTray()
        {
            StopNudge();
            Hide();
            if (!C.NoMinimizeTip)
            {
                bool dontShow;
                MessageDialog.Show(null, "程序已最小化到右下角托盘，右键点击托盘图标打开设置。", out dontShow, true);
                if (dontShow) { C.NoMinimizeTip = true; C.Save(); }
            }
        }
    }
}
