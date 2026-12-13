// Reference lap library: every lap you can compare against for a car/track, with its details
// (driver, iRating, conditions, setup, date), and which ones you picked as your reference.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class RefCandidate
    {
        public string Source = "file";        // "file" (on this PC) or "g61" (on Garage 61, not downloaded yet)
        public string File = "";               // full path of the CSV when on this PC
        public string LapId = "";              // Garage 61 lap id
        public string Driver = "";
        public double LapTime = double.NaN;
        public int IRating;
        public double TrackTemp = double.NaN, AirTemp = double.NaN;
        public int Wetness = -1, Usage = -1, Clouds;   // -1 / 0 = unknown
        public string Setup = "";
        public string Date = "";
        public bool Ghost;
        /// Where a lap on this PC came from when GhostCoach recorded it from another car: "lmu-ai" or "lmu-online".
        public string Origin = "";
        public string Car = "";                 // that car's model (it can differ from yours within the class)
        public bool NoPedals;                   // no brake or throttle data: the coach uses speed and the line only

        [ScriptIgnore] public bool Selected;

        public string Key { get { return LapId.Length > 0 ? "g61:" + LapId : "file:" + Path.GetFileName(File); } }

        public static string Sky(int clouds)
        {
            switch (clouds) { case 1: return "Clear"; case 2: return "Partly cloudy"; case 3: return "Mostly cloudy"; case 4: return "Overcast"; default: return ""; }
        }
        public static string Rubber(int usage)
        {
            if (usage < 0) return "";
            if (usage <= 5) return "Clean";
            if (usage <= 25) return "Low";
            if (usage <= 40) return "Moderately low";
            if (usage <= 60) return "Moderate";
            if (usage <= 80) return "Moderately high";
            return "High";
        }

        /// How different this lap's conditions are from now (0 = same). Unknown values are ignored.
        public double CondDiff(Conditions now)
        {
            double d = 0;
            if (!double.IsNaN(TrackTemp) && !double.IsNaN(now.TrackTempC)) d += Math.Abs(TrackTemp - now.TrackTempC) / 4.0;
            if (!double.IsNaN(AirTemp) && !double.IsNaN(now.AirTempC)) d += Math.Abs(AirTemp - now.AirTempC) / 8.0;
            if (Wetness >= 0) d += Math.Abs(Wetness - now.WetnessPct) / 10.0;
            if (Usage >= 0) d += Math.Abs(Usage - now.UsagePct) / 25.0;
            return d;
        }
    }

    public static class RefLibrary
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s.Length == 0 ? "_" : s; }

        public static string Dir(SessionContext ctx)
        {
            return ctx.ComboDir(Controller.DataRoot, "reference");
        }

        public static void SaveMeta(string csvPath, RefCandidate c)
        {
            var copy = Json.Deserialize<RefCandidate>(Json.Serialize(c));
            copy.File = ""; copy.Source = "file";
            try { System.IO.File.WriteAllText(csvPath + ".meta.json", Json.Serialize(copy)); } catch { }
        }

        /// Laps stored on this PC for this car/track (Garage 61 downloads and CSVs you added).
        public static List<RefCandidate> Local(SessionContext ctx)
        {
            var list = new List<RefCandidate>();
            string dir = Dir(ctx);
            if (!Directory.Exists(dir)) return list;
            foreach (var f in Directory.GetFiles(dir, "*.csv", SearchOption.AllDirectories))
            {
                RefCandidate c = null;
                try { if (System.IO.File.Exists(f + ".meta.json")) c = Json.Deserialize<RefCandidate>(System.IO.File.ReadAllText(f + ".meta.json")); } catch { }
                if (c == null)
                {
                    c = new RefCandidate();
                    // "Driver Name 1.57.278.csv" (how GhostCoach saves downloads you add)
                    var m = Regex.Match(Path.GetFileNameWithoutExtension(f), @"^(.*?)\s+(\d+)\.(\d{2})\.(\d{3})$");
                    if (m.Success)
                    {
                        c.Driver = m.Groups[1].Value;
                        c.LapTime = int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value) + int.Parse(m.Groups[4].Value) / 1000.0;
                    }
                    else c.Driver = Path.GetFileNameWithoutExtension(f);
                    c.Date = System.IO.File.GetLastWriteTime(f).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                c.Source = "file"; c.File = f;
                // the same Garage 61 lap can be in two folders; keep one
                if (c.LapId.Length > 0 && list.Any(x => x.LapId == c.LapId)) continue;
                list.Add(c);
            }
            return list;
        }

        public static RefCandidate FromG61(G61Lap l)
        {
            return new RefCandidate
            {
                Source = "g61", LapId = l.Id, Driver = l.Driver, LapTime = l.LapTime, IRating = l.Rating,
                TrackTemp = l.TrackTemp, AirTemp = l.AirTemp, Wetness = l.Wetness, Usage = l.Usage, Clouds = l.Clouds,
                Setup = l.SetupVisible ? "On Garage 61" : "", Date = l.Start == DateTime.MinValue ? "" : l.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Ghost = l.Ghost
            };
        }

        // ---- which laps you picked (per car/track) ----
        static string SelFile(SessionContext ctx) { return Path.Combine(Dir(ctx), "selected.json"); }

        public static List<string> SelectedFiles(SessionContext ctx)
        {
            try
            {
                string f = SelFile(ctx);
                if (!System.IO.File.Exists(f)) return null;
                return Json.Deserialize<List<string>>(System.IO.File.ReadAllText(f))
                    .Select(n => Path.Combine(Dir(ctx), n)).Where(System.IO.File.Exists).ToList();
            }
            catch { return null; }
        }

        public static void SaveSelected(SessionContext ctx, IEnumerable<string> fullPaths)
        {
            string dir = Dir(ctx);
            Directory.CreateDirectory(dir);
            var rel = fullPaths.Select(p => p.StartsWith(dir, StringComparison.OrdinalIgnoreCase) ? p.Substring(dir.Length + 1) : Path.GetFileName(p)).ToList();
            System.IO.File.WriteAllText(SelFile(ctx), Json.Serialize(rel));
        }
    }
}
