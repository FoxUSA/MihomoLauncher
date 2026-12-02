using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MihomoLauncher.Services;

namespace MihomoLauncher.Views
{
    // Settings → Mihomo → «Состояние движка» (2026-11-28): the engine right now, every 2 s while the
    // tab is on screen — a pill with the uptime, four cards in the «Здоровье сервера» style (CPU,
    // memory, network, connections: big figure, MiniChart, average / peak) and the lines under them
    // (tunnel, totals since the engine started, restarts, version + API). Data: EngineHealth.
    public partial class SettingsWindow
    {
        private DispatcherTimer _esTimer;
        private bool _esBusy;
        private string _esVer = "";
        private TextBlock _esCpuV, _esCpuS, _esMemV, _esMemS, _esNetV, _esNetS, _esConV, _esConS;
        private TextBlock _esCpuF, _esMemF, _esNetF, _esConF;
        private TimeChart _esCpuC, _esMemC, _esNetC, _esConC;

        private static string F1(double v) => v.ToString(v < 10 ? "0.0" : "0", CultureInfo.CurrentCulture);

        private void StartEngineStatus()
        {
            if (_dnsOnly || _esTimer != null) return;
            // The scale never shrinks below these: a flat 0,3 % stays low on the chart.
            _esCpuC = new TimeChart(5, v => F1(v) + " %");
            _esMemC = new TimeChart(64, v => Math.Round(v).ToString(CultureInfo.CurrentCulture) + " " + Loc.T("Es_Mb"));
            _esNetC = new TimeChart(2, v => F1(v) + " " + Loc.T("Main_SpeedMbit"));
            _esConC = new TimeChart(20, v => Math.Round(v).ToString(CultureInfo.CurrentCulture));
            EsKpis.Children.Add(KpiCard("Es_Cpu", _esCpuC, out _esCpuV, out _esCpuS, out _esCpuF));
            EsKpis.Children.Add(KpiCard("Es_Mem", _esMemC, out _esMemV, out _esMemS, out _esMemF));
            EsKpis.Children.Add(KpiCard("Es_Net", _esNetC, out _esNetV, out _esNetS, out _esNetF));
            EsKpis.Children.Add(KpiCard("Es_Conns", _esConC, out _esConV, out _esConS, out _esConF));

            _esTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _esTimer.Tick += (s, e) => EngineStatusTick();
            _esTimer.Start();
            Closed += (s, e) => { try { _esTimer.Stop(); } catch { } };
            EngineStatusTick();
        }

        // As the cards of «Здоровье сервера»: the big figure with a quiet note beside it on the left,
        // the name on the right; the chart with its scale and time; «Среднее за 5 мин · ◆ пик … в …».
        private Border KpiCard(string titleKey, TimeChart chart, out TextBlock value, out TextBlock sub, out TextBlock foot)
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            value = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Text = "—", VerticalAlignment = VerticalAlignment.Bottom };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");
            sub = new TextBlock { FontSize = 11.5, Margin = new Thickness(6, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextSecondary");
            left.Children.Add(value);
            left.Children.Add(sub);
            head.Children.Add(left);
            var k = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, 3, 0, 0) };
            k.SetResourceReference(TextBlock.TextProperty, titleKey);
            k.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");
            Grid.SetColumn(k, 1);
            head.Children.Add(k);

            chart.Margin = new Thickness(0, 4, 0, 3);
            foot = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
            foot.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextSecondary");

            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(chart);
            sp.Children.Add(foot);
            var b = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6, 10, 7),
                Margin = new Thickness(3, 0, 3, 0),
                Child = sp,
            };
            b.SetResourceReference(Border.BackgroundProperty, "Theme.TableHeaderBg");
            b.SetResourceReference(Border.BorderBrushProperty, "Theme.CardBorder");
            return b;
        }

        // «сред. 0,4 %   ◆ 2,5 % 15:49» under a chart — short: a card is a quarter of the tab.
        private static void SetFoot(TextBlock foot, List<KeyValuePair<DateTime, double>> pts, Func<double, string> fmt)
        {
            foot.Inlines.Clear();
            if (pts.Count < 2) return;
            var peak = pts.OrderByDescending(p => p.Value).First();
            foot.Inlines.Add(new Run(Loc.T("Es_AvgShort") + " "));
            foot.Inlines.Add(new Run(fmt(pts.Average(p => p.Value))) { FontWeight = FontWeights.SemiBold });
            foot.Inlines.Add(new Run("   ◆ "));
            foot.Inlines.Add(new Run(fmt(peak.Value)) { FontWeight = FontWeights.SemiBold });
            foot.Inlines.Add(new Run(" " + peak.Key.ToString("HH:mm")) { Foreground = Theme.TextMuted });
            foot.ToolTip = Loc.T("Es_FootTip");
        }

        private async void EngineStatusTick()
        {
            if (_esBusy || _closed) return;
            // Only while «Mihomo» is the tab on screen: nothing is polled behind the person's back.
            if (!IsVisible || WindowState == WindowState.Minimized || !TabMihomo.IsSelected) return;
            if (!EngineExeExists() || !MihomoSetup.IsTaskInstalled()) { ShowEngineStatus(null); return; }
            _esBusy = true;
            try
            {
                var snap = await EngineHealth.PollAsync(_editing).ConfigureAwait(true);
                if (_closed) return;
                if (snap.ApiOk && string.IsNullOrEmpty(_esVer))
                {
                    try { _esVer = await new MihomoController(_editing).GetVersionAsync().ConfigureAwait(true) ?? ""; } catch { }
                }
                ShowEngineStatus(snap);
            }
            catch (Exception ex) { Log.Error("engine-status", ex); }
            finally { _esBusy = false; }
        }

        private void ShowEngineStatus(EngineHealth.Snapshot snap)
        {
            bool live = snap != null && snap.ApiOk;
            EsPanel.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            LblDiagEngine.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
            if (snap == null) { EsPill.Visibility = Visibility.Collapsed; return; }

            // The pill: green «● Работает 3 ч 12 мин», or amber «● Не отвечает».
            var c = (live ? Theme.AccentGreen : Theme.AccentAmber).Color;
            EsPill.Visibility = Visibility.Visible;
            EsPill.Background = new SolidColorBrush(Color.FromArgb(36, c.R, c.G, c.B));
            EsDot.Fill = new SolidColorBrush(c);
            EsPillText.Foreground = new SolidColorBrush(c);
            EsPillText.Text = !live ? Loc.T("Es_NotResponding")
                : snap.ProcessFound ? Loc.T("Es_Running", Uptime(DateTime.Now - snap.StartedAt)) : Loc.T("Es_RunningNoTime");
            if (!live)
            {
                LblDiagEngine.Text = Loc.T("Set_DiagNotResponding");
                LblDiagEngine.Foreground = Theme.AccentAmber;
                return;
            }

            var h = snap.History;
            var cul = CultureInfo.CurrentCulture;
            List<KeyValuePair<DateTime, double>> Pts(Func<EngineHealth.Sample, double> f) =>
                h.Select(x => new KeyValuePair<DateTime, double>(x.At, f(x))).ToList();
            string Pct(double v) => F1(v) + " %";
            string Mb(double v) => Math.Round(v).ToString(cul) + " " + Loc.T("Es_Mb");
            string Mbit(double v) => F1(v);
            string Cnt(double v) => Math.Round(v).ToString(cul);

            var cpu = Pts(x => x.CpuPct);
            _esCpuV.Text = snap.ProcessFound ? Pct(snap.CpuPct) : "—";
            _esCpuS.Text = "";
            _esCpuC.Set(cpu);
            SetFoot(_esCpuF, cpu, Pct);

            var mem = Pts(x => x.MemMb);
            _esMemV.Text = snap.ProcessFound ? Mb(snap.MemMb) : "—";
            _esMemS.Text = "";
            _esMemC.Set(mem);
            SetFoot(_esMemF, mem, Mb);

            var net = Pts(x => x.DownMbit);
            _esNetV.Text = "↓ " + Mbit(snap.DownMbit);
            _esNetS.Text = "↑ " + Mbit(snap.UpMbit);
            _esNetC.Set(net);
            SetFoot(_esNetF, net, Mbit);

            var con = Pts(x => x.Conns);
            _esConV.Text = snap.Conns.ToString(cul);
            _esConS.Text = "";
            _esConC.Set(con);
            SetFoot(_esConF, con, Cnt);

            // The lines under the cards.
            EsRows.Children.Clear();
            switch (snap.Route)
            {
                case RouteGuard.Verdict.ThroughTun: EsRows.Children.Add(Row("✓", Theme.AccentGreen, Loc.T("Es_TunOk"))); break;
                case RouteGuard.Verdict.Bypassing: EsRows.Children.Add(Row("⚠", Theme.AccentAmber, Loc.T("Es_TunBypass"))); break;
                default: EsRows.Children.Add(Row("—", Theme.TextMuted, Loc.T("Es_TunNone"))); break;
            }
            EsRows.Children.Add(Row("⇅", Theme.TextSecondary, Loc.T("Es_Totals", Bytes(snap.DownTotal), Bytes(snap.UpTotal))));
            var restarts = EngineHealth.RestartsLastDay();
            EsRows.Children.Add(Row("⟳", restarts.Count > 0 ? Theme.AccentAmber : Theme.TextSecondary,
                restarts.Count == 0 ? Loc.T("Es_Restarts", 0)
                    : Loc.T("Es_RestartsLast", restarts.Count, restarts[restarts.Count - 1].Item1.ToString("HH:mm"))));
            var api = string.IsNullOrWhiteSpace(_editing.MihomoApiAddr) ? "127.0.0.1:9090" : _editing.MihomoApiAddr.Trim();
            var ver = new TextBlock { FontSize = 11.5, Margin = new Thickness(20, 2, 0, 0), Text = Loc.T("Es_Version", string.IsNullOrEmpty(_esVer) ? "—" : _esVer, api) };
            ver.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");
            EsRows.Children.Add(ver);
        }

        private static TextBlock Row(string glyph, Brush glyphBrush, string text)
        {
            var t = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            t.Inlines.Add(new Run(glyph) { Foreground = glyphBrush });
            t.Inlines.Add(new Run(" " + text));
            t.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");
            return t;
        }

        private static string Uptime(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (t.TotalDays >= 1) return Loc.T("Es_Days", (int)t.TotalDays, t.Hours);
            if (t.TotalHours >= 1) return Loc.T("Es_Hours", (int)t.TotalHours, t.Minutes);
            return Loc.T("Es_Minutes", Math.Max(1, t.Minutes));
        }

        private static string Bytes(long b)
        {
            var cul = CultureInfo.CurrentCulture;
            double mb = b / 1048576.0;
            if (mb < 1024) return Math.Round(mb).ToString(cul) + " " + Loc.T("Es_Mb");
            return (mb / 1024).ToString("0.00", cul) + " " + Loc.T("Es_Gb");
        }
    }
}
