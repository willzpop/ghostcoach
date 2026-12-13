// Your own sector lines per game and track (tracks\<track key>\sectors.json under the data folder), and the editor for them:
// the track map drawn from a recorded lap's positions (your laps or reference laps of any car there), with a lap-distance
// bar under it that works without positions too. Click the track or the bar to add a line, drag a line to move it,
// right-click it to remove it. The sector timer uses your lines before iRacing's or the game's own, in every sim.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GhostCoach
{
    public class CustomSectorLines
    {
        public List<double> Starts = new List<double>();   // lap fraction where sectors 2, 3, ... start
        public string Track = "";                           // for people reading the file
        public string Saved = "";
    }

    public static class CustomSectors
    {
        public const int MaxSectors = 20;
        public const double MinGap = 0.004;                 // lines closer than this (of a lap) are merged

        public static string FileFor(SessionContext ctx)
        {
            return Path.Combine(Controller.DataRoot, "tracks", Sims.SafeName(ctx.TrackKey), "sectors.json");
        }

        /// Sorted, inside the lap, no two lines on top of each other, at most MaxSectors sectors; null when no line is left.
        public static double[] Clean(IEnumerable<double> starts)
        {
            if (starts == null) return null;
            var o = new List<double>();
            foreach (var x in starts.Where(v => !double.IsNaN(v) && v > MinGap && v < 1 - MinGap).OrderBy(v => v))
                if (o.Count == 0 || x - o[o.Count - 1] >= MinGap) o.Add(x);
            if (o.Count > MaxSectors - 1) o = o.Take(MaxSectors - 1).ToList();
            return o.Count > 0 ? o.ToArray() : null;
        }

        /// Your sector lines for this session's track, or null (then the default lines are used).
        public static double[] Get(SessionContext ctx)
        {
            if (ctx == null || string.IsNullOrEmpty(ctx.TrackDir)) return null;
            try
            {
                string f = FileFor(ctx);
                if (!File.Exists(f)) return null;
                var c = new JavaScriptSerializer().Deserialize<CustomSectorLines>(File.ReadAllText(f));
                return c != null ? Clean(c.Starts) : null;
            }
            catch { return null; }
        }

        public static void Save(SessionContext ctx, IEnumerable<double> starts)
        {
            var s = Clean(starts);
            if (s == null) throw new InvalidOperationException("A lap needs at least one sector line (two sectors).");
            string f = FileFor(ctx);
            Directory.CreateDirectory(Path.GetDirectoryName(f));
            var c = new CustomSectorLines { Starts = s.Select(x => Math.Round(x, 6)).ToList(), Track = ctx.TrackKey,
                Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) };
            string tmp = f + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(c));
            if (File.Exists(f)) File.Delete(f);
            File.Move(tmp, f);
        }

        /// Back to the default lines (your file is deleted; sector bests for both layouts are kept).
        public static void Reset(SessionContext ctx)
        {
            string f = FileFor(ctx);
            if (File.Exists(f)) File.Delete(f);
        }
    }

    /// The sector editor window for one game; pick any track of that game you've driven.
    public class SectorEditorWindow : Window
    {
        readonly Controller _ctl;
        readonly string _sim;
        readonly SectorMapView _view;
        readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly TextBlock _lines = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontFamily = new FontFamily("Consolas"), FontSize = 12 };
        readonly Dropdown _track;
        readonly Button _save, _reset, _remove, _atCar;
        readonly List<SessionContext> _tracks = new List<SessionContext>();
        SessionContext _ctx;
        bool _custom, _dirty;
        string _defaultSource = "";
        int _mapGen;
        readonly DispatcherTimer _tick;
        internal bool NoPrompts;          // the editor check answers yes to every question
        internal SectorMapView View { get { return _view; } }
        internal SessionContext Track { get { return _ctx; } }
        internal bool MapSearchDone;
        internal void ClickSave() { _save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        internal void ClickReset() { _reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

        static Brush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        static readonly Brush DimB = B(Theme.Dim), TextB = B(Theme.Text), WarnB = B(Theme.Warn);

        public SectorEditorWindow(Controller ctl, string sim)
        {
            _ctl = ctl; _sim = sim;
            Title = "GhostCoach - Sector lines - " + Sims.Name(sim);
            Width = 1060; Height = 820; MinWidth = 700; MinHeight = 560;
            Background = B(Theme.Bg); Foreground = TextB;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
            var top = new StackPanel();
            top.Children.Add(new TextBlock { Text = "Sector lines: " + Sims.Name(sim), FontSize = 18, FontWeight = FontWeights.SemiBold });
            top.Children.Add(new TextBlock { Foreground = DimB, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8),
                Text = "Click the track (or the bar under it) to add a sector line, drag a line to move it, right-click a line to remove it. " +
                       "Sector times, best sectors, the optimal lap and the optimal-lap delta all use these lines. Your own lines keep their own bests, " +
                       "so going back to the default lines brings back the bests you had with those." +
                       (sim == Sims.IRacing ? " iRacing's own timing screens keep iRacing's lines; GhostCoach's delta to the optimal lap uses yours." : "") });
            var bar = new WrapPanel();
            _track = new Dropdown("Track");
            _track.Items = () => _tracks.Select(t => new DropItem
            {
                Text = TrackLabel(t), Sub = File.Exists(CustomSectors.FileFor(t)) ? "your own sector lines" : "default sector lines",
                Checked = _ctx != null && t.TrackKey == _ctx.TrackKey, OnPick = () => Pick(t)
            }).ToList();
            bar.Children.Add(_track);
            _remove = Btn("Remove selected line", () => { _view.RemoveSelected(); });
            _atCar = Btn("Add line at the car", () => { if (!double.IsNaN(LiveHere())) _view.Add(LiveHere()); });
            var even = new Dropdown("Split evenly");
            even.Items = () => Enumerable.Range(2, 9).Select(n => new DropItem { Text = n + " equal sectors", OnPick = () => _view.SetLines(Enumerable.Range(1, n - 1).Select(i => (double)i / n)) }).ToList();
            _reset = Btn("Reset to default", ResetToDefault);
            _save = Btn("Save", () => { SaveNow(); }, true);
            bar.Children.Add(_remove); bar.Children.Add(_atCar); bar.Children.Add(even); bar.Children.Add(_reset); bar.Children.Add(_save);
            top.Children.Add(bar);
            top.Children.Add(_status);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            DockPanel.SetDock(_lines, Dock.Bottom);
            root.Children.Add(_lines);

            _view = new SectorMapView { Margin = new Thickness(0, 10, 0, 0) };
            _view.Changed += () => { _dirty = true; Refresh(); };
            _view.SelectionChanged += Refresh;
            root.Children.Add(new Border { Background = B(Theme.Card), BorderBrush = B(Theme.CardBorder), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = _view, Padding = new Thickness(8) });
            Content = root;

            KeyDown += (o, e) => { if (e.Key == Key.Delete) { _view.RemoveSelected(); e.Handled = true; } };
            Closing += (o, e) =>
            {
                if (!_dirty || NoPrompts) return;
                var r = MessageBox.Show(this, "Save your sector lines for " + TrackLabel(_ctx) + " before closing?", "GhostCoach", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) e.Cancel = true;
                else if (r == MessageBoxResult.Yes && !SaveNow()) e.Cancel = true;
            };
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _tick.Tick += (o, e) => { double p = LiveHere(); _view.LivePct = p; _atCar.IsEnabled = !double.IsNaN(p); };
            Loaded += (o, e) => _tick.Start();
            Closed += (o, e) => _tick.Stop();

            LoadTracks();
            var live = ctl.Coach.Ctx;
            var first = live != null && live.Sim == sim ? _tracks.FirstOrDefault(t => t.TrackKey == live.TrackKey) : null;
            if (first == null) first = _tracks.FirstOrDefault();
            if (first != null) Pick(first);
            else
            {
                _status.Text = "No " + Sims.Name(sim) + " track recorded yet. Drive one lap anywhere and it shows up here.";
                _save.IsEnabled = _reset.IsEnabled = _remove.IsEnabled = _atCar.IsEnabled = even.IsEnabled = _track.IsEnabled = false;
            }
        }

        static Button Btn(string s, Action a, bool primary = false)
        {
            var b = new Button { Content = s, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
            if (primary) b.Style = (Style)Application.Current.FindResource("PrimaryButton");
            b.Click += (o, e) => a();
            return b;
        }

        static string TrackLabel(SessionContext t)
        {
            if (t == null) return "";
            string n = !string.IsNullOrEmpty(t.TrackDisplay) ? t.TrackDisplay : t.TrackDir;
            return n + (string.IsNullOrEmpty(t.TrackConfig) ? "" : ", " + t.TrackConfig);
        }

        /// Where the car is on this track now, or NaN.
        double LiveHere()
        {
            var s = _ctl.Sectors;
            return _ctx != null && s.LiveTrackKey == _ctx.TrackKey ? s.LivePct : double.NaN;
        }

        /// Every track of this game you've driven (any car), the live one too.
        void LoadTracks()
        {
            _tracks.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var live = _ctl.Coach.Ctx;
            if (live != null && live.Sim == _sim && !string.IsNullOrEmpty(live.TrackDir)) { _tracks.Add(live); seen.Add(live.TrackKey); }
            foreach (var c in _ctl.Combos().Where(c => c.Sim == _sim))
            {
                var probe = new SessionContext { Sim = c.Sim, CarPath = c.CarPath, TrackDir = c.TrackDir };
                if (seen.Contains(probe.TrackKey)) continue;
                var ctx = Controller.LoadSessionInfo(probe.ComboDir(Controller.DataRoot, "history")) ?? probe;
                ctx.Sim = c.Sim; ctx.CarPath = c.CarPath; ctx.TrackDir = c.TrackDir;
                if (string.IsNullOrEmpty(ctx.TrackDisplay)) ctx.TrackDisplay = c.TrackDir;
                seen.Add(ctx.TrackKey);
                _tracks.Add(ctx);
            }
            _tracks.Sort((a, b) => ReferenceEquals(a, live) ? -1 : ReferenceEquals(b, live) ? 1 : string.Compare(TrackLabel(a), TrackLabel(b), StringComparison.OrdinalIgnoreCase));
        }

        void Pick(SessionContext t)
        {
            if (_dirty && _ctx != null && t.TrackKey != _ctx.TrackKey)
            {
                var r = MessageBox.Show(this, "Save your sector lines for " + TrackLabel(_ctx) + " first?", "GhostCoach", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) return;
                if (r == MessageBoxResult.Yes && !SaveNow()) return;
            }
            _ctx = t;
            _track.Content = TrackLabel(t) + "  ▾";
            var custom = CustomSectors.Get(t);
            var def = SectorTimer.DefaultLines(t, out _defaultSource);
            _custom = custom != null;
            _view.TrackLengthM = t.TrackLengthM;
            _view.SetLines(custom ?? def ?? new[] { 1 / 3.0, 2 / 3.0 }, false);
            _dirty = false;
            _view.Map = null; _view.MapNote = "Looking for a recorded lap with positions..."; MapSearchDone = false;
            Refresh();
            int gen = ++_mapGen;
            var ctx = t;
            Task.Run(() => FindMap(ctx)).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (gen != _mapGen) return;
                var m = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                _view.Map = m;
                if (m != null && _view.TrackLengthM <= 0) _view.TrackLengthM = m.LengthM;
                _view.MapNote = m != null ? "" : "No recorded lap with track positions here (" + (_sim == Sims.IRacing ? "iRacing's live telemetry has none; load a Garage 61 reference lap for a map" : "drive a full lap first") + "). The bar below works anyway.";
                _view.InvalidateVisual();
                MapSearchDone = true;
                Refresh();
            })));
        }

        void Refresh()
        {
            if (_ctx == null) return;
            var l = _view.Lines;
            int n = l.Count + 1;
            string which = _dirty ? "Edited, not saved yet (" + n + " sectors)." :
                _custom ? "Using your own sector lines (" + n + " sectors). Reset to default goes back to " + DefaultName() + "." :
                "Using the default: " + _defaultSource + " (" + n + " sectors).";
            _status.Text = which + (_ctl.Coach.Ctx != null && _ctl.Coach.Ctx.TrackKey == _ctx.TrackKey && _ctl.Coach.Ctx.Sim == _sim ? "  This is the track you're on: changes apply as soon as you save, from the next lap." : "");
            _status.Foreground = _dirty ? WarnB : DimB;
            double L = _view.TrackLengthM;
            var parts = new List<string>();
            for (int k = 0; k < n; k++)
            {
                double a = k == 0 ? 0 : l[k - 1], b = k == n - 1 ? 1 : l[k];
                parts.Add("S" + (k + 1) + " " + (a * 100).ToString("0.0", CultureInfo.InvariantCulture) + "-" + (b * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %" +
                    (L > 0 ? " (" + ((b - a) * L).ToString("0", CultureInfo.InvariantCulture) + " m)" : ""));
            }
            _lines.Text = string.Join("    ", parts);
            _remove.IsEnabled = _view.Selected >= 0 && l.Count > 1;
            _reset.IsEnabled = _custom || _dirty;
            _save.IsEnabled = _dirty || !_custom;
        }

        string DefaultName()
        {
            return _defaultSource.Contains("iRacing's sector lines") ? "iRacing's sector lines" : _ctx.Sim == Sims.AcEvo ? "three equal parts" : "the game's own sectors";
        }

        bool SaveNow()
        {
            if (_ctx == null) return false;
            try
            {
                CustomSectors.Save(_ctx, _view.Lines);
                _custom = true; _dirty = false;
                _ctl.Sectors.Reload();
                _ctl.Log("Sector lines for " + TrackLabel(_ctx) + " (" + Sims.Short(_ctx.Sim) + ") saved: " + (_view.Lines.Count + 1) + " sectors. Your own lines start with their own sector bests.");
                Refresh();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save the sector lines: " + ex.Message, "GhostCoach", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        void ResetToDefault()
        {
            if (_ctx == null) return;
            if (_custom && !NoPrompts && MessageBox.Show(this, "Go back to " + DefaultName() + " for " + TrackLabel(_ctx) + "? Your own lines are deleted; the sector bests you set with them are kept on disk.",
                "GhostCoach", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                CustomSectors.Reset(_ctx);
                _ctl.Sectors.Reload();
                if (_custom) _ctl.Log("Sector lines for " + TrackLabel(_ctx) + " (" + Sims.Short(_ctx.Sim) + ") back to the default.");
            }
            catch (Exception ex) { MessageBox.Show(this, "Could not reset the sector lines: " + ex.Message, "GhostCoach", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            _dirty = false;
            var map = _view.Map;
            Pick(_ctx);
            if (map != null) { _view.Map = map; _view.MapNote = ""; }
        }

        /// A recorded lap of this track with world positions: your laps first (any car), then reference laps.
        static LapTrace FindMap(SessionContext ctx)
        {
            var files = new List<string>();
            string track = Sims.SafeName(ctx.TrackDir);
            foreach (var kind in new[] { "history", "reference" })
            {
                string top = Path.Combine(Controller.DataRoot, kind);
                if (!ctx.IsIRacing) top = Path.Combine(top, Sims.Folder(ctx.Sim));
                if (!Directory.Exists(top)) continue;
                foreach (var car in Directory.GetDirectories(top))
                {
                    if (ctx.IsIRacing && Path.GetFileName(car).StartsWith("sim-", StringComparison.OrdinalIgnoreCase)) continue;
                    string d = Path.Combine(car, track);
                    if (!Directory.Exists(d)) continue;
                    if (kind == "history")
                    {
                        string laps = Path.Combine(d, "laps");
                        if (Directory.Exists(laps)) files.AddRange(Directory.GetFiles(laps, "*.csv").OrderByDescending(f => f).Take(4));
                        string best = Path.Combine(d, "best_lap.csv");
                        if (File.Exists(best)) files.Add(best);
                    }
                    else files.AddRange(Directory.GetFiles(d, "*.csv").Take(4));
                }
            }
            int tried = 0;
            foreach (var f in files)
            {
                if (++tried > 24) break;
                try
                {
                    string head;
                    using (var r = new StreamReader(f)) { head = (r.ReadLine() ?? "") + "\n" + (r.ReadLine() ?? ""); }
                    if (!head.Contains("Lat")) continue;
                    string info;
                    var t = LapTrace.FromCsv(File.ReadAllText(f), ctx.TrackLengthM, out info);
                    if (t != null && t.HasPos && t.CoveredTo >= LapTrace.N - 10 && !double.IsNaN(t.Lat[0]) && !double.IsNaN(t.Lat[LapTrace.N / 2])) return t;
                }
                catch { }
            }
            return null;
        }
    }

    /// --sector-editor-check <outDir>: for every game, copies one track you've driven (its laps, and reference laps) into a scratch
    /// data folder, opens the editor there, renders it, adds a line, saves, checks the file and the timer, then resets to default.
    public static class SectorEditorCheck
    {
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        public static int Run(string[] args)
        {
            AttachConsole(-1);
            string outDir = args.Length > 1 ? args[1] : Path.GetTempPath();
            Directory.CreateDirectory(outDir);
            string real = Controller.DataRoot;
            string root = Path.Combine(Path.GetTempPath(), "GhostCoachSectorEditor_" + DateTime.Now.Ticks);
            int fails = 0;
            Action<bool, string> check = (ok, what) => { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) fails++; };
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Theme.Apply(app);
            Controller.TestDataRoot = root;
            try
            {
                var cfg = new Config { ReadOnly = true, ShowOverlay = false, ShowCoachOverlay = false, ShowFuelOverlay = false };
                foreach (var sim in Sims.All)
                {
                    // the most recent track of this game with recorded laps (iRacing: one with Garage 61 reference laps, for the map)
                    Controller.TestDataRoot = null;
                    string hist = Path.Combine(real, "history"), refr = Path.Combine(real, "reference");
                    string simTop = sim == Sims.IRacing ? hist : Path.Combine(hist, Sims.Folder(sim));
                    string pick = null;
                    if (Directory.Exists(simTop))
                        foreach (var car in Directory.GetDirectories(simTop).Where(d => sim != Sims.IRacing || !Path.GetFileName(d).StartsWith("sim-")))
                            foreach (var tr in Directory.GetDirectories(car).Where(t => File.Exists(Path.Combine(t, "laps.jsonl"))).OrderByDescending(t => File.GetLastWriteTimeUtc(Path.Combine(t, "laps.jsonl"))))
                            {
                                string rel = tr.Substring(hist.Length + 1);
                                if (sim == Sims.IRacing && !Directory.Exists(Path.Combine(refr, rel))) continue;
                                if (pick == null || File.GetLastWriteTimeUtc(Path.Combine(tr, "laps.jsonl")) > File.GetLastWriteTimeUtc(Path.Combine(hist, pick, "laps.jsonl"))) pick = rel;
                            }
                    Controller.TestDataRoot = root;
                    if (pick == null) { check(false, Sims.Name(sim) + ": no recorded track to try"); continue; }
                    CopyDir(Path.Combine(hist, pick), Path.Combine(root, "history", pick));
                    if (Directory.Exists(Path.Combine(refr, pick))) CopyDir(Path.Combine(refr, pick), Path.Combine(root, "reference", pick));

                    var ctl = new Controller(cfg, null, root);
                    var w = new SectorEditorWindow(ctl, sim) { NoPrompts = true, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
                    w.Show();
                    var until = DateTime.UtcNow.AddSeconds(20);
                    while (!w.MapSearchDone && DateTime.UtcNow < until) w.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
                    var ctx = w.Track;
                    check(ctx != null, Sims.Name(sim) + ": editor opens on " + pick);
                    if (ctx == null) { w.Close(); continue; }
                    // a track whose laps were never saved (no full valid lap) has no map: the bar alone is right there
                    bool anyLaps = Directory.Exists(Path.Combine(root, "history", pick, "laps")) || Directory.Exists(Path.Combine(root, "reference", pick));
                    if (anyLaps) check(w.View.Map != null, Sims.Name(sim) + ": track map from a recorded lap");
                    else Console.WriteLine("info  " + Sims.Name(sim) + ": no saved lap on this track, so no map: the lap-distance bar only");
                    int before = w.View.Lines.Count;
                    w.View.Add(before > 0 && w.View.Lines[0] > 0.1 ? w.View.Lines[0] / 2 : 0.05);
                    w.UpdateLayout();
                    w.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                    var el = (FrameworkElement)w.Content;
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(el);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    string png = Path.Combine(outDir, "sector_editor_" + sim + ".png");
                    using (var fs = File.Create(png)) enc.Save(fs);
                    w.ClickSave();
                    var saved = CustomSectors.Get(ctx);
                    check(saved != null && saved.Length == before + 1 && File.Exists(CustomSectors.FileFor(ctx)),
                        Sims.Name(sim) + ": saved " + (saved == null ? 0 : saved.Length + 1) + " sectors to " + CustomSectors.FileFor(ctx).Substring(root.Length + 1));
                    // the timer picks them up for this track
                    var st = new SectorTimer();
                    var live = new SessionContext { Sim = sim, CarPath = ctx.CarPath, TrackDir = ctx.TrackDir, TrackDisplay = ctx.TrackDisplay, TrackConfig = ctx.TrackConfig, TrackLengthM = ctx.TrackLengthM > 0 ? ctx.TrackLengthM : 4000 };
                    st.Process(new Frame { Connected = true, OnTrack = true, Pct = 0.5, SessionTime = 1, Surface = 3 }, live);
                    check(st.State.Custom && st.State.Count == before + 2, Sims.Name(sim) + ": sector timer uses them (" + st.State.Count + " sectors)");
                    w.ClickReset();
                    check(CustomSectors.Get(ctx) == null && w.View.Lines.Count == before, Sims.Name(sim) + ": reset to default (" + (before + 1) + " sectors)");
                    w.Close();
                    Console.WriteLine("      rendered " + png);
                }
            }
            catch (Exception ex) { check(false, "crashed: " + ex); }
            finally { Controller.TestDataRoot = null; }
            Console.WriteLine(fails == 0 ? "SECTOR EDITOR CHECK PASSED" : "SECTOR EDITOR CHECK: " + fails + " failures");
            return fails;
        }
    }

    /// Track map (when there are positions) plus a lap-distance bar, with the sector lines on both.
    public class SectorMapView : FrameworkElement
    {
        public LapTrace Map;
        public string MapNote = "";
        public double TrackLengthM;
        public event Action Changed = delegate { };
        public event Action SelectionChanged = delegate { };
        readonly List<double> _lines = new List<double>();
        public List<double> Lines { get { return _lines; } }
        public int Selected = -1;
        double _live = double.NaN;
        public double LivePct { get { return _live; } set { if (!(double.IsNaN(value) && double.IsNaN(_live)) && value != _live) { _live = value; InvalidateVisual(); } } }

        int _drag = -1, _hover = -1;
        double _hoverPct = double.NaN;
        Point[] _pts;          // map points per bin on screen (null without a map)
        Rect _bar;
        const double BarH = 34;

        static Brush F(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        static readonly Brush[] SecCol = { F(79, 140, 255), F(46, 204, 113), F(245, 176, 65), F(186, 104, 255), F(235, 77, 75), F(64, 200, 210) };
        static readonly Brush TextB = F(232, 236, 241), Dim = F(154, 163, 175), Car = F(255, 230, 60), Bg = F(17, 20, 26), White = Brushes.White;
        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public SectorMapView() { Focusable = true; ClipToBounds = true; Cursor = Cursors.Arrow; }

        public void SetLines(IEnumerable<double> l, bool edited = true)
        {
            _lines.Clear();
            var c = CustomSectors.Clean(l);
            if (c != null) _lines.AddRange(c);
            Selected = -1; _drag = -1;
            InvalidateVisual();
            if (edited) Changed();
            SelectionChanged();
        }

        public void Add(double pct)
        {
            if (_lines.Count >= CustomSectors.MaxSectors - 1 || pct <= CustomSectors.MinGap || pct >= 1 - CustomSectors.MinGap) return;
            if (_lines.Any(x => Math.Abs(x - pct) < CustomSectors.MinGap)) return;
            _lines.Add(pct); _lines.Sort();
            Selected = _lines.IndexOf(pct);
            InvalidateVisual(); Changed(); SelectionChanged();
        }

        public void RemoveSelected()
        {
            if (Selected < 0 || Selected >= _lines.Count || _lines.Count <= 1) return;
            _lines.RemoveAt(Selected);
            Selected = -1;
            InvalidateVisual(); Changed(); SelectionChanged();
        }

        static FormattedText T(string s, double size, Brush b)
        {
#pragma warning disable 618
            return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, size, b);
#pragma warning restore 618
        }

        int SectorOf(double pct) { int k = 0; while (k < _lines.Count && pct >= _lines[k]) k++; return k; }

        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void RenderCore(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight;
            dc.DrawRectangle(Bg, null, new Rect(0, 0, W, H));
            _bar = new Rect(30, H - BarH - 26, Math.Max(10, W - 60), BarH);
            var mapArea = new Rect(20, 16, Math.Max(10, W - 40), Math.Max(10, _bar.Top - 40));
            _pts = null;
            int N = LapTrace.N;
            if (Map != null && Map.HasPos)
            {
                var xs = new double[N + 1]; var ys = new double[N + 1];
                for (int b = 0; b <= N; b++) { double x, y; Map.PosXY(b, out x, out y); xs[b] = x; ys[b] = y; }
                double x0 = xs.Min(), x1 = xs.Max(), y0 = ys.Min(), y1 = ys.Max();
                double sc = Math.Min(mapArea.Width / Math.Max(1, x1 - x0), mapArea.Height / Math.Max(1, y1 - y0));
                double ox = mapArea.Left + (mapArea.Width - (x1 - x0) * sc) / 2, oy = mapArea.Top + (mapArea.Height - (y1 - y0) * sc) / 2;
                _pts = new Point[N + 1];
                for (int b = 0; b <= N; b++) _pts[b] = new Point(ox + (xs[b] - x0) * sc, oy + (y1 - ys[b]) * sc);    // north up
                // the track, coloured per sector
                int start = 0;
                for (int k = 0; k <= _lines.Count; k++)
                {
                    int end = k < _lines.Count ? (int)Math.Round(_lines[k] * N) : N;
                    var g = new StreamGeometry();
                    using (var c = g.Open())
                    {
                        c.BeginFigure(_pts[start], false, false);
                        for (int b = start + 1; b <= end; b++) c.LineTo(_pts[b], true, false);
                    }
                    g.Freeze();
                    var pen = new Pen(SecCol[k % SecCol.Length], 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                    dc.DrawGeometry(null, pen, g);
                    var mid = _pts[(start + end) / 2];
                    var lab = T("S" + (k + 1), 13, SecCol[k % SecCol.Length]);
                    var nrm = Normal(Math.Max(0, Math.Min(N, (start + end) / 2)));
                    dc.DrawText(lab, new Point(mid.X + nrm.X * 22 - lab.Width / 2, mid.Y + nrm.Y * 22 - lab.Height / 2));
                    start = end;
                }
                // start / finish, then the lines
                DrawTick(dc, 0, White, "S/F", false);
                for (int k = 0; k < _lines.Count; k++) DrawTick(dc, _lines[k], k == Selected || k == _drag ? Car : White, null, k == Selected || k == _hover);
                if (!double.IsNaN(_hoverPct) && _drag < 0 && _hover < 0)
                {
                    var hp = _pts[(int)Math.Round(_hoverPct * N)];
                    dc.DrawEllipse(null, new Pen(White, 1.5), hp, 7, 7);
                }
                if (!double.IsNaN(_live)) dc.DrawEllipse(Car, new Pen(Brushes.Black, 1.5), _pts[(int)Math.Round(Math.Max(0, Math.Min(1, _live)) * N)], 7, 7);
            }
            else
            {
                var t = T(MapNote ?? "", 13, Dim);
                t.MaxTextWidth = Math.Max(50, mapArea.Width - 40);
                dc.DrawText(t, new Point(mapArea.Left + 20, mapArea.Top + mapArea.Height / 2 - 20));
            }

            // the lap-distance bar
            double bx = _bar.Left, bw = _bar.Width;
            for (int k = 0; k <= _lines.Count; k++)
            {
                double a = k == 0 ? 0 : _lines[k - 1], b = k == _lines.Count ? 1 : _lines[k];
                var r = new Rect(bx + a * bw, _bar.Top, Math.Max(0, (b - a) * bw), BarH);
                var c = ((SolidColorBrush)SecCol[k % SecCol.Length]).Color;
                var fill = new SolidColorBrush(Color.FromArgb(90, c.R, c.G, c.B)); fill.Freeze();
                dc.DrawRectangle(fill, null, r);
                var lab = T("S" + (k + 1), 12, TextB);
                if (lab.Width + 4 < r.Width) dc.DrawText(lab, new Point(r.Left + (r.Width - lab.Width) / 2, r.Top + (BarH - lab.Height) / 2));
            }
            for (int i = 0; i <= 10; i++)
            {
                double x = bx + bw * i / 10;
                dc.DrawRectangle(Dim, null, new Rect(x - 0.5, _bar.Bottom, 1, 5));
                string s = (i * 10) + "%" + (TrackLengthM > 0 && i % 5 == 0 && i > 0 ? "  " + (TrackLengthM * i / 10 / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " km" : "");
                var ft = T(s, 10, Dim);
                dc.DrawText(ft, new Point(Math.Min(W - ft.Width - 2, Math.Max(2, x - ft.Width / 2)), _bar.Bottom + 6));
            }
            for (int k = 0; k < _lines.Count; k++)
            {
                double x = bx + _lines[k] * bw;
                bool sel = k == Selected || k == _drag;
                dc.DrawRectangle(sel ? Car : White, null, new Rect(x - (sel || k == _hover ? 2 : 1), _bar.Top - 6, sel || k == _hover ? 4 : 2, BarH + 6));
                dc.DrawEllipse(sel ? Car : White, null, new Point(x, _bar.Top - 8), 5, 5);
            }
            if (!double.IsNaN(_live))
            {
                double x = bx + Math.Max(0, Math.Min(1, _live)) * bw;
                dc.DrawEllipse(Car, new Pen(Brushes.Black, 1.5), new Point(x, _bar.Top + BarH / 2), 6, 6);
            }
            if (!double.IsNaN(_hoverPct))
            {
                var ft = T((_hoverPct * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %" + (TrackLengthM > 0 ? "  " + (_hoverPct * TrackLengthM).ToString("0", CultureInfo.InvariantCulture) + " m" : ""), 12, TextB);
                dc.DrawText(ft, new Point(W - ft.Width - 12, 8));
            }
        }

        /// Unit vector to the left of the direction of travel at a map bin.
        Vector Normal(int b)
        {
            int N = LapTrace.N;
            var d = _pts[Math.Min(N, b + 4)] - _pts[Math.Max(0, b - 4)];
            if (d.Length < 1e-6) return new Vector(0, -1);
            d.Normalize();
            return new Vector(d.Y, -d.X);
        }

        void DrawTick(DrawingContext dc, double pct, Brush b, string label, bool big)
        {
            int bin = (int)Math.Round(Math.Max(0, Math.Min(1, pct)) * LapTrace.N);
            var p = _pts[bin]; var n = Normal(bin);
            double len = big ? 16 : 13;
            dc.DrawLine(new Pen(Brushes.Black, big ? 6 : 5), p - n * len, p + n * len);
            dc.DrawLine(new Pen(b, big ? 3.5 : 2.5), p - n * len, p + n * len);
            dc.DrawEllipse(b, new Pen(Brushes.Black, 1), p + n * len, big ? 6 : 4.5, big ? 6 : 4.5);
            if (label != null)
            {
                var ft = T(label, 11, b);
                var q = p - n * (len + 12);
                dc.DrawText(ft, new Point(q.X - ft.Width / 2, q.Y - ft.Height / 2));
            }
        }

        /// The line under the mouse (map tick or bar marker), or -1.
        int LineAt(Point m)
        {
            for (int k = 0; k < _lines.Count; k++)
            {
                double x = _bar.Left + _lines[k] * _bar.Width;
                if (Math.Abs(m.X - x) <= 7 && m.Y >= _bar.Top - 16 && m.Y <= _bar.Bottom) return k;
                if (_pts != null)
                {
                    int bin = (int)Math.Round(_lines[k] * LapTrace.N);
                    var p = _pts[bin]; var n = Normal(bin);
                    if (DistToSeg(m, p - n * 18, p + n * 18) <= 8) return k;
                }
            }
            return -1;
        }

        static double DistToSeg(Point p, Point a, Point b)
        {
            var ab = b - a; double l2 = ab.LengthSquared;
            double t = l2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, Vector.Multiply(p - a, ab) / l2));
            return (p - (a + t * ab)).Length;
        }

        /// The lap fraction under the mouse: on the bar, or the nearest point of the track on the map (NaN when far from both).
        double PctAt(Point m, bool dragging)
        {
            if (m.X >= _bar.Left - 8 && m.X <= _bar.Right + 8 && m.Y >= _bar.Top - 18 && m.Y <= _bar.Bottom + 8)
                return Math.Max(0, Math.Min(1, (m.X - _bar.Left) / _bar.Width));
            if (_pts == null) return dragging ? Math.Max(0, Math.Min(1, (m.X - _bar.Left) / _bar.Width)) : double.NaN;
            int best = -1; double bd = double.MaxValue;
            for (int b = 0; b <= LapTrace.N; b++)
            {
                double d = (_pts[b] - m).LengthSquared;
                if (d < bd) { bd = d; best = b; }
            }
            if (!dragging && bd > 26 * 26) return double.NaN;
            // where the track crosses itself (or runs alongside), stay near the line being dragged
            if (dragging && _drag >= 0)
            {
                double cur = _lines[_drag]; int cb = (int)Math.Round(cur * LapTrace.N);
                int lo = Math.Max(0, cb - 120), hi = Math.Min(LapTrace.N, cb + 120);
                int nb = -1; double nd = double.MaxValue;
                for (int b = lo; b <= hi; b++) { double d = (_pts[b] - m).LengthSquared; if (d < nd) { nd = d; nb = b; } }
                if (nb >= 0 && nd < bd + 30 * 30) best = nb;
            }
            return (double)best / LapTrace.N;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            var m = e.GetPosition(this);
            int k = LineAt(m);
            if (k >= 0) { Selected = k; _drag = k; CaptureMouse(); InvalidateVisual(); SelectionChanged(); e.Handled = true; return; }
            double p = PctAt(m, false);
            if (!double.IsNaN(p)) Add(p);
            else if (Selected >= 0) { Selected = -1; InvalidateVisual(); SelectionChanged(); }
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var m = e.GetPosition(this);
            if (_drag >= 0 && e.LeftButton == MouseButtonState.Pressed)
            {
                double p = PctAt(m, true);
                if (!double.IsNaN(p))
                {
                    double lo = _drag > 0 ? _lines[_drag - 1] + CustomSectors.MinGap : CustomSectors.MinGap;
                    double hi = _drag < _lines.Count - 1 ? _lines[_drag + 1] - CustomSectors.MinGap : 1 - CustomSectors.MinGap;
                    p = Math.Max(lo, Math.Min(hi, p));
                    if (p != _lines[_drag]) { _lines[_drag] = p; _hoverPct = p; InvalidateVisual(); Changed(); }
                }
                return;
            }
            int h = LineAt(m);
            double hp = h >= 0 ? _lines[h] : PctAt(m, false);
            Cursor = h >= 0 ? Cursors.SizeAll : !double.IsNaN(hp) ? Cursors.Hand : Cursors.Arrow;
            if (h != _hover || !(double.IsNaN(hp) && double.IsNaN(_hoverPct)) && hp != _hoverPct) { _hover = h; _hoverPct = hp; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e) { if (_drag < 0) { _hover = -1; _hoverPct = double.NaN; InvalidateVisual(); } }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag >= 0) { _drag = -1; ReleaseMouseCapture(); InvalidateVisual(); }
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            int k = LineAt(e.GetPosition(this));
            if (k >= 0) { Selected = k; RemoveSelected(); }
            e.Handled = true;
        }
    }
}
