using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using MihomoLauncher.Models;
using MihomoLauncher.Services;

namespace MihomoLauncher.Views
{
    // «Уже есть в другой плитке» (2026-11-27): adding a line that ANOTHER tile already has — the
    // same site, template, program, folder or Store app — says which tile, once, as a notice. The
    // line is still added. Exact matches only (google.com vs mail.google.com is not one: that is
    // the «Конфликт URL» tab's business).
    public partial class EditRuleDialog
    {
        // The tiles other than this one, from the live config (EngineLogStore.ConfigSource).
        private List<AppEntry> OtherTiles()
        {
            List<AppEntry> apps = null;
            try { apps = EngineLogStore.ConfigSource?.Invoke()?.Apps; } catch { }
            return (apps ?? new List<AppEntry>())
                .Where(a => a != null && !a.IsAllTraffic && (_editing == null || a.Id != _editing.Id))
                .ToList();
        }

        private async Task NoteElsewhereAsync(string shown, Func<AppEntry, bool> has)
        {
            List<AppEntry> tiles;
            try { tiles = OtherTiles().Where(has).GroupBy(a => a.Id).Select(g => g.First()).ToList(); }
            catch (Exception ex) { Log.Error("rule-elsewhere", ex); return; }
            if (tiles.Count == 0) return;
            // The tiles in the sentence are chips that open their editors, as in the log's conflict
            // cards (2026-11-28, TileLinks.Chip): «… уже есть в плитке [Chrome ⚙]».
            var text = new System.Windows.Controls.TextBlock
            {
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Theme.OverlayBody,
            };
            var parts = Loc.T("Rule_Elsewhere", shown, "\u0001").Split('\u0001');
            for (int p = 0; p < parts.Length; p++)
            {
                if (parts[p].Length > 0) text.Inlines.Add(new System.Windows.Documents.Run(parts[p]));
                if (p == parts.Length - 1) break;
                for (int i = 0; i < tiles.Count; i++)
                {
                    if (i > 0) text.Inlines.Add(new System.Windows.Documents.Run(", "));
                    // The chip of the log's conflict cards (2026-11-28: «вот в таком виде мы
                    // указываем ссылку на плитку»), standing in the line of text.
                    var chip = TileLinks.Chip(tiles[i], false, this);
                    chip.Margin = new Thickness(2, 2, 2, 2);
                    text.Inlines.Add(new System.Windows.Documents.InlineUIContainer(chip) { BaselineAlignment = BaselineAlignment.Center });
                }
            }
            await OverlayDialog.ConfirmContentAsync(this, Loc.T("Rule_ElsewhereTitle"), text, "OK", null, 400).ConfigureAwait(true);
        }

        // The site as a host: «https://www.Example.com/x» → «example.com».
        private static string SiteKey(string url)
        {
            var h = MihomoConfigBuilder.HostOf(NormalizeUrl(url)).ToLowerInvariant().TrimEnd('.');
            return h.StartsWith("www.") ? h.Substring(4) : h;
        }

        private static string ExeName(string path)
        {
            try { return System.IO.Path.GetFileName((path ?? "").Trim()); } catch { return ""; }
        }

        private Task NoteProgramElsewhereAsync(string path, string aumid)
        {
            var exe = ExeName(path);
            aumid = (aumid ?? "").Trim();
            var shown = exe.Length > 0 ? exe : aumid;
            // The engine routes a program by its exe name — the same name in another tile is the
            // same program there, wherever its copy lies.
            return NoteElsewhereAsync(shown, a => (a.Programs ?? new List<RuleProgram>()).Any(p => p != null && (
                (aumid.Length > 0 && string.Equals((p.Aumid ?? "").Trim(), aumid, StringComparison.OrdinalIgnoreCase)) ||
                (exe.Length > 0 && string.Equals(ExeName(p.Path), exe, StringComparison.OrdinalIgnoreCase)))));
        }

        private Task NoteFolderElsewhereAsync(string path) =>
            NoteElsewhereAsync(path, a => (a.Folders ?? new List<RuleFolder>()).Any(f => f != null &&
                string.Equals(MihomoConfigBuilder.NormalizeFolder(f.Path), path, StringComparison.OrdinalIgnoreCase)));

        private Task NoteTemplateElsewhereAsync(string name, string clashUrl) =>
            NoteElsewhereAsync(name, a => (a.Sites ?? new List<RuleSite>()).Any(s => s != null &&
                !string.IsNullOrEmpty(s.ClashRuleUrl) && string.Equals(s.ClashRuleUrl.Trim(), (clashUrl ?? "").Trim(), StringComparison.OrdinalIgnoreCase)));

        // A typed site is checked when the box is left — not on every keystroke. Each row says it
        // once per address; leaving for «Сохранить» says nothing (the window is closing).
        private readonly Dictionary<ItemRow, string> _siteNoted = new Dictionary<ItemRow, string>();

        private async void OnSiteUrlLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var row = (sender as FrameworkElement)?.DataContext as ItemRow;
            if (row == null || _saving || ReferenceEquals(e.NewFocus, BtnSave)) return;
            var key = SiteKey(row.Url);
            if (key.Length == 0 || !key.Contains(".")) return;
            string was;
            if (_siteNoted.TryGetValue(row, out was) && was == key) return;
            _siteNoted[row] = key;
            await NoteElsewhereAsync(key, a => (a.Sites ?? new List<RuleSite>()).Any(s => s != null &&
                string.IsNullOrEmpty(s.ClashRuleUrl) && SiteKey(s.Url) == key)).ConfigureAwait(true);
        }
    }
}
