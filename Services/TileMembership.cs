using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using MihomoLauncher.Models;

namespace MihomoLauncher.Services
{
    // «Содержится в плитках» — the log window's search line (2026-11-28, replaces the route walk
    // there): which tiles list this site / program / folder / template. Only what the tiles HOLD —
    // not whether they are on, not where the traffic goes now.
    public static class TileMembership
    {
        public sealed class Hit
        {
            public AppEntry Tile;
            // Templates of the tile that hold the address: name → list URL (empty: a site typed
            // in by hand, a program, a folder).
            public List<KeyValuePair<string, string>> Templates = new List<KeyValuePair<string, string>>();
        }

        public static List<Hit> Find(AppConfig cfg, string query)
        {
            var q = (query ?? "").Trim().Trim('"', '\'');
            var tiles = (cfg?.Apps ?? new List<AppEntry>()).Where(a => a != null && !a.IsAllTraffic).ToList();
            if (q.Length == 0) return new List<Hit>();
            try
            {
                if (q.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && q.IndexOf('/') < 0) return ForProgram(tiles, q);
                if (q.IndexOf('/') < 0 && (System.Text.RegularExpressions.Regex.IsMatch(q, @"^[A-Za-z]:\\") || q.StartsWith(@"\\")))
                    return ForFolder(tiles, q);
                return ForAddress(tiles, q);
            }
            catch (Exception ex) { Log.Error("tile-membership", ex); return new List<Hit>(); }
        }

        // Tiles holding exactly this template (its list URL).
        public static List<Hit> ForTemplate(AppConfig cfg, string clashUrl)
        {
            var url = (clashUrl ?? "").Trim();
            return (cfg?.Apps ?? new List<AppEntry>())
                .Where(a => a != null && !a.IsAllTraffic && (a.Sites ?? new List<RuleSite>()).Any(s => s != null &&
                    string.Equals((s.ClashRuleUrl ?? "").Trim(), url, StringComparison.OrdinalIgnoreCase)))
                .Select(a => new Hit { Tile = a }).ToList();
        }

        public static string TemplateName(RuleSite s)
        {
            string fallback = "";
            try { fallback = System.IO.Path.GetFileNameWithoutExtension(new Uri(s.ClashRuleUrl).AbsolutePath); } catch { }
            return BlackMatrixCatalog.NameForUrl(s.ClashRuleUrl, fallback);
        }

        // By exe name (that is how the engine routes a program), by the exact file, or inside a
        // folder of the tile when the full path is known.
        private static List<Hit> ForProgram(List<AppEntry> tiles, string q)
        {
            string exe;
            try { exe = System.IO.Path.GetFileName(q); } catch { exe = q; }
            bool full = q.IndexOf('\\') >= 0;
            var hits = new List<Hit>();
            foreach (var t in tiles)
            {
                bool has = (t.Programs ?? new List<RuleProgram>()).Any(p => p != null && !string.IsNullOrWhiteSpace(p.Path) &&
                               string.Equals(SafeName(p.Path), exe, StringComparison.OrdinalIgnoreCase))
                        || (full && (t.Folders ?? new List<RuleFolder>()).Any(f => f != null && f.Path.Length > 0 &&
                               MihomoConfigBuilder.InFolder(q, MihomoConfigBuilder.NormalizeFolder(f.Path))));
                if (has) hits.Add(new Hit { Tile = t });
            }
            return hits;
        }

        // The same folder, or a wider folder of a tile that holds it.
        private static List<Hit> ForFolder(List<AppEntry> tiles, string q)
        {
            var norm = MihomoConfigBuilder.NormalizeFolder(q);
            if (norm.Length == 0) return new List<Hit>();
            return tiles.Where(t => (t.Folders ?? new List<RuleFolder>()).Any(f =>
                {
                    var tf = MihomoConfigBuilder.NormalizeFolder(f?.Path);
                    return tf.Length > 0 && (string.Equals(tf, norm, StringComparison.OrdinalIgnoreCase)
                                             || MihomoConfigBuilder.InFolder(norm + "\\", tf));
                }))
                .Select(t => new Hit { Tile = t }).ToList();
        }

        // A site / link / IP: the tile's typed sites (the host and below) and its templates'
        // lines (DOMAIN, DOMAIN-SUFFIX, DOMAIN-KEYWORD, IP-CIDR).
        private static List<Hit> ForAddress(List<AppEntry> tiles, string q)
        {
            var s = q.IndexOf("://", StringComparison.Ordinal) < 0 ? "http://" + q : q;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u) || string.IsNullOrEmpty(u.Host)) return new List<Hit>();
            var host = u.Host.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            IPAddress ip;
            bool isIp = IPAddress.TryParse(host, out ip);

            var hits = new List<Hit>();
            foreach (var t in tiles)
            {
                Hit hit = null;
                foreach (var site in t.Sites ?? new List<RuleSite>())
                {
                    if (site == null) continue;
                    if (site.HasRuleList)
                    {
                        if ((site.RuleItems ?? new List<string>()).Any(it => ItemMatches(it, host, isIp ? ip : null)))
                        {
                            if (hit == null) hit = new Hit { Tile = t };
                            var name = TemplateName(site);
                            if (!hit.Templates.Any(x => x.Key == name))
                                hit.Templates.Add(new KeyValuePair<string, string>(name, (site.ClashRuleUrl ?? "").Trim()));
                        }
                    }
                    else
                    {
                        var h = MihomoConfigBuilder.HostOf(Normalize(site.Url)).ToLowerInvariant().TrimEnd('.');
                        if (h.Length > 0 && (host == h || host.EndsWith("." + h)) && hit == null) hit = new Hit { Tile = t };
                    }
                }
                if (hit != null) hits.Add(hit);
            }
            return hits;
        }

        private static bool ItemMatches(string item, string host, IPAddress ip)
        {
            if (string.IsNullOrWhiteSpace(item)) return false;
            var parts = item.Split(',');
            if (parts.Length < 2) return false;
            var type = parts[0].Trim().ToUpperInvariant();
            var v = parts[1].Trim().ToLowerInvariant();
            if (v.Length == 0) return false;
            switch (type)
            {
                case "DOMAIN": return ip == null && host == v;
                case "DOMAIN-SUFFIX": return ip == null && (host == v || host.EndsWith("." + v));
                case "DOMAIN-KEYWORD": return ip == null && host.Contains(v);
                case "IP-CIDR":
                case "IP-CIDR6": return ip != null && InCidr(ip, v);
                default: return false;
            }
        }

        private static bool InCidr(IPAddress ip, string cidr)
        {
            var p = cidr.Split('/');
            IPAddress net;
            if (!IPAddress.TryParse(p[0], out net)) return false;
            var a = ip.GetAddressBytes(); var b = net.GetAddressBytes();
            if (a.Length != b.Length) return false;
            int bits;
            if (p.Length < 2 || !int.TryParse(p[1], out bits)) bits = a.Length * 8;
            int full = bits / 8, rest = bits % 8;
            for (int i = 0; i < full && i < a.Length; i++) if (a[i] != b[i]) return false;
            if (rest == 0 || full >= a.Length) return true;
            int mask = 0xFF << (8 - rest) & 0xFF;
            return (a[full] & mask) == (b[full] & mask);
        }

        private static string Normalize(string raw)
        {
            var u = new string((raw ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).Trim().TrimStart('@');
            if (u.Length == 0) return "";
            return u.Contains("://") ? u : "https://" + u;
        }

        private static string SafeName(string path)
        {
            try { return System.IO.Path.GetFileName(path.Trim()); } catch { return ""; }
        }
    }
}
