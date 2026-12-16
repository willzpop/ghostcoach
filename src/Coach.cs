// Live engine: tracks laps, computes delta vs reference, judges each corner, feeds the overlay.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GhostCoach
{
    public class Frame
    {
        public bool Connected, OnTrack, OnPitRoad;
        public int Surface = 3;          // irsdk_TrkLoc: 0 off track, 1 pit stall, 2 approaching pits, 3 on track
        public double Pct, SessionTime, Speed, Brake, Thr, Steer;
        public bool Abs;
        public int Gear, SessionNum;
        public int Incidents;            // PlayerCarMyIncidentCount
        public int SectorIndex = -1, SectorCount;   // the sim's own sector (0-based) and how many; -1 / 0 when it doesn't say

        // race / fuel / reminders
        public double FuelLevel = double.NaN, SessionTimeRemain = double.NaN;
        public int SessionLapsRemain = -1, SessionFlags, EngineWarnings, PlayerCarIdx, LapCompleted, SessionState;
        public float[] CarPct = new float[0], CarLastLap = new float[0], CarBestLap = new float[0];
        public int[] CarLap = new int[0], CarPos = new int[0], CarSurface = new int[0];
        public double AbsSetting = double.NaN, TcSetting = double.NaN, TcToggle = double.NaN;
        public bool PitLimiter { get { return (EngineWarnings & 0x10) != 0; } }
        public Conditions Cond = new Conditions();
        public string Yaml;              // non-null when session info changed
        public string Sim = Sims.IRacing;
        public double PosX = double.NaN, PosY = double.NaN;   // world position in metres (east, north); NaN when the sim has none (live iRacing)
        public List<FieldLap> FieldLaps;  // LMU: other cars' laps that just finished (null otherwise)
        // tyres (LMU, AC), order FL FR RL RR, °C / kPa; null when the sim doesn't send them
        public double[] TyreI, TyreM, TyreO, TyreCarcass, TyrePress;
        // the sim's own lap timer (AC, AC EVO): seconds into the timed lap, NaN when the sim has none;
        // SimTimerStart = the game started timing a lap on this frame (its timer restarted, or began counting from 0)
        public double SimLapTime = double.NaN;
        public bool SimTimerStart;
    }

    public class OverlayState
    {
        public string Status = "Waiting for a simulator…";
        public string RefLabel = "";
        public double Delta = double.NaN, DeltaTrend;
        public double Pct, SpeedKph, RefSpeedKph, Brake, Thr, RefBrake, RefThr;
        public int Gear, RefGear;
        public double[] HistPct = new double[0], HistV = new double[0], HistBrake = new double[0], HistThr = new double[0], HistAbs = new double[0];
        public bool Abs;
        public LapTrace Ref;
        public double TrackLengthM;       // from the reference, else from the sim's session info (live traces work without a reference)
        public List<Corner> Corners = new List<Corner>();
        public string NextName = "", NextTip = "";
        public string NextRef = "";       // reference point for the current phase, e.g. "26 m before turn-in, 1.3 s after Village"
        public double NextDist = double.NaN;
        public bool BrakeNow;
        public string LastVerdict = "";
        public CornerAnalyzer.Sev LastSev;
        public DateTime LastVerdictAt = DateTime.MinValue;
        public string LastLap = "";

        // coach overlay: what to do next
        public string Phase = "";              // "BRAKE", "LIFT", "THROTTLE" or ""
        public double PhaseDist = double.NaN;  // metres to the reference point
        public string PhaseCorner = "";
        public double PhaseFrac;               // 0..1 progress of the countdown

        // pseudo driver: what the reference group does at this exact spot
        public double Steer, RefSteer, SteerMax = 1;
    }

    public class Coach
    {
        public Action<string> Log = delegate { };
        public event Action<SessionContext> SessionChanged = delegate { };
        public event Action<LapRecord> LapCompleted = delegate { };
        /// Countdown into a brake point: 3 = ~1 s out, 2 = ~0.5 s, 1 = brake now.
        public event Action<int> BrakeCue = delegate { };
        /// Short spoken-style feedback after a corner that needs work.
        public event Action<string> SpokenFeedback = delegate { };
        int _cueCorner = -1, _cueStage = 99;
        double _steerMax = 1;

        public string DataRoot;
        public SessionContext Ctx;
        public string Yaml = "";          // latest session info from iRacing (includes the loaded setup)
        public LapTrace Ref;
        public List<LapTrace> RefMembers = new List<LapTrace>();   // the group's individual laps (empty for a single-lap reference)
        public List<Corner> Corners = new List<Corner>();
        public LapHistory History;
        public Dictionary<int, CornerInsight> Insights = new Dictionary<int, CornerInsight>();
        public Conditions LiveCond = new Conditions();

        readonly object _lock = new object();
        OverlayState _state = new OverlayState();

        List<Sample> _cur = new List<Sample>(8000);
        // what the overlay draws behind the car: keeps going across the start/finish line (the lap buffer above restarts there)
        readonly Queue<Sample> _trail = new Queue<Sample>(1000);
        const int TrailMax = 900;
        bool _curValid;
        double _prevPct = -1, _prevTime, _lapStart = double.NaN;
        int _evaluated;           // corners already judged this lap
        List<CornerResult> _curResults = new List<CornerResult>();
        readonly Queue<KeyValuePair<double, double>> _deltaHist = new Queue<KeyValuePair<double, double>>();
        string _ctxKey = "";
        int _ctxSession = -1;

        public Coach(string dataRoot) { DataRoot = dataRoot; }

        public OverlayState Snapshot() { lock (_lock) return _state; }

        /// History patterns are grouped by reference kind: Garage 61 groups are re-picked over time,
        /// but offsets are measured against the group's window so they stay comparable.
        public string RefId
        {
            get
            {
                if (Ref == null) return "";
                if (Ref.Source == "own") return "own-best";
                if (Ref.Source == "group") return "group";
                return Ref.Source + ":" + Ref.Id;
            }
        }

        /// Car/track details next to the history, so a past session can be reopened with iRacing closed.
        void SaveSessionInfo(SessionContext ctx)
        {
            try
            {
                var d = new Dictionary<string, object>
                {
                    { "CarPath", ctx.CarPath }, { "CarName", ctx.CarName }, { "CarId", ctx.CarId }, { "TrackDir", ctx.TrackDir },
                    { "TrackDisplay", ctx.TrackDisplay }, { "TrackConfig", ctx.TrackConfig }, { "TrackId", ctx.TrackId }, { "TrackLengthM", ctx.TrackLengthM }
                };
                if (!ctx.IsIRacing) d["Sim"] = ctx.Sim;
                System.IO.File.WriteAllText(System.IO.Path.Combine(History.Dir, "session.json"), new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(d));
            }
            catch { }
        }

        /// Review mode: open a past car/track without iRacing. A live session replaces it as soon as iRacing connects.
        public void LoadOffline(SessionContext ctx)
        {
            lock (_lock)
            {
                Ctx = ctx; Yaml = "";
                _ctxKey = "offline:" + ctx.Key; _ctxSession = -1;
                Ref = null; TimingBoard.SetTimeMap(null); RefMembers = new List<LapTrace>(); Corners = new List<Corner>(); Insights = new Dictionary<int, CornerInsight>();
                History = new LapHistory(DataRoot, ctx);
            }
            ResetLap(false);
            Offline = true;
        }
        public bool Offline;

        public void SetReference(LapTrace t) { SetReference(t, null); }

        /// t = the lap to compare against (consensus lap for a group); members = the group's laps.
        public void SetReference(LapTrace t, IList<LapTrace> members)
        {
            lock (_lock)
            {
                if (Ctx != null && Ctx.TrackLengthM > 0 && t.Source != "own")
                {
                    t.SetLength(Ctx.TrackLengthM);
                    if (members != null) foreach (var m in members) m.SetLength(Ctx.TrackLengthM);
                }
                var corners = CornerAnalyzer.Detect(t);
                CornerAnalyzer.ComputeBands(corners, t, members);
                if (Ctx != null) CornerNames.Apply(corners, Ctx.TrackKey, t.LengthM);
                _steerMax = Math.Max(0.2, t.Steer.Select(Math.Abs).OrderByDescending(x => x).Skip(LapTrace.N / 100).First());
                Ref = t;
                TimingBoard.SetTimeMap(t);
                RefMembers = members != null ? members.ToList() : new List<LapTrace>();
                Corners = corners;
                RefreshInsights();
            }
            Log(string.Format(CultureInfo.InvariantCulture, "Reference: {0} ({1}), {2} corners: {3}",
                t.Label, GhostInstaller.FormatLapTime(t.LapTime), Corners.Count,
                string.Join(", ", Corners.Select(c => c.Name + (c.CustomName.Length > 0 ? " " + c.CustomName : "") + "@" +
                    (c.GroupSize > 1 ? c.BrakeAbsLo.ToString("0") + "-" + c.BrakeAbsHi.ToString("0") : (c.BrakePct * t.LengthM).ToString("0")) +
                    "m" + (c.Braked ? "" : "(lift)")))));
        }

        /// No reference (e.g. it was driven in other conditions); your next clean lap becomes one.
        public void ClearReference()
        {
            TimingBoard.SetTimeMap(null);
            lock (_lock) { Ref = null; RefMembers = new List<LapTrace>(); Corners = new List<Corner>(); Insights = new Dictionary<int, CornerInsight>(); }
        }

        public void RefreshInsights()
        {
            if (History == null || Ref == null) return;
            Insights = History.Analyze(RefId, 25, Corners);
        }

        public void Process(Frame f)
        {
            if (!f.Connected) { if (!Offline) Publish("Waiting for a simulator…", f, double.NaN); _prevPct = -1; return; }
            if (Offline && f.Yaml == null) return;     // reviewing a past session until iRacing sends session info
            Offline = false;
            LiveCond = f.Cond;
            if (f.Yaml != null)
            {
                Yaml = f.Yaml;
                var ctx = SessionContext.Parse(f.Yaml, f.SessionNum);
                if (ctx.Key != _ctxKey || f.SessionNum != _ctxSession)
                {
                    bool sameCombo = ctx.Key == _ctxKey;
                    _ctxKey = ctx.Key; _ctxSession = f.SessionNum;
                    Ctx = ctx;
                    ResetLap(false);
                    if (!sameCombo)
                    {
                        lock (_lock) { Ref = null; TimingBoard.SetTimeMap(null); Corners = new List<Corner>(); Insights = new Dictionary<int, CornerInsight>(); }
                        History = new LapHistory(DataRoot, ctx);
                        SaveSessionInfo(ctx);
                    }
                    Log("Session: " + ctx.Describe() + " | " + ctx.EventType + "/" + ctx.SessionType + " | " + LiveCondSummary(ctx));
                    SessionChanged(ctx);
                }
                else Ctx = ctx;
            }
            if (Ctx == null) return;
            int prevState = _prevState; _prevState = f.SessionState;

            if (!f.OnTrack) { ResetLap(false); _trail.Clear(); Publish(Ref == null ? "In garage, no reference yet" : "In garage", f, double.NaN); return; }

            double pct = f.Pct;
            // Nürburgring layouts that start from the pits: the game's timer says when the lap starts and ends
            bool timed = Ctx.TimedByGame && !double.IsNaN(f.SimLapTime);
            if (timed && f.SimTimerStart)
            {
                double tc = f.SessionTime - f.SimLapTime;
                if (!double.IsNaN(_lapStart)) FinishLap(tc);
                StartLap(tc);
            }
            if (_prevPct >= 0)
            {
                double dp = pct - _prevPct;
                // a jump further than the car could drive since the last sample = reset, tow or teleport
                // (catches short "reset to track" jumps too, not only big tows)
                double dt = Math.Max(0, f.SessionTime - _prevTime);
                double len = Ctx != null && Ctx.TrackLengthM > 0 ? Ctx.TrackLengthM : 4000;
                double lim = Math.Max(Math.Min(0.03, Math.Max(0.004, dt * 95 / len * 1.5)), Sims.PositionJitterM(Ctx.Sim) / len);
                bool wrap = _prevPct > 0.85 && pct < 0.15;
                if (wrap && (1 - _prevPct) + pct > lim) { wrap = false; dp = lim * 2; }   // teleported forward over the line
                if ((timed && wrap) || (timed && f.SimTimerStart)) { }    // a lap the game just started isn't spoiled by the jump to its start; crossing the lap-distance zero doesn't start or end a lap here: the game's timer does
                else if (timed && (dp > lim || dp < -lim) && _prevPct > 0.95 && !double.IsNaN(_lapStart))
                {
                    // put back to the start after finishing a point-to-point lap: that lap is done
                    FinishLap(_prevTime);
                    _lapStart = double.NaN;
                }
                else if (wrap)
                {
                    // crossed start/finish: interpolate the crossing time
                    double frac = (1 - _prevPct) / Math.Max(1e-6, (1 - _prevPct) + pct);
                    double tc = _prevTime + frac * (f.SessionTime - _prevTime);
                    if (!double.IsNaN(_lapStart)) FinishLap(tc);
                    StartLap(tc);
                }
                else if (dp > lim || dp < -lim)
                {
                    // the lap is spoiled and won't be logged or saved (sector practice with a teleport app would otherwise
                    // fill the log with short junk laps). The delta restarts from here as if you were on the reference's
                    // pace at this point, so it works as a sector timer while practising a stretch over and over.
                    _jumped = true;
                    // say so once in a while, so laps never vanish without a word
                    if (!double.IsNaN(_lapStart) && _curValid && (DateTime.UtcNow - _lastJumpLog).TotalSeconds > 60)
                    {
                        _lastJumpLog = DateTime.UtcNow;
                        Log(string.Format(CultureInfo.InvariantCulture, "Lap not timed: the car jumped {0:0} m (reset, tow or teleport){1}.", Math.Abs(dp) * len, Near(pct)));
                    }
                    Invalidate("reset / tow", true);
                    _trail.Clear(); _deltaHist.Clear();
                    if (Ref != null && !double.IsNaN(_lapStart)) _lapStart = f.SessionTime - Ref.TimeAt(pct);
                }
            }
            _prevPct = pct; _prevTime = f.SessionTime;

            // race start: a grid past the start line (LMU at Spa, for one) never crosses it before lap 1 ends, so the
            // green flag starts lap 1 instead. It's recorded (delta, Telemetry page) but never counted: a standing or
            // rolling start isn't a lap to learn from.
            bool green = Sims.HasRaceState(Ctx.Sim) ? Sims.BeforeStart(Ctx.Sim, prevState) && Sims.Green(Ctx.Sim, f.SessionState)
                                                    : !timed && f.SimTimerStart && !double.IsNaN(f.SimLapTime);
            if (green && Ctx.Kind == "Race" && f.LapCompleted == 0 && pct < 0.5 && !f.OnPitRoad
                && (double.IsNaN(_lapStart) || f.SessionTime - _lapStart > 20))     // not the line crossing just before
            {
                StartLap(Sims.HasRaceState(Ctx.Sim) ? f.SessionTime : f.SessionTime - f.SimLapTime);
                _raceStart = true; _curValid = false; _invalidReason = "race start, lap 1 isn't counted";
                _trail.Clear(); _deltaHist.Clear();
            }

            if (f.OnPitRoad) { if (!timed) Invalidate("pit lane"); _stintLap = 0; }    // timed by the game: the pits are before the timed lap
            if (f.Surface == 0) Invalidate("off track" + Near(pct));
            if (_lapIncidents0 < 0) _lapIncidents0 = f.Incidents;
            if (f.Incidents > _lapIncidents0) Invalidate("incident +" + (f.Incidents - _lapIncidents0) + "x" + Near(pct));

            // bailed / spun: well below the reference speed for more than 1.5 s
            if (Ref != null && !double.IsNaN(_lapStart) && _curValid)
            {
                double rv = Ref.SpeedAt(pct);
                if (rv > 15 && f.Speed < 0.7 * rv)
                {
                    if (double.IsNaN(_slowSince)) _slowSince = f.SessionTime;
                    else if (f.SessionTime - _slowSince > 1.5)
                        Invalidate(string.Format(CultureInfo.InvariantCulture, "spun or backed off, {0:0} km/h where the reference does {1:0}{2}", f.Speed * 3.6, rv * 3.6, Near(pct)));
                }
                else _slowSince = double.NaN;
            }

            double t = double.IsNaN(_lapStart) ? double.NaN : f.SessionTime - _lapStart;
            var smp = new Sample { Pct = pct, T = t, V = f.Speed, Brake = f.Brake, Thr = f.Thr, Steer = f.Steer, Gear = f.Gear, Abs = f.Abs ? 1 : 0 };
            if (!double.IsNaN(f.PosX) && !double.IsNaN(f.PosY)) WorldPos.ToLatLon(f.PosX, f.PosY, out smp.Lat, out smp.Lon);
            _cur.Add(smp);
            _trail.Enqueue(smp);
            while (_trail.Count > TrailMax) _trail.Dequeue();

            double delta = double.NaN;
            if (Ref != null && !double.IsNaN(t)) delta = t - Ref.TimeAt(pct);

            if (Ref != null && !double.IsNaN(_lapStart)) EvaluateCorners(pct);
            Publish(_curValid || double.IsNaN(_lapStart) ? "" : _jumped ? (Ref != null ? "Reset: delta counts from the reset point" : "Reset: lap not timed")
                    : "Lap ignored: " + _invalidReason, f, delta);
        }

        // ---------------- lap filtering ----------------
        string _invalidReason = "";
        int _lapIncidents0 = -1;
        double _slowSince = double.NaN;

        /// Marks the current lap as not representative (it won't count for patterns, best lap or saved traces).
        void Invalidate(string reason, bool quiet = false)
        {
            if (!_curValid) return;
            _curValid = false;
            _invalidReason = reason;
            if (!double.IsNaN(_lapStart) && !quiet) Log("Lap ignored: " + reason);
        }
        bool _raceStart;          // lap 1 of a race, started at the green flag (see Process): saved apart, never counted
        int _prevState = -1;
        bool _jumped;             // reset / tow / teleport this lap: it's dropped (logged at most once a minute)
        DateTime _lastJumpLog = DateTime.MinValue;

        string Near(double pct)
        {
            if (Corners == null || Corners.Count == 0 || Ref == null) return "";
            var c = Corners.OrderBy(k => Math.Abs(RelM(k.ApexPct, pct, Ref.LengthM))).First();
            return Math.Abs(RelM(c.ApexPct, pct, Ref.LengthM)) < 400 ? " near " + c.Label : "";
        }

        string LiveCondSummary(SessionContext ctx)
        {
            var c = LiveCond;
            if (double.IsNaN(c.TrackTempC)) c = ctx.StaticConditions;
            return c.ToString();
        }

        void StartLap(double t)
        {
            _cur = new List<Sample>(8000);
            _curResults = new List<CornerResult>();
            _evaluated = 0;
            _lapStart = t;
            _stintLap++; _spokenThisLap = 0;
            _curValid = true; _jumped = false; _raceStart = false;
            _invalidReason = "";
            _lapIncidents0 = -1;          // re-read on the next frame
            _slowSince = double.NaN;
        }

        void ResetLap(bool keepValid)
        {
            _cur = new List<Sample>(8000);
            _curResults = new List<CornerResult>();
            _evaluated = 0;
            _lapStart = double.NaN;
            _stintLap = 0; _saidAt.Clear();
            _curValid = keepValid; _jumped = false; _raceStart = false;
            _invalidReason = keepValid ? "" : "joined mid-lap";
            _lapIncidents0 = -1;
            _slowSince = double.NaN;
            _prevPct = -1;
        }

        // ---- spoken feedback: only when it's likely to help ----
        int _stintLap;                                   // laps started since leaving the pits / joining (1 = out lap or first lap)
        int _spokenThisLap;
        readonly Dictionary<int, int> _saidAt = new Dictionary<int, int>();   // corner -> stint lap it was last spoken on
        public Func<bool> TyresCold = () => false;       // set by the controller (LMU, AC)

        /// A spoken cue only when:
        ///  * not the out lap / first lap, and the tyres aren't cold
        ///  * the corner cost real time on this lap AND it's a pattern (it costs time on average over your recent laps)
        ///  * that corner wasn't spoken about in the last 3 laps, and at most 2 cues per lap
        bool WorthSaying(Corner c, CornerResult r)
        {
            if (_stintLap < 2 || TyresCold()) return false;
            if (_spokenThisLap >= 2) return false;
            if (CornerAnalyzer.NetLoss(r) < 0.08) return false;
            CornerInsight ci;
            if (Insights == null || !Insights.TryGetValue(c.Number, out ci) || ci.Laps < 3 || ci.AvgLoss < 0.05) return false;
            int last;
            if (_saidAt.TryGetValue(c.Number, out last) && _stintLap - last < 3) return false;
            return true;
        }

        void EvaluateCorners(double pct)
        {
            if (_cur.Count < 10 || _cur[0].Pct > (Ctx != null && Ctx.TimedByGame ? 0.06 : 0.02)) return;
            // each corner is judged once the straight after it is (mostly) done, so a fast entry that costs the exit isn't praised
            while (_evaluated < Corners.Count && Corners[_evaluated].EndPct < 0.995 && CornerAnalyzer.JudgePct(Corners[_evaluated], Ref.LengthM) <= pct)
            {
                var c = Corners[_evaluated];
                _evaluated++;
                if (!_curValid) continue;
                var partial = LapTrace.FromSamples(_cur, Ref.LengthM, true);
                var r = CornerAnalyzer.Compare(c, partial, Ref);
                r.ZoneLoss = CornerAnalyzer.LossTo(c, partial, Ref, CornerAnalyzer.JudgePct(c, Ref.LengthM));
                _curResults.Add(r);
                CornerAnalyzer.Sev sev;
                string v = CornerAnalyzer.Verdict(c, r, out sev);
                lock (_lock) { _lastVerdict = v; _lastSev = sev; _lastVerdictAt = DateTime.Now; }
                if (sev != CornerAnalyzer.Sev.Good && WorthSaying(c, r))
                {
                    // say the habit seen over your recent laps (more reliable than this one lap), else this lap's main issue
                    CornerInsight pat;
                    bool exitIssue = CornerAnalyzer.NetLoss(r) - r.TimeLoss >= 0.08;
                    string spoken = !exitIssue && Insights != null && Insights.TryGetValue(c.Number, out pat) && pat.Short.Length > 0
                        ? (c.CustomName.Length > 0 ? c.CustomName.Replace("/", " ") : "Turn " + c.Number) + ", " + pat.Short.Replace(" m ", " metres ")
                        : CornerAnalyzer.Spoken(c, r);
                    if (spoken.Length > 0)
                    {
                        SpokenFeedback(spoken);
                        _saidAt[c.Number] = _stintLap; _spokenThisLap++;
                    }
                }
            }
        }
        string _lastVerdict = ""; CornerAnalyzer.Sev _lastSev; DateTime _lastVerdictAt = DateTime.MinValue; string _lastLap = "";

        void FinishLap(double crossTime)
        {
            if (_jumped) return;      // reset / teleported during the lap: not a lap, nothing to log or save
            double lapTime = crossTime - _lapStart;
            bool timedLap = Ctx != null && Ctx.TimedByGame;
            bool complete = _cur.Count > 100 && (timedLap ? _cur[_cur.Count - 1].Pct - _cur[0].Pct > 0.9
                                                          : _cur[0].Pct < (_raceStart ? 0.5 : 0.02) && _cur[_cur.Count - 1].Pct > 0.98);
            if (!complete) return;
            // whole-lap sanity: way off the reference pace means something went wrong even without a single bad spot
            if (_curValid && Ref != null && Ref.Source != "own" && lapTime > Ref.LapTime * 1.06)
                Invalidate(string.Format(CultureInfo.InvariantCulture, "{0:0.0}% off the reference pace", (lapTime / Ref.LapTime - 1) * 100));
            bool valid = _curValid;
            // close the lap at pct=1 so the trace spans the full lap
            var last = _cur[_cur.Count - 1];
            _cur.Add(new Sample { Pct = 1.0, T = lapTime, V = last.V, Brake = last.Brake, Thr = last.Thr, Steer = last.Steer, Gear = last.Gear, Lat = last.Lat, Lon = last.Lon });
            double len = Ref != null ? Ref.LengthM : Ctx.TrackLengthM;
            var trace = LapTrace.FromSamples(_cur, len, false);
            trace.LapTime = lapTime;

            var rec = new LapRecord
            {
                When = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                LapTime = lapTime, Valid = valid, RefId = RefId, V = 3, Reason = valid ? "" : _invalidReason,
                RefLapTime = Ref != null ? Ref.LapTime : double.NaN,
                RefLength = Ref != null ? Ref.LengthM : 0,
                TrackTemp = LiveCond.TrackTempC
            };
            if (Ref != null)
            {
                // re-judge every corner on the complete lap (also those past the line)
                foreach (var c in Corners) rec.Corners.Add(CornerAnalyzer.Compare(c, trace, Ref));
            }
            string deltaTxt = Ref != null ? string.Format(CultureInfo.InvariantCulture, " ({0:+0.000;-0.000} vs ref)", lapTime - Ref.LapTime) : "";
            Log("Lap " + GhostInstaller.FormatLapTime(lapTime) + deltaTxt + (valid ? "" : " [ignored: " + _invalidReason + "]"));
            lock (_lock) _lastLap = GhostInstaller.FormatLapTime(lapTime) + deltaTxt + (valid ? "" : " ✗");

            if (History != null)
            {
                bool newBest = valid && (double.IsNaN(History.BestValidLap) || lapTime < History.BestValidLap);
                History.Add(rec);
                if (_raceStart)
                {
                    try
                    {
                        trace.Source = "own"; trace.Id = "start";
                        trace.Label = "Race start lap " + GhostInstaller.FormatLapTime(lapTime) + " " + DateTime.Now.ToString("HH:mm");
                        History.SaveStartLapTrace(trace, DateTime.Now);
                    }
                    catch (Exception ex) { Log("Could not save lap trace: " + ex.Message); }
                }
                if (valid)
                {
                    try
                    {
                        trace.Source = "own"; trace.Id = "lap";
                        trace.Label = "Lap " + GhostInstaller.FormatLapTime(lapTime) + " " + DateTime.Now.ToString("HH:mm");
                        History.SaveLapTrace(trace, DateTime.Now);
                    }
                    catch (Exception ex) { Log("Could not save lap trace: " + ex.Message); }
                }
                if (newBest)
                {
                    trace.Source = "own"; trace.Id = "best"; trace.Label = "Your best " + GhostInstaller.FormatLapTime(lapTime);
                    trace.Save(History.BestLapPath);
                }
                // faster than the own lap you're comparing with (in today's conditions): it becomes the reference
                if (valid && (Ref == null || (Ref.Source == "own" && lapTime < Ref.LapTime - 0.001)))
                {
                    trace.Source = "own"; trace.Id = "best";
                    trace.Label = "Your best " + GhostInstaller.FormatLapTime(lapTime) + (newBest ? "" : " today");
                    Log(newBest ? "New personal best, now your reference." : "Fastest lap in today's conditions, now your reference.");
                    SetReference(trace);
                }
                RefreshInsights();
            }
            LapCompleted(rec);
        }

        const double CountdownM = 300;

        static double RelM(double target, double now, double L)
        {
            double d = target - now;
            if (d < -0.5) d += 1; else if (d > 0.5) d -= 1;
            return d * L;
        }

        /// Brake (or lift) countdown before each corner, then throttle countdown until the group gets back on power.
        void ComputePhase(OverlayState s, Frame f)
        {
            double L = Ref.LengthM;
            Corner hit = null;
            foreach (var c in Corners)
            {
                double toBrake = RelM(c.BrakePct, f.Pct, L);
                if (toBrake > 0 && toBrake <= CountdownM)
                {
                    s.Phase = c.Braked ? "BRAKE" : "LIFT"; s.PhaseDist = toBrake; s.PhaseFrac = 1 - toBrake / CountdownM; hit = c; break;
                }
                double toThr = RelM(c.ThrottlePct, f.Pct, L);
                double span = Math.Max(1, RelM(c.ThrottlePct, c.BrakePct, L));
                if (toBrake <= 0 && toThr > 0 && toThr <= span + 1)
                {
                    s.Phase = "THROTTLE"; s.PhaseDist = toThr; s.PhaseFrac = 1 - toThr / span; hit = c; break;
                }
            }
            if (hit != null)
            {
                s.PhaseCorner = hit.Label;
                s.NextRef = RefShort(hit, s.Phase == "THROTTLE");
                CornerInsight ci;
                if (Insights.TryGetValue(hit.Number, out ci) && s.Phase != "THROTTLE") s.NextTip = ci.Short;
            }

            // audio countdown into the brake point (time-based so it adapts to speed)
            if (hit != null && s.Phase != "THROTTLE" && hit.Braked)
            {
                if (hit.Number != _cueCorner) { _cueCorner = hit.Number; _cueStage = 99; }
                double tt = s.PhaseDist / Math.Max(5, f.Speed);
                int stage = tt <= 0.06 ? 1 : tt <= 0.5 ? 2 : tt <= 1.0 ? 3 : 99;
                if (stage < _cueStage) { _cueStage = stage; if (stage <= 3) BrakeCue(stage); }
            }
            else if (hit == null) _cueCorner = -1;

            // throttle point: one cue as you reach where the fast drivers get back on the power
            if (hit != null && s.Phase == "THROTTLE")
            {
                double tt = s.PhaseDist / Math.Max(5, f.Speed);
                if (tt <= 0.08 && _thrCueCorner != hit.Number) { _thrCueCorner = hit.Number; ThrottleCue(); }
            }
            else if (hit == null) _thrCueCorner = -1;
        }
        int _thrCueCorner = -1;

        readonly Dictionary<string, string> _refShort = new Dictionary<string, string>();
        /// Short reference point for the overlay: before the brake point it's measured from the turn-in and the previous
        /// corner, after it from the apex. Cached per corner (cleared when the reference changes).
        string RefShort(Corner c, bool throttle)
        {
            string key = c.Number + (throttle ? "t" : "b") + "|" + RefId;
            string v;
            if (_refShort.TryGetValue(key, out v)) return v;
            var ic = CultureInfo.InvariantCulture;
            double L = Ref.LengthM;
            Func<double, double, double> M = (a, b) => { double d = b - a; if (d < -0.5) d += 1; else if (d > 0.5) d -= 1; return d * L; };
            if (throttle)
            {
                double t = M(c.ApexPct, c.ThrottlePct);
                v = Math.Abs(t) < 8 ? "throttle at the apex" : string.Format(ic, "throttle {0:0} m {1} the apex", Math.Abs(t), t > 0 ? "after" : "before");
            }
            else
            {
                var parts = new List<string>();
                double toTurn = M(c.BrakePct, c.TurnInPct);
                if (toTurn > 15) parts.Add(string.Format(ic, "{0:0} m before turn-in", toTurn));
                var prev = Corners.Where(k => k.Number != c.Number).OrderBy(k => { double d = M(k.EndPct, c.BrakePct); return d < 0 ? 1e9 : d; }).FirstOrDefault();
                if (prev != null)
                {
                    double gs = Ref.TimeAt(c.BrakePct) - Ref.TimeAt(prev.EndPct), gm = M(prev.EndPct, c.BrakePct);
                    if (gm > 20 && gm < 700 && gs > 0)
                        parts.Add(string.Format(ic, "{0:0.0} s after {1}", gs, prev.CustomName.Length > 0 ? prev.CustomName : prev.Label));
                }
                v = string.Join(", ", parts);
            }
            _refShort[key] = v;
            return v;
        }
        /// Reached the fast drivers' throttle point (for the "throttle beep").
        public event Action ThrottleCue = delegate { };

        void Publish(string status, Frame f, double delta)
        {
            var s = new OverlayState();
            s.Status = status;
            s.Pct = f.Pct; s.SpeedKph = f.Speed * 3.6; s.Brake = f.Brake; s.Thr = f.Thr; s.Gear = f.Gear;
            s.Delta = delta;
            s.Steer = f.Steer; s.SteerMax = _steerMax;

            // delta trend over the last ~0.5 s
            if (!double.IsNaN(delta))
            {
                _deltaHist.Enqueue(new KeyValuePair<double, double>(f.SessionTime, delta));
                while (_deltaHist.Count > 0 && f.SessionTime - _deltaHist.Peek().Key > 0.5) _deltaHist.Dequeue();
                s.DeltaTrend = delta - _deltaHist.Peek().Value;
            }
            else _deltaHist.Clear();

            var trail = _trail.ToArray();
            int n = trail.Length;
            s.HistPct = new double[n]; s.HistV = new double[n]; s.HistBrake = new double[n]; s.HistThr = new double[n]; s.HistAbs = new double[n];
            for (int i = 0; i < n; i++)
            {
                var x = trail[i];
                s.HistPct[i] = x.Pct; s.HistV[i] = x.V; s.HistBrake[i] = x.Brake; s.HistThr[i] = x.Thr; s.HistAbs[i] = x.Abs;
            }
            s.Abs = f.Abs;

            lock (_lock)
            {
                s.Ref = Ref;
                s.TrackLengthM = Ref != null && Ref.LengthM > 0 ? Ref.LengthM : Ctx != null && Ctx.TrackLengthM > 0 ? Ctx.TrackLengthM : 0;
                s.Corners = Corners;
                if (Ref != null)
                {
                    s.RefLabel = Ref.Label;
                    s.RefSpeedKph = Ref.SpeedAt(f.Pct) * 3.6;
                    s.RefBrake = Ref.BrakeAt(f.Pct); s.RefThr = Ref.ThrAt(f.Pct); s.RefGear = Ref.GearAt(f.Pct);
                    s.RefSteer = Ref.SteerAt(f.Pct);
                    ComputePhase(s, f);
                    // next braking zone within 350 m
                    foreach (var c in Corners)
                    {
                        double d = (c.BrakePct - f.Pct); if (d < -0.5) d += 1;
                        double m = d * Ref.LengthM;
                        if (m > -20 && m < 350)
                        {
                            s.NextName = c.Label; s.NextDist = m;
                            s.BrakeNow = m <= 8 && m > -20;
                            CornerInsight ci;
                            s.NextTip = Insights.TryGetValue(c.Number, out ci) ? ci.Short : "";
                            break;
                        }
                    }
                }
                else if (s.Status.Length == 0)
                    s.Status = Ctx != null && Ctx.IsIRacing ? "No reference yet: drive a clean lap or set a Garage 61 token" : "No reference yet: drive a clean lap or load reference laps";
                s.LastVerdict = _lastVerdict; s.LastSev = _lastSev; s.LastVerdictAt = _lastVerdictAt; s.LastLap = _lastLap;
                _state = s;
            }
        }
    }
}
