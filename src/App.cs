// Entry point, config, and the controller tying iRacing <-> Garage 61 <-> coach <-> UI together.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class Config
    {
        public string TokenProtected = "";
        public bool OnlyTestDrive = true;
        public bool InstallGhost = true;
        public bool ReplaceOwnOlap = false;
        public bool PreferGhostLaps = true;
        public double PaceWeight = 1.0;
        public int GroupSize = 5;
        public double OverlayLeft = 60, OverlayTop = 60, OverlayScale = 1.0;
        public bool ShowOverlay = true;
        // overlay layout (unscaled pixels); edit live with Ctrl+Shift+O
        public double OverlayWidth = 560;
        public double DeltaH = 46, SpeedH = 64, PedalsH = 64, CoachH = 72;
        public bool ShowDelta = true, ShowSpeed = true, ShowPedals = true, ShowCoach = false;

        // separate coach overlay (big countdown + previous corner + pseudo driver)
        public bool ShowCoachOverlay = true, ShowPseudoDriver = true, ShowRefPoints = false;
        public double CoachLeft = 60, CoachTop = 420, CoachScale = 1.0, CoachW = 380, CoachBoxH = 150;

        // audio
        public bool AudioBeeps = false, AudioVoice = false, AudioReminders = true, AudioThrottleBeep = false;
        public double AudioVolume = 70;
        public string VoiceEngine = Voices.Classic, VoiceName = "";   // "" = the engine's default voice
        public int VoiceRate = 2;                                       // -10 slow .. 10 fast

        public int LayoutVersion = 5;

        // fuel + reminders
        public double FuelMarginLaps = 0.5;
        public bool RemindLimiter = true, RemindPitEntry = true, RemindAids = true;
        public double FuelLeft = 60, FuelTop = 700, FuelScale = 1.0;
        public bool ShowFuelOverlay = true;
        // sector times (LMU, AC, AC EVO)
        public double SectorLeft = 400, SectorTop = 700, SectorScale = 1.0;
        public bool ShowSectorOverlay = true;
        // relative, standings and weather overlays (TimingOverlays.cs, settings in TimingWidgets.cs), kept per game
        public TimingWidgets Timing = new TimingWidgets();
        // text-only lap delta near the middle of the screen; -1 = centre it the first time
        public double DeltaTextLeft = -1, DeltaTextTop = -1, DeltaTextScale = 1.0;
        public bool ShowDeltaText = true;
        public string DeltaTextMode = "ref";             // "ref" or "optimal"
        public string DeltaModeKey = "Ctrl+Shift+D";     // switches the mode (each game has its own)
        public string DeltaModeButton = "";              // wheel button, "joy:device:button"

        // which features run in which session type ("Feature:Kind" entries; kinds: Test, Practice, Qualify, Race)
        public static readonly string[] Features = { "AutoReference", "TelemetryOverlay", "CoachOverlay", "Audio", "RemindLimiter", "RemindPitEntry", "RemindAids", "FuelOverlay", "SectorOverlay", "DeltaText" };
        public static readonly string[] Kinds = { "Test", "Practice", "Qualify", "Race" };
        public List<string> SessionFeatures = DefaultFeatures();

        static List<string> DefaultFeatures()
        {
            var l = new List<string>();
            foreach (var k in Kinds)
            {
                l.Add("AutoReference:" + k); l.Add("TelemetryOverlay:" + k);
                l.Add("RemindLimiter:" + k); l.Add("RemindPitEntry:" + k); l.Add("RemindAids:" + k);
                l.Add("SectorOverlay:" + k); l.Add("DeltaText:" + k);
            }
            l.AddRange(new[] { "CoachOverlay:Test", "CoachOverlay:Practice", "Audio:Test", "Audio:Practice", "FuelOverlay:Practice", "FuelOverlay:Race" });
            return l;
        }
        public bool FeatureOn(string feature, string kind) { return SessionFeatures.Contains(feature + ":" + kind); }
        public void SetFeature(string feature, string kind, bool on)
        {
            string k = feature + ":" + kind;
            SessionFeatures.Remove(k);
            if (on) SessionFeatures.Add(k);
        }

        // main window
        public bool AlwaysOnTop = false;

        // Telemetry page panels: relative heights, and which are folded away (click a panel's name to fold or unfold it)
        public Dictionary<string, double> TelWeights = new Dictionary<string, double>();
        public List<string> TelHidden = new List<string>();
        // Telemetry page card sizes (fractions; 0 = default): left column width, map share of the left, list share of the right
        public double TelSplitX, TelSplitLeft, TelSplitRight;

        // tyre temperature window (°C, carcass), used by the tyre coaching in LMU and AC
        public double TyreWindowLo = 80, TyreWindowHi = 100;

        // ---- master switch per game: games GhostCoach leaves alone (no telemetry, overlays, coaching, audio or reset keys) ----
        public List<string> GamesOff = new List<string>();
        public bool GameOn(string sim) { var off = GamesOff; return off == null || !off.Contains(sim); }
        /// Replaces the list rather than changing it: the telemetry thread reads it while you click.
        public void SetGameOn(string sim, bool on)
        {
            var l = new List<string>(GamesOff ?? new List<string>());
            l.Remove(sim);
            if (!on) l.Add(sim);
            GamesOff = l;
        }

        // ---- overlay layout per sim: positions, sizes and sections are kept separately for iRacing, LMU, AC... ----
        public string LayoutSim = Sims.IRacing;
        public Dictionary<string, OverlayProfile> Layouts = new Dictionary<string, OverlayProfile>();

        // ---- every setting below is kept separately per game (LayoutSim = the game whose settings are loaded now) ----
        public static readonly string[] PerGame =
        {
            "OverlayLeft", "OverlayTop", "OverlayScale", "ShowOverlay", "OverlayWidth", "DeltaH", "SpeedH", "PedalsH", "CoachH",
            "ShowDelta", "ShowSpeed", "ShowPedals", "ShowCoach", "ShowCoachOverlay", "ShowPseudoDriver", "ShowRefPoints",
            "CoachLeft", "CoachTop", "CoachScale", "CoachW", "CoachBoxH",
            "AudioBeeps", "AudioVoice", "AudioReminders", "AudioThrottleBeep", "AudioVolume", "VoiceEngine", "VoiceName", "VoiceRate",
            "FuelMarginLaps", "RemindLimiter", "RemindPitEntry", "RemindAids", "FuelLeft", "FuelTop", "FuelScale", "ShowFuelOverlay",
            "SectorLeft", "SectorTop", "SectorScale", "ShowSectorOverlay",
            "DeltaTextLeft", "DeltaTextTop", "DeltaTextScale", "ShowDeltaText", "DeltaTextMode", "DeltaModeKey", "DeltaModeButton",
            "SessionFeatures", "TyreWindowLo", "TyreWindowHi", "Timing",
            "OnlyTestDrive", "InstallGhost", "ReplaceOwnOlap", "PreferGhostLaps", "PaceWeight", "GroupSize", "MatchConditions", "UsePastSeasons", "RefMatch"
        };
        public Dictionary<string, Dictionary<string, object>> Games = new Dictionary<string, Dictionary<string, object>>();

        /// Remembers the current settings as the active game's.
        public void StoreLayout()
        {
            if (Layouts == null) Layouts = new Dictionary<string, OverlayProfile>();
            if (Games == null) Games = new Dictionary<string, Dictionary<string, object>>();
            string sim = LayoutSim ?? Sims.IRacing;
            Layouts[sim] = OverlayProfile.From(this);
            var ser = new JavaScriptSerializer();
            var d = new Dictionary<string, object>();
            foreach (var n in PerGame)
            {
                var f = typeof(Config).GetField(n);
                if (f != null) d[n] = ser.Deserialize(ser.Serialize(f.GetValue(this)), f.FieldType);     // a copy, not shared lists
            }
            Games[sim] = d;
        }

        void ApplyGame(Dictionary<string, object> d)
        {
            var ser = new JavaScriptSerializer();
            foreach (var kv in d)
            {
                var f = typeof(Config).GetField(kv.Key);
                if (f == null || Array.IndexOf(PerGame, kv.Key) < 0) continue;
                try { f.SetValue(this, kv.Value == null ? null : ser.Deserialize(ser.Serialize(kv.Value), f.FieldType)); } catch { }
            }
        }

        /// Loads another game's settings. True if it changed.
        public bool SwitchLayout(string sim)
        {
            if (string.IsNullOrEmpty(sim) || sim == LayoutSim) return false;
            StoreLayout();
            Dictionary<string, object> g;
            OverlayProfile p;
            if (Games.TryGetValue(sim, out g) && g != null) ApplyGame(g);
            else if (Layouts.TryGetValue(sim, out p) && p != null) p.ApplyTo(this);
            // (a game seen for the first time starts as a copy of the current settings, with its own overlay layout if it had one;
            //  from then on its settings are its own)
            LayoutSim = sim;
            if (Timing == null) Timing = new TimingWidgets();
            Timing.Repair();
            return true;
        }

        // iRacing reference: only laps in the same conditions (wet / dry), widening to earlier seasons before giving up
        public bool MatchConditions = true, UsePastSeasons = true;
        // Reference page list: which conditions a lap must match, in priority order ("wet", "rubber", "temps");
        // when no lap matches them all, the last ones are dropped first
        public List<string> RefMatch = new List<string> { "wet", "rubber", "temps" };

        public void ResetLayout()
        {
            var d = new Config();
            OverlayWidth = d.OverlayWidth; DeltaH = d.DeltaH; SpeedH = d.SpeedH; PedalsH = d.PedalsH; CoachH = d.CoachH;
            ShowDelta = ShowSpeed = ShowPedals = true; ShowCoach = false; OverlayScale = 1.0;
            CoachW = d.CoachW; CoachBoxH = d.CoachBoxH; CoachScale = 1.0; ShowPseudoDriver = true; ShowCoachOverlay = true;
        }

        /// Selftest only: keep config.json in this folder instead of the real one.
        public static string TestDir;

        /// %APPDATA%\GhostCoach: the AC backup index, and where config.json was kept before it moved to Documents.
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GhostCoach"); }
        }
        /// config.json lives in Documents\GhostCoach with GhostCoach's other data. In %APPDATA% it wasn't one file: a GhostCoach
        /// started by a packaged app (the Claude desktop app, after a build) gets that app's private copy of AppData, so overlay
        /// positions saved in one run weren't there in the next one started another way.
        static string SettingsDir
        {
            get { return TestDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GhostCoach"); }
        }
        static string FilePath { get { return Path.Combine(SettingsDir, "config.json"); } }

        /// The old places config.json was saved: %APPDATA%\GhostCoach, and any packaged app's private copy of it.
        static IEnumerable<string> OldFiles()
        {
            if (TestDir != null) { yield return Path.Combine(TestDir, "old", "config.json"); yield break; }
            yield return Path.Combine(Dir, "config.json");
            string[] pk = new string[0];
            try { pk = Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages")); } catch { }
            foreach (var d in pk) yield return Path.Combine(d, "LocalCache", "Roaming", "GhostCoach", "config.json");
        }

        /// The Garage 61 token in plain text, for use in memory only. [ScriptIgnore] keeps it out of config.json,
        /// which holds only the encrypted TokenProtected (without it the serializer wrote the decrypted token too).
        [ScriptIgnore]
        public string Token
        {
            get
            {
                if (string.IsNullOrEmpty(TokenProtected)) return "";
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(TokenProtected), null, DataProtectionScope.CurrentUser)); }
                catch { return ""; }
            }
            set
            {
                TokenProtected = string.IsNullOrEmpty(value) ? "" :
                    Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
            }
        }

        /// Set by Load when config.json couldn't be used, for the log.
        public static string LoadNote;

        public static Config Load()
        {
            LoadNote = null;
            // config.json; the first time, the newest of the old copies (see SettingsDir)
            string main = FilePath;
            if (!File.Exists(main))
            {
                main = OldFiles().Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (main == null) return new Config();      // a first start
            }
            // or the save before it (config.json.bak) when config.json can't be read. An unreadable config.json is copied aside
            // first: starting on the defaults would otherwise overwrite it (overlay positions too) at the first save.
            foreach (string path in new[] { main, main + ".bak" })
            {
                try
                {
                    if (File.Exists(path))
                    {
                        string text = ReadRetrying(path);
                        var c = new JavaScriptSerializer().Deserialize<Config>(text);
                        if (c == null) throw new InvalidDataException("it is empty");
                        var m = System.Text.RegularExpressions.Regex.Match(text, "\"LayoutVersion\":(\\d+)");
                        int ver = m.Success ? int.Parse(m.Groups[1].Value) : 1;
                        if (ver < 2) c.ShowCoach = false;                 // v2: coaching moved to its own overlay
                        if (ver < 3)
                        {
                            // v3: reminders split into three, telemetry overlay + Garage 61 reference on in every session type
                            foreach (var k in Kinds)
                            {
                                bool rem = c.SessionFeatures.Contains("Reminders:" + k);
                                c.SessionFeatures.Remove("Reminders:" + k);
                                if (rem) { c.SetFeature("RemindLimiter", k, true); c.SetFeature("RemindPitEntry", k, true); c.SetFeature("RemindAids", k, true); }
                                c.SetFeature("TelemetryOverlay", k, true);
                                c.SetFeature("AutoReference", k, true);
                            }
                        }
                        if (ver < 4) foreach (var k in Kinds) c.SetFeature("SectorOverlay", k, true);   // v4: sector times
                        if (ver < 5)
                        {
                            // v5: text lap delta, on everywhere, in every game's saved settings too
                            foreach (var k in Kinds) c.SetFeature("DeltaText", k, true);
                            if (c.Games != null)
                                foreach (var g in c.Games.Values)
                                {
                                    object sf;
                                    if (g != null && g.TryGetValue("SessionFeatures", out sf) && sf is System.Collections.IList)
                                    {
                                        var l = (System.Collections.IList)sf;
                                        foreach (var k in Kinds) if (!l.Contains("DeltaText:" + k)) l.Add("DeltaText:" + k);
                                    }
                                }
                        }
                        c.LayoutVersion = 5;
                        if (path != main) LoadNote += " Settings loaded from config.json.bak (the save before) instead.";
                        if (main != FilePath) LoadNote = (LoadNote != null ? LoadNote + " " : "") + "Settings now live in " + FilePath + " (copied from " + main + ").";
                        return c;
                    }
                }
                catch (Exception ex) { if (path == main) LoadNote = KeepBroken(path, ex); }
            }
            return new Config();
        }

        static string ReadRetrying(string path)
        {
            for (int i = 0; ; i++)
                try { return File.ReadAllText(path); }
                catch (IOException) { if (i >= 9) throw; Thread.Sleep(100); }   // e.g. the GhostCoach that is closing still saving it
        }

        static string KeepBroken(string path, Exception ex)
        {
            string keep = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try { File.Copy(path, keep, true); } catch { keep = null; }
            return path + " couldn't be read (" + ex.Message + ")" + (keep != null ? "; it was kept as " + Path.GetFileName(keep) + "." : ".");
        }

        // Assetto Corsa mod backup (AcBackup): where backups go, and where Content Manager is
        public string AcBackupDir = "", AcCmDir = "";
        public bool AcBackupBeforeRestore = true;
        public bool AcBackupPlain = true;
        // LMU active reset (experimental, offline without anti-cheat only): keys and wheel buttons
        public string LmuSetKey = "F6", LmuResetKey = "F7", LmuSetButton = "", LmuResetButton = "";
        public string EvoSetKey = "F6", EvoResetKey = "F7", EvoSetButton = "", EvoResetButton = "", EvoRepairKey = "F8", EvoRepairButton = "";
        public bool EvoKeepSpeed = true, EvoRepairDamage = true, EvoSpanScreens = true;
        public bool ResetSound = true, ResetToast = true;   // LMU / EVO reset: chime and on-screen text when a Set point / Reset works (or fails)
        public bool LmuKeepSpeed = false, LmuRestoreTyres = true;   // LMU reset: put the car back moving at the saved speed (experimental) instead of standing     // also keep the latest backup as ordinary files you can browse

        public List<string> IgnoredIbt = new List<string>();   // iRacing telemetry files you excluded from analysis
        [ScriptIgnore] public bool ReadOnly;   // test renders: never overwrite the real config

        public void Save()
        {
            if (ReadOnly) return;
            StoreLayout();
            Directory.CreateDirectory(SettingsDir);
            // written whole to a temporary file, then swapped in: a crash or a kill during a save can't leave config.json half written
            // (that used to load as all defaults, overlay positions included), and the save before stays as config.json.bak
            string tmp = FilePath + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this));
            try
            {
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak", true);
                else File.Move(tmp, FilePath);
            }
            catch (IOException) { File.Copy(tmp, FilePath, true); File.Delete(tmp); }   // config.json held open by another program
        }
    }

    /// One sim's overlay layout (see Config.Layouts).
    public class OverlayProfile
    {
        public double OverlayLeft, OverlayTop, OverlayScale, OverlayWidth, DeltaH, SpeedH, PedalsH, CoachH;
        public bool ShowDelta, ShowSpeed, ShowPedals, ShowCoach, ShowPseudoDriver;
        public double CoachLeft, CoachTop, CoachScale, CoachW, CoachBoxH;
        public double FuelLeft, FuelTop, FuelScale;
        public double SectorLeft, SectorTop, SectorScale;
        public double DeltaTextLeft, DeltaTextTop, DeltaTextScale;

        public static OverlayProfile From(Config c)
        {
            return new OverlayProfile
            {
                OverlayLeft = c.OverlayLeft, OverlayTop = c.OverlayTop, OverlayScale = c.OverlayScale, OverlayWidth = c.OverlayWidth,
                DeltaH = c.DeltaH, SpeedH = c.SpeedH, PedalsH = c.PedalsH, CoachH = c.CoachH,
                ShowDelta = c.ShowDelta, ShowSpeed = c.ShowSpeed, ShowPedals = c.ShowPedals, ShowCoach = c.ShowCoach, ShowPseudoDriver = c.ShowPseudoDriver,
                CoachLeft = c.CoachLeft, CoachTop = c.CoachTop, CoachScale = c.CoachScale, CoachW = c.CoachW, CoachBoxH = c.CoachBoxH,
                FuelLeft = c.FuelLeft, FuelTop = c.FuelTop, FuelScale = c.FuelScale,
                SectorLeft = c.SectorLeft, SectorTop = c.SectorTop, SectorScale = c.SectorScale,
                DeltaTextLeft = c.DeltaTextLeft, DeltaTextTop = c.DeltaTextTop, DeltaTextScale = c.DeltaTextScale
            };
        }

        public void ApplyTo(Config c)
        {
            if (OverlayScale <= 0 || OverlayWidth <= 0) return;     // empty / damaged entry
            c.OverlayLeft = OverlayLeft; c.OverlayTop = OverlayTop; c.OverlayScale = OverlayScale; c.OverlayWidth = OverlayWidth;
            c.DeltaH = DeltaH; c.SpeedH = SpeedH; c.PedalsH = PedalsH; c.CoachH = CoachH;
            c.ShowDelta = ShowDelta; c.ShowSpeed = ShowSpeed; c.ShowPedals = ShowPedals; c.ShowCoach = ShowCoach; c.ShowPseudoDriver = ShowPseudoDriver;
            c.CoachLeft = CoachLeft; c.CoachTop = CoachTop; c.CoachScale = CoachScale > 0 ? CoachScale : 1; c.CoachW = CoachW; c.CoachBoxH = CoachBoxH;
            c.FuelLeft = FuelLeft; c.FuelTop = FuelTop; c.FuelScale = FuelScale > 0 ? FuelScale : 1;
            if (SectorScale > 0) { c.SectorLeft = SectorLeft; c.SectorTop = SectorTop; c.SectorScale = SectorScale; }
            if (DeltaTextScale > 0) { c.DeltaTextLeft = DeltaTextLeft; c.DeltaTextTop = DeltaTextTop; c.DeltaTextScale = DeltaTextScale; }
        }
    }

    public class Controller : IDisposable
    {
        public readonly Config Cfg;
        public readonly Coach Coach;
        public readonly FuelCalc Fuel;
        public readonly Reminders Reminders;
        public readonly TyreCoach Tyres;
        public readonly SetupLive SetupLive = new SetupLive();     // setup builder: stints collected live (sims without telemetry files)
        public readonly SectorTimer Sectors;

        /// Current session kind (Test / Practice / Qualify / Race); Test until a session is seen.
        public string Kind { get { return Coach.Ctx != null ? Coach.Ctx.Kind : "Test"; } }
        public bool FeatureOn(string feature) { return Cfg.FeatureOn(feature, Kind); }

        volatile bool _connected, _onTrack;
        DateTime _lastFrame = DateTime.MinValue;
        /// True while iRacing is running and you're in the car (not in the garage, menus, or with iRacing closed).
        public bool InCar { get { return _connected && _onTrack && (DateTime.UtcNow - _lastFrame).TotalSeconds < 2; } }
        public event Action<string> OnLog = delegate { };
        public event Action OnInsights = delegate { };
        public void NotifyInsights() { Coach.RefreshInsights(); OnInsights(); }
        public static string TestDataRoot;
        public static string DataRoot
        {
            get
            {
                if (TestDataRoot != null) return TestDataRoot;     // UI render tests only
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "GhostCoach");
            }
        }

        readonly ITelemetrySource _src;
        /// A game that's running but switched off in GhostCoach (its master switch), or null.
        public string RunningButOff { get { var a = _src as AutoSimSource; return a != null ? a.OffRunning : null; } }
        Thread _thread;
        volatile bool _stop;
        int _fetchGen;
        readonly string _logFile;

        public Controller(Config cfg, ITelemetrySource src) : this(cfg, src, null) { }

        public Controller(Config cfg, ITelemetrySource src, string dataRoot)
        {
            Cfg = cfg; _src = src;
            string root = dataRoot ?? DataRoot;
            Directory.CreateDirectory(root);
            _logFile = Path.Combine(root, "ghostcoach.log");
            Coach = new Coach(root);
            Coach.Log = Log;
            Fuel = new FuelCalc(cfg);
            Reminders = new Reminders(cfg);
            Reminders.Log = Log;
            Coach.SessionChanged += ctx => OnSession(ctx, false);
            Tyres = new TyreCoach(cfg);
            Sectors = new SectorTimer();
            Sectors.Log = Log;
            Coach.TyresCold = () => Tyres.IsCold;
            SetupLab.Log = Log; SetupLive.Log = Log;
            Coach.LapCompleted += r =>
            {
                if (Coach.Ref != null && Coach.Ref.Source == "own" && r.Valid && Math.Abs(Coach.Ref.LapTime - r.LapTime) < 0.002) _refWet = Coach.LiveCond.IsWet;
                SetupLive.OnLap(r);
                var tr = Tyres.EndLap(r.LapTime);
                if (tr != null) Log(tr.Short + (tr.Tips.Count > 0 ? ". " + tr.Tips[0] : ""));
                OnInsights();
            };
        }

        public void Log(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + s;
            try { File.AppendAllText(_logFile, line + Environment.NewLine); } catch { }
            OnLog(line);
        }

        public void Start()
        {
            IRacingSectors.Log = Log;
            IRacingSectors.ScanTelemetryOnce();     // iRacing's sector lines, used for sector timing in the other sims too
            // setup builder: keep learning from iRacing telemetry files as they appear (a few per minute, never while driving)
            if (!Cfg.ReadOnly)
                new Thread(() =>
                {
                    Thread.Sleep(15000);
                    while (!_stop)
                    {
                        try { if (!_onTrack) SetupLab.SyncIbt(null, 4); } catch (Exception ex) { Log("Setup builder: " + ex.Message); }
                        for (int i = 0; i < 60 && !_stop; i++) Thread.Sleep(1000);
                    }
                }) { IsBackground = true, Name = "setup-learning" }.Start();
            _thread = new Thread(Loop) { IsBackground = true, Name = "telemetry" };
            _thread.Start();
        }

        void Loop()
        {
            while (!_stop)
            {
                try
                {
                    var f = _src.Next();
                    if (f != null)
                    {
                        _connected = f.Connected;
                        _onTrack = f.Connected && f.OnTrack;
                        _lastFrame = DateTime.UtcNow;
                        Coach.Process(f);
                        Sectors.Process(f, Coach.Ctx);
                        Tyres.Process(f);
                        if (!Cfg.ReadOnly) SetupLive.Process(f, Coach.Ctx);
                        Fuel.Process(f, Coach.Ctx, Coach.LiveCond);
                        Reminders.Process(f, Coach.Ctx, Fuel.State, FeatureOn);
                        if (f.FieldLaps != null) SaveFieldLaps(f.FieldLaps);
                    }
                }
                catch (Exception ex) { Log("Telemetry error: " + ex.Message); Thread.Sleep(500); }
            }
        }

        public void RefetchNow()
        {
            if (Coach.Ctx == null) { SetG61("Join an iRacing session first.", false); return; }
            if (G61Busy) return;      // one search at a time
            OnSession(Coach.Ctx, true);
        }

        // ---------------- Garage 61 status, shown next to the Fetch button ----------------
        public string G61Status = "";
        public bool G61Busy;
        bool _g61NeedsPro;            // the account has no API telemetry access: don't retry every session
        public event Action G61Changed = delegate { };
        void SetG61(string s, bool busy) { G61Status = s; G61Busy = busy; G61Changed(); }

        // ---------------- LMU: other drivers' laps from this session ----------------
        readonly FieldLapStore _fieldStore = new FieldLapStore();
        public event Action FieldLapSaved = delegate { };

        void SaveFieldLaps(List<FieldLap> laps)
        {
            var ctx = Coach.Ctx;
            if (ctx == null || ctx.Sim != Sims.Lmu) return;
            double yourBest = Coach.History != null ? Coach.History.BestValidLap : double.NaN;
            foreach (var lap in laps)
            {
                try
                {
                    string why;
                    string p = _fieldStore.Save(ctx, lap, yourBest, Coach.LiveCond, out why);
                    string who = lap.Driver + " (" + (lap.Ai ? "AI" : "online") + ") " + GhostInstaller.FormatLapTime(lap.LapTime);
                    if (p == null) { Log("Not kept as a reference lap: " + who + ", " + why + "."); continue; }
                    Log("Reference lap recorded: " + who + (lap.NoPedals ? ", no pedal data (speed and line only)" : "") + ". It's on the Reference page.");
                    FieldLapSaved();
                }
                catch (Exception ex) { Log("Could not save " + lap.Driver + "'s lap: " + ex.Message); }
            }
        }

        bool? _refWet;     // conditions the current iRacing reference was driven in (null = not known)

        void OnSession(SessionContext ctx, bool manual)
        {
            int gen = Interlocked.Increment(ref _fetchGen);
            // iRacing in the wet: a dry reference (your dry best lap, saved dry laps, last session's group) would coach you to
            // dry braking points and speeds, so it isn't used. Garage 61 is searched for wet laps; until one is found, or
            // none exists, your own wet laps become the reference as you drive them.
            bool wetNow = ctx.IsIRacing && Cfg.MatchConditions && SearchConditions(ctx).IsWet;
            if (wetNow)
            {
                if (Coach.Ref != null && _refWet != true) { Coach.ClearReference(); Log("Wet session: the dry reference was dropped. Looking for wet laps; your own laps here take over until then."); }
            }
            else if (_refWet == true && ctx.IsIRacing && Cfg.MatchConditions && Coach.Ref != null) { Coach.ClearReference(); Log("Dry session: the wet reference was dropped."); }
            var refBefore = Coach.Ref;
            // sims without Garage 61 (AC, AC EVO, LMU): your own best lap in similar conditions is the default reference,
            // unless you picked reference laps on the Reference page
            if (Coach.Ref == null && !Sims.HasGarage61(ctx.Sim))
            {
                var picked = RefLibrary.SelectedFiles(ctx);
                if (picked == null || picked.Count == 0)
                {
                    try { LoadOwnBest(ctx); }
                    catch (Exception ex) { Log("Could not load your best lap: " + ex.Message); }
                }
            }
            // CSVs you saved for this combo, then your own best lap, as immediate fallbacks (not in the wet: those are dry laps,
            // except laps you picked yourself on the Reference page)
            if (Coach.Ref == null && (!wetNow || (RefLibrary.SelectedFiles(ctx) != null && RefLibrary.SelectedFiles(ctx).Count > 0)))
            {
                try { TryLoadManualGroup(ctx); }
                catch (Exception ex) { Log("Could not load saved reference laps: " + ex.Message); }
            }
            if (!wetNow && Coach.History != null && File.Exists(Coach.History.BestLapPath) && Coach.Ref == null)
            {
                try
                {
                    string info;
                    var t = LapTrace.FromCsv(File.ReadAllText(Coach.History.BestLapPath), ctx.TrackLengthM, out info);
                    t.Source = "own"; if (t.Label.Length == 0) t.Label = "Your best lap";
                    Coach.SetReference(t);
                }
                catch (Exception ex) { Log("Could not load your best lap: " + ex.Message); }
            }
            if (Coach.Ref != refBefore) _refWet = wetNow ? (bool?)null : false;
            OnInsights();
            if (!Sims.HasGarage61(ctx.Sim))
            {
                Log(ctx.SimName + ": Garage 61 only covers iRacing, so the reference is your own best lap plus any CSV laps you load (Load reference CSVs).");
                return;
            }
            if (!manual && !Cfg.FeatureOn("AutoReference", ctx.Kind))
            {
                Log(ctx.Kind + " session: automatic Garage 61 download is off for this session type (change it in the Sessions tab).");
                return;
            }
            if (string.IsNullOrEmpty(Cfg.Token))
            {
                Log(Coach.Ref != null && Coach.Ref.Source != "own"
                    ? "No Garage 61 token set: using your saved reference laps."
                    : "No Garage 61 token set: using your own best lap. Tip: 'Load reference CSVs…' accepts several Garage 61 downloads to build a group.");
                if (manual) SetG61("No Garage 61 token yet. Add one on the iRacing page.", false);
                return;
            }
            if (_g61NeedsPro && !manual) return;     // already told: the plan has no API telemetry
            SetG61("Searching Garage 61...", true);
            Task.Run(() => FetchReference(ctx, gen));
        }

        async Task FetchReference(SessionContext ctx, int gen)
        {
            try
            {
                // wait a moment for live weather values to arrive
                await Task.Delay(1500);
                var now = SearchConditions(ctx);
                // the track wetness may only have arrived now: drop a dry fallback that was loaded at the session start
                if (now.IsWet && Cfg.MatchConditions && _refWet != true && Coach.Ref != null && gen == _fetchGen)
                { Coach.ClearReference(); OnInsights(); Log("Wet session: the dry reference was dropped. Looking for wet laps; your own laps here take over until then."); }
                var g = new Garage61Client(Cfg.Token);
                string cache = Path.Combine(DataRoot, "cache");
                int car = await g.MapId("cars", ctx.CarId, cache);
                int track = await g.MapId("tracks", ctx.TrackId, cache);
                if (car == 0 || track == 0) { Log("Garage 61 doesn't know this car/track (iRacing car " + ctx.CarId + ", track " + ctx.TrackId + ")."); SetG61("Garage 61 has no laps for this car and track yet.", false); return; }

                Log("Searching Garage 61 for " + ctx.Describe() + " | now: " + now);
                // same conditions (wet or dry) first, recent seasons; then earlier seasons; a lap from other conditions only if you allow it
                string cond = now.IsWet ? "wet (" + now.WetnessPct + "%)" : "dry";
                var laps = await g.FindLaps(car, track, now, false, false, false, true);
                string widened = "";
                if (laps.Count < 2 && Cfg.UsePastSeasons)
                {
                    var more = await g.FindLaps(car, track, now, false, false, true, true);
                    if (more.Count > laps.Count) { Log("Only " + laps.Count + " " + cond + " laps from recent seasons: widened to earlier seasons, " + more.Count + " found."); laps = more; widened = ", incl. earlier seasons"; }
                }
                if (laps.Count == 0 && !Cfg.MatchConditions)
                {
                    laps = await g.FindLaps(car, track, now, false, false, true, false);
                    if (laps.Count > 0) { Log("No " + cond + " laps at all: using laps from other conditions, because 'Match conditions' is off."); widened = ", other conditions"; }
                }
                if (laps.Count == 0)
                {
                    Log("No Garage 61 laps with telemetry for this combo in " + cond + " conditions" + (Cfg.UsePastSeasons ? ", in any season" : "") + " (by default the API only shows you + teammates).");
                    SetG61("No " + cond + " Garage 61 laps for this car and track" + (Cfg.UsePastSeasons ? ", in any season" : "") + ". A lap from other conditions isn't used" +
                        (Cfg.MatchConditions ? " (iRacing tab: Match conditions)." : "."), false);
                    return;
                }
                Log("Garage 61: " + laps.Count + " " + cond + " laps" + widened + ".");
                // your pace: best of GhostCoach history and your own Garage 61 laps; your own laps never go in the group
                double yourBest = Coach.History != null ? Coach.History.BestValidLap : double.NaN;
                var myNames = new HashSet<string>();
                try
                {
                    var mine = await g.FindLaps(car, track, now, false, true);
                    if (mine.Count > 0) { double m = mine.Min(l => l.LapTime); if (double.IsNaN(yourBest) || m < yourBest) yourBest = m; }
                    foreach (var l in mine) if (l.Driver.Length > 0) myNames.Add(l.Driver);
                }
                catch (Exception ex) { Log("Could not read your own Garage 61 laps: " + ex.Message); }
                laps = laps.Where(l => !myNames.Contains(l.Driver)).ToList();
                if (laps.Count == 0) { SetG61("Garage 61 only has your own laps for this car, track and conditions.", false); return; }
                var ranked = Garage61Client.Rank(laps, now, Cfg.PaceWeight);

                string why;
                var group = Garage61Client.PickGroup(ranked, yourBest, Math.Max(1, Cfg.GroupSize), out why);
                if (group.Count == 0) group = ranked.Take(1).ToList();
                Log("Reference group (" + group.Count + " drivers, " + why + "), out of " + laps.Count + " condition-matched laps:");
                foreach (var l in group)
                    Log(string.Format(CultureInfo.InvariantCulture, "  {0}  {1}  [{2}]", GhostInstaller.FormatLapTime(l.LapTime), l.Driver, l.Why));
                if (gen != _fetchGen) return;

                string refDir = ctx.ComboDir(DataRoot, "reference");
                Directory.CreateDirectory(refDir);
                var members = new List<LapTrace>();
                var savedPaths = new List<string>();
                var used = new List<G61Lap>();
                // laps a driver doesn't share with you are skipped and replaced by the next best-ranked laps
                var queue = group.Concat(ranked.Where(r => !group.Contains(r)).Take(4)).ToList();
                int want = group.Count;
                foreach (var l in queue)
                {
                    if (members.Count >= want) break;
                    SetG61("Downloading telemetry " + (members.Count + 1) + " of " + want + "...", true);
                    try
                    {
                        string csvPath = Path.Combine(refDir, Safe(l.Id) + ".csv");
                        string csv = File.Exists(csvPath) ? File.ReadAllText(csvPath) : await g.DownloadCsv(l.Id);
                        File.WriteAllText(csvPath, csv);
                        RefLibrary.SaveMeta(csvPath, RefLibrary.FromG61(l));
                        savedPaths.Add(csvPath);
                        string info;
                        var tr = LapTrace.FromCsv(csv, ctx.TrackLengthM, out info);
                        tr.Source = "garage61"; tr.Id = l.Id;
                        tr.Label = l.Driver + " " + GhostInstaller.FormatLapTime(l.LapTime);
                        members.Add(tr); used.Add(l);
                        if (members.Count == 1) Log("Telemetry format: " + info);
                    }
                    catch (Exception ex)
                    {
                        Log("  skipped " + l.Driver + ": " + ex.Message);
                        if (ex.Message.Contains("rate_limited")) break;
                    }
                }
                if (members.Count == 0) { Log("Could not download any reference telemetry."); SetG61("Found laps on Garage 61 but couldn't download their telemetry. The Log page says why.", false); return; }
                Log("Reference CSVs saved (usable in other tools): " + refDir);
                if (savedPaths.Count > 0) RefLibrary.SaveSelected(ctx, savedPaths);
                if (gen != _fetchGen) return;

                if (members.Count == 1)
                {
                    members[0].Label = "G61 " + members[0].Label;
                    Coach.SetReference(members[0]);
                }
                else
                {
                    var cons = LapTrace.Consensus(members);
                    cons.Source = "group"; cons.Id = string.Join("+", members.Select(m => m.Id));
                    var sorted = used.Select(l => l.LapTime).OrderBy(t => t).ToList();
                    cons.Label = string.Format(CultureInfo.InvariantCulture, "group of {0}, {1} to {2}", members.Count,
                        GhostInstaller.FormatLapTime(sorted.First()), GhostInstaller.FormatLapTime(sorted.Last()));
                    Coach.SetReference(cons, members);
                }
                _refWet = now.IsWet;
                OnInsights();
                string loaded = "Loaded from Garage 61 (" + cond + widened + "): " + (members.Count == 1 ? members[0].Label : members.Count + " drivers as a group, " + Coach.Snapshot().RefLabel) + ".";
                SetG61(loaded, false);

                if (Cfg.InstallGhost && Sims.HasGhost(ctx.Sim))
                {
                    // ghost = the downloaded lap closest to the group's median pace (not the fastest); a ghost
                    // problem never replaces the "loaded" message, it only adds a note
                    double median = used.Select(l => l.LapTime).OrderBy(t => t).ElementAt(used.Count / 2);
                    string ghostNote = " No ghost: none of these laps has one you can download.";
                    foreach (var ghostLap in used.Where(l => l.Ghost).OrderBy(l => Math.Abs(l.LapTime - median)))
                    {
                        try
                        {
                            var bytes = await g.DownloadGhost(ghostLap.Id);
                            string note;
                            string p = GhostInstaller.Install(bytes, ctx, ghostLap, Cfg.ReplaceOwnOlap, out note);
                            Log("Ghost installed (" + ghostLap.Driver + ", " + GhostInstaller.FormatLapTime(ghostLap.LapTime) + ", closest to the group median): " + p + (note.Length > 0 ? " | " + note : ""));
                            Log("In iRacing, pick it from the ghost/reference lap selector. It shows up the next time the list is opened.");
                            ghostNote = " Ghost of " + ghostLap.Driver + " installed: pick it in iRacing's ghost list.";
                            break;
                        }
                        catch (Exception ex)
                        {
                            Log("Ghost of " + ghostLap.Driver + " not installed: " + ex.Message);
                            if (ex.Message.Contains("rate_limited")) { ghostNote = " Ghost not installed yet: Garage 61 asked to wait."; break; }
                        }
                    }
                    SetG61(loaded + ghostNote, false);
                }
            }
            catch (Exception ex)
            {
                Log("Garage 61: " + ex.Message);
                if (Garage61Client.NeedsPro(ex)) _g61NeedsPro = true;
                SetG61(Garage61Client.Friendly(ex), false);
            }
            finally { if (G61Busy) SetG61(G61Status.EndsWith("...") ? "" : G61Status, false); }
        }

        /// Conditions to search with: the live ones; when live temperatures aren't in yet, the session's, but always
        /// with the live track wetness (the session info has none, which used to turn a wet session into a dry search).
        Conditions SearchConditions(SessionContext ctx)
        {
            var live = Coach.LiveCond;
            if (!double.IsNaN(live.TrackTempC) && live.TrackTempC != 0) return live;
            var s = ctx.StaticConditions;
            return new Conditions { TrackTempC = s.TrackTempC, AirTempC = s.AirTempC, UsagePct = s.UsagePct, WindVel = s.WindVel,
                WetnessPct = live.WetnessPct, Clouds = live.Clouds, Precipitation = live.Precipitation };
        }

        /// The token was changed: try Garage 61 again on the next session (the plan may have changed too).
        public void TokenChanged() { _g61NeedsPro = false; SetG61("", false); }

        /// Folder for CSVs you downloaded yourself from the Garage 61 website, per car/track.
        public string ManualRefDir(SessionContext ctx)
        {
            return Path.Combine(ctx.ComboDir(DataRoot, "reference"), "manual");
        }

        /// Loads one or more telemetry CSVs. Two or more become a group (consensus lap + fast-driver windows).
        /// Files are copied into this car/track's manual folder so they load automatically next time.
        public void LoadReferenceFiles(string[] paths, bool copyToCombo)
        {
            double len = Coach.Ctx != null ? Coach.Ctx.TrackLengthM : 0;
            var members = new List<LapTrace>();
            foreach (var p in paths)
            {
                try
                {
                    string info;
                    var tr = LapTrace.FromCsv(File.ReadAllText(p), len, out info);
                    tr.Source = "file"; tr.Id = Path.GetFileNameWithoutExtension(p);
                    if (tr.Label.Length == 0) tr.Label = Path.GetFileNameWithoutExtension(p);
                    members.Add(tr);
                    Log("Loaded " + Path.GetFileName(p) + ": " + info);
                }
                catch (Exception ex) { Log("Skipped " + Path.GetFileName(p) + ": " + ex.Message); }
            }
            if (members.Count == 0) return;

            // laps from LMU's own recordings carry GPS; line them up with the world-coordinate laps recorded live
            if (Coach.Ctx != null && !Coach.Ctx.IsIRacing && members.Any(m => m.PosIsGps))
            {
                var target = WorldFrameLap();
                double rms;
                if (target != null) foreach (var m in members.Where(m => m.PosIsGps)) m.AlignTo(target, out rms);
            }

            if (copyToCombo && Coach.Ctx != null)
            {
                string dir = ManualRefDir(Coach.Ctx);
                Directory.CreateDirectory(dir);
                foreach (var p in paths)
                {
                    string dest = Path.Combine(dir, Path.GetFileName(p));
                    if (!string.Equals(Path.GetFullPath(p), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                        File.Copy(p, dest, true);
                }
                Log("Saved to " + dir + ". They'll load automatically for " + Coach.Ctx.Describe() + " (when no Garage 61 API group is available).");
            }

            if (members.Count == 1) Coach.SetReference(members[0]);
            else
            {
                // sanity: warn about laps far off the group's pace (likely a different car/track or a bad lap)
                var times = members.Select(m => m.LapTime).OrderBy(t => t).ToList();
                double med = times[times.Count / 2];
                foreach (var m in members)
                    if (Math.Abs(m.LapTime - med) / med > 0.05)
                        Log("Warning: " + m.Label + " (" + GhostInstaller.FormatLapTime(m.LapTime) + ") is >5% off the group's median. Wrong car/track, or not a clean lap?");
                var cons = LapTrace.Consensus(members);
                cons.Source = "group"; cons.Id = string.Join("+", members.Select(m => m.Id));
                cons.Label = string.Format(CultureInfo.InvariantCulture, "group of {0}, {1} to {2}", members.Count,
                    GhostInstaller.FormatLapTime(times.First()), GhostInstaller.FormatLapTime(times.Last()));
                Coach.SetReference(cons, members);
            }
            OnInsights();
        }

        /// Your best lap here as the reference: fastest saved lap in similar track conditions (within 6 °C), else your overall
        /// best, else (AC) the best lap AC itself kept in its telemetry folder.
        void LoadOwnBest(SessionContext ctx)
        {
            var h = Coach.History;
            var now = Coach.LiveCond;
            double tt = now.TrackTempC;
            if (double.IsNaN(tt) || tt == 0) tt = ctx.StaticConditions.TrackTempC;
            if (h != null)
            {
                double lt, ltTemp;
                string f = h.BestSimilarPath(tt, 6, out lt, out ltTemp);
                string note = f != null ? (double.IsNaN(ltTemp) ? "" : string.Format(CultureInfo.InvariantCulture, ", track {0:0} °C", ltTemp)) : "";
                if (f == null && File.Exists(h.BestLapPath)) { f = h.BestLapPath; note = ", different track conditions"; }
                if (f != null)
                {
                    string info;
                    var t = LapTrace.FromCsv(File.ReadAllText(f), ctx.TrackLengthM, out info);
                    t.Source = "own"; t.Id = "best";
                    t.Label = "Your best " + GhostInstaller.FormatLapTime(t.LapTime) + note;
                    // AC's own best can still be faster (laps driven before GhostCoach)
                    var acb = AcTelemetry.BestFor(ctx);
                    if (acb != null && acb.LapTime < t.LapTime - 0.05 && f == h.BestLapPath) { UseAcBest(acb); return; }
                    Coach.SetReference(t);
                    Log("Reference: " + t.Label + ". It updates automatically when you go faster.");
                    return;
                }
            }
            var ac = AcTelemetry.BestFor(ctx);
            if (ac != null) UseAcBest(ac);
        }

        void UseAcBest(AcTelemetryLap ac)
        {
            Coach.SetReference(ac.Trace);
            Log("Reference: " + ac.Trace.Label + ". AC records speed, pedals and gears for it but not the racing line, so the map has no line for it.");
        }

        bool TryLoadManualGroup(SessionContext ctx)
        {
            // the laps you picked on the Reference page win; otherwise everything you added by hand
            var picked = RefLibrary.SelectedFiles(ctx);
            string[] files;
            if (picked != null && picked.Count > 0) files = picked.ToArray();
            else
            {
                string dir = ManualRefDir(ctx);
                if (!Directory.Exists(dir)) return false;
                files = Directory.GetFiles(dir, "*.csv");
            }
            if (files.Length == 0) return false;
            Log("Loading " + files.Length + " saved reference lap(s) for this car and track");
            LoadReferenceFiles(files, false);
            return Coach.Ref != null;
        }

        // ---------------- Reference picker ----------------
        public List<RefCandidate> LocalCandidates()
        {
            if (Coach.Ctx == null) return new List<RefCandidate>();
            var list = RefLibrary.Local(Coach.Ctx);
            // no Garage 61 outside iRacing: your own recorded laps are offered as reference laps too
            if (!Sims.HasGarage61(Coach.Ctx.Sim)) list.AddRange(OwnLapCandidates(Coach.History, list));
            var picked = RefLibrary.SelectedFiles(Coach.Ctx);
            foreach (var c in list) c.Selected = picked != null && picked.Any(p => string.Equals(p, c.File, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// Your 10 fastest recorded laps on this car/track (GhostCoach keeps traces of the last 30 counted laps).
        /// Laps already copied into the reference folder ("You 1.57.278.csv") aren't listed twice.
        public static List<RefCandidate> OwnLapCandidates(LapHistory h, List<RefCandidate> already)
        {
            var list = new List<RefCandidate>();
            if (h == null || !Directory.Exists(h.LapsDir)) return list;
            foreach (var f in Directory.GetFiles(h.LapsDir, "*.csv"))
            {
                try
                {
                    var meta = File.ReadLines(f).FirstOrDefault() ?? "";
                    if (!meta.StartsWith("#GhostCoachTrace")) continue;
                    var parts = meta.Split(',');
                    double lt;
                    if (parts.Length < 3 || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lt) || lt <= 0) continue;
                    if (already != null && already.Any(x => x.Driver == "You" && Math.Abs(x.LapTime - lt) < 0.0015)) continue;
                    DateTime when;
                    string date = DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)
                        ? when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : File.GetLastWriteTime(f).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    list.Add(new RefCandidate { Source = "own", File = f, Driver = "You", LapTime = lt, Date = date });
                }
                catch { }
            }
            return list.OrderBy(x => x.LapTime).Take(10).ToList();
        }

        /// One of your laps here recorded live (world coordinates), to line up GPS laps from LMU's recordings with. Null if none.
        LapTrace WorldFrameLap()
        {
            var h = Coach.History;
            if (h == null) return null;
            var files = new List<string>();
            if (File.Exists(h.BestLapPath)) files.Add(h.BestLapPath);
            if (Directory.Exists(h.LapsDir)) files.AddRange(Directory.GetFiles(h.LapsDir, "*.csv").OrderByDescending(f => f));
            foreach (var f in files.Take(6))
            {
                try { string info; var t = LapTrace.FromCsv(File.ReadAllText(f), 0, out info); if (t.HasPos && !t.PosIsGps) return t; }
                catch { }
            }
            return null;
        }

        /// Imports the complete laps from one of LMU's own telemetry recordings (.duckdb) as reference laps for the
        /// LMU car and track that's loaded. Returns how many laps were added.
        public int ImportLmuTelemetry(string file)
        {
            var ctx = Coach.Ctx;
            if (ctx == null || ctx.Sim != Sims.Lmu) { Log("Open an LMU session first (drive, or pick one on the Telemetry page), then import its telemetry."); return 0; }
            if (!DuckDb.Available()) { Log("duckdb.dll is missing next to GhostCoach.exe, so LMU telemetry files can't be read."); return 0; }
            LmuRecording rec;
            try { rec = LmuDuckDb.Read(file); }
            catch (Exception ex) { Log("Could not read " + Path.GetFileName(file) + ": " + ex.Message); return 0; }
            // same track? compare the lap length (names can differ between the recording and the live game)
            if (ctx.TrackLengthM > 0 && Math.Abs(rec.LengthM - ctx.TrackLengthM) / ctx.TrackLengthM > 0.03)
            {
                Log(Path.GetFileName(file) + " is from " + rec.Track + " (" + rec.LengthM.ToString("0") + " m), not " + ctx.TrackDisplay + " (" + ctx.TrackLengthM.ToString("0") + " m). Nothing imported.");
                return 0;
            }
            if (rec.Laps.Count == 0) { Log(Path.GetFileName(file) + ": no complete laps (" + rec.Skipped + " out, in or pit laps skipped)."); return 0; }
            var target = WorldFrameLap();
            string dir = Path.Combine(RefLibrary.Dir(ctx), "lmu");
            Directory.CreateDirectory(dir);
            int n = 0, aligned = 0;
            string date = rec.Recorded.Length >= 10 ? rec.Recorded.Substring(0, 10) : "";
            foreach (var lap in rec.Laps)
            {
                double rms;
                if (target != null && lap.PosIsGps && lap.AlignTo(target, out rms)) aligned++;
                string who = rec.Driver.Length > 0 ? Sims.SafeName(rec.Driver) : "LMU";
                string p = Path.Combine(dir, who + " " + GhostInstaller.FormatLapTime(lap.LapTime) + ".csv");
                lap.Save(p);
                RefLibrary.SaveMeta(p, new RefCandidate { Driver = rec.Driver.Length > 0 ? rec.Driver : "LMU recording", LapTime = lap.LapTime, Date = date, Setup = rec.Car });
                n++;
            }
            Log("Imported " + n + " laps from " + Path.GetFileName(file) + " (" + rec.Car + ", " + rec.SessionType + ", best " +
                GhostInstaller.FormatLapTime(rec.Laps.Min(l => l.LapTime)) + "). " + rec.Skipped + " out, in or pit laps skipped." +
                (target == null ? " Their map line will line up once you've driven a lap here with GhostCoach running." : aligned < n ? " Some laps' map lines couldn't be lined up." : ""));
            return n;
        }

        /// Laps on Garage 61 for this car/track (needs a token), with their details.
        public async Task<List<RefCandidate>> SearchGarage61()
        {
            var ctx = Coach.Ctx;
            if (ctx == null || string.IsNullOrEmpty(Cfg.Token) || !Sims.HasGarage61(ctx.Sim)) return new List<RefCandidate>();
            var g = new Garage61Client(Cfg.Token);
            string cache = Path.Combine(DataRoot, "cache");
            int car = await g.MapId("cars", ctx.CarId, cache), track = await g.MapId("tracks", ctx.TrackId, cache);
            if (car == 0 || track == 0) return new List<RefCandidate>();
            var now = SearchConditions(ctx);
            var laps = await g.FindLaps(car, track, now, false, false, false, true);
            if (laps.Count < 5 && Cfg.UsePastSeasons) { var more = await g.FindLaps(car, track, now, false, false, true, true); if (more.Count > laps.Count) laps = more; }
            if (laps.Count == 0 && !Cfg.MatchConditions) laps = await g.FindLaps(car, track, now, false, false, true, false);
            return laps.Select(RefLibrary.FromG61).ToList();
        }

        /// Uses the picked laps as the reference (downloads Garage 61 ones first). Optionally installs one ghost.
        public async Task UseCandidates(List<RefCandidate> picked, RefCandidate ghostFrom)
        {
            var ctx = Coach.Ctx;
            if (ctx == null || picked.Count == 0) return;
            string dir = RefLibrary.Dir(ctx);
            Directory.CreateDirectory(dir);
            var paths = new List<string>();
            Garage61Client g = string.IsNullOrEmpty(Cfg.Token) ? null : new Garage61Client(Cfg.Token);
            foreach (var c in picked)
            {
                try
                {
                    if (c.Source == "g61")
                    {
                        if (g == null) { Log("Add a Garage 61 token on the iRacing page to download " + c.Driver + "'s lap."); continue; }
                        string p = Path.Combine(dir, Safe(c.LapId) + ".csv");
                        if (!File.Exists(p)) File.WriteAllText(p, await g.DownloadCsv(c.LapId));
                        RefLibrary.SaveMeta(p, c);
                        paths.Add(p);
                    }
                    else if (c.Source == "own" && File.Exists(c.File))
                    {
                        // copy it into the reference folder: the lap history only keeps the last 30 laps
                        string p = Path.Combine(dir, "You " + GhostInstaller.FormatLapTime(c.LapTime) + ".csv");
                        if (!File.Exists(p)) File.Copy(c.File, p);
                        paths.Add(p);
                    }
                    else if (File.Exists(c.File)) paths.Add(c.File);
                }
                catch (Exception ex) { Log("Could not get " + c.Driver + "'s lap: " + ex.Message); }
            }
            if (paths.Count == 0) return;
            RefLibrary.SaveSelected(ctx, paths);
            LoadReferenceFiles(paths.ToArray(), false);
            Log("Reference set to " + paths.Count + " lap(s) you picked.");
            if (ghostFrom != null && ghostFrom.Source == "g61" && ghostFrom.Ghost && g != null && Sims.HasGhost(ctx.Sim))
            {
                try
                {
                    var lap = new G61Lap { Id = ghostFrom.LapId, Driver = ghostFrom.Driver, LapTime = ghostFrom.LapTime };
                    string note;
                    var gp = GhostInstaller.Install(await g.DownloadGhost(ghostFrom.LapId), ctx, lap, Cfg.ReplaceOwnOlap, out note);
                    Log("Ghost installed: " + gp);
                }
                catch (Exception ex) { Log("Ghost download failed: " + ex.Message); }
            }
        }

        // ---------------- Review past sessions (iRacing closed) ----------------
        public class Combo { public string CarPath, TrackDir, Label; public int Laps; public DateTime Last; public string Sim = Sims.IRacing; }

        public List<Combo> Combos()
        {
            var list = new List<Combo>();
            string h = Path.Combine(DataRoot, "history");
            if (!Directory.Exists(h)) return list;
            foreach (var top in Directory.GetDirectories(h))
            {
                // history\sim-lmu\car\track, history\sim-ac\car\track; everything else is iRacing's history\car\track
                string sim = Sims.SimFromFolder(Path.GetFileName(top));
                var carDirs = sim != null ? Directory.GetDirectories(top) : new[] { top };
                foreach (var carDir in carDirs)
                    foreach (var trDir in Directory.GetDirectories(carDir))
                    {
                        var lf = Path.Combine(trDir, "laps.jsonl");
                        if (!File.Exists(lf)) continue;
                        var info = LoadSessionInfo(trDir);
                        string car = Path.GetFileName(carDir), track = Path.GetFileName(trDir);
                        if (car == "replaycar" || car == "fuelcar") continue;
                        if (info == null && sim == null) info = SessionInfoFromIbt(car, track, trDir);
                        list.Add(new Combo
                        {
                            CarPath = car, TrackDir = track, Laps = File.ReadAllLines(lf).Length, Last = File.GetLastWriteTime(lf),
                            Sim = sim ?? Sims.IRacing,
                            Label = (info != null && info.CarName.Length > 0 ? info.CarName : car) + "  at  " + (info != null && info.TrackDisplay.Length > 0 ? info.TrackDisplay : track) +
                                    (info != null && !string.IsNullOrEmpty(info.TrackConfig) ? ", " + info.TrackConfig : "")
                        });
                    }
            }
            // which sim a row is from is shown by the sim tabs on the Telemetry page
            return list.OrderByDescending(c => c.Last).ToList();
        }

        /// Older history has no saved names: read them from one of iRacing's telemetry files for that car/track, and save them.
        static SessionContext SessionInfoFromIbt(string car, string track, string historyDir)
        {
            try
            {
                var f = IbtReader.FilesFor(new SessionContext { CarPath = car, TrackDir = track }, 1).FirstOrDefault();
                if (f == null) return null;
                var ctx = SessionContext.Parse(SetupAdvisor.IbtYaml(f), 0);
                if (string.IsNullOrEmpty(ctx.CarName)) return null;
                var d = new Dictionary<string, object>
                {
                    { "CarPath", car }, { "CarName", ctx.CarName }, { "CarId", ctx.CarId }, { "TrackDir", track },
                    { "TrackDisplay", ctx.TrackDisplay }, { "TrackConfig", ctx.TrackConfig }, { "TrackId", ctx.TrackId }, { "TrackLengthM", ctx.TrackLengthM }
                };
                File.WriteAllText(Path.Combine(historyDir, "session.json"), new JavaScriptSerializer().Serialize(d));
                return LoadSessionInfo(historyDir);
            }
            catch { return null; }
        }

        internal static SessionContext LoadSessionInfo(string historyDir)
        {
            try
            {
                string f = Path.Combine(historyDir, "session.json");
                if (File.Exists(f)) return new JavaScriptSerializer().Deserialize<SessionContext>(File.ReadAllText(f));
            }
            catch { }
            return null;
        }

        /// Opens a past car/track for review: history, patterns, telemetry, setups. Live iRacing takes over again when you join a session.
        public void Review(Combo c)
        {
            string hdir = new SessionContext { CarPath = c.CarPath, TrackDir = c.TrackDir, Sim = c.Sim }.ComboDir(DataRoot, "history");
            var ctx = LoadSessionInfo(hdir) ?? new SessionContext { CarPath = c.CarPath, TrackDir = c.TrackDir, CarName = c.CarPath, TrackDisplay = c.TrackDir };
            ctx.CarPath = c.CarPath; ctx.TrackDir = c.TrackDir; ctx.Sim = c.Sim;
            if (ctx.TrackLengthM <= 0)
            {
                // length from a reference lap with GPS, or your best lap
                foreach (var f in RefLibrary.Local(ctx).Select(x => x.File).Concat(new[] { Path.Combine(hdir, "best_lap.csv") }))
                {
                    try { string info; var t = LapTrace.FromCsv(File.ReadAllText(f), 0, out info); if (t.LengthM > 500) { ctx.TrackLengthM = t.LengthM; break; } } catch { }
                }
            }
            Coach.LoadOffline(ctx);
            if (!TryLoadManualGroup(ctx)) UseOwnBest();
            NotifyInsights();
            Log("Reviewing " + c.Label + " (" + c.Laps + " laps).");
        }

        public void UseOwnBest()
        {
            if (Coach.History == null || !File.Exists(Coach.History.BestLapPath)) { Log("No saved best lap for this car/track yet."); return; }
            string info;
            var t = LapTrace.FromCsv(File.ReadAllText(Coach.History.BestLapPath), 0, out info);
            t.Source = "own";
            Coach.SetReference(t);
            OnInsights();
        }

        public string InsightReport()
        {
            if (Coach.History == null) return "Join a session to see insights.";
            string tyres = Tyres != null ? Tyres.Report() : "";
            if (Coach.Ref == null) return Coach.History.Laps.Count + " laps stored. Load a reference to compare corners." + tyres;
            return Coach.History.Report(Coach.RefId, Coach.Insights) + tyres;
        }

        static string Safe(string s)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length == 0 ? "_" : s;
        }

        public void Dispose() { _stop = true; if (_src != null) _src.Dispose(); }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run(args);
            if (args.Length > 0 && args[0] == "--test-g61") return SelfTest.TestG61(args);
            if (args.Length > 0 && args[0] == "--lmu-probe") return LmuReset.Cli(args);
            if (args.Length > 0 && args[0] == "--lmu-session") return LmuSession.Cli(args);
            if (args.Length > 0 && (args[0] == "--render-timing" || args[0] == "--render-lmu")) return TimingSample.Render(args);
            if (args.Length > 0 && args[0] == "--render-timing-page") return MainWindow.RenderTimingPage(args);
            if (args.Length > 0 && args[0] == "--mem-probe") return SimMemScan.Cli(args);
            if (args.Length > 0 && args[0] == "--evo-reset") { var er = new EvoReset(); er.Log = s => Console.WriteLine("log: " + s); Console.WriteLine(er.SetPoint()); return 0; }
            if (args.Length > 0 && args[0] == "--render") return SelfTest.RenderPng(args);
            if (args.Length > 0 && args[0] == "--sector-editor-check") return SectorEditorCheck.Run(args);
            if (args.Length > 0 && args[0] == "--live-check") return SelfTest.LiveCheck(args);
            if (args.Length > 1 && args[0] == "--group-check") return SelfTest.GroupCheck(args);
            if (args.Length > 2 && args[0] == "--render-real") return SelfTest.RenderReal(args);
            if (args.Length > 0 && args[0] == "--ibt-check") return SelfTest.IbtCheck(args);
            if (args.Length > 2 && args[0] == "--render-ui") return SelfTest.RenderUi(args);
            if (args.Length > 1 && args[0] == "--lmu-duckdb") return SelfTest.LmuDuckDbCheck(args);
            if (args.Length > 1 && args[0] == "--setup-check") return SelfTest.SetupCheck(args);
            if (args.Length > 0 && args[0] == "--setuplab") return SetupLabCli.Run(args);
            if (args.Length > 1 && args[0] == "--ac-tc")
            {
                SelfTest.Attach();
                var lap = AcTelemetry.Read(args[1], 5891);
                var t = lap.Trace;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} | {1} {2} | {3} | lap {4} | trace lap {5:0.000} s, max {6:0} km/h, min {7:0} km/h, gears {8}-{9}, brake max {10:0.00}",
                    lap.Player, lap.Track, lap.Layout, lap.Car, GhostInstaller.FormatLapTime(lap.LapTime), t.LapTime, t.V.Max() * 3.6, t.V.Min() * 3.6, t.Gear.Min(), t.Gear.Max(), t.Brake.Max()));
                var ctx = new SessionContext { Sim = Sims.Ac, TrackDir = Sims.Slug(lap.Track + " " + lap.Layout), CarPath = Sims.Slug(lap.Car), TrackLengthM = 5891 };
                var best = AcTelemetry.BestFor(ctx);
                Console.WriteLine("BestFor match: " + (best != null ? best.Trace.Label : "none"));
                var corners = CornerAnalyzer.Detect(t);
                Console.WriteLine("corners detected on it: " + corners.Count);
                return 0;
            }

            ITelemetrySource src;
            if (args.Length > 0 && args[0] == "--replay")
            {
                LapTrace r = args.Length > 1 && File.Exists(args[1])
                    ? LapTrace.FromCsv(File.ReadAllText(args[1]), 0, out _dummy) : ReplaySource.SyntheticReference();
                src = new ReplaySource(r, 50, 1.0);
            }
            else if (args.Length > 0 && args[0] == "--iracing-only") src = new LiveSource();
            else src = new AutoSimSource();     // iRacing as before, or LMU / AC when one of those is running

            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            Theme.Apply(app);
            var ctl = new Controller(Config.Load(), src);
            RenderGuard.Log = ctl.Log;
            if (Config.LoadNote != null) ctl.Log(Config.LoadNote);
            var auto = src as AutoSimSource;
            if (auto != null) { auto.Log = ctl.Log; auto.Enabled = ctl.Cfg.GameOn; }
            // last line of defence: log UI errors instead of closing the app
            app.DispatcherUnhandledException += (s, e) =>
            {
                ctl.Log("Unexpected error (app keeps running): " + e.Exception.GetType().Name + ": " + e.Exception.Message +
                        " at " + (e.Exception.StackTrace ?? "").Split('\n')[0].Trim());
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try { ctl.Log("Fatal error: " + e.ExceptionObject); } catch { }
            };
            var win = new MainWindow(ctl);
            if (args.Length > 0 && args[0] == "--replay")
            {
                ctl.Coach.SessionChanged += ctx =>
                {
                    if (ctl.Coach.Ref == null)
                    {
                        string info;
                        LapTrace r2 = args.Length > 1 && File.Exists(args[1]) ? LapTrace.FromCsv(File.ReadAllText(args[1]), 0, out info) : ReplaySource.SyntheticReference();
                        ctl.Coach.SetReference(r2);
                    }
                };
            }
            ctl.Start();
            app.Run(win);
            ctl.Dispose();
            return 0;
        }
        static string _dummy;
    }
}
