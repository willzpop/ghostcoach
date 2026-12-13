// A lap resampled onto a fixed lap-distance grid, built from live samples or a Garage 61 CSV.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GhostCoach
{
    public struct Sample
    {
        public double Pct;      // 0..1 lap distance
        public double T;        // lap time so far (s), NaN if unknown
        public double V;        // m/s
        public double Brake;    // 0..1
        public double Thr;      // 0..1
        public double Steer;    // rad
        public int Gear;
        public double Lat, Lon; // NaN when unknown (live iRacing telemetry has no position)
        public double Abs;      // 1 while ABS is active
    }

    public class LapTrace
    {
        public const int N = 2000;

        public double[] T = new double[N + 1];
        public double[] V = new double[N + 1];
        public double[] Brake = new double[N + 1];
        public double[] Thr = new double[N + 1];
        public double[] Steer = new double[N + 1];
        public int[] Gear = new int[N + 1];
        public double[] Abs = new double[N + 1];   // 1 = ABS active (0.5 in a consensus = half the group)
        public double[] Lat, Lon;       // track position per bin (null when unknown)
        public bool HasPos { get { return Lat != null; } }
        public int CoveredTo = N;       // last bin with data (for partial laps)

        public double LengthM;
        public double LapTime;
        public string Label = "";
        public string Source = "";      // "garage61", "own", "file"
        public string Id = "";
        /// The source had no driver inputs (an online car in LMU): Brake/Thr (and usually Steer, Gear) are all zero.
        /// The coach then uses only speed and the line for this lap.
        public bool NoPedals;

        public double MetersPerBin { get { return LengthM / N; } }
        public int BinsFor(double meters) { return Math.Max(1, (int)Math.Round(meters / Math.Max(0.1, MetersPerBin))); }
        public double PctToM(double pct) { return pct * LengthM; }

        static double Lerp(double[] a, double pct)
        {
            double x = Math.Max(0, Math.Min(1, pct)) * N;
            int i = (int)x;
            if (i >= N) return a[N];
            double f = x - i;
            return a[i] + (a[i + 1] - a[i]) * f;
        }
        public double TimeAt(double pct) { return Lerp(T, pct); }
        public double SpeedAt(double pct) { return Lerp(V, Wrap(pct)); }
        public double BrakeAt(double pct) { return Lerp(Brake, Wrap(pct)); }
        public double ThrAt(double pct) { return Lerp(Thr, Wrap(pct)); }
        public double SteerAt(double pct) { return Lerp(Steer, Wrap(pct)); }
        public bool AbsAt(double pct) { return Abs[Math.Max(0, Math.Min(N, (int)Math.Round(Wrap(pct) * N)))] >= 0.5; }
        public int GearAt(double pct) { return Gear[Math.Max(0, Math.Min(N, (int)Math.Round(Wrap(pct) * N)))]; }
        static double Wrap(double p) { p = p % 1.0; return p < 0 ? p + 1 : p; }

        /// Builds a trace from samples (sorted or not). Partial laps fill bins up to the max pct.
        public static LapTrace FromSamples(IList<Sample> input, double lengthM, bool partial)
        {
            var tr = new LapTrace();
            tr.LengthM = lengthM;
            var s = input.Where(x => x.Pct >= 0 && x.Pct <= 1.0001).OrderBy(x => x.Pct).ToList();
            if (s.Count < 2) { tr.CoveredTo = -1; return tr; }

            int lastBin = partial ? Math.Min(N, (int)Math.Floor(s[s.Count - 1].Pct * N)) : N;
            tr.CoveredTo = lastBin;
            int j = 0;
            bool haveTime = s.All(x => !double.IsNaN(x.T));
            bool havePos = s.Count(x => !double.IsNaN(x.Lat) && x.Lat != 0) > s.Count * 0.9;
            if (havePos) { tr.Lat = new double[N + 1]; tr.Lon = new double[N + 1]; s = s.Where(x => !double.IsNaN(x.Lat) && x.Lat != 0).ToList(); }
            for (int b = 0; b <= N; b++)
            {
                double p = (double)b / N;
                while (j < s.Count - 2 && s[j + 1].Pct < p) j++;
                var a = s[j]; var c = s[j + 1];
                double span = c.Pct - a.Pct;
                double f = span <= 1e-9 ? 0 : (p - a.Pct) / span;
                f = Math.Max(0, Math.Min(1, f));
                if (b > lastBin) f = 1;
                tr.V[b] = a.V + (c.V - a.V) * f;
                tr.Brake[b] = a.Brake + (c.Brake - a.Brake) * f;
                tr.Thr[b] = a.Thr + (c.Thr - a.Thr) * f;
                tr.Steer[b] = a.Steer + (c.Steer - a.Steer) * f;
                tr.Gear[b] = f < 0.5 ? a.Gear : c.Gear;
                tr.Abs[b] = f < 0.5 ? a.Abs : c.Abs;
                if (haveTime) tr.T[b] = a.T + (c.T - a.T) * f;
                if (havePos) { tr.Lat[b] = a.Lat + (c.Lat - a.Lat) * f; tr.Lon[b] = a.Lon + (c.Lon - a.Lon) * f; }
            }
            if (!haveTime) tr.IntegrateTime();
            else if (!partial) tr.T[0] = 0;
            tr.LapTime = tr.T[Math.Max(0, lastBin)];
            return tr;
        }

        public bool TimeFromSpeed;      // T[] was derived from speed × assumed length (no timing in source)

        /// Corrects the track length; times derived from speed scale with it, recorded times don't.
        public void SetLength(double newLen)
        {
            if (newLen <= 0 || LengthM <= 0 || Math.Abs(newLen / LengthM - 1) < 1e-4) { if (LengthM <= 0) LengthM = newLen; return; }
            double k = newLen / LengthM;
            LengthM = newLen;
            if (TimeFromSpeed) { for (int b = 0; b <= N; b++) T[b] *= k; LapTime *= k; }
        }

        /// Recomputes T[] from speed (used when the source has no usable timing).
        public void IntegrateTime()
        {
            TimeFromSpeed = true;
            T[0] = 0;
            double ds = MetersPerBin;
            for (int b = 1; b <= N; b++)
            {
                double v = Math.Max(3.0, 0.5 * (V[b] + V[b - 1]));
                T[b] = T[b - 1] + ds / v;
            }
            LapTime = T[N];
        }

        /// Per-point median of several laps: a "typical fast lap" that isn't any one driver's quirks.
        public static LapTrace Consensus(IList<LapTrace> laps)
        {
            var c = new LapTrace();
            c.LengthM = laps.Average(l => l.LengthM);
            int k = laps.Count;
            var buf = new double[k];
            Func<Func<LapTrace, double>, double> med = get =>
            {
                for (int i = 0; i < k; i++) buf[i] = get(laps[i]);
                Array.Sort(buf);
                return k % 2 == 1 ? buf[k / 2] : 0.5 * (buf[k / 2 - 1] + buf[k / 2]);
            };
            // laps without driver inputs only count for speed (and the line); with none left the consensus has no pedals either
            var ped = laps.Where(l => !l.NoPedals).ToList();
            c.NoPedals = ped.Count == 0;
            int kp = ped.Count;
            var pbuf = new double[Math.Max(1, kp)];
            Func<Func<LapTrace, double>, double> pmed = get =>
            {
                if (kp == 0) return 0;
                for (int i = 0; i < kp; i++) pbuf[i] = get(ped[i]);
                Array.Sort(pbuf, 0, kp);
                return kp % 2 == 1 ? pbuf[kp / 2] : 0.5 * (pbuf[kp / 2 - 1] + pbuf[kp / 2]);
            };
            for (int b = 0; b <= N; b++)
            {
                int bb = b;
                c.V[b] = med(l => l.V[bb]);
                c.Brake[b] = pmed(l => l.Brake[bb]);
                c.Thr[b] = pmed(l => l.Thr[bb]);
                c.Steer[b] = pmed(l => l.Steer[bb]);
                c.Gear[b] = (int)Math.Round(pmed(l => l.Gear[bb]));
                c.Abs[b] = kp == 0 ? 0 : ped.Average(l => l.Abs[bb]);
            }
            var withPos = laps.Where(l => l.HasPos).ToList();
            if (withPos.Count > 0)
            {
                c.Lat = new double[N + 1]; c.Lon = new double[N + 1];
                for (int b = 0; b <= N; b++)
                {
                    c.Lat[b] = withPos.Average(l => l.Lat[b]);
                    c.Lon[b] = withPos.Average(l => l.Lon[b]);
                }
            }
            c.IntegrateTime();
            return c;
        }

        /// Smoothed copy of an array (moving average, radius r bins).
        /// Track position projected to metres (x east, y north) around the lap's centre.
        public bool PosXY(int bin, out double x, out double y)
        {
            x = y = 0;
            if (!HasPos) return false;
            double lat0 = Lat[N / 2], lon0 = Lon[N / 2];
            x = (Lon[bin] - lon0) * Math.Cos(lat0 * Math.PI / 180) * 111320.0;
            y = (Lat[bin] - lat0) * 110540.0;
            return true;
        }

        public static double[] Smooth(double[] a, int r)
        {
            var o = new double[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                double sum = 0; int n = 0;
                for (int k = Math.Max(0, i - r); k <= Math.Min(a.Length - 1, i + r); k++) { sum += a[k]; n++; }
                o[i] = sum / n;
            }
            return o;
        }

        // ---------------- persistence (own laps) -----------------
        public void Save(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("#GhostCoachTrace," + LengthM.ToString(CultureInfo.InvariantCulture) + "," +
                LapTime.ToString(CultureInfo.InvariantCulture) + "," + Source + "," + Id + "," + Label.Replace(",", " ") + (NoPedals ? ",nopedals" : ""));
            // position columns only when the lap has them (LMU / AC world positions); iRacing saves are unchanged
            sb.AppendLine("LapDistPct,LapCurrentLapTime,Speed,Brake,Throttle,SteeringWheelAngle,Gear,ABSActive" + (HasPos ? ",Lat,Lon" : ""));
            for (int b = 0; b <= N; b++)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:0.#####},{1:0.###},{2:0.###},{3:0.###},{4:0.###},{5:0.####},{6},{7}",
                    (double)b / N, T[b], V[b], Brake[b], Thr[b], Steer[b], Gear[b], Abs[b] >= 0.5 ? 1 : 0) +
                    (HasPos ? string.Format(CultureInfo.InvariantCulture, ",{0:0.#########},{1:0.#########}", Lat[b], Lon[b]) : ""));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
        }

        // ---------------- CSV import (Garage 61 export / own saves) -----------------
        static int Col(string[] header, params string[] names)
        {
            foreach (var n in names)
                for (int i = 0; i < header.Length; i++)
                    if (string.Equals(header[i].Trim().Trim('"'), n, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static LapTrace FromCsv(string csvText, double lengthHintM, out string info)
        {
            var lines = csvText.Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
            string meta = null;
            if (lines.Count > 0 && lines[0].StartsWith("#GhostCoachTrace")) { meta = lines[0]; lines.RemoveAt(0); }
            if (lines.Count < 10) throw new InvalidDataException("CSV has too few rows");
            char sep = lines[0].Contains(";") && !lines[0].Contains(",") ? ';' : ',';
            var h = lines[0].Split(sep);

            int cPct = Col(h, "LapDistPct", "LapDistancePct", "lap_dist_pct");
            int cDist = Col(h, "LapDist", "Distance", "Dist", "distance_m");
            int cTime = Col(h, "LapCurrentLapTime", "LapTime", "Time", "time_s", "SessionTime");
            int cV = Col(h, "Speed", "speed", "Velocity");
            int cBrk = Col(h, "Brake", "BrakeRaw", "brake");
            int cThr = Col(h, "Throttle", "ThrottleRaw", "throttle");
            int cSt = Col(h, "SteeringWheelAngle", "Steering", "Steer");
            int cGear = Col(h, "Gear", "gear");
            int cLat = Col(h, "Lat", "Latitude");
            int cLon = Col(h, "Lon", "Long", "Longitude");
            int cPos = Col(h, "PositionType");
            int cAbs = Col(h, "ABSActive", "BrakeABSactive", "ABS");
            if (cV < 0) throw new InvalidDataException("CSV has no Speed column. Columns: " + string.Join(",", h));

            var raw = new List<double[]>();
            foreach (var l in lines.Skip(1))
            {
                var p = l.Split(sep);
                Func<int, double> g = (i) =>
                {
                    double d;
                    if (i < 0 || i >= p.Length) return double.NaN;
                    string sv = p[i].Trim('"').Trim();
                    if (sv.Equals("true", StringComparison.OrdinalIgnoreCase)) return 1;
                    if (sv.Equals("false", StringComparison.OrdinalIgnoreCase)) return 0;
                    return double.TryParse(sv, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN;
                };
                if (cPos >= 0) { double pt = g(cPos); if (pt == 1 || pt == 2) continue; }  // skip pit lane rows
                raw.Add(new[] { g(cPct), g(cDist), g(cTime), g(cV), g(cBrk), g(cThr), g(cSt), g(cGear), g(cLat), g(cLon), g(cAbs) });
            }

            // units heuristics
            double vMax = raw.Max(r => double.IsNaN(r[3]) ? 0 : r[3]);
            double vScale = vMax > 120 ? 1 / 3.6 : 1;                       // km/h -> m/s
            double bMax = raw.Max(r => double.IsNaN(r[4]) ? 0 : r[4]);
            double tMax = raw.Max(r => double.IsNaN(r[5]) ? 0 : r[5]);
            double pedScale = Math.Max(bMax, tMax) > 1.5 ? 0.01 : 1;        // percent -> 0..1
            double sMax = raw.Max(r => double.IsNaN(r[6]) ? 0 : Math.Abs(r[6]));
            double stScale = sMax > 20 ? Math.PI / 180 : 1;                  // degrees -> rad

            // distance along lap
            double[] dist = new double[raw.Count];
            double length = lengthHintM;
            string distSrc;
            if (cPct >= 0)
            {
                distSrc = "LapDistPct";
                for (int i = 0; i < raw.Count; i++) dist[i] = raw[i][0];
            }
            else
            {
                double[] m = new double[raw.Count];
                if (cDist >= 0) { distSrc = "LapDist"; for (int i = 0; i < raw.Count; i++) m[i] = raw[i][1]; }
                else if (cLat >= 0 && cLon >= 0)
                {
                    distSrc = "Lat/Lon";
                    for (int i = 1; i < raw.Count; i++)
                        m[i] = m[i - 1] + Haversine(raw[i - 1][8], raw[i - 1][9], raw[i][8], raw[i][9]);
                }
                else
                {
                    distSrc = "Speed integration (60 Hz)";
                    for (int i = 1; i < raw.Count; i++) m[i] = m[i - 1] + raw[i][3] * vScale / 60.0;
                }
                double m0 = m[0], mEnd = m[raw.Count - 1] - m0;
                if (length <= 0) length = mEnd;
                for (int i = 0; i < raw.Count; i++) dist[i] = (m[i] - m0) / Math.Max(1, mEnd);
            }
            if (length <= 0 && cLat >= 0)
            {
                double acc = 0;
                for (int i = 1; i < raw.Count; i++) acc += Haversine(raw[i - 1][8], raw[i - 1][9], raw[i][8], raw[i][9]);
                length = acc;
            }
            if (length <= 0) length = 4000;

            bool timeOk = cTime >= 0;
            double t0 = timeOk ? raw[0][2] : 0;
            var samples = new List<Sample>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                var r = raw[i];
                var s = new Sample();
                s.Pct = dist[i];
                s.T = timeOk ? r[2] - t0 : double.NaN;
                s.V = r[3] * vScale;
                s.Brake = double.IsNaN(r[4]) ? 0 : r[4] * pedScale;
                s.Thr = double.IsNaN(r[5]) ? 0 : r[5] * pedScale;
                s.Steer = double.IsNaN(r[6]) ? 0 : r[6] * stScale;
                s.Gear = double.IsNaN(r[7]) ? 0 : (int)r[7];
                s.Lat = r[8]; s.Lon = r[9];
                s.Abs = r[10] > 0.5 ? 1 : 0;
                if (double.IsNaN(s.V)) continue;
                samples.Add(s);
            }
            // drop wrap-around rows at the very start/end (a few samples of the previous/next lap)
            if (cPct >= 0)
            {
                int k = 0;
                while (k < samples.Count / 10 && samples[k].Pct > 0.9) k++;
                samples.RemoveRange(0, k);
                int e = samples.Count - 1, cut = 0;
                while (e > samples.Count * 0.9 && samples[e].Pct < 0.1) { e--; cut++; }
                if (cut > 0) samples.RemoveRange(samples.Count - cut, cut);
            }

            var tr = FromSamples(samples, length, false);
            if (timeOk && (tr.LapTime <= 10 || double.IsNaN(tr.LapTime))) tr.IntegrateTime();
            tr.Source = "file";
            if (meta != null)
            {
                var mp = meta.Split(',');
                double d;
                if (mp.Length > 1 && double.TryParse(mp[1], NumberStyles.Float, CultureInfo.InvariantCulture, out d)) tr.LengthM = d;
                if (mp.Length > 3) tr.Source = mp[3];
                if (mp.Length > 4) tr.Id = mp[4];
                if (mp.Length > 5) tr.Label = mp[5];
                if (mp.Length > 6 && mp[6].Trim() == "nopedals") tr.NoPedals = true;
            }
            // a lap with no brake or throttle at all can't be a real driver's inputs: treat it as speed and line only
            if (bMax <= 0 && tMax <= 0) tr.NoPedals = true;
            info = string.Format(CultureInfo.InvariantCulture,
                "{0} rows, distance from {1}, length {2:0} m, lap {3:0.000}s. Columns: {4}",
                samples.Count, distSrc, tr.LengthM, tr.LapTime, string.Join(",", h));
            return tr;
        }

        /// True when the positions are real GPS rather than GhostCoach's world-coordinate frame (centred near 10°N).
        public bool PosIsGps { get { return HasPos && Math.Abs(Lat[N / 2] - WorldPos.Lat0) > 1.0; } }

        /// Moves this lap's line into another lap's coordinate frame (for example LMU's GPS recordings onto the
        /// world-coordinate laps GhostCoach records live), by fitting rotation, scale, shift and a possible mirror
        /// over points at the same lap distance. Returns false and changes nothing when the fit is poor.
        public bool AlignTo(LapTrace target, out double rmsM)
        {
            rmsM = double.NaN;
            if (!HasPos || target == null || !target.HasPos) return false;
            double la0 = Lat[N / 2], lo0 = Lon[N / 2], tla0 = target.Lat[N / 2], tlo0 = target.Lon[N / 2];
            double cs = Math.Cos(la0 * Math.PI / 180), tcs = Math.Cos(tla0 * Math.PI / 180);
            var px = new List<double>(); var py = new List<double>(); var qx = new List<double>(); var qy = new List<double>();
            for (int b = 0; b <= N; b += 2)
            {
                if (double.IsNaN(Lat[b]) || double.IsNaN(target.Lat[b]) || Lat[b] == 0 || target.Lat[b] == 0) continue;
                px.Add((Lon[b] - lo0) * cs * 111320.0); py.Add((Lat[b] - la0) * 110540.0);
                qx.Add((target.Lon[b] - tlo0) * tcs * 111320.0); qy.Add((target.Lat[b] - tla0) * 110540.0);
            }
            if (px.Count < 50) return false;
            double best = double.MaxValue, bar = 0, bai = 0, btx = 0, bty = 0; bool bmir = false;
            foreach (bool mir in new[] { false, true })
            {
                // complex least squares: q = a·p + t, with p mirrored (conjugated) for the second try
                int n = px.Count;
                double mpx = 0, mpy = 0, mqx = 0, mqy = 0;
                for (int i = 0; i < n; i++) { mpx += px[i]; mpy += mir ? -py[i] : py[i]; mqx += qx[i]; mqy += qy[i]; }
                mpx /= n; mpy /= n; mqx /= n; mqy /= n;
                double nr = 0, ni = 0, den = 0;
                for (int i = 0; i < n; i++)
                {
                    double ax = px[i] - mpx, ay = (mir ? -py[i] : py[i]) - mpy, bx = qx[i] - mqx, by = qy[i] - mqy;
                    nr += bx * ax + by * ay; ni += by * ax - bx * ay; den += ax * ax + ay * ay;
                }
                if (den <= 0) continue;
                double ar = nr / den, ai = ni / den;
                double tx = mqx - (ar * mpx - ai * mpy), ty = mqy - (ar * mpy + ai * mpx), err = 0;
                for (int i = 0; i < n; i++)
                {
                    double y0 = mir ? -py[i] : py[i];
                    double ex = ar * px[i] - ai * y0 + tx - qx[i], ey = ar * y0 + ai * px[i] + ty - qy[i];
                    err += ex * ex + ey * ey;
                }
                err = Math.Sqrt(err / n);
                if (err < best) { best = err; bar = ar; bai = ai; btx = tx; bty = ty; bmir = mir; }
            }
            double scale = Math.Sqrt(bar * bar + bai * bai);
            rmsM = best;
            if (best > 20 || scale < 0.8 || scale > 1.25) return false;     // not the same track, or a bad lap
            for (int b = 0; b <= N; b++)
            {
                if (double.IsNaN(Lat[b])) continue;
                double x = (Lon[b] - lo0) * cs * 111320.0, y = (Lat[b] - la0) * 110540.0;
                if (bmir) y = -y;
                double nx = bar * x - bai * y + btx, ny = bar * y + bai * x + bty;
                Lat[b] = tla0 + ny / 110540.0; Lon[b] = tlo0 + nx / (tcs * 111320.0);
            }
            return true;
        }

        static double Haversine(double lat1, double lon1, double lat2, double lon2)
        {
            if (double.IsNaN(lat1) || double.IsNaN(lat2)) return 0;
            const double R = 6371000;
            double dLat = (lat2 - lat1) * Math.PI / 180, dLon = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                       Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
        }
    }
}
