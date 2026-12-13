// Small fuel overlay: what to add at your stop (or spare fuel), fuel per lap, laps of fuel, laps to go.
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    public class FuelOverlayView : FrameworkElement, IOverlayView
    {
        readonly FuelCalc _fuel;
        public bool Editing { get; set; }
        public event Action LayoutEdited = delegate { };
        const double W = 300, H = 112;

        static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Bg = F(205, 14, 17, 22), TextB = F(255, 232, 236, 240), Dim = F(255, 140, 150, 162);
        static readonly Brush Green = F(255, 60, 214, 120), Amber = F(255, 245, 176, 65), Red = F(255, 240, 80, 76);
        static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public FuelOverlayView(FuelCalc fuel) { _fuel = fuel; }

        protected override Size MeasureOverride(Size s) { return new Size(W, H + (Editing ? 16 : 0)); }

        FormattedText T(string s, double size, Brush b, Typeface tf)
        {
#pragma warning disable 618
            var ft = new FormattedText(s ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, b);
#pragma warning restore 618
            ft.MaxTextWidth = W - 20; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis;
            return ft;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void RenderCore(DrawingContext dc)
        {
            var s = _fuel.State;
            var ic = CultureInfo.InvariantCulture;
            dc.DrawRoundedRectangle(Bg, Editing ? new Pen(Amber, 2) : null, new Rect(0, 0, W, H), 10, 10);
            if (!s.HasData)
            {
                dc.DrawText(T("FUEL", 12, Dim, Bold), new Point(12, 8));
                dc.DrawText(T("Drive a green-flag lap to measure use", 13, TextB, Semi), new Point(12, 40));
            }
            else
            {
                string big; Brush col;
                if (s.IsRace && !double.IsNaN(s.FuelNeeded))
                {
                    if (s.ToAdd > 0.05) { big = string.Format(ic, "ADD {0:0.0} L", s.ToAdd); col = s.MustPitThisLap ? Red : Amber; }
                    else { big = string.Format(ic, "+{0:0.0} L spare", s.Spare); col = Green; }
                }
                else { big = string.Format(ic, "{0:0.0} laps of fuel", s.LapsOfFuel); col = TextB; }
                dc.DrawText(T("FUEL", 12, Dim, Bold), new Point(12, 6));
                dc.DrawText(T(big, 26, col, Bold), new Point(12, 20));
                string l1 = string.Format(ic, "{0:0.00} L per lap   {1:0.0} L now   {2:0.0} laps left", s.PerLapNow, s.FuelNow, s.LapsOfFuel);
                dc.DrawText(T(l1, 12, TextB, Semi), new Point(12, 58));
                string l2 = !double.IsNaN(s.LapsToGo) ? string.Format(ic, "{0:0.0} laps to go{1}", s.LapsToGo, s.ExtraLapPossible ? ", extra lap possible" : "")
                                                      : "";
                if (s.MustPitThisLap) l2 = "BOX THIS LAP" + (l2.Length > 0 ? "   " + l2 : "");
                dc.DrawText(T(l2, 12, s.ExtraLapPossible || s.MustPitThisLap ? Amber : Dim, Semi), new Point(12, 80));
            }
            if (Editing) dc.DrawText(T("Fuel overlay. Drag to move.", 10, Amber, Semi), new Point(6, H + 2));
        }
    }
}
