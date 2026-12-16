// Timing data for the relative, standings and weather overlays, the same shape for every game: one snapshot of
// every car plus the session and weather, built by each game's reader (LmuBoard.cs, IRacingTiming.cs, Ams2Timing.cs;
// AC and AC EVO give the weather only) and published for the overlays a few times a second.
// The brand table and the wetness steps follow iR Dashies (MIT, Copyright (c) 2024 Tarik Alani,
// https://github.com/tariknz/irdashies; see THIRD_PARTY_NOTICES.md). Logos are read from the player's own LMU install.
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
    public class TimingCar
    {
        public int Id, Slot, Place, ClassPlace, Laps, LapsBehindLeader, IRating = -1;
        public string Driver = "", Team = "", Number = "", ClassLabel = "", Car = "", Brand, Compound = "", Country = "", License = "";
        public Color ClassColor = Color.FromRgb(0x6C, 0x6C, 0x6C), LicenseColor = Color.FromRgb(0x6C, 0x6C, 0x6C);
        public double Best, Last, LapDist, EstLap, TimeBehindLeader = double.NaN, Avg = double.NaN;
        public double Energy = double.NaN;        // LMU: virtual energy, or fuel for cars without it (0..1)
        public double TrackLimits = double.NaN;   // LMU: track-limits points
        public double TimeIntoLap = double.NaN;   // LMU: the game's estimate of time into the lap (allows for slow and fast parts)
        public bool IsPlayer, IsAi, InPits, InGarage;
    }

    public class TimingBoard
    {
        public string Sim = "";
        public DateTime Stamp = DateTime.UtcNow;
        public string Session = "", Kind = "Practice";     // Kind: Test / Practice / Qualify / Race (the Sessions page's kinds)
        public bool IsRace, Timed, HasField = true;        // HasField: other cars' timing is known (not in AC / AC EVO)
        public double TimeLeft = double.NaN, TimeTotal = double.NaN, TrackLen;
        public int MaxLaps;
        public string TrackName = "";
        public double Incidents = double.NaN, IncidentLimit = double.NaN;
        public bool IncidentsAreTrackLimits;                // LMU: track-limits points instead of incidents
        public double BrakeBiasFront = double.NaN, TimeOfDay = double.NaN;   // seconds after midnight
        public double AirC = double.NaN, TrackC = double.NaN, Wetness = double.NaN, Rain = double.NaN, Humidity = double.NaN;
        public double WindMs = double.NaN, WindFrom = double.NaN;            // m/s; radians, 0 = from the north
        public double Rubber = double.NaN;                                   // track rubber / grip, 0..1
        public string RubberText = "";
        public double FuelL = double.NaN;
        public List<TimingCar> Cars = new List<TimingCar>();
        public TimingCar Player;

        // ---------------- publishing ----------------

        static TimingBoard _latest;
        /// The newest snapshot (null when no game is in a session). Written by the telemetry thread, read by the overlays.
        public static TimingBoard Latest { get { return Volatile.Read(ref _latest); } }
        /// Seen in the last few seconds.
        public bool Fresh { get { return (DateTime.UtcNow - Stamp).TotalSeconds < 5; } }

        static readonly object _avgLock = new object();
        static string _avgKey = "";
        static readonly Dictionary<int, List<double>> _lapTimes = new Dictionary<int, List<double>>();
        static readonly Dictionary<int, int> _lapCounts = new Dictionary<int, int>();

        /// Publishes a snapshot (null clears it). sessionKey changes with the session: average laps restart then.
        static LapTrace _timeMap;

        /// The coach's reference lap, so games without a time-into-lap figure (AMS2) can turn distance into time.
        public static void SetTimeMap(LapTrace t) { _timeMap = t; }

        /// The reference lap when it has times and matches this track's length (within 2%), else null.
        public static LapTrace TimeMap(double trackLen)
        {
            var t = _timeMap;
            if (t == null || trackLen <= 0 || t.LengthM <= 0 || Math.Abs(t.LengthM - trackLen) > trackLen * 0.02) return null;
            double end = t.T[LapTrace.N];
            if (double.IsNaN(end) || end <= 0 || double.IsNaN(t.T[0]) || t.T[0] > 1 || t.CoveredTo < LapTrace.N) return null;
            return t;
        }

        public static void Publish(TimingBoard b, string sessionKey)
        {
            if (b != null)
                lock (_avgLock)
                {
                    string key = b.Sim + "|" + (sessionKey ?? "");
                    if (key != _avgKey) { _avgKey = key; _lapTimes.Clear(); _lapCounts.Clear(); }
                    foreach (var c in b.Cars)
                    {
                        int prev;
                        List<double> l;
                        if (!_lapTimes.TryGetValue(c.Id, out l)) _lapTimes[c.Id] = l = new List<double>();
                        if (_lapCounts.TryGetValue(c.Id, out prev) && c.Laps > prev && c.Last > 0 && c.Last < 3600) l.Add(c.Last);
                        _lapCounts[c.Id] = c.Laps;
                        if (l.Count > 0) c.Avg = l.Average();
                    }
                }
            Volatile.Write(ref _latest, b);
        }

        public static string KindOf(string sessionType)
        {
            string s = (sessionType ?? "").ToLowerInvariant();
            if (s.Contains("race")) return "Race";
            if (s.Contains("qual")) return "Qualify";
            if (s.Contains("test") || s.Contains("offline")) return "Test";
            return "Practice";
        }

        // ---------------- figures the overlays show ----------------

        /// The player's lap time for estimates: the game's estimate, else best, else last.
        public double RefLap
        {
            get
            {
                var p = Player;
                if (p == null) return 0;
                return p.EstLap > 0 ? p.EstLap : p.Best > 0 ? p.Best : p.Last;
            }
        }

        static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        /// "L38 / 51.2": the lap you're on, and how many you'll have done by the end (the race's laps in a lap race).
        public string LapText()
        {
            var p = Player;
            if (p == null) return "";
            string s = "L" + (p.Laps + 1).ToString(IC);
            if (MaxLaps > 0 && !Timed) return s + " / " + MaxLaps.ToString(IC);
            double rl = RefLap;
            if (Timed && rl > 0 && TrackLen > 0 && !double.IsNaN(TimeLeft))
            {
                double frac = Math.Max(0, Math.Min(1, p.LapDist / TrackLen));
                return s + " / " + (p.Laps + frac + TimeLeft / rl).ToString("0.0", IC);
            }
            return s;
        }

        /// "30:43 m / 1 h" (remaining) or "29:17 m / 1 h" (elapsed).
        public string TimeText(bool elapsed)
        {
            if (!Timed || double.IsNaN(TimeLeft)) return "";
            double t = elapsed && !double.IsNaN(TimeTotal) ? TimeTotal - TimeLeft : TimeLeft;
            return Clock(t) + (double.IsNaN(TimeTotal) ? "" : " / " + Total(TimeTotal));
        }

        static string Clock(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(s)));
            return t.TotalHours >= 1 ? string.Format(IC, "{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format(IC, "{0}:{1:00} m", t.Minutes, t.Seconds);
        }

        static string Total(double s)
        {
            int m = (int)Math.Round(s / 60);
            if (m >= 60 && m % 60 == 0) return (m / 60).ToString(IC) + " h";
            if (m >= 60) return string.Format(IC, "{0} h {1} m", m / 60, m % 60);
            return m.ToString(IC) + " m";
        }

        /// iRacing "4x / 17x"; LMU track-limits points "1.25 / 5.00".
        public string IncidentText()
        {
            if (double.IsNaN(Incidents)) return "";
            if (IncidentsAreTrackLimits)
            {
                string s = "Limits " + Incidents.ToString("0.##", IC);
                return double.IsNaN(IncidentLimit) ? s : s + " / " + IncidentLimit.ToString("0.##", IC);
            }
            string x = Incidents.ToString("0", IC) + "x";
            return double.IsNaN(IncidentLimit) ? x : x + " / " + IncidentLimit.ToString("0", IC) + "x";
        }

        public string ClockText()
        {
            if (double.IsNaN(TimeOfDay)) return "";
            var t = TimeSpan.FromSeconds(((TimeOfDay % 86400) + 86400) % 86400);
            return string.Format(IC, "{0}:{1:00}", t.Hours, t.Minutes);
        }

        public static string LocalText() { return DateTime.Now.ToString("H:mm", IC); }

        public static string Temp(double c, string unit)
        {
            if (double.IsNaN(c) || c < -100) return "-";
            if (unit == "F") return (c * 9 / 5 + 32).ToString("0", IC) + "°F";
            return c.ToString("0", IC) + "°C";
        }

        public string WindText()
        {
            if (double.IsNaN(WindMs)) return "-";
            string s = (WindMs * 3.6).ToString("0", IC) + " km/h";
            if (!double.IsNaN(WindFrom) && WindMs > 0.2)
            {
                string[] dirs = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
                double deg = ((WindFrom * 180 / Math.PI) % 360 + 360) % 360;
                s += " " + dirs[(int)Math.Round(deg / 45) % 8];
            }
            return s;
        }

        /// "Moderate 50%" (the track's rubber), or "".
        public string RubberLabel()
        {
            if (double.IsNaN(Rubber)) return RubberText ?? "";
            string pct = (Rubber * 100).ToString("0", IC) + "%";
            return string.IsNullOrEmpty(RubberText) ? pct : RubberText + " " + pct;
        }

        /// The wetness steps iR Dashies uses (average path wetness 0..1).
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

        /// 2:21.469 (decimals 3), 2:21.47, 2:21.5
        public static string LapTime(double s, int decimals)
        {
            if (!(s > 0) || s > 36000) return "";
            decimals = Math.Max(0, Math.Min(3, decimals));
            double r = Math.Round(s, decimals);
            int m = (int)(r / 60);
            string f = decimals == 0 ? "00" : "00." + new string('0', decimals);
            return m.ToString(IC) + ":" + (r - m * 60).ToString(f, IC);
        }
        public static string LapTime(double s) { return LapTime(s, 3); }

        /// Relative gap: seconds to that car along the track, positive when it's ahead of you.
        public double RelGap(TimingCar c)
        {
            var p = Player;
            if (p == null || TrackLen <= 0) return double.NaN;
            // LMU: each car's time into the lap, as a share of its estimated lap, scaled to yours. This follows the
            // track's slow and fast parts, as LMU's own relative does; plain distance does not.
            if (!double.IsNaN(p.TimeIntoLap) && !double.IsNaN(c.TimeIntoLap) && p.EstLap > 0 && c.EstLap > 0)
            {
                double f = Math.Max(0, Math.Min(1, c.TimeIntoLap / c.EstLap)) - Math.Max(0, Math.Min(1, p.TimeIntoLap / p.EstLap));
                f -= Math.Floor(f + 0.5);
                return f * p.EstLap;
            }
            double d = c.LapDist - p.LapDist;
            d = ((d % TrackLen) + TrackLen) % TrackLen;
            if (d > TrackLen / 2) d -= TrackLen;
            double rl = RefLap > 0 ? RefLap : (c.EstLap > 0 ? c.EstLap : 0);
            return rl > 0 ? d / TrackLen * rl : double.NaN;
        }

        /// Laps between you and that car on the road (+1 = it is a lap up on you), for colouring in a race.
        public int LapsApart(TimingCar c)
        {
            var p = Player;
            if (p == null || TrackLen <= 0) return 0;
            double diff = (c.Laps + c.LapDist / TrackLen) - (p.Laps + p.LapDist / TrackLen);
            if (diff > 0.5) return (int)Math.Round(diff);
            if (diff < -0.5) return -(int)Math.Round(-diff);
            return 0;
        }

        /// Position in class from the overall order (unplaced cars last), for games that only give the overall place.
        public void RankClasses()
        {
            foreach (var g in Cars.GroupBy(c => c.ClassLabel))
            {
                int k = 1;
                foreach (var c in g.OrderBy(c => c.Place > 0 ? c.Place : int.MaxValue).ThenBy(c => c.Slot)) c.ClassPlace = k++;
            }
        }

        // ---------------- names and brands ----------------

        /// Name formats like iR Dashies': full, "Max E. Verstappen", "Max Verstappen", "M. Verstappen", "Verstappen M.", "Verstappen".
        public static string FormatName(string name, string format)
        {
            var parts = (name ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return name ?? "";
            string first = parts[0], last = parts[parts.Length - 1];
            var middle = parts.Skip(1).Take(parts.Length - 2).ToArray();
            switch (format)
            {
                case "middleinitial": return first + (middle.Length > 0 ? " " + string.Join(" ", middle.Select(m => m.Substring(0, 1) + ".")) : "") + " " + last;
                case "firstlast": return first + " " + last;
                case "initiallast": return first.Substring(0, 1) + ". " + last;
                case "lastinitial": return last + " " + first.Substring(0, 1) + ".";
                case "last": return last;
                default: return name;
            }
        }

        // brand from a car or model name; chassis makers before engine brands ("Oreca 07 Gibson" is an Oreca).
        // The value is the name of LMU's logo file where LMU has one (start/images/manufacturer/.../Brand=<name>.webp).
        static readonly KeyValuePair<Regex, string>[] Brands =
        {
            B(@"\baston martin\b", "Aston Martin"), B(@"\bbmw\b", "BMW"), B(@"\bcadillac\b", "Cadillac"),
            B(@"\bcamaro\b", "Chevrolet"), B(@"\b(?:chevrolet|corvette)\b", "Corvette"), B(@"\bferrari\b", "Ferrari"),
            B(@"\bford\b", "Ford"), B(@"\blamborghini\b", "Lamborghini"), B(@"\bmclaren\b", "McLaren"),
            B(@"\bmercedes(?:-amg)?\b", "Mercedes-AMG"), B(@"\bporsche\b", "Porsche"), B(@"\btoyota\b", "Toyota"),
            B(@"\bligier\b", "Ligier"), B(@"\badess\b", "ADESS"), B(@"\balpine\b", "Alpine"), B(@"\bduqueine\b", "Duqueine"),
            B(@"\bgenesis\b", "Genesis"), B(@"\bginetta\b", "Ginetta"), B(@"\bglickenhaus\b", "Glickenhaus"),
            B(@"\bisotta(?:\s+fraschini)?\b", "Isotta Fraschini"), B(@"\blexus\b", "Lexus"), B(@"\boreca\b", "Oreca"),
            B(@"\bpeugeot\b", "Peugeot"), B(@"\bvanwall\b", "Vanwall"),
            // no LMU logo for these: shown as a short name
            B(@"\baudi\b", "Audi"), B(@"\bacura\b", "Acura"), B(@"\bhonda\b", "Honda"), B(@"\bhyundai\b", "Hyundai"),
            B(@"\bmazda\b", "Mazda"), B(@"\bdallara\b", "Dallara"), B(@"\bnissan\b", "Nissan"), B(@"\bradical\b", "Radical"),
            B(@"\bmini\b", "Mini"), B(@"\bsubaru\b", "Subaru"), B(@"\b(?:volkswagen|vw)\b", "VW"), B(@"\blotus\b", "Lotus"),
            B(@"\bwilliams\b", "Williams"), B(@"\brenault\b", "Renault"), B(@"\bkia\b", "Kia"), B(@"\bbentley\b", "Bentley"),
            B(@"\bmaserati\b", "Maserati"), B(@"\bstock car\b|\bnascar\b", "NASCAR"), B(@"\bsuper ?formula\b", "SF")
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

        /// A colour per class for games that don't give one: LMU's classes by name, others from a fixed palette.
        public static Color ClassColor(string label, int rank)
        {
            switch (label)
            {
                case "HYPERCAR": return Color.FromRgb(0xFF, 0x00, 0x0A);
                case "LMP2": return Color.FromRgb(0x06, 0x90, 0xFF);
                case "LMP3": return Color.FromRgb(0x76, 0x39, 0x93);
                case "LMGT3": return Color.FromRgb(0x00, 0xFF, 0x6A);
                case "LMGTE": return Color.FromRgb(0xFF, 0xF6, 0x00);
            }
            var pal = new[] { 0xFFDA59, 0x33CEFF, 0xFF5888, 0xAE6BFF, 0x53FF77, 0xFF9800, 0x00BFA5, 0xCCCCCC };
            int v = rank >= 0 ? pal[rank % pal.Length] : 0x6C6C6C;
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        /// Two-letter country code from an English country name (iRacing's flair), or "".
        public static string CountryCode(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string code;
            lock (_countries)
            {
                if (_countries.Count == 0)
                    foreach (var ci in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
                    {
                        try { var r = new RegionInfo(ci.Name); _countries[r.EnglishName] = r.TwoLetterISORegionName; } catch { }
                    }
                if (_countries.TryGetValue(name.Trim(), out code)) return code;
            }
            if (name.Equals("United States", StringComparison.OrdinalIgnoreCase) || name.Equals("USA", StringComparison.OrdinalIgnoreCase)) return "US";
            if (name.Equals("United Kingdom", StringComparison.OrdinalIgnoreCase) || name.Equals("Great Britain", StringComparison.OrdinalIgnoreCase)) return "GB";
            return "";
        }
        static readonly Dictionary<string, string> _countries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// Brand logos from the installed LMU (Bin\UI.zip, WebP decoded by Windows' codec), used in every game where LMU has the brand.
    public static class TimingLogos
    {
        static volatile Dictionary<string, ImageSource> _map;
        static int _loading;
        public static Action<string> Log = delegate { };

        /// The logo, or null (not loaded yet, not found, LMU not installed, or Windows can't decode WebP).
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

        public static bool Loaded { get { return _map != null; } }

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
                                    // copied into a plain bitmap: a decoded frame stays tied to this thread's decoder
                                    var f = new FormatConvertedBitmap(d.Frames[0], PixelFormats.Pbgra32, null, 0);
                                    int stride = f.PixelWidth * 4;
                                    var px = new byte[stride * f.PixelHeight];
                                    f.CopyPixels(px, stride, 0);
                                    var bmp = BitmapSource.Create(f.PixelWidth, f.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, px, stride);
                                    bmp.Freeze();
                                    map[brand] = bmp;
                                }
                            }
                            catch { failed++; }
                        }
                    }
            }
            catch (Exception ex) { Log("Car logos: couldn't read LMU's UI.zip (" + ex.Message + "). Brand names are shown as text."); }
            if (failed > 0 && map.Count == 0) Log("Car logos: Windows couldn't decode LMU's WebP logos. Brand names are shown as text.");
            _map = map;
        }
    }
}
