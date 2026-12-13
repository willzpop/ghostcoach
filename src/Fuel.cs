// Fuel calculator: learns your fuel per lap (green-flag laps, saved per car/track) and predicts usage for the
// current conditions, works out how many laps you still have to drive from the leader's position and pace,
// and flags when an extra lap is likely or possible in a timed race.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class FuelLap
    {
        public string When;
        public double Used, LapTime, TrackTemp, AirTemp;
        public int Wetness;
    }

    public class FuelState
    {
        public bool HasData;
        public double FuelNow = double.NaN;
        public double PerLapNow = double.NaN;     // predicted for current conditions and pace
        public double PerLapLast = double.NaN;    // your last green lap
        public int Samples;
        public double LapsOfFuel = double.NaN;
        public double LapsToGo = double.NaN;      // distance in laps you still have to drive (race only)
        public bool IsRace, Timed;
        public double FuelNeeded = double.NaN;    // to the flag, including margin
        public double ToAdd = double.NaN;         // at your next stop
        public int Stops;
        public double Spare = double.NaN;         // fuel left at the flag if you don't stop (negative = short)
        public bool ExtraLapPossible;
        public double ExtraLapFuel = double.NaN;
        public string Basis = "";                 // how the per-lap number was worked out
        public string LeaderInfo = "";
        public bool MustPitThisLap;
    }

    public class FuelCalc
    {
        readonly Config _cfg;
        readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        List<FuelLap> _laps = new List<FuelLap>();
        string _file, _key = "";
        double _fuelAtLapStart = double.NaN, _maxFuelInLap = double.NaN;
        int _lastLapCompleted = -1;
        bool _lapDirty;                     // pit lane, caution or refuel during this lap
        public FuelState State = new FuelState();
        public bool PitThisLap;             // set from the UI ("box this lap")

        public FuelCalc(Config cfg) { _cfg = cfg; }

        void Load(SessionContext ctx)
        {
            _key = ctx.Key;
            string dir = ctx.ComboDir(Controller.DataRoot, "history");
            Directory.CreateDirectory(dir);
            _file = Path.Combine(dir, "fuel.jsonl");
            _laps = new List<FuelLap>();
            if (File.Exists(_file))
                foreach (var l in File.ReadAllLines(_file)) { try { _laps.Add(_json.Deserialize<FuelLap>(l)); } catch { } }
            _lastLapCompleted = -1; _fuelAtLapStart = double.NaN;
        }

        static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s.Length == 0 ? "_" : s; }

        public void Process(Frame f, SessionContext ctx, Conditions cond)
        {
            if (ctx == null || !f.Connected || double.IsNaN(f.FuelLevel)) return;
            if (ctx.Key != _key) Load(ctx);

            // ---- per-lap fuel logging ----
            bool caution = (f.SessionFlags & (0x4000 | 0x8000)) != 0;
            if (f.OnPitRoad || caution || !f.OnTrack) _lapDirty = true;
            if (!double.IsNaN(_maxFuelInLap) && f.FuelLevel > _maxFuelInLap + 0.3) _lapDirty = true;   // refuelled
            _maxFuelInLap = double.IsNaN(_maxFuelInLap) ? f.FuelLevel : Math.Max(_maxFuelInLap, f.FuelLevel);
            if (f.LapCompleted != _lastLapCompleted)
            {
                if (_lastLapCompleted >= 0 && f.LapCompleted == _lastLapCompleted + 1 && !_lapDirty && !double.IsNaN(_fuelAtLapStart))
                {
                    double used = _fuelAtLapStart - f.FuelLevel;
                    double lt = f.PlayerCarIdx < f.CarLastLap.Length ? f.CarLastLap[f.PlayerCarIdx] : 0;
                    if (used > 0.05 && used < 30 && lt > 10)
                    {
                        var fl = new FuelLap { When = DateTime.Now.ToString("s"), Used = Math.Round(used, 3), LapTime = Math.Round(lt, 3),
                            TrackTemp = Math.Round(cond.TrackTempC, 1), AirTemp = Math.Round(cond.AirTempC, 1), Wetness = cond.WetnessPct };
                        _laps.Add(fl);
                        try { File.AppendAllText(_file, _json.Serialize(fl) + "\n"); } catch { }
                    }
                }
                _lastLapCompleted = f.LapCompleted;
                _fuelAtLapStart = f.FuelLevel; _maxFuelInLap = f.FuelLevel; _lapDirty = f.OnPitRoad;
            }

            State = Compute(f, ctx, cond);
        }

        FuelState Compute(Frame f, SessionContext ctx, Conditions cond)
        {
            var s = new FuelState { FuelNow = f.FuelLevel, IsRace = ctx.Kind == "Race" };
            int me = f.PlayerCarIdx;
            double myPace = MyPace(f);

            // ---- fuel per lap for the current conditions ----
            var green = _laps.Where(l => l.Used > 0).ToList();
            if (green.Count > 0)
            {
                s.PerLapLast = green[green.Count - 1].Used;
                double wsum = 0, sum = 0;
                for (int i = 0; i < green.Count; i++)
                {
                    var l = green[i];
                    double w = 0.4 + 0.6 * (i + 1.0) / green.Count;                                  // newer laps count more
                    if (!double.IsNaN(cond.TrackTempC)) w *= Math.Exp(-Math.Abs(l.TrackTemp - cond.TrackTempC) / 6.0);   // similar track temp
                    w *= Math.Exp(-Math.Abs(l.Wetness - cond.WetnessPct) / 20.0);                    // wet vs dry
                    if (!double.IsNaN(myPace)) w *= Math.Exp(-Math.Abs(l.LapTime - myPace) / Math.Max(1, myPace * 0.02));   // similar pace
                    wsum += w; sum += w * l.Used;
                }
                s.PerLapNow = wsum > 1e-9 ? sum / wsum : green.Average(l => l.Used);
                s.Samples = green.Count;
                s.HasData = true;
                s.Basis = string.Format(CultureInfo.InvariantCulture, "Based on {0} green-flag laps, weighted towards {1}°C track and your current pace",
                    green.Count, double.IsNaN(cond.TrackTempC) ? 0 : Math.Round(cond.TrackTempC));
            }
            else s.Basis = "Drive a clean green-flag lap to measure fuel use";
            if (s.HasData) s.LapsOfFuel = f.FuelLevel / s.PerLapNow;

            // ---- laps still to drive (race) ----
            int leader = -1;
            for (int i = 0; i < f.CarPos.Length; i++) if (f.CarPos[i] == 1) { leader = i; break; }
            if (leader < 0) leader = me;
            double myLap = !double.IsNaN(myPace) ? myPace : 0;
            double ldLap = leader < f.CarLastLap.Length && f.CarLastLap[leader] > 10 ? f.CarLastLap[leader] : myLap;
            if (leader < f.CarBestLap.Length && f.CarBestLap[leader] > 10 && ldLap <= 10) ldLap = f.CarBestLap[leader];
            double myPct = me < f.CarPct.Length ? Math.Max(0, f.CarPct[me]) : f.Pct;
            double ldPct = leader < f.CarPct.Length ? Math.Max(0, f.CarPct[leader]) : myPct;

            bool lapsLimited = f.SessionLapsRemain > 0 && f.SessionLapsRemain < 32000;
            s.Timed = !lapsLimited && !double.IsNaN(f.SessionTimeRemain) && f.SessionTimeRemain > 0 && f.SessionTimeRemain < 1e6;
            if ((lapsLimited || s.Timed) && myLap > 10 && ldLap > 10)
            {
                // when does the leader take the flag?
                double ldFirst = (1 - ldPct) * ldLap, ldFinish;
                if (lapsLimited) ldFinish = ldFirst + (f.SessionLapsRemain - 1) * ldLap;
                else
                {
                    int k = (int)Math.Max(0, Math.Ceiling((f.SessionTimeRemain - ldFirst) / ldLap));
                    ldFinish = ldFirst + k * ldLap;
                    double slack = ldFinish - f.SessionTimeRemain;        // leader crosses this long after the clock hits zero
                    if (slack < 0.1 * ldLap) s.ExtraLapPossible = true;   // a slightly faster leader beats the clock: one more lap
                }
                // you finish at your first crossing after the leader finishes
                double myFirst = (1 - myPct) * myLap;
                int j = (int)Math.Max(0, Math.Ceiling((ldFinish - myFirst) / myLap));
                double myFinish = myFirst + j * myLap;
                if (myFinish - ldFinish < 0.1 * myLap) s.ExtraLapPossible = true;   // you cross just after the leader: could be one more
                s.LapsToGo = (1 - myPct) + j;
                s.LeaderInfo = leader == me ? "You are leading" :
                    string.Format(CultureInfo.InvariantCulture, "Leader laps in {0}, finishes in about {1}", GhostInstaller.FormatLapTime(ldLap), Clock(ldFinish));
            }

            if (s.HasData && !double.IsNaN(s.LapsToGo))
            {
                double margin = Math.Max(0, _cfg.FuelMarginLaps) * s.PerLapNow;
                s.FuelNeeded = s.LapsToGo * s.PerLapNow + margin;
                s.Spare = f.FuelLevel - s.FuelNeeded;
                s.ToAdd = Math.Max(0, s.FuelNeeded - f.FuelLevel);
                double tank = !double.IsNaN(ctx.FuelMaxL) && ctx.FuelMaxL > 0 ? ctx.FuelMaxL : double.NaN;
                s.Stops = s.ToAdd <= 0 ? 0 : (double.IsNaN(tank) ? 1 : (int)Math.Ceiling(s.ToAdd / tank));
                s.ExtraLapFuel = s.PerLapNow;
                s.MustPitThisLap = s.Stops > 0 && s.LapsOfFuel < 1.3;
            }
            if (PitThisLap) s.MustPitThisLap = true;
            return s;
        }

        double MyPace(Frame f)
        {
            var recent = _laps.Skip(Math.Max(0, _laps.Count - 3)).Select(l => l.LapTime).Where(x => x > 10).ToList();
            if (recent.Count > 0) return recent.OrderBy(x => x).ElementAt(recent.Count / 2);
            int me = f.PlayerCarIdx;
            if (me < f.CarLastLap.Length && f.CarLastLap[me] > 10) return f.CarLastLap[me];
            if (me < f.CarBestLap.Length && f.CarBestLap[me] > 10) return f.CarBestLap[me];
            return double.NaN;
        }

        static string Clock(double sec)
        {
            if (double.IsNaN(sec)) return "-";
            var t = TimeSpan.FromSeconds(Math.Max(0, sec));
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }
    }
}
