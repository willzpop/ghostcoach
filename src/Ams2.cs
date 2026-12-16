// Automobilista 2: the Project CARS 2 style shared memory "$pcars2$" (Options, System: Shared Memory = "Project CARS 2").
// Layout from Reiza's SharedMemory.h (version 14) in the game's Support\SharedMemory folder: default packing, C++ bool = 1 byte.
using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace GhostCoach
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Ams2Participant
    {
        public byte mIsActive;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mWorldPosition;
        public float mCurrentLapDistance;
        public uint mRacePosition, mLapsCompleted, mCurrentLap;
        public int mCurrentSector;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Ams2Shared
    {
        public uint mVersion, mBuildVersionNumber;
        public uint mGameState, mSessionState, mRaceState;
        public int mViewedParticipantIndex, mNumParticipants;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public Ams2Participant[] mParticipantInfo;
        public float mUnfilteredThrottle, mUnfilteredBrake, mUnfilteredSteering, mUnfilteredClutch;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mCarName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mCarClassName;
        public uint mLapsInEvent;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTrackLocation;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTrackVariation;
        public float mTrackLength;
        public int mNumSectors;
        public byte mLapInvalidated;
        public float mBestLapTime, mLastLapTime, mCurrentTime, mSplitTimeAhead, mSplitTimeBehind, mSplitTime, mEventTimeRemaining,
            mPersonalFastestLapTime, mWorldFastestLapTime,
            mCurrentSector1Time, mCurrentSector2Time, mCurrentSector3Time, mFastestSector1Time, mFastestSector2Time, mFastestSector3Time,
            mPersonalFastestSector1Time, mPersonalFastestSector2Time, mPersonalFastestSector3Time,
            mWorldFastestSector1Time, mWorldFastestSector2Time, mWorldFastestSector3Time;
        public uint mHighestFlagColour, mHighestFlagReason, mPitMode, mPitSchedule, mCarFlags;
        public float mOilTempCelsius, mOilPressureKPa, mWaterTempCelsius, mWaterPressureKPa, mFuelPressureKPa, mFuelLevel, mFuelCapacity,
            mSpeed, mRpm, mMaxRPM, mBrake, mThrottle, mClutch, mSteering;
        public int mGear, mNumGears;
        public float mOdometerKM;
        public byte mAntiLockActive;
        public int mLastOpponentCollisionIndex;
        public float mLastOpponentCollisionMagnitude;
        public byte mBoostActive;
        public float mBoostAmount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mOrientation;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mLocalVelocity;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mWorldVelocity;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mAngularVelocity;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mLocalAcceleration;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mWorldAcceleration;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mExtentsCentre;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public uint[] mTyreFlags;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public uint[] mTerrain;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreY;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreRPS;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreSlipSpeed;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreGrip;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreHeightAboveGround;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreLateralStiffness;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreWear;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mBrakeDamage;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mSuspensionDamage;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mBrakeTempCelsius;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreTreadTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreLayerTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreCarcassTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreRimTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreInternalAirTemp;
        public uint mCrashState;
        public float mAeroDamage, mEngineDamage;
        public float mAmbientTemperature, mTrackTemperature, mRainDensity, mWindSpeed, mWindDirectionX, mWindDirectionY, mCloudBrightness;
        public uint mSequenceNumber;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mWheelLocalPositionY;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mSuspensionTravel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mSuspensionVelocity;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mAirPressure;
        public float mEngineSpeed, mEngineTorque;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)] public float[] mWings;
        public float mHandBrake;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mCurrentSector1Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mCurrentSector2Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mCurrentSector3Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mFastestSector1Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mFastestSector2Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mFastestSector3Times;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mFastestLapTimes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mLastLapTimes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mLapsInvalidated;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mRaceStates;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mPitModes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 192)] public float[] mOrientations;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public float[] mSpeeds;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4096)] public byte[] mCarNames;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4096)] public byte[] mCarClassNames;
        public int mEnforcedPitStopLap;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTranslatedTrackLocation;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTranslatedTrackVariation;
        public float mBrakeBias, mTurboBoostPressure;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 160)] public byte[] mTyreCompound;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mPitSchedules;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mHighestFlagColours;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mHighestFlagReasons;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public uint[] mNationalities;
        public float mSnowDensity;
        // AMS2 additions (v10 and later)
        public float mSessionDuration;
        public int mSessionAdditionalLaps;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreTempLeft;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreTempCenter;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mTyreTempRight;
        public uint mDrsState;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] mRideHeight;
        public uint mJoyPad0, mDPad;
        public int mAntiLockSetting, mTractionControlSetting;
        public int mErsDeploymentMode;
        public byte mErsAutoModeEnabled;
        public float mClutchTemp, mClutchWear;
        public byte mClutchOverheated, mClutchSlipping;
        public int mYellowFlagState;
        public byte mSessionIsPrivate;
        public int mLaunchStage;
    }

    public class Ams2State
    {
        public uint LastSeq = uint.MaxValue;
        public double TimeBase, PrevCur = -1, PrevWall;
        public bool SeenValid, PrevInvalid;
        public int Incidents;
        public bool SectorOneBased;   // AMS2 counts sectors from 0; if a value equal to the count ever shows up, it counts from 1
        public string YamlKey = "";
    }

    public class Ams2Source : ITelemetrySource
    {
        public const string MapName = "$pcars2$";
        public static readonly int Size = Sims.Size<Ams2Shared>();
        MemoryMappedFile _m;
        MemoryMappedViewAccessor _v;
        readonly byte[] _b = new byte[Size];
        readonly Ams2State _st = new Ams2State();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        DateTime _retry = DateTime.MinValue;

        bool Open()
        {
            if (_v != null) return true;
            if (DateTime.UtcNow < _retry) return false;
            try
            {
                _m = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
                _v = _m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                return true;
            }
            catch { CloseMap(); _retry = DateTime.UtcNow.AddSeconds(1); return false; }
        }

        /// The game is running but its shared memory isn't there: AMS2 ships with Shared Memory off
        /// (Options, System, Shared Memory: "Project CARS 2" turns it on).
        public static bool SharedMemoryOff
        {
            get
            {
                try { using (MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read)) return false; }
                catch { }
                try
                {
                    foreach (var n in new[] { "AMS2AVX", "AMS2" })
                    {
                        var p = Process.GetProcessesByName(n);
                        bool any = p.Length > 0;
                        foreach (var x in p) x.Dispose();
                        if (any) return true;
                    }
                }
                catch { }
                return false;
            }
        }

        void CloseMap()
        {
            if (_v != null) _v.Dispose();
            if (_m != null) _m.Dispose();
            _v = null; _m = null;
        }

        public void Close()
        {
            CloseMap();
            _st.YamlKey = ""; _st.LastSeq = uint.MaxValue; _st.PrevCur = -1; _st.SeenValid = false; _st.PrevInvalid = false; _st.SectorOneBased = false;
        }

        /// A copy taken while the game wasn't writing (the sequence number is odd during a write and changes after it).
        bool ReadStable()
        {
            const int seqOff = 7320;
            for (int i = 0; i < 6; i++)
            {
                uint a = _v.ReadUInt32(seqOff);
                if ((a & 1) != 0) { Thread.SpinWait(200); continue; }
                int n = (int)Math.Min(_b.Length, _v.Capacity);
                _v.ReadArray(0, _b, 0, n);
                if (n < _b.Length) Array.Clear(_b, n, _b.Length - n);
                if (_v.ReadUInt32(seqOff) == a) return true;
            }
            return false;
        }

        public Frame Next()
        {
            for (int i = 0; i < 20; i++)
            {
                if (!Open()) { Thread.Sleep(200); return new Frame { Connected = false, Sim = Sims.Ams2 }; }
                if (ReadStable())
                {
                    var f = Decode(_b, _st, _clock.Elapsed.TotalSeconds);
                    if (f != null) { if (!f.OnTrack) Thread.Sleep(100); return f; }
                }
                Thread.Sleep(5);
            }
            return null;
        }

        static string SessionType(uint s)
        {
            switch (s)
            {
                case 2: return "Testing";
                case 3: return "Qualify";
                case 4: case 5: return "Race";
                case 6: return "Time Attack";
                default: return "Practice";
            }
        }

        // terrain under a wheel that counts as off the track (grass, gravel, sand, dirt, walls)
        static bool OffTerrain(uint t)
        {
            switch (t)
            {
                case 6: case 7: case 8: case 9: case 12: case 13: case 14: case 15: case 16: case 17: case 18:
                case 22: case 24: case 26: case 27: case 28: case 42: case 43: case 44:
                    return true;
                default: return false;
            }
        }

        /// AMS2 says psi, but kPa and bar have been seen too: take whichever fits a tyre.
        /// °C from a tyre temperature that may be in Kelvin.
        public static double C(float v) { return v > 200 ? v - 273.15 : v; }

        static double ToKpa(float v)
        {
            if (v <= 0) return 0;
            if (v < 6) return v * 100;          // bar
            if (v < 60) return v * 6.894757;    // psi
            return v;                           // kPa
        }

        /// One Frame from a copy of the "$pcars2$" map. wallSec = a steady clock, used only to place the line crossing.
        public static Frame Decode(byte[] buf, Ams2State st, double wallSec)
        {
            uint version = BitConverter.ToUInt32(buf, 0), game = BitConverter.ToUInt32(buf, 8);
            var f = new Frame { Connected = version != 0 && game != 0, Sim = Sims.Ams2 };
            if (!f.Connected) { st.PrevCur = -1; return f; }
            uint seq = BitConverter.ToUInt32(buf, 7320);
            if (seq == st.LastSeq) return null;     // nothing new
            st.LastSeq = seq;
            var s = Sims.Get<Ams2Shared>(buf, 0);

            int idx = s.mViewedParticipantIndex;
            if (idx < 0 || idx >= 64) idx = 0;
            var me = s.mParticipantInfo[idx];

            // playing, or in the menu with the clock running; not paused, not a replay, not the front end
            f.OnTrack = (s.mGameState == 2 || s.mGameState == 4) && s.mSessionState != 0;
            f.OnPitRoad = s.mPitMode >= 1 && s.mPitMode <= 5;
            int off = 0;
            if (s.mTerrain != null) foreach (var t in s.mTerrain) if (OffTerrain(t)) off++;
            f.Surface = s.mPitMode == 2 || s.mPitMode == 4 ? 1 : off > 2 ? 0 : 3;   // more than 2 wheels off = off track
            double len = s.mTrackLength;
            f.Pct = len > 100 ? Math.Max(0, Math.Min(0.99999, me.mCurrentLapDistance / len)) : 0;
            f.Speed = s.mSpeed;
            f.Thr = Math.Max(0, Math.Min(1, s.mThrottle)); f.Brake = Math.Max(0, Math.Min(1, s.mBrake));
            f.Steer = -s.mSteering * 450 * Math.PI / 180;      // -1..1 right positive, shown as a 900 degree wheel; iRacing is positive left
            f.Gear = s.mGear;                                    // -1 reverse, 0 neutral, 1 first (same as iRacing)
            f.FuelLevel = s.mFuelCapacity > 0 ? s.mFuelLevel * s.mFuelCapacity : double.NaN;
            f.Abs = s.mAntiLockActive != 0;
            if (s.mAntiLockSetting >= 0) f.AbsSetting = s.mAntiLockSetting;
            if (s.mTractionControlSetting >= 0) f.TcSetting = s.mTractionControlSetting;
            if ((s.mCarFlags & 8) != 0) f.EngineWarnings |= 0x10;         // CAR_SPEED_LIMITER
            if (s.mYellowFlagState >= 1 && s.mYellowFlagState <= 9) f.SessionFlags |= 0x4000;   // full course yellow
            if (me.mWorldPosition != null) { f.PosX = me.mWorldPosition[0]; f.PosY = me.mWorldPosition[2]; }

            // sectors
            int n = s.mNumSectors >= 2 && s.mNumSectors <= 12 ? s.mNumSectors : 3;
            int sec = me.mCurrentSector;
            if (sec == n) st.SectorOneBased = true;
            if (st.SectorOneBased) sec--;
            if (sec >= 0 && sec < n) { f.SectorIndex = sec; f.SectorCount = n; }

            // tyres: tread left / centre / right in °C (left = the car's left side), carcass in Kelvin
            if (s.mTyreTempCenter != null && s.mTyreTempCenter.Any(x => x > 1))
            {
                f.TyreI = new double[4]; f.TyreM = new double[4]; f.TyreO = new double[4]; f.TyreCarcass = new double[4]; f.TyrePress = new double[4];
                for (int w = 0; w < 4; w++)
                {
                    bool leftSide = w == 0 || w == 2;
                    // AMS2 sends the left / centre / right tread temperatures in Kelvin (the header says Celsius);
                    // nothing on a tyre reaches 200 °C, so anything above that is Kelvin
                    double l = C(s.mTyreTempLeft[w]), r = C(s.mTyreTempRight[w]), m = C(s.mTyreTempCenter[w]);
                    f.TyreI[w] = leftSide ? r : l; f.TyreM[w] = m; f.TyreO[w] = leftSide ? l : r;
                    f.TyreCarcass[w] = s.mTyreCarcassTemp[w] > 200 ? s.mTyreCarcassTemp[w] - 273.15 : 0;
                    f.TyrePress[w] = ToKpa(s.mAirPressure[w]);
                }
            }

            // session clock from the game's lap timer, so lap times match the game and pausing doesn't count
            double cur = Math.Max(0, s.mCurrentTime);
            if (st.PrevCur >= 0 && cur + 0.5 < st.PrevCur)
                st.TimeBase += st.PrevCur + Math.Max(0, (wallSec - st.PrevWall) - cur);
            st.PrevCur = cur; st.PrevWall = wallSec;
            f.SessionTime = st.TimeBase + cur;

            // an invalidated lap (track limits) counts as an incident, so the lap is ignored like iRacing's incident points
            bool inval = s.mLapInvalidated != 0;
            if (!inval) st.SeenValid = true;
            if (st.SeenValid && inval && !st.PrevInvalid) st.Incidents++;
            st.PrevInvalid = inval;
            f.Incidents = st.Incidents;

            f.LapCompleted = (int)me.mLapsCompleted;
            f.PlayerCarIdx = 0;
            f.CarPct = new[] { (float)f.Pct }; f.CarLastLap = new[] { s.mLastLapTime > 0 ? s.mLastLapTime : 0f };
            f.CarBestLap = new[] { s.mBestLapTime > 0 ? s.mBestLapTime : 0f };
            f.CarLap = new[] { (int)me.mLapsCompleted }; f.CarPos = new[] { (int)me.mRacePosition }; f.CarSurface = new[] { f.Surface };
            if (s.mEventTimeRemaining > 0)
            {
                // the header says milliseconds, the game has sent seconds: compare with the scheduled length
                double t = s.mEventTimeRemaining;
                if (s.mSessionDuration > 0 && t > s.mSessionDuration * 60 * 1.5) t /= 1000;
                f.SessionTimeRemain = t;
            }
            bool race = s.mSessionState == 5;
            f.SessionLapsRemain = race && s.mLapsInEvent > 0 && s.mSessionDuration <= 0 ? Math.Max(0, (int)s.mLapsInEvent - (int)me.mLapsCompleted) : 32767;
            f.SessionNum = (int)s.mSessionState;
            f.SessionState = (int)s.mRaceState;     // 1 not started, 2 racing: the race start (see Sims.Green)
            f.Cond.TrackTempC = s.mTrackTemperature != 0 ? s.mTrackTemperature : double.NaN;
            f.Cond.AirTempC = s.mAmbientTemperature != 0 ? s.mAmbientTemperature : double.NaN;
            // AMS2 shares rain, not track wetness: rain is used as the wetness
            double rain = Math.Max(0, Math.Min(1, s.mRainDensity));
            f.Cond.Precipitation = rain;
            f.Cond.WetnessPct = (int)Math.Round(rain * 100);
            f.Cond.UsagePct = 50;

            string track = Sims.Str(s.mTrackLocation), config = Sims.Str(s.mTrackVariation), car = Sims.Str(s.mCarName);
            string trackDir = Sims.Slug(track + (config.Length > 0 ? " " + config : ""));
            string key = track + "|" + config + "|" + car + "|" + s.mSessionState;
            if (key != st.YamlKey && track.Length > 0 && car.Length > 0 && len > 100)
            {
                st.YamlKey = key;
                string stype = SessionType(s.mSessionState);
                string trackName = Sims.Str(s.mTranslatedTrackLocation), configName = Sims.Str(s.mTranslatedTrackVariation);
                f.Yaml = Sims.Yaml(Sims.Ams2, trackDir, trackName.Length > 0 ? trackName : track, configName.Length > 0 ? configName : config, len,
                    f.SessionNum, stype, stype, f.Cond.TrackTempC, f.Cond.AirTempC, Sims.Slug(car), car,
                    Sims.Str(me.mName), s.mFuelCapacity);
            }
            if (TimingFeed.Due(Sims.Ams2)) TimingBoard.Publish(Ams2Timing.Build(s, idx, f), key);   // the relative / standings / weather overlays
            return f;
        }

        public void Dispose() { Close(); }
    }
}
