// Finds corners in the reference lap and compares a driven lap against it, corner by corner.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GhostCoach
{
    public class Corner
    {
        public int Number;
        public string Name { get { return "T" + Number; } }
        public string CustomName = "";                       // e.g. "Abbey" (see CornerNames)
        /// What to show: number and name, e.g. "T3 The Loop" (or just "T3" when unnamed).
        public string Label { get { return CustomName.Length > 0 ? Name + " " + CustomName : Name; } }
        public bool Braked;             // false = lift/coast corner
        public double StartPct;         // search window start (end of previous straight)
        public double BrakePct;         // brake (or lift) onset in the reference
        public double TurnInPct;
        public double ApexPct;          // minimum speed point
        public double ThrottlePct;      // back to >50% throttle
        public double EndPct;           // evaluation point after exit
        public double ZoneEndPct;       // start of the next corner: corner + following straight = one "zone"
        public double MinSpeed;         // m/s
        public double EntrySpeed;       // m/s
        public double PeakBrake;
        public int ApexGear;

        // What the reference group actually does, as offsets from the consensus lap
        // (metres / km/h). You are only flagged when you fall outside this window.
        public int GroupSize = 1;
        public double BrakeLo, BrakeHi, TurnInLo, TurnInHi, ApexLo, ApexHi, ThrLo, ThrHi, MinSpdLo, MinSpdHi;
        public double BrakeAbsLo = double.NaN, BrakeAbsHi = double.NaN;   // group brake points, metres from S/F

        // How the reference steers through the corner (the median of the group when there is one).
        // RefSteerPeak below 0.1 rad means the reference has no usable steering data, so steering isn't compared.
        public double RefSteerPeak, RefUnwindPct = double.NaN, RefOpposite;
        public int RefSteerSign, RefCorrections;
    }

    /// Steering through one corner: peak lock, how often the wheel changes direction, countersteer, and where the lock comes off.
    public struct SteerStats
    {
        public double Peak;          // largest steering angle (radians at the wheel)
        public int Sign;             // which way the corner turns
        public int Corrections;      // direction changes of the wheel (1 = turn in, then unwind)
        public int UnwindIdx;        // first point after the apex with less than half the peak lock
        public double Opposite;      // largest steering against the corner from just before the apex (catching a slide)
    }

    public class CornerResult
    {
        public int Corner;
        public double BrakeM = double.NaN;       // + = braked later than reference
        public double TurnInM = double.NaN;      // + = turned in later
        public double ApexM = double.NaN;        // + = later apex
        public double ThrottleM = double.NaN;    // + = later on throttle
        public double MinSpeedKph = double.NaN;  // + = carried more speed
        public double PeakBrakeDelta = double.NaN; // own peak brake - ref peak brake (0..1)
        public double TimeLoss;                  // + = lost time vs reference over the corner
        public bool NoBrake;                     // reference braked, you didn't (or vice versa)
        public double BrakeAtM = double.NaN;     // your brake point, metres from S/F (for display)
        public double RefApexM = double.NaN;     // reference apex position: maps results to corners even if numbering changes
        public double StraightLoss = double.NaN; // time lost from corner exit to the next corner (slow exit costs time here)
        public double ExitKph = double.NaN;      // your speed vs reference at the corner exit point
        [System.Web.Script.Serialization.ScriptIgnore]
        public double ZoneLoss = double.NaN;     // live only: corner + the straight after it (up to the judge point), what the verdict is graded on
        public double EntryKph = double.NaN;     // your speed vs reference where the fast drivers start braking (- = you arrive slower)
        public bool LiftInstead;                 // reference brakes, you only lifted
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool LiftCompared;                // you only lifted: BrakeM is your lift vs the fast drivers' lift (live only)
        public bool BrakedInLift;                // reference only lifts, you braked
        public double CoastM = double.NaN;       // distance you coasted (off throttle, off brake) before braking
        public double OverlapM = double.NaN;     // extra distance with throttle and brake on together (vs reference)
        public int Gear;                         // your gear at your slowest point (0 = unknown)
        public int RefGear;                      // fast drivers' gear there
        public double SteerPeakPct = double.NaN;     // + = more steering lock than the reference (percent)
        public double SteerCorrections = double.NaN; // extra steering corrections compared with the reference
        public double UnwindM = double.NaN;          // + = held the lock longer after the apex (metres)
        public bool Countersteer;                    // you steered against the corner (a slide) where the reference didn't
        // With a group reference, the offsets above are measured from the EDGE of the group's
        // window (0 = inside what fast drivers do), not from one lap.
    }

    public static class CornerAnalyzer
    {
        const double BrakeOn = 0.08;
        const double LiftOn = 0.80;

        /// Corners are built from what the reference driver does: every brake application and every real lift
        /// (coming off full throttle) starts a corner. Complexes like Maggotts/Becketts/Chapel therefore split
        /// into their parts instead of being one long "corner".
        public static List<Corner> Detect(LapTrace r)
        {
            int N = LapTrace.N;
            var v = LapTrace.Smooth(r.V, r.BinsFor(8));
            var thr = LapTrace.Smooth(r.Thr, r.BinsFor(3));
            var corners = new List<Corner>();
            double[] acc = r.NoPedals ? LongAccel(r) : null;

            // 1) events: brake onsets and lifts from (near) full throttle
            //    (a lap without pedal data: where the car starts to slow down, braked when it slows hard)
            var ev = new List<KeyValuePair<int, bool>>();   // index, isBrake
            int lastBrake = -100000;
            if (acc != null)
                for (int k = 1; k <= N; k++)
                {
                    if (acc[k] < -DecelOn && acc[k - 1] >= -DecelOn && k - lastBrake > r.BinsFor(40))
                    {
                        double peak = 0;
                        for (int j = k; j <= Math.Min(N, k + r.BinsFor(250)) && acc[j] < 0; j++) peak = Math.Min(peak, acc[j]);
                        ev.Add(new KeyValuePair<int, bool>(k, peak <= -HardDecel));
                    }
                    if (acc[k] < -DecelOn) lastBrake = k;
                }
            for (int k = 1; k <= N && acc == null; k++)
            {
                if (r.Brake[k] > BrakeOn && r.Brake[k - 1] <= BrakeOn)
                {
                    if (k - lastBrake > r.BinsFor(40)) ev.Add(new KeyValuePair<int, bool>(k, true));
                    lastBrake = k;
                    continue;
                }
                if (r.Brake[k] > BrakeOn) lastBrake = k;
                if (thr[k] < LiftOn && thr[k - 1] >= LiftOn && r.Brake[k] <= BrakeOn)
                {
                    double before = 0;
                    for (int j = Math.Max(0, k - r.BinsFor(25)); j < k; j++) before = Math.Max(before, thr[j]);
                    if (before >= 0.95) ev.Add(new KeyValuePair<int, bool>(k, false));
                }
            }
            // a lift that's followed by braking within 40 m is just the start of a braking zone
            var merged = new List<KeyValuePair<int, bool>>();
            for (int i = 0; i < ev.Count; i++)
            {
                if (!ev[i].Value && i + 1 < ev.Count && ev[i + 1].Value && ev[i + 1].Key - ev[i].Key <= r.BinsFor(40)) continue;
                if (merged.Count > 0 && ev[i].Key - merged[merged.Count - 1].Key < r.BinsFor(25)) continue;
                merged.Add(ev[i]);
            }

            // 2) one corner per event: apex = slowest point before the next event
            for (int i = 0; i < merged.Count; i++)
            {
                int b = merged[i].Key;
                bool braked = merged[i].Value;
                int next = i + 1 < merged.Count ? merged[i + 1].Key : N;
                int lim = Math.Min(next, b + r.BinsFor(450));
                int a = b;
                for (int k = b; k <= Math.Min(N, lim); k++) if (v[k] < v[a]) a = k;
                int pk = Math.Max(0, b - r.BinsFor(20));
                for (int k = Math.Max(0, b - r.BinsFor(60)); k <= b; k++) if (v[k] > v[pk]) pk = k;
                double drop = v[pk] - v[a];
                double peakBrake = 0;
                for (int k = b; k <= a; k++) peakBrake = Math.Max(peakBrake, r.Brake[k]);
                bool keep = braked ? (drop >= 2.0 || peakBrake > 0.25) : drop >= 1.5;
                if (!keep) continue;

                var c = new Corner();
                c.Braked = braked;
                c.BrakePct = (double)b / N;
                c.ApexPct = (double)a / N;
                c.MinSpeed = r.V[a];
                c.EntrySpeed = v[pk];
                c.ApexGear = r.Gear[a];
                c.PeakBrake = peakBrake;
                int prevApex = corners.Count > 0 ? (int)(corners[corners.Count - 1].ApexPct * N) : 0;
                c.StartPct = (double)Math.Max(prevApex + 1, b - r.BinsFor(40)) / N;
                c.TurnInPct = TurnIn(r, (int)(c.StartPct * N), a);
                c.ThrottlePct = acc != null ? AccelOn(acc, a, Math.Min(N, Math.Min(next, a + r.BinsFor(400))))
                                            : ThrottleOn(r, a, Math.Min(N, Math.Min(next, a + r.BinsFor(400))));

                // corner ends once back on the throttle (+30 m), but before the next event
                int end = Math.Max(a + r.BinsFor(20), (int)(c.ThrottlePct * N) + r.BinsFor(30));
                end = Math.Min(end, Math.Max(a + 1, next - r.BinsFor(10)));
                c.EndPct = Math.Min(1.0, (double)end / N);
                SetRefSteering(c, r, a);
                corners.Add(c);
            }
            for (int i = 0; i < corners.Count; i++)
            {
                corners[i].Number = i + 1;
                corners[i].ZoneEndPct = i + 1 < corners.Count ? Math.Max(corners[i].EndPct, corners[i + 1].StartPct) : 1.0;
            }
            return corners;
        }

        static double TurnIn(LapTrace t, int from, int apex)
        {
            int lo = Math.Max(Math.Max(0, from), apex - t.BinsFor(250)), hi = Math.Min(LapTrace.N, apex + t.BinsFor(30));
            // peak steering near the apex, then walk back to where that same steering input began
            // (contiguous, same direction), so a previous bend's steering isn't mistaken for turn-in
            int near0 = Math.Max(lo, apex - t.BinsFor(80));
            int pk = near0;
            for (int k = near0; k <= hi; k++) if (Math.Abs(t.Steer[k]) > Math.Abs(t.Steer[pk])) pk = k;
            double peak = Math.Abs(t.Steer[pk]);
            if (peak < 0.05) return (double)apex / LapTrace.N;
            double sign = Math.Sign(t.Steer[pk]);
            int start = pk;
            while (start > lo && sign * t.Steer[start - 1] > peak * 0.4) start--;
            return (double)start / LapTrace.N;
        }

        /// Steering through [from, end] around the apex. Smoothed a little so sensor noise isn't counted as a correction.
        public static SteerStats Steering(LapTrace t, int from, int apex, int end)
        {
            int N = LapTrace.N;
            var st = new SteerStats { UnwindIdx = -1 };
            from = Math.Max(0, Math.Min(N, from)); end = Math.Max(0, Math.Min(N, end)); apex = Math.Max(from, Math.Min(end, apex));
            if (end <= from + 2) return st;
            var sw = LapTrace.Smooth(t.Steer, t.BinsFor(2));
            int pk = from;
            for (int k = from; k <= end; k++) if (Math.Abs(sw[k]) > Math.Abs(sw[pk])) pk = k;
            st.Peak = Math.Abs(sw[pk]); st.Sign = Math.Sign(sw[pk]);
            if (st.Peak < 0.1) return st;

            // direction changes of the wheel, with a dead band so tiny wobbles don't count
            double thr = Math.Max(0.03, st.Peak * 0.04), ext = sw[from];
            int dir = 0;
            for (int k = from + 1; k <= end; k++)
            {
                double v = sw[k];
                if (dir == 0) { if (v - ext > thr) { dir = 1; ext = v; } else if (ext - v > thr) { dir = -1; ext = v; } }
                else if (dir == 1) { if (v > ext) ext = v; else if (ext - v > thr) { st.Corrections++; dir = -1; ext = v; } }
                else { if (v < ext) ext = v; else if (v - ext > thr) { st.Corrections++; dir = 1; ext = v; } }
            }
            for (int k = Math.Max(from, apex - t.BinsFor(20)); k <= end; k++) st.Opposite = Math.Max(st.Opposite, -st.Sign * sw[k]);
            // where the lock comes off; may be after the corner window when the wheel is held too long
            for (int k = apex; k <= Math.Min(N, end + t.BinsFor(150)); k++) if (st.Sign * sw[k] < 0.5 * st.Peak) { st.UnwindIdx = k; break; }
            return st;
        }

        static void SetRefSteering(Corner c, LapTrace r, int apex)
        {
            int N = LapTrace.N;
            var s = Steering(r, (int)(c.TurnInPct * N), apex, (int)(c.EndPct * N));
            c.RefSteerPeak = s.Peak; c.RefSteerSign = s.Sign; c.RefCorrections = s.Corrections; c.RefOpposite = s.Opposite;
            c.RefUnwindPct = s.UnwindIdx >= 0 ? (double)s.UnwindIdx / N : double.NaN;
        }

        // ---- laps without pedal data (LMU online cars): brake and throttle points from the speed trace ----
        const double DecelOn = 1.5;      // m/s²: the car starts to slow (lift or brake)
        const double HardDecel = 6.0;    // m/s²: slowing this hard means braking, not just a lift
        const double AccelOnMs2 = 0.5;   // m/s²: back on the power after the apex

        /// Longitudinal acceleration per bin (m/s²) from the speed trace: a = v dv/ds.
        public static double[] LongAccel(LapTrace t)
        {
            int N = LapTrace.N;
            var v = LapTrace.Smooth(t.V, t.BinsFor(8));
            var a = new double[N + 1];
            double ds = Math.Max(0.1, t.MetersPerBin);
            for (int k = 0; k <= N; k++)
            {
                int k0 = Math.Max(0, k - 1), k1 = Math.Min(N, k + 1);
                a[k] = v[k] * (v[k1] - v[k0]) / ((k1 - k0) * ds);
            }
            return LapTrace.Smooth(a, t.BinsFor(3));
        }

        /// First bin in [from, to] where the car starts to slow; -1 when it doesn't.
        public static int SlowOnset(double[] acc, int from, int to)
        {
            for (int k = Math.Max(0, from); k <= Math.Min(acc.Length - 1, to); k++) if (acc[k] < -DecelOn) return k;
            return -1;
        }

        static bool HasSteer(LapTrace t)
        {
            for (int k = 0; k <= LapTrace.N; k += 5) if (Math.Abs(t.Steer[k]) > 0.05) return true;
            return false;
        }

        /// From the apex, first point where the car accelerates again.
        static double AccelOn(double[] acc, int apex, int max)
        {
            for (int k = apex; k <= max; k++) if (acc[k] > AccelOnMs2) return (double)k / LapTrace.N;
            return (double)max / LapTrace.N;
        }

        static double ThrottleOn(LapTrace t, int apex, int max)
        {
            // from the lowest throttle near the apex, first point back above 50%
            int lo = Math.Max(0, apex - t.BinsFor(40));
            int minK = lo;
            for (int k = lo; k <= Math.Min(max, apex + t.BinsFor(40)); k++) if (t.Thr[k] < t.Thr[minK]) minK = k;
            for (int k = minK; k <= max; k++) if (t.Thr[k] > 0.5) return (double)k / LapTrace.N;
            return (double)max / LapTrace.N;
        }

        /// Measures each group member against the consensus to learn the spread fast drivers use per corner.
        public static void ComputeBands(List<Corner> corners, LapTrace consensus, IList<LapTrace> members)
        {
            if (members == null || members.Count < 2) return;
            foreach (var c in corners)
            {
                var rs = members.Select(m => CompareRaw(c, m, consensus)).ToList();
                c.GroupSize = rs.Count;
                Band(rs.Select(x => x.BrakeM), out c.BrakeLo, out c.BrakeHi);
                Band(rs.Select(x => x.TurnInM), out c.TurnInLo, out c.TurnInHi);
                Band(rs.Select(x => x.ApexM), out c.ApexLo, out c.ApexHi);
                Band(rs.Select(x => x.ThrottleM), out c.ThrLo, out c.ThrHi);
                Band(rs.Select(x => x.MinSpeedKph), out c.MinSpdLo, out c.MinSpdHi);
                c.BrakeAbsLo = c.BrakePct * consensus.LengthM + c.BrakeLo;
                c.BrakeAbsHi = c.BrakePct * consensus.LengthM + c.BrakeHi;

                // steering: an averaged (consensus) lap has smoothed-out steering, so use the median of the real laps
                int N = LapTrace.N, a = (int)(c.ApexPct * N), ti = (int)(c.TurnInPct * N), e = (int)(c.EndPct * N);
                var ss = members.Select(m => Steering(m, ti, a, e)).Where(x => x.Peak >= 0.1 && (c.RefSteerSign == 0 || x.Sign == c.RefSteerSign)).ToList();
                if (ss.Count >= 2)
                {
                    c.RefSteerPeak = Median(ss.Select(x => x.Peak));
                    c.RefCorrections = (int)Math.Round(Median(ss.Select(x => (double)x.Corrections)));
                    c.RefOpposite = Median(ss.Select(x => x.Opposite));
                    var u = ss.Where(x => x.UnwindIdx >= 0).Select(x => (double)x.UnwindIdx / N).ToList();
                    c.RefUnwindPct = u.Count > 0 ? Median(u) : double.NaN;
                    if (c.RefSteerSign == 0) c.RefSteerSign = ss[0].Sign;
                }
            }
        }

        static double Median(IEnumerable<double> xs)
        {
            var l = xs.OrderBy(x => x).ToList();
            if (l.Count == 0) return double.NaN;
            return l.Count % 2 == 1 ? l[l.Count / 2] : (l[l.Count / 2 - 1] + l[l.Count / 2]) / 2;
        }

        static void Band(IEnumerable<double> xs, out double lo, out double hi)
        {
            var l = xs.Where(x => !double.IsNaN(x)).OrderBy(x => x).ToList();
            if (l.Count == 0) { lo = hi = 0; return; }
            // drop the single most extreme member on each side when the group is big enough
            if (l.Count >= 5) { l.RemoveAt(0); l.RemoveAt(l.Count - 1); }
            lo = Math.Min(0, l[0]); hi = Math.Max(0, l[l.Count - 1]);
        }

        /// Signed distance outside [lo, hi] (0 when inside).
        static double Outside(double v, double lo, double hi)
        {
            if (double.IsNaN(v)) return v;
            return v < lo ? v - lo : (v > hi ? v - hi : 0);
        }

        /// Compares a lap to the reference for one corner; with a group reference, offsets are
        /// expressed relative to the group's window instead of the consensus line.
        public static CornerResult Compare(Corner c, LapTrace lap, LapTrace r)
        {
            var x = CompareRaw(c, lap, r);
            // a lift where the fast drivers brake was measured against their lift: it isn't a brake point, so it isn't
            // drawn on the brake-point chart or map, and the brake window doesn't apply to it
            bool liftOnly = x.LiftCompared;
            if (!double.IsNaN(x.BrakeM) && !liftOnly) x.BrakeAtM = c.BrakePct * r.LengthM + x.BrakeM;
            if (c.GroupSize < 2) return x;
            if (!liftOnly) x.BrakeM = Outside(x.BrakeM, c.BrakeLo, c.BrakeHi);
            x.TurnInM = Outside(x.TurnInM, c.TurnInLo, c.TurnInHi);
            x.ApexM = Outside(x.ApexM, c.ApexLo, c.ApexHi);
            x.ThrottleM = Outside(x.ThrottleM, c.ThrLo, c.ThrHi);
            x.MinSpeedKph = Outside(x.MinSpeedKph, c.MinSpdLo, c.MinSpdHi);
            return x;
        }

        public static CornerResult CompareRaw(Corner c, LapTrace lap, LapTrace r)
        {
            int N = LapTrace.N;
            var res = new CornerResult { Corner = c.Number };
            double mPerPct = r.LengthM;
            int s = (int)(c.StartPct * N), a = (int)(c.ApexPct * N), e = (int)(c.EndPct * N);
            int search = Math.Min(N, a + lap.BinsFor(60));

            res.RefApexM = c.ApexPct * mPerPct;
            // speed you arrive with, where the fast drivers start braking: if you're already slower here, braking
            // earlier and lighter is a consequence, and the time was lost before this corner
            {
                int sb = Math.Max(0, Math.Min(N, (int)(c.BrakePct * N)));
                if (sb <= lap.CoveredTo) res.EntryKph = (lap.V[sb] - r.V[sb]) * 3.6;
            }
            int obrake = -1, olift = -1;
            for (int k = s; k <= search; k++) if (lap.Brake[k] > BrakeOn) { obrake = k; break; }
            for (int k = s; k <= search; k++) if (lap.Thr[k] < LiftOn) { olift = k; break; }
            int ob;
            // a lap without pedal data on either side: compare where each car starts to slow and to accelerate (speed only)
            bool speedOnly = r.NoPedals || lap.NoPedals;
            double[] lacc = speedOnly ? LongAccel(lap) : null;
            if (speedOnly)
            {
                ob = SlowOnset(lacc, s, search);
                if (obrake >= 0 && !lap.NoPedals)
                {
                    int k = obrake - 1, bins = 0;
                    while (k > s && lap.Thr[k] < 0.05 && lap.Brake[k] <= 0.05) { bins++; k--; }
                    double coast = bins * lap.MetersPerBin;
                    if (coast > 15) res.CoastM = coast;
                }
            }
            else if (c.Braked)
            {
                // where did you start slowing? normally the brake; if you never braked, your lift
                ob = obrake;
                if (obrake < 0 && olift >= 0)
                {
                    // you only lifted: compare your lift with where the fast drivers lift (not with their brake point),
                    // and only call it "lifted instead of braking" when they really brake (not a light dab)
                    ob = -1;
                    int rlift = -1;
                    for (int k = s; k <= search; k++) if (r.Thr[k] < LiftOn) { rlift = k; break; }
                    if (rlift >= 0) res.BrakeM = ((double)(olift - rlift) / N) * mPerPct;
                    res.LiftCompared = true;
                    res.LiftInstead = c.PeakBrake >= 0.3;
                }
                else if (obrake < 0) res.NoBrake = true;
                // coasting = truly off both pedals right before the brake (partial throttle doesn't count)
                if (obrake >= 0)
                {
                    int k = obrake - 1, bins = 0;
                    while (k > s && lap.Thr[k] < 0.05 && lap.Brake[k] <= 0.05) { bins++; k--; }
                    double coast = bins * lap.MetersPerBin;
                    if (coast > 15) res.CoastM = coast;
                }
            }
            else
            {
                // lift corner: your first lift (or brake if you braked straight away)
                ob = olift >= 0 && (obrake < 0 || olift <= obrake) ? olift : obrake;
                if (obrake >= 0)
                {
                    double pkb = 0;
                    for (int k = obrake; k <= search; k++) pkb = Math.Max(pkb, lap.Brake[k]);
                    if (pkb > 0.15) res.BrakedInLift = true;
                }
            }
            if (ob >= 0) res.BrakeM = ((double)ob / N - c.BrakePct) * mPerPct;

            // pedal overlap: still on the throttle while braking (fights the brakes, unsettles the car)
            {
                // A short overlap while swapping pedals is normal and harmless. It only matters when both pedals
                // work against each other for a while: that scrubs speed and heats the tyres and brakes.
                // So: time with both pedals on, and how hard (the smaller of the two pedals), beyond the reference.
                double ovM = 0, ovS = 0, ovHeat = 0, rS = 0, rHeat = 0;
                for (int k = s; k <= search; k++)
                    if (lap.Brake[k] > 0.1 && lap.Thr[k] > 0.2)
                    {
                        double dt = lap.MetersPerBin / Math.Max(5, lap.V[k]);
                        ovM += lap.MetersPerBin; ovS += dt; ovHeat += dt * Math.Min(lap.Brake[k], lap.Thr[k]);
                    }
                for (int k = s; k <= search; k++)
                    if (r.Brake[k] > 0.1 && r.Thr[k] > 0.2)
                    {
                        double dt = r.MetersPerBin / Math.Max(5, r.V[k]);
                        rS += dt; rHeat += dt * Math.Min(r.Brake[k], r.Thr[k]);
                    }
                // flagged only at about 0.35 s or more of overlap with real pressure on both pedals
                // (for example 0.4 s with 30% throttle and 30% brake), beyond what the fast drivers do
                if (ovS - rS >= 0.35 && ovHeat - rHeat >= 0.1) res.OverlapM = ovM;
            }

            double pk = 0;
            for (int k = Math.Max(s, ob); k <= search; k++) pk = Math.Max(pk, lap.Brake[k]);
            if (c.Braked && ob >= 0 && !speedOnly) res.PeakBrakeDelta = pk - c.PeakBrake;

            // own apex = min speed in a window around the reference apex
            int lo = Math.Max(s, a - lap.BinsFor(80)), hi = Math.Min(e, a + lap.BinsFor(80));
            int oa = lo;
            for (int k = lo; k <= hi; k++) if (lap.V[k] < lap.V[oa]) oa = k;
            res.ApexM = ((double)oa / N - c.ApexPct) * mPerPct;
            res.Gear = lap.Gear[oa]; res.RefGear = c.ApexGear;
            res.MinSpeedKph = (lap.V[oa] - c.MinSpeed) * 3.6;

            double ti = TurnIn(lap, s, oa);
            // turn-in needs steering on both laps (online LMU cars report none)
            if (!speedOnly || (HasSteer(lap) && HasSteer(r))) res.TurnInM = (ti - c.TurnInPct) * mPerPct;

            // steering, only when both laps have steering data and turn the same way
            if (c.RefSteerPeak >= 0.1)
            {
                var os = Steering(lap, Math.Min((int)(ti * N), oa), oa, e);
                if (os.Peak >= 0.1 && os.Sign == c.RefSteerSign)
                {
                    res.SteerPeakPct = (os.Peak / c.RefSteerPeak - 1) * 100;
                    res.SteerCorrections = os.Corrections - c.RefCorrections;
                    if (os.UnwindIdx >= 0 && !double.IsNaN(c.RefUnwindPct)) res.UnwindM = ((double)os.UnwindIdx / N - c.RefUnwindPct) * mPerPct;
                    res.Countersteer = os.Opposite > 0.08 && c.RefOpposite < 0.04;
                }
            }
            double th = speedOnly ? AccelOn(lacc, oa, Math.Min(N, oa + lap.BinsFor(400))) : ThrottleOn(lap, oa, Math.Min(N, oa + lap.BinsFor(400)));
            res.ThrottleM = (th - c.ThrottlePct) * mPerPct;

            res.TimeLoss = (lap.T[e] - lap.T[s]) - (r.T[e] - r.T[s]);
            res.ExitKph = (lap.V[e] - r.V[e]) * 3.6;
            // the following straight, up to the next corner (only when the lap already covers it)
            int z = Math.Min(N, (int)(c.ZoneEndPct * N));
            if (z > e && z <= lap.CoveredTo) res.StraightLoss = (lap.T[z] - lap.T[e]) - (r.T[z] - r.T[e]);
            return res;
        }

        /// Where a corner is judged live: after the straight that follows it (a slow exit only costs time there),
        /// but no more than 400 m past the corner's end so the feedback still arrives close to the corner.
        public static double JudgePct(Corner c, double lengthM)
        {
            double cap = c.EndPct + 400.0 / Math.Max(500, lengthM);
            double j = Math.Min(Math.Max(c.EndPct, c.ZoneEndPct), cap);
            if (j >= 0.995) j = Math.Max(c.EndPct, Math.Min(j, 0.994));
            return j;
        }

        /// Time lost from the corner's start to pct (corner + straight so far). NaN if the lap doesn't cover it yet.
        public static double LossTo(Corner c, LapTrace lap, LapTrace r, double pct)
        {
            int N = LapTrace.N;
            int s = (int)(c.StartPct * N), j = Math.Min(N, (int)(pct * N));
            if (j <= s || j > lap.CoveredTo) return double.NaN;
            return (lap.T[j] - lap.T[s]) - (r.T[j] - r.T[s]);
        }

        /// One short instruction for voice feedback, e.g. "Turn 3, brake 13 metres earlier". Empty when nothing to say.
        public static string Spoken(Corner c, CornerResult x)
        {
            string t = (c.CustomName.Length > 0 ? c.CustomName.Replace("/", " ") : "Turn " + c.Number) + ", ";
            double exitCost = NetLoss(x) - x.TimeLoss;
            if (exitCost >= 0.08 && x.TimeLoss < exitCost * 0.5)
                return t + (!double.IsNaN(x.MinSpeedKph) && x.MinSpeedKph >= 3 || !double.IsNaN(x.BrakeM) && x.BrakeM >= 6
                    ? "you're overdriving the entry, slower in, faster out" : "focus on the exit, you lose it on the straight");
            if (x.LiftInstead) return t + "brake, don't just lift";
            if (x.BrakedInLift) return t + "lift only, no brake";
            if (!double.IsNaN(x.OverlapM) && x.OverlapM >= 12) return t + "off the throttle before braking";
            if (!double.IsNaN(x.CoastM) && x.CoastM >= 30) return t + "don't coast, brake later";
            if (x.NoBrake) return t + "use the brakes";
            if (!double.IsNaN(x.EntryKph) && x.EntryKph <= -5 && (double.IsNaN(x.BrakeM) || x.BrakeM < 8)) return t + "carry more speed in from the corner before";
            if (!double.IsNaN(x.BrakeM) && x.BrakeM <= -6) return t + (c.Braked ? "brake " : "lift ") + (-x.BrakeM).ToString("0") + " metres later";
            if (!double.IsNaN(x.BrakeM) && x.BrakeM >= 6) return t + (c.Braked ? "brake " : "lift ") + x.BrakeM.ToString("0") + " metres earlier";
            if (!double.IsNaN(x.MinSpeedKph) && x.MinSpeedKph <= -4) return t + "carry " + (-x.MinSpeedKph).ToString("0") + " more k p h";
            if (!double.IsNaN(x.ApexM) && x.ApexM <= -12) return t + "apex later";
            if (!double.IsNaN(x.ApexM) && x.ApexM >= 12) return t + "apex earlier";
            if (!double.IsNaN(x.ThrottleM) && x.ThrottleM >= 12) return t + "throttle earlier";
            if (x.Countersteer) return t + "the rear stepped out, smoother on the throttle";
            if (!double.IsNaN(x.SteerPeakPct) && x.SteerPeakPct >= 25) return t + "less steering lock";
            if (!double.IsNaN(x.SteerCorrections) && x.SteerCorrections >= 3) return t + "smoother steering";
            if (!double.IsNaN(x.UnwindM) && x.UnwindM >= 20) return t + "unwind the wheel earlier";
            if (NetLoss(x) > 0.1) return t + "lost " + NetLoss(x).ToString("0.0", CultureInfo.InvariantCulture);
            return "";
        }

        // ---------------- feedback wording ----------------
        public enum Sev { Good, Info, Warn, Bad }

        /// Short live verdict for one corner, e.g. "T4  braked 14 m early · min -6 km/h  +0.12s".
        public static string Verdict(Corner c, CornerResult x, out Sev sev)
        {
            var parts = new List<string>();
            sev = Sev.Good;
            if (x.LiftInstead) { parts.Add("lifted instead of braking"); sev = Sev.Warn; }
            else if (x.BrakedInLift) { parts.Add("braked where the fast drivers only lift"); sev = Sev.Warn; }
            if (!double.IsNaN(x.CoastM) && x.CoastM >= 30) { parts.Add("coasted " + x.CoastM.ToString("0") + " m before braking"); sev = Sev.Warn; }
            if (!double.IsNaN(x.OverlapM)) { parts.Add("overlapped throttle and brake for " + x.OverlapM.ToString("0") + " m"); sev = Sev.Warn; }
            bool arrivedSlow = !double.IsNaN(x.EntryKph) && x.EntryKph <= -5;
            if (x.NoBrake) { parts.Add("didn't brake or lift"); sev = Sev.Warn; }
            else if (arrivedSlow && (double.IsNaN(x.BrakeM) || x.BrakeM < 8))
            {
                // slower on arrival: an early, light brake is the result, not the cause
                parts.Insert(0, "arrived " + Math.Abs(x.EntryKph).ToString("0") + " km/h slower");
                sev = Sev.Warn;
            }
            else if (!x.LiftInstead && !x.BrakedInLift && !double.IsNaN(x.BrakeM) && Math.Abs(x.BrakeM) >= 8)
            {
                parts.Add((c.Braked ? "braked " : "lifted ") + Math.Abs(x.BrakeM).ToString("0") + " m " + (x.BrakeM > 0 ? "late" : "early"));
                sev = Sev.Warn;
            }
            if (!double.IsNaN(x.MinSpeedKph) && Math.Abs(x.MinSpeedKph) >= 3)
                parts.Add(Math.Abs(x.MinSpeedKph).ToString("0") + " km/h " + (x.MinSpeedKph > 0 ? "faster" : "slower") + " mid-corner");
            if (!double.IsNaN(x.ApexM) && Math.Abs(x.ApexM) >= 12)
                parts.Add(x.ApexM < 0 ? "early apex" : "late apex");
            if (!double.IsNaN(x.TurnInM) && Math.Abs(x.TurnInM) >= 10)
                parts.Add("turned in " + Math.Abs(x.TurnInM).ToString("0") + " m " + (x.TurnInM > 0 ? "late" : "early"));
            if (!double.IsNaN(x.ThrottleM) && x.ThrottleM >= 12)
                parts.Add("full throttle " + x.ThrottleM.ToString("0") + " m late");
            if (x.Gear > 0 && x.RefGear > 0 && x.Gear != x.RefGear)
                parts.Add("gear " + x.Gear + " (fast drivers use " + x.RefGear + ")");
            if (x.Countersteer) { parts.Add("caught a slide"); if (sev == Sev.Good) sev = Sev.Info; }
            if (!double.IsNaN(x.SteerPeakPct) && x.SteerPeakPct >= 20)
                parts.Add(x.SteerPeakPct.ToString("0") + "% more steering lock");
            if (!double.IsNaN(x.SteerCorrections) && x.SteerCorrections >= 2)
                parts.Add(x.SteerCorrections.ToString("0") + " extra steering corrections");
            if (!double.IsNaN(x.UnwindM) && x.UnwindM >= 15)
                parts.Add("held the lock " + x.UnwindM.ToString("0") + " m longer");

            // graded on the corner AND the straight after it: a faster entry that ruins the exit isn't a gain
            var ic = CultureInfo.InvariantCulture;
            double net = NetLoss(x);
            double exitCost = net - x.TimeLoss;                       // what the straight added (+ = lost there)
            bool exitProblem = exitCost >= 0.04 && net > 0.02;
            if (exitProblem)
            {
                string why = !double.IsNaN(x.ExitKph) && x.ExitKph <= -2 ? "exit " + Math.Abs(x.ExitKph).ToString("0") + " km/h slower" : "slow exit";
                parts.Insert(0, why + ", lost " + exitCost.ToString("0.00", ic) + " s on the straight");
                if (sev == Sev.Good) sev = Sev.Warn;
            }
            if (net > 0.15) sev = Sev.Bad;
            else if (net > 0.05 && sev == Sev.Good) sev = Sev.Warn;
            else if (net < -0.03 && sev != Sev.Bad) sev = Sev.Good;
            if (parts.Count == 0) parts.Add(net <= 0.03 ? "matched the fast drivers" : "small loss");
            // when the corner didn't cost time, the details don't matter; otherwise keep the two most important (listed first)
            if (net <= 0.03 && sev != CornerAnalyzer.Sev.Bad) { parts = new List<string> { "good" }; sev = Sev.Good; }
            else if (parts.Count > 2) parts = parts.Take(2).ToList();
            string time = net >= 0.02 ? "lost " + net.ToString("0.00", ic) + " s" : net <= -0.02 ? "gained " + (-net).ToString("0.00", ic) + " s" : "";
            if (time.Length > 0 && x.TimeLoss <= -0.02 && net > 0.02)
                time += " (gained " + (-x.TimeLoss).ToString("0.00", ic) + " in the corner, gave it back on the exit)";
            if (time.Length > 0 && !double.IsNaN(x.ZoneLoss)) time += " incl. exit";
            return c.Label + ": " + string.Join(", ", parts) + (time.Length > 0 ? ". " + time.Substring(0, 1).ToUpper() + time.Substring(1) : "");
        }

        /// Corner + the following straight when known (live: up to the judge point; full laps: to the next corner).
        public static double NetLoss(CornerResult x)
        {
            if (!double.IsNaN(x.ZoneLoss)) return x.ZoneLoss;
            if (!double.IsNaN(x.StraightLoss)) return x.TimeLoss + x.StraightLoss;
            return x.TimeLoss;
        }
    }
}
