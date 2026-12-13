// AC EVO across all screens: EVO's borderless full screen only fills one monitor, so GhostCoach stretches its window over the whole
// desktop (what Resize Raccoon did by hand). Only when EVO's own log says it is borderless and the window exactly fills one monitor.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace GhostCoach
{
    public partial class MainWindow
    {
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out SpanRect r);
        [DllImport("user32.dll", EntryPoint = "SetWindowPos")] static extern bool SpanSetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct SpanRect { public int L, T, R, B; public int W { get { return R - L; } } public int H { get { return B - T; } } }
        [StructLayout(LayoutKind.Sequential)] struct SpanMonInfo { public int Size; public SpanRect Mon, Work; public uint Flags; }
        delegate bool SpanMonProc(IntPtr mon, IntPtr hdc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, SpanMonProc proc, IntPtr data);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref SpanMonInfo info);

        static System.Collections.Generic.List<SpanRect> SpanMonitors()
        {
            var res = new System.Collections.Generic.List<SpanRect>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, d, r, x) => { var mi = new SpanMonInfo { Size = Marshal.SizeOf(typeof(SpanMonInfo)) }; if (GetMonitorInfo(m, ref mi)) res.Add(mi.Mon); return true; }, IntPtr.Zero);
            return res;
        }

        DateTime _spanCheck = DateTime.MinValue;
        int _spanTries; DateTime _spanFirst = DateTime.MinValue; bool _spanGaveUp;

        /// EVO's window mode from its newest log (WindowMode_Borderless, ...), or null when there's no log.
        static string EvoWindowMode()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "ACE", "Logs");
                var f = new DirectoryInfo(dir).GetFiles("log-*.txt").OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                if (f == null) return null;
                string mode = null;
                using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        int i = line.IndexOf("WindowMode_", StringComparison.Ordinal);
                        if (i < 0) continue;
                        int j = i; while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                        mode = line.Substring(i, j - i);
                    }
                }
                return mode;
            }
            catch { return null; }
        }

        /// Called from the 2 s EVO tick while EVO runs.
        void EvoSpanTick()
        {
            if (!_cfg.EvoSpanScreens || !_cfg.GameOn(Sims.AcEvo) || _spanGaveUp) return;
            var screens = SpanMonitors();
            if (screens.Count < 2) return;
            var all = new SpanRect { L = screens.Min(s => s.L), T = screens.Min(s => s.T), R = screens.Max(s => s.R), B = screens.Max(s => s.B) };
            if (screens.Any(s => s.H != all.H || s.T != all.T)) return;   // only side-by-side screens of one height
            using (var p = EvoReset.Game())
            {
                if (p == null) { _spanTries = 0; return; }
                IntPtr h = p.MainWindowHandle;
                if (h == IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h)) return;
                SpanRect r; if (!GetWindowRect(h, out r)) return;
                if (r.L == all.L && r.T == all.T && r.W == all.W && r.H == all.H) return;   // already across all screens
                if (!screens.Any(s => s.L == r.L && s.T == r.T && s.W == r.W && s.H == r.H)) return;   // not filling one screen: leave it
                string mode = EvoWindowMode();
                if (mode != "WindowMode_Borderless") return;   // windowed or exclusive full screen: not ours to move
                if ((DateTime.UtcNow - _spanFirst).TotalSeconds > 60) { _spanFirst = DateTime.UtcNow; _spanTries = 0; }
                if (++_spanTries > 3) { _spanGaveUp = true; _ctl.Log("EVO screens: EVO keeps moving its window back, stopped stretching it until GhostCoach restarts."); return; }
                bool ok = SpanSetWindowPos(h, IntPtr.Zero, all.L, all.T, all.W, all.H, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
                _ctl.Log(string.Format("EVO screens: stretched EVO from {0}x{1} to {2}x{3} at {4},{5}{6}.", r.W, r.H, all.W, all.H, all.L, all.T, ok ? "" : " (failed)"));
            }
        }

        UIElement EvoSpanCard()
        {
            var cfg = _cfg;
            var c = Card("Across all screens", "EVO's borderless full screen only fills one screen. With this on, GhostCoach stretches EVO's window over all your screens when it starts, like Resize Raccoon does, so you don't need to run it.");
            Body(c).Children.Add(Toggle("Stretch EVO across all screens", "Only when EVO's display mode is borderless full screen and the window fills exactly one screen. Windowed and exclusive full screen are left alone. Set EVO's resolution to the full width (for you 7680 x 1440) so it renders all of it.",
                cfg.EvoSpanScreens, v => { cfg.EvoSpanScreens = v; cfg.Save(); _spanGaveUp = false; _spanTries = 0; }));
            return c;
        }
    }
}
