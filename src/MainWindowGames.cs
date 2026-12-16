// Games are kept apart in the main window: a game picker at the top, and every settings page shows (and saves) the
// settings of the picked game only (Config.PerGame). The first tab is named after the game:
// its own tools, then its settings.
// The picker follows the sim you're driving; another game can be picked when you're not in the car.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GhostCoach
{
    public partial class MainWindow
    {
        TabItem _telemetryTab, _logTab;
        readonly WrapPanel _gamePicker = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        readonly TextBlock _gameNote = new TextBlock { FontSize = 12, Margin = new Thickness(0, -4, 0, 8), TextWrapping = TextWrapping.Wrap };

        string Game { get { return _cfg.LayoutSim ?? Sims.IRacing; } }

        /// (Re)builds every page for the picked game. Shared elements are taken out of the old pages first.
        bool _buildingTabs;

        void BuildTabs()
        {
            foreach (var e in new FrameworkElement[] { _report, _token }) Detach(e);
            string selected = null;
            var cur = _tabs.SelectedItem as TabItem;
            if (cur != null && cur.Header is TextBlock) selected = ((TextBlock)cur.Header).Text;
            // the game's own tab is named after the game: keep it open when switching games
            if (selected != null && Sims.All.Any(x => Sims.Page(x) == selected)) selected = Sims.Page(Game);
            _buildingTabs = true;
            try
            {
                _tabs.Items.Clear();
                _tiles.Clear();
                string g = Game;
                // the game's own page (its tools and settings) sits at the top of the sidebar
                var pages = new List<Func<TabItem>>
                {
                    () => Tab(Sims.Page(g), Page(BuildGamePage(g))),
                    () => Tab("Coach", Page(BuildCoachPage())),
                    () => _telemetryTab,
                    () => Tab("Reference", Page(BuildReferencePage())),
                    () => Sims.HasIbt(g) ? Tab("Setup", Page(BuildSetupPage())) : Tab("Setup", Page(BuildSetupLabCard())),     // other sims: the setup builder only
                    () => Tab("Laps", Page(BuildLapsPage())),
                    () => Tab("Fuel", Page(BuildFuelPage())),
                    () => Tab("Reminders", Page(BuildRemindersPage())),
                    () => Tab("Sessions", Page(BuildSessionsPage())),
                    () => Tab("Overlays", Page(BuildOverlaysPage())),     // relative, standings and weather (MainWindowTimingOverlays.cs)
                    () => _logTab,
                };
                foreach (var make in pages)
                {
                    // one page failing to build must not leave the window without tabs
                    TabItem t;
                    try { t = make(); }
                    catch (Exception ex) { _ctl.Log("Couldn't build a page: " + ex.GetType().Name + ": " + ex.Message); continue; }
                    if (t != null) _tabs.Items.Add(t);
                }
            }
            finally { _buildingTabs = false; }
            // nothing picked yet (the window just opened): start on Coach, not on the game's page at the top
            var again = TabNamed(selected) ?? TabNamed("Coach");
            if (_tabs.Items.Count > 0) _tabs.SelectedItem = again ?? _tabs.Items[0];
            RefreshGamePicker();
            ShowReport(_ctl.InsightReport());
            UpdateFuel(); UpdateOverlays();
            if (_g61Status != null) ShowG61Status();
        }

        /// The sidebar tab with this name, or null.
        internal TabItem TabNamed(string name)
        {
            if (name == null) return null;
            return _tabs.Items.Cast<TabItem>().FirstOrDefault(t => t.Header is TextBlock && ((TextBlock)t.Header).Text == name);
        }

        static void Detach(FrameworkElement e)
        {
            var p = e.Parent;
            if (p is Panel) ((Panel)p).Children.Remove(e);
            else if (p is Decorator) ((Decorator)p).Child = null;
            else if (p is ContentControl) ((ContentControl)p).Content = null;
        }

        /// The row of game buttons at the top of the window.
        UIElement BuildGamePicker()
        {
            var sp = new StackPanel();
            sp.Children.Add(_gamePicker);
            sp.Children.Add(_gameNote);
            return sp;
        }

        void RefreshGamePicker()
        {
            _gamePicker.Children.Clear();
            _gamePicker.Children.Add(new TextBlock { Text = "Game", Foreground = DimB, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            foreach (var sim in Sims.All)
            {
                string s = sim;
                var b = Btn(Sims.Name(s) + (_cfg.GameOn(s) ? "" : "  (off)"), () => PickGame(s), s == Game);
                b.Margin = new Thickness(0, 0, 6, 0);
                if (s != Game) b.Opacity = _cfg.GameOn(s) ? 0.75 : 0.45;
                _gamePicker.Children.Add(b);
            }
            // the master switch for the picked game
            string g = Game;
            var on = new CheckBox { Content = "GhostCoach on in " + Sims.Short(g), IsChecked = _cfg.GameOn(g), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
                ToolTip = "Off: GhostCoach leaves " + Sims.Name(g) + " alone. No telemetry is read, so no overlays, coaching, sounds or reminders, and its reset keys aren't taken." };
            on.Checked += (o, e) => SetGameOn(g, true);
            on.Unchecked += (o, e) => SetGameOn(g, false);
            _gamePicker.Children.Add(on);
            var ctx = _ctl.Coach.Ctx;
            bool live = _ctl.InCar && ctx != null;
            _gameNote.Text = !_cfg.GameOn(g)
                ? "GhostCoach is switched off for " + Sims.Name(g) + ": it doesn't read the game, so no overlays, coaching, sounds or reminders, and its reset keys stay free." +
                  (g == Sims.Ac ? " (The GhostCoach Active Reset app inside AC is part of AC and keeps working.)" : "") + " Settings below can still be changed."
                : "Every page below shows and saves the settings for " + Sims.Name(g) + " only." +
                  (live && ctx.Sim != g ? "  You're driving " + ctx.SimName + ", which uses its own settings." : "");
            _gameNote.Foreground = _cfg.GameOn(g) ? DimB : WarnB;
        }

        void SetGameOn(string sim, bool on)
        {
            if (_cfg.GameOn(sim) == on) return;
            _cfg.SetGameOn(sim, on);
            _cfg.Save();
            _ctl.Log("GhostCoach switched " + (on ? "on" : "off") + " for " + Sims.Name(sim) + ".");
            // the switch rebuilds the row it sits in: after this click has finished
            Dispatcher.BeginInvoke(new Action(() => { RefreshGamePicker(); UpdateOverlays(); }));
        }

        void PickGame(string sim)
        {
            if (sim == Game) return;
            var ctx = _ctl.Coach.Ctx;
            if (_ctl.InCar && ctx != null && ctx.Sim != sim)
            {
                _gameNote.Text = "You're in the car in " + ctx.SimName + ": its settings stay loaded while you drive. Pick another game once you're out of the car.";
                _gameNote.Foreground = WarnB;
                return;
            }
            if (_cfg.SwitchLayout(sim)) { ApplyLayout(Sims.Name(sim)); BuildTabs(); }
        }

        // ---------------- the game's own tab ----------------
        UIElement[] BuildGamePage(string g)
        {
            var list = new List<UIElement>();
            var what = Card(Sims.Name(g), "What GhostCoach does in " + Sims.Name(g) + ".");
            foreach (var line in GameFeatures(g)) Body(what).Children.Add(Bullet(line));
            list.Add(what);
            if (g == Sims.IRacing) list.Add(BuildConditionsCard());
            if (g == Sims.Ac) { list.Add(BuildActiveResetCard()); list.Add(BuildModBackupCard()); }
            if (g == Sims.Lmu) list.Add(LmuSessionCard());   // practice session setup through LMU's menu (MainWindowLmuSession.cs)
            if (g == Sims.AcEvo) list.Add(EvoSpanCard());   // stretch the borderless window over all screens (MainWindowEvoSpan.cs)
            if (g == Sims.Lmu || g == Sims.AcEvo || g == Sims.Ams2) list.Add(NoActiveResetCard(g));
            // one broken card must not take the other half of the page with it
            try { list.AddRange(BuildSettingsCards()); }
            catch (Exception ex) { _ctl.Log("Couldn't build the settings: " + ex.GetType().Name + ": " + ex.Message); }
            return list.ToArray();
        }

        UIElement BuildConditionsCard()
        {
            var cfg = _cfg;
            var c = Card("Reference conditions", "Garage 61 reference laps for a wet session come from wet laps only, and for a dry session from dry laps only. The live track wetness is used (iRacing's 'very lightly wet' and wetter counts as wet).");
            var g = Grid2();
            g.Add(Toggle("Match conditions", "Never use a dry reference in the wet (or a wet one in the dry). With no matching laps, your own laps in these conditions become the reference as you drive them.", cfg.MatchConditions, v => { cfg.MatchConditions = v; cfg.Save(); }));
            g.Add(Toggle("Use earlier seasons", "Too few laps in these conditions from recent seasons: search every season on Garage 61 too.", cfg.UsePastSeasons, v => { cfg.UsePastSeasons = v; cfg.Save(); }));
            Body(c).Children.Add(g.Panel);
            var r = Row();
            r.Children.Add(Btn("Search again now", () => _ctl.RefetchNow(), true));
            Body(c).Children.Add(r);
            return c;
        }

        UIElement NoActiveResetCard(string g)
        {
            if (g == Sims.Lmu) return LmuResetCard();     // experimental, offline without anti-cheat (MainWindowLmuReset.cs)
            if (g == Sims.AcEvo) return EvoResetCard();   // experimental, offline only (MainWindowEvoReset.cs)
            var c = Card("Active reset", null);
            Body(c).Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left,
                Text = "Not possible in " + Sims.Name(g) + ". The game doesn't let another program or a plugin move the car (GhostCoach can only read its telemetry), so its own Back to pits and Restart are the only resets." });
            return c;
        }

        static IEnumerable<string> GameFeatures(string g)
        {
            if (g == Sims.IRacing) return new[]
            {
                "Reference laps from Garage 61 (a group of faster drivers), matched to your session's conditions, plus a ghost to race against.",
                "Live delta, brake and throttle countdowns, corner feedback, patterns over time, fuel and reminders.",
                "Setup analysis and racing line from iRacing's .ibt telemetry files. iRacing shows its own sector times; GhostCoach times them too (wet and dry apart) for the optimal-lap delta.",
            };
            if (g == Sims.Lmu) return new[]
            {
                "Reads LMU's own shared memory (Settings, Gameplay: Enable Plugins must be on).",
                "Reference: your best lap, other drivers' laps from the session, and LMU's .duckdb telemetry recordings.",
                "Sector times with all-time bests and the optimal lap, tyre temperatures, fuel, reminders and ABS / TC levels.",
            };
            if (g == Sims.Ac) return new[]
            {
                "Reads AC's shared memory. Reference: your best lap or AC's own saved best lap, plus laps you load.",
                "Sector times use iRacing's sector lines for the track where known, otherwise the track's own. Tyre temperatures and pressures, fuel and reminders.",
                "Active reset (with Custom Shaders Patch) and a backup of your mods, CSP and Content Manager to Google Drive.",
            };
            if (g == Sims.AcEvo) return new[]
            {
                "Reads AC EVO's shared memory. Reference: your best lap plus laps you load.",
                "Sector times use iRacing's sector lines for the track where known. The game doesn't share its own, so other tracks are split into three equal parts.",
                "ABS / TC levels, track limits (invalid laps are ignored), fuel and reminders.",
            };
            if (g == Sims.Ams2) return new[]
            {
                "Reads AMS2's shared memory (Options, System: Shared Memory must be set to \"Project CARS 2\").",
                "Reference: your best lap plus laps you load. Sector times use iRacing's sector lines for the track where known, otherwise the game's own three.",
                "Tyre temperatures and pressures, fuel, reminders, ABS / TC levels and the pit limiter.",
            };
            return new string[0];
        }
    }
}
