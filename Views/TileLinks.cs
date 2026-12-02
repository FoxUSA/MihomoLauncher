using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using MihomoLauncher.Models;
using MihomoLauncher.Services;

namespace MihomoLauncher.Views
{
    // A tile's name inside a sentence: «Google», semibold, underlined under the mouse, a click
    // opens the tile's editor next to `host` (not modal). Green = the tile with priority.
    // First in the log's conflict cards (TrafficLogWindow); since 2026-11-28 also in «Уже есть в
    // другой плитке» (EditRuleDialog.Elsewhere) — «так же, как в журнале».
    internal static class TileLinks
    {
        public static Inline Link(AppEntry tile, bool priority, Window host)
        {
            var run = new Run("«" + tile.Name + "»")
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = priority ? Theme.AccentGreen : Theme.TextPrimary,
            };
            var span = new Span(run) { Cursor = Cursors.Hand, ToolTip = Loc.T("Log_OpenTileTip") };
            span.MouseEnter += (s, e) => span.TextDecorations = TextDecorations.Underline;
            span.MouseLeave += (s, e) => span.TextDecorations = null;
            var id = tile.Id;
            span.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                (Application.Current?.MainWindow as MainWindow)?.OpenRuleEditorModeless(id, host);
            };
            return span;
        }

        // A tile's name as a chip: click opens its editor, not modal — the other tile of a
        // conflict can be opened next to it. Green when it is the one with priority.
        public static FrameworkElement Chip(AppEntry tile, bool priority, Window host)
        {
            var bg = priority ? Theme.PlateGreenBg : Theme.ChipBg;
            var bgHover = priority ? Theme.PlateGreenBgHover : Theme.ChipBgHover;
            var border = priority ? Theme.PlateGreenBorder : Theme.ChipBorder;
            var borderHover = priority ? Theme.PlateGreenBorderHover : Theme.CardBorderHover;
            var text = new TextBlock
            {
                Text = tile.Name, FontSize = 14, FontWeight = FontWeights.SemiBold,
                Foreground = priority ? Theme.AccentGreen : Theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var gear = new Wpf.Ui.Controls.SymbolIcon
            {
                Symbol = Wpf.Ui.Controls.SymbolRegular.Settings16, FontSize = 12, Margin = new Thickness(7, 1, 0, 0),
                Foreground = Theme.TextMuted, VerticalAlignment = VerticalAlignment.Center,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(text);
            row.Children.Add(gear);
            var chip = new Border
            {
                Child = row,
                Padding = new Thickness(10, 3, 9, 4),
                CornerRadius = new CornerRadius(6),
                Background = bg, BorderBrush = border, BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = Loc.T("Log_OpenTileTip"),
            };
            chip.MouseEnter += (s, e) => { chip.Background = bgHover; chip.BorderBrush = borderHover; gear.Foreground = Theme.TextSecondary; };
            chip.MouseLeave += (s, e) => { chip.Background = bg; chip.BorderBrush = border; gear.Foreground = Theme.TextMuted; };
            var id = tile.Id;
            chip.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                (Application.Current?.MainWindow as MainWindow)?.OpenRuleEditorModeless(id, host);
            };
            return chip;
        }
    }
}
