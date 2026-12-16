// Builds the timing snapshot (TimingBoard) for the relative, standings and weather overlays from iRacing, AMS2, AC and AC EVO.
// LMU's is in LmuBoard.cs. Each game publishes about 5 times a second, from its own telemetry reader.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace GhostCoach
{
    /// About 5 snapshots a second per game.
    public static class TimingFeed
    {
        static readonly Dictionary<string, int> _last = new Dictionary<string, int>();
        public static bool Due(string sim)
        {
            int now = Environment.TickCount, t;
            lock (_last)
            {
                if (_last.TryGetValue(sim ?? "", out t) && unchecked(now - t) < 200 && unchecked(now - t) >= 0) return false;
                _last[sim ?? ""] = now;
                return true;
            }
        }

        /// Race gaps for games that don't give them: laps and distance behind the overall leader, timed at each car's pace.
        public static void EstimateRaceGaps(TimingBoard b)
        {
            if (b.TrackLen <= 0 || b.Cars.Count == 0) return;
            Func<TimingCar, double> prog = c => c.Laps + Math.Max(0, Math.Min(1, c.LapDist / b.TrackLen));
            var lead = b.Cars.Where(c => !c.InGarage).OrderByDescending(prog).FirstOrDefault();
            if (lead == null) return;
            double lp = prog(lead);
            foreach (var c in b.Cars)
            {
                double behind = Math.Max(0, lp - prog(c));
                c.LapsBehindLeader = (int)Math.Floor(behind + 1e-9);
                double lap = c.Best > 0 ? c.Best : c.EstLap > 0 ? c.EstLap : b.RefLap;
                c.TimeBehindLeader = lap > 0 ? behind * lap : double.NaN;
            }
        }

        internal static string Pretty(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return s;
            return char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant();
        }
    }

    // ============================== iRacing ==============================

    /// iRacing: drivers and sessions from the session-info YAML, positions and times from the CarIdx arrays.
    public class IRacingTiming
    {
        class Driver
        {
            public int Idx;
            public string Name = "", Team = "", Number = "", Class = "", Car = "", Lic = "", Country = "";
            public int IRating = -1;
            public Color ClassCol, LicCol;
            public bool HasClassCol, HasLicCol, Pace, Spectator, Ai;
            public double EstLap;
        }

        Dictionary<int, Driver> _drivers = new Dictionary<int, Driver>();
        Dictionary<int, Dictionary<string, string>> _sessions = new Dictionary<int, Dictionary<string, string>>();
        Dictionary<int, string> _tires = new Dictionary<int, string>();
        string _track = "", _trackId = "";
        double _len, _incLimit = double.NaN;

        /// New session info from iRacing.
        public void OnYaml(string yaml)
        {
            if (string.IsNullOrEmpty(yaml)) return;
            try
            {
                var lines = yaml.Replace("\r", "").Split('\n');
                var drivers = new Dictionary<int, Driver>();
                foreach (var d in Items(lines, "DriverInfo:", "Drivers:"))
                {
                    int idx;
                    if (!int.TryParse(Get(d, "CarIdx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out idx)) continue;
                    var x = new Driver
                    {
                        Idx = idx, Name = Get(d, "UserName"), Team = Get(d, "TeamName"), Number = Get(d, "CarNumber"),
                        Class = Get(d, "CarClassShortName"), Car = Get(d, "CarScreenName"), Lic = Get(d, "LicString"),
                        Country = TimingBoard.CountryCode(Get(d, "FlairName")),
                        Pace = Get(d, "CarIsPaceCar") == "1", Spectator = Get(d, "IsSpectator") == "1", Ai = Get(d, "CarIsAI") == "1"
                    };
                    int ir;
                    if (int.TryParse(Get(d, "IRating"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ir) && ir > 0) x.IRating = ir;
                    if (x.Class.Length == 0) x.Class = Get(d, "CarScreenNameShort");
                    if (x.Team == x.Name) x.Team = "";
                    x.HasClassCol = Hex(Get(d, "CarClassColor"), out x.ClassCol);
                    x.HasLicCol = Hex(Get(d, "LicColor"), out x.LicCol);
                    double est;
                    if (double.TryParse(Get(d, "CarClassEstLapTime"), NumberStyles.Float, CultureInfo.InvariantCulture, out est) && est > 0) x.EstLap = est;
                    drivers[idx] = x;
                }
                var sessions = new Dictionary<int, Dictionary<string, string>>();
                foreach (var s in Items(lines, "SessionInfo:", "Sessions:"))
                {
                    int n;
                    if (int.TryParse(Get(s, "SessionNum"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) sessions[n] = s;
                }
                var tires = new Dictionary<int, string>();
                foreach (var t in Items(lines, "DriverInfo:", "DriverTires:"))
                {
                    int n;
                    if (int.TryParse(Get(t, "TireIndex"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) tires[n] = Get(t, "TireCompoundType");
                }
                _track = Scalar(lines, "WeekendInfo:", "TrackDisplayName");
                _trackId = Scalar(lines, "WeekendInfo:", "TrackID");
                double len;
                string ls = Scalar(lines, "WeekendInfo:", "TrackLength");      // "5.79 km"
                if (double.TryParse(ls.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out len) && len > 0) _len = len * (ls.Contains("mi") ? 1609.344 : 1000);
                double lim;
                _incLimit = double.TryParse(Scalar(lines, "WeekendInfo:", "IncidentLimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out lim) && lim > 0 ? lim : double.NaN;
                _drivers = drivers; _sessions = sessions; _tires = tires;
            }
            catch { }
        }

        static string Get(Dictionary<string, string> d, string k) { string v; return d.TryGetValue(k, out v) ? v : ""; }

        static bool Hex(string s, out Color c)
        {
            c = Colors.Gray;
            int v;
            if (s == null || !s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return false;
            if (!int.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            if (v == 0) return false;
            c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        static int Indent(string l) { int i = 0; while (i < l.Length && l[i] == ' ') i++; return i; }

        static string Value(string rest)
        {
            rest = rest.Trim();
            if (rest.Length >= 2 && rest[0] == '"' && rest[rest.Length - 1] == '"') rest = rest.Substring(1, rest.Length - 2);
            return rest;
        }

        /// The first "key: value" anywhere in a top-level section.
        static string Scalar(string[] lines, string section, string key)
        {
            bool inside = false;
            foreach (var l in lines)
            {
                if (l.Length == 0) continue;
                if (Indent(l) == 0) { inside = l.Trim() == section; continue; }
                if (!inside) continue;
                string t = l.Trim();
                if (t.StartsWith(key + ":", StringComparison.Ordinal)) return Value(t.Substring(key.Length + 1));
            }
            return "";
        }

        /// The entries of a list ("Drivers:") in a top-level section ("DriverInfo:"), each as its own key / value pairs.
        static List<Dictionary<string, string>> Items(string[] lines, string section, string list)
        {
            var res = new List<Dictionary<string, string>>();
            bool inside = false;
            int listIndent = -1, fieldIndent = -1;
            Dictionary<string, string> cur = null;
            foreach (var l in lines)
            {
                if (l.Trim().Length == 0) continue;
                int ind = Indent(l);
                string t = l.Trim();
                if (ind == 0) { if (listIndent >= 0) break; inside = t == section; continue; }
                if (!inside) continue;
                if (listIndent < 0)
                {
                    if (t == list) listIndent = ind;
                    continue;
                }
                if (ind < listIndent || (ind == listIndent && !t.StartsWith("- ", StringComparison.Ordinal))) break;
                if (ind == listIndent)
                {
                    cur = new Dictionary<string, string>();
                    res.Add(cur);
                    t = t.Substring(2).TrimStart();
                    fieldIndent = ind + 2;
                }
                else if (ind != fieldIndent || cur == null) continue;     // nested lists inside an entry
                int colon = t.IndexOf(':');
                if (colon <= 0) continue;
                string k = t.Substring(0, colon);
                if (!cur.ContainsKey(k)) cur[k] = Value(t.Substring(colon + 1));
            }
            return res;
        }

        /// iRacing's TrackWetness (0 unknown, 1 dry ... 7 extremely wet) on the 0..1 scale of the wetness steps.
        static double Wet(int v)
        {
            switch (v)
            {
                case 1: return 0;
                case 2: return 0.03;
                case 3: return 0.08;
                case 4: return 0.18;
                case 5: return 0.35;
                case 6: return 0.58;
                case 7: return 0.85;
                default: return double.NaN;
            }
        }

        /// For the selftest: what the session info parse found.
        internal string Describe()
        {
            var ic = CultureInfo.InvariantCulture;
            return _track + "|" + Math.Round(_len).ToString(ic) + "|" + (double.IsNaN(_incLimit) ? "-" : _incLimit.ToString(ic)) + "|"
                + string.Join(",", _tires.OrderBy(k => k.Key).Select(k => k.Value)) + "|"
                + string.Join(",", _sessions.OrderBy(k => k.Key).Select(k => k.Key.ToString(ic) + ":" + Get(k.Value, "SessionType"))) + "|"
                + string.Join(",", _drivers.Values.Where(d => !d.Pace && !d.Spectator).OrderBy(d => d.Idx).Select(d => d.Idx.ToString(ic) + ":" + d.Name + "/" + d.Number
                    + "/" + d.Class + "/" + TimingBoard.Brand(d.Car) + "/" + d.Country + "/" + d.IRating.ToString(ic) + "/" + d.Lic + (d.Team.Length > 0 ? "/" + d.Team : "")));
        }

        public void Publish(IRSdk sdk, int sessionNum)
        {
            try
            {
                var b = Build(sdk, sessionNum);
                TimingBoard.Publish(b, _trackId + "|" + sessionNum);
            }
            catch { }
        }

        TimingBoard Build(IRSdk sdk, int sessionNum)
        {
            var b = new TimingBoard { Sim = Sims.IRacing, TrackLen = _len, TrackName = _track };
            Dictionary<string, string> ses;
            string type = _sessions.TryGetValue(sessionNum, out ses) ? Get(ses, "SessionType") : "";
            string name = ses != null ? Get(ses, "SessionName") : "";
            b.Session = type.Length > 0 ? type : TimingFeed.Pretty(name);
            b.Kind = TimingBoard.KindOf(type);
            b.IsRace = b.Kind == "Race";
            double total = sdk.Has("SessionTimeTotal") ? sdk.GetDouble("SessionTimeTotal") : double.NaN;
            if (double.IsNaN(total) && ses != null)
            {
                double t;
                string st = Get(ses, "SessionTime");
                if (double.TryParse(st.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t)) total = t;
            }
            double remain = sdk.GetDouble("SessionTimeRemain");
            if (total > 0 && total < 86400 * 2 && remain >= 0 && remain < 86400 * 2) { b.Timed = true; b.TimeTotal = total; b.TimeLeft = remain; }
            int lapsTotal = sdk.Has("SessionLapsTotal") ? sdk.GetInt("SessionLapsTotal") : 0;
            if (lapsTotal > 0 && lapsTotal < 32767) { b.MaxLaps = lapsTotal; if (b.IsRace) b.Timed = false; }
            b.Incidents = sdk.GetInt("PlayerCarMyIncidentCount");
            b.IncidentLimit = _incLimit;
            if (sdk.Has("dcBrakeBias")) { double bb = sdk.GetFloat("dcBrakeBias"); if (bb > 20 && bb < 90) b.BrakeBiasFront = bb; }
            if (sdk.Has("SessionTimeOfDay")) b.TimeOfDay = sdk.GetFloat("SessionTimeOfDay");
            b.AirC = sdk.GetFloat("AirTemp"); b.TrackC = sdk.GetFloat("TrackTempCrew");
            if (sdk.Has("TrackWetness")) b.Wetness = Wet(sdk.GetInt("TrackWetness"));
            if (sdk.Has("Precipitation")) b.Rain = Math.Max(0, Math.Min(1, sdk.GetFloat("Precipitation")));
            if (sdk.Has("RelativeHumidity")) b.Humidity = Math.Max(0, Math.Min(1, sdk.GetFloat("RelativeHumidity")));
            if (sdk.Has("WindVel")) b.WindMs = sdk.GetFloat("WindVel");
            if (sdk.Has("WindDir")) b.WindFrom = sdk.GetFloat("WindDir");
            string rubber = ses != null ? Get(ses, "SessionTrackRubberState") : "";
            if (rubber.Length > 0 && rubber.IndexOf("carry", StringComparison.OrdinalIgnoreCase) < 0)
            {
                b.Rubber = Conditions.UsageFromRubberState(rubber) / 100.0;
                b.RubberText = TimingFeed.Pretty(rubber.Replace(" usage", ""));
            }
            b.FuelL = sdk.GetFloat("FuelLevel");

            int me = sdk.GetInt("PlayerCarIdx");
            bool compounds = sdk.Has("CarIdxTireCompound") && _tires.Count > 0;
            bool estTime = sdk.Has("CarIdxEstTime");   // iRacing's time to reach each car's spot at its class's pace
            var classes = new List<string>();
            foreach (var d in _drivers.Values.OrderBy(x => x.Idx))
            {
                if (d.Pace || d.Spectator || d.Idx < 0 || d.Idx >= 64) continue;
                int i = d.Idx;
                float pct = sdk.GetFloat("CarIdxLapDistPct", i);
                var c = new TimingCar
                {
                    Id = i, Slot = i, Driver = d.Name, Team = d.Team, Number = d.Number, ClassLabel = d.Class, Car = d.Car,
                    Brand = TimingBoard.Brand(d.Car), IRating = d.IRating, License = d.Lic, Country = d.Country, IsAi = d.Ai && i != me,
                    IsPlayer = i == me, EstLap = d.EstLap,
                    Place = Math.Max(0, sdk.GetInt("CarIdxPosition", i)), Laps = Math.Max(0, sdk.GetInt("CarIdxLapCompleted", i)),
                    LapDist = pct >= 0 ? pct * _len : 0,
                    TimeIntoLap = estTime && pct >= 0 ? Math.Max(0, sdk.GetFloat("CarIdxEstTime", i)) : double.NaN,
                    Best = Math.Max(0, sdk.GetFloat("CarIdxBestLapTime", i)), Last = Math.Max(0, sdk.GetFloat("CarIdxLastLapTime", i)),
                    InPits = sdk.GetInt("CarIdxOnPitRoad", i) != 0,
                    InGarage = sdk.GetInt("CarIdxTrackSurface", i) == -1
                };
                if (d.HasLicCol) c.LicenseColor = d.LicCol;
                if (compounds)
                {
                    string comp;
                    if (_tires.TryGetValue(sdk.GetInt("CarIdxTireCompound", i), out comp)) c.Compound = comp;
                }
                if (!classes.Contains(c.ClassLabel)) classes.Add(c.ClassLabel);
                c.ClassColor = d.HasClassCol ? d.ClassCol : TimingBoard.ClassColor(c.ClassLabel, -1);
                b.Cars.Add(c);
                if (c.IsPlayer) b.Player = c;
            }
            foreach (var c in b.Cars)
            {
                Driver d;
                if (_drivers.TryGetValue(c.Id, out d) && !d.HasClassCol) c.ClassColor = TimingBoard.ClassColor(c.ClassLabel, classes.IndexOf(c.ClassLabel));
            }
            b.RankClasses();
            TimingFeed.EstimateRaceGaps(b);
            return b;
        }
    }

    // ============================== AMS2 ==============================

    public static class Ams2Timing
    {
        static string Slice(byte[] a, int i, int size)
        {
            if (a == null || (i + 1) * size > a.Length) return "";
            int end = Array.IndexOf(a, (byte)0, i * size, size);
            int n = (end < 0 ? (i + 1) * size : end) - i * size;
            return Encoding.UTF8.GetString(a, i * size, n).Trim();
        }

        static string SessionName(uint s)
        {
            switch (s)
            {
                case 2: return "Testing";
                case 3: return "Qualify";
                case 4: return "Formation lap";
                case 5: return "Race";
                case 6: return "Time attack";
                default: return "Practice";
            }
        }

        /// me = the player's participant index; f = the frame decoded from the same copy (time left, fuel).
        public static TimingBoard Build(Ams2Shared s, int me, Frame f)
        {
            try
            {
                var b = new TimingBoard { Sim = Sims.Ams2, TrackLen = s.mTrackLength };
                string track = Sims.Str(s.mTranslatedTrackLocation);
                b.TrackName = track.Length > 0 ? track : Sims.Str(s.mTrackLocation);
                b.Session = SessionName(s.mSessionState);
                b.Kind = s.mSessionState == 2 ? "Test" : TimingBoard.KindOf(b.Session);
                b.IsRace = s.mSessionState == 4 || s.mSessionState == 5;
                if (s.mSessionDuration > 0 && !double.IsNaN(f.SessionTimeRemain)) { b.Timed = true; b.TimeTotal = s.mSessionDuration * 60; b.TimeLeft = f.SessionTimeRemain; }
                else if (b.IsRace && s.mLapsInEvent > 0) b.MaxLaps = (int)s.mLapsInEvent;
                if (s.mAmbientTemperature != 0) b.AirC = s.mAmbientTemperature;
                if (s.mTrackTemperature != 0) b.TrackC = s.mTrackTemperature;
                b.Rain = Math.Max(0, Math.Min(1, s.mRainDensity));
                if (s.mWindSpeed >= 0 && s.mWindSpeed < 100) b.WindMs = s.mWindSpeed;
                b.FuelL = f.FuelLevel;
                b.Incidents = f.Incidents;      // invalidated laps, as GhostCoach counts them for AMS2

                int n = s.mNumParticipants > 0 ? Math.Min(64, s.mNumParticipants) : 64;
                // AMS2 gives no time into the lap: your reference lap's time at each car's spot stands in for it
                var map = TimingBoard.TimeMap(b.TrackLen);
                double mapLap = map != null ? map.T[LapTrace.N] : 0;
                var classes = new List<string>();
                for (int i = 0; i < n && s.mParticipantInfo != null && i < s.mParticipantInfo.Length; i++)
                {
                    var p = s.mParticipantInfo[i];
                    if (p.mIsActive == 0) continue;
                    uint pit = s.mPitModes != null ? s.mPitModes[i] : 0;
                    var c = new TimingCar
                    {
                        Id = i, Slot = i, Driver = Sims.Str(p.mName), Car = Slice(s.mCarNames, i, 64), ClassLabel = Slice(s.mCarClassNames, i, 64),
                        Place = (int)(p.mRacePosition & 0x7FFFFFFF), Laps = (int)(p.mLapsCompleted & 0x7FFFFFFF), LapDist = Math.Max(0, p.mCurrentLapDistance),
                        Best = s.mFastestLapTimes != null && s.mFastestLapTimes[i] > 0 ? s.mFastestLapTimes[i] : 0,
                        Last = s.mLastLapTimes != null && s.mLastLapTimes[i] > 0 ? s.mLastLapTimes[i] : 0,
                        InPits = pit >= 1 && pit <= 3 || pit == 5, InGarage = pit == 4, IsPlayer = i == me
                    };
                    if (c.Place > 64) c.Place = 0;
                    if (map != null) { c.TimeIntoLap = map.TimeAt(Math.Max(0, Math.Min(1, c.LapDist / b.TrackLen))); c.EstLap = mapLap; }
                    c.Brand = TimingBoard.Brand(c.Car);
                    if (c.IsPlayer)
                    {
                        string comp = Slice(s.mTyreCompound, 0, 40);
                        c.Compound = comp;
                        if (s.mBestLapTime > 0) c.Best = s.mBestLapTime;
                    }
                    if (!classes.Contains(c.ClassLabel)) classes.Add(c.ClassLabel);
                    b.Cars.Add(c);
                    if (c.IsPlayer) b.Player = c;
                }
                foreach (var c in b.Cars) c.ClassColor = TimingBoard.ClassColor(c.ClassLabel, classes.IndexOf(c.ClassLabel));
                b.RankClasses();
                TimingFeed.EstimateRaceGaps(b);
                return b;
            }
            catch { return null; }
        }
    }

    // ============================== AC and AC EVO ==============================

    /// AC and AC EVO share only your own car's timing: the overlays get the session, the weather and your row.
    public class TimingSolo
    {
        SessionContext _ctx;
        string _ctxSim;

        public void Feed(Frame f)
        {
            if (f == null || !f.Connected) return;
            if (f.Yaml != null) { try { _ctx = SessionContext.Parse(f.Yaml, f.SessionNum); _ctxSim = f.Sim; } catch { } }
            if (!TimingFeed.Due(f.Sim)) return;
            try
            {
                var ctx = _ctxSim == f.Sim ? _ctx : null;
                var b = new TimingBoard { Sim = f.Sim, HasField = false };
                if (ctx != null)
                {
                    b.TrackLen = ctx.TrackLengthM; b.TrackName = ctx.TrackDisplay;
                    b.Session = ctx.SessionType; b.Kind = ctx.Kind; b.IsRace = b.Kind == "Race";
                }
                if (f.SessionTimeRemain > 0 && f.SessionTimeRemain < 86400 * 2) { b.Timed = true; b.TimeLeft = f.SessionTimeRemain; }
                b.AirC = f.Cond.AirTempC; b.TrackC = f.Cond.TrackTempC;
                b.FuelL = f.FuelLevel;
                var me = new TimingCar
                {
                    IsPlayer = true, Driver = ctx != null ? ctx.UserName : "You", Car = ctx != null ? ctx.CarName : "",
                    Place = f.CarPos.Length > 0 ? f.CarPos[0] : 0, Laps = f.LapCompleted, LapDist = b.TrackLen > 0 ? f.Pct * b.TrackLen : 0,
                    Best = f.CarBestLap.Length > 0 ? f.CarBestLap[0] : 0, Last = f.CarLastLap.Length > 0 ? f.CarLastLap[0] : 0,
                    InPits = f.OnPitRoad, ClassPlace = f.CarPos.Length > 0 ? f.CarPos[0] : 0
                };
                me.Brand = TimingBoard.Brand(me.Car);
                me.ClassColor = TimingBoard.ClassColor("", 0);
                b.Cars.Add(me); b.Player = me;
                TimingBoard.Publish(b, f.Sim + "|" + (ctx != null ? ctx.TrackDir + "|" + ctx.SessionType : ""));
            }
            catch { }
        }
    }
}
