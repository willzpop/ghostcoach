// Tyre temperatures (LMU and AC): live temps for the coach overlay, and per-lap advice.
// Each lap: average inside / middle / outside surface temperature, carcass temperature and pressure per tyre
// (only while moving, not in the pit lane). From that:
//  * window: cold or overheating tyres
//  * balance: fronts hotter than rears (sliding the front) or the other way round (wheelspin, oversteer)
//  * camber: inside edge vs outside edge
//  * pressure: middle of the tread vs its edges
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GhostCoach
{
    public class TyreReport
    {
        public double[] Inner = new double[4], Middle = new double[4], Outer = new double[4], Carcass = new double[4], Press = new double[4];
        public List<string> Tips = new List<string>();
        public string Short = "";          // one line for the coach overlay
        public string LapTime = "";
    }

    public class TyreCoach
    {
        static readonly string[] Names = { "front left", "front right", "rear left", "rear right" };
        readonly Config _cfg;
        readonly object _lock = new object();
        double[] _sI = new double[4], _sM = new double[4], _sO = new double[4], _sC = new double[4], _sP = new double[4];
        int[] _nC = new int[4], _nP = new int[4];
        int _n;

        public TyreCoach(Config cfg) { _cfg = cfg; }

        /// Latest temps for the overlay (null until the sim sends tyre data): carcass if known, else the tread middle.
        public double[] Live;
        public TyreReport Last;
        public bool HasData { get { return Live != null; } }
        /// True while the tyres are clearly below their window (no driving tips then: grip is down for a reason).
        public bool IsCold { get { var l = Live; return l != null && l.Average() < Lo - 8; } }

        public double Lo { get { return _cfg.TyreWindowLo; } }
        public double Hi { get { return _cfg.TyreWindowHi; } }

        public void Process(Frame f)
        {
            if (f == null || !f.Connected) return;
            if (f.TyreM == null || f.TyreI == null || f.TyreO == null) { Live = null; return; }    // e.g. iRacing: no live tyre temps
            var live = new double[4];
            for (int w = 0; w < 4; w++) live[w] = f.TyreCarcass != null && f.TyreCarcass[w] > 0 ? f.TyreCarcass[w] : f.TyreM[w];
            Live = live;
            if (!f.OnTrack || f.OnPitRoad || f.Speed < 15) return;
            lock (_lock)
            {
                for (int w = 0; w < 4; w++)
                {
                    _sI[w] += f.TyreI[w]; _sM[w] += f.TyreM[w]; _sO[w] += f.TyreO[w];
                    if (f.TyreCarcass != null && f.TyreCarcass[w] > 0) { _sC[w] += f.TyreCarcass[w]; _nC[w]++; }
                    if (f.TyrePress != null && f.TyrePress[w] > 0) { _sP[w] += f.TyrePress[w]; _nP[w]++; }
                }
                _n++;
            }
        }

        /// Closes the lap: builds the report (null if there was no tyre data) and starts a new one.
        public TyreReport EndLap(double lapTime)
        {
            TyreReport r = null;
            lock (_lock)
            {
                if (_n > 200)
                {
                    r = new TyreReport { LapTime = GhostInstaller.FormatLapTime(lapTime) };
                    for (int w = 0; w < 4; w++)
                    {
                        r.Inner[w] = _sI[w] / _n; r.Middle[w] = _sM[w] / _n; r.Outer[w] = _sO[w] / _n;
                        r.Carcass[w] = _nC[w] > 0 ? _sC[w] / _nC[w] : (r.Inner[w] + r.Middle[w] + r.Outer[w]) / 3;
                        r.Press[w] = _nP[w] > 0 ? _sP[w] / _nP[w] : double.NaN;
                    }
                    Advise(r);
                }
                _sI = new double[4]; _sM = new double[4]; _sO = new double[4]; _sC = new double[4]; _sP = new double[4];
                _nC = new int[4]; _nP = new int[4]; _n = 0;
            }
            if (r != null) Last = r;
            return r;
        }

        static string D(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }

        void Advise(TyreReport r)
        {
            var ic = CultureInfo.InvariantCulture;
            double front = (r.Carcass[0] + r.Carcass[1]) / 2, rear = (r.Carcass[2] + r.Carcass[3]) / 2, all = (front + rear) / 2;
            string window = "the window is about " + D(Lo) + " to " + D(Hi) + " °C";
            var shortParts = new List<string>();

            // window
            for (int w = 0; w < 4; w++)
            {
                if (r.Carcass[w] < Lo - 5 && all >= Lo - 5) r.Tips.Add("The " + Names[w] + " tyre is cold (" + D(r.Carcass[w]) + " °C, " + window + "). It has less grip than the others, so be careful leaning on that corner of the car.");
                if (r.Carcass[w] > Hi + 5 && all <= Hi + 5) r.Tips.Add("The " + Names[w] + " tyre is overheating (" + D(r.Carcass[w]) + " °C, " + window + "). That corner of the car is sliding the most.");
            }
            if (all < Lo - 5) { r.Tips.Add("Your tyres are cold: about " + D(all) + " °C on average (" + window + "). Expect less grip, especially under braking. Build up the pace over a lap or two to bring them in."); shortParts.Add("tyres cold"); }
            else if (all > Hi + 5) { r.Tips.Add("Your tyres are running hot: about " + D(all) + " °C on average (" + window + "). That usually means sliding. Smoother steering and less wheelspin will cool them, or lower the pressures a little."); shortParts.Add("tyres hot"); }

            // balance between the axles
            double bal = front - rear;
            if (bal > 8) { r.Tips.Add("The front tyres run " + D(bal) + " °C hotter than the rears: the fronts are sliding (understeer). Turn in more gently and let the car rotate before adding more steering."); shortParts.Add("fronts hot: turn in gently"); }
            else if (bal < -8) { r.Tips.Add("The rear tyres run " + D(-bal) + " °C hotter than the fronts: wheelspin or oversteer. Feed the throttle in more gradually on corner exit."); shortParts.Add("rears hot: smoother throttle"); }

            // camber (inside vs outside edge), per axle
            for (int ax = 0; ax < 2; ax++)
            {
                int a = ax * 2, b = a + 1;
                string axle = ax == 0 ? "front" : "rear";
                double spread = ((r.Inner[a] - r.Outer[a]) + (r.Inner[b] - r.Outer[b])) / 2;
                if (spread > 12) r.Tips.Add(string.Format(ic, "On the {0} tyres the inside edge is {1:0} °C hotter than the outside. That's a lot of negative camber: the setup could take a little camber out.", axle, spread));
                else if (spread < -2) r.Tips.Add(string.Format(ic, "On the {0} tyres the outside edge is hotter than the inside ({1:0} °C). The tyre is rolling onto its shoulder: a little more negative camber would help.", axle, -spread));
            }

            // pressure (middle vs edges), per axle
            for (int ax = 0; ax < 2; ax++)
            {
                int a = ax * 2, b = a + 1;
                string axle = ax == 0 ? "front" : "rear";
                double mid = (r.Middle[a] + r.Middle[b]) / 2, edges = (r.Inner[a] + r.Outer[a] + r.Inner[b] + r.Outer[b]) / 4;
                double p = (r.Press[a] + r.Press[b]) / 2;
                string ps = double.IsNaN(p) ? "" : string.Format(ic, " (now about {0:0} kPa)", p);
                if (mid - edges > 4) r.Tips.Add(string.Format(ic, "The middle of the {0} tyres is {1:0} °C hotter than the edges: the pressure is probably a bit high{2}.", axle, mid - edges, ps));
                else if (edges - mid > 4) r.Tips.Add(string.Format(ic, "The middle of the {0} tyres is {1:0} °C cooler than the edges: the pressure is probably a bit low{2}.", axle, edges - mid, ps));
            }

            if (r.Tips.Count == 0) r.Tips.Add("Tyre temperatures look good: in the window, balanced front to rear, and even across the tread.");
            r.Short = "Tyres " + D(front) + " / " + D(rear) + " °C front / rear" + (shortParts.Count > 0 ? ": " + shortParts[0] : "");
        }

        /// Text for the Coach page.
        public string Report()
        {
            var r = Last;
            if (r == null) return "";
            var ic = CultureInfo.InvariantCulture;
            var lines = new List<string> { "", "Tyres (last lap " + r.LapTime + ", window about " + D(Lo) + " to " + D(Hi) + " °C):" };
            for (int w = 0; w < 4; w++)
                lines.Add(string.Format(ic, "  {0}: {1:0} °C (inside {2:0}, middle {3:0}, outside {4:0}){5}", Names[w], r.Carcass[w], r.Inner[w], r.Middle[w], r.Outer[w],
                    double.IsNaN(r.Press[w]) ? "" : string.Format(ic, ", {0:0} kPa", r.Press[w])));
            foreach (var t in r.Tips) lines.Add("   • " + t);
            return string.Join(Environment.NewLine, lines);
        }
    }
}
