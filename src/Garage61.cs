// Garage 61 API client (https://garage61.net/api/v1), condition-matched lap selection, ghost install.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class G61Lap
    {
        public string Id;
        public string Driver = "";
        public double LapTime;
        public double TrackTemp, AirTemp;
        public int Wetness, Usage, Clouds;
        public bool Ghost, Telemetry, Clean, SetupVisible;
        public int Rating;
        public DateTime Start;
        public string CarName = "", TrackName = "";
        public double Score;        // conditions + pace (single-lap ranking)
        public double CondScore;    // conditions only
        public string Why = "";
    }

    public class Garage61Client
    {
        const string Base = "https://garage61.net/api/v1";
        readonly HttpClient _http;
        readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        static Garage61Client()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        /// Set once Garage 61 refused a Pro-only filter: later searches filter on this PC straight away.
        public static bool FreePlan;
        /// When Garage 61 last said to come back (rate limit); no requests are sent before then.
        public static DateTime RateLimitedUntil = DateTime.MinValue;

        public Garage61Client(string token)
        {
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(40);
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("GhostCoach/1.0");
        }

        /// True when Garage 61 refused because the account's plan doesn't include API telemetry (needs Pro).
        public static bool NeedsPro(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException) if (e.Message.Contains("plan_required_pro")) return true;
            return false;
        }

        /// A readable explanation of a Garage 61 failure, for the app's pages.
        public static string Friendly(Exception ex)
        {
            var e = ex; while (e is AggregateException && e.InnerException != null) e = e.InnerException;
            string m = e.Message;
            if (NeedsPro(ex))
                return "Garage 61 says this needs a Pro plan. GhostCoach already avoids the Pro-only search filters, so this was something else. The Log page has the details. You can still add laps exported from the Garage 61 website with 'Load reference CSVs'.";
            var rl = System.Text.RegularExpressions.Regex.Match(m, @"rate_limited, retry in (\d+) s");
            if (rl.Success)
            {
                int secs = int.Parse(rl.Groups[1].Value);
                return "Garage 61 is limiting how often apps can ask for data. Try again in about " + (secs < 90 ? secs + " seconds" : Math.Ceiling(secs / 60.0) + " minutes") + ".";
            }
            if (m.Contains("forbidden_lap")) return "That driver doesn't share this lap with you on Garage 61.";
            if (m.Contains("-> 401")) return "Garage 61 didn't accept the token. Create a new one on garage61.net/developer and paste it on the Settings page.";
            if (m.Contains("-> 403")) return "Garage 61 refused the request (no permission for this data).";
            if (e is TaskCanceledException) return "Garage 61 didn't answer in time. Check your connection and try again.";
            return "Garage 61: " + m;
        }

        async Task<HttpResponseMessage> Send(string path)
        {
            if (DateTime.Now < RateLimitedUntil)
                throw new Exception("Garage 61 rate_limited, retry in " + Math.Ceiling((RateLimitedUntil - DateTime.Now).TotalSeconds) + " s");
            for (int attempt = 0; ; attempt++)
            {
                var resp = await _http.GetAsync(Base + path).ConfigureAwait(false);
                if ((int)resp.StatusCode == 429)
                {
                    // short waits are sat out; a long one is reported instead of silently blocking for minutes
                    double secs = resp.Headers.RetryAfter != null && resp.Headers.RetryAfter.Delta.HasValue ? resp.Headers.RetryAfter.Delta.Value.TotalSeconds : double.NaN;
                    string body429 = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var mm = System.Text.RegularExpressions.Regex.Match(body429, "\"retryAfterSeconds\"\\s*:\\s*(\\d+)");
                    if (double.IsNaN(secs) && mm.Success) secs = double.Parse(mm.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (double.IsNaN(secs)) secs = 5 * (attempt + 1);
                    if (secs <= 8 && attempt < 2) { await Task.Delay(TimeSpan.FromSeconds(secs)).ConfigureAwait(false); continue; }
                    RateLimitedUntil = DateTime.Now.AddSeconds(secs);
                    throw new Exception("Garage 61 rate_limited, retry in " + Math.Ceiling(secs) + " s");
                }
                if (!resp.IsSuccessStatusCode)
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (body.Length > 300) body = body.Substring(0, 300);
                    throw new Exception("Garage 61 " + path.Split('?')[0] + " -> " + (int)resp.StatusCode + " " + body);
                }
                return resp;
            }
        }

        async Task<Dictionary<string, object>> GetJson(string path)
        {
            var resp = await Send(path).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return (Dictionary<string, object>)_json.DeserializeObject(text);
        }

        public async Task<string> Me()
        {
            var me = await GetJson("/me").ConfigureAwait(false);
            return S(me, "nickName") + " " + S(me, "firstName") + " " + S(me, "lastName") + " (" + S(me, "slug") + ")";
        }

        // ---- id mapping (iRacing ids -> Garage 61 ids), cached on disk ----
        public async Task<int> MapId(string kind, int iracingId, string cacheDir)
        {
            string cache = Path.Combine(cacheDir, "g61_" + kind + ".json");
            Dictionary<string, object> doc = null;
            if (File.Exists(cache) && (DateTime.Now - File.GetLastWriteTime(cache)).TotalDays < 7)
                doc = (Dictionary<string, object>)_json.DeserializeObject(File.ReadAllText(cache));
            int id = Find(doc, iracingId);
            if (id != 0) return id;

            var resp = await Send("/" + kind).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            Directory.CreateDirectory(cacheDir);
            File.WriteAllText(cache, text);
            doc = (Dictionary<string, object>)_json.DeserializeObject(text);
            return Find(doc, iracingId);
        }

        static int Find(Dictionary<string, object> doc, int iracingId)
        {
            if (doc == null || !doc.ContainsKey("items")) return 0;
            foreach (var o in (IEnumerable)doc["items"])
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                if (S(d, "platform") == "iracing" && S(d, "platform_id") == iracingId.ToString(CultureInfo.InvariantCulture))
                    return (int)D(d, "id");
            }
            return 0;
        }

        // ---- lap search ----
        public Task<List<G61Lap>> FindLaps(int g61Car, int g61Track, Conditions now, bool requireGhost, bool onlyMe)
        {
            return FindLaps(g61Car, g61Track, now, requireGhost, onlyMe, false, true);
        }

        /// allSeasons: no age limit (earlier seasons too); matchWet: only laps in the same wet / dry conditions.
        public async Task<List<G61Lap>> FindLaps(int g61Car, int g61Track, Conditions now, bool requireGhost, bool onlyMe, bool allSeasons, bool matchWet)
        {
            var q = new StringBuilder();
            q.Append("/laps?cars=").Append(g61Car).Append("&tracks=").Append(g61Track);
            q.Append("&group=driver-car&limit=300");
            if (!allSeasons) q.Append("&age=-3");
            if (onlyMe) q.Append("&drivers=me");
            string basic = q.ToString();
            // Pro-only server filters: telemetry / ghost available and track wetness. On a free plan they are
            // refused (403 plan_required_pro), so the same filtering is done here on the results instead.
            if (!onlyMe) q.Append("&seeTelemetry=true");
            if (requireGhost) q.Append("&seeGhostLap=true");
            if (matchWet)
            {
                if (now.IsWet) q.Append("&minConditionsTrackWetness=").Append(Math.Max(1, now.WetnessPct - 30))
                                .Append("&maxConditionsTrackWetness=").Append(Math.Min(100, now.WetnessPct + 30));
                else q.Append("&maxConditionsTrackWetness=10");
            }
            Dictionary<string, object> doc;
            bool filterHere = FreePlan;
            if (!filterHere)
            {
                try { doc = await GetJson(q.ToString()).ConfigureAwait(false); }
                catch (Exception ex) { if (!NeedsPro(ex)) throw; FreePlan = true; filterHere = true; doc = null; }
            }
            else doc = null;
            if (filterHere) doc = await GetJson(basic).ConfigureAwait(false);
            var list = new List<G61Lap>();
            foreach (var o in (IEnumerable)doc["items"])
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                var l = new G61Lap();
                l.Id = S(d, "id");
                var drv = d.ContainsKey("driver") ? d["driver"] as Dictionary<string, object> : null;
                if (drv != null) l.Driver = (S(drv, "firstName") + " " + S(drv, "lastName")).Trim();
                if (l.Driver.Length == 0 && drv != null) l.Driver = S(drv, "nickName");
                l.LapTime = D(d, "lapTime");
                l.TrackTemp = D(d, "trackTemp");
                l.AirTemp = D(d, "airTemp");
                l.Wetness = (int)D(d, "trackWetness");
                l.Usage = (int)D(d, "trackUsage");
                l.Clouds = (int)D(d, "clouds");
                l.Ghost = B(d, "ghostAvailable");
                l.Telemetry = B(d, "canViewTelemetry");
                l.Clean = B(d, "clean");
                l.SetupVisible = B(d, "canViewSetup");
                l.Rating = (int)D(d, "driverRating");
                DateTime.TryParse(S(d, "startTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out l.Start);
                var car = d.ContainsKey("car") ? d["car"] as Dictionary<string, object> : null;
                var trk = d.ContainsKey("track") ? d["track"] as Dictionary<string, object> : null;
                if (car != null) l.CarName = S(car, "name");
                if (trk != null) l.TrackName = S(trk, "name");
                if (filterHere)
                {
                    if (requireGhost && !l.Ghost) continue;
                }
                // always checked here too, so a server that ignores the filter can't hand back a dry lap for a wet session
                if (matchWet && !SameConditions(l.Wetness, now)) continue;
                if (l.LapTime > 0 && (l.Telemetry || onlyMe)) list.Add(l);
            }
            return list;
        }

        public static bool SameConditions(int lapWetness, Conditions now)
        {
            return now.IsWet ? lapWetness >= Math.Max(1, now.WetnessPct - 30) && lapWetness <= Math.Min(100, now.WetnessPct + 30) : lapWetness <= 10;
        }

        /// Ranks laps: pace matters, but a lap driven in very different grip conditions is a poor reference.
        public static List<G61Lap> Rank(List<G61Lap> laps, Conditions now, double paceWeight)
        {
            if (laps.Count == 0) return laps;
            double best = laps.Min(l => l.LapTime);
            foreach (var l in laps)
            {
                double pace = (l.LapTime - best) / best * 100.0 * paceWeight;     // 1 pt per 1% slower
                double dTrack = double.IsNaN(now.TrackTempC) ? 0 : Math.Abs(l.TrackTemp - now.TrackTempC) / 4.0;
                double dAir = double.IsNaN(now.AirTempC) ? 0 : Math.Abs(l.AirTemp - now.AirTempC) / 8.0;
                double dWet = Math.Abs(l.Wetness - now.WetnessPct) / 10.0;
                double dRub = Math.Abs(l.Usage - now.UsagePct) / 25.0;
                double ghost = l.Ghost ? 0 : 0.75;
                double age = Math.Min(1.0, (DateTime.UtcNow - l.Start).TotalDays / 365.0) * 0.5;  // newer builds/physics
                l.CondScore = dTrack + dAir + dWet + dRub + age;
                l.Score = pace + l.CondScore + ghost;
                l.Why = string.Format(CultureInfo.InvariantCulture,
                    "pace +{0:0.00} | trackT {1:0.#}°C (+{2:0.00}) | air {3:0.#}°C (+{4:0.00}) | wet {5}% | rubber {6}% (+{7:0.00}) | ghost {8}",
                    pace, l.TrackTemp, dTrack, l.AirTemp, dAir, l.Wetness, l.Usage, dRub, l.Ghost ? "yes" : "no");
            }
            return laps.OrderBy(l => l.Score).ToList();
        }

        /// Picks a reference GROUP: several different drivers, close in conditions, faster than you
        /// but within reach. The very fastest laps (outliers) are left out.
        public static List<G61Lap> PickGroup(List<G61Lap> laps, double yourBest, int size, out string why)
        {
            why = "";
            var pool = laps.Where(l => l.Clean || laps.Count(x => x.Clean) < size).ToList();
            // 1) conditions: keep laps whose conditions are close to the best-matching ones
            if (pool.Count > 0)
            {
                double bestCond = pool.Min(l => l.CondScore);
                var close = pool.Where(l => l.CondScore <= bestCond + 2.5).ToList();
                if (close.Count >= size) pool = close;
            }
            var times = pool.Select(l => l.LapTime).OrderBy(t => t).ToList();
            List<G61Lap> band = null;
            if (!double.IsNaN(yourBest) && yourBest > 0)
            {
                // 2a) pace window relative to you: 0.3%..3% faster, widen to 5% if there aren't enough
                foreach (double pctFaster in new[] { 0.03, 0.05 })
                {
                    double lo = yourBest * (1 - pctFaster), hi = yourBest * (1 - 0.003);
                    band = pool.Where(l => l.LapTime >= lo && l.LapTime <= hi).ToList();
                    why = string.Format(CultureInfo.InvariantCulture, "laps {0:0.0}%-0.3% faster than your {1}", pctFaster * 100, GhostInstaller.FormatLapTime(yourBest));
                    if (band.Count >= Math.Min(3, size)) break;
                }
                // you're already quicker than the whole window: use the fastest non-outliers near you
                if (band.Count < 2) band = null;
            }
            if (band == null)
            {
                // 2b) unknown pace: 10th..40th percentile of the field (skips the alien tail)
                int n = times.Count;
                double lo = n >= 10 ? times[(int)(n * 0.10)] : (n > 0 ? times[0] : 0);
                double hi = n > 0 ? times[Math.Min(n - 1, Math.Max((int)(n * 0.40), size - 1))] : 0;
                band = pool.Where(l => l.LapTime >= lo && l.LapTime <= hi).ToList();
                why = n >= 10 ? "10th-40th percentile of " + n + " drivers (outliers excluded)" : "all " + n + " visible drivers";
            }

            // 3) one lap per driver, closest conditions first
            var pick = band.GroupBy(l => l.Driver.Length > 0 ? l.Driver : l.Id)
                           .Select(g => g.OrderBy(l => l.CondScore).First())
                           .OrderBy(l => l.CondScore).Take(size).ToList();
            return pick;
        }

        public async Task<string> DownloadCsv(string lapId)
        {
            var resp = await Send("/laps/" + Uri.EscapeDataString(lapId) + "/csv").ConfigureAwait(false);
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }

        public async Task<byte[]> DownloadGhost(string lapId)
        {
            var resp = await Send("/laps/" + Uri.EscapeDataString(lapId) + "/ghost.bin").ConfigureAwait(false);
            return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }

        // ---- json helpers ----
        static string S(Dictionary<string, object> d, string k)
        {
            object o; return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : "";
        }
        static double D(Dictionary<string, object> d, string k)
        {
            object o;
            if (d == null || !d.TryGetValue(k, out o) || o == null) return 0;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); } catch { return 0; }
        }
        static bool B(Dictionary<string, object> d, string k)
        {
            object o; return d != null && d.TryGetValue(k, out o) && o is bool && (bool)o;
        }
    }

    public static class GhostInstaller
    {
        public static string LapFilesDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "lapfiles"); }
        }

        static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, ' ');
            return s.Trim();
        }

        public static string FormatLapTime(double t)
        {
            int m = (int)(t / 60); double s = t - m * 60;
            return string.Format(CultureInfo.InvariantCulture, "{0:00}.{1:00}.{2:000}", m, Math.Floor(s), (s - Math.Floor(s)) * 1000);
        }

        /// Writes the ghost next to iRacing's own lap files, using the same naming Garage 61's site uses.
        /// Optionally also installs it as the player's own .olap (the original is backed up once).
        public static string Install(byte[] ghost, SessionContext ctx, G61Lap lap, bool replaceOwnOlap, out string note)
        {
            note = "";
            string dir = Path.Combine(LapFilesDir, ctx.TrackDir);
            Directory.CreateDirectory(dir);
            string name = Safe(string.Format("{0} - {1} - BLAP - {2} - {3} (Garage 61 - {4}).blap",
                string.IsNullOrEmpty(lap.Driver) ? "Garage 61" : lap.Driver, FormatLapTime(lap.LapTime),
                string.IsNullOrEmpty(lap.CarName) ? ctx.CarName : lap.CarName,
                string.IsNullOrEmpty(lap.TrackName) ? ctx.TrackDisplay : lap.TrackName, lap.Id));
            string path = Path.Combine(dir, name);
            File.WriteAllBytes(path, ghost);

            if (replaceOwnOlap && ctx.UserId > 0 && ctx.CarPath.Length > 0)
            {
                string olap = Path.Combine(dir, ctx.UserId + "_" + ctx.CarPath + ".olap");
                string backup = olap + ".ghostcoach-backup";
                if (File.Exists(olap) && !File.Exists(backup)) File.Copy(olap, backup);
                File.WriteAllBytes(olap, ghost);
                note = "also installed as your .olap (original backed up to " + Path.GetFileName(backup) + ")";
            }
            return path;
        }
    }
}
