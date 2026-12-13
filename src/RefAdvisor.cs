// Suggests which reference to use, based on how you drive:
//  * style match: how close each fast lap is to your racing line (GPS), brake points, gears and minimum speeds
//  * consistency: how much your own line and brake points vary from lap to lap
// Then: closest-style lap (achievable tips), the cleanest lap (if you're still inconsistent), or keep the median group.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GhostCoach
{
    public class RefAdvice
    {
        public string Mode = "none";          // "style", "clean", "group", "none"
        public RefCandidate Pick;
        public string Title = "", Reason = "";
        public Dictionary<string, double> Match = new Dictionary<string, double>();   // candidate key -> 0..100
        public int YourLaps;
        public double BrakeSpread = double.NaN, LineSpread = double.NaN;
    }

    public static class RefAdvisor
    {
        const int MinLaps = 5;

        static void XY(double lat, double lon, double lat0, double lon0, out double x, out double y)
        {
            x = (lon - lon0) * Math.Cos(lat0 * Math.PI / 180) * 111320.0;
            y = (lat - lat0) * 110540.0;
        }

        /// Sideways distance (m) between two laps' lines over bins [a, b], using the nearest point nearby.
        internal static double LineDist(LapTrace p, LapTrace q, int a, int b, double lat0, double lon0)
        {
            if (!p.HasPos || !q.HasPos) return double.NaN;
            double sum = 0; int n = 0;
            for (int i = a; i <= b; i += 3)
            {
                double px, py; XY(p.Lat[i], p.Lon[i], lat0, lon0, out px, out py);
                double best = double.MaxValue;
                for (int j = Math.Max(0, i - 12); j <= Math.Min(LapTrace.N, i + 12); j++)
                {
                    double qx, qy; XY(q.Lat[j], q.Lon[j], lat0, lon0, out qx, out qy);
                    double d = (px - qx) * (px - qx) + (py - qy) * (py - qy);
                    if (d < best) best = d;
                }
                sum += Math.Sqrt(best); n++;
            }
            return n == 0 ? double.NaN : sum / n;
        }

        static double BrakeAt(LapTrace t, Corner c)
        {
            int s = (int)(c.StartPct * LapTrace.N), a = Math.Min(LapTrace.N, (int)(c.ApexPct * LapTrace.N) + t.BinsFor(30));
            for (int k = s; k <= a; k++) if (c.Braked ? t.Brake[k] > 0.08 : (t.Thr[k] < 0.8 || t.Brake[k] > 0.08)) return k * t.MetersPerBin;
            return double.NaN;
        }

        /// Where the car starts to slow, from speed alone (for laps without pedal data, and your laps compared with them).
        static double SlowAt(LapTrace t, Corner c)
        {
            int s = (int)(c.StartPct * LapTrace.N), a = Math.Min(LapTrace.N, (int)(c.ApexPct * LapTrace.N) + t.BinsFor(30));
            int k = CornerAnalyzer.SlowOnset(CornerAnalyzer.LongAccel(t), s, a);
            return k < 0 ? double.NaN : k * t.MetersPerBin;
        }

        static double Median(IEnumerable<double> xs)
        {
            var l = xs.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
            return l.Count == 0 ? double.NaN : l[l.Count / 2];
        }

        static double Std(IEnumerable<double> xs)
        {
            var l = xs.Where(x => !double.IsNaN(x)).ToList();
            if (l.Count < 2) return double.NaN;
            double m = l.Average();
            return Math.Sqrt(l.Sum(x => (x - m) * (x - m)) / (l.Count - 1));
        }

        /// Steering smoothness: total steering movement per km (lower = smoother, fewer corrections).
        static double Busyness(LapTrace t)
        {
            double s = 0;
            for (int i = 1; i <= LapTrace.N; i++) s += Math.Abs(t.Steer[i] - t.Steer[i - 1]);
            return s / Math.Max(0.5, t.LengthM / 1000.0);
        }

        public static RefAdvice Analyze(List<LapTrace> own, List<RefCandidate> cands, List<Corner> corners, double lengthM)
        {
            var adv = new RefAdvice();
            var ic = CultureInfo.InvariantCulture;
            adv.YourLaps = own.Count;
            var local = cands.Where(c => c.Source == "file" && File.Exists(c.File)).ToList();
            if (corners.Count == 0 || local.Count == 0)
            {
                adv.Title = "No suggestion yet";
                adv.Reason = "Load some reference laps first (Garage 61 laps must be downloaded to compare them with your driving).";
                return adv;
            }
            if (own.Count < MinLaps)
            {
                adv.Title = "Drive a few more laps";
                adv.Reason = "GhostCoach needs " + MinLaps + " of your clean laps here to judge your driving style (it has " + own.Count + ").";
                return adv;
            }

            var traces = new Dictionary<RefCandidate, LapTrace>();
            foreach (var c in local)
            {
                try { string info; var t = LapTrace.FromCsv(File.ReadAllText(c.File), lengthM, out info); t.SetLength(lengthM); traces[c] = t; } catch { }
            }
            if (traces.Count == 0) { adv.Title = "No suggestion yet"; adv.Reason = "Couldn't read the reference laps."; return adv; }

            int N = LapTrace.N;
            var gps = own.Where(l => l.HasPos).ToList();
            var anyPos = traces.Values.FirstOrDefault(t => t.HasPos) ?? gps.FirstOrDefault();
            double lat0 = anyPos != null ? anyPos.Lat[N / 2] : 0, lon0 = anyPos != null ? anyPos.Lon[N / 2] : 0;

            // ---- your consistency ----
            var brakeStd = new List<double>(); var lineSpread = new List<double>();
            var ownBrake = new Dictionary<Corner, double>(); var ownGear = new Dictionary<Corner, int>(); var ownMin = new Dictionary<Corner, double>();
            LapTrace typical = gps.Count > 0 ? gps.OrderBy(l => l.LapTime).ElementAt(gps.Count / 2) : null;
            foreach (var c in corners)
            {
                var bps = own.Select(l => BrakeAt(l, c)).ToList();
                brakeStd.Add(Std(bps));
                ownBrake[c] = Median(bps);
                int a = (int)(c.ApexPct * N);
                ownGear[c] = own.Select(l => l.Gear[a]).GroupBy(g => g).OrderByDescending(g => g.Count()).First().Key;
                ownMin[c] = Median(own.Select(l => l.V[a] * 3.6));
                if (typical != null && gps.Count >= 3)
                {
                    int s = (int)(c.StartPct * N), e = (int)(c.EndPct * N);
                    lineSpread.Add(Median(gps.Where(l => l != typical).Select(l => LineDist(l, typical, s, e, lat0, lon0))));
                }
            }
            adv.BrakeSpread = Median(brakeStd);
            adv.LineSpread = Median(lineSpread);
            bool inconsistent = (!double.IsNaN(adv.BrakeSpread) && adv.BrakeSpread > 10) || (!double.IsNaN(adv.LineSpread) && adv.LineSpread > 1.5);

            // ---- style distance to each candidate ----
            var dist = new Dictionary<RefCandidate, double>();
            var perCornerLine = new Dictionary<RefCandidate, Dictionary<Corner, double>>();
            foreach (var kv in traces)
            {
                double sum = 0; int n = 0;
                var pcl = new Dictionary<Corner, double>();
                foreach (var c in corners)
                {
                    int s = (int)(c.StartPct * N), e = (int)(c.EndPct * N), a = (int)(c.ApexPct * N);
                    double line = typical != null ? LineDist(typical, kv.Value, s, e, lat0, lon0) : double.NaN;
                    pcl[c] = line;
                    double bd = kv.Value.NoPedals ? Math.Abs(Median(own.Select(l => SlowAt(l, c))) - SlowAt(kv.Value, c))
                                                  : Math.Abs(ownBrake[c] - BrakeAt(kv.Value, c));
                    double gd = ownGear[c] > 0 && kv.Value.Gear[a] > 0 && ownGear[c] != kv.Value.Gear[a] ? 1 : 0;
                    double md = Math.Abs(ownMin[c] - kv.Value.V[a] * 3.6);
                    double d = (double.IsNaN(line) ? 0 : line / 2) + (double.IsNaN(bd) ? 1 : bd / 10) + gd + md / 5;
                    sum += d; n++;
                }
                dist[kv.Key] = n == 0 ? double.MaxValue : sum / n;
                perCornerLine[kv.Key] = pcl;
                adv.Match[kv.Key.Key] = Math.Round(100 * Math.Exp(-dist[kv.Key] / 6.0));
            }

            double yourBest = own.Min(l => l.LapTime);
            var faster = traces.Keys.Where(c => double.IsNaN(c.LapTime) || c.LapTime < yourBest).ToList();
            if (faster.Count == 0) faster = traces.Keys.ToList();

            if (inconsistent)
            {
                // a lap without inputs has no steering to judge, so it can't be "the smoothest"
                var clean = faster.OrderBy(c => traces[c].NoPedals ? 1 : 0).ThenBy(c => Busyness(traces[c])).First();
                adv.Mode = "clean"; adv.Pick = clean;
                adv.Title = "Learn one clean line first: " + clean.Driver + " " + GhostInstaller.FormatLapTime(clean.LapTime);
                adv.Reason = string.Format(ic, "Your laps still vary quite a bit (brake points about ±{0:0} m, line about {1:0.0} m apart from lap to lap). " +
                    "{2} has the smoothest steering of the fast laps, so it's the easiest single line to copy until you're more consistent.",
                    adv.BrakeSpread, double.IsNaN(adv.LineSpread) ? 0 : adv.LineSpread, clean.Driver);
                return adv;
            }

            var ranked = faster.OrderBy(c => dist[c]).ToList();
            var bestC = ranked[0];
            double others = ranked.Count > 1 ? Median(ranked.Skip(1).Select(c => dist[c])) : double.NaN;
            if (ranked.Count == 1 || dist[bestC] <= others * 0.8)
            {
                adv.Mode = "style"; adv.Pick = bestC;
                var close = perCornerLine[bestC].Where(x => !double.IsNaN(x.Value)).OrderBy(x => x.Value).Take(2).ToList();
                // where they're quicker than your best lap: biggest time gaps per corner zone
                var bestOwn = own.OrderBy(l => l.LapTime).First();
                var gains = corners.Select(c =>
                {
                    int s = (int)(c.StartPct * N), z = Math.Min(N, (int)(c.ZoneEndPct * N));
                    return new KeyValuePair<Corner, double>(c, (bestOwn.T[z] - bestOwn.T[s]) - (traces[bestC].T[z] - traces[bestC].T[s]));
                }).OrderByDescending(x => x.Value).Take(2).Where(x => x.Value > 0.03).ToList();
                adv.Title = "Closest to how you drive: " + bestC.Driver + " " + GhostInstaller.FormatLapTime(bestC.LapTime);
                adv.Reason = (close.Count > 0 ? "Their line is within about " + close.Max(x => x.Value).ToString("0.0", ic) + " m of yours through " + string.Join(" and ", close.Select(x => x.Key.Label)) + ", and they brake and shift like you. " : "They brake, shift and carry speed most like you. ") +
                    (gains.Count > 0 ? "They're quicker mainly at " + string.Join(" and ", gains.Select(x => x.Key.Label + " (" + x.Value.ToString("0.00", ic) + " s)")) + ", so those tips are directly usable." : "The tips you get will be the most achievable.");
            }
            else
            {
                adv.Mode = "group";
                adv.Title = "Keep the group of fast drivers";
                adv.Reason = "No single driver matches your style clearly better than the others, so the median of the group is the most reliable target.";
            }
            return adv;
        }
    }
}
