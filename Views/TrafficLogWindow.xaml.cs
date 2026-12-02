using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Data;
using MihomoLauncher.Models;
using MihomoLauncher.Services;
using Wpf.Ui.Controls;
using StackPanel = System.Windows.Controls.StackPanel;
using Border = System.Windows.Controls.Border;
using TextBlock = System.Windows.Controls.TextBlock;

namespace MihomoLauncher.Views
{
    // «Что заблокировано и почему» — a view onto EngineLogStore. It owns no data: the feed runs
    // for the whole life of the launcher, so closing and reopening this window keeps the history.
    public partial class TrafficLogWindow : FluentWindow
    {
        private readonly ICollectionView _view;

        public TrafficLogWindow(AppConfig cfg, bool conflicts = false)
        {
            InitializeComponent();
            _cfg = cfg;
            Title = Loc.T("Log_Title");
            Bar.Title = Title;

            var store = EngineLogStore.Instance;
            _view = CollectionViewSource.GetDefaultView(store.Rows);
            _view.Filter = o => { var r = o as LogRow; return r != null && Fits(r); };

            // Newest first. Rows are deduped, so a repeat only bumps the row it already has —
            // in insertion order the times then read out of sequence (03:27:09, 03:27:15,
            // 03:27:10…). Live sorting moves a bumped row back to the top instead.
            _view.SortDescriptions.Add(new SortDescription("Time", ListSortDirection.Descending));
            var live = _view as ICollectionViewLiveShaping;
            if (live != null && live.CanChangeLiveSorting)
            {
                live.LiveSortingProperties.Add("Time");
                live.IsLiveSorting = true;
            }

            Grid.ItemsSource = _view;
            // «Конфликт» on the main screen opens straight onto the conflicts (2026-11-28).
            if (conflicts) Tabs.SelectedItem = TabConflicts; else Tabs.SelectedIndex = 0;
            UpdateTabHint();
            UpdateTabHeaders();

            // Row counts on the headers, refreshed on a timer rather than on every arrival:
            // during a busy page the feed adds rows several times a second, and recounting the
            // whole list each time would be the most expensive thing this window does.
            _countTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(700),
            };
            _countTimer.Tick += (s, e) => { UpdateTabHeaders(); RecomputeAppGroups(); };
            _countTimer.Start();

            _byApp = _byAppSticky;
            ChkByApp.IsChecked = _byApp;
            RecomputeAppGroups();

            ShowStatus(store.LastStatus);
            store.Status += OnStatus;
            Loc.LanguageChanged += OnLanguageChanged;
            Closed += (s, e) =>
            {
                store.Status -= OnStatus;
                Loc.LanguageChanged -= OnLanguageChanged;
                try { _countTimer.Stop(); } catch { }
                try { _filterTimer?.Stop(); } catch { }
                CancelLive();
            };
        }

        private readonly System.Windows.Threading.DispatcherTimer _countTimer;

        // The headers are built in code (name + count), so a language switch has to redraw
        // them by hand — a DynamicResource would have done it for us.
        private void OnLanguageChanged()
        {
            UpdateTabHeaders();
            UpdateTabHint();
        }

        // "Проблемы ×4" — how many LINES the tab holds. Repeats are already folded into their
        // row (the «Повторов» column), so this counts distinct entries, not events.
        private void UpdateTabHeaders()
        {
            var rows = EngineLogStore.Instance.Rows;
            int problems = 0, ads = 0, outside = 0;
            foreach (var r in rows)
            {
                if (r == null) continue;
                switch (r.Category)
                {
                    case LogCategory.AdBlock: ads++; break;
                    case LogCategory.Outside: outside++; break;
                    case LogCategory.Problem: problems++; break;
                }
            }

            TabProblems.Header = WithCount("Log_TabProblems", problems);
            TabAds.Header = WithCount("Log_TabAds", ads);
            TabOutside.Header = WithCount("Log_TabOutside", outside);
            TabAll.Header = WithCount("Log_TabAll", rows.Count);

            var groups = RuleConflicts.Find(CurrentConfig);
            TabConflicts.Header = WithCount("Log_TabConflicts", ConflictSeen.Blocks(groups).Count(b => b.Group.Real));
            if (CurrentTab == "conflicts") { MarkConflictsRead(groups); RenderConflicts(groups); }
        }

        // The tab is in front of the person: what it lists is read — «Журнал» on the main screen
        // stops being red for these (ConflictSeen). Not while the window is still being built or
        // sits minimized: nobody has seen anything yet.
        private void MarkConflictsRead(List<ConflictGroup> groups)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            ConflictSeen.Blocks(groups);       // a conflict met just now is stamped first
            ConflictSeen.MarkSeen(groups);     // saves (and turns «Журнал» back) only if something was unread
        }

        // «Конфликт» clicked while this window is already open.
        public void ShowConflicts()
        {
            Tabs.SelectedItem = TabConflicts;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private AppConfig CurrentConfig => EngineLogStore.ConfigSource?.Invoke() ?? _cfg;

        // ---------- «Конфликт URL» ----------

        private string _conflictSig;

        private void RenderConflicts(List<ConflictGroup> found)
        {
            // One card per conflict as it was met (ConflictSeen): a later one — even between the same
            // two tiles — is a card of its own, and the newest is on top (2026-11-28).
            var blocks = ConflictSeen.Blocks(found);
            var groups = blocks.Select(b => b.Group).ToList();
            // Rebuilt only when something changed — the header timer calls this every 0.7 s.
            var sig = string.Join(";", blocks.Select(b => b.Group.Winner?.Id + ">" + b.Group.Loser?.Id + "@" + b.FirstSeenUtc.Ticks + ":" + b.Group.Items.Count
                                                         + ":" + b.Group.Winner?.KillSwitch + b.Group.Loser?.RequiresVpn + b.Group.Loser?.KillSwitch + b.Group.SameRoute))
                      + "|" + Loc.Current;
            if (sig == _conflictSig) return;
            _conflictSig = sig;
            ConflictsList.Children.Clear();

            if (groups.Count == 0)
            {
                ConflictsList.Children.Add(new TextBlock
                {
                    Text = Loc.T("Log_ConfNone"),
                    Margin = new Thickness(16, 16, 16, 0),
                    FontSize = 13,
                    Foreground = Theme.TextSecondary,
                    TextWrapping = TextWrapping.Wrap,
                });
                return;
            }

            // 2026-11-28, the user's format, nothing else:
            //   Конфликт адресов / приложений / папок
            //   Плитки: «A» • «B»
            //   Конфликтующие адреса:
            //   Плитка «A»
            //       Шаблон: <name>      — a template's domains are not listed one by one
            //       URL: <as typed>     — a site typed in by hand
            //   Плитка «B» …
            // Programs and folders: their full paths under each tile. Newest first (ConflictSeen.Blocks);
            // the harmless ones (same route, a narrower entry by design) look the same — not dimmed
            // (2026-11-28: «гасишь частично — не надо»); they just never turn «Журнал» red.
            var apps = CurrentConfig?.Apps ?? new List<AppEntry>();
            foreach (var b in blocks)
            {
                var g = b.Group;
                if (g.Winner == null || g.Loser == null) continue;
                bool winnerLeft = apps.IndexOf(g.Winner) <= apps.IndexOf(g.Loser);
                var tiles = winnerLeft ? new[] { g.Winner, g.Loser } : new[] { g.Loser, g.Winner };

                foreach (var area in g.Items.Select(i => i.Area).Distinct())
                {
                    var items = g.Items.Where(i => i.Area == area).ToList();
                    string title = area == ConflictArea.Sites ? "Log_ConfTitleSites" : area == ConflictArea.Apps ? "Log_ConfTitleApps" : "Log_ConfTitleFolders";

                    var sp = new StackPanel();
                    // The title, and in the top right corner a quiet plate with when this conflict
                    // appeared (2026-11-28: «ДД.ММ.ГГГГ ЧЧ:ММ … плашкой»).
                    var head = new System.Windows.Controls.Grid();
                    head.Children.Add(new TextBlock { Text = Loc.T(title), FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextPrimary, VerticalAlignment = VerticalAlignment.Center });
                    head.Children.Add(new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Padding = new Thickness(8, 2, 8, 3),
                        CornerRadius = new CornerRadius(6),
                        Background = Theme.ChipBg,
                        BorderBrush = Theme.ChipBorder,
                        BorderThickness = new Thickness(1),
                        ToolTip = Loc.T("Log_ConfSeenTip"),
                        Child = new TextBlock
                        {
                            Text = b.FirstSeenUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                            FontSize = 12, Foreground = Theme.TextSecondary,
                        },
                    });
                    sp.Children.Add(head);

                    // 1. Плитка: «Google»
                    //       Шаблон: «Google»
                    // in the order of the list; the one with priority — its name in green.
                    var key = g.Winner.Id + ">" + g.Loser.Id + ">" + area + "@" + b.FirstSeenUtc.Ticks;
                    var hidden = new List<UIElement>();
                    for (int k = 0; k < tiles.Length; k++)
                    {
                        var t = tiles[k];
                        var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, 10, 0, 0) };
                        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(22) });
                        row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.Children.Add(new TextBlock { Text = (k + 1) + ".", FontSize = 14, Foreground = Theme.TextMuted });
                        var body = new StackPanel();
                        System.Windows.Controls.Grid.SetColumn(body, 1);
                        row.Children.Add(body);

                        // «1.  Плитка: [Google ⚙]» — the chip opens the tile's editor.
                        var nameRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                        nameRow.Children.Add(new TextBlock
                        {
                            Text = Loc.T("Log_ConfTileLabel"), FontSize = 14, Foreground = Theme.TextSecondary,
                            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
                        });
                        nameRow.Children.Add(TileChip(t, t == g.Winner));
                        body.Children.Add(nameRow);
                        // the number on the chip's line
                        ((TextBlock)row.Children[0]).Margin = new Thickness(0, 4, 0, 0);

                        var lines = SourceElements(items.Select(i => t == g.Winner ? i.WinnerShow : i.LoserShow));
                        for (int n = 0; n < lines.Count; n++)
                        {
                            lines[n].Margin = new Thickness(0, 5, 0, 0);
                            body.Children.Add(lines[n]);
                            if (n >= ConflictLinesShown) hidden.Add(lines[n]);
                        }
                        sp.Children.Add(row);
                    }

                    // A long list: the first few under each tile, the rest behind «Показать все».
                    if (hidden.Count > 0)
                    {
                        var toggle = new TextBlock
                        {
                            FontSize = 13.5, Margin = new Thickness(0, 8, 0, 0), Foreground = Theme.Accent,
                            Cursor = System.Windows.Input.Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
                        };
                        int total = hidden.Count;
                        void Sync()
                        {
                            bool open = _conflictOpen.Contains(key);
                            foreach (var h in hidden) h.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                            toggle.Text = open ? "▾ " + Loc.T("Log_ConfHide") : "▸ " + Loc.T("Log_ConfShowAll", total);
                        }
                        toggle.MouseLeftButtonUp += (s, e) =>
                        {
                            if (!_conflictOpen.Remove(key)) _conflictOpen.Add(key);
                            Sync();
                        };
                        Sync();
                        sp.Children.Add(toggle);
                    }

                    // Who has priority, and why — one line under a hairline.
                    bool exact = items.All(i => i.Kind == ConflictKind.FolderPartial || i.Kind == ConflictKind.FilePartial);
                    string why = exact ? "Log_ConfPrioExact"
                               : winnerLeft ? "Log_ConfPrioOrder"
                               : "Log_ConfPrioDirect";
                    // Both tile names in it are links too ({0} the one with priority, {1} the other).
                    var prio = new TextBlock { FontSize = 13.5, Foreground = Theme.TextSecondary, TextWrapping = TextWrapping.Wrap };
                    var parts = Loc.T(why, "\u0001", "\u0002").Split('\u0001', '\u0002');
                    var template = Loc.T(why, "\u0001", "\u0002");
                    bool loserFirst = template.IndexOf('\u0002') >= 0 && template.IndexOf('\u0002') < template.IndexOf('\u0001');
                    for (int p = 0; p < parts.Length; p++)
                    {
                        if (parts[p].Length > 0) prio.Inlines.Add(new System.Windows.Documents.Run(parts[p]));
                        if (p == parts.Length - 1) break;
                        bool isWinner = (p == 0) != loserFirst;
                        prio.Inlines.Add(TileLink(isWinner ? g.Winner : g.Loser, isWinner));
                    }
                    sp.Children.Add(new Border
                    {
                        Margin = new Thickness(0, 12, 0, 0),
                        Padding = new Thickness(0, 8, 0, 0),
                        BorderBrush = Theme.CardBorder,
                        BorderThickness = new Thickness(0, 1, 0, 0),
                        Child = prio,
                    });

                    ConflictsList.Children.Add(new Border
                    {
                        Margin = new Thickness(10, 10, 10, 0),
                        Padding = new Thickness(14, 10, 14, 12),
                        CornerRadius = new CornerRadius(8),
                        Background = Theme.CardBg,   // a grouped block on the well: raised (2026-11-22)
                        BorderBrush = Theme.CardBorder,
                        BorderThickness = new Thickness(1),
                        Child = sp,
                    });
                }
            }
        }

        // Lines under one tile shown before «Показать все».
        private const int ConflictLinesShown = 5;

        // A tile's side of the conflict, as the tile has it: each template once («Шаблон: Google»),
        // then the sites typed in by hand («URL: …»), then programs / folders by full path.
        // Every value is a link: a template → its list in the browser, a URL → the site, a path →
        // Explorer on it.
        private static List<TextBlock> SourceElements(IEnumerable<string> sources)
        {
            var all = sources.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var lines = new List<TextBlock>();
            foreach (var s in all.Where(x => x.StartsWith(RuleConflicts.SrcTemplate)))
            {
                var f = s.Substring(2).Split('\t');   // name \t list url
                var url = f.Length > 1 ? f[1] : "";
                lines.Add(SourceLine(Loc.T("Log_TplLabel"), "«" + f[0] + "»", url.Length > 0 ? (Action)(() => OpenUrl(url)) : null));
            }
            foreach (var s in all.Where(x => x.StartsWith(RuleConflicts.SrcUrl)))
            {
                var url = s.Substring(2);
                lines.Add(SourceLine("URL:", url, () => OpenUrl(url)));
            }
            foreach (var s in all.Where(x => x.StartsWith(RuleConflicts.SrcPath)))
            {
                var path = s.Substring(2);
                lines.Add(SourceLine("", path, () => ProcessPaths.ShowInExplorer(path)));
            }
            return lines;
        }

        // A tile's name inside a sentence: «Google», a link to its editor (green = priority).
        private System.Windows.Documents.Inline TileLink(AppEntry tile, bool priority) => TileLinks.Link(tile, priority, this);

        // The program's folder under «Куда»: open Explorer with the exe selected.
        private void OnProcessPathClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var row = (sender as FrameworkElement)?.DataContext as LogRow;
            if (row == null || row.ProcessPath.Length == 0) return;
            ProcessPaths.ShowInExplorer(row.ProcessPath);
            e.Handled = true;
        }

        // Which conflict cards are opened up; survives the 0.7 s rebuilds and reopening the window.
        private static readonly HashSet<string> _conflictOpen = new HashSet<string>(StringComparer.Ordinal);

        private static string WithCount(string key, int n)
        {
            var text = Loc.T(key);
            return n > 0 ? text + "  ×" + n : text;
        }

        // Which tab is showing. Ads and foreign direct failures are kept — they were worth
        // seeing — just not mixed in with the launcher's own verdicts, where sixty tracker
        // lines in a row hid the one that mattered.
        private string CurrentTab
        {
            get
            {
                var item = Tabs?.SelectedItem as System.Windows.Controls.TabItem;
                var tag = item?.Tag as string;
                return string.IsNullOrEmpty(tag) ? "problem" : tag;
            }
        }

        private bool Fits(LogRow r)
        {
            // Looking for one address: every row about it, whichever tab it would sit in — a
            // site that "doesn't open" may be in Проблемы, in the ad tab or in Мимо утилиты.
            if (_filter.Length > 0) return Matches(r, _filter);
            if (!FitsTab(r)) return false;
            // Per-app collapse: only the group's representative is shown, and it carries the
            // count of everything folded behind it.
            if (_byApp && !_appRep.ContainsValue(r)) return false;
            return true;
        }

        private bool FitsTab(LogRow r)
        {
            switch (CurrentTab)
            {
                case "ads": return r.Category == LogCategory.AdBlock;
                case "outside": return r.Category == LogCategory.Outside;
                case "all": return true;
                default: return r.Category == LogCategory.Problem;
            }
        }

        // One line per program instead of one per address.
        //
        // The plain dedup folds only rows that are identical (same verdict, host, program and
        // reason). A program that reaches fifty different hosts therefore still produces fifty
        // lines and buries whatever mattered — which is what the user hit. This groups by
        // program + verdict, shows the group's most recent row and hangs «+N» on it.
        //
        // Recomputed on the same 0.7 s timer as the counters (grouping over live data has to be
        // done in one pass; a filter callback is asked about rows one at a time, in no order).
        private void RecomputeAppGroups()
        {
            var previous = new List<LogRow>(_appRep.Values);
            _appRep.Clear();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);

            if (_byApp)
            {
                foreach (var r in EngineLogStore.Instance.Rows)
                {
                    if (r == null || !FitsTab(r)) continue;
                    var key = r.AppKey;
                    int n;
                    counts[key] = counts.TryGetValue(key, out n) ? n + 1 : 1;

                    LogRow best;
                    if (!_appRep.TryGetValue(key, out best) || r.Time > best.Time) _appRep[key] = r;
                }
            }

            // Clear the badge wherever it no longer belongs, then stamp the current winners.
            foreach (var r in previous) if (r != null) r.CollapsedCount = 0;
            foreach (var kv in _appRep)
            {
                int n;
                counts.TryGetValue(kv.Key, out n);
                kv.Value.CollapsedCount = n > 1 ? n - 1 : 0;
            }

            // Only disturb the view when the visible set actually changed.
            bool changed = previous.Count != _appRep.Count;
            if (!changed) foreach (var r in previous) if (!_appRep.ContainsValue(r)) { changed = true; break; }
            if (changed) _view.Refresh();
        }

        private void OnByAppChanged(object sender, RoutedEventArgs e)
        {
            _byApp = ChkByApp?.IsChecked == true;
            _byAppSticky = _byApp;
            RecomputeAppGroups();
            _view.Refresh();
        }

        private bool _byApp;
        private readonly Dictionary<string, LogRow> _appRep = new Dictionary<string, LogRow>(StringComparer.Ordinal);

        // Survives closing and reopening the window — the setting is about how the user reads
        // the log, and re-ticking it every time is exactly the kind of friction this is meant
        // to remove. In memory only, like the log itself.
        private static bool _byAppSticky;

        private void OnTabChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_view == null) return;
            bool conflicts = CurrentTab == "conflicts";
            ConflictsView.Visibility = conflicts ? Visibility.Visible : Visibility.Collapsed;
            Grid.Visibility = conflicts ? Visibility.Collapsed : Visibility.Visible;
            if (conflicts)
            {
                _conflictSig = null;
                var groups = RuleConflicts.Find(CurrentConfig);
                MarkConflictsRead(groups);
                RenderConflicts(groups);
            }
            RecomputeAppGroups();     // groups are per tab, so they change with it
            _view.Refresh();
            UpdateTabHint();
        }

        private void UpdateTabHint()
        {
            if (LblTabHint == null) return;
            switch (CurrentTab)
            {
                case "ads": LblTabHint.Text = Loc.T("Log_HintAds"); break;
                case "outside": LblTabHint.Text = Loc.T("Log_HintOutside"); break;
                case "all": LblTabHint.Text = Loc.T("Log_HintAll"); break;
                case "conflicts": LblTabHint.Text = Loc.T("Log_HintConflicts"); break;
                default: LblTabHint.Text = Loc.T("Log_HintProblems"); break;
            }
        }

        private void OnStatus(string message)
        {
            Dispatcher.Invoke(() => ShowStatus(message));
        }

        private void ShowStatus(string message)
        {
            bool ok = string.IsNullOrWhiteSpace(message);
            // Nothing to say while the stream is fine — the label only speaks up when it isn't.
            LblStatus.Text = ok ? "" : Loc.T("Log_NoEngine");
            // The engine's error text is a whole .NET sentence — useful when something really is
            // wrong, far too long for a line that sits next to the tabs. It lives in the tooltip.
            LblStatus.ToolTip = ok ? null : message;
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            EngineLogStore.Instance.Clear();
        }

        private void OnCopy(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            foreach (var o in _view)
            {
                var r = o as LogRow;
                if (r == null) continue;
                sb.AppendLine(RowLine(r));
            }
            try { Clipboard.SetText(sb.ToString()); } catch { }
        }

        private static string RowLine(LogRow r) =>
            string.Join("\t", r.TimeText, r.CountText, r.VerdictText,
                              r.RuleText, r.ProcessName, r.Host, r.WhyText);

        // Right-click picks the row under the mouse first, so «Копировать строку» copies the row
        // that was clicked, not whichever one happened to be selected. Off a row — no menu.
        private void OnGridRightDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            // A click on a <Run> (the «chrome.exe · Chrome» line) lands on a ContentElement,
            // which has no visual parent — walk its logical parent until we're back in visuals.
            var dep = e.OriginalSource as DependencyObject;
            while (dep != null && !(dep is System.Windows.Controls.DataGridRow))
                dep = dep is System.Windows.Media.Visual
                    ? System.Windows.Media.VisualTreeHelper.GetParent(dep) : LogicalTreeHelper.GetParent(dep);
            var row = dep as System.Windows.Controls.DataGridRow;
            if (row == null) { e.Handled = true; return; }
            row.IsSelected = true;
        }

        private void OnCopyRow(object sender, RoutedEventArgs e)
        {
            var r = Grid.SelectedItem as LogRow;
            if (r == null) return;
            try { Clipboard.SetText(RowLine(r)); } catch { }
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();

        // ---------- search: «куда пойдёт этот адрес» ----------

        private readonly AppConfig _cfg;
        private string _filter = "";
        private System.Windows.Threading.DispatcherTimer _filterTimer;
        private System.Threading.CancellationTokenSource _liveCts;

        private static bool Matches(LogRow r, string f)
        {
            // A path (from «Выбрать»: a program or a folder) is matched on where the program lives.
            if (f.IndexOf('\\') >= 0) return Has(r.ProcessPath, f);
            return Has(r.Host, f) || Has(r.ProcessName, f) || Has(r.RuleText, f);
        }

        private static bool Has(string s, string f) => !string.IsNullOrEmpty(s) && s.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;

        // What the rows are filtered by: the host out of a pasted URL, or the text as typed.
        private static string FilterOf(string text)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) return "";
            Uri u;
            if (t.IndexOf("://", StringComparison.Ordinal) > 0 && Uri.TryCreate(t, UriKind.Absolute, out u) && u.Host.Length > 0)
                return u.Host.Trim('[', ']');
            int slash = t.IndexOf('/');
            return slash > 0 ? t.Substring(0, slash) : t;
        }

        private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_filterTimer == null)
            {
                _filterTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _filterTimer.Tick += (s, a) =>
                {
                    _filterTimer.Stop();
                    _filter = FilterOf(TxtSearch.Text);
                    if (_filter.Length == 0) { ExplainBox.Visibility = Visibility.Collapsed; CancelLive(); }
                    RecomputeAppGroups();
                    _view.Refresh();
                    UpdateFound();
                };
            }
            _filterTimer.Stop();
            _filterTimer.Start();
        }

        private void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Explain(); }
            else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; TxtSearch.Text = ""; }
        }

        private void OnExplain(object sender, RoutedEventArgs e) => Explain();

        // «Выбрать ▾»: the same pickers as the rule editor; the pick goes into the field and is
        // explained — which tile takes this program / folder / template (2026-11-27).
        private void OnPickMenu(object sender, RoutedEventArgs e)
        {
            var menu = new System.Windows.Controls.ContextMenu
            {
                PlacementTarget = BtnPick,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            };
            void Item(string header, Action act)
            {
                var mi = new System.Windows.Controls.MenuItem { Header = header };
                mi.Click += (s, a) => act();
                menu.Items.Add(mi);
            }
            Item(Loc.T("Rule_AddTemplate"), PickTemplate);
            Item(Loc.T("Rule_AddApp"), () =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Rule_PickProgramTitle"), Filter = Loc.T("Rule_PickProgramFilter") };
                if (ofd.ShowDialog(this) == true) ExplainPicked(ofd.FileName);
            });
            Item(Loc.T("Rule_AddProcess"), () =>
            {
                var dlg = new ProcessPickerDialog { Owner = this };
                if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedPath)) ExplainPicked(dlg.SelectedPath);
            });
            Item(Loc.T("Rule_AddFolder"), () =>
            {
                var picked = FolderPicker.Pick(this, Loc.T("Rule_PickFolderTitle"));
                if (!string.IsNullOrWhiteSpace(picked)) ExplainPicked(picked);
            });
            Item("Store", () =>
            {
                var dlg = new StoreAppPickerDialog { Owner = this };
                if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedExe)) ExplainPicked(dlg.SelectedExe);
            });
            menu.IsOpen = true;
        }

        private void ExplainPicked(string text)
        {
            TxtSearch.Text = text;
            Explain();
        }

        // A template: the tiles that hold exactly this list.
        private void PickTemplate()
        {
            var dlg = new LinkTemplatePickerDialog { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Selected == null) return;
            ShowMembership(TileMembership.ForTemplate(CurrentConfig, dlg.Selected.ClashUrl));
        }

        private void UpdateFound()
        {
            if (LblFound == null) return;
            if (_filter.Length == 0) { LblFound.Text = ""; return; }
            int n = 0;
            foreach (var o in _view) n++;
            LblFound.Text = n > 0 ? Loc.T("Log_FoundRows", n) : Loc.T("Log_FoundNone");
        }

        private void CancelLive()
        {
            try { _liveCts?.Cancel(); } catch { }
            _liveCts = null;
        }

        // Enter / «Разобрать» (2026-11-28, simplified on the user's word): only which tiles hold
        // this — «Содержится в плитках:» and the tiles, «Шаблон: …» under a tile when the address
        // came from a template. No route walk, no tile states.
        private void Explain()
        {
            var query = (TxtSearch.Text ?? "").Trim();
            if (query.Length == 0) return;
            _filter = FilterOf(query);
            RecomputeAppGroups();
            _view.Refresh();
            UpdateFound();
            ShowMembership(TileMembership.Find(CurrentConfig, query));
        }

        //   Содержится в плитках:
        //   [Gemini]            ← a chip: its editor, not modal
        //       Шаблон: «Gemini» ← a link: the list in the browser
        private void ShowMembership(List<TileMembership.Hit> hits)
        {
            CancelLive();
            InTilesPanel.Children.Clear();
            if (hits.Count == 0)
            {
                InTilesPanel.Children.Add(new TextBlock { Text = Loc.T("Log_InTilesNone"), FontSize = 14, Foreground = Theme.TextSecondary });
            }
            else
            {
                InTilesPanel.Children.Add(new TextBlock { Text = Loc.T("Log_InTiles"), FontSize = 14, Foreground = Theme.TextSecondary });
                foreach (var h in hits)
                {
                    var chip = TileChip(h.Tile, false);
                    chip.Margin = new Thickness(0, 8, 0, 0);
                    InTilesPanel.Children.Add(chip);
                    foreach (var t in h.Templates)
                    {
                        var line = SourceLine(Loc.T("Log_TplLabel"), "«" + t.Key + "»", () => OpenUrl(t.Value));
                        line.Margin = new Thickness(12, 4, 0, 0);
                        InTilesPanel.Children.Add(line);
                    }
                }
            }
            ExplainBox.Visibility = Visibility.Visible;
        }

        // ---------- links ----------

        // A tile's name as a chip (TileLinks.Chip): click opens its editor, not modal.
        private FrameworkElement TileChip(AppEntry tile, bool priority) => TileLinks.Chip(tile, priority, this);

        // «Шаблон: «Google»», «URL: https://…» — the label quiet, the value a link (accent,
        // underlined under the mouse). A path: no label, click shows it in Explorer.
        private static TextBlock SourceLine(string label, string value, Action open)
        {
            var tb = new TextBlock { FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
            if (!string.IsNullOrEmpty(label))
                tb.Inlines.Add(new System.Windows.Documents.Run(label + " ") { Foreground = Theme.TextSecondary });
            var link = new System.Windows.Documents.Run(value) { Foreground = Theme.Accent };
            var span = new System.Windows.Documents.Span(link) { Cursor = System.Windows.Input.Cursors.Hand };
            span.MouseEnter += (s, e) => span.TextDecorations = TextDecorations.Underline;
            span.MouseLeave += (s, e) => span.TextDecorations = null;
            span.MouseLeftButtonUp += (s, e) => { e.Handled = true; open?.Invoke(); };
            tb.Inlines.Add(span);
            return tb;
        }

        private static void OpenUrl(string url)
        {
            var u = (url ?? "").Trim();
            if (u.Length == 0) return;
            if (!u.Contains("://")) u = "https://" + u;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error("open-url", ex); }
        }
    }
}
