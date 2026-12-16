// Sim adapter layer: one Frame / SessionContext pipeline fed by iRacing, Le Mans Ultimate or Assetto Corsa.
//  * AutoSimSource picks the sim that is running (LMU, then AC, else iRacing as before) and switches when it changes.
//  * LMU: the game's own shared memory "LMU_Data" (LMU 1.2 and later; "Enable Plugins" must be on in Settings, Gameplay).
//  * AC: Kunos' acpmf_physics / acpmf_graphics / acpmf_static memory maps.
//  * Non-iRacing sources describe the session with a small iRacing-style YAML (plus "Sim: lmu|ac"),
//    so SessionContext.Parse and everything downstream stays the same.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GhostCoach
{
    public static class Sims
    {
        public const string IRacing = "iracing", Lmu = "lmu", Ac = "ac", AcEvo = "acevo", Ams2 = "ams2";

        /// Every sim, in the order the app shows them.
        public static readonly string[] All = { IRacing, Lmu, Ac, AcEvo, Ams2 };

        public static string Name(string sim)
        {
            if (sim == Lmu) return "Le Mans Ultimate";
            if (sim == Ac) return "Assetto Corsa";
            if (sim == AcEvo) return "Assetto Corsa EVO";
            if (sim == Ams2) return "Automobilista 2";
            return "iRacing";
        }
        public static string Short(string sim)
        {
            if (sim == Lmu) return "LMU";
            if (sim == Ac) return "AC";
            if (sim == AcEvo) return "AC EVO";
            if (sim == Ams2) return "AMS2";
            return "iRacing";
        }

        /// The name of the game's own page in the sidebar.
        public static string Page(string sim) { return sim == Lmu ? "LMU" : Name(sim); }

        /// Folder under history\ and reference\ for a non-iRacing sim (iRacing keeps the old layout).
        public static string Folder(string sim) { return "sim-" + sim; }
        public static string SimFromFolder(string folder)
        {
            if (folder == null || !folder.StartsWith("sim-", StringComparison.OrdinalIgnoreCase)) return null;
            return folder.Substring(4).ToLowerInvariant();
        }

        public static string SafeName(string s)
        {
            s = s ?? "";
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length == 0 ? "_" : s;
        }

        // ---- what each sim reports (features without data are switched off cleanly) ----
        public static bool HasGarage61(string sim) { return sim == null || sim == IRacing; }          // Garage 61 is iRacing only
        public static bool HasGhost(string sim) { return sim == null || sim == IRacing; }             // ghost files are iRacing .olap
        /// Sims whose Frame.SessionState says when a race goes green (iRacing's session state, LMU's game phase, AMS2's
        /// race state). AC and EVO have none: their lap timer starting from zero marks the start instead.
        public static bool HasRaceState(string sim) { return sim == IRacing || sim == Lmu || sim == Ams2; }
        /// Before the start: gridding, formation / parade lap, countdown.
        public static bool BeforeStart(string sim, int state)
        {
            if (sim == Lmu) return state >= 0 && state <= 4;        // 0 before session .. 3 formation, 4 countdown
            if (sim == IRacing) return state >= 1 && state <= 3;    // get in car, warmup, parade laps
            if (sim == Ams2) return state == 1;                      // RACESTATE_NOT_STARTED
            return false;
        }
        public static bool Green(string sim, int state)
        {
            if (sim == Lmu) return state == 5;                       // green flag
            if (sim == IRacing) return state == 4;                   // racing
            if (sim == Ams2) return state == 2;                      // RACESTATE_RACING
            return false;
        }

        public static bool HasAidLevels(string sim) { return sim == null || sim == IRacing || sim == Lmu || sim == AcEvo || sim == Ams2; }
        public static bool HasIbt(string sim) { return sim == null || sim == IRacing; }               // .ibt telemetry files and setups
        /// How far the reported lap position can jump on its own, in metres: LMU's comes from scoring at ~5 Hz and is
        /// filled in by estimate between updates, so it can snap 30-100 m when a real update arrives. A jump smaller than
        /// this isn't a reset or tow.
        public static double PositionJitterM(string sim) { return sim == Lmu ? 150 : 0; }
        public static bool HasFieldTiming(string sim) { return sim == null || sim == IRacing || sim == Lmu; }  // other cars' laps and positions

        /// Which sim is running now: LMU, then AC EVO, then AC, otherwise iRacing (the default, so iRacing works as before).
        /// AC EVO is found by its process, or else by its shared memory only while that memory is still changing:
        /// other apps (wheel software, telemetry tools) keep the maps alive after the game quits, so a map that
        /// merely exists does not mean the game is running.
        public static string DetectRunning() { return RunningSims().FirstOrDefault() ?? IRacing; }

        /// The sims other than iRacing that are running, in the order GhostCoach prefers them (iRacing is what's left).
        public static List<string> RunningSims()
        {
            var r = new List<string>();
            if (Running("Le Mans Ultimate")) r.Add(Lmu);
            if (Running("AssettoCorsaEVO") || MapLive(AcEvoSource.PhysName)) r.Add(AcEvo);
            if (Running("AMS2AVX") || Running("AMS2")) r.Add(Ams2);
            if (Running("acs") || Running("acs_x86")) r.Add(Ac);
            return r;
        }

        static readonly Dictionary<string, int> _mapLast = new Dictionary<string, int>();
        /// True when the map exists and its first int (the packet counter) changed since the previous call.
        static bool MapLive(string name)
        {
            int packet;
            try
            {
                using (var m = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 4, MemoryMappedFileAccess.Read))
                    packet = v.ReadInt32(0);
            }
            catch { lock (_mapLast) _mapLast.Remove(name); return false; }
            lock (_mapLast)
            {
                int last;
                bool live = _mapLast.TryGetValue(name, out last) && last != packet;
                _mapLast[name] = packet;
                return live;
            }
        }
        static bool Running(string name)
        {
            try
            {
                var p = Process.GetProcessesByName(name);
                bool any = p.Length > 0;
                foreach (var x in p) x.Dispose();
                return any;
            }
            catch { return false; }
        }

        /// "ks_ferrari_488_gt3" to "Ferrari 488 GT3".
        public static string Pretty(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string s = id;
            if (s.StartsWith("ks_", StringComparison.OrdinalIgnoreCase)) s = s.Substring(3);
            var parts = s.Replace('_', ' ').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                bool digits = p.Any(char.IsDigit), letters = p.Any(char.IsLetter);
                if (digits && letters) parts[i] = p.ToUpperInvariant();
                else if (p.Length <= 2 && letters) parts[i] = p.ToUpperInvariant();     // "gp" to "GP"
                else parts[i] = char.ToUpperInvariant(p[0]) + p.Substring(1);
            }
            return string.Join(" ", parts);
        }

        /// Lower-case folder-safe id from a display name.
        public static string Slug(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s.Trim().ToLowerInvariant())
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : ' ');
            return string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        /// One-line YAML value: no newlines, no leading/trailing spaces.
        static string Y(string s) { return (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); }

        /// The bits of iRacing's session YAML that SessionContext.Parse reads, for the other sims.
        public static string Yaml(string sim, string trackDir, string trackDisplay, string trackConfig, double lengthM,
            int sessionNum, string sessionType, string eventType, double trackTemp, double airTemp,
            string carPath, string carName, string player, double fuelMax)
        {
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("WeekendInfo:\n");
            sb.Append(" Sim: ").Append(sim).Append("\n");
            sb.Append(" TrackName: ").Append(Y(trackDir)).Append("\n");
            sb.Append(" TrackID: 0\n");
            sb.Append(" TrackLength: ").Append((lengthM / 1000.0).ToString("0.0000", ic)).Append(" km\n");
            sb.Append(" TrackDisplayName: ").Append(Y(trackDisplay)).Append("\n");
            if (!string.IsNullOrEmpty(trackConfig)) sb.Append(" TrackConfigName: ").Append(Y(trackConfig)).Append("\n");
            if (!double.IsNaN(trackTemp)) sb.Append(" TrackSurfaceTemp: ").Append(trackTemp.ToString("0.0", ic)).Append(" C\n");
            if (!double.IsNaN(airTemp)) sb.Append(" TrackAirTemp: ").Append(airTemp.ToString("0.0", ic)).Append(" C\n");
            sb.Append(" EventType: ").Append(Y(eventType)).Append("\n");
            sb.Append("SessionInfo:\n Sessions:\n - SessionNum: ").Append(sessionNum).Append("\n");
            sb.Append("   SessionType: ").Append(Y(sessionType)).Append("\n");
            sb.Append("DriverInfo:\n DriverCarIdx: 0\n");
            if (!double.IsNaN(fuelMax) && fuelMax > 0) sb.Append(" DriverCarFuelMaxLtr: ").Append(fuelMax.ToString("0.###", ic)).Append("\n");
            sb.Append(" Drivers:\n - CarIdx: 0\n");
            sb.Append("   UserName: ").Append(Y(player)).Append("\n");
            sb.Append("   CarPath: ").Append(Y(carPath)).Append("\n");
            sb.Append("   CarID: 0\n");
            sb.Append("   CarScreenName: ").Append(Y(carName)).Append("\n");
            return sb.ToString();
        }

        // ---- marshalling helpers ----
        public static T Get<T>(byte[] buf, int offset) where T : struct
        {
            var h = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try { return (T)Marshal.PtrToStructure(new IntPtr(h.AddrOfPinnedObject().ToInt64() + offset), typeof(T)); }
            finally { h.Free(); }
        }
        public static void Put<T>(byte[] buf, int offset, T value) where T : struct
        {
            var h = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try { Marshal.StructureToPtr(value, new IntPtr(h.AddrOfPinnedObject().ToInt64() + offset), false); }
            finally { h.Free(); }
        }
        public static int Size<T>() { return Marshal.SizeOf(typeof(T)); }
        public static int Off<T>(string field) { return Marshal.OffsetOf(typeof(T), field).ToInt32(); }

        public static string Str(byte[] b)
        {
            if (b == null) return "";
            int end = Array.IndexOf(b, (byte)0);
            return Encoding.UTF8.GetString(b, 0, end < 0 ? b.Length : end).Trim();
        }
        public static byte[] Bytes(string s, int len)
        {
            var o = new byte[len];
            var b = Encoding.UTF8.GetBytes(s ?? "");
            Array.Copy(b, o, Math.Min(len - 1, b.Length));
            return o;
        }
    }

    /// World coordinates (metres) as pseudo latitude/longitude, so the map and line tools that use LapTrace.Lat/Lon
    /// (PatternsWindow, RefAdvisor.LineDist) work unchanged. Centred at 10°N so a value is never exactly 0 (= unknown).
    public static class WorldPos
    {
        public const double Lat0 = 10.0;
        public static void ToLatLon(double east, double north, out double lat, out double lon)
        {
            lat = Lat0 + north / 110540.0;
            lon = east / (111320.0 * Math.Cos(Lat0 * Math.PI / 180));
        }
    }

    /// Picks the running sim and forwards its frames. iRacing is the default, exactly as before.
    public class AutoSimSource : ITelemetrySource
    {
        readonly LiveSource _ir = new LiveSource();
        readonly LmuSource _lmu = new LmuSource();
        readonly AcSource _ac = new AcSource();
        readonly AcEvoSource _evo = new AcEvoSource();
        readonly Ams2Source _ams2 = new Ams2Source();
        readonly TimingSolo _solo = new TimingSolo();
        string _sim = Sims.IRacing;
        DateTime _nextScan = DateTime.MinValue;
        bool _switched;
        public Action<string> Log = delegate { };
        /// The master switch per game: a game switched off is never read.
        public Func<string, bool> Enabled = s => true;
        /// A game that's running but switched off, or null (for the status line).
        public string OffRunning { get; private set; }

        public string ActiveSim { get { return _sim; } }

        public Frame Next()
        {
            if (DateTime.UtcNow >= _nextScan)
            {
                _nextScan = DateTime.UtcNow.AddSeconds(2);
                var running = Sims.RunningSims();
                string s = running.FirstOrDefault(x => Enabled(x)) ?? Sims.IRacing;
                OffRunning = running.FirstOrDefault(x => !Enabled(x));
                if (s != _sim)
                {
                    Log("Sim detected: " + Sims.Name(s));
                    if (_sim == Sims.Lmu) _lmu.Close();
                    if (_sim == Sims.Ac) _ac.Close();
                    if (_sim == Sims.AcEvo) _evo.Close();
                    if (_sim == Sims.Ams2) _ams2.Close();
                    TimingBoard.Publish(null, null);      // the overlays never show the last game's field
                    _sim = s; _switched = true;
                }
            }
            if (_switched) { _switched = false; return new Frame { Connected = false, Sim = _sim }; }
            if (!Enabled(_sim)) { Thread.Sleep(250); return new Frame { Connected = false, Sim = _sim }; }    // switched off: nothing is read
            Frame f = _sim == Sims.Lmu ? _lmu.Next() : _sim == Sims.Ac ? _ac.Next() : _sim == Sims.AcEvo ? _evo.Next() : _sim == Sims.Ams2 ? _ams2.Next() : _ir.Next();
            if (f != null) f.Sim = _sim;
            if (f != null && (_sim == Sims.Ac || _sim == Sims.AcEvo)) _solo.Feed(f);     // the timing overlays get your own car and the weather
            return f;
        }

        public void Dispose() { _ir.Dispose(); _lmu.Dispose(); _ac.Dispose(); _evo.Dispose(); _ams2.Dispose(); }
    }

    // =====================================================================================
    // Le Mans Ultimate: native shared memory (SharedMemoryInterface.hpp shipped in the game's Support folder).
    // Layout follows S397's header as mapped by TinyPedal's pyLMUSharedMemory: every struct #pragma pack(4).
    // =====================================================================================

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuVect3 { public double x, y, z; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuWheel
    {
        public double mSuspensionDeflection, mRideHeight, mSuspForce, mBrakeTemp, mBrakePressure, mRotation,
            mLateralPatchVel, mLongitudinalPatchVel, mLateralGroundVel, mLongitudinalGroundVel, mCamber,
            mLateralForce, mLongitudinalForce, mTireLoad, mGripFract, mPressure;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public double[] mTemperature;
        public double mWear;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] mTerrainName;
        public byte mSurfaceType, mFlat, mDetached, mStaticUndeflectedRadius;
        public double mVerticalTireDeflection, mWheelYLocation, mToe, mTireCarcassTemperature;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public double[] mTireInnerLayerTemperature;
        public float mOptimalTemp;
        public byte mCompoundIndex, mCompoundType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 18)] public byte[] mExpansion;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuTelemetry
    {
        public int mID;
        public double mDeltaTime, mElapsedTime;
        public int mLapNumber;
        public double mLapStartET;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mVehicleName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTrackName;
        public LmuVect3 mPos, mLocalVel, mLocalAccel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public LmuVect3[] mOri;
        public LmuVect3 mLocalRot, mLocalRotAccel;
        public int mGear;
        public double mEngineRPM, mEngineWaterTemp, mEngineOilTemp, mClutchRPM,
            mUnfilteredThrottle, mUnfilteredBrake, mUnfilteredSteering, mUnfilteredClutch,
            mFilteredThrottle, mFilteredBrake, mFilteredSteering, mFilteredClutch,
            mSteeringShaftTorque, mFront3rdDeflection, mRear3rdDeflection, mFrontWingHeight,
            mFrontRideHeight, mRearRideHeight, mDrag, mFrontDownforce, mRearDownforce, mFuel, mEngineMaxRPM;
        public byte mScheduledStops, mOverheating, mDetached, mHeadlights;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] mDentSeverity;
        public double mLastImpactET, mLastImpactMagnitude;
        public LmuVect3 mLastImpactPos;
        public double mEngineTorque;
        public int mCurrentSector;
        public byte mSpeedLimiter, mMaxGears, mFrontTireCompoundIndex, mRearTireCompoundIndex;
        public double mFuelCapacity;
        public byte mFrontFlapActivated, mRearFlapActivated, mRearFlapLegalStatus, mIgnitionStarter;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 18)] public byte[] mFrontTireCompoundName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 18)] public byte[] mRearTireCompoundName;
        public byte mSpeedLimiterAvailable, mAntiStallActivated;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)] public byte[] mUnused;
        public float mVisualSteeringWheelRange;
        public double mRearBrakeBias, mTurboBoostPressure;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] mPhysicsToGraphicsOffset;
        public float mPhysicalSteeringWheelRange;
        public double mDeltaBest, mBatteryChargeFraction, mElectricBoostMotorTorque, mElectricBoostMotorRPM,
            mElectricBoostMotorTemperature, mElectricBoostWaterTemperature;
        public byte mElectricBoostMotorState, mLapInvalidated, mABSActive, mTCActive, mSpeedLimiterActive, mWiperState,
            mTC, mTCMax, mTCSlip, mTCSlipMax, mTCCut, mTCCutMax, mABS, mABSMax, mMotorMap, mMotorMapMax,
            mMigration, mMigrationMax, mFrontAntiSway, mFrontAntiSwayMax, mRearAntiSway, mRearAntiSwayMax,
            mLiftAndCoastProgress, mTrackLimitsSteps;
        public float mRegen, mStateOfCharge, mVirtualEnergy, mTimeGapCarAhead, mTimeGapCarBehind, mTimeGapPlaceAhead, mTimeGapPlaceBehind;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 30)] public byte[] mVehicleModel;
        public byte mVehicleClass, mVehicleChampionship;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)] public byte[] mExpansion;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public LmuWheel[] mWheels;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuVehicleScoring
    {
        public int mID;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] mDriverName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mVehicleName;
        public short mTotalLaps;
        public sbyte mSector, mFinishStatus;
        public double mLapDist, mPathLateral, mTrackEdge, mBestSector1, mBestSector2, mBestLapTime,
            mLastSector1, mLastSector2, mLastLapTime, mCurSector1, mCurSector2;
        public short mNumPitstops, mNumPenalties;
        public byte mIsPlayer;
        public sbyte mControl;
        public byte mInPits, mPlace;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] mVehicleClass;
        public double mTimeBehindNext;
        public int mLapsBehindNext;
        public double mTimeBehindLeader;
        public int mLapsBehindLeader;
        public double mLapStartET;
        public LmuVect3 mPos, mLocalVel, mLocalAccel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public LmuVect3[] mOri;
        public LmuVect3 mLocalRot, mLocalRotAccel;
        public byte mHeadlights, mPitState, mServerScored, mIndividualPhase;
        public int mQualification;
        public double mTimeIntoLap, mEstimatedLapTime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 24)] public byte[] mPitGroup;
        public byte mFlag, mUnderYellow, mCountLapFlag, mInGarageStall;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] mUpgradePack;
        public float mPitLapDist, mBestLapSector1, mBestLapSector2;
        public ulong mSteamID;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] mVehFilename;
        public short mAttackMode;
        public byte mFuelFraction, mDRSState;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public byte[] mExpansion;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuScoringInfo
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mTrackName;
        public int mSession;
        public double mCurrentET, mEndET;
        public int mMaxLaps;
        public double mLapDist;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] mResultsStreamPointer;
        public int mNumVehicles;
        public byte mGamePhase;
        public sbyte mYellowFlagState;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public byte[] mSectorFlag;
        public byte mStartLight, mNumRedLights, mInRealtime;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] mPlayerName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] mPlrFileName;
        public double mDarkCloud, mRaining, mAmbientTemp, mTrackTemp;
        public LmuVect3 mWind;
        public double mMinPathWetness, mMaxPathWetness;
        public byte mGameMode, mIsPasswordProtected;
        public ushort mServerPort;
        public uint mServerPublicIP;
        public int mMaxPlayers;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] mServerName;
        public float mStartET;
        public double mAvgPathWetness;
        public float mSessionTimeRemaining, mTimeOfDay;
        public byte mIsFixedSetup, mTrackGripLevel, mCloudCoverage, mTrackLimitsStepsPerPenalty, mTrackLimitsStepsPerPoint;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 187)] public byte[] mExpansion;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] mVehiclePointer;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuAppState
    {
        public ulong mAppWindow;
        public uint mWidth, mHeight, mRefreshRate, mWindowed;
        public byte mOptionsLocation;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 31)] public byte[] mOptionsPage;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 204)] public byte[] mExpansion;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct LmuGeneric
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public uint[] events;
        public int gameVersion;
        public float FFBTorque;
        public LmuAppState appInfo;
    }

    /// Byte offsets inside the LMU_Data map (generic, paths, scoring, telemetry; pack 4).
    public static class LmuLayout
    {
        public const string MapName = "LMU_Data";
        public const int MaxVehicles = 104, PathLen = 260, StreamSize = 65536;
        static int A4(int x) { return (x + 3) & ~3; }

        public static readonly int GenericSize = Sims.Size<LmuGeneric>();
        public static readonly int ScoringInfoSize = Sims.Size<LmuScoringInfo>();
        public static readonly int VehSize = Sims.Size<LmuVehicleScoring>();
        public static readonly int TelSize = Sims.Size<LmuTelemetry>();

        public static readonly int ScoringOff = A4(GenericSize + 5 * PathLen);
        public static readonly int VehOff = ScoringOff + A4(ScoringInfoSize + 12);
        public static readonly int TelemOff = A4(VehOff + MaxVehicles * VehSize + StreamSize);
        public static readonly int TelemInfoOff = TelemOff + 4;
        public static readonly int Total = TelemInfoOff + MaxVehicles * TelSize;
    }

    /// Decoder state that carries over between frames (lap distance filter, incident count, YAML key).
    public class LmuState
    {
        public int LastLap = int.MinValue;
        public double LastPct = -1;
        public bool PrevInvalid;
        public int Incidents;
        public string YamlKey = "";
        public double LastET = double.NaN;
        /// Last telemetry position, and when the car last jumped (reset / tow): lap distance isn't held still for a moment after.
        public double LastX = double.NaN, LastZ, JumpET = double.NegativeInfinity;
        /// Set when the buffer holds a fresh copy of every car's telemetry (about 10 Hz): Decode then samples the field.
        public bool FieldDue;
        public readonly LmuField Field = new LmuField();
        /// Timing snapshot for the relative / standings / weather overlays (LmuBoard.cs), rebuilt when scoring updates.
        public TimingBoard Board;
        public string BoardKey = "";
        public double BoardET = double.NaN;
        public readonly Dictionary<int, LmuCarInfo> CarInfo = new Dictionary<int, LmuCarInfo>();
    }

    public class LmuSource : ITelemetrySource
    {
        MemoryMappedFile _mmf;
        MemoryMappedViewAccessor _view;
        readonly byte[] _buf = new byte[LmuLayout.Total];
        readonly LmuState _st = new LmuState();
        DateTime _retry = DateTime.MinValue;

        bool Open()
        {
            if (_view != null) return true;
            if (DateTime.UtcNow < _retry) return false;
            try
            {
                _mmf = MemoryMappedFile.OpenExisting(LmuLayout.MapName, MemoryMappedFileRights.Read);
                _view = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                if (_view.Capacity < LmuLayout.Total) { Close(); _retry = DateTime.UtcNow.AddSeconds(5); return false; }
                return true;
            }
            catch { Close(); _retry = DateTime.UtcNow.AddSeconds(1); return false; }
        }

        public void Close()
        {
            if (_view != null) { _view.Dispose(); _view = null; }
            if (_mmf != null) { _mmf.Dispose(); _mmf = null; }
            _st.YamlKey = ""; _st.LastLap = int.MinValue; _st.LastPct = -1; _st.LastET = double.NaN;
            _st.FieldDue = false; _st.Field.Reset();
            _st.Board = null; _st.BoardET = double.NaN; _st.CarInfo.Clear(); TimingBoard.Publish(null, null);
        }

        public Frame Next()
        {
            for (int i = 0; i < 20; i++)
            {
                if (!Open()) { Thread.Sleep(200); return new Frame { Connected = false, Sim = Sims.Lmu }; }
                Copy();
                var f = Decode(_buf, _st);
                if (_st.Board != null) { TimingBoard.Publish(_st.Board, _st.BoardKey); _st.Board = null; }
                if (f != null) { if (!f.OnTrack) Thread.Sleep(100); return f; }
                Thread.Sleep(5);
            }
            return null;
        }

        readonly Stopwatch _fieldClock = Stopwatch.StartNew();
        double _nextField;

        /// Copies just the parts Decode reads (scoring info, the cars, telemetry header, the player's telemetry).
        /// About 10 times a second it copies every car's telemetry too, for the other drivers' reference laps.
        void Copy()
        {
            _view.ReadArray(LmuLayout.ScoringOff, _buf, LmuLayout.ScoringOff, LmuLayout.ScoringInfoSize);
            var si = Sims.Get<LmuScoringInfo>(_buf, LmuLayout.ScoringOff);
            int n = Math.Max(0, Math.Min(LmuLayout.MaxVehicles, si.mNumVehicles));
            if (n > 0) _view.ReadArray(LmuLayout.VehOff, _buf, LmuLayout.VehOff, n * LmuLayout.VehSize);
            _view.ReadArray(LmuLayout.TelemOff, _buf, LmuLayout.TelemOff, 4);
            int p = _buf[LmuLayout.TelemOff + 1];
            double now = _fieldClock.Elapsed.TotalMilliseconds;
            int active = Math.Min(LmuLayout.MaxVehicles, Math.Max((int)_buf[LmuLayout.TelemOff], p < LmuLayout.MaxVehicles ? p + 1 : 0));
            if (now >= _nextField && n > 1 && active > 0)
            {
                _nextField = now + LmuField.IntervalMs;
                _view.ReadArray(LmuLayout.TelemInfoOff, _buf, LmuLayout.TelemInfoOff, active * LmuLayout.TelSize);
                _st.FieldDue = true;
            }
            else if (p < LmuLayout.MaxVehicles)
                _view.ReadArray(LmuLayout.TelemInfoOff + p * LmuLayout.TelSize, _buf, LmuLayout.TelemInfoOff + p * LmuLayout.TelSize, LmuLayout.TelSize);
        }

        static string SessionType(int s)
        {
            if (s <= 0) return "Offline Testing";
            if (s <= 4) return "Practice";
            if (s <= 8) return "Qualify";
            if (s == 9) return "Warmup";
            return "Race";
        }

        /// One Frame from a copy of the LMU_Data map. Null when there is no new telemetry since the last call.
        public static Frame Decode(byte[] buf, LmuState st)
        {
            var si = Sims.Get<LmuScoringInfo>(buf, LmuLayout.ScoringOff);
            bool hasVeh = buf[LmuLayout.TelemOff + 2] != 0;
            int pIdx = buf[LmuLayout.TelemOff + 1];
            var f = new Frame { Connected = true, Sim = Sims.Lmu };
            if (!hasVeh || pIdx >= LmuLayout.MaxVehicles) { f.OnTrack = false; st.LastPct = -1; return f; }
            var tel = Sims.Get<LmuTelemetry>(buf, LmuLayout.TelemInfoOff + pIdx * LmuLayout.TelSize);
            if (!double.IsNaN(st.LastET) && tel.mElapsedTime == st.LastET) return null;   // nothing new
            st.LastET = tel.mElapsedTime;

            // the player's scoring entry (same mID as the telemetry), and the field for the fuel calculator
            int n = Math.Max(0, Math.Min(LmuLayout.MaxVehicles, si.mNumVehicles));
            var vs = new LmuVehicleScoring[n];
            int me = -1;
            for (int i = 0; i < n; i++)
            {
                vs[i] = Sims.Get<LmuVehicleScoring>(buf, LmuLayout.VehOff + i * LmuLayout.VehSize);
                if (me < 0 && (vs[i].mIsPlayer != 0 || vs[i].mID == tel.mID)) me = i;
            }
            double len = si.mLapDist > 100 ? si.mLapDist : 0;
            f.PlayerCarIdx = Math.Max(0, me);
            f.CarPct = new float[n]; f.CarLastLap = new float[n]; f.CarBestLap = new float[n];
            f.CarLap = new int[n]; f.CarPos = new int[n]; f.CarSurface = new int[n];
            for (int i = 0; i < n; i++)
            {
                f.CarPct[i] = len > 0 ? (float)(vs[i].mLapDist / len) : -1;
                f.CarLastLap[i] = (float)vs[i].mLastLapTime; f.CarBestLap[i] = (float)vs[i].mBestLapTime;
                f.CarLap[i] = vs[i].mTotalLaps; f.CarPos[i] = vs[i].mPlace; f.CarSurface[i] = vs[i].mInPits != 0 ? 1 : 3;
            }

            bool inGarage = me >= 0 && vs[me].mInGarageStall != 0;
            f.OnTrack = si.mInRealtime != 0 && !inGarage && me >= 0;
            f.OnPitRoad = me >= 0 && vs[me].mInPits != 0;
            f.Surface = inGarage ? 1 : (me >= 0 && vs[me].mPitState == 2 && !f.OnPitRoad) ? 2 : 3;
            f.SessionTime = tel.mElapsedTime;
            f.SessionNum = si.mSession;
            // rF2 sectors: 1 = sector 1, 2 = sector 2, 0 = sector 3
            if (me >= 0 && vs[me].mSector >= 0 && vs[me].mSector <= 2) { f.SectorIndex = vs[me].mSector == 0 ? 2 : vs[me].mSector - 1; f.SectorCount = 3; }

            // speed and inputs (rF2 steering is -1 left .. +1 right; iRacing is positive to the left, in radians)
            f.Speed = Math.Sqrt(tel.mLocalVel.x * tel.mLocalVel.x + tel.mLocalVel.y * tel.mLocalVel.y + tel.mLocalVel.z * tel.mLocalVel.z);
            f.Thr = Clamp01(tel.mUnfilteredThrottle); f.Brake = Clamp01(tel.mUnfilteredBrake);
            double range = tel.mPhysicalSteeringWheelRange > 1 ? tel.mPhysicalSteeringWheelRange : 540;
            f.Steer = -tel.mUnfilteredSteering * range / 2 * Math.PI / 180;
            f.Gear = tel.mGear;
            f.Abs = tel.mABSActive != 0;
            if (tel.mABSMax > 0) f.AbsSetting = tel.mABS;
            if (tel.mTCMax > 0) f.TcSetting = tel.mTC;
            f.FuelLevel = tel.mFuel;
            if (tel.mSpeedLimiterActive != 0 || tel.mSpeedLimiter != 0) f.EngineWarnings |= 0x10;
            f.PosX = tel.mPos.x; f.PosY = tel.mPos.z;

            // tyres: rF2 gives left / centre / right of each tread in Kelvin; the inside edge is on the car's centre side
            if (tel.mWheels != null && tel.mWheels.Length == 4 && tel.mWheels[0].mTemperature != null)
            {
                f.TyreI = new double[4]; f.TyreM = new double[4]; f.TyreO = new double[4]; f.TyreCarcass = new double[4]; f.TyrePress = new double[4];
                for (int w = 0; w < 4; w++)
                {
                    var wh = tel.mWheels[w];
                    bool left = w == 0 || w == 2;
                    double l = wh.mTemperature[0] - 273.15, m = wh.mTemperature[1] - 273.15, r = wh.mTemperature[2] - 273.15;
                    f.TyreI[w] = left ? r : l; f.TyreM[w] = m; f.TyreO[w] = left ? l : r;
                    f.TyreCarcass[w] = wh.mTireCarcassTemperature > 200 ? wh.mTireCarcassTemperature - 273.15 : 0;
                    f.TyrePress[w] = wh.mPressure;
                }
                if (f.TyreM.All(x => x < -200 || x == 0)) { f.TyreI = f.TyreM = f.TyreO = f.TyreCarcass = f.TyrePress = null; }
            }

            // lap distance: scoring is ~5 Hz, so extrapolate with speed and never step backwards within a lap;
            // the line crossing comes from telemetry's lap number (physics rate)
            double pct = 0;
            // a jump in the physics position (an active reset or tow) means lap distance may really go backwards:
            // for a second, take scoring as it is instead of holding it still against lag
            if (!double.IsNaN(st.LastX))
            {
                double moved = Math.Sqrt(Math.Pow(tel.mPos.x - st.LastX, 2) + Math.Pow(tel.mPos.z - st.LastZ, 2));
                if (moved > 20 + f.Speed * 0.5) st.JumpET = tel.mElapsedTime;
            }
            st.LastX = tel.mPos.x; st.LastZ = tel.mPos.z;
            bool settling = tel.mElapsedTime - st.JumpET < 1.0 && tel.mElapsedTime >= st.JumpET;
            if (len > 0 && me >= 0)
            {
                double d = vs[me].mLapDist + f.Speed * Math.Max(0, Math.Min(0.5, tel.mElapsedTime - si.mCurrentET));
                pct = ((d / len) % 1.0 + 1) % 1.0;
                if (!f.OnTrack || settling) { }
                else if (st.LastPct >= 0 && tel.mLapNumber == st.LastLap)
                {
                    if (pct < st.LastPct && st.LastPct - pct < 0.5) pct = st.LastPct;          // scoring lag: hold
                    else if (pct < st.LastPct) pct = 0.9999;                                     // extrapolated past the line early
                    else if (pct - st.LastPct > 0.5 && tel.mElapsedTime - tel.mLapStartET < 3)
                        // just crossed the line (telemetry's lap number already moved on) but scoring still says the end
                        // of the last lap: keep counting up from the start instead of jumping back a whole lap
                        pct = Math.Min(0.05, Math.Max(st.LastPct, f.Speed * Math.Max(0, tel.mElapsedTime - tel.mLapStartET) / len));
                }
                else if (st.LastPct >= 0 && tel.mLapNumber != st.LastLap && pct > 0.5)
                    pct = Math.Min(0.05, f.Speed * Math.Max(0, tel.mElapsedTime - tel.mLapStartET) / len);   // crossed, scoring not yet
                st.LastPct = f.OnTrack ? pct : -1;
            }
            st.LastLap = tel.mLapNumber;
            f.Pct = pct;

            // invalid lap (track limits etc.) counts as an incident so the lap is ignored, like iRacing's incident points
            bool inval = tel.mLapInvalidated != 0;
            if (inval && !st.PrevInvalid) st.Incidents++;
            st.PrevInvalid = inval;
            f.Incidents = st.Incidents;

            // race / fuel
            f.LapCompleted = me >= 0 ? vs[me].mTotalLaps : 0;
            if (si.mEndET > 0 && si.mEndET < 1e6) f.SessionTimeRemain = Math.Max(0, si.mEndET - si.mCurrentET);
            if (si.mMaxLaps > 0 && si.mMaxLaps < 10000)
            {
                int leaderLaps = 0;
                for (int i = 0; i < n; i++) if (vs[i].mPlace == 1) leaderLaps = vs[i].mTotalLaps;
                f.SessionLapsRemain = Math.Max(0, si.mMaxLaps - leaderLaps);
            }
            else f.SessionLapsRemain = 32767;
            if (si.mYellowFlagState >= 1 && si.mYellowFlagState <= 6) f.SessionFlags |= 0x4000;   // full course yellow
            f.SessionState = si.mGamePhase;

            f.Cond.TrackTempC = si.mTrackTemp; f.Cond.AirTempC = si.mAmbientTemp;
            f.Cond.WetnessPct = (int)Math.Round(Math.Max(0, Math.Min(1, si.mAvgPathWetness)) * 100);
            f.Cond.Clouds = Math.Max(1, Math.Min(4, 1 + (int)Math.Round(Math.Max(0, Math.Min(1, si.mDarkCloud)) * 3)));
            f.Cond.Precipitation = si.mRaining;
            f.Cond.UsagePct = 50;

            // session description, re-sent when car, track or session changes
            string track = Sims.Str(si.mTrackName);
            if (track.Length == 0) track = Sims.Str(tel.mTrackName);
            string model = Sims.Str(tel.mVehicleModel);
            string carName = model.Length > 0 ? model : (me >= 0 ? Sims.Str(vs[me].mVehicleName) : Sims.Str(tel.mVehicleName));
            string carPath = Sims.Slug(carName);
            string key = track + "|" + carPath + "|" + si.mSession;
            if (key != st.YamlKey && track.Length > 0 && len > 0)
            {
                st.YamlKey = key;
                string stype = SessionType(si.mSession);
                f.Yaml = Sims.Yaml(Sims.Lmu, Sims.Slug(track), track, "", len, si.mSession, stype, si.mSession <= 0 ? "Test" : stype,
                    si.mTrackTemp, si.mAmbientTemp, carPath, carName, Sims.Str(si.mPlayerName), tel.mFuelCapacity);
            }

            // other cars: record their laps as reference laps (only when Copy fetched everyone's telemetry)
            if (st.FieldDue)
            {
                st.FieldDue = false;
                LmuBoard.ReadCarInfo(buf, st.CarInfo);       // each car's model, tyres, energy and track limits, for the overlays
                var laps = st.Field.Tick(buf, si, vs, me, len, key);
                if (laps.Count > 0) f.FieldLaps = laps;
            }

            // the relative / standings / weather overlays: a new snapshot each time LMU updates scoring (about 5 Hz)
            if (si.mCurrentET != st.BoardET)
            {
                st.BoardET = si.mCurrentET;
                st.Board = LmuBoard.Build(si, vs, me, tel, len, st.CarInfo);
                st.BoardKey = track + "|" + si.mSession;
            }
            return f;
        }

        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }

        public void Dispose() { Close(); }
    }

    // =====================================================================================
    // Assetto Corsa: acpmf_physics / acpmf_graphics / acpmf_static (Kunos shared memory reference, pack 4, UTF-16 strings).
    // =====================================================================================

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct AcVec3 { public float X, Y, Z; }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    public struct AcPhysics
    {
        public int PacketId;
        public float Gas, Brake, Fuel;
        public int Gear, Rpms;
        public float SteerAngle, SpeedKmh;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] Velocity;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] AccG;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] WheelSlip;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] WheelLoad;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] WheelsPressure;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] WheelAngularSpeed;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreWear;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreDirtyLevel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreCoreTemperature;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] CamberRad;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] SuspensionTravel;
        public float Drs, TC, Heading, Pitch, Roll, CgHeight;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public float[] CarDamage;
        public int NumberOfTyresOut, PitLimiterOn;
        public float Abs, KersCharge, KersInput;
        public int AutoShifterOn;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)] public float[] RideHeight;
        public float TurboBoost, Ballast, AirDensity, AirTemp, RoadTemp;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] LocalAngularVelocity;
        public float FinalFF, PerformanceMeter;
        public int EngineBrake, ErsRecoveryLevel, ErsPowerLevel, ErsHeatCharging, ErsIsCharging;
        public float KersCurrentKJ;
        public int DrsAvailable, DrsEnabled;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] BrakeTemp;
        public float Clutch;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreTempI;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreTempM;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreTempO;
        public int IsAIControlled;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public AcVec3[] TyreContactPoint;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public AcVec3[] TyreContactNormal;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public AcVec3[] TyreContactHeading;
        public float BrakeBias;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] LocalVelocity;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    public struct AcGraphics
    {
        public int PacketId;
        public int Status;      // 0 off, 1 replay, 2 live, 3 pause
        public int Session;     // -1 unknown, 0 practice, 1 qualify, 2 race, 3 hotlap, 4 time attack, 5 drift, 6 drag
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string CurrentTime;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string LastTime;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string BestTime;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string Split;
        public int CompletedLaps, Position, iCurrentTime, iLastTime, iBestTime;   // times in ms
        public float SessionTimeLeft, DistanceTraveled;                            // ms, m
        public int IsInPit, CurrentSectorIndex, LastSectorTime, NumberOfLaps;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string TyreCompound;
        public float ReplayTimeMultiplier, NormalizedCarPosition;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public float[] CarCoordinates;
        public float PenaltyTime;
        public int Flag, IdealLineOn, IsInPitLane;
        public float SurfaceGrip;
        public int MandatoryPitDone;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    public struct AcStatic
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string SMVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string ACVersion;
        public int NumberOfSessions, NumCars;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string CarModel;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string Track;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string PlayerName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string PlayerSurname;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string PlayerNick;
        public int SectorCount;
        public float MaxTorque, MaxPower;
        public int MaxRpm;
        public float MaxFuel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] SuspensionMaxTravel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public float[] TyreRadius;
        public float MaxTurboBoost, Deprecated1, Deprecated2;
        public int PenaltiesEnabled;
        public float AidFuelRate, AidTireRate, AidMechanicalDamage;
        public int AidAllowTyreBlankets;
        public float AidStability;
        public int AidAutoClutch, AidAutoBlip, HasDRS, HasERS, HasKERS;
        public float KersMaxJoules;
        public int EngineBrakeSettingsCount, ErsPowerControllerCount;
        public float TrackSPlineLength;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 15)] public string TrackConfiguration;
        public float ErsMaxJ;
        public int IsTimedRace, HasExtraLap;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 33)] public string CarSkin;
        public int ReversedGridPositions, PitWindowStart, PitWindowEnd;
    }

    public class AcState
    {
        public int LastPacket = int.MinValue;
        public double TimeBase, PrevCur = -1, PrevWall;
        public string YamlKey = "";
    }

    public class AcSource : ITelemetrySource
    {
        const string PhysName = "Local\\acpmf_physics", GfxName = "Local\\acpmf_graphics", StatName = "Local\\acpmf_static";
        MemoryMappedFile _mp, _mg, _ms;
        MemoryMappedViewAccessor _vp, _vg, _vs;
        readonly byte[] _p = new byte[Sims.Size<AcPhysics>()], _g = new byte[Sims.Size<AcGraphics>()], _s = new byte[Sims.Size<AcStatic>()];
        readonly AcState _st = new AcState();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        DateTime _retry = DateTime.MinValue;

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
                return true;
            }
            catch { Close(); _retry = DateTime.UtcNow.AddSeconds(1); return false; }
        }

        public void Close()
        {
            foreach (var v in new IDisposable[] { _vp, _vg, _vs, _mp, _mg, _ms }) if (v != null) v.Dispose();
            _vp = _vg = _vs = null; _mp = _mg = _ms = null;
            _st.YamlKey = ""; _st.LastPacket = int.MinValue; _st.PrevCur = -1;
        }

        static void Read(MemoryMappedViewAccessor v, byte[] b) { v.ReadArray(0, b, 0, (int)Math.Min(b.Length, v.Capacity)); }

        public Frame Next()
        {
            for (int i = 0; i < 20; i++)
            {
                if (!Open()) { Thread.Sleep(200); return new Frame { Connected = false, Sim = Sims.Ac }; }
                Read(_vp, _p); Read(_vg, _g); Read(_vs, _s);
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
                case 1: return "Qualify";
                case 2: return "Race";
                case 3: return "Hotlap";
                case 4: return "Time Attack";
                default: return "Practice";
            }
        }

        /// One Frame from copies of the three AC maps. wallSec = a steady clock, used only to place the line crossing.
        public static Frame Decode(byte[] physB, byte[] gfxB, byte[] statB, AcState st, double wallSec)
        {
            var g = Sims.Get<AcGraphics>(gfxB, 0);
            var f = new Frame { Connected = g.Status != 0, Sim = Sims.Ac };
            if (!f.Connected) { st.PrevCur = -1; return f; }
            var p = Sims.Get<AcPhysics>(physB, 0);
            if (p.PacketId == st.LastPacket) return null;    // nothing new (also while paused)
            st.LastPacket = p.PacketId;
            var s = Sims.Get<AcStatic>(statB, 0);

            f.OnTrack = g.Status == 2 || g.Status == 3;
            f.OnPitRoad = g.IsInPitLane != 0 || g.IsInPit != 0;
            f.Surface = g.IsInPit != 0 ? 1 : p.NumberOfTyresOut > 2 ? 0 : 3;   // more than 2 wheels out = off track
            f.Pct = Math.Max(0, Math.Min(0.99999, g.NormalizedCarPosition));
            f.Speed = p.SpeedKmh / 3.6;
            f.Thr = Math.Max(0, Math.Min(1, p.Gas)); f.Brake = Math.Max(0, Math.Min(1, p.Brake));
            f.Steer = -p.SteerAngle * 450 * Math.PI / 180;     // normalised input, shown as a 900 degree wheel
            f.Gear = p.Gear - 1;                                 // AC: 0 reverse, 1 neutral, 2 first
            f.FuelLevel = p.Fuel;
            if (p.PitLimiterOn != 0) f.EngineWarnings |= 0x10;
            if (s.SectorCount >= 2 && s.SectorCount <= 12 && g.CurrentSectorIndex >= 0 && g.CurrentSectorIndex < s.SectorCount)
            { f.SectorIndex = g.CurrentSectorIndex; f.SectorCount = s.SectorCount; }
            if (g.CarCoordinates != null) { f.PosX = g.CarCoordinates[0]; f.PosY = g.CarCoordinates[2]; }
            // tyres: AC gives inner / middle / outer tread and core temperature in °C, pressure in psi
            if (p.TyreTempI != null && p.TyreTempM != null && p.TyreTempO != null && p.TyreTempM.Any(x => x > 1))
            {
                f.TyreI = p.TyreTempI.Select(x => (double)x).ToArray(); f.TyreM = p.TyreTempM.Select(x => (double)x).ToArray(); f.TyreO = p.TyreTempO.Select(x => (double)x).ToArray();
                if (p.TyreCoreTemperature != null) f.TyreCarcass = p.TyreCoreTemperature.Select(x => (double)x).ToArray();
                if (p.WheelsPressure != null) f.TyrePress = p.WheelsPressure.Select(x => x * 6.894757).ToArray();
            }
            // AC reports no ABS activity or aid levels we can trust, so those stay unknown (NaN / off)

            // session clock from the game's own lap timer so lap times match AC and pausing doesn't count
            double cur = g.iCurrentTime / 1000.0;
            f.SimLapTime = cur;
            f.SimTimerStart = st.PrevCur >= 0 && (cur + 0.5 < st.PrevCur || (st.PrevCur <= 0.001 && cur > 0));
            if (st.PrevCur >= 0 && cur + 0.5 < st.PrevCur)
                st.TimeBase += st.PrevCur + Math.Max(0, (wallSec - st.PrevWall) - cur);
            st.PrevCur = cur; st.PrevWall = wallSec;
            f.SessionTime = st.TimeBase + cur;

            f.LapCompleted = g.CompletedLaps;
            f.PlayerCarIdx = 0;
            f.CarPct = new[] { (float)f.Pct }; f.CarLastLap = new[] { g.iLastTime > 0 ? g.iLastTime / 1000f : 0f };
            f.CarBestLap = new[] { g.iBestTime > 0 ? g.iBestTime / 1000f : 0f };
            f.CarLap = new[] { g.CompletedLaps }; f.CarPos = new[] { g.Position }; f.CarSurface = new[] { f.Surface };
            if (g.SessionTimeLeft > 0) f.SessionTimeRemain = g.SessionTimeLeft / 1000.0;
            f.SessionLapsRemain = g.Session == 2 && g.NumberOfLaps > 0 && s.IsTimedRace == 0 ? Math.Max(0, g.NumberOfLaps - g.CompletedLaps) : 32767;
            f.SessionNum = Math.Max(0, g.Session);
            f.Cond.TrackTempC = p.RoadTemp > 0 ? p.RoadTemp : double.NaN;
            f.Cond.AirTempC = p.AirTemp > 0 ? p.AirTemp : double.NaN;
            f.Cond.UsagePct = 50;

            string config = s.TrackConfiguration ?? "";
            string trackDir = Sims.Slug(s.Track + (config.Length > 0 ? " " + config : ""));
            string key = s.Track + "|" + config + "|" + s.CarModel + "|" + g.Session;
            if (key != st.YamlKey && !string.IsNullOrEmpty(s.Track) && s.TrackSPlineLength > 100)
            {
                st.YamlKey = key;
                string stype = SessionType(g.Session);
                f.Yaml = Sims.Yaml(Sims.Ac, trackDir, Sims.Pretty(s.Track), config.Length > 0 ? Sims.Pretty(config) : "", s.TrackSPlineLength,
                    f.SessionNum, stype, stype, f.Cond.TrackTempC, f.Cond.AirTempC, Sims.Slug(s.CarModel), Sims.Pretty(s.CarModel),
                    ((s.PlayerName ?? "") + " " + (s.PlayerSurname ?? "")).Trim(), s.MaxFuel);
            }
            return f;
        }

        public void Dispose() { Close(); }
    }
}
