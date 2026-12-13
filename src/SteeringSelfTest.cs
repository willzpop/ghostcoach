// Selftest for the steering analysis: a synthetic reference, then laps with more lock, sawing at the wheel,
// a slide caught with countersteer, and a late unwind. Each must be found, and an identical lap must be clean.
using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GhostCoach
{
    public static class SteeringSelfTest
    {
        static int _fails;
        static void Check(bool ok, string what) { if (!ok) { Console.WriteLine("FAIL: " + what); _fails++; } }

        static LapTrace Copy(LapTrace r)
        {
            int N = LapTrace.N;
            var o = new LapTrace { LengthM = r.LengthM, Label = "own" };
            Array.Copy(r.V, o.V, N + 1); Array.Copy(r.Brake, o.Brake, N + 1); Array.Copy(r.Thr, o.Thr, N + 1);
            Array.Copy(r.Steer, o.Steer, N + 1); Array.Copy(r.Gear, o.Gear, N + 1);
            o.IntegrateTime();
            return o;
        }

        public static int Run(string root)
        {
            _fails = 0;
            var ic = CultureInfo.InvariantCulture;
            var r = ReplaySource.SyntheticReference();
            var corners = CornerAnalyzer.Detect(r);
            var c = corners[0];
            int N = LapTrace.N, a = (int)(c.ApexPct * N);
            Console.WriteLine(string.Format(ic, "Steering: {0} corners, T1 reference peak {1:0.00} rad, {2} corrections, unwinds at {3:0} m",
                corners.Count, c.RefSteerPeak, c.RefCorrections, c.RefUnwindPct * r.LengthM));
            Check(corners.All(k => k.RefSteerPeak > 0.5), "reference steering found in every corner");

            // the same lap: nothing to say about steering
            var same = CornerAnalyzer.Compare(c, Copy(r), r);
            Check(Math.Abs(same.SteerPeakPct) < 1 && same.SteerCorrections == 0 && !same.Countersteer && Math.Abs(same.UnwindM) < 2, "identical lap: steering matches");

            // 40% more lock around the apex
            var more = Copy(r);
            for (int k = a - more.BinsFor(60); k <= a + more.BinsFor(60); k++) more.Steer[k] *= 1.4;
            var x1 = CornerAnalyzer.Compare(c, more, r);
            Check(x1.SteerPeakPct > 30 && x1.SteerPeakPct < 50, "more steering lock found (" + x1.SteerPeakPct.ToString("0", ic) + "%)");

            // sawing at the wheel: a wobble through the corner
            var saw = Copy(r);
            for (int k = a - saw.BinsFor(40); k <= a + saw.BinsFor(40); k++) saw.Steer[k] += 0.15 * Math.Sin(2 * Math.PI * (k - a) * saw.MetersPerBin / 16.0);
            var x2 = CornerAnalyzer.Compare(c, saw, r);
            Check(x2.SteerCorrections >= 3, "steering corrections found (" + x2.SteerCorrections + " extra)");

            // a slide after the apex, caught with opposite lock
            var slide = Copy(r);
            int s0 = a + slide.BinsFor(25);
            double sign = c.RefSteerSign;
            for (int k = s0; k <= s0 + slide.BinsFor(15); k++) slide.Steer[k] = -sign * 0.35;
            var x3 = CornerAnalyzer.Compare(c, slide, r);
            Check(x3.Countersteer, "countersteer found");

            // holding the lock 30 m longer after the apex
            var hold = Copy(r);
            int sh = hold.BinsFor(30);
            for (int k = Math.Min(N, a + hold.BinsFor(120)); k > a; k--) hold.Steer[k] = k - sh > a ? r.Steer[k - sh] : r.Steer[a];
            var x4 = CornerAnalyzer.Compare(c, hold, r);
            Check(x4.UnwindM > 20 && x4.UnwindM < 40, "late unwind found (" + x4.UnwindM.ToString("0", ic) + " m)");

            // what the driver is told
            CornerAnalyzer.Sev sev;
            Console.WriteLine("  " + CornerAnalyzer.Verdict(c, x1, out sev));
            Console.WriteLine("  " + CornerAnalyzer.Verdict(c, x2, out sev));
            Console.WriteLine("  " + CornerAnalyzer.Verdict(c, x3, out sev));
            Console.WriteLine("  " + CornerAnalyzer.Verdict(c, x4, out sev));
            Check(CornerAnalyzer.Spoken(c, x3).Contains("rear stepped out") && CornerAnalyzer.Spoken(c, x1).Contains("less steering lock"), "spoken steering tips");

            // a reference without steering data (e.g. pedals-only CSV) switches the steering checks off
            var flat = Copy(r);
            for (int k = 0; k <= N; k++) flat.Steer[k] = 0;
            var fc = CornerAnalyzer.Detect(flat);
            Check(fc.Count > 0 && double.IsNaN(CornerAnalyzer.Compare(fc[0], more, flat).SteerPeakPct), "no steering data in the reference: not compared");

            // patterns over several laps, saved and loaded back
            var ctx = new SessionContext { CarPath = "steercar", TrackDir = "steertrack" };
            var hist = new LapHistory(Path.Combine(root, "steer"), ctx);
            for (int i = 0; i < 4; i++)
            {
                var res = CornerAnalyzer.Compare(c, i % 2 == 0 ? more : saw, r);
                var both = CornerAnalyzer.Compare(c, more, r);
                both.SteerCorrections = res.SteerCorrections + 2;      // every lap: more lock and sawing
                both.TimeLoss = 0.2;
                hist.Add(new LapRecord { When = DateTime.Now.AddMinutes(i).ToString("o"), LapTime = 90 + i, Valid = true, V = 2, RefId = "steer", RefLength = r.LengthM, Corners = { both } });
            }
            var back = new LapHistory(Path.Combine(root, "steer"), ctx);
            var ins = back.Analyze("steer", 10, corners);
            CornerInsight ci;
            Check(ins.TryGetValue(c.Number, out ci), "steering pattern built from saved laps");
            if (ci != null)
            {
                Console.WriteLine("  Pattern: " + string.Join(" | ", ci.Tips));
                Check(ci.SteerLaps == 4 && ci.SteerPeakMean > 30 && ci.Tips.Any(t => t.Contains("steering lock")) && ci.Tips.Any(t => t.Contains("steering corrections")),
                    "steering tips in your patterns");
            }

            Console.WriteLine(_fails == 0 ? "Steering analysis: all checks passed" : ("Steering analysis: " + _fails + " failed"));
            return _fails;
        }
    }
}
