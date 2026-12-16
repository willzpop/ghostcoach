// Main window pages: Setup (loaded setup, suggestions from your driving, setup history) and Laps (delete laps,
// choose which iRacing telemetry sessions are used).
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
        // ---------------- Setup page ----------------
        TextBlock _setupName, _setupSummary;
        StackPanel _setupContext;      // which car/track, setup and laps the suggestions are about

        /// A label/value row: "Track    Ferrari 296 GT3 at Sebring International".
        static UIElement InfoRow(string label, string value, Brush valueBrush)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock { Text = label, Foreground = DimB };
            var v = new TextBlock { Text = value, Foreground = valueBrush, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(v, 1);
            g.Children.Add(l); g.Children.Add(v);
            return g;
        }

        void ShowSetupContext(SessionContext ctx, bool offline, CarSetup setup, int laps, string refLabel)
        {
            _setupContext.Children.Clear();
            _setupContext.Visibility = Visibility.Visible;
            string track = ctx.TrackDisplay + (string.IsNullOrEmpty(ctx.TrackConfig) ? "" : ", " + ctx.TrackConfig);
            _setupContext.Children.Add(InfoRow("Car and track", ctx.CarName + " at " + track + (offline ? "   (a past session you are reviewing)" : "   (live in iRacing)"), TextB));
            _setupContext.Children.Add(setup != null && setup.Name.Length > 0
                ? InfoRow("Setup", setup.Name + (setup.Modified ? " (modified, not saved)" : "") + ", loaded in iRacing now", TextB)
                : InfoRow("Setup", offline ? "None. Setup values are only available while you sit in the car in iRacing, so these tips are about how the car behaved in the laps below, not about a specific setup file."
                                           : "Not known yet. Get in the car so iRacing shares the loaded setup.", WarnB));
            _setupContext.Children.Add(InfoRow("Laps used", laps + " clean laps on this track (your last 8 telemetry sessions plus GhostCoach's saved laps), whatever setup they were driven with", TextB));
            _setupContext.Children.Add(InfoRow("Compared with", refLabel, TextB));
        }
        StackPanel _sugList, _histList, _filesList, _valuesList;
        Button _analyseBtn;

        UIElement[] BuildSetupPage()
        {
            var loaded = Card("Loaded setup", "What iRacing has loaded right now. Values come straight from iRacing, the same as the garage screen.");
            _setupName = new TextBlock { FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            Body(loaded).Children.Add(_setupName);
            var r = Row();
            _analyseBtn = Btn("Analyse my driving", RunSetupAnalysis, true);
            r.Children.Add(_analyseBtn);
            r.Children.Add(Btn("Open setups folder", () =>
            {
                var ctx = _ctl.Coach.Ctx;
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "setups", ctx != null ? ctx.CarPath : "");
                Open(Directory.Exists(d) ? d : Path.GetDirectoryName(d));
            }));
            Body(loaded).Children.Add(r);
            var show = Toggle("Show all setup values", null, false, v => _valuesList.Visibility = v ? Visibility.Visible : Visibility.Collapsed);
            Body(loaded).Children.Add(show);
            _valuesList = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
            Body(loaded).Children.Add(_valuesList);

            var sug = Card("Suggestions", "From how you drive compared with the fast drivers, plus tyre temperatures. Make the changes in iRacing's garage, then save the setup under a new name.");
            _setupContext = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Visibility = Visibility.Collapsed };
            Body(sug).Children.Add(_setupContext);
            _setupSummary = new TextBlock { Foreground = BodyTextB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8), Text = "Press 'Analyse my driving' to get suggestions." };
            Body(sug).Children.Add(_setupSummary);
            _sugList = new StackPanel();
            Body(sug).Children.Add(_sugList);

            var hist = Card("Setups you've driven here", "From your iRacing telemetry files: which setup you used in each session and your best clean lap with it.");
            _histList = new StackPanel();
            Body(hist).Children.Add(_histList);

            var files = Card("Setup files for this car", "Your setups folder, including Garage 61 synced folders. Newest first.");
            _filesList = new StackPanel();
            Body(files).Children.Add(_filesList);

            var note = Card("Good to know", null);
            Body(note).Children.Add(Bullet("iRacing's .sto setup files are encrypted, so GhostCoach can't open or write them. It reads the setup from iRacing and from your telemetry files instead, and the changes are ones you make in the garage."));
            Body(note).Children.Add(Bullet("Change one thing at a time, drive 3 to 5 laps, and compare on the Telemetry page."));
            Body(note).Children.Add(Bullet("Suggestions are general GT-car guidance. Which direction is 'softer' for a setting can differ per car, so check the garage tooltip."));
            return new UIElement[] { BuildSetupLabCard(), loaded, sug, hist, files, note };
        }

        void ShowLoadedSetup()
        {
            var sctx = _ctl.Coach.Ctx;
            if (sctx != null && !sctx.IsIRacing)
            {
                _setupName.Text = "The setup advisor is iRacing only. " + sctx.SimName + " doesn't share the loaded setup with other apps.";
                _valuesList.Children.Clear(); _filesList.Children.Clear();
                return;
            }
            var setup = CarSetup.Parse(_ctl.Coach.Yaml);
            string where = sctx == null ? "" : "  at  " + sctx.TrackDisplay;
            _setupName.Text = setup.Name.Length == 0
                ? (_ctl.Coach.Offline && sctx != null ? "Reviewing " + sctx.TrackDisplay + ". iRacing only shares the loaded setup while you sit in the car." : "No setup info yet. Get in the car in iRacing.")
                : setup.Name + (setup.Modified ? "   (modified, not saved)" : "") + where;
            _valuesList.Children.Clear();
            string lastPath = null;
            foreach (var v in setup.Values)
            {
                if (v.Path != lastPath)
                {
                    _valuesList.Children.Add(new TextBlock { Text = v.Path.Replace(".", "  /  "), Foreground = AccentB, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
                    lastPath = v.Path;
                }
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var k = new TextBlock { Text = System.Text.RegularExpressions.Regex.Replace(v.Key, "([a-z])([A-Z])", "$1 $2"), Foreground = DimB };
                var val = new TextBlock { Text = v.Value };
                Grid.SetColumn(val, 1);
                g.Children.Add(k); g.Children.Add(val);
                _valuesList.Children.Add(g);
            }
            var ctx = _ctl.Coach.Ctx;
            _filesList.Children.Clear();
            if (ctx != null)
            {
                var files = SetupAdvisor.SetupFiles(ctx, 25);
                if (files.Count == 0) _filesList.Children.Add(new TextBlock { Text = "No setup files found for this car.", Foreground = DimB });
                foreach (var f in files) _filesList.Children.Add(new TextBlock { Text = f, Margin = new Thickness(0, 2, 0, 2) });
            }
        }

        void RunSetupAnalysis()
        {
            var ctx = _ctl.Coach.Ctx; var co = _ctl.Coach;
            if (ctx == null || co.Ref == null) { _setupSummary.Text = "Join a session with a reference loaded first."; return; }
            if (!ctx.IsIRacing) { ShowLoadedSetup(); _setupSummary.Text = "Setup suggestions need iRacing's setup data, so they are iRacing only for now."; return; }
            ShowLoadedSetup();
            _analyseBtn.IsEnabled = false;
            bool offline = co.Offline;
            _setupSummary.Text = "Reading your laps and iRacing telemetry files...";
            var setup = CarSetup.Parse(co.Yaml);
            var refLap = co.Ref; var group = co.RefMembers.ToList(); var corners = co.Corners.ToList();
            double len = refLap.LengthM;
            var ignored = _cfg.IgnoredIbt.ToList();
            var hist = co.History;
            Task.Run(() =>
            {
                var laps = new List<LapTrace>();
                List<SetupHistoryEntry> history = new List<SetupHistoryEntry>();
                List<SetupSuggestion> sugs = null; string summary = "";
                try
                {
                    foreach (var f in IbtReader.FilesFor(ctx, 8))
                        if (!ignored.Contains(Path.GetFileName(f))) laps.AddRange(IbtReader.ReadLaps(f, len));
                    if (hist != null && Directory.Exists(hist.LapsDir))
                        foreach (var f in Directory.GetFiles(hist.LapsDir, "*.csv"))
                        {
                            try
                            {
                                string info; var t = LapTrace.FromCsv(File.ReadAllText(f), len, out info);
                                if (!laps.Any(x => Math.Abs(x.LapTime - t.LapTime) < 0.05)) laps.Add(t);   // same lap is often in both
                            }
                            catch { }
                        }
                    history = SetupAdvisor.History(ctx, len, 10);
                    sugs = SetupAdvisor.Analyze(laps, refLap, group, corners, setup, out summary);
                }
                catch (Exception ex) { summary = "Analysis failed: " + ex.Message; sugs = new List<SetupSuggestion>(); }
                Dispatcher.BeginInvoke(new Action(() => { ShowSetupContext(ctx, offline, setup, laps.Count, refLap.Label); ShowSetupResults(sugs, summary, history, setup); }));
            });
        }

        void ShowSetupResults(List<SetupSuggestion> sugs, string summary, List<SetupHistoryEntry> history, CarSetup current)
        {
            _analyseBtn.IsEnabled = true;
            _setupSummary.Text = summary;
            _sugList.Children.Clear();
            foreach (var s in sugs)
            {
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = s.Title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(new TextBlock { Text = s.Why, Foreground = BodyTextB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) });
                foreach (var t in s.Try) sp.Children.Add(Bullet(t));
                _sugList.Children.Add(new Border { Background = B("#14171D"), BorderBrush = CardBorderB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8), Child = sp });
            }
            _histList.Children.Clear();
            if (history.Count == 0) _histList.Children.Add(new TextBlock { Text = "No iRacing telemetry files for this car and track.", Foreground = DimB });
            foreach (var h in history.OrderBy(x => double.IsNaN(x.BestLap) ? 1e9 : x.BestLap))
            {
                var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
                var top = new TextBlock { TextWrapping = TextWrapping.Wrap };
                top.Inlines.Add(new System.Windows.Documents.Run(double.IsNaN(h.BestLap) ? "no clean lap" : GhostInstaller.FormatLapTime(h.BestLap)) { FontWeight = FontWeights.Bold, Foreground = double.IsNaN(h.BestLap) ? DimB : GoodB });
                top.Inlines.Add(new System.Windows.Documents.Run("   " + h.When.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + "   " + h.Laps + " clean laps") { Foreground = DimB });
                sp.Children.Add(top);
                sp.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(h.SetupName) ? "(setup name unknown)" : h.SetupName, TextWrapping = TextWrapping.Wrap });
                if (h.Setup != null && current.Values.Count > 0)
                {
                    var d = h.Setup.DiffFrom(current, 5);
                    sp.Children.Add(new TextBlock { Text = d.Count == 0 ? "Same values as the loaded setup" : "Differences: " + string.Join("; ", d), Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                }
                _histList.Children.Add(sp);
            }
        }

        // ---------------- Reference page ----------------
        List<RefCandidate> _cands = new List<RefCandidate>();
        StackPanel _candRows;
        TextBlock _candInfo, _refNow;
        string _candSort = "time";
        bool _irCols = true;
        Dropdown _matchBtn;

        // id, name, what counts as similar; listed in priority order (the last is dropped first when nothing matches)
        static readonly string[][] MatchOpts =
        {
            new[] { "wet", "1. Wet or dry", "Same as now: wet laps for a wet track, dry for dry" },
            new[] { "rubber", "2. Rubber", "Within 20 % of the rubber on the track now" },
            new[] { "temps", "3. Temperatures", "Track and air each within 5 °C of now" },
        };

        List<string> RefMatch() { if (_cfg.RefMatch == null) _cfg.RefMatch = new List<string>(); return _cfg.RefMatch; }

        string MatchLabel()
        {
            var on = MatchOpts.Where(o => RefMatch().Contains(o[0])).Select(o => o[1].Substring(3).ToLowerInvariant()).ToList();
            return on.Count == 0 ? "Conditions: any" : "Match: " + string.Join(", ", on);
        }

        static bool Matches(RefCandidate x, string what, Conditions now)
        {
            switch (what)
            {
                case "wet": return x.Wetness < 0 || (x.Wetness >= 25) == now.IsWet;
                case "rubber": return x.Usage < 0 || Math.Abs(x.Usage - now.UsagePct) <= 20;
                case "temps":
                    return (double.IsNaN(x.TrackTemp) || double.IsNaN(now.TrackTempC) || Math.Abs(x.TrackTemp - now.TrackTempC) <= 5)
                        && (double.IsNaN(x.AirTemp) || double.IsNaN(now.AirTempC) || Math.Abs(x.AirTemp - now.AirTempC) <= 5);
                default: return true;
            }
        }

        UIElement[] BuildReferencePage()
        {
            var now = Card("Current reference", "What your driving is compared with right now.");
            _refNow = new TextBlock { FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            Body(now).Children.Add(_refNow);

            var sug = Card("Suggested reference", "Based on how you drive: your racing line, brake points, gears and corner speeds, and how consistent you are.");
            _sugTitle = new TextBlock { FontSize = 14.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Text = "Press 'Check my driving' to get a suggestion." };
            _sugReason = new TextBlock { Foreground = BodyTextB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };
            Body(sug).Children.Add(_sugTitle);
            Body(sug).Children.Add(_sugReason);
            var sr = Row();
            _checkBtn = Btn("Check my driving", RunRefAdvice, true);
            sr.Children.Add(_checkBtn);
            _useSugBtn = Btn("Use this suggestion", UseSuggestion);
            _useSugBtn.IsEnabled = false;
            sr.Children.Add(_useSugBtn);
            Body(sug).Children.Add(sr);

            var c = Card("Choose reference laps", ChooseDescIRacing);
            _candDesc = (TextBlock)((StackPanel)c.Child).Children[1];
            var r1 = Row();
            _searchG61Btn = Btn("Search Garage 61", SearchCandidates, true);
            r1.Children.Add(_searchG61Btn);
            _lmuImportBtn = Btn("Import telemetry", ImportLmu, true);
            _lmuImportBtn.ToolTip = "Laps from the game's own recordings (UserData\\Telemetry\\*.duckdb): yours, or files friends send you";
            r1.Children.Add(_lmuImportBtn);
            r1.Children.Add(Btn("Add CSV files", () => { LoadCsv(); RefreshCandidates(); }));
            // which conditions a lap must match, in priority order; ticked by default: wet / dry, rubber, temperatures
            _matchBtn = new Dropdown(MatchLabel()) { KeepOpen = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            _matchBtn.Items = () => MatchOpts.Select(o => new DropItem
            {
                Text = o[1], Sub = o[2], Checked = RefMatch().Contains(o[0]),
                OnPick = () =>
                {
                    var m = RefMatch();
                    if (m.Contains(o[0])) m.Remove(o[0]); else m.Add(o[0]);
                    // keep the priority order
                    _cfg.RefMatch = MatchOpts.Select(p => p[0]).Where(m.Contains).ToList();
                    _cfg.Save();
                    _matchBtn.Content = MatchLabel() + "  ▾";
                    RenderCandidates();
                }
            }).ToList();
            r1.Children.Add(_matchBtn);
            Body(c).Children.Add(r1);
            var r2 = Row();
            r2.Children.Add(new TextBlock { Text = "Sort by", Foreground = DimB, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            foreach (var s in new[] { new[] { "time", "Lap time" }, new[] { "cond", "Closest conditions" }, new[] { "ir", "Sports car iRating" }, new[] { "date", "Newest" } })
            {
                var key = s[0];
                var sb = Btn(s[1], () => { _candSort = key; RenderCandidates(); });
                if (key == "ir") { _sortIrBtn = sb; sb.ToolTip = IrNote; }
                r2.Children.Add(sb);
            }
            Body(c).Children.Add(r2);
            _candInfo = new TextBlock { Foreground = DimB, Margin = new Thickness(0, 8, 0, 6), TextWrapping = TextWrapping.Wrap };
            Body(c).Children.Add(_candInfo);
            _candRows = new StackPanel();
            Body(c).Children.Add(_candRows);
            var r3 = Row(); r3.Margin = new Thickness(0, 12, 0, 0);
            r3.Children.Add(Btn("Use selected as reference", () => UseCandidates(false), true));
            _ghostUseBtn = Btn("Use selected and install ghost", () => UseCandidates(true));
            r3.Children.Add(_ghostUseBtn);
            Body(c).Children.Add(r3);
            ShowRefSourcesFor(_ctl.Coach.Ctx);
            return new UIElement[] { now, sug, c };
        }

        const string ChooseDescIRacing = "Tick 1 lap, or 3 to 5 laps from different drivers to use them as a group. Laps from Garage 61 are downloaded when you use them.";
        TextBlock _candDesc;
        Button _searchG61Btn, _ghostUseBtn, _sortIrBtn, _lmuImportBtn;

        /// Picks LMU telemetry recordings and imports their complete laps as reference laps for this car and track.
        void ImportLmu()
        {
            var ctx = _ctl.Coach.Ctx;
            if (ctx == null || ctx.Sim != Sims.Lmu) { _candInfo.Text = "Open an LMU session first: drive, or pick one on the Telemetry page."; return; }
            string folder = LmuDuckDb.TelemetryFolder();
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "LMU telemetry (*.duckdb)|*.duckdb", Multiselect = true,
                Title = "Pick LMU telemetry recordings for " + ctx.TrackDisplay + " (turn on telemetry recording in LMU to get them)",
                InitialDirectory = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (dlg.ShowDialog(this) != true) return;
            var files = dlg.FileNames;
            _lmuImportBtn.IsEnabled = false;
            _candInfo.Text = "Reading " + files.Length + (files.Length == 1 ? " recording..." : " recordings...");
            Task.Run(() =>
            {
                int n = 0;
                foreach (var f in files) { try { n += _ctl.ImportLmuTelemetry(f); } catch (Exception ex) { _ctl.Log("Could not import " + Path.GetFileName(f) + ": " + ex.Message); } }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _lmuImportBtn.IsEnabled = true;
                    RefreshCandidates();
                    _candInfo.Text = (n == 0 ? "No laps imported. The Log page says why." : n + (n == 1 ? " lap" : " laps") + " imported. Tick one, or 3 to 5, and use them as the reference.") + " " + _candInfo.Text;
                }));
            });
        }

        /// Garage 61, iRating and ghosts only exist for iRacing; in the other sims the list is your own laps plus CSV laps you add.
        void ShowRefSourcesFor(SessionContext ctx)
        {
            // what's shown follows the picked game (its own tab), not other games
            string game = Game;
            bool g61 = Sims.HasGarage61(game), lmu = game == Sims.Lmu;
            var vis = g61 ? Visibility.Visible : Visibility.Collapsed;
            if (_searchG61Btn != null) _searchG61Btn.Visibility = vis;
            if (_sortIrBtn != null) _sortIrBtn.Visibility = vis;
            if (_lmuImportBtn != null) _lmuImportBtn.Visibility = lmu ? Visibility.Visible : Visibility.Collapsed;
            if (_ghostUseBtn != null) _ghostUseBtn.Visibility = Sims.HasGhost(game) ? Visibility.Visible : Visibility.Collapsed;
            if (!g61 && _candSort == "ir") _candSort = "time";
            if (_candDesc != null) _candDesc.Text = g61 ? ChooseDescIRacing :
                "The list has your 10 fastest recorded laps plus any CSV laps you add, for example a friend's GhostCoach lap. " +
                (lmu ? "It also records the fastest lap of every other driver in your class (AI or online) during the session, " +
                    "when it is no more than 5% slower than your best. 'Import telemetry' adds laps from the game's own recordings: yours, or a file a friend sends you. " : "") +
                (lmu ? "Tick 1 lap, or 3 to 5 laps to use them as a group." : "Tick 1 lap, or 3 to 5 of your best laps to use them as a group.");
        }

        /// Source column: Garage 61, your lap, a lap recorded from another LMU car, or a file on this PC.
        static string SourceText(RefCandidate x)
        {
            if (x.Origin == "lmu-ai" || x.Origin == "lmu-online")
            {
                bool now = FieldLapStore.RecordedThisRun(x.File);
                string t = (now ? "This session, " : "Earlier session, ") + (x.Origin == "lmu-ai" ? "AI" : "online");
                if (!now && x.Date.Length > 0) t += ", " + x.Date;
                if (x.NoPedals) t += ", no pedal data";
                return t;
            }
            return (x.Source == "g61" ? "Garage 61" : x.Source == "own" ? "Your lap" : "On this PC") + (x.Ghost ? ", ghost" : "") +
                   (x.Date.Length > 0 && x.Source != "own" ? ", " + x.Date : "");
        }

        TextBlock _sugTitle, _sugReason;
        Button _checkBtn, _useSugBtn;
        RefAdvice _advice;

        /// Your clean laps for this car/track: iRacing telemetry files (with GPS) plus GhostCoach's saved laps.
        List<LapTrace> LoadOwnLaps(SessionContext ctx, double len, LapHistory hist, List<string> ignored)
        {
            var laps = new List<LapTrace>();
            foreach (var f in IbtReader.FilesFor(ctx, 8))
                if (!ignored.Contains(Path.GetFileName(f))) laps.AddRange(IbtReader.ReadLaps(f, len));
            if (hist != null && Directory.Exists(hist.LapsDir))
                foreach (var f in Directory.GetFiles(hist.LapsDir, "*.csv"))
                {
                    try
                    {
                        string info; var t = LapTrace.FromCsv(File.ReadAllText(f), len, out info);
                        if (!laps.Any(x => Math.Abs(x.LapTime - t.LapTime) < 0.05)) laps.Add(t);
                    }
                    catch { }
                }
            return laps;
        }

        void RunRefAdvice()
        {
            var co = _ctl.Coach; var ctx = co.Ctx;
            if (ctx == null || co.Ref == null) { _sugTitle.Text = "Join a session, or open a past one on the Telemetry page, first."; return; }
            if (_cands.Count == 0) RefreshCandidates();
            _checkBtn.IsEnabled = false; _useSugBtn.IsEnabled = false;
            _sugTitle.Text = "Comparing your laps with each reference lap...";
            _sugReason.Text = "";
            var cands = _cands.ToList(); var corners = co.Corners.ToList(); double len = co.Ref.LengthM;
            var hist = co.History; var ignored = _cfg.IgnoredIbt.ToList();
            Task.Run(() =>
            {
                RefAdvice adv;
                try { adv = RefAdvisor.Analyze(LoadOwnLaps(ctx, len, hist, ignored), cands, corners, len); }
                catch (Exception ex) { adv = new RefAdvice { Title = "Couldn't check your driving", Reason = ex.Message }; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _advice = adv;
                    _checkBtn.IsEnabled = true;
                    _sugTitle.Text = adv.Title;
                    var extra = adv.YourLaps > 0 && !double.IsNaN(adv.BrakeSpread)
                        ? string.Format(CultureInfo.InvariantCulture, "\nYour consistency over {0} laps: brake points vary about ±{1:0} m{2}.", adv.YourLaps, adv.BrakeSpread,
                            double.IsNaN(adv.LineSpread) ? "" : ", your line about " + adv.LineSpread.ToString("0.0", CultureInfo.InvariantCulture) + " m")
                        : "";
                    _sugReason.Text = adv.Reason + extra;
                    _useSugBtn.IsEnabled = adv.Pick != null;
                    _useSugBtn.Content = adv.Mode == "group" ? "Keep the group" : "Use this suggestion";
                    if (adv.Mode == "group") _useSugBtn.IsEnabled = false;
                    RenderCandidates();
                }));
            });
        }

        async void UseSuggestion()
        {
            if (_advice == null || _advice.Pick == null) return;
            _candInfo.Text = "Setting up the suggested reference...";
            await _ctl.UseCandidates(new List<RefCandidate> { _advice.Pick }, null);
            RefreshCandidates();
        }

        void RefreshCandidates()
        {
            var keep = _cands.Where(x => x.Source == "g61").ToList();
            var local = _ctl.LocalCandidates();
            _cands = local.Concat(keep.Where(g => !local.Any(l => l.LapId == g.LapId))).ToList();
            RenderCandidates();
        }

        async void SearchCandidates()
        {
            if (string.IsNullOrEmpty(_cfg.Token)) { _candInfo.Text = "Add your Garage 61 token on the iRacing page to search all laps. Laps already on this PC are listed below."; return; }
            _candInfo.Text = "Searching Garage 61...";
            try
            {
                var found = await _ctl.SearchGarage61();
                var local = _ctl.LocalCandidates();
                _cands = local.Concat(found.Where(g => !local.Any(l => l.LapId == g.LapId))).ToList();
                RenderCandidates();
            }
            catch (Exception ex) { _candInfo.Text = Garage61Client.Friendly(ex) + " Laps already on this PC are listed below."; RenderCandidatesKeepInfo(); }
        }

        void RenderCandidatesKeepInfo() { string keep = _candInfo.Text; RenderCandidates(); _candInfo.Text = keep; _candInfo.Foreground = WarnB; }

        void RenderCandidates()
        {
            if (_candInfo != null) _candInfo.Foreground = DimB;
            if (_candRows == null) return;
            var ctx = _ctl.Coach.Ctx;
            var s = _ctl.Coach.Snapshot();
            _refNow.Text = s.Ref == null ? "No reference loaded" : s.RefLabel + (s.Ref.NoPedals ? "\nNo pedal data: the coach compares speed and the racing line only." : "");
            _candRows.Children.Clear();
            ShowRefSourcesFor(ctx);
            if (ctx == null) { _candInfo.Text = "Start a session in your sim, or open a past one on the Telemetry page."; return; }
            var cond = _ctl.Coach.LiveCond;
            if (double.IsNaN(cond.TrackTempC) || cond.TrackTempC == 0) cond = ctx.StaticConditions;
            // the ticked conditions; if no lap matches them all, drop the lowest priority ones until some do
            var want = MatchOpts.Select(o => o[0]).Where(RefMatch().Contains).ToList();
            var dropped = new List<string>();
            List<RefCandidate> matched = _cands.ToList();
            while (true)
            {
                var c0 = cond; var w0 = want.ToList();
                matched = _cands.Where(x => w0.All(w => Matches(x, w, c0))).ToList();
                if (matched.Count > 0 || want.Count == 0 || _cands.Count == 0) break;
                dropped.Insert(0, MatchOpts.First(o => o[0] == want[want.Count - 1])[1].Substring(3).ToLowerInvariant());
                want.RemoveAt(want.Count - 1);
            }
            IEnumerable<RefCandidate> list = matched;
            switch (_candSort)
            {
                case "cond": list = list.OrderBy(x => x.CondDiff(cond)); break;
                case "ir": list = list.OrderByDescending(x => x.IRating); break;
                case "date": list = list.OrderByDescending(x => x.Date); break;
                default: list = list.OrderBy(x => double.IsNaN(x.LapTime) ? 1e9 : x.LapTime); break;
            }
            var items = list.ToList();
            int hidden = _cands.Count - items.Count;
            _candInfo.Text = items.Count + (items.Count == 1 ? " lap" : " laps") + (hidden > 0 ? " (" + hidden + " in other conditions hidden)" : "") + ". Your conditions now: " + cond + "." +
                             (dropped.Count > 0 ? "\nNo laps match " + string.Join(" and ", dropped) + " as well, so " + (dropped.Count == 1 ? "that is" : "those are") + " ignored for now." : "");

            if (items.Count == 0 && !Sims.HasGarage61(ctx.Sim))
                _candInfo.Text = "No laps yet. Drive a few clean laps and they show up here, or add CSV laps. Your conditions now: " + cond + ".";
            _irCols = Sims.HasGarage61(ctx.Sim);
            var head = CandRow(null, true, cond);
            _candRows.Children.Add(head);
            foreach (var x in items) _candRows.Children.Add(CandRow(x, false, cond));
        }

        /// Garage 61 gives one rating per lap: the driver's sports car iRating, whatever car the lap was in (checked
        /// 2026-12 against a formula lap). It has no per-category ratings, so the column says what it really is.
        const string IrNote = "The driver's sports car iRating, as Garage 61 reports it. Garage 61 gives this one rating for every lap, even in formula, oval or dirt cars, so it's only a rough guide to skill in other categories.";

        UIElement CandRow(RefCandidate x, bool header, Conditions cond)
        {
            var g = new Grid { Margin = new Thickness(0, header ? 0 : 1, 0, 1) };
            // LMU has no iRating, rubber or setup columns but longer source texts ("This session, online, no pedal data")
            var wctx = _ctl.Coach.Ctx;
            var widths = !_irCols && wctx != null && wctx.Sim == Sims.Lmu ? new[] { 56, 86, 200, 0, 110, 150, 0, 0, 280, 140 }
                                                                          : new[] { 56, 86, 140, 100, 110, 150, 110, 90, 130, 140 };
            // the Source column takes whatever width is left, so its text isn't cut off on a wide window
            for (int i = 0; i < widths.Length; i++)
                g.ColumnDefinitions.Add(i == 8 ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = widths[i] }
                                               : new ColumnDefinition { Width = new GridLength(widths[i]) });
            Action<int, UIElement> put = (col, e) => { Grid.SetColumn(e, col); g.Children.Add(e); };
            Func<string, Brush, TextBlock> cell = (t, b) => new TextBlock { Text = t, Foreground = b ?? TextB, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            if (header)
            {
                string[] h = { "", "Lap", "Driver", _irCols ? "Sports car iR" : "", "Track / air", "Sky, wet", _irCols ? "Rubber" : "", _irCols ? "Setup" : "", "Source", "Match to you" };
                for (int i = 0; i < h.Length; i++) { var t = cell(h[i], DimB); t.FontWeight = FontWeights.SemiBold; if (i == 3 && _irCols) t.ToolTip = IrNote; put(i, t); }
                return g;
            }
            var cb = new CheckBox { IsChecked = x.Selected, Margin = new Thickness(0, 4, 0, 4) };
            cb.Checked += (s, e) => x.Selected = true;
            cb.Unchecked += (s, e) => x.Selected = false;
            put(0, cb);
            var lt = cell(double.IsNaN(x.LapTime) ? "-" : GhostInstaller.FormatLapTime(x.LapTime), null); lt.FontWeight = FontWeights.SemiBold; put(1, lt);
            DateTime ownWhen = DateTime.MinValue;
            bool ownDate = x.Source == "own" && DateTime.TryParseExact(x.Date, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out ownWhen);
            var drv = cell(ownDate ? "You, " + ownWhen.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) : x.Driver, null);
            if (x.Car.Length > 0) drv.ToolTip = x.Car;
            put(2, drv);
            var irc = cell(x.IRating > 0 ? x.IRating.ToString() : _irCols ? "-" : "", DimB);
            if (x.IRating > 0) irc.ToolTip = IrNote;
            put(3, irc);
            double d = x.CondDiff(cond);
            Brush cc = double.IsNaN(x.TrackTemp) ? DimB : d < 1 ? GoodB : d < 2.5 ? WarnB : BadB;
            put(4, cell(double.IsNaN(x.TrackTemp) ? "-" : x.TrackTemp.ToString("0.#") + " / " + (double.IsNaN(x.AirTemp) ? "-" : x.AirTemp.ToString("0.#")) + " °C", cc));
            string sky = RefCandidate.Sky(x.Clouds), wet = x.Wetness < 0 ? "" : x.Wetness < 25 ? "dry" : "wet " + x.Wetness + "%";
            put(5, cell((sky + (sky.Length > 0 && wet.Length > 0 ? ", " : "") + wet).Trim().Length == 0 ? "-" : sky + (sky.Length > 0 && wet.Length > 0 ? ", " : "") + wet, DimB));
            if (_irCols)
            {
                put(6, cell(RefCandidate.Rubber(x.Usage).Length == 0 ? "-" : RefCandidate.Rubber(x.Usage), DimB));
                put(7, cell(x.Setup.Length == 0 ? "-" : x.Setup, DimB));
            }
            var srcCell = cell(SourceText(x), x.Source == "g61" ? AccentB : x.NoPedals ? WarnB : DimB);
            if (x.NoPedals) srcCell.ToolTip = "This car sent no brake or throttle data. The coach compares speed and the racing line only.";
            put(8, srcCell);
            double match;
            bool suggested = _advice != null && _advice.Pick != null && _advice.Pick.Key == x.Key;
            if (_advice != null && _advice.Match.TryGetValue(x.Key, out match))
            {
                var mt = cell(match.ToString("0") + "%" + (suggested ? "  Suggested" : ""), suggested ? GoodB : match >= 60 ? TextB : DimB);
                if (suggested) mt.FontWeight = FontWeights.Bold;
                put(9, mt);
            }
            else put(9, cell(x.Source == "g61" ? "download to compare" : "-", DimB));
            return new Border { Child = g, Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(6), Background = x.Selected ? B("#1F2633") : Brushes.Transparent };
        }

        async void UseCandidates(bool ghost)
        {
            var picked = _cands.Where(x => x.Selected).ToList();
            if (picked.Count == 0) { _candInfo.Text = "Tick the laps you want to use first."; return; }
            RefCandidate ghostFrom = null;
            if (ghost)
            {
                ghostFrom = picked.Where(x => x.Ghost && x.Source == "g61").OrderBy(x => x.LapTime).Skip(picked.Count(x => x.Ghost) / 2).FirstOrDefault();
                if (ghostFrom == null) _ctl.Log("None of the picked laps has a Garage 61 ghost available, so no ghost was installed.");
            }
            _candInfo.Text = "Setting up the reference...";
            await _ctl.UseCandidates(picked, ghostFrom);
            RefreshCandidates();
        }

        // ---------------- Laps page ----------------
        StackPanel _lapRows, _ibtRows;
        Border _ibtCard;
        TextBlock _lapsInfo;
        readonly List<KeyValuePair<CheckBox, LapRecord>> _lapChecks = new List<KeyValuePair<CheckBox, LapRecord>>();

        UIElement[] BuildLapsPage()
        {
            var c = Card("Your laps on this car and track", "Laps GhostCoach recorded. Deleting them removes them from your patterns, best lap and saved traces.");
            _lapsInfo = new TextBlock { Foreground = DimB, Margin = new Thickness(0, 0, 0, 8) };
            Body(c).Children.Add(_lapsInfo);
            var r = Row();
            r.Children.Add(Btn("Select all", () => SelectLaps(l => true)));
            r.Children.Add(Btn("Select today", () => SelectLaps(l => When(l).Date == DateTime.Today)));
            r.Children.Add(Btn("Select ignored", () => SelectLaps(l => !l.Valid)));
            r.Children.Add(Btn("Select none", () => SelectLaps(l => false)));
            var del = Btn("Delete selected", DeleteSelectedLaps);
            del.Background = B(Theme.Bad); del.BorderBrush = B(Theme.Bad);
            r.Children.Add(del);
            Body(c).Children.Add(r);
            _lapRows = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            Body(c).Children.Add(_lapRows);

            var ib = Card("iRacing telemetry sessions", "Used for your racing line on the map, section times and setup analysis. Switch a session off to leave it out. Files are never deleted.");
            _ibtCard = ib;
            _ibtRows = new StackPanel();
            Body(ib).Children.Add(_ibtRows);

            var sc = Card("Sector times", "Your all-time best of each sector, your best lap's sectors and the optimal lap (all best sectors added up), kept per car and track, separately for wet and dry. " +
                (Game == Sims.Lmu ? "Sectors are the game's own three." :
                 "Sectors follow iRacing's sector lines for the track when GhostCoach knows them (from your iRacing sessions and telemetry files, plus Monza, Spa, Suzuka and Snetterton built in), " +
                 (Game == Sims.AcEvo ? "otherwise the lap is split into three equal parts." : "otherwise the game's own sectors.")) +
                " You can set your own sector lines for any track with Edit sector lines.");
            _sectorCard = sc;
            _sectorLinesInfo = new TextBlock { Foreground = DimB, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
            Body(sc).Children.Add(_sectorLinesInfo);
            _sectorRows = new StackPanel();
            Body(sc).Children.Add(_sectorRows);
            var sr = Row();
            sr.Children.Add(Btn("Edit sector lines", OpenSectorEditor, true));
            var reset = Btn("Reset sector bests", () =>
            {
                if (MessageBox.Show(this, "Forget your all-time sector bests and best lap for this car and track? Your recorded laps aren't touched.", "GhostCoach",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) { _ctl.Sectors.ResetBests(); RefreshLaps(); }
            });
            sr.Children.Add(reset);
            Body(sc).Children.Add(sr);
            var page = new List<UIElement>();
            if (SectorTimer.Supported(Game)) page.Add(sc);
            else
            {
                // iRacing shows its own sector times; GhostCoach's lines only drive the optimal-lap delta there
                var il = Card("Sector lines", "iRacing shows its own sector times. GhostCoach times sectors too, for the delta to your optimal lap (your best sectors), " +
                    "using iRacing's sector lines unless you set your own here.");
                var ir = Row();
                ir.Children.Add(Btn("Edit sector lines", OpenSectorEditor, true));
                Body(il).Children.Add(ir);
                page.Add(il);
            }
            page.Add(c);
            if (Sims.HasIbt(Game)) page.Add(ib);     // .ibt files are iRacing's
            return page.ToArray();
        }

        Border _sectorCard;
        StackPanel _sectorRows;
        TextBlock _sectorLinesInfo;
        SectorEditorWindow _sectorEditor;

        void OpenSectorEditor()
        {
            if (_sectorEditor != null && _sectorEditor.IsLoaded) { _sectorEditor.Activate(); return; }
            try
            {
                _sectorEditor = new SectorEditorWindow(_ctl, Game) { Owner = this };
                _sectorEditor.Closed += (o, e) => { _sectorEditor = null; RefreshSectors(); };
                _sectorEditor.Show();
            }
            catch (Exception ex) { _ctl.Log("Could not open the sector editor: " + ex.Message); }
        }

        // ---------------- Active reset ----------------
        UIElement BuildActiveResetCard()
        {
            var c = Card("Active reset", "Set a point on track and jump back to it with the same speed, heading and gear, to practise one corner or sector again and again.");
            var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left };
            Body(c).Children.Add(info);
            var row = Row();
            Button install = null, remove = null;
            Action refresh = () =>
            {
                string ac = ActiveReset.AcDir();
                if (ac == null) { info.Text = "Assetto Corsa wasn't found in your Steam libraries."; install.IsEnabled = remove.IsEnabled = false; return; }
                if (!ActiveReset.CspInstalled(ac)) { info.Text = "Assetto Corsa needs Custom Shaders Patch (CSP) for this. Install CSP with Content Manager, then come back."; install.IsEnabled = remove.IsEnabled = false; return; }
                int v = ActiveReset.InstalledVersion(ac);
                install.Content = v == 0 ? "Install in Assetto Corsa" : v < ActiveReset.Version ? "Update the app" : "Reinstall";
                install.IsEnabled = true; remove.IsEnabled = v > 0;
                info.Text = (v == 0 ? "Not installed. " : "Installed. ") +
                    "In AC (single player), open the app \"GhostCoach Active Reset\" from the apps bar on the right. Click each box and press the wheel button you want: one sets the point, one resets to it. " +
                    "Then you can close the window: the buttons keep working. Resetting invalidates the lap, and GhostCoach ignores that lap.";
            };
            install = Btn("Install in Assetto Corsa", () =>
            {
                try { var ac = ActiveReset.AcDir(); ActiveReset.Install(ac); _ctl.Log("Active reset app installed in " + ActiveReset.AppDir(ac) + ". Restart AC if it's running."); }
                catch (Exception ex) { _ctl.Log("Could not install the active reset app: " + ex.Message + " (is Assetto Corsa in Program Files? Try running GhostCoach as administrator once.)"); }
                refresh();
            }, true);
            remove = Btn("Remove", () =>
            {
                try { ActiveReset.Uninstall(ActiveReset.AcDir()); _ctl.Log("Active reset app removed from Assetto Corsa."); }
                catch (Exception ex) { _ctl.Log("Could not remove the active reset app: " + ex.Message); }
                refresh();
            });
            row.Children.Add(install); row.Children.Add(remove);
            Body(c).Children.Add(row);
            refresh();
            return c;
        }

        void RefreshSectors()
        {
            if (_sectorRows == null) return;
            _sectorRows.Children.Clear();
            var ctx = _ctl.Coach.Ctx;
            var s = _ctl.Sectors.State;
            if (_sectorLinesInfo != null)
                _sectorLinesInfo.Text = ctx == null || ctx.Sim != Game || s.Count == 0 ? "" :
                    "Sector lines: " + (s.Custom ? "your own" : s.IRacingLines ? "iRacing's" : s.Equal ? "three equal parts" : "the game's own") + ", " + s.Count + " sectors.";
            if (ctx == null || ctx.Sim != Game || s.Count == 0 || s.AllBest.Length == 0)
            {
                _sectorRows.Children.Add(new TextBlock { Text = "Drive a car and track to record its sector times.", Foreground = DimB });
                return;
            }
            Func<string, double, Brush, UIElement> line = (label, v, b) =>
            {
                var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var a = new TextBlock { Text = label, Foreground = DimB };
                var t = new TextBlock { Text = double.IsNaN(v) ? "-" : (v >= 60 ? GhostInstaller.FormatLapTime(v) : v.ToString("0.000", CultureInfo.InvariantCulture)),
                    FontWeight = FontWeights.SemiBold, Foreground = b ?? TextB };
                Grid.SetColumn(t, 1); g.Children.Add(a); g.Children.Add(t);
                return g;
            };
            for (int k = 0; k < s.Count; k++)
            {
                double best = k < s.AllBest.Length ? s.AllBest[k] : double.NaN;
                double inLap = k < s.BestLapSectors.Length ? s.BestLapSectors[k] : double.NaN;
                string extra = !double.IsNaN(best) && !double.IsNaN(inLap) && inLap - best > 0.0005 ? "   (in your best lap " + inLap.ToString("0.000", CultureInfo.InvariantCulture) + ", " +
                    (inLap - best).ToString("+0.000", CultureInfo.InvariantCulture) + ")" : "";
                var row = (Grid)line("Sector " + (k + 1) + " best", best, B("#BA68FF"));
                if (extra.Length > 0) ((TextBlock)row.Children[1]).Text += extra;
                _sectorRows.Children.Add(row);
            }
            _sectorRows.Children.Add(line("All-time best lap", s.AllBestLap, B("#BA68FF")));
            _sectorRows.Children.Add(line("Optimal lap", s.Optimal, null));
            if (!double.IsNaN(s.AllBestLap) && !double.IsNaN(s.Optimal))
                _sectorRows.Children.Add(new TextBlock { Text = "Your best sectors put together are " + (s.AllBestLap - s.Optimal).ToString("0.000", CultureInfo.InvariantCulture) + " s faster than your best lap.", Foreground = DimB, Margin = new Thickness(0, 6, 0, 8) });
            _sectorRows.Children.Add(line("Best lap this session", s.SessionBestLap, null));
            _sectorRows.Children.Add(line("Optimal this session", s.SessionOptimal, null));
        }

        static DateTime When(LapRecord l)
        {
            DateTime w; return DateTime.TryParse(l.When, CultureInfo.InvariantCulture, DateTimeStyles.None, out w) ? w : DateTime.MinValue;
        }

        void SelectLaps(Func<LapRecord, bool> pick) { foreach (var kv in _lapChecks) kv.Key.IsChecked = pick(kv.Value); }

        void RefreshLaps()
        {
            RefreshSectors();
            _lapRows.Children.Clear(); _lapChecks.Clear(); _ibtRows.Children.Clear();
            var h = _ctl.Coach.History; var ctx = _ctl.Coach.Ctx;
            if (h == null || ctx == null) { _lapsInfo.Text = "Start a session to see laps for that car and track."; return; }
            var laps = h.Laps.ToList();
            _lapsInfo.Text = laps.Count + " laps, " + laps.Count(l => l.Valid) + " counted. Newest first.";
            foreach (var l in Enumerable.Reverse(laps))
            {
                var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cb = new CheckBox { Margin = new Thickness(0, 4, 0, 4) };
                var w = new TextBlock { Text = When(l).ToString("ddd dd MMM  HH:mm:ss", CultureInfo.InvariantCulture), VerticalAlignment = VerticalAlignment.Center };
                var t = new TextBlock { Text = GhostInstaller.FormatLapTime(l.LapTime), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                var st = new TextBlock { Text = l.Valid ? "counted" : "ignored: " + (string.IsNullOrEmpty(l.Reason) ? "invalid" : l.Reason), Foreground = l.Valid ? GoodB : WarnB,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(w, 1); Grid.SetColumn(t, 2); Grid.SetColumn(st, 3);
                g.Children.Add(cb); g.Children.Add(w); g.Children.Add(t); g.Children.Add(st);
                _lapRows.Children.Add(g);
                _lapChecks.Add(new KeyValuePair<CheckBox, LapRecord>(cb, l));
            }
            foreach (var f in IbtReader.FilesFor(ctx, 30))
            {
                string name = Path.GetFileName(f);
                var cb = Toggle(File.GetLastWriteTime(f).ToString("ddd dd MMM  HH:mm", CultureInfo.InvariantCulture),
                    name + "   " + (new FileInfo(f).Length / 1048576.0).ToString("0") + " MB", !_cfg.IgnoredIbt.Contains(name), v =>
                    {
                        _cfg.IgnoredIbt.Remove(name);
                        if (!v) _cfg.IgnoredIbt.Add(name);
                        _cfg.Save();
                        _patterns.View.ReloadIbt();
                    });
                _ibtRows.Children.Add(cb);
            }
            if (_ibtRows.Children.Count == 0) _ibtRows.Children.Add(new TextBlock { Text = "No iRacing telemetry files for this car and track.", Foreground = DimB });
        }

        void DeleteSelectedLaps()
        {
            var h = _ctl.Coach.History;
            var sel = _lapChecks.Where(kv => kv.Key.IsChecked == true).Select(kv => kv.Value).ToList();
            if (h == null || sel.Count == 0) { _lapsInfo.Text = "Select the laps you want to delete first."; return; }
            var ok = MessageBox.Show(this, "Delete " + sel.Count + " laps from your GhostCoach history?\nThis can't be undone. The sim's own files are not touched.",
                "Delete laps", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ok != MessageBoxResult.Yes) return;
            int n = h.Delete(sel);
            _ctl.Log("Deleted " + n + " laps from history for " + (_ctl.Coach.Ctx != null ? _ctl.Coach.Ctx.Describe() : "this car and track") + ".");
            if (_ctl.Coach.Ref != null && _ctl.Coach.Ref.Source == "own")
            {
                if (File.Exists(h.BestLapPath)) _ctl.UseOwnBest();
            }
            _ctl.NotifyInsights();
            _patterns.Refresh();
            RefreshLaps();
        }
    }
}
