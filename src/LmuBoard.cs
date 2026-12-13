// LMU timing data for the relative, standings and weather overlays: one snapshot of every car, built from
// LMU_Data's scoring block each time LMU updates it (about 5 times a second) and published for the overlays.
// The entry-name parse, the brand table, the track-limits points and the wetness steps follow iR Dashies
// (MIT, Copyright (c) 2024 Tarik Alani, https://github.com/tariknz/irdashies; see THIRD_PARTY_NOTICES.md).
// Logos are read from the player's own LMU install (Bin\UI.zip), so none are shipped with GhostCoach.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GhostCoach
{
    public class LmuBoardCar
    {
        public int Id, Slot, Place, ClassPlace, Laps, LapsBehindLeader, LapsBehindNext;
        public string Driver = "", Team = "", Number = "", ClassLabel = "", Brand, Compound = "";
        public double Best, Last, LapDist, TimeBehindLeader, TimeBehindNext, EstLap;
        public bool IsPlayer, IsAi, InPits, InGarage;
    }

    public class LmuBoard
    {
        public DateTime Stamp;
        public string Session = "";         // Test / Practice / Qualify / Warmup / Race
        public bool IsRace, Timed;
        public double TimeLeft = double.NaN, TimeTotal = double.NaN, TrackLen;
        public int MaxLaps;
        public double TrackLimits = double.NaN, TrackLimitsMax = double.NaN, BrakeBiasFront = double.NaN;
        public double TimeOfDay = double.NaN;   // seconds after midnight
        public double AirC = double.NaN, TrackC = double.NaN, Wetness, Rain;
        public string PlayerCompound = "";
        public List<LmuBoardCar> Cars = new List<LmuBoardCar>();
        public LmuBoardCar Player;

        static LmuBoard _latest;
        /// The newest snapshot (null before LMU has been seen). Written by the telemetry thread, read by the overlays.
        public static LmuBoard Latest { get { return Volatile.Read(ref _latest); } }
        public static void Publish(LmuBoard b) { Volatile.Write(ref _latest, b); }
        /// Seen in the last few seconds (LMU still running and in a session).
        public bool Fresh { get { return (DateTime.UtcNow - Stamp).TotalSeconds < 3; } }

        // ---------------- building ----------------

        static readonly int oTelId = Sims.Off<LmuTelemetry>("mID"), oTelModel = Sims.Off<LmuTelemetry>("mVehicleModel"),
            oTelCompound = Sims.Off<LmuTelemetry>("mFrontTireCompoundName");

        /// Reads each car's model and tyre compound from the telemetry slots (only when Copy fetched every car's telemetry).
        public static void ReadCarInfo(byte[] buf, Dictionary<int, string[]> info)
        {
            int p = buf[LmuLayout.TelemOff + 1];
            int active = Math.Min(LmuLayout.MaxVehicles, Math.Max((int)buf[LmuLayout.TelemOff], p < LmuLayout.MaxVehicles ? p + 1 : 0));
            for (int i = 0; i < active; i++)
            {
                int o = LmuLayout.TelemInfoOff + i * LmuLayout.TelSize;
                if (o + LmuLayout.TelSize > buf.Length) break;
                int id = BitConverter.ToInt32(buf, o + oTelId);
                string model = Str(buf, o + oTelModel, 30), comp = Str(buf, o + oTelCompound, 18);
                if (model.Length == 0 && comp.Length == 0) continue;
                info[id] = new[] { model, comp };
            }
        }

        static string Str(byte[] b, int o, int len)
        {
            var x = new byte[len];
            Array.Copy(b, o, x, 0, len);
            return Sims.Str(x);
        }

        public static string SessionName(int s)
        {
            if (s <= 0) return "Test";
            if (s <= 4) return "Practice";
            if (s <= 8) return "Qualify";
            if (s == 9) return "Warmup";
            return "Race";
        }

        /// One snapshot. vs = the scoring entries, me = the player's entry (or -1), tel = the player's telemetry,
        /// len = lap length (m), info = model and compound per car id (from ReadCarInfo).
        public static LmuBoard Build(LmuScoringInfo si, LmuVehicleScoring[] vs, int me, LmuTelemetry tel, double len, Dictionary<int, string[]> info)
        {
            var b = new LmuBoard { Stamp = DateTime.UtcNow, TrackLen = len };
            b.Session = SessionName(si.mSession);
            b.IsRace = si.mSession >= 10;
            if (si.mEndET > 0 && si.mEndET < 1e6) { b.Timed = true; b.TimeTotal = si.mEndET; b.TimeLeft = Math.Max(0, si.mEndET - si.mCurrentET); }
            if (si.mMaxLaps > 0 && si.mMaxLaps < 10000) b.MaxLaps = si.mMaxLaps;
            b.AirC = si.mAmbientTemp; b.TrackC = si.mTrackTemp;
            b.Wetness = Clamp01(si.mAvgPathWetness); b.Rain = Clamp01(si.mRaining);
            b.TimeOfDay = ClockSeconds(si.mTimeOfDay);
            if (si.mTrackLimitsStepsPerPoint > 0)
            {
                b.TrackLimits = tel.mTrackLimitsSteps / (double)si.mTrackLimitsStepsPerPoint;
                if (si.mTrackLimitsStepsPerPenalty > 0) b.TrackLimitsMax = si.mTrackLimitsStepsPerPenalty / (double)si.mTrackLimitsStepsPerPoint;
            }
            if (tel.mRearBrakeBias > 0 && tel.mRearBrakeBias < 1) b.BrakeBiasFront = (1 - tel.mRearBrakeBias) * 100;
            b.PlayerCompound = Sims.Str(tel.mFrontTireCompoundName);

            for (int i = 0; i < vs.Length; i++)
            {
                var v = vs[i];
                var c = new LmuBoardCar
                {
                    Id = v.mID, Slot = i, Place = v.mPlace, Laps = v.mTotalLaps,
                    Driver = Sims.Str(v.mDriverName), ClassLabel = ClassLabel(Sims.Str(v.mVehicleClass)),
                    Best = v.mBestLapTime > 0 ? v.mBestLapTime : 0, Last = v.mLastLapTime > 0 ? v.mLastLapTime : 0,
                    LapDist = v.mLapDist, EstLap = v.mEstimatedLapTime > 0 ? v.mEstimatedLapTime : 0,
                    TimeBehindLeader = v.mTimeBehindLeader, LapsBehindLeader = v.mLapsBehindLeader,
                    TimeBehindNext = v.mTimeBehindNext, LapsBehindNext = v.mLapsBehindNext,
                    IsPlayer = i == me, InPits = v.mInPits != 0, InGarage = v.mInGarageStall != 0
                };
                c.IsAi = !c.IsPlayer && v.mControl == 1;
                string name = Sims.Str(v.mVehicleName);
                c.Number = CarNumber(name) ?? "";
                c.Team = TeamName(name) ?? "";
                string[] ci;
                string model = info != null && info.TryGetValue(v.mID, out ci) ? ci[0] : "";
                if (info != null && info.TryGetValue(v.mID, out ci)) c.Compound = ci[1];
                if (c.IsPlayer)
                {
                    string m = Sims.Str(tel.mVehicleModel);
                    if (m.Length > 0) model = m;
                    c.Compound = b.PlayerCompound;
                }
                c.Brand = Brand(model) ?? Brand(name + " " + Sims.Str(v.mVehFilename));
                b.Cars.Add(c);
                if (c.IsPlayer) b.Player = c;
            }

            // position in class: LMU's overall order within each class, unplaced cars last
            foreach (var g in b.Cars.GroupBy(c => c.ClassLabel))
            {
                int k = 1;
                foreach (var c in g.OrderBy(c => c.Place > 0 ? c.Place : int.MaxValue).ThenBy(c => c.Slot)) c.ClassPlace = k++;
            }
            return b;
        }

        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        /// LMU's header doesn't give mTimeOfDay's unit: hours (0-24), minutes (to 1440) or seconds are all accepted.
        static double ClockSeconds(float v)
        {
            if (float.IsNaN(v) || v < 0) return double.NaN;
            if (v <= 24) return v * 3600;
            if (v <= 1440) return v * 60;
            if (v <= 86400 * 2) return v % 86400;
            return double.NaN;
        }

        // ---------------- names (after iR Dashies' entryName.ts) ----------------

        static readonly Regex NumberRx = new Regex("#([^:]*)"), NumberHead = new Regex(@"^\d+[A-Za-z]?");

        /// LMU names an entry "<Team> #<Number>:<Series>". The number, or null when the name has none.
        public static string CarNumber(string vehicleName)
        {
            if (string.IsNullOrEmpty(vehicleName)) return null;
            var m = NumberRx.Match(vehicleName);
            if (!m.Success) return null;
            string raw = m.Groups[1].Value.Trim();
            if (raw.Length == 0 || !char.IsDigit(raw[0])) return null;
            var h = NumberHead.Match(raw);
            return h.Success ? h.Value : null;
        }

        /// Whatever comes before the number; null when there's no number (an AI entry may be named after its car).
        public static string TeamName(string vehicleName)
        {
            if (string.IsNullOrEmpty(vehicleName)) return null;
            int hash = vehicleName.IndexOf('#');
            if (hash <= 0) return null;
            string team = vehicleName.Substring(0, hash).Trim();
            return team.Length > 0 ? team : null;
        }

        /// LMU's class names, as its own screens show them.
        public static string ClassLabel(string raw)
        {
            string k = new string((raw ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (k.StartsWith("hyper")) return "HYPERCAR";
            if (k.StartsWith("lmp2")) return "LMP2";
            if (k.StartsWith("lmp3")) return "LMP3";
            if (k.StartsWith("lmgt3") || k.StartsWith("gt3")) return "LMGT3";
            if (k.StartsWith("lmgte") || k.StartsWith("gte")) return "LMGTE";
            return (raw ?? "").Trim().ToUpperInvariant();
        }

        /// Class colours (iR Dashies' LMU table); other classes get grey.
        public static Color ClassColor(string label)
        {
            switch (label)
            {
                case "HYPERCAR": return Color.FromRgb(0xFF, 0x00, 0x0A);
                case "LMP2": return Color.FromRgb(0x06, 0x90, 0xFF);
                case "LMP3": return Color.FromRgb(0x76, 0x39, 0x93);
                case "LMGT3": return Color.FromRgb(0x00, 0xFF, 0x6A);
                case "LMGTE": return Color.FromRgb(0xFF, 0xF6, 0x00);
                default: return Color.FromRgb(0x6C, 0x6C, 0x6C);
            }
        }

        /// Class order on the standings (fastest first).
        public static int ClassRank(string label)
        {
            int i = Array.IndexOf(new[] { "HYPERCAR", "LMP2", "LMP3", "LMGTE", "LMGT3" }, label);
            return i < 0 ? 99 : i;
        }

        // brand from the model name; chassis makers come before engine brands ("Oreca 07 Gibson" is an Oreca).
        // The value is the name of LMU's own logo file (start/images/manufacturer/.../Brand=<name>.webp).
        static readonly KeyValuePair<Regex, string>[] Brands =
        {
            B(@"\baston martin\b", "Aston Martin"), B(@"\bbmw\b", "BMW"), B(@"\bcadillac\b", "Cadillac"),
            B(@"\bcamaro\b", "Chevrolet"), B(@"\b(?:chevrolet|corvette)\b", "Corvette"), B(@"\bferrari\b", "Ferrari"),
            B(@"\bford\b", "Ford"), B(@"\blamborghini\b", "Lamborghini"), B(@"\bmclaren\b", "McLaren"),
            B(@"\bmercedes(?:-amg)?\b", "Mercedes-AMG"), B(@"\bporsche\b", "Porsche"), B(@"\btoyota\b", "Toyota"),
            B(@"\bligier\b", "Ligier"), B(@"\badess\b", "ADESS"), B(@"\balpine\b", "Alpine"), B(@"\bduqueine\b", "Duqueine"),
            B(@"\bgenesis\b", "Genesis"), B(@"\bginetta\b", "Ginetta"), B(@"\bglickenhaus\b", "Glickenhaus"),
            B(@"\bisotta(?:\s+fraschini)?\b", "Isotta Fraschini"), B(@"\blexus\b", "Lexus"), B(@"\boreca\b", "Oreca"),
            B(@"\bpeugeot\b", "Peugeot"), B(@"\bvanwall\b", "Vanwall")
        };
        static KeyValuePair<Regex, string> B(string rx, string brand)
        {
            return new KeyValuePair<Regex, string>(new Regex(rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), brand);
        }

        public static string Brand(string model)
        {
            if (string.IsNullOrEmpty(model)) return null;
            string s = model.Replace('_', ' ');      // "Hyper_Cadillac ..."
            foreach (var kv in Brands) if (kv.Key.IsMatch(s)) return kv.Value;
            return null;
        }

        /// The wetness steps iR Dashies uses for LMU's average path wetness (0..1).
        public static string WetnessLabel(double w)
        {
            if (double.IsNaN(w) || w <= 0.01) return "Dry";
            if (w <= 0.05) return "Mostly dry";
            if (w <= 0.12) return "Very lightly wet";
            if (w <= 0.25) return "Lightly wet";
            if (w <= 0.45) return "Moderately wet";
            if (w <= 0.70) return "Very wet";
            return "Extremely wet";
        }

        // ---------------- figures the overlays show ----------------

        /// The player's lap time for estimates: LMU's estimate, else best, else last.
        public double RefLap
        {
            get
            {
                var p = Player;
                if (p == null) return 0;
                return p.EstLap > 0 ? p.EstLap : p.Best > 0 ? p.Best : p.Last;
            }
        }

        /// "L38 / 51.2": the lap you're on, and how many you'll have done by the end (the race's laps in a lap race).
        public string LapText()
        {
            var p = Player;
            if (p == null) return "";
            string s = "L" + (p.Laps + 1).ToString(CultureInfo.InvariantCulture);
            if (MaxLaps > 0 && !Timed) return s + " / " + MaxLaps.ToString(CultureInfo.InvariantCulture);
            double rl = RefLap;
            if (Timed && rl > 0 && TrackLen > 0)
            {
                double frac = Math.Max(0, Math.Min(1, p.LapDist / TrackLen));
                return s + " / " + (p.Laps + frac + TimeLeft / rl).ToString("0.0", CultureInfo.InvariantCulture);
            }
            return s;
        }

        /// "30:43 m / 1 h"
        public string TimeText()
        {
            if (!Timed) return "";
            return Remain(TimeLeft) + " / " + Total(TimeTotal);
        }

        static string Remain(double s)
        {
            if (double.IsNaN(s)) return "";
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(s)));
            return t.TotalHours >= 1 ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00} m", t.Minutes, t.Seconds);
        }

        static string Total(double s)
        {
            if (double.IsNaN(s)) return "";
            int m = (int)Math.Round(s / 60);
            if (m >= 60 && m % 60 == 0) return (m / 60).ToString(CultureInfo.InvariantCulture) + " h";
            if (m >= 60) return string.Format(CultureInfo.InvariantCulture, "{0} h {1} m", m / 60, m % 60);
            return m.ToString(CultureInfo.InvariantCulture) + " m";
        }

        /// "21.25 / 5.00", or "" when LMU gives no track-limits points.
        public string TrackLimitsText()
        {
            if (double.IsNaN(TrackLimits)) return "";
            string s = TrackLimits.ToString("0.00", CultureInfo.InvariantCulture);
            return double.IsNaN(TrackLimitsMax) ? s : s + " / " + TrackLimitsMax.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public string ClockText()
        {
            if (double.IsNaN(TimeOfDay)) return "";
            var t = TimeSpan.FromSeconds(TimeOfDay % 86400);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", t.Hours, t.Minutes);
        }

        /// 2:21.469
        public static string LapTime(double s)
        {
            if (!(s > 0) || s > 36000) return "";
            int m = (int)(s / 60);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00.000}", m, s - m * 60);
        }

        /// Relative gap: seconds to that car along the track, positive when it's ahead of you.
        public double RelGap(LmuBoardCar c)
        {
            var p = Player;
            if (p == null || TrackLen <= 0) return double.NaN;
            double d = c.LapDist - p.LapDist;
            d = ((d % TrackLen) + TrackLen) % TrackLen;
            if (d > TrackLen / 2) d -= TrackLen;
            double rl = RefLap > 0 ? RefLap : (c.EstLap > 0 ? c.EstLap : 0);
            return rl > 0 ? d / TrackLen * rl : double.NaN;
        }

        /// Laps between you and that car on the road (+1 = it is a lap up on you), for colouring in a race.
        public int LapsApart(LmuBoardCar c)
        {
            var p = Player;
            if (p == null || TrackLen <= 0) return 0;
            double a = c.Laps + c.LapDist / TrackLen, me = p.Laps + p.LapDist / TrackLen;
            double diff = a - me;
            if (diff > 0.5) return (int)Math.Round(diff);
            if (diff < -0.5) return -(int)Math.Round(-diff);
            return 0;
        }
    }

    /// LMU's own brand logos, read once from the installed game's Bin\UI.zip (WebP, decoded by Windows' codec).
    public static class LmuLogos
    {
        static volatile Dictionary<string, ImageSource> _map;
        static int _loading;
        public static Action<string> Log = delegate { };

        /// The logo, or null (not loaded yet, not found, or Windows can't decode WebP).
        public static ImageSource Get(string brand)
        {
            if (string.IsNullOrEmpty(brand)) return null;
            var m = _map;
            if (m == null)
            {
                if (Interlocked.Exchange(ref _loading, 1) == 0) Task.Run(() => Load());
                return null;
            }
            ImageSource s;
            return m.TryGetValue(brand, out s) ? s : null;
        }

        static void Load()
        {
            var map = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
            int failed = 0;
            try
            {
                string dir = LmuReset.GameDir();
                string zip = dir == null ? null : Path.Combine(dir, "Bin", "UI.zip");
                if (zip != null && File.Exists(zip))
                    using (var z = new ZipArchive(File.OpenRead(zip), ZipArchiveMode.Read))
                    {
                        const string pre = "start/images/manufacturer/webp/64/Brand=";
                        foreach (var e in z.Entries)
                        {
                            string n = e.FullName.Replace('\\', '/');
                            if (!n.StartsWith(pre, StringComparison.Ordinal) || !n.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) continue;
                            if (e.Length <= 0 || e.Length > 1 << 20) continue;
                            string brand = n.Substring(pre.Length, n.Length - pre.Length - 5);
                            try
                            {
                                using (var ms = new MemoryStream())
                                {
                                    using (var s = e.Open()) s.CopyTo(ms);
                                    ms.Position = 0;
                                    var d = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                                    var f = d.Frames[0];
                                    f.Freeze();
                                    map[brand] = f;
                                }
                            }
                            catch { failed++; }
                        }
                    }
            }
            catch (Exception ex) { Log("LMU logos: couldn't read the game's UI.zip (" + ex.Message + "). Brand names are shown as text."); }
            if (failed > 0 && map.Count == 0) Log("LMU logos: Windows couldn't decode LMU's WebP logos. Brand names are shown as text.");
            _map = map;
        }
    }
}
