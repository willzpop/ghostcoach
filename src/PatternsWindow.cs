// Telemetry analysis view: zoomable track map with your line vs the fast drivers' lines, telemetry with
// section selection, ranked corners (corner + following straight), and per-corner detail.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    /// The analysis panel (rename bar + view). Hosted in the main window's Telemetry tab.
    public class PatternsPanel : DockPanel
    {
        readonly PatternsView _view;
        readonly Controller _ctl;
        readonly TextBox _name = new TextBox { Width = 200, Margin = new Thickness(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly TextBlock _nameLbl = new TextBlock { Foreground = Brushes.WhiteSmoke, VerticalAlignment = VerticalAlignment.Center };

        public PatternsPanel(Controller ctl)
        {
            _ctl = ctl;
            Background = new SolidColorBrush(Color.FromRgb(16, 18, 22));
            _view = new PatternsView(ctl);
            var bar = new WrapPanel { Margin = new Thickness(16, 10, 16, 0) };

            // review a past car/track (works with the sim closed); the sim tabs above keep each game's sessions apart
            var review = new Dropdown("Review a past session");
            _review = review;
            review.Items = () => ctl.Combos().Where(c => !_tabsOn || c.Sim == _tabSim).Select(c => new DropItem
            {
                Text = c.Label, Sub = c.Laps + " laps, last driven " + c.Last.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture),
                Checked = ctl.Coach.Ctx != null && ctl.Coach.Ctx.CarPath == c.CarPath && ctl.Coach.Ctx.TrackDir == c.TrackDir && ctl.Coach.Ctx.Sim == c.Sim,
                OnPick = () => { ctl.Review(c); _view.ShownIds.Clear(); _view.ReloadIbt(); UpdateNameBox(_view.Selected); }
            }).ToList();
            bar.Children.Add(review);

            // which of your laps to show (up to 4), each with its colour
            var lapsDd = new Dropdown("Your laps to show") { KeepOpen = true };
            lapsDd.Items = () =>
            {
                var shown = _view.Shown;
                var items = new List<DropItem>();
                var med = _view.MedianLap();
                if (med != null)
                {
                    bool on = shown.Contains(med);
                    items.Add(new DropItem
                    {
                        Text = "Your median lap  " + GhostInstaller.FormatLapTime(med.LapTime),
                        Sub = med.Label,
                        Checked = on, Swatch = on ? _view.ColorFor(med) : null,
                        OnPick = () => _view.ToggleShown(PatternsView.MedianId)
                    });
                }
                return items.Concat(_view.OwnLaps.OrderByDescending(l => PatternsView.IsStartLap(l) ? l.Id.Substring(PatternsView.StartPrefix.Length) : l.Id).Select(l =>
                {
                    bool on = shown.Any(x => x.Id == l.Id);
                    return new DropItem
                    {
                        Text = GhostInstaller.FormatLapTime(l.LapTime) + (l == _view.CleanOwnLaps.OrderBy(x => x.LapTime).FirstOrDefault() ? "  (your best)" : PatternsView.IsStartLap(l) ? "  (race start)" : ""),
                        Sub = l.Label + (l.HasPos ? "" : ", no GPS line"),
                        Checked = on, Swatch = on ? _view.ColorFor(shown.First(x => x.Id == l.Id)) : null,
                        OnPick = () => _view.ToggleShown(l.Id)
                    };
                })).ToList();
            };
            bar.Children.Add(lapsDd);
            var reload = new Button { Content = "Reload my iRacing laps" };
            _reload = reload;
            reload.Click += (s, e) => _view.ReloadIbt();
            bar.Children.Add(reload);

            bar.Children.Add(new Border { Width = 18 });
            bar.Children.Add(_nameLbl);
            bar.Children.Add(_name);
            var save = new Button { Content = "Save name" };
            save.Click += (s, e) => SaveName();
            _name.KeyDown += (s, e) => { if (e.Key == Key.Enter) SaveName(); };
            bar.Children.Add(save);
            SetDock(_simTabs, Dock.Top);
            Children.Add(_simTabs);
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            Children.Add(_view);
            _view.SelectionChanged += n => UpdateNameBox(n);
            ctl.OnInsights += () => Dispatcher.BeginInvoke(new Action(() => _view.InvalidateVisual()));
            Loaded += (s, e) => { UpdateNameBox(_view.Selected); RefreshTabs(); };
            IsVisibleChanged += (s, e) => { if (IsVisible) RefreshTabs(); };
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (s, e) =>
            {
                if (!IsVisible) return;
                _view.InvalidateVisual();
                if (CtxSim() != _lastCtxSim) RefreshTabs();     // a session in another sim started
            };
            t.Start();
        }

        // ---------------- sim tabs: one per game that has history, only when there is more than one ----------------
        readonly StackPanel _simTabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 8, 16, 0), Visibility = Visibility.Collapsed };
        Dropdown _review;
        Button _reload;
        string _tabSim, _lastCtxSim;
        bool _tabsOn;

        static Brush Rgb(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        static readonly Brush TabAccent = Rgb(79, 140, 255), TabDim = Rgb(154, 163, 175), TabText = Rgb(232, 236, 241), TabLine = Rgb(52, 58, 70);

        string CtxSim()
        {
            var ctx = _ctl.Coach.Ctx;
            if (ctx == null) return null;
            return string.IsNullOrEmpty(ctx.Sim) ? Sims.IRacing : ctx.Sim;
        }

        /// The sim whose tab is selected (null when the tabs are hidden).
        public string TabSim { get { return _tabsOn ? _tabSim : null; } }

        public void SelectTab(string sim) { _tabSim = sim; RefreshTabs(); }

        public void RefreshTabs()
        {
            var combos = _ctl.Combos();
            var sims = Sims.All.Where(x => combos.Any(c => c.Sim == x)).ToList();
            string ctxSim = CtxSim();
            if (ctxSim != _lastCtxSim) { _lastCtxSim = ctxSim; if (ctxSim != null) _tabSim = ctxSim; }    // follow the sim being driven
            if (_tabSim == null || !sims.Contains(_tabSim))
                _tabSim = ctxSim != null && sims.Contains(ctxSim) ? ctxSim : combos.Count > 0 ? combos[0].Sim : null;   // else the one used last
            _tabsOn = sims.Count > 1;
            _simTabs.Visibility = _tabsOn ? Visibility.Visible : Visibility.Collapsed;
            _simTabs.Children.Clear();
            foreach (var sim in sims)
            {
                string id = sim;
                bool on = id == _tabSim;
                int n = combos.Count(c => c.Sim == id);
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock { Text = Sims.Short(id), FontSize = 14, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? TabText : TabDim });
                label.Children.Add(new TextBlock { Text = n.ToString(CultureInfo.InvariantCulture), FontSize = 11.5, Foreground = TabDim, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                var tab = new Border
                {
                    Child = label, Padding = new Thickness(14, 6, 14, 7), Cursor = Cursors.Hand, Background = Brushes.Transparent,
                    BorderBrush = on ? TabAccent : TabLine, BorderThickness = new Thickness(0, 0, 0, on ? 2 : 1),
                    ToolTip = Sims.Name(id) + ": " + n + (n == 1 ? " car and track" : " cars and tracks")
                };
                tab.MouseLeftButtonUp += (s, e) => SelectTab(id);
                _simTabs.Children.Add(tab);
            }
            if (_reload != null) _reload.Visibility = Sims.HasIbt(ctxSim) ? Visibility.Visible : Visibility.Collapsed;   // .ibt files are iRacing's
            if (_review != null) _review.Content =(_tabsOn ? "Review a past " + Sims.Short(_tabSim) + " session" : "Review a past session") + "  ▾";
        }

        void UpdateNameBox(int n)
        {
            var c = _ctl.Coach.Corners.FirstOrDefault(k => k.Number == n);
            _nameLbl.Text = c == null ? "Corner name:" : "Name for " + c.Name + ":";
            _name.Text = c == null ? "" : c.CustomName;
        }

        void SaveName()
        {
            var co = _ctl.Coach;
            var c = co.Corners.FirstOrDefault(k => k.Number == _view.Selected);
            if (c == null || co.Ctx == null || co.Ref == null) return;
            CornerNames.Rename(c, co.Ctx.TrackKey, co.Ref.LengthM, _name.Text);
            _ctl.Log(c.Name + " named \"" + c.Label + "\" for " + co.Ctx.TrackDisplay);
            _ctl.NotifyInsights();
            _view.InvalidateVisual();
        }

        public void Refresh() { _view.InvalidateVisual(); }
        public PatternsView View { get { return _view; } }
    }

    public class PatternsView : FrameworkElement
    {
        readonly Controller _ctl;
        int _selected = -1;
        public int Selected { get { return _selected; } }
        public event Action<int> SelectionChanged = delegate { };
        readonly List<KeyValuePair<Rect, int>> _hits = new List<KeyValuePair<Rect, int>>();
        readonly Dictionary<string, KeyValuePair<DateTime, LapTrace>> _traceCache = new Dictionary<string, KeyValuePair<DateTime, LapTrace>>();

        static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Card = F(255, 26, 30, 37), TextB = F(255, 232, 236, 240), Dim = F(255, 140, 150, 162), Faint = F(255, 70, 78, 92);
        static readonly Brush Red = F(255, 235, 77, 75), Amber = F(255, 245, 176, 65), Green = F(255, 46, 204, 113), Slate = F(255, 108, 122, 140);
        static readonly Brush Cyan = F(255, 72, 201, 240), RedSoft = F(70, 235, 77, 75), Band = F(70, 190, 198, 210), PanelBg = F(255, 20, 23, 29);
        static readonly Brush AbsOrange = F(255, 255, 165, 40), SectionFill = F(40, 255, 255, 255), TrackSurface = F(255, 48, 54, 64);
        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Mono = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        public PatternsView(Controller ctl) { _ctl = ctl; ClipToBounds = true; }

        FormattedText T(string s, double size, Brush b, Typeface tf, double maxW = 2000, int lines = 1)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
            ft.MaxTextWidth = Math.Max(10, maxW); ft.MaxLineCount = lines; ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }

        /// Text that shrinks (down to minSize) until it fits in maxW over at most `lines` lines; only cut off if even minSize won't fit.
        FormattedText TFit(string s, double size, Brush b, Typeface tf, double maxW, int lines, double minSize)
        {
            for (double sz = size; sz >= minSize - 0.01; sz -= 0.5)
            {
                if (Lines(s, sz, tf, maxW) <= lines) return T(s, sz, b, tf, maxW, lines);
            }
            return T(s, minSize, b, tf, maxW, lines);
        }

        /// How many lines `s` wraps to at this size and width.
        int Lines(string s, double size, Typeface tf, double maxW)
        {
            var full = T(s, size, Dim, tf, maxW, 1000);
            var one = T("Ag", size, Dim, tf, 5000, 1);
            return (int)Math.Round(full.Height / Math.Max(1, one.Height));
        }

        static Brush LossBrush(CornerInsight ci)
        {
            if (ci == null) return Slate;
            return ci.AvgLoss < 0.03 ? Green : ci.AvgLoss < 0.08 ? Amber : Red;
        }

        // ---------------- your laps from iRacing .ibt files (they include GPS) ----------------
        List<LapTrace> _ibtLaps = new List<LapTrace>();
        string _ibtKey = "";
        bool _ibtLoading;

        public void ReloadIbt() { _ibtKey = ""; InvalidateVisual(); }

        void EnsureIbt(SessionContext ctx, double len)
        {
            if (ctx == null || _ibtLoading) return;
            string key = ctx.Key;
            if (key == _ibtKey) return;
            _ibtKey = key;
            if (!Sims.HasIbt(ctx.Sim)) { _ibtLaps = new List<LapTrace>(); return; }    // .ibt files are iRacing only
            _ibtLoading = true;
            Task.Run(() =>
            {
                var laps = new List<LapTrace>();
                try
                {
                    foreach (var f in IbtReader.FilesFor(ctx, 8))
                        if (!_ctl.Cfg.IgnoredIbt.Contains(Path.GetFileName(f))) laps.AddRange(IbtReader.ReadLaps(f, len));
                }
                catch (Exception ex) { _ctl.Log("Could not read iRacing telemetry files: " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _ibtLaps = laps; _ibtLoading = false;
                    if (laps.Count > 0) _ctl.Log("Loaded " + laps.Count + " clean laps with GPS from your iRacing telemetry files (best " +
                        GhostInstaller.FormatLapTime(laps.Min(l => l.LapTime)) + ").");
                    InvalidateVisual();
                }));
            });
        }

        LapTrace LoadTrace(string path)
        {
            if (path == null || !File.Exists(path)) return null;
            var mt = File.GetLastWriteTimeUtc(path);
            KeyValuePair<DateTime, LapTrace> hit;
            if (_traceCache.TryGetValue(path, out hit) && hit.Key == mt) return hit.Value;
            try
            {
                string info;
                var t = LapTrace.FromCsv(File.ReadAllText(path), 0, out info);
                _traceCache[path] = new KeyValuePair<DateTime, LapTrace>(mt, t);
                return t;
            }
            catch { return null; }
        }

        /// All your saved laps: GhostCoach traces (last 30) + clean laps from iRacing telemetry files.
        List<LapTrace> AllOwnLaps()
        {
            var list = new List<LapTrace>(_ibtLaps);
            var h = _ctl.Coach.History;
            // race lap 1 from the grid: listed to look at, never your best or part of the median
            if (h != null && Directory.Exists(h.StartLapsDir))
                foreach (var f in Directory.GetFiles(h.StartLapsDir, "*.csv").OrderBy(x => x))
                {
                    var t = LoadTrace(f);
                    if (t == null) continue;
                    t.Id = StartPrefix + Path.GetFileName(f);
                    DateTime w;
                    t.Label = "Race start lap " + GhostInstaller.FormatLapTime(t.LapTime) +
                        (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out w)
                            ? " (" + w.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + ")" : "");
                    list.Add(t);
                }
            if (h != null && Directory.Exists(h.LapsDir))
                foreach (var f in Directory.GetFiles(h.LapsDir, "*.csv").OrderBy(x => x))
                {
                    var t = LoadTrace(f);
                    if (t == null) continue;
                    t.Id = Path.GetFileName(f);               // unique id per saved lap
                    DateTime w;
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out w))
                        t.Label = "GhostCoach lap " + GhostInstaller.FormatLapTime(t.LapTime) + " (" + w.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + ")";
                    // skip if the same lap is already there from an iRacing file
                    if (!_ibtLaps.Any(x => Math.Abs(x.LapTime - t.LapTime) < 0.05)) list.Add(t);
                }
            OwnLaps = list;
            return list;
        }

        // ---- which of your laps to show (up to 4), each in its own colour ----
        public List<LapTrace> OwnLaps = new List<LapTrace>();
        public const string StartPrefix = "start_";
        public static bool IsStartLap(LapTrace l) { return l != null && l.Id != null && l.Id.StartsWith(StartPrefix); }
        /// Your clean laps (race-start laps left out), for "your best" and the median lap.
        public List<LapTrace> CleanOwnLaps { get { return OwnLaps.Where(l => !IsStartLap(l)).ToList(); } }
        public List<string> ShownIds = new List<string>();     // empty = your best and your most recent lap
        public static readonly Brush[] LapColors = { F(255, 72, 201, 240), F(255, 255, 95, 162), F(255, 163, 230, 53), F(255, 183, 148, 246), F(255, 255, 170, 60), F(255, 240, 240, 240) };
        static readonly Brush AbsDot = F(255, 255, 255, 255);

        public void ToggleShown(string id)
        {
            if (ShownIds.Count == 0) ShownIds = _lastShown.Select(l => l.Id).ToList();
            if (ShownIds.Contains(id)) { ShownIds.Remove(id); _colorOf.Remove(id); }
            else
            {
                if (ShownIds.Count >= LapColors.Length) { _colorOf.Remove(ShownIds[0]); ShownIds.RemoveAt(0); }   // full: drop the oldest pick
                ShownIds.Add(id);
            }
            // update the shown list now, so the menu's ticks and colours are right straight away (not after the next redraw)
            PickShown(OwnLaps, null);
            InvalidateVisual();
        }
        List<LapTrace> _lastShown = new List<LapTrace>();
        public List<LapTrace> Shown { get { return _lastShown; } }

        // each shown lap keeps its colour while it stays shown (unticking another doesn't shift the colours)
        readonly Dictionary<string, int> _colorOf = new Dictionary<string, int>();
        public Brush ColorFor(LapTrace l)
        {
            int k;
            return l != null && _colorOf.TryGetValue(l.Id ?? "", out k) ? LapColors[k % LapColors.Length] : null;
        }

        // ---- your median lap: per-point median of all your clean laps here (needs 3 or more) ----
        public const string MedianId = "median";
        LapTrace _median; string _medianKey = "";
        public LapTrace MedianLap()
        {
            var laps = OwnLaps.Where(l => l != null && l.Id != MedianId && !IsStartLap(l)).ToList();
            if (laps.Count < 3) return null;
            string key = laps.Count + "|" + laps.Sum(l => l.LapTime).ToString("0.000", CultureInfo.InvariantCulture);
            if (key == _medianKey && _median != null) return _median;
            try
            {
                var m = LapTrace.Consensus(laps);
                // the line: only average laps of one kind of position (GPS from .ibt files, or sim world coordinates)
                var pos = laps.Where(l => l.PosIsGps).ToList();
                if (pos.Count == 0) pos = laps.Where(l => l.HasPos).ToList();
                if (pos.Count == 0) { m.Lat = null; m.Lon = null; }
                else
                {
                    m.Lat = new double[LapTrace.N + 1]; m.Lon = new double[LapTrace.N + 1];
                    for (int b = 0; b <= LapTrace.N; b++) { m.Lat[b] = pos.Average(l => l.Lat[b]); m.Lon[b] = pos.Average(l => l.Lon[b]); }
                }
                m.Id = MedianId;
                m.Label = "Typical lap: the middle value of your " + laps.Count + " clean laps at every point";
                _median = m; _medianKey = key;
            }
            catch { _median = null; }
            return _median;
        }

        List<KeyValuePair<LapTrace, Brush>> PickShown(List<LapTrace> own, SessionContext ctx)
        {
            var laps = new List<LapTrace>();
            if (ShownIds.Count > 0) laps = ShownIds.Select(id => id == MedianId ? MedianLap() : own.FirstOrDefault(l => l.Id == id)).Where(l => l != null).ToList();
            if (laps.Count == 0 && own.Count > 0)
            {
                var best = own.OrderBy(l => IsStartLap(l) ? 1 : 0).ThenBy(l => l.LapTime).First();
                laps.Add(best);
                // most recent: newest iRacing file's last clean lap, else the newest GhostCoach lap
                LapTrace last = null;
                if (_ibtLaps.Count > 0) { var nf = _ibtLaps[0].Id.Split('#')[0]; last = _ibtLaps.Where(l => l.Id.StartsWith(nf)).Last(); }
                else last = own.LastOrDefault();
                if (last != null && last != best) laps.Add(last);
            }
            _lastShown = laps;
            // stable colours: keep each lap's colour, give new ones the first free colour
            var ids = new HashSet<string>(laps.Select(l => l.Id ?? ""));
            foreach (var gone in _colorOf.Keys.Where(k => !ids.Contains(k)).ToList()) _colorOf.Remove(gone);
            foreach (var l in laps)
            {
                string id = l.Id ?? "";
                if (_colorOf.ContainsKey(id)) continue;
                int free = Enumerable.Range(0, LapColors.Length).FirstOrDefault(k => !_colorOf.ContainsValue(k));
                _colorOf[id] = free;
            }
            return laps.Select(l => new KeyValuePair<LapTrace, Brush>(l, LapColors[_colorOf[l.Id ?? ""] % LapColors.Length])).ToList();
        }

        // ---------------- interaction state ----------------
        // map
        Rect _mapArea = Rect.Empty;
        double _mapZoom = 1;
        Vector _mapPan;
        Point _mapCenter;
        bool _mapDown, _mapMoved;
        Point _mapDownAt;
        Vector _mapPanAtDown;
        // telemetry
        double _zm0 = double.NaN, _zm1 = double.NaN;
        int _zoomCorner = -1;
        Rect _telArea = Rect.Empty;
        double _telM0, _telM1, _telL;
        bool _panning, _selecting;
        Point _panStart;
        double _panM0, _panM1;
        double _hoverM = double.NaN;
        double _secA = double.NaN, _secB = double.NaN;   // selected section, metres

        double MAt(Point p) { return _telM0 + (p.X - _telArea.Left) / Math.Max(1, _telArea.Width) * (_telM1 - _telM0); }

        void SetZoom(double m0, double m1)
        {
            double span = Math.Max(40, Math.Min(_telL, m1 - m0));
            m0 = Math.Max(0, Math.Min(_telL - span, m0));
            _zm0 = m0; _zm1 = m0 + span; _zoomCorner = _selected;
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_telArea.Contains(p) && _telL > 0)
            {
                double m = MAt(p), k = e.Delta > 0 ? 0.8 : 1.25;
                double span = (_telM1 - _telM0) * k;
                SetZoom(m - (m - _telM0) * k, m - (m - _telM0) * k + span);
                e.Handled = true;
                return;
            }
            if (_mapArea.Contains(p))
            {
                double nz = Math.Max(1, Math.Min(60, _mapZoom * (e.Delta > 0 ? 1.3 : 1 / 1.3)));
                // keep the point under the cursor fixed
                var b = _mapCenter + (p - _mapCenter - _mapPan) / _mapZoom;
                _mapZoom = nz;
                _mapPan = (p - _mapCenter) - (b - _mapCenter) * _mapZoom;
                if (_mapZoom <= 1.001) _mapPan = new Vector();
                e.Handled = true;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            var sp = SplitAt(p);
            if (sp != null)
            {
                if (e.ClickCount == 2)
                {
                    // double-click a gap: back to the default sizes
                    var cfg = _ctl.Cfg; cfg.TelSplitX = cfg.TelSplitLeft = cfg.TelSplitRight = 0; cfg.Save(); InvalidateVisual(); return;
                }
                _splitDrag = sp; CaptureMouse(); return;
            }
            // telemetry panels: click a name to fold or unfold it, drag the gap between two panels to resize them
            foreach (var hit in _panelLabelHits) if (hit.Key.Contains(p)) { ToggleFold(hit.Value); return; }
            var div = DividerAt(p);
            if (div != null)
            {
                _dragUpper = div.Item2; _dragLower = div.Item3; _dragY0 = p.Y;
                _dragWU = Weight(_dragUpper); _dragWL = Weight(_dragLower);
                CaptureMouse(); return;
            }
            if (_telArea.Contains(p))
            {
                if (e.ClickCount == 2) { _zm0 = _zm1 = double.NaN; _secA = _secB = double.NaN; InvalidateVisual(); return; }
                _selecting = true; _secA = _secB = MAt(p); CaptureMouse();
                return;
            }
            if (_stripRect.Contains(p))
            {
                _mapZoom = Math.Max(_mapZoom, 10); _focusCorner = _selected; InvalidateVisual();
                return;
            }
            if (_mapArea.Contains(p))
            {
                if (e.ClickCount == 2) { _mapZoom = 1; _mapPan = new Vector(); InvalidateVisual(); return; }
                _mapDown = true; _mapMoved = false; _mapDownAt = p; _mapPanAtDown = _mapPan; CaptureMouse();
                return;
            }
            Select(p);
        }

        int _focusCorner = -1;
        List<double> _selBrakePts = new List<double>();
        Rect _stripRect = Rect.Empty;     // brake-point chart: click it to zoom the map to that corner

        void Select(Point p)
        {
            foreach (var h in _hits) if (h.Key.Contains(p))
                {
                    _selected = h.Value; _zm0 = _zm1 = double.NaN; _secA = _secB = double.NaN;
                    if (_mapZoom > 2.4 && !_mapArea.Contains(p)) _focusCorner = _selected;   // zoomed map follows the list
                    SelectionChanged(_selected); InvalidateVisual(); return;
                }
        }

        /// For offscreen renders/tests: inject your laps, zoom the map on a corner, select a section.
        public void TestSetup(List<LapTrace> ownLaps, double zoom, int corner, double secA, double secB)
        {
            _ibtLaps = ownLaps; _ibtKey = _ctl.Coach.Ctx != null ? _ctl.Coach.Ctx.Key : "x";
            _mapZoom = zoom; _selected = corner; _focusCorner = corner; _secA = secA; _secB = secB;
        }
        /// Render tests: pretend the mouse is over the telemetry at this many metres.
        public double TestHoverM { set { _hoverM = value; } }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (!_telArea.Contains(p)) return;
            _panning = true; _panStart = p; _panM0 = _telM0; _panM1 = _telM1; CaptureMouse(); Cursor = Cursors.SizeWE;
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (_panning) { _panning = false; ReleaseMouseCapture(); Cursor = Cursors.Arrow; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_splitDrag != null) { DragSplit(p); return; }
            if (_dragUpper != null)
            {
                // move weight from one panel to its neighbour, keeping their total
                double dw = (p.Y - _dragY0) / Math.Max(1, _pxPerWeight), sum = _dragWU + _dragWL, minW = sum * 0.12;
                double wu = Math.Max(minW, Math.Min(sum - minW, _dragWU + dw));
                var cfg = _ctl.Cfg;
                if (cfg.TelWeights == null) cfg.TelWeights = new Dictionary<string, double>();
                cfg.TelWeights[_dragUpper] = wu; cfg.TelWeights[_dragLower] = sum - wu;
                InvalidateVisual();
                return;
            }
            if (_panning)
            {
                double dm = -(p.X - _panStart.X) / Math.Max(1, _telArea.Width) * (_panM1 - _panM0);
                SetZoom(_panM0 + dm, _panM1 + dm);
                return;
            }
            if (_selecting) { _secB = Math.Max(0, Math.Min(_telL, MAt(p))); InvalidateVisual(); return; }
            if (_mapDown)
            {
                if ((p - _mapDownAt).Length > 4) _mapMoved = true;
                if (_mapMoved) { _mapPan = _mapPanAtDown + (p - _mapDownAt); InvalidateVisual(); }
                return;
            }
            double h = _telArea.Contains(p) ? MAt(p) : double.NaN;
            if (!(double.IsNaN(h) && double.IsNaN(_hoverM))) { _hoverM = h; InvalidateVisual(); }
            var sa = SplitAt(p);
            Cursor = sa == "v" ? Cursors.SizeWE : sa != null ? Cursors.SizeNS
                : DividerAt(p) != null ? Cursors.SizeNS
                : _panelLabelHits.Any(x => x.Key.Contains(p)) ? Cursors.Hand
                : _telArea.Contains(p) ? Cursors.Cross : (_mapArea.Contains(p) || _stripRect.Contains(p)) ? Cursors.Hand : Cursors.Arrow;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_splitDrag != null) { _splitDrag = null; ReleaseMouseCapture(); _ctl.Cfg.Save(); return; }
            if (_dragUpper != null) { _dragUpper = _dragLower = null; ReleaseMouseCapture(); _ctl.Cfg.Save(); return; }
            if (_selecting)
            {
                _selecting = false; ReleaseMouseCapture();
                if (Math.Abs(_secB - _secA) < 10) { _secA = _secB = double.NaN; }   // a click, not a selection
                else if (_secB < _secA) { var t = _secA; _secA = _secB; _secB = t; }
                InvalidateVisual();
                return;
            }
            if (_mapDown)
            {
                _mapDown = false; ReleaseMouseCapture();
                if (!_mapMoved) Select(p);
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e) { _hoverM = double.NaN; InvalidateVisual(); }

        // ---------------- render ----------------
        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void RenderCore(DrawingContext dc)
        {
            _hits.Clear();
            double W = ActualWidth, H = ActualHeight;
            dc.DrawRectangle(F(255, 16, 18, 22), null, new Rect(0, 0, W, H));
            var coach = _ctl.Coach;
            var refLap = coach.Ref;
            var corners = coach.Corners;
            if (refLap == null || corners.Count == 0)
            {
                dc.DrawText(T("Join a session with a reference loaded to see the track map and your patterns.", 16, Dim, Font), new Point(24, 24));
                return;
            }
            EnsureIbt(coach.Ctx, refLap.LengthM);
            var ins = coach.Insights ?? new Dictionary<int, CornerInsight>();
            List<LapRecord> laps;
            try { laps = coach.History == null ? new List<LapRecord>() : coach.History.Laps.ToList().Where(l => l.Valid && l.RefId == coach.RefId).ToList(); }
            catch { laps = new List<LapRecord>(); }
            if (laps.Count > 25) laps = laps.Skip(laps.Count - 25).ToList();
            if (_selected < 0 || !corners.Any(c => c.Number == _selected))
            {
                var worst = ins.Values.OrderByDescending(i => i.AvgLoss).FirstOrDefault();
                _selected = worst != null ? worst.Corner : corners[0].Number;
                SelectionChanged(_selected);
            }
            var sel = corners.FirstOrDefault(c => c.Number == _selected) ?? corners[0];

            // your laps to show: the ones you picked, or your best + most recent
            var own = AllOwnLaps();
            var shown = PickShown(own, coach.Ctx);

            // card sizes: drag the gaps between the cards to change them (saved)
            var cfg = _ctl.Cfg;
            double fx = cfg.TelSplitX > 0 ? cfg.TelSplitX : 0.53, fl = cfg.TelSplitLeft > 0 ? cfg.TelSplitLeft : 0.5;
            double pad = 16, leftW = Math.Max(360, Math.Min(W - 360, W * fx));
            var mapR = new Rect(pad, pad, leftW - 2 * pad, Math.Max(80, (H - 2 * pad - 12) * fl));
            var telR = new Rect(pad, mapR.Bottom + 12, leftW - 2 * pad, Math.Max(80, H - pad - mapR.Bottom - 12));
            double listH = cfg.TelSplitRight > 0 ? (H - 2 * pad - 12) * cfg.TelSplitRight : Math.Min(H * 0.38, 56 + corners.Count * 25);   // rows shrink to fit
            var listR = new Rect(leftW, pad, W - leftW - pad, Math.Max(80, listH));
            var detR = new Rect(leftW, listR.Bottom + 12, W - leftW - pad, Math.Max(80, H - listR.Bottom - 12 - pad));
            _splitV = new Rect(leftW - pad - 2, pad, pad + 4, H - 2 * pad);
            _splitL = new Rect(pad, mapR.Bottom - 2, leftW - 2 * pad, 16);
            _splitR = new Rect(leftW, listR.Bottom - 2, W - leftW - pad, 16);

            // your brake (or lift) points for the selected corner, oldest first, to mark on the map
            _selBrakePts = laps.Select(l => LapHistory.ResultFor(l, sel.Number, sel)).Where(k => k != null && !double.IsNaN(k.BrakeAtM)).Select(k => k.BrakeAtM).ToList();
            DrawMap(dc, mapR, refLap, corners, ins, coach.RefMembers, shown);
            DrawTelemetry(dc, telR, sel, corners, refLap, coach.RefMembers, shown, own);
            DrawList(dc, listR, corners, ins, laps.Count);
            CornerInsight sci; ins.TryGetValue(sel.Number, out sci);
            DrawDetail(dc, detR, sel, sci, laps, refLap);
        }

        // ---------------- track map ----------------
        void DrawMap(DrawingContext dc, Rect r, LapTrace t, List<Corner> corners, Dictionary<int, CornerInsight> ins,
            List<LapTrace> members, List<KeyValuePair<LapTrace, Brush>> shown)
        {
            dc.DrawRoundedRectangle(Card, null, r, 10, 10);
            dc.DrawText(TFit(_ctl.Coach.Ctx != null ? _ctl.Coach.Ctx.Describe() : "Track", 15, TextB, Bold, r.Width - 28, 1, 10), new Point(r.Left + 14, r.Top + 10));
            string sub = _mapZoom > 2.4 ? "Zoomed in: grey lines are the fast drivers, coloured lines are your laps."
                                         : "Scroll on the map to zoom in and compare racing lines. Click a corner for details.";
            dc.DrawText(TFit(sub, 12, Dim, Font, r.Width - 28, 1, 8.5), new Point(r.Left + 14, r.Top + 30));
            string legend = null; Brush legendB = Dim;
            var inner = new Rect(r.Left + 70, r.Top + 64, r.Width - 140, r.Height - 96);
            _mapArea = new Rect(r.Left + 4, r.Top + 50, r.Width - 8, r.Height - 54);
            int N = LapTrace.N;

            var pts = new Point[N + 1];
            double lat0 = 0, lon0 = 0, k = 1, minX = 0, maxY = 0, ox = 0, oy = 0;
            bool gps = t.HasPos;
            if (gps)
            {
                lat0 = t.Lat[N / 2]; lon0 = t.Lon[N / 2];
                double mnX = double.MaxValue, mxX = double.MinValue, mnY = double.MaxValue, mxY = double.MinValue;
                for (int b = 0; b <= N; b++)
                {
                    double x, y; XY(t.Lat[b], t.Lon[b], lat0, lon0, out x, out y);
                    mnX = Math.Min(mnX, x); mxX = Math.Max(mxX, x); mnY = Math.Min(mnY, y); mxY = Math.Max(mxY, y);
                }
                k = Math.Min(inner.Width / Math.Max(1, mxX - mnX), inner.Height / Math.Max(1, mxY - mnY));
                ox = inner.Left + (inner.Width - (mxX - mnX) * k) / 2; oy = inner.Top + (inner.Height - (mxY - mnY) * k) / 2;
                minX = mnX; maxY = mxY;
            }
            _mapCenter = new Point(inner.Left + inner.Width / 2, inner.Top + inner.Height / 2);
            if (_focusCorner >= 0 && gps)
            {
                var fc = corners.FirstOrDefault(c => c.Number == _focusCorner);
                if (fc != null)
                {
                    int ab = (int)(fc.ApexPct * N);
                    double fx, fy; XY(t.Lat[ab], t.Lon[ab], lat0, lon0, out fx, out fy);
                    var bpt = new Point(ox + (fx - minX) * k, oy + (maxY - fy) * k);
                    _mapPan = -(bpt - _mapCenter) * _mapZoom;
                }
                _focusCorner = -1;
            }
            Func<double, double, Point> P = (la, lo) =>
            {
                double x, y; XY(la, lo, lat0, lon0, out x, out y);
                var b = new Point(ox + (x - minX) * k, oy + (maxY - y) * k);
                return _mapCenter + (b - _mapCenter) * _mapZoom + _mapPan;
            };
            if (gps) for (int b = 0; b <= N; b++) pts[b] = P(t.Lat[b], t.Lon[b]);
            else
            {
                double rad = Math.Min(inner.Width, inner.Height) / 2;
                for (int b = 0; b <= N; b++)
                {
                    double a = -Math.PI / 2 + 2 * Math.PI * b / N;
                    var bp = new Point(_mapCenter.X + Math.Cos(a) * rad, _mapCenter.Y + Math.Sin(a) * rad);
                    pts[b] = _mapCenter + (bp - _mapCenter) * _mapZoom + _mapPan;
                }
                dc.DrawText(T("Reference has no GPS: schematic layout", 11, Dim, Font), new Point(r.Left + 14, r.Bottom - 22));
            }

            dc.PushClip(new RectangleGeometry(_mapArea));
            double pxPerM = k * _mapZoom;
            bool detail = gps && _mapZoom > 2.4;
            if (detail)
            {
                // track surface (about 12 m wide) + every line
                var surf = new Pen(TrackSurface, Math.Max(6, 12 * pxPerM)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(null, surf, Poly(pts, 0, N, 1));
                var mpen = new Pen(F(150, 200, 206, 216), 1);
                foreach (var m in members) if (m.HasPos) dc.DrawGeometry(null, mpen, Line(m, P));
                // your lines (need GPS, so only laps from iRacing .ibt files), in each lap's colour
                int drawn = 0;
                foreach (var kv in shown.AsEnumerable().Reverse())
                    if (kv.Key.HasPos) { dc.DrawGeometry(null, new Pen(kv.Value, 1.8), Line(kv.Key, P)); drawn++; }
                bool ir = _ctl.Coach.Ctx == null || _ctl.Coach.Ctx.IsIRacing;
                legend = drawn == 0 ? (ir ? "Your line needs laps from iRacing telemetry files (.ibt). Pick one with 'Your laps' above."
                                          : "Your line appears for laps GhostCoach recorded with car position. Pick one with 'Your laps' above.")
                                    : "Lines: coloured = your laps, grey = fast drivers.   Markers: red zone = fast drivers brake, cyan dots = your laps, white bar = your average.";
                legendB = drawn == 0 ? Amber : Dim;
            }
            else
            {
                var basePen = new Pen(Faint, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(null, basePen, Poly(pts, 0, N, 3));
                foreach (var c in corners)
                {
                    CornerInsight ci; ins.TryGetValue(c.Number, out ci);
                    var pen = new Pen(LossBrush(ci), c.Number == _selected ? 11 : 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                    dc.DrawGeometry(null, pen, Poly(pts, (int)(c.BrakePct * N), (int)(c.EndPct * N), 2));
                }
            }
            // selected telemetry section
            if (!double.IsNaN(_secA) && !double.IsNaN(_secB) && Math.Abs(_secB - _secA) > 5)
            {
                int a = (int)(Math.Min(_secA, _secB) / t.LengthM * N), b2 = (int)(Math.Max(_secA, _secB) / t.LengthM * N);
                var sp = new Pen(F(140, 255, 255, 255), detail ? Math.Max(8, 14 * pxPerM) : 14) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, sp, Poly(pts, Math.Max(0, a), Math.Min(N, b2), 1));
            }

            // brake (or lift) points for the selected corner, matching the strip chart in the corner details:
            // shaded red zone = where the fast drivers brake, cyan dots = your laps (newer brighter), white bar = your average,
            // arrow = direction of travel, label = how far before or after the fast drivers you brake
            var selC = corners.FirstOrDefault(c => c.Number == _selected);
            if (selC != null && t.LengthM > 0)
            {
                double half = detail ? Math.Max(9, 7 * pxPerM) : 9;          // half-width across the track
                Func<double, int> binAt = m => Math.Max(0, Math.Min(N, (int)Math.Round(m / t.LengthM * N)));
                Func<int, Vector> normal = b => { var d = Dir(pts, b); return new Vector(-d.Y, d.X); };
                double lo = !double.IsNaN(selC.BrakeAbsLo) ? selC.BrakeAbsLo : selC.BrakePct * t.LengthM;
                double hi = !double.IsNaN(selC.BrakeAbsHi) ? Math.Max(selC.BrakeAbsHi, lo) : lo;
                int z0 = binAt(lo), z1 = Math.Min(N, Math.Max(binAt(hi), z0 + 1));

                // fast drivers: one shaded zone across the track, with solid edges
                var zone = new Pen(F(120, 235, 77, 75), 2 * half) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat, LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(null, zone, Poly(pts, z0, z1, 1));
                var edge = new Pen(Red, 1.5);
                foreach (int eb in new[] { z0, z1 }) { var nv = normal(eb); dc.DrawLine(edge, pts[eb] + nv * half, pts[eb] - nv * half); }

                // direction of travel: an arrow on the track just before the zone
                int ab = z0; double back = 3 * half + 26;
                while (ab > 0 && (pts[z0] - pts[ab]).Length < back && z0 - ab < 400) ab--;
                if (detail)     // zoomed out, the whole-track view has its own direction arrow and no room for labels
                {
                    var ad = Dir(pts, ab); var tip = pts[ab] + ad * 16; var tail = pts[ab] - ad * 10; var an = new Vector(-ad.Y, ad.X);
                    dc.DrawLine(new Pen(Brushes.Black, 5) { StartLineCap = PenLineCap.Round }, tail, tip - ad * 4);
                    dc.DrawLine(new Pen(TextB, 2.5) { StartLineCap = PenLineCap.Round }, tail, tip - ad * 4);
                    var head = new StreamGeometry();
                    using (var g = head.Open())
                    {
                        g.BeginFigure(tip + ad * 4, true, true);
                        g.LineTo(tip - ad * 6 + an * 6, true, false);
                        g.LineTo(tip - ad * 6 - an * 6, true, false);
                    }
                    dc.DrawGeometry(TextB, new Pen(Brushes.Black, 1), head);
                }

                // your laps: dots on the track, like the strip chart
                for (int i = 0; i < _selBrakePts.Count; i++)
                {
                    double age = _selBrakePts.Count == 1 ? 1 : (double)i / (_selBrakePts.Count - 1);
                    double rad = 2.5 + 2 * age;
                    dc.DrawEllipse(F((byte)(90 + 165 * age), 72, 201, 240), new Pen(F(160, 0, 0, 0), 1), pts[binAt(_selBrakePts[i])], rad, rad);
                }

                // your average: one bold white bar, plus the label
                var tcen = new Point(pts.Average(p => p.X), pts.Average(p => p.Y));
                Vector outside = normal(z0); if (outside * (pts[z0] - tcen) < 0) outside = -outside;    // label on the outside of the track
                if (_selBrakePts.Count > 0)
                {
                    double avg = _selBrakePts.Average();
                    int wb = binAt(avg); var wn = normal(wb); double wh = half * 1.35;
                    dc.DrawLine(new Pen(Brushes.Black, 6), pts[wb] + wn * wh, pts[wb] - wn * wh);
                    dc.DrawLine(new Pen(TextB, 3.5), pts[wb] + wn * wh, pts[wb] - wn * wh);
                }
                if (_selBrakePts.Count > 0 && detail)
                {
                    double avg = _selBrakePts.Average();
                    int wb = binAt(avg); var wn = normal(wb); double wh = half * 1.35;
                    string verb = selC.Braked ? "brake" : "lift";
                    string msg; Brush col;
                    if (avg < lo - 2) { msg = string.Format(CultureInfo.InvariantCulture, "You {0} {1:0} m early", verb, lo - avg); col = Amber; }
                    else if (avg > hi + 2) { msg = string.Format(CultureInfo.InvariantCulture, "You {0} {1:0} m late", verb, avg - hi); col = Red; }
                    else { msg = "You " + verb + " where the fast drivers do"; col = Green; }
                    var ft = T(msg, 12.5, col, Bold);
                    if (wn * outside < 0) wn = -wn;
                    var anchor = pts[wb] + wn * (wh + 10);
                    var lpos = new Point(wn.X >= 0 ? anchor.X : anchor.X - ft.Width, anchor.Y - ft.Height / 2);
                    lpos = new Point(Math.Max(_mapArea.Left + 6, Math.Min(_mapArea.Right - ft.Width - 6, lpos.X)),
                                     Math.Max(_mapArea.Top + 6, Math.Min(_mapArea.Bottom - ft.Height - 6, lpos.Y)));
                    dc.DrawRoundedRectangle(PanelBg, new Pen(col, 1), new Rect(lpos.X - 6, lpos.Y - 2, ft.Width + 12, ft.Height + 4), 5, 5);
                    dc.DrawText(ft, lpos);
                }

                // the fast drivers' turn-in, apex and throttle points, as small markers on the line (zoomed in only)
                if (detail)
                {
                    Action<double, Brush, string> mark = (pctAt, col, name) =>
                    {
                        if (double.IsNaN(pctAt)) return;
                        int mb = binAt(pctAt * t.LengthM); var mn = normal(mb); if (mn * outside < 0) mn = -mn;
                        dc.DrawEllipse(col, new Pen(Brushes.Black, 1.2), pts[mb], 4.5, 4.5);
                        var mt = T(name, 10.5, col, Bold);
                        var a2 = pts[mb] + mn * (half + 6);
                        var mpos = new Point(mn.X >= 0 ? a2.X : a2.X - mt.Width, a2.Y - mt.Height / 2);
                        if (!_mapArea.Contains(mpos)) return;
                        dc.DrawRoundedRectangle(F(210, 20, 23, 29), null, new Rect(mpos.X - 3, mpos.Y - 1, mt.Width + 6, mt.Height + 2), 4, 4);
                        dc.DrawText(mt, mpos);
                    };
                    mark(selC.TurnInPct, TextB, "turn in");
                    // apex and throttle are often at the same spot: one marker then
                    if (Math.Abs(selC.ThrottlePct - selC.ApexPct) * t.LengthM < 20) mark(selC.ApexPct, Green, "apex, throttle");
                    else { mark(selC.ApexPct, Amber, "apex"); mark(selC.ThrottlePct, Green, "throttle"); }
                }

                // name the zone on the other side of the track
                if (detail)
                {
                    int mb = (z0 + z1) / 2; var zn = normal(mb); if (zn * outside > 0) zn = -zn;
                    var zt = T("fast drivers " + (selC.Braked ? "brake" : "lift") + " here", 11, F(255, 255, 140, 135), Bold);
                    var za = pts[mb] + zn * (half + 8);
                    var zpos = new Point(zn.X >= 0 ? za.X : za.X - zt.Width, za.Y - zt.Height / 2);
                    zpos = new Point(Math.Max(_mapArea.Left + 6, Math.Min(_mapArea.Right - zt.Width - 6, zpos.X)),
                                     Math.Max(_mapArea.Top + 6, Math.Min(_mapArea.Bottom - zt.Height - 6, zpos.Y)));
                    dc.DrawRoundedRectangle(F(220, 20, 23, 29), null, new Rect(zpos.X - 4, zpos.Y - 1, zt.Width + 8, zt.Height + 2), 4, 4);
                    dc.DrawText(zt, zpos);
                }
            }

            // hovering the telemetry: where that point is on the map. Filled dots = the same spot on the lap (your laps in
            // their colours, the fast drivers in white), hollow ring = where the fast drivers were at the same lap time as your first lap
            if (!double.IsNaN(_hoverM) && t.LengthM > 0)
            {
                int hb = Math.Max(0, Math.Min(N, (int)Math.Round(_hoverM / t.LengthM * N)));
                var outline = new Pen(Brushes.Black, 2);
                var first = shown.FirstOrDefault(kv => kv.Key.HasPos);      // the first of your shown laps that has a map line
                if (gps && first.Key != null && first.Key.HasPos && !double.IsNaN(first.Key.T[hb]) && !double.IsNaN(t.T[N]))
                {
                    double ownT = first.Key.T[hb];
                    int gb = 0;
                    while (gb < N && t.T[gb] < ownT) gb++;
                    var gp = pts[gb];
                    dc.DrawEllipse(null, new Pen(Brushes.Black, 4.5), gp, 8, 8);
                    dc.DrawEllipse(null, new Pen(first.Value, 2.2), gp, 8, 8);
                    double gapM = (gb - hb) * t.MetersPerBin, gapS = ownT - t.T[hb];
                    var gl = T(string.Format(CultureInfo.InvariantCulture, "fast drivers here at your time: {0:0} m {1} ({2:+0.00;-0.00} s)", Math.Abs(gapM), gapM >= 0 ? "ahead" : "behind", gapS), 11, TextB, Bold);
                    var gpos = new Point(gp.X + 12, gp.Y - gl.Height - 4);
                    dc.DrawRoundedRectangle(PanelBg, null, new Rect(gpos.X - 4, gpos.Y - 1, gl.Width + 8, gl.Height + 2), 4, 4);
                    dc.DrawText(gl, gpos);
                }
                dc.DrawEllipse(TextB, outline, pts[hb], 5.5, 5.5);                    // the fast drivers at this spot
                foreach (var kv in shown.AsEnumerable().Reverse())
                {
                    if (!kv.Key.HasPos || !gps) continue;
                    var p = P(kv.Key.Lat[hb], kv.Key.Lon[hb]);
                    dc.DrawEllipse(kv.Value, outline, p, 5, 5);
                }
            }

            // start/finish + direction
            var sf = pts[0]; var dir = Dir(pts, 0);
            var nrm = new Vector(-dir.Y, dir.X);
            dc.DrawLine(new Pen(TextB, 3), sf + nrm * 10, sf - nrm * 10);
            dc.DrawText(T("S/F", 11, TextB, Bold), sf + nrm * 14 + new Vector(-10, -8));
            if (!detail)
            {
                var ap = pts[N / 50]; var ad = Dir(pts, N / 50);
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(ap + ad * 9, true, true);
                    g.LineTo(ap - ad * 5 + new Vector(-ad.Y, ad.X) * 6, true, false);
                    g.LineTo(ap - ad * 5 - new Vector(-ad.Y, ad.X) * 6, true, false);
                }
                dc.DrawGeometry(TextB, null, tri);
            }

            var cen = new Point(pts.Average(p => p.X), pts.Average(p => p.Y));
            foreach (var c in corners)
            {
                int a = (int)(c.ApexPct * N);
                var p = pts[Math.Min(N, a)];
                var d = Dir(pts, a);
                var n1 = new Vector(-d.Y, d.X);
                var outv = (p - cen); if (n1 * outv < 0) n1 = -n1;
                var lp = p + n1 * (detail ? Math.Max(22, 14 * pxPerM) : 22);
                if (!_mapArea.Contains(lp)) continue;
                CornerInsight ci; ins.TryGetValue(c.Number, out ci);
                bool sel = c.Number == _selected;
                double rr = sel ? 14 : 11;
                dc.DrawEllipse(LossBrush(ci), new Pen(sel ? TextB : Card, sel ? 3 : 2), lp, rr, rr);
                var num = T(c.Number.ToString(), sel ? 13 : 11, Brushes.Black, Bold);
                dc.DrawText(num, new Point(lp.X - num.Width / 2, lp.Y - num.Height / 2));
                double hitW = 2 * rr + 6;
                if (c.CustomName.Length > 0)
                {
                    var nm = T(c.CustomName, sel ? 13 : 11, sel ? TextB : Dim, sel ? Bold : Font);
                    double nx = n1.X >= 0 ? lp.X + rr + 4 : lp.X - rr - 4 - nm.Width;
                    dc.DrawText(nm, new Point(nx, lp.Y - nm.Height / 2));
                    _hits.Add(new KeyValuePair<Rect, int>(new Rect(nx - 2, lp.Y - nm.Height / 2, nm.Width + 4, nm.Height), c.Number));
                }
                _hits.Add(new KeyValuePair<Rect, int>(new Rect(lp.X - hitW / 2, lp.Y - hitW / 2, hitW, hitW), c.Number));
            }
            dc.Pop();

            // key along the bottom, on its own dark strip so it never sits on top of the track lines
            if (legend != null)
            {
                var lt = TFit(legend, 11.5, legendB, Font, r.Width - 40, 2, 8.5);
                var lr = new Rect(r.Left + 8, r.Bottom - lt.Height - 14, lt.Width + 14, lt.Height + 8);
                dc.DrawRoundedRectangle(F(235, 20, 23, 29), null, lr, 6, 6);
                dc.DrawText(lt, new Point(lr.Left + 7, lr.Top + 4));
            }

            if (!detail)
            {
                double ly = r.Bottom - 22, lx = r.Right - 300;
                Legend(dc, ref lx, ly, Green, "< 0.03 s");
                Legend(dc, ref lx, ly, Amber, "< 0.08 s");
                Legend(dc, ref lx, ly, Red, "0.08 s or more");
                Legend(dc, ref lx, ly, Slate, "no data");
            }
        }

        static void XY(double lat, double lon, double lat0, double lon0, out double x, out double y)
        {
            x = (lon - lon0) * Math.Cos(lat0 * Math.PI / 180) * 111320.0;
            y = (lat - lat0) * 110540.0;
        }

        static StreamGeometry Line(LapTrace tr, Func<double, double, Point> P)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(P(tr.Lat[0], tr.Lon[0]), false, false);
                for (int b = 1; b <= LapTrace.N; b++) c.LineTo(P(tr.Lat[b], tr.Lon[b]), true, true);
            }
            g.Freeze();
            return g;
        }

        void Legend(DrawingContext dc, ref double x, double y, Brush b, string s)
        {
            dc.DrawEllipse(b, null, new Point(x + 5, y + 8), 5, 5);
            var ft = T(s, 11, Dim, Font);
            dc.DrawText(ft, new Point(x + 14, y + 1));
            x += ft.Width + 26;
        }

        static Vector Dir(Point[] pts, int i)
        {
            int a = Math.Max(0, i - 4), b = Math.Min(pts.Length - 1, i + 4);
            var v = pts[b] - pts[a];
            if (v.Length < 1e-6) return new Vector(1, 0);
            v.Normalize(); return v;
        }

        static StreamGeometry Poly(Point[] pts, int from, int to, int step)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pts[Math.Max(0, from)], false, false);
                for (int i = from + step; i <= to; i += step) c.LineTo(pts[Math.Min(pts.Length - 1, i)], true, true);
                c.LineTo(pts[Math.Min(pts.Length - 1, to)], true, true);
            }
            g.Freeze();
            return g;
        }

        // ---------------- telemetry: reference group vs you, with section selection ----------------
        void DrawTelemetry(DrawingContext dc, Rect r, Corner c, List<Corner> corners, LapTrace refLap, List<LapTrace> members,
            List<KeyValuePair<LapTrace, Brush>> shown, List<LapTrace> own)
        {
            dc.DrawRoundedRectangle(Card, null, r, 10, 10);
            double L = refLap.LengthM;
            dc.DrawText(T(c.Label + ": telemetry", 14, TextB, Bold, r.Width * 0.45), new Point(r.Left + 14, r.Top + 10));
            var hint = T("Drag to select a section. Right-drag to pan. Scroll to zoom. Double-click to reset.", 10, Dim, Font);
            dc.DrawText(hint, new Point(r.Right - hint.Width - 14, r.Top + 13));

            double lx = r.Left + 14, ly = r.Top + 32;
            dc.DrawRectangle(Band, null, new Rect(lx, ly + 3, 18, 10)); lx += 22;
            var t1 = T(members.Count > 1 ? "fast drivers" : "reference", 11, Dim, Font); dc.DrawText(t1, new Point(lx, ly)); lx += t1.Width + 12;
            foreach (var kv in shown)
            {
                dc.DrawLine(new Pen(kv.Value, 2.4), new Point(lx, ly + 8), new Point(lx + 14, ly + 8)); lx += 18;
                var tt = T(GhostInstaller.FormatLapTime(kv.Key.LapTime), 11, kv.Value, Bold); dc.DrawText(tt, new Point(lx, ly)); lx += tt.Width + 12;
            }
            dc.DrawEllipse(AbsDot, null, new Point(lx + 4, ly + 8), 2.5, 2.5); lx += 11;
            dc.DrawText(T("ABS", 11, TextB, Bold), new Point(lx, ly)); lx += 34;
            if (shown.Count == 0)
                dc.DrawText(T("Your laps appear after your next clean lap", 11, Amber, Font, r.Right - lx - 10), new Point(lx, ly));

            double m0 = Math.Max(0, c.StartPct * L - 60), m1 = Math.Min(L, c.ZoneEndPct * L + 40);
            if (m1 - m0 < 150) m1 = Math.Min(L, m0 + 150);
            if (m1 - m0 > 900) m1 = m0 + 900;
            if (_zoomCorner == c.Number && !double.IsNaN(_zm0)) { m0 = _zm0; m1 = _zm1; }
            var area = new Rect(r.Left + 46, ly + 22, r.Width - 60, r.Bottom - ly - 46);
            _telArea = area; _telM0 = m0; _telM1 = m1; _telL = L;
            // panels: each can be folded (click its name) and resized (drag the gap below it); saved in the config
            var rects = LayoutPanels(area);
            var sp = rects.ContainsKey("Speed") ? rects["Speed"] : rects.Values.First();
            var top = new Rect(area.Left, area.Top, area.Width, 1);
            var tp = new Rect(area.Left, area.Bottom - 1, area.Width, 1);   // bottom edge (axis labels and crosshair go to here)
            Func<double, double> X = m => area.Left + (m - m0) / (m1 - m0) * area.Width;

            double vmin = double.MaxValue, vmax = 0;
            Action<LapTrace> scan = tr => { if (tr == null) return; for (double m = m0; m <= m1; m += 5) { double v = tr.SpeedAt(m / L) * 3.6; vmin = Math.Min(vmin, v); vmax = Math.Max(vmax, v); } };
            scan(refLap); foreach (var mm in members) scan(mm); foreach (var kv in shown) scan(kv.Key);
            vmin = Math.Max(0, vmin - 8); vmax += 8;
            int maxGear = Math.Max(4, refLap.Gear.Max());

            foreach (var name in PanelNames)
            {
                var pr = rects[name];
                if (Folded(name)) { DrawFolded(dc, pr, name); continue; }
                switch (name)
                {
                    case "Delta": DeltaPanel(dc, pr, X, m0, m1, L, refLap, shown); break;
                    case "Speed": Panel(dc, pr, "Speed", X, m0, m1, L, c, refLap, members, shown, tr => tr.SpeedAt, vmin, vmax, true, false); break;
                    case "Brake": Panel(dc, pr, "Brake", X, m0, m1, L, c, refLap, members, shown, tr => tr.BrakeAt, 0, 1, false, true); break;
                    case "Throttle": Panel(dc, pr, "Throttle", X, m0, m1, L, c, refLap, members, shown, tr => tr.ThrAt, 0, 1, false, false); break;
                    case "Steer":
                        {
                            // steering wheel angle in degrees (left up), same scale for everyone so lock can be compared
                            double smax = 20;
                            Action<LapTrace> sc = tr2 => { if (tr2 == null) return; for (double m = m0; m <= m1; m += 5) smax = Math.Max(smax, Math.Abs(tr2.SteerAt(m / L)) * 57.2958); };
                            sc(refLap); foreach (var kv in shown) sc(kv.Key);
                            smax *= 1.1;
                            Panel(dc, pr, "Steer", X, m0, m1, L, c, refLap, members, shown, tr => (p => tr.SteerAt(p) * 57.2958), -smax, smax, false, false);
                            dc.DrawText(T("±" + smax.ToString("0") + "°", 8.5, Dim, Font), new Point(pr.Left - 40, pr.Top + 13));
                            break;
                        }
                    case "Gear": Panel(dc, pr, "Gear", X, m0, m1, L, c, refLap, members, shown, tr => (p => tr.GearAt(p)), 0.5, maxGear + 0.5, false, false); break;
                }
                _panelLabelHits.Add(new KeyValuePair<Rect, string>(new Rect(pr.Left - 44, pr.Top, 42, Math.Min(16, pr.Height)), name));
            }
            // corner names sit at the bottom of the speed panel (or the first open one)
            var labelPanel = !Folded("Speed") ? rects["Speed"] : PanelNames.Where(n => !Folded(n)).Select(n => rects[n]).DefaultIfEmpty(top).First();
            sp = top;   // markers below span all panels from the top

            // where the corner ends and the following straight starts
            double ex = X(c.EndPct * L);
            if (ex > area.Left && ex < area.Right)
            {
                dc.DrawLine(new Pen(Faint, 1), new Point(ex, sp.Top), new Point(ex, tp.Bottom));
                dc.DrawText(T("exit, straight after", 9, Dim, Font), new Point(ex + 3, sp.Top + 2));
            }
            foreach (var k in corners)
            {
                double am = k.ApexPct * L;
                if (am < m0 || am > m1) continue;
                var ft = T(k.Label, 10, k.Number == c.Number ? TextB : Dim, Bold);
                dc.DrawText(ft, new Point(Math.Min(X(am) - ft.Width / 2, area.Right - ft.Width), labelPanel.Bottom - 14));
            }

            // selected section
            if (!double.IsNaN(_secA) && !double.IsNaN(_secB) && Math.Abs(_secB - _secA) > 1)
            {
                double a = Math.Min(_secA, _secB), b = Math.Max(_secA, _secB);
                double xa = Math.Max(area.Left, X(a)), xb = Math.Min(area.Right, X(b));
                if (xb > xa) dc.DrawRectangle(SectionFill, new Pen(F(160, 255, 255, 255), 1), new Rect(xa, sp.Top, xb - xa, tp.Bottom - sp.Top));
                if (!_selecting) DrawSectionStats(dc, area, a, b, refLap, shown, own);
            }

            // hover readout
            if (!double.IsNaN(_hoverM) && _hoverM >= m0 && _hoverM <= m1 && !_selecting)
            {
                double hx = X(_hoverM), pct = _hoverM / L;
                dc.DrawLine(new Pen(F(160, 255, 255, 255), 1), new Point(hx, sp.Top), new Point(hx, tp.Bottom));
                var lines = new List<KeyValuePair<string, Brush>>();
                lines.Add(new KeyValuePair<string, Brush>(string.Format(CultureInfo.InvariantCulture, "{0:0} m", _hoverM), TextB));
                Func<LapTrace, string> fmt = tr => string.Format(CultureInfo.InvariantCulture, "{0,3:0} km/h  brake {1,3:0}%{2}  throttle {3,3:0}%  gear {4}",
                    tr.SpeedAt(pct) * 3.6, tr.BrakeAt(pct) * 100, tr.AbsAt(pct) ? " ABS" : "    ", tr.ThrAt(pct) * 100, tr.GearAt(pct));
                // time gained or lost vs the reference at this point: since the left edge of the view (what the
                // delta line shows) and, when zoomed in, since the start of the lap too
                bool zoomed = m0 > 1;
                Func<LapTrace, double, double> dSince = (tr, from) =>
                    (tr.TimeAt(pct) - tr.TimeAt(from / L)) - (refLap.TimeAt(pct) - refLap.TimeAt(from / L));
                Func<double, string> sgn = v => (v >= 0 ? "+" : "-") + Math.Abs(v).ToString("0.00", CultureInfo.InvariantCulture) + " s";
                lines.Add(new KeyValuePair<string, Brush>("ref   " + fmt(refLap), Dim));
                foreach (var kv in shown)
                {
                    string d = "  delta " + sgn(dSince(kv.Key, m0)) + (zoomed ? " (lap " + sgn(dSince(kv.Key, 0)) + ")" : "");
                    lines.Add(new KeyValuePair<string, Brush>(GhostInstaller.FormatLapTime(kv.Key.LapTime) + "  " + fmt(kv.Key) + d, kv.Value));
                }
                var fts = lines.Select(l => T(l.Key, 11, l.Value, Mono)).ToList();
                double bw = fts.Max(f => f.Width) + 12, bh = fts.Count * 15 + 8;
                // beside the cursor where it fits, otherwise as close as possible but always inside the panel
                double bx = hx + 10 + bw <= area.Right ? hx + 10 : hx - 10 - bw >= area.Left ? hx - 10 - bw : Math.Max(area.Left, area.Right - bw);
                double by = Math.Max(sp.Top + 4, tp.Bottom - bh - 4);     // at the bottom, so the delta line and its values stay visible
                dc.DrawRoundedRectangle(F(235, 14, 17, 22), new Pen(Faint, 1), new Rect(bx, by, bw, bh), 5, 5);
                for (int i = 0; i < fts.Count; i++) dc.DrawText(fts[i], new Point(bx + 6, by + 4 + i * 15));
            }

            double span = m1 - m0;
            double step = span > 3000 ? 1000 : span > 1200 ? 500 : span > 600 ? 200 : span > 250 ? 100 : 50;
            for (double m = Math.Ceiling(m0 / step) * step; m <= m1; m += step)
            {
                var ft = T(m.ToString("0") + " m", 10, Dim, Font);
                dc.DrawText(ft, new Point(X(m) - ft.Width / 2, tp.Bottom + 3));
            }
        }

        // ---------------- telemetry panels: fold, resize, cumulative delta ----------------
        static readonly string[] PanelNames = { "Delta", "Speed", "Brake", "Throttle", "Steer", "Gear" };
        static readonly Dictionary<string, double> DefaultWeights = new Dictionary<string, double>
            { { "Delta", 0.8 }, { "Speed", 1.3 }, { "Brake", 1.0 }, { "Throttle", 1.0 }, { "Steer", 0.9 }, { "Gear", 0.5 } };
        const double FoldedH = 14, PanelGap = 6;
        readonly List<KeyValuePair<Rect, string>> _panelLabelHits = new List<KeyValuePair<Rect, string>>();
        // gaps you can drag: y, panel above, panel below
        readonly List<Tuple<double, string, string>> _dividers = new List<Tuple<double, string, string>>();
        string _dragUpper, _dragLower; double _dragY0, _dragWU, _dragWL, _pxPerWeight;

        // gaps between the four cards (drag to resize)
        Rect _splitV = Rect.Empty, _splitL = Rect.Empty, _splitR = Rect.Empty;
        string _splitDrag;      // "v", "l", "r" while dragging

        string SplitAt(Point p)
        {
            // the horizontal gaps win over the vertical one where they meet
            if (_splitL.Contains(p)) return "l";
            if (_splitR.Contains(p)) return "r";
            if (_splitV.Contains(p)) return "v";
            return null;
        }

        void DragSplit(Point p)
        {
            var cfg = _ctl.Cfg;
            double W = ActualWidth, H = ActualHeight, pad = 16;
            if (_splitDrag == "v") cfg.TelSplitX = Math.Max(0.3, Math.Min(0.75, (p.X + pad / 2) / Math.Max(1, W)));
            else if (_splitDrag == "l") cfg.TelSplitLeft = Math.Max(0.15, Math.Min(0.85, (p.Y - pad) / Math.Max(1, H - 2 * pad - 12)));
            else if (_splitDrag == "r") cfg.TelSplitRight = Math.Max(0.12, Math.Min(0.85, (p.Y - pad) / Math.Max(1, H - 2 * pad - 12)));
            InvalidateVisual();
        }

        Tuple<double, string, string> DividerAt(Point p)
        {
            if (_telArea.IsEmpty || p.X < _telArea.Left || p.X > _telArea.Right) return null;
            return _dividers.FirstOrDefault(d => Math.Abs(p.Y - d.Item1) <= 4);
        }

        bool Folded(string n) { return _ctl.Cfg.TelHidden != null && _ctl.Cfg.TelHidden.Contains(n); }
        double Weight(string n)
        {
            double w;
            if (_ctl.Cfg.TelWeights != null && _ctl.Cfg.TelWeights.TryGetValue(n, out w) && w > 0.05) return w;
            return DefaultWeights[n];
        }

        Dictionary<string, Rect> LayoutPanels(Rect area)
        {
            _panelLabelHits.Clear(); _dividers.Clear();
            var open = PanelNames.Where(n => !Folded(n)).ToList();
            double fixedH = (PanelNames.Length - open.Count) * FoldedH + (PanelNames.Length - 1) * PanelGap;
            double totalW = open.Sum(n => Weight(n));
            double free = Math.Max(20, area.Height - fixedH);
            _pxPerWeight = totalW > 0 ? free / totalW : 0;
            var rects = new Dictionary<string, Rect>();
            double y = area.Top;
            string prevOpen = null;
            foreach (var n in PanelNames)
            {
                double h = Folded(n) ? FoldedH : Math.Max(12, Weight(n) * _pxPerWeight);
                rects[n] = new Rect(area.Left, y, area.Width, h);
                if (!Folded(n))
                {
                    if (prevOpen != null) _dividers.Add(Tuple.Create(y - PanelGap / 2, prevOpen, n));
                    prevOpen = n;
                }
                y += h + PanelGap;
            }
            return rects;
        }

        void DrawFolded(DrawingContext dc, Rect r, string name)
        {
            dc.DrawRectangle(F(255, 24, 28, 35), null, r);
            var ft = T(name + "  (folded, click the name to open)", 9.5, Faint, Font);
            dc.DrawText(ft, new Point(r.Left + 6, r.Top + (r.Height - ft.Height) / 2));
            dc.DrawText(T(name, 10, Dim, Bold), new Point(r.Left - 42, r.Top));
            _panelLabelHits.Add(new KeyValuePair<Rect, string>(new Rect(r.Left - 44, r.Top - 1, 44 + 220, r.Height + 2), name));
        }

        void ToggleFold(string name)
        {
            var cfg = _ctl.Cfg;
            if (cfg.TelHidden == null) cfg.TelHidden = new List<string>();
            if (cfg.TelHidden.Contains(name)) cfg.TelHidden.Remove(name);
            else if (PanelNames.Count(n => !Folded(n)) > 1) cfg.TelHidden.Add(name);    // keep at least one open
            cfg.Save(); InvalidateVisual();
        }

        /// Cumulative time vs the reference from the left edge of the view: going up = losing time there, down = gaining.
        void DeltaPanel(DrawingContext dc, Rect r, Func<double, double> X, double m0, double m1, double L, LapTrace refLap,
            List<KeyValuePair<LapTrace, Brush>> shown)
        {
            dc.PushClip(new RectangleGeometry(r));
            dc.DrawRectangle(PanelBg, null, r);
            double step = (m1 - m0) / Math.Max(150, r.Width / 2.5);
            Func<LapTrace, double, double> d = (tr, m) =>
                (tr.TimeAt(m / L) - tr.TimeAt(m0 / L)) - (refLap.TimeAt(m / L) - refLap.TimeAt(m0 / L));
            double max = 0.05;
            foreach (var kv in shown)
                for (double m = m0; m <= m1; m += step) { double v = d(kv.Key, m); if (!double.IsNaN(v)) max = Math.Max(max, Math.Abs(v)); }
            max *= 1.15;
            double mid = r.Top + r.Height / 2;
            Func<double, double> Y = v => mid - v / max * (r.Height / 2 - 3);
            dc.DrawLine(new Pen(Faint, 1), new Point(r.Left, mid), new Point(r.Right, mid));
            // first shown lap: shaded red where it loses time, green where it gains (the rest are thin lines)
            if (shown.Count > 0)
            {
                var tr0 = shown[0].Key;
                var area = OverlayView.Area(m => d(tr0, m), m0, m1, step, X, Y, mid);
                dc.PushClip(new RectangleGeometry(new Rect(r.Left, r.Top, r.Width, mid - r.Top)));
                dc.DrawGeometry(F(70, 235, 77, 75), null, area);
                dc.Pop();
                dc.PushClip(new RectangleGeometry(new Rect(r.Left, mid, r.Width, r.Bottom - mid)));
                dc.DrawGeometry(F(70, 46, 204, 113), null, area);
                dc.Pop();
            }
            foreach (var kv in shown.AsEnumerable().Reverse())
            {
                var tr = kv.Key;
                dc.DrawGeometry(null, new Pen(kv.Value, 1.1), Curve(m => d(tr, m), m0, m1, step, X, Y, null));
            }
            // under the mouse: a dot on each lap's delta line with its value next to it
            if (!double.IsNaN(_hoverM) && _hoverM >= m0 && _hoverM <= m1 && !_selecting)
            {
                double hx = X(_hoverM);
                // one value per lap in the lap's colour, stacked so close values don't hide each other
                var tags = new List<Tuple<double, FormattedText>>();
                foreach (var kv in shown)
                {
                    double v = d(kv.Key, _hoverM);
                    if (double.IsNaN(v)) continue;
                    double y = Y(v);
                    dc.DrawEllipse(kv.Value, new Pen(F(255, 14, 17, 22), 1.2), new Point(hx, y), 3.5, 3.5);
                    tags.Add(Tuple.Create(y, T((v >= 0 ? "+" : "-") + Math.Abs(v).ToString("0.00", CultureInfo.InvariantCulture) + " s", 10.5, kv.Value, Bold)));
                }
                if (tags.Count > 0)
                {
                    double lh = tags[0].Item2.Height, wMax = tags.Max(t => t.Item2.Width);
                    double tx = hx - wMax - 8 < r.Left ? hx + 8 : hx - wMax - 8;
                    double ty = tags.Average(t => t.Item1) - lh * tags.Count / 2;
                    ty = Math.Max(r.Top + 1, Math.Min(r.Bottom - lh * tags.Count - 1, ty));
                    dc.DrawRoundedRectangle(F(225, 14, 17, 22), null, new Rect(tx - 3, ty, wMax + 6, lh * tags.Count), 3, 3);
                    foreach (var t in tags.OrderBy(t => t.Item1)) { dc.DrawText(t.Item2, new Point(tx + wMax - t.Item2.Width, ty)); ty += lh; }
                }
            }
            // end value per lap at the right edge
            double ly = r.Top + 2;
            foreach (var kv in shown)
            {
                double v = d(kv.Key, m1);
                if (double.IsNaN(v)) continue;
                var ft = T((v >= 0 ? "+" : "") + v.ToString("0.00", CultureInfo.InvariantCulture) + " s", 10, kv.Value, Bold);
                dc.DrawRectangle(F(200, 20, 23, 29), null, new Rect(r.Right - ft.Width - 8, ly, ft.Width + 6, ft.Height));
                dc.DrawText(ft, new Point(r.Right - ft.Width - 5, ly));
                ly += ft.Height;
            }
            if (r.Height >= 30)
            {
                dc.DrawText(T("losing", 8.5, Dim, Font), new Point(r.Left + 4, r.Top + 1));
                dc.DrawText(T("gaining", 8.5, Dim, Font), new Point(r.Left + 4, r.Bottom - 13));
            }
            dc.Pop();
            dc.DrawText(T("Delta", 10, Dim, Bold), new Point(r.Left - 42, r.Top + 1));
            dc.DrawText(T("+" + max.ToString("0.00", CultureInfo.InvariantCulture), 8.5, Dim, Font), new Point(r.Left - 40, r.Top + 13));
        }

        void DrawSectionStats(DrawingContext dc, Rect area, double a, double b, LapTrace refLap, List<KeyValuePair<LapTrace, Brush>> shown, List<LapTrace> own)
        {
            double L = refLap.LengthM, pa = a / L, pb = b / L;
            Func<LapTrace, double> loss = tr => (tr.TimeAt(pb) - tr.TimeAt(pa)) - (refLap.TimeAt(pb) - refLap.TimeAt(pa));
            var lines = new List<KeyValuePair<string, Brush>>();
            lines.Add(new KeyValuePair<string, Brush>(string.Format(CultureInfo.InvariantCulture, "Section {0:0} to {1:0} m ({2:0} m)", a, b, b - a), TextB));
            Func<double, string> S = v => (v >= 0 ? "lose " : "gain ") + Math.Abs(v).ToString("0.00", CultureInfo.InvariantCulture) + " s";
            foreach (var kv in shown)
                lines.Add(new KeyValuePair<string, Brush>(string.Format(CultureInfo.InvariantCulture, "{0}: {1}, exit {2:0} vs {3:0} km/h",
                    GhostInstaller.FormatLapTime(kv.Key.LapTime), S(loss(kv.Key)), kv.Key.SpeedAt(pb) * 3.6, refLap.SpeedAt(pb) * 3.6), kv.Value));
            if (own.Count >= 2)
            {
                var ls = own.Select(loss).ToList();
                lines.Add(new KeyValuePair<string, Brush>(string.Format(CultureInfo.InvariantCulture, "All {0} saved laps: average {1}, best {2}", ls.Count, S(ls.Average()), S(ls.Min())), TextB));
            }
            var fts = lines.Select(l => T(l.Key, 12, l.Value, Bold)).ToList();
            double bw = fts.Max(f => f.Width) + 16, bh = fts.Count * 17 + 10;
            var box = new Rect(area.Left + 6, area.Bottom - bh - 6, bw, bh);
            dc.DrawRoundedRectangle(F(240, 14, 17, 22), new Pen(F(160, 255, 255, 255), 1), box, 6, 6);
            for (int i = 0; i < fts.Count; i++) dc.DrawText(fts[i], new Point(box.Left + 8, box.Top + 5 + i * 17));
        }

        void Panel(DrawingContext dc, Rect r, string label, Func<double, double> X, double m0, double m1, double L,
            Corner c, LapTrace refLap, List<LapTrace> members, List<KeyValuePair<LapTrace, Brush>> shown,
            Func<LapTrace, Func<double, double>> sel, double lo, double hi, bool isSpeed, bool showAbs)
        {
            dc.PushClip(new RectangleGeometry(r));
            dc.DrawRectangle(PanelBg, null, r);
            double k = isSpeed ? 3.6 : 1;
            Func<double, double> Y = v => r.Bottom - 2 - (v * k - lo) / Math.Max(1e-6, hi - lo) * (r.Height - 4);

            if (!double.IsNaN(c.BrakeAbsLo))
            {
                double x0 = X(c.BrakeAbsLo), x1 = Math.Max(X(c.BrakeAbsHi), x0 + 2);
                dc.DrawRectangle(RedSoft, null, new Rect(x0, r.Top, x1 - x0, r.Height));
            }
            double step = (m1 - m0) / Math.Max(150, r.Width / 2.5);
            // a reference without pedal data (LMU online car): no reference brake or throttle line to draw
            bool noSteer = label == "Steer" && refLap.Steer.All(v => Math.Abs(v) < 1e-4);
            bool noRef = noSteer || (refLap.NoPedals && (label == "Brake" || label == "Throttle" || (label == "Gear" && refLap.Gear.Max() <= 0)));
            if (noRef) dc.DrawText(T("reference has no " + (label == "Gear" ? "gear" : label == "Steer" ? "steering" : "pedal") + " data", 10, Dim, Font), new Point(r.Left + 6, r.Top + 2));
            if (label == "Steer") dc.DrawLine(new Pen(Faint, 1), new Point(r.Left, r.Top + r.Height / 2), new Point(r.Right, r.Top + r.Height / 2));
            else if (members.Count > 1)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    bool first = true;
                    for (double m = m0; m <= m1; m += step)
                    {
                        double mx = members.Max(t => sel(t)(m / L));
                        var p = new Point(X(m), Y(mx));
                        if (first) { ctx.BeginFigure(p, true, true); first = false; } else ctx.LineTo(p, true, false);
                    }
                    for (double m = m1; m >= m0; m -= step) ctx.LineTo(new Point(X(m), Y(members.Min(t => sel(t)(m / L)))), true, false);
                }
                g.Freeze();
                dc.DrawGeometry(Band, null, g);
            }
            else dc.DrawGeometry(Band, null, OverlayView.Area(m => sel(refLap)(m / L), m0, m1, step, X, Y, label == "Steer" ? Y(0) : r.Bottom - 2));
            if (!noRef) dc.DrawGeometry(null, new Pen(F(150, 210, 216, 226), 1), Curve(m => sel(refLap)(m / L), m0, m1, step, X, Y, null));
            // your laps, last-picked underneath so the first one stays on top
            foreach (var kv in shown.AsEnumerable().Reverse())
            {
                var tr = kv.Key;
                dc.DrawGeometry(null, new Pen(kv.Value, 1.25), Curve(m => sel(tr)(m / L), m0, m1, step, X, Y, null));
                if (showAbs)
                {
                    // ABS: small white dots on that lap's own line (never confused with a lap colour)
                    double dotStep = Math.Max(step, (m1 - m0) / Math.Max(60, r.Width / 7));
                    for (double m = m0; m <= m1; m += dotStep)
                        if (tr.AbsAt(m / L)) dc.DrawEllipse(AbsDot, null, new Point(X(m), Y(sel(tr)(m / L))), 1.8, 1.8);
                }
            }
            dc.Pop();
            dc.DrawText(T(label, 10, Dim, Bold), new Point(r.Left - 42, r.Top + 1));
            if (isSpeed)
            {
                dc.DrawText(T(hi.ToString("0"), 9, Dim, Font), new Point(r.Left - 30, r.Top + 13));
                dc.DrawText(T(lo.ToString("0"), 9, Dim, Font), new Point(r.Left - 30, r.Bottom - 13));
                dc.DrawText(T("km/h", 9, Dim, Font), new Point(r.Left - 34, r.Top + r.Height / 2 - 6));
            }
        }

        static StreamGeometry Curve(Func<double, double> f, double from, double to, double step, Func<double, double> X, Func<double, double> Y, Func<double, bool> mask)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                bool open = false;
                for (double m = from; m <= to; m += step)
                {
                    if (mask != null && !mask(m)) { open = false; continue; }
                    var p = new Point(X(m), Y(f(m)));
                    if (!open) { c.BeginFigure(p, false, false); open = true; } else c.LineTo(p, true, true);
                }
            }
            g.Freeze();
            return g;
        }

        // ---------------- ranked list: corner + following straight ----------------
        void DrawList(DrawingContext dc, Rect r, List<Corner> corners, Dictionary<int, CornerInsight> ins, int lapCount)
        {
            dc.DrawRoundedRectangle(Card, null, r, 10, 10);
            string head = ins.Count == 0
                ? "Drive 3 or more clean laps to see where you lose time (" + lapCount + " so far)"
                : string.Format(CultureInfo.InvariantCulture, "Where you lose time: {0:0.00} s per lap, last {1} laps", ins.Values.Where(i => i.AvgLoss > 0).Sum(i => i.AvgLoss), lapCount);
            dc.DrawText(T(head, 14, TextB, Bold, r.Width - 24), new Point(r.Left + 12, r.Top + 10));
            // legend for the split bar (under the heading)
            double lgx = r.Left + 14, lgy = r.Top + 30;
            dc.DrawRectangle(Red, null, new Rect(lgx, lgy + 3, 12, 9)); dc.DrawText(T("in the corner", 10, Dim, Font), new Point(lgx + 16, lgy));
            dc.DrawRectangle(F(130, 235, 77, 75), null, new Rect(lgx + 100, lgy + 3, 12, 9)); dc.DrawText(T("straight after", 10, Dim, Font), new Point(lgx + 116, lgy));

            double maxLoss = Math.Max(0.1, ins.Values.Select(i => i.AvgLoss).DefaultIfEmpty(0).Max());
            var order = corners.OrderByDescending(c => { CornerInsight ci; return ins.TryGetValue(c.Number, out ci) ? ci.AvgLoss : -1; }).ThenBy(c => c.Number).ToList();
            double y = r.Top + 50, rowH = Math.Max(19, Math.Min(25, (r.Height - 54) / Math.Max(1, corners.Count)));
            foreach (var c in order)
            {
                if (y + rowH > r.Bottom - 4) break;
                CornerInsight ci; ins.TryGetValue(c.Number, out ci);
                var row = new Rect(r.Left + 6, y, r.Width - 12, rowH - 2);
                if (c.Number == _selected) dc.DrawRoundedRectangle(F(255, 40, 46, 56), null, row, 6, 6);
                // text size and positions follow the row height (rows shrink when the list is short on room)
                double fs = rowH >= 24 ? 12 : 11;
                double ty = y + (rowH - 2 - T("Ag", fs, TextB, Bold).Height) / 2;
                var badge = new Rect(row.Left + 6, y + 2, 36, rowH - 6);
                dc.DrawRoundedRectangle(LossBrush(ci), null, badge, 4, 4);
                var nm = T(c.Name, fs, Brushes.Black, Bold);
                dc.DrawText(nm, new Point(badge.Left + (badge.Width - nm.Width) / 2, badge.Top + (badge.Height - nm.Height) / 2));
                dc.DrawText(T(c.CustomName, fs, TextB, Bold, 110), new Point(row.Left + 50, ty));
                double barX = row.Left + 166, barW = Math.Min(110, row.Width * 0.2);
                if (ci != null)
                {
                    double cl = Math.Max(0, ci.CornerLoss) / maxLoss * barW, sl = Math.Max(0, ci.StraightLoss) / maxLoss * barW;
                    var b = LossBrush(ci);
                    double bh = Math.Max(5, rowH - 14);
                    dc.DrawRectangle(b, null, new Rect(barX, y + (rowH - 2 - bh) / 2, cl, bh));
                    dc.PushOpacity(0.5); dc.DrawRectangle(b, null, new Rect(barX + cl, y + (rowH - 2 - bh) / 2, sl, bh)); dc.Pop();
                    dc.DrawText(T(ci.AvgLoss.ToString("+0.00;-0.00", CultureInfo.InvariantCulture) + " s", fs, TextB, Bold), new Point(barX + barW + 6, ty));
                    string s = ci.Short.Length > 0 ? ci.Short : (ci.AvgLoss < 0.04 ? "on par" : "check speed trace");
                    dc.DrawText(T(s, fs, ci.Short.Length > 0 ? Amber : Dim, Font, row.Right - (barX + barW + 64)), new Point(barX + barW + 62, ty));
                }
                else dc.DrawText(T("no data yet", fs, Dim, Font), new Point(barX, ty));
                _hits.Add(new KeyValuePair<Rect, int>(row, c.Number));
                y += rowH;
            }
        }

        // ---------------- corner detail ----------------
        // ---- text styles for the corner details: one body colour and size, square accent bullets, airy line spacing ----
        static readonly Brush BodyB = F(255, 205, 211, 219), AccentB = F(255, 79, 140, 255);
        double _detailFs = 12.5;

        /// Wrapped paragraph with roomier line spacing.
        FormattedText Para(string s, double size, Brush b, Typeface tf, double maxW)
        {
            var ft = T(s, size, b, tf, maxW, 1000);
            ft.LineHeight = Math.Round(size * 1.5);
            return ft;
        }

        double Bullet(DrawingContext dc, double x, double y, double w, string text, double fs)
        {
            var ft = Para(text, fs, BodyB, Font, w - 18);
            double lh = Math.Round(fs * 1.5);
            dc.DrawRoundedRectangle(AccentB, null, new Rect(x + 2, y + lh / 2 - 2.5, 5, 5), 1.5, 1.5);
            dc.DrawText(ft, new Point(x + 16, y));
            return y + ft.Height + 6;
        }

        double Heading(DrawingContext dc, double x, double y, string text)
        {
            var ft = T(text, 12.5, TextB, Bold);
            dc.DrawText(ft, new Point(x, y));
            return y + ft.Height + 6;
        }

        /// "Label: value" row with the label quiet and the value standing out.
        double Stat(DrawingContext dc, double x, double y, double w, string label, string value, Brush valueB)
        {
            var lf = T(label, 12.5, Dim, Font);
            var vf = TFit(value, 12.5, valueB, Bold, Math.Max(40, w - lf.Width - 8), 1, 9.5);
            dc.DrawText(lf, new Point(x, y));
            dc.DrawText(vf, new Point(x + lf.Width + 8, y));
            return y + Math.Max(lf.Height, vf.Height) + 6;
        }

        void DrawDetail(DrawingContext dc, Rect r, Corner c, CornerInsight ci, List<LapRecord> laps, LapTrace refLap)
        {
            dc.DrawRoundedRectangle(Card, null, r, 10, 10);
            double x = r.Left + 14, y = r.Top + 10, w = r.Width - 28;
            var title = TFit(c.Name + (c.CustomName.Length > 0 ? "  " + c.CustomName : ""), 22, TextB, Bold, w * 0.6, 1, 14);
            dc.DrawText(title, new Point(x, y - 2));
            string sub = string.Format(CultureInfo.InvariantCulture, "Fast drivers: {0} at {1:0} m, {2:0} km/h minimum, gear {3}",
                c.Braked ? "brake" : "lift", c.BrakePct * refLap.LengthM, c.MinSpeed * 3.6, c.ApexGear);
            double subW = w - title.Width - 12;
            bool subBelow = Lines(sub, 10, Font, subW) > 1;     // too narrow beside the title: put it underneath
            var subFt = TFit(sub, 12, Dim, Font, subBelow ? w : subW, 1, 9);
            dc.DrawText(subFt, subBelow ? new Point(x, y + title.Height) : new Point(x + title.Width + 12, y + Math.Max(0, title.Height - subFt.Height) / 2 + 2));
            y += title.Height + (subBelow ? subFt.Height + 2 : 0) + 6;
            var rp = RefPoints(c, refLap);
            bool showRp = rp.Count > 0;
            if (ci != null)
            {
                // one body size for everything; pick the largest where the summary, tips (and reference points) fit
                // in full, leaving room for the charts below
                double room = Math.Max(60, r.Bottom - y - 250);
                double fs = 13.5;
                Func<double, bool, double> need = (s, withRp) =>
                {
                    double hh = Para(ci.Summary, s, TextB, Bold, w).Height + 10;
                    foreach (var tip in ci.Tips) hh += Para(tip, s, BodyB, Font, w - 18).Height + 6;
                    if (withRp) { hh += 26; foreach (var l in rp) hh += Para(l, s, BodyB, Font, w - 18).Height + 6; }
                    return hh;
                };
                for (; fs > 10.75; fs -= 0.5) if (need(fs, showRp) <= room) break;
                if (showRp && need(fs, true) > room) { showRp = false; for (fs = 13.5; fs > 10.75; fs -= 0.5) if (need(fs, false) <= room) break; }
                fs = Math.Max(11, fs);
                _detailFs = fs;
                var sum = Para(ci.Summary, fs, ci.AvgLoss > 0.03 ? Amber : Green, Bold, w);
                dc.DrawText(sum, new Point(x, y));
                y += sum.Height + 10;
                foreach (var tip in ci.Tips) y = Bullet(dc, x, y, w, tip, fs);
                y += 6;
            }
            else showRp = showRp && r.Bottom - y > 320;

            // where the fast drivers do each thing (only when the charts below still fit; they matter more)
            if (showRp)
            {
                y = Heading(dc, x, y, "Where the fast drivers do it");
                foreach (var line in rp) y = Bullet(dc, x, y, w, line, _detailFs);
                y += 6;
            }

            var res = laps.Select(l => LapHistory.ResultFor(l, c.Number, c)).Where(k => k != null).ToList();
            if (res.Count == 0)
            {
                dc.DrawText(T("No laps for this corner yet. Drive clean laps against this reference.", 13, Dim, Font, w), new Point(x, y));
                return;
            }

            double lx = x;
            dc.DrawEllipse(Cyan, null, new Point(lx + 5, y + 8), 4.5, 4.5);
            var l1 = T("your laps (newest brightest)", 11, Dim, Font); dc.DrawText(l1, new Point(lx + 13, y + 1)); lx += l1.Width + 26;
            dc.DrawLine(new Pen(TextB, 2), new Point(lx, y + 2), new Point(lx, y + 14));
            var l2 = T("your average", 11, Dim, Font); dc.DrawText(l2, new Point(lx + 6, y + 1)); lx += l2.Width + 22;
            dc.DrawRectangle(RedSoft, null, new Rect(lx, y + 2, 14, 12));
            dc.DrawText(T("fast drivers", 11, Dim, Font, r.Right - lx - 30), new Point(lx + 19, y + 1));
            y += 24;

            double chartH = Math.Max(34, Math.Min(52, (r.Bottom - y - 30) / 2 - 22));
            string verb = c.Braked ? "Brake" : "Lift";
            var bpts = res.Where(k => !double.IsNaN(k.BrakeAtM)).Select(k => k.BrakeAtM).ToList();
            int flat = res.Count(k => double.IsNaN(k.BrakeM) && !k.NoBrake);
            int liftInstead = res.Count(k => k.LiftInstead);
            string note = "";
            if (liftInstead > 0) note = "Only lifted (no brake) on " + liftInstead + " laps. ";
            if (flat > 0 && !c.Braked) note += "Flat (no lift) on " + flat + " laps.";
            double lo = double.IsNaN(c.BrakeAbsLo) ? c.BrakePct * refLap.LengthM : c.BrakeAbsLo;
            double hi = double.IsNaN(c.BrakeAbsHi) ? lo : c.BrakeAbsHi;
            double a0 = Math.Min(lo, bpts.DefaultIfEmpty(lo).Min()) - 15, a1 = Math.Max(hi, bpts.DefaultIfEmpty(hi).Max()) + 15;
            double stripTop = y;
            y = Strip(dc, x, y, w, chartH, verb + " point, metres from start/finish (click to see it on the map)", "earlier", "later", a0, a1, lo, hi, bpts, note.Trim());
            _stripRect = new Rect(x, stripTop, w, y - stripTop);

            // speed you arrive with where the fast drivers start braking (explains an early or light brake)
            var es = res.Where(k => !double.IsNaN(k.EntryKph)).Select(k => k.EntryKph).ToList();
            if (es.Count > 0)
            {
                double ea = es.Average();
                y = Stat(dc, x, y, w, "Speed arriving at the braking zone",
                    Math.Abs(ea) < 2 ? "same as the fast drivers" : string.Format(CultureInfo.InvariantCulture, "{0:0} km/h {1}", Math.Abs(ea), ea < 0 ? "slower" : "faster"),
                    ea <= -5 ? Amber : Math.Abs(ea) < 2 ? Green : TextB);
            }

            var ms = res.Where(k => !double.IsNaN(k.MinSpeedKph)).Select(k => k.MinSpeedKph).ToList();
            if (ms.Count > 0)
            {
                double avg = ms.Average();
                y = Stat(dc, x, y, w, "Minimum speed",
                    Math.Abs(avg) < 1 ? "same as the fast drivers" : string.Format(CultureInfo.InvariantCulture, "{0:0} km/h {1}", Math.Abs(avg), avg < 0 ? "slower" : "faster"),
                    avg < -3 ? Amber : Math.Abs(avg) < 1 ? Green : TextB);
                y += 2;
            }
            // the time-loss chart takes the rest of the card
            double lossH = r.Bottom - 10 - y - 40;
            if (lossH >= 40) LossChart(dc, x, y, w, lossH, res.Select(k => k.TimeLoss).ToList(),
                res.Select(k => double.IsNaN(k.StraightLoss) ? 0 : k.StraightLoss).ToList());
        }

        double Strip(DrawingContext dc, double x, double y, double w, double h, string title, string left, string right,
            double a0, double a1, double winLo, double winHi, List<double> vals, string note)
        {
            dc.DrawText(TFit(title, 12.5, TextB, Bold, w, 1, 9), new Point(x, y));
            y += 18;
            var r = new Rect(x, y, w, h);
            dc.DrawRoundedRectangle(PanelBg, null, r, 6, 6);
            Func<double, double> X = v => r.Left + 10 + (v - a0) / Math.Max(1e-6, a1 - a0) * (r.Width - 20);
            double wx0 = X(winLo), wx1 = Math.Max(X(winHi), wx0 + 3);
            dc.DrawRectangle(RedSoft, null, new Rect(wx0, r.Top + 2, wx1 - wx0, r.Height - 4));
            double cy = r.Top + r.Height / 2;
            dc.DrawLine(new Pen(Faint, 1), new Point(r.Left + 6, cy), new Point(r.Right - 6, cy));
            for (int i = 0; i < vals.Count; i++)
            {
                double age = vals.Count == 1 ? 1 : (double)i / (vals.Count - 1);
                dc.PushOpacity(0.3 + 0.7 * age);
                dc.DrawEllipse(Cyan, null, new Point(X(vals[i]), cy), 2.5 + 2 * age, 2.5 + 2 * age);
                dc.Pop();
            }
            if (vals.Count > 0)
            {
                double mx = X(vals.Average());
                dc.DrawLine(new Pen(TextB, 2), new Point(mx, r.Top + 4), new Point(mx, r.Bottom - 4));
            }
            if (note.Length > 0) dc.DrawText(T(note, 11, Amber, Font, r.Width - 16), new Point(r.Left + 8, r.Bottom - 15));
            dc.DrawText(T(left, 10, Dim, Font), new Point(r.Left + 4, r.Bottom + 1));
            var rt = T(right, 10, Dim, Font);
            dc.DrawText(rt, new Point(r.Right - rt.Width - 4, r.Bottom + 1));
            return r.Bottom + 16;
        }

        /// Plain reference points for a corner from the fast drivers' lap: brake or lift point against the turn-in (and the
        /// distance boards most tracks have), against the previous corner's exit, then turn-in, apex and throttle.
        List<string> RefPoints(Corner c, LapTrace refLap)
        {
            var o = new List<string>();
            double L = refLap.LengthM;
            if (L <= 0) return o;
            var ic = CultureInfo.InvariantCulture;
            Func<double, double, double> M = (a, b) => { double d = b - a; if (d < -0.5) d += 1; else if (d > 0.5) d -= 1; return d * L; };
            string verb = c.Braked ? "Brake" : "Lift";

            double toTurn = M(c.BrakePct, c.TurnInPct);
            if (toTurn > 15)
            {
                double board = Math.Round(toTurn / 50) * 50;
                string b = board >= 50 && Math.Abs(toTurn - board) <= 15 ? ", around the " + board.ToString("0", ic) + " board if there are distance boards" : "";
                o.Add(string.Format(ic, "{0} about {1:0} m before you turn in{2}.", verb, toTurn, b));
            }
            var corners = _ctl.Coach.Corners;
            var prev = corners.Where(k => k.Number != c.Number).OrderBy(k => { double d = M(k.EndPct, c.BrakePct); return d < 0 ? 1e9 : d; }).FirstOrDefault();
            if (prev != null)
            {
                double gapM = M(prev.EndPct, c.BrakePct);
                double gapS = refLap.TimeAt(c.BrakePct) - refLap.TimeAt(prev.EndPct);
                if (gapM > 20 && gapM < 700 && gapS > 0)
                    o.Add(string.Format(ic, "That's {0:0} m ({1:0.0} s) after the exit of {2}.", gapM, gapS, prev.Label));
            }
            double toApex = M(c.TurnInPct, c.ApexPct);
            o.Add(string.Format(ic, "Apex {0:0} m after turn-in, at {1:0} km/h in gear {2}.", Math.Max(0, toApex), c.MinSpeed * 3.6, c.ApexGear));
            double thr = M(c.ApexPct, c.ThrottlePct);
            o.Add(Math.Abs(thr) < 8 ? "Back on the throttle (over half) right at the apex."
                : string.Format(ic, "Back on the throttle (over half) about {0:0} m {1} the apex.", Math.Abs(thr), thr > 0 ? "after" : "before"));
            return o;
        }

        /// Time lost (or gained) on every lap at this corner: solid = in the corner, faded = on the straight after.
        /// Dashed line = your average, white outline = your best, trend = recent laps vs earlier ones.
        void LossChart(DrawingContext dc, double x, double y, double w, double h, List<double> corner, List<double> straight)
        {
            var ic = CultureInfo.InvariantCulture;
            int n = corner.Count;
            var tot = Enumerable.Range(0, n).Select(i => corner[i] + straight[i]).ToList();
            Func<double, string> S = v => (v >= 0 ? "+" : "-") + Math.Abs(v).ToString("0.00", ic) + " s";

            // title row: what it is, plus how it's going
            dc.DrawText(TFit("Time lost here on each lap, oldest to newest", 12.5, TextB, Bold, w * 0.6, 1, 9), new Point(x, y));
            if (n >= 6)
            {
                int k = Math.Min(5, n / 2);
                double early = tot.Take(k).Average(), late = tot.Skip(n - k).Average(), dlt = late - early;
                string tr = Math.Abs(dlt) < 0.02 ? "steady" : dlt < 0 ? "improving: " + Math.Abs(dlt).ToString("0.00", ic) + " s better lately"
                                                                     : "getting worse: " + dlt.ToString("0.00", ic) + " s more lately";
                var tf = TFit(tr, 11.5, Math.Abs(dlt) < 0.02 ? Dim : dlt < 0 ? Green : Amber, Bold, w * 0.4, 1, 9);
                dc.DrawText(tf, new Point(x + w - tf.Width, y + 1));
            }
            y += 18;
            // key
            double kx = x;
            dc.DrawRectangle(Red, null, new Rect(kx, y + 3, 10, 9)); kx += 14;
            var k1 = T("in the corner", 10, Dim, Font); dc.DrawText(k1, new Point(kx, y)); kx += k1.Width + 12;
            dc.DrawRectangle(F(110, 235, 77, 75), null, new Rect(kx, y + 3, 10, 9)); kx += 14;
            var k2 = T("straight after", 10, Dim, Font); dc.DrawText(k2, new Point(kx, y)); kx += k2.Width + 12;
            dc.DrawLine(new Pen(TextB, 1) { DashStyle = DashStyles.Dash }, new Point(kx, y + 7), new Point(kx + 16, y + 7)); kx += 20;
            var k3 = T("your average", 10, Dim, Font); dc.DrawText(k3, new Point(kx, y)); kx += k3.Width + 12;
            dc.DrawRectangle(null, new Pen(TextB, 1.5), new Rect(kx, y + 2, 10, 10)); kx += 14;
            dc.DrawText(T("your best", 10, Dim, Font), new Point(kx, y));
            y += 18;

            var r = new Rect(x, y, w, h);
            dc.DrawRoundedRectangle(PanelBg, null, r, 6, 6);
            if (n == 0) return;
            double hi = Math.Max(0.05, tot.Concat(corner).Max()), lo = Math.Min(0, Math.Min(tot.Min(), corner.Min()));
            hi *= 1.18; if (lo < 0) lo *= 1.18;
            double top = r.Top + 16, bot = r.Bottom - 6;
            Func<double, double> Y = v => bot - (v - lo) / Math.Max(1e-6, hi - lo) * (bot - top);
            double zero = Y(0);
            dc.DrawLine(new Pen(Faint, 1), new Point(r.Left + 4, zero), new Point(r.Right - 4, zero));

            // the most recent laps that fit
            double gapPx = 4, bw = Math.Max(6, Math.Min(44, (r.Width - 70) / n - gapPx));
            int fit = Math.Max(1, (int)((r.Width - 70) / (bw + gapPx)));
            int first = Math.Max(0, n - fit);
            int best = tot.IndexOf(tot.Min());
            for (int i = first; i < n; i++)
            {
                double bx = r.Left + 10 + (i - first) * (bw + gapPx);
                double c0 = corner[i], s0 = straight[i], t0 = tot[i];
                Brush sev = t0 > 0.08 ? Red : t0 > 0.03 ? Amber : Green;
                Brush faded = t0 > 0.08 ? F(110, 235, 77, 75) : t0 > 0.03 ? F(110, 245, 176, 65) : F(110, 46, 204, 113);
                // corner part from zero, straight part stacked on it
                var cr = new Rect(bx, Math.Min(zero, Y(c0)), bw, Math.Abs(Y(c0) - zero));
                var sr = new Rect(bx, Math.Min(Y(c0), Y(t0)), bw, Math.Abs(Y(t0) - Y(c0)));
                dc.DrawRectangle(sev, null, cr);
                dc.DrawRectangle(faded, null, sr);
                if (i == best) dc.DrawRectangle(null, new Pen(TextB, 1.5), new Rect(bx - 1, Math.Min(zero, Y(t0)) - 1, bw + 2, Math.Abs(Y(t0) - zero) + 2));
                if (bw >= 26)
                {
                    var vt = T((t0 >= 0 ? "+" : "") + t0.ToString("0.00", ic), 9, t0 > 0.03 ? TextB : Green, Font);
                    double vy = t0 >= 0 ? Y(t0) - vt.Height - 1 : Y(t0) + 1;
                    dc.DrawText(vt, new Point(bx + (bw - vt.Width) / 2, Math.Max(r.Top + 1, Math.Min(r.Bottom - vt.Height, vy))));
                }
            }
            // average line
            double avg = tot.Average(), ay = Y(avg);
            dc.DrawLine(new Pen(TextB, 1) { DashStyle = DashStyles.Dash }, new Point(r.Left + 4, ay), new Point(r.Right - 60, ay));
            var at = T("avg " + S(avg), 10, TextB, Bold);
            dc.DrawText(at, new Point(r.Right - at.Width - 6, ay - at.Height / 2));
            if (first > 0) dc.DrawText(T("last " + (n - first) + " of " + n + " laps", 9, Dim, Font), new Point(r.Left + 8, r.Top + 2));
            var bt = T("best " + S(tot[best]), 9.5, Dim, Font);
            dc.DrawText(bt, new Point(r.Right - bt.Width - 6, r.Top + 2));
        }

        void Bars(DrawingContext dc, double x, double y, double w, double h, string title, List<double> vals)
        {
            dc.DrawText(TFit(title, 12.5, TextB, Bold, w, 1, 9), new Point(x, y));
            y += 18;
            var r = new Rect(x, y, w, h);
            dc.DrawRoundedRectangle(PanelBg, null, r, 6, 6);
            double max = Math.Max(0.1, vals.Select(Math.Abs).DefaultIfEmpty(0).Max());
            double zero = r.Top + r.Height * 0.7;
            dc.DrawLine(new Pen(Faint, 1), new Point(r.Left + 4, zero), new Point(r.Right - 4, zero));
            double bw = Math.Min(24, (r.Width - 20) / Math.Max(1, vals.Count));
            for (int i = 0; i < vals.Count; i++)
            {
                double v = vals[i], bh = Math.Abs(v) / max * (v > 0 ? zero - r.Top - 4 : r.Bottom - zero - 4);
                var b = v > 0.08 ? Red : v > 0.03 ? Amber : Green;
                double bx = r.Left + 10 + i * bw;
                dc.DrawRectangle(b, null, v > 0 ? new Rect(bx, zero - bh, bw - 3, bh) : new Rect(bx, zero, bw - 3, bh));
            }
            dc.DrawText(T("+" + max.ToString("0.00", CultureInfo.InvariantCulture) + " s", 10, Dim, Font), new Point(r.Right - 48, r.Top + 2));
        }
    }
}
