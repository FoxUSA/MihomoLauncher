using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MihomoLauncher.Services;

namespace MihomoLauncher.Views
{
    // Режим RDP while it is ON (2026-11-28, chosen on the demo mockup .dev\mockups\rdp-demo): a
    // window of its own, like a detached tile (TileWindow) — no frame, the tile's colours, always on
    // top, not in the taskbar. «RDP · switch · Движок будет остановлен через 0:43 · ?». The switch
    // turns the mode off (the window goes with it); the mode is switched on in Settings → Mihomo
    // or in the engine-install prompt. Moved by dragging; where it was left is remembered
    // (AppConfig.RdpPlateX/Y). The first time: above the main window, at its right edge.
    internal sealed class RdpWindow : Window
    {
        public Action TurnOff;                       // the switch was flipped off
        public Action Help;                          // «?»
        public Action<RdpWindow> Moved;              // dropped somewhere new: remember it

        private readonly Wpf.Ui.Controls.ToggleSwitch _switch;
        private readonly TextBlock _countdown;
        private readonly Border _face;
        private bool _pending, _moving;
        private Point _press;
        private double _startLeft, _startTop;
        private const double Threshold = 4;          // DIP before a press becomes a move

        public RdpWindow()
        {
            // Not the app's window style (WPF-UI paints a face and a minimum size) — see TileWindow.
            Style = null;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowActivated = false;
            Title = "Mihomo Launcher — RDP";

            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var name = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            name.SetResourceReference(TextBlock.TextProperty, "Main_KillTimerLabel");
            name.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");
            row.Children.Add(name);

            _switch = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            _switch.SetResourceReference(StyleProperty, "SafeModeToggleSwitchStyle");
            _switch.SetResourceReference(ToolTipProperty, "Rdp_PlateOffTip");
            _switch.Unchecked += (s, e) => TurnOff?.Invoke();
            row.Children.Add(_switch);

            var msg = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 5, 0) };
            msg.SetResourceReference(TextBlock.TextProperty, "Rdp_PlateMsg");
            msg.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextSecondary");
            row.Children.Add(msg);

            _countdown = new TextBlock { Text = "1:00", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 34 };
            _countdown.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");
            row.Children.Add(_countdown);

            var help = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent,
                Cursor = Cursors.Hand, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            help.SetResourceReference(ToolTipProperty, "Main_KillTimerHelpTip");
            var q = new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.QuestionCircle24, FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            q.SetResourceReference(Control.ForegroundProperty, "Theme.AccentBlue");
            help.Child = q;
            help.MouseLeftButtonUp += (s, e) => { e.Handled = true; Help?.Invoke(); };
            row.Children.Add(help);

            // The tile's face: its fill, its 1 px frame (blue under the pointer), its 9 px corners.
            _face = new Border
            {
                Height = 44,
                Padding = new Thickness(14, 0, 8, 0),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Child = row,
                Cursor = Cursors.SizeAll,
            };
            _face.SetResourceReference(Border.BackgroundProperty, "Theme.TileBg");
            _face.SetResourceReference(Border.BorderBrushProperty, "Theme.TileBorder");
            _face.MouseEnter += (s, e) => _face.SetResourceReference(Border.BorderBrushProperty, "Theme.TileBorderHover");
            _face.MouseLeave += (s, e) => { if (!_moving) _face.SetResourceReference(Border.BorderBrushProperty, "Theme.TileBorder"); };
            // ClearType on an opaque ground, as the detached tile does (text was pale otherwise).
            RenderOptions.SetClearTypeHint(_face, ClearTypeHint.Enabled);
            TextOptions.SetTextRenderingMode(_face, TextRenderingMode.ClearType);
            Content = _face;

            // Drag anywhere but the switch and the «?».
            _face.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (IsInside(e.OriginalSource as DependencyObject, _switch) || IsInside(e.OriginalSource as DependencyObject, help)) return;
                _press = PointToScreenDip(e.GetPosition(this));
                _startLeft = Left;
                _startTop = Top;
                _pending = true;
                _moving = false;
                CaptureMouse();
                e.Handled = true;
            };
            PreviewMouseMove += (s, e) =>
            {
                if (!_pending) return;
                if (e.LeftButton != MouseButtonState.Pressed) { EndMove(); return; }
                var p = PointToScreenDip(e.GetPosition(this));
                if (!_moving && Math.Abs(p.X - _press.X) < Threshold && Math.Abs(p.Y - _press.Y) < Threshold) return;
                _moving = true;
                Left = _startLeft + (p.X - _press.X);
                Top = _startTop + (p.Y - _press.Y);
            };
            PreviewMouseLeftButtonUp += (s, e) => { if (_pending) { EndMove(); e.Handled = true; } };
            LostMouseCapture += (s, e) => EndMove();
        }

        public void SetCountdown(string text) => _countdown.Text = text;

        private void EndMove()
        {
            if (!_pending) return;
            _pending = false;
            bool moved = _moving;
            _moving = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (!_face.IsMouseOver) _face.SetResourceReference(Border.BorderBrushProperty, "Theme.TileBorder");
            if (moved)
            {
                UiHelpers.KeepOnScreen(this);
                Moved?.Invoke(this);
            }
        }

        // Window-relative DIP → screen DIP (Left/Top are DIP), the window's own offset added.
        private Point PointToScreenDip(Point inWindow) => new Point(Left + inWindow.X, Top + inWindow.Y);

        private static bool IsInside(DependencyObject d, DependencyObject root)
        {
            while (d != null)
            {
                if (d == root) return true;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }
    }
}
