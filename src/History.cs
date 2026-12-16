// Stores every lap's corner metrics per car/track and turns them into recurring-mistake tips.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class LapRecord
    {
        public string When;
        public double LapTime;
        public bool Valid;
        public string Reason = "";      // why the lap was ignored (empty when valid)
        public int V;                   // measurement version (2 = coasting measured the current way, 3 = pedal overlap too)
        public string RefId;
        public double RefLapTime;
        public double RefLength;        // reference lap length in metres (to match corners by position)
        public double TrackTemp;
        public List<CornerResult> Corners = new List<CornerResult>();
    }

    public class CornerInsight
    {
        public int Corner;
        public int Laps;
        public double AvgLoss, BrakeMean, BrakeStd, MinSpeedMean, ApexMean, TurnInMean, ThrottleMean, NoBrakeRate;
        public double Trend;            // loss change: recent half minus older half (negative = improving)
        public bool IsLift;             // lift-only corner (no braking in the reference)
        public double CornerLoss, StraightLoss, ExitKphMean, LiftInsteadRate, BrakedInLiftRate, CoastMean, OverlapRate, OverlapMean = double.NaN;
        public int YourGear, RefGear;
        public double GearOffRate;
        public double SteerPeakMean = double.NaN, CorrectionsMean = double.NaN, UnwindMean = double.NaN, CountersteerRate;
        public int SteerLaps;           // laps with steering compared (older laps and refs without steering have none)
        public string Label = "";       // corner's real name, if known
        public double EntryKphMean = double.NaN;   // your speed vs the fast drivers where they start braking (- = slower)
        public string PrevName = "";    // the corner before this one, e.g. "T8 Becketts"
        public string Tip = "";         // one-line version (log/compat)
        public string Summary = "";     // e.g. "Losing 0.62 s per lap here, average of 6 laps, getting worse"
        public List<string> Tips = new List<string>();   // one plain sentence or two per bullet
        public string Short = "";       // tiny cue shown before the corner on the overlay
    }

    public class LapHistory
    {
        public readonly string Dir;
        readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        public List<LapRecord> Laps = new List<LapRecord>();

        public LapHistory(string root, SessionContext ctx)
        {
            Dir = ctx.ComboDir(root, "history");     // iRacing: history\car\track (as before); others: history\sim-xx\car\track
            Directory.CreateDirectory(Dir);
            string f = Path.Combine(Dir, "laps.jsonl");
            if (File.Exists(f))
                foreach (var line in File.ReadAllLines(f))
                {
                    try { var r = _json.Deserialize<LapRecord>(line); Map(r, Dec); Laps.Add(r); } catch { }
                }
        }

        static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length == 0 ? "_" : s;
        }

        public string BestLapPath { get { return Path.Combine(Dir, "best_lap.csv"); } }
        public string LapsDir { get { return Path.Combine(Dir, "laps"); } }
        /// Race lap 1 from the grid (standing or rolling start): kept apart from the clean laps in LapsDir, so it shows on
        /// the Telemetry page but never counts as a best, a reference or a lap for the setup advice.
        public string StartLapsDir { get { return Path.Combine(Dir, "startlaps"); } }

        public void SaveStartLapTrace(LapTrace t, DateTime when)
        {
            Directory.CreateDirectory(StartLapsDir);
            t.Save(Path.Combine(StartLapsDir, when.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv"));
            var files = Directory.GetFiles(StartLapsDir, "*.csv").OrderBy(f => f).ToList();
            foreach (var f in files.Take(Math.Max(0, files.Count - 10))) { try { File.Delete(f); } catch { } }
        }

        /// Keeps full traces of your last 30 valid laps, plus your 15 fastest ever, so they can be compared with the reference.
        public void SaveLapTrace(LapTrace t, DateTime when)
        {
            Directory.CreateDirectory(LapsDir);
            t.Save(Path.Combine(LapsDir, when.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv"));
            var files = Directory.GetFiles(LapsDir, "*.csv").OrderBy(f => f).ToList();
            if (files.Count <= 30) return;
            var fastest = new HashSet<string>(files.Select(f => new KeyValuePair<string, double>(f, TraceLapTime(f)))
                .Where(x => x.Value > 0).OrderBy(x => x.Value).Take(15).Select(x => x.Key));
            var old = files.Take(files.Count - 30).Where(f => !fastest.Contains(f)).ToList();
            foreach (var f in old) { try { File.Delete(f); } catch { } }
        }

        /// Lap time from a saved trace's first line ("#GhostCoachTrace,...,laptime,..."), or 0.
        static double TraceLapTime(string f)
        {
            try
            {
                var p = (File.ReadLines(f).FirstOrDefault() ?? "").Split(',');
                double lt;
                return p.Length > 2 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lt) ? lt : 0;
            }
            catch { return 0; }
        }

        /// Your fastest saved lap driven in similar conditions (track within `tolC` degrees; a lap or "now" without a
        /// temperature counts as similar). Null if none. trackTempC = the track temperature now.
        public string BestSimilarPath(double trackTempC, double tolC, out double lapTime, out double lapTrackTemp)
        {
            lapTime = double.NaN; lapTrackTemp = double.NaN;
            if (!Directory.Exists(LapsDir)) return null;
            var files = Directory.GetFiles(LapsDir, "*.csv");
            string best = null;
            foreach (var r in Laps.Where(l => l.Valid && l.LapTime > 0).OrderBy(l => l.LapTime))
            {
                if (!double.IsNaN(trackTempC) && !double.IsNaN(r.TrackTemp) && Math.Abs(r.TrackTemp - trackTempC) > tolC) continue;
                DateTime w;
                if (!DateTime.TryParse(r.When, CultureInfo.InvariantCulture, DateTimeStyles.None, out w)) continue;
                foreach (var f in files)
                {
                    DateTime fw;
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out fw)
                        && Math.Abs((fw - w).TotalSeconds) <= 3) { best = f; break; }
                }
                if (best != null) { lapTime = r.LapTime; lapTrackTemp = r.TrackTemp; return best; }
            }
            return null;
        }

        public string LatestLapPath
        {
            get
            {
                if (!Directory.Exists(LapsDir)) return null;
                return Directory.GetFiles(LapsDir, "*.csv").OrderBy(f => f).LastOrDefault();
            }
        }

        const double Missing = -99999;
        static double Enc(double d) { return double.IsNaN(d) || double.IsInfinity(d) ? Missing : Math.Round(d, 4); }
        static double Dec(double d) { return d == Missing ? double.NaN : d; }
        static void Map(LapRecord r, Func<double, double> f)
        {
            r.LapTime = f(r.LapTime); r.RefLapTime = f(r.RefLapTime); r.TrackTemp = f(r.TrackTemp);
            foreach (var c in r.Corners)
            {
                c.BrakeM = f(c.BrakeM); c.TurnInM = f(c.TurnInM); c.ApexM = f(c.ApexM); c.ThrottleM = f(c.ThrottleM);
                c.MinSpeedKph = f(c.MinSpeedKph); c.PeakBrakeDelta = f(c.PeakBrakeDelta); c.TimeLoss = f(c.TimeLoss);
                c.BrakeAtM = f(c.BrakeAtM); c.RefApexM = f(c.RefApexM); c.StraightLoss = f(c.StraightLoss);
                c.ExitKph = f(c.ExitKph); c.EntryKph = f(c.EntryKph); c.CoastM = f(c.CoastM); c.OverlapM = f(c.OverlapM);
                c.SteerPeakPct = f(c.SteerPeakPct); c.SteerCorrections = f(c.SteerCorrections); c.UnwindM = f(c.UnwindM);
            }
        }

        public void Add(LapRecord r)
        {
            Laps.Add(r);
            File.AppendAllText(Path.Combine(Dir, "laps.jsonl"), _json.Serialize(Strip(r)) + "\n");
        }

        static LapRecord Strip(LapRecord r)
        {
            var c = new LapRecord { When = r.When, LapTime = r.LapTime, Valid = r.Valid, Reason = r.Reason, V = r.V, RefId = r.RefId, RefLapTime = r.RefLapTime, RefLength = r.RefLength, TrackTemp = r.TrackTemp };
            foreach (var x in r.Corners)
                c.Corners.Add(new CornerResult { Corner = x.Corner, BrakeM = x.BrakeM, TurnInM = x.TurnInM, ApexM = x.ApexM, ThrottleM = x.ThrottleM,
                    MinSpeedKph = x.MinSpeedKph, PeakBrakeDelta = x.PeakBrakeDelta, TimeLoss = x.TimeLoss, NoBrake = x.NoBrake, BrakeAtM = x.BrakeAtM,
                    RefApexM = x.RefApexM, StraightLoss = x.StraightLoss, ExitKph = x.ExitKph, EntryKph = x.EntryKph, LiftInstead = x.LiftInstead,
                    BrakedInLift = x.BrakedInLift, CoastM = x.CoastM, OverlapM = x.OverlapM, Gear = x.Gear, RefGear = x.RefGear,
                    SteerPeakPct = x.SteerPeakPct, SteerCorrections = x.SteerCorrections, UnwindM = x.UnwindM, Countersteer = x.Countersteer });
            Map(c, Enc);
            return c;
        }

        /// Deletes laps from history (and their saved traces), then rebuilds the best-lap file from what's left.
        public int Delete(ICollection<LapRecord> remove)
        {
            if (remove == null || remove.Count == 0) return 0;
            var set = new HashSet<LapRecord>(remove);
            Laps = Laps.Where(l => !set.Contains(l)).ToList();
            var sb = new StringBuilder();
            foreach (var l in Laps) sb.Append(_json.Serialize(Strip(l))).Append('\n');
            File.WriteAllText(Path.Combine(Dir, "laps.jsonl"), sb.ToString());

            // saved traces are named by the time the lap finished (yyyyMMdd_HHmmss)
            foreach (var dir in new[] { LapsDir, StartLapsDir })
                if (Directory.Exists(dir))
                foreach (var r in remove)
                {
                    DateTime w;
                    if (!DateTime.TryParse(r.When, CultureInfo.InvariantCulture, DateTimeStyles.None, out w)) continue;
                    foreach (var f in Directory.GetFiles(dir, "*.csv"))
                    {
                        DateTime fw;
                        if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out fw)
                            && Math.Abs((fw - w).TotalSeconds) <= 3) { try { File.Delete(f); } catch { } }
                    }
                }

            // best lap file: fastest remaining saved trace (or none)
            try
            {
                if (File.Exists(BestLapPath)) File.Delete(BestLapPath);
                double best = BestValidLap;
                if (!double.IsNaN(best) && Directory.Exists(LapsDir))
                {
                    string bestFile = null; double bt = double.MaxValue;
                    foreach (var f in Directory.GetFiles(LapsDir, "*.csv"))
                    {
                        var first = File.ReadLines(f).FirstOrDefault() ?? "";
                        var p = first.Split(',');
                        double lt;
                        if (p.Length > 2 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lt) && lt < bt) { bt = lt; bestFile = f; }
                    }
                    if (bestFile != null) File.Copy(bestFile, BestLapPath, true);
                }
            }
            catch { }
            return remove.Count;
        }

        public double BestValidLap
        {
            get { var v = Laps.Where(l => l.Valid && l.LapTime > 0).Select(l => l.LapTime).ToList(); return v.Count == 0 ? double.NaN : v.Min(); }
        }

        /// Recurring patterns for the given reference (laps compared to other references are ignored
        /// because corner numbering and offsets depend on the reference).
        public Dictionary<int, CornerInsight> Analyze(string refId, int lastN) { return Analyze(refId, lastN, null); }

        public Dictionary<int, CornerInsight> Analyze(string refId, int lastN, IList<Corner> corners)
        {
            var laps = Laps.Where(l => l.Valid && l.RefId == refId).ToList();
            if (laps.Count > lastN) laps = laps.Skip(laps.Count - lastN).ToList();
            var outp = new Dictionary<int, CornerInsight>();
            if (laps.Count < 3) return outp;

            var ids = corners != null ? corners.Select(c => c.Number).ToList() : laps.SelectMany(l => l.Corners.Select(c => c.Corner)).Distinct().ToList();
            foreach (int id in ids)
            {
                var cc = corners != null ? corners.FirstOrDefault(k => k.Number == id) : null;
                var rs = laps.Select(l => ResultFor(l, id, cc)).Where(c => c != null).ToList();
                if (rs.Count < 3) continue;
                var ci = new CornerInsight { Corner = id, Laps = rs.Count };
                if (cc != null) { ci.IsLift = !cc.Braked; ci.Label = cc.CustomName; }
                ci.EntryKphMean = Avg(rs.Select(c => c.EntryKph));
                if (cc != null && corners != null)
                {
                    var prev = corners.Where(k => k.ApexPct < cc.ApexPct).OrderByDescending(k => k.ApexPct).FirstOrDefault()
                               ?? corners.OrderByDescending(k => k.ApexPct).FirstOrDefault(k => k != cc);
                    if (prev != null) ci.PrevName = prev.Label;
                }
                ci.CornerLoss = rs.Average(c => c.TimeLoss);
                ci.StraightLoss = Avg(rs.Select(c => c.StraightLoss));
                if (double.IsNaN(ci.StraightLoss)) ci.StraightLoss = 0;
                ci.ExitKphMean = Avg(rs.Select(c => c.ExitKph));
                ci.LiftInsteadRate = rs.Count(c => c.LiftInstead) / (double)rs.Count;
                ci.BrakedInLiftRate = rs.Count(c => c.BrakedInLift) / (double)rs.Count;
                // coasting is only trusted from laps measured the current way (older laps over-reported it)
                var newer = laps.Where(l => l.V >= 2).Select(l => ResultFor(l, id, cc)).Where(c => c != null).ToList();
                ci.CoastMean = newer.Count >= 3 ? Avg(newer.Select(c => c.CoastM)) : double.NaN;
                var geared = rs.Where(c => c.Gear > 0 && c.RefGear > 0).ToList();
                if (geared.Count >= 3)
                {
                    ci.RefGear = geared[geared.Count - 1].RefGear;
                    ci.YourGear = geared.GroupBy(c => c.Gear).OrderByDescending(g => g.Count()).First().Key;
                    ci.GearOffRate = geared.Count(c => c.Gear != c.RefGear) / (double)geared.Count;
                }
                // pedal overlap only from laps measured the current way (V 3): older laps flagged even short, harmless overlaps
                var ov3 = laps.Where(l => l.V >= 3).Select(l => ResultFor(l, id, cc)).Where(c => c != null).ToList();
                ci.OverlapRate = ov3.Count >= 3 ? ov3.Count(c => !double.IsNaN(c.OverlapM)) / (double)ov3.Count : 0;
                ci.OverlapMean = ov3.Count >= 3 ? Avg(ov3.Select(c => c.OverlapM)) : double.NaN;
                ci.AvgLoss = ci.CornerLoss + ci.StraightLoss;
                // laps where you only lifted don't count for the brake point (older laps measured that lift against the brake point)
                var b = rs.Where(c => !double.IsNaN(c.BrakeM) && !c.LiftInstead).Select(c => c.BrakeM).ToList();
                ci.BrakeMean = b.Count > 0 ? b.Average() : double.NaN;
                ci.BrakeStd = b.Count > 1 ? Math.Sqrt(b.Select(x => (x - ci.BrakeMean) * (x - ci.BrakeMean)).Sum() / (b.Count - 1)) : 0;
                ci.MinSpeedMean = Avg(rs.Select(c => c.MinSpeedKph));
                ci.ApexMean = Avg(rs.Select(c => c.ApexM));
                ci.TurnInMean = Avg(rs.Select(c => c.TurnInM));
                ci.ThrottleMean = Avg(rs.Select(c => c.ThrottleM));
                ci.NoBrakeRate = rs.Count(c => c.NoBrake) / (double)rs.Count;
                var steered = rs.Where(c => !double.IsNaN(c.SteerPeakPct)).ToList();
                ci.SteerLaps = steered.Count;
                if (steered.Count >= 3)
                {
                    ci.SteerPeakMean = Avg(steered.Select(c => c.SteerPeakPct));
                    ci.CorrectionsMean = Avg(steered.Select(c => c.SteerCorrections));
                    ci.UnwindMean = Avg(steered.Select(c => c.UnwindM));
                    ci.CountersteerRate = steered.Count(c => c.Countersteer) / (double)steered.Count;
                }
                int half = rs.Count / 2;
                Func<CornerResult, double> tot = c => c.TimeLoss + (double.IsNaN(c.StraightLoss) ? 0 : c.StraightLoss);
                ci.Trend = rs.Skip(half).Average(tot) - rs.Take(half).Average(tot);
                BuildTip(ci);
                outp[id] = ci;
            }
            return outp;
        }

        /// A lap's result for a corner: matched by reference apex position (robust if corner numbering changed),
        /// falling back to the number for laps recorded before positions were stored.
        public static CornerResult ResultFor(LapRecord lap, int number, Corner c)
        {
            if (c == null) return lap.Corners.FirstOrDefault(r => r.Corner == number);
            if (lap.RefLength <= 0) return null;   // lap recorded before positions were stored: numbering may differ, don't guess
            double target = c.ApexPct * lap.RefLength;
            CornerResult best = null; double bd = double.MaxValue;
            foreach (var r in lap.Corners)
            {
                if (double.IsNaN(r.RefApexM)) continue;
                double d = Math.Abs(r.RefApexM - target);
                if (d < bd) { bd = d; best = r; }
            }
            return best != null && bd < 60 ? best : null;
        }

        static double Avg(IEnumerable<double> xs)
        {
            var l = xs.Where(x => !double.IsNaN(x)).ToList();
            return l.Count == 0 ? double.NaN : l.Average();
        }

        static void BuildTip(CornerInsight c)
        {
            var name = "T" + c.Corner + (c.Label.Length > 0 ? " " + c.Label : "");
            var tips = new List<string>();
            string shortTip = "";
            bool slowMid = !double.IsNaN(c.MinSpeedMean) && c.MinSpeedMean < -3;
            // lift corners: the "brake point" is where the fast drivers come off the throttle
            string verb = c.IsLift ? "lift" : "brake", Verb = c.IsLift ? "Lift" : "Brake";
            Func<double, string> M = v => Math.Abs(v).ToString("0", CultureInfo.InvariantCulture);

            if (c.LiftInsteadRate > 0.5 && c.AvgLoss > 0.05)     // only worth saying if lifting actually costs time here
            {
                tips.Add("The fast drivers brake here. You only lift on most laps, which makes the entry slower to set up.");
                shortTip = "brake, don't just lift";
            }
            else if (c.BrakedInLiftRate > 0.5)
            {
                tips.Add("You brake here on most laps, but the fast drivers only lift. Try a lift and keep the speed up.");
                shortTip = "lift only, no brake";
            }
            if (c.GearOffRate >= 0.5 && c.YourGear > 0 && c.RefGear > 0 && c.YourGear != c.RefGear)
            {
                Func<int, string> ord = g => g == 1 ? "1st" : g == 2 ? "2nd" : g == 3 ? "3rd" : g + "th";
                bool lower = c.RefGear < c.YourGear;
                tips.Add("You take it in " + ord(c.YourGear) + ", the fast drivers use " + ord(c.RefGear) + ". Try one gear " + (lower ? "lower" : "higher") +
                    (lower ? ": more engine braking on entry and better drive out." : ": smoother on the throttle with less wheelspin."));
                if (shortTip.Length == 0) shortTip = "use " + ord(c.RefGear) + " gear";
            }
            if (c.OverlapRate >= 0.4 && !double.IsNaN(c.OverlapMean))
            {
                tips.Add("You keep the throttle on while you brake for about " + M(c.OverlapMean) + " m. That fights the brakes, heats the tyres and unsettles the car. A quick overlap while swapping pedals is fine, but come off the throttle before you brake hard.");
                if (shortTip.Length == 0) shortTip = "off throttle, then brake";
            }
            if (!double.IsNaN(c.CoastMean) && c.CoastMean > 30)
            {
                tips.Add("You come off the throttle about " + M(c.CoastMean) + " m before you brake. Stay flat longer, then brake harder.");
                if (shortTip.Length == 0) shortTip = "don't coast";
            }
            if ((c.LiftInsteadRate > 0.5 && c.AvgLoss > 0.05) || c.BrakedInLiftRate > 0.5) { }
            else if (c.NoBrakeRate > 0.5)
            {
                tips.Add("The fast drivers brake here and you usually don't. Check your entry speed.");
                shortTip = "touch the brakes";
            }
            // brake point tips only where the corner costs time (being 8 m off somewhere you're already quick doesn't matter)
            else if (c.AvgLoss <= 0.03) { }
            // you already arrive slower: braking earlier and lighter follows from that, the cause is before this corner
            else if (!double.IsNaN(c.EntryKphMean) && c.EntryKphMean <= -5 && (double.IsNaN(c.BrakeMean) || c.BrakeMean < 6))
            {
                string prev = c.PrevName.Length > 0 ? c.PrevName : "the corner before";
                tips.Add("You arrive about " + M(c.EntryKphMean) + " km/h slower than the fast drivers where they start to " + verb + ". " +
                    "Braking earlier and lighter here follows from that, so don't chase the " + verb + " point yet.");
                tips.Add("The time goes before this corner: work on your exit from " + prev + " and the run down to here first.");
                shortTip = "faster out of " + (c.PrevName.Length > 0 ? c.PrevName : "the corner before");
            }
            else if (!double.IsNaN(c.BrakeMean) && c.BrakeMean < -6)
            {
                tips.Add("You " + verb + " about " + M(c.BrakeMean) + " m before the fast drivers. Move your " + verb + " point later" +
                    (c.IsLift ? ", or stay flat longer." : "."));
                shortTip = verb + " " + M(c.BrakeMean) + " m later";
            }
            else if (!double.IsNaN(c.BrakeMean) && c.BrakeMean > 6 && slowMid)
            {
                tips.Add("You " + verb + " about " + M(c.BrakeMean) + " m later than the fast drivers.");
                tips.Add("That leaves you " + M(c.MinSpeedMean) + " km/h too slow in the middle of the corner. " + Verb + " earlier and release more smoothly.");
                shortTip = verb + " earlier, carry speed";
            }
            else if (!double.IsNaN(c.BrakeMean) && c.BrakeMean > 6)
            {
                tips.Add("You " + verb + " about " + M(c.BrakeMean) + " m later than the fast drivers and lose time. " + Verb + " a little earlier for a cleaner exit.");
                shortTip = verb + " " + M(c.BrakeMean) + " m earlier";
            }
            if (slowMid && shortTip.Length == 0)
            {
                tips.Add("Your minimum speed is " + M(c.MinSpeedMean) + " km/h below the fast drivers. " +
                    (c.IsLift ? "Lift less and roll more speed in." : "Release the brake earlier and carry more speed."));
                shortTip = "carry " + M(c.MinSpeedMean) + " km/h more";
            }
            if (!double.IsNaN(c.TurnInMean) && c.TurnInMean < -10)
            {
                tips.Add("You turn in about " + M(c.TurnInMean) + " m early" +
                    (!double.IsNaN(c.ApexMean) && c.ApexMean < -8 ? ", so you apex early and run wide on exit." : "."));
                if (shortTip.Length == 0) shortTip = "turn in later";
            }
            else if (!double.IsNaN(c.ApexMean) && c.ApexMean > 12)
            {
                tips.Add("Your apex is about " + M(c.ApexMean) + " m later than theirs. Aim to apex earlier.");
                if (shortTip.Length == 0) shortTip = "apex earlier";
            }
            else if (!double.IsNaN(c.ApexMean) && c.ApexMean < -12)
            {
                tips.Add("Your apex is about " + M(c.ApexMean) + " m earlier than theirs. Wait a bit longer before turning in.");
                if (shortTip.Length == 0) shortTip = "later apex";
            }
            if (!double.IsNaN(c.ThrottleMean) && c.ThrottleMean > 12)
            {
                tips.Add("You get back to full throttle about " + M(c.ThrottleMean) + " m later than them on exit.");
                if (shortTip.Length == 0) shortTip = "throttle earlier";
            }
            if (c.BrakeStd > 8)
            {
                tips.Add("Your " + verb + " point changes by about " + M(c.BrakeStd) + " m from lap to lap. Pick a fixed marker.");
                if (shortTip.Length == 0) shortTip = "same " + verb + " marker";
            }
            if (c.StraightLoss > 0.05)
            {
                tips.Add(string.Format(CultureInfo.InvariantCulture, "You also lose {0:0.00} s on the straight after it{1}. A better exit pays off all the way down the straight.",
                    c.StraightLoss, !double.IsNaN(c.ExitKphMean) && c.ExitKphMean < -2 ? ", because you exit " + M(c.ExitKphMean) + " km/h slower" : ""));
                if (shortTip.Length == 0) shortTip = "focus on the exit";
            }

            // steering (only from laps where both you and the reference have steering data)
            if (c.SteerLaps >= 3)
            {
                if (c.CountersteerRate >= 0.4)
                {
                    tips.Add("The rear steps out here on " + (c.CountersteerRate * 100).ToString("0") + "% of your laps and you have to countersteer. " +
                        "Squeeze the throttle on more gently on exit, or carry a little less brake into the turn-in.");
                    if (shortTip.Length == 0) shortTip = "smoother on the throttle";
                }
                if (!double.IsNaN(c.SteerPeakMean) && c.SteerPeakMean >= 20)
                {
                    tips.Add("You use about " + c.SteerPeakMean.ToString("0") + "% more steering lock than the fast drivers" + (slowMid ? " and you're slower in the middle" : "") +
                        ". Extra lock scrubs speed because the front tyres are sliding. Turn in a bit more gently and let the car rotate before adding lock.");
                    if (shortTip.Length == 0) shortTip = "less steering lock";
                }
                if (!double.IsNaN(c.CorrectionsMean) && c.CorrectionsMean >= 2)
                {
                    tips.Add("You make about " + c.CorrectionsMean.ToString("0") + " extra steering corrections through here. Aim for one smooth input on the way in and one smooth release on the way out.");
                    if (shortTip.Length == 0) shortTip = "smoother steering";
                }
                if (!double.IsNaN(c.UnwindMean) && c.UnwindMean >= 15)
                {
                    tips.Add("You hold the steering lock about " + M(c.UnwindMean) + " m longer after the apex than them. Open the wheel earlier so the throttle can come in sooner.");
                    if (shortTip.Length == 0) shortTip = "unwind the wheel earlier";
                }
            }

            if (tips.Count == 0 && c.AvgLoss > 0.05)
            {
                tips.Add("Your inputs are within the fast drivers' range, but you still lose time. Compare the speed trace: release the brake more smoothly and carry more speed through the middle.");
                if (shortTip.Length == 0) shortTip = "smoother, carry speed";
            }

            string trend = c.Trend < -0.03 ? ", improving" : c.Trend > 0.03 ? ", getting worse" : "";
            c.Summary = c.AvgLoss <= 0.03
                ? string.Format(CultureInfo.InvariantCulture, "On par with the fast drivers ({0:+0.00;-0.00} s per lap){1}", c.AvgLoss, trend)
                : string.Format(CultureInfo.InvariantCulture, "Losing {0:0.00} s per lap here ({1:0.00} in the corner, {2:0.00} on the straight after), average of {3} laps{4}",
                    c.AvgLoss, c.CornerLoss, c.StraightLoss, c.Laps, trend);
            c.Tips = tips;
            c.Tip = name + ": " + c.Summary + (tips.Count > 0 ? ". " + string.Join(" ", tips) : "");
            c.Short = c.AvgLoss > 0.04 ? shortTip : "";
        }

        public string Report(string refId, Dictionary<int, CornerInsight> ins)
        {
            var sb = new StringBuilder();
            var valid = Laps.Where(l => l.Valid && l.RefId == refId).ToList();
            int ignored = Laps.Count(l => !l.Valid);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Laps: {0} counted, {1} ignored (incidents, bails, off track). Best: {2}",
                valid.Count, ignored, double.IsNaN(BestValidLap) ? "none yet" : GhostInstaller.FormatLapTime(BestValidLap)));
            if (ins.Count == 0) { sb.AppendLine("Drive 3 or more clean laps against this reference to see your patterns."); return sb.ToString(); }
            double total = ins.Values.Where(i => i.AvgLoss > 0).Sum(i => i.AvgLoss);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "About {0:0.00} s per lap to find. Biggest first:", total));
            sb.AppendLine();
            foreach (var i in ins.Values.OrderByDescending(i => i.AvgLoss))
            {
                sb.AppendLine("T" + i.Corner + (i.Label.Length > 0 ? " " + i.Label : "") + ": " + i.Summary);
                foreach (var t in i.Tips) sb.AppendLine("   • " + t);
            }
            return sb.ToString();
        }
    }
}
