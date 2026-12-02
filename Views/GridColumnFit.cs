using System;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace MihomoLauncher.Views
{
    // A name column that takes the room the star column does not need (2026-12-01: «столбик имя
    // почему не вытягивается, когда столбик что открывается уже весь вытянут и показан полностью»).
    //
    // The name column is Auto — as wide as its widest name — under a cap (its MaxWidth in the XAML).
    // A flat cap kept a long name cut off however wide the window was. Now the cap is the XAML one
    // or whatever is left once every row of the star column fits whole, whichever is more. The star
    // column keeps priority: on a narrow window nothing changes, the name only grows into spare room.
    //
    // Used by every table that has such a pair: the tile editor (Имя | Что открывается), the lists
    // (Название | Значение, Название | Путь), the network-card order (Карта | Состояние).
    internal static class GridColumnFit
    {
        // Cell padding (AppDataGridCellStyle 8 + 8), its 1 px line and a little slack.
        public const double CellExtra = 8 + 8 + 1 + 4;

        // starNeed(item): the width the star column needs to show that row whole, CellExtra included.
        public static void Attach(DataGrid grid, DataGridColumn capped, Func<object, double> starNeed)
        {
            if (grid == null || capped == null || starNeed == null) return;
            double floor = double.IsInfinity(capped.MaxWidth) ? 240 : capped.MaxWidth;
            bool queued = false;
            Action queue = () =>
            {
                if (queued) return;
                queued = true;
                grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    queued = false;
                    try { Fit(grid, capped, floor, starNeed); }
                    catch (Exception ex) { Services.Log.Error("grid-col-fit", ex); }
                }));
            };
            grid.SizeChanged += (s, e) => { if (e.WidthChanged) queue(); };
            grid.Loaded += (s, e) => queue();
            // Rows added / removed, and ItemsSource swapped (a Reset).
            ((INotifyCollectionChanged)grid.Items).CollectionChanged += (s, e) => queue();
        }

        // No column narrower than its caption (2026-12-01, the VPN window with no variants yet:
        // «Название», «Тип», «Где» stood one letter wide — an Auto column with no rows has nothing
        // to size by, and the star column took the rest). Every grid, from App: for each column
        // that is not star and has a text caption, MinWidth ≥ the caption at the header's font
        // (AppColumnHeaderStyle: 13 SemiBold, padding 8 + 8, line 1) and a little slack. Again on
        // every resize: a language switch changes the captions.
        public static void HeaderFloor(DataGrid grid)
        {
            if (grid == null) return;
            foreach (var c in grid.Columns)
            {
                if (c.Width.IsStar || c.Visibility != Visibility.Visible) continue;
                var caption = c.Header as string;
                if (string.IsNullOrEmpty(caption)) continue;
                double w = Text(grid, caption, 13, true) + 8 + 8 + 1 + 4;
                if (c.MinWidth < w)
                {
                    c.MinWidth = w;
                    if (c.MaxWidth < w) c.MaxWidth = w;
                }
            }
        }

        // Width of one line of text in the grid's font.
        public static double Text(DataGrid grid, string text, double size = 12, bool semiBold = false)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var tf = new Typeface(grid.FontFamily, FontStyles.Normal, semiBold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size,
                                       Brushes.Black, VisualTreeHelper.GetDpi(grid).PixelsPerDip);
            return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
        }

        private static void Fit(DataGrid grid, DataGridColumn capped, double floor, Func<object, double> starNeed)
        {
            if (!grid.IsLoaded) return;
            DataGridColumn star = null;
            foreach (var c in grid.Columns) if (c.Width.IsStar && c.Visibility == Visibility.Visible) { star = c; break; }
            if (star == null) return;

            // Width the columns share: the grid's viewport (no vertical scrollbar), else the grid.
            var sv = FindScroll(grid);
            double inner = sv != null && sv.ViewportWidth > 0 ? sv.ViewportWidth : grid.ActualWidth;
            double others = 0;
            foreach (var c in grid.Columns)
                if (c != capped && c != star && c.Visibility == Visibility.Visible) others += c.ActualWidth;
            double free = inner - others;   // what the name and the star column share
            if (free <= 0) return;

            double need = star.MinWidth;
            foreach (var item in grid.Items)
                if (item != null && item != CollectionView.NewItemPlaceholder) need = Math.Max(need, starNeed(item));

            double cap = Math.Max(floor, Math.Floor(free - need));
            if (Math.Abs(cap - capped.MaxWidth) < 1) return;
            capped.MaxWidth = cap;
            // An Auto column measured under the old cap keeps that width: re-run the auto sizing.
            capped.Width = new DataGridLength(1, DataGridLengthUnitType.SizeToHeader);
            capped.Width = DataGridLength.Auto;
        }

        private static ScrollViewer FindScroll(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var ch = VisualTreeHelper.GetChild(root, i);
                if (ch is ScrollViewer sv) return sv;
                var deeper = FindScroll(ch);
                if (deeper != null) return deeper;
            }
            return null;
        }
    }
}
