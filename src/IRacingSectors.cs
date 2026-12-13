// iRacing's own sector lines (session info "SplitTimeInfo"), used for sector timing in every sim except LMU, so
// Spa has iRacing's 4 sectors in AC, AC EVO and AMS2 too.
//  * Learned from every iRacing session you drive and from your iRacing telemetry (.ibt) files, saved in
//    <data>\tracks\iracing_sectors.json; a few tracks are built in.
//  * Other sims are matched to an iRacing track by name (and layout words), like the corner names.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class IRacingSectorLines
    {
        public List<double> Starts = new List<double>();   // lap fraction where sectors 2, 3, ... start
        public string Learned = "";                         // when (sortable), "" = built in
    }

    public static class IRacingSectors
    {
        static readonly object Lock = new object();
        static Dictionary<string, IRacingSectorLines> _db;
        static bool _scanned;
        public static Action<string> Log = delegate { };

        // from iRacing session info (SplitTimeInfo) of the tracks below
        static readonly Dictionary<string, double[]> BuiltIn = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "monza full", new[] { 0.345492, 0.475864, 0.657524, 0.853068 } },
            { "nurburgring nordschleife", new[] { 0.102182, 0.232163, 0.308586, 0.410256, 0.505824, 0.598813, 0.690796, 0.788933, 0.952591 } },
            { "snetterton 300", new[] { 0.321653, 0.662068 } },
            { "spa 2024 up", new[] { 0.313076, 0.522864, 0.723114 } },
            { "suzuka grandprix", new[] { 0.175453, 0.371582, 0.477953, 0.624897, 0.814373 } },
        };

        static string FilePath { get { return Path.Combine(Controller.DataRoot, "tracks", "iracing_sectors.json"); } }

        /// Sector starts from iRacing session info (without the 0 of sector 1); null if it has none.
        public static double[] Parse(string yaml)
        {
            if (string.IsNullOrEmpty(yaml)) return null;
            int i = yaml.IndexOf("SplitTimeInfo:", StringComparison.Ordinal);
            if (i < 0) return null;
            var block = Regex.Match(yaml.Substring(i), @"SplitTimeInfo:\s*\n((?:[ \t-].*\n?)*)").Groups[1].Value;
            var list = new List<double>();
            foreach (Match m in Regex.Matches(block, @"SectorStartPct:\s*([0-9.]+)"))
            {
                double d;
                if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d > 0.001 && d < 0.999) list.Add(d);
            }
            list.Sort();
            return list.Count > 0 && list.Count <= 15 ? list.ToArray() : null;
        }

        static Dictionary<string, IRacingSectorLines> Db()
        {
            lock (Lock)
            {
                if (_db != null) return _db;
                _db = new Dictionary<string, IRacingSectorLines>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in BuiltIn) _db[kv.Key] = new IRacingSectorLines { Starts = kv.Value.ToList() };
                try
                {
                    if (File.Exists(FilePath))
                    {
                        var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, IRacingSectorLines>>(File.ReadAllText(FilePath));
                        if (saved != null) foreach (var kv in saved) if (kv.Value != null && kv.Value.Starts != null && kv.Value.Starts.Count > 0) _db[kv.Key] = kv.Value;
                    }
                }
                catch (Exception ex) { Log("Could not read saved iRacing sector lines: " + ex.Message); }
                return _db;
            }
        }

        /// Remembers an iRacing track's sector lines (from a live session or a telemetry file).
        public static void Learn(string trackDir, double[] starts)
        {
            if (string.IsNullOrEmpty(trackDir) || starts == null || starts.Length == 0) return;
            var db = Db();
            lock (Lock)
            {
                IRacingSectorLines cur;
                if (db.TryGetValue(trackDir, out cur) && cur.Starts.Count == starts.Length && cur.Starts.Zip(starts, (a, b) => Math.Abs(a - b)).All(d => d < 1e-4)) return;
                db[trackDir] = new IRacingSectorLines { Starts = starts.ToList(), Learned = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(db.Where(x => x.Value.Learned.Length > 0).ToDictionary(x => x.Key, x => x.Value)));
                }
                catch (Exception ex) { Log("Could not save iRacing sector lines: " + ex.Message); }
            }
            Log("iRacing sector lines for " + trackDir + ": " + (starts.Length + 1) + " sectors.");
        }

        /// Reads the sector lines of every track in your iRacing telemetry folder, once, in the background.
        public static void ScanTelemetryOnce()
        {
            lock (Lock) { if (_scanned) return; _scanned = true; }
            Task.Run(() =>
            {
                try
                {
                    string dir = IbtReader.TelemetryDir;
                    if (!Directory.Exists(dir)) return;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in new DirectoryInfo(dir).GetFiles("*.ibt").OrderByDescending(x => x.LastWriteTimeUtc))
                    {
                        // file name: car_track yyyy-mm-dd hh-mm-ss.ibt; one file per track is enough
                        var m = Regex.Match(Path.GetFileNameWithoutExtension(f.Name), @"^[^_]+_(.+) \d{4}-\d\d-\d\d \d\d-\d\d-\d\d$");
                        if (!m.Success || !seen.Add(m.Groups[1].Value)) continue;
                        try
                        {
                            string yaml = SetupAdvisor.IbtYaml(f.FullName);
                            var ctx = SessionContext.Parse(yaml, 0);
                            if (ctx.TrackDir.Length > 0) Learn(ctx.TrackDir, Parse(yaml));
                        }
                        catch { }
                    }
                }
                catch (Exception ex) { Log("Could not read iRacing telemetry for sector lines: " + ex.Message); }
            });
        }

        // other sims: track words, words that mark another layout, iRacing track folders to try (best first)
        // ByMetres: the other sim's layout starts at the same place but is a different length (the Nordschleife tourist
        // layout ends at the gantry, before iRacing's line), so lines are placed by distance from the start, not lap fraction
        class Match3 { public string[] Has, Not, IRacing; public double ByMetres; }
        static Match3 M(string[] has, string[] not, params string[] ir) { return new Match3 { Has = has, Not = not ?? new string[0], IRacing = ir }; }
        static Match3 Metres(double irLenM, string[] has, string[] not, params string[] ir) { var m = M(has, not, ir); m.ByMetres = irLenM; return m; }
        static readonly List<Match3> Map = new List<Match3>
        {
            M(new[] { "spa" }, null, "spa 2024 up", "spa up", "spa 2022 up", "spa"),
            M(new[] { "monza" }, new[] { "junior", "1966", "oval", "nochicane" }, "monza full", "monza gp", "monza"),
            M(new[] { "silverstone" }, new[] { "national", "international" }, "silverstone 2019 gp", "silverstone 2008 gp", "silverstone"),
            M(new[] { "suzuka" }, new[] { "east", "west" }, "suzuka grandprix", "suzuka"),
            M(new[] { "snetterton" }, new[] { "200", "100" }, "snetterton 300", "snetterton"),
            M(new[] { "imola", "enzo e dino" }, null, "imola gp", "imola"),
            M(new[] { "interlagos", "carlos pace" }, null, "interlagos gp", "interlagos"),
            M(new[] { "barcelona", "catalunya" }, new[] { "moto", "national", "club" }, "barcelona gp", "barcelona"),
            // Nordschleife (iRacing "Industriefahrten", 20.638 km); tourist / Bridge-to-Gantry layouts use the same lines up to the gantry
            Metres(20638, new[] { "nordschleife", "tourist" }, new[] { "endurance", "combined", "24h" }, "nurburgring nordschleife"),
            M(new[] { "nurburgring", "nürburgring" }, new[] { "nordschleife", "sprint", "combined", "endurance", "tourist", "24h" }, "nurburgring gp", "nurburgring grandprix"),
            M(new[] { "mugello" }, null, "mugello full", "mugello"),
            M(new[] { "red bull ring", "red_bull_ring", "redbullring", "spielberg" }, new[] { "national", "south" }, "redbullring grandprix", "redbullring gp", "redbullring"),
            M(new[] { "zandvoort" }, new[] { "club", "national" }, "zandvoort 2023 gp", "zandvoort gp", "zandvoort"),
            M(new[] { "brands" }, new[] { "indy" }, "brandshatch grandprix", "brands hatch gp", "brandshatch"),
            M(new[] { "laguna" }, null, "lagunaseca", "laguna seca"),
            M(new[] { "fuji" }, new[] { "short" }, "fuji gp", "fuji"),
            M(new[] { "hockenheim" }, new[] { "national", "short" }, "hockenheim gp", "hockenheim"),
            M(new[] { "paul ricard", "ricard", "castellet" }, null, "paulricard 1a", "paulricard"),
            M(new[] { "sebring" }, new[] { "club" }, "sebring international", "sebring"),
            M(new[] { "bathurst", "mount panorama" }, null, "bathurst"),
            M(new[] { "sarthe", "le mans", "lemans" }, new[] { "bugatti" }, "lemans full", "lemans"),
            M(new[] { "road atlanta" }, new[] { "short" }, "roadatlanta full", "road atlanta"),
            M(new[] { "watkins" }, new[] { "short", "classic" }, "watkinsglen 2011 boot", "watkins glen"),
            M(new[] { "road america" }, new[] { "bend" }, "roadamerica full", "road america"),
            M(new[] { "oulton" }, new[] { "fosters", "island" }, "oulton international", "oulton"),
            M(new[] { "donington" }, new[] { "national" }, "donington gp", "donington"),
            M(new[] { "portimao", "algarve" }, null, "algarve gp", "portimao"),
            M(new[] { "cota", "americas", "austin" }, new[] { "national" }, "cota gp", "austin gp"),
            M(new[] { "okayama" }, new[] { "short" }, "okayama full", "okayama"),
            M(new[] { "daytona" }, new[] { "oval" }, "daytona 2011 road", "daytona road"),
            M(new[] { "montreal", "villeneuve" }, null, "montreal", "circuit gilles villeneuve"),
            M(new[] { "hungaroring" }, null, "hungaroring"),
            M(new[] { "misano" }, null, "misano gp", "misano"),
            M(new[] { "valencia", "ricardo tormo" }, new[] { "national" }, "valencia gp", "valencia"),
            M(new[] { "kyalami" }, null, "kyalami"),
            M(new[] { "vallelunga" }, new[] { "club" }, "vallelunga gp", "vallelunga"),
        };

        static double[] Place(Match3 m, List<double> starts, SessionContext ctx)
        {
            if (m.ByMetres <= 0 || ctx.TrackLengthM <= 100 || Math.Abs(ctx.TrackLengthM / m.ByMetres - 1) < 0.03) return starts.ToArray();
            // same metres from the start; lines past the end of this layout (or too close to it) are left out
            var o = starts.Select(x => x * m.ByMetres / ctx.TrackLengthM).Where(x => x > 0.01 && x < 0.97).ToArray();
            return o.Length > 0 ? o : null;
        }

        /// iRacing's sector starts for this session's track (iRacing: its own; LMU: none, it keeps its own sectors).
        public static double[] ForSession(SessionContext ctx)
        {
            if (ctx == null || ctx.Sim == Sims.Lmu) return null;
            if (ctx.IsIRacing && ctx.SectorStarts != null) { Learn(ctx.TrackDir, ctx.SectorStarts); return ctx.SectorStarts; }
            var db = Db();
            IRacingSectorLines e;
            lock (Lock)
            {
                if (ctx.IsIRacing && ctx.SectorStarts == null) return db.TryGetValue(ctx.TrackDir ?? "", out e) ? e.Starts.ToArray() : null;
                string k = ((ctx.TrackDir ?? "") + " " + (ctx.TrackDisplay ?? "") + " " + (ctx.TrackConfig ?? "")).ToLowerInvariant().Replace('_', ' ');
                foreach (var m in Map)
                {
                    if (!m.Has.Any(h => k.Contains(h)) || m.Not.Any(n => k.Contains(n))) continue;
                    foreach (var ir in m.IRacing)
                        if (db.TryGetValue(ir, out e)) return Place(m, e.Starts, ctx);
                    // a learned iRacing track starting with the first name (e.g. "spa 2026 up")
                    var any = db.Where(x => x.Key.StartsWith(m.IRacing[0].Split(' ')[0], StringComparison.OrdinalIgnoreCase) && !m.Not.Any(n => x.Key.Contains(n)))
                                .OrderByDescending(x => x.Value.Learned).FirstOrDefault();
                    if (any.Value != null) return Place(m, any.Value.Starts, ctx);
                    return null;
                }
            }
            return null;
        }
    }
}
