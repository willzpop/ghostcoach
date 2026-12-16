// LMU practice session card (LmuSession.cs): choose car, track, practice length, weather and AI, apply them in LMU's menu and start.
// Inactive Reset's Session & Conditions setup, reduced to what a practice run needs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GhostCoach
{
    public partial class MainWindow
    {
        readonly LmuSession _lsClient = new LmuSession();
        LmuSessionState _ls;
        bool _lsBusy, _lsFilling;
        CancellationTokenSource _lsCancel;
        TextBlock _lsStatus, _lsPending, _lsMode;
        ComboBox _lsClass, _lsCar, _lsTrack, _lsWeather;
        TextBox _lsMinutes, _lsStart, _lsOpp, _lsStrength;
        CheckBox _lsPracticeOnly, _lsFill;
        WrapPanel _lsClasses;
        StackPanel _lsForm;
        Button _lsRead, _lsApply, _lsGo, _lsMenu, _lsStop, _lsLaunch;
        LmuSessionPlan _lsPlan;      // the form as last left
        bool _lsRunning, _lsEac;     // LMU running, anti-cheat running (checked every 2 s with the reset keys)

        UIElement LmuSessionCard()
        {
            var c = Card("Practice session (experimental)",
                "Choose the car, track, practice length, weather and AI, then press Start session. LMU doesn't have to be open: GhostCoach starts it without Easy Anti-Cheat " +
                "(so the active reset below works), sets the session up through LMU's own menu calls, checks every setting and loads it.");
            var top = Row(); top.Margin = new Thickness(0, 6, 0, 4);
            _lsLaunch = Btn("Start LMU offline (no anti-cheat)", LsLaunch);
            _lsRead = Btn("Read from LMU", () => LsRun("Reading LMU's setup...", (p, ct) => { var s = _lsClient.Read(); return Tuple.Create(s, ReadNote(s)); }));
            _lsStop = Btn("Stop waiting", () => { if (_lsCancel != null) _lsCancel.Cancel(); });
            _lsStop.Visibility = Visibility.Collapsed;
            _lsMode = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            Body(c).Children.Add(_lsMode);
            _lsRunning = LmuReset.GameRunning(); _lsEac = LmuReset.AntiCheatRunning();

            _lsForm = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
            _lsClass = new ComboBox { Width = 170 };
            _lsCar = new ComboBox { Width = 380, MaxDropDownHeight = 420 };
            _lsClass.SelectionChanged += (o, e) => { if (!_lsFilling) { FillCars(SelectedTag(_lsCar)); LsDirty(); } };
            var carRow = new StackPanel { Orientation = Orientation.Horizontal };
            carRow.Children.Add(_lsClass); carRow.Children.Add(new Border { Width = 8 }); carRow.Children.Add(_lsCar);
            _lsForm.Children.Add(FormRow("Car", carRow, "Only cars you own."));
            _lsTrack = new ComboBox { Width = 380, MaxDropDownHeight = 420 };
            _lsForm.Children.Add(FormRow("Track", _lsTrack, "Only tracks you own."));
            _lsMinutes = new TextBox { Width = 70 };
            _lsForm.Children.Add(FormRow("Practice length", WithUnit(_lsMinutes, "min"), null));
            _lsStart = new TextBox { Width = 90 };
            _lsForm.Children.Add(FormRow("Start time", _lsStart, "HH:MM, or \"default\" (the track's), \"random\" or \"daytime\" (random daytime)."));
            _lsWeather = new ComboBox { Width = 170 };
            _lsForm.Children.Add(FormRow("Weather", _lsWeather, "LMU's weather setting. Scripted weather is kept as it is: set it in LMU."));
            _lsPracticeOnly = new CheckBox { Content = new TextBlock { Text = "Practice only (qualifying, warmup and race off)" }, Margin = new Thickness(0, 4, 0, 4) };
            _lsForm.Children.Add(FormRow("Sessions", _lsPracticeOnly, null));
            _lsOpp = new TextBox { Width = 70 };
            _lsStrength = new TextBox { Width = 70 };
            var aiRow = new StackPanel { Orientation = Orientation.Horizontal };
            aiRow.Children.Add(WithUnit(_lsOpp, "cars")); aiRow.Children.Add(new TextBlock { Text = "strength", Foreground = DimB, Margin = new Thickness(18, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            aiRow.Children.Add(WithUnit(_lsStrength, "%"));
            _lsForm.Children.Add(FormRow("AI", aiRow, "0 cars to drive alone."));
            _lsClasses = new WrapPanel { MaxWidth = 560 };
            _lsFill = new CheckBox { Content = new TextBlock { Text = "Fill the grid from these classes (otherwise only the cars entered at this track)" }, Margin = new Thickness(0, 4, 0, 0) };
            var clsPanel = new StackPanel(); clsPanel.Children.Add(_lsClasses); clsPanel.Children.Add(_lsFill);
            _lsForm.Children.Add(FormRow("AI classes", clsPanel, null));
            foreach (var tb in new[] { _lsMinutes, _lsStart, _lsOpp, _lsStrength }) tb.TextChanged += (o, e) => LsDirty();
            foreach (var cb in new[] { _lsCar, _lsTrack, _lsWeather }) cb.SelectionChanged += (o, e) => LsDirty();
            _lsPracticeOnly.Checked += (o, e) => LsDirty(); _lsPracticeOnly.Unchecked += (o, e) => LsDirty();
            _lsFill.Checked += (o, e) => LsDirty(); _lsFill.Unchecked += (o, e) => LsDirty();

            var act = Row(); act.Margin = new Thickness(0, 12, 0, 4);
            _lsApply = Btn("Apply only", LsApply);
            _lsApply.ToolTip = "Set LMU up like this without starting the session. Only while LMU is at its single-player main menu.";
            _lsGo = Btn("Start session", LsStart, true);
            _lsMenu = Btn("Back to LMU's menu", LsBackToMenu);
            act.Children.Add(_lsGo); act.Children.Add(_lsStop); act.Children.Add(_lsMenu);
            Body(c).Children.Add(_lsForm);
            Body(c).Children.Add(act);      // also without a form: then Start session uses LMU's own last setup
            _lsPending = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) };
            Body(c).Children.Add(_lsPending);

            _lsStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Foreground = DimB,
                Text = "" };
            Body(c).Children.Add(_lsStatus);
            top.Children.Add(_lsLaunch); top.Children.Add(_lsRead); top.Children.Add(_lsApply);
            Body(c).Children.Add(top);
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
                Text = "After LMU starts, press any button at its start screen; the session loads right after. Once the car is in the garage, press Drive in LMU. " +
                       "The form is remembered, and Read from LMU replaces it with what LMU has now. Read again after buying a car or track, so it shows up in the lists. " +
                       "Without anti-cheat LMU plays offline only: online races need LMU started from Steam as usual. If LMU is already running with anti-cheat, GhostCoach asks before restarting it, " +
                       "and quits it the way its own Quit button does. Stopping while a session loads only stops waiting. Ported from Inactive Reset (MIT licence, by Kyraws)." });
            if (_ls == null)
            {
                _ls = LmuSessionStore.Load(Controller.DataRoot);
                _lsStatus.Text = _ls != null ? "Setup from last time." : "Start session uses LMU's own last setup the first time. After that the cars and tracks are listed here, also while LMU is closed.";
                LsFill(LmuSessionStore.LoadPlan(Controller.DataRoot));
            }
            else LsFill(_lsPlan);       // the pages were rebuilt: keep the form
            LsMode();
            LsButtons();
            return c;
        }

        static UIElement WithUnit(UIElement box, string unit)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(box);
            sp.Children.Add(new TextBlock { Text = unit, Foreground = DimB, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        static Grid FormRow(string label, UIElement control, string hint)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(l);
            var fe = (FrameworkElement)control; fe.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(fe, 1); g.Children.Add(fe);
            if (!string.IsNullOrEmpty(hint))
            {
                var h = new TextBlock { Text = hint, Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(h, 2); g.Children.Add(h);
            }
            return g;
        }

        static string SelectedTag(ComboBox cb) { var i = cb.SelectedItem as ComboBoxItem; return i == null ? null : i.Tag as string; }
        static ComboBoxItem Item(string text, string tag, bool enabled = true) { return new ComboBoxItem { Content = text, Tag = tag, IsEnabled = enabled }; }
        static void Select(ComboBox cb, string tag) { cb.SelectedItem = cb.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == tag); }

        static string CarName(object car)
        {
            var p = LmuSession.CarParts(car);
            string desc = LmuSession.Str(car as Dictionary<string, object>, "desc");
            return string.IsNullOrEmpty(desc) || desc == p[2] ? p[2] : p[2] + "  ·  " + desc;
        }

        static string TrackName(object t)
        {
            var d = t as Dictionary<string, object>;
            var dp = LmuSession.At(d, "displayProperties") as Dictionary<string, object>;
            return LmuSession.Str(dp, "name") ?? LmuSession.Str(d, "name") ?? LmuSession.Str(d, "shortName") ?? LmuSession.Str(d, "trackName")
                ?? LmuSession.Str(d, "sceneDesc") ?? LmuSession.Str(d, "id") ?? "?";
        }

        string ReadNote(LmuSessionState s)
        {
            return "Read from LMU at " + s.Read.ToString("HH:mm") + ". " + (s.Menu == null ? "LMU is at its single-player main menu: changes can be applied." : s.Menu + " Changes can only be applied at LMU's single-player main menu.");
        }

        /// Fills the form from LMU's setup as read, or with the given plan.
        void LsFill(LmuSessionPlan plan = null)
        {
            if (_ls == null) return;
            _lsFilling = true;
            try
            {
                if (plan == null) plan = LmuSession.PlanOf(_ls);
                var owned = _ls.Cars.Where(x => LmuSession.Owned(x, "isOwned")).ToList();
                _lsClass.Items.Clear();
                _lsClass.Items.Add(Item("All classes", ""));
                foreach (var k in owned.Select(x => LmuSession.CarParts(x)[1]).Distinct().OrderBy(x => x)) _lsClass.Items.Add(Item(k, k));
                var cur = _ls.Cars.FirstOrDefault(x => LmuSession.Str(x as Dictionary<string, object>, "id") == plan.CarId);
                Select(_lsClass, cur != null ? LmuSession.CarParts(cur)[1] : "");
                if (_lsClass.SelectedItem == null) _lsClass.SelectedIndex = 0;
                FillCars(plan.CarId);

                _lsTrack.Items.Clear();
                var tracks = _ls.Tracks.Where(x => LmuSession.Str(x as Dictionary<string, object>, "type") != "Showroom").ToList();
                var names = tracks.Select(TrackName).ToList();
                foreach (var t in tracks.OrderBy(TrackName))
                {
                    string n = TrackName(t), id = LmuSession.Str(t as Dictionary<string, object>, "id");
                    if (names.Count(x => x == n) > 1) n += "  (" + (LmuSession.Str(t as Dictionary<string, object>, "sceneDesc") ?? id) + ")";
                    _lsTrack.Items.Add(Item(n, id, LmuSession.Owned(t, "owned")));
                }
                Select(_lsTrack, plan.TrackId);

                _lsMinutes.Text = plan.PracticeMinutes.ToString(CultureInfo.InvariantCulture);
                _lsStart.Text = plan.StartTime == -1 ? "default" : plan.StartTime == -2 ? "daytime" : plan.StartTime == -3 ? "random" : (plan.StartTime / 60).ToString("00") + ":" + (plan.StartTime % 60).ToString("00");
                _lsWeather.Items.Clear();
                for (int i = 0; i < 4; i++) _lsWeather.Items.Add(Item(LmuSession.WeatherNames[i], i.ToString(CultureInfo.InvariantCulture)));
                int weather = plan.Weather < 0 ? 4 : plan.Weather;     // the form's own plan has -1 for "scripted, kept"
                if (weather == 4) _lsWeather.Items.Add(Item("Scripted (kept)", "4"));
                Select(_lsWeather, weather.ToString(CultureInfo.InvariantCulture));
                _lsPracticeOnly.IsChecked = plan.PracticeOnly;
                _lsOpp.Text = plan.Opponents.ToString(CultureInfo.InvariantCulture);
                _lsStrength.Text = plan.AiStrength.ToString(CultureInfo.InvariantCulture);
                _lsClasses.Children.Clear();
                foreach (var k in _ls.Cars.Select(LmuSession.CarClass).Distinct().OrderBy(x => x))
                {
                    var cb = new CheckBox { Content = new TextBlock { Text = k }, Tag = k, IsChecked = plan.Classes.Contains(k), Margin = new Thickness(0, 2, 16, 2) };
                    cb.Checked += (o, e) => LsDirty(); cb.Unchecked += (o, e) => LsDirty();
                    _lsClasses.Children.Add(cb);
                }
                _lsFill.IsChecked = plan.FullGrid;
                _lsForm.Visibility = Visibility.Visible;
            }
            finally { _lsFilling = false; }
            LsDirty();
        }

        void FillCars(string keep)
        {
            if (_ls == null) return;
            string cls = SelectedTag(_lsClass) ?? "";
            bool was = _lsFilling; _lsFilling = true;
            _lsCar.Items.Clear();
            foreach (var car in _ls.Cars.Where(x => LmuSession.Owned(x, "isOwned") && (cls == "" || LmuSession.CarParts(x)[1] == cls)).OrderBy(CarName))
                _lsCar.Items.Add(Item(CarName(car), LmuSession.Str(car as Dictionary<string, object>, "id")));
            Select(_lsCar, keep);
            _lsFilling = was;
        }

        /// The form as a plan; null (with the reason shown) when a value doesn't make sense.
        LmuSessionPlan LsDraft(out string problem)
        {
            problem = null;
            var inv = CultureInfo.InvariantCulture;
            var p = new LmuSessionPlan { CarId = SelectedTag(_lsCar) ?? LmuSession.CarId(_ls), TrackId = SelectedTag(_lsTrack) ?? LmuSession.TrackId(_ls) };
            int n;
            if (!int.TryParse(_lsMinutes.Text.Trim(), NumberStyles.Integer, inv, out n) || n < 0 || n > 10000) { problem = "Practice length must be a whole number of minutes."; return null; }
            p.PracticeMinutes = n;
            string st = _lsStart.Text.Trim().ToLowerInvariant();
            TimeSpan ts;
            if (st == "" || st == "default") p.StartTime = -1;
            else if (st == "daytime" || st == "random daytime") p.StartTime = -2;
            else if (st == "random") p.StartTime = -3;
            else if (TimeSpan.TryParseExact(st, new[] { @"h\:mm", @"hh\:mm" }, inv, out ts) && ts.TotalMinutes < 1440) p.StartTime = (int)ts.TotalMinutes;
            else { problem = "Start time: HH:MM, default, random or daytime."; return null; }
            int w; p.Weather = int.TryParse(SelectedTag(_lsWeather), NumberStyles.Integer, inv, out w) && w < 4 ? w : -1;
            p.PracticeOnly = _lsPracticeOnly.IsChecked == true;
            if (!int.TryParse(_lsOpp.Text.Trim(), NumberStyles.Integer, inv, out n) || n < 0 || n > 200) { problem = "AI cars must be a whole number (0 to drive alone)."; return null; }
            p.Opponents = n;
            if (!int.TryParse(_lsStrength.Text.Trim().TrimEnd('%'), NumberStyles.Integer, inv, out n) || n < 0 || n > 200) { problem = "AI strength must be a whole number."; return null; }
            p.AiStrength = n;
            p.Classes = _lsClasses.Children.OfType<CheckBox>().Where(x => x.IsChecked == true).Select(x => (string)x.Tag).ToList();
            p.FullGrid = _lsFill.IsChecked == true;
            if (p.Opponents > 0 && p.Classes.Count == 0) { problem = "Choose at least one AI class, or set 0 AI cars."; return null; }
            return p;
        }

        void LsDirty()
        {
            if (_lsFilling || _ls == null || _lsPending == null) return;
            string problem; var p = LsDraft(out problem);
            if (p != null)
            {
                _lsPlan = p;
                if (!_cfg.ReadOnly) try { LmuSessionStore.SavePlan(Controller.DataRoot, p); } catch (Exception e) { _ctl.Log("Couldn't save the LMU session form: " + e.Message); }
            }
            var ch = p == null || _ls.Remembered ? null : LmuSession.Changes(p, _ls);
            _lsPending.Text = problem ?? (ch == null || ch.Count == 0 ? "" : "Start session will also set: " + string.Join(", ", ch) + ".");
            _lsPending.Foreground = problem != null ? BadB : DimB;
            LsButtons();
        }

        void LsButtons()
        {
            if (_lsRead == null) return;
            string problem = null; var p = _ls != null ? LsDraft(out problem) : null;
            bool pending = p != null && !_ls.Remembered && LmuSession.Changes(p, _ls).Count > 0;
            _lsLaunch.Content = _lsRunning && _lsEac ? "Restart LMU without anti-cheat" : "Only start LMU (no anti-cheat)";
            _lsLaunch.IsEnabled = !_lsBusy && (!_lsRunning || _lsEac);
            _lsRead.IsEnabled = !_lsBusy && _lsRunning;
            _lsApply.IsEnabled = !_lsBusy && _lsRunning && pending && _ls.Menu == null;
            _lsGo.IsEnabled = !_lsBusy && problem == null;
            _lsMenu.IsEnabled = !_lsBusy && _lsRunning;
            _lsStop.Visibility = _lsBusy && _lsCancel != null ? Visibility.Visible : Visibility.Collapsed;
        }

        void LsApply()
        {
            string problem; var plan = LsDraft(out problem);
            if (plan == null) { _lsStatus.Text = problem; return; }
            var before = _ls;
            var done = new List<string>();
            LsRun("Applying to LMU...", (progress, ct) =>
            {
                try
                {
                    var s = _lsClient.Apply(plan, before, progress, done);
                    return Tuple.Create(s, done.Count == 0 ? "Nothing to change." : "Applied and confirmed by LMU: " + string.Join(", ", done) + ". Press Start session when you're ready.");
                }
                catch (LmuSessionRefused e)
                {
                    throw new LmuSessionRefused((done.Count > 0 ? "Applied " + string.Join(", ", done) + ", then stopped: " : "") + e.Message);
                }
            });
        }

        /// The whole way: start LMU if needed, set the form up in it and load the session.
        void LsStart()
        {
            if (_lsBusy) return;
            LmuSessionPlan plan = null;
            if (_ls != null)
            {
                string problem; plan = LsDraft(out problem);
                if (plan == null) { _lsStatus.Text = problem; return; }
            }
            _lsRunning = LmuReset.GameRunning(); _lsEac = LmuReset.AntiCheatRunning();
            bool restart = false;
            if (_lsRunning && _lsEac)
            {
                var a = MessageBox.Show(this,
                    "LMU is running with Easy Anti-Cheat, so active reset won't work in this session.\n\n" +
                    "Yes: quit LMU and start it again without anti-cheat (offline only), then load the session.\n" +
                    "No: load the session as LMU is now.",
                    "GhostCoach", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (a == MessageBoxResult.Cancel || a == MessageBoxResult.None) return;
                restart = a == MessageBoxResult.Yes;
            }
            bool launch = !_lsRunning;
            Func<string, bool> confirm = q => (bool)Dispatcher.Invoke(new Func<bool>(() => MessageBox.Show(this, q, "GhostCoach", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK));
            LsRun(launch ? "Starting LMU without anti-cheat..." : "Starting the session...", (progress, ct) =>
            {
                var r = _lsClient.StartPlan(plan, launch, restart, confirm, progress, ct);
                return r.Item1 != null && r.Item1.Menu != null && LmuReset.AntiCheatRunning() ? Tuple.Create(r.Item1, r.Item2 + " LMU runs with anti-cheat, so active reset is off.") : r;
            }, true, plan);
            LsMode();
        }

        /// Starts LMU without anti-cheat (restarting it, after asking, when it runs with anti-cheat), waits for its menu and reads the setup.
        void LsLaunch()
        {
            if (_lsBusy) return;
            _lsRunning = LmuReset.GameRunning(); _lsEac = LmuReset.AntiCheatRunning();
            bool restart = _lsRunning && _lsEac;
            if (restart && MessageBox.Show(this,
                    "LMU is running with Easy Anti-Cheat. Quit it and start it again without anti-cheat?\n\n" +
                    "GhostCoach quits LMU the way its own Quit button does, and only while no session is loaded. " +
                    "Without anti-cheat LMU plays offline only: online races need LMU started from Steam as usual.",
                    "GhostCoach", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            LsRun(restart ? "Quitting LMU..." : "Starting LMU without anti-cheat...", (progress, ct) =>
            {
                var s = _lsClient.LaunchOffline(restart, progress, ct);
                if (s == null) return Tuple.Create<LmuSessionState, string>(null, "Stopped waiting. LMU may still be starting: once its menu is up, press Read from LMU.");
                string msg = LmuReset.AntiCheatRunning()
                    ? "LMU answered, but Easy Anti-Cheat is running, so active reset stays off. " + ReadNote(s)
                    : "LMU is running without anti-cheat. In LMU, press any button at its start screen, then press Start session here.";
                return Tuple.Create(s, msg);
            }, true, _lsPlan);
            LsMode();
        }

        /// The line under the launch buttons: is LMU running, and with or without anti-cheat. Called every 2 s from LmuKeysTick.
        void LsMode(bool running, bool eac)
        {
            if (running == _lsRunning && eac == _lsEac && _lsMode != null && _lsMode.Text.Length > 0) return;
            _lsRunning = running; _lsEac = eac;
            LsMode();
        }

        void LsMode()
        {
            if (_lsMode == null) return;
            _lsMode.Text = !_lsRunning ? (_lsEac ? "LMU isn't running, but Easy Anti-Cheat is (from LMU's last start or another game). It must close before LMU starts without it."
                                                 : "LMU isn't running.")
                         : _lsEac ? "LMU is running with Easy Anti-Cheat: sessions start, but active reset stays off. Restart LMU without anti-cheat to use it."
                         : "LMU is running without anti-cheat: active reset works in its sessions (offline only).";
            _lsMode.Foreground = _lsRunning && _lsEac ? WarnB : DimB;
            LsButtons();
        }

        void LsBackToMenu()
        {
            if (MessageBox.Show(this, "End the session loaded in LMU and go back to its main menu?", "GhostCoach", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            LsRun("Going back to LMU's menu...", (progress, ct) =>
            {
                string msg = _lsClient.ReturnToMenu(ct);
                LmuSessionState s = null;
                try { s = _lsClient.Read(); } catch (LmuSessionRefused) { }
                return Tuple.Create(s, msg);
            }, true, _lsPlan);
        }

        /// One LMU menu operation at a time, off the UI thread. A returned state replaces the one shown; the form takes LMU's
        /// values, or stays as it is when its plan is given (keep).
        void LsRun(string working, Func<Action<string>, CancellationToken, Tuple<LmuSessionState, string>> work, bool cancellable = false, LmuSessionPlan keep = null)
        {
            if (_lsBusy) return;
            if (!_cfg.GameOn(Sims.Lmu)) { _lsStatus.Text = "GhostCoach is switched off for LMU (the switch next to the game buttons at the top)."; return; }
            _lsBusy = true;
            _lsCancel = cancellable ? new CancellationTokenSource() : null;
            var ct = _lsCancel != null ? _lsCancel.Token : CancellationToken.None;
            _lsStatus.Text = working; _lsStatus.Foreground = DimB;
            LsButtons();
            Action<string> progress = s => Dispatcher.BeginInvoke(new Action(() => { if (_lsBusy) _lsStatus.Text = s; }));
            Task.Run(() => work(progress, ct)).ContinueWith(t =>
            {
                _lsBusy = false; _lsCancel = null;
                if (t.Exception != null)
                {
                    var e = t.Exception.GetBaseException();
                    _lsStatus.Text = e is LmuSessionRefused ? e.Message : e is OperationCanceledException ? "Stopped. No session was loaded." : "Something went wrong: " + e.Message;
                    _lsStatus.Foreground = BadB;
                    _ctl.Log("LMU session: " + _lsStatus.Text);
                }
                else
                {
                    if (t.Result.Item1 != null)
                    {
                        _ls = t.Result.Item1; LsFill(keep);
                        try { LmuSessionStore.Save(Controller.DataRoot, _ls); } catch (Exception e) { _ctl.Log("Couldn't save the LMU car and track lists: " + e.Message); }
                    }
                    _lsStatus.Text = t.Result.Item2; _lsStatus.Foreground = DimB;
                    _ctl.Log("LMU session: " + t.Result.Item2);
                }
                LsButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
