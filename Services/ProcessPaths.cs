using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MihomoLauncher.Services
{
    // Program name → its full path, for the log window's «Куда» cell (2026-11-27). The engine's
    // log line carries only the exe NAME; the path comes from two places:
    //   1) /connections — every poll (GetConnectionStatsAsync) feeds what it saw, so a program
    //      that ever had an open connection this session is known even after it exits;
    //   2) the running processes by that name — for one whose connections all failed (a refused
    //      lookup never becomes a connection).
    // Nothing found → "" (the cell then shows the name alone). A miss is remembered for 30 s so
    // a program spamming hundreds of failed lookups doesn't enumerate processes for each one.
    public static class ProcessPaths
    {
        private static readonly object _lock = new object();
        private static readonly Dictionary<string, string> _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> _misses = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public static void Remember(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string name;
            try { name = Path.GetFileName(path); } catch { return; }
            if (string.IsNullOrEmpty(name)) return;
            lock (_lock) { _paths[name] = path; _misses.Remove(name); }
        }

        public static string Find(string exeName)
        {
            if (string.IsNullOrEmpty(exeName)) return "";
            lock (_lock)
            {
                string p;
                if (_paths.TryGetValue(exeName, out p)) return p;
                DateTime miss;
                if (_misses.TryGetValue(exeName, out miss) && DateTime.UtcNow - miss < TimeSpan.FromSeconds(30)) return "";
            }

            var found = FromRunning(exeName);
            lock (_lock)
            {
                if (found.Length > 0) _paths[exeName] = found;
                else _misses[exeName] = DateTime.UtcNow;
            }
            return found;
        }

        private static string FromRunning(string exeName)
        {
            var bare = exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exeName.Substring(0, exeName.Length - 4) : exeName;
            Process[] procs;
            try { procs = Process.GetProcessesByName(bare); } catch { return ""; }
            try
            {
                foreach (var pr in procs)
                {
                    // Limited-information access works for other elevated processes too, where
                    // MainModule would throw.
                    IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pr.Id);
                    if (h == IntPtr.Zero) continue;
                    try
                    {
                        var sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(h, 0, sb, ref size) && size > 0) return sb.ToString(0, size);
                    }
                    finally { CloseHandle(h); }
                }
            }
            catch { }
            finally { foreach (var pr in procs) try { pr.Dispose(); } catch { } }
            return "";
        }

        // Opens Explorer with the file selected; the folder alone when the file is gone.
        public static void ShowInExplorer(string path)
        {
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                }
            }
            catch (Exception ex) { Log.Error("show-in-explorer", ex); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);
    }
}
