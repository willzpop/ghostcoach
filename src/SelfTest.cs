// Headless checks: run the whole coaching pipeline on simulated laps, and probe the Garage 61 API.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace GhostCoach
{
    public static class SelfTest
    {
        public static int Run(string[] args)
        {
            AttachConsole(-1);
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachSelfTest_" + DateTime.Now.Ticks);
            Directory.CreateDirectory(root);
            int fails = 0;

            // 1) session YAML parsing (optional real file)
            string yamlArg = Arg(args, "--yaml");
            if (yamlArg != null)
            {
                var ctx = SessionContext.Parse(File.ReadAllText(yamlArg), 0);
                Console.WriteLine("YAML: " + ctx.Describe() + " | car " + ctx.CarId + "/" + ctx.CarPath + " | track " + ctx.TrackId + "/" + ctx.TrackDir +
                    " | " + ctx.TrackLengthM + " m | " + ctx.EventType + "/" + ctx.SessionType + " | test drive=" + ctx.IsTestDrive + " | " + ctx.StaticConditions + " | user " + ctx.UserId);
                if (ctx.CarId == 0 || ctx.TrackId == 0 || ctx.CarPath.Length == 0) { Console.WriteLine("FAIL: yaml fields missing"); fails++; }
            }

            // 2) reference: synthetic, round-tripped through a Garage61-like CSV (km/h, percent pedals, degrees, LapDist)
            LapTrace refLap;
            string csvArg = Arg(args, "--csv");
            string info;
            if (csvArg != null) refLap = LapTrace.FromCsv(File.ReadAllText(csvArg), 0, out info);
            else
            {
                var syn = ReplaySource.SyntheticReference();
                var sb = new StringBuilder("Speed,LapDist,Brake,Throttle,SteeringWheelAngle,Gear,PositionType\n");
                for (int b = 0; b <= LapTrace.N; b += 1)
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:0.00},{1:0.0},{2:0.0},{3:0.0},{4:0.00},{5},3",
                        syn.V[b] * 3.6, syn.LengthM * b / LapTrace.N, syn.Brake[b] * 100, syn.Thr[b] * 100, syn.Steer[b] * 180 / Math.PI, syn.Gear[b]));
                refLap = LapTrace.FromCsv(sb.ToString(), 0, out info);
                double err = Math.Abs(refLap.LapTime - syn.LapTime);
                Console.WriteLine(string.Format("CSV round-trip: lap {0:0.000}s vs {1:0.000}s, length {2:0} m", refLap.LapTime, syn.LapTime, refLap.LengthM));
                if (err > 0.2 || Math.Abs(refLap.LengthM - syn.LengthM) > 5) { Console.WriteLine("FAIL: CSV round-trip"); fails++; }
            }
            Console.WriteLine("CSV: " + info);

            // 3) group selection: 40 drivers incl. 2 aliens, you at 90.0s
            {
                var field = new System.Collections.Generic.List<G61Lap>();
                var rnd = new Random(7);
                for (int i = 0; i < 40; i++)
                    field.Add(new G61Lap { Id = "L" + i, Driver = "D" + i, LapTime = 86.5 + i * 0.15, Clean = true,
                        TrackTemp = 30 + rnd.Next(-6, 7), AirTemp = 20, Telemetry = true, Start = DateTime.UtcNow.AddDays(-10) });
                field.Add(new G61Lap { Id = "alien1", Driver = "Alien1", LapTime = 84.0, Clean = true, TrackTemp = 30, AirTemp = 20, Telemetry = true, Start = DateTime.UtcNow });
                field.Add(new G61Lap { Id = "alien2", Driver = "Alien2", LapTime = 84.3, Clean = true, TrackTemp = 30, AirTemp = 20, Telemetry = true, Start = DateTime.UtcNow });
                var now = new Conditions { TrackTempC = 30, AirTempC = 20, UsagePct = 50 };
                var ranked = Garage61Client.Rank(field, now, 1.0);
                string why;
                var g1 = Garage61Client.PickGroup(ranked, 90.0, 5, out why);
                Console.WriteLine("Group vs your 1:30.000 → " + why + ": " + string.Join(", ", g1.Select(l => l.Driver + " " + l.LapTime.ToString("0.00"))));
                if (g1.Count != 5 || g1.Any(l => l.Driver.StartsWith("Alien") || l.LapTime > 89.73 || l.LapTime < 87.3)) { Console.WriteLine("FAIL: group pick (known pace)"); fails++; }
                var g2 = Garage61Client.PickGroup(ranked, double.NaN, 5, out why);
                Console.WriteLine("Group, pace unknown → " + why + ": " + string.Join(", ", g2.Select(l => l.Driver + " " + l.LapTime.ToString("0.00"))));
                if (g2.Count != 5 || g2.Any(l => l.Driver.StartsWith("Alien"))) { Console.WriteLine("FAIL: group pick (unknown pace)"); fails++; }
            }

            // 4) consensus reference from 5 drivers who each brake a few metres differently
            var corners0 = CornerAnalyzer.Detect(refLap);
            var members = new System.Collections.Generic.List<LapTrace>();
            for (int i = 0; i < 5; i++) members.Add(Member(refLap, corners0, i));
            var cons = LapTrace.Consensus(members);
            cons.Label = "group of 5"; cons.Id = "g"; cons.Source = "group";
            Console.WriteLine(string.Format("Consensus lap {0:0.000}s from members {1}", cons.LapTime, string.Join(", ", members.Select(m => m.LapTime.ToString("0.000")))));

            // 5) drive simulated laps through the coach
            int laps = 6;
            var src = new ReplaySource(cons, laps, 0);
            var coach = new Coach(root);
            coach.Log = s => Console.WriteLine("  [log] " + s);
            coach.SessionChanged += ctx => coach.SetReference(cons, members);
            string lastV = "";
            int verdicts = 0, frames = 0, lapsDone = 0;
            double minDelta = 0, maxDelta = 0;
            coach.LapCompleted += r => lapsDone++;
            while (!src.Finished && frames < 60 * 60 * 30)
            {
                var f = src.Next();
                if (f == null) continue;
                coach.Process(f);
                frames++;
                var st = coach.Snapshot();
                if (st.LastVerdict != lastV) { lastV = st.LastVerdict; verdicts++; if (lapsDone == 2) Console.WriteLine("  [live] " + lastV); }
                if (!double.IsNaN(st.Delta)) { minDelta = Math.Min(minDelta, st.Delta); maxDelta = Math.Max(maxDelta, st.Delta); }
            }
            Console.WriteLine(string.Format("Simulated {0} frames, {1} laps completed, {2} corner verdicts, delta range {3:0.00}..{4:0.00}s",
                frames, lapsDone, verdicts, minDelta, maxDelta));
            if (lapsDone < laps - 1) { Console.WriteLine("FAIL: laps not detected"); fails++; }
            if (verdicts < coach.Corners.Count) { Console.WriteLine("FAIL: too few verdicts"); fails++; }

            Console.WriteLine();
            Console.WriteLine("History report:");
            Console.WriteLine(coach.History.Report(coach.RefId, coach.Insights));

            // reload history from disk to check persistence
            var h2 = new LapHistory(root, coach.Ctx);
            var ins2 = h2.Analyze(coach.RefId, 25);
            Console.WriteLine("Reloaded " + h2.Laps.Count + " laps from disk, " + ins2.Count + " corner insights");
            if (h2.Laps.Count != lapsDone || ins2.Count == 0) { Console.WriteLine("FAIL: history persistence"); fails++; }

            // sanity: simulated habit at T1 is braking ~18 m early, T3 ~15 m late (vs consensus);
            // reported offsets are beyond the group window, so a few metres smaller. T4 habit is 0 → inside window.
            CornerInsight t1, t3, t4;
            ins2.TryGetValue(1, out t1); ins2.TryGetValue(3, out t3); ins2.TryGetValue(4, out t4);
            foreach (var c in coach.Corners.Take(4))
                Console.WriteLine(string.Format("{0}: group brake window {1:0}–{2:0} m, min speed window {3:+0;-0}..{4:+0;-0} km/h",
                    c.Name, c.BrakeAbsLo, c.BrakeAbsHi, c.MinSpdLo, c.MinSpdHi));
            Console.WriteLine(string.Format("T1 brake beyond window {0:0.0} m (expect -18..-8), T3 {1:0.0} m (expect +5..+15), T4 {2:0.0} m (expect ~0)",
                t1 == null ? double.NaN : t1.BrakeMean, t3 == null ? double.NaN : t3.BrakeMean, t4 == null ? double.NaN : t4.BrakeMean));
            if (t1 == null || t1.BrakeMean > -8 || t1.BrakeMean < -19) { Console.WriteLine("FAIL: T1 brake offset"); fails++; }
            if (t3 == null || t3.BrakeMean < 5 || t3.BrakeMean > 16) { Console.WriteLine("FAIL: T3 brake offset"); fails++; }
            if (t4 == null || Math.Abs(t4.BrakeMean) > 1.5) { Console.WriteLine("FAIL: T4 should be inside the window"); fails++; }

            // 6) manual multi-CSV group load (what "Load reference CSVs…" does)
            {
                string dir = Path.Combine(root, "csvs");
                Directory.CreateDirectory(dir);
                var paths = new System.Collections.Generic.List<string>();
                for (int i = 0; i < members.Count; i++)
                {
                    var sb = new StringBuilder("LapDistPct,Speed,Brake,Throttle,SteeringWheelAngle,Gear\n");
                    var m = members[i];
                    for (int b = 0; b <= LapTrace.N; b++)
                        sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:0.######},{1:0.###},{2:0.###},{3:0.###},{4:0.####},{5}",
                            (double)b / LapTrace.N, m.V[b], m.Brake[b], m.Thr[b], m.Steer[b], m.Gear[b]));
                    string p = Path.Combine(dir, "driver" + i + ".csv");
                    File.WriteAllText(p, sb.ToString());
                    paths.Add(p);
                }
                var ctl = new Controller(new Config(), new ReplaySource(refLap, 1, 0));
                ctl.OnLog += s => Console.WriteLine("  [ctl] " + s);
                ctl.Coach.Ctx = SessionContext.Parse(string.Format(CultureInfo.InvariantCulture,
                    "WeekendInfo:\n TrackName: t\n TrackLength: {0:0.0000} km\n", cons.LengthM / 1000.0), 0);
                ctl.LoadReferenceFiles(paths.ToArray(), false);
                var r = ctl.Coach.Ref;
                bool ok = r != null && r.Source == "group" && ctl.Coach.Corners.Count > 0 && ctl.Coach.Corners[0].GroupSize == members.Count
                          && Math.Abs(r.LapTime - cons.LapTime) < 0.3;
                Console.WriteLine(string.Format("Manual group lap {0:0.000}s (expected ~{1:0.000}s)", r == null ? 0 : r.LapTime, cons.LapTime));
                if (!ok) { Console.WriteLine("FAIL: manual group load"); fails++; }
            }

            // 8) corner-name alignment survives a moved start/finish line and missing/extra corners
            {
                var cs = new System.Collections.Generic.List<Corner>();
                double[] apex = { .157, .180, .343, .372, .528, .610, .683, .863, .942 };   // Abbey missing, an extra corner at .610
                double shift = 0.03;                                                         // S/F moved 3% of the lap
                for (int i = 0; i < apex.Length; i++) cs.Add(new Corner { Number = i + 1, ApexPct = (apex[i] + shift) % 1.0 });
                CornerNames.Apply(cs, "silverstone 2019 gp", 5796);
                string got = string.Join(", ", cs.Select(c => c.Label));
                Console.WriteLine("Name alignment (shifted S/F, missing + extra corner): " + got);
                if (cs[0].CustomName != "Village" || cs[4].CustomName != "Copse" || cs[8].CustomName != "Vale")
                { Console.WriteLine("FAIL: corner name alignment"); fails++; }
            }

            // 11) deleting laps removes them from history, their traces, and rebuilds the best lap
            {
                var hh = new LapHistory(Path.Combine(root, "del"), coach.Ctx);
                var t0 = DateTime.Now.AddMinutes(-10);
                for (int i = 0; i < 3; i++)
                {
                    var when = t0.AddMinutes(i);
                    hh.Add(new LapRecord { When = when.ToString("s", CultureInfo.InvariantCulture), LapTime = 70 + i, Valid = true, RefId = "x" });
                    var tr = members[i]; tr.LapTime = 70 + i; hh.SaveLapTrace(tr, when);
                }
                hh.Delete(new[] { hh.Laps[0] });
                var again = new LapHistory(Path.Combine(root, "del"), coach.Ctx);
                int traces = Directory.GetFiles(hh.LapsDir, "*.csv").Length;
                double bestT = double.Parse(File.ReadLines(hh.BestLapPath).First().Split(',')[2], CultureInfo.InvariantCulture);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Delete laps: {0} laps and {1} traces left, best now {2:0.0}s", again.Laps.Count, traces, bestT));
                if (again.Laps.Count != 2 || traces != 2 || Math.Abs(bestT - 71) > 0.01) { Console.WriteLine("FAIL: delete laps"); fails++; }
            }

            // 12) coach overlay with reminder banners at every size draws without errors (this crashed on start once)
            {
                var errs = new System.Collections.Generic.List<string>();
                RenderGuard.Log = s => errs.Add(s);
                foreach (double h in new[] { 90.0, 110, 150, 250 })
                    foreach (int level in new[] { 1, 2 })
                        foreach (bool pseudo in new[] { true, false })
                        {
                            var cfg2 = new Config { ReadOnly = true, CoachBoxH = h, ShowPseudoDriver = pseudo };
                            var rem = new Reminders(cfg2);
                            rem.Active.Add(new Reminder { Key = "x", Level = level, Text = "Pit limiter on before the pit lane" });
                            var v = new CoachOverlayView(coach, cfg2) { Reminders = rem };
                            v.Measure(new System.Windows.Size(2000, 2000));
                            v.Arrange(new System.Windows.Rect(v.DesiredSize));
                            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(400, 300, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                            bmp.Render(v);
                        }
                // a long corner tip wraps instead of being cut off
                {
                    var snap = coach.Snapshot();
                    string oldV = snap.LastVerdict; var oldAt = snap.LastVerdictAt;
                    snap.LastVerdict = "Lesmo 1: exit 8 km/h slower, lost 0.31 s on the straight (gained 0.12 in the corner, gave it back on the exit). Focus on the exit.";
                    snap.LastVerdictAt = DateTime.Now;
                    foreach (double h in new[] { 90.0, 150, 250 })
                    {
                        var cfg3 = new Config { ReadOnly = true, CoachBoxH = h, CoachW = 380, ShowPseudoDriver = true };
                        var v = new CoachOverlayView(coach, cfg3);
                        v.Measure(new System.Windows.Size(2000, 2000));
                        v.Arrange(new System.Windows.Rect(v.DesiredSize));
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(400, 260, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(v);
                        string png = Environment.GetEnvironmentVariable("GHOSTCOACH_TEST_PNG");
                        if (!string.IsNullOrEmpty(png))
                        {
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                            using (var fs = File.Create(png + "_" + h + ".png")) enc.Save(fs);
                        }
                    }
                    snap.LastVerdict = oldV; snap.LastVerdictAt = oldAt;

                    // text lap delta: slower (red) and faster (green), with the mode label
                    double oldD = snap.Delta;
                    foreach (double dv in new[] { 0.24, -0.317 })
                    {
                        snap.Delta = dv;
                        var dview = new DeltaTextView(coach, new SectorTimer(), new Config { ReadOnly = true });
                        if (dv < 0) dview.Flash();
                        dview.Measure(new System.Windows.Size(2000, 2000));
                        dview.Arrange(new System.Windows.Rect(dview.DesiredSize));
                        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(240, 90, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(dview);
                        string png = Environment.GetEnvironmentVariable("GHOSTCOACH_TEST_PNG");
                        if (!string.IsNullOrEmpty(png))
                        {
                            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                            using (var fs = File.Create(png + "_delta" + (dv > 0 ? "slow" : "fast") + ".png")) enc.Save(fs);
                        }
                    }
                    snap.Delta = oldD;
                }
                Console.WriteLine("Coach overlay with reminders: " + (errs.Count == 0 ? "no drawing errors" : errs[0]));
                if (errs.Count > 0) { Console.WriteLine("FAIL: coach overlay drawing"); fails++; }
            }

            // 9) lap filtering: a spin (slow section) on one lap and an incident on another are ignored
            {
                var c3 = new Coach(Path.Combine(root, "filter"));
                var recs = new System.Collections.Generic.List<LapRecord>();
                c3.LapCompleted += r => recs.Add(r);
                c3.SessionChanged += ctx => c3.SetReference(cons, members);
                var src3 = new ReplaySource(refLap, 4, 0);
                int lapNo = -1, inc = 0; double prevPct = 0;
                while (!src3.Finished)
                {
                    var f = src3.Next(); if (f == null) continue;
                    if (f.Connected && f.Pct < prevPct - 0.5) lapNo++;
                    prevPct = f.Pct;
                    if (lapNo == 1 && f.Pct > 0.40 && f.Pct < 0.43) f.Speed *= 0.4;   // "spin"
                    if (lapNo == 2 && f.Pct > 0.6) inc = 4;                         // contact, +4x
                    f.Incidents = inc;
                    c3.Process(f);
                }
                Console.WriteLine("Lap filter: " + string.Join(" | ", recs.Select(r => (r.Valid ? "counted" : "ignored (" + r.Reason + ")"))));
                if (recs.Count < 3 || recs[0].Valid == false || recs[1].Valid || recs[2].Valid)
                { Console.WriteLine("FAIL: lap filtering"); fails++; }
            }

            // 10) fuel: 2.5 L per lap, 100 s laps, timed race with 1500 s total, leader 30% of a lap ahead at 98 s laps
            {
                var fuelCfg = new Config();
                var fc = new FuelCalc(fuelCfg);
                var fctx = SessionContext.Parse("WeekendInfo:\n TrackName: fueltest" + DateTime.Now.Ticks + "\n TrackLength: 4.0 km\n EventType: Race\nSessionInfo:\n Sessions:\n - SessionNum: 0\n   SessionType: Race\nDriverInfo:\n DriverCarIdx: 0\n DriverCarFuelMaxLtr: 100\n Drivers:\n - CarIdx: 0\n   CarPath: fuelcar\n", 0);
                var cond = new Conditions { TrackTempC = 25, AirTempC = 20 };
                double tElapsed = 0;
                for (int lap = 0; lap < 6; lap++)
                    for (int k = 0; k < 100; k++)
                    {
                        double pct = k / 100.0;
                        tElapsed = (lap + pct) * 100;
                        var f = new Frame { Connected = true, OnTrack = true, Pct = pct, FuelLevel = 60 - 2.5 * (lap + pct), LapCompleted = lap,
                            SessionTimeRemain = 1500 - tElapsed, SessionLapsRemain = 32767, PlayerCarIdx = 0 };
                        f.CarPct = new float[64]; f.CarLastLap = new float[64]; f.CarBestLap = new float[64]; f.CarPos = new int[64]; f.CarLap = new int[64];
                        f.CarPct[0] = (float)pct; f.CarLastLap[0] = lap > 0 ? 100 : 0; f.CarPos[0] = 2;
                        f.CarPct[1] = (float)((pct + 0.3) % 1.0); f.CarLastLap[1] = 98; f.CarPos[1] = 1;
                        fc.Process(f, fctx, cond);
                    }
                var st = fc.State;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Fuel: {0:0.00} L/lap from {1} laps, laps to go {2:0.0}, need {3:0.0} L, have {4:0.0} L, add {5:0.0} L, extra lap possible {6}",
                    st.PerLapNow, st.Samples, st.LapsToGo, st.FuelNeeded, st.FuelNow, st.ToAdd, st.ExtraLapPossible));
                // by hand: leader takes the flag at ~952 s, you cross at 1001 s, so 10.0 laps to go; 10 x 2.5 + 0.5 lap margin = 26.25 L
                if (Math.Abs(st.PerLapNow - 2.5) > 0.05 || Math.Abs(st.LapsToGo - 10.0) > 0.1 || Math.Abs(st.FuelNeeded - 26.25) > 0.2 || st.ToAdd > 0)
                { Console.WriteLine("FAIL: fuel calculator"); fails++; }
                try { Directory.Delete(Path.Combine(Controller.DataRoot, "history", "fuelcar"), true); } catch { }
            }

            // 7) audio module builds its tones and attaches without playing anything (beeps/voice off by default)
            try
            {
                var au = new AudioCoach(new Config());
                int cues = 0, spoken = 0;
                var c2 = new Coach(root);
                c2.BrakeCue += s => cues++; c2.SpokenFeedback += s => spoken++;
                au.Attach(c2);
                var src2 = new ReplaySource(refLap, 2, 0);
                c2.SessionChanged += ctx => c2.SetReference(cons, members);
                while (!src2.Finished) { var f = src2.Next(); if (f != null) c2.Process(f); }
                au.Dispose();
                Console.WriteLine("Audio: " + cues + " brake cues, " + spoken + " spoken feedback events over 2 laps");
                if (cues < 10 || spoken < 2) { Console.WriteLine("FAIL: audio cue events"); fails++; }
            }
            catch (Exception ex) { Console.WriteLine("FAIL: audio " + ex.Message); fails++; }

            // 13) Le Mans Ultimate and Assetto Corsa adapters on synthetic shared-memory buffers
            try { fails += SimSelfTest.Run(root); }
            catch (Exception ex) { Console.WriteLine("FAIL: sim adapters " + ex); fails++; }

            // 14) voice engines: classic and modern voices are listed, the modern one synthesises (nothing is played)
            try { fails += Voices.SelfTest(); }
            catch (Exception ex) { Console.WriteLine("FAIL: voices " + ex); fails++; }

            // 15) steering analysis: more lock, sawing, countersteer and late unwind are found and explained
            try { fails += SteeringSelfTest.Run(root); }
            catch (Exception ex) { Console.WriteLine("FAIL: steering " + ex); fails++; }

            // 16) LMU's own .duckdb telemetry recordings: laps read back and lined up with world coordinates
            try { fails += LmuDuckDbSelfTest.Run(Path.Combine(root, "duckdb")); }
            catch (Exception ex) { Console.WriteLine("FAIL: LMU duckdb " + ex); fails++; }

            // 17) pit limiter around pit exit, corner verdicts incl. the straight, sector timing
            try { fails += FixesSelfTest.Run(Path.Combine(root, "fixes")); }
            catch (Exception ex) { Console.WriteLine("FAIL: fixes " + ex); fails++; }

            try { Directory.Delete(root, true); } catch { }
            Console.WriteLine(fails == 0 ? "SELFTEST PASSED" : ("SELFTEST FAILED (" + fails + ")"));
            return fails;
        }

        /// A plausible group member: brake points within ±5 m of the base lap, ±1% corner speed.
        static LapTrace Member(LapTrace b, System.Collections.Generic.List<Corner> corners, int i)
        {
            int N = LapTrace.N;
            var o = new LapTrace { LengthM = b.LengthM, Source = "garage61", Id = "m" + i, Label = "Driver " + i };
            Array.Copy(b.V, o.V, N + 1); Array.Copy(b.Brake, o.Brake, N + 1); Array.Copy(b.Thr, o.Thr, N + 1);
            Array.Copy(b.Steer, o.Steer, N + 1); Array.Copy(b.Gear, o.Gear, N + 1);
            foreach (var c in corners)
            {
                double shiftM = ((i * 37 + c.Number * 11) % 11) - 5;
                double vs = 1 + (((i * 13 + c.Number * 7) % 5) - 2) * 0.005;
                int s = (int)(c.StartPct * N), e = (int)(c.EndPct * N), a = (int)(c.ApexPct * N);
                int sh = (int)Math.Round(shiftM / o.MetersPerBin);
                for (int k = s; k <= e; k++)
                {
                    int src = Math.Max(0, Math.Min(N, k - sh));
                    o.Brake[k] = b.Brake[src];
                    if (k < a) o.Thr[k] = b.Thr[src];
                    double w = Math.Exp(-Math.Pow((k - a) * o.MetersPerBin / 60.0, 2));
                    o.V[k] = b.V[k] * (1 + (vs - 1) * w);
                }
            }
            o.IntegrateTime();
            return o;
        }

        public static int TestG61(string[] args)
        {
            AttachConsole(-1);
            var cfg = Config.Load();
            string token = Environment.GetEnvironmentVariable("GHOSTCOACH_TOKEN");
            if (string.IsNullOrEmpty(token)) token = cfg.Token;
            if (string.IsNullOrEmpty(token)) { Console.WriteLine("No token: set it in the app first."); return 2; }
            int carId = int.Parse(Arg(args, "--car") ?? "173"), trackId = int.Parse(Arg(args, "--track") ?? "341");
            try
            {
                var g = new Garage61Client(token);
                Console.WriteLine("Me: " + g.Me().Result);
                string cache = Path.Combine(Controller.DataRoot, "cache");
                int car = g.MapId("cars", carId, cache).Result, track = g.MapId("tracks", trackId, cache).Result;
                Console.WriteLine("G61 car " + car + ", track " + track);
                var now = new Conditions { TrackTempC = 30, AirTempC = 20, UsagePct = 30 };
                var laps = Garage61Client.Rank(g.FindLaps(car, track, now, false, false).Result, now, 1.0);
                Console.WriteLine(laps.Count + " laps");
                foreach (var l in laps.Take(10))
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:0.00} {1} {2} {3}", l.Score, GhostInstaller.FormatLapTime(l.LapTime), l.Driver, l.Why));
                if (laps.Count > 0)
                {
                    string info;
                    var csv = g.DownloadCsv(laps[0].Id).Result;
                    Console.WriteLine("CSV header: " + csv.Split('\n')[0]);
                    LapTrace.FromCsv(csv, 0, out info);
                    Console.WriteLine("Parsed: " + info);
                }
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("Error: " + (ex.InnerException ?? ex).Message); return 1; }
        }

        /// Renders the overlay offscreen to PNGs at a few points of a simulated lap (no window shown).
        public static int RenderPng(string[] args)
        {
            AttachConsole(-1);
            string outDir = args.Length > 1 ? args[1] : ".";
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachRender_" + DateTime.Now.Ticks);
            var baseLap = ReplaySource.SyntheticReference();
            var cs0 = CornerAnalyzer.Detect(baseLap);
            var members = Enumerable.Range(0, 5).Select(i => Member(baseLap, cs0, i)).ToList();
            var refLap = LapTrace.Consensus(members);
            refLap.Label = "group of 5 (01.09.9–01.10.3)"; refLap.Source = "group"; refLap.Id = "g";
            var src = new ReplaySource(refLap, 6, 0);
            var coach = new Coach(root);
            coach.SessionChanged += ctx => coach.SetReference(refLap, members);
            var cfg = new Config();
            var view = new OverlayView(coach, cfg);
            int laps = 0, shot = 0;
            coach.LapCompleted += r => laps++;
            var targets = new[] { 0.045, 0.0645, 0.115, 0.27 };   // approaching T1, at T1 brake point, after T1, T3 entry
            while (!src.Finished && shot < targets.Length)
            {
                var f = src.Next();
                if (f == null) continue;
                coach.Process(f);
                if (laps >= 4 && f.Pct >= targets[shot] && f.Pct < targets[shot] + 0.01)
                {
                    view = new OverlayView(coach, cfg);
                    view.Editing = shot == 3;   // last snapshot shows edit mode
                    view.Measure(new System.Windows.Size(2000, 2000));
                    var sz = view.DesiredSize;
                    view.Arrange(new System.Windows.Rect(0, 0, sz.Width, sz.Height));
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(sz.Width), (int)Math.Ceiling(sz.Height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(view);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    string p = Path.Combine(outDir, "overlay_" + shot + ".png");
                    using (var fs = File.Create(p)) enc.Save(fs);
                    Console.WriteLine("wrote " + p);
                    shot++;
                }
            }
            try { Directory.Delete(root, true); } catch { }
            return 0;
        }

        /// Loads a folder of real CSVs as a group, the way the app does for a session (--group-check dir --yaml session.yaml).
        public static int GroupCheck(string[] args)
        {
            AttachConsole(-1);
            string dir = args[1];
            var ctl = new Controller(new Config(), new ReplaySource(ReplaySource.SyntheticReference(), 1, 0));
            ctl.OnLog += s => Console.WriteLine(s);
            string yaml = Arg(args, "--yaml");
            if (yaml != null) ctl.Coach.Ctx = SessionContext.Parse(File.ReadAllText(yaml), 0);
            ctl.LoadReferenceFiles(Directory.GetFiles(dir, "*.csv"), false);
            var r = ctl.Coach.Ref;
            if (r == null) return 1;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Consensus: {0:0.000}s over {1:0} m", r.LapTime, r.LengthM));
            foreach (var c in ctl.Coach.Corners)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-22} {1,-5} brake {2,5:0}–{3,-5:0} m  apex {9:0} m ({10:0.000})  entry {4,4:0} → min {5,4:0} km/h (window {6:+0;-0}..{7:+0;-0})  gear {8}",
                    c.Label, c.Braked ? "brake" : "lift", c.BrakeAbsLo, c.BrakeAbsHi, c.EntrySpeed * 3.6, c.MinSpeed * 3.6, c.MinSpdLo, c.MinSpdHi, c.ApexGear,
                    c.ApexPct * r.LengthM, c.ApexPct));
            return 0;
        }

        /// Reads live iRacing for a few seconds without any UI and prints what the coach sees.
        public static int LiveCheck(string[] args)
        {
            AttachConsole(-1);
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachLive_" + DateTime.Now.Ticks);
            var src = new LiveSource();
            var coach = new Coach(root);
            coach.Log = s => Console.WriteLine("[log] " + s);
            Frame last = null;
            var until = DateTime.Now.AddSeconds(3);
            int frames = 0;
            while (DateTime.Now < until)
            {
                var f = src.Next();
                if (f == null) continue;
                coach.Process(f); last = f; frames++;
            }
            Console.WriteLine("frames: " + frames);
            if (last != null)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "connected={0} onTrack={1} pct={2:0.000} speed={3:0.0} | live conditions: {4} | test drive: {5}",
                    last.Connected, last.OnTrack, last.Pct, last.Speed * 3.6, last.Cond, coach.Ctx != null && coach.Ctx.IsTestDrive));
            Console.WriteLine("overlay status: " + coach.Snapshot().Status);
            src.Dispose();
            try { Directory.Delete(root, true); } catch { }
            return 0;
        }

        static void Png(System.Windows.FrameworkElement v, string path, double w, double h)
        {
            v.Measure(w > 0 ? new System.Windows.Size(w, h) : new System.Windows.Size(2000, 2000));
            var sz = w > 0 && v is PatternsView ? new System.Windows.Size(w, h) : v.DesiredSize;
            v.Arrange(new System.Windows.Rect(0, 0, sz.Width, sz.Height));
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(sz.Width), (int)Math.Ceiling(sz.Height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(v);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) enc.Save(fs);
            Console.WriteLine("wrote " + path);
        }

        /// Renders both overlays and the patterns window using real reference CSVs (--render-real <csvDir> <outDir>).
        public static int RenderReal(string[] args)
        {
            AttachConsole(-1);
            string dir = args[1], outDir = args[2];
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachRenderReal_" + DateTime.Now.Ticks);
            var files = Directory.GetFiles(dir, "*.csv");
            string info;
            var members = files.Select(f => LapTrace.FromCsv(File.ReadAllText(f), 0, out info)).ToList();
            var cons = LapTrace.Consensus(members);
            var cfg = new Config { ShowPseudoDriver = true };
            var ctl = new Controller(cfg, null, root);
            var coach = ctl.Coach;
            coach.SessionChanged += ctx => ctl.LoadReferenceFiles(files, false);
            var src = new ReplaySource(cons, 7, 0) { TrackName = "silverstone 2019 gp" };
            int laps = 0;
            coach.LapCompleted += r => laps++;
            var shots = new[] { 0.118, 0.1318, 0.150, 0.2 };   // T2: countdown, brake now, throttle, after (verdict)
            int shot = 0;
            while (!src.Finished)
            {
                var f = src.Next();
                if (f == null) continue;
                coach.Process(f);
                if (laps >= 5 && shot < shots.Length && f.Pct >= shots[shot] && f.Pct < shots[shot] + 0.004)
                {
                    Png(new CoachOverlayView(coach, cfg), Path.Combine(outDir, "coach_" + shot + ".png"), 0, 0);
                    if (shot == 0) Png(new OverlayView(coach, cfg), Path.Combine(outDir, "telemetry.png"), 0, 0);
                    shot++;
                }
            }
            Png(new PatternsView(ctl), Path.Combine(outDir, "patterns.png"), 1180, 760);

            // telemetry overlay with no reference at all (e.g. first laps in AC): your own traces must still show
            {
                var ctl0 = new Controller(new Config { ReadOnly = true }, null, root + "_noref");
                var src0 = new ReplaySource(cons, 1, 0) { TrackName = "noref test", Sim = Sims.Ac };
                int frames = 0;
                while (!src0.Finished && frames < 1500)      // about 25 s of driving
                {
                    var f0 = src0.Next();
                    if (f0 == null) continue;
                    ctl0.Coach.Process(f0);
                    frames++;
                }
                Console.WriteLine("no-ref overlay: ref=" + (ctl0.Coach.Ref != null) + ", track length " + ctl0.Coach.Snapshot().TrackLengthM.ToString("0") + ", history " + ctl0.Coach.Snapshot().HistPct.Length + ", ctx " + (ctl0.Coach.Ctx != null) + ", status " + ctl0.Coach.Snapshot().Status);
                Png(new OverlayView(ctl0.Coach, new Config()), Path.Combine(outDir, "telemetry_noref.png"), 0, 0);
            }

            // zoomed map with your real iRacing laps (from .ibt files) vs the fast drivers, at Becketts, with a section selected
            var realCtx = new SessionContext { CarPath = "ferrari296gt3", TrackDir = "silverstone 2019 gp" };
            var own = new System.Collections.Generic.List<LapTrace>();
            foreach (var f in IbtReader.FilesFor(realCtx, 4)) own.AddRange(IbtReader.ReadLaps(f, cons.LengthM));
            Console.WriteLine("ibt laps: " + own.Count);
            var c8 = coach.Corners.FirstOrDefault(k => k.CustomName == "Becketts") ?? coach.Corners[coach.Corners.Count / 2];
            var pv = new PatternsView(ctl);
            pv.TestSetup(own, 9, c8.Number, c8.StartPct * cons.LengthM - 50, c8.ZoneEndPct * cons.LengthM);
            Png(pv, Path.Combine(outDir, "patterns_zoom.png"), 1180, 760);
            // zoomed on the corner with the biggest loss, no section: brake markers, arrow and the early/late label
            var c3 = coach.Corners.FirstOrDefault(k => k.CustomName == "The Loop") ?? coach.Corners[0];
            var pv2 = new PatternsView(ctl);
            pv2.TestSetup(own, 9, c3.Number, double.NaN, double.NaN);
            Png(pv2, Path.Combine(outDir, "patterns_brake.png"), 1180, 760);
            try { Directory.Delete(root, true); } catch { }
            return 0;
        }

        /// Renders every page of the main window off-screen (--render-ui <csvDir> <outDir>).
        public static int RenderUi(string[] args)
        {
            AttachConsole(-1);
            string dir = args[1], outDir = args[2];
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachUi_" + DateTime.Now.Ticks);
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            Theme.Apply(app);
            var cfg = new Config { ReadOnly = true, ShowOverlay = false, ShowCoachOverlay = false, ShowFuelOverlay = false };
            var files = Directory.GetFiles(dir, "*.csv");
            string info;
            var members = files.Select(f => LapTrace.FromCsv(File.ReadAllText(f), 0, out info)).ToList();
            var cons = members.Count > 0 ? LapTrace.Consensus(members) : ReplaySource.SyntheticReference();
            var ctl = new Controller(cfg, null, root);
            if (files.Length > 0) ctl.Coach.SessionChanged += ctx => ctl.LoadReferenceFiles(files, false);
            var src = new ReplaySource(cons, 4, 0) { TrackName = "silverstone 2019 gp", Sim = Arg(args, "--sim") };
            while (!src.Finished) { var f = src.Next(); if (f != null) ctl.Coach.Process(f); }

            var w = new MainWindow(ctl) { Left = -5000, Top = 0, ShowInTaskbar = false, Width = 1320, Height = 900 };
            w.Show();
            var tabs = (System.Windows.Controls.TabControl)w.Content;
            // picked by name: the sidebar order can change (the game's own tab sits at the top)
            string[] names = { "coach", "reference", "setup", "laps", "fuel", "reminders", "sessions" };
            for (int i = 0; i < names.Length; i++)
            {
                var tab = w.TabNamed(char.ToUpper(names[i][0]) + names[i].Substring(1));
                if (tab == null) { Console.WriteLine("no " + names[i] + " tab"); continue; }
                w.Height = i == 0 ? 2600 : 900;      // the Coach page is long: capture all of it (patterns report at the bottom)
                tabs.SelectedItem = tab;
                w.UpdateLayout();
                w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var el = (System.Windows.FrameworkElement)w.Content;
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(el);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                string p = Path.Combine(outDir, "ui_" + names[i] + ".png");
                using (var fs = File.Create(p)) enc.Save(fs);
                Console.WriteLine("wrote " + p);
            }
            // --game lmu|ac|acevo|ams2|iracing: also the game's own page (its tools and settings); --data dir: with that data folder
            if (Arg(args, "--data") != null) Controller.TestDataRoot = Arg(args, "--data");
            string game = Arg(args, "--game");
            if (game != null)
            {
                cfg.LayoutSim = game;
                w.Close();
                w = new MainWindow(ctl) { Left = -5000, Top = 0, ShowInTaskbar = false, Width = 1320, Height = 2400 };
                w.Show();
                var gt = w.TabNamed(Sims.Page(game));
                if (gt == null) Console.WriteLine("no " + game + " tab");
                else
                {
                    ((System.Windows.Controls.TabControl)w.Content).SelectedItem = gt;
                    w.UpdateLayout();
                    w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var el = (System.Windows.FrameworkElement)w.Content;
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(el);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    string p = Path.Combine(outDir, "ui_game_" + game + ".png");
                    using (var fs = File.Create(p)) enc.Save(fs);
                    Console.WriteLine("wrote " + p);
                }
            }
            w.Close();
            Png(new OverlayView(ctl.Coach, cfg), Path.Combine(outDir, "ui_overlay.png"), 0, 0);   // telemetry overlay (gear block in the inputs box)

            // Telemetry page with the mouse over the telemetry: dots on the map for your laps and the fast drivers
            {
                int N = LapTrace.N;
                double Rr = cons.LengthM / (2 * Math.PI);
                Func<LapTrace, double, LapTrace> withLine = (src0, offM) =>
                {
                    var o = new LapTrace { LengthM = src0.LengthM, Label = src0.Label, Source = src0.Source, Id = src0.Id, Lat = new double[N + 1], Lon = new double[N + 1] };
                    Array.Copy(src0.V, o.V, N + 1); Array.Copy(src0.Brake, o.Brake, N + 1); Array.Copy(src0.Thr, o.Thr, N + 1);
                    Array.Copy(src0.Steer, o.Steer, N + 1); Array.Copy(src0.Gear, o.Gear, N + 1);
                    for (int b = 0; b <= N; b++)
                    {
                        double a = 2 * Math.PI * b / N, rr = Rr + offM * Math.Sin(3 * a), la, lo;
                        WorldPos.ToLatLon(rr * Math.Cos(a) * 1.4, rr * Math.Sin(a) * 0.8, out la, out lo);
                        o.Lat[b] = la; o.Lon[b] = lo;
                    }
                    o.IntegrateTime();
                    return o;
                };
                var refPos = withLine(cons, 0);
                ctl.Coach.SetReference(refPos);
                var own1 = withLine(cons, 4); for (int b = 0; b <= N; b++) own1.V[b] *= 0.985; own1.IntegrateTime(); own1.Label = "own 1";
                var own2 = withLine(cons, -3); for (int b = 0; b <= N; b++) own2.V[b] *= 0.99; own2.IntegrateTime(); own2.Label = "own 2";
                var c3 = ctl.Coach.Corners.Count > 2 ? ctl.Coach.Corners[2] : ctl.Coach.Corners.FirstOrDefault();
                var pv = new PatternsView(ctl);
                pv.TestSetup(new System.Collections.Generic.List<LapTrace> { own1, own2 }, 1.0, c3 != null ? c3.Number : -1, double.NaN, double.NaN);
                pv.TestHoverM = c3 != null ? c3.ApexPct * cons.LengthM - 20 : cons.LengthM / 3;
                Png(pv, Path.Combine(outDir, "ui_hover_map.png"), 1180, 760);
            }

            // the sim tabs on the Telemetry page, from a fake history with iRacing, LMU and AC EVO sessions
            if (args.Contains("--tabs"))
            {
                string hroot = Path.Combine(root, "tabs");
                Action<string, string, string, string, string, int> add = (sim, car, track, carName, trackName, laps) =>
                {
                    string d = sim == null ? Path.Combine(hroot, "history", car, track) : Path.Combine(hroot, "history", "sim-" + sim, car, track);
                    Directory.CreateDirectory(d);
                    File.WriteAllLines(Path.Combine(d, "laps.jsonl"), Enumerable.Range(0, laps).Select(k => "{}"));
                    var sd = new System.Collections.Generic.Dictionary<string, object> { { "CarPath", car }, { "CarName", carName }, { "TrackDir", track }, { "TrackDisplay", trackName } };
                    if (sim != null) sd["Sim"] = sim;
                    File.WriteAllText(Path.Combine(d, "session.json"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(sd));
                };
                add(null, "ferrari296gt3", "spa 2024 up", "Ferrari 296 GT3", "Spa-Francorchamps", 12);
                add(null, "mx5 mx52016", "lagunaseca", "Mazda MX-5 Cup", "Laguna Seca", 30);
                add(Sims.Lmu, "ferrari 499p", "circuit de la sarthe", "Ferrari 499P", "Circuit de la Sarthe", 8);
                add(Sims.AcEvo, "ks_porsche_911_gt3_r", "monza gp", "Porsche 911 GT3 R", "Monza", 5);
                Controller.TestDataRoot = hroot;
                var panel = new PatternsPanel(new Controller(cfg, null, Path.Combine(root, "tabsctl")));
                foreach (var pick in new[] { Sims.IRacing, Sims.AcEvo })
                {
                    var host = new System.Windows.Window { Left = -5000, Top = 0, ShowInTaskbar = false, Width = 1100, Height = 160, Content = panel, Background = System.Windows.Media.Brushes.Black };
                    host.Show();
                    panel.SelectTab(pick);
                    host.UpdateLayout();
                    host.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(panel);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    string p = Path.Combine(outDir, "ui_tabs_" + pick + ".png");
                    using (var fs = File.Create(p)) enc.Save(fs);
                    Console.WriteLine("wrote " + p + " (tab " + panel.TabSim + ")");
                    host.Content = null; host.Close();
                }
                Controller.TestDataRoot = null;
            }
            try { Directory.Delete(root, true); } catch { }
            return 0;
        }

        /// Reads one of LMU's telemetry recordings and prints its laps (--lmu-duckdb <file.duckdb>). Nothing is saved.
        public static int LmuDuckDbCheck(string[] args)
        {
            AttachConsole(-1);
            var ic = CultureInfo.InvariantCulture;
            if (!DuckDb.Available()) { Console.WriteLine("duckdb.dll is missing next to the exe"); return 2; }
            var rec = LmuDuckDb.Read(args[1]);
            Console.WriteLine(string.Format(ic, "{0} | {1} | {2} {3} | {4} | lap {5:0} m | wheel range {6:0} deg | {7} laps, {8} skipped",
                rec.Track, rec.Layout, rec.CarClass, rec.Car, rec.SessionType, rec.LengthM, rec.SteerLockDeg, rec.Laps.Count, rec.Skipped));
            if (rec.SkipReasons.Count > 0) Console.WriteLine("  skipped: " + string.Join("; ", rec.SkipReasons));
            foreach (var l in rec.Laps)
            {
                double vmax = l.V.Max() * 3.6, smax = l.Steer.Select(Math.Abs).Max() * 180 / Math.PI;
                int brk = Enumerable.Range(0, LapTrace.N + 1).Count(b => l.Brake[b] > 0.1), ful = Enumerable.Range(0, LapTrace.N + 1).Count(b => l.Thr[b] > 0.95);
                double lineM = 0;
                for (int b = 1; b <= LapTrace.N; b++) { double x0, y0, x1, y1; l.PosXY(b - 1, out x0, out y0); l.PosXY(b, out x1, out y1); lineM += Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)); }
                Console.WriteLine(string.Format(ic, "  {0}  top {1:0} km/h, max wheel {2:0} deg, braking {3:0}% of lap, flat out {4:0}%, gears {5}-{6}, GPS line {7:0} m{8}",
                    GhostInstaller.FormatLapTime(l.LapTime), vmax, smax, 100.0 * brk / LapTrace.N, 100.0 * ful / LapTrace.N,
                    l.Gear.Where(g => g > 0).DefaultIfEmpty(0).Min(), l.Gear.Max(), lineM, l.PosIsGps ? " (GPS)" : ""));
            }
            if (rec.Laps.Count > 0)
            {
                var best = rec.Laps.OrderBy(l => l.LapTime).First();
                var cs = CornerAnalyzer.Detect(best);
                Console.WriteLine("  corners found on the best lap: " + cs.Count + ", steering compared: " + cs.Count(c => c.RefSteerPeak >= 0.1));
            }
            return 0;
        }

        /// Setup advisor on real data (--setup-check <csvDir> --yaml session.yaml).
        public static int SetupCheck(string[] args)
        {
            AttachConsole(-1);
            string yaml = File.ReadAllText(Arg(args, "--yaml"));
            var ctl = new Controller(new Config { ReadOnly = true }, null, Path.Combine(Path.GetTempPath(), "GhostCoachSetup_" + DateTime.Now.Ticks));
            ctl.Coach.Ctx = SessionContext.Parse(yaml, 0);
            ctl.LoadReferenceFiles(Directory.GetFiles(args[1], "*.csv"), false);
            var realLib = RefLibrary.Local(new SessionContext { CarPath = ctl.Coach.Ctx.CarPath, TrackDir = ctl.Coach.Ctx.TrackDir });
            foreach (var rc in realLib)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Ref lap: {0} {1} iR {2} track {3} air {4} sky {5} rubber {6}",
                    GhostInstaller.FormatLapTime(rc.LapTime), rc.Driver, rc.IRating, rc.TrackTemp, rc.AirTemp, RefCandidate.Sky(rc.Clouds), RefCandidate.Rubber(rc.Usage)));
            var setup = CarSetup.Parse(yaml);
            Console.WriteLine("Setup: " + setup.Name + " (" + setup.Values.Count + " values, modified " + setup.Modified + ")");
            var laps = new System.Collections.Generic.List<LapTrace>();
            foreach (var f in IbtReader.FilesFor(ctl.Coach.Ctx, 8)) laps.AddRange(IbtReader.ReadLaps(f, ctl.Coach.Ref.LengthM));
            var advice = RefAdvisor.Analyze(laps, realLib, ctl.Coach.Corners, ctl.Coach.Ref.LengthM);
            Console.WriteLine("REF SUGGESTION [" + advice.Mode + "]: " + advice.Title);
            Console.WriteLine("  " + advice.Reason);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "  your laps {0}, brake spread {1:0.0} m, line spread {2:0.00} m", advice.YourLaps, advice.BrakeSpread, advice.LineSpread));
            foreach (var kv in advice.Match) Console.WriteLine("  match " + kv.Key + ": " + kv.Value + "%");
            string summary;
            var sugs = SetupAdvisor.Analyze(laps, ctl.Coach.Ref, ctl.Coach.RefMembers, ctl.Coach.Corners, setup, out summary);
            Console.WriteLine(summary);
            foreach (var s in sugs)
            {
                Console.WriteLine("* " + s.Title + ": " + s.Why);
                foreach (var t in s.Try) Console.WriteLine("    - " + t);
            }
            foreach (var h in SetupAdvisor.History(ctl.Coach.Ctx, ctl.Coach.Ref.LengthM, 6))
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "History: {0:dd MMM HH:mm}  {1}  best {2}  diffs: {3}", h.When, h.SetupName,
                    double.IsNaN(h.BestLap) ? "-" : GhostInstaller.FormatLapTime(h.BestLap), string.Join("; ", h.Setup.DiffFrom(setup, 3))));
            return 0;
        }

        public static int IbtCheck(string[] args)
        {
            AttachConsole(-1);
            var ctx = SessionContext.Parse(File.ReadAllText(Arg(args, "--yaml")), 0);
            foreach (var f in IbtReader.FilesFor(ctx, 4))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var laps = IbtReader.ReadLaps(f, ctx.TrackLengthM);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1} clean laps in {2:0.0}s {3}", Path.GetFileName(f), laps.Count, sw.Elapsed.TotalSeconds,
                    string.Join(", ", laps.Select(l => GhostInstaller.FormatLapTime(l.LapTime) + (l.HasPos ? "" : " (no GPS)")))));
            }
            return 0;
        }

        static string Arg(string[] a, string name)
        {
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool AttachConsole(int pid);
        public static void Attach() { AttachConsole(-1); }
    }
}
