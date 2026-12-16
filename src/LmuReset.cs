// LMU helpers for active reset: start LMU without anti-cheat, anti-cheat checks, and the player's telemetry.
// The reset itself is in LmuPoseReset.cs (ported from Inactive Reset), the layout search in LmuMotion.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class LmuResetLearned
    {
        public string Build = "";
        public int OriOff = int.MinValue, VelOff = int.MinValue, RotOff = int.MinValue;   // bytes from the position, int.MinValue = not found
        public bool Floats;          // position stored as floats instead of doubles
        public string Notes = "";
    }

    public class LmuReset
    {
        public const string Exe = "Le Mans Ultimate";
        public Action<string> Log = delegate { };

        // ---------------- launching without anti-cheat ----------------
        public static string GameDir()
        {
            foreach (var lib in ActiveReset.SteamLibraries())
            {
                string p = Path.Combine(lib, "steamapps", "common", "Le Mans Ultimate");
                if (File.Exists(Path.Combine(p, "Le Mans Ultimate.exe"))) return p;
            }
            return null;
        }

        /// The Steam build id of the installed LMU (offsets are kept per build).
        public static string BuildId()
        {
            try
            {
                foreach (var lib in ActiveReset.SteamLibraries())
                {
                    string f = Path.Combine(lib, "steamapps", "appmanifest_2399420.acf");
                    if (!File.Exists(f)) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(f), "\"buildid\"\\s+\"(\\d+)\"");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }
            return "unknown";
        }

        static bool Running(string name)
        {
            try { var p = Process.GetProcessesByName(name); bool any = p.Length > 0; foreach (var x in p) x.Dispose(); return any; }
            catch { return false; }
        }

        /// Easy Anti-Cheat is running (LMU started the normal way, possibly online): reset is off.
        public static bool AntiCheatRunning() { return Running("EasyAntiCheat_EOS") || Running("EasyAntiCheat") || Running("start_protected_game"); }
        public static bool GameRunning() { return Running(Exe); }

        /// Starts LMU without anti-cheat (offline only). Returns an error, or null when started.
        /// Every check is made before anything starts (Inactive Reset's launch gates), so a refusal changes nothing.
        public static string StartOffline()
        {
            if (GameRunning()) return AntiCheatRunning() ? "LMU is already running with anti-cheat. Quit it first, then press this again." : "LMU is already running without anti-cheat.";
            // anti-cheat left over from a protected start (or another game) would keep active reset off in the session about to start
            if (AntiCheatRunning()) return "Easy Anti-Cheat is still running (from LMU's last start or another game). Wait for it to close, then press this again.";
            // LMU's exe is Steam-wrapped: without Steam it shows an error and exits, well after the button was pressed
            if (!Running("steam")) return "Steam isn't running. Start Steam first: LMU won't start without it.";
            string dir = GameDir();
            if (dir == null) return "Le Mans Ultimate wasn't found in your Steam libraries.";
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(dir, "Le Mans Ultimate.exe")) { WorkingDirectory = dir, UseShellExecute = true });
                return null;
            }
            catch (Exception ex) { return "Could not start LMU: " + ex.Message; }
        }

        // ---------------- the player's telemetry (for finding and checking) ----------------
        public static bool ReadPlayer(out LmuTelemetry tel)
        {
            tel = default(LmuTelemetry);
            try
            {
                using (var m = MemoryMappedFile.OpenExisting(LmuLayout.MapName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                {
                    var head = new byte[4];
                    v.ReadArray(LmuLayout.TelemOff, head, 0, 4);
                    if (head[2] == 0 || head[1] >= LmuLayout.MaxVehicles) return false;
                    var b = new byte[LmuLayout.TelSize];
                    v.ReadArray(LmuLayout.TelemInfoOff + head[1] * LmuLayout.TelSize, b, 0, b.Length);
                    tel = Sims.Get<LmuTelemetry>(b, 0);
                    return true;
                }
            }
            catch { return false; }
        }

        /// The player's scoring line from LMU's shared memory (lap distance, sector, pits, lap counting), for diagnosis.
        public static string PlayerScoring()
        {
            try
            {
                using (var m = MemoryMappedFile.OpenExisting(LmuLayout.MapName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                {
                    var b = new byte[LmuLayout.Total];
                    v.ReadArray(0, b, 0, b.Length);
                    var si = Sims.Get<LmuScoringInfo>(b, LmuLayout.ScoringOff);
                    int n = Math.Max(0, Math.Min(LmuLayout.MaxVehicles, si.mNumVehicles));
                    for (int i = 0; i < n; i++)
                    {
                        var s = Sims.Get<LmuVehicleScoring>(b, LmuLayout.VehOff + i * LmuLayout.VehSize);
                        if (s.mIsPlayer == 0) continue;
                        return string.Format("scoring: lapDist {0:0} of {1:0}, sector {2}, laps {3}, inPits {4}, countLapFlag {5}, lastLap {6:0.000}, time behind next {7:0.0}, ET {8:0.0}",
                            s.mLapDist, si.mLapDist, s.mSector, s.mTotalLaps, s.mInPits, s.mCountLapFlag, s.mLastLapTime, s.mTimeBehindNext, si.mCurrentET);
                    }
                    return "scoring: no player entry";
                }
            }
            catch (Exception ex) { return "scoring: " + ex.Message; }
        }

        /// --lmu-probe layout|status: read-only checks (finds the layout, reads your car's slot and bodies; writes nothing).
        public static int Cli(string[] args)
        {
            string cmd = args.Length > 1 ? args[1] : "status";
            try
            {
                Console.WriteLine("LMU running: " + GameRunning() + ", anti-cheat running: " + AntiCheatRunning());
                using (var r = new LmuPoseReset())
                {
                    r.Log = Console.WriteLine;
                    r.Attach(Console.WriteLine);
                    if (cmd == "wheels") { Console.WriteLine(r.DumpWheels()); return 0; }
                    if (cmd == "tyrenodes") { Console.WriteLine(r.FindTyreNodes()); return 0; }
                    if (cmd == "tyrearrays") { Console.WriteLine(r.DescribeTyreArrays()); return 0; }
                    if (cmd == "grid") { Console.WriteLine(r.GridReport()); return 0; }
                    if (cmd == "tyres") { Console.WriteLine(r.TyreReport()); return 0; }
                    if (cmd == "values" || cmd == "values-paused")
                    {
                        int n = 10; if (args.Length > 2) int.TryParse(args[2], out n);
                        Console.WriteLine(r.FindValues(n, cmd == "values-paused", Console.WriteLine));
                        return 0;
                    }
                    Console.WriteLine(r.Describe());
                    int secs = 5; if (args.Length > 2) int.TryParse(args[2], out secs);
                    for (int i = 0; i < secs; i++) { Console.WriteLine(PlayerScoring()); System.Threading.Thread.Sleep(1000); }
                }
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("ERROR: " + ex.Message); return 1; }
        }
    }
}