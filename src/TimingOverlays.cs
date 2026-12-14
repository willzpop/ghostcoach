// Relative, standings and weather overlays for every game, laid out like iR Dashies' Relative, Standings and Weather widgets
// and set up the same way: columns in any order, header and footer items, name format, rows around you, background opacity,
// sessions shown in (MIT, Copyright (c) 2024 Tarik Alani, https://github.com/tariknz/irdashies; see THIRD_PARTY_NOTICES.md).
// Data comes from TimingBoard (about 5 updates a second); settings from TimingWidget (Config.Timing, per game).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    /// Shared drawing for the three overlays.
    public abstract class TimingViewBase : FrameworkElement, IOverlayView
    {
        readonly Func<TimingBoard> _live;
        protected readonly Func<TimingWidget> Settings;
        readonly Func<TimingBoard> _sample;
        bool _editing;
        public bool Editing { get { return _editing; } set { _editing = value; InvalidateMeasure(); InvalidateVisual(); } }
        public event Action LayoutEdited = delegate { };
        protected abstract string Title { get; }

        /// live = the game's snapshot; sample = what's shown while editing with no game running (null: nothing).
        protected TimingViewBase(Func<TimingBoard> live, Func<TimingWidget> settings, Func<TimingBoard> sample)
        {
            _live = live ?? (() => TimingBoard.Latest); Settings = settings; _sample = sample;
        }

        protected bool UsingSample { get; private set; }

        protected TimingBoard Board()
        {
            var b = _live();
            UsingSample = false;
            if ((b == null || b.Player == null) && Editing && _sample != null) { UsingSample = true; return _sample(); }
            return b;
        }

        protected TimingWidget W { get { return Settings() ?? new TimingWidget(); } }

        // ---------------- paint ----------------

        protected static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        protected static Brush F(Color c) { var x = new SolidColorBrush(c); x.Freeze(); return x; }
        protected static readonly Brush TextB = F(255, 236, 239, 242), Dim = F(255, 140, 150, 162), Gold = F(255, 245, 197, 66),
            Blue = F(255, 25, 140, 225), AiFill = F(255, 30, 92, 210), AiEdge = F(255, 120, 170, 255), Purple = F(255, 186, 120, 255),
            Red = F(255, 240, 80, 76), Amber = F(255, 245, 176, 65), Green = F(255, 60, 200, 110), LapUp = F(255, 255, 120, 90),
            LapDown = F(255, 90, 170, 255), Track = F(255, 55, 60, 66), PitFill = F(255, 245, 176, 65);
        protected static readonly Pen AiPen = MakePen(AiEdge, 1), EditPen = MakePen(Amber, 2), DividerPen = MakePen(F(200, 245, 197, 66), 1.2);
        protected static Pen MakePen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }
        protected static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        protected static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        protected static readonly Typeface Reg = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        protected static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        // background brushes, scaled by the widget's background opacity
        protected Brush Panel, Bar, RowA, RowB, GoldRow, Card;
        protected void Paints(TimingWidget w)
        {
            double o = Math.Max(0, Math.Min(100, w.Opacity)) / 100.0;
            Func<double, byte> a = x => (byte)Math.Round(x * o);
            Panel = F(a(235), 16, 18, 21); Bar = F(a(250), 10, 11, 13); RowA = F(a(160), 30, 33, 37); RowB = F(a(160), 20, 22, 25);
            GoldRow = F((byte)Math.Max(70, (int)a(150)), 120, 92, 14); Card = F((byte)Math.Max(200, (int)a(245)), 30, 33, 37);   // cards stay readable
        }

        protected FormattedText T(string s, double size, Brush b, Typeface tf, double maxW)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", IC, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
            if (maxW > 0) { ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
            return ft;
        }
        protected void Left(DrawingContext dc, string s, double x, double y, double size, Brush b, Typeface tf, double maxW)
        {
            if (string.IsNullOrEmpty(s)) return;
            var t = T(s, size, b, tf, maxW);
            dc.DrawText(t, new Point(x, y - t.Height / 2));
        }
        protected void Right(DrawingContext dc, string s, double right, double y, double size, Brush b, Typeface tf)
        {
            if (string.IsNullOrEmpty(s)) return;
            var t = T(s, size, b, tf, 0);
            dc.DrawText(t, new Point(right - t.WidthIncludingTrailingWhitespace, y - t.Height / 2));
        }
        protected void Centre(DrawingContext dc, string s, double cx, double y, double size, Brush b, Typeface tf)
        {
            if (string.IsNullOrEmpty(s)) return;
            var t = T(s, size, b, tf, 0);
            dc.DrawText(t, new Point(cx - t.WidthIncludingTrailingWhitespace / 2, y - t.Height / 2));
        }

        // ---------------- header and footer ----------------

        protected const double BarH = 30;

        /// The enabled header or footer items that have something to show.
        protected List<KeyValuePair<string, Brush>> BarItems(TimingBoard b, TimingWidget w, List<TimingItem> items)
        {
            var res = new List<KeyValuePair<string, Brush>>();
            if (b == null) return res;
            foreach (var it in items)
            {
                if (!it.On) continue;
                Brush br;
                string s = BarText(b, w, it.Id, out br);
                if (!string.IsNullOrEmpty(s)) res.Add(new KeyValuePair<string, Brush>(s, br));
            }
            return res;
        }

        protected static string BarText(TimingBoard b, TimingWidget w, string id, out Brush brush)
        {
            brush = TextB;
            var p = b.Player;
            switch (id)
            {
                case "session": return b.Session;
                case "time": return b.TimeText(w.TimeMode == "elapsed");
                case "laps": return b.LapText();
                case "incidents": brush = IncidentBrush(b); return b.IncidentText();
                case "bb": return double.IsNaN(b.BrakeBiasFront) ? "" : "BB " + b.BrakeBiasFront.ToString("0.0", IC) + "%";
                case "local": return TimingBoard.LocalText();
                case "clock": return b.ClockText();
                case "wetness": return double.IsNaN(b.Wetness) ? "" : TimingBoard.WetnessLabel(b.Wetness);
                case "rubber": { string r = b.RubberLabel(); return r.Length == 0 ? "" : "Rubber " + r; }
                case "rain": return double.IsNaN(b.Rain) ? "" : "Rain " + (b.Rain * 100).ToString("0", IC) + "%";
                case "humidity": return double.IsNaN(b.Humidity) ? "" : "Hum " + (b.Humidity * 100).ToString("0", IC) + "%";
                case "air": return double.IsNaN(b.AirC) ? "" : "Air " + TimingBoard.Temp(b.AirC, w.TempUnit);
                case "track": return double.IsNaN(b.TrackC) ? "" : "Track " + TimingBoard.Temp(b.TrackC, w.TempUnit);
                case "wind": return double.IsNaN(b.WindMs) ? "" : "Wind " + b.WindText();
                case "trackname": return b.TrackName;
                case "fuel": return double.IsNaN(b.FuelL) || b.FuelL <= 0 ? "" : "Fuel " + b.FuelL.ToString("0.0", IC) + " L";
                case "last": return p == null || p.Last <= 0 ? "" : "Last " + TimingBoard.LapTime(p.Last, w.LapDecimals);
                case "best": return p == null || p.Best <= 0 ? "" : "Best " + TimingBoard.LapTime(p.Best, w.LapDecimals);
                case "position": return p == null || p.Place <= 0 ? "" : "P" + p.Place.ToString(IC) + (b.HasField ? " / " + b.Cars.Count.ToString(IC) : "");
                case "classpos": return p == null || p.ClassPlace <= 0 || !b.HasField ? "" : "Class P" + p.ClassPlace.ToString(IC);
            }
            return "";
        }

        protected static Brush IncidentBrush(TimingBoard b)
        {
            if (double.IsNaN(b.Incidents) || double.IsNaN(b.IncidentLimit) || b.IncidentLimit <= 0) return TextB;
            if (b.Incidents >= b.IncidentLimit) return Red;
            double warn = b.IncidentsAreTrackLimits ? b.IncidentLimit - 1 : b.IncidentLimit * 0.75;
            return b.Incidents >= warn ? Amber : TextB;
        }

        /// A bar of items spread across the width: first left, last right, the rest centred in their share.
        protected void ItemBar(DrawingContext dc, double y, double w, IList<KeyValuePair<string, Brush>> items)
        {
            dc.DrawRectangle(Bar, null, new Rect(0, y, w, BarH));
            if (items.Count == 0) return;
            double cy = y + BarH / 2, cell = (w - 20) / items.Count;
            for (int i = 0; i < items.Count; i++)
            {
                if (i == 0) Left(dc, items[i].Key, 10, cy, 12, items[i].Value, Semi, items.Count == 1 ? w - 20 : cell);
                else if (i == items.Count - 1) Right(dc, items[i].Key, w - 10, cy, 12, items[i].Value, Semi);
                else Centre(dc, items[i].Key, 10 + cell * (i + 0.5), cy, 12, items[i].Value, Semi);
            }
        }
        protected static KeyValuePair<string, Brush> I(string s, Brush b) { return new KeyValuePair<string, Brush>(s, b); }

        // ---------------- editing, size and caching ----------------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var w = Window.GetWindow(this);
            if (w is OverlayWindow) { w.DragMove(); LayoutEdited(); }
        }

        double _lastW = -1, _lastH = -1;
        protected override Size MeasureOverride(Size s)
        {
            var b = Board();
            var sz = ContentSize(b, W);
            _lastW = sz.Width; _lastH = sz.Height;
            return new Size(sz.Width, sz.Height + (Editing ? 16 : 0));
        }

        protected abstract Size ContentSize(TimingBoard b, TimingWidget w);
        protected abstract void Draw(DrawingContext dc, TimingBoard b, TimingWidget w, double width, double height);

        // the window redraws ~30 times a second but timing changes ~5 times a second: the drawing is kept until there's a new
        // snapshot, the settings change or the logos arrive
        DrawingGroup _cache;
        TimingBoard _cacheBoard;
        TimingWidget _cacheW;
        int _cacheVersion;
        bool _cacheEditing, _cacheLogos;

        protected override void OnRender(DrawingContext dc)
        {
            try
            {
                var b = Board();
                var w = W;
                var sz = ContentSize(b, w);
                if (Math.Abs(sz.Height - _lastH) > 0.5 || Math.Abs(sz.Width - _lastW) > 0.5) InvalidateMeasure();
                bool logos = TimingLogos.Loaded;
                if (_cache == null || !ReferenceEquals(b, _cacheBoard) || !ReferenceEquals(w, _cacheW) || w.Version != _cacheVersion
                    || _cacheEditing != Editing || _cacheLogos != logos)
                {
                    var g = new DrawingGroup();
                    using (var gc = g.Open())
                    {
                        Paints(w);
                        Draw(gc, b, w, sz.Width, sz.Height);
                        if (Editing)
                        {
                            gc.DrawRectangle(null, EditPen, new Rect(1, 1, Math.Max(2, sz.Width - 2), Math.Max(2, sz.Height - 2)));
                            Left(gc, Title + (UsingSample ? " (sample data)" : "") + ". Drag to move.", 6, sz.Height + 8, 10, Amber, Semi, Math.Max(40, sz.Width - 12));
                        }
                    }
                    g.Freeze();
                    _cache = g; _cacheBoard = b; _cacheW = w; _cacheVersion = w.Version; _cacheEditing = Editing; _cacheLogos = logos;
                }
                dc.DrawDrawing(_cache);
            }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        protected void Waiting(DrawingContext dc, double w, double y, TimingBoard b)
        {
            Centre(dc, "Waiting for the game (drive out of the garage)", w / 2, y, 13, Dim, Semi);
        }
    }

    /// The relative and standings: rows of cars in columns you choose.
    public abstract class TimingTableView : TimingViewBase
    {
        protected TimingTableView(Func<TimingBoard> live, Func<TimingWidget> settings, Func<TimingBoard> sample) : base(live, settings, sample) { }

        protected const double Pad = 4, ColGap = 6;
        protected double RowH(TimingWidget w) { return w.NameSub != "none" ? 31 : 25; }

        protected class Col { public string Id; public double W, X; }

        /// The columns shown: switched on, and with something to show in this game.
        protected List<Col> Columns(TimingBoard b, TimingWidget w)
        {
            var defs = w.ColumnDefs;
            var res = new List<Col>();
            double x = Pad;
            foreach (var it in w.Columns)
            {
                if (!it.On) continue;
                var d = TimingWidget.Def(defs, it.Id);
                if (d == null || !Available(b, w, it.Id)) continue;
                res.Add(new Col { Id = it.Id, W = d.Width, X = x });
                x += d.Width + ColGap;
            }
            return res;
        }

        protected static double TableWidth(List<Col> cols)
        {
            if (cols.Count == 0) return 360;
            var l = cols[cols.Count - 1];
            return Math.Max(300, l.X + l.W + Pad);
        }

        static bool Available(TimingBoard b, TimingWidget w, string id)
        {
            if (b == null) return true;
            var cars = b.Cars;
            switch (id)
            {
                case "flag": return cars.Any(c => c.Country.Length > 0);
                case "rating": return cars.Any(c => c.IRating >= 0 || c.License.Length > 0);
                case "ai": return cars.Any(c => c.IsAi);
                case "brand":
                    {
                        var brands = cars.Where(c => !string.IsNullOrEmpty(c.Brand)).Select(c => c.Brand).Distinct().Count();
                        return brands > (w.HideSingleMake ? 1 : 0);
                    }
                case "team": return cars.Any(c => c.Team.Length > 0);
                case "num": return cars.Any(c => c.Number.Length > 0);
                case "tyre": return cars.Any(c => c.Compound.Length > 0);
                case "limits": return cars.Any(c => !double.IsNaN(c.TrackLimits));
                case "energy": return cars.Any(c => !double.IsNaN(c.Energy));
                case "int": case "delta": case "avg": return b.HasField;
            }
            return true;
        }

        protected string ShownName(TimingWidget w, string name)
        {
            if (w.StripNumbers) name = Regex.Replace(name ?? "", @"\s*\d+$", "");
            return TimingBoard.FormatName(name, w.NameFormat);
        }

        /// What one row shows besides the car's own data.
        protected class RowInfo
        {
            public TimingCar Car;
            public string Gap = "", Int = "", Place = "";
            public Brush GapBrush, NameBrush;
            public bool Fastest;
        }

        protected void DrawRow(DrawingContext dc, TimingBoard b, TimingWidget w, List<Col> cols, RowInfo r, double y, double width, bool even)
        {
            var c = r.Car;
            double h = RowH(w), cy = y + h / 2;
            dc.DrawRectangle(c.IsPlayer ? GoldRow : even ? RowA : RowB, null, new Rect(0, y, width, h - 1));
            Brush main = c.IsPlayer ? Gold : TextB;
            foreach (var col in cols)
            {
                double x = col.X, cw = col.W;
                switch (col.Id)
                {
                    case "pos":
                        if (c.IsPlayer) dc.DrawRectangle(Blue, null, new Rect(x, y + 1, cw, h - 2));
                        Centre(dc, r.Place, x + cw / 2, cy, 12.5, TextB, Semi);
                        break;
                    case "num":
                        {
                            var fill = F(c.ClassColor);
                            dc.DrawRectangle(fill, null, new Rect(x, y + 2, cw, h - 4));
                            double lum = 0.299 * c.ClassColor.R + 0.587 * c.ClassColor.G + 0.114 * c.ClassColor.B;
                            Centre(dc, c.Number.Length > 0 ? "#" + c.Number : "", x + cw / 2, cy, 12, lum > 150 ? (Brush)Brushes.Black : Brushes.White, Bold);
                            break;
                        }
                    case "flag":
                        if (c.Country.Length > 0)
                        {
                            dc.DrawRoundedRectangle(Track, null, new Rect(x + 2, cy - 8, cw - 4, 16), 3, 3);
                            Centre(dc, c.Country, x + cw / 2, cy, 10, TextB, Bold);
                        }
                        break;
                    case "name":
                        {
                            string sub = w.NameSub == "team" ? c.Team : w.NameSub == "car" ? c.Car : "";
                            Brush nb = r.NameBrush ?? main;
                            if (!string.IsNullOrEmpty(sub))
                            {
                                Left(dc, ShownName(w, c.Driver), x, cy - 6.5, 12.5, nb, Bold, cw);
                                Left(dc, sub, x, cy + 7.5, 9.5, Dim, Reg, cw);
                            }
                            else Left(dc, ShownName(w, c.Driver), x, cy, 13, nb, Semi, cw);
                            break;
                        }
                    case "team": Left(dc, c.Team, x, cy, 11.5, Dim, Reg, cw); break;
                    case "pit":
                        if (c.InPits || c.InGarage)
                        {
                            dc.DrawRoundedRectangle(PitFill, null, new Rect(x + 1, cy - 8, cw - 2, 16), 3, 3);
                            Centre(dc, c.InGarage ? "GAR" : "PIT", x + cw / 2, cy, 10, Brushes.Black, Bold);
                        }
                        break;
                    case "brand": Logo(dc, c, x + (cw - 20) / 2, cy, 20); break;
                    case "ai":
                        if (c.IsAi)
                        {
                            dc.DrawRoundedRectangle(AiFill, AiPen, new Rect(x + 2, cy - 8, cw - 4, 16), 4, 4);
                            Centre(dc, "AI", x + cw / 2, cy, 10.5, Brushes.White, Bold);
                        }
                        break;
                    case "rating": Rating(dc, c, x, cy, cw); break;
                    case "gap": Right(dc, r.Gap, x + cw, cy, 12.5, r.GapBrush ?? main, Semi); break;
                    case "int": Right(dc, r.Int, x + cw, cy, 12.5, r.GapBrush ?? main, Semi); break;
                    case "best": Right(dc, TimingBoard.LapTime(c.Best, w.LapDecimals), x + cw, cy, 12.5, r.Fastest ? Purple : main, Semi); break;
                    case "last": Right(dc, TimingBoard.LapTime(c.Last, w.LapDecimals), x + cw, cy, 12.5, main, Semi); break;
                    case "delta":
                        {
                            var p = b.Player;
                            if (c.IsPlayer || p == null || c.Last <= 0 || p.Last <= 0) break;
                            double d = c.Last - p.Last;
                            Right(dc, (d >= 0 ? "+" : "-") + Math.Abs(d).ToString("0.00", IC), x + cw, cy, 12, d < 0 ? Red : Green, Semi);
                            break;
                        }
                    case "avg": if (!double.IsNaN(c.Avg)) Right(dc, TimingBoard.LapTime(c.Avg, w.LapDecimals), x + cw, cy, 12.5, main, Semi); break;
                    case "laps": Right(dc, c.Laps.ToString(IC), x + cw, cy, 12.5, main, Semi); break;
                    case "tyre": Tyre(dc, c.Compound, x + cw / 2, cy); break;
                    case "limits":
                        if (!double.IsNaN(c.TrackLimits))
                        {
                            Brush lb = TextB;
                            if (!double.IsNaN(b.IncidentLimit) && b.IncidentLimit > 0)
                                lb = c.TrackLimits >= b.IncidentLimit ? Red : c.TrackLimits >= b.IncidentLimit - 1 ? Amber : TextB;
                            Right(dc, c.TrackLimits.ToString("0.00", IC), x + cw, cy, 12, lb, Semi);
                        }
                        break;
                    case "energy": Energy(dc, c.Energy, x, cy, cw); break;
                }
            }
        }

        protected void Logo(DrawingContext dc, TimingCar c, double x, double cy, double size)
        {
            var img = TimingLogos.Get(c.Brand);
            if (img != null) dc.DrawImage(img, new Rect(x, cy - size / 2, size, size));
            else if (!string.IsNullOrEmpty(c.Brand)) Centre(dc, c.Brand.Substring(0, Math.Min(3, c.Brand.Length)).ToUpperInvariant(), x + size / 2, cy, 9, Dim, Bold);
        }

        /// iRacing licence and iRating: "A 3.8" in the licence colour, then "2.1k".
        void Rating(DrawingContext dc, TimingCar c, double x, double cy, double cw)
        {
            if (c.License.Length > 0)
            {
                string lic = c.License;
                var m = Regex.Match(lic, @"^([A-Z]+)\s+(\d+\.\d)");
                if (m.Success) lic = m.Groups[1].Value + " " + m.Groups[2].Value;
                var col = c.LicenseColor;
                dc.DrawRoundedRectangle(F(Color.FromArgb(70, col.R, col.G, col.B)), MakePen(F(col), 1), new Rect(x, cy - 8, 46, 16), 3, 3);
                Centre(dc, lic, x + 23, cy, 10, TextB, Bold);
            }
            if (c.IRating >= 0)
            {
                string ir = c.IRating >= 1000 ? (c.IRating / 1000.0).ToString("0.0", IC) + "k" : c.IRating.ToString(IC);
                Right(dc, ir, x + cw, cy, 11.5, Dim, Semi);
            }
        }

        internal static Brush CompoundBrush(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("soft")) return Red;
            if (n.Contains("medium")) return Gold;
            if (n.Contains("hard") || n.Contains("dry")) return TextB;
            if (n.Contains("inter")) return Green;
            if (n.Contains("wet") || n.Contains("rain")) return LapDown;
            return Dim;
        }

        internal static string CompoundLetter(string name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return "";
            string l = n.ToLowerInvariant();
            if (l.Contains("soft")) return "S";
            if (l.Contains("medium")) return "M";
            if (l.Contains("hard")) return "H";
            if (l.Contains("inter")) return "I";
            if (l.Contains("wet") || l.Contains("rain")) return "W";
            return n.Substring(0, 1).ToUpperInvariant();
        }

        protected void Tyre(DrawingContext dc, string name, double cx, double cy)
        {
            if (string.IsNullOrEmpty(name)) return;
            var b = CompoundBrush(name);
            dc.DrawEllipse(null, MakePen(b, 2), new Point(cx, cy), 8, 8);
            Centre(dc, CompoundLetter(name), cx, cy, 9.5, b, Bold);
        }

        /// LMU virtual energy (or fuel): a bar and the percentage.
        void Energy(DrawingContext dc, double e, double x, double cy, double cw)
        {
            if (double.IsNaN(e)) return;
            e = Math.Max(0, Math.Min(1, e));
            double bw = cw - 34;
            Brush fill = e < 0.1 ? Red : e < 0.3 ? Amber : Green;
            dc.DrawRoundedRectangle(Track, null, new Rect(x, cy - 4, bw, 8), 3, 3);
            if (e > 0.005) dc.DrawRoundedRectangle(fill, null, new Rect(x, cy - 4, Math.Max(4, bw * e), 8), 3, 3);
            Right(dc, (e * 100).ToString("0", IC) + "%", x + cw, cy, 11.5, TextB, Semi);
        }

        protected static string Seconds(double g, int decimals)
        {
            if (double.IsNaN(g)) return "";
            double a = Math.Abs(g);
            string f = decimals <= 0 ? "0" : "0." + new string('0', decimals);
            string s = a < 60 ? a.ToString(f, IC) : string.Format(IC, "{0}:{1:00}", (int)(a / 60), (int)(a % 60));
            return s;
        }

        /// A line under the rows for AC and AC EVO, which share no one else's timing.
        protected void NoField(DrawingContext dc, TimingBoard b, double w, double y)
        {
            Centre(dc, Sims.Name(b.Sim) + " doesn't share other cars' names or times", w / 2, y, 12, Dim, Semi);
        }
    }

    // ============================== Relative ==============================

    public class TimingRelativeView : TimingTableView
    {
        protected override string Title { get { return "Relative"; } }
        public TimingRelativeView(Func<TimingBoard> live, Func<TimingWidget> settings, Func<TimingBoard> sample) : base(live, settings, sample) { }

        int Rows(TimingBoard b, TimingWidget w) { return b != null && !b.HasField ? 2 : 2 * w.CarsEachSide + 1; }

        protected override Size ContentSize(TimingBoard b, TimingWidget w)
        {
            double h = (w.ShowHeader ? BarH : 0) + Pad + Rows(b, w) * RowH(w) + Pad + (w.ShowFooter ? BarH : 0);
            return new Size(TableWidth(Columns(b, w)), h);
        }

        protected override void Draw(DrawingContext dc, TimingBoard b, TimingWidget w, double width, double height)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, width, height), 4, 4);
            double y = 0;
            if (b == null || b.Player == null)
            {
                if (w.ShowHeader) ItemBar(dc, 0, width, new[] { I("Relative", TextB) });
                Waiting(dc, width, height / 2, b);
                return;
            }
            if (w.ShowHeader) { ItemBar(dc, 0, width, BarItems(b, w, w.Header)); y = BarH; }
            y += Pad;
            var cols = Columns(b, w);
            double rh = RowH(w);
            if (!b.HasField)
            {
                DrawRow(dc, b, w, cols, Info(b, w, b.Player, 0), y, width, true);
                NoField(dc, b, width, y + rh * 1.5);
            }
            else
            {
                // nearest cars ahead and behind on the road (pit lane included, garage not)
                var near = new List<KeyValuePair<TimingCar, double>>();
                foreach (var c in b.Cars)
                {
                    if (c.IsPlayer || c.InGarage) continue;
                    double g = b.RelGap(c);
                    if (!double.IsNaN(g)) near.Add(new KeyValuePair<TimingCar, double>(c, g));
                }
                int each = w.CarsEachSide;
                var ahead = near.Where(p => p.Value >= 0).OrderBy(p => p.Value).Take(each).Reverse().ToList();
                var behind = near.Where(p => p.Value < 0).OrderByDescending(p => p.Value).Take(each).ToList();
                int pad = each - ahead.Count;
                var rows = new List<KeyValuePair<TimingCar, double>>(ahead);
                rows.Add(new KeyValuePair<TimingCar, double>(b.Player, 0));
                rows.AddRange(behind);
                double ry = y + pad * rh;
                for (int i = 0; i < rows.Count; i++, ry += rh) DrawRow(dc, b, w, cols, Info(b, w, rows[i].Key, rows[i].Value), ry, width, (i + pad) % 2 == 0);
            }
            if (w.ShowFooter) ItemBar(dc, height - BarH, width, BarItems(b, w, w.Footer));
        }

        RowInfo Info(TimingBoard b, TimingWidget w, TimingCar c, double gap)
        {
            var r = new RowInfo { Car = c, Place = c.ClassPlace > 0 ? c.ClassPlace.ToString(IC) : "" };
            r.Gap = c.IsPlayer ? "0." + new string('0', Math.Max(1, w.GapDecimals)) : (gap < 0 ? "-" : "+") + Seconds(gap, w.GapDecimals);
            if (w.GapDecimals == 0 && c.IsPlayer) r.Gap = "0";
            if (!c.IsPlayer && b.IsRace)
            {
                int apart = b.LapsApart(c);
                if (apart > 0) r.NameBrush = LapUp; else if (apart < 0) r.NameBrush = LapDown;
            }
            var cls = b.Cars.Where(x => x.ClassLabel == c.ClassLabel && x.Best > 0).Select(x => x.Best).DefaultIfEmpty(0).Min();
            r.Fastest = c.Best > 0 && Math.Abs(c.Best - cls) < 0.0005;
            return r;
        }
    }

    // ============================== Standings ==============================

    public class TimingStandingsView : TimingTableView
    {
        protected override string Title { get { return "Standings"; } }
        const double TabH = 24;
        public TimingStandingsView(Func<TimingBoard> live, Func<TimingWidget> settings, Func<TimingBoard> sample) : base(live, settings, sample) { }

        class Group
        {
            public string Class;
            public Color Color;
            public int Count;
            public List<TimingCar> Order;     // every car in class order
            public List<int> Shown;           // indexes into Order
        }

        List<Group> Groups(TimingBoard b, TimingWidget w)
        {
            var res = new List<Group>();
            if (b == null || b.Player == null) return res;
            string mine = b.Player.ClassLabel;
            bool live = b.IsRace && w.LivePositions && b.TrackLen > 0;
            var byClass = b.Cars.GroupBy(c => c.ClassLabel).ToList();
            Func<IGrouping<string, TimingCar>, int> best = g => g.Select(c => c.Place > 0 ? c.Place : 999).Min();
            var order = w.ClassOrder == "player"
                ? byClass.OrderBy(g => g.Key == mine ? -1 : best(g)).ThenBy(g => g.Key)
                : byClass.OrderBy(g => best(g)).ThenBy(g => g.Key);
            foreach (var g in order)
            {
                List<TimingCar> cars = live
                    ? g.OrderBy(c => c.InGarage ? 1 : 0).ThenByDescending(c => c.Laps + Math.Max(0, Math.Min(1, c.LapDist / b.TrackLen))).ToList()
                    : g.OrderBy(c => c.ClassPlace > 0 ? c.ClassPlace : 999).ThenBy(c => c.Slot).ToList();
                var grp = new Group { Class = g.Key, Color = cars[0].ClassColor, Count = cars.Count, Order = cars };
                if (g.Key == mine) grp.Shown = PickRows(cars.FindIndex(c => c.IsPlayer), cars.Count, w);
                else
                {
                    if (w.OtherClasses <= 0) continue;
                    grp.Shown = Enumerable.Range(0, Math.Min(cars.Count, w.OtherClasses)).ToList();
                }
                res.Add(grp);
            }
            return res;
        }

        /// The top of your class, the cars around you, and more around you until the class has its minimum rows.
        internal static List<int> PickRows(int me, int n, TimingWidget w)
        {
            var set = new SortedSet<int>();
            for (int i = 0; i < Math.Min(n, w.TopInClass); i++) set.Add(i);
            if (me >= 0) for (int i = Math.Max(0, me - w.AroundPlayer); i <= Math.Min(n - 1, me + w.AroundPlayer); i++) set.Add(i);
            int lo = me >= 0 ? Math.Max(0, me - w.AroundPlayer) : 0, hi = me >= 0 ? Math.Min(n - 1, me + w.AroundPlayer) : Math.Min(n, w.TopInClass) - 1;
            int want = Math.Min(n, w.MinInClass);
            bool down = true;
            while (set.Count < want)
            {
                if (down && hi < n - 1) set.Add(++hi);
                else if (lo > 0) set.Add(--lo);
                else if (hi < n - 1) set.Add(++hi);
                else break;
                down = !down;
            }
            return set.ToList();
        }

        protected override Size ContentSize(TimingBoard b, TimingWidget w)
        {
            double h = (w.ShowHeader ? BarH : 0) + Pad + (w.ShowFooter ? BarH : 0);
            if (b == null || b.Player == null) h += 4 * RowH(w);
            else if (!b.HasField) h += 2 * RowH(w) + Pad;
            else h += Groups(b, w).Sum(g => TabH + 2 + g.Shown.Count * RowH(w) + Pad);
            return new Size(TableWidth(Columns(b, w)), h);
        }

        protected override void Draw(DrawingContext dc, TimingBoard b, TimingWidget w, double width, double height)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, width, height), 4, 4);
            if (b == null || b.Player == null)
            {
                if (w.ShowHeader) ItemBar(dc, 0, width, new[] { I("Standings", TextB) });
                Waiting(dc, width, height / 2, b);
                return;
            }
            double y = 0;
            if (w.ShowHeader) { ItemBar(dc, 0, width, BarItems(b, w, w.Header)); y = BarH; }
            y += Pad;
            var cols = Columns(b, w);
            double rh = RowH(w);
            if (!b.HasField)
            {
                var r = new RowInfo { Car = b.Player, Place = b.Player.Place > 0 ? b.Player.Place.ToString(IC) : "" };
                DrawRow(dc, b, w, cols, r, y, width, true);
                NoField(dc, b, width, y + rh * 1.5);
            }
            else
            {
                double overallBest = b.Cars.Where(c => c.Best > 0).Select(c => c.Best).DefaultIfEmpty(0).Min();
                var overallLead = b.Cars.OrderBy(c => c.Place > 0 ? c.Place : 999).FirstOrDefault();
                foreach (var g in Groups(b, w))
                {
                    y = Tab(dc, g, y);
                    double fastest = g.Order.Where(c => c.Best > 0).Select(c => c.Best).DefaultIfEmpty(0).Min();
                    for (int k = 0; k < g.Shown.Count; k++)
                    {
                        int i = g.Shown[k];
                        var c = g.Order[i];
                        var r = new RowInfo { Car = c, Place = (i + 1).ToString(IC), Fastest = c.Best > 0 && Math.Abs(c.Best - fastest) < 0.0005 };
                        GapInt(b, w, g.Order, i, overallLead, overallBest, r);
                        DrawRow(dc, b, w, cols, r, y, width, k % 2 == 0);
                        if (w.TopDivider && k + 1 < g.Shown.Count && g.Shown[k + 1] != i + 1)
                            dc.DrawLine(DividerPen, new Point(Pad, y + rh - 0.5), new Point(width - Pad, y + rh - 0.5));
                        y += rh;
                    }
                    y += Pad;
                }
            }
            if (w.ShowFooter) ItemBar(dc, height - BarH, width, BarItems(b, w, w.Footer));
        }

        double Tab(DrawingContext dc, Group g, double y)
        {
            var col = g.Color;
            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
            string label = g.Class.Length > 0 ? g.Class : "Class";
            var t = T(label, 11.5, lum > 150 ? (Brush)Brushes.Black : Brushes.White, Bold, 0);
            double tw = Math.Max(56, t.WidthIncludingTrailingWhitespace + 20);
            dc.DrawRectangle(F(col), null, new Rect(Pad, y + 2, tw, TabH - 2));
            dc.DrawText(t, new Point(Pad + (tw - t.WidthIncludingTrailingWhitespace) / 2, y + 2 + (TabH - 2 - t.Height) / 2));
            dc.DrawRectangle(Track, null, new Rect(Pad + tw, y + 2, 40, TabH - 2));
            Centre(dc, g.Count.ToString(IC), Pad + tw + 20, y + 1 + TabH / 2, 11.5, TextB, Semi);
            return y + TabH + 2;
        }

        /// Gap to the leader (class or overall) and to the car ahead in class: best-lap gaps outside races, race time in a race.
        static void GapInt(TimingBoard b, TimingWidget w, List<TimingCar> order, int i, TimingCar overallLead, double overallBest, RowInfo r)
        {
            var c = order[i];
            var lead = w.GapRef == "overall" ? overallLead : order[0];
            var prev = i > 0 ? order[i - 1] : null;
            if (ReferenceEquals(c, lead) || lead == null) { r.Gap = "gap"; r.GapBrush = Dim; }
            if (prev == null) { r.Int = "int"; r.GapBrush = Dim; }
            if (!b.IsRace)
            {
                double refBest = w.GapRef == "overall" ? overallBest : (order[0].Best > 0 ? order[0].Best : 0);
                if (!ReferenceEquals(c, lead) && c.Best > 0 && refBest > 0) r.Gap = "+" + Seconds(c.Best - refBest, w.GapDecimals);
                if (prev != null && c.Best > 0 && prev.Best > 0) r.Int = "+" + Seconds(Math.Max(0, c.Best - prev.Best), w.GapDecimals);
                return;
            }
            if (lead != null && !ReferenceEquals(c, lead)) r.Gap = Behind(c, lead, w.GapDecimals);
            if (prev != null) r.Int = Behind(c, prev, w.GapDecimals);
        }

        static string Behind(TimingCar c, TimingCar ahead, int decimals)
        {
            int laps = c.LapsBehindLeader - ahead.LapsBehindLeader;
            if (laps > 0) return "+" + laps.ToString(IC) + "L";
            double t = c.TimeBehindLeader - ahead.TimeBehindLeader;
            return double.IsNaN(t) ? "" : "+" + Seconds(Math.Max(0, t), decimals);
        }
    }

    // ============================== Weather ==============================

    public class TimingWeatherView : TimingViewBase
    {
        protected override string Title { get { return "Weather"; } }
        const double Pad = 8, Gap = 6, CardW = 168, Plain = 36, WithBar = 54;
        public TimingWeatherView(Func<TimingBoard> live, Func<TimingWidget> settings, Func<TimingBoard> sample) : base(live, settings, sample) { }

        static bool HasBar(string id) { return id == "wetness" || id == "rubber"; }

        /// The weather items switched on that this game has.
        List<string> Items(TimingBoard b, TimingWidget w)
        {
            var res = new List<string>();
            foreach (var it in w.Columns)
            {
                if (!it.On) continue;
                if (b != null)
                {
                    switch (it.Id)
                    {
                        case "track": if (double.IsNaN(b.TrackC)) continue; break;
                        case "air": if (double.IsNaN(b.AirC)) continue; break;
                        case "wind": if (double.IsNaN(b.WindMs)) continue; break;
                        case "humidity": if (double.IsNaN(b.Humidity)) continue; break;
                        case "rain": if (double.IsNaN(b.Rain)) continue; break;
                        case "wetness": if (double.IsNaN(b.Wetness)) continue; break;
                        case "rubber": if (double.IsNaN(b.Rubber) && string.IsNullOrEmpty(b.RubberText)) continue; break;
                        case "tyre": if (b.Player == null || string.IsNullOrEmpty(b.Player.Compound)) continue; break;
                    }
                }
                res.Add(it.Id);
            }
            return res;
        }

        protected override Size ContentSize(TimingBoard b, TimingWidget w)
        {
            var items = Items(b, w);
            if (items.Count == 0) items.Add("track");
            double head = w.ShowHeader ? BarH : 0, foot = w.ShowFooter ? BarH : 0;
            if (w.Horizontal)
            {
                double h = items.Any(HasBar) ? WithBar : Plain;
                return new Size(Math.Max(CardW + 2 * Pad, Pad * 2 + items.Count * CardW + (items.Count - 1) * Gap), head + foot + Pad * 2 + h);
            }
            return new Size(CardW + 2 * Pad, head + foot + Pad * 2 + items.Sum(i => HasBar(i) ? WithBar : Plain) + (items.Count - 1) * Gap);
        }

        protected override void Draw(DrawingContext dc, TimingBoard b, TimingWidget w, double width, double height)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, width, height), 6, 6);
            double y = 0;
            if (w.ShowHeader) { ItemBar(dc, 0, width, b == null ? new List<KeyValuePair<string, Brush>> { I("Weather", TextB) } : BarItems(b, w, w.Header)); y = BarH; }
            y += Pad;
            var items = Items(b, w);
            if (b == null)
            {
                dc.DrawRoundedRectangle(Card, null, new Rect(Pad, y, width - 2 * Pad, Plain), 4, 4);
                Centre(dc, "Waiting for the game", width / 2, y + Plain / 2, 12, Dim, Semi);
            }
            else if (w.Horizontal)
            {
                double h = items.Any(HasBar) ? WithBar : Plain, x = Pad;
                foreach (var id in items) { DrawCard(dc, b, w, id, x, y, CardW, h); x += CardW + Gap; }
            }
            else
                foreach (var id in items)
                {
                    double h = HasBar(id) ? WithBar : Plain;
                    DrawCard(dc, b, w, id, Pad, y, width - 2 * Pad, h);
                    y += h + Gap;
                }
            if (w.ShowFooter) ItemBar(dc, height - BarH, width, b == null ? new List<KeyValuePair<string, Brush>>() : BarItems(b, w, w.Footer));
        }

        void DrawCard(DrawingContext dc, TimingBoard b, TimingWidget w, string id, double x, double y, double cw, double h)
        {
            dc.DrawRoundedRectangle(Card, null, new Rect(x, y, cw, h), 4, 4);
            double cy = y + (HasBar(id) ? 15 : h / 2);
            switch (id)
            {
                case "track": Pair(dc, "Track", TimingBoard.Temp(b.TrackC, w.TempUnit), x, cy, cw); break;
                case "air": Pair(dc, "Air", TimingBoard.Temp(b.AirC, w.TempUnit), x, cy, cw); break;
                case "humidity": Pair(dc, "Humidity", (b.Humidity * 100).ToString("0", IC) + "%", x, cy, cw); break;
                case "rain": Pair(dc, "Rain", (b.Rain * 100).ToString("0", IC) + "%", x, cy, cw); break;
                case "wind":
                    {
                        Left(dc, "Wind", x + 10, cy, 13, TextB, Semi, 60);
                        string s = (b.WindMs * 3.6).ToString("0", IC) + " km/h";
                        double right = x + cw - 10;
                        if (!double.IsNaN(b.WindFrom) && b.WindMs > 0.2)
                        {
                            // an arrow the way the wind blows (from WindFrom, 0 = from the north), north up
                            double cx = right - 9, a = b.WindFrom + Math.PI;
                            var pen = MakePen(Dim, 1);
                            dc.DrawEllipse(null, pen, new Point(cx, cy), 8, 8);
                            var tip = new Point(cx + Math.Sin(a) * 7, cy - Math.Cos(a) * 7);
                            var tail = new Point(cx - Math.Sin(a) * 7, cy + Math.Cos(a) * 7);
                            dc.DrawLine(MakePen(Gold, 1.8), tail, tip);
                            dc.DrawEllipse(Gold, null, tip, 2, 2);
                            right -= 24;
                        }
                        Right(dc, s, right, cy, 13, TextB, Semi);
                        break;
                    }
                case "wetness":
                    {
                        Left(dc, TimingBoard.WetnessLabel(b.Wetness), x + 10, cy, 13, TextB, Semi, cw - 20);
                        double by = y + 38, bx = x + 24, bw = cw - 48;
                        dc.DrawEllipse(null, MakePen(Gold, 1.5), new Point(x + 12, by), 4, 4);
                        dc.DrawEllipse(LapDown, null, new Point(x + cw - 12, by), 4, 4);
                        dc.DrawRoundedRectangle(Track, null, new Rect(bx, by - 3, bw, 6), 3, 3);
                        if (b.Wetness > 0.001) dc.DrawRoundedRectangle(LapDown, null, new Rect(bx, by - 3, Math.Max(6, bw * Math.Min(1, b.Wetness)), 6), 3, 3);
                        break;
                    }
                case "rubber":
                    {
                        Left(dc, "Rubber", x + 10, cy, 13, TextB, Semi, cw / 2);
                        Right(dc, b.RubberLabel(), x + cw - 10, cy, 13, TextB, Semi);
                        double by = y + 38, bx = x + 10, bw = cw - 20;
                        dc.DrawRoundedRectangle(Track, null, new Rect(bx, by - 3, bw, 6), 3, 3);
                        if (!double.IsNaN(b.Rubber) && b.Rubber > 0.001)
                            dc.DrawRoundedRectangle(Gold, null, new Rect(bx, by - 3, Math.Max(6, bw * Math.Min(1, b.Rubber)), 6), 3, 3);
                        break;
                    }
                case "tyre":
                    {
                        string comp = b.Player != null ? b.Player.Compound : "";
                        var br = TimingTableView.CompoundBrush(comp);
                        dc.DrawEllipse(null, MakePen(br, 2.2), new Point(x + 16, cy), 8, 8);
                        Centre(dc, TimingTableView.CompoundLetter(comp), x + 16, cy, 9.5, br, Bold);
                        Right(dc, comp, x + cw - 10, cy, 13, TextB, Semi);
                        break;
                    }
            }
        }

        void Pair(DrawingContext dc, string label, string value, double x, double cy, double cw)
        {
            Left(dc, label, x + 10, cy, 13, TextB, Semi, cw / 2);
            Right(dc, value, x + cw - 10, cy, 13, TextB, Semi);
        }
    }

    // ============================== sample data ==============================

    /// Made-up sessions shaped like each game's data: shown while placing the overlays with no game running, in the settings
    /// page's previews, and written to PNGs by --render-timing outDir.
    public static class TimingSample
    {
        static readonly Dictionary<string, TimingBoard> _boards = new Dictionary<string, TimingBoard>();

        public static TimingBoard Board(string sim)
        {
            lock (_boards)
            {
                TimingBoard b;
                if (!_boards.TryGetValue(sim ?? "", out b)) _boards[sim ?? ""] = b = Make(sim);
                return b;
            }
        }

        static TimingBoard Make(string sim)
        {
            var b = new TimingBoard
            {
                Sim = sim, Session = "Practice", Kind = "Practice", Timed = true, TimeTotal = 3600, TimeLeft = 1843, TrackLen = 5793,
                TrackName = "Sample Circuit", TimeOfDay = 16 * 3600 + 53 * 60, AirC = 15, TrackC = 30, FuelL = 46.2
            };
            bool lmu = sim == Sims.Lmu, ir = sim == Sims.IRacing, ams2 = sim == Sims.Ams2;
            if (lmu) { b.IncidentsAreTrackLimits = true; b.Incidents = 1.25; b.IncidentLimit = 5; b.BrakeBiasFront = 51.8; b.Wetness = 0; b.Rain = 0; b.Rubber = 0.5; b.RubberText = "Medium"; b.WindMs = 3.1; }
            if (ir) { b.Incidents = 4; b.IncidentLimit = 17; b.BrakeBiasFront = 52.5; b.Wetness = 0; b.Rain = 0; b.Humidity = 0.55; b.WindMs = 2.7; b.WindFrom = 0.8; b.Rubber = 0.5; b.RubberText = "Moderate"; }
            if (ams2) { b.Rain = 0.1; b.WindMs = 2; }
            if (sim == Sims.Ac || sim == Sims.AcEvo)
            {
                b.HasField = false;
                var me = new TimingCar { IsPlayer = true, Driver = "You", Car = "Ferrari 296 GT3", Brand = "Ferrari", Place = 4, ClassPlace = 4, Laps = 12,
                    LapDist = 1200, Best = 141.234, Last = 142.010, ClassColor = TimingBoard.ClassColor("", 0) };
                b.Cars.Add(me); b.Player = me;
                return b;
            }
            string[] brands = { "Ferrari", "BMW", "Porsche", "Corvette", "Mercedes-AMG", "Lexus", "McLaren", "Aston Martin", "Ford", "Lamborghini" };
            string[] countries = { "GB", "DE", "US", "FR", "IT", "NL", "ES", "AU", "BR", "JP" };
            string[] lic = { "A 3.85", "B 2.41", "A 4.12", "C 3.02", "A 2.77", "B 3.66" };
            Color[] licCol = { Color.FromRgb(0x01, 0x53, 0xDB), Color.FromRgb(0x00, 0xC7, 0x02), Color.FromRgb(0x01, 0x53, 0xDB), Color.FromRgb(0xFE, 0xEC, 0x04), Color.FromRgb(0x01, 0x53, 0xDB), Color.FromRgb(0x00, 0xC7, 0x02) };
            var rnd = new Random(7);
            for (int i = 0; i < 24; i++)
            {
                bool gt = i < 18;
                string cls = lmu ? (gt ? "LMGT3" : "LMP2") : ir ? (gt ? "GT3" : "GTP") : (gt ? "GT3" : "LMDh");
                var c = new TimingCar
                {
                    Id = i, Slot = i, Place = i + 1, Driver = "Driver " + (char)('A' + i) + ". Sample", Team = "Sample Racing " + (i % 6 + 1),
                    Number = (10 + i * 3).ToString(CultureInfo.InvariantCulture), ClassLabel = cls,
                    Car = gt ? brands[i % brands.Length] + " GT3" : (lmu ? "Oreca 07" : "Porsche 963"),
                    Best = (gt ? 140.9 : 132.0) + i * 0.11 + rnd.NextDouble() * 0.05, Last = (gt ? 142.8 : 133.9) + rnd.NextDouble() * 3,
                    LapDist = (i * 811.0 + 300) % 5793, Laps = 37 - (i % 3), EstLap = 141.5, IsPlayer = i == 3, InPits = i == 9
                };
                c.Brand = TimingBoard.Brand(c.Car);
                c.Avg = c.Last + 0.4;
                if (lmu)
                {
                    c.IsAi = i != 3;
                    c.Compound = i % 5 == 0 ? "Soft" : "Medium";
                    c.TrackLimits = (i % 4) * 0.5;
                    c.Energy = gt ? 0.25 + (i * 37 % 70) / 100.0 : 0.15 + (i * 23 % 80) / 100.0;
                }
                if (ir)
                {
                    c.Country = countries[i % countries.Length];
                    c.License = lic[i % lic.Length]; c.LicenseColor = licCol[i % licCol.Length];
                    c.IRating = 1200 + (i * 397) % 3400;
                    c.Compound = i % 7 == 0 ? "Wet" : "Hard";
                }
                b.Cars.Add(c);
                if (c.IsPlayer) { b.Player = c; c.Compound = lmu ? "Medium" : ir ? "Hard" : "Soft"; }
            }
            var classes = b.Cars.Select(c => c.ClassLabel).Distinct().ToList();
            foreach (var c in b.Cars) c.ClassColor = TimingBoard.ClassColor(c.ClassLabel, classes.IndexOf(c.ClassLabel));
            b.RankClasses();
            TimingFeed.EstimateRaceGaps(b);
            return b;
        }

        public static int Render(string[] args)
        {
            string outDir = args.Length > 1 ? args[1] : ".";
            RenderGuard.Log = s => Console.WriteLine(s);
            TimingLogos.Log = s => Console.WriteLine(s);
            // logos load in the background: give them a moment
            TimingLogos.Get("Ferrari");
            for (int i = 0; i < 60 && !TimingLogos.Loaded; i++) System.Threading.Thread.Sleep(50);
            var set = new TimingWidgets();
            var views = new List<KeyValuePair<string, FrameworkElement>>();
            foreach (var sim in new[] { Sims.Lmu, Sims.IRacing, Sims.Ams2, Sims.AcEvo })
            {
                var b = Board(sim);
                Func<TimingBoard> src = () => b;
                views.Add(new KeyValuePair<string, FrameworkElement>(sim + "_relative", new TimingRelativeView(src, () => set.Relative, null)));
                views.Add(new KeyValuePair<string, FrameworkElement>(sim + "_standings", new TimingStandingsView(src, () => set.Standings, null)));
                views.Add(new KeyValuePair<string, FrameworkElement>(sim + "_weather", new TimingWeatherView(src, () => set.Weather, null)));
            }
            views.Add(new KeyValuePair<string, FrameworkElement>("relative_waiting", new TimingRelativeView(() => null, () => set.Relative, null)));
            var horiz = TimingWidget.Weather(); horiz.Horizontal = true; horiz.Opacity = 88;
            var lmuB = Board(Sims.Lmu);
            views.Add(new KeyValuePair<string, FrameworkElement>("weather_horizontal", new TimingWeatherView(() => lmuB, () => horiz, null)));
            foreach (var kv in views)
            {
                var v = kv.Value;
                v.Measure(new Size(4000, 4000));
                var sz = v.DesiredSize;
                v.Arrange(new Rect(0, 0, sz.Width, sz.Height));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(sz.Width), (int)Math.Ceiling(sz.Height), 96, 96, PixelFormats.Pbgra32);
                bmp.Render(v);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                string p = Path.Combine(outDir, kv.Key + ".png");
                using (var fs = File.Create(p)) enc.Save(fs);
                Console.WriteLine("wrote " + p);
            }
            return 0;
        }
    }
}
