// Assetto Corsa EVO: Local\acevo_pmf_physics / acevo_pmf_graphics / acevo_pmf_static.
// Layout mirrors the community header in dSyncro/acevo-shared-memory (wrapper.hpp, #pragma pack(4)).
//  * physics keeps AC1's layout for its first 416 bytes, so it is read with AcPhysics.
//  * graphics and static are new EVO structs with single-byte strings.
// C++ bool is one byte, so bools are mirrored as byte.
using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace GhostCoach
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoTyreState
    {
        public float slip;
        public byte lockB;
        public float tyre_pression, tyre_temperature_c, brake_temperature_c, brake_pressure,
            tyre_temperature_left, tyre_temperature_center, tyre_temperature_right;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] tyre_compound_front;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] tyre_compound_rear;
        public float tyre_normalized_pressure, tyre_normalized_temperature_left, tyre_normalized_temperature_center,
            tyre_normalized_temperature_right, brake_normalized_temperature, tyre_normalized_temperature_core;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoDamageState
    {
        public float damage_front, damage_rear, damage_left, damage_right, damage_center,
            damage_suspension_lf, damage_suspension_rf, damage_suspension_lr, damage_suspension_rr;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 92)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoPitInfo
    {
        public sbyte damage, fuel, tyres_lf, tyres_rf, tyres_lr, tyres_rr;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 58)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoElectronics
    {
        public sbyte tc_level, tc_cut_level, abs_level, esc_level, ebb_level;
        public float brake_bias;
        public sbyte engine_map_level;
        public float turbo_level;
        public sbyte ers_deployment_map;
        public float ers_recharge_map;
        public byte is_ers_heat_charging_on, is_ers_overtake_mode_on, is_drs_open;
        public sbyte diff_power_level, diff_coast_level, front_bump_damper_level, front_rebound_damper_level,
            rear_bump_damper_level, rear_rebound_damper_level;
        public byte is_ignition_on, is_pitlimiter_on;
        public sbyte active_performance_mode;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 88)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoInstrumentation
    {
        public sbyte main_light_stage, special_light_stage, cockpit_light_stage, wiper_level;
        public byte rain_lights, direction_light_left, direction_light_right, flashing_lights, warning_lights;
        public sbyte selected_display_index;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public sbyte[] display_current_page_index;
        public byte are_headlights_visible;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 101)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoSessionState
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] phase_name;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] time_left;
        public int time_left_ms;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] wait_time;
        public int total_lap, current_lap, lights_on, lights_mode;
        public float lap_length_km;
        public int end_session_flag;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] time_to_next_session;
        public byte disconnected_from_server, restart_season_enabled, ui_enable_drive, ui_enable_setup,
            is_ready_to_next_blinking, show_waiting_for_players;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 140)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoTimingState
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] current_laptime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] delta_current;
        public int delta_current_p;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] last_laptime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] delta_last;
        public int delta_last_p;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] best_laptime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] ideal_laptime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] total_time;
        public byte is_invalid;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 137)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct EvoAssistsState
    {
        public byte auto_gear, auto_blip, auto_clutch, auto_clutch_on_start, manual_ignition_e_start, auto_pit_limiter, standing_start_assist;
        public float auto_steer, arcade_stability_control;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] place_holder;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct AcEvoGraphics
    {
        public int packetId;
        public int status;          // 0 off, 1 replay, 2 live, 3 pause
        public ulong focused_car_id_a, focused_car_id_b, player_car_id_a, player_car_id_b;
        public ushort rpm;
        public byte is_rpm_limiter_on, is_change_up_rpm, is_change_down_rpm, tc_active, abs_active, esc_active, launch_active,
            is_ignition_on, is_engine_running, kers_is_charging, is_wrong_way, is_drs_available, battery_is_charging,
            is_max_kj_per_lap_reached, is_max_charge_kj_per_lap_reached;
        public short display_speed_kmh, display_speed_mph, display_speed_ms;
        public float pitspeeding_delta;
        public short gear_int;
        public float rpm_percent, gas_percent, brake_percent, handbrake_percent, clutch_percent, steering_percent,
            ffb_strength, car_ffb_mupliplier, water_temperature_percent, water_pressure_bar, fuel_pressure_bar;
        public sbyte water_temperature_c, air_temperature_c;
        public float oil_temperature_c, oil_pressure_bar, exhaust_temperature_c, g_forces_x, g_forces_y, g_forces_z,
            turbo_boost, turbo_boost_level, turbo_boost_perc;
        public int steer_degrees;
        public float current_km;
        public uint total_km, total_driving_time_s;
        public int time_of_day_hours, time_of_day_minutes, time_of_day_seconds, delta_time_ms, current_lap_time_ms, predicted_lap_time_ms;
        public float fuel_liter_current_quantity, fuel_liter_current_quantity_percent, fuel_liter_per_km, km_per_fuel_liter, current_torque;
        public int current_bhp;
        public EvoTyreState tyre_lf, tyre_rf, tyre_lr, tyre_rr;
        public float npos, kers_charge_perc, kers_current_perc, control_lock_time;
        public EvoDamageState car_damage;
        public int car_location;    // 1 pit lane, 2 pit entry, 3 pit exit, 4 track
        public EvoPitInfo pit_info;
        public float fuel_liter_used, fuel_liter_per_lap, laps_possible_with_fuel, battery_temperature, battery_voltage,
            instantaneous_fuel_liter_per_km, instantaneous_km_per_fuel_liter, gear_rpm_window;
        public EvoInstrumentation instrumentation, instrumentation_min_limit, instrumentation_max_limit;
        public EvoElectronics electronics, electronics_min_limit, electronics_max_limit, electronics_is_modifiable;
        public int total_lap_count;
        public uint current_pos, total_drivers;
        public int last_laptime_ms, best_laptime_ms;
        public int flag, global_flag;   // 5 = yellow
        public uint max_gears;
        public int engine_type;
        public byte has_kers, is_last_lap;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] performance_mode_name;
        public float diff_coast_raw_value, diff_power_raw_value;
        public int race_cut_gained_time_ms, distance_to_deadline;
        public float race_cut_current_delta;
        public EvoSessionState session_state;
        public EvoTimingState timing_state;
        public int player_ping, player_latency, player_cpu_usage, player_cpu_usage_avg, player_qos, player_qos_avg, player_fps, player_fps_avg;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] driver_name;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] driver_surname;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] car_model;
        public byte is_in_pit_box, is_in_pit_lane, is_valid_lap;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 180)] public float[] car_coordinates;   // [60][3]
        public float gap_ahead, gap_behind;
        public byte active_cars;
        public float fuel_per_lap, fuel_estimated_laps;
        public EvoAssistsState assists_state;
        public float max_fuel, max_turbo_boost;
        public byte use_single_compound;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 120)] public ulong[] car_ids;          // [60][2]
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct AcEvoStatic
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] sm_version;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 15)] public byte[] ac_evo_version;
        public int session;         // -1 unknown, 0 time attack, 1 race, 2 hot stint, 3 cruise
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] session_name;
        public byte event_id, session_id;
        public int starting_grip;
        public float starting_ambient_temperature_c, starting_ground_temperature_c;
        public byte is_static_weather, is_timed_race, is_online;
        public int number_of_sessions;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] nation;
        public float longitude, latitude;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] track;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 33)] public byte[] track_configuration;
        public float track_length_m;
    }

    public class AcEvoState
    {
        public int LastPacket = int.MinValue;
        public double TimeBase, PrevCur = -1, PrevWall;
        public int Laps;
        public bool SeenValid, PrevInvalid;
        public int Incidents;
        public string YamlKey = "";
    }

    public class AcEvoSource : ITelemetrySource
    {
        public const string PhysName = "Local\\acevo_pmf_physics", GfxName = "Local\\acevo_pmf_graphics", StatName = "Local\\acevo_pmf_static";
        public static readonly int PhysSize = Math.Max(800, Sims.Size<AcPhysics>());
        MemoryMappedFile _mp, _mg, _ms;
        MemoryMappedViewAccessor _vp, _vg, _vs;
        readonly byte[] _p = new byte[PhysSize], _g = new byte[Sims.Size<AcEvoGraphics>()], _s = new byte[Sims.Size<AcEvoStatic>()];
        readonly AcEvoState _st = new AcEvoState();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        DateTime _retry = DateTime.MinValue, _lastNew = DateTime.UtcNow;
        int _lastRaw = int.MinValue;

        bool Open()
        {
            if (_vp != null) return true;
            if (DateTime.UtcNow < _retry) return false;
            try
            {
                _mp = MemoryMappedFile.OpenExisting(PhysName, MemoryMappedFileRights.Read);
                _mg = MemoryMappedFile.OpenExisting(GfxName, MemoryMappedFileRights.Read);
                _ms = MemoryMappedFile.OpenExisting(StatName, MemoryMappedFileRights.Read);
                _vp = _mp.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                _vg = _mg.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                _vs = _ms.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                _lastNew = DateTime.UtcNow;
                return true;
            }
            catch { CloseMaps(); _retry = DateTime.UtcNow.AddSeconds(1); return false; }
        }

        /// Lets go of the maps but keeps the session state (used when the data goes quiet).
        void CloseMaps()
        {
            foreach (var v in new IDisposable[] { _vp, _vg, _vs, _mp, _mg, _ms }) if (v != null) v.Dispose();
            _vp = _vg = _vs = null; _mp = _mg = _ms = null;
        }

        public void Close()
        {
            CloseMaps();
            _st.YamlKey = ""; _st.LastPacket = int.MinValue; _st.PrevCur = -1; _st.SeenValid = false; _st.PrevInvalid = false;
        }

        static void Read(MemoryMappedViewAccessor v, byte[] b)
        {
            int n = (int)Math.Min(b.Length, v.Capacity);
            v.ReadArray(0, b, 0, n);
            if (n < b.Length) Array.Clear(b, n, b.Length - n);
        }

        public Frame Next()
        {
            for (int i = 0; i < 20; i++)
            {
                if (!Open()) { Thread.Sleep(200); return new Frame { Connected = false, Sim = Sims.AcEvo }; }
                Read(_vp, _p);
                int raw = BitConverter.ToInt32(_p, 0);
                if (raw != _lastRaw) { _lastRaw = raw; _lastNew = DateTime.UtcNow; }
                else if ((DateTime.UtcNow - _lastNew).TotalSeconds > 10)
                {
                    // nothing new for 10 s: let go of the maps, so they vanish once the game has quit and
                    // the sim detection can move on (while paused they are simply opened again)
                    CloseMaps(); _retry = DateTime.UtcNow.AddSeconds(2);
                    return null;
                }
                Read(_vg, _g); Read(_vs, _s);
                var f = Decode(_p, _g, _s, _st, _clock.Elapsed.TotalSeconds);
                if (f != null) { if (!f.OnTrack) Thread.Sleep(100); return f; }
                Thread.Sleep(5);
            }
            return null;
        }

        static string SessionType(int s)
        {
            switch (s)
            {
                case 0: return "Time Attack";
                case 1: return "Race";
                case 2: return "Hotlap";
                default: return "Practice";
            }
        }

        /// One Frame from copies of the three AC EVO maps. wallSec = a steady clock, used only to place the line crossing.
        public static Frame Decode(byte[] physB, byte[] gfxB, byte[] statB, AcEvoState st, double wallSec)
        {
            int status = BitConverter.ToInt32(gfxB, 4);
            var f = new Frame { Connected = status != 0, Sim = Sims.AcEvo };
            if (!f.Connected) { st.PrevCur = -1; return f; }
            int packet = BitConverter.ToInt32(physB, 0);
            if (packet == st.LastPacket) return null;    // nothing new (also while paused)
            st.LastPacket = packet;
            var p = Sims.Get<AcPhysics>(physB, 0);
            var g = Sims.Get<AcEvoGraphics>(gfxB, 0);
            var s = Sims.Get<AcEvoStatic>(statB, 0);

            f.OnTrack = status == 2 || status == 3;
            bool pitLane = g.is_in_pit_lane != 0 || (g.car_location >= 1 && g.car_location <= 3);
            f.OnPitRoad = pitLane || g.is_in_pit_box != 0;
            f.Surface = g.is_in_pit_box != 0 ? 1 : p.NumberOfTyresOut > 2 ? 0 : 3;   // more than 2 wheels out = off track
            f.Pct = Math.Max(0, Math.Min(0.99999, g.npos));
            f.Speed = p.SpeedKmh / 3.6;
            f.Thr = Math.Max(0, Math.Min(1, p.Gas)); f.Brake = Math.Max(0, Math.Min(1, p.Brake));
            f.Steer = -g.steer_degrees * Math.PI / 180;      // degrees from centre, right taken as positive; iRacing is positive to the left
            f.Gear = p.Gear - 1;                              // 0 reverse, 1 neutral, 2 first
            f.FuelLevel = p.Fuel > 0 ? p.Fuel : g.fuel_liter_current_quantity;
            f.Abs = g.abs_active != 0;
            if (g.electronics_max_limit.abs_level > 0) f.AbsSetting = g.electronics.abs_level;
            if (g.electronics_max_limit.tc_level > 0) f.TcSetting = g.electronics.tc_level;
            if (p.PitLimiterOn != 0 || g.electronics.is_pitlimiter_on != 0) f.EngineWarnings |= 0x10;

            // the player's slot in the 60-car coordinate list (matched by car id; slot 0 when ids are missing)
            int idx = 0;
            if ((g.player_car_id_a != 0 || g.player_car_id_b != 0) && g.car_ids != null)
                for (int i = 0; i < 60; i++)
                    if (g.car_ids[2 * i] == g.player_car_id_a && g.car_ids[2 * i + 1] == g.player_car_id_b) { idx = i; break; }
            if (g.car_coordinates != null) { f.PosX = g.car_coordinates[idx * 3]; f.PosY = g.car_coordinates[idx * 3 + 2]; }

            // session clock from the game's lap timer, so lap times match the game and pausing doesn't count
            double cur = g.current_lap_time_ms / 1000.0;
            f.SimLapTime = cur;
            f.SimTimerStart = st.PrevCur >= 0 && (cur + 0.5 < st.PrevCur || (st.PrevCur <= 0.001 && cur > 0));
            if (st.PrevCur >= 0 && cur + 0.5 < st.PrevCur)
            {
                st.TimeBase += st.PrevCur + Math.Max(0, (wallSec - st.PrevWall) - cur);
                st.Laps++;
            }
            st.PrevCur = cur; st.PrevWall = wallSec;
            f.SessionTime = st.TimeBase + cur;

            // an invalid lap (track limits) counts as an incident, so the lap is ignored like iRacing's incident points.
            // Only once the game has shown a valid lap, in case the flag is never filled in.
            bool inval = g.is_valid_lap == 0;
            if (!inval) st.SeenValid = true;
            if (st.SeenValid && inval && !st.PrevInvalid) st.Incidents++;
            st.PrevInvalid = inval;
            f.Incidents = st.Incidents;
            if (g.global_flag == 5) f.SessionFlags |= 0x4000;    // yellow for the whole track

            f.LapCompleted = st.Laps;
            f.PlayerCarIdx = 0;
            f.CarPct = new[] { (float)f.Pct }; f.CarLastLap = new[] { g.last_laptime_ms > 0 ? g.last_laptime_ms / 1000f : 0f };
            f.CarBestLap = new[] { g.best_laptime_ms > 0 ? g.best_laptime_ms / 1000f : 0f };
            f.CarLap = new[] { st.Laps }; f.CarPos = new[] { (int)g.current_pos }; f.CarSurface = new[] { f.Surface };
            if (g.session_state.time_left_ms > 0) f.SessionTimeRemain = g.session_state.time_left_ms / 1000.0;
            f.SessionLapsRemain = 32767;
            f.SessionNum = Math.Max(0, s.session);
            f.Cond.TrackTempC = p.RoadTemp > 0 ? p.RoadTemp : s.starting_ground_temperature_c > 0 ? s.starting_ground_temperature_c : double.NaN;
            f.Cond.AirTempC = p.AirTemp > 0 ? p.AirTemp : s.starting_ambient_temperature_c > 0 ? s.starting_ambient_temperature_c : double.NaN;
            f.Cond.UsagePct = 50;

            string track = Sims.Str(s.track), config = Sims.Str(s.track_configuration), car = Sims.Str(g.car_model);
            double len = s.track_length_m > 100 ? s.track_length_m : g.session_state.lap_length_km * 1000;
            string trackDir = Sims.Slug(track + (config.Length > 0 ? " " + config : ""));
            string key = track + "|" + config + "|" + car + "|" + s.session;
            if (key != st.YamlKey && track.Length > 0 && len > 100)
            {
                st.YamlKey = key;
                string stype = SessionType(s.session);
                f.Yaml = Sims.Yaml(Sims.AcEvo, trackDir, Sims.Pretty(track), config.Length > 0 ? Sims.Pretty(config) : "", len,
                    f.SessionNum, stype, stype, f.Cond.TrackTempC, f.Cond.AirTempC, Sims.Slug(car), Sims.Pretty(car),
                    (Sims.Str(g.driver_name) + " " + Sims.Str(g.driver_surname)).Trim(), g.max_fuel);
            }
            return f;
        }

        public void Dispose() { Close(); }
    }
}
