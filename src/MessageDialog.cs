// 自绘提示框（与设置窗口风格一致），可带“不再提示”勾选框
// 作者：HenryWu
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace CosmicDeskPet
{
    internal sealed class MessageDialog : Window
    {
        private readonly CheckBox _check;

        public const string GithubUrl = "https://github.com/APlusPanda/CosmicDeskPet";
        private static MessageDialog _about;

        private MessageDialog(string text, bool withCheck) : this("宇宙桌宠", MakeText(text), withCheck) { }

        private static UIElement MakeText(string text)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        }

        private MessageDialog(string heading, UIElement body, bool withCheck)
        {
            Title = heading;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            Topmost = true;
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
            FontSize = 13;
            Foreground = (Brush)Application.Current.FindResource("TextBrush");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true;

            var root = new Border { Style = (Style)Application.Current.FindResource("WindowRoot") };
            var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 16), MinWidth = 300, MaxWidth = 460 };
            root.Child = panel;

            var title = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(title);
            panel.Children.Add(body);

            var bottom = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
            if (withCheck)
            {
                _check = new CheckBox { Content = "不再提示" };
                DockPanel.SetDock(_check, Dock.Left);
                bottom.Children.Add(_check);
            }
            var ok = new Button
            {
                Content = "确定", MinWidth = 84, IsDefault = true, IsCancel = true,
                Style = (Style)Application.Current.FindResource("PrimaryButton")
            };
            ok.Click += (s, e) => Close();
            DockPanel.SetDock(ok, Dock.Right);
            bottom.Children.Add(ok);
            panel.Children.Add(bottom);

            Content = root;
            MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
            Loaded += (s, e) => ok.Focus();
        }

        /// <summary>“关于”窗口：只显示 Github 地址，点击用默认浏览器打开</summary>
        public static void ShowAbout()
        {
            if (_about != null) { _about.Activate(); return; }
            var link = new Hyperlink(new Run(GithubUrl))
            {
                NavigateUri = new Uri(GithubUrl),
                Foreground = (Brush)Application.Current.FindResource("AccentBrush"),
                Cursor = Cursors.Hand
            };
            link.RequestNavigate += (s, e) =>
            {
                try { Process.Start(new ProcessStartInfo(GithubUrl) { UseShellExecute = true }); }
                catch (Exception ex) { App.ReportError(ex); }
                e.Handled = true;
            };
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
            tb.Inlines.Add(new Run("Github："));
            tb.Inlines.Add(link);
            _about = new MessageDialog("关于", tb, false) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            _about.Closed += (s, e) => _about = null;
            _about.Show();
            _about.Activate();
        }

        public static void Show(Window owner, string text)
        {
            bool d;
            Show(owner, text, out d, false);
        }

        public static void Show(Window owner, string text, out bool dontShowAgain, bool withCheck)
        {
            var dlg = new MessageDialog(text, withCheck);
            if (owner != null && owner.IsVisible)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowDialog();
            dontShowAgain = dlg._check != null && dlg._check.IsChecked == true;
        }
    }
}
