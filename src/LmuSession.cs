// LMU practice session setup through LMU's own local menu API: the same calls LMU's menu makes, on 127.0.0.1 only.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset, MIT licence, by Kyraws):
//   LmuApiRoutes.cs     - the routes are recovered from the installed menu bundle (Bin\UI.zip) without running it,
//                         and the port from Settings.JSON ("WebUI port"); anything unexpected refuses instead of guessing.
//   LmuSessionClient.cs - read the setup, change it (relative steps, presets), start the session from a generated save.
// Its gates are kept: settings are only written at LMU's single-player main menu, every write is read back,
// and a failed write is never retried on its own.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class LmuSessionRefused : Exception { public LmuSessionRefused(string m) : base(m) { } }

    /// LMU's menu routes, recovered from the named helpers in the installed menu bundle.
    public class LmuApiRoutes
    {
        class Spec { public string Logical, Helper, Call, Payload; public string[] Dynamic; public bool Optional; }
        static Spec S(string logical, string helper, string call, string payload, string[] dyn = null, bool optional = false)
        { return new Spec { Logical = logical, Helper = helper, Call = call, Payload = payload, Dynamic = dyn ?? new string[0], Optional = optional }; }

        static readonly Spec[] Specs =
        {
            S("/navigation/state", "getState", "getJson", "config"),
            S("/navigation/action/NAV_TO_MAIN_MENU", "navToMainMenu", "postJson", "null"),
            S("/navigation/action/NAV_BACK_TO_EVENT", "navBackToEvent", "postJson", "null"),
            // the menu's Quit > Exit to Desktop; only for restarting LMU without anti-cheat, so a menu without it just can't do that
            S("/navigation/action/NAV_EXIT", "exitGame", "postJson", "null", null, true),
            S("/rest/garage/UIScreen/SessionSetup", "getSessionSetup", "getJson", ""),
            S("/rest/sessions", "getSessionSettings", "getJson", ""),
            S("/rest/sessions/amount", "getSessionAmounts", "getJson", ""),
            S("/rest/sessions/weather", "getWeatherSettings", "getJson", ""),
            S("/rest/options/settings", "getSettings", "getJson", "", null, true),
            S("/rest/sessions/getAllVehicles", "getAllVehicles", "getJson", ""),
            // the track catalog is read with GET on the same resource the selection posts to (as Inactive Reset does)
            S("/rest/race/track", "postTrack", "postText", "id2"),
            S("/rest/sessions/settings", "postSessionSetting", "postJsonAndGetJson", "{sessionSetting,value:stepValue}"),
            S("/rest/sessions/{session}/sessions", "postSessionAmount", "postJson", "amount", new[] { "sessionType.toLowerCase()" }),
            S("/rest/garage/SetCurrentVehicle", "postCar", "postText", "JSON.stringify(body2)"),
            S("/rest/sessions/Championship/getGrid", "getGrid", "postJsonAndGetJson", "saveJson"),
            S("/rest/garage/refreshsetups", "refreshSetups", "postJson", "null"),
            S("/rest/sessions/SessionPresets/requestPreset", "requestPreset", "postJson", "null"),
            S("/rest/sessions/SessionPresets/applyPreset", "applyPreset", "postJson", "preset"),
            S("/rest/sessions/SaveLoad/generateSaveFileFromSessionPreset", "generateSaveFileFromSessionPreset", "postJson", "preset"),
            S("/rest/sessions/SaveLoad/loadGame", "loadSaveFile", "postJson", "saveJson"),
            S("/rest/sessions/GetGameState", "getSessionGameState", "getJson", ""),
        };
        // helpers and constants LMU 1.5 imports from its shared module
        static readonly string[] SharedHelpers = { "getSettings" };
        static readonly string[] SharedConstants = { "restServiceUrl" };
        const int BundleLimit = 16 * 1024 * 1024;

        readonly Dictionary<string, string> _routes;
        public int Port { get; private set; }
        public string Digest { get; private set; }
        static readonly object Gate = new object();
        static LmuApiRoutes _last;

        LmuApiRoutes(Dictionary<string, string> routes, int port, string digest) { _routes = routes; Port = port; Digest = digest; }

        public bool Has(string logical) { return _routes.ContainsKey(logical); }
        public IEnumerable<KeyValuePair<string, string>> All { get { return _routes; } }

        public static LmuApiRoutes LoadInstalled()
        {
            string root = LmuReset.GameDir();
            if (root == null) throw Refuse("Le Mans Ultimate wasn't found in your Steam libraries");
            return Load(root);
        }

        public static LmuApiRoutes Load(string root)
        {
            try
            {
                string source, shared = null;
                using (var zip = new ZipArchive(File.OpenRead(Path.Combine(root, "Bin", "UI.zip")), ZipArchiveMode.Read))
                {
                    // LMU 1.5 packages the driver-label overlay next to the main menu
                    var entries = zip.Entries.Where(e => Regex.IsMatch(e.FullName.Replace('\\', '/'), @"^start/assets/app-(?!driverlabels-)[^/]+\.js$", RegexOptions.CultureInvariant)).ToArray();
                    if (entries.Length != 1) throw Refuse("the main menu bundle is missing or ambiguous");
                    source = ReadBundle(entries[0]);
                    var imp = SharedImport(source);
                    if (imp != null)
                    {
                        string name = "start/assets/" + imp.Groups["file"].Value;
                        var mods = zip.Entries.Where(e => e.FullName.Replace('\\', '/') == name).ToArray();
                        if (mods.Length != 1) throw Refuse("the imported menu module is missing or ambiguous");
                        shared = ReadBundle(mods[0]);
                    }
                }
                return Parse(source, WebUiPort(root), shared);
            }
            catch (Exception ex)
            {
                if (ex is LmuSessionRefused) throw;
                throw Refuse(ex.Message);
            }
        }

        /// The "WebUI port" from LMU's Settings.JSON: exactly one, in the user range.
        public static int WebUiPort(string root)
        {
            var settings = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(Path.Combine(root, "UserData", "player", "Settings.JSON"))) as Dictionary<string, object>;
            if (settings == null) throw Refuse("LMU's Settings.JSON isn't an object");
            var ports = new List<object>();
            foreach (var section in settings.Values.OfType<Dictionary<string, object>>())
            { object v; if (section.TryGetValue("WebUI port", out v)) ports.Add(v); }
            int port;
            if (ports.Count != 1 || !(ports[0] is int) || (port = (int)ports[0]) < 1025 || port > 65535) throw Refuse("the WebUI port is missing or invalid");
            return port;
        }

        static string ReadBundle(ZipArchiveEntry entry)
        {
            if (entry.Length <= 0 || entry.Length > BundleLimit) throw Refuse("the menu bundle is empty or too large");
            using (var input = entry.Open()) using (var output = new MemoryStream())
            {
                var buffer = new byte[8192]; int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + n > BundleLimit) throw Refuse("the menu bundle is too large");
                    output.Write(buffer, 0, n);
                }
                return new UTF8Encoding(false, true).GetString(output.ToArray());
            }
        }

        static Match SharedImport(string source)
        {
            var m = Regex.Matches(source, "(?m)^import\\s*\\{(?<bindings>[^{};]*)\\}\\s*from\\s*\"\\./(?<file>main-[A-Za-z0-9_-]+\\.js)\";");
            if (m.Count > 1) throw Refuse("ambiguous shared menu import");
            return m.Count == 1 ? m[0] : null;
        }

        /// The shared module's export binding must be the one the menu imports under the same name.
        static void CheckSharedBinding(string source, string shared, string local)
        {
            var imp = SharedImport(source);
            if (imp == null) throw Refuse("missing shared menu import");
            var exports = Regex.Matches(shared, @"(?m)^export\s*\{(?<bindings>[^{};]*)\}\s*;");
            if (exports.Count != 1) throw Refuse("missing or ambiguous shared menu exports");
            string id = @"([\w$]+)", name = Regex.Escape(local);
            var a = Regex.Matches(imp.Groups["bindings"].Value, @"(?:^|,)\s*" + id + @"\s+as\s+" + name + @"\s*(?=,|$)");
            var b = Regex.Matches(exports[0].Groups["bindings"].Value, @"(?:^|,)\s*" + name + @"\s+as\s+" + id + @"\s*(?=,|$)");
            if (a.Count != 1 || b.Count != 1 || a[0].Groups[1].Value != b[0].Groups[1].Value) throw Refuse("changed " + local + " import binding");
        }

        class Ctx { public string Text; public Ctx Imports; }

        public static LmuApiRoutes Parse(string source, int port = 6397, string shared = null)
        {
            if (port < 1025 || port > 65535) throw Refuse("invalid WebUI port");
            if (source.Length > BundleLimit || (shared != null && shared.Length > BundleLimit)) throw Refuse("the menu source is too large");
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(shared == null ? source : source.Length + ":" + source + shared))).Replace("-", "");
            lock (Gate)
            {
                if (_last != null && _last.Digest == digest && _last.Port == port) return _last;
                Ctx sharedCtx = null;
                if (shared != null)
                {
                    foreach (var n in SharedConstants.Concat(SharedHelpers)) if (n != "getSettings" || Regex.IsMatch(shared, @"(?<![\w$.])function\s+getSettings\s*\(")) CheckSharedBinding(source, shared, n);
                    sharedCtx = new Ctx { Text = shared };
                }
                var app = new Ctx { Text = source, Imports = sharedCtx };
                var routes = new Dictionary<string, string>();
                foreach (var spec in Specs)
                {
                    var ctx = sharedCtx != null && SharedHelpers.Contains(spec.Helper) ? sharedCtx : app;
                    var bodies = Regex.Matches(ctx.Text, @"(?<![\w$.])function\s+" + Regex.Escape(spec.Helper) + @"\s*\(");
                    if (bodies.Count == 0 && spec.Optional) continue;
                    if (bodies.Count != 1) throw Refuse("missing or ambiguous " + spec.Helper + " helper");
                    string body = FunctionBody(ctx.Text, bodies[0]);
                    var calls = Regex.Matches(body, @"(?<![\w$.])" + spec.Call + @"\s*\(");
                    if (calls.Count != 1) throw Refuse("changed " + spec.Helper + " request contract");
                    int open = calls[0].Index + calls[0].Length - 1;
                    var args = SplitTop(body.Substring(open + 1, MatchClose(body, open) - open - 1), ',');
                    if (args.Count > 0 && args[args.Count - 1].Trim().Length == 0) args.RemoveAt(args.Count - 1);
                    if (args.Count == 0) throw Refuse("unsupported " + spec.Helper + " call");
                    string payload = args.Count > 1 ? Regex.Replace(args[1], @"\s+", "") : "";
                    if (args.Count > 2 || payload != spec.Payload) throw Refuse("changed " + spec.Helper + " request contract");
                    var placeholders = Regex.Matches(spec.Logical, @"\{(\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
                    var dyn = new Dictionary<string, string>();
                    for (int i = 0; i < spec.Dynamic.Length && i < placeholders.Length; i++) dyn[spec.Dynamic[i]] = "{" + placeholders[i] + "}";
                    string path = Evaluate(args[0], ctx, body, dyn, 0).TrimEnd('/');
                    if (!Regex.IsMatch(path, @"^/(?:[A-Za-z0-9_-]+|\{\w+\})(?:/(?:[A-Za-z0-9_-]+|\{\w+\}))*$")) throw Refuse("unsupported " + spec.Helper + " route");
                    var got = Regex.Matches(path, @"\{(\w+)\}").Cast<Match>().Select(m => m.Groups[1].Value).OrderBy(x => x, StringComparer.Ordinal);
                    if (!got.SequenceEqual(placeholders.OrderBy(x => x, StringComparer.Ordinal))) throw Refuse("changed " + spec.Helper + " route parameters");
                    if (spec.Helper == "postCar") CheckCarPayload(body);
                    routes.Add(spec.Logical, path);
                }
                // distinct operations must never collapse onto one endpoint
                if (routes.Values.Distinct().Count() != routes.Count) throw Refuse("conflicting recovered routes");
                return _last = new LmuApiRoutes(routes, port, digest);
            }
        }

        static void CheckCarPayload(string body)
        {
            var m = Regex.Matches(body, @"(?<![\w$.])const\s+body2\s*=\s*\{");
            if (m.Count != 1) throw Refuse("changed vehicle selection payload");
            int open = m[0].Index + m[0].Length - 1;
            var props = SplitTop(body.Substring(open + 1, MatchClose(body, open) - open - 1), ',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            var keys = props.Select(p => { int c = p.IndexOf(':'); return (c < 0 ? p : p.Substring(0, c)).Trim(); }).OrderBy(x => x, StringComparer.Ordinal);
            if (!keys.SequenceEqual(new[] { "id", "paintBlobID", "teamName", "vehicleNumber" }) || !props.Any(p => Regex.Replace(p, @"\s+", "") == "id:id2"))
                throw Refuse("changed vehicle selection payload");
        }

        /// The URL for one of the known operations, with its parameters escaped.
        public string Resolve(string method, string logical)
        {
            foreach (var spec in Specs)
            {
                var match = Regex.Match(logical, "^" + Regex.Replace(spec.Logical, @"\{(\w+)\}", "(?<$1>[^/]+)") + "$", RegexOptions.CultureInvariant);
                if (!match.Success) continue;
                string expected = spec.Call == "getJson" ? "GET" : "POST";
                if (method != expected && !(spec.Helper == "postTrack" && method == "GET")) throw Refuse("unexpected request method");
                string recovered;
                if (!_routes.TryGetValue(spec.Logical, out recovered)) throw Refuse("this LMU menu doesn't offer " + spec.Logical);
                string path = Regex.Replace(recovered, @"\{(\w+)\}", m =>
                {
                    string v = match.Groups[m.Groups[1].Value].Value;
                    if (v == "." || v == "..") throw Refuse("invalid route parameter");
                    return Uri.EscapeDataString(v);
                });
                return "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture) + path;
            }
            throw Refuse("unknown operation " + logical);
        }

        // ---------------- a bounded reader for the helper shapes (not a JavaScript interpreter) ----------------

        static string FunctionBody(string text, Match fn)
        {
            int p = fn.Index + fn.Length - 1, pe = MatchClose(text, p);
            int b = pe + 1;
            while (b < text.Length && char.IsWhiteSpace(text[b])) b++;
            if (b >= text.Length || text[b] != '{') throw Refuse("unsupported helper shape");
            return text.Substring(b + 1, MatchClose(text, b) - b - 1);
        }

        /// Index of the bracket closing the one at text[i], skipping strings, templates and comments.
        static int MatchClose(string text, int i)
        {
            int depth = 0;
            for (int j = i; j < text.Length; j++)
            {
                char c = text[j];
                if (c == '\'' || c == '"' || c == '`') { j = SkipQuoted(text, j, 0) - 1; continue; }
                if (c == '/' && j + 1 < text.Length && text[j + 1] == '/') { while (j < text.Length && text[j] != '\n') j++; continue; }
                if (c == '/' && j + 1 < text.Length && text[j + 1] == '*') { int e = text.IndexOf("*/", j + 2, StringComparison.Ordinal); if (e < 0) throw Refuse("unterminated comment"); j = e + 1; continue; }
                if (c == '(' || c == '{' || c == '[') depth++;
                else if (c == ')' || c == '}' || c == ']') { if (--depth == 0) return j; if (depth < 0) break; }
            }
            throw Refuse("incomplete helper expression");
        }

        /// Index just after the string or template starting at text[i].
        static int SkipQuoted(string text, int i, int nesting)
        {
            if (nesting > 64) throw Refuse("template nesting exceeds its limit");
            char q = text[i];
            for (int j = i + 1; j < text.Length; j++)
            {
                if (text[j] == '\\') { j++; continue; }
                if (text[j] == q) return j + 1;
                if (q == '`' && text[j] == '$' && j + 1 < text.Length && text[j + 1] == '{') j = MatchClose(text, j + 1);
            }
            throw Refuse("unterminated string");
        }

        static List<string> SplitTop(string text, char sep)
        {
            var parts = new List<string>(); int start = 0, depth = 0;
            for (int j = 0; j < text.Length; j++)
            {
                char c = text[j];
                if (c == '\'' || c == '"' || c == '`') { j = SkipQuoted(text, j, 0) - 1; continue; }
                if (c == '(' || c == '{' || c == '[') depth++;
                else if (c == ')' || c == '}' || c == ']') depth--;
                else if (c == sep && depth == 0) { parts.Add(text.Substring(start, j - start)); start = j + 1; }
            }
            parts.Add(text.Substring(start));
            return parts;
        }

        static List<string> Declarations(string text, string name)
        {
            var list = new List<string>();
            foreach (Match m in Regex.Matches(text, @"(?<![\w$.])(?:const|let|var)\s+" + Regex.Escape(name) + @"\s*=(?!=)"))
            {
                int start = m.Index + m.Length, depth = 0, j = start;
                for (; j < text.Length && j - start < 2000; j++)
                {
                    char c = text[j];
                    if (c == '\'' || c == '"' || c == '`') { j = SkipQuoted(text, j, 0) - 1; continue; }
                    if (c == '(' || c == '{' || c == '[') depth++;
                    else if (c == ')' || c == '}' || c == ']') depth--;
                    else if (c == ';' && depth == 0) break;
                }
                if (j >= text.Length || text[j] != ';') throw Refuse("unsupported " + name + " declaration");
                list.Add(text.Substring(start, j - start));
            }
            return list;
        }

        static string Evaluate(string expr, Ctx ctx, string locals, Dictionary<string, string> dyn, int depth)
        {
            if (depth > 12) throw Refuse("URL expression is too deep");
            expr = expr.Trim();
            string flat = Regex.Replace(expr, @"\s+", ""), ph;
            if (dyn.TryGetValue(flat, out ph)) return ph;
            var plus = SplitTop(expr, '+');
            if (plus.Count > 1) return string.Concat(plus.Select(p => Evaluate(p, ctx, locals, dyn, depth + 1)));
            if (expr.Length >= 2 && (expr[0] == '\'' || expr[0] == '"' || expr[0] == '`') && SkipQuoted(expr, 0, 0) == expr.Length)
            {
                string inner = expr.Substring(1, expr.Length - 2);
                if (inner.IndexOf('\\') >= 0) throw Refuse("escaped URL expressions are unsupported");
                if (expr[0] != '`') return inner;
                var sb = new StringBuilder();
                for (int i = 0; i < inner.Length;)
                {
                    if (inner[i] == '$' && i + 1 < inner.Length && inner[i + 1] == '{')
                    {
                        int end = MatchClose(inner, i + 1);
                        sb.Append(Evaluate(inner.Substring(i + 2, end - i - 2), ctx, locals, dyn, depth + 1));
                        i = end + 1;
                    }
                    else sb.Append(inner[i++]);
                }
                return sb.ToString();
            }
            if (!Regex.IsMatch(expr, @"^[A-Za-z_$][\w$]*$")) throw Refuse("unsupported URL expression");
            var local = locals != null ? Declarations(locals, expr) : new List<string>();
            if (local.Count > 1) throw Refuse("ambiguous " + expr + " declaration");
            if (local.Count == 1) return Evaluate(local[0], ctx, locals, dyn, depth + 1);
            var global = Declarations(ctx.Text, expr);
            if (global.Count > 1) throw Refuse("ambiguous " + expr + " declaration");
            if (global.Count == 1) return Evaluate(global[0], ctx, null, dyn, depth + 1);
            if (ctx.Imports != null && SharedConstants.Contains(expr))
            {
                var imported = Declarations(ctx.Imports.Text, expr);
                if (imported.Count == 1) return Evaluate(imported[0], ctx.Imports, null, dyn, depth + 1);
            }
            throw Refuse("missing " + expr + " declaration");
        }

        static LmuSessionRefused Refuse(string detail)
        { return new LmuSessionRefused("LMU menu routes: " + detail + ". This LMU version needs an updated GhostCoach."); }
    }

    /// What the practice setup should be (the card's draft).
    public class LmuSessionPlan
    {
        public string CarId, TrackId;
        public int PracticeMinutes;
        public int StartTime = -1;          // minutes after midnight; -1 track default, -2 random daytime, -3 random
        public int Weather = -1;            // SESSSET_weather: 0 track default, 1 sunny, 2 cloudy, 3 rainy (4 scripted, left alone)
        public bool PracticeOnly = true;
        public int Opponents, AiStrength;
        public List<string> Classes = new List<string>();
        public bool FullGrid;
    }

    /// LMU's setup as last read: Setup holds selection, settings, amounts, weather and assists.
    public class LmuSessionState
    {
        public Dictionary<string, object> Setup;
        public object[] Cars, Tracks;
        public string Menu;                 // null at the single-player main menu, otherwise why not
        public DateTime Read;
        public bool Remembered;             // from GhostCoach's files (LmuSessionStore), not read from LMU just now
    }

    /// What the card needs without LMU running: the cars, tracks and setup as last read, and the form as last left.
    /// Only for showing the form: starting always reads LMU again first.
    public static class LmuSessionStore
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
        static string Lists(string dir) { return Path.Combine(dir, "lmu_session_lists.json"); }
        static string PlanFile(string dir) { return Path.Combine(dir, "lmu_session_plan.json"); }

        static Dictionary<string, object> Pick(object o, params string[] keys)
        {
            var d = new Dictionary<string, object>();
            foreach (var k in keys) { var v = LmuSession.At(o, k); if (v != null) d[k] = v; }
            return d;
        }

        public static void Save(string dir, LmuSessionState s)
        {
            var sel = LmuSession.At(s.Setup, "selection"); var settings = new Dictionary<string, object>();
            foreach (var k in new[] { LmuSession.PracticeLength, LmuSession.StartKey, LmuSession.WeatherKey, LmuSession.OpponentsKey, LmuSession.StrengthKey })
                settings[k] = Pick(LmuSession.At(LmuSession.At(s.Setup, "settings"), k), "currentValue");
            var pick = Pick(sel, "fullGrid", "classesSelection");
            pick["selectedCar"] = Pick(LmuSession.At(sel, "selectedCar"), "id"); pick["trackInfo"] = Pick(LmuSession.At(sel, "trackInfo"), "id");
            Write(Lists(dir), new Dictionary<string, object>
            {
                { "read", s.Read.ToString("o", CultureInfo.InvariantCulture) },
                { "setup", new Dictionary<string, object> { { "selection", pick }, { "settings", settings }, { "amounts", LmuSession.At(s.Setup, "amounts") } } },
                { "cars", s.Cars.Select(c => (object)Pick(c, "id", "desc", "fullPathTree", "isOwned")).ToArray() },
                { "tracks", s.Tracks.Select(t =>
                    {
                        var d = Pick(t, "id", "type", "owned", "name", "shortName", "trackName", "sceneDesc");
                        d["displayProperties"] = Pick(LmuSession.At(t, "displayProperties"), "name");
                        return (object)d;
                    }).ToArray() },
            });
        }

        /// The last read setup, or null when there's none (or the file is damaged: the next read replaces it).
        public static LmuSessionState Load(string dir)
        {
            try
            {
                if (!File.Exists(Lists(dir))) return null;
                var d = Json.DeserializeObject(File.ReadAllText(Lists(dir))) as Dictionary<string, object>;
                var s = new LmuSessionState { Setup = LmuSession.At(d, "setup") as Dictionary<string, object>, Cars = LmuSession.At(d, "cars") as object[], Tracks = LmuSession.At(d, "tracks") as object[],
                    Menu = "Not read from LMU yet.", Remembered = true };
                DateTime at; if (DateTime.TryParse(LmuSession.Str(d, "read"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at)) s.Read = at;
                return s.Setup == null || s.Cars == null || s.Tracks == null || s.Cars.Length == 0 || s.Tracks.Length == 0 ? null : s;
            }
            catch (Exception) { return null; }
        }

        public static void SavePlan(string dir, LmuSessionPlan p) { Write(PlanFile(dir), p); }
        public static LmuSessionPlan LoadPlan(string dir)
        {
            try
            {
                var p = File.Exists(PlanFile(dir)) ? Json.Deserialize<LmuSessionPlan>(File.ReadAllText(PlanFile(dir))) : null;
                if (p != null && p.Classes == null) p.Classes = new List<string>();
                return p;
            }
            catch (Exception) { return null; }
        }

        static void Write(string file, object o)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, Json.Serialize(o));
        }
    }

    /// Tells when LMU's start screen ("Press any button") has been passed, from LMU's own log: its home page asks raceos.gg for the
    /// subscription as it opens, and LMU logs that request (seen once per start in every LMU 1.5 log checked). The menu calls can't tell:
    /// they already say "main menu" behind the start screen. When the line never comes, the caller goes on after a while.
    public class LmuStartScreen
    {
        readonly string _dir; readonly HashSet<string> _old; readonly string _oldId;

        /// Make it before LMU starts: only logs of the new start count.
        public LmuStartScreen(string logDir)
        {
            _dir = logDir;
            _old = new HashSet<string>(Logs(), StringComparer.OrdinalIgnoreCase);
            _oldId = LogId(ReadShared(Path.Combine(_dir, "trace.txt")));
        }

        public static LmuStartScreen Now() { string root = LmuReset.GameDir(); return new LmuStartScreen(Path.Combine(root ?? "", "UserData", "Log")); }

        string[] Logs() { try { return Directory.GetFiles(_dir, "trace_*.txt"); } catch (Exception) { return new string[0]; } }

        public bool Passed()
        {
            foreach (var f in Logs()) if (!_old.Contains(f) && HomeOpened(ReadShared(f))) return true;
            string t = ReadShared(Path.Combine(_dir, "trace.txt"));
            return LogId(t) != null && LogId(t) != _oldId && HomeOpened(t);
        }

        static bool HomeOpened(string log) { return log.IndexOf("/api/v1/subscription", StringComparison.Ordinal) >= 0; }
        static string LogId(string log) { var m = Regex.Match(log, @"LogGUID=\{([0-9A-Fa-f-]+)\}"); return m.Success ? m.Groups[1].Value : null; }

        /// The first 2 MB (the start of a run), while LMU has the file open.
        static string ReadShared(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[(int)Math.Min(fs.Length, 2 * 1024 * 1024)]; int n = 0, k;
                    while (n < b.Length && (k = fs.Read(b, n, b.Length - n)) > 0) n += k;
                    return Encoding.UTF8.GetString(b, 0, n);
                }
            }
            catch (Exception) { return ""; }
        }
    }

    /// LMU's local menu API, used the way its own menu uses it.
    public class LmuSession
    {
        public const string PracticeLength = "SESSSET_Practice_Length", StartKey = "SESSSET_practice1_starting_time", WeatherKey = "SESSSET_weather",
            OpponentsKey = "SESSSET_Num_Opponents", StrengthKey = "SESSSET_AI_Strength";
        public static readonly string[] SessionTypes = { "PRACTICE", "QUALIFY", "WARMUP", "RACE" };
        public static readonly string[] WeatherNames = { "Track default", "Sunny", "Cloudy", "Rainy", "Scripted" };
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };

        readonly Func<LmuApiRoutes> _load;
        LmuApiRoutes _r;
        public LmuSession() : this(LmuApiRoutes.LoadInstalled) { }
        public LmuSession(Func<LmuApiRoutes> load) { _load = load; }

        /// Each operation recovers the routes once from the installed menu (re-parsed only when the bundle or port changed).
        void Begin() { _r = _load(); }

        // ---------------- reading ----------------

        public LmuSessionState Read()
        {
            Begin();
            var s = new LmuSessionState { Setup = Setup(), Read = DateTime.Now };
            s.Cars = Arr(Get("/rest/sessions/getAllVehicles"), "car catalog");
            s.Tracks = Arr(Get("/rest/race/track"), "track catalog");
            s.Menu = MenuProblem(Nav());
            return s;
        }

        /// Null when LMU sits at its single-player main menu (where setup may change), otherwise what it's doing.
        public string MenuNow() { Begin(); return MenuProblem(Nav()); }

        Dictionary<string, object> Nav() { return Obj(Get("/navigation/state"), "navigation state"); }

        const string SessionLoaded = "A session is loaded in LMU.";
        static string MenuProblem(Dictionary<string, object> nav)
        {
            var state = Obj(At(nav, "state"), "navigation state");
            if (Str(state, "settingMode") != "SETTING_GRANDPRIX") return "LMU isn't in single-player mode.";
            if (Truthy(At(At(nav, "loadingStatus"), "loading"))) return "LMU is loading.";
            if (Str(state, "gameState") != "GSTATE_SETUP") return SessionLoaded;
            if (Str(state, "navigationState") != "NAV_MAIN_MENU") return "LMU isn't at its main menu.";
            return null;
        }

        void RequireMenu()
        {
            string p = MenuProblem(Nav());
            if (p != null) throw new LmuSessionRefused(p + " Go back to LMU's single-player main menu before changing the session.");
        }

        Dictionary<string, object> Setup()
        {
            var d = new Dictionary<string, object>();
            d["selection"] = Obj(Get("/rest/garage/UIScreen/SessionSetup"), "session setup");
            d["settings"] = Obj(Get("/rest/sessions"), "session settings");
            d["amounts"] = Obj(Get("/rest/sessions/amount"), "session amounts");
            d["weather"] = Get("/rest/sessions/weather");
            var assists = new Dictionary<string, object>();
            if (_r.Has("/rest/options/settings"))
                foreach (var kv in Obj(Get("/rest/options/settings"), "options"))
                    if (kv.Key.StartsWith("DRIVEAIDS_", StringComparison.Ordinal)) assists[kv.Key] = kv.Value;
            d["assists"] = assists;
            return d;
        }

        // ---------------- values in a setup ----------------

        public static double? SettingValue(LmuSessionState s, string key) { return Num(At(At(s.Setup, "settings"), key), "currentValue"); }
        public static string SettingText(LmuSessionState s, string key) { return Str(At(At(s.Setup, "settings"), key) as Dictionary<string, object>, "stringValue"); }
        public static int Amount(LmuSessionState s, string session) { var v = ToNum(At(At(s.Setup, "amounts"), session)); return v.HasValue ? (int)v.Value : 0; }
        public static string CarId(LmuSessionState s) { return Str(At(At(s.Setup, "selection"), "selectedCar") as Dictionary<string, object>, "id"); }
        public static string TrackId(LmuSessionState s) { return Str(At(At(s.Setup, "selection"), "trackInfo") as Dictionary<string, object>, "id"); }
        public static bool FullGrid(LmuSessionState s) { return Truthy(At(At(s.Setup, "selection"), "fullGrid")); }
        public static List<string> Classes(LmuSessionState s)
        {
            var a = At(At(s.Setup, "selection"), "classesSelection") as object[];
            return a == null ? new List<string>() : a.Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToList();
        }
        public static string[] CarParts(object car)
        {
            var p = (Str(car as Dictionary<string, object>, "fullPathTree") ?? "Other, Other, Other").Split(',').Select(x => x.Trim()).ToList();
            while (p.Count < 3) p.Add("Other");
            return p.ToArray();
        }
        /// The class name the grid filter uses ("Hypercar" is "Hyper" there).
        public static string CarClass(object car) { string c = CarParts(car)[1]; return c == "Hypercar" ? "Hyper" : c; }
        public static bool Owned(object item, string key) { return Truthy(At(item, key)); }

        /// The plan matching what LMU shows now.
        public static LmuSessionPlan PlanOf(LmuSessionState s)
        {
            return new LmuSessionPlan
            {
                CarId = CarId(s), TrackId = TrackId(s),
                PracticeMinutes = (int)(SettingValue(s, PracticeLength) ?? 0),
                StartTime = (int)(SettingValue(s, StartKey) ?? -1),
                Weather = (int)(SettingValue(s, WeatherKey) ?? -1),
                PracticeOnly = SessionTypes.Skip(1).All(t => Amount(s, t) == 0),
                Opponents = (int)(SettingValue(s, OpponentsKey) ?? 0),
                AiStrength = (int)(SettingValue(s, StrengthKey) ?? 0),
                Classes = Classes(s), FullGrid = FullGrid(s),
            };
        }

        /// What applying the plan would change, in order.
        public static List<string> Changes(LmuSessionPlan p, LmuSessionState s)
        {
            var c = new List<string>();
            if (p.TrackId != null && p.TrackId != TrackId(s)) c.Add("track");
            if (p.CarId != null && p.CarId != CarId(s)) c.Add("car");
            if (Amount(s, "PRACTICE") < 1 || p.PracticeOnly && SessionTypes.Skip(1).Any(t => Amount(s, t) > 0)) c.Add("sessions");
            if (p.PracticeMinutes != (int)(SettingValue(s, PracticeLength) ?? -1)) c.Add("practice length");
            if (p.StartTime != (int)(SettingValue(s, StartKey) ?? -99)) c.Add("start time");
            if (p.Weather >= 0 && p.Weather != (int)(SettingValue(s, WeatherKey) ?? -1)) c.Add("weather");
            if (p.Opponents != (int)(SettingValue(s, OpponentsKey) ?? -1)) c.Add("AI opponents");
            if (p.AiStrength != (int)(SettingValue(s, StrengthKey) ?? -1)) c.Add("AI strength");
            if (p.Opponents > 0 && (!SameSet(p.Classes, Classes(s)) || p.FullGrid != FullGrid(s))) c.Add("AI classes");
            return c;
        }

        static bool SameSet(List<string> a, List<string> b) { return a.Count == b.Count && !a.Except(b).Any(); }

        // ---------------- changing the setup (main menu only, each write read back) ----------------

        /// Writes the plan's changes one at a time; stops at the first one LMU doesn't confirm. Returns the new state.
        public LmuSessionState Apply(LmuSessionPlan p, LmuSessionState before, Action<string> progress, List<string> done)
        {
            Begin();
            RequireMenu();
            var s = new LmuSessionState { Setup = Setup(), Cars = before.Cars, Tracks = before.Tracks, Read = DateTime.Now };
            if (!SameSessionValues(before.Setup, s.Setup)) throw new LmuSessionRefused("LMU's setup changed since it was read. Press Read from LMU and check it before applying.");
            var todo = Changes(p, s);
            // a new track or car can make LMU reset a value that was right before: one more round for those
            for (int round = 0; round < 2 && todo.Count > 0; round++, todo = Changes(p, s))
            foreach (var what in todo)
            {
                progress("Setting the " + what + "...");
                switch (what)
                {
                    case "track": SetTrack(p.TrackId, s); break;
                    case "car": SetCar(p.CarId, s); break;
                    case "sessions":
                        if (Amount(s, "PRACTICE") < 1) SetAmount("PRACTICE", 1);
                        if (p.PracticeOnly) foreach (var t in SessionTypes.Skip(1)) if (Amount(s, t) > 0) SetAmount(t, 0);
                        break;
                    case "practice length": SetNumber(PracticeLength, p.PracticeMinutes, 0, 10000); break;
                    case "start time": SetStartTime(p.StartTime); break;
                    case "weather": SetNumber(WeatherKey, p.Weather, 0, 3); break;
                    case "AI opponents": SetNumber(OpponentsKey, p.Opponents, 0, 200); break;
                    case "AI strength": SetNumber(StrengthKey, p.AiStrength, 0, 200); break;
                    case "AI classes": SetGrid(p.Classes, p.FullGrid); break;
                }
                if (!done.Contains(what)) done.Add(what);
                s.Setup = Setup();
            }
            if (todo.Count > 0) throw new LmuSessionRefused("LMU didn't keep the " + string.Join(", ", todo) + " (another change may have reset it). Read from LMU and check.");
            s.Menu = MenuProblem(Nav());
            return s;
        }

        void SetTrack(string id, LmuSessionState s)
        {
            if (!Arr(Get("/rest/race/track"), "track catalog").Any(t => Str(t as Dictionary<string, object>, "id") == id && Owned(t, "owned")))
                throw new LmuSessionRefused("Choose an installed track that you own.");
            RequireMenu();
            Post("/rest/race/track", null, id);
            if (Str(At(Obj(Get("/rest/garage/UIScreen/SessionSetup"), "session setup"), "trackInfo") as Dictionary<string, object>, "id") != id)
                throw new LmuSessionRefused("LMU didn't confirm the track.");
        }

        void SetCar(string id, LmuSessionState s)
        {
            if (!Arr(Get("/rest/sessions/getAllVehicles"), "car catalog").Any(c => Str(c as Dictionary<string, object>, "id") == id && Owned(c, "isOwned")))
                throw new LmuSessionRefused("Choose an installed car that you own.");
            RequireMenu();
            Post("/rest/garage/SetCurrentVehicle", new Dictionary<string, object> { { "id", id } });
            if (Str(At(Obj(Get("/rest/garage/UIScreen/SessionSetup"), "session setup"), "selectedCar") as Dictionary<string, object>, "id") != id)
                throw new LmuSessionRefused("LMU didn't confirm the car.");
        }

        void SetAmount(string session, int amount)
        {
            RequireMenu();
            Post("/rest/sessions/" + session.ToLowerInvariant() + "/sessions", amount);
            var now = ToNum(At(Obj(Get("/rest/sessions/amount"), "session amounts"), session)) ?? -1;
            if (amount == 0 ? now != 0 : now < 1) throw new LmuSessionRefused("LMU didn't confirm " + session.ToLowerInvariant() + " " + (amount == 0 ? "off" : "on") + ".");
        }

        /// One relative write from the value read just before (LMU's own step semantics), then read back.
        void SetNumber(string key, int value, int min, int max)
        {
            if (value < min || value > max) throw new LmuSessionRefused(key + " must be " + min + " to " + max + ".");
            var setting = At(Obj(Get("/rest/sessions"), "session settings"), key) as Dictionary<string, object>;
            double? before = Num(setting, "currentValue");
            if (setting == null || !before.HasValue || before.Value != Math.Floor(before.Value)) throw new LmuSessionRefused("LMU doesn't offer " + key + ".");
            double? lo = Num(setting, "minValue"), hi = Num(setting, "maxValue");
            if (lo.HasValue && hi.HasValue && lo.Value < hi.Value && (value < lo.Value || value > hi.Value))
                throw new LmuSessionRefused(Label(key) + " must be " + lo.Value + " to " + hi.Value + " in LMU.");
            if (value == before.Value) return;
            RequireMenu();
            Post("/rest/sessions/settings", new Dictionary<string, object> { { "sessionSetting", key }, { "value", value - (int)before.Value } });
            double? after = Num(At(Obj(Get("/rest/sessions"), "session settings"), key), "currentValue");
            if (after != value) throw new LmuSessionRefused("LMU didn't confirm " + Label(key) + " " + value + " (it shows " + (after.HasValue ? after.Value.ToString(CultureInfo.InvariantCulture) : "nothing") + ").");
        }

        /// The clock moves one minute per step, so the start time goes through the preset, changing only that field.
        void SetStartTime(int minutes)
        {
            if (minutes < -3 || minutes > 1439) throw new LmuSessionRefused("The start time must be 00:00 to 23:59.");
            var preset = Preset();
            var cond = At(At(preset, "Player"), "Race Conditions") as Dictionary<string, object>;
            if (cond == null || !cond.ContainsKey("Practice1StartingTime")) throw new LmuSessionRefused("LMU doesn't offer the practice start time.");
            cond["Practice1StartingTime"] = minutes;
            RequireMenu();
            Post("/rest/sessions/SessionPresets/applyPreset", preset);
            double? after = Num(At(Obj(Get("/rest/sessions"), "session settings"), StartKey), "currentValue");
            if (after != minutes) throw new LmuSessionRefused("LMU didn't confirm the start time.");
        }

        void SetGrid(List<string> classes, bool fullGrid)
        {
            var available = new HashSet<string>(Arr(Get("/rest/sessions/getAllVehicles"), "car catalog").Select(CarClass));
            if (classes.Count == 0) throw new LmuSessionRefused("Choose at least one AI class.");
            if (classes.Any(c => !available.Contains(c))) throw new LmuSessionRefused("An AI class isn't available in LMU.");
            RequireMenu();
            var grid = GridFor(classes, fullGrid);
            var preset = Preset();
            preset["Grid"] = grid;
            RequireMenu();
            Post("/rest/sessions/SessionPresets/applyPreset", preset);
            if (!SameCars(At(Preset(), "Grid"), grid)) throw new LmuSessionRefused("LMU didn't confirm the AI grid.");
        }

        /// The AI grid LMU's menu builds for these classes (the same call its opponent page makes).
        object[] GridFor(List<string> classes, bool fullGrid)
        {
            var result = Obj(Post("/rest/sessions/Championship/getGrid", new Dictionary<string, object> { { "fullGrid", fullGrid }, { "Filter", classes.Cast<object>().ToArray() } }), "grid");
            var grid = At(result, "grid") as object[];
            if (grid == null) throw new LmuSessionRefused("LMU didn't return an AI grid.");
            return grid;
        }

        /// LMU keeps the last grid it built in its preset, which can be empty (or too short) when the AI classes were never
        /// changed: then the grid for the selected classes is fetched again, so Start doesn't depend on a visit to LMU's AI page.
        /// LMU takes the grid from the season last chosen in its menu (ELMS 2025 has 13 GT3 cars): when that's too few, cars of the
        /// same classes from LMU's other seasons are added.
        Dictionary<string, object> PresetWithGrid(Dictionary<string, object> setup)
        {
            var preset = Preset();
            double? count = Num(At(setup["settings"], OpponentsKey), "currentValue");
            string player = Str(At(At(setup, "selection"), "selectedCar") as Dictionary<string, object>, "id");
            if (!count.HasValue || count.Value <= 0 || player == null) return preset;
            var have = (At(preset, "Grid") as object[]) ?? new object[0];
            if (have.Count(c => !SameCar(c, player)) >= count.Value) return preset;
            var sel = At(setup, "selection");
            var classes = ((At(sel, "classesSelection") as object[]) ?? new object[0]).Select(c => Convert.ToString(c, CultureInfo.InvariantCulture)).ToList();
            if (classes.Count == 0) throw new LmuSessionRefused("Choose at least one AI class, or set 0 AI cars.");
            RequireMenu();
            bool full = Truthy(At(sel, "fullGrid"));
            var grid = GridFor(classes, full);
            if (grid.Count(c => !SameCar(c, player)) < count.Value)
                grid = TopUp(grid, Arr(Get("/rest/sessions/getAllVehicles"), "car catalog"), classes, player);
            preset["Grid"] = grid;
            return preset;
        }

        /// The grid, then the other owned cars of these classes: the season of the player's car first, then the newest ones. One per
        /// team, number and season: the catalog has the same car again for each livery ("Team WRT 2026 #32:LM", "#32:WEC").
        public static object[] TopUp(object[] grid, object[] cars, List<string> classes, string player)
        {
            Func<object, string> id = c => Str(c as Dictionary<string, object>, "id") ?? "";
            Func<object, string> entry = c => CarParts(c)[0] + "|" + (Str(c as Dictionary<string, object>, "desc") ?? id(c)).Split(':')[0].Trim();
            var taken = new HashSet<string>(cars.Where(c => SameCar(id(c), player) || grid.Any(g => SameCar(g, id(c)))).Select(entry));
            string season = cars.Where(c => SameCar(id(c), player)).Select(c => CarParts(c)[0]).FirstOrDefault();
            return grid.Concat(cars.Where(c => id(c) != "" && Owned(c, "isOwned") && classes.Contains(CarClass(c)))
                .OrderBy(c => CarParts(c)[0] == season ? 0 : 1).ThenByDescending(c => CarParts(c)[0].Split(' ').Last(), StringComparer.Ordinal)
                .Where(c => taken.Add(entry(c))).Select(c => (object)id(c))).ToArray();
        }

        /// LMU takes a car id in any case and gives it back in capitals ("23_25_Unit907820FF" comes back as "23_25_UNIT907820FF").
        static bool SameCar(object a, object b)
        {
            return string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture), Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        }
        static bool SameCars(object a, object b)
        {
            var x = a as object[]; var y = b as object[];
            return x != null && y != null && x.Length == y.Length && x.Zip(y, SameCar).All(s => s);
        }

        /// Where LMU's copy of a preset differs from the one sent (the first place), or null when it's the same.
        public static string PresetDifference(object got, object sent, string at = "")
        {
            var a = got as Dictionary<string, object>; var b = sent as Dictionary<string, object>;
            if (a == null || b == null) return Same(got, sent) ? null : at == "" ? "everything" : at;
            foreach (var k in a.Keys.Union(b.Keys))
            {
                string here = at == "" ? k : at + " > " + k;
                if (!a.ContainsKey(k) || !b.ContainsKey(k)) return here;
                string d = here == "Grid" ? (SameCars(a[k], b[k]) ? null : here) : PresetDifference(a[k], b[k], here);
                if (d != null) return d;
            }
            return null;
        }

        // ---------------- starting and leaving ----------------

        /// The whole way from any state: start LMU without anti-cheat when it isn't running (launch), or quit and restart it (restart),
        /// end a loaded session (after confirm), set the plan up and load it. plan null: LMU's own last setup.
        /// The returned state is null when LMU wasn't reached.
        public Tuple<LmuSessionState, string> StartPlan(LmuSessionPlan plan, bool launch, bool restart, Func<string, bool> confirm, Action<string> progress, CancellationToken cancel)
        {
            var none = Tuple.Create<LmuSessionState, string>(null, "Stopped. No session was loaded; LMU may still be starting.");
            LmuSessionState s;
            if (launch || restart)
            {
                var screen = LmuStartScreen.Now();
                s = LaunchOffline(restart, progress, cancel);
                if (s == null) return none;
                // the session also loads behind the start screen, but then LMU can end up showing its menu instead of the garage
                progress("LMU is up. Press any button at its start screen: the session loads right after (or by itself in 45 seconds).");
                WaitFor(screen.Passed, 45, cancel);
                if (!cancel.IsCancellationRequested) WaitFor(() => { try { return MenuNow() == null; } catch (LmuSessionRefused) { return false; } }, 30, cancel);
                if (cancel.IsCancellationRequested) return none;
                progress("Reading LMU's setup...");
            }
            // running without anti-cheat but still starting: waits for its menu
            s = LmuReset.AntiCheatRunning() ? Read() : LaunchOffline(false, progress, cancel);
            if (s == null) return none;
            if (s.Menu == SessionLoaded)
            {
                if (!confirm("A session is loaded in LMU. End it and start the new one?")) return Tuple.Create(s, "Nothing changed: the session in LMU is still loaded.");
                progress("Ending the session in LMU...");
                ReturnToMenu(cancel);
                if (cancel.IsCancellationRequested) return none;
                s = Read();
            }
            if (s.Menu != null) throw new LmuSessionRefused(s.Menu + " Go to LMU's single-player main menu, then press Start session again.");
            if (plan != null)
            {
                var done = new List<string>();
                try { s = Apply(plan, s, progress, done); }
                catch (LmuSessionRefused e) { throw new LmuSessionRefused((done.Count > 0 ? "Set " + string.Join(", ", done) + ", then stopped: " : "") + e.Message); }
            }
            string msg = Start(s.Setup, progress, cancel);
            try { s = Read(); } catch (LmuSessionRefused) { }       // shows that a session is loaded now
            return Tuple.Create(s, msg);
        }

        /// Inactive Reset's start: check the setup is still the one shown, apply a preset with the grid trimmed to the AI count,
        /// generate a save from it, check the save matches, load it, then wait until the car is in the garage.
        public string Start(Dictionary<string, object> expected, Action<string> progress, CancellationToken cancel)
        {
            Begin();
            RequireMenu();
            var setup = Setup();
            if (expected != null && !SameSessionValues(expected, setup)) throw new LmuSessionRefused("LMU's setup changed since it was read. Press Read from LMU and check it before starting.");
            var amounts = Obj(setup["amounts"], "session amounts");
            if (!amounts.Values.Any(v => (ToNum(v) ?? 0) > 0)) throw new LmuSessionRefused("Turn on at least one session before starting.");
            var sel = Obj(setup["selection"], "session setup");
            if (!Truthy(At(At(sel, "selectedCar"), "isOwned")) || !Truthy(At(At(sel, "trackInfo"), "isOwned")))
                throw new LmuSessionRefused("Choose a car and track that you own before starting.");
            var launch = LaunchPreset(PresetWithGrid(setup), setup);
            int asked = (int)(Num(At(setup["settings"], OpponentsKey), "currentValue") ?? 0);
            int ai = (int)(ToNum(At(At(At(launch, "Player"), "Game Options"), "Opponents")) ?? asked);
            string fewer = ai < asked ? " LMU has only " + ai + " AI cars in these classes, so " + ai + " were loaded instead of " + asked + "." : "";
            progress("Preparing the session...");
            Post("/rest/garage/refreshsetups", null);
            Post("/rest/sessions/SessionPresets/applyPreset", launch);
            if (!SameSessionValues(ai < asked ? WithOpponents(setup, ai) : setup, ai < asked ? WithOpponents(Setup(), ai) : Setup())) throw new LmuSessionRefused("Applying LMU's preset changed the session setup. Read from LMU and check it before starting.");
            var save = Obj(Post("/rest/sessions/SaveLoad/generateSaveFileFromSessionPreset", launch), "generated save");
            string differs = PresetDifference(At(save, "SessionPreset"), launch);
            if (differs != null) throw new LmuSessionRefused("LMU's generated session doesn't match the setup (" + differs + "). Nothing was loaded.");
            RequireMenu();
            cancel.ThrowIfCancellationRequested();
            // once LMU accepts the load, stopping only stops waiting: it can't undo the load
            Post("/rest/sessions/SaveLoad/loadGame", new Dictionary<string, object> { { "save", save } });
            for (int i = 0; i < 720; i++)
            {
                if (cancel.IsCancellationRequested) return "Stopped waiting. LMU may still be loading the session: check the game.";
                var nav = Nav();
                bool loading = Truthy(At(At(nav, "loadingStatus"), "loading"));
                double pct = ToNum(At(At(nav, "loadingStatus"), "percentage")) ?? -1;
                progress(loading && pct >= 0 ? string.Format("Loading the session... {0:0}%", Math.Max(0, Math.Min(100, pct * 100))) : "Waiting for LMU to finish loading...");
                if (!loading && Str(At(nav, "state") as Dictionary<string, object>, "gameState") == "GSTATE_DYN")
                {
                    var g = Get("/rest/sessions/GetGameState", true);
                    if (Truthy(At(g, "playerVehicleLoaded")) && Truthy(At(g, "inMonitor"))) return "Session loaded. Switch to LMU and press Drive." + fewer;
                }
                Thread.Sleep(250);
            }
            return "LMU hasn't finished loading. Check the game before trying again: the session may still load.";
        }

        /// LMU's own way out of an event: back to the event, then to the main menu, then wait until setup is possible again.
        public string ReturnToMenu(CancellationToken cancel)
        {
            Begin();
            var state = Obj(At(Nav(), "state"), "navigation state");
            if (Str(state, "settingMode") != "SETTING_GRANDPRIX") throw new LmuSessionRefused("This only works for single-player sessions.");
            if (Str(state, "gameState") == "GSTATE_DYN") { Post("/navigation/action/NAV_BACK_TO_EVENT", null); Thread.Sleep(500); }
            Post("/navigation/action/NAV_TO_MAIN_MENU", null);
            for (int i = 0; i < 120; i++)
            {
                if (cancel.IsCancellationRequested) return "Stopped waiting for LMU's menu.";
                state = Obj(At(Nav(), "state"), "navigation state");
                if (Str(state, "gameState") == "GSTATE_SETUP" && Str(state, "navigationState") == "NAV_MAIN_MENU") return "LMU is back at its main menu.";
                Thread.Sleep(250);
            }
            return "LMU is still going back to its menu. Wait for it, then Read from LMU.";
        }

        // ---------------- starting LMU without anti-cheat ----------------

        /// Starts LMU without Easy Anti-Cheat (offline modes only), waits until its menu answers and reads the setup.
        /// With LMU running under anti-cheat and restart allowed, LMU is first quit through its menu's own Quit (never killed,
        /// and only while no session is loaded), then GhostCoach waits for LMU and anti-cheat to close before starting it.
        /// Returns null when stopped while waiting.
        public LmuSessionState LaunchOffline(bool restart, Action<string> progress, CancellationToken cancel)
        {
            if (LmuReset.GameRunning() && LmuReset.AntiCheatRunning())
            {
                if (!restart) throw new LmuSessionRefused("LMU is running with anti-cheat. Quit it first, then press this again.");
                progress("Quitting LMU the way its Quit button does...");
                QuitToDesktop();
                progress("Waiting for LMU to close...");
                if (!WaitFor(() => !LmuReset.GameRunning(), 90, cancel))
                {
                    if (cancel.IsCancellationRequested) return null;
                    throw new LmuSessionRefused("LMU didn't close after its Quit. Quit LMU yourself, then press Start LMU offline.");
                }
            }
            if (!LmuReset.GameRunning())
            {
                if (LmuReset.AntiCheatRunning())
                {
                    // it closes a few seconds after the game
                    progress("Waiting for Easy Anti-Cheat to close...");
                    if (!WaitFor(() => !LmuReset.AntiCheatRunning(), 60, cancel) && cancel.IsCancellationRequested) return null;
                }
                progress("Starting LMU without anti-cheat...");
                string e = LmuReset.StartOffline();
                if (e != null) throw new LmuSessionRefused(e);
            }
            progress("Waiting for LMU's menu...");
            Begin();
            DateTime seen = DateTime.UtcNow, until = DateTime.UtcNow.AddMinutes(5);
            string last = null;
            while (true)
            {
                if (cancel.IsCancellationRequested) return null;
                if (LmuReset.GameRunning()) seen = DateTime.UtcNow;
                else if ((DateTime.UtcNow - seen).TotalSeconds > 15) throw new LmuSessionRefused("LMU closed while starting." + (last != null ? " (" + last + ")" : ""));
                try
                {
                    Nav();          // cheap: the routes stay loaded while waiting
                    return Read();
                }
                catch (LmuSessionRefused x)
                {
                    if (x.Message.StartsWith("LMU menu routes:", StringComparison.Ordinal)) throw;
                    last = x.Message;
                }
                if (DateTime.UtcNow > until) throw new LmuSessionRefused("LMU's menu hasn't answered after 5 minutes. Once LMU shows its menu, press Read from LMU.");
                Thread.Sleep(1000);
            }
        }

        /// LMU's own Quit (its menu's Exit to Desktop), refused while a session is loaded or loading.
        void QuitToDesktop()
        {
            Begin();
            if (!_r.Has("/navigation/action/NAV_EXIT")) throw new LmuSessionRefused("GhostCoach doesn't recognise this LMU version's Quit. Quit LMU yourself, then press Start LMU offline.");
            var nav = Nav();
            var state = Obj(At(nav, "state"), "navigation state");
            if (Truthy(At(At(nav, "loadingStatus"), "loading"))) throw new LmuSessionRefused("LMU is loading. Wait for it, or quit LMU yourself, then press this again.");
            if (Str(state, "gameState") != "GSTATE_SETUP") throw new LmuSessionRefused("A session is loaded in LMU. Go back to its main menu (or quit LMU yourself), then press this again.");
            try { Post("/navigation/action/NAV_EXIT", null); }
            catch (LmuSessionRefused e)
            {
                // LMU may drop the connection as it quits: whether it closes is checked next. An answer that refuses is final.
                if (e.Message.StartsWith("LMU refused", StringComparison.Ordinal)) throw;
            }
        }

        static bool WaitFor(Func<bool> done, int seconds, CancellationToken cancel)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!done())
            {
                if (cancel.IsCancellationRequested || DateTime.UtcNow > until) return false;
                Thread.Sleep(500);
            }
            return true;
        }

        /// The preset to launch: Opponents set to the AI count, and the grid cut to the player plus that many AI.
        public static Dictionary<string, object> LaunchPreset(Dictionary<string, object> preset, Dictionary<string, object> setup)
        {
            double? count = Num(At(setup["settings"], OpponentsKey), "currentValue");
            if (!count.HasValue || count.Value < 0) throw new LmuSessionRefused("LMU didn't return the AI count.");
            string player = Str(At(At(setup, "selection"), "selectedCar") as Dictionary<string, object>, "id");
            if (player == null) throw new LmuSessionRefused("Choose a car before starting.");
            var grid = At(preset, "Grid") as object[];
            if (grid == null) throw new LmuSessionRefused("LMU didn't return an AI grid.");
            var opponents = grid.Where(c => !SameCar(c, player)).ToArray();
            int n = (int)count.Value;
            if (n > 0 && opponents.Length == 0) throw new LmuSessionRefused("LMU has no AI cars for these classes. Choose other AI classes, or set 0 AI cars.");
            n = Math.Min(n, opponents.Length);      // fewer than asked for: load what there is (LMU's own menu doesn't check at all)
            var launch = (Dictionary<string, object>)Clone(preset);
            var options = At(At(launch, "Player"), "Game Options") as Dictionary<string, object>;
            if (options == null) throw new LmuSessionRefused("LMU's preset has no game options.");
            options["Opponents"] = n;
            // loading a save can use Grid apart from Opponents: never pass extra entries
            launch["Grid"] = n == 0 ? new object[0] : grid.Where(c => SameCar(c, player)).Concat(opponents.Take(n)).Select(Clone).ToArray();
            return launch;
        }

        /// A copy of the setup with the AI count set to n, for comparing setups when fewer AI were loaded than asked for.
        static Dictionary<string, object> WithOpponents(Dictionary<string, object> setup, int n)
        {
            var d = new Dictionary<string, object>(setup);
            var settings = new Dictionary<string, object>(Obj(setup["settings"], "session settings"));
            settings[OpponentsKey] = n;
            d["settings"] = settings;
            return d;
        }

        public static bool SameSessionValues(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            return new[] { "settings", "amounts", "weather", "assists" }.All(k => Same(At(a, k), At(b, k)))
                && Same(At(At(a, "selection"), "selectedCar"), At(At(b, "selection"), "selectedCar"))
                && Same(At(At(a, "selection"), "trackInfo"), At(At(b, "selection"), "trackInfo"));
        }

        /// Deep equality, numbers compared by value (20.0 equals 20).
        public static bool Same(object a, object b)
        {
            var da = a as Dictionary<string, object>; var db = b as Dictionary<string, object>;
            if (da != null || db != null) return da != null && db != null && da.Count == db.Count && da.All(kv => db.ContainsKey(kv.Key) && Same(kv.Value, db[kv.Key]));
            var la = a as object[]; var lb = b as object[];
            if (la != null || lb != null) return la != null && lb != null && la.Length == lb.Length && la.Zip(lb, Same).All(x => x);
            var na = ToNum(a); var nb = ToNum(b);
            if (na.HasValue && nb.HasValue && !(a is string) && !(b is string)) return na.Value.Equals(nb.Value);
            return Equals(a, b);
        }

        static object Clone(object o)
        {
            var d = o as Dictionary<string, object>;
            if (d != null) { var c = new Dictionary<string, object>(); foreach (var kv in d) c[kv.Key] = Clone(kv.Value); return c; }
            var l = o as object[];
            return l != null ? l.Select(Clone).ToArray() : o;
        }

        Dictionary<string, object> Preset() { return Obj(Post("/rest/sessions/SessionPresets/requestPreset", null), "session preset"); }

        // ---------------- HTTP and JSON ----------------

        object Get(string logical, bool allowUnavailable = false) { return Call("GET", logical, null, null, allowUnavailable); }
        object Post(string logical, object body, string raw = null) { return Call("POST", logical, body, raw, false); }

        object Call(string method, string logical, object body, string raw, bool allowUnavailable)
        {
            var req = (HttpWebRequest)WebRequest.Create(_r.Resolve(method, logical));
            req.Method = method; req.Proxy = null; req.AllowAutoRedirect = false; req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            string text;
            try
            {
                if (method == "POST")
                {
                    byte[] data = Encoding.UTF8.GetBytes(raw ?? (body == null ? "null" : Json.Serialize(body)));
                    req.ContentType = raw != null ? "text/plain; charset=utf-8" : "application/json; charset=utf-8";
                    req.ContentLength = data.Length;
                    using (var s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                }
                using (var resp = (HttpWebResponse)req.GetResponse()) text = ReadAll(resp);
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null)
                {
                    int code = (int)resp.StatusCode; string t = "";
                    try { t = ReadAll(resp); } catch (Exception) { }
                    resp.Close();
                    if (allowUnavailable && code == 503) return null;
                    throw new LmuSessionRefused("LMU refused " + logical + " (" + code + "). " + (t.Length > 300 ? t.Substring(0, 300) : t));
                }
                if (ex.Status == WebExceptionStatus.Timeout) throw new LmuSessionRefused("LMU didn't answer in time (" + logical + "). Check the game before trying again.");
                throw new LmuSessionRefused("LMU's menu isn't reachable: start LMU and wait for its main menu. (" + ex.Message + ")");
            }
            try { return string.IsNullOrWhiteSpace(text) ? null : Json.DeserializeObject(text); }
            catch (Exception) { throw new LmuSessionRefused("LMU returned something unexpected for " + logical + "."); }
        }

        static string ReadAll(HttpWebResponse r) { using (var s = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) return s.ReadToEnd(); }

        public static object At(object o, string key) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(key, out v) ? v : null; }
        public static string Str(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null; }
        static double? Num(object d, string key) { return ToNum(At(d, key)); }
        static double? ToNum(object v)
        {
            if (v is int || v is long || v is decimal || v is double || v is float) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            return null;
        }
        static bool Truthy(object v) { return v is bool && (bool)v; }
        static Dictionary<string, object> Obj(object v, string what) { var d = v as Dictionary<string, object>; if (d == null) throw new LmuSessionRefused("LMU returned an unexpected " + what + "."); return d; }
        static object[] Arr(object v, string what) { var a = v as object[]; if (a == null) throw new LmuSessionRefused("LMU returned an unexpected " + what + "."); return a; }

        public static string Label(string key)
        {
            switch (key)
            {
                case PracticeLength: return "practice length";
                case StartKey: return "practice start time";
                case WeatherKey: return "weather";
                case OpponentsKey: return "AI opponents";
                case StrengthKey: return "AI strength";
                default: return key;
            }
        }

        // ---------------- command line: --lmu-session routes | read ----------------

        public static int Cli(string[] args)
        {
            string what = args.Length > 1 ? args[1] : "routes";
            try
            {
                if (what == "routes")
                {
                    var r = LmuApiRoutes.LoadInstalled();
                    Console.WriteLine("Port " + r.Port + ", menu bundle " + r.Digest.Substring(0, 16));
                    foreach (var kv in r.All) Console.WriteLine("  " + kv.Key + (kv.Key == kv.Value ? "" : "  ->  " + kv.Value));
                    return 0;
                }
                if (what == "read")
                {
                    var s = new LmuSession().Read();
                    var p = PlanOf(s);
                    Console.WriteLine("Menu: " + (s.Menu ?? "single-player main menu"));
                    Console.WriteLine("Car " + p.CarId + ", track " + p.TrackId + ", practice " + p.PracticeMinutes + " min, start " + p.StartTime + ", weather " + p.Weather +
                        ", AI " + p.Opponents + " at " + p.AiStrength + "%, classes " + string.Join("/", p.Classes) + (p.FullGrid ? " (fill)" : "") + ", practice only " + p.PracticeOnly);
                    Console.WriteLine(s.Cars.Count(c => Owned(c, "isOwned")) + " owned cars, " + s.Tracks.Count(t => Owned(t, "owned")) + " owned tracks.");
                    return 0;
                }
                Console.WriteLine("usage: --lmu-session routes | read   (both only read)");
                return 2;
            }
            catch (LmuSessionRefused e) { Console.WriteLine(e.Message); return 1; }
        }
    }
}
