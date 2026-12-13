// Sector times for LMU, Assetto Corsa and AC EVO (iRacing has its own): each sector's time with its delta to your
// all-time best lap's split, coloured like iRacing's timing (purple = all-time best sector, green = session best,
// yellow = slower), plus your all-time best lap and the optimal lap (sum of your best sectors), per car/track.
//  * Sector lines come from the sim when it reports them (LMU: 3 sectors, AC: the track's own sectors), learned as
//    lap-distance points so crossings are timed exactly; AC EVO reports none, so its lap is split in three equal parts.
//  * A sector only counts when it's clean: no pit lane, no wheels off, no track-limits / incident, no reset, started on time.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    /// Saved per car/track (history\...\sectors.json). -1 / 0 mean "unknown" (the JSON writer can't store NaN).
    public class SectorRecord
    {
        public int Count;
        public List<double> Bounds = new List<double>();          // lap fraction where sector k+1 starts (Count-1 entries, -1 = not learned)
        public List<double> Best = new List<double>();            // all-time best time of each sector (0 = none)
        public double BestLap;                                    // all-time best clean lap (0 = none)
        public List<double> BestLapSectors = new List<double>();  // that lap's sector times
        public string BestLapWhen = "";
        // how the time builds up through each sector in the lap that set its best (41 points, 0..1): the live optimal delta
        public List<List<double>> Shape = new List<List<double>>();
        // how the time builds up over the whole best lap (201 points, 0..1 of the lap time): the live best-lap delta
        public List<double> BestLapShape = new List<double>();
    }

    /// What the overlay and the Laps page show (a new object every update, never changed afterwards).
    public class SectorState
    {
        public bool Active;
        public int Count;
        public int CurIdx = -1;                 // sector you're in (-1 = no timed lap yet)
        public double CurRunning = double.NaN;  // time in the current sector so far
        public double LapRunning = double.NaN;
        public double[] Cur = new double[0];    // this lap's finished sectors (NaN = not yet)
        public int[] CurKind = new int[0];      // 0 not clean, 1 slower, 2 session best, 3 all-time best
        public double[] Last = new double[0];
        public int[] LastKind = new int[0];
        public double LastLap = double.NaN;
        public bool LastLapClean;
        public double[] SessionBest = new double[0], AllBest = new double[0], BestLapSectors = new double[0];
        public double SessionBestLap = double.NaN, AllBestLap = double.NaN;
        public double Optimal = double.NaN, SessionOptimal = double.NaN;
        public string Note = "";
        public bool Equal;                      // sectors are equal thirds (the sim reports none)
        public bool IRacingLines;               // iRacing's sector lines for this track
        public bool Custom;                     // your own sector lines for this track (sector editor)
        public bool Wet;                        // bests for wet conditions are in use
        public double OptimalDelta = double.NaN;// live: this lap so far vs the optimal lap (your best sectors), in these conditions
        public double SessionOptimalDelta = double.NaN;   // live: vs this session's best sectors
        public double BestLapDelta = double.NaN;          // live: vs your all-time best lap
        public double SessionBestLapDelta = double.NaN;   // live: vs this session's best lap

        /// Delta of a finished sector to the all-time best lap's split (NaN if there's no best lap yet).
        public double DeltaToBestLap(int k, double t)
        {
            return k < BestLapSectors.Length && !double.IsNaN(BestLapSectors[k]) && !double.IsNaN(t) ? t - BestLapSectors[k] : double.NaN;
        }
        /// Current lap vs the best lap, through the sectors finished so far.
        public double LapDeltaSoFar
        {
            get
            {
                double d = 0; bool any = false;
                for (int k = 0; k < Cur.Length; k++)
                {
                    if (double.IsNaN(Cur[k])) break;
                    double x = DeltaToBestLap(k, Cur[k]);
                    if (double.IsNaN(x)) return double.NaN;
                    d += x; any = true;
                }
                return any ? d : double.NaN;
            }
        }
    }

    public class SectorTimer
    {
        public Action<string> Log = delegate { };
        public SectorState State = new SectorState();
        public event Action Changed = delegate { };

        string _key = "", _file;
        SectorRecord _rec;
        int _count;
        bool _equal, _fixed;         // _fixed = iRacing's sector lines, or your own
        bool _custom;                // your own sector lines (CustomSectors)
        /// Where the car is now (lap fraction, NaN when not on track) and on which track (SessionContext.TrackKey), for the sector editor.
        public volatile string LiveTrackKey = "";
        double _livePct = double.NaN;
        public double LivePct { get { return _livePct; } }
        bool _wet, _wantWet;         // bests are kept apart for wet and dry
        string _dir;
        const int ShapeN = 40;
        readonly List<double> _sp = new List<double>(), _stt = new List<double>();   // (pct, time) through the current sector
        double[] _bounds;            // runtime copy of the boundaries (NaN = not known)
        double[] _sessBest; double _sessBestLap = double.NaN;
        List<double>[] _sessShape = new List<double>[0];      // shape of each session-best sector
        List<double> _sessLapShape;                            // shape of the session-best lap
        readonly List<double> _lp = new List<double>(), _lt = new List<double>();   // (pct, time) through the whole lap
        const int LapShapeN = 200;
        bool _timed;                                           // laps timed by the game (Nürburgring from the pits)

        // current lap
        double _prevPct = -1, _prevTime;
        int _prevSimIdx = -1;
        double _lapStart = double.NaN, _secStart = double.NaN;
        int _cur = -1;
        double[] _times; bool[] _clean; int[] _kind;
        double[] _last = new double[0]; int[] _lastKind = new int[0]; double _lastLap = double.NaN; bool _lastClean;
        bool _secClean;
        int _incidents = -1;

        /// Sims whose sector times GhostCoach shows (iRacing shows its own).
        public static bool Supported(string sim) { return sim == Sims.Lmu || sim == Sims.Ac || sim == Sims.AcEvo || sim == Sims.Ams2; }
        /// Sims whose sectors are timed: all of them (in iRacing only for the optimal-lap delta).
        public static bool Times(string sim) { return Supported(sim) || sim == Sims.IRacing || string.IsNullOrEmpty(sim); }

        public void Process(Frame f, SessionContext ctx)
        {
            if (ctx == null || !f.Connected || !Times(ctx.Sim)) { if (State.Active) Publish(false, ""); _prevPct = -1; _livePct = double.NaN; return; }
            LiveTrackKey = ctx.TrackKey;
            _livePct = f.OnTrack ? f.Pct : double.NaN;
            int simCount = f.SectorCount >= 2 && f.SectorIndex >= 0 ? f.SectorCount : 0;
            if (ctx.Key != _key || (!_fixed && simCount > 0 && (simCount != _count || _equal))) Load(ctx, simCount);
            // wet or dry bests (with some hysteresis); switched at the start of a lap
            if (f.Cond.WetnessPct >= 30) _wantWet = true; else if (f.Cond.WetnessPct < 20) _wantWet = false;
            if (!f.OnTrack) { AbortLap(); _prevPct = -1; if (_wantWet != _wet) SwitchConditions(); Publish(true, "In the garage"); return; }

            double pct = f.Pct, t = f.SessionTime;
            double L = ctx.TrackLengthM > 0 ? ctx.TrackLengthM : 4000;
            _timed = ctx.TimedByGame && !double.IsNaN(f.SimLapTime);
            if (_timed && f.SimTimerStart)
            {
                double tc = t - f.SimLapTime;
                if (_cur == _count - 1) CloseSector(tc);
                FinishLap(tc);
                if (_wantWet != _wet) SwitchConditions();
                StartLap(tc);
                _prevPct = -1;      // the jump to the start of the lap isn't a reset
            }

            // what spoils the sector you're in
            if (_incidents < 0) _incidents = f.Incidents;
            if (f.Incidents > _incidents) { _secClean = false; _incidents = f.Incidents; }
            if ((f.OnPitRoad && !_timed) || f.Surface == 0) _secClean = false;    // game-timed laps: the pits are before the lap

            if (_prevPct >= 0)
            {
                double lim0 = Math.Max(Math.Min(0.03, Math.Max(0.004, Math.Max(0, t - _prevTime) * 95 / L * 1.5)), Sims.PositionJitterM(ctx.Sim) / L);
                double dpx = pct - _prevPct;
                if (_timed && (dpx > lim0 || dpx < -lim0))
                {
                    // put back to the start after finishing a point-to-point lap: that lap is done; any other jump spoils it
                    if (_prevPct > 0.95 && _cur == _count - 1) { CloseSector(_prevTime); FinishLap(_prevTime); }
                    AbortLap();
                }
                else if (_timed && _prevPct > 0.85 && pct < 0.15) { }   // the game's timer starts and ends these laps, not the line
                else if (_prevPct > 0.85 && pct < 0.15 && (1 - _prevPct) + pct > lim0) AbortLap();     // teleported forward over the line
                else if (_prevPct > 0.85 && pct < 0.15)
                {
                    double frac = (1 - _prevPct) / Math.Max(1e-6, (1 - _prevPct) + pct);
                    double tc = _prevTime + frac * (t - _prevTime);
                    if (_cur == _count - 1) CloseSector(tc);
                    FinishLap(tc);
                    if (_wantWet != _wet) SwitchConditions();
                    StartLap(tc);
                }
                else
                {
                    double dt = Math.Max(0, t - _prevTime), dp = pct - _prevPct;
                    double lim = Math.Max(Math.Min(0.03, Math.Max(0.004, dt * 95 / L * 1.5)), Sims.PositionJitterM(ctx.Sim) / L);
                    if (dp > lim || dp < -lim) { AbortLap(); }          // reset / tow / teleport: this lap's timing is gone
                    else if (_cur >= 0 && _cur < _count - 1)
                    {
                        // next sector line: a known boundary crossed between the last frame and this one, or (first lap with a
                        // sim that reports sectors) the sim's own sector number moving on
                        int nx = _cur + 1;
                        double b = _bounds[nx - 1];
                        if (!double.IsNaN(b) && _prevPct < b && pct >= b)
                        {
                            double fr = (b - _prevPct) / Math.Max(1e-6, pct - _prevPct);
                            CloseSector(_prevTime + fr * (t - _prevTime));
                        }
                        else if (double.IsNaN(b) && simCount > 0 && f.SectorIndex == nx && _prevSimIdx == _cur)
                            CloseSector(t);
                    }
                }
            }
            // learn the sim's sector lines as lap fractions (so crossings can be interpolated, not tied to the sim's update rate)
            if (simCount > 0 && _prevSimIdx >= 0 && f.SectorIndex == _prevSimIdx + 1 && f.SectorIndex >= 1 && _prevPct >= 0 && Math.Abs(pct - _prevPct) < 0.02)
                LearnBound(f.SectorIndex - 1, pct);

            _prevPct = pct; _prevTime = t; _prevSimIdx = simCount > 0 ? f.SectorIndex : -1;

            // the path through the current sector, for the shape of a new best sector
            if (_cur >= 0 && _cur < _count && (_sp.Count == 0 || pct > _sp[_sp.Count - 1])) { _sp.Add(pct); _stt.Add(t); }
            if (_cur >= 0 && (_lp.Count == 0 || pct > _lp[_lp.Count - 1])) { _lp.Add(pct); _lt.Add(t); }

            var st = Build(true, "");
            if (_cur >= 0 && !double.IsNaN(_secStart)) { st.CurRunning = t - _secStart; st.LapRunning = t - _lapStart; }
            st.OptimalDelta = OptimalDelta(pct, t);
            st.SessionOptimalDelta = SectorsDelta(pct, t, k => _sessBest[k], k => k < _sessShape.Length ? _sessShape[k] : null);
            st.BestLapDelta = LapDelta(pct, t, _rec != null && _rec.BestLap > 0 ? _rec.BestLap : double.NaN, _rec != null ? _rec.BestLapShape : null);
            if (double.IsNaN(st.BestLapDelta) && _rec != null && _rec.BestLapSectors.Count == _count)
                st.BestLapDelta = SectorsDelta(pct, t, k => _rec.BestLapSectors[k], k => _rec.Shape[k]);      // older best lap, saved without its shape
            st.SessionBestLapDelta = LapDelta(pct, t, _sessBestLap, _sessLapShape);
            State = st;
        }

        double SecStart(int k) { return k == 0 ? 0 : _bounds[k - 1]; }
        double SecEnd(int k) { return k >= _count - 1 ? 1 : _bounds[k]; }

        /// This lap so far against the optimal lap (best sectors), placing the time inside the current sector with the
        /// shape of the lap that set that sector's best. NaN until every sector up to here has a best.
        double OptimalDelta(double pct, double t)
        {
            if (_rec == null || _cur < 0 || _cur >= _count || double.IsNaN(_secStart)) return double.NaN;
            double d = 0;
            for (int j = 0; j < _cur; j++)
            {
                if (double.IsNaN(_times[j]) || _rec.Best[j] <= 0) return double.NaN;
                d += _times[j] - _rec.Best[j];
            }
            if (_rec.Best[_cur] <= 0) return double.NaN;
            double a = SecStart(_cur), b = SecEnd(_cur);
            if (double.IsNaN(a) || double.IsNaN(b) || b - a < 0.005) return double.NaN;
            double u = Math.Max(0, Math.Min(1, (pct - a) / (b - a)));
            return d + (t - _secStart) - _rec.Best[_cur] * ShapeAt(_cur, u);
        }

        /// This lap so far against a lap made of the given sector times, each placed with its own shape. NaN when a sector has no time.
        double SectorsDelta(double pct, double t, Func<int, double> best, Func<int, List<double>> shape)
        {
            if (_rec == null || _cur < 0 || _cur >= _count || double.IsNaN(_secStart)) return double.NaN;
            double d = 0;
            for (int j = 0; j < _cur; j++)
            {
                double b0 = best(j);
                if (double.IsNaN(_times[j]) || double.IsNaN(b0) || b0 <= 0) return double.NaN;
                d += _times[j] - b0;
            }
            double bc = best(_cur);
            if (double.IsNaN(bc) || bc <= 0) return double.NaN;
            double a = SecStart(_cur), b = SecEnd(_cur);
            if (double.IsNaN(a) || double.IsNaN(b) || b - a < 0.005) return double.NaN;
            double u = Math.Max(0, Math.Min(1, (pct - a) / (b - a)));
            return d + (t - _secStart) - bc * Interp(shape(_cur), u, ShapeN);
        }

        /// This lap so far against one whole lap (its time and how the time built up through it).
        double LapDelta(double pct, double t, double lapTime, List<double> shape)
        {
            if (double.IsNaN(lapTime) || lapTime <= 0 || shape == null || shape.Count != LapShapeN + 1 || double.IsNaN(_lapStart)) return double.NaN;
            return (t - _lapStart) - lapTime * Interp(shape, Math.Max(0, Math.Min(1, pct)), LapShapeN);
        }

        static double Interp(List<double> s, double u, int n)
        {
            if (s == null || s.Count != n + 1) return u;
            double x = u * n; int i = Math.Min(n - 1, (int)x);
            return s[i] + (s[i + 1] - s[i]) * (x - i);
        }

        /// Fraction of the time used at n+1 evenly spaced points from a to b, from (pct, time) samples ending at endT.
        static List<double> Resample(List<double> sp, List<double> stt, double a, double b, double endT, int n)
        {
            if (double.IsNaN(a) || double.IsNaN(b) || sp.Count < 4) return null;
            var p = new List<double>(sp); var tt = new List<double>(stt);
            p.Add(b); tt.Add(endT);
            double t0 = tt[0], T = endT - t0;
            if (T <= 0.5) return null;
            var o = new List<double>();
            int j = 0;
            for (int i = 0; i <= n; i++)
            {
                double q = a + (b - a) * i / n;
                while (j < p.Count - 2 && p[j + 1] < q) j++;
                double fr = p[j + 1] > p[j] ? Math.Max(0, Math.Min(1, (q - p[j]) / (p[j + 1] - p[j]))) : 0;
                double v = (tt[j] + fr * (tt[j + 1] - tt[j]) - t0) / T;
                o.Add(Math.Max(o.Count > 0 ? o[o.Count - 1] : 0, Math.Max(0, Math.Min(1, v))));
            }
            o[0] = 0; o[n] = 1;
            return o;
        }

        double ShapeAt(int k, double u)
        {
            var s = k < _rec.Shape.Count ? _rec.Shape[k] : null;
            if (s == null || s.Count != ShapeN + 1) return u;
            double x = u * ShapeN; int i = Math.Min(ShapeN - 1, (int)x);
            return s[i] + (s[i + 1] - s[i]) * (x - i);
        }

        /// Fraction of the sector time used at 41 evenly spaced points through the sector (from the samples just driven).
        List<double> MakeShape(int k, double endT)
        {
            double a = SecStart(k), b = SecEnd(k);
            if (double.IsNaN(a) || double.IsNaN(b) || _sp.Count < 4) return null;
            var p = new List<double>(_sp); var tt = new List<double>(_stt);
            p.Add(b); tt.Add(endT);
            double t0 = tt[0], T = endT - t0;
            if (T <= 0.5) return null;
            var o = new List<double>();
            int j = 0;
            for (int i = 0; i <= ShapeN; i++)
            {
                double q = a + (b - a) * i / ShapeN;
                while (j < p.Count - 2 && p[j + 1] < q) j++;
                double fr = p[j + 1] > p[j] ? Math.Max(0, Math.Min(1, (q - p[j]) / (p[j + 1] - p[j]))) : 0;
                double v = (tt[j] + fr * (tt[j + 1] - tt[j]) - t0) / T;
                o.Add(Math.Max(o.Count > 0 ? o[o.Count - 1] : 0, Math.Max(0, Math.Min(1, v))));
            }
            o[0] = 0; o[ShapeN] = 1;
            return o;
        }

        void Load(SessionContext ctx, int simCount)
        {
            _key = ctx.Key;
            var custom = CustomSectors.Get(ctx);
            var ir = custom ?? IRacingSectors.ForSession(ctx);
            _custom = custom != null;
            _fixed = ir != null;
            _equal = !_fixed && simCount == 0;
            _count = _fixed ? ir.Length + 1 : simCount > 0 ? simCount : 3;
            _dir = ctx.ComboDir(Controller.DataRoot, "history");
            _bounds = new double[_count - 1];
            for (int k = 0; k < _count - 1; k++) _bounds[k] = _fixed ? ir[k] : _equal ? (double)(k + 1) / _count : double.NaN;
            _wet = _wantWet;
            LoadRecord();
            _last = new double[0]; _lastKind = new int[0]; _lastLap = double.NaN;
            AbortLap();
            _prevPct = -1; _prevSimIdx = -1;
        }

        /// The saved bests for the current conditions (wet / dry), and the sector lines saved with them.
        void LoadRecord()
        {
            // your own sector lines keep their bests apart, so the default lines' bests are still there after a reset to default
            _file = Path.Combine(_dir, (_custom ? "sectors_custom" : "sectors") + (_wet ? "_wet.json" : ".json"));
            _rec = null;
            try { if (File.Exists(_file)) _rec = new JavaScriptSerializer().Deserialize<SectorRecord>(File.ReadAllText(_file)); }
            catch (Exception ex) { Log("Could not read saved sector times: " + ex.Message); }
            if (_rec != null && _rec.Count == _count && _fixed && _rec.Bounds.Count == _count - 1 &&
                _rec.Bounds.Select((x, k) => Math.Abs(x - _bounds[k])).Any(d => d > 0.01))
            {
                Log("Sector lines moved for this track: starting fresh sector bests.");
                _rec = null;
            }
            if (_rec == null || _rec.Count != _count)
            {
                if (_rec != null) Log("Sector layout changed for this track (" + _rec.Count + " to " + _count + " sectors" + (_custom ? ", your own sector lines" : _fixed ? ", iRacing's sector lines" : "") + "): starting fresh sector bests.");
                _rec = new SectorRecord { Count = _count };
            }
            while (_rec.Best.Count < _count) _rec.Best.Add(0);
            while (_rec.Bounds.Count < _count - 1) _rec.Bounds.Add(-1);
            while (_rec.Shape.Count < _count) _rec.Shape.Add(new List<double>());
            for (int k = 0; k < _count - 1; k++)
            {
                if (_fixed || _equal) _rec.Bounds[k] = _bounds[k];
                else if (double.IsNaN(_bounds[k]) && _rec.Bounds[k] > 0 && _rec.Bounds[k] < 1) _bounds[k] = _rec.Bounds[k];
                else if (!double.IsNaN(_bounds[k]) && _rec.Bounds[k] <= 0) _rec.Bounds[k] = _bounds[k];
            }
            _sessBest = Enumerable.Repeat(double.NaN, _count).ToArray(); _sessBestLap = double.NaN;
            _sessShape = new List<double>[_count]; _sessLapShape = null;
        }

        void SwitchConditions()
        {
            _wet = _wantWet;
            LoadRecord();
            Log(_wet ? "Track is wet: sector bests and the optimal lap now use your wet laps." : "Track is dry: sector bests and the optimal lap now use your dry laps.");
            Changed();
        }

        void Save()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(_file)); File.WriteAllText(_file, new JavaScriptSerializer().Serialize(_rec)); }
            catch (Exception ex) { Log("Could not save sector times: " + ex.Message); }
        }

        void LearnBound(int k, double pct)
        {
            if (_equal || _fixed || k < 0 || k >= _bounds.Length) return;
            bool was = double.IsNaN(_bounds[k]);
            if (!was && Math.Abs(pct - _bounds[k]) > 0.05) return;     // a glitch, not the line
            _bounds[k] = was ? pct : 0.8 * _bounds[k] + 0.2 * pct;
            if (was || Math.Abs(_rec.Bounds[k] - _bounds[k]) > 0.0005) { _rec.Bounds[k] = _bounds[k]; Save(); }
        }

        void AbortLap()
        {
            _lapStart = double.NaN; _secStart = double.NaN; _cur = -1;
            _times = Enumerable.Repeat(double.NaN, Math.Max(1, _count)).ToArray();
            _clean = new bool[Math.Max(1, _count)]; _kind = new int[Math.Max(1, _count)];
            _sp.Clear(); _stt.Clear();
            _lp.Clear(); _lt.Clear();
        }

        void StartLap(double t)
        {
            AbortLap();
            _lapStart = t; _secStart = t; _cur = 0; _secClean = true;
            _sp.Add(0); _stt.Add(t);
            _lp.Add(0); _lt.Add(t);
        }

        void CloseSector(double t)
        {
            if (_cur < 0 || double.IsNaN(_secStart)) return;
            int k = _cur;
            double st = t - _secStart;
            _times[k] = st; _clean[k] = _secClean && st > 0.5;
            if (_clean[k])
            {
                bool allTime = _rec.Best[k] <= 0 || st < _rec.Best[k] - 0.0005;
                bool sess = double.IsNaN(_sessBest[k]) || st < _sessBest[k] - 0.0005;
                var shape = sess || allTime ? MakeShape(k, t) : null;
                if (sess) { _sessBest[k] = st; if (k < _sessShape.Length) _sessShape[k] = shape; }
                if (allTime)
                {
                    _rec.Best[k] = st;
                    _rec.Shape[k] = shape ?? new List<double>();
                    Save();
                }
                _kind[k] = allTime ? 3 : sess ? 2 : 1;
            }
            else _kind[k] = 0;
            _cur = k + 1 < _count ? k + 1 : _count;    // _count = waiting for the line
            _secStart = t; _secClean = true;
            _sp.Clear(); _stt.Clear();
            if (_cur < _count && !double.IsNaN(SecStart(_cur))) { _sp.Add(SecStart(_cur)); _stt.Add(t); }
            Changed();
        }

        void FinishLap(double t)
        {
            if (double.IsNaN(_lapStart) || _cur != _count) return;     // not a whole timed lap
            double lap = t - _lapStart;
            bool clean = _clean.All(c => c);
            _last = (double[])_times.Clone(); _lastKind = (int[])_kind.Clone(); _lastLap = lap; _lastClean = clean;
            if (clean)
            {
                var lapShape = Resample(_lp, _lt, 0, 1, t, LapShapeN);
                if (double.IsNaN(_sessBestLap) || lap < _sessBestLap) { _sessBestLap = lap; _sessLapShape = lapShape; }
                if (_rec.BestLap <= 0 || lap < _rec.BestLap - 0.0005)
                {
                    _rec.BestLap = lap; _rec.BestLapSectors = _times.ToList(); _rec.BestLapShape = lapShape ?? new List<double>();
                    _rec.BestLapWhen = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    Save();
                    Log("New all-time best lap (sector timing): " + GhostInstaller.FormatLapTime(lap) + ", sectors " +
                        string.Join(" / ", _times.Select(x => x.ToString("0.000", CultureInfo.InvariantCulture))));
                }
            }
            Changed();
        }

        /// Picks up changed sector lines (the sector editor saved or reset them) at the next telemetry frame.
        public void Reload() { _key = ""; }

        /// The sector lines GhostCoach uses for a track without your own lines: iRacing's (when known), else the sim's own as
        /// learned from your laps there (any car), else null. `source` says which, or why there are none.
        public static double[] DefaultLines(SessionContext ctx, out string source)
        {
            source = "";
            if (ctx == null) return null;
            var ir = IRacingSectors.ForSession(ctx);
            if (ir != null) { source = ctx.IsIRacing ? "iRacing's sector lines" : "iRacing's sector lines for this track"; return ir; }
            if (ctx.IsIRacing) { source = "iRacing's sector lines aren't known yet: drive the track once in iRacing"; return null; }
            if (ctx.Sim == Sims.AcEvo) { source = "AC EVO shares no sector lines, so the lap is split in three equal parts"; return new[] { 1 / 3.0, 2 / 3.0 }; }
            // the sim's own lines, learned while you drove (saved with the sector bests of each car)
            try
            {
                string simDir = Path.Combine(Controller.DataRoot, "history", Sims.Folder(ctx.Sim));
                if (Directory.Exists(simDir))
                    foreach (var car in new DirectoryInfo(simDir).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc))
                    {
                        string f = Path.Combine(car.FullName, Sims.SafeName(ctx.TrackDir), "sectors.json");
                        if (!File.Exists(f)) continue;
                        var r = new JavaScriptSerializer().Deserialize<SectorRecord>(File.ReadAllText(f));
                        if (r == null || r.Count < 2 || r.Bounds.Count != r.Count - 1 || r.Bounds.Any(b => b <= 0 || b >= 1)) continue;
                        source = Sims.Name(ctx.Sim) + "'s own " + r.Count + " sectors";
                        return r.Bounds.ToArray();
                    }
            }
            catch { }
            source = Sims.Name(ctx.Sim) + "'s own sectors aren't learned yet: drive one lap here, or set your own";
            return null;
        }

        /// Forget the all-time sector bests and best lap for this car/track (the sector lines are kept).
        public void ResetBests()
        {
            if (_rec == null) return;
            _rec.Best = Enumerable.Repeat(0.0, _count).ToList(); _rec.BestLap = 0; _rec.BestLapSectors = new List<double>(); _rec.BestLapWhen = ""; _rec.BestLapShape = new List<double>();
            _rec.Shape = Enumerable.Range(0, _count).Select(i => new List<double>()).ToList();
            Save();
            Log("Sector bests cleared for this car and track.");
            State = Build(true, "");
            Changed();
        }

        void Publish(bool active, string note) { State = Build(active, note); }

        SectorState Build(bool active, string note)
        {
            var s = new SectorState { Active = active, Note = note, Count = _count, Equal = _equal, IRacingLines = _fixed && !_custom, Custom = _custom, Wet = _wet };
            if (_rec == null) { s.Active = false; return s; }
            s.CurIdx = _cur;
            s.Cur = _times != null ? (double[])_times.Clone() : new double[0];
            s.CurKind = _kind != null ? (int[])_kind.Clone() : new int[0];
            s.Last = _last; s.LastKind = _lastKind; s.LastLap = _lastLap; s.LastLapClean = _lastClean;
            s.SessionBest = (double[])_sessBest.Clone();
            s.AllBest = _rec.Best.Select(x => x > 0 ? x : double.NaN).ToArray();
            s.AllBestLap = _rec.BestLap > 0 ? _rec.BestLap : double.NaN;
            s.BestLapSectors = _rec.BestLapSectors.Count == _count ? _rec.BestLapSectors.ToArray() : new double[0];
            s.SessionBestLap = _sessBestLap;
            s.Optimal = s.AllBest.Any(double.IsNaN) ? double.NaN : s.AllBest.Sum();
            s.SessionOptimal = s.SessionBest.Any(double.IsNaN) ? double.NaN : s.SessionBest.Sum();
            return s;
        }

        public static string Fmt(double t)
        {
            if (double.IsNaN(t)) return "--.---";
            return t >= 60 ? GhostInstaller.FormatLapTime(t) : t.ToString("0.000", CultureInfo.InvariantCulture);
        }
        public static string FmtDelta(double d)
        {
            return double.IsNaN(d) ? "" : d.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture);
        }
    }

    /// Small timing box: one row per sector, then last / best / optimal.
    public class SectorOverlayView : FrameworkElement, IOverlayView
    {
        readonly SectorTimer _timer;
        public bool Editing { get; set; }
        public event Action LayoutEdited = delegate { };
        const double W = 330;

        static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Bg = F(205, 14, 17, 22), TextB = F(255, 232, 236, 240), Dim = F(255, 140, 150, 162), Line = F(60, 255, 255, 255);
        static readonly Brush Purple = F(255, 186, 104, 255), Green = F(255, 60, 214, 120), Yellow = F(255, 245, 200, 66), Amber = F(255, 245, 176, 65), Red = F(255, 240, 80, 76);
        static readonly Brush PurpleBg = F(70, 186, 104, 255), GreenBg = F(60, 60, 214, 120), YellowBg = F(45, 245, 200, 66), RowBg = F(30, 255, 255, 255);
        static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface Mono = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        public SectorOverlayView(SectorTimer t) { _timer = t; }

        // at most this many sector rows; tracks with more (the Nordschleife has 9-10) scroll with you through the lap
        const int MaxRows = 5;
        int Rows { get { return Math.Max(3, Math.Min(MaxRows, _timer.State.Count)); } }
        double H { get { return 30 + Rows * 24 + 52; } }

        /// First sector shown: keeps the sectors you just finished and the one you're in on screen (one upcoming one as well).
        static int FirstRow(SectorState s, int rows)
        {
            int n = s.Count;
            if (n <= rows) return 0;
            int cur = s.CurIdx >= 0 && s.CurIdx < n ? s.CurIdx : 0;
            return Math.Max(0, Math.Min(n - rows, cur - (rows - 2)));
        }

        protected override Size MeasureOverride(Size s) { return new Size(W, H + (Editing ? 16 : 0)); }

        FormattedText T(string s, double size, Brush b, Typeface tf, double maxW = W - 20)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
            ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }
        void Right(DrawingContext dc, FormattedText ft, double right, double y) { dc.DrawText(ft, new Point(right - ft.Width, y)); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        static Brush KindBrush(int k) { return k == 3 ? Purple : k == 2 ? Green : k == 1 ? Yellow : Dim; }
        static Brush KindBg(int k) { return k == 3 ? PurpleBg : k == 2 ? GreenBg : k == 1 ? YellowBg : RowBg; }

        void RenderCore(DrawingContext dc)
        {
            var s = _timer.State;
            double h = H;
            dc.DrawRoundedRectangle(Bg, Editing ? new Pen(Amber, 2) : null, new Rect(0, 0, W, h), 10, 10);
            dc.DrawText(T("SECTORS" + (s.Equal ? " (equal thirds)" : "") + (s.Wet ? "  ·  WET" : ""), 11, Dim, Bold), new Point(12, 7));
            if (!double.IsNaN(s.LapRunning)) Right(dc, T(SectorTimer.Fmt(s.LapRunning), 13, TextB, Mono), W - 12, 6);
            else if (s.Note.Length > 0) Right(dc, T(s.Note, 11, Dim, Semi, 180), W - 12, 7);

            int n = s.Count;
            double y = 30;
            int first = FirstRow(s, Rows);
            // which sectors are on screen when they don't all fit
            if (n > Rows) dc.DrawText(T("S" + (first + 1) + "-S" + (first + Rows) + " of " + n, 10, Dim, Semi, 110), new Point(s.Equal || s.Wet ? 200 : 78, 8));
            for (int k = first; k < first + Rows; k++, y += 24)
            {
                if (k >= n) continue;
                // finished this lap? else the last lap's value dimmed, with the running time in the current sector
                double t = k < s.Cur.Length ? s.Cur[k] : double.NaN;
                int kind = k < s.CurKind.Length ? s.CurKind[k] : 0;
                bool done = !double.IsNaN(t);
                bool running = k == s.CurIdx && !done;
                var r = new Rect(8, y, W - 16, 21);
                dc.DrawRoundedRectangle(done ? KindBg(kind) : RowBg, null, r, 4, 4);
                dc.DrawText(T("S" + (k + 1), 13, done ? KindBrush(kind) : Dim, Bold), new Point(16, y + 2));
                string tt; Brush tb;
                if (done) { tt = SectorTimer.Fmt(t); tb = TextB; }
                else if (running && !double.IsNaN(s.CurRunning)) { tt = SectorTimer.Fmt(s.CurRunning); tb = Dim; }
                else if (k < s.Last.Length && !double.IsNaN(s.Last[k])) { tt = SectorTimer.Fmt(s.Last[k]); tb = Dim; }
                else { tt = "--.---"; tb = Dim; }
                dc.DrawText(T(tt, 14, tb, Mono), new Point(56, y + 1));
                if (done)
                {
                    double d = s.DeltaToBestLap(k, t);
                    if (!double.IsNaN(d)) Right(dc, T(SectorTimer.FmtDelta(d), 13, d <= 0 ? Green : Red, Mono), 236, y + 2);
                    if (kind == 0) Right(dc, T("not clean", 11, Dim, Semi), W - 16, y + 3);
                    else if (k < s.AllBest.Length && !double.IsNaN(s.AllBest[k])) Right(dc, T("best " + SectorTimer.Fmt(s.AllBest[k]), 11, Dim, Semi), W - 16, y + 3);
                }
                else if (k < s.AllBest.Length && !double.IsNaN(s.AllBest[k])) Right(dc, T("best " + SectorTimer.Fmt(s.AllBest[k]), 11, Dim, Semi), W - 16, y + 3);
            }

            dc.DrawRectangle(Line, null, new Rect(10, y + 2, W - 20, 1));
            double ld = s.LapDeltaSoFar;
            string last = "Last " + (double.IsNaN(s.LastLap) ? "-" : GhostInstaller.FormatLapTime(s.LastLap) + (s.LastLapClean ? "" : " ✗"));
            dc.DrawText(T(last, 12, TextB, Semi, 170), new Point(12, y + 7));
            if (!double.IsNaN(ld)) Right(dc, T("lap " + SectorTimer.FmtDelta(ld) + " vs best", 12, ld <= 0 ? Green : Red, Semi), W - 12, y + 7);
            string best = "Best " + (double.IsNaN(s.AllBestLap) ? "-" : GhostInstaller.FormatLapTime(s.AllBestLap));
            string opt = "Optimal " + (double.IsNaN(s.Optimal) ? "-" : GhostInstaller.FormatLapTime(s.Optimal));
            dc.DrawText(T(best, 12, Purple, Semi, 150), new Point(12, y + 27));
            Right(dc, T(opt, 12, TextB, Semi, 170), W - 12, y + 27);
            if (Editing) dc.DrawText(T("Sector overlay. Drag to move.", 10, Amber, Semi), new Point(6, h + 2));
        }
    }
}
