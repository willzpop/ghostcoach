// Main window: sidebar navigation (Coach, Telemetry, Fuel, Reminders, Sessions, Settings, Log), a session status
// card on top, and settings grouped into cards.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GhostCoach
{
    public partial class MainWindow : Window
    {
        readonly Controller _ctl;
        readonly Config _cfg;
        readonly OverlayWindow _overlay, _coachOverlay, _fuelOverlay, _sectorOverlay;
        readonly CoachOverlayView _coachView;
        readonly AudioCoach _audio;
        readonly TextBox _log = Box(true);
        readonly StackPanel _report = new StackPanel();     // "Your patterns" on the Coach page, styled like the corner details
        static readonly Brush BodyTextB = B("#CDD3DB"), BulletB = B("#4F8CFF");

        /// Turns the plain-text report into the app's text style: corner headings with a coloured summary,
        /// square blue bullets, one body size and colour, and room between lines.
        void ShowReport(string text)
        {
            _report.Children.Clear();
            Func<string, Brush, FontWeight, double, Thickness, TextBlock> tb = (s, b, fw, size, m) => new TextBlock
            {
                Text = s, Foreground = b, FontWeight = fw, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = m,
                LineHeight = Math.Round(size * 1.5), LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            var cornerHead = new System.Text.RegularExpressions.Regex(@"^(T\d+[^:]*): (.*)$");
            foreach (var raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line.Trim().Length == 0) { _report.Children.Add(new Border { Height = 6 }); continue; }
                string t = line.TrimStart();
                if (t.StartsWith("•") || t.StartsWith("- "))
                {
                    _report.Children.Add(Bullet(t.TrimStart('•', '-').Trim()));
                    continue;
                }
                var m = cornerHead.Match(t);
                if (m.Success && line == t)
                {
                    // "T3 The Loop: Losing 0.23 s per lap here ..." heading + coloured summary
                    _report.Children.Add(tb(m.Groups[1].Value, TextB, FontWeights.SemiBold, 14.5, new Thickness(0, 12, 0, 2)));
                    string sum = m.Groups[2].Value;
                    _report.Children.Add(tb(sum, sum.StartsWith("Losing") ? WarnB : GoodB, FontWeights.SemiBold, 13, new Thickness(0, 0, 0, 6)));
                    continue;
                }
                if (t.EndsWith(":") || t.StartsWith("Tyres"))
                {
                    _report.Children.Add(tb(t.TrimEnd(':'), TextB, FontWeights.SemiBold, 14.5, new Thickness(0, 12, 0, 4)));
                    continue;
                }
                // indented detail lines (e.g. per tyre) are quieter; top lines are the plain body colour
                _report.Children.Add(tb(t, line != t ? DimB : BodyTextB, FontWeights.Normal, 13, new Thickness(line != t ? 2 : 0, 0, 0, 4)));
            }
        }
        readonly PasswordBox _token = new PasswordBox { Width = 320, Margin = new Thickness(0, 0, 8, 0) };
        Panel _ghostPanel; TextBlock _g61Status, _tokenStatus; Button _g61Btn; CheckBox _aidsToggle;   // shown or enabled per sim

        /// The outcome of the last Garage 61 fetch, under the Fetch button (and on the iRacing page).
        void ShowG61Status()
        {
            string s = _ctl.G61Status;
            bool bad = s.Contains("Pro") || s.Contains("Try again") || s.Contains("only has your own") || s.Contains("didn't") || s.Contains("couldn't") || s.Contains("refused") || s.StartsWith("Garage 61:") || s.StartsWith("No ");
            Brush b = _ctl.G61Busy ? DimB : s.StartsWith("Loaded") ? GoodB : bad ? WarnB : BodyTextB;
            _g61Status.Text = s; _g61Status.Foreground = b;
            _g61Status.Visibility = s.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _g61Btn.Content = _ctl.G61Busy ? "Searching..." : "Fetch from Garage 61";
            if (_tokenStatus != null && s.Length > 0 && !_ctl.G61Busy) { _tokenStatus.Visibility = Visibility.Visible; _tokenStatus.Text = s; _tokenStatus.Foreground = b; }
        }
        readonly TabControl _tabs = new TabControl();
        CheckBox _edit, _secDelta, _secSpeed, _secPedals, _secCoach;
        Slider _scale, _coachScale;
        PatternsPanel _patterns;

        // status card
        readonly TextBlock _stTitle = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold };
        readonly WrapPanel _stChips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        // fuel
        TextBlock _fuelBig, _fuelSub, _fuelBasis, _refText, _pitEntryInfo;
        readonly Dictionary<string, TextBlock> _tiles = new Dictionary<string, TextBlock>();

        static Brush B(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        static readonly Brush BgB = B(Theme.Bg), CardB = B(Theme.Card), CardBorderB = B(Theme.CardBorder), DimB = B(Theme.Dim),
            AccentB = B(Theme.Accent), GoodB = B(Theme.Good), WarnB = B(Theme.Warn), BadB = B(Theme.Bad), TextB = B(Theme.Text);

        // global hotkey Ctrl+Shift+O toggles overlay edit mode (works while iRacing has focus)
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
        const int HotkeyId = 0x6C0A;

        void HookHotkey()
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(this);
            var src = System.Windows.Interop.HwndSource.FromHwnd(helper.Handle);
            src.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x0312 && wp.ToInt32() == HotkeyId) { _edit.IsChecked = _edit.IsChecked != true; handled = true; }
                return IntPtr.Zero;
            });
            if (!RegisterHotKey(helper.Handle, HotkeyId, 0x0002 | 0x0004 | 0x4000, 0x4F))
                _ctl.Log("Could not register Ctrl+Shift+O (another app uses it). Use the 'Edit overlays' switch instead.");
            _hotkeyHwnd = helper.Handle;
            src.AddHook((IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x00FF) _wheel.OnRawInput(lp);   // WM_INPUT: wheel buttons beyond 32
                if (msg == 0x0312 && wp.ToInt32() == DeltaHotkeyId) { ToggleDeltaMode(); handled = true; }
                if (msg == 0x0312 && wp.ToInt32() == LmuSetHotkeyId) { LmuSetPoint(); handled = true; }
                if (msg == 0x0312 && wp.ToInt32() == LmuResetHotkeyId) { LmuDoReset(); handled = true; }
                if (msg == 0x0312 && wp.ToInt32() == EvoSetHotkeyId) { EvoSetPoint(); handled = true; }
                if (msg == 0x0312 && wp.ToInt32() == EvoResetHotkeyId) { EvoDoReset(); handled = true; }
                if (msg == 0x0312 && wp.ToInt32() == EvoRepairHotkeyId) { EvoRepair(); handled = true; }
                return IntPtr.Zero;
            });
            RegisterDeltaKey();
            _wheel.Register(_hotkeyHwnd);
            Closed += (s, e) => { UnregisterHotKey(helper.Handle, HotkeyId); UnregisterHotKey(helper.Handle, DeltaHotkeyId); LmuKeys(false); };
        }

        // ---------------- text lap delta: mode switch by key or wheel button ----------------
        const int DeltaHotkeyId = 0x6C0B;
        IntPtr _hotkeyHwnd;
        OverlayWindow _deltaOverlay;
        DeltaTextView _deltaView;
        readonly WheelButtons _wheel = new WheelButtons();
        Action<string> _assignWheel;      // waiting for a wheel button to assign
        TextBlock _deltaModeText;
        Dropdown _deltaPicker;

        // -1, -1 is Config's "never placed". Any other spot is kept, negative ones too: with several screens the ones left of
        // (or above) the main screen have negative coordinates, and a lap delta put there used to jump back to the middle.
        static bool DeltaTextUnplaced(Config c) { return c.DeltaTextLeft == -1 && c.DeltaTextTop == -1; }

        void CentreDeltaText()
        {
            // a little above the middle of the main screen
            _cfg.DeltaTextLeft = Math.Round(SystemParameters.PrimaryScreenWidth / 2 - 100 * Math.Max(0.5, _cfg.DeltaTextScale));
            _cfg.DeltaTextTop = Math.Round(SystemParameters.PrimaryScreenHeight * 0.36);
        }

        void RegisterDeltaKey()
        {
            if (_hotkeyHwnd == IntPtr.Zero) return;
            UnregisterHotKey(_hotkeyHwnd, DeltaHotkeyId);
            uint mods, vk;
            if (!HotkeyText.Parse(_cfg.DeltaModeKey, out mods, out vk)) return;
            if (!RegisterHotKey(_hotkeyHwnd, DeltaHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.DeltaModeKey + " for the lap delta (another app uses it). Pick another key on the Coach page.");
        }

        /// Next choice (key / wheel button), or a given one (the buttons on the Coach page).
        void ToggleDeltaMode() { int i = Array.IndexOf(DeltaTextView.Modes, _deltaView.Mode); SetDeltaMode(DeltaTextView.Modes[(i + 1) % DeltaTextView.Modes.Length]); }

        void SetDeltaMode(string mode)
        {
            _cfg.DeltaTextMode = mode;
            _cfg.Save();
            _deltaView.Flash();
            if (_deltaModeText != null) _deltaModeText.Text = DeltaModeLine();
            if (_deltaPicker != null) { string n = DeltaTextView.NameOf(_deltaView.Mode).Substring(3); _deltaPicker.Content = char.ToUpper(n[0]) + n.Substring(1) + "  ▾"; }
            _ctl.Log("Lap delta now " + _deltaView.ModeName + ".");
        }

        string DeltaModeLine()
        {
            switch (_deltaView != null ? _deltaView.Mode : _cfg.DeltaTextMode)
            {
                case "optimal": return "Showing: against your optimal lap, your best time in every sector ever (same wet / dry conditions).";
                case "sessopt": return "Showing: against this session's optimal lap, your best time in every sector today.";
                case "best": return "Showing: against your best lap ever on this car and track (same wet / dry conditions).";
                case "sessbest": return "Showing: against your best lap this session.";
                default: return "Showing: against the reference lap.";
            }
        }

        void PollWheel()
        {
            List<string> down;
            try { down = _wheel.Pressed(); } catch { return; }
            if (down.Count == 0) return;
            if (_assignWheel != null) { var a = _assignWheel; _assignWheel = null; a(down[0]); return; }
            if (!string.IsNullOrEmpty(_cfg.DeltaModeButton) && down.Contains(_cfg.DeltaModeButton)) ToggleDeltaMode();
            if (_lmuKeysOn && !string.IsNullOrEmpty(_cfg.LmuSetButton) && down.Contains(_cfg.LmuSetButton)) LmuSetPoint();
            if (_lmuKeysOn && !string.IsNullOrEmpty(_cfg.LmuResetButton) && down.Contains(_cfg.LmuResetButton)) LmuDoReset();
            if (_evoKeysOn && !string.IsNullOrEmpty(_cfg.EvoSetButton) && down.Contains(_cfg.EvoSetButton)) EvoSetPoint();
            if (_evoKeysOn && !string.IsNullOrEmpty(_cfg.EvoResetButton) && down.Contains(_cfg.EvoResetButton)) EvoDoReset();
            if (_evoKeysOn && !string.IsNullOrEmpty(_cfg.EvoRepairButton) && down.Contains(_cfg.EvoRepairButton)) EvoRepair();
        }

        UIElement BuildDeltaCard()
        {
            var cfg = _cfg;
            var c = Card("Lap delta", "Just the time, like iRacing's: \"+0.24\" in red when you're slower, \"-0.31\" in green when faster, near the middle of the screen.");
            var g = Grid2();
            g.Add(Toggle("Lap delta overlay", "Drag it where you want with Edit overlays", cfg.ShowDeltaText, v => { cfg.ShowDeltaText = v; UpdateOverlays(); cfg.Save(); }));
            Body(c).Children.Add(g.Panel);
            var mr = Row();
            mr.Children.Add(new TextBlock { Text = "Against", Width = 150, VerticalAlignment = VerticalAlignment.Center });
            Body(c).Children.Add(mr);
            // one list with all five choices; the key / wheel button steps through them in this order
            Func<string, string> label = m => { string n = DeltaTextView.NameOf(m).Substring(3); return char.ToUpper(n[0]) + n.Substring(1); };
            string curMode = Array.IndexOf(DeltaTextView.Modes, cfg.DeltaTextMode) >= 0 ? cfg.DeltaTextMode : "ref";
            _deltaPicker = new Dropdown(label(curMode)) { MinWidth = 260, HorizontalContentAlignment = HorizontalAlignment.Left };
            _deltaPicker.Items = () => DeltaTextView.Modes.Select(m => new DropItem { Text = label(m), Checked = (Array.IndexOf(DeltaTextView.Modes, _cfg.DeltaTextMode) >= 0 ? _cfg.DeltaTextMode : "ref") == m, OnPick = () => SetDeltaMode(m) }).ToList();
            mr.Children.Add(_deltaPicker);
            _deltaModeText = new TextBlock { Text = DeltaModeLine(), Foreground = DimB, Margin = new Thickness(150, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
            Body(c).Children.Add(_deltaModeText);

            // keyboard shortcut: click, then press the keys
            var kr = Row();
            kr.Children.Add(new TextBlock { Text = "Switch with key", Width = 150, VerticalAlignment = VerticalAlignment.Center });
            var keyBtn = new Button { Content = string.IsNullOrEmpty(cfg.DeltaModeKey) ? "none" : cfg.DeltaModeKey, MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
            bool waitingKey = false;
            keyBtn.Click += (s, e) => { waitingKey = true; keyBtn.Content = "Press the keys..."; keyBtn.Focus(); };
            keyBtn.PreviewKeyDown += (s, e) =>
            {
                if (!waitingKey) return;
                var k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftShift || k == Key.RightShift || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LWin || k == Key.RWin) return;
                e.Handled = true; waitingKey = false;
                if (k == Key.Escape) { keyBtn.Content = string.IsNullOrEmpty(cfg.DeltaModeKey) ? "none" : cfg.DeltaModeKey; return; }
                cfg.DeltaModeKey = HotkeyText.From(Keyboard.Modifiers, k); cfg.Save();
                keyBtn.Content = cfg.DeltaModeKey;
                RegisterDeltaKey();
            };
            kr.Children.Add(keyBtn);
            kr.Children.Add(Btn("No key", () => { cfg.DeltaModeKey = ""; cfg.Save(); keyBtn.Content = "none"; RegisterDeltaKey(); }));
            Body(c).Children.Add(kr);

            // wheel button: click, then press it on the wheel
            var wr = Row();
            wr.Children.Add(new TextBlock { Text = "Switch with wheel", Width = 150, VerticalAlignment = VerticalAlignment.Center });
            var wl = new TextBlock { Text = WheelButtons.Describe(cfg.DeltaModeButton), MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            wr.Children.Add(wl);
            wr.Children.Add(Btn("Assign", () =>
            {
                wl.Text = "Press the button on your wheel...";
                _assignWheel = code => { cfg.DeltaModeButton = code; cfg.Save(); wl.Text = WheelButtons.Describe(code); _ctl.Log("Lap delta switch: " + WheelButtons.Describe(code) + "."); };
            }));
            wr.Children.Add(Btn("Clear", () => { _assignWheel = null; cfg.DeltaModeButton = ""; cfg.Save(); wl.Text = "none"; }));
            Body(c).Children.Add(wr);

            Slider ds;
            Body(c).Children.Add(SliderRow("Size", 0.5, 3.0, cfg.DeltaTextScale, v => (v * 100).ToString("0") + "%", v => { cfg.DeltaTextScale = v; _deltaOverlay.SetScale(v); }, out ds));
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0),
                Text = "The key and wheel button are for " + Sims.Name(cfg.LayoutSim) + " only: each game keeps its own, so pick a game at the top to set its keys. " +
                       "The optimal lap is your best time in every sector, and the best lap is your fastest clean lap, both from laps in the same conditions (wet laps for a wet track, dry for dry). The all-time ones need one clean lap here first, the session ones one clean lap today. " +
                       "Wheel buttons are read through Windows' game controller list (the first 32 buttons of each device)." });
            return c;
        }

        static TextBox Box(bool mono)
        {
            var tb = new TextBox
            {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily(mono ? "Consolas" : "Segoe UI"), FontSize = mono ? 12 : 13.5
            };
            // more air between lines in reports
            if (!mono) { TextBlock.SetLineHeight(tb, 22); TextBlock.SetLineStackingStrategy(tb, LineStackingStrategy.BlockLineHeight); }
            return tb;
        }

        public MainWindow(Controller ctl)
        {
            _ctl = ctl; _cfg = ctl.Cfg;
            var cfg = _cfg;
            Title = "GhostCoach";
            Width = 1320; Height = 920; MinWidth = 1000; MinHeight = 640;
            Background = BgB;
            Topmost = cfg.AlwaysOnTop;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            TextElement.SetForeground(this, TextB);

            _overlay = new OverlayWindow(new OverlayView(ctl.Coach, cfg),
                () => new Point(cfg.OverlayLeft, cfg.OverlayTop), p => { cfg.OverlayLeft = p.X; cfg.OverlayTop = p.Y; }, cfg.OverlayScale, "GhostCoach Telemetry");
            _overlay.LayoutChanged += () => cfg.Save();
            _coachView = new CoachOverlayView(ctl.Coach, cfg) { Reminders = ctl.Reminders, Tyres = ctl.Tyres };
            _coachOverlay = new OverlayWindow(_coachView,
                () => new Point(cfg.CoachLeft, cfg.CoachTop), p => { cfg.CoachLeft = p.X; cfg.CoachTop = p.Y; }, cfg.CoachScale, "GhostCoach Coach");
            _coachOverlay.LayoutChanged += () => cfg.Save();
            _fuelOverlay = new OverlayWindow(new FuelOverlayView(ctl.Fuel),
                () => new Point(cfg.FuelLeft, cfg.FuelTop), p => { cfg.FuelLeft = p.X; cfg.FuelTop = p.Y; }, cfg.FuelScale, "GhostCoach Fuel");
            _fuelOverlay.LayoutChanged += () => cfg.Save();
            _sectorOverlay = new OverlayWindow(new SectorOverlayView(ctl.Sectors),
                () => new Point(cfg.SectorLeft, cfg.SectorTop), p => { cfg.SectorLeft = p.X; cfg.SectorTop = p.Y; }, cfg.SectorScale, "GhostCoach Sectors");
            _sectorOverlay.LayoutChanged += () => cfg.Save();
            if (DeltaTextUnplaced(cfg)) CentreDeltaText();
            _deltaView = new DeltaTextView(ctl.Coach, ctl.Sectors, cfg);
            _deltaOverlay = new OverlayWindow(_deltaView,
                () => new Point(cfg.DeltaTextLeft, cfg.DeltaTextTop), p => { cfg.DeltaTextLeft = p.X; cfg.DeltaTextTop = p.Y; }, cfg.DeltaTextScale, "GhostCoach Delta");
            _deltaOverlay.LayoutChanged += () => cfg.Save();
            TimingOverlaysCreate();  // relative, standings and weather for every game (MainWindowTimingOverlays.cs)

            _audio = new AudioCoach(cfg);
            _audio.Attach(ctl.Coach, () => ctl.FeatureOn("Audio"));
            ctl.Reminders.Speak += text => _audio.SayReminder(text);

            _patterns = new PatternsPanel(ctl);
            _telemetryTab = Tab("Telemetry", _patterns);
            var logCard = Card("Log", "Everything GhostCoach does, newest at the bottom.");
            _log.Height = 600;
            ((Panel)logCard.Child).Children.Add(_log);
            _logTab = Tab("Log", Page(logCard));
            _tabs.Tag = BuildStatusCard();
            BuildTabs();
            _ctl.G61Changed += () => Dispatcher.BeginInvoke(new Action(() => { if (_g61Status != null) ShowG61Status(); }));
            _ctl.Sectors.Changed += () => Dispatcher.BeginInvoke(new Action(RefreshSectors));
            Content = _tabs;
            _tabs.SelectionChanged += (s, e) =>
            {
                if (e.Source != _tabs || _buildingTabs) return;
                var ti = _tabs.SelectedItem as TabItem;
                if (ti == null) return;
                var h = ti.Header as TextBlock;
                if (h == null) return;
                if (h.Text == "Laps") RefreshLaps();
                if (h.Text == "Reference") RefreshCandidates();
                if (h.Text == "Setup") { if (Sims.HasIbt(Game)) ShowLoadedSetup(); if (_labPlan == null) RefreshSetupLab(); }
            };

            _ctl.OnLog += line => Dispatcher.BeginInvoke(new Action(() =>
            {
                _log.AppendText(line + Environment.NewLine);
                if (_log.LineCount > 800) _log.Text = _log.Text.Substring(_log.Text.Length / 2);
                _log.ScrollToEnd();
            }));
            _ctl.OnInsights += () => Dispatcher.BeginInvoke(new Action(() => ShowReport(_ctl.InsightReport())));

            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += (s, e) => { UpdateStatus(); UpdateOverlays(); UpdateFuel(); };
            t.Start();

            SourceInitialized += (s, e) => HookHotkey();
            Loaded += (s, e) =>
            {
                _ctl.Log("GhostCoach ready. Data folder: " + Controller.DataRoot);
                if (cfg.Token.Length == 0) _ctl.Log("Tip: add a Garage 61 token on the iRacing page to download reference laps and ghosts automatically.");
                ShowReport(_ctl.InsightReport());
                UpdateStatus(); UpdateOverlays(); UpdateFuel();
            };
            Closed += (s, e) => { cfg.Save(); _overlay.Close(); _coachOverlay.Close(); _fuelOverlay.Close(); _sectorOverlay.Close(); _deltaOverlay.Close(); TimingOverlaysClose(); _audio.Dispose(); };

            // wheel button for the delta mode (and for assigning it)
            var wt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            wt.Tick += (s, e) => { PollWheel(); LmuKeysTick(); EvoKeysTick(); };
            wt.Start();
        }

        // ---------------- building blocks ----------------
        static TabItem Tab(string name, UIElement content)
        {
            return new TabItem { Header = new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold }, Content = content };
        }

        static UIElement Page(params UIElement[] cards)
        {
            // pages grow with the window (up to a comfortable reading width) instead of stopping at a fixed width
            var sp = new StackPanel { Margin = new Thickness(12, 0, 12, 12), MaxWidth = 1600, HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var c in cards) sp.Children.Add(c);
            return new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }

        /// A rounded card with a title and a one-line description; add controls to ((Panel)card.Child).
        static Border Card(string title, string desc)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(desc)) sp.Children.Add(new TextBlock { Text = desc, Foreground = DimB, Margin = new Thickness(0, 4, 0, 14), TextWrapping = TextWrapping.Wrap, LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
            else sp.Children.Add(new Border { Height = 10 });
            return new Border { Background = CardB, BorderBrush = CardBorderB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20, 16, 20, 18), Margin = new Thickness(0, 12, 0, 0), Child = sp };
        }
        static Panel Body(Border card) { return (Panel)card.Child; }

        static CheckBox Toggle(string title, string desc, bool v, Action<bool> on)
        {
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(desc)) content.Children.Add(new TextBlock { Text = desc, Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0), LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
            var c = new CheckBox { Content = content, IsChecked = v, Margin = new Thickness(0, 7, 24, 7) };
            c.Checked += (o, e) => on(true);
            c.Unchecked += (o, e) => on(false);
            return c;
        }

        static UniformGrid2 Grid2() { return new UniformGrid2(); }

        static Grid SliderRow(string label, double min, double max, double v, Func<double, string> fmt, Action<double> on, out Slider slider)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var s = new Slider { Minimum = min, Maximum = max, Value = v, VerticalAlignment = VerticalAlignment.Center,
                                 SmallChange = (max - min) / 50, LargeChange = (max - min) / 10 };
            var val = new TextBlock { Text = fmt(v), Foreground = DimB, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            s.ValueChanged += (o, e) => { val.Text = fmt(s.Value); on(s.Value); };
            Grid.SetColumn(s, 1); Grid.SetColumn(val, 2);
            g.Children.Add(l); g.Children.Add(s); g.Children.Add(val);
            slider = s;
            return g;
        }

        static StackPanel Row() { return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) }; }
        static Button Btn(string s, Action a, bool primary = false)
        {
            var b = new Button { Content = s, VerticalAlignment = VerticalAlignment.Center };
            if (primary) b.Style = (Style)Application.Current.FindResource("PrimaryButton");
            b.Click += (o, e) => a();
            return b;
        }
        static Border Chip(string text, Brush fg, Brush bg)
        {
            return new Border { CornerRadius = new CornerRadius(12), Background = bg, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 6),
                Child = new TextBlock { Text = text, Foreground = fg, FontSize = 12, FontWeight = FontWeights.SemiBold } };
        }
        static Brush Soft(Brush b) { var c = ((SolidColorBrush)b).Color; var s = new SolidColorBrush(Color.FromArgb(40, c.R, c.G, c.B)); s.Freeze(); return s; }

        // ---------------- status card ----------------
        UIElement BuildStatusCard()
        {
            var sp = new StackPanel();
            sp.Children.Add(BuildGamePicker());
            sp.Children.Add(_stTitle);
            sp.Children.Add(_stChips);
            return new Border { Background = CardB, BorderBrush = CardBorderB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20, 14, 20, 10), Child = sp, MaxWidth = 1600, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(12, 0, 12, 0) };
        }

        DateTime _ams2Checked = DateTime.MinValue;
        bool _ams2Off;

        void UpdateStatus()
        {
            var s = _ctl.Coach.Snapshot();
            var ctx = _ctl.Coach.Ctx;
            // the picked game follows the sim you're driving
            if (ctx != null && !_ctl.Coach.Offline && _ctl.InCar && _cfg.SwitchLayout(ctx.Sim)) { ApplyLayout(ctx.SimName); BuildTabs(); }
            _stTitle.Text = ctx == null ? "Waiting for " + Sims.Name(Game) : ctx.CarName + "  at  " + ctx.TrackDisplay + (string.IsNullOrEmpty(ctx.TrackConfig) ? "" : ", " + ctx.TrackConfig);
            _stChips.Children.Clear();
            if (ctx != null) _stChips.Children.Add(Chip(ctx.SimName, TextB, Soft(AccentB)));
            if (ctx != null) _stChips.Children.Add(Chip(ctx.IsTestDrive ? "Test drive" : ctx.SessionType, AccentB, Soft(AccentB)));
            // Garage 61 and ghosts are iRacing only
            bool ir = ctx == null || ctx.IsIRacing;
            if (_ghostPanel != null) _ghostPanel.Visibility = Sims.HasGhost(ir ? Sims.IRacing : ctx.Sim) ? Visibility.Visible : Visibility.Collapsed;
            if (_g61Btn != null) _g61Btn.IsEnabled = ir;
            if (_aidsToggle != null) _aidsToggle.IsEnabled = ir || Sims.HasAidLevels(ctx.Sim);
            _stChips.Children.Add(Chip(s.Ref == null ? "No reference" : "Reference: " + s.RefLabel, s.Ref == null ? WarnB : GoodB, Soft(s.Ref == null ? WarnB : GoodB)));
            // AMS2 open but nothing to read: its Shared Memory option is off by default
            if (ctx == null && Game == Sims.Ams2 && (DateTime.UtcNow - _ams2Checked).TotalSeconds > 2)
            {
                _ams2Checked = DateTime.UtcNow;
                _ams2Off = Ams2Source.SharedMemoryOff;
            }
            if (ctx == null && Game == Sims.Ams2 && _ams2Off)
            {
                _stTitle.Text = "Automobilista 2 is open, but its shared memory is off";
                _stChips.Children.Add(Chip("In AMS2: Options, System, Shared Memory: Project CARS 2 (restart AMS2 if this stays)", WarnB, Soft(WarnB)));
            }
            else if (s.Status.Length > 0) _stChips.Children.Add(Chip(s.Status, s.Status.StartsWith("Lap ignored") ? WarnB : DimB, Soft(DimB)));
            // master switch: say so rather than look like it's waiting
            if (!_ctl.InCar && !_cfg.GameOn(Game)) _stTitle.Text = "GhostCoach is switched off for " + Sims.Name(Game);
            string offRunning = _ctl.RunningButOff;
            if (offRunning != null) _stChips.Children.Add(Chip(Sims.Name(offRunning) + " is running, but GhostCoach is switched off for it", WarnB, Soft(WarnB)));
            if (_refText != null) _refText.Text = s.Ref == null ? "No reference loaded yet." : "Comparing with: " + s.RefLabel;
        }

        /// Puts the overlays where the active sim's layout says (after a sim change), and updates the controls to match.
        void ApplyLayout(string simName)
        {
            var c = _cfg;
            _overlay.Left = c.OverlayLeft; _overlay.Top = c.OverlayTop;
            _coachOverlay.Left = c.CoachLeft; _coachOverlay.Top = c.CoachTop;
            _fuelOverlay.Left = c.FuelLeft; _fuelOverlay.Top = c.FuelTop;
            _sectorOverlay.Left = c.SectorLeft; _sectorOverlay.Top = c.SectorTop; _sectorOverlay.SetScale(c.SectorScale);
            if (DeltaTextUnplaced(c)) CentreDeltaText();
            _deltaOverlay.Left = c.DeltaTextLeft; _deltaOverlay.Top = c.DeltaTextTop; _deltaOverlay.SetScale(c.DeltaTextScale); _deltaOverlay.Relayout();
            RegisterDeltaKey();      // each game has its own key and wheel button
            _assignWheel = null;
            _overlay.SetScale(c.OverlayScale); _coachOverlay.SetScale(c.CoachScale); _fuelOverlay.SetScale(c.FuelScale);
            bool d = c.ShowDelta, sp = c.ShowSpeed, pe = c.ShowPedals, co = c.ShowCoach;
            if (_secDelta != null) { _secDelta.IsChecked = d; _secSpeed.IsChecked = sp; _secPedals.IsChecked = pe; _secCoach.IsChecked = co; }
            c.ShowDelta = d; c.ShowSpeed = sp; c.ShowPedals = pe; c.ShowCoach = co;
            if (_scale != null) _scale.Value = c.OverlayScale;
            if (_coachScale != null) _coachScale.Value = c.CoachScale;
            _overlay.Relayout(); _coachOverlay.Relayout(); _fuelOverlay.Relayout(); _sectorOverlay.Relayout();
            TimingOverlaysApply();
            c.Save();
            _ctl.Log("Overlay layout for " + simName + " loaded. Positions and sizes are saved separately for each sim.");
        }

        // ---------------- Coach page ----------------
        UIElement[] BuildCoachPage()
        {
            var cfg = _cfg;
            bool ir = Game == Sims.IRacing;
            var refCard = Card("Reference laps", ir ? "Your driving is compared with this: a group of fast drivers from Garage 61 when available, otherwise your own best lap or laps you load."
                                                    : "Your driving is compared with this: your own best lap, or laps you load.");
            _refText = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
            Body(refCard).Children.Add(_refText);
            var rb = Row();
            _g61Btn = Btn("Fetch from Garage 61", () => _ctl.RefetchNow(), true);
            if (ir) rb.Children.Add(_g61Btn);
            _g61Status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
            rb.Children.Add(Btn("Load reference CSVs", LoadCsv));
            rb.Children.Add(Btn("Use my best lap", () => _ctl.UseOwnBest()));
            rb.Children.Add(Btn("Open reference folder", () =>
            {
                string dir = _ctl.Coach.Ctx != null ? _ctl.ManualRefDir(_ctl.Coach.Ctx) : Controller.DataRoot;
                Directory.CreateDirectory(dir); Open(dir);
            }));
            Body(refCard).Children.Add(rb);
            Body(refCard).Children.Add(_g61Status);

            var ovCard = Card("Overlays", "Shown on top of the sim (run it borderless or windowed). Which session types they appear in is set on the Sessions page.");
            var g = Grid2();
            g.Add(Toggle("Telemetry overlay", "Delta, speed and inputs against the reference", cfg.ShowOverlay, v => { cfg.ShowOverlay = v; UpdateOverlays(); }));
            g.Add(Toggle("Coach overlay", "Big brake and throttle countdown, feedback on the last corner", cfg.ShowCoachOverlay, v => { cfg.ShowCoachOverlay = v; UpdateOverlays(); }));
            g.Add(Toggle("Reference points", "Under the countdown: e.g. '26 m before turn-in, 1.3 s after Village'", cfg.ShowRefPoints, v => { cfg.ShowRefPoints = v; _coachOverlay.Relayout(); cfg.Save(); }));
            g.Add(Toggle("Pseudo driver", "The reference's steering and pedals drawn under yours", cfg.ShowPseudoDriver, v => { cfg.ShowPseudoDriver = v; _coachOverlay.Relayout(); }));
            _edit = Toggle("Edit overlays", "Drag to move and resize. Shortcut: Ctrl+Shift+O", false, v =>
            {
                _overlay.Editing = v; _coachOverlay.Editing = v; _fuelOverlay.Editing = v; _sectorOverlay.Editing = v; _deltaOverlay.Editing = v; TimingOverlaysEditing(v);
                UpdateOverlays();
                if (!v) cfg.Save();
            });
            g.Add(_edit);
            if (SectorTimer.Supported(Game))
                g.Add(Toggle("Sector times", "Each sector vs your best lap, all-time best and optimal lap", cfg.ShowSectorOverlay, v => { cfg.ShowSectorOverlay = v; UpdateOverlays(); cfg.Save(); }));
            Body(ovCard).Children.Add(g.Panel);
            Body(ovCard).Children.Add(SliderRow("Telemetry size", 0.6, 2.0, cfg.OverlayScale, v => (v * 100).ToString("0") + "%", v => { cfg.OverlayScale = v; _overlay.SetScale(v); }, out _scale));
            Body(ovCard).Children.Add(SliderRow("Coach size", 0.6, 2.5, cfg.CoachScale, v => (v * 100).ToString("0") + "%", v => { cfg.CoachScale = v; _coachOverlay.SetScale(v); }, out _coachScale));
            Slider secScale = null;
            if (SectorTimer.Supported(Game))
                Body(ovCard).Children.Add(SliderRow("Sector times size", 0.5, 2.5, cfg.SectorScale, v => (v * 100).ToString("0") + "%", v => { cfg.SectorScale = v; _sectorOverlay.SetScale(v); }, out secScale));
            Body(ovCard).Children.Add(new TextBlock { Text = "Telemetry overlay sections", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) });
            Action relayout = () => { _overlay.Relayout(); cfg.Save(); };
            var secs = Row();
            _secDelta = Toggle("Delta", null, cfg.ShowDelta, v => { cfg.ShowDelta = v; relayout(); });
            _secSpeed = Toggle("Speed", null, cfg.ShowSpeed, v => { cfg.ShowSpeed = v; relayout(); });
            _secPedals = Toggle("Inputs", null, cfg.ShowPedals, v => { cfg.ShowPedals = v; relayout(); });
            _secCoach = Toggle("Coach text", null, cfg.ShowCoach, v => { cfg.ShowCoach = v; relayout(); });
            secs.Children.Add(_secDelta); secs.Children.Add(_secSpeed); secs.Children.Add(_secPedals); secs.Children.Add(_secCoach);
            var reset = Btn("Reset layout", () =>
            {
                cfg.ResetLayout();
                _secDelta.IsChecked = _secSpeed.IsChecked = _secPedals.IsChecked = true;
                _secCoach.IsChecked = false;
                _scale.Value = 1.0; _coachScale.Value = 1.0;
                if (secScale != null) secScale.Value = 1.0;
                relayout(); _coachOverlay.Relayout();
            });
            reset.VerticalAlignment = VerticalAlignment.Center;
            secs.Children.Add(reset);
            Body(ovCard).Children.Add(secs);

            var auCard = Card("Audio", "Optional sounds and voice while you drive.");
            var ag = Grid2();
            ag.Add(Toggle("Brake countdown beeps", "Two ticks, then a high tone at the brake point", cfg.AudioBeeps, v => { cfg.AudioBeeps = v; cfg.Save(); }));
            ag.Add(Toggle("Throttle beep", "Two quick high blips where the fast drivers get back on the throttle", cfg.AudioThrottleBeep, v => { cfg.AudioThrottleBeep = v; cfg.Save(); }));
            ag.Add(Toggle("Voice feedback", "Spoken tip after a corner you got wrong", cfg.AudioVoice, v => { cfg.AudioVoice = v; cfg.Save(); }));
            ag.Add(Toggle("Speak reminders", "Pit limiter, pit entry, ABS and TC", cfg.AudioReminders, v => { cfg.AudioReminders = v; cfg.Save(); }));
            Body(auCard).Children.Add(ag.Panel);
            Slider vol;
            var vr = SliderRow("Volume", 0, 100, cfg.AudioVolume, v => v.ToString("0") + "%", v => cfg.AudioVolume = v, out vol);
            Body(auCard).Children.Add(vr);

            // voice engine and voice for spoken tips and reminders
            var engineDd = new Dropdown("") { Margin = new Thickness(0, 0, 8, 0) };
            var voiceDd = new Dropdown("") { Margin = new Thickness(0, 0, 8, 0) };
            Action label = () =>
            {
                engineDd.Content = Voices.EngineName(cfg.VoiceEngine) + "  ▾";
                voiceDd.Content = (string.IsNullOrEmpty(cfg.VoiceName) ? "Default voice" : cfg.VoiceName) + "  ▾";
            };
            engineDd.Items = () => Voices.Engines.Select(e => new DropItem
            {
                Text = Voices.EngineName(e),
                Sub = e == Voices.Modern ? "The voices Windows' own apps use, usually more of them" : "Windows desktop voices (SAPI)",
                Checked = cfg.VoiceEngine == e,
                OnPick = () => { if (cfg.VoiceEngine != e) { cfg.VoiceEngine = e; cfg.VoiceName = ""; cfg.Save(); label(); } }
            }).ToList();
            voiceDd.Items = () =>
            {
                var names = Voices.List(cfg.VoiceEngine);
                var items = new List<DropItem> { new DropItem { Text = "Default voice", Sub = "Whatever Windows has set as default", Checked = string.IsNullOrEmpty(cfg.VoiceName),
                    OnPick = () => { cfg.VoiceName = ""; cfg.Save(); label(); } } };
                foreach (var n in names)
                {
                    string name = n;
                    items.Add(new DropItem { Text = name, Checked = cfg.VoiceName == name, OnPick = () => { cfg.VoiceName = name; cfg.Save(); label(); _audio.TestVoice(); } });
                }
                if (names.Count == 0) items.Add(new DropItem { Text = "No voices found for this engine", Sub = "The classic engine is used instead" });
                return items;
            };
            label();
            var voiceRow = Row(); voiceRow.Margin = new Thickness(0, 6, 0, 6);
            voiceRow.Children.Add(new TextBlock { Text = "Voice", Width = 150, VerticalAlignment = VerticalAlignment.Center });
            voiceRow.Children.Add(engineDd);
            voiceRow.Children.Add(voiceDd);
            Body(auCard).Children.Add(voiceRow);
            Slider rate;
            Body(auCard).Children.Add(SliderRow("Speaking speed", -5, 8, cfg.VoiceRate, v => v.ToString("+0;-0;0"), v => { cfg.VoiceRate = (int)Math.Round(v); cfg.Save(); }, out rate));
            var tr = Row();
            tr.Children.Add(Btn("Play a test", () => _audio.Test()));
            tr.Children.Add(Btn("Test voice", () => _audio.TestVoice()));
            Body(auCard).Children.Add(tr);

            var patCard = Card("Your patterns", "Where you lose time against the reference on this car and track, from your clean laps.");
            Body(patCard).Children.Add(new ScrollViewer { Content = _report, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var pb = Row(); pb.Margin = new Thickness(0, 12, 0, 0);
            pb.Children.Add(Btn("Open map and charts", () => _tabs.SelectedItem = _telemetryTab, true));
            Body(patCard).Children.Add(pb);

            return new UIElement[] { refCard, ovCard, BuildDeltaCard(), auCard, patCard };
        }

        // ---------------- Fuel page ----------------
        UIElement[] BuildFuelPage()
        {
            var cfg = _cfg;
            var hero = Card("Fuel", null);
            _fuelBig = new TextBlock { FontSize = 34, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
            _fuelSub = new TextBlock { FontSize = 14, Foreground = DimB, Margin = new Thickness(0, 4, 0, 14), TextWrapping = TextWrapping.Wrap };
            Body(hero).Children.Add(_fuelBig);
            Body(hero).Children.Add(_fuelSub);
            var tiles = new WrapPanel();
            foreach (var t in new[] { "Fuel now", "Per lap now", "Last lap", "Laps of fuel", "Laps to go", "Needed to the flag", "Stops", "Extra lap" })
                tiles.Children.Add(Tile(t));
            Body(hero).Children.Add(tiles);
            _fuelBasis = new TextBlock { Foreground = DimB, FontSize = 12, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
            Body(hero).Children.Add(_fuelBasis);

            var set = Card("Settings", null);
            Slider ms;
            Body(set).Children.Add(SliderRow("Safety margin", 0, 2, cfg.FuelMarginLaps, v => v.ToString("0.0") + " laps", v => cfg.FuelMarginLaps = Math.Round(v, 1), out ms));
            var g = Grid2();
            g.Add(Toggle("Box this lap", "Shows the pit entry countdown on the coach overlay", false, v => _ctl.Fuel.PitThisLap = v));
            g.Add(Toggle("Fuel overlay", "Small fuel box over the sim", cfg.ShowFuelOverlay, v => { cfg.ShowFuelOverlay = v; UpdateOverlays(); }));
            Body(set).Children.Add(g.Panel);
            Slider fs;
            Body(set).Children.Add(SliderRow("Fuel overlay size", 0.6, 2.5, cfg.FuelScale, v => (v * 100).ToString("0") + "%", v => { cfg.FuelScale = v; _fuelOverlay.SetScale(v); }, out fs));

            var how = Card("How it works", null);
            foreach (var line in new[] {
                "Every clean green-flag lap is logged with its fuel use, track temperature and lap time, saved per car and track.",
                "Fuel per lap now gives more weight to laps in similar conditions (track temperature, wet or dry) and at your current pace.",
                "Laps to go is worked out from the leader's position and lap time, for timed and lap races.",
                "The extra lap warning shows when the leader is close to beating the clock, which would add a lap for everyone.",
                "Fuel to add includes your safety margin. Stops are counted from your tank size." })
                Body(how).Children.Add(Bullet(line));
            return new UIElement[] { hero, set, how };
        }

        Border Tile(string label)
        {
            var v = new TextBlock { Text = "-", FontSize = 22, FontWeight = FontWeights.Bold };
            _tiles[label] = v;
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Foreground = DimB, FontSize = 12 });
            sp.Children.Add(v);
            return new Border { Width = 200, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(10),
                Background = B("#14171D"), BorderBrush = CardBorderB, BorderThickness = new Thickness(1), Child = sp };
        }

        static UIElement Bullet(string text)
        {
            // same bullet everywhere: a small blue rounded square, body colour, 1.5 line spacing
            var dp = new DockPanel { Margin = new Thickness(2, 0, 0, 6) };
            var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(1.5), Background = BulletB, Margin = new Thickness(0, 8, 11, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            dp.Children.Add(dot);
            dp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = BodyTextB, FontSize = 13 });
            return dp;
        }

        void SetTile(string k, string v, Brush b = null) { TextBlock t; if (_tiles.TryGetValue(k, out t)) { t.Text = v; t.Foreground = b ?? TextB; } }

        void UpdateFuel()
        {
            if (_fuelBig == null) return;
            var s = _ctl.Fuel.State;
            var ic = CultureInfo.InvariantCulture;
            Func<double, string, string> F = (v, f) => double.IsNaN(v) ? "-" : v.ToString(f, ic);
            Func<double, string, string> FL = (v, f) => double.IsNaN(v) ? "-" : v.ToString(f, ic) + " L";
            if (!s.HasData)
            {
                _fuelBig.Text = "No fuel data yet"; _fuelBig.Foreground = TextB;
                _fuelSub.Text = "Drive one clean green-flag lap and GhostCoach starts measuring.";
            }
            else if (s.IsRace && !double.IsNaN(s.FuelNeeded))
            {
                if (s.ToAdd > 0.05) { _fuelBig.Text = "Add " + F(s.ToAdd, "0.0") + " L at your stop"; _fuelBig.Foreground = s.MustPitThisLap ? BadB : WarnB; }
                else { _fuelBig.Text = "No stop needed"; _fuelBig.Foreground = GoodB; }
                _fuelSub.Text = s.ToAdd > 0.05 ? (s.MustPitThisLap ? "Box this lap." : "You can run " + F(s.LapsOfFuel, "0.0") + " more laps before you must stop.")
                                               : F(s.Spare, "0.0") + " L spare at the flag, including your margin.";
            }
            else
            {
                _fuelBig.Text = F(s.LapsOfFuel, "0.0") + " laps of fuel"; _fuelBig.Foreground = TextB;
                _fuelSub.Text = "Race numbers (laps to go, fuel to add) appear in race sessions.";
            }
            SetTile("Fuel now", FL(s.FuelNow, "0.0"));
            SetTile("Per lap now", FL(s.PerLapNow, "0.00"));
            SetTile("Last lap", FL(s.PerLapLast, "0.00"));
            SetTile("Laps of fuel", F(s.LapsOfFuel, "0.0"));
            SetTile("Laps to go", double.IsNaN(s.LapsToGo) ? "-" : F(s.LapsToGo, "0.0") + (s.Timed ? " (timed)" : ""));
            SetTile("Needed to the flag", FL(s.FuelNeeded, "0.0"));
            SetTile("Stops", double.IsNaN(s.FuelNeeded) ? "-" : s.Stops.ToString());
            SetTile("Extra lap", double.IsNaN(s.LapsToGo) ? "-" : s.ExtraLapPossible ? "Possible, +" + F(s.ExtraLapFuel, "0.0") + " L" : "Unlikely",
                s.ExtraLapPossible ? WarnB : null);
            _fuelBasis.Text = s.Basis + (s.LeaderInfo.Length > 0 ? ". " + s.LeaderInfo + "." : "");
            var fctx = _ctl.Coach.Ctx;
            if (fctx != null && !Sims.HasFieldTiming(fctx.Sim))
                _fuelBasis.Text += " " + fctx.SimName + " shares no timing for other cars, so laps to go is worked out from your own pace and position.";
        }

        // ---------------- Reminders page ----------------
        UIElement[] BuildRemindersPage()
        {
            var cfg = _cfg;
            var c = Card("Reminders", "Shown on the coach overlay and spoken if 'Speak reminders' is on (Coach page).");
            Body(c).Children.Add(Toggle("Pit limiter", "Flashing warning if it's off on pit road, reminder as you approach the pit lane", cfg.RemindLimiter, v => { cfg.RemindLimiter = v; cfg.Save(); }));
            Body(c).Children.Add(Toggle("Pit entry", "Countdown to your pit entry when you need to box (fuel calculator or 'Box this lap')", cfg.RemindPitEntry, v => { cfg.RemindPitEntry = v; cfg.Save(); }));
            _aidsToggle = Toggle("ABS and TC", "Warns if ABS or TC is turned to 0 after you were using a higher level.", cfg.RemindAids, v => { cfg.RemindAids = v; cfg.Save(); });
            if (Sims.HasAidLevels(Game)) Body(c).Children.Add(_aidsToggle);     // this game doesn't report ABS / TC levels otherwise
            var pe = Card("Pit entry for this track", null);
            _pitEntryInfo = new TextBlock { TextWrapping = TextWrapping.Wrap };
            Body(pe).Children.Add(_pitEntryInfo);
            var notes = Card("Good to know", null);
            Body(notes).Children.Add(Bullet("The pit entry point is learned from your own pit stops on each track, where you leave the racing surface for the pits."));
            if (Sims.HasAidLevels(Game))
            {
                Body(notes).Children.Add(Bullet("ABS and TC levels mean different things per car, so GhostCoach only warns when one is turned to 0 after you were using a higher level."));
                Body(notes).Children.Add(Bullet("Cars without ABS or TC never get these warnings."));
            }
            return new UIElement[] { c, pe, notes };
        }

        // ---------------- Sessions page ----------------
        UIElement[] BuildSessionsPage()
        {
            var cfg = _cfg;
            var c = Card("What runs in which session", "A feature runs when it's switched on here for the current session type. The overlay switches on the Coach and Fuel pages also need to be on.");
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
            foreach (var k in Config.Kinds) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            for (int i = 0; i < Config.Kinds.Length; i++)
                AddCell(g, 0, i + 1, new TextBlock { Text = Config.Kinds[i] == "Test" ? "Test drive" : Config.Kinds[i], FontWeight = FontWeights.SemiBold, Foreground = DimB, VerticalAlignment = VerticalAlignment.Center });
            var names = new Dictionary<string, KeyValuePair<string, string>>
            {
                { "AutoReference", new KeyValuePair<string, string>("Garage 61 reference and ghost", "Download when you join") },
                { "TelemetryOverlay", new KeyValuePair<string, string>("Telemetry overlay", "Delta, speed and inputs") },
                { "CoachOverlay", new KeyValuePair<string, string>("Coach overlay", "Brake and throttle countdown") },
                { "Audio", new KeyValuePair<string, string>("Audio coaching", "Beeps and voice tips") },
                { "RemindLimiter", new KeyValuePair<string, string>("Pit limiter reminder", "Warns if the limiter is off on pit road") },
                { "RemindPitEntry", new KeyValuePair<string, string>("Pit entry reminder", "Countdown to the pit entry when you need to box") },
                { "RemindAids", new KeyValuePair<string, string>("ABS and TC reminder", "Warns if ABS or TC is turned to 0") },
                { "FuelOverlay", new KeyValuePair<string, string>("Fuel overlay", "Fuel box over the sim") },
                { "SectorOverlay", new KeyValuePair<string, string>("Sector times", "Sectors, best and optimal lap") },
                { "DeltaText", new KeyValuePair<string, string>("Lap delta", "Red / green time, mid-screen") }
            };
            int row = 1;
            foreach (var f in Config.Features)
            {
                // only what this game has
                if (f == "AutoReference" && !Sims.HasGarage61(Game)) continue;
                if (f == "SectorOverlay" && !SectorTimer.Supported(Game)) continue;
                if (f == "RemindAids" && !Sims.HasAidLevels(Game)) continue;
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
                var lbl = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                lbl.Children.Add(new TextBlock { Text = names[f].Key, FontWeight = FontWeights.SemiBold });
                lbl.Children.Add(new TextBlock { Text = names[f].Value, Foreground = DimB, FontSize = 12 });
                AddCell(g, row, 0, lbl);
                for (int i = 0; i < Config.Kinds.Length; i++)
                {
                    string feat = f, kind = Config.Kinds[i];
                    var cb = new CheckBox { IsChecked = cfg.FeatureOn(feat, kind), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
                    cb.Checked += (s, e) => { cfg.SetFeature(feat, kind, true); cfg.Save(); UpdateOverlays(); };
                    cb.Unchecked += (s, e) => { cfg.SetFeature(feat, kind, false); cfg.Save(); UpdateOverlays(); };
                    AddCell(g, row, i + 1, cb);
                }
                var line = new Border { Height = 1, Background = CardBorderB, VerticalAlignment = VerticalAlignment.Bottom };
                Grid.SetRow(line, row); Grid.SetColumnSpan(line, Config.Kinds.Length + 1); g.Children.Add(line);
                row++;
            }
            Body(c).Children.Add(g);
            return new UIElement[] { c };
        }

        static void AddCell(Grid g, int r, int c, UIElement e) { Grid.SetRow(e, r); Grid.SetColumn(e, c); g.Children.Add(e); }

        // ---------------- settings, at the end of the game's page ----------------
        UIElement[] BuildSettingsCards()
        {
            var cfg = _cfg;
            var g61 = Card("Garage 61", "A personal access token lets GhostCoach download reference laps and ghosts automatically. It is stored encrypted for your Windows user.");
            var tr = Row();
            if (cfg.Token.Length > 0) _token.Password = cfg.Token;
            _token.VerticalAlignment = VerticalAlignment.Center;
            tr.Children.Add(_token);
            tr.Children.Add(Btn("Save", () =>
            {
                cfg.Token = _token.Password; cfg.Save(); _ctl.TokenChanged();
                _ctl.Log("Token saved (encrypted for your Windows user).");
                _tokenStatus.Visibility = Visibility.Visible; _tokenStatus.Text = "Token saved. Press Test to check it with Garage 61."; _tokenStatus.Foreground = BodyTextB;
            }, true));
            tr.Children.Add(Btn("Test", TestToken));
            tr.Children.Add(Btn("Get a token", () => Open("https://garage61.net/developer")));
            Body(g61).Children.Add(tr);
            _tokenStatus = new TextBlock { Foreground = DimB, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
            Body(g61).Children.Add(_tokenStatus);
            var gg = Grid2();
            gg.Add(Toggle("Install ghost into lapfiles", "Pick it in iRacing's ghost list", cfg.InstallGhost, v => { cfg.InstallGhost = v; cfg.Save(); }));
            gg.Add(Toggle("Also replace my .olap", "Your original is backed up first", cfg.ReplaceOwnOlap, v => { cfg.ReplaceOwnOlap = v; cfg.Save(); }));
            _ghostPanel = gg.Panel;
            Body(g61).Children.Add(gg.Panel);

            var win = Card("Window", null);
            var wg = Grid2();
            wg.Add(Toggle("Always on top", "Keep this GhostCoach window above other windows, including the sim", cfg.AlwaysOnTop, v => { cfg.AlwaysOnTop = v; Topmost = v; cfg.Save(); }));
            Body(win).Children.Add(wg.Panel);

            var tyres = Card("Tyre temperature window", "The carcass temperature range where your tyres grip best. The tyre tiles on the coach overlay and the tyre tips use it: below = cold, above = overheating.");
            Slider loS = null, hiS = null;
            Func<double, string> deg = v => v.ToString("0") + " °C";
            Body(tyres).Children.Add(SliderRow("Lowest", 40, 120, cfg.TyreWindowLo, deg, v =>
            {
                cfg.TyreWindowLo = Math.Round(v);
                if (hiS != null && hiS.Value < cfg.TyreWindowLo + 5) hiS.Value = cfg.TyreWindowLo + 5;
                cfg.Save();
            }, out loS));
            Body(tyres).Children.Add(SliderRow("Highest", 45, 130, cfg.TyreWindowHi, deg, v =>
            {
                cfg.TyreWindowHi = Math.Round(v);
                if (loS != null && loS.Value > cfg.TyreWindowHi - 5) loS.Value = cfg.TyreWindowHi - 5;
                cfg.Save();
            }, out hiS));
            var resetT = Btn("Reset to 80 to 100 °C", () => { hiS.Value = 100; loS.Value = 80; });
            resetT.HorizontalAlignment = HorizontalAlignment.Left;
            Body(tyres).Children.Add(resetT);

            var data = Card("Data", "Everything is stored on this PC.");
            var d = Row();
            d.Children.Add(Btn("Open data folder", () => { Directory.CreateDirectory(Controller.DataRoot); Open(Controller.DataRoot); }));
            string game = cfg.LayoutSim ?? Sims.IRacing;
            if (Sims.HasIbt(game)) d.Children.Add(Btn("Open iRacing telemetry folder", () => Open(IbtReader.TelemetryDir)));
            Body(data).Children.Add(d);
            var list = new List<UIElement> { win };
            if (game == Sims.IRacing) list.Add(g61);           // Garage 61 and ghosts are iRacing only
            else list.Add(tyres);                               // tyre temperatures come from LMU, AC, AC EVO and AMS2
            list.Add(data);
            return list.ToArray();
        }

        // ---------------- overlay visibility per session type ----------------
        void UpdateOverlays()
        {
            if (_edit == null) return;
            bool editing = _edit.IsChecked == true;
            bool inCar = _ctl.InCar;     // overlays only while you're in the car in iRacing (or while editing them)
            bool tele = _cfg.ShowOverlay && ((inCar && _ctl.FeatureOn("TelemetryOverlay")) || editing);
            bool coachOn = _ctl.FeatureOn("CoachOverlay") || editing;
            bool remind = _ctl.FeatureOn("RemindLimiter") || _ctl.FeatureOn("RemindPitEntry") || _ctl.FeatureOn("RemindAids");
            _coachView.CoachingEnabled = coachOn;
            bool coach = _cfg.ShowCoachOverlay && ((inCar && (coachOn || (remind && _ctl.Reminders.Active.Count > 0))) || editing);
            bool fuel = _cfg.ShowFuelOverlay && ((inCar && _ctl.FeatureOn("FuelOverlay")) || editing);
            var sctx = _ctl.Coach.Ctx;
            bool sectors = _cfg.ShowSectorOverlay && ((inCar && _ctl.FeatureOn("SectorOverlay") && sctx != null && SectorTimer.Supported(sctx.Sim)) || editing);
            bool delta = _cfg.ShowDeltaText && ((inCar && _ctl.FeatureOn("DeltaText")) || editing);
            Show(_overlay, tele); Show(_coachOverlay, coach); Show(_fuelOverlay, fuel); Show(_sectorOverlay, sectors); Show(_deltaOverlay, delta);
            TimingOverlaysUpdate(editing, inCar);
            if (_pitEntryInfo != null)
            {
                double pe = _ctl.Reminders.PitEntryPct;
                _pitEntryInfo.Text = double.IsNaN(pe) ? "Not learned yet. Drive into the pits once on this track."
                    : (pe * (_ctl.Coach.Ctx != null ? _ctl.Coach.Ctx.TrackLengthM : 0)).ToString("0") + " m from start/finish, learned from your stops.";
            }
        }

        static void Show(Window w, bool on) { if (on && !w.IsVisible) w.Show(); else if (!on && w.IsVisible) w.Hide(); }

        async void TestToken()
        {
            try
            {
                _tokenStatus.Visibility = Visibility.Visible; _tokenStatus.Text = "Checking with Garage 61..."; _tokenStatus.Foreground = DimB;
                var g = new Garage61Client(_token.Password);
                string me = await Task.Run(() => g.Me());
                _ctl.Log("Garage 61 OK: " + me);
                _tokenStatus.Text = "Token works: signed in as " + me.Trim() + ".";
                _tokenStatus.Foreground = GoodB;
            }
            catch (Exception ex)
            {
                _ctl.Log("Garage 61 token test failed: " + (ex.InnerException ?? ex).Message);
                _tokenStatus.Text = Garage61Client.Friendly(ex); _tokenStatus.Foreground = WarnB;
            }
        }

        void LoadCsv()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Telemetry CSV (*.csv)|*.csv|All files|*.*", Multiselect = true,
                Title = "Pick 1 lap, or 3 to 5 laps from different faster drivers in similar conditions",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads"
            };
            if (dlg.ShowDialog(this) == true)
            {
                if (_ctl.Coach.Ctx == null) _ctl.Log("Tip: join the session first so these laps are saved for that car and track.");
                try { _ctl.LoadReferenceFiles(dlg.FileNames, true); }
                catch (Exception ex) { _ctl.Log("Could not load CSVs: " + ex.Message); }
            }
        }

        static void Open(string target) { try { Process.Start(target); } catch { } }
    }

    /// Two-column layout for toggles.
    public class UniformGrid2
    {
        public readonly Grid Panel = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        int _n;
        public UniformGrid2()
        {
            Panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        public void Add(UIElement e)
        {
            int r = _n / 2;
            while (Panel.RowDefinitions.Count <= r) Panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, r); Grid.SetColumn(e, _n % 2);
            Panel.Children.Add(e);
            _n++;
        }
    }
}
