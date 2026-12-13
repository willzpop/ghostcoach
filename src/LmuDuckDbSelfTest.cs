// Selftest for importing LMU's own .duckdb telemetry: builds a small recording in the same layout as the game
// (a 3 km circle at 50 m/s: an out lap, three 60 s laps and part of a fourth), reads it back, and lines its GPS
// up with a lap in GhostCoach's world-coordinate frame. Skipped when duckdb.dll isn't next to the exe.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace GhostCoach
{
    public static class LmuDuckDbSelfTest
    {
        static int _fails;
        static void Check(bool ok, string what) { if (!ok) { Console.WriteLine("FAIL: " + what); _fails++; } }

        public static int Run(string root)
        {
            _fails = 0;
            var ic = CultureInfo.InvariantCulture;
            if (!DuckDb.Available()) { Console.WriteLine("LMU .duckdb import: skipped, duckdb.dll is not next to the exe"); return 0; }
            Directory.CreateDirectory(root);
            string file = Path.Combine(root, "Test Circle_P_2026-01-01T10_00_00Z.duckdb");
            double L = 3000, v = 50, R = L / (2 * Math.PI), tStart = 1.0, tEnd = 230.0;
            // distance: start half way round on the out lap, cross the line at 31, 91, 151 and 211 s
            string D = string.Format(ic, "(((t - {0}) * {1} + 1500) % {2})", tStart, v, L);
            string th = "(2 * pi() * " + D + " / " + L.ToString(ic) + ")";
            string Rs = R.ToString("0.000", ic), cl = Math.Cos(50 * Math.PI / 180).ToString("0.000000", ic);
            Func<int, string> T = hz => string.Format(ic, "(select {0} + i / {1}.0 as t from range(0, {2}) r(i))", tStart, hz, (int)((tEnd - tStart) * hz));
            var sql = new List<string>
            {
                "create table metadata(key varchar, value varchar)",
                "insert into metadata values ('TrackName','Test Circle'),('TrackLayout','Test Circle'),('CarName','Test GT3 #1:LM'),('CarClass','GT3')," +
                    "('DriverName','Test Driver'),('SessionType','Practice'),('RecordingTime','2026-01-01T10_00_00Z')," +
                    "('CarSetup','{\"VM_STEER_LOCK\":{\"available\":true,\"stringValue\":\"540 (18.0) deg\",\"value\":5}}')",
                "create table channelsList(channelName varchar, frequency integer, unit varchar)",
                "insert into channelsList values ('GPS Time',100,'s'),('Ground Speed',100,'km/h'),('Steering Pos',100,'%'),('Throttle Pos',50,'%'),('Brake Pos',50,'%'),('Lap Dist',10,'m'),('GPS Latitude',10,'deg'),('GPS Longitude',10,'deg')",
                "create table eventsList(eventName varchar, unit varchar)",
                "create table \"GPS Time\" as select t as value from " + T(100),
                "create table \"Ground Speed\" as select cast(" + (v * 3.6).ToString(ic) + " as float) as value from " + T(100),
                "create table \"Steering Pos\" as select cast(10 as float) as value from " + T(100),
                "create table \"Throttle Pos\" as select cast(case when " + D + " % 1000 < 900 then 100 else 0 end as float) as value from " + T(50),
                "create table \"Brake Pos\" as select cast(case when " + D + " % 1000 >= 900 then 80 else 0 end as float) as value from " + T(50),
                "create table \"Lap Dist\" as select cast(" + D + " as float) as value from " + T(10),
                "create table \"GPS Latitude\" as select cast(50 + " + Rs + " * sin(" + th + ") / 110540.0 as float) as value from " + T(10),
                "create table \"GPS Longitude\" as select cast(5 + " + Rs + " * cos(" + th + ") / (111320.0 * " + cl + ") as float) as value from " + T(10),
                "create table \"Lap\"(ts double, value usmallint)",
                "insert into \"Lap\" values (1,0),(31,1),(91,2),(151,3),(211,4)",
                "create table \"Lap Time\"(ts double, value float)",
                "insert into \"Lap Time\" values (1,0),(91,60),(151,60),(211,60)",
                "create table \"Gear\"(ts double, value tinyint)",
                "insert into \"Gear\" values (1,4)",
                "create table \"ABS\"(ts double, value boolean)",
                "insert into \"ABS\" values (1,false)",
                "create table \"In Pits\"(ts double, value utinyint)",
                "insert into \"In Pits\" values (1,1),(5,0)"
            };
            DuckDb.CreateForTest(file, sql);
            long before = new FileInfo(file).Length; DateTime wrote = File.GetLastWriteTimeUtc(file);

            var rec = LmuDuckDb.Read(file);
            Console.WriteLine(string.Format(ic, "LMU .duckdb import: {0}, {1}, {2} laps ({3} skipped: {4}), lap {5:0} m, wheel {6:0} deg",
                rec.Track, rec.Car, rec.Laps.Count, rec.Skipped, string.Join("; ", rec.SkipReasons), rec.LengthM, rec.SteerLockDeg));
            Check(rec.Track == "Test Circle" && rec.Driver == "Test Driver" && rec.SteerLockDeg == 540, "recording details read");
            Check(rec.Laps.Count == 3 && rec.Laps.All(l => Math.Abs(l.LapTime - 60) < 0.01), "three complete 60 s laps (out lap and unfinished lap left out)");
            Check(Math.Abs(rec.LengthM - L) < 10, "track length from the lap distance");
            Check(File.GetLastWriteTimeUtc(file) == wrote && new FileInfo(file).Length == before, "the recording itself is not changed");
            if (rec.Laps.Count > 0)
            {
                var lap = rec.Laps[0];
                int mid = LapTrace.N / 2;
                double wheelDeg = lap.Steer[mid] * 180 / Math.PI;
                Console.WriteLine(string.Format(ic, "  lap 1: {0:0.0} km/h, wheel {1:0.0} deg, throttle {2:0.00}, gear {3}, GPS {4}", lap.V[mid] * 3.6, wheelDeg, lap.Thr[LapTrace.N / 10], lap.Gear[mid], lap.PosIsGps));
                Check(Math.Abs(lap.V[mid] - v) < 0.1 && Math.Abs(wheelDeg + 27) < 0.5 && lap.Gear[mid] == 4, "speed, steering (10% of 540 degrees, to the right) and gear");
                Check(lap.Thr[(int)(LapTrace.N * 0.1)] > 0.99 && lap.Brake[(int)(LapTrace.N * 0.31)] > 0.7, "throttle and brake");
                double lineM = 0;
                for (int b = 1; b <= LapTrace.N; b++) { double x0, y0, x1, y1; lap.PosXY(b - 1, out x0, out y0); lap.PosXY(b, out x1, out y1); lineM += Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)); }
                Check(lap.PosIsGps && Math.Abs(lineM - L) < 30, "GPS line about one lap long (" + lineM.ToString("0", ic) + " m)");

                // a lap recorded live sits in world coordinates, rotated and mirrored relative to GPS: line them up
                var world = new LapTrace { LengthM = L, Lat = new double[LapTrace.N + 1], Lon = new double[LapTrace.N + 1] };
                for (int b = 0; b <= LapTrace.N; b++)
                {
                    double a = 2 * Math.PI * b / LapTrace.N, x = R * Math.Cos(a), y = R * Math.Sin(a), rot = 0.6;
                    double wx = x * Math.Cos(rot) - y * Math.Sin(rot) + 200, wy = -(x * Math.Sin(rot) + y * Math.Cos(rot)) - 300;
                    double la, lo; WorldPos.ToLatLon(wx, wy, out la, out lo); world.Lat[b] = la; world.Lon[b] = lo;
                }
                double rms;
                bool ok = lap.AlignTo(world, out rms);
                double off = 0;
                for (int b = 0; b <= LapTrace.N; b += 50) { double ax, ay, bx, by; lap.PosXY(b, out ax, out ay); world.PosXY(b, out bx, out by); off = Math.Max(off, Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by))); }
                Console.WriteLine(string.Format(ic, "  aligned to world coordinates: {0}, fit {1:0.00} m, worst point {2:0.00} m", ok, rms, off));
                Check(ok && !lap.PosIsGps && off < 3, "GPS line moved onto the world-coordinate line");
                var other = new LapTrace { LengthM = L, Lat = new double[LapTrace.N + 1], Lon = new double[LapTrace.N + 1] };
                for (int b = 0; b <= LapTrace.N; b++) { double la, lo; WorldPos.ToLatLon(b * 0.7, (b % 97) * 9.0, out la, out lo); other.Lat[b] = la; other.Lon[b] = lo; }
                Check(!rec.Laps[1].AlignTo(other, out rms) && rec.Laps[1].PosIsGps, "a different track's line is not used");
            }
            try { File.Delete(file); } catch { }
            Console.WriteLine(_fails == 0 ? "LMU .duckdb import: all checks passed" : ("LMU .duckdb import: " + _fails + " failed"));
            return _fails;
        }
    }
}
