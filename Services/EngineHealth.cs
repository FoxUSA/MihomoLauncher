using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using MihomoLauncher.Models;

namespace MihomoLauncher.Services
{
    // «Состояние движка» in Settings → Mihomo (2026-11-28): how the engine is doing right now —
    // uptime, CPU, memory, traffic, connections, the tunnel, restarts — polled every 2 s only while
    // that tab is on screen. Charts in the «Здоровье сервера» style (MiniChart).
    //
    // The engine runs as a service under SYSTEM: this (user) process may not open it — OpenProcess
    // and Process.StartTime say «access denied» (measured 2026-11-28). The system process list
    // (NtQuerySystemInformation, what Task Manager reads) has its start time, CPU time and private
    // working set without opening anything. Traffic and connections come from the engine's own
    // /connections.
    public static class EngineHealth
    {
        public sealed class Sample
        {
            public DateTime At;
            public double CpuPct, MemMb, DownMbit, UpMbit, Conns;
        }

        public sealed class Snapshot
        {
            public bool ProcessFound;
            public DateTime StartedAt;          // local
            public double CpuPct, MemMb;
            public bool ApiOk;
            public double DownMbit, UpMbit;
            public long DownTotal, UpTotal;
            public int Conns;
            public RouteGuard.Verdict Route = RouteGuard.Verdict.Unknown;
            public List<Sample> History = new List<Sample>();
        }

        // One sample per 2 s, as long as the charts show.
        private const int Keep = 150;   // 5 minutes — the charts' window (TimeChart.Window)
        private static readonly List<Sample> _history = new List<Sample>();
        private static long _lastCpuTicks = -1;
        private static DateTime _lastCpuAt;
        private static long _lastStart;
        private static long _lastDown = -1, _lastUp = -1;
        private static DateTime _lastTotalsAt;
        private static string _tunDevice;

        // The TUN device name the main window learned (RouteGuard needs it); empty = ask the engine.
        public static string TunDevice { get => _tunDevice; set { if (!string.IsNullOrEmpty(value)) _tunDevice = value; } }

        public static async Task<Snapshot> PollAsync(AppConfig cfg)
        {
            var snap = new Snapshot();
            var now = DateTime.UtcNow;

            // ---- the process ----
            var exe = (cfg?.MihomoExePath ?? "").Trim();
            string image = exe.Length > 0 ? Path.GetFileName(exe) : "mihomo-windows-amd64.exe";
            ProcInfo pi;
            if (ReadProcess(image, out pi))
            {
                snap.ProcessFound = true;
                snap.StartedAt = DateTime.FromFileTime(pi.CreateTime);
                snap.MemMb = pi.PrivateWs / 1048576.0;
                // CPU: the process's CPU time over wall time, across all cores (Task Manager's %).
                if (_lastCpuTicks >= 0 && _lastStart == pi.CreateTime)
                {
                    double wall = (now - _lastCpuAt).TotalSeconds;
                    if (wall > 0.2)
                        snap.CpuPct = Math.Max(0, (pi.CpuTicks - _lastCpuTicks) / 1e7 / wall / Environment.ProcessorCount * 100);
                }
                _lastCpuTicks = pi.CpuTicks;
                _lastCpuAt = now;
                _lastStart = pi.CreateTime;
            }
            else { _lastCpuTicks = -1; _lastStart = 0; }

            // ---- the engine's own counters ----
            var totals = await new MihomoController(cfg).GetTotalsAsync().ConfigureAwait(false);
            if (totals != null)
            {
                snap.ApiOk = true;
                snap.DownTotal = totals.Item1;
                snap.UpTotal = totals.Item2;
                snap.Conns = totals.Item3;
                double secs = (now - _lastTotalsAt).TotalSeconds;
                // Counters fall back when the engine restarts: no speed for that step.
                if (_lastDown >= 0 && secs > 0.2 && totals.Item1 >= _lastDown && totals.Item2 >= _lastUp)
                {
                    snap.DownMbit = (totals.Item1 - _lastDown) * 8 / 1e6 / secs;
                    snap.UpMbit = (totals.Item2 - _lastUp) * 8 / 1e6 / secs;
                }
                _lastDown = totals.Item1;
                _lastUp = totals.Item2;
                _lastTotalsAt = now;

                if (string.IsNullOrEmpty(_tunDevice))
                {
                    try { TunDevice = await new MihomoController(cfg).GetTunDeviceAsync().ConfigureAwait(false); } catch { }
                }
            }
            else _lastDown = _lastUp = -1;

            try { snap.Route = RouteGuard.Check(_tunDevice); } catch { }

            if (snap.ProcessFound || snap.ApiOk)
            {
                lock (_history)
                {
                    _history.Add(new Sample
                    {
                        At = DateTime.Now, CpuPct = snap.CpuPct, MemMb = snap.MemMb,
                        DownMbit = snap.DownMbit, UpMbit = snap.UpMbit, Conns = snap.Conns,
                    });
                    if (_history.Count > Keep) _history.RemoveRange(0, _history.Count - Keep);
                    snap.History = _history.ToList();
                }
            }
            return snap;
        }

        // ---------- restarts the launcher did (the watchdog) ----------

        private static string RestartsPath => Path.Combine(VersionInfo.DataUserDir, "engine-restarts.txt");
        private static readonly object _rlock = new object();

        // «2026-11-28T14:02:11<TAB>reason» per line, the last 200 kept.
        public static void NoteRestart(string reason)
        {
            try
            {
                lock (_rlock)
                {
                    var lines = File.Exists(RestartsPath) ? File.ReadAllLines(RestartsPath).Where(l => l.Length > 0).ToList() : new List<string>();
                    lines.Add(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + "\t" + (reason ?? "").Replace("\t", " ").Replace("\n", " "));
                    if (lines.Count > 200) lines = lines.Skip(lines.Count - 200).ToList();
                    Directory.CreateDirectory(Path.GetDirectoryName(RestartsPath));
                    File.WriteAllLines(RestartsPath, lines);
                }
            }
            catch (Exception ex) { Log.Error("engine-restart-note", ex); }
        }

        // The launcher's restarts of the engine in the last 24 h, oldest first.
        public static List<Tuple<DateTime, string>> RestartsLastDay()
        {
            var list = new List<Tuple<DateTime, string>>();
            try
            {
                lock (_rlock)
                {
                    if (!File.Exists(RestartsPath)) return list;
                    var since = DateTime.Now.AddDays(-1);
                    foreach (var l in File.ReadAllLines(RestartsPath))
                    {
                        int t = l.IndexOf('\t');
                        DateTime at;
                        if (t < 0 || !DateTime.TryParseExact(l.Substring(0, t), "yyyy-MM-ddTHH:mm:ss", null, System.Globalization.DateTimeStyles.None, out at)) continue;
                        if (at >= since) list.Add(Tuple.Create(at, l.Substring(t + 1)));
                    }
                }
            }
            catch { }
            return list;
        }

        // ---------- the system process list ----------

        private struct ProcInfo { public long CreateTime, CpuTicks, PrivateWs; }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returned);

        private const int SystemProcessInformation = 5;
        private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

        // SYSTEM_PROCESS_INFORMATION: NextEntryOffset @0, WorkingSetPrivateSize @8, CreateTime @32,
        // UserTime @40, KernelTime @48, ImageName (UNICODE_STRING) @56 — the same in 32 and 64 bit
        // up to there; the name's Buffer pointer sits after Length/MaximumLength, aligned to a pointer.
        private static bool ReadProcess(string imageName, out ProcInfo info)
        {
            info = default(ProcInfo);
            int len = 1 << 20;
            IntPtr buf = IntPtr.Zero;
            try
            {
                for (int tries = 0; tries < 5; tries++)
                {
                    buf = Marshal.AllocHGlobal(len);
                    int ret;
                    int st = NtQuerySystemInformation(SystemProcessInformation, buf, len, out ret);
                    if (st == 0) break;
                    Marshal.FreeHGlobal(buf);
                    buf = IntPtr.Zero;
                    if (st != StatusInfoLengthMismatch) return false;
                    len = Math.Max(len * 2, ret + 65536);
                }
                if (buf == IntPtr.Zero) return false;

                long off = 0;
                bool found = false;
                while (true)
                {
                    IntPtr e = new IntPtr(buf.ToInt64() + off);
                    int next = Marshal.ReadInt32(e, 0);
                    ushort nameLen = (ushort)Marshal.ReadInt16(e, 56);
                    IntPtr nameBuf = Marshal.ReadIntPtr(e, 56 + IntPtr.Size);
                    if (nameBuf != IntPtr.Zero && nameLen > 0)
                    {
                        var name = Marshal.PtrToStringUni(nameBuf, nameLen / 2);
                        if (string.Equals(name, imageName, StringComparison.OrdinalIgnoreCase))
                        {
                            long create = Marshal.ReadInt64(e, 32);
                            // Two engines (a stale one): the newest is the live one.
                            if (!found || create > info.CreateTime)
                            {
                                info.CreateTime = create;
                                info.CpuTicks = Marshal.ReadInt64(e, 40) + Marshal.ReadInt64(e, 48);
                                info.PrivateWs = Marshal.ReadInt64(e, 8);
                                found = true;
                            }
                        }
                    }
                    if (next == 0) break;
                    off += next;
                }
                return found;
            }
            catch { return false; }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
        }
    }
}
