// The relative, standings and weather overlays for every game: their windows, when they show, and the Overlays page,
// which sets each one up like iR Dashies' widget settings (Display, Options, Header, Footer, Styling, Visibility).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GhostCoach
{
    public partial class MainWindow
    {
        OverlayWindow _relOverlay, _stdOverlay, _wxOverlay;
        readonly List<FrameworkElement> _timingPreviews = new List<FrameworkElement>();
        DispatcherTimer _timingSave;

        TimingWidgets Tw { get { if (_cfg.Timing == null) _cfg.Timing = new TimingWidgets(); return _cfg.Timing; } }

        void TimingOverlaysCreate()
        {
            var cfg = _cfg;
            Tw.Repair();
            TimingLogos.Log = s => _ctl.Log(s);
            TimingOverlaysOnScreen();
            Func<TimingBoard> sample = () => TimingSample.Board(cfg.LayoutSim);
            _relOverlay = TimingWindow(new TimingRelativeView(null, () => Tw.Relative, sample), () => Tw.Relative, "GhostCoach Relative");
            _stdOverlay = TimingWindow(new TimingStandingsView(null, () => Tw.Standings, sample), () => Tw.Standings, "GhostCoach Standings");
            _wxOverlay = TimingWindow(new TimingWeatherView(null, () => Tw.Weather, sample), () => Tw.Weather, "GhostCoach Weather");
        }

        OverlayWindow TimingWindow(FrameworkElement view, Func<TimingWidget> w, string title)
        {
            var win = new OverlayWindow(view, () => new Point(w().Left, w().Top), p => { var x = w(); x.Left = p.X; x.Top = p.Y; }, w().Scale, title);
            win.LayoutChanged += () => _cfg.Save();
            return win;
        }

        /// A saved place that's off every screen (another monitor setup) comes back to the main screen.
        void TimingOverlaysOnScreen()
        {
            double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
            double r = l + SystemParameters.VirtualScreenWidth, b = t + SystemParameters.VirtualScreenHeight;
            int k = 0;
            foreach (var w in new[] { Tw.Relative, Tw.Standings, Tw.Weather })
            {
                if (w.Left + 100 < l || w.Left > r - 100 || w.Top + 50 < t || w.Top > b - 50) { w.Left = 80 + 40 * k; w.Top = 80 + 40 * k; }
                k++;
            }
        }

        /// After another game's settings were loaded: its places and sizes.
        void TimingOverlaysApply()
        {
            if (_relOverlay == null) return;
            Tw.Repair();
            TimingOverlaysOnScreen();
            Place(_relOverlay, Tw.Relative); Place(_stdOverlay, Tw.Standings); Place(_wxOverlay, Tw.Weather);
        }

        static void Place(OverlayWindow win, TimingWidget w)
        {
            double left = w.Left, top = w.Top;      // moving the window writes its place back: read both first
            win.Left = left; win.Top = top;
            win.SetScale(w.Scale); win.Relayout();
        }

        void TimingOverlaysEditing(bool v)
        {
            if (_relOverlay == null) return;
            _relOverlay.Editing = v; _stdOverlay.Editing = v; _wxOverlay.Editing = v;
        }

        void TimingOverlaysClose()
        {
            if (_relOverlay == null) return;
            _relOverlay.Close(); _stdOverlay.Close(); _wxOverlay.Close();
        }

        /// In the car (or anywhere, when a widget isn't set to "only in the car") in the session types it's set for;
        /// always while editing the overlays.
        void TimingOverlaysUpdate(bool editing, bool inCar)
        {
            if (_relOverlay == null) return;
            var b = TimingBoard.Latest;
            string sim = _cfg.LayoutSim;
            bool gameOn = _cfg.GameOn(sim);
            bool live = b != null && b.Player != null && b.Sim == sim && (DateTime.UtcNow - b.Stamp).TotalSeconds < 60;
            Func<TimingWidget, bool> on = w => gameOn && (editing ? w.On : live && w.ShowsIn(b.Sim, b.Kind) && (inCar || !w.OnTrackOnly));
            Show(_relOverlay, on(Tw.Relative));
            Show(_stdOverlay, on(Tw.Standings));
            Show(_wxOverlay, on(Tw.Weather));
        }

        void TimingChanged(TimingWidget w)
        {
            w.Version++;
            foreach (var p in _timingPreviews) { p.InvalidateMeasure(); p.InvalidateVisual(); }
            if (_relOverlay != null)
            {
                _relOverlay.SetScale(Tw.Relative.Scale); _stdOverlay.SetScale(Tw.Standings.Scale); _wxOverlay.SetScale(Tw.Weather.Scale);
                _relOverlay.Relayout(); _stdOverlay.Relayout(); _wxOverlay.Relayout();
            }
            UpdateOverlays();
            if (_timingSave == null)
            {
                _timingSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                _timingSave.Tick += (s, e) => { _timingSave.Stop(); _cfg.Save(); };
            }
            _timingSave.Stop(); _timingSave.Start();
        }

        /// The current game's overlay settings, copied to every other game.
        void TimingCopyToAll()
        {
            var cfg = _cfg;
            cfg.StoreLayout();
            var ser = new JavaScriptSerializer();
            foreach (var sim in Sims.All)
            {
                if (sim == cfg.LayoutSim) continue;
                Dictionary<string, object> d;
                if (!cfg.Games.TryGetValue(sim, out d) || d == null) cfg.Games[sim] = d = new Dictionary<string, object>();
                d["Timing"] = ser.Deserialize<TimingWidgets>(ser.Serialize(Tw));
            }
            cfg.Save();
            _ctl.Log("Relative, standings and weather settings copied from " + Sims.Name(cfg.LayoutSim) + " to every game.");
        }

        // ---------------- the Overlays page ----------------

        UIElement[] BuildOverlaysPage()
        {
            _timingPreviews.Clear();
            string sim = Game;
            var logos = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            int ticks = 0;
            logos.Tick += (s, e) =>
            {
                if (TimingLogos.Loaded || ++ticks > 40) { logos.Stop(); foreach (var p in _timingPreviews) p.InvalidateVisual(); }
            };
            TimingLogos.Get("Ferrari");
            logos.Start();
            return TimingPage(sim, () => Tw, TimingChanged, TimingCopyToAll, _timingPreviews, "Display");
        }

        static UIElement[] TimingPage(string sim, Func<TimingWidgets> get, Action<TimingWidget> changed, Action copyAll,
            List<FrameworkElement> previews, string open)
        {
            var intro = Card("Relative, standings and weather",
                "Timing overlays for every game, set up like iR Dashies' widgets (MIT, Tarik Alani): choose and order the columns, the header " +
                "and footer items, how names show, how many cars, the background, and which sessions they show in. These settings are " +
                Sims.Name(sim) + "'s: each game keeps its own, like your other overlays.");
            foreach (var line in new[]
            {
                "Place them with 'Edit overlays' on the Coach page (Ctrl+Shift+O). With no game running they show sample data.",
                "iRacing: licence and iRating, countries, class colours, tyres, incidents, humidity, wind and the track's rubber.",
                "LMU: virtual energy (or fuel for cars without it), track-limits points, AI badges, car logos from your LMU install and the track's grip.",
                "AMS2: names, classes, positions and lap times; race gaps are worked out from where the cars are on track.",
                "AC and AC EVO share only your own car's timing: the overlays show your row, the session and the weather."
            }) Body(intro).Children.Add(Bullet(line));
            var tw = get();
            var g = Grid2();
            g.Add(Toggle("Relative", "The cars just ahead and behind on the road", tw.Relative.On, v => { get().Relative.On = v; changed(get().Relative); }));
            g.Add(Toggle("Standings", "Positions by class with gaps and lap times", tw.Standings.On, v => { get().Standings.On = v; changed(get().Standings); }));
            g.Add(Toggle("Weather", "Temperatures, wind, rain, wetness and the track's rubber", tw.Weather.On, v => { get().Weather.On = v; changed(get().Weather); }));
            Body(intro).Children.Add(g.Panel);
            if (copyAll != null)
            {
                var row = Row();
                row.Children.Add(Btn("Copy these settings to every game", copyAll));
                Body(intro).Children.Add(row);
            }

            Func<TimingBoard> sample = () => TimingSample.Board(sim);
            return new UIElement[]
            {
                intro,
                TimingCard("Relative", "The cars around you on the road, with the gap in seconds.", () => get().Relative, changed,
                    w => new TimingRelativeView(sample, () => get().Relative, null), previews, open),
                TimingCard("Standings", "Every class, yours in full around you, with gaps, intervals and lap times.", () => get().Standings, changed,
                    w => new TimingStandingsView(sample, () => get().Standings, null), previews, open),
                TimingCard("Weather", "Track and air temperature, wind, humidity, rain, track wetness, the track's rubber and your tyres.", () => get().Weather, changed,
                    w => new TimingWeatherView(sample, () => get().Weather, null), previews, open)
            };
        }

        static Border TimingCard(string title, string desc, Func<TimingWidget> get, Action<TimingWidget> changed,
            Func<TimingWidget, FrameworkElement> makeView, List<FrameworkElement> previews, string open)
        {
            var c = Card(title, desc);
            var body = Body(c);
            var view = makeView(get());
            previews.Add(view);
            body.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x10)), CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new Viewbox { Child = view, StretchDirection = StretchDirection.DownOnly, MaxHeight = 440, HorizontalAlignment = HorizontalAlignment.Left }
            });
            var sections = new[] { "Display", "Options", "Header", "Footer", "Styling", "Visibility" };
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            var content = new ContentControl();
            var buttons = new List<Button>();
            Action<string> show = null;
            show = name =>
            {
                foreach (var b in buttons)
                {
                    if ((string)b.Tag == name) b.Style = (Style)Application.Current.FindResource("PrimaryButton");
                    else b.ClearValue(FrameworkElement.StyleProperty);
                }
                content.Content = Section(name, get, changed);
            };
            foreach (var s in sections)
            {
                string name = s;
                var b = new Button { Content = s, Tag = s, Margin = new Thickness(0, 0, 6, 6), MinWidth = 86 };
                b.Click += (o, e) => show(name);
                buttons.Add(b);
                bar.Children.Add(b);
            }
            body.Children.Add(bar);
            body.Children.Add(content);
            show(sections.Contains(open) ? open : "Display");
            return c;
        }

        static readonly string[][] NameFormats =
        {
            new[] { "full", "Full name" }, new[] { "middleinitial", "Max E. Verstappen" }, new[] { "firstlast", "Max Verstappen" },
            new[] { "initiallast", "M. Verstappen" }, new[] { "lastinitial", "Verstappen M." }, new[] { "last", "Verstappen" }
        };

        static UIElement Section(string name, Func<TimingWidget> get, Action<TimingWidget> changed)
        {
            var w = get();
            var sp = new StackPanel();
            bool table = w.Kind != "weather";
            Slider s;
            switch (name)
            {
                case "Display":
                    {
                        var row = Row();
                        row.Children.Add(SliderRow("Widget scale", 0.5, 2.5, w.Scale, v => (v * 100).ToString("0") + "%", v => { w.Scale = v; changed(w); }, out s));
                        var sl = s;
                        row.Children.Add(Btn("Reset", () => { sl.Value = 1.0; }));
                        sp.Children.Add(row);
                        sp.Children.Add(Heading(table ? "Columns, in display order" : "Items, in display order"));
                        var list = new StackPanel();
                        Action rebuild = null;
                        rebuild = () => { list.Children.Clear(); list.Children.Add(ItemList(w.Columns, w.ColumnDefs, () => changed(w), rebuild)); };
                        rebuild();
                        sp.Children.Add(list);
                        var r2 = Row();
                        r2.Children.Add(Btn("Reset to the default order", () => { w.ResetColumns(); rebuild(); changed(w); }));
                        sp.Children.Add(r2);
                        if (table)
                        {
                            sp.Children.Add(Heading("Names and times"));
                            sp.Children.Add(Choice("Driver name", NameFormats, w.NameFormat, v => { w.NameFormat = v; changed(w); }));
                            sp.Children.Add(Choice("Under the name", new[] { new[] { "none", "Nothing" }, new[] { "team", "Team name" }, new[] { "car", "Car" } },
                                w.NameSub, v => { w.NameSub = v; changed(w); }));
                            var g = Grid2();
                            g.Add(Toggle("Remove numbers from names", "\"Max Verstappen2\" shows as \"Max Verstappen\"", w.StripNumbers, v => { w.StripNumbers = v; changed(w); }));
                            g.Add(Toggle("Hide the manufacturer if single make", "No logo column when every car is the same make", w.HideSingleMake, v => { w.HideSingleMake = v; changed(w); }));
                            sp.Children.Add(g.Panel);
                            var dec = new[] { new[] { "0", "0" }, new[] { "1", "1" }, new[] { "2", "2" }, new[] { "3", "3" } };
                            sp.Children.Add(Choice("Gap decimal places", dec, w.GapDecimals.ToString(), v => { w.GapDecimals = int.Parse(v); changed(w); }));
                            sp.Children.Add(Choice("Lap time decimals", dec.Skip(1).ToArray(), w.LapDecimals.ToString(), v => { w.LapDecimals = int.Parse(v); changed(w); }));
                            if (w.Kind == "standings")
                                sp.Children.Add(Choice("Gap to", new[] { new[] { "class", "Class leader" }, new[] { "overall", "Overall leader" } },
                                    w.GapRef, v => { w.GapRef = v; changed(w); }));
                        }
                        break;
                    }
                case "Options":
                    if (w.Kind == "relative")
                        sp.Children.Add(SliderRow("Cars each side", 1, 15, w.CarsEachSide, v => ((int)Math.Round(v)).ToString(),
                            v => { w.CarsEachSide = (int)Math.Round(v); changed(w); }, out s));
                    if (w.Kind == "standings")
                    {
                        sp.Children.Add(SliderRow("Drivers around you", 0, 15, w.AroundPlayer, v => ((int)Math.Round(v)).ToString(),
                            v => { w.AroundPlayer = (int)Math.Round(v); changed(w); }, out s));
                        sp.Children.Add(SliderRow("Top of your class", 0, 15, w.TopInClass, v => ((int)Math.Round(v)).ToString(),
                            v => { w.TopInClass = (int)Math.Round(v); changed(w); }, out s));
                        sp.Children.Add(SliderRow("Rows in your class", 1, 40, w.MinInClass, v => "at least " + ((int)Math.Round(v)).ToString(),
                            v => { w.MinInClass = (int)Math.Round(v); changed(w); }, out s));
                        sp.Children.Add(SliderRow("Other classes", 0, 20, w.OtherClasses, v => { int n = (int)Math.Round(v); return n == 0 ? "hidden" : "top " + n; },
                            v => { w.OtherClasses = (int)Math.Round(v); changed(w); }, out s));
                        sp.Children.Add(Choice("Class order", new[] { new[] { "position", "Position-based (leading class first)" }, new[] { "player", "Your class first" } },
                            w.ClassOrder, v => { w.ClassOrder = v; changed(w); }));
                        var g = Grid2();
                        g.Add(Toggle("Live positions in races", "Order the race by where the cars are on track, not only as they cross the line", w.LivePositions, v => { w.LivePositions = v; changed(w); }));
                        g.Add(Toggle("Top driver divider", "A line where the top of your class ends and the cars around you start", w.TopDivider, v => { w.TopDivider = v; changed(w); }));
                        sp.Children.Add(g.Panel);
                    }
                    if (w.Kind == "weather")
                        sp.Children.Add(Choice("Layout", new[] { new[] { "v", "Vertical" }, new[] { "h", "Horizontal" } }, w.Horizontal ? "h" : "v",
                            v => { w.Horizontal = v == "h"; changed(w); }));
                    sp.Children.Add(Choice("Temperature units", new[] { new[] { "C", "°C" }, new[] { "F", "°F" } }, w.TempUnit, v => { w.TempUnit = v; changed(w); }));
                    break;
                case "Header":
                case "Footer":
                    {
                        bool head = name == "Header";
                        sp.Children.Add(Toggle(head ? "Show the header bar" : "Show the footer bar", null, head ? w.ShowHeader : w.ShowFooter,
                            v => { if (head) w.ShowHeader = v; else w.ShowFooter = v; changed(w); }));
                        sp.Children.Add(Choice("Session time", new[] { new[] { "remaining", "Remaining" }, new[] { "elapsed", "Elapsed" } }, w.TimeMode,
                            v => { w.TimeMode = v; changed(w); }));
                        sp.Children.Add(Heading("Items, in display order (left to right)"));
                        var list = new StackPanel();
                        Action rebuild = null;
                        rebuild = () => { list.Children.Clear(); list.Children.Add(ItemList(head ? w.Header : w.Footer, TimingWidget.BarItems, () => changed(w), rebuild)); };
                        rebuild();
                        sp.Children.Add(list);
                        break;
                    }
                case "Styling":
                    sp.Children.Add(SliderRow("Background opacity", 0, 100, w.Opacity, v => v.ToString("0") + "%", v => { w.Opacity = v; changed(w); }, out s));
                    break;
                case "Visibility":
                    {
                        var g = Grid2();
                        g.Add(Toggle("Race", null, w.InRace, v => { w.InRace = v; changed(w); }));
                        g.Add(Toggle("Qualifying", null, w.InQualify, v => { w.InQualify = v; changed(w); }));
                        g.Add(Toggle("Practice", null, w.InPractice, v => { w.InPractice = v; changed(w); }));
                        g.Add(Toggle("Testing", "Test drives and offline testing", w.InTest, v => { w.InTest = v; changed(w); }));
                        g.Add(Toggle("Show only when on track", "Hidden in the garage, the menus and replays", w.OnTrackOnly, v => { w.OnTrackOnly = v; changed(w); }));
                        sp.Children.Add(g.Panel);
                        break;
                    }
            }
            return sp;
        }

        static TextBlock Heading(string s)
        {
            return new TextBlock { Text = s, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };
        }

        /// A list of items, each with its switch and up / down arrows to change the order.
        static UIElement ItemList(List<TimingItem> items, TimingDef[] defs, Action changed, Action rebuild)
        {
            var sp = new StackPanel { MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
            for (int i = 0; i < items.Count; i++)
            {
                int k = i;
                var it = items[i];
                var d = TimingWidget.Def(defs, it.Id);
                if (d == null) continue;
                var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                label.Children.Add(new TextBlock { Text = d.Label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                if (!string.IsNullOrEmpty(d.Note))
                    label.Children.Add(new TextBlock { Text = "   " + d.Note, Foreground = DimB, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var cb = new CheckBox { Content = label, IsChecked = it.On, Margin = new Thickness(0, 2, 12, 2), VerticalAlignment = VerticalAlignment.Center };
                cb.Checked += (o, e) => { it.On = true; changed(); };
                cb.Unchecked += (o, e) => { it.On = false; changed(); };
                var up = new Button { Content = "▲", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0), IsEnabled = k > 0, ToolTip = "Move up" };
                var down = new Button { Content = "▼", Padding = new Thickness(8, 2, 8, 2), IsEnabled = k < items.Count - 1, ToolTip = "Move down" };
                up.Click += (o, e) => { var x = items[k]; items.RemoveAt(k); items.Insert(k - 1, x); rebuild(); changed(); };
                down.Click += (o, e) => { var x = items[k]; items.RemoveAt(k); items.Insert(k + 1, x); rebuild(); changed(); };
                Grid.SetColumn(up, 1); Grid.SetColumn(down, 2);
                g.Children.Add(cb); g.Children.Add(up); g.Children.Add(down);
                sp.Children.Add(g);
            }
            return sp;
        }

        static Grid Choice(string label, string[][] options, string current, Action<string> on)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 6), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var cb = new ComboBox { VerticalAlignment = VerticalAlignment.Center };
            foreach (var o in options)
            {
                var item = new ComboBoxItem { Content = o[1], Tag = o[0] };
                cb.Items.Add(item);
                if (o[0] == current) cb.SelectedItem = item;
            }
            if (cb.SelectedItem == null && cb.Items.Count > 0) cb.SelectedIndex = 0;
            cb.SelectionChanged += (s, e) => { var it = cb.SelectedItem as ComboBoxItem; if (it != null) on((string)it.Tag); };
            Grid.SetColumn(cb, 1);
            g.Children.Add(l); g.Children.Add(cb);
            return g;
        }

        /// The Overlays page drawn to PNGs without the app (--render-timing-page outDir): one per section of the relative,
        /// plus the standings' options. Uses fresh default settings; nothing is saved.
        public static int RenderTimingPage(string[] args)
        {
            string outDir = args.Length > 1 ? args[1] : ".";
            var app = Application.Current ?? new Application();
            Theme.Apply(app);
            TimingLogos.Get("Ferrari");
            for (int i = 0; i < 60 && !TimingLogos.Loaded; i++) System.Threading.Thread.Sleep(50);
            var tw = new TimingWidgets();
            Action<TimingWidget> changed = w => w.Version++;
            foreach (var open in new[] { "Display", "Options", "Header", "Visibility" })
            {
                var previews = new List<FrameworkElement>();
                var els = TimingPage(Sims.Lmu, () => tw, changed, () => { }, previews, open);
                var sp = new StackPanel { Width = 1200 };
                if (open == "Display") sp.Children.Add(els[0]);
                sp.Children.Add(els[open == "Options" ? 2 : 1]);
                var root = new Border { Background = BgB, Padding = new Thickness(12), Child = sp };
                root.Measure(new Size(1224, double.PositiveInfinity));
                root.Arrange(new Rect(root.DesiredSize));
                root.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                string p = Path.Combine(outDir, "page_" + open.ToLowerInvariant() + ".png");
                using (var fs = File.Create(p)) enc.Save(fs);
                Console.WriteLine("wrote " + p);
            }
            return 0;
        }
    }
}
