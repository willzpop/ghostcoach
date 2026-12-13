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
        TextBlock _lsStatus, _lsPending;
        ComboBox _lsClass, _lsCar, _lsTrack, _lsWeather;
        TextBox _lsMinutes, _lsStart, _lsOpp, _lsStrength;
        CheckBox _lsPracticeOnly, _lsFill;
        WrapPanel _lsClasses;
        StackPanel _lsForm;
        Button _lsRead, _lsApply, _lsGo, _lsMenu, _lsStop;

        UIElement LmuSessionCard()
        {
            var c = Card("Practice session (experimental)",
                "Set up an offline Practice session from here and start it: car, track, practice length, weather and AI. GhostCoach uses LMU's own local menu calls, " +
                "the way its menu does (Inactive Reset's session setup). Changes are only written while LMU sits at its single-player main menu, each one is read back, " +
                "and nothing is retried on its own. Works whether or not LMU was started with anti-cheat; the active reset below needs Start LMU offline.");
            var top = Row();
            _lsRead = Btn("Read from LMU", () => LsRun("Reading LMU's setup...", (p, ct) => { var s = _lsClient.Read(); return Tuple.Create(s, ReadNote(s)); }), true);
            top.Children.Add(_lsRead);
            _lsStop = Btn("Stop waiting", () => { if (_lsCancel != null) _lsCancel.Cancel(); });
            _lsStop.Visibility = Visibility.Collapsed;
            top.Children.Add(_lsStop);
            Body(c).Children.Add(top);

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
            _lsFill = new CheckBox { Content = new TextBlock { Text = "Fill the grid from these classes (otherwise LMU's season entries)" }, Margin = new Thickness(0, 4, 0, 0) };
            var clsPanel = new StackPanel(); clsPanel.Children.Add(_lsClasses); clsPanel.Children.Add(_lsFill);
            _lsForm.Children.Add(FormRow("AI classes", clsPanel, null));
            foreach (var tb in new[] { _lsMinutes, _lsStart, _lsOpp, _lsStrength }) tb.TextChanged += (o, e) => LsDirty();
            foreach (var cb in new[] { _lsCar, _lsTrack, _lsWeather }) cb.SelectionChanged += (o, e) => LsDirty();
            _lsPracticeOnly.Checked += (o, e) => LsDirty(); _lsPracticeOnly.Unchecked += (o, e) => LsDirty();
            _lsFill.Checked += (o, e) => LsDirty(); _lsFill.Unchecked += (o, e) => LsDirty();

            var act = Row(); act.Margin = new Thickness(0, 12, 0, 4);
            _lsApply = Btn("Apply to LMU", LsApply, true);
            _lsGo = Btn("Start session", LsStart);
            _lsMenu = Btn("Back to LMU's menu", LsBackToMenu);
            act.Children.Add(_lsApply); act.Children.Add(_lsGo); act.Children.Add(_lsMenu);
            _lsForm.Children.Add(act);
            _lsPending = new TextBlock { Foreground = WarnB, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            _lsForm.Children.Add(_lsPending);
            Body(c).Children.Add(_lsForm);

            _lsStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Foreground = DimB,
                Text = "Start LMU, wait for its main menu, then press Read from LMU." };
            Body(c).Children.Add(_lsStatus);
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
                Text = "Start session checks the setup is still the one shown, applies it with the grid cut to your AI count, generates LMU's save from it and loads that; " +
                       "once the car is in the garage, switch to LMU and press Drive. On the first start after LMU launches, dismiss its \"Press any button\" screen first. " +
                       "Stopping while LMU loads only stops waiting: it can't undo the load. Session setup ported from Inactive Reset (MIT licence, by Kyraws)." });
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

        /// Fills the form from LMU's setup as read.
        void LsFill()
        {
            if (_ls == null) return;
            _lsFilling = true;
            try
            {
                var plan = LmuSession.PlanOf(_ls);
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
                if (plan.Weather == 4) _lsWeather.Items.Add(Item("Scripted (kept)", "4"));
                Select(_lsWeather, plan.Weather.ToString(CultureInfo.InvariantCulture));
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
            var ch = p == null ? null : LmuSession.Changes(p, _ls);
            _lsPending.Text = problem ?? (ch.Count == 0 ? "" : "Not applied yet: " + string.Join(", ", ch) + ".");
            _lsPending.Foreground = problem != null ? BadB : WarnB;
            LsButtons();
        }

        void LsButtons()
        {
            if (_lsRead == null) return;
            bool ready = _ls != null && !_lsBusy;
            string problem = null; var p = ready ? LsDraft(out problem) : null;
            bool pending = p != null && LmuSession.Changes(p, _ls).Count > 0;
            _lsRead.IsEnabled = !_lsBusy;
            _lsApply.IsEnabled = ready && p != null && pending && _ls.Menu == null;
            _lsGo.IsEnabled = ready && p != null && !pending && _ls.Menu == null;
            _lsMenu.IsEnabled = ready;
            _lsApply.Style = (Style)Application.Current.FindResource(pending ? (object)"PrimaryButton" : typeof(Button));
            _lsGo.Style = (Style)Application.Current.FindResource(!pending ? (object)"PrimaryButton" : typeof(Button));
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

        void LsStart()
        {
            if (!_cfg.GameOn(Sims.Lmu)) { _lsStatus.Text = "GhostCoach is switched off for LMU."; return; }
            var expected = _ls.Setup;
            LsRun("Starting the session...", (progress, ct) =>
            {
                string msg = _lsClient.Start(expected, progress, ct);
                LmuSessionState s = null;
                try { s = _lsClient.Read(); } catch (LmuSessionRefused) { }   // shows that a session is loaded now
                return Tuple.Create(s, msg);
            }, true);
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
            }, true);
        }

        /// One LMU menu operation at a time, off the UI thread. A returned state replaces the one shown.
        void LsRun(string working, Func<Action<string>, CancellationToken, Tuple<LmuSessionState, string>> work, bool cancellable = false)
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
                    _lsStatus.Text = e is LmuSessionRefused ? e.Message : "Something went wrong: " + e.Message;
                    _lsStatus.Foreground = BadB;
                    _ctl.Log("LMU session: " + _lsStatus.Text);
                }
                else
                {
                    if (t.Result.Item1 != null) { _ls = t.Result.Item1; LsFill(); }
                    _lsStatus.Text = t.Result.Item2; _lsStatus.Foreground = DimB;
                    _ctl.Log("LMU session: " + t.Result.Item2);
                }
                LsButtons();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
