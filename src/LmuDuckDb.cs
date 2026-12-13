// Le Mans Ultimate's own telemetry recordings (UserData\Telemetry\*.duckdb, written when the game's telemetry
// recording is on). Each file is one session for one driver. Layout, as found in the files:
//  * metadata(key, value): TrackName, TrackLayout, CarName, CarClass, DriverName, SessionType, RecordingTime, CarSetup (JSON) ...
//  * channelsList(channelName, frequency, unit): continuous channels, one table each with a single "value" column
//    sampled at a fixed rate (Ground Speed 100 Hz km/h, Throttle Pos / Brake Pos 50 Hz %, Steering Pos 100 Hz %,
//    Lap Dist 10 Hz m, GPS Latitude / Longitude 10 Hz deg, GPS Time 100 Hz s = the time of each 100 Hz row).
//  * eventsList(eventName, unit): event tables with (ts, value): Lap, Lap Time, Gear, ABS, In Pits ...
// Every complete lap becomes a LapTrace with speed, pedals, steering, gear, ABS and the GPS line.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace GhostCoach
{
    public class LmuRecording
    {
        public string File = "", Track = "", Layout = "", Car = "", CarClass = "", Driver = "", SessionType = "", Recorded = "";
        public double LengthM, SteerLockDeg = 540;
        public List<LapTrace> Laps = new List<LapTrace>();
        public int Skipped;            // laps left out (out lap, in lap, pit stops, incomplete)
        public List<string> SkipReasons = new List<string>();
    }

    public static class LmuDuckDb
    {
        /// LMU's telemetry folder in the Steam library that has the game, or null.
        public static string TelemetryFolder()
        {
            var roots = new List<string> { @"C:\Program Files (x86)\Steam" };
            try
            {
                string vdf = Path.Combine(roots[0], "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        roots.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch { }
            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string d = Path.Combine(r, "steamapps", "common", "Le Mans Ultimate", "UserData", "Telemetry");
                if (Directory.Exists(d)) return d;
            }
            return null;
        }

        static double[] Col(DuckDb db, string table, string cols, string order)
        {
            string[] names;
            var r = db.Numbers("select " + cols + " from \"" + table.Replace("\"", "\"\"") + "\" order by " + order, out names);
            return r.Length > 0 ? r[0] : new double[0];
        }
        static double[][] Events(DuckDb db, string table)
        {
            try { string[] n; return db.Numbers("select ts, cast(value as double) from \"" + table + "\" order by ts", out n); }
            catch { return new[] { new double[0], new double[0] }; }
        }
        static double[] Channel(DuckDb db, string table)
        {
            try { return Col(db, table, "cast(value as double)", "rowid"); }
            catch { return new double[0]; }
        }

        /// Value of a step (event) channel at time t.
        static double StepAt(double[][] ev, double t, double dflt)
        {
            var ts = ev[0]; var v = ev[1];
            int lo = 0, hi = ts.Length - 1, k = -1;
            while (lo <= hi) { int mid = (lo + hi) / 2; if (ts[mid] <= t) { k = mid; lo = mid + 1; } else hi = mid - 1; }
            return k < 0 ? dflt : v[k];
        }

        /// Linear interpolation of a continuous channel sampled at hz, at a fractional 100 Hz row index.
        static double At(double[] ch, double row100, int hz)
        {
            if (ch.Length == 0) return double.NaN;
            double j = row100 * hz / 100.0;
            int a = (int)Math.Floor(j);
            if (a < 0) return ch[0];
            if (a >= ch.Length - 1) return ch[ch.Length - 1];
            double f = j - a;
            return ch[a] + (ch[a + 1] - ch[a]) * f;
        }

        /// Lap distance between two 10 Hz samples, without blending across the reset at the start/finish line.
        static double DistAt(double[] ch, double row100, int hz, double lengthM)
        {
            if (ch.Length == 0) return double.NaN;
            double j = row100 * hz / 100.0;
            int a = (int)Math.Floor(j);
            if (a < 0) return ch[0];
            if (a >= ch.Length - 1) return ch[ch.Length - 1];
            double v0 = ch[a], v1 = ch[a + 1], f = j - a;
            if (v1 < v0 - lengthM / 2) v1 += lengthM;          // crossed the line between the two samples
            double d = v0 + (v1 - v0) * f;
            return d >= lengthM ? d - lengthM : d;
        }

        public static LmuRecording Read(string file)
        {
            var rec = new LmuRecording { File = file };
            using (var db = new DuckDb(file))
            {
                string[] cn;
                foreach (var row in db.Rows("select key, value from metadata", out cn))
                {
                    string k = row[0] ?? "", v = row[1] ?? "";
                    if (k == "TrackName") rec.Track = v;
                    else if (k == "TrackLayout") rec.Layout = v;
                    else if (k == "CarName") rec.Car = v;
                    else if (k == "CarClass") rec.CarClass = v;
                    else if (k == "DriverName") rec.Driver = v;
                    else if (k == "SessionType") rec.SessionType = v;
                    else if (k == "RecordingTime") rec.Recorded = v;
                    else if (k == "CarSetup")
                    {
                        // wheel range, e.g. "VM_STEER_LOCK": {... "stringValue":"584 (20.3) deg" ...}
                        var m = Regex.Match(v, "\"VM_STEER_LOCK\"[^}]*?\"stringValue\"\\s*:\\s*\"\\s*([0-9.]+)");
                        double lock_;
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lock_) && lock_ > 90) rec.SteerLockDeg = lock_;
                    }
                }

                var hz = new Dictionary<string, int>();
                foreach (var row in db.Rows("select channelName, frequency from channelsList", out cn))
                {
                    int f; if (row[0] != null && int.TryParse(row[1], out f) && f > 0) hz[row[0]] = f;
                }
                Func<string, int> Hz = n => hz.ContainsKey(n) ? hz[n] : 100;

                var time = Channel(db, "GPS Time");
                if (time.Length < 100) throw new InvalidDataException("No GPS Time channel: not an LMU telemetry recording");
                int tHz = Hz("GPS Time");
                var speed = Channel(db, "Ground Speed"); int sHz = Hz("Ground Speed");
                var thr = Channel(db, "Throttle Pos"); int thHz = Hz("Throttle Pos");
                var brk = Channel(db, "Brake Pos"); int bHz = Hz("Brake Pos");
                var steer = Channel(db, "Steering Pos"); int stHz = Hz("Steering Pos");
                var dist = Channel(db, "Lap Dist"); int dHz = Hz("Lap Dist");
                var lat = Channel(db, "GPS Latitude"); int laHz = Hz("GPS Latitude");
                var lon = Channel(db, "GPS Longitude"); int loHz = Hz("GPS Longitude");
                var laps = Events(db, "Lap"); var lapTimes = Events(db, "Lap Time");
                var gear = Events(db, "Gear"); var abs = Events(db, "ABS"); var pits = Events(db, "In Pits");
                if (speed.Length == 0 || dist.Length == 0) throw new InvalidDataException("The recording has no speed or lap distance");

                // every channel starts at the first GPS Time; positions are counted in 100 Hz rows from there
                double t0 = time[0], tEnd = time[time.Length - 1];
                Func<double, double> RowOf = t => (t - t0) * 100.0;

                // track length: the longest lap distance seen, rounded down a little for the last samples before the line
                double maxD = dist.Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Max();
                rec.LengthM = maxD;
                // the 10 Hz samples stop short of the line: at each reset, the last value plus one more step, minus the first value after it
                var est = new List<double>();
                for (int k = 2; k < dist.Length; k++)
                    if (dist[k] < dist[k - 1] - maxD / 2 && dist[k - 1] > maxD * 0.95)
                    {
                        double step = dist[k - 1] - dist[k - 2];
                        if (step > 0 && step < 20) est.Add(dist[k - 1] + step - dist[k]);
                    }
                if (est.Count > 0) { est.Sort(); double e = est[est.Count / 2]; if (e >= maxD && e < maxD + 25) rec.LengthM = e; }
                if (rec.LengthM < 500) throw new InvalidDataException("the recording is too short to contain a lap (" + maxD.ToString("0") + " m driven)");
                double steerScale = rec.SteerLockDeg / 2 / 100.0 * Math.PI / 180;     // % of full lock to wheel radians

                for (int i = 0; i + 1 < laps[0].Length; i++)
                {
                    double ls = laps[0][i], le = laps[0][i + 1];
                    // the game's lap time arrives with the next lap's start
                    double lt = double.NaN;
                    for (int k = 0; k < lapTimes[0].Length; k++) if (Math.Abs(lapTimes[0][k] - le) < 0.25) lt = lapTimes[1][k];
                    // race recordings may log no lap times: time it between the two line crossings instead
                    // (never the first lap, which starts from the grid or the pits)
                    if ((double.IsNaN(lt) || lt <= 0) && i > 0) lt = le - ls;
                    bool pit = StepAt(pits, ls + 0.5, 0) > 0.5 || StepAt(pits, le - 0.5, 0) > 0.5;
                    for (int k = 0; k < pits[0].Length; k++) if (pits[0][k] > ls && pits[0][k] < le && pits[1][k] > 0.5) pit = true;
                    string why = double.IsNaN(lt) || lt <= 10 ? "no lap time" : Math.Abs(lt - (le - ls)) > 2 ? "lap time doesn't match" : pit ? "pit lane" : le > tEnd + 0.5 ? "recording ended" : null;
                    if (why != null) { rec.Skipped++; rec.SkipReasons.Add(why); continue; }

                    var samples = new List<Sample>();
                    double r0 = RowOf(ls), r1 = RowOf(le);
                    for (double r = Math.Ceiling(r0); r < r1; r += 1)   // 100 Hz
                    {
                        double t = t0 + r / 100.0;
                        double d = DistAt(dist, r, dHz, rec.LengthM);
                        if (double.IsNaN(d)) continue;
                        // lap distance resets at the line; the 10 Hz channel can lag a sample either side
                        if (t - ls < 3 && d > rec.LengthM * 0.8) continue;
                        if (le - t < 3 && d < rec.LengthM * 0.2) continue;
                        var s = new Sample
                        {
                            Pct = Math.Max(0, Math.Min(1, d / rec.LengthM)), T = t - ls,
                            V = At(speed, r, sHz) / 3.6,
                            Thr = Clamp01(At(thr, r, thHz) / 100.0), Brake = Clamp01(At(brk, r, bHz) / 100.0),
                            Steer = -At(steer, r, stHz) * steerScale,          // LMU: + = right; GhostCoach (like iRacing): + = left
                            Gear = (int)StepAt(gear, t, 0), Abs = StepAt(abs, t, 0) > 0.5 ? 1 : 0,
                            Lat = lat.Length > 0 ? At(lat, r, laHz) : double.NaN, Lon = lon.Length > 0 ? At(lon, r, loHz) : double.NaN
                        };
                        if (double.IsNaN(s.V)) continue;
                        samples.Add(s);
                    }
                    if (samples.Count < 200 || samples[0].Pct > 0.03 || samples[samples.Count - 1].Pct < 0.97)
                    {
                        rec.Skipped++;
                        rec.SkipReasons.Add(string.Format(CultureInfo.InvariantCulture, "incomplete ({0} samples, {1:0.000} to {2:0.000} of the lap)", samples.Count,
                            samples.Count > 0 ? samples[0].Pct : 0, samples.Count > 0 ? samples[samples.Count - 1].Pct : 0));
                        continue;
                    }
                    var tr = LapTrace.FromSamples(samples, rec.LengthM, false);
                    tr.LapTime = lt;
                    tr.Source = "file";
                    tr.Label = (rec.Driver.Length > 0 ? rec.Driver : "LMU") + " " + GhostInstaller.FormatLapTime(lt);
                    rec.Laps.Add(tr);
                }
            }
            return rec;
        }

        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }
    }
}
