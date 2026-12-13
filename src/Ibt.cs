// Reads iRacing's own telemetry files (Documents\iRacing\telemetry\*.ibt). Unlike live telemetry they contain
// the car's GPS position, so they give your real racing line for the map.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GhostCoach
{
    public static class IbtReader
    {
        public static string TelemetryDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "telemetry"); }
        }

        /// .ibt files for this car/track, newest first.
        public static List<string> FilesFor(SessionContext ctx, int max)
        {
            if (ctx == null || !Directory.Exists(TelemetryDir)) return new List<string>();
            string prefix = (ctx.CarPath + "_" + ctx.TrackDir).ToLowerInvariant();
            return Directory.GetFiles(TelemetryDir, "*.ibt")
                .Where(f => Path.GetFileName(f).ToLowerInvariant().StartsWith(prefix))
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).Take(max).ToList();
        }

        class Var { public int Type, Offset; }

        /// Clean, complete laps from one file (no pit lane, off-track, incidents or resets).
        public static List<LapTrace> ReadLaps(string path, double lengthM)
        {
            var laps = new List<LapTrace>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var br = new BinaryReader(fs))
            {
                var head = br.ReadBytes(144);
                if (head.Length < 144) return laps;
                int numVars = BitConverter.ToInt32(head, 24), varHdr = BitConverter.ToInt32(head, 28);
                int bufLen = BitConverter.ToInt32(head, 36), bufOff = BitConverter.ToInt32(head, 52);
                int records = BitConverter.ToInt32(head, 140);
                if (bufLen <= 0 || bufOff <= 0) return laps;
                if (records <= 0) records = (int)((fs.Length - bufOff) / bufLen);

                var vars = new Dictionary<string, Var>(StringComparer.OrdinalIgnoreCase);
                fs.Position = varHdr;
                for (int i = 0; i < numVars; i++)
                {
                    var vh = br.ReadBytes(144);
                    int end = Array.IndexOf(vh, (byte)0, 16, 32);
                    string name = Encoding.ASCII.GetString(vh, 16, (end < 0 ? 48 : end) - 16);
                    vars[name] = new Var { Type = BitConverter.ToInt32(vh, 0), Offset = BitConverter.ToInt32(vh, 4) };
                }
                string[] need = { "LapDistPct", "Lat", "Lon", "Speed", "Throttle", "Brake", "SessionTime" };
                if (need.Any(n => !vars.ContainsKey(n))) return laps;

                Func<byte[], string, double> G = (row, n) =>
                {
                    Var v;
                    if (!vars.TryGetValue(n, out v)) return double.NaN;
                    switch (v.Type)
                    {
                        case 0: case 1: return row[v.Offset];
                        case 2: case 3: return BitConverter.ToInt32(row, v.Offset);
                        case 4: return BitConverter.ToSingle(row, v.Offset);
                        case 5: return BitConverter.ToDouble(row, v.Offset);
                    }
                    return double.NaN;
                };

                fs.Position = bufOff;
                var cur = new List<Sample>(8000);
                bool valid = false; double lapStart = double.NaN, prevPct = -1, prevT = 0; double inc0 = double.NaN;
                // a finished lap waits about a second for iRacing's own verdict: LapLastLapTime is -1 for laps
                // iRacing invalidated (track limits, resets), and those are not your laps to compare against
                LapTrace pending = null; int pendingRows = 0;
                bool hasLast = vars.ContainsKey("LapLastLapTime");
                for (int i = 0; i < records; i++)
                {
                    var row = br.ReadBytes(bufLen);
                    if (row.Length < bufLen) break;
                    if (pending != null && ++pendingRows >= 60)
                    {
                        double last = hasLast ? G(row, "LapLastLapTime") : pending.LapTime;
                        if (!hasLast || (last > 0 && Math.Abs(last - pending.LapTime) < 0.5)) laps.Add(pending);
                        pending = null;
                    }
                    double pct = G(row, "LapDistPct"), t = G(row, "SessionTime");
                    double onTrack = G(row, "IsOnTrack");
                    if (onTrack == 0 || double.IsNaN(pct)) { cur.Clear(); valid = false; lapStart = double.NaN; prevPct = -1; continue; }
                    if (prevPct >= 0 && prevPct > 0.85 && pct < 0.15)
                    {
                        double frac = (1 - prevPct) / Math.Max(1e-6, (1 - prevPct) + pct);
                        double tc = prevT + frac * (t - prevT);
                        if (valid && !double.IsNaN(lapStart) && cur.Count > 200 && cur[0].Pct < 0.02 && cur[cur.Count - 1].Pct > 0.98)
                        {
                            double lt = tc - lapStart;
                            var l = cur[cur.Count - 1];
                            cur.Add(new Sample { Pct = 1, T = lt, V = l.V, Brake = l.Brake, Thr = l.Thr, Steer = l.Steer, Gear = l.Gear, Lat = l.Lat, Lon = l.Lon, Abs = l.Abs });
                            var tr = LapTrace.FromSamples(cur, lengthM, false);
                            tr.LapTime = lt; tr.Source = "ibt"; tr.Id = Path.GetFileName(path) + "#" + laps.Count;
                            tr.Label = "iRacing lap " + GhostInstaller.FormatLapTime(lt) + " (" + File.GetLastWriteTime(path).ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) + ")";
                            pending = tr; pendingRows = 0;
                        }
                        cur = new List<Sample>(8000); valid = true; lapStart = tc; inc0 = G(row, "PlayerCarMyIncidentCount");
                    }
                    else if (prevPct >= 0 && Math.Abs(pct - prevPct) > Math.Max(0.004, (t - prevT) * 95 / Math.Max(1000, lengthM) * 1.5)) valid = false;   // reset / tow / teleport (a real car moves well under 0.1% of a lap per sample)
                    prevPct = pct; prevT = t;
                    if (G(row, "OnPitRoad") > 0 || G(row, "PlayerTrackSurface") == 0) valid = false;
                    double inc = G(row, "PlayerCarMyIncidentCount");
                    if (!double.IsNaN(inc0) && !double.IsNaN(inc) && inc > inc0) valid = false;
                    if (double.IsNaN(lapStart)) continue;
                    cur.Add(new Sample
                    {
                        Pct = pct, T = t - lapStart, V = G(row, "Speed"), Brake = G(row, "Brake"), Thr = G(row, "Throttle"),
                        Steer = G(row, "SteeringWheelAngle"), Gear = (int)G(row, "Gear"), Lat = G(row, "Lat"), Lon = G(row, "Lon"),
                        Abs = G(row, "BrakeABSactive") > 0 ? 1 : 0
                    });
                }
            }
            return laps;
        }
    }
}
