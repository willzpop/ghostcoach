// Assetto Corsa keeps your best lap per track (the one its ghost car and telemetry app use) in
// Documents\Assetto Corsa\ctelemetry\player\*.tc. Layout (little endian):
//   int32 version (1)
//   string player, string track, string car, string layout      (each: int32 length + ASCII bytes)
//   int32 lap time in ms
//   int32 sample count, then per sample (20 bytes):
//     int32 gear (1 = first), float lap position 0..1, float speed km/h, float throttle 0..1, float brake 0..1
// No steering and no car position, so the reference has speed, pedals and gears but no racing line.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace GhostCoach
{
    public class AcTelemetryLap
    {
        public string File, Player, Track, Car, Layout;
        public double LapTime;
        public LapTrace Trace;
    }

    public static class AcTelemetry
    {
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Assetto Corsa", "ctelemetry", "player"); }
        }

        static string Str(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 512) throw new InvalidDataException("bad string length");
            return Encoding.ASCII.GetString(r.ReadBytes(n));
        }

        /// Reads one .tc file. lengthM = track length (0 = keep the default until SetLength).
        public static AcTelemetryLap Read(string path, double lengthM)
        {
            using (var r = new BinaryReader(System.IO.File.OpenRead(path)))
            {
                int ver = r.ReadInt32();
                if (ver != 1) throw new InvalidDataException("unknown version " + ver);
                var lap = new AcTelemetryLap { File = path, Player = Str(r), Track = Str(r), Car = Str(r), Layout = Str(r) };
                lap.LapTime = r.ReadInt32() / 1000.0;
                int n = r.ReadInt32();
                if (n < 50 || n > 200000) throw new InvalidDataException("bad sample count " + n);
                var pos = new double[n]; var v = new double[n]; var thr = new double[n]; var brk = new double[n]; var gear = new int[n];
                for (int i = 0; i < n; i++)
                {
                    gear[i] = r.ReadInt32(); pos[i] = r.ReadSingle(); v[i] = r.ReadSingle() / 3.6; thr[i] = r.ReadSingle(); brk[i] = r.ReadSingle();
                }
                lap.Trace = Build(pos, v, thr, brk, gear, lengthM, lap.LapTime);
                return lap;
            }
        }

        /// Resamples the lap onto LapTrace bins and scales the time so the lap matches AC's lap time.
        static LapTrace Build(double[] pos, double[] v, double[] thr, double[] brk, int[] gear, double lengthM, double lapTime)
        {
            int N = LapTrace.N;
            var idx = Enumerable.Range(0, pos.Length).Where(i => pos[i] >= 0 && pos[i] <= 1.0001).OrderBy(i => pos[i]).ToList();
            var t = new LapTrace();
            t.LengthM = lengthM > 0 ? lengthM : 5000;     // placeholder until the session's track length is known
            int j = 0;
            for (int b = 0; b <= N; b++)
            {
                double p = (double)b / N;
                while (j < idx.Count - 2 && pos[idx[j + 1]] < p) j++;
                int a = idx[j], c = idx[Math.Min(idx.Count - 1, j + 1)];
                double span = pos[c] - pos[a];
                double f = span > 1e-9 ? Math.Max(0, Math.Min(1, (p - pos[a]) / span)) : 0;
                t.V[b] = v[a] + (v[c] - v[a]) * f;
                t.Thr[b] = thr[a] + (thr[c] - thr[a]) * f;
                t.Brake[b] = brk[a] + (brk[c] - brk[a]) * f;
                t.Gear[b] = f < 0.5 ? gear[a] : gear[c];
            }
            t.IntegrateTime();
            if (lapTime > 0 && t.T[N] > 0)
            {
                double k = lapTime / t.T[N];
                for (int b = 0; b <= N; b++) t.T[b] *= k;
                t.LapTime = lapTime;
                t.TimeFromSpeed = false;                      // now matches AC's real lap time
            }
            return t;
        }

        /// Your AC best lap for this car and track, from AC's own telemetry. Null if there isn't one.
        public static AcTelemetryLap BestFor(SessionContext ctx)
        {
            if (ctx == null || ctx.Sim != Sims.Ac || !Directory.Exists(Dir)) return null;
            AcTelemetryLap best = null;
            foreach (var f in Directory.GetFiles(Dir, "*.tc"))
            {
                try
                {
                    var lap = Read(f, ctx.TrackLengthM);
                    string trackDir = Sims.Slug(lap.Track + (lap.Layout.Length > 0 ? " " + lap.Layout : ""));
                    if (trackDir != ctx.TrackDir || Sims.Slug(lap.Car) != ctx.CarPath) continue;
                    if (lap.LapTime <= 0) continue;
                    if (best == null || lap.LapTime < best.LapTime) best = lap;
                }
                catch { }
            }
            if (best != null)
            {
                best.Trace.Source = "own"; best.Trace.Id = "ac-best";
                best.Trace.Label = "Your AC best " + GhostInstaller.FormatLapTime(best.LapTime) + " (from AC's own telemetry)";
            }
            return best;
        }
    }
}
