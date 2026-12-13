// Selftests for the LMU and AC adapters, using synthetic shared-memory buffers (no sim needed).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GhostCoach
{
    public static class SimSelfTest
    {
        static int _fails;
        static void Check(bool ok, string what)
        {
            if (!ok) { Console.WriteLine("FAIL: " + what); _fails++; }
        }

        /// A struct with every fixed-size array allocated, so it can be marshalled into a buffer.
        static object Init(Type t)
        {
            object o = Activator.CreateInstance(t);
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var ma = (MarshalAsAttribute)Attribute.GetCustomAttribute(f, typeof(MarshalAsAttribute));
                if (f.FieldType.IsArray && ma != null)
                {
                    var et = f.FieldType.GetElementType();
                    var arr = Array.CreateInstance(et, ma.SizeConst);
                    if (et.IsValueType && !et.IsPrimitive) for (int i = 0; i < arr.Length; i++) arr.SetValue(Init(et), i);
                    f.SetValue(o, arr);
                }
                else if (f.FieldType.IsValueType && !f.FieldType.IsPrimitive && !f.FieldType.IsEnum) f.SetValue(o, Init(f.FieldType));
            }
            return o;
        }
        static T New<T>() where T : struct { return (T)Init(typeof(T)); }

        public static int Run(string root)
        {
            _fails = 0;
            var ic = CultureInfo.InvariantCulture;

            // ---- 1) struct layouts: offsets checked against the published C layouts ----
            Console.WriteLine(string.Format(ic, "LMU sizes: telemetry {0}, vehicle scoring {1}, scoring info {2}, wheel {3}, map {4} bytes; scoring at {5}, telemetry at {6}",
                LmuLayout.TelSize, LmuLayout.VehSize, LmuLayout.ScoringInfoSize, Sims.Size<LmuWheel>(), LmuLayout.Total, LmuLayout.ScoringOff, LmuLayout.TelemOff));
            Check(Sims.Size<LmuWheel>() == 260, "LMU wheel size 260");
            Check(Sims.Off<LmuTelemetry>("mPos") == 160, "LMU telemetry mPos at 160");
            Check(Sims.Off<LmuTelemetry>("mGear") == 160 + 24 * 3 + 24 * 3 + 24 * 2, "LMU telemetry mGear offset");
            Check(Sims.Off<LmuVehicleScoring>("mLapDist") == 104, "LMU scoring mLapDist at 104");
            Check(Sims.Off<LmuScoringInfo>("mSession") == 64 && Sims.Off<LmuScoringInfo>("mCurrentET") == 68 && Sims.Off<LmuScoringInfo>("mLapDist") == 88, "LMU scoring info offsets");
            Check(Sims.Size<LmuGeneric>() == 332, "LMU generic block 332 bytes");
            Check(LmuLayout.TelSize % 4 == 0 && LmuLayout.VehSize % 4 == 0, "LMU struct sizes are 4-aligned");
            Console.WriteLine(string.Format(ic, "AC sizes: physics {0}, graphics {1}, static {2} bytes", Sims.Size<AcPhysics>(), Sims.Size<AcGraphics>(), Sims.Size<AcStatic>()));
            Check(Sims.Off<AcPhysics>("PitLimiterOn") == 248 && Sims.Off<AcPhysics>("Abs") == 252 && Sims.Off<AcPhysics>("AirTemp") == 288, "AC physics offsets");
            Check(Sims.Off<AcGraphics>("CompletedLaps") == 132 && Sims.Off<AcGraphics>("NormalizedCarPosition") == 248 &&
                  Sims.Off<AcGraphics>("CarCoordinates") == 252 && Sims.Off<AcGraphics>("IsInPitLane") == 276, "AC graphics offsets");
            Check(Sims.Off<AcStatic>("CarModel") == 68 && Sims.Off<AcStatic>("MaxFuel") == 416 && Sims.Off<AcStatic>("TrackSPlineLength") == 520 &&
                  Sims.Off<AcStatic>("TrackConfiguration") == 524 && Sims.Off<AcStatic>("ErsMaxJ") == 556, "AC static offsets");

            // ---- 2) LMU: decode a synthetic LMU_Data buffer ----
            {
                var buf = new byte[LmuLayout.Total];
                var si = New<LmuScoringInfo>();
                si.mTrackName = Sims.Bytes("Circuit de la Sarthe", 64);
                si.mSession = 2; si.mCurrentET = 500; si.mEndET = 2300; si.mLapDist = 13626; si.mNumVehicles = 2; si.mInRealtime = 1;
                si.mPlayerName = Sims.Bytes("Test Driver", 32); si.mTrackTemp = 31; si.mAmbientTemp = 22; si.mAvgPathWetness = 0.0;
                Sims.Put(buf, LmuLayout.ScoringOff, si);
                var ai = New<LmuVehicleScoring>();
                ai.mID = 3; ai.mPlace = 1; ai.mTotalLaps = 4; ai.mLastLapTime = 205; ai.mLapDist = 6000;
                Sims.Put(buf, LmuLayout.VehOff, ai);
                var me = New<LmuVehicleScoring>();
                me.mID = 7; me.mIsPlayer = 1; me.mPlace = 2; me.mTotalLaps = 3; me.mLastLapTime = 210.5; me.mBestLapTime = 209.9; me.mLapDist = 1000;
                me.mVehicleName = Sims.Bytes("Ferrari AF Corse #50", 64);
                Sims.Put(buf, LmuLayout.VehOff + LmuLayout.VehSize, me);
                buf[LmuLayout.TelemOff] = 2; buf[LmuLayout.TelemOff + 1] = 1; buf[LmuLayout.TelemOff + 2] = 1;
                var tel = New<LmuTelemetry>();
                tel.mID = 7; tel.mElapsedTime = 500.1; tel.mLapNumber = 3; tel.mLapStartET = 400;
                tel.mLocalVel.z = -50; tel.mUnfilteredThrottle = 0.8; tel.mUnfilteredBrake = 0; tel.mUnfilteredSteering = 0.5; tel.mPhysicalSteeringWheelRange = 360;
                tel.mGear = 4; tel.mFuel = 60; tel.mFuelCapacity = 90; tel.mABS = 3; tel.mABSMax = 12; tel.mTC = 2; tel.mTCMax = 10; tel.mABSActive = 1;
                tel.mPos.x = 100; tel.mPos.z = -200; tel.mVehicleModel = Sims.Bytes("Ferrari 499P", 30);
                Action putTel = () => Sims.Put(buf, LmuLayout.TelemInfoOff + LmuLayout.TelSize, tel);
                putTel();

                var st = new LmuState();
                var f = LmuSource.Decode(buf, st);
                double expPct = (1000 + 50 * 0.1) / 13626;
                Console.WriteLine(string.Format(ic, "LMU frame: pct {0:0.0000} (expect {1:0.0000}), {2:0} km/h, steer {3:0.00} rad, gear {4}, fuel {5}, ABS {6}/{7}, TC {8}, pos {9},{10}, lap {11}",
                    f.Pct, expPct, f.Speed * 3.6, f.Steer, f.Gear, f.FuelLevel, f.Abs, f.AbsSetting, f.TcSetting, f.PosX, f.PosY, f.LapCompleted));
                Check(f.Connected && f.OnTrack && f.Sim == Sims.Lmu, "LMU connected and on track");
                Check(Math.Abs(f.Pct - expPct) < 1e-6, "LMU lap distance extrapolation");
                Check(Math.Abs(f.Speed - 50) < 1e-6 && Math.Abs(f.Thr - 0.8) < 1e-6 && Math.Abs(f.Steer + Math.PI / 2) < 1e-6 && f.Gear == 4, "LMU speed / inputs / steer sign");
                Check(f.Abs && f.AbsSetting == 3 && f.TcSetting == 2 && f.FuelLevel == 60 && !f.PitLimiter, "LMU ABS / TC / fuel / limiter");
                Check(f.PosX == 100 && f.PosY == -200, "LMU world position");
                Check(f.LapCompleted == 3 && f.PlayerCarIdx == 1 && Math.Abs(f.CarLastLap[1] - 210.5) < 1e-3 && f.CarPos[0] == 1, "LMU field timing");
                Check(Math.Abs(f.SessionTimeRemain - 1800) < 1e-6, "LMU time remaining");
                Check(f.Yaml != null, "LMU session YAML");
                var ctx = SessionContext.Parse(f.Yaml ?? "", f.SessionNum);
                Console.WriteLine("LMU session: " + ctx.SimName + " | " + ctx.Describe() + " | dir " + ctx.TrackDir + " | car " + ctx.CarPath + " | " + ctx.Kind +
                    " | " + ctx.TrackLengthM + " m | tank " + ctx.FuelMaxL + " L | key " + ctx.Key);
                Check(ctx.Sim == Sims.Lmu && ctx.TrackDir == "circuit de la sarthe" && ctx.CarPath == "ferrari 499p" && ctx.CarName == "Ferrari 499P", "LMU session context names");
                Check(ctx.Kind == "Practice" && Math.Abs(ctx.TrackLengthM - 13626) < 1 && Math.Abs(ctx.FuelMaxL - 90) < 0.01 && ctx.Key.StartsWith("lmu:"), "LMU session kind / length / tank / key");
                Check(ctx.ComboDir("R", "history") == Path.Combine("R", "history", "sim-lmu", "ferrari 499p", "circuit de la sarthe"), "LMU history folder split by sim");

                Check(LmuSource.Decode(buf, st) == null, "LMU: no new telemetry gives no frame");

                // scoring lags behind: same lap, scoring distance slightly lower, the lap distance holds
                tel.mElapsedTime = 500.15; putTel();
                me.mLapDist = 990; Sims.Put(buf, LmuLayout.VehOff + LmuLayout.VehSize, me);
                var f2 = LmuSource.Decode(buf, st);
                Check(f2 != null && f2.Pct >= f.Pct, "LMU lap distance never steps back within a lap");

                // track limits: the lap is invalidated once, counted as one incident
                tel.mElapsedTime = 500.2; tel.mLapInvalidated = 1; tel.mSpeedLimiterActive = 1; putTel();
                var f3 = LmuSource.Decode(buf, st);
                tel.mElapsedTime = 500.25; putTel();
                var f4 = LmuSource.Decode(buf, st);
                Check(f3.Incidents == 1 && f4.Incidents == 1 && f3.PitLimiter, "LMU invalid lap counts once, pit limiter");

                // line crossing: telemetry lap number moves on while scoring still says end of lap
                tel.mLapInvalidated = 0; tel.mSpeedLimiterActive = 0;
                me.mLapDist = 13500; Sims.Put(buf, LmuLayout.VehOff + LmuLayout.VehSize, me);
                tel.mElapsedTime = 503; putTel();
                var f5 = LmuSource.Decode(buf, st);
                tel.mElapsedTime = 503.5; tel.mLapNumber = 4; tel.mLapStartET = 503.4; putTel();
                var f6 = LmuSource.Decode(buf, st);
                Console.WriteLine(string.Format(ic, "LMU crossing: {0:0.0000} then {1:0.0000}", f5.Pct, f6.Pct));
                Check(f5.Pct > 0.98 && f6.Pct < 0.05, "LMU line crossing from telemetry lap number");
                // the next frames: same new lap number, scoring still at the end of the old lap; it must not jump back a lap
                tel.mElapsedTime = 503.55; putTel();
                var f6b = LmuSource.Decode(buf, st);
                tel.mElapsedTime = 503.6; putTel();
                var f6c = LmuSource.Decode(buf, st);
                Check(f6b.Pct < 0.05 && f6c.Pct < 0.05 && f6c.Pct >= f6b.Pct && f6b.Pct >= f6.Pct,
                      string.Format(ic, "LMU after the line, scoring not caught up: stays at the lap start ({0:0.0000}, {1:0.0000})", f6b.Pct, f6c.Pct));
                // scoring catches up with the new lap
                me.mLapDist = 40; Sims.Put(buf, LmuLayout.VehOff + LmuLayout.VehSize, me);
                tel.mElapsedTime = 503.65; putTel();
                var f6d = LmuSource.Decode(buf, st);
                Check(f6d.Pct < 0.05, "LMU after scoring catches up: still early in the lap");

                // no car: garage / menus
                buf[LmuLayout.TelemOff + 2] = 0;
                var f7 = LmuSource.Decode(buf, new LmuState());
                Check(f7.Connected && !f7.OnTrack, "LMU without a car is not on track");
            }

            // ---- 3) AC: decode synthetic acpmf buffers ----
            AcPhysics ph = New<AcPhysics>();
            AcGraphics gr = New<AcGraphics>();
            AcStatic sc = New<AcStatic>();
            var pb = new byte[Sims.Size<AcPhysics>()]; var gb = new byte[Sims.Size<AcGraphics>()]; var sb = new byte[Sims.Size<AcStatic>()];
            {
                ph.PacketId = 1; ph.Gas = 0.7f; ph.Brake = 0.2f; ph.Fuel = 40; ph.Gear = 4; ph.SteerAngle = 0.1f; ph.SpeedKmh = 180;
                ph.PitLimiterOn = 1; ph.AirTemp = 20; ph.RoadTemp = 30;
                gr.Status = 2; gr.Session = 0; gr.CompletedLaps = 2; gr.Position = 1; gr.iCurrentTime = 30000; gr.iLastTime = 95000; gr.iBestTime = 94000;
                gr.NormalizedCarPosition = 0.3f; gr.CarCoordinates[0] = 10; gr.CarCoordinates[2] = 20; gr.SessionTimeLeft = 600000;
                sc.CarModel = "ks_ferrari_488_gt3"; sc.Track = "ks_silverstone"; sc.TrackConfiguration = "gp"; sc.MaxFuel = 120; sc.TrackSPlineLength = 5891;
                sc.PlayerName = "Test"; sc.PlayerSurname = "Driver";
                Sims.Put(pb, 0, ph); Sims.Put(gb, 0, gr); Sims.Put(sb, 0, sc);
                var st = new AcState();
                var f = AcSource.Decode(pb, gb, sb, st, 100.0);
                Console.WriteLine(string.Format(ic, "AC frame: pct {0}, {1:0} km/h, gear {2}, steer {3:0.000}, fuel {4}, limiter {5}, pos {6},{7}, t {8}, last lap {9}",
                    f.Pct, f.Speed * 3.6, f.Gear, f.Steer, f.FuelLevel, f.PitLimiter, f.PosX, f.PosY, f.SessionTime, f.CarLastLap[0]));
                Check(f.Connected && f.OnTrack && f.Sim == Sims.Ac, "AC connected and on track");
                Check(Math.Abs(f.Pct - 0.3) < 1e-6 && Math.Abs(f.Speed - 50) < 1e-4 && f.Gear == 3 && Math.Abs(f.Thr - 0.7) < 1e-6 && f.Steer < 0, "AC pct / speed / gear / inputs");
                Check(f.PitLimiter && f.FuelLevel == 40 && double.IsNaN(f.AbsSetting) && double.IsNaN(f.TcSetting), "AC limiter / fuel / no aid levels");
                Check(f.PosX == 10 && f.PosY == 20 && Math.Abs(f.SessionTime - 30) < 1e-6 && Math.Abs(f.CarLastLap[0] - 95) < 1e-3, "AC position / clock / last lap");
                Check(Math.Abs(f.SessionTimeRemain - 600) < 1e-6 && f.Cond.TrackTempC == 30, "AC time left / track temp");
                var ctx = SessionContext.Parse(f.Yaml ?? "", f.SessionNum);
                Console.WriteLine("AC session: " + ctx.SimName + " | " + ctx.Describe() + " | dir " + ctx.TrackDir + " | car " + ctx.CarPath + " | " + ctx.TrackLengthM + " m | tank " + ctx.FuelMaxL + " L");
                Check(ctx.Sim == Sims.Ac && ctx.CarName == "Ferrari 488 GT3" && ctx.TrackDir == "ks_silverstone gp" && ctx.TrackDisplay == "Silverstone" && ctx.TrackConfig == "GP", "AC session names");
                Check(Math.Abs(ctx.TrackLengthM - 5891) < 1 && Math.Abs(ctx.FuelMaxL - 120) < 0.01, "AC length / tank");
                Check(AcSource.Decode(pb, gb, sb, st, 100.01) == null, "AC: same packet gives no frame");

                // lap timer resets at the line: the session clock keeps running forward
                gr.iCurrentTime = 95000; ph.PacketId = 2; Sims.Put(pb, 0, ph); Sims.Put(gb, 0, gr);
                var a = AcSource.Decode(pb, gb, sb, st, 165.0);
                gr.iCurrentTime = 40; ph.PacketId = 3; gr.CompletedLaps = 3; Sims.Put(pb, 0, ph); Sims.Put(gb, 0, gr);
                var b = AcSource.Decode(pb, gb, sb, st, 165.05);
                Console.WriteLine(string.Format(ic, "AC line crossing: clock {0:0.000} then {1:0.000}", a.SessionTime, b.SessionTime));
                Check(b.SessionTime > a.SessionTime && b.SessionTime - a.SessionTime < 0.1, "AC clock continuous across the line");

                // off track and pit lane
                ph.PacketId = 4; ph.NumberOfTyresOut = 3; gr.IsInPitLane = 1; Sims.Put(pb, 0, ph); Sims.Put(gb, 0, gr);
                var c = AcSource.Decode(pb, gb, sb, st, 166);
                Check(c.Surface == 0 && c.OnPitRoad, "AC off track / pit lane");
                gr.Status = 0; Sims.Put(gb, 0, gr);
                Check(!AcSource.Decode(pb, gb, sb, new AcState(), 1).Connected, "AC off = not connected");
            }

            // ---- 3b) AC EVO: offsets against the community header, then decode synthetic acevo_pmf buffers ----
            {
                Console.WriteLine(string.Format(ic, "AC EVO sizes: physics buffer {0}, graphics {1}, static {2} bytes", AcEvoSource.PhysSize, Sims.Size<AcEvoGraphics>(), Sims.Size<AcEvoStatic>()));
                Check(Sims.Size<EvoTyreState>() == 256 && Sims.Size<EvoDamageState>() == 128 && Sims.Size<EvoPitInfo>() == 64 && Sims.Size<EvoElectronics>() == 128 &&
                      Sims.Size<EvoInstrumentation>() == 128 && Sims.Size<EvoSessionState>() == 256 && Sims.Size<EvoTimingState>() == 256 && Sims.Size<EvoAssistsState>() == 64,
                      "AC EVO sub-struct sizes match the header's static_asserts");
                Check(Sims.Off<EvoSessionState>("time_left_ms") == 48 && Sims.Off<EvoSessionState>("total_lap") == 68 && Sims.Off<EvoElectronics>("is_pitlimiter_on") == 38, "AC EVO sub-struct offsets");
                var want = new Dictionary<string, int>
                {
                    { "rpm", 40 }, { "steer_degrees", 156 }, { "current_km", 160 }, { "current_lap_time_ms", 188 }, { "tyre_lf", 220 }, { "npos", 1244 },
                    { "car_damage", 1260 }, { "car_location", 1388 }, { "pit_info", 1392 }, { "instrumentation", 1488 }, { "fuel_liter_per_lap", 1460 },
                    { "electronics", 1872 }, { "total_lap_count", 2384 }, { "current_pos", 2388 }, { "total_drivers", 2392 }, { "last_laptime_ms", 2396 },
                    { "best_laptime_ms", 2400 }, { "flag", 2404 }, { "session_state", 2476 }, { "timing_state", 2732 }, { "driver_name", 3020 },
                    { "driver_surname", 3053 }, { "car_model", 3086 }, { "is_in_pit_lane", 3120 }, { "is_valid_lap", 3121 }, { "car_coordinates", 3124 },
                    { "max_fuel", 3928 }, { "car_ids", 3940 }
                };
                foreach (var kv in want)
                {
                    int got = Sims.Off<AcEvoGraphics>(kv.Key);
                    if (got != kv.Value) Console.WriteLine("  AC EVO graphics " + kv.Key + " at " + got + ", expected " + kv.Value);
                    Check(got == kv.Value, "AC EVO graphics " + kv.Key + " offset");
                }
                Check(Sims.Size<AcEvoGraphics>() == 4900, "AC EVO graphics 4900 bytes");
                Check(Sims.Off<AcEvoStatic>("session") == 32 && Sims.Off<AcEvoStatic>("number_of_sessions") == 88 && Sims.Off<AcEvoStatic>("track") == 136 &&
                      Sims.Off<AcEvoStatic>("track_configuration") == 169 && Sims.Off<AcEvoStatic>("track_length_m") == 204 && Sims.Size<AcEvoStatic>() == 208, "AC EVO static offsets and size");

                var eph = New<AcPhysics>(); var egr = New<AcEvoGraphics>(); var est = New<AcEvoStatic>();
                var epb = new byte[AcEvoSource.PhysSize]; var egb = new byte[Sims.Size<AcEvoGraphics>()]; var esb = new byte[Sims.Size<AcEvoStatic>()];
                eph.PacketId = 1; eph.Gas = 0.6f; eph.Brake = 0.1f; eph.Fuel = 55; eph.Gear = 5; eph.SpeedKmh = 216; eph.RoadTemp = 34; eph.AirTemp = 21;
                egr.status = 2; egr.steer_degrees = 90; egr.npos = 0.42f; egr.current_lap_time_ms = 41000; egr.last_laptime_ms = 101500; egr.best_laptime_ms = 100900;
                egr.current_pos = 3; egr.abs_active = 1; egr.is_valid_lap = 1; egr.max_fuel = 110;
                egr.electronics.abs_level = 4; egr.electronics.tc_level = 2; egr.electronics_max_limit.abs_level = 10; egr.electronics_max_limit.tc_level = 10;
                egr.session_state.time_left_ms = 1200000;
                egr.player_car_id_a = 77; egr.player_car_id_b = 5; egr.car_ids[2 * 2] = 77; egr.car_ids[2 * 2 + 1] = 5;
                egr.car_coordinates[2 * 3] = 150; egr.car_coordinates[2 * 3 + 2] = -60;
                egr.car_model = Sims.Bytes("ks_porsche_911_gt3_r", 33); egr.driver_name = Sims.Bytes("Test", 33); egr.driver_surname = Sims.Bytes("Driver", 33);
                est.session = 0; est.track = Sims.Bytes("monza", 33); est.track_configuration = Sims.Bytes("gp", 33); est.track_length_m = 5793;
                Sims.Put(epb, 0, eph); Sims.Put(egb, 0, egr); Sims.Put(esb, 0, est);
                var est8 = new AcEvoState();
                var f = AcEvoSource.Decode(epb, egb, esb, est8, 50.0);
                Console.WriteLine(string.Format(ic, "AC EVO frame: pct {0:0.00}, {1:0} km/h, gear {2}, steer {3:0.000}, fuel {4}, ABS {5}/{6}, TC {7}, pos {8},{9}, t {10}, place {11}",
                    f.Pct, f.Speed * 3.6, f.Gear, f.Steer, f.FuelLevel, f.Abs, f.AbsSetting, f.TcSetting, f.PosX, f.PosY, f.SessionTime, f.CarPos[0]));
                Check(f.Connected && f.OnTrack && f.Sim == Sims.AcEvo, "AC EVO connected and on track");
                Check(Math.Abs(f.Pct - 0.42) < 1e-6 && Math.Abs(f.Speed - 60) < 1e-4 && f.Gear == 4 && Math.Abs(f.Thr - 0.6) < 1e-6 && Math.Abs(f.Steer + Math.PI / 2) < 1e-6, "AC EVO pct / speed / gear / inputs / steer");
                Check(f.Abs && f.AbsSetting == 4 && f.TcSetting == 2 && f.FuelLevel == 55 && !f.PitLimiter, "AC EVO ABS / TC levels / fuel");
                Check(f.PosX == 150 && f.PosY == -60, "AC EVO position from the player's slot in the car list");
                Check(Math.Abs(f.SessionTime - 41) < 1e-6 && Math.Abs(f.CarLastLap[0] - 101.5) < 1e-3 && f.CarPos[0] == 3 && Math.Abs(f.SessionTimeRemain - 1200) < 1e-6, "AC EVO clock / last lap / place / time left");
                var ctx = SessionContext.Parse(f.Yaml ?? "", f.SessionNum);
                Console.WriteLine("AC EVO session: " + ctx.SimName + " | " + ctx.Describe() + " | dir " + ctx.TrackDir + " | car " + ctx.CarPath + " | " + ctx.TrackLengthM + " m | tank " + ctx.FuelMaxL + " L | key " + ctx.Key);
                Check(ctx.Sim == Sims.AcEvo && ctx.CarName == "Porsche 911 GT3 R" && ctx.TrackDir == "monza gp" && ctx.TrackDisplay == "Monza" && ctx.TrackConfig == "GP", "AC EVO session names");
                Check(Math.Abs(ctx.TrackLengthM - 5793) < 1 && Math.Abs(ctx.FuelMaxL - 110) < 0.01 && ctx.Key.StartsWith("acevo:"), "AC EVO length / tank / key");
                Check(ctx.ComboDir("R", "history") == Path.Combine("R", "history", "sim-acevo", "ks_porsche_911_gt3_r", "monza gp"), "AC EVO history folder split by sim");
                Check(AcEvoSource.Decode(epb, egb, esb, est8, 50.01) == null, "AC EVO: same packet gives no frame");

                // the lap timer resets at the line: clock keeps running, lap count goes up
                egr.current_lap_time_ms = 101000; eph.PacketId = 2; Sims.Put(epb, 0, eph); Sims.Put(egb, 0, egr);
                var a = AcEvoSource.Decode(epb, egb, esb, est8, 110.0);
                egr.current_lap_time_ms = 30; eph.PacketId = 3; Sims.Put(epb, 0, eph); Sims.Put(egb, 0, egr);
                var b = AcEvoSource.Decode(epb, egb, esb, est8, 110.05);
                Check(b.SessionTime > a.SessionTime && b.SessionTime - a.SessionTime < 0.1 && b.LapCompleted == a.LapCompleted + 1, "AC EVO clock continuous and lap counted at the line");

                // track limits once, pit lane, limiter, off track
                egr.is_valid_lap = 0; egr.car_location = 1; egr.electronics.is_pitlimiter_on = 1; eph.NumberOfTyresOut = 3; eph.PacketId = 4;
                Sims.Put(epb, 0, eph); Sims.Put(egb, 0, egr);
                var c = AcEvoSource.Decode(epb, egb, esb, est8, 111);
                eph.PacketId = 5; Sims.Put(epb, 0, eph);
                var d = AcEvoSource.Decode(epb, egb, esb, est8, 111.02);
                Check(c.Incidents == 1 && d.Incidents == 1 && c.OnPitRoad && c.PitLimiter && c.Surface == 0, "AC EVO invalid lap counts once / pit lane / limiter / off track");
                // a game that never fills in the valid-lap flag doesn't count every lap as invalid
                var fresh = new AcEvoState(); eph.PacketId = 6; Sims.Put(epb, 0, eph);
                Check(AcEvoSource.Decode(epb, egb, esb, fresh, 1).Incidents == 0, "AC EVO: never-valid flag is ignored");
                egr.status = 0; Sims.Put(egb, 0, egr);
                Check(!AcEvoSource.Decode(epb, egb, esb, new AcEvoState(), 1).Connected, "AC EVO off = not connected");
                Check(Sims.HasAidLevels(Sims.AcEvo) && !Sims.HasGarage61(Sims.AcEvo) && !Sims.HasGhost(Sims.AcEvo) && Sims.SimFromFolder("sim-acevo") == Sims.AcEvo, "AC EVO feature switches and folder");

                // active reset, tyres and gear: memory core temperatures (C) and pressures (psi) must be the telemetry's, all four tyres
                var mCore = new[] { 61.784, 60.771, 62.278, 61.657 }; var mPress = new[] { 26.173, 26.076, 25.721, 25.661 };
                var tCore = mCore.Select(x => (float)x).ToArray(); var tPress = mPress.Select(x => (float)x).ToArray();
                Check(EvoReset.TyresMatch(mCore, mPress, tCore, tPress), "EVO reset: tyres that match the telemetry are the player's");
                var warmer = (float[])tCore.Clone(); warmer[2] += 0.5f;
                var lower = (float[])tPress.Clone(); lower[3] -= 0.1f;
                Check(!EvoReset.TyresMatch(mCore, mPress, warmer, tPress) && !EvoReset.TyresMatch(mCore, mPress, tCore, lower), "EVO reset: one tyre off by 0.5 C or 0.1 psi doesn't match");
                Check(!EvoReset.TyresMatch(new[] { double.NaN, 60, 60, 60 }, mPress, tCore, tPress) && !EvoReset.TyresMatch(mCore.Take(3).ToArray(), mPress, tCore, tPress) &&
                      !EvoReset.TyresMatch(new[] { 0.0, 0, 0, 0 }, new[] { 0.0, 0, 0, 0 }, new float[4], new float[4]), "EVO reset: NaN, three tyres or zero pressure never match");
                Func<double, byte[]> nodes = v => { var nb = new byte[252 * 8]; for (int i = 0; i < 252; i++) BitConverter.GetBytes(v + i * 0.1).CopyTo(nb, i * 8); return nb; };
                var hot = nodes(33); BitConverter.GetBytes(double.NaN).CopyTo(hot, 100 * 8);
                Check(EvoReset.NodesLookRight(nodes(33)) && !EvoReset.NodesLookRight(hot) && !EvoReset.NodesLookRight(nodes(800)) && !EvoReset.NodesLookRight(new byte[251 * 8]),
                      "EVO reset: surface nodes are 252 believable temperatures");
                Func<double, double, byte[]> wear = (n, depth) => { var wb = new byte[32]; BitConverter.GetBytes(n).CopyTo(wb, 0); for (int i = 1; i < 4; i++) BitConverter.GetBytes(depth).CopyTo(wb, i * 8); return wb; };
                Check(EvoReset.WearLooksRight(wear(0.024, 2.94)) && !EvoReset.WearLooksRight(wear(-1, 2.9)) && !EvoReset.WearLooksRight(wear(0.02, 75)) && !EvoReset.WearLooksRight(new byte[24]),
                      "EVO reset: wear block is a counter and three tread depths in mm");
                Check(EvoReset.GearName(0) == "reverse" && EvoReset.GearName(1) == "neutral" && EvoReset.GearName(2) == "1st gear" && EvoReset.GearName(4) == "3rd gear" && EvoReset.GearName(7) == "6th gear",
                      "EVO reset: gear names in EVO's numbering (0 R, 1 N, 2 first)");
                Check(EvoReset.GearAfterReset(5, true) == 5 && EvoReset.GearAfterReset(5, false) == 1 && EvoReset.GearAfterReset(0, false) == 1, "EVO reset: saved gear when moving, neutral when standing");
            }

            // ---- 4) a whole AC session through the coach: laps, history per sim, map from world coordinates ----
            {
                var refLap = ReplaySource.SyntheticReference();
                double L = refLap.LengthM, R = L / (2 * Math.PI);
                string croot = Path.Combine(root, "sims");
                var coach = new Coach(croot);
                coach.Log = s => { };
                int done = 0; coach.LapCompleted += r => done++;
                var st = new AcState();
                gr = New<AcGraphics>(); ph = New<AcPhysics>();
                gr.Status = 2; gr.Session = 0;
                int packet = 10; double wall = 0;
                for (int lap = 0; lap < 5; lap++)     // the first lap is joined mid-way, the last never finishes: 3 complete laps
                    for (int k = 0; k < 900; k++)
                    {
                        double pct = (k + 0.5) / 900.0;
                        double tl = refLap.TimeAt(pct);
                        gr.CompletedLaps = lap; gr.iCurrentTime = (int)(tl * 1000); gr.iLastTime = lap > 0 ? (int)(refLap.LapTime * 1000) : 0;
                        gr.NormalizedCarPosition = (float)pct;
                        double ang = 2 * Math.PI * pct;
                        gr.CarCoordinates[0] = (float)(R * Math.Cos(ang)); gr.CarCoordinates[2] = (float)(R * Math.Sin(ang));
                        ph.PacketId = packet++; ph.SpeedKmh = (float)(refLap.SpeedAt(pct) * 3.6); ph.Gas = (float)refLap.ThrAt(pct); ph.Brake = (float)refLap.BrakeAt(pct);
                        ph.Gear = refLap.GearAt(pct) + 1; ph.Fuel = (float)(80 - 2.4 * (lap + pct));
                        wall = lap * refLap.LapTime + tl;
                        Sims.Put(pb, 0, ph); Sims.Put(gb, 0, gr);
                        var f = AcSource.Decode(pb, gb, sb, st, wall);
                        if (f != null) coach.Process(f);
                    }
                var hist = coach.History;
                string expectDir = Path.Combine(croot, "history", "sim-ac", "ks_ferrari_488_gt3", "ks_silverstone gp");
                Console.WriteLine(string.Format(ic, "AC session through the coach: {0} laps, history {1}, reference {2}", done, hist == null ? "-" : hist.Dir,
                    coach.Ref == null ? "none" : coach.Ref.Label));
                Check(done >= 3, "AC laps detected by the coach");
                // no Garage 61 here: your recorded laps are offered on the Reference page, fastest first
                var own = Controller.OwnLapCandidates(hist, null);
                Console.WriteLine(string.Format(ic, "AC own reference candidates: {0} ({1})", own.Count, string.Join(", ", own.Select(o => GhostInstaller.FormatLapTime(o.LapTime) + " " + o.Date))));
                Check(own.Count >= 1 && own.All(o => o.Source == "own" && o.Driver == "You" && File.Exists(o.File)) &&
                      own.Select(o => o.LapTime).SequenceEqual(own.Select(o => o.LapTime).OrderBy(x => x)), "AC own laps listed as reference candidates");
                Check(Controller.OwnLapCandidates(hist, own.Select(o => new RefCandidate { Driver = "You", LapTime = o.LapTime }).ToList()).Count == 0,
                      "own laps already in the reference folder aren't listed twice");
                Check(hist != null && string.Equals(hist.Dir, expectDir, StringComparison.OrdinalIgnoreCase), "AC history saved under history\\sim-ac\\car\\track");
                Check(coach.Ref != null && coach.Ref.Source == "own" && coach.Ref.HasPos, "AC own best lap becomes the reference, with a map line");
                if (coach.Ref != null && coach.Ref.HasPos && File.Exists(hist.BestLapPath))
                {
                    // saved and reloaded, the line is still a circle of radius R
                    string info;
                    var back = LapTrace.FromCsv(File.ReadAllText(hist.BestLapPath), 0, out info);
                    double cx = 0, cy = 0;
                    var xs = new List<double>(); var ys = new List<double>();
                    for (int bn = 0; bn <= LapTrace.N; bn += 10) { double x, y; back.PosXY(bn, out x, out y); xs.Add(x); ys.Add(y); }
                    cx = xs.Average(); cy = ys.Average();
                    double rMean = xs.Select((x, i) => Math.Sqrt((x - cx) * (x - cx) + (ys[i] - cy) * (ys[i] - cy))).Average();
                    Console.WriteLine(string.Format(ic, "AC map line from world coordinates: radius {0:0.0} m (expect {1:0.0})", rMean, R));
                    Check(back.HasPos && Math.Abs(rMean - R) < 2, "AC map line survives save and reload");

                    // RefAdvisor's line distance works on world-coordinate laps: a line 2 m wider reads as 2 m apart
                    var wide = new LapTrace { LengthM = L, Lat = new double[LapTrace.N + 1], Lon = new double[LapTrace.N + 1] };
                    for (int bn = 0; bn <= LapTrace.N; bn++)
                    {
                        double ang = 2 * Math.PI * bn / LapTrace.N, la, lo;
                        WorldPos.ToLatLon((R + 2) * Math.Cos(ang), (R + 2) * Math.Sin(ang), out la, out lo);
                        wide.Lat[bn] = la; wide.Lon[bn] = lo;
                    }
                    double ld = RefAdvisor.LineDist(back, wide, 100, 1900, back.Lat[LapTrace.N / 2], back.Lon[LapTrace.N / 2]);
                    Console.WriteLine(string.Format(ic, "Line distance on world coordinates: {0:0.00} m (expect about 2)", ld));
                    Check(Math.Abs(ld - 2) < 0.5, "RefAdvisor line distance on world coordinates");
                }
                Check(Sims.HasAidLevels(Sims.Ac) == false && Sims.HasGarage61(Sims.Lmu) == false && Sims.HasGhost(Sims.Ac) == false && Sims.HasGarage61(Sims.IRacing), "per-sim feature switches");
            }

            // ---- 5) corner names for an LMU track, and iRacing keys untouched ----
            {
                var cs = new List<Corner>();
                double[] apex = { .05, .07, .12, .16, .32, .44, .53, .74, .79, .88, .97 };
                for (int i = 0; i < apex.Length; i++) cs.Add(new Corner { Number = i + 1, ApexPct = (apex[i] + 0.01) % 1.0 });
                var ctx = new SessionContext { Sim = Sims.Lmu, TrackDir = "circuit de la sarthe" };
                CornerNames.Apply(cs, ctx.TrackKey, 13626);
                Console.WriteLine("LMU corner names: " + string.Join(", ", cs.Select(c => c.Label)));
                Check(cs[0].CustomName == "Dunlop Curve" && cs[6].CustomName == "Mulsanne" && cs[10].CustomName == "Ford Chicane", "LMU Le Mans corner names");
                var ir = new SessionContext { TrackDir = "silverstone 2019 gp", CarPath = "ferrari296gt3" };
                Check(ir.TrackKey == "silverstone 2019 gp" && ir.Key == "ferrari296gt3@silverstone 2019 gp" &&
                      ir.ComboDir("R", "history") == Path.Combine("R", "history", "ferrari296gt3", "silverstone 2019 gp"), "iRacing keys and folders unchanged");
            }

            // ---- 6) LMU: other cars' laps become reference laps. You, an AI, an online car (no inputs) and a GT3, on a circle ----
            {
                double L = 3000, R = L / (2 * Math.PI), A = 0.5;
                string droot = Path.Combine(root, "lmufield");
                if (Directory.Exists(droot)) Directory.Delete(droot, true);
                string oldRoot = Controller.TestDataRoot;
                Controller.TestDataRoot = droot;
                try
                {
                    var names = new[] { "Test Driver", "AI Fast", "Online Driver", "GT3 Guy" };
                    var control = new sbyte[] { 0, 1, 2, 1 };                       // 0 you, 1 AI, 2 online
                    var cls = new[] { "Hypercar", "Hypercar", "Hypercar", "GT3" };
                    var mdl = new[] { "Ferrari 499P", "Porsche 963", "Ferrari 499P", "Porsche 911 GT3 R" };
                    bool[] inputs = { true, true, false, true };                     // online cars send no pedals or steering
                    // lap time per car and lap index: the AI gets faster from its third lap
                    Func<int, int, double> lapT = (c, k) => c == 0 ? 52.0 : c == 1 ? (k >= 2 ? 49.5 : 50.0) : c == 2 ? 50.5 : 53.0;
                    int nc = names.Length;
                    var lapIdx = new int[nc]; var lapStart = new double[nc]; var best = new double[nc];
                    var buf = new byte[LmuLayout.Total];
                    var si = New<LmuScoringInfo>();
                    si.mTrackName = Sims.Bytes("Test Ring", 64); si.mSession = 2; si.mLapDist = L; si.mNumVehicles = nc; si.mInRealtime = 1; si.mEndET = 5000;
                    si.mPlayerName = Sims.Bytes("Test Driver", 32); si.mTrackTemp = 30; si.mAmbientTemp = 20;
                    var vs = new LmuVehicleScoring[nc]; var tl = new LmuTelemetry[nc];
                    for (int c = 0; c < nc; c++)
                    {
                        vs[c] = New<LmuVehicleScoring>(); vs[c].mID = c + 1; vs[c].mDriverName = Sims.Bytes(names[c], 32);
                        vs[c].mVehicleName = Sims.Bytes(mdl[c] + " #" + (10 + c), 64); vs[c].mVehicleClass = Sims.Bytes(cls[c], 32);
                        vs[c].mControl = control[c]; vs[c].mIsPlayer = (byte)(c == 0 ? 1 : 0); vs[c].mPlace = (byte)(c + 1);
                        tl[c] = New<LmuTelemetry>(); tl[c].mID = c + 1; tl[c].mVehicleModel = Sims.Bytes(mdl[c], 30); tl[c].mFuelCapacity = 90; tl[c].mFuel = 80;
                    }
                    buf[LmuLayout.TelemOff] = (byte)nc; buf[LmuLayout.TelemOff + 1] = 0; buf[LmuLayout.TelemOff + 2] = 1;
                    var st = new LmuState(); var store = new FieldLapStore();
                    SessionContext ctx = null; Conditions cond = null;
                    var laps = new List<FieldLap>(); var why = new List<string>();
                    for (int tick = 1; tick <= 2300; tick++)       // 230 s at 10 Hz
                    {
                        double t = tick * 0.1;
                        bool scoring = tick % 2 == 1;                // scoring at 5 Hz, telemetry every tick
                        if (scoring) si.mCurrentET = t;
                        for (int c = 0; c < nc; c++)
                        {
                            while (t - lapStart[c] >= lapT(c, lapIdx[c]))
                            {
                                double lt = lapT(c, lapIdx[c]);
                                lapStart[c] += lt; lapIdx[c]++; best[c] = best[c] > 0 ? Math.Min(best[c], lt) : lt;
                            }
                            // four slow corners per lap: speed (1 + A cos 8 pi u) with u = share of the lap time
                            double T = lapT(c, lapIdx[c]), u = (t - lapStart[c]) / T;
                            double pct = u + A * Math.Sin(8 * Math.PI * u) / (8 * Math.PI);
                            double v = L / T * (1 + A * Math.Cos(8 * Math.PI * u));
                            double acc = -L / T * A * 8 * Math.PI / T * Math.Sin(8 * Math.PI * u);
                            double ang = 2 * Math.PI * pct;
                            tl[c].mElapsedTime = t; tl[c].mLapNumber = lapIdx[c]; tl[c].mLapStartET = lapStart[c];
                            tl[c].mPos.x = R * Math.Cos(ang); tl[c].mPos.z = R * Math.Sin(ang); tl[c].mLocalVel.z = -v;
                            tl[c].mGear = inputs[c] ? (v > 70 ? 5 : v > 45 ? 4 : 3) : 0;
                            tl[c].mUnfilteredThrottle = inputs[c] ? (acc > 0 ? 1 : 0.1) : 0;
                            tl[c].mUnfilteredBrake = inputs[c] && acc < -3 ? 0.6 : 0;
                            tl[c].mUnfilteredSteering = inputs[c] ? -0.1 : 0;
                            Sims.Put(buf, LmuLayout.TelemInfoOff + c * LmuLayout.TelSize, tl[c]);
                            if (scoring)
                            {
                                vs[c].mLapDist = pct * L; vs[c].mTotalLaps = (short)lapIdx[c]; vs[c].mLapStartET = lapStart[c];
                                vs[c].mLastLapTime = lapIdx[c] > 0 ? lapT(c, lapIdx[c] - 1) : 0; vs[c].mBestLapTime = best[c];
                                vs[c].mPos.x = tl[c].mPos.x; vs[c].mPos.z = tl[c].mPos.z; vs[c].mLocalVel.z = -v;
                                Sims.Put(buf, LmuLayout.VehOff + c * LmuLayout.VehSize, vs[c]);
                            }
                        }
                        if (scoring) Sims.Put(buf, LmuLayout.ScoringOff, si);
                        st.FieldDue = true;
                        var f = LmuSource.Decode(buf, st);
                        if (f == null) continue;
                        if (f.Yaml != null) ctx = SessionContext.Parse(f.Yaml, f.SessionNum);
                        cond = f.Cond;
                        if (f.FieldLaps == null) continue;
                        foreach (var lap in f.FieldLaps)
                        {
                            laps.Add(lap);
                            string w;
                            if (store.Save(ctx, lap, double.NaN, f.Cond, out w) == null) why.Add(lap.Driver + ": " + w);
                        }
                    }
                    Console.WriteLine("LMU field laps: " + string.Join(", ", laps.Select(l => l.Driver + " " + GhostInstaller.FormatLapTime(l.LapTime) + (l.Ai ? " AI" : " online") +
                        (l.NoPedals ? " no pedals" : ""))) + (why.Count > 0 ? " | not kept: " + string.Join("; ", why) : ""));
                    Check(ctx != null, "LMU field test has a session");
                    if (ctx != null)
                    {
                        string dir = RefLibrary.Dir(ctx);
                        var csvs = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.csv").Select(Path.GetFileName).ToList() : new List<string>();
                        Console.WriteLine("LMU field reference files: " + string.Join(", ", csvs));
                        string aiFile = Path.Combine(dir, "AI Fast " + GhostInstaller.FormatLapTime(49.5) + ".csv");
                        string onFile = Path.Combine(dir, "Online Driver " + GhostInstaller.FormatLapTime(50.5) + ".csv");
                        Check(dir == Path.Combine(droot, "reference", "sim-lmu", ctx.CarPath, ctx.TrackDir), "LMU field laps go to reference\\sim-lmu\\car\\track");
                        Check(laps.Count == 3 && !laps.Any(l => l.Driver == "GT3 Guy" || l.Driver == "Test Driver"), "LMU field: only other cars in your class, the first partial lap skipped");
                        Check(File.Exists(aiFile) && File.Exists(onFile) && csvs.Count == 2, "LMU field: one file per driver per session, the AI's slower lap replaced by its faster one");
                        var lib = RefLibrary.Local(ctx);
                        var ai = lib.FirstOrDefault(x => x.Driver == "AI Fast"); var on = lib.FirstOrDefault(x => x.Driver == "Online Driver");
                        Check(ai != null && ai.Origin == "lmu-ai" && !ai.NoPedals && Math.Abs(ai.LapTime - 49.5) < 1e-6 && ai.Car == "Porsche 963" &&
                              on != null && on.Origin == "lmu-online" && on.NoPedals && Math.Abs(on.LapTime - 50.5) < 1e-6 && on.TrackTemp == 30 && on.AirTemp == 20,
                              "LMU field laps listed on the Reference page with source, car, no-pedal flag and conditions");
                        Check(FieldLapStore.RecordedThisRun(aiFile) && FieldLapStore.RecordedThisRun(onFile), "LMU field laps marked as this session");

                        string info;
                        var at = LapTrace.FromCsv(File.ReadAllText(aiFile), 0, out info);
                        var ot = LapTrace.FromCsv(File.ReadAllText(onFile), 0, out info);
                        Func<LapTrace, double> radius = tr =>
                        {
                            var xs = new List<double>(); var ys = new List<double>();
                            for (int bn = 0; bn <= LapTrace.N; bn += 10) { double x, y; tr.PosXY(bn, out x, out y); xs.Add(x); ys.Add(y); }
                            double cx = xs.Average(), cy = ys.Average();
                            return xs.Select((x, i) => Math.Sqrt((x - cx) * (x - cx) + (ys[i] - cy) * (ys[i] - cy))).Average();
                        };
                        double ra = at.HasPos ? radius(at) : double.NaN, ro = ot.HasPos ? radius(ot) : double.NaN;
                        Console.WriteLine(string.Format(ic, "LMU field CSVs: AI {0:0.000} s, online {1:0.000} s, length {2:0} m, map radius {3:0.0} / {4:0.0} m (expect {5:0.0}), AI half-lap time {6:0.00} s",
                            at.LapTime, ot.LapTime, at.LengthM, ra, ro, R, at.TimeAt(0.5)));
                        Check(Math.Abs(at.LapTime - 49.5) < 0.002 && Math.Abs(ot.LapTime - 50.5) < 0.002 && Math.Abs(at.LengthM - L) < 1, "LMU field CSV lap times and length");
                        Check(at.HasPos && ot.HasPos && Math.Abs(ra - R) < 2 && Math.Abs(ro - R) < 2, "LMU field CSVs have the map line");
                        Check(Math.Abs(at.TimeAt(0.5) - 49.5 * 0.5) < 0.15 && Math.Abs(at.TimeAt(0.25) - 49.5 * 0.25) < 0.15, "LMU field lap timing along the lap (for the delta)");
                        Check(!at.NoPedals && at.Thr.Max() > 0.9 && at.Brake.Max() > 0.5 && at.Gear.Max() >= 4 && at.Steer.Max() > 0, "LMU AI lap keeps throttle, brake, gear and steering");
                        Check(ot.NoPedals && ot.Thr.All(x => x == 0) && ot.Brake.All(x => x == 0), "LMU online lap flagged as no pedal data");

                        // the coach on a speed-only reference: corners from the speed trace, compared by speed and line
                        var cs = CornerAnalyzer.Detect(ot);
                        Console.WriteLine("LMU speed-only corners: " + string.Join(", ", cs.Select(c => string.Format(ic, "{0} slow {1:0} m, apex {2:0} m, power {3:0} m{4}",
                            c.Name, c.BrakePct * L, c.ApexPct * L, c.ThrottlePct * L, c.Braked ? "" : " (lift)"))));
                        Check(cs.Count == 4 && cs.Select((c, i) => Math.Abs(c.ApexPct - (0.125 + 0.25 * i))).Max() < 0.02 &&
                              cs.All(c => c.BrakePct < c.ApexPct && c.ThrottlePct >= c.ApexPct), "corners found from speed alone on a no-pedal lap");
                        if (cs.Count > 0)
                        {
                            var cr = CornerAnalyzer.Compare(cs[0], at, ot);
                            Console.WriteLine(string.Format(ic, "AI lap vs online reference at {0}: slowing {1:0.0} m, apex {2:0.0} m, power {3:0.0} m, min speed {4:+0.0} km/h, turn-in {5}",
                                cs[0].Name, cr.BrakeM, cr.ApexM, cr.ThrottleM, cr.MinSpeedKph, double.IsNaN(cr.TurnInM) ? "not judged" : cr.TurnInM.ToString("0.0", ic)));
                            Check(!double.IsNaN(cr.BrakeM) && Math.Abs(cr.BrakeM) < 15 && Math.Abs(cr.ApexM) < 15 && cr.MinSpeedKph > 0 &&
                                  double.IsNaN(cr.TurnInM) && double.IsNaN(cr.PeakBrakeDelta) && !cr.LiftInstead && !cr.NoBrake && !cr.BrakedInLift,
                                  "a lap compared with a no-pedal reference uses speed only (no pedal or steering verdicts)");
                        }
                        Check(CornerAnalyzer.Detect(at).Count >= 2, "the AI lap with pedals still uses the pedal-based corner finder");
                        var cons = LapTrace.Consensus(new List<LapTrace> { at, ot });
                        Check(!cons.NoPedals && Math.Abs(cons.Thr.Max() - at.Thr.Max()) < 1e-9 && cons.HasPos, "a group with a no-pedal lap takes pedals from the laps that have them");

                        // slower than your best + 5 %: not kept (your best from the sim, or from GhostCoach's history)
                        string w2, w3;
                        var slow = new FieldLap { Driver = "Slow AI", Ai = true, LapTime = 60, PlayerBest = 52, SessionKey = "s", Trace = at };
                        var ok = new FieldLap { Driver = "Quick AI", Ai = true, LapTime = 49.5, PlayerBest = double.NaN, SessionKey = "s", Trace = at };
                        Check(store.Save(ctx, slow, double.NaN, cond, out w2) == null && w2.Contains("5%") && store.Save(ctx, ok, 47.0, cond, out w3) == null,
                              "laps slower than your best plus 5% are not kept");
                    }
                }
                finally { Controller.TestDataRoot = oldRoot; }
            }

            Console.WriteLine(_fails == 0 ? "Sim adapters: all checks passed" : ("Sim adapters: " + _fails + " failed"));
            return _fails;
        }
    }
}
