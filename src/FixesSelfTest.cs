// Selftest for: the pit limiter reminder around pit exit, corner verdicts that include the following straight,
// and sector timing (bests, optimal lap, clean / not clean sectors, learned sector lines).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GhostCoach
{
    public static class FixesSelfTest
    {
        static int _fails;
        static void Check(bool ok, string what) { if (!ok) { Console.WriteLine("FAIL: " + what); _fails++; } }

        public static int Run(string root)
        {
            _fails = 0;
            string old = Controller.TestDataRoot;
            Controller.TestDataRoot = root;
            Directory.CreateDirectory(root);
            try { Limiter(); Verdicts(); SectorsAc(); SectorsEvo(); SectorsIRacingLines(); SectorsCustom(); DeltaModes(); TouristLap(); LmuJitter(); RaceStartLap(root); Ams2(); LmuResetMaths(); ConfigSaves(root); MasterSwitch(); LmuSessionRoutes(); LmuSessionLaunch(); ThemeParses(); LmuBoardRules(); }
            finally { Controller.TestDataRoot = old; }
            Console.WriteLine("Fixes selftest: " + (_fails == 0 ? "ok" : _fails + " failures"));
            return _fails;
        }

        /// Overlay positions (and every other setting) survive restarts: a save never leaves config.json half written, a damaged
        /// config.json falls back to the save before it and is kept aside, and positions left of / above the main screen stay negative.
        static void ConfigSaves(string root)
        {
            string old = Config.TestDir, dir = Path.Combine(root, "config");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Config.TestDir = dir;
            try
            {
                string file = Path.Combine(dir, "config.json"), bak = file + ".bak";
                var c = Config.Load();
                Check(c.DeltaTextLeft == -1 && Config.LoadNote == null, "config: a first start loads the defaults quietly");
                c.DeltaTextLeft = -900; c.DeltaTextTop = -40; c.FuelLeft = -308; c.FuelTop = 1103;
                c.Save();
                Check(File.Exists(file) && !File.Exists(bak), "config: first save");
                c = Config.Load();
                Check(c.DeltaTextLeft == -900 && c.DeltaTextTop == -40 && c.FuelLeft == -308 && c.FuelTop == 1103 && Config.LoadNote == null,
                    "config: positions on a screen left of / above the main one come back");
                c.FuelLeft = -400; c.Save();
                Check(File.Exists(bak) && Config.Load().FuelLeft == -400, "config: the save before is kept as config.json.bak");
                string text = File.ReadAllText(file);
                File.WriteAllText(file, text.Substring(0, text.Length / 2));     // as if killed halfway through an old-style save
                c = Config.Load();
                Check(c.FuelLeft == -308 && c.DeltaTextLeft == -900 && Config.LoadNote != null && Config.LoadNote.Contains(".bak"),
                    "config: a half-written config.json falls back to the save before (" + Config.LoadNote + ")");
                Check(Directory.GetFiles(dir, "config.json.broken-*").Length == 1, "config: the damaged config.json is kept aside");
                File.WriteAllText(file, "");
                Check(Config.Load().FuelLeft == -308, "config: an empty config.json falls back too");
                File.WriteAllText(file, "{"); File.WriteAllText(bak, "{");
                c = Config.Load();
                Check(c.FuelLeft != -308 && Config.LoadNote != null, "config: both damaged gives the defaults, with a note");
                File.Delete(file); File.WriteAllText(bak, text);
                Check(Config.Load().FuelLeft != -400 && Config.LoadNote == null, "config: no config.json at all is a first start, not a damaged one");
                File.Delete(bak);
                Directory.CreateDirectory(Path.Combine(dir, "old"));
                File.WriteAllText(Path.Combine(dir, "old", "config.json"), text);
                c = Config.Load();
                Check(c.FuelLeft == -400 && Config.LoadNote != null && Config.LoadNote.Contains("now live in"), "config: the old config.json is taken over the first time");
                c.FuelLeft = -500; c.Save();
                Check(File.Exists(file) && Config.Load().FuelLeft == -500 && Config.LoadNote == null, "config: after that, its own config.json is used");
                c = Config.Load(); c.Save(); c.Save();
                Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "config: no temporary files left behind");
                c.SetGameOn(Sims.Lmu, false); c.Save();
                c = Config.Load();
                Check(!c.GameOn(Sims.Lmu) && c.GameOn(Sims.IRacing) && c.GameOn(Sims.AcEvo), "config: a game switched off stays off");
                c.SetGameOn(Sims.Lmu, true);
                Check(c.GameOn(Sims.Lmu) && c.GamesOff.Count == 0, "config: and back on");
            }
            catch (Exception ex) { Check(false, "config: " + ex.GetType().Name + ": " + ex.Message); }
            finally { Config.TestDir = old; }
        }

        /// A game switched off is never read: the source hands out "not connected" frames, and names a running game that's off.
        static void MasterSwitch()
        {
            using (var src = new AutoSimSource { Enabled = sim => false })
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                var f = src.Next();
                Check(f != null && !f.Connected && f.Sim == Sims.IRacing && t.ElapsedMilliseconds >= 200, "master switch: nothing is read from a game that's off (and it doesn't spin)");
                Check(src.OffRunning == Sims.RunningSims().FirstOrDefault(), "master switch: a running game that's off is named (" + (src.OffRunning ?? "none running") + ")");
            }
        }

        // LMU's menu bundle shapes (LMU 1.5): constants, the shared module's prefix and settings helper, and the named helpers.
        const string LmuMenuFixture = @"import { h as hooks, m as restServiceUrl, O as getSettings } from ""./main-Ab12.js"";
const navigationRestUrl = `/navigation/`;
const sessionsRestUrl = `${restServiceUrl}sessions/`;
const garageRestUrl = `${restServiceUrl}garage/`;
const raceRestUrl = `${restServiceUrl}race/`;
function getState(config = void 0) {
  return getJson(`${navigationRestUrl}state`, config);
}
function navToMainMenu() {
  return postJson(`${navigationRestUrl}action/NAV_TO_MAIN_MENU`, null);
}
function navBackToEvent() {
  return postJson(`${navigationRestUrl}action/NAV_BACK_TO_EVENT`, null);
}
function getSessionSetup() {
  return getJson(`${garageRestUrl}UIScreen/SessionSetup`).then(
    (sessionSetup) => sessionSetup && toSessionSetup(sessionSetup)
  );
}
function postCar(id2, customLivery) {
  const body2 = {
    id: id2,
    paintBlobID: customLivery == null ? void 0 : customLivery.paintBlobID,
    teamName: customLivery == null ? void 0 : customLivery.teamName,
    vehicleNumber: customLivery == null ? void 0 : customLivery.vehicleNumber
  };
  return postText(`${garageRestUrl}SetCurrentVehicle`, JSON.stringify(body2));
}
function getSessionSettings() {
  return getJson(`${sessionsRestUrl}`);
}
function postSessionSetting(sessionSetting, stepValue) {
  return postJsonAndGetJson(`${sessionsRestUrl}settings`, {
    sessionSetting,
    value: stepValue
  });
}
function requestPreset() {
  return __async(this, null, function* () {
    const response = yield postJson(
      `${sessionsRestUrl}SessionPresets/requestPreset`,
      null
    );
    return response.json();
  });
}
function applyPreset(preset) {
  return postJson(`${sessionsRestUrl}SessionPresets/applyPreset`, preset);
}
function getSessionAmounts() {
  return getJson(`${sessionsRestUrl}amount`);
}
function postSessionAmount(sessionType, amount) {
  return postJson(
    `${sessionsRestUrl}${sessionType.toLowerCase()}/sessions`,
    amount
  );
}
function getWeatherSettings() {
  return getJson(`${sessionsRestUrl}weather`);
}
function getAllVehicles() {
  return getJson(`${sessionsRestUrl}getAllVehicles`).then(
    toGameCars
  );
}
function postTrack(id2) {
  return postText(`${raceRestUrl}track`, id2);
}
function getGrid(saveJson) {
  return postJsonAndGetJson(
    `${sessionsRestUrl}Championship/getGrid`,
    saveJson
  );
}
function refreshSetups() {
  return postJson(`${garageRestUrl}refreshsetups`, null);
}
function generateSaveFileFromSessionPreset(preset) {
  const response = postJson(
    `${sessionsRestUrl}SaveLoad/generateSaveFileFromSessionPreset`,
    preset
  );
  return response.json();
}
function loadSaveFile(saveJson) {
  return postJson(`${sessionsRestUrl}SaveLoad/loadGame`, saveJson);
}
function getSessionGameState() {
  return __async(this, null, function* () {
    return yield getJson(`${sessionsRestUrl}GetGameState`);
  });
}
function exitGame() {
  new RaceOSProxyService().endSession();
  return postJson(`${navigationRestUrl}action/NAV_EXIT`, null);
}
";
        const string LmuSharedFixture = @"const restServiceUrl = ""/rest/"";
const optionsRestUrl = `${restServiceUrl}options/`;
function getSettings() {
  return getJson(`${optionsRestUrl}settings`);
}
export { restServiceUrl as m, getSettings as O, hooks as h };
";

        /// Timing overlays: LMU entry names and classes, brands, names, the relative gap across the start line, iRacing's
        /// session info, standings rows, and widget settings that survive a save.
        static void LmuBoardRules()
        {
            Check(LmuBoard.CarNumber("Team WRT 2026 #32:WEC") == "32" && LmuBoard.TeamName("Team WRT 2026 #32:WEC") == "Team WRT 2026", "LMU board: team and number from the entry name");
            Check(LmuBoard.CarNumber("Some #Team #1A:ELMS") == null && LmuBoard.CarNumber("Ferrari 296 GT3") == null && LmuBoard.TeamName("Ferrari 296 GT3") == null, "LMU board: no number, no guess");
            Check(LmuBoard.ClassLabel("GT3") == "LMGT3" && LmuBoard.ClassLabel("Hyper") == "HYPERCAR" && LmuBoard.ClassLabel("LMP2_ELMS") == "LMP2", "LMU board: class names");
            Check(TimingBoard.Brand("Hyper_Cadillac Hertz Team Jota") == "Cadillac" && TimingBoard.Brand("Oreca 07 Gibson") == "Oreca" && TimingBoard.Brand("Mercedes-AMG LMGT3") == "Mercedes-AMG"
                && TimingBoard.Brand("Corvette Z06 LMGT3.R") == "Corvette" && TimingBoard.Brand("Unknown car") == null && TimingBoard.Brand("Porsche 911 GT3 R (992)") == "Porsche", "Timing board: brands from the model name");
            Check(TimingBoard.WetnessLabel(0) == "Dry" && TimingBoard.WetnessLabel(0.3) == "Moderately wet" && TimingBoard.WetnessLabel(0.9) == "Extremely wet", "Timing board: wetness steps");
            Check(TimingBoard.LapTime(141.469) == "2:21.469" && TimingBoard.LapTime(0) == "" && TimingBoard.LapTime(141.469, 1) == "2:21.5", "Timing board: lap times");
            Check(TimingBoard.FormatName("Max Emilian Verstappen", "middleinitial") == "Max E. Verstappen" && TimingBoard.FormatName("Max Verstappen", "initiallast") == "M. Verstappen"
                && TimingBoard.FormatName("Max Verstappen", "lastinitial") == "Verstappen M." && TimingBoard.FormatName("Max Verstappen", "last") == "Verstappen"
                && TimingBoard.FormatName("Solo", "last") == "Solo", "Timing board: name formats");
            Check(TimingBoard.CountryCode("Germany") == "DE" && TimingBoard.CountryCode("United States") == "US" && TimingBoard.CountryCode("") == "", "Timing board: country codes");
            var b = new TimingBoard { TrackLen = 1000 };
            var me = new TimingCar { IsPlayer = true, LapDist = 980, EstLap = 100, Laps = 5 };
            var over = new TimingCar { LapDist = 20, Laps = 6 };       // just across the line, 40 m up the road
            var back = new TimingCar { LapDist = 900, Laps = 5 };
            b.Cars.Add(me); b.Cars.Add(over); b.Cars.Add(back); b.Player = me;
            Check(Math.Abs(b.RelGap(over) - 4.0) < 1e-9 && Math.Abs(b.RelGap(back) + 8.0) < 1e-9, "Timing board: relative gap wraps across the start line");
            Check(b.LapsApart(over) == 0 && b.LapsApart(new TimingCar { LapDist = 980, Laps = 6 }) == 1, "Timing board: laps apart on the road");
            var s = TimingSample.Board(Sims.Lmu);
            Check(s.Cars.Where(c => c.ClassLabel == "LMGT3").Select(c => c.ClassPlace).OrderBy(x => x).SequenceEqual(Enumerable.Range(1, 18)), "Timing board: class positions");
            Check(s.Cars.All(c => !double.IsNaN(c.Energy) && c.Energy > 0 && c.Energy <= 1), "Timing board: LMU sample has energy for every car");

            // iRacing session info: drivers, tyres, sessions and the track, with pace car and spectators left out
            const string yaml = "WeekendInfo:\n TrackDisplayName: Sample Park\n TrackID: 7\n TrackLength: 5.79 km\n WeekendOptions:\n  IncidentLimit: 17\n" +
                "SessionInfo:\n Sessions:\n - SessionNum: 0\n   SessionTime: 3600.0000 sec\n   SessionType: Practice\n   SessionTrackRubberState: moderately high usage\n" +
                "   ResultsPositions:\n   - Position: 1\n     CarIdx: 3\n - SessionNum: 1\n   SessionType: Race\n" +
                "DriverInfo:\n DriverCarIdx: 1\n DriverTires:\n - TireIndex: 0\n   TireCompoundType: \"Hard\"\n - TireIndex: 1\n   TireCompoundType: \"Wet\"\n" +
                " Drivers:\n - CarIdx: 0\n   UserName: Pace Car\n   CarIsPaceCar: 1\n - CarIdx: 1\n   UserName: Max Verstappen\n   TeamName: Max Verstappen\n   CarNumber: \"1\"\n" +
                "   CarScreenName: BMW M4 GT3\n   CarClassShortName: GT3\n   CarClassColor: 0xffda59\n   IRating: 5123\n   LicString: A 4.99\n   LicColor: 0x0153db\n" +
                "   FlairName: Netherlands\n - CarIdx: 2\n   UserName: Spectator Sam\n   IsSpectator: 1\n";
            var irt = new IRacingTiming();
            irt.OnYaml(yaml);
            var info = irt.Describe();
            Check(info == "Sample Park|5790|17|Hard,Wet|0:Practice,1:Race|1:Max Verstappen/1/GT3/BMW/NL/5123/A 4.99", "Timing board: iRacing session info parse (" + info + ")");

            // relative gaps from time into the lap: a car 100 m ahead in a slow part reads more seconds than 100 m on a straight
            {
                var rb = new TimingBoard { TrackLen = 1000 };
                var rme = new TimingCar { IsPlayer = true, LapDist = 100, EstLap = 100, TimeIntoLap = 20 };
                var slow = new TimingCar { LapDist = 200, EstLap = 100, TimeIntoLap = 35 };            // 15 s ahead on the clock
                var wrap = new TimingCar { LapDist = 950, EstLap = 110, TimeIntoLap = 104.5 };          // just behind, over the line
                var plain = new TimingCar { LapDist = 200, EstLap = 100 };                                // no time: by distance
                rb.Cars.Add(rme); rb.Cars.Add(slow); rb.Cars.Add(wrap); rb.Cars.Add(plain); rb.Player = rme;
                rme.TimeIntoLap = 20; plain.TimeIntoLap = double.NaN;
                Check(Math.Abs(rb.RelGap(slow) - 15) < 1e-6, "Timing board: relative uses time into the lap (" + rb.RelGap(slow) + ")");
                Check(Math.Abs(rb.RelGap(wrap) - (104.5 / 110 - 1.2) * 100) < 1e-6, "Timing board: relative wraps over the line (" + rb.RelGap(wrap) + ")");
                Check(Math.Abs(rb.RelGap(plain) - 10) < 1e-6, "Timing board: relative falls back to distance (" + rb.RelGap(plain) + ")");
                var map = new LapTrace { LengthM = 1000 };
                for (int k = 0; k <= LapTrace.N; k++) map.T[k] = 100.0 * k / LapTrace.N;
                TimingBoard.SetTimeMap(map);
                Check(TimingBoard.TimeMap(1010) == map && TimingBoard.TimeMap(1100) == null, "Timing board: reference time map only for the same track length");
                TimingBoard.SetTimeMap(null);
            }

            // standings rows: the top of the class, the cars around you, then more until the minimum
            var w = TimingWidget.Standings();
            w.TopInClass = 3; w.AroundPlayer = 2; w.MinInClass = 10;
            Check(string.Join(",", TimingStandingsView.PickRows(15, 30, w)) == "0,1,2,12,13,14,15,16,17,18", "Timing board: standings rows around you (" + string.Join(",", TimingStandingsView.PickRows(15, 30, w)) + ")");
            w.MinInClass = 1;
            Check(string.Join(",", TimingStandingsView.PickRows(1, 30, w)) == "0,1,2,3", "Timing board: standings rows near the top");

            // widget settings: a saved list missing newer columns gets them back, switched off, in the order saved
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            var tw = new TimingWidgets();
            tw.Relative.Columns.RemoveAll(c => c.Id == "energy");
            tw.Relative.Columns.Reverse();
            var back2 = ser.Deserialize<TimingWidgets>(ser.Serialize(tw));
            back2.Repair();
            Check(back2.Relative.Columns.Count == TimingWidget.RelativeColumns.Length && back2.Relative.Columns.Last().Id == "energy" && !back2.Relative.Columns.Last().On
                && back2.Relative.Columns[0].Id == tw.Relative.Columns[0].Id, "Timing board: widget settings survive a save and gain new columns");
        }

        static void ThemeParses()
        {
            try { var d = Theme.Parse(); Check(d.Contains(typeof(System.Windows.Controls.ComboBox)), "theme: drop-down lists are styled"); }
            catch (Exception e) { Check(false, "theme: the XAML parses: " + e.Message); }
        }

        /// The menu routes come out of LMU's helper shapes, and anything changed or doubled refuses instead of guessing.
        static void LmuSessionRoutes()
        {
            var r = LmuApiRoutes.Parse(LmuMenuFixture, 6397, LmuSharedFixture);
            Check(r.Resolve("GET", "/rest/sessions") == "http://127.0.0.1:6397/rest/sessions", "LMU session: the settings route comes from the shared prefix");
            Check(r.Resolve("POST", "/rest/sessions/practice/sessions") == "http://127.0.0.1:6397/rest/sessions/practice/sessions", "LMU session: the session amount route takes the session type");
            Check(r.Resolve("GET", "/rest/options/settings") == "http://127.0.0.1:6397/rest/options/settings", "LMU session: the settings helper from the shared module");
            Check(r.Resolve("GET", "/rest/race/track") == "http://127.0.0.1:6397/rest/race/track", "LMU session: the track catalog uses the selection's route");
            Check(r.Resolve("POST", "/navigation/action/NAV_TO_MAIN_MENU") == "http://127.0.0.1:6397/navigation/action/NAV_TO_MAIN_MENU", "LMU session: navigation routes");
            Check(r.Has("/navigation/action/NAV_EXIT") && r.Resolve("POST", "/navigation/action/NAV_EXIT") == "http://127.0.0.1:6397/navigation/action/NAV_EXIT", "LMU session: the menu's Quit route (for restarting without anti-cheat)");
            var noQuit = LmuApiRoutes.Parse(LmuMenuFixture.Replace("function exitGame()", "function exitGameLater()"), 6398, LmuSharedFixture);
            Check(!noQuit.Has("/navigation/action/NAV_EXIT") && noQuit.Has("/rest/sessions/SaveLoad/loadGame"), "LMU session: a menu without Quit still sets up sessions (restart is just unavailable)");
            Func<string, string, bool> refuses = (src, shared) => { try { LmuApiRoutes.Parse(src, 6397, shared); return false; } catch (LmuSessionRefused) { return true; } };
            Check(refuses(LmuMenuFixture.Replace("SessionPresets/applyPreset`, preset", "SessionPresets/applyPreset`, { preset }"), LmuSharedFixture), "LMU session: a changed payload refuses");
            Check(refuses(LmuMenuFixture + "function getSessionAmounts() { return getJson(`/x`); }", LmuSharedFixture), "LMU session: a doubled helper refuses");
            Check(refuses(LmuMenuFixture.Replace("function refreshSetups()", "function refreshSetupsNow()"), LmuSharedFixture), "LMU session: a missing helper refuses");
            Check(refuses(LmuMenuFixture, LmuSharedFixture.Replace("restServiceUrl as m", "restServiceUrl as q")), "LMU session: a changed shared binding refuses");
            Check(refuses(LmuMenuFixture.Replace("teamName: customLivery", "team: customLivery"), LmuSharedFixture), "LMU session: a changed car payload refuses");
            bool bad = false; try { r.Resolve("GET", "/rest/sessions/SessionPresets/applyPreset"); } catch (LmuSessionRefused) { bad = true; }
            Check(bad, "LMU session: a write route can't be read with GET");
            // the installed LMU, when there is one (read only)
            if (LmuReset.GameDir() != null)
            {
                try
                {
                    var live = LmuApiRoutes.LoadInstalled();
                    Check(live.Resolve("POST", "/rest/sessions/SaveLoad/loadGame").EndsWith("/rest/sessions/SaveLoad/loadGame"), "LMU session: the installed menu's routes");
                    Check(live.Has("/navigation/action/NAV_EXIT") && live.Resolve("POST", "/navigation/action/NAV_EXIT").EndsWith("/navigation/action/NAV_EXIT"), "LMU session: the installed menu's Quit route");
                }
                catch (LmuSessionRefused e) { Check(false, "LMU session: the installed menu: " + e.Message); }
            }
        }

        /// The launch preset asks for the AI count and passes only the player plus that many AI.
        static void LmuSessionLaunch()
        {
            Func<int, Dictionary<string, object>> setup = n => new Dictionary<string, object>
            {
                { "settings", new Dictionary<string, object> { { LmuSession.OpponentsKey, new Dictionary<string, object> { { "currentValue", n } } } } },
                { "selection", new Dictionary<string, object> { { "selectedCar", new Dictionary<string, object> { { "id", "ME" } } } } },
            };
            Func<Dictionary<string, object>> preset = () => new Dictionary<string, object>
            {
                { "Player", new Dictionary<string, object> { { "Game Options", new Dictionary<string, object> { { "Opponents", 9 }, { "Race Length", 0.0138888888888889m } } } } },
                { "Grid", new object[] { "A", "ME", "B", "C" } },
            };
            var p = preset();
            var two = LmuSession.LaunchPreset(p, setup(2));
            Check(LmuSession.Same(LmuSession.At(two, "Grid"), new object[] { "ME", "A", "B" }), "LMU session: the grid is the player plus the asked-for AI");
            Check(LmuSession.Same(LmuSession.At(LmuSession.At(two, "Player"), "Game Options"), new Dictionary<string, object> { { "Opponents", 2 }, { "Race Length", 0.0138888888888889 } }), "LMU session: Opponents set, other options kept");
            Check(LmuSession.Same(p, preset()), "LMU session: the preset read from LMU isn't changed");
            Check(((object[])LmuSession.At(LmuSession.LaunchPreset(preset(), setup(0)), "Grid")).Length == 0, "LMU session: no AI loads the player alone");
            var four = LmuSession.LaunchPreset(preset(), setup(4));
            Check(((object[])LmuSession.At(four, "Grid")).Length == 4 && LmuSession.Same(LmuSession.At(LmuSession.At(LmuSession.At(four, "Player"), "Game Options"), "Opponents"), 3), "LMU session: more AI than the grid has loads what there is");
            bool refused = false; var empty = preset(); empty["Grid"] = new object[] { "ME" };
            try { LmuSession.LaunchPreset(empty, setup(4)); } catch (LmuSessionRefused) { refused = true; }
            Check(refused, "LMU session: AI asked for and none there refuses");
            Func<string, string, string, bool, object> car = (id, tree, desc, owned) => new Dictionary<string, object> { { "id", id }, { "fullPathTree", tree }, { "desc", desc }, { "isOwned", owned } };
            var cars = new[] { car("ELMS51", "ELMS 2025, GT3, Ferrari", "AF Corse 2025 #51:ELMS", true), car("OLD", "WEC 2024, GT3, BMW", "WRT 2024 #31:LM", true), car("NEW", "ELMS 2026, GT3, Ferrari", "AF Corse 2026 #51:ELMS", true),
                car("ME", "WEC 2026, GT3, BMW", "WRT 2026 #32:LM", true), car("ME2", "WEC 2026, GT3, BMW", "WRT 2026 #32:WEC", true), car("M69", "WEC 2026, GT3, BMW", "WRT 2026 #69:LM", true),
                car("M69B", "WEC 2026, GT3, BMW", "WRT 2026 #69:Spa", true), car("HY", "WEC 2026, Hypercar, BMW", "WRT 2026 #20:LM", true), car("NO", "WEC 2026, GT3, Audi", "X 2026 #1:LM", false) };
            Check(string.Join(",", LmuSession.TopUp(new object[] { "Elms51" }, cars, new List<string> { "GT3" }, "ME")) == "Elms51,M69,NEW,OLD", "LMU session: a short grid is topped up, the player's season first, each car once");
            var sentOne = new Dictionary<string, object> { { "Grid", new object[] { "23_Unit9F" } }, { "Player", new Dictionary<string, object> { { "Laps", 5 } } } };
            var backOne = new Dictionary<string, object> { { "Grid", new object[] { "23_UNIT9F" } }, { "Player", new Dictionary<string, object> { { "Laps", 5.0 } } } };
            Check(LmuSession.PresetDifference(backOne, sentOne) == null, "LMU session: car ids given back in capitals are the same cars");
            backOne["Player"] = new Dictionary<string, object> { { "Laps", 6 } };
            Check(LmuSession.PresetDifference(backOne, sentOne) == "Player > Laps", "LMU session: a real difference is named");
            backOne["Grid"] = new object[] { "OTHER" };
            Check(LmuSession.PresetDifference(backOne, sentOne) == "Grid", "LMU session: another car in the grid is a difference");
            LmuSessionFiles();
            Check(LmuSession.Same(20, 20.0m) && !LmuSession.Same("20", 20) && !LmuSession.Same(new object[] { 1 }, new object[] { 1, 2 }), "LMU session: setups compare numbers by value");
        }

        /// The form works without LMU: lists, setup and plan survive a save; LMU's start screen is seen passed in a new log only.
        static void LmuSessionFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "GhostCoachLmu_" + DateTime.Now.Ticks), log = Path.Combine(dir, "Log");
            Directory.CreateDirectory(log);
            try
            {
                Check(LmuSessionStore.Load(dir) == null && LmuSessionStore.LoadPlan(dir) == null, "LMU session files: nothing remembered yet");
                Func<object, Dictionary<string, object>> cur = v => new Dictionary<string, object> { { "currentValue", v }, { "minValue", 0 } };
                var s = new LmuSessionState
                {
                    Read = new DateTime(2026, 12, 15, 20, 0, 0),
                    Cars = new object[] { new Dictionary<string, object> { { "id", "ME" }, { "desc", "Team #1" }, { "fullPathTree", "2026, GT3, BMW" }, { "isOwned", true }, { "big", "x" } } },
                    Tracks = new object[] { new Dictionary<string, object> { { "id", "SPA" }, { "owned", true }, { "displayProperties", new Dictionary<string, object> { { "name", "Spa" } } } } },
                    Setup = new Dictionary<string, object>
                    {
                        { "selection", new Dictionary<string, object> { { "selectedCar", new Dictionary<string, object> { { "id", "ME" } } }, { "trackInfo", new Dictionary<string, object> { { "id", "SPA" } } }, { "fullGrid", true }, { "classesSelection", new object[] { "GT3" } } } },
                        { "settings", new Dictionary<string, object> { { LmuSession.PracticeLength, cur(60) }, { LmuSession.StartKey, cur(754) }, { LmuSession.WeatherKey, cur(4) }, { LmuSession.OpponentsKey, cur(14) }, { LmuSession.StrengthKey, cur(97) } } },
                        { "amounts", new Dictionary<string, object> { { "PRACTICE", 1 }, { "RACE", 1 } } },
                    },
                };
                LmuSessionStore.Save(dir, s);
                var b = LmuSessionStore.Load(dir);
                Check(b != null && b.Remembered && b.Menu != null && LmuSession.Owned(b.Cars[0], "isOwned") && LmuSession.CarParts(b.Cars[0])[1] == "GT3", "LMU session files: the lists come back");
                var plan = LmuSession.PlanOf(s);
                Check(b != null && LmuSession.Changes(plan, b).Count == 0, "LMU session files: the setup comes back");
                plan.Opponents = 20; plan.StartTime = -3;
                LmuSessionStore.SavePlan(dir, plan);
                var p = LmuSessionStore.LoadPlan(dir);
                Check(p != null && string.Join(",", LmuSession.Changes(p, b)) == "start time,AI opponents", "LMU session files: the form comes back with what was changed");
                File.WriteAllText(Path.Combine(dir, "lmu_session_lists.json"), "{ broken");
                Check(LmuSessionStore.Load(dir) == null, "LMU session files: a damaged file counts as none");

                string home = "URL: https://raceos.gg/api/v1/subscription with status 404\n";
                File.WriteAllText(Path.Combine(log, "trace.txt"), "LogGUID={AAAA-1}\n" + home);
                File.WriteAllText(Path.Combine(log, "trace_1.txt"), "LogGUID={AAAA-1}\n" + home);
                var w = new LmuStartScreen(log);
                Check(!w.Passed(), "LMU start screen: the last run's log doesn't count");
                using (var open = new FileStream(Path.Combine(log, "trace_2.txt"), FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    var one = System.Text.Encoding.UTF8.GetBytes("LogGUID={BBBB-2}\nstarting\n"); open.Write(one, 0, one.Length); open.Flush();
                    Check(!w.Passed(), "LMU start screen: not passed while LMU is still showing it");
                    var two = System.Text.Encoding.UTF8.GetBytes(home); open.Write(two, 0, two.Length); open.Flush();
                    Check(w.Passed(), "LMU start screen: passed once the home page opens (log still open in LMU)");
                }
                File.Delete(Path.Combine(log, "trace_2.txt"));
                File.WriteAllText(Path.Combine(log, "trace.txt"), "LogGUID={BBBB-2}\n" + home);
                Check(w.Passed(), "LMU start screen: a replaced trace.txt counts too");
            }
            catch (Exception e) { Check(false, "LMU session files: " + e.Message); }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        /// The LMU reset moves the whole car as one rigid piece: offsets between bodies keep their length and turn with the car.
        static void LmuResetMaths()
        {
            Func<double, double[]> yaw = a => new[] { Math.Cos(a), 0, Math.Sin(a), 0, 1, 0, -Math.Sin(a), 0, Math.Cos(a) };
            var oldMat = yaw(0.3); var newMat = yaw(0.3 + Math.PI / 2);
            var oldPos = new[] { 100.0, 5, 200 }; var newPos = new[] { -50.0, 7, 30 };
            // a body 1.2 m to the side and 0.4 m down from the car, turned with it
            var off = new[] { 1.2, -0.4, 0.5 };
            var bodyPos = new double[3]; for (int r = 0; r < 3; r++) { bodyPos[r] = oldPos[r]; for (int c = 0; c < 3; c++) bodyPos[r] += oldMat[r * 3 + c] * off[c]; }
            var b = new LmuPoseReset.Body { Pos = bodyPos, Mat = oldMat, Vel = new[] { 0.0, 0, -20 }, Mom = new[] { 0.0, 0, 0 }, InvDiag = new[] { 1.0, 2, 3 } };
            var t = LmuPoseReset.Transform(b, oldPos, oldMat, newPos, newMat);
            var want = new double[3]; for (int r = 0; r < 3; r++) { want[r] = newPos[r]; for (int c = 0; c < 3; c++) want[r] += newMat[r * 3 + c] * off[c]; }
            Check(Enumerable.Range(0, 3).All(i => Math.Abs(t.Pos[i] - want[i]) < 1e-9), "LMU reset keeps a body's offset from the car");
            Check(Enumerable.Range(0, 9).All(i => Math.Abs(t.Mat[i] - newMat[i]) < 1e-9), "LMU reset turns a body with the car");
            Check(Math.Abs(Math.Sqrt(t.Vel.Sum(v => v * v)) - 20) < 1e-9, "LMU reset keeps speed magnitude when rotating velocity");
            // identity move changes nothing
            var same = LmuPoseReset.Transform(b, oldPos, oldMat, oldPos, oldMat);
            Check(Enumerable.Range(0, 3).All(i => Math.Abs(same.Pos[i] - bodyPos[i]) < 1e-12), "LMU reset with no move leaves the body alone");
            // a reflected or skewed orientation is refused
            bool refused = false;
            try { LmuPoseReset.RequireRotation(new[] { 1.0, 0, 0, 0, 1, 0, 0, 0, -1 }); } catch (LmuResetRefused) { refused = true; }
            Check(refused, "LMU reset refuses a reflected orientation");
            // wheel spin matches the road speed: 40 m/s on a 0.34 m wheel
            double rate; double[] mom;
            LmuPoseReset.WheelOmega(-40, 0.34, newMat, new[] { 1.0, 1, 1 }, out rate, out mom);
            Check(Math.Abs(rate + 40 / 0.34) < 1e-9, "LMU reset wheel rate from speed");
            // gear: 4th (ratio 5) at wheels turning -100 rad/s gives 500 rad/s engine, clutch in; standing in neutral idles with clutch out
            double om, cl;
            LmuPoseReset.GearTarget(4, 6, 5, new[] { -100.0, -100, -100, -100 }, 0, 80, 900, out om, out cl);
            Check(Math.Abs(om - 500) < 1e-9 && cl == 0, "LMU reset engine revs for the saved gear");
            LmuPoseReset.GearTarget(0, 6, 0, new double[4], 0, 80, 900, out om, out cl);
            Check(om == 80 && cl == 1, "LMU reset neutral idles");
            bool over = false;
            try { LmuPoseReset.GearTarget(1, 6, 12, new[] { -100.0, -100, -100, -100 }, 0, 80, 900, out om, out cl); } catch (LmuResetRefused) { over = true; }
            Check(over, "LMU reset refuses a gear that would over-rev");
            // GhostCoach refuses outright while EAC runs; with no LMU handle this only checks the call works
            Check(LmuPoseReset.AntiCheatProblem(null) == (LmuReset.AntiCheatRunning() ? LmuPoseReset.AntiCheatProblem(null) : null), "LMU anti-cheat check");
        }

        static bool Has(Reminders r, string key) { return r.Active.Any(x => x.Key == key); }

        static void Ams2()
        {
            // offsets worked out by hand from Reiza's SharedMemory.h v14 (4-byte alignment, bool = 1 byte)
            var want = new System.Collections.Generic.Dictionary<string, int>
            {
                { "mParticipantInfo", 28 }, { "mUnfilteredThrottle", 6428 }, { "mCarName", 6444 }, { "mTrackLocation", 6576 }, { "mTrackLength", 6704 },
                { "mNumSectors", 6708 }, { "mLapInvalidated", 6712 }, { "mBestLapTime", 6716 }, { "mCurrentTime", 6724 }, { "mEventTimeRemaining", 6740 },
                { "mPitMode", 6808 }, { "mCarFlags", 6816 }, { "mFuelLevel", 6840 }, { "mSpeed", 6848 }, { "mSteering", 6872 }, { "mGear", 6876 },
                { "mAntiLockActive", 6888 }, { "mBoostAmount", 6904 }, { "mTerrain", 7008 }, { "mTyreCarcassTemp", 7232 }, { "mTrackTemperature", 7296 },
                { "mRainDensity", 7300 }, { "mSequenceNumber", 7320 }, { "mAirPressure", 7372 }, { "mCurrentSector1Times", 7408 }, { "mLapsInvalidated", 9456 },
                { "mCarNames", 11056 }, { "mTranslatedTrackLocation", 19252 }, { "mTyreCompound", 19388 }, { "mSnowDensity", 20572 },
                { "mSessionDuration", 20576 }, { "mTyreTempLeft", 20584 }, { "mAntiLockSetting", 20660 }, { "mTractionControlSetting", 20664 },
                { "mClutchOverheated", 20684 }, { "mYellowFlagState", 20688 }, { "mLaunchStage", 20696 }
            };
            foreach (var kv in want)
            {
                int got = Sims.Off<Ams2Shared>(kv.Key);
                Check(got == kv.Value, "AMS2 offset " + kv.Key + " " + got + " (want " + kv.Value + ")");
            }
            Check(Sims.Size<Ams2Participant>() == 100 && Sims.Size<Ams2Shared>() == 20700, "AMS2 sizes " + Sims.Size<Ams2Participant>() + " / " + Sims.Size<Ams2Shared>());

            // decode a synthetic map
            var buf = new byte[Ams2Source.Size];
            var s = Sims.Get<Ams2Shared>(buf, 0);
            s.mVersion = 14; s.mGameState = 2; s.mSessionState = 1; s.mViewedParticipantIndex = 0; s.mNumParticipants = 1;
            s.mParticipantInfo[0].mName = Sims.Bytes("Test Driver", 64);
            s.mParticipantInfo[0].mCurrentLapDistance = 1000; s.mParticipantInfo[0].mCurrentSector = 1; s.mParticipantInfo[0].mLapsCompleted = 2;
            s.mParticipantInfo[0].mWorldPosition = new float[] { 10, 0, 20 };
            s.mCarName = Sims.Bytes("Formula Classic", 64); s.mTrackLocation = Sims.Bytes("Interlagos", 64); s.mTrackVariation = Sims.Bytes("GP", 64);
            s.mTrackLength = 4000; s.mNumSectors = 3; s.mCurrentTime = 30; s.mSpeed = 50; s.mThrottle = 1; s.mGear = 4;
            s.mFuelLevel = 0.5f; s.mFuelCapacity = 100; s.mCarFlags = 8; s.mAntiLockSetting = 3; s.mTractionControlSetting = -1;
            s.mTrackTemperature = 30; s.mAmbientTemperature = 20; s.mRainDensity = 0.6f; s.mSequenceNumber = 2;
            s.mTerrain = new uint[] { 7, 7, 7, 0 };
            s.mTyreTempLeft = new float[] { 80, 81, 82, 83 }; s.mTyreTempCenter = new float[] { 85, 85, 85, 85 }; s.mTyreTempRight = new float[] { 90, 91, 92, 93 };
            s.mTyreCarcassTemp = new float[] { 363.15f, 363.15f, 363.15f, 363.15f }; s.mAirPressure = new float[] { 26, 26, 26, 26 };
            Sims.Put(buf, 0, s);
            var st = new Ams2State();
            var f = Ams2Source.Decode(buf, st, 10);
            Check(f != null && f.Connected && f.OnTrack && f.Sim == Sims.Ams2, "AMS2 connected and on track");
            Check(Math.Abs(f.Pct - 0.25) < 1e-6 && f.Speed == 50 && f.Gear == 4 && Math.Abs(f.FuelLevel - 50) < 1e-6, "AMS2 pct / speed / gear / fuel");
            Check(f.PitLimiter && f.AbsSetting == 3 && double.IsNaN(f.TcSetting), "AMS2 limiter and aid levels");
            Check(f.Surface == 0 && f.SectorIndex == 1 && f.SectorCount == 3 && f.LapCompleted == 2, "AMS2 off track, sector, laps");
            Check(f.TyreO[0] == 80 && f.TyreI[0] == 90 && f.TyreI[1] == 81 && f.TyreO[1] == 91 && Math.Abs(f.TyreCarcass[0] - 90) < 0.01 && Math.Abs(f.TyrePress[0] - 179.26) < 0.1, "AMS2 tyres");
            Check(f.Cond.IsWet && f.Yaml != null && f.Yaml.Contains("Sim: ams2") && f.Yaml.Contains("Interlagos"), "AMS2 conditions and session info");
            var ctx = SessionContext.Parse(f.Yaml ?? "", f.SessionNum);
            Check(ctx.Sim == Sims.Ams2 && ctx.CarName == "Formula Classic" && Math.Abs(ctx.TrackLengthM - 4000) < 1, "AMS2 session names");
            Check(Ams2Source.Decode(buf, st, 10.01) == null, "AMS2: same sequence gives no frame");
            // a sector value equal to the count means the game counts from 1
            s.mSequenceNumber = 4; s.mParticipantInfo[0].mCurrentSector = 3; Sims.Put(buf, 0, s);
            var g = Ams2Source.Decode(buf, st, 11);
            Check(g.SectorIndex == 2, "AMS2 one-based sectors");
            s.mGameState = 0; s.mSequenceNumber = 6; Sims.Put(buf, 0, s);
            Check(!Ams2Source.Decode(buf, new Ams2State(), 1).Connected, "AMS2 exited = not connected");
            Check(Sims.HasAidLevels(Sims.Ams2) && SectorTimer.Supported(Sims.Ams2) && Sims.SimFromFolder("sim-ams2") == Sims.Ams2, "AMS2 feature switches");
        }

        static void Limiter()
        {
            var cfg = new Config { ReadOnly = true };
            var rem = new Reminders(cfg);
            var ctx = new SessionContext { Sim = Sims.IRacing, TrackDir = "testring", TrackLengthM = 4000, PitLimitKph = 60 };
            Func<string, bool> on = k => true;
            Func<double, double, bool, bool, int, Frame> F = (pct, kph, pit, lim, surf) =>
                new Frame { Connected = true, OnTrack = true, Pct = pct, Speed = kph / 3.6, OnPitRoad = pit, Surface = surf, EngineWarnings = lim ? 0x10 : 0 };

            // drive in: on track, then pit road with the limiter on (learns the pit entry at 0.60)
            rem.Process(F(0.55, 200, false, false, 3), ctx, null, on);
            rem.Process(F(0.60, 60, true, true, 3), ctx, null, on);
            Check(!Has(rem, "limiter"), "limiter on in the pit lane: no warning");
            // at the pit exit line: limiter switched off while the sim still says "pit lane", already speeding up
            rem.Process(F(0.64, 90, true, false, 3), ctx, null, on);
            Check(!Has(rem, "limiter"), "limiter switched off at the pit exit: no PIT LIMITER OFF");
            // out of the pit lane on the blend line, reported as "approaching pits" (iRacing / LMU)
            for (double p = 0.65; p < 0.80; p += 0.01)
            {
                rem.Process(F(p, 150, false, false, 2), ctx, null, on);
                Check(!Has(rem, "limiter-soon"), "no 'limiter on' reminder after leaving the pits (pct " + p.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            }
            Check(Math.Abs(rem.PitEntryPct - 0.60) < 0.001, "pit entry not re-learned on the pit exit (" + rem.PitEntryPct + ")");
            // next lap: really approaching the pit entry
            rem.Process(F(0.50, 250, false, false, 3), ctx, null, on);
            rem.Process(F(0.58, 200, false, false, 2), ctx, null, on);
            Check(Has(rem, "limiter-soon"), "reminder before the pit entry still works");
            // a new pit visit without the limiter: still warned
            rem.Process(F(0.60, 120, true, false, 3), ctx, null, on);
            Check(Has(rem, "limiter"), "limiter never switched on in the pit lane: PIT LIMITER OFF");
        }

        static void Verdicts()
        {
            var c = new Corner { Number = 4, Braked = true };
            CornerAnalyzer.Sev sev;
            // overdriven: 0.10 s faster through the corner, 0.25 s slower on the straight after it
            var x = new CornerResult { TimeLoss = -0.10, ZoneLoss = 0.15, ExitKph = -7, MinSpeedKph = 0, BrakeM = 0 };
            string v = CornerAnalyzer.Verdict(c, x, out sev);
            Console.WriteLine("  verdict, overdriven: " + v);
            Check(sev != CornerAnalyzer.Sev.Good && v.Contains("Lost 0.15") && !v.Contains("good") && v.Contains("exit"), "corner gain lost on the straight isn't called good");
            Check(CornerAnalyzer.Spoken(c, x).Length > 0, "spoken cue for an exit loss");
            // a real gain that holds down the straight
            var y = new CornerResult { TimeLoss = -0.10, ZoneLoss = -0.12, ExitKph = 2 };
            v = CornerAnalyzer.Verdict(c, y, out sev);
            Check(sev == CornerAnalyzer.Sev.Good && v.Contains("Gained 0.12"), "real gain still called good: " + v);
            // full-lap records (no live judge point) use the straight loss too
            var z = new CornerResult { TimeLoss = -0.05, StraightLoss = 0.20, ExitKph = -5 };
            v = CornerAnalyzer.Verdict(c, z, out sev);
            Check(sev != CornerAnalyzer.Sev.Good && v.Contains("Lost 0.15"), "stored lap verdict includes the straight: " + v);
        }

        /// The four lap-delta choices besides the reference: all-time / session optimal and best lap.
        static void DeltaModes()
        {
            var ctx = new SessionContext { Sim = Sims.Ac, CarPath = "modes car", TrackDir = "modes track", TrackLengthM = 4000 };
            var st = new SectorTimer();
            var d = new Driver { SimSectors = 3, Pct = 0.95 };
            DriveLap(st, ctx, d, 40, 40, 40);                 // partial
            DriveLap(st, ctx, d, 40, 40, 40);                 // 100 s: best lap, session best, all sectors best
            double worst = 0;
            DriveLap(st, ctx, d, 40, 40, 40, p =>
            {
                var x = st.State;
                foreach (var v in new[] { x.BestLapDelta, x.SessionBestLapDelta, x.SessionOptimalDelta })
                    worst = Math.Max(worst, double.IsNaN(v) ? 99 : Math.Abs(v));
            });
            Check(worst < 0.05, "same pace: best-lap, session best and session optimal deltas ~0 (worst " + worst.ToString("0.000", CultureInfo.InvariantCulture) + ")");
            double mid = double.NaN, end = double.NaN;
            DriveLap(st, ctx, d, 40, 30, 40, p =>
            {
                if (p > 0.5 && p < 0.51 && double.IsNaN(mid)) mid = st.State.BestLapDelta;
                if (p > 0.98 && double.IsNaN(end)) end = st.State.SessionBestLapDelta;
            });
            Check(mid > 3 && mid < 8 && Math.Abs(end - (1600 / 30.0 - 40)) < 0.3, "slower mid-lap: best-lap delta " + mid.ToString("0.00", CultureInfo.InvariantCulture) + ", session best at the end " + end.ToString("0.00", CultureInfo.InvariantCulture));
            // a new session: all-time best still there, session ones empty until a clean lap today
            var st2 = new SectorTimer();
            var d2 = new Driver { SimSectors = 3, Pct = 0.95 };
            DriveLap(st2, ctx, d2, 40, 40, 40);
            double allTime = double.NaN, sess = 0;
            DriveLap(st2, ctx, d2, 40, 40, 40, p => { if (p > 0.5 && p < 0.51) { allTime = st2.State.BestLapDelta; sess = st2.State.SessionBestLapDelta; } });
            Check(!double.IsNaN(allTime) && Math.Abs(allTime) < 0.05 && double.IsNaN(sess), "new session: all-time best delta works, session best empty at first");
        }

        /// Nürburgring tourist layout in AC EVO: starts in the pits, the game starts timing at Bridge-to-Gantry and stops at the
        /// end, then you're put back in the pits. The lap counts from the game's timer, pit lane or not.
        static void TouristLap()
        {
            var ctx = new SessionContext { Sim = Sims.AcEvo, CarPath = "tourist car", TrackDir = "nurburgring touristenfahrten", TrackDisplay = "Nurburgring", TrackConfig = "Touristenfahrten", TrackLengthM = 20000 };
            Check(ctx.TimedByGame && !new SessionContext { Sim = Sims.IRacing, TrackDir = "nurburgring combinedshortb" }.TimedByGame && !new SessionContext { Sim = Sims.AcEvo, TrackDir = "spa" }.TimedByGame, "Nurburgring layouts in AC / AC EVO are timed by the game");
            // iRacing's Nordschleife lines by distance from the start: the one past the gantry is left out, so 9 sectors, not thirds
            var nl = IRacingSectors.ForSession(ctx);
            Check(nl != null && nl.Length == 8 && Math.Abs(nl[0] - 0.102182 * 20638 / 20000) < 1e-4 && nl.All(x => x < 0.97),
                "tourist layout gets iRacing's Nordschleife sector lines: " + (nl == null ? "none" : string.Join(", ", nl.Select(x => x.ToString("0.000", CultureInfo.InvariantCulture)))));
            var gp = IRacingSectors.ForSession(new SessionContext { Sim = Sims.AcEvo, TrackDir = "nurburgring touristenfahrten", CarPath = "c", TrackLengthM = 19300 });
            Check(gp != null && gp.Length == 8, "AC EVO tourist (19.3 km): 9 sectors");
            Check(IRacingSectors.ForSession(new SessionContext { Sim = Sims.Ac, TrackDir = "ks nordschleife", CarPath = "c", TrackLengthM = 20800 }).Length == 9, "full Nordschleife: all 10 sectors");
            var st = new SectorTimer();
            double T = 1000;
            Func<int, double> run = speed =>
            {
                // in the pits at 98 %, out through the pit lane past 0, timing starts at 2 %, ends at 96 %
                double pct = 0.98, start = double.NaN, lap = double.NaN; bool timing = false;
                for (int i = 0; i < 200000; i++)
                {
                    pct += speed * 0.02 / 20000; T += 0.02;
                    if (pct >= 1) pct -= 1;
                    bool pit = pct > 0.9 || pct < 0.02;
                    var f = new Frame { Connected = true, OnTrack = true, Pct = pct, SessionTime = T, Speed = speed, Surface = 3, OnPitRoad = pit };
                    if (!timing && pct >= 0.02 && pct < 0.5) { timing = true; start = T; f.SimTimerStart = true; }
                    f.SimLapTime = timing ? T - start : 0;
                    st.Process(f, ctx);
                    if (timing && pct >= 0.96 && pct < 0.97) { lap = T - start; break; }
                }
                // put back in the pits
                T += 0.02;
                st.Process(new Frame { Connected = true, OnTrack = true, Pct = 0.985, SessionTime = T, Speed = 0, Surface = 3, OnPitRoad = true, SimLapTime = lap }, ctx);
                return lap;
            };
            double l1 = run(50);
            var s = st.State;
            Check(s.LastLapClean && Math.Abs(s.LastLap - l1) < 0.1, "tourist lap counted from the game's timer, pits before it don't spoil it: " + s.LastLap.ToString("0.00", CultureInfo.InvariantCulture) + " vs " + l1.ToString("0.00", CultureInfo.InvariantCulture));
            run(50);
            Check(Math.Abs(st.State.AllBestLap - l1) < 0.2, "tourist best lap kept");
        }

        /// Race lap 1 from a grid past the start line (LMU at Spa): the green flag starts the lap, so lap 1 is recorded
        /// (kept apart from the clean laps, never counted). A grid behind the line still starts lap 1 at the line.
        static void RaceStartLap(string root)
        {
            var coaches = new Dictionary<string, Coach>();
            Func<string, string, double, List<LapRecord>> race = (sim, dir, gridPct) =>
            {
                var coach = new Coach(Path.Combine(root, "racestart_" + sim));
                coaches[sim] = coach;
                coach.Log = x => { };
                var recs = new List<LapRecord>(); coach.LapCompleted += r => recs.Add(r);
                double L = 7000, v = 50, T = 100, pct = gridPct; int laps = 0;
                string yaml = Sims.Yaml(sim, dir, "Start Track", "", L, 2, "Race", "Race", 25, 15, "start car", "Start Car", "Me", 100);
                int pre = sim == Sims.Lmu ? 4 : sim == Sims.Ams2 ? 1 : 3, go = sim == Sims.Lmu ? 5 : sim == Sims.Ams2 ? 2 : 4;
                for (int i = 0; i < 150; i++, T += 0.02)     // on the grid, counting down
                    coach.Process(new Frame { Connected = true, OnTrack = true, Pct = pct, SessionTime = T, Surface = 3, SessionNum = 2, SessionState = pre, Yaml = i == 0 ? yaml : null });
                for (int i = 0; i < 400000 && laps < 3; i++, T += 0.02)
                {
                    pct += v * 0.02 / L;
                    if (pct >= 1) { pct -= 1; laps++; }
                    coach.Process(new Frame { Connected = true, OnTrack = true, Pct = pct, SessionTime = T, Speed = v, Thr = 1, Surface = 3, SessionNum = 2, SessionState = go, LapCompleted = laps });
                }
                return recs;
            };
            // LMU, grid 3 % past the line: lap 1 runs from the green to the line, 97 % of a lap
            var lmu = race(Sims.Lmu, "start track", 0.03);
            double l1 = 0.97 * 7000 / 50;
            Check(lmu.Count >= 2 && !lmu[0].Valid && Math.Abs(lmu[0].LapTime - l1) < 0.2 && lmu[0].Reason.Contains("race start") && lmu[1].Valid,
                  "LMU race lap 1 from a grid past the line is recorded from the green, not counted: " + string.Join(", ", lmu.Select(r => r.LapTime.ToString("0.00", CultureInfo.InvariantCulture) + (r.Valid ? "" : " x"))));
            string hdir = coaches[Sims.Lmu].History != null ? coaches[Sims.Lmu].History.Dir : root;
            Check(Directory.Exists(Path.Combine(hdir, "startlaps")) && Directory.GetFiles(Path.Combine(hdir, "startlaps"), "*.csv").Length == 1,
                  "race start lap saved for the Telemetry page");
            // (laps are named by the second they finish, so this fast test's clean laps share one file: look for lap 1's time)
            Check(Directory.GetFiles(Path.Combine(hdir, "laps"), "*.csv").All(f => Math.Abs(double.Parse(File.ReadLines(f).First().Split(',')[2], CultureInfo.InvariantCulture) - lmu[0].LapTime) > 1)
                  && coaches[Sims.Lmu].Ref != null && Math.Abs(coaches[Sims.Lmu].Ref.LapTime - 140) < 0.2, "race start lap kept out of the clean laps and the reference");
            // AMS2 too
            var ams = race(Sims.Ams2, "start track", 0.03);
            Check(ams.Count >= 2 && !ams[0].Valid && Math.Abs(ams[0].LapTime - l1) < 0.2, "AMS2 race lap 1 recorded from the green");
            // iRacing grid behind the line: lap 1 starts at the line as before (no extra short lap)
            var ir = race(Sims.IRacing, "behind track", 0.98);
            Check(ir.Count >= 2 && ir.All(r => Math.Abs(r.LapTime - 140) < 0.2) && ir.All(r => r.Valid), "grid behind the line: lap 1 starts at the line and counts as before: " +
                  string.Join(", ", ir.Select(r => r.LapTime.ToString("0.00", CultureInfo.InvariantCulture) + (r.Valid ? "" : " x " + r.Reason))));
        }

        /// LMU's lap position comes from 5 Hz scoring with estimates in between, so it snaps forward 30-80 m now and then.
        /// That isn't a reset: the lap and its sectors still count. A real tow (hundreds of metres) still spoils the lap.
        static void LmuJitter()
        {
            var ctx = new SessionContext { Sim = Sims.Lmu, CarPath = "jitter car", TrackDir = "jitter track", TrackLengthM = 7000 };
            var st = new SectorTimer();
            double T = 500, pos = 0.9 * 7000, lag = 0;
            Action<double, double> lap = (v, tow) =>
            {
                bool towed = false;
                double startPct = pos / 7000;
                while (true)
                {
                    double prev = pos;
                    pos += v * 0.01; T += 0.01;
                    // the estimate falls behind by up to 70 m, then snaps to the real position
                    lag += v * 0.01 * 0.25; if (lag > 70) lag = 0;
                    if (tow > 0 && !towed && pos > 3500) { pos += tow; towed = true; }
                    double p = ((pos - lag) / 7000) % 1.0;
                    var f = new Frame { Connected = true, OnTrack = true, Pct = Math.Max(0, p), SessionTime = T, Speed = v, Surface = 3, SectorCount = 3 };
                    f.SectorIndex = p < 0.3 ? 0 : p < 0.7 ? 1 : 2;
                    st.Process(f, ctx);
                    if (pos >= 7000) { pos -= 7000; break; }
                }
            };
            // (a lap's crossing is seen on the first frame of the next call)
            lap(50, 0);          // partial
            lap(50, 0);          // 140 s
            lap(50, 0);
            var s = st.State;
            Check(s.LastLapClean && Math.Abs(s.LastLap - 140) < 1.5 && s.LastKind.All(k => k == 3), "LMU: position snaps don't spoil the lap (" + s.LastLap.ToString("0.00", CultureInfo.InvariantCulture) + " s, clean " + s.LastLapClean + ")");
            lap(40, 600);        // towed 600 m, at 40 m/s: it would be about 160 s if it were counted
            lap(50, 0);
            Check(Math.Abs(st.State.LastLap - 140) < 1.5, "LMU: a 600 m tow still spoils the lap (last lap " + st.State.LastLap.ToString("0.00", CultureInfo.InvariantCulture) + ")");
        }

        /// Drives laps at constant speeds per part of the lap and feeds the timer like a sim would.
        class Driver
        {
            public double Pct = 0.9, T = 100, Len = 4000;
            public int SimSectors;            // 0 = the sim reports none (AC EVO)
            public double[] SimLines = { 0.3, 0.7 };
            public int Incidents, Wet;
            public Frame Step(double mps, double dt)
            {
                Pct += mps * dt / Len; T += dt;
                if (Pct >= 1) Pct -= 1;
                var f = new Frame { Connected = true, OnTrack = true, Pct = Pct, SessionTime = T, Speed = mps, Surface = 3, Incidents = Incidents };
                f.Cond.WetnessPct = Wet;
                if (SimSectors > 0) { f.SectorCount = 3; f.SectorIndex = Pct < SimLines[0] ? 0 : Pct < SimLines[1] ? 1 : 2; }
                return f;
            }
        }

        static void DriveLap(SectorTimer st, SessionContext ctx, Driver d, double v1, double v2, double v3, Action<double> hook = null)
        {
            // from wherever the car is, until it crosses the start/finish line
            while (true)
            {
                double prev = d.Pct;
                double v = d.Pct < 0.3 ? v1 : d.Pct < 0.7 ? v2 : v3;
                var f = d.Step(v, 0.02);
                if (hook != null) hook(d.Pct);
                f.Incidents = d.Incidents;
                st.Process(f, ctx);
                if (d.Pct < prev) break;
            }
        }

        static void SectorsAc()
        {
            var ctx = new SessionContext { Sim = Sims.Ac, CarPath = "test car", TrackDir = "test track", TrackLengthM = 4000 };
            var st = new SectorTimer();
            var d = new Driver { SimSectors = 3 };
            // joined at 90 %: the partial lap isn't timed; then a lap at 40 m/s = 30 / 40 / 30 s
            DriveLap(st, ctx, d, 40, 40, 40);
            Check(double.IsNaN(st.State.LastLap), "partial first lap isn't timed");
            DriveLap(st, ctx, d, 40, 40, 40);
            var s = st.State;
            Check(Math.Abs(s.LastLap - 100) < 0.05, "lap time " + s.LastLap);
            Check(Math.Abs(s.Last[0] - 30) < 0.05 && Math.Abs(s.Last[1] - 40) < 0.05 && Math.Abs(s.Last[2] - 30) < 0.05,
                "sectors from the sim's lines: " + string.Join(", ", s.Last.Select(x => x.ToString("0.000", CultureInfo.InvariantCulture))));
            Check(s.LastKind.All(k => k == 3), "first clean lap: every sector an all-time best");
            // slower S2, faster S3
            DriveLap(st, ctx, d, 40, 35, 45);   // 30 + 45.71 + 26.67 = 102.4 s
            s = st.State;
            Check(s.LastKind[0] == 1 && s.LastKind[1] == 1 && s.LastKind[2] == 3, "kinds: same S1 = slower, S2 slower, S3 best (" + string.Join(",", s.LastKind) + ")");
            Check(Math.Abs(s.Optimal - (30 + 40 + 1200 / 45.0)) < 0.1, "optimal lap = best sectors added: " + s.Optimal);
            Check(Math.Abs(s.AllBestLap - 100) < 0.05, "best lap stays the 100 s lap (" + s.AllBestLap + ")");
            Check(Math.Abs(s.DeltaToBestLap(1, s.Last[1]) - (1600 / 35.0 - 40)) < 0.05, "S2 delta to the best lap's split");
            // track limits in S1: that sector isn't clean, the lap doesn't count
            bool hit = false;
            DriveLap(st, ctx, d, 45, 40, 40, p => { if (!hit && p > 0.1 && p < 0.2) { d.Incidents++; hit = true; } });
            s = st.State;
            Check(s.LastKind[0] == 0 && !s.LastLapClean && Math.Abs(s.AllBest[0] - 30) < 0.05, "incident: S1 not clean and not a best");
            // saved and loaded back: a new timer (new session) knows the bests and the learned lines
            var st2 = new SectorTimer();
            var d2 = new Driver { SimSectors = 3, Pct = 0.95 };
            DriveLap(st2, ctx, d2, 40, 40, 40);
            s = st2.State;
            Check(Math.Abs(s.AllBestLap - 100) < 0.05 && Math.Abs(s.Optimal - (70 + 1200 / 45.0)) < 0.1, "all-time bests saved per car/track");
            // reset
            st2.ResetBests();
            Check(double.IsNaN(st2.State.AllBestLap) && double.IsNaN(st2.State.Optimal), "reset sector bests");
        }

        /// Your own sector lines (sector editor): saved per game and track, used instead of the sim's, with their own bests; reset goes back.
        static void SectorsCustom()
        {
            var c = CustomSectors.Clean(new[] { 0.7, 0.3, 0.3015, 1.2, -0.1, 0.0 });
            Check(c != null && c.Length == 2 && c[0] == 0.3 && c[1] == 0.7, "custom lines: sorted, merged, inside the lap");
            Check(CustomSectors.Clean(new double[0]) == null, "custom lines: none left is null");
            var ctx = new SessionContext { Sim = Sims.Ac, CarPath = "custom car", TrackDir = "custom track", TrackLengthM = 4000 };
            CustomSectors.Reset(ctx);
            Check(CustomSectors.Get(ctx) == null, "no custom lines at first");
            CustomSectors.Save(ctx, new[] { 0.5 });
            var g = CustomSectors.Get(ctx);
            Check(g != null && g.Length == 1 && Math.Abs(g[0] - 0.5) < 1e-9 && File.Exists(CustomSectors.FileFor(ctx)) && CustomSectors.FileFor(ctx).Contains("sim-ac-custom track"),
                "custom lines saved per game and track: " + CustomSectors.FileFor(ctx));
            Check(CustomSectors.Get(new SessionContext { Sim = Sims.Lmu, CarPath = "x", TrackDir = "custom track" }) == null, "custom lines are per game");
            var st = new SectorTimer();
            var d = new Driver { SimSectors = 3, Pct = 0.95 };
            DriveLap(st, ctx, d, 40, 40, 40);
            DriveLap(st, ctx, d, 40, 40, 40);
            var s = st.State;
            Check(s.Custom && !s.IRacingLines && s.Count == 2 && s.Last.Length == 2 && Math.Abs(s.Last[0] - 50) < 0.05 && Math.Abs(s.Last[1] - 50) < 0.05,
                "timed on your own line at 50 %: " + string.Join(", ", s.Last.Select(x => x.ToString("0.00", CultureInfo.InvariantCulture))));
            Check(Math.Abs(s.Optimal - 100) < 0.1, "optimal lap with your own lines");
            // back to the default: the sim's 3 sectors, and your own lines' bests kept apart
            CustomSectors.Reset(ctx);
            st.Reload();
            DriveLap(st, ctx, d, 40, 40, 40);
            DriveLap(st, ctx, d, 40, 40, 40);
            s = st.State;
            Check(!s.Custom && s.Count == 3 && Math.Abs(s.Last[0] - 30) < 0.05, "reset to default: the game's 3 sectors again");
            string hist = ctx.ComboDir(Controller.DataRoot, "history");
            Check(File.Exists(Path.Combine(hist, "sectors_custom.json")) && File.Exists(Path.Combine(hist, "sectors.json")), "own lines keep their own sector bests");
            string src;
            var def = SectorTimer.DefaultLines(ctx, out src);
            Check(def != null && def.Length == 2 && Math.Abs(def[0] - 0.3) < 0.01 && src.Contains("own 3 sectors"), "default lines: the game's own, learned: " + src);
            var evo = SectorTimer.DefaultLines(new SessionContext { Sim = Sims.AcEvo, CarPath = "c", TrackDir = "nowhere" }, out src);
            Check(evo != null && evo.Length == 2 && src.Contains("equal"), "AC EVO default: equal thirds");
        }

        static void SectorsEvo()
        {
            var ctx = new SessionContext { Sim = Sims.AcEvo, CarPath = "evo car", TrackDir = "evo track", TrackLengthM = 3000 };
            var st = new SectorTimer();
            var d = new Driver { SimSectors = 0, Len = 3000 };
            DriveLap(st, ctx, d, 30, 30, 30);
            DriveLap(st, ctx, d, 30, 30, 30);
            var s = st.State;
            Check(s.Equal && s.Count == 3 && s.Last.All(x => Math.Abs(x - 100.0 / 3) < 0.05), "AC EVO: three equal sectors " + string.Join(", ", s.Last));
        }

        /// iRacing's sector lines in the other sims, wet / dry bests, and the live delta to the optimal lap.
        static void SectorsIRacingLines()
        {
            // session info parsing
            string yaml = "WeekendInfo:\n TrackName: spa 2024 up\n TrackLength: 6.9293 km\nSplitTimeInfo:\n Sectors:\n - SectorNum: 0\n   SectorStartPct: 0.000000\n" +
                          " - SectorNum: 1\n   SectorStartPct: 0.313076\n - SectorNum: 2\n   SectorStartPct: 0.522864\n - SectorNum: 3\n   SectorStartPct: 0.723114\n\nCarSetup:\n x: 1\n";
            var sp = IRacingSectors.Parse(yaml);
            Check(sp != null && sp.Length == 3 && Math.Abs(sp[0] - 0.313076) < 1e-6 && Math.Abs(sp[2] - 0.723114) < 1e-6, "iRacing SplitTimeInfo parsed");
            var irc = SessionContext.Parse(yaml, 0);
            Check(irc.SectorStarts != null && irc.SectorStarts.Length == 3, "iRacing session knows its sector lines");

            // AC / AC EVO / AMS2 at Spa get iRacing's 4 sectors; LMU keeps its own
            Func<string, string, double[]> lines = (sim, dir) => IRacingSectors.ForSession(new SessionContext { Sim = sim, TrackDir = dir, CarPath = "c" });
            Check(lines(Sims.Ac, "spa") != null && lines(Sims.Ac, "spa").Length == 3, "AC Spa: iRacing's 4 sectors");
            Check(lines(Sims.AcEvo, "spa francorchamps") != null && lines(Sims.Ams2, "spa francorchamps") != null, "AC EVO / AMS2 Spa: iRacing's sectors");
            Check(lines(Sims.Ac, "ks monza66 junior") == null && lines(Sims.Lmu, "monza") == null && lines(Sims.Ac, "test track") == null, "other layouts, LMU and unknown tracks keep their own");
            var suz = lines(Sims.Ams2, "suzuka grand prix");
            Check(suz != null && suz.Length == 5, "AMS2 Suzuka: iRacing's 6 sectors");

            // timing at Spa in AC: 4 sectors at iRacing's lines, even though the sim reports 3 of its own
            var ctx = new SessionContext { Sim = Sims.Ac, CarPath = "delta car", TrackDir = "spa", TrackLengthM = 4000 };
            var st = new SectorTimer();
            var d = new Driver { SimSectors = 3, Pct = 0.95 };
            DriveLap(st, ctx, d, 40, 40, 40);                 // partial lap
            Check(double.IsNaN(st.State.OptimalDelta), "no optimal delta without bests");
            DriveLap(st, ctx, d, 40, 40, 40);                 // 100 s, all sectors bests
            var s = st.State;
            Check(s.Count == 4 && s.IRacingLines && Math.Abs(s.Last[0] - 0.313076 * 100) < 0.05 && Math.Abs(s.Last[3] - (1 - 0.723114) * 100) < 0.05,
                "AC at Spa timed on iRacing's 4 sectors: " + string.Join(", ", s.Last.Select(x => x.ToString("0.00", CultureInfo.InvariantCulture))));

            // the same pace again: the live optimal delta stays near zero all lap
            double worst = 0;
            DriveLap(st, ctx, d, 40, 40, 40, p => { var od = st.State.OptimalDelta; if (!double.IsNaN(od)) worst = Math.Max(worst, Math.Abs(od)); });
            Check(worst < 0.05, "optimal delta ~0 at the same pace (worst " + worst.ToString("0.000", CultureInfo.InvariantCulture) + ")");
            // slower in the middle of the lap (30-70 %): the delta grows there, and it's +13.3 s by the end
            double mid = double.NaN, late = double.NaN;
            DriveLap(st, ctx, d, 40, 30, 40, p =>
            {
                if (p > 0.5 && p < 0.51 && double.IsNaN(mid)) mid = st.State.OptimalDelta;
                if (p > 0.98 && double.IsNaN(late)) late = st.State.OptimalDelta;
            });
            Check(mid > 3 && mid < 8 && Math.Abs(late - 1600 / 30.0 + 40) < 0.3, "optimal delta mid-lap " + mid.ToString("0.00", CultureInfo.InvariantCulture) + ", end " + late.ToString("0.00", CultureInfo.InvariantCulture));

            // wet track: separate bests (none yet), switched at the next lap
            d.Wet = 60;
            DriveLap(st, ctx, d, 40, 40, 40);
            s = st.State;
            Check(s.Wet && double.IsNaN(s.Optimal) && double.IsNaN(s.OptimalDelta), "wet: own bests, empty at first");
            d.Wet = 0;
            DriveLap(st, ctx, d, 40, 40, 40);
            Check(!st.State.Wet && Math.Abs(st.State.Optimal - 100) < 0.1, "dry again: dry bests back (" + st.State.Optimal + ")");

            // hotkey text
            uint mods, vk;
            Check(HotkeyText.Parse("Ctrl+Shift+D", out mods, out vk) && mods == 6 && vk == 0x44 && !HotkeyText.Parse("Ctrl+", out mods, out vk), "hotkey text");
        }
    }
}
