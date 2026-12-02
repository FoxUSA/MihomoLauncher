using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MihomoLauncher.Services
{
    // Tile conflicts as the person meets them (2026-11-28).
    //
    // A conflict is remembered by its «set of variables»: the pair of tiles and the colliding lines
    // as the tiles show them (a template by name, a typed URL, a program / folder by path) — not by
    // every domain inside a template, so a template that grows does not make a «new» conflict.
    //
    // Each such unit gets the moment it was first seen. Units first seen together (the same pass)
    // for the same pair make ONE card on the «Конфликт URL» tab; a later one — even between the same
    // two tiles — is a card of its own, on top: newest first (2026-11-28: «новый конфликт встаёт
    // таким же отдельным блоком … и встаёт выше»).
    //
    // «Журнал» on the main screen turns red («Конфликт») while some real card has a unit nobody has
    // read; the tab on screen marks everything on it read, for good: the same unit never turns the
    // button red again, even if it goes away and comes back.
    //
    // DataUser\conflicts-seen.txt: «<hash>\t<first seen, UTC ticks>\t<0|1 read>» per unit. Lines of
    // the first version (a bare hash of a whole pair, read) are only consulted for units met for the
    // first time, so what was read then stays read. Not in config.xml: it is about this person's
    // reading, not about how traffic goes, and config.xml may live in a cloud folder.
    public static class ConflictSeen
    {
        public sealed class Block
        {
            public ConflictGroup Group;          // the pair, with only this card's items
            public DateTime FirstSeenUtc;
            public bool Unread;
        }

        private sealed class Entry { public long First; public bool Read; }

        private const int MaxKeys = 5000;
        private static readonly object _lock = new object();
        private static Dictionary<string, Entry> _units;
        private static HashSet<string> _legacy;

        // Raised (on the caller's thread) after something was marked read.
        public static event Action Changed;

        private static string FilePath => Path.Combine(VersionInfo.DataUserDir, "conflicts-seen.txt");

        // The log window asks every 0.7 s, over every colliding domain of a template: hashed once.
        private static readonly Dictionary<string, string> _hashMemo = new Dictionary<string, string>(StringComparer.Ordinal);

        private static string Hash(string raw)
        {
            lock (_hashMemo)
            {
                string h;
                if (_hashMemo.TryGetValue(raw, out h)) return h;
                if (_hashMemo.Count > 50000) _hashMemo.Clear();
                using (var sha = SHA1.Create())
                    h = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-", "").ToLowerInvariant();
                _hashMemo[raw] = h;
                return h;
            }
        }

        private static string UnitKey(ConflictGroup g, RuleConflict i) =>
            Hash((g.Winner?.Id ?? "") + ">" + (g.Loser?.Id ?? "") + "|" + (int)i.Area + "|"
                 + (i.WinnerShow ?? "").ToLowerInvariant() + "|" + (i.LoserShow ?? "").ToLowerInvariant());

        // The first version's key: the pair and all its colliding entries.
        private static string LegacyKey(ConflictGroup g)
        {
            var items = g.Items.Select(i => (int)i.Kind + ":" + (i.WinnerItem ?? "").ToLowerInvariant() + "|" + (i.LoserItem ?? "").ToLowerInvariant())
                               .OrderBy(s => s, StringComparer.Ordinal);
            return Hash((g.Winner?.Id ?? "") + ">" + (g.Loser?.Id ?? "") + "\n" + string.Join("\n", items));
        }

        private static void Load()
        {
            if (_units != null) return;
            _units = new Dictionary<string, Entry>(StringComparer.Ordinal);
            _legacy = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var s = (line ?? "").Trim();
                    if (s.Length == 0) continue;
                    var p = s.Split('\t');
                    long first;
                    if (p.Length >= 3 && long.TryParse(p[1], out first)) _units[p[0]] = new Entry { First = first, Read = p[2] == "1" };
                    else if (p.Length == 1) _legacy.Add(p[0]);
                }
            }
            catch (Exception ex) { Log.Error("conflicts-seen-read", ex); }
        }

        private static void Save()
        {
            try
            {
                var lines = _units.OrderBy(kv => kv.Value.First)
                                  .Select(kv => kv.Key + "\t" + kv.Value.First + "\t" + (kv.Value.Read ? "1" : "0"))
                                  .ToList();
                if (lines.Count > MaxKeys) lines = lines.Skip(lines.Count - MaxKeys).ToList();
                lines.AddRange(_legacy);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
            }
            catch (Exception ex) { Log.Error("conflicts-seen-write", ex); }
        }

        // The cards, newest first. Units met now for the first time are stamped (and saved) here.
        public static List<Block> Blocks(IEnumerable<ConflictGroup> groups)
        {
            var list = (groups ?? Enumerable.Empty<ConflictGroup>()).Where(g => g != null && g.Winner != null && g.Loser != null).ToList();
            var blocks = new List<Tuple<Block, int>>();
            lock (_lock)
            {
                Load();
                long now = DateTime.UtcNow.Ticks;
                bool dirty = false;
                for (int gi = 0; gi < list.Count; gi++)
                {
                    var g = list[gi];
                    string legacy = null;
                    var byFirst = new Dictionary<long, Block>();
                    foreach (var it in g.Items)
                    {
                        var key = UnitKey(g, it);
                        Entry e;
                        if (!_units.TryGetValue(key, out e))
                        {
                            if (legacy == null) legacy = LegacyKey(g);
                            _units[key] = e = new Entry { First = now, Read = _legacy.Contains(legacy) };
                            dirty = true;
                        }
                        Block b;
                        if (!byFirst.TryGetValue(e.First, out b))
                        {
                            b = new Block
                            {
                                Group = new ConflictGroup { Winner = g.Winner, Loser = g.Loser, SameRoute = g.SameRoute },
                                FirstSeenUtc = new DateTime(e.First, DateTimeKind.Utc),
                            };
                            byFirst[e.First] = b;
                            blocks.Add(Tuple.Create(b, gi));
                        }
                        b.Group.Items.Add(it);
                        if (!e.Read) b.Unread = true;
                    }
                }
                if (dirty) Save();
            }
            // Newest on top; met together (e.g. everything there was the first time) — real ones
            // first, then the order the conflicts are found in (the tiles' order).
            return blocks.OrderByDescending(t => t.Item1.FirstSeenUtc)
                         .ThenBy(t => t.Item1.Group.Real ? 0 : 1)
                         .ThenBy(t => t.Item2)
                         .Select(t => t.Item1).ToList();
        }

        // Real cards with something nobody has read yet.
        public static int UnseenCount(IEnumerable<ConflictGroup> groups) => Blocks(groups).Count(b => b.Unread && b.Group.Real);

        // The «Конфликт URL» tab is in front of the person: everything on it is read.
        public static void MarkSeen(IEnumerable<ConflictGroup> groups)
        {
            bool changed = false;
            lock (_lock)
            {
                Load();
                foreach (var g in groups ?? Enumerable.Empty<ConflictGroup>())
                {
                    if (g?.Winner == null || g.Loser == null) continue;
                    foreach (var it in g.Items)
                    {
                        Entry e;
                        if (_units.TryGetValue(UnitKey(g, it), out e) && !e.Read) { e.Read = true; changed = true; }
                    }
                }
                if (changed) Save();
            }
            if (!changed) return;
            try { Changed?.Invoke(); } catch (Exception ex) { Log.Error("conflicts-seen-changed", ex); }
        }
    }
}
