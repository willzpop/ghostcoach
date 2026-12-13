// AC EVO active reset (experimental, offline only). Found by GhostCoach's own read-only probes (SimMemScan.cs):
// EVO's car is a set of rigid-body objects (chassis copies, wheels, fuel tank) that all start with the same type pointer into
// AssettoCorsaEVO.exe. Each record holds position (3 doubles), three padded rotation rows, a unit quaternion, velocity and spin,
// with mass and inertia just before. A reset freezes the whole EVO process, writes every body back and resumes it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace GhostCoach
{
    public class EvoReset
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, [Out] byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, IntPtr len);
        [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
        [StructLayout(LayoutKind.Sequential)]
        struct MBI { public ulong BaseAddress, AllocationBase; public uint AllocationProtect, __a; public ulong RegionSize; public uint State, Protect, Type, __b; }

        const uint Access = 0x0010 | 0x0400 | 0x0008 | 0x0020 | 0x0800;   // VM_READ, QUERY_INFORMATION, VM_OPERATION, VM_WRITE, SUSPEND_RESUME
        const int RecOff = 0x138;          // body record (position) from the object start (type pointer)
        const int HeadLo = -0x100, Len = 0x1E0;   // saved bytes: mass/inertia header through spin
        const int Movable = 0xE0;          // written bytes: position, rotation rows, quaternion, velocity, spin
        // Damage: 5 floats from 0 (front, rear, left, right, centre; can pass 100, telemetry shows min(x/100, 1)) at +0x558 in the one object of type exe+0x605B230 (this EVO build).
        // Found by zeroing candidates one at a time: this copy is the source, the others follow it. Telemetry car_damage is it / 100.
        const ulong DmgRva = 0x605B230; const int DmgOff = 0x558;
        // suspension damage: the physics car (type exe+CarRva) lists its 4 suspensions (LF, RF, LR, RR) at +SuspVec; each one's
        // damage getter (virtual slot 0x90) returns bend / max bend, two floats read from the code of that getter
        const ulong CarRva = 0x6042A78; const int SuspVec = 0x6220, SuspGetter = 0x90;

        public class Point { public int Pid; public ulong[] Recs; public byte[][] Data; public double Speed; public string Track; public ulong[] Dmg, Cars; }
        public Point Saved;
        public Action<string> Log = s => { };

        public static Process Game()
        {
            var p = Process.GetProcessesByName("AssettoCorsaEVO");
            for (int i = 1; i < p.Length; i++) p[i].Dispose();
            return p.Length > 0 ? p[0] : null;
        }

        public static bool Running() { using (var p = Game()) return p != null; }

        /// Why a reset isn't allowed right now, or null.
        public static string Problem(Process p)
        {
            if (p == null) return "AC EVO isn't running.";
            try
            {
                foreach (ProcessModule m in p.Modules)
                {
                    string n = m.ModuleName;
                    if (n.IndexOf("anticheat", StringComparison.OrdinalIgnoreCase) >= 0 || n.StartsWith("eac", StringComparison.OrdinalIgnoreCase) ||
                        n.StartsWith("BEClient", StringComparison.OrdinalIgnoreCase) || n.IndexOf("BattlEye", StringComparison.OrdinalIgnoreCase) >= 0)
                        return "An anti-cheat module (" + n + ") is loaded in EVO, so reset is off.";
                }
            }
            catch { return "Can't check EVO's modules, so reset is off."; }
            int online = Online();
            if (online < 0) return "EVO's telemetry isn't available, so GhostCoach can't tell whether this session is online. Reset is off.";
            if (online > 0) return "This is an online session: reset is off. It only works offline.";
            return null;
        }

        /// 1 online, 0 offline, -1 unknown (EVO's static page isn't there).
        static int Online()
        {
            try
            {
                int off = (int)Marshal.OffsetOf(typeof(AcEvoStatic), "is_online");
                using (var m = MemoryMappedFile.OpenExisting(AcEvoSource.StatName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read)) return v.ReadByte(off) != 0 ? 1 : 0;
            }
            catch { return -1; }
        }

        static string TrackName()
        {
            try
            {
                int off = (int)Marshal.OffsetOf(typeof(AcEvoStatic), "track");
                using (var m = MemoryMappedFile.OpenExisting(AcEvoSource.StatName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                {
                    var b = new byte[33]; v.ReadArray(off, b, 0, 33);
                    int n = Array.IndexOf(b, (byte)0); return System.Text.Encoding.UTF8.GetString(b, 0, n < 0 ? 33 : n);
                }
            }
            catch { return "this track"; }
        }

        /// Player car position (x, z) from EVO's telemetry.
        static double[] PlayerPos()
        {
            using (var src = new AcEvoSource())
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000)
                {
                    var f = src.Next();
                    if (f != null && f.Connected && (f.PosX != 0 || f.PosY != 0) && !double.IsNaN(f.PosX)) return new[] { (double)f.PosX, (double)f.PosY };
                    System.Threading.Thread.Sleep(10);
                }
            }
            return null;
        }

        /// World velocity of the player car from EVO's physics page (updated every physics step), or null.
        static double[] PlayerVel()
        {
            try
            {
                using (var m = MemoryMappedFile.OpenExisting(AcEvoSource.PhysName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read)) return new double[] { v.ReadSingle(32), v.ReadSingle(36), v.ReadSingle(40) };
            }
            catch { return null; }
        }

        /// The player's damage from EVO's graphics page (front, rear, left, right, centre, then suspension LF, RF, LR, RR; 0 to 1), or null.
        static float[] TelemetryDamage()
        {
            try
            {
                int off = (int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage");
                using (var m = MemoryMappedFile.OpenExisting(AcEvoSource.GfxName, MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read)) return Enumerable.Range(0, 9).Select(i => v.ReadSingle(off + i * 4)).ToArray();
            }
            catch { return null; }
        }

        /// Addresses of the damage floats in every object of the damage type, and every physics car object.
        static void FindDamage(IntPtr h, ulong dvt, ulong cvt, List<ulong> dmg, List<ulong> cars)
        {
            Sweep(h, (c, b, n) =>
            {
                for (int o = 0; o + 8 <= n; o += 8)
                {
                    ulong q = BitConverter.ToUInt64(b, o);
                    if (q == dvt) dmg.Add(c + (ulong)o + DmgOff); else if (q == cvt) cars.Add(c + (ulong)o);
                }
            });
        }

        static byte[] Read(IntPtr h, ulong a, int n)
        {
            var b = new byte[n]; IntPtr got;
            return ReadProcessMemory(h, new IntPtr((long)a), b, new IntPtr(n), out got) && (int)got == n ? b : null;
        }

        /// The floats to zero on one physics car (each damaged corner's bend and the peak load it is recomputed from), if its 4 suspension
        /// damages (bend / max) match want[0..3]. Null otherwise. EVO recomputes bend = min((peak - threshold) * rate, max) from the peak
        /// load stored after it (bend +8 threshold, +0xC rate, +0x10 max, +0x18 peak), so zeroing only the bend comes back.
        /// The offsets come from the getter's code: vmovss xmm1,[rcx+max] ... vmovss xmm0,[rcx+bend]; vdivss xmm0,xmm0,xmm1.
        static ulong[] SuspBends(IntPtr h, ulong car, ulong cvt, ulong lo, ulong hi, float[] want)
        {
            var hd = Read(h, car, 8); var vec = Read(h, car + SuspVec, 16);
            if (hd == null || vec == null || BitConverter.ToUInt64(hd, 0) != cvt) return null;
            ulong first = BitConverter.ToUInt64(vec, 0), last = BitConverter.ToUInt64(vec, 8);
            if (last < first || last - first != 32) return null;
            var res = new List<ulong>();
            for (int i = 0; i < 4; i++)
            {
                var pb = Read(h, first + (ulong)(i * 8), 8); if (pb == null) return null;
                ulong o = BitConverter.ToUInt64(pb, 0);
                var vb = Read(h, o, 8); if (vb == null) return null;
                ulong vt = BitConverter.ToUInt64(vb, 0); if (vt < lo || vt >= hi) return null;
                var fb = Read(h, vt + SuspGetter, 8); if (fb == null) return null;
                ulong fn = BitConverter.ToUInt64(fb, 0);
                byte[] code = null;
                for (int hop = 0; hop < 4; hop++)   // jump thunks
                {
                    if (fn < lo || fn >= hi) return null;
                    code = Read(h, fn, 40); if (code == null) return null;
                    if (code[0] != 0xE9) break;
                    fn = (ulong)((long)fn + 5 + BitConverter.ToInt32(code, 1));
                }
                if (code == null || code[0] != 0xC5 || code[1] != 0xFA || code[2] != 0x10 || code[3] != 0x89) return null;
                int maxOff = BitConverter.ToInt32(code, 4), bendOff = -1;
                for (int k = 8; k + 12 <= code.Length; k++)
                    if (code[k] == 0xC5 && code[k + 1] == 0xFA && code[k + 2] == 0x10 && code[k + 3] == 0x81 && code[k + 8] == 0xC5 && code[k + 9] == 0xFA && code[k + 10] == 0x5E && code[k + 11] == 0xC1)
                    { bendOff = BitConverter.ToInt32(code, k + 4); break; }
                if (bendOff < 0 || bendOff > 0x10000 || maxOff < 0 || maxOff > 0x10000) return null;
                var bend = Read(h, o + (ulong)bendOff, 4); var max = Read(h, o + (ulong)maxOff, 4);
                if (bend == null || max == null) return null;
                float bv = BitConverter.ToSingle(bend, 0), mv = BitConverter.ToSingle(max, 0);
                if (!(bv >= 0 && bv < 1 && mv > 0 && mv < 1)) return null;
                if (!(Math.Abs(bv / mv - want[i]) <= 0.005)) return null;
                if (bv == 0) continue;   // this corner is fine
                var blk = Read(h, o + (ulong)bendOff, 0x1C); if (blk == null || maxOff != bendOff + 0x10) return null;
                float thr = BitConverter.ToSingle(blk, 8), rate = BitConverter.ToSingle(blk, 0xC), peak = BitConverter.ToSingle(blk, 0x18);
                if (!(Math.Abs(Math.Min((peak - thr) * rate, mv) - bv) <= 1e-5)) return null;   // layout not as expected: touch nothing
                res.Add(o + (ulong)bendOff); res.Add(o + (ulong)bendOff + 0x18);
            }
            return res.ToArray();
        }

        // ---------- finding the bodies ----------

        static string ExeHash(Process p)
        {
            using (var sha = SHA256.Create()) using (var f = File.OpenRead(p.MainModule.FileName))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").Substring(0, 16);
        }
        static string CachePath(string hash) { return Path.Combine(Controller.DataRoot, "evo_reset_" + hash + ".txt"); }

        /// Calls back with each private read-write chunk of EVO's memory.
        static void Sweep(IntPtr h, Action<ulong, byte[], int> chunk)
        {
            var buf = new byte[0x1000000 + 0x200]; ulong a = 0;
            while (a < 0x7FFFFFFF0000)
            {
                MBI m; if (VirtualQueryEx(h, new IntPtr((long)a), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                ulong next = m.BaseAddress + m.RegionSize;
                if (m.State == 0x1000 && m.Type == 0x20000 && m.Protect == 0x04)
                    for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                    {
                        int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                        if (ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got) && (long)got > 0) chunk(c, buf, (int)got);
                    }
                a = next;
            }
        }

        static bool BodyShape(byte[] b, int rec)
        {
            Func<int, double> D = k => BitConverter.ToDouble(b, rec + k);
            foreach (int r in new[] { 0x20, 0x40, 0x60 }) { double n = D(r) * D(r) + D(r + 8) * D(r + 8) + D(r + 16) * D(r + 16); if (!(Math.Abs(n - 1) <= 0.01)) return false; }
            double q = D(0x80) * D(0x80) + D(0x88) * D(0x88) + D(0x90) * D(0x90) + D(0x98) * D(0x98);
            return Math.Abs(q - 1) <= 0.01;
        }

        /// The body type pointer (as an offset into the exe), cached per EVO build. Learning it reads all of EVO's working memory once.
        ulong BodyType(IntPtr h, Process p, double[] pos)
        {
            string hash = ExeHash(p), path = CachePath(hash);
            ulong lo = (ulong)p.MainModule.BaseAddress.ToInt64(), hi = lo + (ulong)p.MainModule.ModuleMemorySize;
            if (File.Exists(path))
            {
                ulong rva; if (ulong.TryParse(File.ReadAllText(path).Trim(), System.Globalization.NumberStyles.HexNumber, null, out rva)) return lo + rva;
            }
            Log("First reset point on this EVO version: finding where EVO keeps the car (up to a minute).");
            var votes = new Dictionary<ulong, int>();
            var sw = Stopwatch.StartNew();
            Sweep(h, (c, b, n) =>
            {
                var vel = PlayerVel(); double sp = vel == null ? 0 : Math.Sqrt(vel.Sum(v => v * v));
                bool slow = sp < 2 && sw.ElapsedMilliseconds < 20000;
                for (int o = RecOff; o + 0xE0 <= n; o += 8)
                {
                    if (slow)
                    {
                        double x = BitConverter.ToDouble(b, o);
                        if (!(Math.Abs(x - pos[0]) <= 30) || !(Math.Abs(BitConverter.ToDouble(b, o + 16) - pos[1]) <= 30)) continue;
                    }
                    else
                    {
                        // the car moves while EVO's memory is read: match its current velocity instead of a stale position
                        if (vel == null || !(Math.Abs(BitConverter.ToDouble(b, o + 0xA0) - vel[0]) <= 1.0) || !(Math.Abs(BitConverter.ToDouble(b, o + 0xB0) - vel[2]) <= 1.0)) continue;
                    }
                    if (!BodyShape(b, o)) continue;
                    ulong vt = BitConverter.ToUInt64(b, o - RecOff);
                    if (vt < lo || vt >= hi) continue;
                    int k; votes.TryGetValue(vt, out k); votes[vt] = k + 1;
                }
            });
            var best = votes.OrderByDescending(v => v.Value).FirstOrDefault();
            Log(string.Format("learn: telemetry {0:0.0} {1:0.0}; {2} type candidates, best {3}", pos[0], pos[1], votes.Count, best.Value));
            if (best.Value < 4) throw new LmuResetRefused("Couldn't find EVO's car bodies. Drive a little and set the point again.");
            File.WriteAllText(path, (best.Key - lo).ToString("X"));
            Log(string.Format("EVO layout learned: {0} bodies share type exe+0x{1:X}.", best.Value, best.Key - lo));
            return best.Key;
        }

        class Body { public ulong Rec; public double X, Y, Z, Mass, T; public double[] Vel, Ref; }   // T = seconds into the sweep when it was read   // Ref = telemetry velocity when it was read

        /// Every body of that type heavier than 1.5 kg, grouped into cars (bodies within 4 m of a body over 100 kg). The player's car is the
        /// group whose heaviest body moves like the telemetry velocity, closest to the telemetry position as the tie-break. why = reason when none fits.
        static List<ulong> FindBodies(IntPtr h, ulong vt, ulong dvt, List<ulong> dmg, ulong cvt, List<ulong> cars, double[] pos, double[] vel, out string why)
        {
            var all = new List<Body>();
            var clock = Stopwatch.StartNew();
            Sweep(h, (c, b, n) =>
            {
                var vnow = PlayerVel() ?? vel; double tnow = clock.Elapsed.TotalSeconds;
                for (int o = 0; o + 8 <= n; o += 8)
                {
                    ulong q = BitConverter.ToUInt64(b, o);
                    if (q == dvt) { dmg.Add(c + (ulong)o + DmgOff); continue; }   // the damage object, found in the same sweep
                    if (q == cvt) { cars.Add(c + (ulong)o); continue; }   // the physics car (suspension damage)
                    if (q != vt || o + RecOff + 0xE0 > n) continue;
                    int r = o + RecOff;
                    if (!BodyShape(b, r) || !(BitConverter.ToDouble(b, r - 0xF0) > 1.5)) continue;
                    all.Add(new Body { Rec = c + (ulong)r, X = BitConverter.ToDouble(b, r), Y = BitConverter.ToDouble(b, r + 8), Z = BitConverter.ToDouble(b, r + 16), Mass = BitConverter.ToDouble(b, r - 0xF0), T = tnow,
                        Vel = new[] { BitConverter.ToDouble(b, r + 0xA0), BitConverter.ToDouble(b, r + 0xA8), BitConverter.ToDouble(b, r + 0xB0) }, Ref = vnow });
                }
            });
            why = null;
            var heavy = all.Where(x => x.Mass > 100).ToList();
            if (heavy.Count == 0) { why = string.Format("found {0} parts but no car body", all.Count); return new List<ulong>(); }
            Body best = null; double bestScore = double.MaxValue;
            foreach (var hb in heavy)
            {
                double dv = hb.Ref == null ? 0 : Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(hb.Vel[i] - hb.Ref[i], 2)));
                double dp = pos == null ? 0 : Math.Sqrt(Math.Pow(hb.X - pos[0], 2) + Math.Pow(hb.Z - pos[1], 2));
                double score = dv * 10 + dp / 100;   // position is only a tie-break (it goes stale while memory is read)
                if (score < bestScore) { bestScore = score; best = hb; }
            }
            double bdv = best.Ref == null ? 0 : Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(best.Vel[i] - best.Ref[i], 2)));
            if (bdv > 1.5) { why = string.Format("no car body moves like yours ({0:0.0} m/s apart)", bdv); return new List<ulong>(); }
            // parts are read up to a couple of seconds apart while the car moves: move each to the moment the main body was read
            Func<Body, double> gap = x =>
            {
                double dt = best.T - x.T;
                return Math.Sqrt(Math.Pow(x.X + x.Vel[0] * dt - best.X, 2) + Math.Pow(x.Y + x.Vel[1] * dt - best.Y, 2) + Math.Pow(x.Z + x.Vel[2] * dt - best.Z, 2));
            };
            return all.Where(x => gap(x) < 4).Select(x => x.Rec).ToList();
        }
        // ---------- set point and reset ----------

        public string SetPoint()
        {
            using (var p = Game())
            {
                Saved = null;   // a failed Set point must never leave an older point behind
                string why = Problem(p); if (why != null) return why;
                var pos = PlayerPos(); var vel = PlayerVel();
                if (pos == null) return "No position from EVO's telemetry. Are you on track? (The old point was cleared.)";
                IntPtr h = OpenProcess(Access, false, p.Id);
                if (h == IntPtr.Zero) return "Can't open EVO.";
                try
                {
                    ulong vt = BodyType(h, p, pos);
                    string miss;
                    var dmg = new List<ulong>(); var cars = new List<ulong>(); ulong lo0 = (ulong)p.MainModule.BaseAddress.ToInt64();
                    var recs = FindBodies(h, vt, lo0 + DmgRva, dmg, lo0 + CarRva, cars, pos, vel, out miss);
                    if (recs.Count < 5 || recs.Count > 16)
                        return "No point set: " + (miss ?? "found " + recs.Count + " parts of your car, expected 5 to 16") + ". The old point was cleared; try again on track.";
                    var data = new byte[recs.Count][];
                    NtSuspendProcess(h);
                    try
                    {
                        for (int i = 0; i < recs.Count; i++)
                        {
                            data[i] = new byte[Len]; IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)recs[i] + HeadLo), data[i], new IntPtr(Len), out got) || (int)got != Len) return "Couldn't read the car bodies.";
                        }
                    }
                    finally { NtResumeProcess(h); }
                    int heavy = Enumerable.Range(0, recs.Count).OrderByDescending(i => BitConverter.ToDouble(data[i], 0x10)).First();
                    double speed = Math.Sqrt(Enumerable.Range(0, 3).Sum(k => Math.Pow(BitConverter.ToDouble(data[heavy], 0x1A0 + k * 8), 2)));
                    Saved = new Point { Pid = p.Id, Recs = recs.ToArray(), Data = data, Speed = speed, Track = TrackName(), Dmg = dmg.ToArray(), Cars = cars.ToArray() };
                    return string.Format("Reset point set ({0:0} km/h, {1} bodies).", speed * 3.6, recs.Count);
                }
                catch (LmuResetRefused e) { return e.Message + " (The old point was cleared.)"; }
                finally { CloseHandle(h); }
            }
        }

        /// Zeroes the player's body damage (the one damage object matching telemetry) and suspension damage (bend and peak load on the one
        /// physics car matching telemetry). Suspension load is rebuilt from body damage ((front or rear + side) / 2), so both go together. EVO must be frozen.
        static string RepairDamage(IntPtr h, ulong lo, ulong hi, float[] tel, bool body, bool susp, List<ulong> dmgAt, List<ulong> carAt)
        {
            ulong dvt = lo + DmgRva, cvt = lo + CarRva; string dmgNote = "";
            if (body)
            {
                // only the object that still has the damage type and holds exactly the player's damage (AI cars have their own)
                var hit = new List<ulong>();
                foreach (ulong d in dmgAt)
                {
                    var vb = new byte[8]; var fb = new byte[20]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(d - DmgOff)), vb, new IntPtr(8), out got) || BitConverter.ToUInt64(vb, 0) != dvt) continue;
                    if (!ReadProcessMemory(h, new IntPtr((long)d), fb, new IntPtr(20), out got) || (int)got != 20) continue;
                    // memory can go past 100 (365 seen); telemetry stops at 1, so compare the capped value
                    if (Enumerable.Range(0, 5).All(k => { float m = BitConverter.ToSingle(fb, k * 4); return m >= 0 && m < 10000 && Math.Abs(Math.Min(m / 100f, 1f) - tel[k]) <= 0.005; })) hit.Add(d);
                }
                IntPtr wr;
                if (hit.Count == 1 && WriteProcessMemory(h, new IntPtr((long)hit[0]), new byte[20], new IntPtr(20), out wr) && (int)wr == 20) dmgNote = " Body damage repaired.";
                else dmgNote = hit.Count > 1 ? " Body damage not repaired (more than one car matched)." : " Body damage not repaired (couldn't find it on this EVO version).";
            }
            if (susp)
            {
                // only the physics car whose 4 suspension values are exactly the player's (undamaged AI cars all read 0)
                var want = tel.Skip(5).ToArray();
                var hits = carAt.Select(c => SuspBends(h, c, cvt, lo, hi, want)).Where(x => x != null).ToList();
                int ok = 0;
                if (hits.Count == 1)
                    foreach (ulong a in hits[0]) { IntPtr wr; if (WriteProcessMemory(h, new IntPtr((long)a), new byte[4], new IntPtr(4), out wr) && (int)wr == 4) ok++; }
                dmgNote += hits.Count == 1 && ok == hits[0].Length ? " Suspension repaired." : hits.Count > 1 ? " Suspension not repaired (more than one car matched)." :
                    hits.Count == 1 ? " Suspension only partly repaired." : " Suspension not repaired (couldn't find it on this EVO version).";
            }
            return dmgNote;
        }

        public string Reset(bool keepSpeed) { return Reset(keepSpeed, false); }

        /// Repair the body and suspension damage where the car is, no reset point needed. Uses the objects found at Set point when there is one,
        /// otherwise (or if those are gone) sweeps EVO's memory for them first (about 2 s).
        public string RepairNow()
        {
            using (var p = Game())
            {
                string why = Problem(p); if (why != null) return why;
                var tel = TelemetryDamage();
                if (tel == null) return "No damage reading from EVO. Are you on track?";
                bool body = tel.Take(5).Any(x => x > 0), susp = tel.Skip(5).Any(x => x > 0);
                if (!body && !susp) return "Damage repaired: there was none.";
                IntPtr h = OpenProcess(Access, false, p.Id); if (h == IntPtr.Zero) return "Can't open EVO.";
                try
                {
                    ulong lo = (ulong)p.MainModule.BaseAddress.ToInt64(), hi = lo + (ulong)p.MainModule.ModuleMemorySize;
                    var s = Saved; string note = null;
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var dmg = new List<ulong>(); var cars = new List<ulong>();
                        if (pass == 0) { if (s == null || s.Pid != p.Id || s.Dmg == null || s.Cars == null) continue; dmg.AddRange(s.Dmg); cars.AddRange(s.Cars); }
                        else FindDamage(h, lo + DmgRva, lo + CarRva, dmg, cars);
                        NtSuspendProcess(h);
                        try { note = RepairDamage(h, lo, hi, tel, body, susp, dmg, cars); }
                        finally { NtResumeProcess(h); }
                        if (!note.Contains("not repaired") && !note.Contains("partly")) return "Damage repaired." + note;
                    }
                    return "Damage not fully repaired." + note;
                }
                finally { CloseHandle(h); }
            }
        }

        /// Research/test: the damage part of the reset on its own, with the same checks (offline only, EVO frozen while writing).
        public static string RepairSuspensionNow()
        {
            using (var p = Game())
            {
                string why = Problem(p); if (why != null) return why;
                var tel = TelemetryDamage(); if (tel == null || !tel.Any(x => x > 0)) return "No damage in telemetry.";
                IntPtr h = OpenProcess(Access, false, p.Id); if (h == IntPtr.Zero) return "Can't open EVO.";
                ulong lo = (ulong)p.MainModule.BaseAddress.ToInt64(), hi = lo + (ulong)p.MainModule.ModuleMemorySize;
                var dmg = new List<ulong>(); var cars = new List<ulong>(); FindDamage(h, lo + DmgRva, lo + CarRva, dmg, cars);
                NtSuspendProcess(h);
                try { return string.Format("telemetry {0}; {1} damage objects, {2} physics cars.", string.Join(" ", tel.Select(x => x.ToString("0.####"))), dmg.Count, cars.Count) +
                    RepairDamage(h, lo, hi, tel, tel.Take(5).Any(x => x > 0), tel.Skip(5).Any(x => x > 0), dmg, cars); }
                finally { NtResumeProcess(h); CloseHandle(h); }
            }
        }

        /// repairDamage: also zero the body and suspension damage, but only in the objects whose values match the player's telemetry damage.
        public string Reset(bool keepSpeed, bool repairDamage)
        {
            var s = Saved;
            if (s == null) return "Set a reset point first.";
            using (var p = Game())
            {
                string why = Problem(p); if (why != null) return why;
                if (p.Id != s.Pid) { Saved = null; return "EVO was restarted since the point was set. Set it again."; }
                IntPtr h = OpenProcess(Access, false, p.Id);
                if (h == IntPtr.Zero) return "Can't open EVO.";
                ulong lo = (ulong)p.MainModule.BaseAddress.ToInt64(), hi = lo + (ulong)p.MainModule.ModuleMemorySize;
                int written = 0;
                ulong dvt = lo + DmgRva;
                var tel = repairDamage ? TelemetryDamage() : null;
                ulong cvt = lo + CarRva;
                bool body = tel != null && tel.Take(5).Any(x => x > 0), susp = tel != null && tel.Skip(5).Any(x => x > 0);
                var dmgAt = body ? (s.Dmg ?? new ulong[0]).ToList() : new List<ulong>();
                var carAt = susp ? (s.Cars ?? new ulong[0]).ToList() : new List<ulong>();
                if ((body && dmgAt.Count == 0) || (susp && carAt.Count == 0))   // not seen at Set point: look now (about 2 s)
                { dmgAt.Clear(); carAt.Clear(); FindDamage(h, dvt, cvt, dmgAt, carAt); }
                string dmgNote = "";
                NtSuspendProcess(h);
                try
                {
                    // every body must still be the same object: same type pointer, mass and inertia (5% for the fuel tank)
                    for (int i = 0; i < s.Recs.Length; i++)
                    {
                        var now = new byte[Len]; var vt = new byte[8]; IntPtr got;
                        if (!ReadProcessMemory(h, new IntPtr((long)s.Recs[i] + HeadLo), now, new IntPtr(Len), out got) ||
                            !ReadProcessMemory(h, new IntPtr((long)s.Recs[i] - RecOff), vt, new IntPtr(8), out got))
                        { Saved = null; return "The car changed since the point was set (new session?). Set it again."; }
                        ulong t = BitConverter.ToUInt64(vt, 0);
                        if (t < lo || t >= hi) { Saved = null; return "The car changed since the point was set (new session?). Set it again."; }
                        foreach (int o in new[] { 0x10, 0x38, 0x60, 0x88 })
                        {
                            double a = BitConverter.ToDouble(now, o), b = BitConverter.ToDouble(s.Data[i], o);
                            if (!(Math.Abs(a - b) <= Math.Abs(b) * 0.05 + 1e-6)) { Saved = null; return "The car changed since the point was set (new car or session?). Set it again."; }
                        }
                    }
                    for (int i = 0; i < s.Recs.Length; i++)
                    {
                        var part = new byte[Movable];
                        Buffer.BlockCopy(s.Data[i], -HeadLo, part, 0, Movable);
                        if (!keepSpeed) Array.Clear(part, 0xA0, 0x40);   // velocity and spin to zero: back standing still
                        IntPtr wr;
                        if (WriteProcessMemory(h, new IntPtr((long)s.Recs[i]), part, new IntPtr(Movable), out wr) && (int)wr == Movable) written++;
                    }
                    dmgNote = RepairDamage(h, lo, hi, tel, body, susp, dmgAt, carAt);
                }
                finally { NtResumeProcess(h); CloseHandle(h); }
                if (written != s.Recs.Length) return string.Format("Only {0} of {1} bodies were written: the car may be in a bad state. Restart the session if it misbehaves.", written, s.Recs.Length);
                return (keepSpeed ? string.Format("Reset done at {0:0} km/h.", s.Speed * 3.6) : "Reset done, standing still.") + dmgNote;
            }
        }
    }
}
