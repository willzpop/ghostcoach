// LMU's timing snapshot for the relative, standings and weather overlays (TimingBoard), built from LMU_Data's scoring block
// each time LMU updates it (about 5 times a second). The entry-name parse, track-limits points, virtual energy / fuel
// rule and grip levels follow iR Dashies (MIT, Copyright (c) 2024 Tarik Alani, https://github.com/tariknz/irdashies;
// see THIRD_PARTY_NOTICES.md).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GhostCoach
{
    /// What LMU's telemetry slots say about one car (read about 10 times a second, with every car's telemetry).
    public class LmuCarInfo
    {
        public string Model = "", Compound = "";
        public double Energy = double.NaN;    // virtual energy 0..1 (0 for cars without it)
        public int TrackLimitSteps = -1;
    }

    public static class LmuBoard
    {
        static readonly int oTelId = Sims.Off<LmuTelemetry>("mID"), oTelModel = Sims.Off<LmuTelemetry>("mVehicleModel"),
            oTelCompound = Sims.Off<LmuTelemetry>("mFrontTireCompoundName"), oTelVe = Sims.Off<LmuTelemetry>("mVirtualEnergy"),
            oTelSteps = Sims.Off<LmuTelemetry>("mTrackLimitsSteps");

        /// Reads each car's model, tyres, virtual energy and track-limits steps from the telemetry slots
        /// (only when Copy fetched every car's telemetry).
        public static void ReadCarInfo(byte[] buf, Dictionary<int, LmuCarInfo> info)
        {
            int p = buf[LmuLayout.TelemOff + 1];
            int active = Math.Min(LmuLayout.MaxVehicles, Math.Max((int)buf[LmuLayout.TelemOff], p < LmuLayout.MaxVehicles ? p + 1 : 0));
            for (int i = 0; i < active; i++)
            {
                int o = LmuLayout.TelemInfoOff + i * LmuLayout.TelSize;
                if (o + LmuLayout.TelSize > buf.Length) break;
                int id = BitConverter.ToInt32(buf, o + oTelId);
                string model = Str(buf, o + oTelModel, 30), comp = Str(buf, o + oTelCompound, 18);
                if (model.Length == 0 && comp.Length == 0) continue;
                float ve = BitConverter.ToSingle(buf, o + oTelVe);
                info[id] = new LmuCarInfo
                {
                    Model = model, Compound = comp, Energy = float.IsNaN(ve) || ve < 0 ? double.NaN : Math.Min(1, ve),
                    TrackLimitSteps = buf[o + oTelSteps]
                };
            }
        }

        static string Str(byte[] b, int o, int len)
        {
            var x = new byte[len];
            Array.Copy(b, o, x, 0, len);
            return Sims.Str(x);
        }

        public static string SessionName(int s)
        {
            if (s <= 0) return "Test";
            if (s <= 4) return "Practice";
            if (s <= 8) return "Qualify";
            if (s == 9) return "Warmup";
            return "Race";
        }

        static readonly string[] Grip = { "Green", "Low", "Medium", "Heavy", "Saturated" };

        /// One snapshot. vs = the scoring entries, me = the player's entry (or -1), tel = the player's telemetry,
        /// len = lap length (m), info = what the telemetry slots say per car id (from ReadCarInfo).
        public static TimingBoard Build(LmuScoringInfo si, LmuVehicleScoring[] vs, int me, LmuTelemetry tel, double len, Dictionary<int, LmuCarInfo> info)
        {
            var b = new TimingBoard { Sim = Sims.Lmu, Stamp = DateTime.UtcNow, TrackLen = len, TrackName = Sims.Str(si.mTrackName) };
            b.Session = SessionName(si.mSession);
            b.Kind = si.mSession <= 0 ? "Test" : TimingBoard.KindOf(b.Session);
            b.IsRace = si.mSession >= 10;
            if (si.mEndET > 0 && si.mEndET < 1e6) { b.Timed = true; b.TimeTotal = si.mEndET; b.TimeLeft = Math.Max(0, si.mEndET - si.mCurrentET); }
            if (si.mMaxLaps > 0 && si.mMaxLaps < 10000) b.MaxLaps = si.mMaxLaps;
            b.AirC = si.mAmbientTemp; b.TrackC = si.mTrackTemp;
            b.Wetness = Clamp01(si.mAvgPathWetness); b.Rain = Clamp01(si.mRaining);
            b.TimeOfDay = ClockSeconds(si.mTimeOfDay);
            if (si.mWind.x != 0 || si.mWind.z != 0) b.WindMs = Math.Sqrt(si.mWind.x * si.mWind.x + si.mWind.z * si.mWind.z);
            if (si.mTrackGripLevel <= 4) { b.Rubber = si.mTrackGripLevel / 4.0; b.RubberText = Grip[si.mTrackGripLevel]; }
            if (si.mTrackLimitsStepsPerPoint > 0)
            {
                b.IncidentsAreTrackLimits = true;
                b.Incidents = tel.mTrackLimitsSteps / (double)si.mTrackLimitsStepsPerPoint;
                if (si.mTrackLimitsStepsPerPenalty > 0) b.IncidentLimit = si.mTrackLimitsStepsPerPenalty / (double)si.mTrackLimitsStepsPerPoint;
            }
            if (tel.mRearBrakeBias > 0 && tel.mRearBrakeBias < 1) b.BrakeBiasFront = (1 - tel.mRearBrakeBias) * 100;
            b.FuelL = tel.mFuel;

            var classes = new List<string>();
            for (int i = 0; i < vs.Length; i++)
            {
                var v = vs[i];
                var c = new TimingCar
                {
                    Id = v.mID, Slot = i, Place = v.mPlace, Laps = v.mTotalLaps,
                    Driver = Sims.Str(v.mDriverName), ClassLabel = ClassLabel(Sims.Str(v.mVehicleClass)),
                    Best = v.mBestLapTime > 0 ? v.mBestLapTime : 0, Last = v.mLastLapTime > 0 ? v.mLastLapTime : 0,
                    LapDist = v.mLapDist, EstLap = v.mEstimatedLapTime > 0 ? v.mEstimatedLapTime : 0,
                    TimeIntoLap = v.mTimeIntoLap >= 0 && v.mTimeIntoLap < 1e5 ? v.mTimeIntoLap : double.NaN,
                    TimeBehindLeader = v.mTimeBehindLeader, LapsBehindLeader = v.mLapsBehindLeader,
                    IsPlayer = i == me, InPits = v.mInPits != 0, InGarage = v.mInGarageStall != 0
                };
                c.IsAi = !c.IsPlayer && v.mControl == 1;
                string name = Sims.Str(v.mVehicleName);
                c.Number = CarNumber(name) ?? "";
                c.Team = TeamName(name) ?? "";
                LmuCarInfo ci;
                string model = "";
                double ve = double.NaN;
                if (info != null && info.TryGetValue(v.mID, out ci))
                {
                    model = ci.Model; c.Compound = ci.Compound; ve = ci.Energy;
                    if (ci.TrackLimitSteps >= 0 && si.mTrackLimitsStepsPerPoint > 0) c.TrackLimits = ci.TrackLimitSteps / (double)si.mTrackLimitsStepsPerPoint;
                }
                if (c.IsPlayer)
                {
                    string m = Sims.Str(tel.mVehicleModel);
                    if (m.Length > 0) model = m;
                    c.Compound = Sims.Str(tel.mFrontTireCompoundName);
                    ve = tel.mVirtualEnergy;
                    if (si.mTrackLimitsStepsPerPoint > 0) c.TrackLimits = b.Incidents;
                }
                // virtual energy where the car has it, fuel otherwise
                c.Energy = ve > 0 ? Math.Min(1, ve) : (v.mFuelFraction > 0 ? v.mFuelFraction / 255.0 : double.NaN);
                c.Car = model.Length > 0 ? model : name;
                c.Brand = TimingBoard.Brand(model) ?? TimingBoard.Brand(name + " " + Sims.Str(v.mVehFilename));
                if (!classes.Contains(c.ClassLabel)) classes.Add(c.ClassLabel);
                b.Cars.Add(c);
                if (c.IsPlayer) b.Player = c;
            }
            foreach (var c in b.Cars) c.ClassColor = TimingBoard.ClassColor(c.ClassLabel, classes.IndexOf(c.ClassLabel));
            b.RankClasses();
            return b;
        }

        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        /// LMU's header doesn't give mTimeOfDay's unit: hours (0-24), minutes (to 1440) or seconds are all accepted.
        static double ClockSeconds(float v)
        {
            if (float.IsNaN(v) || v < 0) return double.NaN;
            if (v <= 24) return v * 3600;
            if (v <= 1440) return v * 60;
            if (v <= 86400 * 2) return v % 86400;
            return double.NaN;
        }

        // ---------------- names (after iR Dashies' entryName.ts) ----------------

        static readonly Regex NumberRx = new Regex("#([^:]*)"), NumberHead = new Regex(@"^\d+[A-Za-z]?");

        /// LMU names an entry "<Team> #<Number>:<Series>". The number, or null when the name has none.
        public static string CarNumber(string vehicleName)
        {
            if (string.IsNullOrEmpty(vehicleName)) return null;
            var m = NumberRx.Match(vehicleName);
            if (!m.Success) return null;
            string raw = m.Groups[1].Value.Trim();
            if (raw.Length == 0 || !char.IsDigit(raw[0])) return null;
            var h = NumberHead.Match(raw);
            return h.Success ? h.Value : null;
        }

        /// Whatever comes before the number; null when there's no number (an AI entry may be named after its car).
        public static string TeamName(string vehicleName)
        {
            if (string.IsNullOrEmpty(vehicleName)) return null;
            int hash = vehicleName.IndexOf('#');
            if (hash <= 0) return null;
            string team = vehicleName.Substring(0, hash).Trim();
            return team.Length > 0 ? team : null;
        }

        /// LMU's class names, as its own screens show them.
        public static string ClassLabel(string raw)
        {
            string k = new string((raw ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (k.StartsWith("hyper")) return "HYPERCAR";
            if (k.StartsWith("lmp2")) return "LMP2";
            if (k.StartsWith("lmp3")) return "LMP3";
            if (k.StartsWith("lmgt3") || k.StartsWith("gt3")) return "LMGT3";
            if (k.StartsWith("lmgte") || k.StartsWith("gte")) return "LMGTE";
            return (raw ?? "").Trim().ToUpperInvariant();
        }
    }
}
