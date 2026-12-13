// Setup advisor.
//  * Reads the setup iRacing has loaded (session info "CarSetup", same values as the garage screen) and the setups
//    you drove in past sessions (stored in each .ibt file). .sto files themselves are encrypted, so GhostCoach
//    can't read or write them: changes are suggestions you make in iRacing's garage.
//  * Looks at how you drive compared with the fast drivers: extra steering at the same speed (understeer),
//    counter-steer on entry or exit (oversteer), time in ABS, and tyre temperatures after a run.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GhostCoach
{
    public class SetupValue { public string Path, Key, Value; }

    public class CarSetup
    {
        public string Name = "";
        public bool Modified;
        public List<SetupValue> Values = new List<SetupValue>();

        /// Parses the "CarSetup:" block of iRacing's session info (indentation-based YAML).
        public static CarSetup Parse(string yaml)
        {
            var s = new CarSetup();
            if (string.IsNullOrEmpty(yaml)) return s;
            var m = Regex.Match(yaml, @"^\s*DriverSetupName:\s*(.*)$", RegexOptions.Multiline);
            if (m.Success) s.Name = m.Groups[1].Value.Trim();
            m = Regex.Match(yaml, @"^\s*DriverSetupIsModified:\s*(\d)", RegexOptions.Multiline);
            s.Modified = m.Success && m.Groups[1].Value == "1";
            int i = yaml.IndexOf("\nCarSetup:", StringComparison.Ordinal);
            if (i < 0) return s;
            var lines = yaml.Substring(i + 1).Replace("\r", "").Split('\n').Skip(1);
            var stack = new List<KeyValuePair<int, string>>();
            foreach (var line in lines)
            {
                if (line.Length == 0) continue;
                if (!char.IsWhiteSpace(line[0])) break;          // next top-level section
                int ind = line.Length - line.TrimStart().Length;
                var t = line.Trim();
                int c = t.IndexOf(':');
                if (c <= 0) continue;
                string key = t.Substring(0, c).Trim(), val = t.Substring(c + 1).Trim();
                while (stack.Count > 0 && stack[stack.Count - 1].Key >= ind) stack.RemoveAt(stack.Count - 1);
                if (val.Length == 0) { stack.Add(new KeyValuePair<int, string>(ind, key)); continue; }
                if (key == "UpdateCount") continue;
                s.Values.Add(new SetupValue { Path = string.Join(".", stack.Select(x => x.Value)), Key = key, Value = val });
            }
            return s;
        }

        static bool IsFront(string p) { return p.IndexOf("Front", StringComparison.OrdinalIgnoreCase) >= 0 && p.IndexOf("Rear", StringComparison.OrdinalIgnoreCase) < 0; }
        static bool IsRear(string p) { return p.IndexOf("Rear", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// First value whose key contains `key`; end = "front"/"rear"/null limits by path or key.
        public SetupValue Find(string key, string end)
        {
            foreach (var v in Values)
            {
                if (v.Key.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string where = v.Path + "." + v.Key;
                if (end == "front" && !IsFront(where)) continue;
                if (end == "rear" && !IsRear(where)) continue;
                return v;
            }
            return null;
        }

        public static double Num(string v)
        {
            var m = Regex.Match(v ?? "", @"[-+]?\d+(\.\d+)?");
            double d;
            return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN;
        }

        /// Values that differ from another setup (for "what changed between setups").
        public List<string> DiffFrom(CarSetup other, int max)
        {
            var o = other.Values.ToDictionary(v => v.Path + "." + v.Key, v => v.Value);
            var res = new List<string>();
            foreach (var v in Values)
            {
                if (v.Key.StartsWith("Last") || v.Key.Contains("Tread") || v.Key.Contains("FuelLevel") || v.Key.Contains("CornerWeight")) continue;
                string k = v.Path + "." + v.Key, ov;
                if (o.TryGetValue(k, out ov) && ov != v.Value) res.Add(Pretty(v.Path, v.Key) + " " + ov + " here vs " + v.Value + " now");
                if (res.Count >= max) break;
            }
            return res;
        }

        public static string Pretty(string path, string key)
        {
            string corner = path.Split('.').LastOrDefault() ?? "";
            string k = Regex.Replace(key, "([a-z])([A-Z])", "$1 $2");
            k = k.Replace("Arb", "ARB").Replace("Rh", "ride height");
            if (corner == "LeftFront" || corner == "RightFront" || corner == "LeftRear" || corner == "RightRear")
                return Regex.Replace(corner, "([a-z])([A-Z])", "$1 $2") + " " + k.ToLowerInvariant();
            if (corner.StartsWith("Front") || corner.StartsWith("Rear")) return corner.StartsWith("Front") ? "Front " + k.ToLowerInvariant() : "Rear " + k.ToLowerInvariant();
            return k;
        }
    }

    public class SetupSuggestion
    {
        public string Title, Why;
        public List<string> Try = new List<string>();
        public int Priority;     // higher first
    }

    public class SetupHistoryEntry
    {
        public string File, SetupName;
        public DateTime When;
        public double BestLap = double.NaN;
        public int Laps;
        public CarSetup Setup;
    }

    public static class SetupAdvisor
    {
        /// Session info text stored inside an .ibt file (includes the setup you drove).
        public static string IbtYaml(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var br = new BinaryReader(fs))
            {
                var head = br.ReadBytes(144);
                int len = BitConverter.ToInt32(head, 16), off = BitConverter.ToInt32(head, 20);
                if (len <= 0 || off <= 0) return "";
                fs.Position = off;
                var b = br.ReadBytes(len);
                int end = Array.IndexOf(b, (byte)0); if (end < 0) end = b.Length;
                return Encoding.GetEncoding(1252).GetString(b, 0, end);
            }
        }

        public static List<SetupHistoryEntry> History(SessionContext ctx, double lengthM, int maxFiles)
        {
            var list = new List<SetupHistoryEntry>();
            foreach (var f in IbtReader.FilesFor(ctx, maxFiles))
            {
                try
                {
                    var setup = CarSetup.Parse(IbtYaml(f));
                    var laps = IbtReader.ReadLaps(f, lengthM);
                    list.Add(new SetupHistoryEntry { File = f, SetupName = setup.Name, When = File.GetLastWriteTime(f), Setup = setup,
                        Laps = laps.Count, BestLap = laps.Count > 0 ? laps.Min(l => l.LapTime) : double.NaN });
                }
                catch { }
            }
            return list;
        }

        class CornerSymptoms { public Corner C; public int Laps, Under, ExitOver, EntryOver; public double AbsFrac, SteerRatio; }

        /// Driving-based suggestions. laps = your clean laps (with steering), group = reference laps, setup = loaded setup.
        public static List<SetupSuggestion> Analyze(List<LapTrace> laps, LapTrace refLap, List<LapTrace> group, List<Corner> corners, CarSetup setup, out string summary)
        {
            var res = new List<SetupSuggestion>();
            var ic = CultureInfo.InvariantCulture;
            var refs = group != null && group.Count > 0 ? group : new List<LapTrace> { refLap };
            var sym = new List<CornerSymptoms>();
            int N = LapTrace.N;
            if (laps.Count > 0 && refLap != null)
            {
                foreach (var c in corners)
                {
                    int a = (int)(c.ApexPct * N), b = (int)(c.BrakePct * N);
                    int w = refLap.BinsFor(20), exitEnd = Math.Min(N, Math.Min((int)(c.ZoneEndPct * N), a + refLap.BinsFor(150)));
                    double sign = Math.Sign(refLap.Steer[a]);
                    if (sign == 0) continue;
                    // reference: median steering around the apex across the group
                    double refSteer = refs.Select(r => Enumerable.Range(Math.Max(0, a - w), 2 * w + 1).Average(k => Math.Abs(r.Steer[Math.Min(N, k)]))).OrderBy(x => x).ElementAt(refs.Count / 2);
                    var s = new CornerSymptoms { C = c };
                    double absBins = 0, brakeBins = 0, ratioSum = 0;
                    foreach (var lap in laps)
                    {
                        s.Laps++;
                        double own = Enumerable.Range(Math.Max(0, a - w), 2 * w + 1).Average(k => Math.Abs(lap.Steer[Math.Min(N, k)]));
                        double dv = (lap.V[a] - refLap.V[a]) * 3.6;
                        double ratio = refSteer > 0.02 ? own / refSteer : 1;
                        ratioSum += ratio;
                        if (ratio > 1.12 && dv <= 2) s.Under++;
                        // a real catch: counter-steer of at least 0.06 rad and a quarter of the corner's steering
                        double cs = Math.Max(0.06, 0.25 * refSteer);
                        int exitCs = 0, entryCs = 0;
                        for (int k = a; k <= exitEnd; k++) if (lap.Thr[k] > 0.3 && Math.Sign(lap.Steer[k]) == -sign && Math.Abs(lap.Steer[k]) > cs) exitCs++;
                        for (int k = b; k <= a; k++) if ((lap.Brake[k] > 0.05 || lap.Thr[k] < 0.2) && Math.Sign(lap.Steer[k]) == -sign && Math.Abs(lap.Steer[k]) > cs) entryCs++;
                        if (exitCs >= 3) s.ExitOver++;
                        if (entryCs >= 3) s.EntryOver++;
                        for (int k = b; k <= a; k++) if (lap.Brake[k] > 0.1) { brakeBins++; if (lap.Abs[k] >= 0.5) absBins++; }
                    }
                    s.AbsFrac = brakeBins > 0 ? absBins / brakeBins : 0;
                    s.SteerRatio = s.Laps > 0 ? ratioSum / s.Laps : 1;
                    sym.Add(s);
                }
            }

            Func<CornerSymptoms, bool> slow = s => s.C.MinSpeed * 3.6 < 125, fast = s => s.C.MinSpeed * 3.6 >= 165;
            Func<IEnumerable<CornerSymptoms>, Func<CornerSymptoms, int>, List<CornerSymptoms>> often = (set, f) => set.Where(s => s.Laps > 0 && f(s) >= Math.Max(1, s.Laps * 0.4)).ToList();
            Func<List<CornerSymptoms>, string> names = l => string.Join(", ", l.Select(s => s.C.Label));
            Func<string, string, string> cur = (key, end) => { var v = setup != null ? setup.Find(key, end) : null; return v == null ? null : v.Value; };
            Action<SetupSuggestion, string, string, string, string> add = (sg, label, key, end, change) =>
            {
                var v = cur(key, end);
                if (v != null) sg.Try.Add(label + ": " + v + ", " + change);
            };

            var exitOver = often(sym, s => s.ExitOver);
            var entryOver = often(sym, s => s.EntryOver);
            // a corner where you catch oversteer isn't also counted as understeer
            var underSlow = often(sym.Where(slow), s => s.Under).Where(s => !exitOver.Contains(s) && !entryOver.Contains(s)).ToList();
            var underFast = often(sym.Where(fast), s => s.Under).Where(s => !exitOver.Contains(s) && !entryOver.Contains(s)).ToList();
            var absHeavy = sym.Where(s => s.C.Braked && s.AbsFrac > 0.5).ToList();

            if (underSlow.Count >= 2)
            {
                var sg = new SetupSuggestion { Priority = 10 + underSlow.Count, Title = "Understeer in slow corners",
                    Why = "At the apex you use clearly more steering than the fast drivers at the same speed in " + names(underSlow) + "." };
                bool rearLoose = exitOver.Count >= 2 || entryOver.Count >= 2;
                add(sg, "Front anti-roll bar", "ArbBlades", "front", "try one step softer");
                add(sg, "Front anti-roll bar", "ArbSetting", "front", "try one step softer");
                if (!rearLoose) add(sg, "Rear anti-roll bar", "ArbBlades", "rear", "or one step stiffer");
                if (!rearLoose) add(sg, "Diff preload", "DiffPreload", null, "try a little less for more rotation");
                if (rearLoose) sg.Try.Add("Don't free up the rear for this: you're also catching oversteer elsewhere, so work on the front instead.");
                add(sg, "Brake bias", "BrakePressureBias", null, "0.5% rearward helps the car turn in");
                if (sg.Try.Count == 0) sg.Try.Add("Soften the front anti-roll bar, or stiffen the rear.");
                res.Add(sg);
            }
            if (underFast.Count >= 1)
            {
                var sg = new SetupSuggestion { Priority = 8 + underFast.Count, Title = "Understeer in fast corners",
                    Why = "In fast corners (" + names(underFast) + ") you steer more than the fast drivers at the same speed. That's usually aero balance." };
                add(sg, "Rear wing", "RearWingAngle", null, "try one step less");
                add(sg, "Front ride height", "RideHeight", "front", "a little lower adds front downforce");
                add(sg, "Rear ride height", "RideHeight", "rear", "or a little higher (more rake)");
                if (sg.Try.Count == 0) sg.Try.Add("Move aero balance forward: less rear wing or more rake.");
                res.Add(sg);
            }
            if (exitOver.Count >= 2)
            {
                var sg = new SetupSuggestion { Priority = 12 + exitOver.Count, Title = "Oversteer on corner exit",
                    Why = "You counter-steer on the throttle out of " + names(exitOver) + ". The rear is stepping out on power." };
                add(sg, "Traction control", "TcSetting", null, "try one step more intervention");
                add(sg, "Rear anti-roll bar", "ArbBlades", "rear", "try one step softer");
                add(sg, "Rear anti-roll bar", "ArbSetting", "rear", "try one step softer");
                add(sg, "Rear spring", "SpringRate", "rear", "slightly softer for more rear grip");
                add(sg, "Rear wing", "RearWingAngle", null, "one step more if it's worst in fast corners");
                if (sg.Try.Count == 0) sg.Try.Add("Soften the rear or add traction control.");
                res.Add(sg);
            }
            if (entryOver.Count >= 2)
            {
                var sg = new SetupSuggestion { Priority = 11 + entryOver.Count, Title = "Oversteer under braking and turn-in",
                    Why = "You catch the rear while braking into " + names(entryOver) + "." };
                add(sg, "Brake bias", "BrakePressureBias", null, "try 0.5 to 1% more forward");
                add(sg, "Diff preload", "DiffPreload", null, "a little more for stability on entry");
                add(sg, "Rear anti-roll bar", "ArbBlades", "rear", "one step softer");
                if (sg.Try.Count == 0) sg.Try.Add("Move brake bias forward and settle the rear.");
                res.Add(sg);
            }
            if (absHeavy.Count >= 2)
            {
                var sg = new SetupSuggestion { Priority = 6 + absHeavy.Count, Title = "Long time in ABS",
                    Why = "You are in ABS for more than half of the braking zone into " + names(absHeavy) + ". The fronts are probably locking." };
                add(sg, "Brake bias", "BrakePressureBias", null, "try 0.5% rearward");
                add(sg, "ABS", "AbsSetting", null, "check it isn't set too low for your braking");
                sg.Try.Add("Driving: ease the peak brake pressure slightly. Hitting ABS all the way to the apex costs rotation.");
                res.Add(sg);
            }

            // tyres: temperatures after a run (inner/middle/outer) and hot pressures
            if (setup != null) foreach (var t in TyreAdvice(setup)) res.Add(t);

            int lapsUsed = laps.Count;
            summary = lapsUsed == 0 ? "No laps with steering data yet. Drive some clean laps, or keep iRacing's telemetry logging on (.ibt files)."
                : "";      // the page shows which track, setup, laps and reference this is about
            if (res.Count == 0 && lapsUsed > 0) summary += "No clear handling problem stands out. Your inputs look similar to the fast drivers', so focus on the driving tips.";
            return res.OrderByDescending(r => r.Priority).ToList();
        }

        static IEnumerable<SetupSuggestion> TyreAdvice(CarSetup s)
        {
            var corners = new[] { "LeftFront", "RightFront", "LeftRear", "RightRear" };
            var camber = new List<string>(); var press = new List<string>();
            bool any = false;
            foreach (var c in corners)
            {
                var temps = s.Values.FirstOrDefault(v => v.Path.EndsWith(c) && v.Key.StartsWith("LastTemps"));
                if (temps == null) continue;
                var nums = Regex.Matches(temps.Value, @"\d+(\.\d+)?").Cast<Match>().Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
                if (nums.Count < 3) continue;
                if (nums.Max() - nums.Min() < 0.5 && nums[0] < 45) continue;      // no run yet (all starting temps)
                any = true;
                bool omi = temps.Key.EndsWith("OMI");                                // left tyres: outer, middle, inner
                double outer = omi ? nums[0] : nums[2], mid = nums[1], inner = omi ? nums[2] : nums[0];
                string name = Regex.Replace(c, "([a-z])([A-Z])", "$1 $2");
                double spread = inner - outer;
                var cam = s.Values.FirstOrDefault(v => v.Path.EndsWith(c) && v.Key == "Camber");
                string camNow = cam != null ? " (now " + cam.Value + ")" : "";
                if (spread < 3) camber.Add(name + ": inside only " + spread.ToString("0") + "°C hotter than outside, add about 0.2° negative camber" + camNow);
                else if (spread > 12) camber.Add(name + ": inside " + spread.ToString("0") + "°C hotter than outside, take out about 0.2° of camber" + camNow);
                double edges = (inner + outer) / 2;
                var sp = s.Values.FirstOrDefault(v => v.Path.EndsWith(c) && v.Key == "StartingPressure");
                string spNow = sp != null ? " (start " + sp.Value + ")" : "";
                if (mid - edges > 3) press.Add(name + ": middle hotter than edges, lower the pressure by about 3 kPa" + spNow);
                else if (edges - mid > 3) press.Add(name + ": middle cooler than edges, raise the pressure by about 3 kPa" + spNow);
            }
            if (!any)
            {
                yield return new SetupSuggestion { Priority = 1, Title = "Tyre temperatures", Why = "No tyre readings yet. Drive 3 to 5 laps, then return to the pits so iRacing measures the tyres." };
                yield break;
            }
            if (camber.Count > 0) { var sg = new SetupSuggestion { Priority = 5, Title = "Camber from tyre temperatures", Why = "Target: inside of the tyre about 5 to 10°C hotter than the outside." }; sg.Try.AddRange(camber); yield return sg; }
            if (press.Count > 0) { var sg = new SetupSuggestion { Priority = 4, Title = "Tyre pressures from temperatures", Why = "Target: the middle of the tyre about as hot as the average of the edges." }; sg.Try.AddRange(press); yield return sg; }
            if (camber.Count == 0 && press.Count == 0)
                yield return new SetupSuggestion { Priority = 1, Title = "Tyres look balanced", Why = "Camber and pressures look about right from the last tyre readings." };
        }

        /// .sto files available for this car (incl. Garage 61 synced folders), newest first.
        public static List<string> SetupFiles(SessionContext ctx, int max)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "setups", ctx.CarPath);
            if (!Directory.Exists(dir)) return new List<string>();
            return Directory.GetFiles(dir, "*.sto", SearchOption.AllDirectories)
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).Take(max).Select(f => f.Substring(dir.Length + 1)).ToList();
        }
    }
}
