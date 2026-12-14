// Telemetry sources: live iRacing, and a replay/simulator used for testing without the sim.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace GhostCoach
{
    public interface ITelemetrySource : IDisposable
    {
        /// Blocks until the next frame (or ~timeout). Returns null when there is nothing new.
        Frame Next();
    }

    public class LiveSource : ITelemetrySource
    {
        readonly IRSdk _sdk = new IRSdk();
        bool _wasConnected;

        public Frame Next()
        {
            if (!_sdk.WaitForData(100))
            {
                if (!_sdk.IsConnected) { _wasConnected = false; return new Frame { Connected = false }; }
                return null;
            }
            var f = new Frame { Connected = true };
            f.OnTrack = _sdk.GetBool("IsOnTrack");
            f.OnPitRoad = _sdk.GetBool("OnPitRoad");
            f.Surface = _sdk.GetInt("PlayerTrackSurface");
            f.Pct = _sdk.GetFloat("LapDistPct");
            f.SessionTime = _sdk.GetDouble("SessionTime");
            f.Speed = _sdk.GetFloat("Speed");
            f.Brake = _sdk.GetFloat("Brake");
            f.Thr = _sdk.GetFloat("Throttle");
            f.Steer = _sdk.GetFloat("SteeringWheelAngle");
            f.Gear = _sdk.GetInt("Gear");
            f.Abs = _sdk.GetBool("BrakeABSactive");
            f.Incidents = _sdk.GetInt("PlayerCarMyIncidentCount");
            f.FuelLevel = _sdk.GetFloat("FuelLevel");
            f.SessionTimeRemain = _sdk.GetDouble("SessionTimeRemain");
            f.SessionLapsRemain = _sdk.GetInt("SessionLapsRemainEx");
            f.SessionFlags = _sdk.GetInt("SessionFlags");
            f.SessionState = _sdk.GetInt("SessionState");
            f.EngineWarnings = _sdk.GetInt("EngineWarnings");
            f.PlayerCarIdx = _sdk.GetInt("PlayerCarIdx");
            f.LapCompleted = _sdk.GetInt("LapCompleted");
            f.CarPct = Floats("CarIdxLapDistPct"); f.CarLastLap = Floats("CarIdxLastLapTime"); f.CarBestLap = Floats("CarIdxBestLapTime");
            f.CarLap = Ints("CarIdxLapCompleted"); f.CarPos = Ints("CarIdxPosition"); f.CarSurface = Ints("CarIdxTrackSurface");
            if (_sdk.Has("dcABS")) f.AbsSetting = _sdk.GetFloat("dcABS");
            if (_sdk.Has("dcTractionControl")) f.TcSetting = _sdk.GetFloat("dcTractionControl");
            if (_sdk.Has("dcTractionControlToggle")) f.TcToggle = _sdk.GetFloat("dcTractionControlToggle");
            f.SessionNum = _sdk.GetInt("SessionNum");
            f.Cond.TrackTempC = _sdk.GetFloat("TrackTempCrew");
            f.Cond.AirTempC = _sdk.GetFloat("AirTemp");
            f.Cond.WetnessPct = Conditions.WetnessFromIRacing(_sdk.GetInt("TrackWetness"));
            f.Cond.Clouds = Math.Max(1, Math.Min(4, _sdk.GetInt("Skies") + 1));
            f.Cond.WindVel = _sdk.GetFloat("WindVel");
            f.Cond.Precipitation = _sdk.GetFloat("Precipitation");
            if (_sdk.SessionInfoChanged || !_wasConnected)
            {
                f.Yaml = _sdk.SessionInfoYaml;
                var ctx = SessionContext.Parse(f.Yaml, f.SessionNum);
                f.Cond.UsagePct = Conditions.UsageFromRubberState(ctx.RubberState);
                _lastUsage = f.Cond.UsagePct;
                _timing.OnYaml(f.Yaml);
            }
            else f.Cond.UsagePct = _lastUsage;
            _wasConnected = true;
            if (TimingFeed.Due(Sims.IRacing)) _timing.Publish(_sdk, f.SessionNum);    // the relative / standings / weather overlays
            return f;
        }
        int _lastUsage = 50;
        readonly IRacingTiming _timing = new IRacingTiming();

        float[] Floats(string n) { var a = new float[64]; for (int i = 0; i < 64; i++) a[i] = _sdk.GetFloat(n, i); return a; }
        int[] Ints(string n) { var a = new int[64]; for (int i = 0; i < 64; i++) a[i] = _sdk.GetInt(n, i); return a; }

        public void Dispose() { _sdk.Dispose(); }
    }

    /// Drives laps derived from a reference with deliberate per-corner mistakes.
    public class ReplaySource : ITelemetrySource
    {
        readonly LapTrace _ref;
        readonly List<Corner> _corners;
        readonly double _speedup;
        readonly int _laps;
        int _lap = -1;            // -1 = out-lap portion
        LapTrace _own;
        double _t, _sessionTime;
        int _bin;
        bool _sentYaml;
        public bool Finished;
        public string TrackName = "replay test";
        public string Sim;              // null = iRacing (UI render tests can pretend to be LMU / AC)

        public ReplaySource(LapTrace reference, int laps, double speedup)
        {
            _ref = reference; _laps = laps; _speedup = speedup;
            _corners = CornerAnalyzer.Detect(reference);
            StartLap(0);
            _t = _own.TimeAt(0.9); // begin on the out-lap at 90%
        }

        void StartLap(int k)
        {
            _lap = k;
            _own = Perturb(k);
            _t = 0; _bin = 0;
        }

        /// Lap k: each corner gets a stable "habit" (brake point offset, min-speed loss) plus noise.
        LapTrace Perturb(int k)
        {
            var rnd = new Random(1000 + k);
            int N = LapTrace.N;
            var o = new LapTrace { LengthM = _ref.LengthM };
            Array.Copy(_ref.V, o.V, N + 1); Array.Copy(_ref.Brake, o.Brake, N + 1);
            Array.Copy(_ref.Thr, o.Thr, N + 1); Array.Copy(_ref.Steer, o.Steer, N + 1); Array.Copy(_ref.Gear, o.Gear, N + 1);
            foreach (var c in _corners)
            {
                double habitM = new[] { -18, 4, 15, 0, -10, 8, 0, -5 }[(c.Number - 1) % 8];
                double shiftM = habitM + (rnd.NextDouble() - 0.5) * 6;
                double vLoss = new[] { 0.04, 0.0, 0.06, 0.0, 0.03, 0.02, 0.0, 0.01 }[(c.Number - 1) % 8];
                int s = (int)(c.StartPct * N), e = (int)(c.EndPct * N), a = (int)(c.ApexPct * N);
                int sh = (int)Math.Round(shiftM / o.MetersPerBin);
                for (int b = s; b <= e; b++)
                {
                    int src = Math.Max(0, Math.Min(N, b - sh));
                    o.Brake[b] = _ref.Brake[src];
                    if (b < a) o.Thr[b] = _ref.Thr[src];
                    double w = Math.Exp(-Math.Pow((b - a) * o.MetersPerBin / 60.0, 2));
                    o.V[b] = _ref.V[b] * (1 - vLoss * w);
                }
            }
            o.IntegrateTime();
            return o;
        }

        public Frame Next()
        {
            if (Finished) { Thread.Sleep(50); return null; }
            double dt = 1.0 / 60.0;
            if (_speedup > 0) Thread.Sleep(Math.Max(0, (int)(1000.0 / 60.0 / _speedup)));
            _t += dt; _sessionTime += dt;
            if (_t >= _own.LapTime)
            {
                if (_lap + 1 >= _laps + 1) { Finished = true; return new Frame { Connected = false, Sim = Sim }; }
                StartLap(_lap + 1);
                _t = dt;
            }
            while (_bin < LapTrace.N - 1 && _own.T[_bin + 1] < _t) _bin++;
            double f = (_t - _own.T[_bin]) / Math.Max(1e-6, _own.T[_bin + 1] - _own.T[_bin]);
            double pct = (_bin + Math.Max(0, Math.Min(1, f))) / LapTrace.N;

            var fr = new Frame
            {
                Connected = true, OnTrack = true, Surface = 3,
                Pct = pct, SessionTime = _sessionTime,
                Speed = _own.SpeedAt(pct), Brake = _own.BrakeAt(pct), Thr = _own.ThrAt(pct),
                Steer = _own.Steer[Math.Min(LapTrace.N, (int)(pct * LapTrace.N))], Gear = _own.GearAt(pct),
                Abs = _own.AbsAt(pct) || _own.BrakeAt(pct) > 0.93
            };
            fr.Cond.TrackTempC = 31; fr.Cond.AirTempC = 19; fr.Cond.UsagePct = 30;
            if (!_sentYaml)
            {
                fr.Yaml = string.Format(CultureInfo.InvariantCulture,
                    "WeekendInfo:\n" + (Sim != null ? " Sim: " + Sim + "\n" : "") + " TrackName: " + TrackName + "\n TrackID: 0\n TrackLength: {0:0.0000} km\n TrackDisplayName: Replay Track\n TrackSurfaceTemp: 31 C\n TrackAirTemp: 19 C\n EventType: Test\nSessionInfo:\n Sessions:\n - SessionNum: 0\n   SessionType: Offline Testing\n   SessionTrackRubberState: moderately low usage\nDriverInfo:\n DriverCarIdx: 0\n DriverUserID: 1\n Drivers:\n - CarIdx: 0\n   UserName: Test Driver\n   CarPath: replaycar\n   CarID: 0\n   CarScreenName: Replay Car\n",
                    _ref.LengthM / 1000.0);
                _sentYaml = true;
            }
            return fr;
        }

        public void Dispose() { }

        /// A plausible 4.2 km circuit built from physics limits, for testing without any downloaded data.
        public static LapTrace SyntheticReference()
        {
            int N = LapTrace.N;
            double L = 4200, ds = L / N, vmax = 78, decel = 24, accel = 7.5;
            var cornersM = new[] { 350.0, 900, 1250, 1800, 2150, 2700, 3300, 3800 };
            var vMin = new[] { 22.0, 45, 30, 60, 26, 38, 52, 33 };
            var v = new double[N + 1];
            for (int b = 0; b <= N; b++) v[b] = vmax;
            for (int i = 0; i < cornersM.Length; i++)
            {
                int a = (int)(cornersM[i] / ds);
                for (int b = 0; b <= N; b++)
                {
                    double d = (b - a) * ds;
                    double lim = d < 0 ? Math.Sqrt(vMin[i] * vMin[i] + 2 * decel * -d) : Math.Sqrt(vMin[i] * vMin[i] + 2 * accel * d);
                    if (Math.Abs(d) < 15) lim = vMin[i];
                    v[b] = Math.Min(v[b], lim);
                }
            }
            var t = new LapTrace { LengthM = L, Label = "Synthetic reference", Source = "file", Id = "synthetic" };
            for (int b = 0; b <= N; b++)
            {
                t.V[b] = v[b];
                double dv = b < N ? v[b + 1] - v[b] : 0;
                t.Brake[b] = dv < -0.05 ? Math.Min(1, v[b] * -dv / ds / decel * 1.05) : 0;   // a = v·dv/dx
                t.Thr[b] = dv > 0.01 ? 1 : (dv < -0.05 ? 0 : (v[b] >= vmax - 0.1 ? 1 : 0.35));
                t.Gear[b] = Math.Max(1, Math.Min(6, (int)(v[b] / 13) + 1));
            }
            for (int i = 0; i < cornersM.Length; i++)
            {
                int a = (int)(cornersM[i] / ds);
                double sign = i % 2 == 0 ? 1 : -1;
                for (int b = Math.Max(0, a - 60); b <= Math.Min(N, a + 60); b++)
                    t.Steer[b] += sign * 1.2 * Math.Exp(-Math.Pow((b - a) * ds / 45.0, 2));
            }
            t.IntegrateTime();
            return t;
        }
    }
}
