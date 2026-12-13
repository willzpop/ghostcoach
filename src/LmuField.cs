// Reference laps from other cars in Le Mans Ultimate. LMU_Data carries telemetry and scoring for every car,
// so GhostCoach records the fastest clean lap of each other driver in your class during the session
// and offers it on the Reference page (Garage 61 has no LMU laps).
//  * LmuField: per car, per lap, samples at about 10 Hz (position, speed, gear, lap distance, inputs when sent).
//  * FieldLapStore: saves a finished lap as a #GhostCoachTrace CSV plus .meta.json in reference\sim-lmu\car\track.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GhostCoach
{
    /// One finished lap of another car, ready to be saved as a reference lap.
    public class FieldLap
    {
        public string Driver = "", Car = "", CarClass = "", SessionKey = "";
        public bool Ai;               // false = an online (remote) driver
        public bool NoPedals;         // the car sent no brake or throttle (online cars usually don't)
        public double LapTime;        // the game's own lap time (scoring mLastLapTime)
        public double PlayerBest = double.NaN;   // your best lap in this session when the lap finished
        public LapTrace Trace;
    }

    public class LmuField
    {
        public const double IntervalMs = 100;    // ~10 Hz is plenty for other cars

        // telemetry fields read straight from the buffer (cheaper than marshalling 100 whole structs)
        static readonly int oID = Sims.Off<LmuTelemetry>("mID"), oET = Sims.Off<LmuTelemetry>("mElapsedTime"),
            oPos = Sims.Off<LmuTelemetry>("mPos"), oVel = Sims.Off<LmuTelemetry>("mLocalVel"), oGear = Sims.Off<LmuTelemetry>("mGear"),
            oUThr = Sims.Off<LmuTelemetry>("mUnfilteredThrottle"), oUBrk = Sims.Off<LmuTelemetry>("mUnfilteredBrake"),
            oUSt = Sims.Off<LmuTelemetry>("mUnfilteredSteering"), oFThr = Sims.Off<LmuTelemetry>("mFilteredThrottle"),
            oFBrk = Sims.Off<LmuTelemetry>("mFilteredBrake"), oFSt = Sims.Off<LmuTelemetry>("mFilteredSteering"),
            oRange = Sims.Off<LmuTelemetry>("mPhysicalSteeringWheelRange"), oModel = Sims.Off<LmuTelemetry>("mVehicleModel");

        class LapBuf
        {
            public List<Sample> S = new List<Sample>(1500);
            public bool Pits, Broken, Inputs, Steer;
            public double LastLapAtStart, Since;
        }
        class Car
        {
            public int Laps = int.MinValue;
            public bool Partial = true;
            public LapBuf Cur = new LapBuf(), Pending;
            public double LastPct = -1, LastT = double.NaN;
        }

        readonly Dictionary<string, Car> _cars = new Dictionary<string, Car>();
        readonly Dictionary<string, double> _best = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // per driver, this session
        string _session = "";
        int _sessionNo;
        double _lastET = double.NaN;

        public void Reset() { _cars.Clear(); _best.Clear(); _session = ""; _lastET = double.NaN; }

        static double D(byte[] b, int o) { return BitConverter.ToDouble(b, o); }
        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }
        static string Str(byte[] b, int o, int len)
        {
            var x = new byte[len];
            Array.Copy(b, o, x, 0, len);
            return Sims.Str(x);
        }

        /// One sampling step over every car. buf = a copy of LMU_Data with all active telemetry slots;
        /// vs = the scoring entries, me = the player's entry, len = lap length (m). Returns the laps finished since the last step.
        public List<FieldLap> Tick(byte[] buf, LmuScoringInfo si, LmuVehicleScoring[] vs, int me, double len, string sessionKey)
        {
            var done = new List<FieldLap>();
            if (me < 0 || me >= vs.Length || len <= 100) return done;
            // new session (or the same one restarted): drivers' bests start again
            if (sessionKey != _session || (!double.IsNaN(_lastET) && si.mCurrentET < _lastET - 1))
            {
                _cars.Clear(); _best.Clear(); _session = sessionKey; _sessionNo++;
            }
            _lastET = si.mCurrentET;

            // telemetry slots by vehicle id
            var tel = new Dictionary<int, int>();
            int active = Math.Min(LmuLayout.MaxVehicles, (int)buf[LmuLayout.TelemOff]);
            for (int k = 0; k < active; k++)
            {
                int off = LmuLayout.TelemInfoOff + k * LmuLayout.TelSize;
                tel[BitConverter.ToInt32(buf, off + oID)] = off;
            }

            string myClass = Sims.Str(vs[me].mVehicleClass), myVeh = Sims.Str(vs[me].mVehicleName), myModel = "";
            int myOff;
            if (tel.TryGetValue(vs[me].mID, out myOff)) myModel = Str(buf, myOff + oModel, 30);
            double playerBest = vs[me].mBestLapTime > 0 ? vs[me].mBestLapTime : double.NaN;

            var seen = new HashSet<string>();
            for (int i = 0; i < vs.Length; i++)
            {
                var v = vs[i];
                if (i == me || v.mIsPlayer != 0) continue;
                if (v.mControl != 1 && v.mControl != 2) continue;        // 1 = AI, 2 = online driver (0 is you, 3 replay)
                string driver = Sims.Str(v.mDriverName);
                if (driver.Length == 0) continue;
                int off;
                bool hasTel = tel.TryGetValue(v.mID, out off);
                string model = hasTel ? Str(buf, off + oModel, 30) : "";
                string cls = Sims.Str(v.mVehicleClass), veh = Sims.Str(v.mVehicleName);
                bool same = (cls.Length > 0 && string.Equals(cls, myClass, StringComparison.OrdinalIgnoreCase)) ||
                            (model.Length > 0 && string.Equals(model, myModel, StringComparison.OrdinalIgnoreCase)) ||
                            (veh.Length > 0 && string.Equals(veh, myVeh, StringComparison.OrdinalIgnoreCase));
                if (!same) continue;

                string key = v.mID + "|" + driver;
                seen.Add(key);
                Car car;
                if (!_cars.TryGetValue(key, out car)) { car = new Car(); _cars[key] = car; }

                // a finished lap waits here until scoring shows its lap time
                if (car.Pending != null) Finish(car, v, si, len, driver, model.Length > 0 ? model : veh, cls, playerBest, done);

                if (v.mTotalLaps != car.Laps)
                {
                    if (car.Laps != int.MinValue && v.mTotalLaps == car.Laps + 1 && !car.Partial)
                    {
                        car.Pending = car.Cur; car.Pending.Since = si.mCurrentET;
                        Finish(car, v, si, len, driver, model.Length > 0 ? model : veh, cls, playerBest, done);
                    }
                    car.Partial = car.Laps == int.MinValue || v.mTotalLaps != car.Laps + 1;   // joined mid-lap, or laps skipped
                    car.Laps = v.mTotalLaps;
                    car.Cur = new LapBuf { LastLapAtStart = v.mLastLapTime };
                    car.LastPct = -1; car.LastT = double.NaN;
                }

                // position, speed, lap distance (scoring is ~5 Hz: move it on with the speed to telemetry time)
                double now = hasTel ? D(buf, off + oET) : si.mCurrentET;
                double px = hasTel ? D(buf, off + oPos) : v.mPos.x, pz = hasTel ? D(buf, off + oPos + 16) : v.mPos.z;
                double vx = hasTel ? D(buf, off + oVel) : v.mLocalVel.x, vy = hasTel ? D(buf, off + oVel + 8) : v.mLocalVel.y,
                       vz = hasTel ? D(buf, off + oVel + 16) : v.mLocalVel.z;
                double speed = Math.Sqrt(vx * vx + vy * vy + vz * vz);
                double d = v.mLapDist + (hasTel ? speed * Math.Max(0, Math.Min(0.5, now - si.mCurrentET)) : 0);
                double pct = Math.Max(0, Math.Min(0.99999, d / len));
                var b = car.Cur;
                if (v.mInPits != 0 || v.mInGarageStall != 0) b.Pits = true;
                if (car.LastPct >= 0 && pct <= car.LastPct) continue;              // scoring hasn't moved on yet
                double t = now - v.mLapStartET;
                if (car.LastPct >= 0 && pct - car.LastPct > 0.05) b.Broken = true;   // a hole in the data (tow, lag, pause)
                if (!double.IsNaN(car.LastT) && (t - car.LastT > 2.0 || t < car.LastT)) b.Broken = true;
                car.LastPct = pct; car.LastT = t;

                var s = new Sample { Pct = pct, T = t, V = speed, Lat = double.NaN, Lon = double.NaN };
                WorldPos.ToLatLon(px, pz, out s.Lat, out s.Lon);
                if (hasTel)
                {
                    double ut = D(buf, off + oUThr), ub = D(buf, off + oUBrk), us = D(buf, off + oUSt);
                    s.Thr = Clamp01(ut != 0 ? ut : D(buf, off + oFThr));
                    s.Brake = Clamp01(ub != 0 ? ub : D(buf, off + oFBrk));
                    double raw = us != 0 ? us : D(buf, off + oFSt);
                    if (double.IsNaN(raw)) raw = 0;
                    float rng = BitConverter.ToSingle(buf, off + oRange);
                    double range = rng > 1 ? rng : 540;
                    s.Steer = -raw * range / 2 * Math.PI / 180;      // same convention as the player's steering
                    s.Gear = BitConverter.ToInt32(buf, off + oGear);
                    if (s.Thr > 0.01 || s.Brake > 0.01) b.Inputs = true;
                    if (Math.Abs(raw) > 0.01) b.Steer = true;
                }
                b.S.Add(s);
            }
            foreach (var k in _cars.Keys.Where(k => !seen.Contains(k)).ToList()) _cars.Remove(k);   // left the session
            return done;
        }

        void Finish(Car car, LmuVehicleScoring v, LmuScoringInfo si, double len, string driver, string carName, string cls, double playerBest, List<FieldLap> done)
        {
            var b = car.Pending;
            double lt = v.mLastLapTime;
            double waited = si.mCurrentET - b.Since;
            if (!(lt > 0))
            {
                if (waited > 3) car.Pending = null;                        // never got a lap time: drop it
                return;
            }
            // the same time as the lap before may just not be updated yet; after a second it is a real repeat
            if (Math.Abs(lt - b.LastLapAtStart) < 1e-4 && waited < 1.0) return;
            car.Pending = null;
            var lap = Build(b, lt, len, driver, v.mControl == 1, carName, cls, playerBest);
            if (lap != null) done.Add(lap);
        }

        FieldLap Build(LapBuf b, double lt, double len, string driver, bool ai, string carName, string cls, double playerBest)
        {
            if (b.Pits || b.Broken || b.S.Count < 20) return null;
            var first = b.S[0]; var last = b.S[b.S.Count - 1];
            if (first.Pct > 0.03 || last.Pct < 0.97) return null;                       // not the whole lap
            if (last.T > lt + 0.5 || last.T < lt * 0.9) return null;                    // samples don't match the lap time
            if (!double.IsNaN(playerBest) && lt > playerBest * 1.05) return null;       // much slower than you: no use as a reference
            double prev;
            if (_best.TryGetValue(driver, out prev) && lt >= prev - 1e-4) return null; // only this driver's fastest lap
            _best[driver] = lt;

            var list = new List<Sample>(b.S.Count + 2);
            var s0 = first; s0.Pct = 0; s0.T = Math.Max(0, first.T - first.Pct * len / Math.Max(5, first.V));
            list.Add(s0);
            list.AddRange(b.S);
            var s1 = last; s1.Pct = 1; s1.T = lt;
            list.Add(s1);
            if (!b.Inputs || !b.Steer)
                for (int i = 0; i < list.Count; i++)
                {
                    var x = list[i];
                    if (!b.Inputs) { x.Thr = 0; x.Brake = 0; }
                    if (!b.Steer) x.Steer = 0;
                    list[i] = x;
                }
            var tr = LapTrace.FromSamples(list, len, false);
            tr.LapTime = lt;
            tr.NoPedals = !b.Inputs;
            tr.Source = ai ? "lmu-ai" : "lmu-online";
            tr.Id = Sims.Slug(driver);
            tr.Label = driver + " " + GhostInstaller.FormatLapTime(lt);
            return new FieldLap
            {
                Driver = driver, Car = carName, CarClass = cls, Ai = ai, NoPedals = !b.Inputs, LapTime = lt, PlayerBest = playerBest,
                SessionKey = _session + "#" + _sessionNo, Trace = tr
            };
        }
    }

    /// Writes recorded laps into the reference folder, keeping one file per driver per session (the fastest).
    public class FieldLapStore
    {
        static readonly object Lock = new object();
        static readonly HashSet<string> ThisRun = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// True for laps recorded since GhostCoach started (the Reference page says "This session").
        public static bool RecordedThisRun(string file) { lock (Lock) return !string.IsNullOrEmpty(file) && ThisRun.Contains(file); }

        /// Saves the lap as "Driver M.SS.mmm.csv" plus .meta.json. Returns the path, or null with the reason in why.
        public string Save(SessionContext ctx, FieldLap lap, double yourBest, Conditions cond, out string why)
        {
            why = "";
            if (ctx == null || ctx.Sim != Sims.Lmu || lap == null || lap.Trace == null) { why = "not an LMU session"; return null; }
            double best = lap.PlayerBest;
            if (!double.IsNaN(yourBest) && yourBest > 0 && (double.IsNaN(best) || yourBest < best)) best = yourBest;
            if (!double.IsNaN(best) && best > 0 && lap.LapTime > best * 1.05)
            {
                why = "more than 5% slower than your best " + GhostInstaller.FormatLapTime(best);
                return null;
            }
            string dir = RefLibrary.Dir(ctx);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Sims.SafeName(lap.Driver) + " " + GhostInstaller.FormatLapTime(lap.LapTime) + ".csv");
            string key = lap.SessionKey + "|" + lap.Driver, old;
            if (_files.TryGetValue(key, out old) && !string.Equals(old, path, StringComparison.OrdinalIgnoreCase)) RemoveOld(ctx, old);
            lap.Trace.Save(path);
            cond = cond ?? new Conditions();
            RefLibrary.SaveMeta(path, new RefCandidate
            {
                Driver = lap.Driver, LapTime = lap.LapTime, TrackTemp = cond.TrackTempC, AirTemp = cond.AirTempC,
                Wetness = cond.WetnessPct, Usage = -1, Clouds = cond.Clouds,
                Date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Origin = lap.Ai ? "lmu-ai" : "lmu-online", Car = lap.Car, NoPedals = lap.NoPedals
            });
            _files[key] = path;
            lock (Lock) ThisRun.Add(path);
            return path;
        }

        /// The driver's slower lap from the same session goes, unless you picked it as your reference.
        static void RemoveOld(SessionContext ctx, string old)
        {
            try
            {
                var picked = RefLibrary.SelectedFiles(ctx);
                if (picked != null && picked.Any(p => string.Equals(p, old, StringComparison.OrdinalIgnoreCase))) return;
                if (File.Exists(old)) File.Delete(old);
                if (File.Exists(old + ".meta.json")) File.Delete(old + ".meta.json");
                lock (Lock) ThisRun.Remove(old);
            }
            catch { }
        }
    }
}
