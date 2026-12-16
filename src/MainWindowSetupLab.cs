// Setup page: the setup builder card (SetupLab.cs reads your stints, SetupBrain.cs learns and builds the plan).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GhostCoach
{
    public partial class MainWindow
    {
        StackPanel _labBody;
        TextBlock _labStatus;
        Button _labBtn, _labAcBtn;
        SetupPlan _labPlan;
        bool _labBusy, _labHooked;

        Border BuildSetupLabCard()
        {
            var card = Card("Setup builder", "Builds a setup for this car and track from your own telemetry, and keeps learning: after every stint it checks what each change did to the car and to your lap time, and rebuilds the plan.");
            var r = Row();
            _labBtn = Btn("Build setup", () => RefreshSetupLab(), true);
            r.Children.Add(_labBtn);
            _labAcBtn = Btn("Save as an AC setup file", SaveLabAcSetup);
            _labAcBtn.Margin = new Thickness(8, 0, 0, 0);
            _labAcBtn.Visibility = Visibility.Collapsed;
            r.Children.Add(_labAcBtn);
            var open = Btn("Open what it has learned", () => { Directory.CreateDirectory(SetupLab.Root); Open(SetupLab.Root); });
            open.Margin = new Thickness(8, 0, 0, 0);
            r.Children.Add(open);
            Body(card).Children.Add(r);
            _labStatus = new TextBlock { Foreground = DimB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
            Body(card).Children.Add(_labStatus);
            _labBody = new StackPanel();
            Body(card).Children.Add(_labBody);
            if (!_labHooked)
            {
                _labHooked = true;
                // a new stint was learned in the background: rebuild the plan if this page is showing one
                SetupLab.Synced += () => Dispatcher.BeginInvoke(new Action(() => { if (_labPlan != null && !_labBusy) RefreshSetupLab(); }));
            }
            return card;
        }

        /// Car and track to build for: the session you are in, else the last stint learned for the selected game.
        bool LabCombo(out string sim, out string car, out string track, out string label)
        {
            sim = Game; car = track = label = null;
            var ctx = _ctl.Coach.Ctx;
            if (ctx != null && !string.IsNullOrEmpty(ctx.CarPath) && (ctx.Sim ?? Sims.IRacing) == Game)
            {
                car = ctx.CarPath; track = ctx.TrackDir; label = ctx.CarName + " at " + ctx.TrackDisplay;
                return true;
            }
            string folder = SetupLab.SimFolder(Game);
            SetupRun lastRun = null;
            foreach (var c in SetupLab.Cars().Where(c => c.Key == folder))
            {
                var run = SetupLab.Runs(Game, c.Value).Where(x => x.Laps > 0).OrderBy(x => x.Time).LastOrDefault();
                if (run != null && (lastRun == null || run.Time > lastRun.Time)) lastRun = run;
            }
            if (lastRun == null) return false;
            car = lastRun.Car; track = lastRun.Track; label = lastRun.CarName + " at " + lastRun.TrackName + "  (your last stint; join a session to switch)";
            return true;
        }

        void RefreshSetupLab()
        {
            if (_labBody == null || _labBusy) return;
            string sim, car, track, label;
            bool have = LabCombo(out sim, out car, out track, out label);
            bool ir = Sims.HasIbt(Game);
            _labBusy = true; _labBtn.IsEnabled = false;
            _labStatus.Text = ir ? "Reading your iRacing telemetry files..." : "Building...";
            Task.Run(() =>
            {
                SetupPlan plan = null; string err = null;
                try
                {
                    if (ir) SetupLab.SyncIbt(have ? car + "_" + track : null, 40);
                    if (!have)
                    {
                        // nothing known yet: the newest telemetry file decides
                        var newest = SetupLab.Cars().Where(c => c.Key == SetupLab.SimFolder(sim)).SelectMany(c => SetupLab.Runs(sim, c.Value)).Where(x => x.Laps > 0).OrderBy(x => x.Time).LastOrDefault();
                        if (newest != null) { car = newest.Car; track = newest.Track; label = newest.CarName + " at " + newest.TrackName; have = true; }
                    }
                    if (have) plan = SetupBrain.Build(sim, car, track);
                }
                catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _labBusy = false; _labBtn.IsEnabled = true; _labBtn.Content = "Rebuild";
                    if (err != null) { _labStatus.Text = "Couldn't build the setup: " + err; return; }
                    if (plan == null)
                    {
                        _labStatus.Text = ir ? "No iRacing telemetry files with clean laps yet. Turn telemetry logging on in the car (Alt+L), drive a few laps, then come back."
                                             : "Nothing learned for " + Sims.Name(sim) + " yet. Drive a stint with GhostCoach running: it is learned when you return to the pits.";
                        return;
                    }
                    ShowSetupPlan(plan, label);
                }));
            });
        }

        void ShowSetupPlan(SetupPlan plan, string label)
        {
            _labPlan = plan;
            _labBody.Children.Clear();
            DateTime when; DateTime.TryParse(plan.When, CultureInfo.InvariantCulture, DateTimeStyles.None, out when);
            _labStatus.Text = "";
            _labBody.Children.Add(InfoRow("Car and track", label ?? (plan.CarName + " at " + plan.TrackName), TextB));
            _labBody.Children.Add(InfoRow("Built by", plan.BuiltBy + (when > DateTime.MinValue ? ", " + when.ToString("d MMM HH:mm", CultureInfo.InvariantCulture) : ""), TextB));
            _labBody.Children.Add(InfoRow("Learned from", plan.RunsHere + " stint" + (plan.RunsHere == 1 ? "" : "s") + " here, " + plan.RunsCar + " with this car on all tracks. Every new stint is added by itself.", TextB));
            _labBody.Children.Add(new TextBlock { Text = plan.Summary, Foreground = BodyTextB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 10) });

            int n = 0;
            foreach (var c in plan.Changes)
            {
                n++;
                var sp = new StackPanel();
                var head = new TextBlock { FontSize = 14.5, TextWrapping = TextWrapping.Wrap };
                head.Inlines.Add(new System.Windows.Documents.Run(n + ".  " + c.Label + "   ") { FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrEmpty(c.From)) head.Inlines.Add(new System.Windows.Documents.Run(c.From + "  →  ") { Foreground = DimB });
                head.Inlines.Add(new System.Windows.Documents.Run(c.To) { FontWeight = FontWeights.Bold, Foreground = GoodB });
                sp.Children.Add(head);
                sp.Children.Add(new TextBlock { Text = c.Why, Foreground = BodyTextB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) });
                if (!string.IsNullOrEmpty(c.Evidence)) sp.Children.Add(new TextBlock { Text = c.Evidence, Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
                var chip = c.Confidence >= 2 ? Chip("Proven on your laps", GoodB, Soft(GoodB)) : c.Confidence == 1 ? Chip("Seen in your data", AccentB, Soft(AccentB)) : Chip("Theory, not tested by you yet", DimB, Soft(DimB));
                chip.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(chip);
                _labBody.Children.Add(new Border { Background = B("#14171D"), BorderBrush = CardBorderB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 10, 14, 6), Margin = new Thickness(0, 0, 0, 8), Child = sp });
            }

            if (plan.Sheet.Count > 0)
            {
                var sheet = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 6) };
                foreach (var line in plan.Sheet)
                    sheet.Children.Add(new TextBlock { Text = line, Foreground = line.Contains("→") ? GoodB : BodyTextB, FontWeight = line.Contains("→") ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap });
                _labBody.Children.Add(Toggle("Show the whole setup", null, false, v => sheet.Visibility = v ? Visibility.Visible : Visibility.Collapsed));
                _labBody.Children.Add(sheet);
            }
            foreach (var note in plan.Notes) _labBody.Children.Add(Bullet(note));

            _labBody.Children.Add(new TextBlock { Text = "What it has learned about this car", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) });
            if (plan.Lessons.Count == 0)
                _labBody.Children.Add(new TextBlock { Text = "Nothing yet. It learns each time you drive a stint with one or two settings changed: make the first change above, drive 3 to 5 clean laps, and come back.", Foreground = DimB, TextWrapping = TextWrapping.Wrap });
            foreach (var l in plan.Lessons) _labBody.Children.Add(Bullet(l));

            _labAcBtn.Visibility = plan.Sim == Sims.Ac && plan.Changes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// Test render (GhostCoach.exe --setuplab <car> <track> --png <file>): the card with the plan, as a picture.
        public static void RenderSetupLab(SetupPlan plan, string outPng)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Theme.Apply(app);
            var cfg = new Config { ReadOnly = true, ShowOverlay = false, ShowCoachOverlay = false, ShowFuelOverlay = false };
            var ctl = new Controller(cfg, null, Path.Combine(Path.GetTempPath(), "GhostCoachLab_" + DateTime.Now.Ticks));
            var w = new MainWindow(ctl) { Left = -5000, Top = 0, ShowInTaskbar = false, Width = 1000, Height = 1700 };
            var card = w.BuildSetupLabCard();
            w.ShowSetupPlan(plan, null);
            w._labBtn.Content = "Rebuild";
            w.Content = new Border { Background = BgB, Padding = new Thickness(24, 8, 24, 24), Child = card, VerticalAlignment = VerticalAlignment.Top };
            w.Show();
            w.UpdateLayout();
            w.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var el = (FrameworkElement)w.Content;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(el);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(outPng)) enc.Save(fs);
            w.Close();
        }

        void SaveLabAcSetup()
        {
            if (_labPlan == null) return;
            try
            {
                string f = SetupBrain.WriteAcSetup(_labPlan);
                _labStatus.Text = "Saved " + Path.GetFileName(f) + " in " + Path.GetDirectoryName(f) + ". Load it from the setup screen in Assetto Corsa.";
            }
            catch (Exception ex) { _labStatus.Text = ex.Message; }
        }
    }
}
