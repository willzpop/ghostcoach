// Setup builder, part 2: learning and the plan.
//  * Every setting is mapped to a "kind" (front anti-roll bar, rear wing, brake bias...) so what is learned on one
//    track carries over to the same car on another.
//  * Learning: whenever two stints at the same track differ in a few settings, the change in what the car did
//    (understeer, wheelspin, tyre temperatures, top speed, lap time) is credited to those settings. That is kept
//    per car as "one step of X changed Y by this much, seen N times".
//  * The plan: start from the setup you were fastest with here, find what the car is doing wrong, and pick the
//    changes that fix it. General race-car theory proposes the changes; what your own data showed decides which
//    ones are kept, pushed further or dropped. It is rebuilt every time a new stint is learned.
//  * A plan saved as plan-<track>.json (for example a first setup worked out by hand) is the starting point until
//    you have driven something different; its untested changes stay in the plan until your data says otherwise.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class SetupChange
    {
        public string Kind = "", Label = "", From = "", To = "", Why = "", Evidence = "";
        public int Confidence;            // 0 = theory, 1 = seen in your data, 2 = proven on your laps
        public double Score;
        public double Steps;              // signed, in the kind's own steps
    }

    public class SetupPlan
    {
        public string Sim = "", Car = "", CarName = "", Track = "", TrackName = "", BuiltBy = "GhostCoach", When = "", Base = "", Summary = "";
        public List<SetupChange> Changes = new List<SetupChange>();
        public List<string> Notes = new List<string>();
        public List<string> Lessons = new List<string>();
        public List<string> Sheet = new List<string>();      // the whole setup, one line per setting, changes marked
        public int RunsHere, RunsCar;
    }

    public class SetupEffect { public string Kind, Metric; public int N; public double Sum; public double Mean { get { return N > 0 ? Sum / N : 0; } } }

    public static class SetupBrain
    {
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        // ---------------- kinds ----------------
        public class KindInfo { public string Id, Label; public double Step; public bool Inverted; }

        static string End(string where)
        {
            string w = where.ToUpperInvariant();
            if (Regex.IsMatch(w, @"(_LR|_RR|_REAR)$") || w.Contains("REAR")) return "R";
            if (Regex.IsMatch(w, @"(_LF|_RF|_FRONT)$") || w.Contains("FRONT")) return "F";
            return "";
        }

        /// Which kind a setting is, or null when it isn't something to tune (fuel, tyre compound, dash page).
        public static KindInfo Classify(string sim, string key, string value)
        {
            double num = CarSetup.Num(value);
            if (double.IsNaN(num)) return null;
            string last = key.Substring(key.LastIndexOf('.') + 1), up = last.ToUpperInvariant().Replace("_", ""), end = End(key);
            string endName = end == "F" ? "Front " : end == "R" ? "Rear " : "";
            bool ac = sim == Sims.Ac;
            Func<string, string, double, KindInfo> K = (id, label, step) => new KindInfo { Id = id, Label = label, Step = step };
            if (up.Contains("COMPOUND") || (ac && up.StartsWith("WING"))) { if (up.Contains("COMPOUND")) return null; }
            else if (up.Contains("WING")) return K(end == "F" ? "wingF" : "wing", end == "F" ? "Front wing" : "Rear wing", 1);
            if (up.Contains("FUEL") || up.Contains("CROSSWEIGHT") || up.Contains("NOSEWEIGHT") || up.Contains("UPDATECOUNT") || up.Contains("PERCHOFFSET") || up.Contains("ENGINELIMITER")) return null;
            if (up.Contains("PRESSURE") && !up.Contains("BRAKE")) return K("press" + end, endName + "tyre pressure", value.Contains("kPa") ? 3 : value.Contains("bar") ? 0.03 : ac ? 1 : 0.5);
            if (up.Contains("BRAKEPRESSUREBIAS") || up.Contains("BRAKEBIAS") || up == "FRONTBIAS") return K("bias", "Brake bias", ac ? 1 : 0.5);
            if (up.Contains("CAMBER")) return K("camber" + end, endName + "camber", ac ? 2 : 0.2);
            if (up.Contains("TOEOUT")) { var k = K("toe" + end, endName + "toe", 1); k.Inverted = true; return k; }
            if (up.Contains("TOE")) return K("toe" + end, endName + "toe-in", ac ? 1 : 0.4);
            if (up.Contains("ARB") || up.Contains("ANTIROLL")) return K("arb" + end, endName + "anti-roll bar", 1);
            if (up.Contains("SPRINGRATE") || up == "SPRING") return K("spring" + end, endName + "spring", ac ? 1 : Math.Max(1, Math.Round(Math.Abs(num) * 0.07)));
            if (up.Contains("RIDEHEIGHT") || up.Contains("RODLENGTH")) return K("rh" + end, endName + "ride height", ac ? 1 : 1.5);
            if (up.StartsWith("TC") || up.Contains("TRACTIONCONTROL")) return K("tc", "Traction control", 1);
            if (up.StartsWith("ABS")) return K("abs", "ABS", 1);
            if (up.Contains("PRELOAD")) return K("diffPre", "Diff preload", ac ? 1 : Math.Max(1, Math.Round(Math.Abs(num) * 0.1)));
            if (up.Contains("FASTBUMP") || up.Contains("HSCOMP")) return K("hsBump" + end, endName + "fast bump damping", ac ? 1 : 2);
            if (up.Contains("FASTREBOUND") || up.Contains("HSREB")) return K("hsReb" + end, endName + "fast rebound damping", ac ? 1 : 2);
            if (up.Contains("BUMP") || up.Contains("COMP")) return K("bump" + end, endName + "bump damping", ac ? 1 : 2);
            if (up.Contains("REBOUND") || up.Contains("REB")) return K("reb" + end, endName + "rebound damping", ac ? 1 : 2);
            // anything else with a number: still tracked and learned from, by its own name
            string nice = Regex.Replace(last.Replace("_", " "), "([a-z])([A-Z])", "$1 $2");
            return K("x:" + end + ":" + up, (endName + nice).Trim(), Math.Max(1e-6, Math.Abs(num) > 20 ? Math.Round(Math.Abs(num) * 0.05) : 1));
        }

        public class KindValue { public KindInfo Info; public double Value; public string Text = ""; public List<string> Keys = new List<string>(); }

        /// The setup as kinds: left and right values of the same setting are averaged.
        public static Dictionary<string, KindValue> Kinds(SetupRun run) { return Kinds(run.Sim, run.Setup); }
        public static Dictionary<string, KindValue> Kinds(string sim, Dictionary<string, string> setup)
        {
            var res = new Dictionary<string, KindValue>();
            if (setup == null) return res;
            foreach (var kv in setup)
            {
                var k = Classify(sim, kv.Key, kv.Value);
                if (k == null) continue;
                KindValue v;
                if (!res.TryGetValue(k.Id, out v)) res[k.Id] = v = new KindValue { Info = k, Text = kv.Value };
                v.Keys.Add(kv.Key);
                v.Value += CarSetup.Num(kv.Value) * (k.Inverted ? -1 : 1);
            }
            foreach (var v in res.Values) v.Value /= v.Keys.Count;
            return res;
        }

        public static string Signature(SetupRun run)
        {
            return string.Join("|", Kinds(run).OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value.Value.ToString("0.###", IC)));
        }

        static string Fmt(KindValue kv, double value)
        {
            if (kv.Info.Inverted) value = -value;
            var m = Regex.Match(kv.Text, @"[-+]?\d+(\.\d+)?");
            if (!m.Success) return value.ToString("0.##", IC);
            int dec = m.Groups[1].Success ? m.Groups[1].Value.Length - 1 : 0;
            string num = value.ToString(dec == 0 ? "0" : "0." + new string('0', dec), IC);
            if (m.Value.StartsWith("+") && value > 0) num = "+" + num;
            string unit = kv.Text.Substring(m.Index + m.Length);
            unit = Regex.Replace(unit, @"\s*\(.*\)\s*$", "");       // "4 (TC)" -> "4"
            return num + unit;
        }

        // ---------------- what the car is doing: metrics ----------------
        /// name, plain description, true when lower is better
        static readonly string[][] Metrics =
        {
            new[] { "steerRefSlow", "steering needed in slow corners compared with the fast drivers", "low" },
            new[] { "steerRefFast", "steering needed in fast corners compared with the fast drivers", "low" },
            new[] { "overExit", "counter-steer moments on the throttle per lap", "low" },
            new[] { "overEntry", "counter-steer moments on corner entry per lap", "low" },
            new[] { "exitSlip", "rear wheelspin out of slow corners", "low" },
            new[] { "absFrac", "share of braking spent in ABS", "low" },
            new[] { "vmax", "top speed", "high" },
            new[] { "io_F", "front tyres' inside-to-outside temperature difference", "" },
            new[] { "io_R", "rear tyres' inside-to-outside temperature difference", "" },
            new[] { "mid_F", "front tyres' middle-to-edges temperature difference", "" },
            new[] { "mid_R", "rear tyres' middle-to-edges temperature difference", "" },
            new[] { "hotP_F", "front hot pressure", "" },
            new[] { "hotP_R", "rear hot pressure", "" },
            new[] { "tFR", "front tyres running hotter than the rears", "" },
            new[] { "splitterP1", "lowest front splitter height", "high" },
            new[] { "rake_fast", "rake at top speed", "" },
        };
        static string MetricText(string m) { var r = Metrics.FirstOrDefault(x => x[0] == m); return r != null ? r[1] : m; }
        static string Unit(string m)
        {
            if (m == "vmax") return " km/h";
            if (m.StartsWith("io_") || m.StartsWith("mid_") || m == "tFR") return "°C";
            if (m.StartsWith("hotP")) return " kPa";
            if (m == "splitterP1" || m == "rake_fast") return " mm";
            if (m == "exitSlip") return "%";
            if (m.StartsWith("us")) return "° of wheel";
            return "";
        }

        // ---------------- learning ----------------
        static bool Usable(SetupRun r) { return r.Laps >= 1 && !r.Wet && r.Setup != null && r.Setup.Count > 0; }

        /// Effects of one step of each kind, from every pair of stints at the same track that differ in up to three kinds.
        public static List<SetupEffect> Learn(List<SetupRun> runs, List<string> lessons)
        {
            var eff = new Dictionary<string, SetupEffect>();
            var lessonMap = new Dictionary<string, string>();
            var ok = runs.Where(Usable).OrderBy(r => r.Time).ToList();
            var kinds = ok.ToDictionary(r => r, r => Kinds(r));
            for (int j = 0; j < ok.Count; j++)
                for (int i = 0; i < j; i++)
                {
                    SetupRun a = ok[i], b = ok[j];
                    if (a.Track != b.Track) continue;
                    if (a.TrackTemp > 0 && b.TrackTemp > 0 && Math.Abs(a.TrackTemp - b.TrackTemp) > 8) continue;
                    var ka = kinds[a]; var kb = kinds[b];
                    var diff = ka.Keys.Where(k => kb.ContainsKey(k) && Math.Abs(ka[k].Value - kb[k].Value) > 1e-6).ToList();
                    if (diff.Count == 0 || diff.Count > 3) continue;
                    foreach (var k in diff)
                    {
                        double steps = (kb[k].Value - ka[k].Value) / ka[k].Info.Step;
                        if (Math.Abs(steps) < 0.05) continue;
                        var seen = new List<string>();
                        foreach (var m in Metrics.Select(x => x[0]).Concat(new[] { "pace" }))
                        {
                            double va = m == "pace" ? (a.Laps >= 2 && b.Laps >= 2 ? a.Pace : double.NaN) : a.Get(m), vb = m == "pace" ? b.Pace : b.Get(m);
                            if (double.IsNaN(va) || double.IsNaN(vb)) continue;
                            double per = (vb - va) / steps / diff.Count;
                            string id = k + ">" + m;
                            SetupEffect e;
                            if (!eff.TryGetValue(id, out e)) eff[id] = e = new SetupEffect { Kind = k, Metric = m };
                            e.N++; e.Sum += per;
                        }
                        // a plain sentence about the most recent time this setting was changed on its own
                        if (lessons != null && diff.Count == 1)
                        {
                            var parts = new List<string>();
                            if (a.Laps >= 2 && b.Laps >= 2) parts.Add("lap pace " + Signed(b.Pace - a.Pace, "0.00") + " s");
                            foreach (var m in new[] { "steerRefSlow", "steerRefFast", "overExit", "overEntry", "exitSlip", "absFrac", "vmax" })
                            {
                                double va = a.Get(m), vb = b.Get(m);
                                if (double.IsNaN(va) || double.IsNaN(vb)) continue;
                                double rel = Math.Abs(vb - va) / Math.Max(0.5, Math.Abs(va));
                                if (rel > 0.12 || (m == "vmax" && Math.Abs(vb - va) > 1.5)) parts.Add(MetricText(m) + " " + Num(va, m) + " to " + Num(vb, m));
                            }
                            lessonMap[k + "|" + ka[k].Value.ToString(IC) + "|" + kb[k].Value.ToString(IC) + "|" + b.Track] = (ka[k].Info.Label + " " + Fmt(ka[k], ka[k].Value) + " to " + Fmt(kb[k], kb[k].Value) + " at " + b.TrackName + " (" + b.Time.ToString("d MMM", IC) + "): "
                                + (parts.Count == 0 ? "no clear difference in the car or the lap time." : string.Join("; ", parts.Take(4)) + ".")
                                + ((b.Time - a.Time).TotalHours > 6 ? " Different days, so some of that is you and the track." : ""));
                        }
                    }
                }
            if (lessons != null) lessons.AddRange(lessonMap.Values.Reverse().Take(12));
            return eff.Values.ToList();
        }

        static string Signed(double v, string f) { return (v >= 0 ? "+" : "−") + Math.Abs(v).ToString(f, IC); }
        static string Num(double v, string m)
        {
            if (m == "absFrac") return (v * 100).ToString("0", IC) + "%";
            if (m.StartsWith("steerRef")) return ((v - 1) * 100).ToString("+0;−0", IC) + "%";
            return v.ToString(Math.Abs(v) >= 100 ? "0" : "0.0", IC) + Unit(m);
        }

        // ---------------- the plan ----------------
        class Vote { public string Kind; public double Dir, Weight; public string Why, Metric; public bool WantLower; }

        public static string PlanFile(string sim, string car, string track) { return Path.Combine(SetupLab.CarDir(sim, car), "plan-" + Sims.SafeName(track) + ".json"); }

        public static SetupPlan LoadSeed(string sim, string car, string track)
        {
            try { string f = PlanFile(sim, car, track); if (File.Exists(f)) return new JavaScriptSerializer().Deserialize<SetupPlan>(File.ReadAllText(f)); } catch { }
            return null;
        }

        static DateTime SeedTime(SetupPlan p) { DateTime d; return DateTime.TryParse(p.When, IC, DateTimeStyles.None, out d) ? d : DateTime.MinValue; }

        public static SetupPlan Build(string sim, string car, string track)
        {
            var all = SetupLab.Runs(sim, car);
            var plan = new SetupPlan { Sim = sim ?? "", Car = car, Track = track, When = DateTime.Now.ToString("s", IC), RunsCar = all.Count(Usable) };
            var effects = Learn(all, plan.Lessons);
            var here = all.Where(r => r.Track == track && r.Laps >= 1 && !r.Wet).OrderBy(r => r.Time).ToList();
            plan.RunsHere = here.Count;
            var seed = LoadSeed(sim, car, track);
            if (seed != null && !here.Any(r => r.Time > SeedTime(seed)))
            {
                seed.Lessons = plan.Lessons; seed.RunsCar = plan.RunsCar; seed.RunsHere = here.Count;
                return seed;
            }
            if (here.Count == 0)
            {
                plan.Summary = "No clean dry laps here yet with this car. Drive a few laps" + (string.IsNullOrEmpty(sim) || sim == Sims.IRacing ? " with iRacing's telemetry logging on (Alt+L in the car)" : "") + " and the first setup is built from them.";
                return plan;
            }
            plan.CarName = here.Last().CarName; plan.TrackName = here.Last().TrackName;

            // base: the setup you were fastest with here (stints with the same values count together)
            var groups = here.GroupBy(Signature).Select(g => g.ToList()).ToList();
            var latest = groups.First(g => g.Contains(here.Last()));
            var fastest = groups.OrderBy(g => g.Min(r => r.Best)).First();
            var bas = fastest.Min(r => r.Best) < latest.Min(r => r.Best) - 0.15 ? fastest : latest;
            var baseRun = bas.OrderBy(r => r.Time).Last();
            var kinds = Kinds(baseRun);
            plan.Base = string.IsNullOrEmpty(baseRun.SetupName) ? "your last setup" : baseRun.SetupName;
            if (bas != latest)
                plan.Notes.Add("Your last stint (" + latest.Last().SetupName + ", best " + GhostInstaller.FormatLapTime(latest.Min(r => r.Best)) + ") was slower than " + plan.Base + " (" +
                    GhostInstaller.FormatLapTime(bas.Min(r => r.Best)) + "), so the plan starts from the faster one.");

            // what the car does with the base setup: the average of its last three stints
            var recent = bas.OrderByDescending(r => r.Time).Take(3).ToList();
            Func<string, double> M = m => { var v = recent.Where(r => r.Has(m)).Select(r => r.Get(m)).ToList(); return v.Count > 0 ? v.Average() : double.NaN; };
            var votes = new List<Vote>();
            bool noValues = kinds.Count == 0;
            Action<string, double, double, string, string, bool> vote = (kind, dir, w, why, metric, lower) =>
            {
                if (noValues && !kinds.ContainsKey(kind) && GenericLabel(kind) != null) kinds[kind] = new KindValue { Info = new KindInfo { Id = kind, Label = GenericLabel(kind), Step = 1 } };
                if (w > 0 && kinds.ContainsKey(kind)) votes.Add(new Vote { Kind = kind, Dir = dir, Weight = w, Why = why, Metric = metric, WantLower = lower });
            };
            Func<double, double> sev = x => Math.Max(0, Math.Min(1.5, x));

            double overExit = M("overExit"), overEntry = M("overEntry"), slip = M("exitSlip");
            bool looseExit = overExit >= 3 || slip > 12, looseEntry = overEntry >= 2;

            // understeer in slow corners: more steering than the fast drivers, at no more speed
            double srs = M("steerRefSlow");
            if (srs > 1.05)
            {
                double s = sev((srs - 1.0) / 0.12);
                string why = "In slow corners you need " + ((srs - 1) * 100).ToString("0", IC) + "% more steering than the fast drivers" + (M("vminRefSlow") < -1 ? " and are " + (-M("vminRefSlow")).ToString("0", IC) + " km/h slower at the apex" : "") + ": mid-corner understeer.";
                vote("arbF", -1, 1.0 * s, why, "steerRefSlow", true);
                if (!looseExit && !looseEntry) vote("arbR", +1, 0.6 * s, why, "steerRefSlow", true);
                vote("bias", -1, 0.35 * s, why, "steerRefSlow", true);
                if (!looseExit && !looseEntry) vote("diffPre", -1, 0.4 * s, why, "steerRefSlow", true);
                vote("springF", -1, 0.25 * s, why, "steerRefSlow", true);
            }
            // understeer in fast corners: aero balance
            double srf = M("steerRefFast");
            if (srf > 1.05)
            {
                double s = sev((srf - 1.0) / 0.12);
                string why = "In fast corners you need " + ((srf - 1) * 100).ToString("0", IC) + "% more steering than the fast drivers: the aero balance is too far back.";
                vote("wing", -1, 0.9 * s, why, "steerRefFast", true);
                vote("rhR", +1, 0.5 * s, why, "steerRefFast", true);
                if (!(M("splitterP1") < 4)) vote("rhF", -1, 0.4 * s, why, "steerRefFast", true);
            }
            // straight-line speed
            double dv = M("vmaxVsRef");
            if (dv < -2.5)
            {
                string why = "Your top speed is " + (-dv).ToString("0", IC) + " km/h below the fast drivers' (" + M("vmax").ToString("0", IC) + " km/h): too much drag for this track.";
                vote("wing", -1, sev(-dv / 4.0), why, "vmax", false);
            }
            else if (dv > 3 && (M("vminRefFast") < -3 || M("vminRefSlow") < -3))
                vote("wing", +1, sev(dv / 6.0), "You are " + dv.ToString("0", IC) + " km/h faster than the fast drivers on the straight but slower through the corners: trade some top speed for downforce.", "vmax", false);
            // rear stepping out on the throttle
            if (looseExit)
            {
                double s = sev(Math.Max(overExit / 5, (slip - 8) / 10));
                string why = (overExit >= 3 ? "You catch the rear on the throttle " + overExit.ToString("0.#", IC) + " times a lap" : "The rear wheels spin up to " + slip.ToString("0", IC) + "% faster than the fronts out of slow corners") + ": not enough rear traction.";
                vote("tc", +1, 0.7 * s, why, "exitSlip", true);
                vote("arbR", -1, 0.9 * s, why, "overExit", true);
                vote("springR", -1, 0.4 * s, why, "overExit", true);
                vote("camberR", +1, 0.35 * s, why, "exitSlip", true);
                vote("toeR", +1, 0.3 * s, why, "overExit", true);
            }
            // rear stepping out on the way in
            if (looseEntry)
            {
                double s = sev(overEntry / 4);
                string why = "You catch the rear on corner entry " + overEntry.ToString("0.#", IC) + " times a lap: the rear is unstable under braking and turn-in.";
                vote("bias", +1, 1.0 * s, why, "overEntry", true);
                vote("toeR", +1, 0.5 * s, why, "overEntry", true);
                vote("arbR", -1, 0.5 * s, why, "overEntry", true);
                vote("diffPre", +1, 0.4 * s, why, "overEntry", true);
            }
            // fronts doing too much of the braking
            double abs = M("absFrac");
            if (abs > 0.40 && !looseEntry)
                vote("bias", -1, 0.8 * sev((abs - 0.25) / 0.3), "ABS is working for " + (abs * 100).ToString("0", IC) + "% of your braking: the fronts give up first, which lengthens braking and pushes the nose wide on the way in.", "absFrac", true);
            // camber from the temperature spread across the tread (target: inside 4 to 10 °C hotter)
            foreach (var e in new[] { "F", "R" })
            {
                double io = M("io_" + e); string name = e == "F" ? "front" : "rear";
                if (io < 3) vote("camber" + e, -1, sev((4 - io) / 3), "The " + name + " tyres' inside edge is only " + io.ToString("0", IC) + "°C hotter than the outside: they can use more negative camber.", "io_" + e, false);
                else if (io > 12) vote("camber" + e, +1, sev((io - 10) / 4), "The " + name + " tyres' inside edge is " + io.ToString("0", IC) + "°C hotter than the outside: too much camber, the outside of the tread isn't working.", "io_" + e, true);
                double mid = M("mid_" + e);
                if (mid > 2.5) vote("press" + e, -1, sev(mid / 4), "The middle of the " + name + " tread runs " + mid.ToString("0.0", IC) + "°C hotter than the edges: pressure too high.", "mid_" + e, true);
                else if (mid < -3.5) vote("press" + e, +1, sev(-mid / 5), "The middle of the " + name + " tread runs " + (-mid).ToString("0.0", IC) + "°C cooler than the edges: pressure too low.", "mid_" + e, false);
            }
            // splitter touching down
            double sp = M("splitterP1");
            if (sp < 1.5) vote("rhF", +1, sev((3 - sp) / 2), "The front splitter is on the ground in the compressions (" + sp.ToString("0.0", IC) + " mm clear at worst).", "splitterP1", false);

            // changes from a saved first plan that you haven't tried yet stay on the list
            if (seed != null)
                foreach (var c in seed.Changes)
                {
                    KindValue kv;
                    if (!kinds.TryGetValue(c.Kind, out kv) || Math.Abs(c.Steps) < 0.01) continue;
                    double target = CarSetup.Num(c.To) * (kv.Info.Inverted ? -1 : 1);
                    if (double.IsNaN(target) || Math.Abs(target - kv.Value) < 1e-6) continue;          // already on the car
                    bool tried = here.Any(r => { KindValue o; return Kinds(r).TryGetValue(c.Kind, out o) && Math.Abs(o.Value - target) < 1e-6; });
                    if (!tried) votes.Add(new Vote { Kind = c.Kind, Dir = Math.Sign(target - kv.Value), Weight = 0.6 * Math.Abs((target - kv.Value) / kv.Info.Step), Why = c.Why, Metric = "", WantLower = true });
                }

            // what your own data says about each proposed change
            var byKind = new List<SetupChange>();
            foreach (var g in votes.GroupBy(v => v.Kind))
            {
                var kv = kinds[g.Key];
                double net = 0; int conf = 0; var evid = new List<string>(); var whys = new List<string>();
                foreach (var v in g)
                {
                    double w = v.Weight;
                    var e = effects.FirstOrDefault(x => x.Kind == v.Kind && x.Metric == v.Metric);
                    if (e != null && e.N > 0 && Math.Abs(e.Mean) > 1e-9)
                    {
                        bool helps = (e.Mean * v.Dir < 0) == v.WantLower;
                        if (helps) { w *= 1 + 0.5 * Math.Min(3, e.N) / 3; conf = Math.Max(conf, e.N >= 2 ? 2 : 1); evid.Add("Seen " + e.N + "× in your data: this moved " + MetricText(v.Metric) + " the right way."); }
                        else { w *= 0.25; evid.Add("Tried " + e.N + "× before and it moved " + MetricText(v.Metric) + " the wrong way, so it counts for less."); }
                    }
                    net += v.Dir * w;
                    if (v.Metric.Length > 0 && !whys.Contains(v.Why)) whys.Add(v.Why);
                }
                // the saved first plan's reason only when today's data has nothing to say about this setting
                if (whys.Count == 0) whys.AddRange(g.Select(v => v.Why).Distinct());
                var pace = effects.FirstOrDefault(x => x.Kind == g.Key && x.Metric == "pace");
                if (pace != null && pace.N > 0 && Math.Abs(pace.Mean) > 0.05)
                {
                    bool faster = pace.Mean * Math.Sign(net) < 0;
                    net *= faster ? 1.4 : 0.35;
                    evid.Add((faster ? "Going this way has been worth about " : "Going this way has cost about ") + Math.Abs(pace.Mean).ToString("0.00", IC) + " s a lap per step so far (" + pace.N + " comparison" + (pace.N > 1 ? "s" : "") + ").");
                    if (faster) conf = Math.Max(conf, pace.N >= 2 ? 2 : 1);
                }
                if (Math.Abs(net) < 0.5) continue;
                // one step at a time, unless the case is strong (or your own data already backs it)
                bool two = Math.Abs(net) >= 2.0 && (g.Key.StartsWith("wing") || g.Key.StartsWith("press") || g.Key == "bias") || (conf >= 1 && Math.Abs(net) >= 1.5);
                double steps = Math.Sign(net) * (two ? 2 : 1);
                double to = kv.Value + steps * kv.Info.Step;
                string label = kv.Info.Label;
                string dirWord = DirWord(g.Key, steps);
                bool blind = kv.Keys.Count == 0;
                byKind.Add(new SetupChange { Kind = g.Key, Label = label, From = blind ? "" : Fmt(kv, kv.Value), To = blind ? (Math.Abs(steps) > 1 ? "two steps " : "one step ") + dirWord : Fmt(kv, to) + (dirWord.Length > 0 ? "  (" + dirWord + ")" : ""), Why = string.Join(" ", whys),
                    Evidence = string.Join(" ", evid.Distinct()), Confidence = conf, Score = Math.Abs(net), Steps = steps });
            }
            // softer front bar and stiffer rear bar do the same job: keep the stronger case, test one thing at a time
            var barF = byKind.FirstOrDefault(c => c.Kind == "arbF"); var barR = byKind.FirstOrDefault(c => c.Kind == "arbR");
            if (barF != null && barR != null && Math.Sign(barF.Steps) != Math.Sign(barR.Steps)) byKind.Remove(barF.Score >= barR.Score ? barR : barF);
            plan.Changes = byKind.OrderByDescending(c => c.Score).Take(4).ToList();

            // the whole sheet
            var changed = plan.Changes.ToDictionary(c => c.Kind, c => c);
            foreach (var kv in kinds.Where(k => k.Value.Keys.Count > 0).OrderBy(k => SheetOrder(k.Key)))
            {
                SetupChange c;
                plan.Sheet.Add(kv.Value.Info.Label + ": " + (changed.TryGetValue(kv.Key, out c) ? c.From + "  →  " + c.To : Fmt(kv.Value, kv.Value.Value)));
            }

            double best = here.Min(r => r.Best);
            string refBit = !double.IsNaN(M("paceVsRef")) ? " The fast drivers GhostCoach compares you with are " + (M("paceVsRef") >= 0 ? M("paceVsRef").ToString("0.0", IC) + " s quicker" : (-M("paceVsRef")).ToString("0.0", IC) + " s slower") + "." : "";
            plan.Summary = plan.Changes.Count == 0
                ? "Nothing in your " + plan.RunsHere + " stint" + (plan.RunsHere == 1 ? "" : "s") + " here says the car needs changing: keep " + plan.Base + " and work on the driving tips." + refBit
                : "Built from " + plan.RunsHere + " stint" + (plan.RunsHere == 1 ? "" : "s") + " here (" + here.Sum(r => r.Laps) + " clean laps, best " + GhostInstaller.FormatLapTime(best) + ")." + refBit + " Start from " + plan.Base + " and make these changes.";
            if (noValues) plan.Notes.Add(Sims.Name(sim) + " doesn't share setup values, so the plan says which way to go rather than exact numbers.");
            plan.Notes.Add("Higher numbers are taken to mean stiffer bars and springs and more traction control. A few cars count the other way: check the garage tooltip.");
            plan.Notes.Add("If the garage won't go as far as a value here, use the nearest one it allows. The next stint tells GhostCoach what it did.");
            return plan;
        }

        static string GenericLabel(string kind)
        {
            switch (kind)
            {
                case "arbF": return "Front anti-roll bar"; case "arbR": return "Rear anti-roll bar"; case "springF": return "Front springs"; case "springR": return "Rear springs";
                case "camberF": return "Front camber"; case "camberR": return "Rear camber"; case "pressF": return "Front tyre pressure"; case "pressR": return "Rear tyre pressure";
                case "bias": return "Brake bias"; case "tc": return "Traction control"; case "wing": return "Rear wing"; case "toeR": return "Rear toe-in";
            }
            return null;
        }

        static string DirWord(string kind, double steps)
        {
            bool up = steps > 0;
            if (kind.StartsWith("arb") || kind.StartsWith("spring")) return up ? "stiffer" : "softer";
            if (kind.StartsWith("camber")) return up ? "less negative" : "more negative";
            if (kind.StartsWith("press")) return up ? "higher" : "lower";
            if (kind == "bias") return up ? "forward" : "rearward";
            if (kind == "tc") return up ? "more help" : "less help";
            if (kind.StartsWith("wing")) return up ? "more wing" : "less wing";
            if (kind.StartsWith("rh")) return up ? "higher" : "lower";
            if (kind.StartsWith("toe")) return up ? "more toe-in" : "less toe-in";
            return "";
        }

        static int SheetOrder(string kind)
        {
            string[] order = { "press", "camber", "toe", "arb", "spring", "rh", "bump", "reb", "hsBump", "hsReb", "wing", "bias", "tc", "abs", "diffPre" };
            for (int i = 0; i < order.Length; i++) if (kind.StartsWith(order[i])) return i * 2 + (kind.EndsWith("R") ? 1 : 0);
            return 100;
        }

        /// For Assetto Corsa: the plan written out as a setup file next to the one it started from.
        public static string WriteAcSetup(SetupPlan plan)
        {
            string ini = SetupLab.AcLastIni(plan.Car, 24 * 365);
            if (ini == null) throw new InvalidOperationException("No setup from Assetto Corsa found for this car yet. Drive it once first.");
            var setup = SetupLab.ReadAcIni(ini);
            var kinds = Kinds(Sims.Ac, setup);
            var changes = new Dictionary<string, string>();
            foreach (var c in plan.Changes)
            {
                KindValue kv;
                if (!kinds.TryGetValue(c.Kind, out kv)) continue;
                foreach (var key in kv.Keys)
                {
                    double old = CarSetup.Num(setup[key]);
                    double nv = old + c.Steps * kv.Info.Step * (kv.Info.Inverted ? -1 : 1);
                    changes[key] = Math.Round(nv).ToString("0", IC);
                }
            }
            if (changes.Count == 0) throw new InvalidOperationException("The plan has no changes to write.");
            return SetupLab.WriteAcIni(ini, changes, "GhostCoach " + DateTime.Now.ToString("yyyy-MM-dd HHmm", IC));
        }
    }
}

namespace GhostCoach
{
    /// GhostCoach.exe --setuplab [--root <folder>] <car> <track> : reads the telemetry files for that car and track, prints the stints and the plan.
    public static class SetupLabCli
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        public static int Run(string[] args)
        {
            AttachConsole(-1);
            var a = new System.Collections.Generic.List<string>(args); a.RemoveAt(0);
            int ri = a.IndexOf("--root");
            if (ri >= 0 && ri + 1 < a.Count) { SetupLab.RootOverride = a[ri + 1]; a.RemoveRange(ri, 2); }
            string png = null; int pi = a.IndexOf("--png");
            if (pi >= 0 && pi + 1 < a.Count) { png = a[pi + 1]; a.RemoveRange(pi, 2); }
            if (a.Count < 2) { System.Console.WriteLine("usage: --setuplab [--root <folder>] <car> <track>"); return 2; }
            string car = a[0], track = a[1];
            SetupLab.Log = s => System.Console.WriteLine("log: " + s);
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            int added = SetupLab.SyncIbt(car + "_" + track, 200);
            System.Console.WriteLine("new stints: " + added);
            foreach (var r in SetupLab.Runs(Sims.IRacing, car))
            {
                System.Console.WriteLine(r.When + "  " + r.Track + "  " + r.SetupName + "  laps " + r.Laps + "  best " + r.Best.ToString("0.000", ic) + "  pace " + r.Pace.ToString("0.000", ic) + "  track " + r.TrackTemp + "C");
                System.Console.WriteLine("    " + string.Join("  ", System.Linq.Enumerable.Select(System.Linq.Enumerable.OrderBy(r.M, x => x.Key), x => x.Key + "=" + x.Value.ToString("0.##", ic))));
                System.Console.WriteLine("    " + SetupBrain.Signature(r));
            }
            var p = SetupBrain.Build(Sims.IRacing, car, track);
            System.Console.WriteLine();
            System.Console.WriteLine("PLAN by " + p.BuiltBy + " for " + p.CarName + " at " + p.TrackName + "  (base " + p.Base + ")");
            System.Console.WriteLine(p.Summary);
            int n = 0;
            foreach (var c in p.Changes)
            {
                System.Console.WriteLine(++n + ". " + c.Label + ": " + c.From + " -> " + c.To + "   [score " + c.Score.ToString("0.00", ic) + ", confidence " + c.Confidence + "]");
                System.Console.WriteLine("     " + c.Why);
                if (!string.IsNullOrEmpty(c.Evidence)) System.Console.WriteLine("     " + c.Evidence);
            }
            foreach (var s in p.Sheet) System.Console.WriteLine("   | " + s);
            foreach (var s in p.Notes) System.Console.WriteLine("note: " + s);
            foreach (var s in p.Lessons) System.Console.WriteLine("lesson: " + s);
            if (png != null) { MainWindow.RenderSetupLab(p, png); System.Console.WriteLine("wrote " + png); }
            return 0;
        }
    }
}
