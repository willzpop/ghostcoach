// Corner names ("Abbey", "Village"...).
//  * Built-in lists for well-known tracks: corner name + approximate apex position as a fraction of the lap.
//    They're matched to the detected corners in order (dynamic programming), also trying small shifts of the
//    start/finish line, so configs with a different S/F still line up. Anything that doesn't clearly match
//    keeps its number only.
//  * Your own names (Patterns window) are stored per track by apex distance and always win.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class CornerName
    {
        public double M;        // apex, metres from S/F (user names)
        public string Name;
    }

    public static class CornerNames
    {
        const double UserMatchM = 150;

        struct P { public double F; public string N; public P(double f, string n) { F = f; N = n; } }
        static P C(double f, string n) { return new P(f, n); }

        // Keys are iRacing track folder names or prefixes of them (longest prefix wins).
        // Fractions are approximate apex positions; Silverstone is calibrated from real telemetry.
        static readonly Dictionary<string, P[]> BuiltIn = new Dictionary<string, P[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "silverstone 2019 gp", new[] { C(.075, "Abbey"), C(.157, "Village"), C(.180, "The Loop"), C(.343, "Brooklands"), C(.372, "Luffield"),
                C(.528, "Copse"), C(.646, "Maggotts"), C(.667, "Becketts"), C(.683, "Chapel"), C(.863, "Stowe"), C(.942, "Vale"), C(.948, "Club") } },
            { "spa", new[] { C(.035, "La Source"), C(.105, "Eau Rouge"), C(.12, "Raidillon"), C(.29, "Les Combes"), C(.31, "Malmedy"),
                C(.365, "Rivage"), C(.47, "Pouhon"), C(.555, "Fagnes"), C(.62, "Campus"), C(.65, "Stavelot"), C(.80, "Blanchimont"), C(.945, "Bus Stop") } },
            // Monza: calibrated from a Garage 61 lap (iRacing "monza full"): speed minima and steering
            { "monza", new[] { C(.163, "Rettifilo"), C(.24, "Curva Grande"), C(.372, "Roggia"), C(.44, "Lesmo 1"), C(.493, "Lesmo 2"),
                C(.69, "Ascari"), C(.895, "Parabolica") } },
            { "suzuka grandprix", new[] { C(.07, "Turn 1"), C(.17, "S Curves"), C(.25, "Dunlop"), C(.325, "Degner 1"), C(.345, "Degner 2"),
                C(.415, "Hairpin"), C(.48, "200R"), C(.645, "Spoon"), C(.80, "130R"), C(.93, "Casio Triangle") } },
            { "bathurst", new[] { C(.065, "Hell Corner"), C(.25, "Griffins Bend"), C(.33, "The Cutting"), C(.40, "Reid Park"), C(.45, "Sulman Park"),
                C(.50, "McPhillamy Park"), C(.565, "Skyline"), C(.58, "The Esses"), C(.60, "The Dipper"), C(.67, "Forrest's Elbow"),
                C(.90, "The Chase"), C(.975, "Murray's Corner") } },
            { "interlagos", new[] { C(.06, "Senna S"), C(.12, "Curva do Sol"), C(.33, "Descida do Lago"), C(.45, "Ferradura"), C(.52, "Laranjinha"),
                C(.62, "Pinheirinho"), C(.68, "Bico de Pato"), C(.74, "Mergulho"), C(.80, "Junção") } },
            { "montreal", new[] { C(.08, "Virage Senna"), C(.63, "L'Epingle"), C(.955, "Wall of Champions") } },
            { "barcelona gp", new[] { C(.16, "Elf"), C(.27, "Renault"), C(.38, "Repsol"), C(.44, "Seat"), C(.66, "Campsa"),
                C(.76, "La Caixa"), C(.84, "Banc Sabadell"), C(.93, "New Holland") } },
            { "hockenheim gp", new[] { C(.07, "Nordkurve"), C(.30, "Parabolika"), C(.41, "Haarnadel"), C(.55, "Mercedes-Arena"),
                C(.78, "Sachs-Kurve"), C(.92, "Südkurve") } },
            { "lemans full", new[] { C(.05, "Dunlop Curve"), C(.07, "Dunlop Chicane"), C(.12, "Esses"), C(.16, "Tertre Rouge"),
                C(.32, "First Chicane"), C(.44, "Second Chicane"), C(.53, "Mulsanne"), C(.74, "Indianapolis"), C(.79, "Arnage"),
                C(.88, "Porsche Curves"), C(.97, "Ford Chicane") } },
            { "lemans nochicane", new[] { C(.05, "Dunlop Curve"), C(.07, "Dunlop Chicane"), C(.12, "Esses"), C(.16, "Tertre Rouge"),
                C(.53, "Mulsanne"), C(.74, "Indianapolis"), C(.79, "Arnage"), C(.88, "Porsche Curves"), C(.97, "Ford Chicane") } },
            { "snetterton 300", new[] { C(.05, "Riches"), C(.12, "Montreal"), C(.20, "Wilson"), C(.35, "Palmer"), C(.42, "Agostini"),
                C(.47, "Hamilton"), C(.52, "Oggies"), C(.58, "Williams"), C(.80, "Brundle"), C(.85, "Nelson"), C(.90, "Bomb Hole"),
                C(.95, "Coram"), C(.99, "Murrays") } },
            { "oulton international", new[] { C(.05, "Old Hall"), C(.15, "Cascades"), C(.25, "Island"), C(.33, "Shell Oils"), C(.40, "Britten's"),
                C(.55, "Hislop's"), C(.65, "Knickerbrook"), C(.85, "Druids"), C(.95, "Lodge") } },
            { "daytona 2011 road", new[] { C(.07, "International Horseshoe"), C(.18, "West Horseshoe"), C(.68, "Le Moule (Bus Stop)") } },
        };

        // Le Mans Ultimate and Assetto Corsa tracks: matched on the sim's track id (TrackKey "sim-lmu-..." / "sim-ac-...")
        // by words it contains, minus words that mark another layout. Fractions are approximate; the aligner
        // above tolerates a moved start/finish line and needs 3 or more matching corners before it names anything.
        class SimTrack { public string[] Has, Not; public P[] Names; }
        static SimTrack T(string[] has, string[] not, P[] names) { return new SimTrack { Has = has, Not = not ?? new string[0], Names = names }; }
        static readonly List<SimTrack> SimBuiltIn = new List<SimTrack>
        {
            T(new[] { "sarthe", "le mans", "lemans", "24 heures" }, new[] { "bugatti" }, BuiltIn["lemans full"]),
            T(new[] { "spa" }, null, BuiltIn["spa"]),
            T(new[] { "monza" }, new[] { "junior", "1966" }, BuiltIn["monza"]),
            T(new[] { "silverstone" }, new[] { "national", "international" }, BuiltIn["silverstone 2019 gp"]),
            T(new[] { "interlagos", "carlos pace" }, null, BuiltIn["interlagos"]),
            T(new[] { "barcelona", "catalunya" }, new[] { "moto", "national" }, BuiltIn["barcelona gp"]),
            T(new[] { "imola", "enzo e dino" }, null, new[] { C(.07, "Tamburello"), C(.15, "Villeneuve"), C(.23, "Tosa"), C(.36, "Piratella"),
                C(.46, "Acque Minerali"), C(.60, "Variante Alta"), C(.83, "Rivazza 1"), C(.87, "Rivazza 2") }),
            T(new[] { "fuji" }, null, new[] { C(.06, "TGR Corner"), C(.14, "Coca-Cola Corner"), C(.22, "100R"), C(.30, "Hairpin"),
                C(.45, "300R"), C(.55, "Dunlop Corner"), C(.73, "GR Supra Corner"), C(.92, "Panasonic Corner") }),
            T(new[] { "sebring" }, new[] { "club" }, new[] { C(.04, "Turn 1"), C(.30, "The Hairpin"), C(.58, "Cunningham"), C(.87, "Sunset Bend") }),
            T(new[] { "brands" }, new[] { "indy" }, new[] { C(.03, "Paddock Hill"), C(.10, "Druids"), C(.15, "Graham Hill"), C(.20, "Surtees"),
                C(.42, "Hawthorn"), C(.50, "Westfield"), C(.58, "Sheene"), C(.70, "Stirlings"), C(.85, "Clearways"), C(.93, "Clark Curve") }),
            T(new[] { "nordschleife" }, new[] { "tourist", "endurance" }, new[] { C(.04, "Hatzenbach"), C(.15, "Flugplatz"), C(.22, "Aremberg"),
                C(.25, "Fuchsröhre"), C(.29, "Adenauer Forst"), C(.33, "Metzgesfeld"), C(.40, "Wehrseifen"), C(.43, "Breidscheid"),
                C(.52, "Bergwerk"), C(.66, "Karussell"), C(.69, "Hohe Acht"), C(.76, "Brünnchen"), C(.80, "Pflanzgarten"),
                C(.88, "Schwalbenschwanz"), C(.92, "Galgenkopf") }),
            T(new[] { "nurburgring" }, new[] { "nordschleife", "sprint" }, new[] { C(.05, "Castrol S"), C(.12, "Mercedes Arena"), C(.26, "Ford Kurve"),
                C(.33, "Dunlop Kehre"), C(.45, "Schumacher S"), C(.58, "Kumho"), C(.65, "Bit Kurve"), C(.72, "Advan Bogen"), C(.90, "NGK Chicane") }),
            T(new[] { "laguna" }, null, new[] { C(.14, "Andretti Hairpin"), C(.31, "Turn 4"), C(.44, "Turn 5"), C(.52, "Turn 6"),
                C(.66, "Corkscrew"), C(.76, "Rainey Curve"), C(.92, "Turn 11") }),
            T(new[] { "mugello" }, null, new[] { C(.04, "San Donato"), C(.12, "Luco"), C(.17, "Poggio Secco"), C(.25, "Materassi"),
                C(.29, "Borgo San Lorenzo"), C(.38, "Casanova"), C(.42, "Savelli"), C(.50, "Arrabbiata 1"), C(.55, "Arrabbiata 2"),
                C(.64, "Scarperia"), C(.68, "Palagio"), C(.78, "Correntaio"), C(.86, "Biondetti"), C(.94, "Bucine") }),
            T(new[] { "red_bull_ring", "red bull ring", "spielberg" }, new[] { "national" }, new[] { C(.08, "Niki Lauda"), C(.30, "Remus"),
                C(.47, "Schlossgold"), C(.62, "Rauch"), C(.72, "Würth"), C(.86, "Rindt") }),
            T(new[] { "zandvoort" }, null, new[] { C(.04, "Tarzan"), C(.10, "Gerlach"), C(.17, "Hugenholtz"), C(.25, "Hunserug"),
                C(.30, "Slotemaker"), C(.38, "Scheivlak"), C(.50, "Mastersbocht"), C(.70, "Hans Ernst"), C(.85, "Kumho"), C(.95, "Luyendyk") }),
        };

        static P[] SimBuiltInFor(string trackKey)
        {
            if (string.IsNullOrEmpty(trackKey) || !trackKey.StartsWith("sim-", StringComparison.OrdinalIgnoreCase)) return null;
            string k = trackKey.ToLowerInvariant();
            foreach (var t in SimBuiltIn)
                if (t.Has.Any(h => k.Contains(h)) && !t.Not.Any(n => k.Contains(n))) return t.Names;
            return null;
        }

        static string FilePath(string trackDir)
        {
            string safe = trackDir;
            foreach (var c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            return Path.Combine(Controller.DataRoot, "tracks", safe, "corner_names.json");
        }

        static P[] BuiltInFor(string trackDir)
        {
            if (string.IsNullOrEmpty(trackDir)) return null;
            if (trackDir.StartsWith("sim-", StringComparison.OrdinalIgnoreCase)) return SimBuiltInFor(trackDir);   // LMU / AC
            P[] exact;
            if (BuiltIn.TryGetValue(trackDir, out exact)) return exact;
            var key = BuiltIn.Keys.Where(k => trackDir.StartsWith(k, StringComparison.OrdinalIgnoreCase)).OrderByDescending(k => k.Length).FirstOrDefault();
            return key == null ? null : BuiltIn[key];
        }

        public static bool HasBuiltIn(string trackDir) { return BuiltInFor(trackDir) != null; }

        static List<CornerName> LoadUser(string trackDir)
        {
            try
            {
                string f = FilePath(trackDir);
                if (File.Exists(f)) return new JavaScriptSerializer().Deserialize<List<CornerName>>(File.ReadAllText(f)) ?? new List<CornerName>();
            }
            catch { }
            return new List<CornerName>();
        }

        /// Sets CustomName on each corner: built-in names (aligned in order), then your own names on top.
        public static void Apply(IList<Corner> corners, string trackDir, double lengthM)
        {
            foreach (var c in corners) c.CustomName = "";
            var bi = BuiltInFor(trackDir);
            if (bi != null && corners.Count > 0) AlignBuiltIn(corners, bi, lengthM);
            foreach (var u in LoadUser(trackDir))
            {
                var best = corners.OrderBy(c => Math.Abs(c.ApexPct * lengthM - u.M)).FirstOrDefault();
                if (best != null && Math.Abs(best.ApexPct * lengthM - u.M) < UserMatchM) best.CustomName = u.Name ?? "";
            }
        }

        static double Wrap(double d) { d = d % 1.0; if (d > 0.5) d -= 1; if (d < -0.5) d += 1; return d; }

        /// Order-preserving alignment of detected apexes to named apexes, trying S/F shifts of up to ±6% of the lap.
        static void AlignBuiltIn(IList<Corner> corners, P[] names, double lengthM)
        {
            var a = corners.Select(c => c.ApexPct).ToArray();
            int n = a.Length, m = names.Length;
            double tol = Math.Max(0.02, Math.Min(0.035, 200.0 / Math.Max(1000, lengthM)));   // ~200 m, 2–3.5% of the lap
            double skip = tol;
            double bestCost = double.MaxValue; int[] bestMap = null;
            for (double shift = -0.06; shift <= 0.0601; shift += 0.0025)
            {
                // dp[i,j] = min cost aligning first i corners with first j names
                var dp = new double[n + 1, m + 1];
                var mv = new byte[n + 1, m + 1];    // 1 = match, 2 = skip corner, 3 = skip name
                for (int i = 0; i <= n; i++) for (int j = 0; j <= m; j++)
                {
                    if (i == 0 && j == 0) continue;
                    double best = double.MaxValue; byte how = 0;
                    if (i > 0 && j > 0)
                    {
                        double d = Math.Abs(Wrap(a[i - 1] - (names[j - 1].F + shift)));
                        if (d < tol && dp[i - 1, j - 1] + d < best) { best = dp[i - 1, j - 1] + d; how = 1; }
                    }
                    if (i > 0 && dp[i - 1, j] + skip < best) { best = dp[i - 1, j] + skip; how = 2; }
                    if (j > 0 && dp[i, j - 1] + skip * 0.6 < best) { best = dp[i, j - 1] + skip * 0.6; how = 3; }
                    dp[i, j] = best; mv[i, j] = how;
                }
                if (dp[n, m] < bestCost)
                {
                    bestCost = dp[n, m];
                    bestMap = new int[n];
                    for (int k = 0; k < n; k++) bestMap[k] = -1;
                    int ii = n, jj = m;
                    while (ii > 0 || jj > 0)
                    {
                        byte h = mv[ii, jj];
                        if (h == 1) { bestMap[ii - 1] = jj - 1; ii--; jj--; }
                        else if (h == 2) ii--;
                        else jj--;
                    }
                }
            }
            if (bestMap == null) return;
            // require a sensible number of matches before trusting the alignment
            int matched = bestMap.Count(x => x >= 0);
            if (matched < Math.Min(3, n)) return;
            for (int k = 0; k < n; k++) if (bestMap[k] >= 0) corners[k].CustomName = names[bestMap[k]].N;
        }

        /// Saves your name for a corner (empty = remove name, also hides a built-in name there).
        public static void Rename(Corner c, string trackDir, double lengthM, string name)
        {
            name = (name ?? "").Trim();
            double m = c.ApexPct * lengthM;
            var user = LoadUser(trackDir);
            user.RemoveAll(x => Math.Abs(x.M - m) < UserMatchM);
            user.Add(new CornerName { M = Math.Round(m), Name = name });
            string f = FilePath(trackDir);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            File.WriteAllText(f, new JavaScriptSerializer().Serialize(user));
            c.CustomName = name;
        }
    }
}
