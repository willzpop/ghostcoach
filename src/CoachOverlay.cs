// Coach overlay: one big glanceable instruction ("BRAKE 120 m" → "THROTTLE 45 m"), the previous corner's
// feedback in small text, and a "pseudo driver" showing the reference group's steering/pedals at this spot.
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    public class CoachOverlayView : FrameworkElement, IOverlayView
    {
        readonly Coach _coach;
        readonly Config _cfg;
        public bool Editing { get; set; }
        public event Action LayoutEdited = delegate { };

        enum Drag { None, Width, Height }
        Drag _drag;
        Point _start;
        double _startW, _startH;

        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface FontSemi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface Num = new Typeface(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed);
        static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Bg = F(205, 14, 17, 22), Panel = F(130, 40, 46, 56);
        static readonly Brush TextB = F(255, 232, 236, 240), Dim = F(255, 140, 150, 162);
        static readonly Brush Red = F(255, 240, 80, 76), Amber = F(255, 245, 176, 65), Green = F(255, 60, 214, 120), AbsOrange = F(255, 255, 165, 40);
        static readonly Brush RedSoft = F(90, 240, 80, 76), GreenSoft = F(70, 60, 214, 120), GhostSoft = F(90, 190, 198, 210);
        static readonly Pen EditPen = new Pen(Amber, 2), HandlePen = new Pen(Amber, 3);

        public CoachOverlayView(Coach coach, Config cfg) { _coach = coach; _cfg = cfg; }

        public Reminders Reminders;              // pit limiter, pit entry, ABS/TC banners
        public TyreCoach Tyres;                  // LMU / AC tyre temperatures (small block top right)
        public bool CoachingEnabled = true;      // false = only reminders (e.g. coaching switched off for races)

        double W { get { return Math.Max(220, _cfg.CoachW); } }
        double H { get { return Math.Max(90, _cfg.CoachBoxH); } }
        protected override Size MeasureOverride(Size available) { return new Size(W, H + (Editing ? 16 : 0)); }

        FormattedText Txt(string s, double size, Brush b, Typeface tf, double maxW)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, Math.Max(6, size), b);
#pragma warning restore 618
            ft.MaxTextWidth = Math.Max(10, maxW); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }

        // ---------------- edit mode ----------------
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var p = e.GetPosition(this);
            _start = p; _startW = _cfg.CoachW; _startH = _cfg.CoachBoxH;
            if (p.X >= W - 8) { _drag = Drag.Width; CaptureMouse(); return; }
            if (Math.Abs(p.Y - H) <= 6) { _drag = Drag.Height; CaptureMouse(); return; }
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Editing) return;
            var p = e.GetPosition(this);
            if (_drag == Drag.Width) { _cfg.CoachW = Math.Max(220, Math.Min(1400, _startW + p.X - _start.X)); InvalidateMeasure(); InvalidateVisual(); return; }
            if (_drag == Drag.Height) { _cfg.CoachBoxH = Math.Max(90, Math.Min(700, _startH + p.Y - _start.Y)); InvalidateMeasure(); InvalidateVisual(); return; }
            Cursor = p.X >= W - 8 ? Cursors.SizeWE : Math.Abs(p.Y - H) <= 6 ? Cursors.SizeNS : Cursors.SizeAll;
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag == Drag.None) return;
            _drag = Drag.None; ReleaseMouseCapture(); LayoutEdited();
        }

        // ---------------- drawing ----------------
        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void RenderCore(DrawingContext dc)
        {
            var s = _coach.Snapshot();
            double w = W, h = H, pad = 10;
            dc.DrawRoundedRectangle(Bg, Editing ? EditPen : null, new Rect(0, 0, w, h), 10, 10);

            // reminders (pit limiter, pit entry, ABS/TC) take the top of the box; urgent ones take all of it
            var rem = Reminders != null ? Reminders.Active : null;
            double top = pad;
            if (rem != null && rem.Count > 0)
            {
                bool urgent = rem.Any(r => r.Level >= 2);
                double bh = !CoachingEnabled || urgent ? h - 2 * pad : Math.Max(26, h * 0.26);
                var main = rem.OrderByDescending(r => r.Level).First();
                Brush bb = main.Level >= 2 ? Red : main.Level == 1 ? Amber : Panel;
                bool blink = main.Level >= 2 && DateTime.Now.Millisecond < 500;
                dc.DrawRoundedRectangle(blink ? RedSoft : bb, null, new Rect(pad, pad, w - 2 * pad, bh), 8, 8);
                var ft = Txt(main.Text, Math.Min(bh * 0.5, 40), main.Level >= 1 ? Brushes.Black : TextB, Font, w - 2 * pad - 16);
                dc.DrawText(ft, new Point(pad + 10, pad + (bh - ft.Height) / 2));
                if (rem.Count > 1 && bh > 40)
                    dc.DrawText(Txt("+ " + string.Join(", ", rem.Where(r => r != main).Select(r => r.Text)), 11, Brushes.Black, FontSemi, w - 2 * pad - 16), new Point(pad + 10, pad + bh - 16));
                if (!CoachingEnabled || urgent) return;
                top = pad + bh + 6;
            }
            if (!CoachingEnabled) return;

            double verdictH = Math.Max(16, h * 0.13);
            double pseudoH = _cfg.ShowPseudoDriver ? Math.Max(34, h * 0.27) : 0;
            double bigH = h - top - pad - verdictH - pseudoH - (pseudoH > 0 ? 6 : 0) - 4;
            if (top > pad) pseudoH = Math.Min(pseudoH, Math.Max(0, bigH * 0.6));
            if (pseudoH < 28) pseudoH = 0;          // not enough room: skip the pseudo driver rather than draw it squashed

            // corner feedback is shown in full: it wraps onto more lines, taking the pseudo driver's room first,
            // then some of the countdown's; only if the box is still too small does the text get smaller
            FormattedText vft = null;
            double age = (DateTime.Now - s.LastVerdictAt).TotalSeconds;
            if (s.LastVerdict.Length > 0 && age <= 12)
            {
                double avail = h - top - pad - 4, minBig = Math.Max(36, avail * 0.42);
                for (double fs = Math.Max(12, verdictH * 0.78); ; fs -= 1)
                {
                    vft = Wrapped(s.LastVerdict, fs, VerdictBrush(s), w - 2 * pad);
                    double need = Math.Max(verdictH, vft.Height + 2);
                    if (avail - need - pseudoH - (pseudoH > 0 ? 6 : 0) < minBig) pseudoH = 0;
                    if (avail - need - pseudoH - (pseudoH > 0 ? 6 : 0) >= minBig || fs <= 10)
                    {
                        verdictH = Math.Max(verdictH, Math.Min(need, avail - minBig));    // never less than the one line it had
                        vft.MaxTextHeight = Math.Max(fs * 1.4, verdictH);
                        break;
                    }
                }
            }
            bigH = h - top - pad - verdictH - pseudoH - (pseudoH > 0 ? 6 : 0) - 4;
            var big = new Rect(pad, top, w - 2 * pad, bigH);

            // tyre temperatures (LMU, AC): small 2x2 block in the top right corner
            var tl = Tyres != null ? Tyres.Live : null;
            if (tl != null && bigH >= 40 && w >= 260)
            {
                double tw = Math.Min(92, w * 0.24), th = Math.Min(bigH, 64);
                var tr = new Rect(w - pad - tw, top, tw, th);
                DrawTyres(dc, tl, tr);
                big = new Rect(pad, top, Math.Max(40, w - 2 * pad - tw - 8), bigH);
            }

            DrawInstruction(dc, s, big);
            if (pseudoH > 0) DrawPseudoDriver(dc, s, new Rect(pad, top + bigH + 6, w - 2 * pad, pseudoH));
            var vr = new Rect(pad, h - pad - verdictH, w - 2 * pad, verdictH);
            DrawVerdict(dc, s, vft, vr);
            // after a lap, the tyre summary shows in the feedback line when there's no corner feedback
            var lastTyres = Tyres != null ? Tyres.Last : null;
            if (lastTyres != null && (s.LastVerdict.Length == 0 || (DateTime.Now - s.LastVerdictAt).TotalSeconds > 12) && lastTyres.Short.Length > 0)
                dc.DrawText(Txt(lastTyres.Short, vr.Height * 0.72, Dim, FontSemi, vr.Width), new Point(vr.Left, vr.Top));

            if (Editing)
            {
                dc.DrawLine(HandlePen, new Point(w / 2 - 20, h), new Point(w / 2 + 20, h));
                dc.DrawLine(HandlePen, new Point(w - 2, h / 2 - 18), new Point(w - 2, h / 2 + 18));
                dc.DrawText(Txt("Coach overlay. Drag to move, drag bottom or right edge to resize.", 10, Amber, FontSemi, w), new Point(6, h + 2));
            }
        }

        void DrawInstruction(DrawingContext dc, OverlayState s, Rect r)
        {
            if (s.Ref == null)
            {
                dc.DrawText(Txt(s.Status.Length > 0 ? s.Status : "No reference loaded", Math.Min(16, r.Height * 0.2), Dim, FontSemi, r.Width), new Point(r.Left, r.Top + r.Height * 0.35));
                return;
            }
            bool tipOn = s.NextTip.Length > 0 && s.Phase != "THROTTLE" && s.Phase.Length > 0;
            bool refOn = s.NextRef.Length > 0 && s.Phase.Length > 0 && _cfg.ShowRefPoints;
            bool hasTip = tipOn || refOn;
            double mainH = hasTip ? r.Height * 0.74 : r.Height;
            if (s.Phase.Length == 0)
            {
                string idle = !double.IsNaN(s.NextDist) ? s.NextName + " ahead" : "—";
                dc.DrawText(Txt(idle, mainH * 0.32, Dim, Font, r.Width), new Point(r.Left, r.Top + mainH * 0.3));
                return;
            }

            Brush col = s.Phase == "THROTTLE" ? Green : (s.PhaseDist < 40 ? Red : Amber);
            Brush soft = s.Phase == "THROTTLE" ? GreenSoft : RedSoft;
            // progress bar fills as you approach the point
            double barH = Math.Max(5, mainH * 0.07);
            dc.DrawRoundedRectangle(Panel, null, new Rect(r.Left, r.Top + mainH - barH, r.Width, barH), 3, 3);
            dc.DrawRoundedRectangle(col, null, new Rect(r.Left, r.Top + mainH - barH, r.Width * Math.Max(0, Math.Min(1, s.PhaseFrac)), barH), 3, 3);

            // big "BRAKE" word + corner, big distance on the right
            bool now = s.Phase != "THROTTLE" && s.PhaseDist < 8;
            string word = now ? s.Phase + "!" : s.Phase;
            if (now) dc.DrawRoundedRectangle(soft, null, new Rect(r.Left - 4, r.Top - 2, r.Width + 8, mainH - barH), 8, 8);
            var wordFt = Txt(word, mainH * 0.42, col, Font, r.Width * 0.62);
            dc.DrawText(wordFt, new Point(r.Left, r.Top + (mainH - barH - wordFt.Height) / 2 - mainH * 0.08));
            dc.DrawText(Txt(s.PhaseCorner, mainH * 0.24, TextB, Font, r.Width * 0.3), new Point(r.Left + wordFt.Width + 10, r.Top + (mainH - barH - wordFt.Height) / 2 + wordFt.Height * 0.32));

            string dist = now ? "" : Math.Max(0, s.PhaseDist).ToString("0");
            if (dist.Length > 0)
            {
                var distFt = Txt(dist, mainH * 0.68, TextB, Num, r.Width * 0.45);
                var unitFt = Txt("m", mainH * 0.2, Dim, FontSemi, 40);
                double x = r.Right - distFt.Width - unitFt.Width - 4;
                double y = r.Top + (mainH - barH - distFt.Height) / 2;
                dc.DrawText(distFt, new Point(x, y));
                dc.DrawText(unitFt, new Point(x + distFt.Width + 3, y + distFt.Height - unitFt.Height - mainH * 0.08));
            }
            if (hasTip)
            {
                // reference point on the left (grey), your habit to fix on the right (amber)
                double fs = Math.Max(11, (r.Height - mainH) * 0.6);
                double rx = r.Left;
                if (refOn)
                {
                    var rf = Txt(s.NextRef, fs, TextB, FontSemi, tipOn ? r.Width * 0.55 : r.Width);
                    dc.DrawText(rf, new Point(rx, r.Top + mainH + 2));
                    rx += rf.Width + 16;
                }
                if (tipOn)
                {
                    var tf = Txt(s.NextTip, fs, Amber, FontSemi, Math.Max(20, r.Right - rx));
                    dc.DrawText(tf, new Point(refOn ? r.Right - tf.Width : rx, r.Top + mainH + 2));
                }
            }
        }

        /// Ghost hands: the reference group's wheel angle and pedals (shaded) under yours (solid).
        void DrawPseudoDriver(DrawingContext dc, OverlayState s, Rect r)
        {
            if (r.Height < 24 || r.Width < 120) return;
            dc.DrawRoundedRectangle(Panel, null, r, 6, 6);
            if (s.Ref == null) return;
            double rad = r.Height * 0.4, cx = r.Left + 8 + rad, cy = r.Top + r.Height / 2;
            var rim = new Pen(Dim, Math.Max(2, rad * 0.16));
            dc.DrawEllipse(null, rim, new Point(cx, cy), rad, rad);
            bool refInputs = !s.Ref.NoPedals;     // an LMU online car's lap has no inputs to show
            if (refInputs) DrawSpoke(dc, cx, cy, rad, s.RefSteer, new Pen(GhostSoft, rad * 0.5));
            DrawSpoke(dc, cx, cy, rad, s.Steer, new Pen(TextB, Math.Max(2.5, rad * 0.16)));

            double x = cx + rad + 14, pw = Math.Max(10, r.Height * 0.32), ph = r.Height - 10, py = r.Top + 5;
            DrawPedal(dc, new Rect(x, py, pw, ph), s.Brake, refInputs ? s.RefBrake : 0, s.Abs ? AbsOrange : Red, RedSoft);
            DrawPedal(dc, new Rect(x + pw + 6, py, pw, ph), s.Thr, refInputs ? s.RefThr : 0, Green, GreenSoft);

            double tx = x + 2 * pw + 18;
            double fs = Math.Max(10, r.Height * 0.3);
            string g = "G" + s.Gear + (s.RefGear != s.Gear && s.RefGear > 0 ? "  (ref " + s.RefGear + ")" : "");
            dc.DrawText(Txt(g, fs, s.RefGear != s.Gear && s.RefGear > 0 ? Amber : TextB, FontSemi, r.Right - tx), new Point(tx, r.Top + r.Height * 0.08));
            double dv = s.SpeedKph - s.RefSpeedKph;
            string sp = string.Format(CultureInfo.InvariantCulture, "{0:0} km/h  {1:+0;-0;±0}", s.SpeedKph, dv);
            dc.DrawText(Txt(sp, fs * 0.9, dv < -3 ? Red : dv > 1 ? Green : Dim, FontSemi, r.Right - tx), new Point(tx, r.Top + r.Height * 0.52));
        }

        static void DrawSpoke(DrawingContext dc, double cx, double cy, double rad, double steerRad, Pen pen)
        {
            // positive SteeringWheelAngle = turning left (counter-clockwise on screen)
            double a = -Math.PI / 2 - steerRad;
            dc.DrawLine(pen, new Point(cx, cy), new Point(cx + Math.Cos(a) * rad, cy + Math.Sin(a) * rad));
        }

        static void DrawPedal(DrawingContext dc, Rect r, double own, double refV, Brush solid, Brush soft)
        {
            dc.DrawRectangle(Bg, null, r);
            double rh = Math.Max(0, Math.Min(1, refV)) * r.Height;
            dc.DrawRectangle(soft, null, new Rect(r.Left - 2, r.Bottom - rh, r.Width + 4, rh));      // reference: shaded, wider
            double oh = Math.Max(0, Math.Min(1, own)) * r.Height;
            dc.DrawRectangle(solid, null, new Rect(r.Left + r.Width * 0.25, r.Bottom - oh, r.Width * 0.5, oh));   // you: solid core
        }

        /// Four tyres as small tiles: blue = cold, green = in the window, amber/red = hot.
        void DrawTyres(DrawingContext dc, double[] t, Rect r)
        {
            dc.DrawRoundedRectangle(Panel, null, r, 6, 6);
            double gap = 3, cw = (r.Width - 3 * gap) / 2, ch = (r.Height - 3 * gap) / 2;
            double lo = Tyres.Lo, hi = Tyres.Hi;
            for (int i = 0; i < 4; i++)
            {
                double v = t[i];
                Brush b = v < lo - 5 ? F(255, 70, 140, 240) : v < lo ? F(255, 90, 190, 220) : v <= hi ? Green : v <= hi + 8 ? Amber : Red;
                var cell = new Rect(r.Left + gap + (i % 2) * (cw + gap), r.Top + gap + (i / 2) * (ch + gap), cw, ch);
                dc.DrawRoundedRectangle(b, null, cell, 4, 4);
                var ft = Txt(v.ToString("0", CultureInfo.InvariantCulture), Math.Min(ch * 0.62, 16), Brushes.Black, Font, cw);
                dc.DrawText(ft, new Point(cell.Left + (cw - ft.Width) / 2, cell.Top + (ch - ft.Height) / 2));
            }
        }

        Brush VerdictBrush(OverlayState s) { return s.LastSev == CornerAnalyzer.Sev.Bad ? Red : s.LastSev == CornerAnalyzer.Sev.Warn ? Amber : Green; }

        /// Text that wraps onto as many lines as it needs (the last line gets "..." only if the height is capped).
        FormattedText Wrapped(string s, double size, Brush b, double maxW)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FontSemi, Math.Max(6, size), b);
#pragma warning restore 618
            ft.MaxTextWidth = Math.Max(10, maxW); ft.Trimming = TextTrimming.WordEllipsis;
            return ft;
        }

        void DrawVerdict(DrawingContext dc, OverlayState s, FormattedText ft, Rect r)
        {
            if (ft == null) return;
            double age = (DateTime.Now - s.LastVerdictAt).TotalSeconds;
            dc.PushOpacity(age < 9 ? 0.95 : Math.Max(0, (12 - age) / 3));
            dc.DrawText(ft, new Point(r.Left, r.Top));
            dc.Pop();
        }
    }
}
