// LMU relative, standings and weather overlays, laid out like iR Dashies' Relative, Standings and Weather widgets
// (MIT, Copyright (c) 2024 Tarik Alani, https://github.com/tariknz/irdashies; see THIRD_PARTY_NOTICES.md).
// Data comes from LmuBoard (LMU_Data scoring, about 5 updates a second); logos from the installed game (LmuLogos).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    /// Shared drawing for the three LMU overlays.
    public abstract class LmuOverlayBase : FrameworkElement, IOverlayView
    {
        protected readonly Func<LmuBoard> Board;
        bool _editing;
        public bool Editing { get { return _editing; } set { _editing = value; InvalidateMeasure(); } }
        public event Action LayoutEdited = delegate { };
        protected abstract string EditLabel { get; }

        protected LmuOverlayBase(Func<LmuBoard> board) { Board = board ?? (() => LmuBoard.Latest); }

        protected static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        protected static readonly Brush Panel = F(224, 16, 18, 21), Bar = F(240, 10, 11, 13), RowA = F(150, 30, 33, 37), RowB = F(150, 20, 22, 25),
            TextB = F(255, 236, 239, 242), Dim = F(255, 140, 150, 162), Gold = F(255, 245, 197, 66), GoldRow = F(150, 120, 92, 14),
            Blue = F(255, 25, 140, 225), AiFill = F(255, 30, 92, 210), AiEdge = F(255, 120, 170, 255), Purple = F(255, 186, 120, 255),
            Red = F(255, 240, 80, 76), Amber = F(255, 245, 176, 65), LapUp = F(255, 255, 120, 90), LapDown = F(255, 90, 170, 255),
            Card = F(235, 30, 33, 37), Track = F(255, 55, 60, 66);
        protected static readonly Pen AiPen = MakePen(AiEdge, 1), EditPen = MakePen(Amber, 2);
        static Pen MakePen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }
        protected static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        protected static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        protected static readonly Typeface Reg = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        protected static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        protected FormattedText T(string s, double size, Brush b, Typeface tf, double maxW)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", IC, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
            if (maxW > 0) { ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
            return ft;
        }

        /// Text with its left edge at x, centred on the line at y.
        protected void Left(DrawingContext dc, string s, double x, double y, double size, Brush b, Typeface tf, double maxW)
        {
            var t = T(s, size, b, tf, maxW);
            dc.DrawText(t, new Point(x, y - t.Height / 2));
        }
        protected void Right(DrawingContext dc, string s, double right, double y, double size, Brush b, Typeface tf)
        {
            var t = T(s, size, b, tf, 0);
            dc.DrawText(t, new Point(right - t.WidthIncludingTrailingWhitespace, y - t.Height / 2));
        }
        protected void Centre(DrawingContext dc, string s, double cx, double y, double size, Brush b, Typeface tf)
        {
            var t = T(s, size, b, tf, 0);
            dc.DrawText(t, new Point(cx - t.WidthIncludingTrailingWhitespace / 2, y - t.Height / 2));
        }

        /// A bar of items spread across the width: first left, last right, the rest centred in their share.
        protected void ItemBar(DrawingContext dc, double y, double w, double h, IList<KeyValuePair<string, Brush>> items)
        {
            dc.DrawRectangle(Bar, null, new Rect(0, y, w, h));
            var list = items.Where(i => !string.IsNullOrEmpty(i.Key)).ToList();
            if (list.Count == 0) return;
            double cy = y + h / 2, cell = (w - 20) / list.Count;
            for (int i = 0; i < list.Count; i++)
            {
                if (i == 0) Left(dc, list[i].Key, 10, cy, 12, list[i].Value, Semi, cell);
                else if (i == list.Count - 1 && list.Count > 1) Right(dc, list[i].Key, w - 10, cy, 12, list[i].Value, Semi);
                else Centre(dc, list[i].Key, 10 + cell * (i + 0.5), cy, 12, list[i].Value, Semi);
            }
        }
        protected static KeyValuePair<string, Brush> I(string s, Brush b) { return new KeyValuePair<string, Brush>(s, b); }

        protected static Brush TrackLimitsBrush(LmuBoard b)
        {
            if (double.IsNaN(b.TrackLimits)) return TextB;
            if (!double.IsNaN(b.TrackLimitsMax) && b.TrackLimitsMax > 0)
            {
                if (b.TrackLimits >= b.TrackLimitsMax) return Red;
                if (b.TrackLimits >= b.TrackLimitsMax - 1) return Amber;
            }
            return TextB;
        }

        protected static string Temp(double c) { return double.IsNaN(c) || c < -100 ? "-" : c.ToString("0", IC) + "°C"; }

        /// Number cell in the class colour, with dark or light text to suit it.
        protected void NumberCell(DrawingContext dc, LmuBoardCar c, double x, double y, double w, double h)
        {
            var col = LmuBoard.ClassColor(c.ClassLabel);
            var fill = new SolidColorBrush(col); fill.Freeze();
            dc.DrawRectangle(fill, null, new Rect(x, y + 1, w, h - 2));
            dc.DrawRectangle(Bar, null, new Rect(x, y + 1, 3, h - 2));
            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
            Centre(dc, c.Number.Length > 0 ? "#" + c.Number : "", x + w / 2 + 1, y + h / 2, 12, lum > 150 ? (Brush)Brushes.Black : Brushes.White, Bold);
        }

        protected void Logo(DrawingContext dc, LmuBoardCar c, double x, double cy, double size)
        {
            var img = LmuLogos.Get(c.Brand);
            if (img != null) dc.DrawImage(img, new Rect(x, cy - size / 2, size, size));
            else if (!string.IsNullOrEmpty(c.Brand)) Centre(dc, c.Brand.Substring(0, Math.Min(3, c.Brand.Length)).ToUpperInvariant(), x + size / 2, cy, 9, Dim, Bold);
        }

        protected void AiBadge(DrawingContext dc, double x, double cy)
        {
            dc.DrawRoundedRectangle(AiFill, AiPen, new Rect(x, cy - 9, 24, 18), 5, 5);
            Centre(dc, "AI", x + 12, cy, 11, Brushes.White, Bold);
        }

        protected void PositionCell(DrawingContext dc, LmuBoardCar c, double x, double y, double w, double h)
        {
            if (c.IsPlayer) dc.DrawRectangle(Blue, null, new Rect(x, y + 1, w, h - 2));
            Centre(dc, c.ClassPlace > 0 ? c.ClassPlace.ToString(IC) : "", x + w / 2, y + h / 2, 12, TextB, Semi);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }

        double _lastH = -1;
        protected override Size MeasureOverride(Size s)
        {
            var sz = ContentSize(Board());
            _lastH = sz.Height;
            return new Size(sz.Width, sz.Height + (Editing ? 16 : 0));
        }

        protected abstract Size ContentSize(LmuBoard b);
        protected abstract void Draw(DrawingContext dc, LmuBoard b, double w, double h);

        protected override void OnRender(DrawingContext dc)
        {
            try
            {
                var b = Board();
                var sz = ContentSize(b);
                if (Math.Abs(sz.Height - _lastH) > 0.5) { InvalidateMeasure(); }
                Draw(dc, b, sz.Width, sz.Height);
                if (Editing)
                {
                    dc.DrawRectangle(null, EditPen, new Rect(1, 1, sz.Width - 2, sz.Height - 2));
                    Left(dc, EditLabel + ". Drag to move.", 6, sz.Height + 8, 10, Amber, Semi, sz.Width - 12);
                }
            }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        protected void Waiting(DrawingContext dc, double w, double y)
        {
            Centre(dc, "Waiting for LMU (drive out of the garage)", w / 2, y, 13, Dim, Semi);
        }
    }

    // ============================== Relative ==============================

    public class LmuRelativeView : LmuOverlayBase
    {
        readonly Func<int> _each;
        const double W = 600, HeadH = 30, RowH = 23, FootH = 30;
        protected override string EditLabel { get { return "LMU relative"; } }

        public LmuRelativeView(Func<LmuBoard> board, Func<int> carsEachSide) : base(board) { _each = carsEachSide ?? (() => 8); }

        int Each { get { return Math.Max(1, Math.Min(15, _each())); } }
        protected override Size ContentSize(LmuBoard b) { return new Size(W, HeadH + 4 + (2 * Each + 1) * RowH + 4 + FootH); }

        protected override void Draw(DrawingContext dc, LmuBoard b, double w, double h)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, w, h), 4, 4);
            if (b == null || b.Player == null)
            {
                ItemBar(dc, 0, w, HeadH, new[] { I("Relative", TextB) });
                Waiting(dc, w, h / 2);
                return;
            }
            string bb = double.IsNaN(b.BrakeBiasFront) ? "" : "BB " + b.BrakeBiasFront.ToString("0.0", IC) + "%";
            ItemBar(dc, 0, w, HeadH, new[] { I(b.Session, TextB), I(b.TimeText(), TextB), I(b.LapText(), TextB), I(b.TrackLimitsText(), TrackLimitsBrush(b)), I(bb, TextB) });

            // nearest cars ahead and behind on the road (pit lane included, garage not)
            var near = new List<KeyValuePair<LmuBoardCar, double>>();
            foreach (var c in b.Cars)
            {
                if (c.InGarage && !c.IsPlayer) continue;
                double g = c.IsPlayer ? 0 : b.RelGap(c);
                if (double.IsNaN(g)) continue;
                near.Add(new KeyValuePair<LmuBoardCar, double>(c, g));
            }
            var ahead = near.Where(p => !p.Key.IsPlayer && p.Value >= 0).OrderBy(p => p.Value).Take(Each).Reverse();
            var behind = near.Where(p => !p.Key.IsPlayer && p.Value < 0).OrderByDescending(p => p.Value).Take(Each);
            var rows = new List<KeyValuePair<LmuBoardCar, double>>();
            int pad = Each - ahead.Count();
            rows.AddRange(ahead);
            rows.Add(new KeyValuePair<LmuBoardCar, double>(b.Player, 0));
            rows.AddRange(behind);

            double y = HeadH + 4 + pad * RowH;
            for (int i = 0; i < rows.Count; i++, y += RowH) DrawRow(dc, b, rows[i].Key, rows[i].Value, y, (i + pad) % 2 == 0);

            double fy = h - FootH;
            ItemBar(dc, fy, w, FootH, new[] { I(b.LapText(), TextB), I(b.ClockText(), TextB), I(LmuBoard.WetnessLabel(b.Wetness), TextB),
                I("Air " + Temp(b.AirC), TextB), I("Track " + Temp(b.TrackC), TextB) });
        }

        void DrawRow(DrawingContext dc, LmuBoard b, LmuBoardCar c, double gap, double y, bool even)
        {
            double cy = y + RowH / 2;
            dc.DrawRectangle(c.IsPlayer ? GoldRow : even ? RowA : RowB, null, new Rect(0, y, W, RowH - 1));
            PositionCell(dc, c, 0, y, 34, RowH);
            NumberCell(dc, c, 38, y, 50, RowH);
            Brush name = c.IsPlayer ? Gold : TextB;
            if (!c.IsPlayer && b.IsRace)
            {
                int apart = b.LapsApart(c);
                if (apart > 0) name = LapUp; else if (apart < 0) name = LapDown;
            }
            string driver = c.Driver + (c.InPits && !c.IsPlayer ? "  PIT" : "");
            Left(dc, driver, 96, cy, 13, name, Semi, 250);
            Logo(dc, c, 354, cy, 18);
            if (c.IsAi) AiBadge(dc, 380, cy);
            Right(dc, Gap(gap), 455, cy, 13, c.IsPlayer ? Gold : TextB, Semi);
            Right(dc, LmuBoard.LapTime(c.Best), 525, cy, 13, c.IsPlayer ? Gold : TextB, Semi);
            Right(dc, LmuBoard.LapTime(c.Last), W - 8, cy, 13, c.IsPlayer ? Gold : TextB, Semi);
        }

        /// 37.95, -3.31, -1:06
        static string Gap(double g)
        {
            if (double.IsNaN(g)) return "";
            double a = Math.Abs(g);
            string s = a < 60 ? a.ToString("0.00", IC) : string.Format(IC, "{0}:{1:00}", (int)(a / 60), (int)(a % 60));
            return (g < -0.004 ? "-" : "") + s;
        }
    }

    // ============================== Standings ==============================

    public class LmuStandingsView : LmuOverlayBase
    {
        readonly Func<int> _rows;
        const double W = 790, HeadH = 30, TabH = 26, RowH = 27, FootH = 30, OtherClassRows = 3;
        protected override string EditLabel { get { return "LMU standings"; } }

        public LmuStandingsView(Func<LmuBoard> board, Func<int> maxRows) : base(board) { _rows = maxRows ?? (() => 25); }

        int MaxRows { get { return Math.Max(5, Math.Min(60, _rows())); } }

        /// The classes shown, the player's first, each with the cars listed (in class order).
        List<KeyValuePair<string, List<LmuBoardCar>>> Groups(LmuBoard b)
        {
            var res = new List<KeyValuePair<string, List<LmuBoardCar>>>();
            if (b == null) return res;
            string mine = b.Player != null ? b.Player.ClassLabel : null;
            var classes = b.Cars.Select(c => c.ClassLabel).Distinct()
                .OrderBy(k => k == mine ? -1 : LmuBoard.ClassRank(k)).ThenBy(k => k).ToList();
            foreach (var k in classes)
            {
                var cars = b.Cars.Where(c => c.ClassLabel == k).OrderBy(c => c.ClassPlace).ToList();
                int limit = k == mine ? MaxRows : (int)OtherClassRows;
                if (cars.Count > limit)
                {
                    int me = cars.FindIndex(c => c.IsPlayer);
                    if (me < limit) cars = cars.Take(limit).ToList();
                    else
                    {
                        // the top three, then the cars around you
                        int rest = limit - 3, from = Math.Max(3, Math.Min(cars.Count - rest, me - rest / 2));
                        cars = cars.Take(3).Concat(cars.Skip(from).Take(rest)).ToList();
                    }
                }
                res.Add(new KeyValuePair<string, List<LmuBoardCar>>(k, cars));
            }
            return res;
        }

        protected override Size ContentSize(LmuBoard b)
        {
            var g = Groups(b);
            if (g.Count == 0) return new Size(W, HeadH + 4 + TabH + 20 * RowH + 4 + FootH);
            return new Size(W, HeadH + 4 + g.Sum(x => TabH + 2 + x.Value.Count * RowH + 4) + FootH);
        }

        protected override void Draw(DrawingContext dc, LmuBoard b, double w, double h)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, w, h), 4, 4);
            if (b == null || b.Player == null)
            {
                ItemBar(dc, 0, w, HeadH, new[] { I("Standings", TextB) });
                Waiting(dc, w, h / 2);
                return;
            }
            ItemBar(dc, 0, w, HeadH, new[] { I(b.Session, TextB), I(b.LapText(), TextB), I(b.TrackLimitsText(), TrackLimitsBrush(b)) });
            double y = HeadH + 4;
            foreach (var g in Groups(b))
            {
                y = Tab(dc, b, g.Key, y);
                var all = b.Cars.Where(c => c.ClassLabel == g.Key).OrderBy(c => c.ClassPlace).ToList();
                double fastest = all.Where(c => c.Best > 0).Select(c => c.Best).DefaultIfEmpty(0).Min();
                for (int i = 0; i < g.Value.Count; i++, y += RowH) DrawRow(dc, b, g.Value[i], all, fastest, y, i % 2 == 0);
                y += 4;
            }
            ItemBar(dc, h - FootH, w, FootH, new[] { I(b.TimeText(), TextB), I(b.LapText(), TextB), I(b.ClockText(), TextB),
                I(LmuBoard.WetnessLabel(b.Wetness), TextB), I("Air " + Temp(b.AirC), TextB), I("Track " + Temp(b.TrackC), TextB) });
        }

        double Tab(DrawingContext dc, LmuBoard b, string cls, double y)
        {
            var col = LmuBoard.ClassColor(cls);
            var fill = new SolidColorBrush(col); fill.Freeze();
            double lum = 0.299 * col.R + 0.587 * col.G + 0.114 * col.B;
            var t = T(cls, 12, lum > 150 ? (Brush)Brushes.Black : Brushes.White, Bold, 0);
            double tw = Math.Max(56, t.WidthIncludingTrailingWhitespace + 20);
            dc.DrawRectangle(fill, null, new Rect(38, y + 2, tw, TabH - 2));
            dc.DrawText(t, new Point(38 + (tw - t.WidthIncludingTrailingWhitespace) / 2, y + 2 + (TabH - 2 - t.Height) / 2));
            int n = b.Cars.Count(c => c.ClassLabel == cls);
            dc.DrawRectangle(Track, null, new Rect(38 + tw, y + 2, 44, TabH - 2));
            Centre(dc, n.ToString(IC), 38 + tw + 22, y + 1 + TabH / 2, 12, TextB, Semi);
            return y + TabH + 2;
        }

        void DrawRow(DrawingContext dc, LmuBoard b, LmuBoardCar c, List<LmuBoardCar> cls, double fastest, double y, bool even)
        {
            double cy = y + RowH / 2;
            dc.DrawRectangle(c.IsPlayer ? GoldRow : even ? RowA : RowB, null, new Rect(0, y, W, RowH - 1));
            PositionCell(dc, c, 0, y, 34, RowH);
            NumberCell(dc, c, 38, y, 50, RowH);
            Brush main = c.IsPlayer ? Gold : TextB;
            double nameW = W - 330 - 96;
            if (c.Team.Length > 0)
            {
                Left(dc, c.Driver + (c.InPits ? "  PIT" : ""), 96, cy - 6, 12.5, main, Bold, nameW);
                Left(dc, c.Team, 96, cy + 7, 9.5, Dim, Reg, nameW);
            }
            else Left(dc, c.Driver + (c.InPits ? "  PIT" : ""), 96, cy, 12.5, main, Bold, nameW);
            Logo(dc, c, W - 312, cy, 18);
            if (c.IsAi) AiBadge(dc, W - 286, cy);

            string gap, inter;
            GapInt(b, c, cls, out gap, out inter);
            bool leader = c.ClassPlace == 1;
            Right(dc, gap, W - 214, cy, 12.5, leader ? Dim : main, Semi);
            Right(dc, inter, W - 172, cy, 12.5, leader ? Dim : main, Semi);
            Right(dc, LmuBoard.LapTime(c.Best), W - 96, cy, 12.5, c.Best > 0 && Math.Abs(c.Best - fastest) < 0.0005 ? Purple : main, Semi);
            Right(dc, LmuBoard.LapTime(c.Last), W - 30, cy, 12.5, main, Semi);
            Compound(dc, c.Compound, W - 14, cy);
        }

        /// Gap to the class leader and to the car ahead in class: best-lap gaps in practice and qualifying, race time in a race.
        static void GapInt(LmuBoard b, LmuBoardCar c, List<LmuBoardCar> cls, out string gap, out string inter)
        {
            gap = inter = "";
            if (c.ClassPlace == 1) { gap = "gap"; inter = "int"; return; }
            var lead = cls.FirstOrDefault(x => x.ClassPlace == 1);
            var prev = cls.FirstOrDefault(x => x.ClassPlace == c.ClassPlace - 1);
            if (lead == null || prev == null) return;
            if (!b.IsRace)
            {
                if (c.Best > 0 && lead.Best > 0) gap = Secs(c.Best - lead.Best);
                if (c.Best > 0 && prev.Best > 0) inter = Secs(c.Best - prev.Best);
                return;
            }
            gap = Behind(c.TimeBehindLeader - lead.TimeBehindLeader, c.LapsBehindLeader - lead.LapsBehindLeader);
            inter = Behind(c.TimeBehindLeader - prev.TimeBehindLeader, c.LapsBehindLeader - prev.LapsBehindLeader);
        }

        static string Behind(double t, int laps)
        {
            if (laps > 0) return "+" + laps.ToString(IC) + "L";
            return Secs(t);
        }

        static string Secs(double t)
        {
            if (double.IsNaN(t)) return "";
            t = Math.Max(0, t);
            return t < 60 ? t.ToString("0.0", IC) : string.Format(IC, "{0}:{1:00}", (int)(t / 60), (int)(t % 60));
        }

        void Compound(DrawingContext dc, string name, double cx, double cy)
        {
            if (string.IsNullOrEmpty(name)) return;
            var pen = new Pen(CompoundBrush(name), 2.2); pen.Freeze();
            dc.DrawEllipse(null, pen, new Point(cx, cy), 5.5, 5.5);
        }

        internal static Brush CompoundBrush(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("soft")) return Red;
            if (n.Contains("medium")) return Gold;
            if (n.Contains("hard")) return TextB;
            if (n.Contains("wet") || n.Contains("rain") || n.Contains("inter")) return LapDown;
            return Dim;
        }
    }

    // ============================== Weather ==============================

    public class LmuWeatherView : LmuOverlayBase
    {
        const double W = 174, Pad = 8, Row = 34, Gap = 6, WetRow = 54;
        protected override string EditLabel { get { return "LMU weather"; } }

        public LmuWeatherView(Func<LmuBoard> board) : base(board) { }

        protected override Size ContentSize(LmuBoard b) { return new Size(W, Pad * 2 + Row * 4 + WetRow + Gap * 4); }

        protected override void Draw(DrawingContext dc, LmuBoard b, double w, double h)
        {
            dc.DrawRoundedRectangle(Panel, null, new Rect(0, 0, w, h), 6, 6);
            double y = Pad;
            bool has = b != null;
            y = Pair(dc, y, "Track", has ? Temp(b.TrackC) : "-");
            y = Pair(dc, y, "Air", has ? Temp(b.AirC) : "-");
            y = Pair(dc, y, "Rain", has ? (b.Rain * 100).ToString("0", IC) + " %" : "-");

            // wetness: label, then a dry-to-wet bar
            dc.DrawRoundedRectangle(Card, null, new Rect(Pad, y, w - 2 * Pad, WetRow), 4, 4);
            double wet = has ? b.Wetness : 0;
            Left(dc, has ? LmuBoard.WetnessLabel(wet) : "-", Pad + 10, y + 15, 13, TextB, Semi, w - 40);
            double bx = Pad + 24, bw = w - 2 * Pad - 48, by = y + 38;
            var sun = new Pen(Gold, 1.5); sun.Freeze();
            dc.DrawEllipse(null, sun, new Point(Pad + 12, by), 4, 4);
            dc.DrawEllipse(LapDown, null, new Point(w - Pad - 12, by), 4, 4);
            dc.DrawRoundedRectangle(Track, null, new Rect(bx, by - 3, bw, 6), 3, 3);
            if (wet > 0.001) dc.DrawRoundedRectangle(LapDown, null, new Rect(bx, by - 3, Math.Max(6, bw * wet), 6), 3, 3);
            y += WetRow + Gap;

            string comp = has ? (b.PlayerCompound.Length > 0 ? b.PlayerCompound : "-") : "-";
            dc.DrawRoundedRectangle(Card, null, new Rect(Pad, y, w - 2 * Pad, Row), 4, 4);
            var pen = new Pen(LmuStandingsView.CompoundBrush(comp), 2.2); pen.Freeze();
            dc.DrawEllipse(null, pen, new Point(Pad + 16, y + Row / 2), 6, 6);
            Right(dc, comp, w - Pad - 10, y + Row / 2, 13, TextB, Semi);
        }

        double Pair(DrawingContext dc, double y, string label, string value)
        {
            dc.DrawRoundedRectangle(Card, null, new Rect(Pad, y, W - 2 * Pad, Row), 4, 4);
            Left(dc, label, Pad + 10, y + Row / 2, 13, TextB, Semi, 90);
            Right(dc, value, W - Pad - 10, y + Row / 2, 13, TextB, Semi);
            return y + Row + Gap;
        }
    }

    /// Sample data and PNGs for checking the three overlays without LMU (--render-lmu outDir).
    public static class LmuOverlaySample
    {
        public static LmuBoard Board()
        {
            var b = new LmuBoard
            {
                Stamp = DateTime.UtcNow, Session = "Practice", Timed = true, TimeTotal = 3600, TimeLeft = 1843, TrackLen = 5793,
                TrackLimits = 1.25, TrackLimitsMax = 5, BrakeBiasFront = 51.8, TimeOfDay = 16 * 3600 + 53 * 60,
                AirC = 15, TrackC = 30, Wetness = 0, Rain = 0, PlayerCompound = "Medium"
            };
            string[] brands = { "Ferrari", "BMW", "Porsche", "Corvette", "Mercedes-AMG", "Lexus", "McLaren", "Aston Martin", "Ford", "Lamborghini" };
            var rnd = new Random(7);
            for (int i = 0; i < 24; i++)
            {
                var c = new LmuBoardCar
                {
                    Id = i, Slot = i, Place = i + 1, Driver = "Driver " + (char)('A' + i) + ". Sample", Team = "Sample Racing " + (i % 6 + 1),
                    Number = (10 + i * 3).ToString(CultureInfo.InvariantCulture), ClassLabel = i < 18 ? "LMGT3" : "LMP2",
                    Brand = i < 18 ? brands[i % brands.Length] : "Oreca", Compound = i % 5 == 0 ? "Soft" : "Medium",
                    Best = (i < 18 ? 140.9 : 132.0) + i * 0.11 + rnd.NextDouble() * 0.05, Last = 142.8 + rnd.NextDouble() * 3,
                    LapDist = (i * 811.0 + 300) % 5793, Laps = 37 - (i % 3), EstLap = 141.5, IsAi = i != 3, IsPlayer = i == 3,
                    InPits = i == 9
                };
                b.Cars.Add(c);
                if (c.IsPlayer) b.Player = c;
            }
            foreach (var g in b.Cars.GroupBy(c => c.ClassLabel))
            {
                int k = 1;
                foreach (var c in g.OrderBy(c => c.Place)) c.ClassPlace = k++;
            }
            return b;
        }

        public static int Render(string[] args)
        {
            string outDir = args.Length > 1 ? args[1] : ".";
            var b = Board();
            Func<LmuBoard> src = () => b;
            var views = new KeyValuePair<string, FrameworkElement>[]
            {
                new KeyValuePair<string, FrameworkElement>("lmu_relative", new LmuRelativeView(src, () => 8)),
                new KeyValuePair<string, FrameworkElement>("lmu_standings", new LmuStandingsView(src, () => 25)),
                new KeyValuePair<string, FrameworkElement>("lmu_weather", new LmuWeatherView(src)),
                new KeyValuePair<string, FrameworkElement>("lmu_relative_empty", new LmuRelativeView(() => null, () => 8))
            };
            // logos load in the background: give them a moment
            LmuLogos.Get("Ferrari");
            for (int i = 0; i < 40 && LmuLogos.Get("Ferrari") == null; i++) System.Threading.Thread.Sleep(50);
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
