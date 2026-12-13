// Transparent, click-through, always-on-top overlay drawn over iRacing (needs borderless/windowed mode).
// Edit mode (Ctrl+Shift+O or the checkbox): drag to move, drag a section's bottom edge to resize it,
// drag the right edge to change the width.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace GhostCoach
{
    public interface IOverlayView
    {
        bool Editing { get; set; }
        event Action LayoutEdited;
    }

    public class OverlayWindow : Window
    {
        readonly FrameworkElement _view;
        readonly IOverlayView _iv;
        bool _editing;
        int _tick;
        public event Action LayoutChanged = delegate { };

        public OverlayWindow(FrameworkElement view, Func<Point> getPos, Action<Point> setPos, double scale, string title)
        {
            Title = title;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            var p0 = getPos(); Left = p0.X; Top = p0.Y;
            _view = view; _iv = (IOverlayView)view;
            _view.LayoutTransform = new ScaleTransform(scale, scale);
            _iv.LayoutEdited += () => LayoutChanged();
            Content = _view;
            LocationChanged += (s, e) => setPos(new Point(Left, Top));
            SourceInitialized += (s, e) => ApplyStyle();

            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            timer.Tick += (s, e) =>
            {
                _view.InvalidateVisual();
                if (++_tick % 60 == 0) KeepOnTop();
            };
            timer.Start();
        }

        public bool Editing
        {
            get { return _editing; }
            set { _editing = value; _iv.Editing = value; ApplyStyle(); _view.InvalidateMeasure(); _view.InvalidateVisual(); }
        }

        public void SetScale(double s) { _view.LayoutTransform = new ScaleTransform(s, s); }
        public void Relayout() { _view.InvalidateMeasure(); _view.InvalidateVisual(); }

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        void ApplyStyle()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int ex = GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE;
            ex = _editing ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;   // click-through unless editing
            SetWindowLong(h, GWL_EXSTYLE, ex);
        }

        void KeepOnTop()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h != IntPtr.Zero) SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // TOPMOST, NOSIZE|NOMOVE|NOACTIVATE
        }
    }

    public class OverlayView : FrameworkElement, IOverlayView
    {
        const double Behind = 250, Ahead = 150;      // trace window in metres
        const double Pad = 6, Gap = 4;
        readonly Coach _coach;
        readonly Config _cfg;
        public bool Editing { get; set; }
        public event Action LayoutEdited = delegate { };

        // drag state
        enum Drag { None, Width, Section }
        Drag _drag;
        string _dragSection;
        double _dragStartY, _dragStartH, _dragStartX, _dragStartW;

        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface Mono = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Brush Bg = Frozen(Color.FromArgb(200, 14, 17, 22));
        static readonly Brush Panel = Frozen(Color.FromArgb(120, 40, 46, 56));
        static readonly Brush TextB = Frozen(Color.FromRgb(232, 236, 240));
        static readonly Brush Dim = Frozen(Color.FromRgb(140, 150, 162));
        static readonly Brush Green = Frozen(Color.FromRgb(46, 204, 113));
        static readonly Brush Red = Frozen(Color.FromRgb(235, 77, 75));
        static readonly Brush Amber = Frozen(Color.FromRgb(245, 176, 65));
        static readonly Brush AmberFaint = Frozen(Color.FromArgb(40, 245, 176, 65));
        // reference = soft shaded area, you = bold line
        static readonly Brush RefFill = Frozen(Color.FromArgb(70, 190, 198, 210));
        static readonly Pen RefPen = FrozenPen(Color.FromArgb(150, 190, 198, 210), 1);
        static readonly Pen OwnPen = FrozenPen(Color.FromRgb(72, 201, 240), 3.4);
        static readonly Brush RefBrkFill = Frozen(Color.FromArgb(85, 235, 77, 75));
        static readonly Brush RefThrFill = Frozen(Color.FromArgb(60, 46, 204, 113));
        static readonly Pen OwnBrkPen = FrozenPen(Color.FromRgb(255, 95, 92), 3.2);
        static readonly Pen OwnAbsPen = FrozenPen(Color.FromRgb(255, 165, 40), 3.6);
        static readonly Brush AbsOrange = Frozen(Color.FromRgb(255, 165, 40));
        static readonly Pen OwnThrPen = FrozenPen(Color.FromRgb(80, 235, 140), 3.2);
        static readonly Pen NowPen = FrozenPen(Color.FromArgb(200, 255, 255, 255), 1);
        static readonly Pen EditPen, MarkPen, HandlePen;
        static readonly Brush BandFill = Frozen(Color.FromArgb(55, 235, 77, 75));

        static OverlayView()
        {
            var p = new Pen(Frozen(Color.FromArgb(200, 235, 77, 75)), 1.2) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) };
            p.Freeze(); MarkPen = p;
            var e = new Pen(Amber, 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            e.Freeze(); EditPen = e;
            HandlePen = FrozenPen(Color.FromRgb(245, 176, 65), 3);
        }

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w) { var p = new Pen(Frozen(c), w); p.Freeze(); return p; }

        public OverlayView(Coach coach, Config cfg) { _coach = coach; _cfg = cfg; }

        // ---------------- layout ----------------
        struct Section { public string Key; public string Label; public Rect R; }

        double W { get { return Math.Max(300, _cfg.OverlayWidth); } }

        List<Section> Layout()
        {
            var list = new List<Section>();
            double y = Pad;
            Action<string, string, bool, double> add = (key, label, show, h) =>
            {
                if (!show) return;
                list.Add(new Section { Key = key, Label = label, R = new Rect(Pad, y, W - 2 * Pad, h) });
                y += h + Gap;
            };
            add("delta", "DELTA", _cfg.ShowDelta, _cfg.DeltaH);
            add("speed", "SPEED", _cfg.ShowSpeed, _cfg.SpeedH);
            add("pedals", "INPUTS", _cfg.ShowPedals, _cfg.PedalsH);
            add("coach", "COACH", _cfg.ShowCoach, _cfg.CoachH);
            return list;
        }

        double TotalH()
        {
            var l = Layout();
            return (l.Count == 0 ? 40 : l[l.Count - 1].R.Bottom + Pad) + (Editing ? 16 : 0);   // room for the edit hint
        }

        protected override Size MeasureOverride(Size available) { return new Size(W, TotalH()); }

        double GetH(string key)
        {
            switch (key) { case "delta": return _cfg.DeltaH; case "speed": return _cfg.SpeedH; case "pedals": return _cfg.PedalsH; default: return _cfg.CoachH; }
        }
        void SetH(string key, double h)
        {
            double min = key == "delta" ? 30 : key == "coach" ? 40 : 24;
            h = Math.Max(min, Math.Min(400, h));
            switch (key) { case "delta": _cfg.DeltaH = h; break; case "speed": _cfg.SpeedH = h; break; case "pedals": _cfg.PedalsH = h; break; default: _cfg.CoachH = h; break; }
        }

        // ---------------- editing (mouse) ----------------
        string SectionEdgeAt(Point p)
        {
            foreach (var s in Layout()) if (Math.Abs(p.Y - s.R.Bottom) <= 5) return s.Key;
            return null;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var p = e.GetPosition(this);
            if (p.X >= W - 8) { _drag = Drag.Width; _dragStartX = p.X; _dragStartW = _cfg.OverlayWidth; CaptureMouse(); e.Handled = true; return; }
            var key = SectionEdgeAt(p);
            if (key != null) { _drag = Drag.Section; _dragSection = key; _dragStartY = p.Y; _dragStartH = GetH(key); CaptureMouse(); e.Handled = true; return; }
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Editing) return;
            var p = e.GetPosition(this);
            if (_drag == Drag.Width) { _cfg.OverlayWidth = Math.Max(300, Math.Min(1600, _dragStartW + p.X - _dragStartX)); InvalidateMeasure(); InvalidateVisual(); return; }
            if (_drag == Drag.Section) { SetH(_dragSection, _dragStartH + p.Y - _dragStartY); InvalidateMeasure(); InvalidateVisual(); return; }
            Cursor = p.X >= W - 8 ? Cursors.SizeWE : SectionEdgeAt(p) != null ? Cursors.SizeNS : Cursors.SizeAll;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag == Drag.None) return;
            _drag = Drag.None;
            ReleaseMouseCapture();
            LayoutEdited();
        }

        // ---------------- drawing ----------------
        FormattedText Txt(string s, double size, Brush b, Typeface tf)
        {
#pragma warning disable 618
            return new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
        }

        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void RenderCore(DrawingContext dc)
        {
            var s = _coach.Snapshot();
            double H = TotalH();
            dc.DrawRoundedRectangle(Bg, Editing ? new Pen(Amber, 2) : null, new Rect(0, 0, W, H), 8, 8);

            foreach (var sec in Layout())
            {
                switch (sec.Key)
                {
                    case "delta": DrawDelta(dc, s, sec.R); break;
                    case "speed": DrawSpeed(dc, s, sec.R); break;
                    case "pedals": DrawPedals(dc, s, sec.R); break;
                    case "coach": DrawCoach(dc, s, sec.R); break;
                }
                if (Editing)
                {
                    dc.DrawRectangle(AmberFaint, EditPen, sec.R);
                    var lbl = Txt(sec.Label + "  " + GetH(sec.Key).ToString("0") + "px", 10, Amber, Font);
                    var lp = new Point(sec.R.Left + (sec.R.Width - lbl.Width) / 2, sec.R.Top + 2);
                    dc.DrawRectangle(Bg, null, new Rect(lp.X - 3, lp.Y, lbl.Width + 6, lbl.Height));
                    dc.DrawText(lbl, lp);
                    double cx = sec.R.Left + sec.R.Width / 2;
                    dc.DrawLine(HandlePen, new Point(cx - 18, sec.R.Bottom), new Point(cx + 18, sec.R.Bottom));
                }
            }
            if (Editing)
            {
                dc.DrawLine(HandlePen, new Point(W - 2, H / 2 - 18), new Point(W - 2, H / 2 + 18));
                var hint = Txt("Drag to move. Drag bottom edges to resize, right edge for width. Ctrl+Shift+O when done.", 10, Amber, Font);
                dc.DrawRectangle(Bg, null, new Rect(8, H - 15, hint.Width + 4, 13));
                dc.DrawText(hint, new Point(10, H - 15));
            }
        }

        Func<double, double> XMap(Rect r) { return m => r.Left + (m + Behind) / (Behind + Ahead) * r.Width; }

        void DrawDelta(DrawingContext dc, OverlayState s, Rect r)
        {
            double fs = Math.Max(16, Math.Min(r.Height * 0.68, 44));
            string dTxt = double.IsNaN(s.Delta) ? "-.---" : s.Delta.ToString("+0.000;-0.000", CultureInfo.InvariantCulture);
            Brush dCol = double.IsNaN(s.Delta) ? Dim : (s.Delta > 0 ? Red : Green);
            var big = Txt(dTxt, fs, dCol, Mono);
            dc.DrawText(big, new Point(r.Left + 4, r.Top + (r.Height - big.Height) / 2 - 2));

            double bx = r.Left + big.Width + 18, bw = r.Right - bx - 4;
            if (bw < 60) return;
            double bh = Math.Max(8, Math.Min(18, r.Height * 0.38)), by = r.Top + 6, mid = bx + bw / 2;
            dc.DrawRoundedRectangle(Panel, null, new Rect(bx, by, bw, bh), 3, 3);
            if (!double.IsNaN(s.Delta))
            {
                double len = Math.Min(1, Math.Abs(s.Delta) / 1.0) * bw / 2;
                var trendCol = s.DeltaTrend > 0.002 ? Red : (s.DeltaTrend < -0.002 ? Green : Dim);
                dc.DrawRectangle(trendCol, null, s.Delta > 0 ? new Rect(mid, by + 3, len, bh - 6) : new Rect(mid - len, by + 3, len, bh - 6));
            }
            dc.DrawLine(NowPen, new Point(mid, by - 2), new Point(mid, by + bh + 2));
            if (r.Height >= 34)
            {
                dc.DrawText(Txt(s.Ref == null ? "no reference" : "vs " + s.RefLabel, 11, Dim, Font), new Point(bx, by + bh + 2));
                if (s.LastLap.Length > 0) { var ft = Txt("last " + s.LastLap, 11, Dim, Font); if (ft.Width < bw * 0.55) dc.DrawText(ft, new Point(r.Right - 4 - ft.Width, by + bh + 2)); }
            }
        }

        void DrawSpeed(DrawingContext dc, OverlayState s, Rect r)
        {
            dc.DrawRoundedRectangle(Panel, null, r, 4, 4);
            bool hasRef = s.Ref != null && s.Ref.LengthM > 0;
            if (!hasRef)
            {
                // no reference: your own speed trace on its own, plus a small note
                double Ln = s.TrackLengthM;
                if (Ln <= 0 || s.HistPct.Length < 2)
                {
                    dc.DrawText(Txt(s.Status.Length > 0 ? s.Status : "No reference", 13, Dim, Font), new Point(r.Left + 8, r.Top + r.Height / 2 - 9));
                    return;
                }
                var Xn = XMap(r);
                double lo = double.MaxValue, hi = 0;
                for (int i = 0; i < s.HistPct.Length; i++) { double m = Rel(s.HistPct[i], s.Pct, Ln); if (m >= -Behind) { lo = Math.Min(lo, s.HistV[i]); hi = Math.Max(hi, s.HistV[i]); } }
                if (hi <= 0) { lo = 0; hi = 1; }
                lo = Math.Max(0, lo - 3); hi += 3;
                double t0 = r.Top + 3, b0 = r.Bottom - 3;
                Func<double, double> Yn = v => b0 - (v - lo) / Math.Max(1, hi - lo) * (b0 - t0);
                dc.DrawGeometry(null, OwnPen, Hist(s.HistPct, s.HistV, s.Pct, Ln, Xn, Yn));
                dc.DrawLine(NowPen, new Point(Xn(0), r.Top), new Point(Xn(0), r.Bottom));
                var note = Txt("no reference yet", 10, Dim, Font);
                dc.DrawText(note, new Point(r.Right - note.Width - 6, r.Top + 3));
                var sp = Txt(string.Format(CultureInfo.InvariantCulture, "{0:0} km/h   G{1}", s.SpeedKph, GearText(s.Gear)), Math.Min(12, Math.Max(9, r.Height * 0.2)), TextB, Font);
                dc.DrawText(sp, new Point(Math.Min(Xn(0) + 6, r.Right - sp.Width - 4), r.Bottom - sp.Height - 2));
                return;
            }
            double L = s.Ref.LengthM;
            var X = XMap(r);
            double vmin = double.MaxValue, vmax = 0;
            for (double m = -Behind; m <= Ahead; m += 5) { double v = s.Ref.SpeedAt(s.Pct + m / L); vmin = Math.Min(vmin, v); vmax = Math.Max(vmax, v); }
            for (int i = 0; i < s.HistPct.Length; i++) { double m = Rel(s.HistPct[i], s.Pct, L); if (m >= -Behind) { vmin = Math.Min(vmin, s.HistV[i]); vmax = Math.Max(vmax, s.HistV[i]); } }
            vmin = Math.Max(0, vmin - 3); vmax += 3;
            double top = r.Top + 3, bot = r.Bottom - 3;
            Func<double, double> Y = v => bot - (v - vmin) / Math.Max(1, vmax - vmin) * (bot - top);

            DrawCornerMarks(dc, s, r, X, true);
            dc.DrawGeometry(RefFill, RefPen, Area(m => s.Ref.SpeedAt(s.Pct + m / L), -Behind, Ahead, 4, X, Y, bot));
            dc.DrawGeometry(null, OwnPen, Hist(s.HistPct, s.HistV, s.Pct, L, X, Y));
            dc.DrawLine(NowPen, new Point(X(0), r.Top), new Point(X(0), r.Bottom));

            string spd = string.Format(CultureInfo.InvariantCulture, "{0:0} km/h  ref {1:0}   G{2} / {3}", s.SpeedKph, s.RefSpeedKph, s.Gear, s.RefGear);
            Brush spdCol = s.SpeedKph >= s.RefSpeedKph - 1 ? Green : (s.SpeedKph < s.RefSpeedKph - 5 ? Red : TextB);
            var ft = Txt(spd, Math.Min(12, Math.Max(9, r.Height * 0.2)), spdCol, Font);
            dc.DrawText(ft, new Point(Math.Min(X(0) + 6, r.Right - ft.Width - 4), r.Bottom - ft.Height - 2));
        }

        void DrawPedals(DrawingContext dc, OverlayState s, Rect r)
        {
            dc.DrawRoundedRectangle(Panel, null, r, 4, 4);
            bool bars = r.Height >= 30;
            double gw = bars ? 46 : 70;                                            // gear block width
            var tr = new Rect(r.Left, r.Top, Math.Max(10, r.Width - (bars ? 30 : 0) - gw), r.Height);   // keep traces clear of the gear and the live bars
            DrawGears(dc, s, new Rect(tr.Right, r.Top, gw, r.Height), bars);
            bool hasRef = s.Ref != null && s.Ref.LengthM > 0;
            double L = hasRef ? s.Ref.LengthM : s.TrackLengthM;
            if (L <= 0) return;
            var X = XMap(tr);
            double top = r.Top + 3, bot = r.Bottom - 3;
            Func<double, double> P = u => bot - Math.Max(0, Math.Min(1, u)) * (bot - top);
            bool refPedals = hasRef && !s.Ref.NoPedals;     // an LMU online car's lap has speed and line only
            if (hasRef)
            {
                DrawCornerMarks(dc, s, tr, X, false);
                if (refPedals)
                {
                    dc.DrawGeometry(RefThrFill, null, Area(m => s.Ref.ThrAt(s.Pct + m / L), -Behind, Ahead, 3, X, P, bot));
                    dc.DrawGeometry(RefBrkFill, null, Area(m => s.Ref.BrakeAt(s.Pct + m / L), -Behind, Ahead, 3, X, P, bot));
                }
                else dc.DrawText(Txt("reference has no pedal data", 10, Dim, Font), new Point(tr.Left + 4, r.Top + 2));
            }
            dc.DrawGeometry(null, OwnThrPen, Hist(s.HistPct, s.HistThr, s.Pct, L, X, P));
            dc.DrawGeometry(null, OwnBrkPen, Hist(s.HistPct, s.HistBrake, s.Pct, L, X, P));
            dc.DrawGeometry(null, OwnAbsPen, Hist(s.HistPct, s.HistBrake, s.Pct, L, X, P, s.HistAbs));   // orange while ABS works
            dc.DrawLine(NowPen, new Point(X(0), r.Top), new Point(X(0), r.Bottom));

            // live pedal bars at the right edge: own (solid) vs reference (tick)
            if (bars)
            {
                double bw = 9, bx = r.Right - 2 * bw - 6;
                DrawBar(dc, new Rect(bx, top, bw, bot - top), s.Brake, refPedals ? s.RefBrake : double.NaN, s.Abs ? AbsOrange : Red);
                DrawBar(dc, new Rect(bx + bw + 3, top, bw, bot - top), s.Thr, refPedals ? s.RefThr : double.NaN, Green);
            }
        }

        static string GearText(int g) { return g < 0 ? "R" : g == 0 ? "N" : g.ToString(CultureInfo.InvariantCulture); }

        /// Your gear in big digits with the reference's gear under it: green when they match, amber when they don't.
        void DrawGears(DrawingContext dc, OverlayState s, Rect r, bool tall)
        {
            bool hasRef = s.Ref != null && s.Ref.LengthM > 0 && s.RefGear > 0;
            Brush own = !hasRef ? TextB : s.Gear == s.RefGear ? Green : Amber;
            dc.DrawRectangle(Bg, null, new Rect(r.Left + 2, r.Top + 3, r.Width - 4, r.Height - 6));
            if (tall)
            {
                double fs = Math.Max(14, Math.Min(30, r.Height * 0.5));
                var big = Txt(GearText(s.Gear), fs, own, Mono);
                var small = Txt(hasRef ? "ref " + GearText(s.RefGear) : "gear", Math.Max(9, Math.Min(12, r.Height * 0.2)), hasRef ? TextB : Dim, Font);
                double total = big.Height + small.Height - 4, y = r.Top + (r.Height - total) / 2;
                dc.DrawText(big, new Point(r.Left + (r.Width - big.Width) / 2, y));
                dc.DrawText(small, new Point(r.Left + (r.Width - small.Width) / 2, y + big.Height - 4));
            }
            else
            {
                // short section: one line, "4  ref 3"
                var g = Txt(GearText(s.Gear), Math.Max(10, r.Height * 0.6), own, Mono);
                var rf = Txt(hasRef ? "ref " + GearText(s.RefGear) : "", Math.Max(9, r.Height * 0.4), TextB, Font);
                double w = g.Width + (hasRef ? 5 + rf.Width : 0), x = r.Left + (r.Width - w) / 2;
                dc.DrawText(g, new Point(x, r.Top + (r.Height - g.Height) / 2));
                if (hasRef) dc.DrawText(rf, new Point(x + g.Width + 5, r.Top + (r.Height - rf.Height) / 2));
            }
        }

        static void DrawBar(DrawingContext dc, Rect r, double own, double refV, Brush col)
        {
            dc.DrawRectangle(Bg, null, r);
            double h = Math.Max(0, Math.Min(1, own)) * r.Height;
            dc.DrawRectangle(col, null, new Rect(r.Left, r.Bottom - h, r.Width, h));
            if (double.IsNaN(refV)) return;       // no reference pedal data
            double ry = r.Bottom - Math.Max(0, Math.Min(1, refV)) * r.Height;
            dc.DrawLine(NowPen, new Point(r.Left - 2, ry), new Point(r.Right + 2, ry));
        }

        void DrawCornerMarks(DrawingContext dc, OverlayState s, Rect r, Func<double, double> X, bool labels)
        {
            if (s.Ref == null || s.Ref.LengthM <= 0) return;
            double L = s.Ref.LengthM;
            foreach (var c in s.Corners)
            {
                double m = Rel(c.BrakePct, s.Pct, L);
                if (m < -Behind - 30 || m > Ahead + 30) continue;
                if (c.GroupSize > 1 && c.BrakeHi - c.BrakeLo > 0.5)
                {
                    double x0 = Math.Max(r.Left, X(m + c.BrakeLo)), x1 = Math.Min(r.Right, X(m + c.BrakeHi));
                    if (x1 > x0) dc.DrawRectangle(BandFill, null, new Rect(x0, r.Top + 2, x1 - x0, r.Height - 4));
                }
                if (m < -Behind || m > Ahead) continue;
                dc.DrawLine(MarkPen, new Point(X(m), r.Top + 2), new Point(X(m), r.Bottom - 2));
                if (labels) dc.DrawText(Txt(c.Label, 10, Red, Font), new Point(X(m) + 2, r.Top + 2));
            }
        }

        void DrawCoach(DrawingContext dc, OverlayState s, Rect r)
        {
            double boxH = Math.Min(34, Math.Max(24, r.Height * 0.47)), boxW = Math.Min(160, r.Width * 0.32);
            double fs = boxH * 0.53;
            if (s.BrakeNow)
            {
                dc.DrawRoundedRectangle(Red, null, new Rect(r.Left, r.Top, boxW, boxH), 5, 5);
                dc.DrawText(Txt("BRAKE " + s.NextName, fs, Brushes.White, Font), new Point(r.Left + 8, r.Top + boxH * 0.12));
            }
            else if (!double.IsNaN(s.NextDist) && s.Ref != null)
            {
                dc.DrawRoundedRectangle(Panel, null, new Rect(r.Left, r.Top, boxW, boxH), 5, 5);
                double frac = Math.Max(0, Math.Min(1, s.NextDist / 350.0));
                dc.DrawRoundedRectangle(Amber, null, new Rect(r.Left, r.Top + boxH - 4, boxW * (1 - frac), 4), 2, 2);
                dc.DrawText(Txt(s.NextName + "  " + s.NextDist.ToString("0") + " m", fs, TextB, Font), new Point(r.Left + 8, r.Top + boxH * 0.12));
            }
            var tipPos = new Point(r.Left + boxW + 10, r.Top + boxH * 0.22);
            if (s.NextTip.Length > 0 && !double.IsNaN(s.NextDist))
                dc.DrawText(Fit(Txt(s.NextTip, fs * 0.85, Amber, Font), r.Right - tipPos.X), tipPos);
            else if (s.Status.Length > 0 && s.Ref != null)
                dc.DrawText(Fit(Txt(s.Status, 13, Amber, Font), r.Right - tipPos.X), tipPos);

            double age = (DateTime.Now - s.LastVerdictAt).TotalSeconds;
            if (s.LastVerdict.Length > 0 && age < 8 && r.Height >= boxH + 18)
            {
                Brush vc = s.LastSev == CornerAnalyzer.Sev.Bad ? Red : s.LastSev == CornerAnalyzer.Sev.Warn ? Amber : Green;
                // wraps onto more lines; gets smaller only when the section is too short for it in full
                double room = r.Height - boxH - 6;
                FormattedText ft = null;
                for (double vfs = Math.Min(15, Math.Max(11, room * 0.6)); ; vfs -= 1)
                {
                    ft = Txt(s.LastVerdict, vfs, vc, Font);
                    ft.MaxTextWidth = Math.Max(10, r.Width); ft.Trimming = TextTrimming.WordEllipsis;
                    if (ft.Height <= room || vfs <= 9) { ft.MaxTextHeight = Math.Max(vfs * 1.4, room); break; }
                }
                dc.PushOpacity(age < 6 ? 1 : Math.Max(0, (8 - age) / 2));
                dc.DrawText(ft, new Point(r.Left, r.Top + boxH + 6));
                dc.Pop();
            }
        }

        static FormattedText Fit(FormattedText ft, double w)
        {
            ft.MaxTextWidth = Math.Max(10, w); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }

        /// Signed metres from `now` to `p` along the lap, in (-L/2, L/2].
        static double Rel(double p, double now, double L)
        {
            double d = p - now;
            if (d > 0.5) d -= 1; else if (d < -0.5) d += 1;
            return d * L;
        }

        static StreamGeometry Line(Func<double, double> f, double from, double to, double step, Func<double, double> X, Func<double, double> Y)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                bool first = true;
                for (double m = from; m <= to; m += step)
                {
                    var p = new Point(X(m), Y(f(m)));
                    if (first) { ctx.BeginFigure(p, false, false); first = false; } else ctx.LineTo(p, true, false);
                }
            }
            g.Freeze();
            return g;
        }

        /// Filled area under f between `from` and `to`, closed down to baseY.
        public static StreamGeometry Area(Func<double, double> f, double from, double to, double step, Func<double, double> X, Func<double, double> Y, double baseY)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(X(from), baseY), true, true);
                for (double m = from; m <= to; m += step) ctx.LineTo(new Point(X(m), Y(f(m))), true, false);
                ctx.LineTo(new Point(X(to), baseY), true, false);
            }
            g.Freeze();
            return g;
        }

        static StreamGeometry Hist(double[] pct, double[] val, double now, double L, Func<double, double> X, Func<double, double> Y)
        {
            return Hist(pct, val, now, L, X, Y, null);
        }

        /// Your recent trace; with a mask, only the samples where mask >= 0.5 (e.g. ABS active) are drawn.
        static StreamGeometry Hist(double[] pct, double[] val, double now, double L, Func<double, double> X, Func<double, double> Y, double[] mask)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                bool open = false; double lastM = double.NaN;
                for (int i = 0; i < pct.Length; i++)
                {
                    double m = Rel(pct[i], now, L);
                    if (m < -Behind || m > 0.5) { open = false; continue; }
                    if (mask != null && (i >= mask.Length || mask[i] < 0.5)) { open = false; continue; }
                    if (open && !double.IsNaN(lastM) && Math.Abs(m - lastM) > 30) open = false;
                    var p = new Point(X(m), Y(val[i]));
                    if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, false);
                    lastM = m;
                }
            }
            g.Freeze();
            return g;
        }
    }
}
