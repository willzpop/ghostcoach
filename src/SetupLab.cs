// Setup builder, part 1: what GhostCoach remembers about every stint you drive.
//  * A "run" is one stint with one setup: the setup values, the conditions, your clean laps, and what the car did
//    (tyre temperatures and pressures, steering compared with the fast drivers, counter-steer, wheelspin, ABS,
//    ride heights, top speed).
//  * iRacing: runs come from your telemetry files (.ibt), which hold the setup you drove and 60 Hz car data.
//    New files are read in the background, so the builder learns from every session without you doing anything.
//  * Other sims: runs are collected live (tyres, ABS, lap times). Assetto Corsa's setup comes from its last.ini.
//  * Runs are kept per car in Documents\GhostCoach\setuplab\<sim>\<car>\runs.json. SetupBrain.cs learns from them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class SetupRun
    {
        public string Id = "", Sim = "", Car = "", CarName = "", Track = "", TrackName = "", When = "", SetupName = "", Source = "";
        public Dictionary<string, string> Setup = new Dictionary<string, string>();     // "Chassis.LeftFront.Camber" -> "-4.0°"
        public Dictionary<string, double> M = new Dictionary<string, double>();         // what the car did (see SetupLab.MetricNames)
        public int Laps;
        public double Best, Pace;            // best clean lap, and the average of the best three (0 = none)
        public double TrackTemp, AirTemp;
        public bool Wet;

        public double Get(string m) { double v; return M.TryGetValue(m, out v) ? v : double.NaN; }
        public bool Has(string m) { return M.ContainsKey(m); }
        public DateTime Time { get { DateTime d; return DateTime.TryParse(When, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue; } }
    }

    public class SetupRunFile { public List<SetupRun> Runs = new List<SetupRun>(); public Dictionary<string, string> Seen = new Dictionary<string, string>(); }

    public static class SetupLab
    {
        public static string RootOverride;
        public static string Root { get { return RootOverride ?? Path.Combine(Controller.DataRoot, "setuplab"); } }
        public static Action<string> Log = delegate { };
        static readonly object Gate = new object();
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static string SimFolder(string sim) { return string.IsNullOrEmpty(sim) || sim == Sims.IRacing ? "iracing" : sim; }
        public static string CarDir(string sim, string car) { return Path.Combine(Root, SimFolder(sim), Sims.SafeName(car)); }
        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        // ---------------- store ----------------
        public static SetupRunFile LoadFile(string sim, string car)
        {
            lock (Gate)
            {
                string f = Path.Combine(CarDir(sim, car), "runs.json");
                try { if (File.Exists(f)) { var r = Ser().Deserialize<SetupRunFile>(File.ReadAllText(f)); if (r != null) { if (r.Runs == null) r.Runs = new List<SetupRun>(); if (r.Seen == null) r.Seen = new Dictionary<string, string>(); return r; } } }
                catch (Exception ex) { Log("Setup builder: couldn't read " + f + ": " + ex.Message); }
                return new SetupRunFile();
            }
        }

        public static List<SetupRun> Runs(string sim, string car) { return LoadFile(sim, car).Runs.OrderBy(r => r.Time).ToList(); }

        static void SaveFile(string sim, string car, SetupRunFile file)
        {
            lock (Gate)
            {
                string dir = CarDir(sim, car);
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "runs.json"), tmp = f + ".tmp";
                File.WriteAllText(tmp, Ser().Serialize(file));
                if (File.Exists(f)) File.Delete(f);
                File.Move(tmp, f);
            }
        }

        public static void AddRun(SetupRun run)
        {
            lock (Gate)
            {
                var file = LoadFile(run.Sim, run.Car);
                file.Runs.RemoveAll(r => r.Id == run.Id);
                file.Runs.Add(run);
                SaveFile(run.Sim, run.Car, file);
            }
        }

        /// Every car GhostCoach has runs for: sim folder, car folder.
        public static List<KeyValuePair<string, string>> Cars()
        {
            var res = new List<KeyValuePair<string, string>>();
            if (!Directory.Exists(Root)) return res;
            foreach (var s in Directory.GetDirectories(Root))
                foreach (var c in Directory.GetDirectories(s))
                    if (File.Exists(Path.Combine(c, "runs.json"))) res.Add(new KeyValuePair<string, string>(Path.GetFileName(s), Path.GetFileName(c)));
            return res;
        }

        // ---------------- iRacing: learn from telemetry files ----------------
        static bool _syncing;
        public static bool Syncing { get { return _syncing; } }
        public static event Action Synced = delegate { };

        /// Reads iRacing telemetry files that haven't been read yet (newest first). Safe to call often.
        /// onlyPrefix limits it to one car/track ("bmwm4evogt4_bathurst"); maxFiles limits how many new files per call.
        public static int SyncIbt(string onlyPrefix, int maxFiles)
        {
            if (_syncing) return 0;
            _syncing = true;
            int added = 0;
            try
            {
                string dir = IbtReader.TelemetryDir;
                if (!Directory.Exists(dir)) return 0;
                var files = new DirectoryInfo(dir).GetFiles("*.ibt").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                var cache = new Dictionary<string, SetupRunFile>();
                int done = 0;
                foreach (var fi in files)
                {
                    if (done >= maxFiles) break;
                    string name = fi.Name.ToLowerInvariant();
                    if (onlyPrefix != null && !name.StartsWith(onlyPrefix.ToLowerInvariant())) continue;
                    if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 20) continue;      // still being written
                    int us = name.IndexOf('_');
                    if (us <= 0) continue;
                    string car = name.Substring(0, us);
                    SetupRunFile file;
                    if (!cache.TryGetValue(car, out file)) cache[car] = file = LoadFile(Sims.IRacing, car);
                    string stamp = fi.Length.ToString(IC), seen;
                    if (file.Seen.TryGetValue(fi.Name, out seen) && seen == stamp) continue;
                    done++;
                    SetupRun run = null;
                    try { if (fi.Length > 3000000) run = FromIbt(fi.FullName); }
                    catch (Exception ex) { Log("Setup builder: couldn't read " + fi.Name + ": " + ex.Message); }
                    lock (Gate)
                    {
                        file = LoadFile(Sims.IRacing, car);
                        file.Seen[fi.Name] = stamp;
                        file.Runs.RemoveAll(r => r.Id == fi.Name);
                        if (run != null && run.Laps > 0) { file.Runs.Add(run); added++; }
                        SaveFile(Sims.IRacing, car, file);
                        cache[car] = file;
                    }
                    if (run != null && run.Laps > 0)
                        Log("Setup builder learned from " + fi.Name + ": " + run.Laps + " clean laps, best " + GhostInstaller.FormatLapTime(run.Best) + ", setup " + run.SetupName);
                }
            }
            finally { _syncing = false; }
            if (added > 0) Synced();
            return added;
        }

        class Ibt
        {
            public int Rows, Tick;
            public string Yaml = "";
            public Dictionary<string, float[]> C = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            public bool Has(string n) { return C.ContainsKey(n); }
            public float[] this[string n] { get { float[] a; return C.TryGetValue(n, out a) ? a : null; } }
        }

        static readonly string[] Wheels = { "LF", "RF", "LR", "RR" };

        static Ibt LoadIbt(string path)
        {
            var want = new List<string> { "SessionTime", "Lap", "LapDistPct", "LapLastLapTime", "IsOnTrack", "OnPitRoad", "PlayerTrackSurface", "Speed", "Throttle", "Brake",
                "SteeringWheelAngle", "YawRate", "LatAccel", "BrakeABSactive", "CFSRrideHeight", "TrackTempCrew", "AirTemp", "TrackWetness", "FuelLevel",
                "dcBrakeBias", "dcTractionControl", "dcABS", "PlayerCarMyIncidentCount" };
            foreach (var w in Wheels) want.AddRange(new[] { w + "pressure", w + "tempL", w + "tempM", w + "tempR", w + "rideHeight", w + "speed", w + "shockDefl" });
            var d = new Ibt();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (var br = new BinaryReader(fs))
            {
                var head = br.ReadBytes(144);
                if (head.Length < 144) return d;
                d.Tick = BitConverter.ToInt32(head, 8);
                int siLen = BitConverter.ToInt32(head, 16), siOff = BitConverter.ToInt32(head, 20);
                int numVars = BitConverter.ToInt32(head, 24), varHdr = BitConverter.ToInt32(head, 28);
                int bufLen = BitConverter.ToInt32(head, 36), bufOff = BitConverter.ToInt32(head, 52);
                if (bufLen <= 0 || bufOff <= 0) return d;
                int rows = (int)((fs.Length - bufOff) / bufLen);
                if (siLen > 0 && siOff > 0)
                {
                    fs.Position = siOff;
                    var b = br.ReadBytes(siLen);
                    int end = Array.IndexOf(b, (byte)0); if (end < 0) end = b.Length;
                    d.Yaml = Encoding.GetEncoding(1252).GetString(b, 0, end);
                }
                var types = new List<int>(); var offs = new List<int>(); var cols = new List<float[]>();
                fs.Position = varHdr;
                for (int i = 0; i < numVars; i++)
                {
                    var vh = br.ReadBytes(144);
                    int e = Array.IndexOf(vh, (byte)0, 16, 32);
                    string name = Encoding.ASCII.GetString(vh, 16, (e < 0 ? 48 : e) - 16);
                    if (BitConverter.ToInt32(vh, 8) != 1 || !want.Contains(name)) continue;
                    var arr = new float[rows];
                    d.C[name] = arr; cols.Add(arr); types.Add(BitConverter.ToInt32(vh, 0)); offs.Add(BitConverter.ToInt32(vh, 4));
                }
                fs.Position = bufOff;
                var row = new byte[bufLen];
                int n = 0;
                for (; n < rows; n++)
                {
                    int got = 0;
                    while (got < bufLen) { int k = fs.Read(row, got, bufLen - got); if (k <= 0) break; got += k; }
                    if (got < bufLen) break;
                    for (int c = 0; c < cols.Count; c++)
                    {
                        int o = offs[c];
                        switch (types[c])
                        {
                            case 0: case 1: cols[c][n] = row[o]; break;
                            case 2: case 3: cols[c][n] = BitConverter.ToInt32(row, o); break;
                            case 4: cols[c][n] = BitConverter.ToSingle(row, o); break;
                            case 5: cols[c][n] = (float)BitConverter.ToDouble(row, o); break;
                        }
                    }
                }
                d.Rows = n;
            }
            return d;
        }

        static double Median(List<double> v) { if (v.Count == 0) return double.NaN; var s = v.OrderBy(x => x).ToList(); return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }
        static double Pctl(List<double> v, double p) { if (v.Count == 0) return double.NaN; var s = v.OrderBy(x => x).ToList(); return s[Math.Max(0, Math.Min(s.Count - 1, (int)Math.Round(p * (s.Count - 1))))]; }
        static void Put(SetupRun r, string k, double v) { if (!double.IsNaN(v) && !double.IsInfinity(v)) r.M[k] = Math.Round(v, 3); }

        /// One telemetry file -> one run. Null when the file has no usable data.
        public static SetupRun FromIbt(string path)
        {
            var d = LoadIbt(path);
            string[] need = { "SessionTime", "Lap", "LapDistPct", "Speed", "Throttle", "Brake", "SteeringWheelAngle" };
            if (d.Rows < 600 || need.Any(n => !d.Has(n))) return null;
            var ctx = SessionContext.Parse(d.Yaml, 0);
            if (string.IsNullOrEmpty(ctx.CarPath)) return null;
            var run = new SetupRun { Id = Path.GetFileName(path), Sim = Sims.IRacing, Car = ctx.CarPath, CarName = ctx.CarName, Track = ctx.TrackDir, TrackName = ctx.TrackDisplay + (string.IsNullOrEmpty(ctx.TrackConfig) ? "" : " " + ctx.TrackConfig),
                When = File.GetLastWriteTime(path).ToString("s", IC), Source = "ibt" };
            var setup = CarSetup.Parse(d.Yaml);
            run.SetupName = setup.Name;
            foreach (var v in setup.Values)
            {
                if (v.Key.StartsWith("Last") || v.Key.Contains("Tread") || v.Key.Contains("CornerWeight") || v.Key == "DashDisplayPage") continue;
                run.Setup[v.Path + "." + v.Key] = v.Value.Replace("Â", "");
            }

            float[] t = d["SessionTime"], lap = d["Lap"], pct = d["LapDistPct"], spd = d["Speed"], thr = d["Throttle"], brk = d["Brake"], sw = d["SteeringWheelAngle"];
            float[] onTrack = d["IsOnTrack"], pit = d["OnPitRoad"], last = d["LapLastLapTime"], inc = d["PlayerCarMyIncidentCount"], surf = d["PlayerTrackSurface"];
            int rows = d.Rows, hz = d.Tick > 0 ? d.Tick : 60;

            // clean laps: iRacing counted the lap (its own lap time matches), never in the pits, no incident points
            var laps = new List<int[]>(); var times = new List<double>();
            int s0 = 0;
            for (int i = 1; i <= rows; i++)
            {
                if (i < rows && lap[i] == lap[s0]) continue;
                int e = i;       // rows [s0, e)
                if (e - s0 > hz * 20 && e < rows)
                {
                    bool ok = true;
                    for (int k = s0; k < e && ok; k++)
                        if ((onTrack != null && onTrack[k] == 0) || (pit != null && pit[k] != 0) || (surf != null && surf[k] == 0)) ok = false;
                    if (ok && inc != null && inc[e - 1] > inc[s0]) ok = false;
                    if (ok && pct[s0] > 0.05) ok = false;
                    double dur = t[e - 1] - t[s0] + 1.0 / hz;
                    if (ok && last != null)
                    {
                        double lt = last[Math.Min(rows - 1, e + hz)];
                        if (lt <= 0 || Math.Abs(lt - dur) > 0.5) ok = false; else dur = lt;
                    }
                    if (ok) { laps.Add(new[] { s0, e }); times.Add(dur); }
                }
                s0 = i;
            }
            run.Laps = laps.Count;
            if (d.Has("TrackTempCrew")) run.TrackTemp = Math.Round(d["TrackTempCrew"].Take(rows).Average(), 1);
            if (d.Has("AirTemp")) run.AirTemp = Math.Round(d["AirTemp"].Take(rows).Average(), 1);
            if (d.Has("TrackWetness")) run.Wet = d["TrackWetness"].Take(rows).Max() >= 3;
            if (laps.Count == 0) return run;
            // a lap far off the pace (traffic, a slide, a slow cool-down lap) says little about the setup
            double fastest = times.Min();
            for (int i = laps.Count - 1; i >= 0; i--) if (times[i] > fastest * 1.04) { laps.RemoveAt(i); times.RemoveAt(i); }
            run.Laps = laps.Count;
            run.Best = Math.Round(fastest, 3);
            run.Pace = Math.Round(times.OrderBy(x => x).Take(3).Average(), 3);
            int bestLap = times.IndexOf(times.Min());

            // in-car dials as you actually ran them (the garage value is only where they started)
            Action<string, string> dial = (chan, keyPart) =>
            {
                if (!d.Has(chan)) return;
                double v = d[chan][laps[laps.Count - 1][1] - 1];
                foreach (var k in run.Setup.Keys.Where(x => x.IndexOf(keyPart, StringComparison.OrdinalIgnoreCase) >= 0).ToList())
                {
                    double old = CarSetup.Num(run.Setup[k]);
                    if (double.IsNaN(old) || Math.Abs(old - v) < 0.01) continue;
                    run.Setup[k] = Regex.Replace(run.Setup[k], @"[-+]?\d+(\.\d+)?", v.ToString(run.Setup[k].Contains(".") ? "0.0" : "0", IC), RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
                }
            };
            dial("dcBrakeBias", "BrakePressureBias"); dial("dcTractionControl", "TcSetting"); dial("dcABS", "AbsSetting");

            var idx = new List<int>();
            foreach (var l in laps) for (int k = l[0]; k < l[1]; k++) idx.Add(k);

            // ---- tyres: surface temperature across the tread and hot pressure ----
            double tF = 0, tR = 0; int nT = 0;
            for (int w = 0; w < 4; w++)
            {
                string W = Wheels[w];
                if (!d.Has(W + "tempL") || !d.Has(W + "tempM") || !d.Has(W + "tempR")) continue;
                float[] l = d[W + "tempL"], m = d[W + "tempM"], r = d[W + "tempR"];
                bool left = W[0] == 'L';
                double si = 0, sm = 0, so = 0, mn = 1e9, mx = -1e9;
                foreach (int k in idx) { double inner = left ? r[k] : l[k], outer = left ? l[k] : r[k]; si += inner; sm += m[k]; so += outer; if (m[k] < mn) mn = m[k]; if (m[k] > mx) mx = m[k]; }
                if (mx - mn < 2) continue;                  // not live in this car
                si /= idx.Count; sm /= idx.Count; so /= idx.Count;
                Put(run, "io_" + W, si - so); Put(run, "mid_" + W, sm - (si + so) / 2); Put(run, "t_" + W, (si + sm + so) / 3);
                if (w < 2) tF += (si + sm + so) / 3; else tR += (si + sm + so) / 3;
                nT++;
            }
            if (nT == 4)
            {
                Put(run, "io_F", (run.Get("io_LF") + run.Get("io_RF")) / 2); Put(run, "io_R", (run.Get("io_LR") + run.Get("io_RR")) / 2);
                Put(run, "mid_F", (run.Get("mid_LF") + run.Get("mid_RF")) / 2); Put(run, "mid_R", (run.Get("mid_LR") + run.Get("mid_RR")) / 2);
                Put(run, "tF", tF / 2); Put(run, "tR", tR / 2); Put(run, "tFR", tF / 2 - tR / 2);
            }
            var lastLap = laps[laps.Count - 1];
            for (int w = 0; w < 4; w++)
            {
                string W = Wheels[w];
                if (!d.Has(W + "pressure")) continue;
                var p = d[W + "pressure"];
                double sum = 0; for (int k = lastLap[0]; k < lastLap[1]; k++) sum += p[k];
                double hot = sum / (lastLap[1] - lastLap[0]);
                if (Math.Abs(hot - p[0]) < 0.5) continue;        // not live
                Put(run, "hotP_" + W, hot);
            }
            if (run.Has("hotP_LF") && run.Has("hotP_RF")) Put(run, "hotP_F", (run.Get("hotP_LF") + run.Get("hotP_RF")) / 2);
            if (run.Has("hotP_LR") && run.Has("hotP_RR")) Put(run, "hotP_R", (run.Get("hotP_LR") + run.Get("hotP_RR")) / 2);

            // ---- braking and traction ----
            if (d.Has("BrakeABSactive"))
            {
                var abs = d["BrakeABSactive"]; int nb = 0, na = 0;
                foreach (int k in idx) if (brk[k] > 0.2) { nb++; if (abs[k] > 0) na++; }
                if (nb > 50) Put(run, "absFrac", (double)na / nb);
            }
            if (Wheels.All(w => d.Has(w + "speed")))
            {
                float[] lf = d["LFspeed"], rf = d["RFspeed"], lr = d["LRspeed"], rr = d["RRspeed"];
                var slip = new List<double>(); var lockv = new List<double>();
                foreach (int k in idx)
                {
                    double f = (lf[k] + rf[k]) / 2, r = (lr[k] + rr[k]) / 2;
                    if (thr[k] > 0.5 && spd[k] > 10 && spd[k] < 45 && f > 5) slip.Add((r - f) / f * 100);
                    if (brk[k] > 0.2 && spd[k] > 15) lockv.Add((spd[k] - Math.Min(lf[k], rf[k])) / spd[k] * 100);
                }
                if (slip.Count > 100) Put(run, "exitSlip", Pctl(slip, 0.95));
                if (lockv.Count > 100) Put(run, "frontLock", Pctl(lockv, 0.95));
            }

            // ---- platform ----
            double vmax = 0; foreach (int k in idx) if (spd[k] > vmax) vmax = spd[k];
            var vmaxes = laps.Select(l => { double m = 0; for (int k = l[0]; k < l[1]; k++) if (spd[k] > m) m = spd[k]; return m * 3.6; }).ToList();
            Put(run, "vmax", Median(vmaxes));
            if (d.Has("CFSRrideHeight")) { var v = new List<double>(); var a = d["CFSRrideHeight"]; for (int j = 0; j < idx.Count; j += 3) v.Add(a[idx[j]] * 1000); Put(run, "splitterP1", Pctl(v, 0.01)); }
            if (Wheels.All(w => d.Has(w + "rideHeight")))
            {
                float[] a = d["LFrideHeight"], b = d["RFrideHeight"], c = d["LRrideHeight"], e2 = d["RRrideHeight"];
                double sf = 0, sr = 0; int n = 0; var fmin = new List<double>(); var rmin = new List<double>();
                for (int j = 0; j < idx.Count; j++)
                {
                    int k = idx[j];
                    if (spd[k] > vmax * 0.9) { sf += (a[k] + b[k]) / 2; sr += (c[k] + e2[k]) / 2; n++; }
                    if (j % 3 == 0) { fmin.Add(Math.Min(a[k], b[k]) * 1000); rmin.Add(Math.Min(c[k], e2[k]) * 1000); }
                }
                if (n > 20) { Put(run, "rhF_fast", sf / n * 1000); Put(run, "rhR_fast", sr / n * 1000); Put(run, "rake_fast", (sr - sf) / n * 1000); }
                Put(run, "rhF_p1", Pctl(fmin, 0.01)); Put(run, "rhR_p1", Pctl(rmin, 0.01));
            }
            if (d.Has("FuelLevel") && laps.Count > 0)
            {
                var fl = d["FuelLevel"]; var use = laps.Select(l => (double)(fl[l[0]] - fl[l[1] - 1])).Where(x => x > 0.05).ToList();
                if (use.Count > 0) Put(run, "fuelPerLap", Median(use));
            }

            // ---- balance: steering compared with what the yaw rate needs, and counter-steer ----
            if (d.Has("YawRate") && d.Has("LatAccel"))
            {
                float[] yaw = d["YawRate"], lat = d["LatAccel"];
                double sxx = 0, sxy = 0; int nk = 0;
                foreach (int k in idx)
                {
                    double al = Math.Abs(lat[k]);
                    if (al < 1 || al > 4 || spd[k] < 12 || spd[k] > 40 || brk[k] > 0.05) continue;
                    double x = yaw[k] / spd[k]; sxx += x * x; sxy += x * sw[k]; nk++;
                }
                double kfit = nk > 200 && sxx > 0 ? sxy / sxx : double.NaN;      // steering wheel angle per (yaw rate / speed) with no slip
                // corners = speed minima of the best lap
                var cps = new List<double>();
                int b0 = laps[bestLap][0], b1 = laps[bestLap][1], win = (int)(hz * 1.5);
                for (int i = b0 + win; i < b1 - win; i++)
                {
                    bool min = true;
                    for (int k = i - win; k <= i + win && min; k++) if (spd[k] < spd[i]) min = false;
                    if (!min) continue;
                    double before = 0; for (int k = Math.Max(b0, i - hz * 7); k < i; k++) if (spd[k] > before) before = spd[k];
                    if ((before - spd[i]) * 3.6 < 12) continue;
                    if (cps.Count == 0 || pct[i] - cps[cps.Count - 1] > 0.008) cps.Add(pct[i]);
                    i += win;
                }
                var usSlow = new List<double>(); var usFast = new List<double>(); var usMed = new List<double>();
                var cornerInfo = new List<double[]>();        // pct, median min speed (m/s)
                if (!double.IsNaN(kfit))
                {
                    foreach (double cp in cps)
                    {
                        var us = new List<double>(); var vm = new List<double>();
                        foreach (var l in laps)
                        {
                            int i = NearestPct(pct, l[0], l[1], cp);
                            int lo = Math.Max(l[0], i - hz * 5 / 2), hi = Math.Min(l[1] - 1, i + hz * 5 / 2), im = lo;
                            for (int k = lo; k <= hi; k++) if (spd[k] < spd[im]) im = k;
                            vm.Add(spd[im]);
                            var vals = new List<double>(); double ys = 0;
                            int a = Math.Max(l[0], im - hz * 2 / 3), b = Math.Min(l[1] - 1, im + hz * 2 / 3);
                            for (int k = a; k <= b; k++) ys += yaw[k];
                            double sign = Math.Sign(ys);
                            if (sign == 0) continue;
                            for (int k = a; k <= b; k++) if (spd[k] > 5) vals.Add((sw[k] - kfit * yaw[k] / spd[k]) * sign * 180 / Math.PI);
                            if (vals.Count > 5) us.Add(Median(vals));
                        }
                        if (us.Count == 0) continue;
                        double v = Median(vm) * 3.6, u = Median(us);
                        cornerInfo.Add(new[] { cp, Median(vm) });
                        if (v < 120) usSlow.Add(u); else if (v >= 150) usFast.Add(u); else usMed.Add(u);
                    }
                    if (usSlow.Count > 0) Put(run, "usSlow", usSlow.Average());
                    if (usMed.Count > 0) Put(run, "usMed", usMed.Average());
                    if (usFast.Count > 0) Put(run, "usFast", usFast.Average());
                }
                // counter-steer: the wheel pointing against the turn for at least 0.15 s
                int entry = 0, exit = 0, need2 = Math.Max(3, hz * 15 / 100);
                foreach (var l in laps)
                {
                    int runLen = 0; bool onThr = false;
                    for (int k = l[0]; k < l[1]; k++)
                    {
                        bool cs = spd[k] > 15 && Math.Abs(yaw[k]) > 0.15 && Math.Abs(sw[k]) > 0.10 && Math.Sign(sw[k]) != Math.Sign(yaw[k]);
                        if (cs) { if (runLen == 0) onThr = thr[k] > 0.3; runLen++; }
                        else { if (runLen >= need2) { if (onThr) exit++; else entry++; } runLen = 0; }
                    }
                }
                Put(run, "overExit", (double)exit / laps.Count); Put(run, "overEntry", (double)entry / laps.Count);

                // ---- against the fast drivers' laps GhostCoach has for this car and track ----
                try { CompareWithReference(run, ctx, d, laps, cps, hz); } catch (Exception ex) { Log("Setup builder: reference comparison failed: " + ex.Message); }
            }
            return run;
        }

        static int NearestPct(float[] pct, int a, int b, double p)
        {
            int lo = a, hi = b - 1;
            while (lo < hi) { int m = (lo + hi) / 2; if (pct[m] < p) lo = m + 1; else hi = m; }
            return lo;
        }

        /// Largest steering angle held for about `win` samples between lo and hi.
        static double SmoothPeak(float[] sw, int lo, int hi, int win)
        {
            double peak = 0;
            for (int k = lo; k + win <= hi; k++)
            {
                double s = 0; for (int q = k; q < k + win; q++) s += Math.Abs(sw[q]);
                if (s / win > peak) peak = s / win;
            }
            return peak;
        }

        static void CompareWithReference(SetupRun run, SessionContext ctx, Ibt d, List<int[]> laps, List<double> cps, int hz)
        {
            string dir = ctx.ComboDir(Controller.DataRoot, "reference");
            if (!Directory.Exists(dir)) return;
            double len = ctx.TrackLengthM > 0 ? ctx.TrackLengthM : 5000;
            var refs = new List<LapTrace>();
            foreach (var f in Directory.GetFiles(dir, "*.csv"))
            {
                try { string info; var tr = LapTrace.FromCsv(File.ReadAllText(f), len, out info); if (tr != null && tr.LapTime > 0 && tr.Steer.Any(x => Math.Abs(x) > 0.05)) refs.Add(tr); } catch { }
            }
            if (refs.Count == 0) return;
            int N = LapTrace.N;
            float[] pct = d["LapDistPct"], spd = d["Speed"], sw = d["SteeringWheelAngle"];
            Put(run, "refLaps", refs.Count);
            Put(run, "paceVsRef", run.Best - Median(refs.Select(r => r.LapTime).ToList()));
            Put(run, "vmaxVsRef", run.Get("vmax") - Median(refs.Select(r => r.V.Max() * 3.6).ToList()));
            var slow = new List<double>(); var fast = new List<double>(); var dvSlow = new List<double>(); var dvFast = new List<double>();
            foreach (double cp in cps)
            {
                int bin = (int)Math.Round(cp * N), w = Math.Max(2, N / 400);
                var mine = new List<double>(); var mineV = new List<double>();
                foreach (var l in laps)
                {
                    int i = NearestPct(pct, l[0], l[1], cp), a = Math.Max(l[0], i - hz / 4), b = Math.Min(l[1] - 1, i + hz / 4);
                    double s = 0, vmin = 1e9;
                    int lo = Math.Max(l[0], i - hz), hi = Math.Min(l[1] - 1, i + hz);
                    for (int k = lo; k <= hi; k++) { if (spd[k] < vmin) vmin = spd[k]; }
                    s = SmoothPeak(sw, lo, hi, Math.Max(3, hz / 4));
                    mine.Add(s); mineV.Add(vmin);
                }
                var rs = new List<double>(); var rv = new List<double>();
                foreach (var r in refs)
                {
                    double vmin = 1e9; int at = bin;
                    for (int k = Math.Max(0, bin - 4 * w); k <= Math.Min(N, bin + 4 * w); k++) if (r.V[k] < vmin) { vmin = r.V[k]; at = k; }
                    // the same one second either side of the slowest point, in bins at that speed
                    int span = Math.Max(2, (int)Math.Round(Math.Max(5, vmin) / r.MetersPerBin));
                    double peak = 0;
                    for (int k = Math.Max(0, at - span); k <= Math.Min(N, at + span); k++)
                    {
                        double s = 0; int n = 0;
                        for (int q = Math.Max(0, k - span / 8); q <= Math.Min(N, k + span / 8); q++) { s += Math.Abs(r.Steer[q]); n++; }
                        if (s / n > peak) peak = s / n;
                    }
                    rs.Add(peak); rv.Add(vmin);
                }
                double refSteer = Median(rs), refV = Median(rv), myV = Median(mineV);
                if (refSteer < 0.3) continue;              // barely a corner: the ratio would be noise
                double ratio = Math.Max(0.7, Math.Min(1.5, Median(mine) / refSteer)), dv = (myV - refV) * 3.6;
                if (refV * 3.6 < 130) { slow.Add(ratio); dvSlow.Add(dv); } else if (refV * 3.6 >= 150) { fast.Add(ratio); dvFast.Add(dv); }
            }
            if (slow.Count > 0) { Put(run, "steerRefSlow", slow.Average()); Put(run, "vminRefSlow", dvSlow.Average()); }
            if (fast.Count > 0) { Put(run, "steerRefFast", fast.Average()); Put(run, "vminRefFast", dvFast.Average()); }
        }

        // ---------------- Assetto Corsa setup files (plain text) ----------------
        public static string AcSetupsDir(string car) { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Assetto Corsa", "setups", car); }

        /// AC writes the setup you are driving to setups\<car>\<track>\last.ini. Newest one for this car, or null.
        public static string AcLastIni(string car, double maxAgeHours)
        {
            string dir = AcSetupsDir(car);
            if (!Directory.Exists(dir)) return null;
            var f = Directory.GetFiles(dir, "last.ini", SearchOption.AllDirectories).Select(x => new FileInfo(x)).OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            return f != null && (DateTime.UtcNow - f.LastWriteTimeUtc).TotalHours <= maxAgeHours ? f.FullName : null;
        }

        public static Dictionary<string, string> ReadAcIni(string path)
        {
            var res = new Dictionary<string, string>();
            string sec = null;
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith("[") && line.EndsWith("]")) { sec = line.Substring(1, line.Length - 2); continue; }
                if (sec == null || sec == "CAR" || sec == "__EXT_PATCH") continue;
                if (line.StartsWith("VALUE=", StringComparison.OrdinalIgnoreCase)) res[sec] = line.Substring(6).Trim();
            }
            return res;
        }

        /// Writes a copy of an AC setup with some values changed. Returns the new file's path.
        public static string WriteAcIni(string basePath, Dictionary<string, string> changes, string name)
        {
            var lines = File.ReadAllLines(basePath).ToList();
            string sec = null;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i].Trim();
                if (line.StartsWith("[") && line.EndsWith("]")) { sec = line.Substring(1, line.Length - 2); continue; }
                string v;
                if (sec != null && line.StartsWith("VALUE=", StringComparison.OrdinalIgnoreCase) && changes.TryGetValue(sec, out v)) lines[i] = "VALUE=" + v;
            }
            string outPath = Path.Combine(Path.GetDirectoryName(basePath), Sims.SafeName(name) + ".ini");
            File.WriteAllLines(outPath, lines);
            return outPath;
        }
    }

    /// Collects a run live, for sims without telemetry files: tyre temperatures and pressures, ABS, lap times.
    /// A run ends when you enter the pits, leave the car or change session.
    public class SetupLive
    {
        readonly object _lock = new object();
        SessionContext _ctx;
        double[] _sI = new double[4], _sM = new double[4], _sO = new double[4], _sP = new double[4];
        int _n, _nP, _brake, _abs;
        double _tt, _at; int _nc;
        bool _wet;
        readonly List<double> _laps = new List<double>();
        DateTime _start = DateTime.MinValue;
        public Action<string> Log = delegate { };

        public void Process(Frame f, SessionContext ctx)
        {
            if (f == null) return;
            if (ctx == null || ctx.IsIRacing) return;                      // iRacing runs come from its telemetry files
            lock (_lock)
            {
                if (_ctx != null && _ctx.Key != ctx.Key) Flush();
                bool driving = f.Connected && f.OnTrack && !f.OnPitRoad;
                if (!driving) { if (_n > 0 || _laps.Count > 0) Flush(); return; }
                _ctx = ctx;
                if (f.Speed < 15) return;
                if (_start == DateTime.MinValue) _start = DateTime.Now;
                if (f.TyreI != null && f.TyreM != null && f.TyreO != null)
                {
                    for (int w = 0; w < 4; w++) { _sI[w] += f.TyreI[w]; _sM[w] += f.TyreM[w]; _sO[w] += f.TyreO[w]; }
                    _n++;
                    if (f.TyrePress != null && f.TyrePress.All(x => x > 0)) { for (int w = 0; w < 4; w++) _sP[w] += f.TyrePress[w]; _nP++; }
                }
                if (f.Brake > 0.2) { _brake++; if (f.Abs) _abs++; }
                if (!double.IsNaN(f.Cond.TrackTempC)) { _tt += f.Cond.TrackTempC; _at += double.IsNaN(f.Cond.AirTempC) ? 0 : f.Cond.AirTempC; _nc++; }
                if (f.Cond.IsWet) _wet = true;
            }
        }

        public void OnLap(LapRecord r) { if (r != null && r.Valid && r.LapTime > 0) lock (_lock) _laps.Add(r.LapTime); }

        public void Flush()
        {
            lock (_lock)
            {
                try
                {
                    if (_ctx != null && _laps.Count > 0)
                    {
                        double fastest = _laps.Min();
                        var laps = _laps.Where(x => x <= fastest * 1.04).OrderBy(x => x).ToList();
                        var run = new SetupRun { Id = "live-" + _start.ToString("yyyyMMdd-HHmmss"), Sim = _ctx.Sim, Car = _ctx.CarPath, CarName = _ctx.CarName, Track = _ctx.TrackDir,
                            TrackName = _ctx.TrackDisplay, When = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), Source = "live", Laps = laps.Count,
                            Best = Math.Round(fastest, 3), Pace = Math.Round(laps.Take(3).Average(), 3), Wet = _wet };
                        if (_nc > 0) { run.TrackTemp = Math.Round(_tt / _nc, 1); run.AirTemp = Math.Round(_at / _nc, 1); }
                        string[] W = { "LF", "RF", "LR", "RR" };
                        if (_n > 100)
                        {
                            for (int w = 0; w < 4; w++)
                            {
                                double i = _sI[w] / _n, m = _sM[w] / _n, o = _sO[w] / _n;
                                run.M["io_" + W[w]] = Math.Round(i - o, 2); run.M["mid_" + W[w]] = Math.Round(m - (i + o) / 2, 2); run.M["t_" + W[w]] = Math.Round((i + m + o) / 3, 2);
                                if (_nP > 100) run.M["hotP_" + W[w]] = Math.Round(_sP[w] / _nP, 1);
                            }
                            run.M["io_F"] = (run.M["io_LF"] + run.M["io_RF"]) / 2; run.M["io_R"] = (run.M["io_LR"] + run.M["io_RR"]) / 2;
                            run.M["mid_F"] = (run.M["mid_LF"] + run.M["mid_RF"]) / 2; run.M["mid_R"] = (run.M["mid_LR"] + run.M["mid_RR"]) / 2;
                            run.M["tF"] = (run.M["t_LF"] + run.M["t_RF"]) / 2; run.M["tR"] = (run.M["t_LR"] + run.M["t_RR"]) / 2; run.M["tFR"] = run.M["tF"] - run.M["tR"];
                            if (_nP > 100) { run.M["hotP_F"] = (run.M["hotP_LF"] + run.M["hotP_RF"]) / 2; run.M["hotP_R"] = (run.M["hotP_LR"] + run.M["hotP_RR"]) / 2; }
                        }
                        if (_brake > 100) run.M["absFrac"] = Math.Round((double)_abs / _brake, 3);
                        if (_ctx.Sim == Sims.Ac)
                        {
                            string ini = SetupLab.AcLastIni(_ctx.CarPath, 12);
                            if (ini != null) { run.Setup = SetupLab.ReadAcIni(ini); run.SetupName = "last.ini (" + Path.GetFileName(Path.GetDirectoryName(ini)) + ")"; }
                        }
                        SetupLab.AddRun(run);
                        Log("Setup builder learned from this stint: " + run.Laps + " clean laps, best " + GhostInstaller.FormatLapTime(run.Best));
                    }
                }
                catch (Exception ex) { Log("Setup builder: couldn't save the stint: " + ex.Message); }
                _sI = new double[4]; _sM = new double[4]; _sO = new double[4]; _sP = new double[4];
                _n = _nP = _brake = _abs = _nc = 0; _tt = _at = 0; _wet = false; _laps.Clear(); _start = DateTime.MinValue;
            }
        }
    }
}
