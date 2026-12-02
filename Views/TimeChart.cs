using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MihomoLauncher.Services;

namespace MihomoLauncher.Views
{
    // A chart in the «Здоровье сервера» style (2026-11-28, the engine status cards in Settings →
    // Mihomo; first a bare sparkline, then «графики длиннее, на них должно быть видно время»):
    // the scale on the left (the top and 0), the time along the bottom, a smooth line in the one
    // accent blue over a faint fill, the highest point as a diamond on a guide line, and under the
    // pointer a line, a dot and a box «15:50:10 · 37 МБ». The window is fixed (the last 5 minutes),
    // so a fresh chart fills from the right. Curve and hover box as in the speed window
    // (SpeedDayChart).
    internal sealed class TimeChart : FrameworkElement
    {
        private List<KeyValuePair<DateTime, double>> _pts = new List<KeyValuePair<DateTime, double>>();
        private readonly double _floorTop;              // the scale never shrinks below this
        private readonly Func<double, string> _fmt;     // a value as the axis / hover box writes it
        private double _hoverX = -1;
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

        public TimeChart(double floorTop, Func<double, string> fmt)
        {
            _floorTop = floorTop;
            _fmt = fmt;
            Height = 60;
            SnapsToDevicePixels = true;
            Cursor = Cursors.Cross;
            MouseMove += (s, e) => { _hoverX = e.GetPosition(this).X; InvalidateVisual(); };
            MouseLeave += (s, e) => { _hoverX = -1; InvalidateVisual(); };
        }

        public void Set(IEnumerable<KeyValuePair<DateTime, double>> pts)
        {
            _pts = (pts ?? Enumerable.Empty<KeyValuePair<DateTime, double>>())
                .Select(p => new KeyValuePair<DateTime, double>(p.Key, double.IsNaN(p.Value) || p.Value < 0 ? 0 : p.Value))
                .ToList();
            InvalidateVisual();
        }

        // A round top a bit above `v`: 1 / 2 / 2,5 / 5 × 10ⁿ (SpeedDayChart.Nice).
        private static double Nice(double v)
        {
            v = Math.Max(v * 1.15, 1e-6);
            double p = Math.Pow(10, Math.Floor(Math.Log10(v)));
            foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= v) return m * p;
            return 10 * p;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            if (W <= 0 || H <= 0) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            FormattedText Txt(string s, double size, Brush b) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b, dpi);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));   // hover over the empty part too

            int n = _pts.Count;
            double top = Nice(Math.Max(_floorTop, n > 0 ? _pts.Max(p => p.Value) : 0));
            var topLabel = Txt(_fmt(top), 10.5, Theme.TextMuted);
            var zeroLabel = Txt("0", 10.5, Theme.TextMuted);
            double L = Math.Ceiling(Math.Max(topLabel.Width, zeroLabel.Width)) + 8, R = 6, T = 6, B = 17;
            double bottom = H - B, cw = W - L - R;
            if (cw <= 10) return;

            // Scale: the top and zero.
            var gridPen = new Pen(Theme.ChartGrid, 1);
            double yTop = Math.Round(T) + 0.5, yZero = Math.Round(bottom) + 0.5;
            dc.DrawLine(gridPen, new Point(L, yTop), new Point(W - R, yTop));
            dc.DrawLine(new Pen(Theme.ChartZeroLine, 1), new Point(L, yZero), new Point(W - R, yZero));
            dc.DrawText(topLabel, new Point(L - 6 - topLabel.Width, yTop - topLabel.Height / 2));
            dc.DrawText(zeroLabel, new Point(L - 6 - zeroLabel.Width, yZero - zeroLabel.Height / 2));

            DateTime end = n > 0 ? _pts[n - 1].Key : DateTime.Now, start = end - Window;
            double X(DateTime t) => L + Math.Max(0, Math.Min(1, (t - start).TotalSeconds / Window.TotalSeconds)) * cw;
            double Y(double v) => bottom - Math.Min(1, v / top) * (bottom - T);

            // Time along the bottom: four marks with seconds when there is room, else three
            // «HH:mm» (a quarter of the tab is ~150 DIP — «15:55:09» ×4 would run into each other).
            bool wide = cw >= 300;
            int parts = wide ? 3 : 2;
            var tickPen = new Pen(Theme.TextMuted, 1);
            for (int k = 0; k <= parts; k++)
            {
                var t = start + TimeSpan.FromTicks(Window.Ticks * k / parts);
                double x = Math.Round(L + cw * k / parts) + 0.5;
                dc.DrawLine(tickPen, new Point(x, bottom), new Point(x, bottom + 3));
                var lbl = Txt(t.ToString(wide ? "HH:mm:ss" : "HH:mm"), 10.5, Theme.TextMuted);
                dc.DrawText(lbl, new Point(Math.Max(L, Math.Min(W - R - lbl.Width, x - lbl.Width / 2)), bottom + 3));
            }

            var pts = _pts.Where(p => p.Key >= start).ToList();
            if (pts.Count >= 1)
            {
                var line = pts.Select(p => new Point(X(p.Key), Y(p.Value))).ToList();
                // Before the first reading the line lies on zero from the left edge — it is not cut
                // off where there is no data (2026-11-28: «у нас нет в примерах, что мы обрезаем
                // линию там, где её нет — она лежит»), as in «Здоровье сервера» and the speed window.
                var drawn = new List<Point>(line);
                if (drawn[0].X > L + 1)
                {
                    double gap = Math.Min(cw * 0.01 + 1, drawn[0].X - L);   // a short step up, not a long slope
                    drawn.Insert(0, new Point(drawn[0].X - gap, bottom));
                    drawn.Insert(0, new Point(L, bottom));
                }
                if (drawn.Count < 2) drawn.Add(new Point(W - R, drawn[0].Y));
                var a = Theme.Accent.Color;
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(46, a.R, a.G, a.B)), null, Smooth(drawn, T, bottom, true, bottom));
                dc.DrawGeometry(null, new Pen(Theme.Accent, 1.7) { LineJoin = PenLineJoin.Round }, Smooth(drawn, T, bottom, false, bottom));

                // The highest point: a diamond on a guide line, as in the speed window.
                int pk = 0;
                for (int i = 1; i < pts.Count; i++) if (pts[i].Value > pts[pk].Value) pk = i;
                if (pts[pk].Value > 0)
                {
                    var p = line[pk];
                    dc.DrawLine(new Pen(Theme.ChartGuide, 1), new Point(p.X, bottom), p);
                    var dia = new StreamGeometry();
                    using (var c = dia.Open())
                    {
                        c.BeginFigure(new Point(p.X, p.Y - 5), true, true);
                        c.LineTo(new Point(p.X + 5, p.Y), true, false);
                        c.LineTo(new Point(p.X, p.Y + 5), true, false);
                        c.LineTo(new Point(p.X - 5, p.Y), true, false);
                    }
                    dia.Freeze();
                    dc.DrawGeometry(Theme.TextPrimary, null, dia);
                }

                // Under the pointer: the nearest reading — a line, a dot and «15:50:10 · 37 МБ».
                if (_hoverX >= L && _hoverX <= W - R)
                {
                    int hi = 0;
                    for (int i = 1; i < line.Count; i++) if (Math.Abs(line[i].X - _hoverX) < Math.Abs(line[hi].X - _hoverX)) hi = i;
                    var hp = line[hi];
                    dc.DrawLine(new Pen(Theme.ChartGuide, 1), new Point(hp.X, T), new Point(hp.X, bottom));
                    dc.DrawEllipse(Theme.Accent, new Pen(Theme.TextOnColor, 1.5), hp, 3.5, 3.5);
                    var t = Txt(pts[hi].Key.ToString("HH:mm:ss") + " · " + _fmt(pts[hi].Value), 11.5, Theme.TextPrimary);
                    double bx = hp.X + 10 + t.Width + 12 > W - R ? hp.X - 10 - t.Width - 12 : hp.X + 10;
                    bx = Math.Max(L, bx);
                    double by = T + 2;
                    dc.DrawRoundedRectangle(Theme.OverlayCardBg, new Pen(Theme.PickerBorder, 1), new Rect(bx, by, t.Width + 12, t.Height + 6), 5, 5);
                    dc.DrawText(t, new Point(bx + 6, by + 3));
                }
            }
        }

        // Catmull-Rom as cubic Béziers, kept between `top` and `floor` (SpeedDayChart.Smooth).
        private static StreamGeometry Smooth(List<Point> p, double top, double floor, bool area, double baseY)
        {
            double lo = Math.Min(top, floor), hi = Math.Max(top, floor);
            double Cy(double v) => Math.Max(lo, Math.Min(hi, v));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                if (area)
                {
                    ctx.BeginFigure(new Point(p[0].X, baseY), true, true);
                    ctx.LineTo(p[0], false, false);
                }
                else ctx.BeginFigure(p[0], false, false);
                for (int i = 0; i < p.Count - 1; i++)
                {
                    var p0 = i > 0 ? p[i - 1] : p[i];
                    var p1 = p[i];
                    var p2 = p[i + 1];
                    var p3 = i + 2 < p.Count ? p[i + 2] : p2;
                    var c1 = new Point(p1.X + (p2.X - p0.X) / 6, Cy(p1.Y + (p2.Y - p0.Y) / 6));
                    var c2 = new Point(p2.X - (p3.X - p1.X) / 6, Cy(p2.Y - (p3.Y - p1.Y) / 6));
                    ctx.BezierTo(c1, c2, p2, true, true);
                }
                if (area) ctx.LineTo(new Point(p[p.Count - 1].X, baseY), false, false);
            }
            g.Freeze();
            return g;
        }
    }
}
