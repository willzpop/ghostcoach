using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace GhostCoach
{
    /// Research for an active reset in AMS2 and AC EVO, read only: finds every place in the game's memory that holds the player
    /// car's position (as floats or doubles), then keeps only the copies that follow the car while it moves. Writes nothing.
    /// --mem-probe ams2|evo
    public static class SimMemScan
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, [Out] byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, IntPtr len);
        [StructLayout(LayoutKind.Sequential)]
        struct MBI { public ulong BaseAddress, AllocationBase; public uint AllocationProtect, __a; public ulong RegionSize; public uint State, Protect, Type, __b; }
        const uint PROCESS_VM_READ = 0x10, PROCESS_QUERY_INFORMATION = 0x400, MEM_COMMIT = 0x1000, PAGE_GUARD = 0x100, PAGE_NOACCESS = 0x01;

        class Hit { public ulong Addr; public bool Dbl; public int Gap; public string Region; public int Moved; public double FirstX; }

        static double[] Pos(ITelemetrySource src)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000)
            {
                var f = src.Next();
                if (f != null && (f.PosX != 0 || f.PosY != 0) && !double.IsNaN(f.PosX)) return new[] { (double)f.PosX, (double)f.PosY };
                Thread.Sleep(5);
            }
            return null;
        }

        // latest position, refreshed at most every 50 ms without waiting (the full sweep must not block on telemetry)
        static double[] _last; static readonly Stopwatch _lastAt = Stopwatch.StartNew();
        static double[] Quick(ITelemetrySource src)
        {
            if (_last != null && _lastAt.ElapsedMilliseconds < 50) return _last;
            for (int i = 0; i < 3; i++)
            {
                var f = src.Next();
                if (f != null && (f.PosX != 0 || f.PosY != 0) && !double.IsNaN(f.PosX)) { _last = new[] { (double)f.PosX, (double)f.PosY }; break; }
            }
            _lastAt.Restart();
            return _last;
        }

        /// EVO's physics page: world velocity at byte 32 (three floats), as in ACC's layout. Verified against speedKmh.
        static float[] EvoVelocity()
        {
            try
            {
                using (var m = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_physics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                using (var v = m.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                    return new[] { v.ReadSingle(32), v.ReadSingle(36), v.ReadSingle(40), v.ReadSingle(28) / 3.6f };
            }
            catch { return null; }
        }

        /// Rigid-body candidates: a live position copy with the car's world velocity (doubles or floats) stored within 0x400 bytes.
        /// Checked three times while driving; a real body keeps its velocity at the same offset every time.
        static void Bodies(IntPtr h, List<Hit> hits)
        {
            var live = hits.Where(x => x.Dbl && x.Moved > 0).ToList();
            var score = new Dictionary<string, int>();
            for (int round = 0; round < 3; round++)
            {
                var vel = EvoVelocity(); var wait = Stopwatch.StartNew();
                while ((vel == null || vel[3] < 8) && wait.ElapsedMilliseconds < 60000) { Thread.Sleep(200); vel = EvoVelocity(); }
                if (vel == null || vel[3] < 8) { Console.WriteLine("bodies: the car stayed under 30 km/h for a minute, skipped"); return; }
                foreach (var hh in live)
                {
                    var b = new byte[0x800]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(hh.Addr - 0x400)), b, new IntPtr(b.Length), out got)) continue;
                    for (int o = 0; o + 24 <= b.Length; o += 4)
                    {
                        foreach (bool d in new[] { true, false })
                        {
                            if (d && o % 8 != 0) continue;
                            double x = d ? BitConverter.ToDouble(b, o) : BitConverter.ToSingle(b, o);
                            double y = d ? BitConverter.ToDouble(b, o + 8) : BitConverter.ToSingle(b, o + 4);
                            double z = d ? BitConverter.ToDouble(b, o + 16) : BitConverter.ToSingle(b, o + 8);
                            var got3 = new[] { Math.Abs(x), Math.Abs(y), Math.Abs(z) }.OrderBy(q => q).ToArray();
                            var want3 = new[] { Math.Abs(vel[0]), Math.Abs(vel[1]), Math.Abs(vel[2]) }.OrderBy(q => q).ToArray();
                            if (Math.Abs(Math.Sqrt(x * x + y * y + z * z) - vel[3]) < 0.5 && Enumerable.Range(0, 3).All(i => Math.Abs(got3[i] - want3[i]) < 0.6))
                            {
                                string key = string.Format("0x{0:X}|{1}{2}0x{3:X}|{4}", hh.Addr, o >= 0x400 ? "+" : "-", "", Math.Abs(o - 0x400), d ? "double" : "float");
                                int s; score.TryGetValue(key, out s); score[key] = s + 1;
                            }
                        }
                    }
                }
                Thread.Sleep(700);
            }
            var good = score.Where(k => k.Value == 3).Select(k => k.Key).ToList();
            Console.WriteLine(good.Count + " position copies with the car's velocity beside them (all 3 checks):");
            foreach (var k in good) { var p = k.Split('|'); Console.WriteLine(string.Format("  {0}: velocity at {1} as {2}", p[0], p[1], p[2])); }
            if (good.Count == 0)
                foreach (var k in score.OrderByDescending(x => x.Value).Take(10)) Console.WriteLine("  partial (" + k.Value + "/3): " + k.Key);
        }

        public static int Cli(string[] args)
        {
            string game = args.Length > 1 ? args[1].ToLowerInvariant() : "ams2";
            string[] names = game == "evo" ? new[] { "AssettoCorsaEVO" } : new[] { "AMS2AVX", "AMS2" };
            ITelemetrySource src = game == "evo" ? (ITelemetrySource)new AcEvoSource() : new Ams2Source();
            Process p = names.SelectMany(n => Process.GetProcessesByName(n)).FirstOrDefault();
            if (p == null) { Console.WriteLine("Game not running."); return 1; }
            if (game == "evo" && args.Length > 2 && args[2] == "watch") return EvoWatch.Run(p, args);
            if (game == "evo" && args.Length > 2 && args[2] == "suspfix") { Console.WriteLine(EvoReset.RepairSuspensionNow()); return 0; }
            Console.Out.Flush(); var pos = Pos(src); _last = pos;
            if (pos == null) { Console.WriteLine("No telemetry position (are you on track, shared memory on?)."); return 1; }
            IntPtr h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, p.Id);
            if (h == IntPtr.Zero) { Console.WriteLine("Can't open the game for reading."); return 1; }
            if (args.Length > 4 && args[2] == "vtdmg")
            {
                // vtdmg rva:off ... : every qword equal to exe+rva in private RW memory, and the 7 floats at hit+off
                ulong ilo = (ulong)p.MainModule.BaseAddress.ToInt64();
                var specs = args.Skip(3).Select(s => s.Split(new[] { (char)58 })).Select(x => new { vt = ilo + Convert.ToUInt64(x[0].Replace("0x", ""), 16), off = Convert.ToInt32(x[1].Replace("0x", ""), 16), name = x[0] + ":" + x[1] }).ToList();
                var buf = new byte[0x1000000]; ulong a8 = 0; IntPtr got;
                var sw = Stopwatch.StartNew();
                while (a8 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a8), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c);
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 8 <= (int)got; o += 8)
                            {
                                ulong v = BitConverter.ToUInt64(buf, o);
                                foreach (var sp in specs)
                                    if (v == sp.vt)
                                    {
                                        var fb = new byte[28]; ulong at = c + (ulong)o + (ulong)sp.off;
                                        string fs = ReadProcessMemory(h, new IntPtr((long)at), fb, new IntPtr(28), out got) ? string.Join(" ", Enumerable.Range(0, 7).Select(i => BitConverter.ToSingle(fb, i * 4).ToString("G4"))) : "unreadable";
                                        Console.WriteLine(string.Format("{0} hit 0x{1:X} -> 0x{2:X}: {3}", sp.name, c + (ulong)o, at, fs));
                                    }
                            }
                        }
                    a8 = next;
                }
                Console.WriteLine("scan " + sw.ElapsedMilliseconds + " ms");
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "owner")
            {
                // where does addr live: exe-pointer qwords (likely vtables / object starts) in the 0x4000 bytes before it,
                // and the car body objects (type exe+0x606B390) with their distance to it
                ulong ad = Convert.ToUInt64(args[3].Replace("0x", ""), 16);
                ulong ilo = (ulong)p.MainModule.BaseAddress.ToInt64(), ihi = ilo + (ulong)p.MainModule.ModuleMemorySize, vt = ilo + 0x606B390;
                var b = new byte[0x4000]; IntPtr got;
                if (ReadProcessMemory(h, new IntPtr((long)(ad - 0x4000)), b, new IntPtr(b.Length), out got))
                    for (int o = 0; o + 8 <= (int)got; o += 8)
                    {
                        ulong v = BitConverter.ToUInt64(b, o);
                        if (v >= ilo && v < ihi) Console.WriteLine(string.Format("  -0x{0:X}: exe+0x{1:X}", 0x4000 - o, v - ilo));
                    }
                MBI mm; if (VirtualQueryEx(h, new IntPtr((long)ad), out mm, new IntPtr(Marshal.SizeOf(typeof(MBI)))) != IntPtr.Zero)
                    Console.WriteLine(string.Format("region 0x{0:X} size 0x{1:X} (addr at +0x{2:X})", mm.BaseAddress, mm.RegionSize, ad - mm.BaseAddress));
                var buf = new byte[0x1000000]; ulong a8 = 0; var refs = new List<string>();
                while (a8 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a8), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c);
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 8 <= (int)got; o += 8)
                            {
                                ulong v = BitConverter.ToUInt64(buf, o);
                                if (v == vt && BitConverter.ToDouble(buf, o + 0x48) > 1.5) refs.Add(string.Format("body 0x{0:X} mass {1:0.#} dist {2}", c + (ulong)o, BitConverter.ToDouble(buf, o + 0x48), (long)(ad - (c + (ulong)o))));
                                if (v <= ad && ad - v < 0x3000 && v > 0x10000) refs.Add(string.Format("ptr at 0x{0:X} -> 0x{1:X} (addr-0x{2:X})", c + (ulong)o, v, ad - v));
                            }
                        }
                    a8 = next;
                }
                foreach (var s in refs.Take(300)) Console.WriteLine(s);
                Console.WriteLine(refs.Count + " refs");
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "dmgfind")
            {
                // find 5 consecutive floats matching telemetry front, rear, left, right, centre (x100 or x1), needs non-zero damage
                float[] tel;
                using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_graphics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                using (var va = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                {
                    int off = (int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage");
                    tel = Enumerable.Range(0, 5).Select(i => va.ReadSingle(off + i * 4)).ToArray();
                    if (args.Length > 3 && args[3] == "susp") tel = Enumerable.Range(5, 4).Select(i => va.ReadSingle(off + i * 4)).ToArray();
                }
                int nv = tel.Length;
                Console.WriteLine("telemetry: " + string.Join(" ", tel.Select(x => x.ToString("G5"))));
                if (tel.All(x => x == 0)) { Console.WriteLine("No damage to match."); CloseHandle(h); return 1; }
                var buf = new byte[0x1000000]; ulong a8 = 0; int hits = 0;
                while (a8 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a8), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && (m.Protect & 0x04) != 0)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 28 <= (int)got; o += 4)
                                foreach (float sc in new[] { 100f, 1f })
                                {
                                    bool ok = true;
                                    for (int i = 0; i < nv && ok; i++) { float v = BitConverter.ToSingle(buf, o + i * 4); if (!(Math.Abs(v - tel[i] * sc) <= 0.002f * sc)) ok = false; }
                                    if (!ok) continue;
                                    hits++;
                                    Console.WriteLine(string.Format("0x{0:X} (x{1}): {2}", c + (ulong)o, sc, string.Join(" ", Enumerable.Range(0, 7).Select(i => BitConverter.ToSingle(buf, o + i * 4).ToString("G5")))));
                                }
                        }
                    a8 = next;
                }
                Console.WriteLine(hits + " matches");
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "zerosusp")
            {
                // Experimental: zero single floats that equal the live left-front suspension damage (x1 or x100)
                if (game != "evo") { CloseHandle(h); return 1; }
                string why = EvoReset.Problem(p); if (why != null) { Console.WriteLine(why); CloseHandle(h); return 1; }
                float lf;
                using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_graphics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                using (var va = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                    lf = va.ReadSingle((int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage") + 5 * 4);
                if (!(lf > 0.001)) { Console.WriteLine("No suspension damage now."); CloseHandle(h); return 1; }
                CloseHandle(h);
                h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION | 0x0008 | 0x0020 | 0x0800, false, p.Id);
                NtSuspendProcess(h);
                try
                {
                    foreach (var s in args.Skip(3))
                    {
                        ulong ad = Convert.ToUInt64(s.Replace("0x", ""), 16); var b = new byte[4]; IntPtr got, wr;
                        if (!ReadProcessMemory(h, new IntPtr((long)ad), b, new IntPtr(4), out got)) { Console.WriteLine(s + ": unreadable"); continue; }
                        float v = BitConverter.ToSingle(b, 0);
                        if (!(Math.Abs(v - lf) <= 2e-5f || Math.Abs(v - lf * 100) <= 2e-3f)) { Console.WriteLine(s + ": " + v + " no longer matches " + lf + ", skipped"); continue; }
                        Console.WriteLine(s + ": was " + v + (WriteProcessMemory(h, new IntPtr((long)ad), new byte[4], new IntPtr(4), out wr) ? ", zeroed" : ", write failed"));
                    }
                }
                finally { NtResumeProcess(h); }
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "zerodmg")
            {
                // Experimental: zero the 5 body-damage floats (front, rear, left, right, centre, 0..100) at each listed address.
                // Each address must still look like the damage block: 5 values in 0..100, then 100 and 1 at +0x14/+0x18.
                if (game != "evo") { Console.WriteLine("EVO only."); CloseHandle(h); return 1; }
                string why = EvoReset.Problem(p); if (why != null) { Console.WriteLine(why); CloseHandle(h); return 1; }
                CloseHandle(h);
                h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION | 0x0008 | 0x0020 | 0x0800, false, p.Id);
                if (h == IntPtr.Zero) { Console.WriteLine("Can't open EVO for writing."); return 1; }
                float[] match = null;   // live telemetry damage: an address in another layout is zeroed only if it holds exactly these values
                using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_graphics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                using (var va = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                {
                    int off = (int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage");
                    match = Enumerable.Range(0, 5).Select(i => va.ReadSingle(off + i * 4)).ToArray();
                    if (match.All(x => x == 0)) match = null;
                }
                NtSuspendProcess(h);
                try
                {
                    foreach (var s in args.Skip(3))
                    {
                        ulong ad = Convert.ToUInt64(s.Replace("0x", ""), 16); var b = new byte[0x1C]; IntPtr got;
                        if (!ReadProcessMemory(h, new IntPtr((long)ad), b, new IntPtr(b.Length), out got) || (int)got != b.Length) { Console.WriteLine(s + ": unreadable"); continue; }
                        var v = Enumerable.Range(0, 7).Select(i => BitConverter.ToSingle(b, i * 4)).ToArray();
                        string vs = string.Join(" ", v.Select(x => x.ToString("G4")));
                        if (v.Take(5).Any(x => !(x >= 0 && x <= 100)) || (v[5] != 100 || v[6] != 1) && !(match != null && Enumerable.Range(0, 5).All(i => Math.Abs(v[i] - match[i] * 100) <= 0.01))) { Console.WriteLine(s + ": not the damage layout (" + vs + "), skipped"); continue; }
                        IntPtr wr;
                        bool ok = WriteProcessMemory(h, new IntPtr((long)ad), new byte[20], new IntPtr(20), out wr);
                        Console.WriteLine(s + ": was " + vs + (ok ? ", zeroed" : ", write failed"));
                    }
                }
                finally { NtResumeProcess(h); }
                CloseHandle(h);
                Thread.Sleep(500);
                Console.Out.Flush();
                return 0;
            }
            if (args.Length > 3 && (args[2] == "save" || args[2] == "restore"))
            {
                // Experimental EVO reset test. save: read each listed body record while EVO is frozen. restore: freeze EVO, check each
                // record still has the saved mass and inertia, write back position, rotation, quaternion, velocity and spin, resume.
                if (game != "evo") { Console.WriteLine("EVO only."); CloseHandle(h); return 1; }
                foreach (ProcessModule mo in p.Modules)
                    if (mo.ModuleName.IndexOf("anticheat", StringComparison.OrdinalIgnoreCase) >= 0 || mo.ModuleName.StartsWith("eac", StringComparison.OrdinalIgnoreCase) || mo.ModuleName.StartsWith("BE", StringComparison.Ordinal) && mo.ModuleName.IndexOf("Client", StringComparison.OrdinalIgnoreCase) >= 0)
                    { Console.WriteLine("Anti-cheat module " + mo.ModuleName + " is loaded: refused."); CloseHandle(h); return 1; }
                CloseHandle(h);
                h = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION | 0x0008 | 0x0020 | 0x0800, false, p.Id);   // VM_OPERATION, VM_WRITE, SUSPEND_RESUME
                if (h == IntPtr.Zero) { Console.WriteLine("Can't open EVO for writing."); return 1; }
                string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ghostcoach_evo_point_" + p.Id + ".txt");
                var addrs = args.Skip(3).Select(s => Convert.ToUInt64(s.Replace("0x", ""), 16)).ToList();
                const int Lo = -0x100, Len = 0x1E0;   // mass/inertia header through spin
                NtSuspendProcess(h);
                var report = new List<string>();
                try
                {
                    if (args[2] == "save")
                    {
                        var lines = new List<string>();
                        foreach (var ad in addrs)
                        {
                            var b = new byte[Len]; IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)ad + Lo), b, new IntPtr(Len), out got)) { report.Add(string.Format("0x{0:X} unreadable, nothing saved", ad)); lines.Clear(); break; }
                            lines.Add(string.Format("{0:X} {1}", ad, Convert.ToBase64String(b)));
                            report.Add(string.Format("0x{0:X}: mass {1:0.###}, pos {2:0.00} {3:0.00} {4:0.00}, speed {5:0.0} m/s", ad, BitConverter.ToDouble(b, 0x10),
                                BitConverter.ToDouble(b, 0x100), BitConverter.ToDouble(b, 0x108), BitConverter.ToDouble(b, 0x110),
                                Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(BitConverter.ToDouble(b, 0x1A0 + i * 8), 2)))));
                        }
                        if (lines.Count == addrs.Count) { System.IO.File.WriteAllLines(file, lines); report.Add("Saved " + lines.Count + " bodies."); }
                    }
                    else
                    {
                        if (!System.IO.File.Exists(file)) { report.Add("No saved point for this EVO process."); }
                        else
                        {
                            var saved = System.IO.File.ReadAllLines(file).Select(l => l.Split(' ')).ToDictionary(q => Convert.ToUInt64(q[0], 16), q => Convert.FromBase64String(q[1]));
                            // check every body first: same mass and inertia as saved, sane numbers now
                            bool ok = true;
                            foreach (var kv in saved)
                            {
                                var b = new byte[Len]; IntPtr got;
                                if (!ReadProcessMemory(h, new IntPtr((long)kv.Key + Lo), b, new IntPtr(Len), out got)) { ok = false; report.Add(string.Format("0x{0:X} unreadable", kv.Key)); continue; }
                                foreach (int o in new[] { 0x10, 0x38, 0x60, 0x88 })
                                    if (!(Math.Abs(BitConverter.ToDouble(b, o) - BitConverter.ToDouble(kv.Value, o)) <= Math.Abs(BitConverter.ToDouble(kv.Value, o)) * 0.05 + 1e-6)) {   // fuel tank mass drifts
                                      ok = false; report.Add(string.Format("0x{0:X} mass/inertia changed: not the same body", kv.Key)); break; }
                                double x = BitConverter.ToDouble(b, 0x100);
                                if (double.IsNaN(x) || Math.Abs(x) > 1e6) { ok = false; report.Add(string.Format("0x{0:X} position isn't a number", kv.Key)); }
                            }
                            if (!ok) report.Add("Nothing written.");
                            else
                            {
                                int n = 0;
                                foreach (var kv in saved)
                                {
                                    // position (0x100), rotation rows, quaternion, velocity, spin: bytes 0x100..0x1E0 of the saved record
                                    var part = new byte[0xE0]; Buffer.BlockCopy(kv.Value, 0x100, part, 0, 0xE0); IntPtr wr;
                                    if (WriteProcessMemory(h, new IntPtr((long)kv.Key), part, new IntPtr(part.Length), out wr) && (int)wr == part.Length) n++;
                                    else report.Add(string.Format("0x{0:X} write failed", kv.Key));
                                }
                                report.Add("Wrote " + n + " of " + saved.Count + " bodies.");
                            }
                        }
                    }
                }
                finally { NtResumeProcess(h); }
                foreach (var s in report) Console.WriteLine(s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 4 && args[2] == "ptrs")
            {
                // --mem-probe evo ptrs lo hi: every 8-byte value in writable memory pointing into [lo, hi), marked exe / heap
                ulong plo = Convert.ToUInt64(args[3].Replace("0x", ""), 16), phi = Convert.ToUInt64(args[4].Replace("0x", ""), 16);
                ulong ilo = (ulong)p.MainModule.BaseAddress.ToInt64(), ihi = ilo + (ulong)p.MainModule.ModuleMemorySize;
                var res = new List<string>(); ulong a4 = 0;
                while (a4 < 0x7FFFFFFF0000 && res.Count < 400)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a4), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && (m.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0 && (m.Protect & 0xCC) != 0)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); var b = new byte[len]; IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), b, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 8 <= (int)got; o += 8)
                            {
                                ulong v = BitConverter.ToUInt64(b, o);
                                if (v >= plo && v < phi)
                                {
                                    ulong at = c + (ulong)o;
                                    res.Add(at >= ilo && at < ihi ? string.Format("  exe+0x{0:X} -> 0x{1:X} (target+0x{2:X})", at - ilo, v, v - plo) : string.Format("  0x{0:X} -> 0x{1:X} (target+0x{2:X})", at, v, v - plo));
                                }
                            }
                        }
                    a4 = next;
                }
                Console.WriteLine(res.Count + " pointers into the range:"); foreach (var s in res) Console.WriteLine(s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "fullsnap")
            {
                // fullsnap X|R|Y : every private read-write chunk of EVO, saved twice (two full passes), plus the telemetry damage
                // fullsnap diff : values steady within each phase that moved away from R in both X and Y
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ghostcoach_full"); System.IO.Directory.CreateDirectory(dir);
                string phase = args[3];
                if (phase != "diff")
                {
                    using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_graphics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                    using (var va = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                    {
                        int off = (int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage");
                        string tl = string.Join(" ", Enumerable.Range(0, 9).Select(i => va.ReadSingle(off + i * 4).ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                        System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "tel_" + phase + ".txt"), tl); Console.WriteLine("telemetry damage: " + tl);
                    }
                    var buf = new byte[0x1000000]; long total = 0; var sw = Stopwatch.StartNew();
                    foreach (string pass in new[] { "1", "2" })
                    {
                        ulong a8 = 0; IntPtr got;
                        while (a8 < 0x7FFFFFFF0000)
                        {
                            MBI m; if (VirtualQueryEx(h, new IntPtr((long)a8), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                            ulong next = m.BaseAddress + m.RegionSize;
                            if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                                for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                                {
                                    int len = (int)Math.Min(0x1000000UL, next - c);
                                    if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got) || (long)got <= 0) continue;
                                    using (var fs = new System.IO.FileStream(System.IO.Path.Combine(dir, phase + pass + "_" + c.ToString("X") + ".bin"), System.IO.FileMode.Create)) fs.Write(buf, 0, (int)got);
                                    total += (long)got;
                                }
                            a8 = next;
                        }
                        Console.WriteLine(string.Format("pass {0}: {1} MB so far, {2:0} s", pass, total >> 20, sw.Elapsed.TotalSeconds)); Console.Out.Flush();
                    }
                    CloseHandle(h); return 0;
                }
                Func<string, double[]> tel = ph => System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "tel_" + ph + ".txt")).Split(new[] { (char)32 }).Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                double t1 = tel("X")[5], t2 = tel("Y")[5], want = t2 / t1;
                Console.WriteLine(string.Format("susp LF: damaged {0:0.####}, repaired {1:0.####}, damaged {2:0.####}; ratio {3:0.####}", t1, tel("R")[5], t2, want));
                var lin = new List<string>(); var mono = new List<string>(); int regions = 0;
                foreach (var fx in System.IO.Directory.GetFiles(dir, "X1_*.bin"))
                {
                    string key = System.IO.Path.GetFileName(fx).Substring(3);
                    var nm = new[] { "X1_", "X2_", "R1_", "R2_", "Y1_", "Y2_" }.Select(x => System.IO.Path.Combine(dir, x + key)).ToArray();
                    if (nm.Any(x => !System.IO.File.Exists(x))) continue;
                    regions++;
                    var d = nm.Select(x => System.IO.File.ReadAllBytes(x)).ToArray(); int n = d.Min(x => x.Length);
                    ulong rb = Convert.ToUInt64(System.IO.Path.GetFileNameWithoutExtension(key), 16);
                    for (int o = 0; o + 4 <= n; o += 4)
                    {
                        uint x1 = BitConverter.ToUInt32(d[0], o), r1 = BitConverter.ToUInt32(d[2], o), y1 = BitConverter.ToUInt32(d[4], o);
                        if (x1 == r1 || y1 == r1 || x1 != BitConverter.ToUInt32(d[1], o) || r1 != BitConverter.ToUInt32(d[3], o) || y1 != BitConverter.ToUInt32(d[5], o)) continue;
                        float fx_ = BitConverter.ToSingle(d[0], o), fr = BitConverter.ToSingle(d[2], o), fy = BitConverter.ToSingle(d[4], o);
                        Func<float, bool> ok = v => v == 0 || (Math.Abs(v) > 1e-6 && Math.Abs(v) < 1e6);
                        if (ok(fx_) && ok(fr) && ok(fy))
                        {
                            double d1 = fx_ - fr, d2 = fy - fr;
                            if (Math.Abs(d1) > 1e-7)
                            {
                                double ratio = d2 / d1;
                                string s = string.Format("0x{0:X} f: repaired {1:G6} dmg {2:G6} dmg {3:G6} ratio {4:0.####}", rb + (ulong)o, fr, fx_, fy, ratio);
                                if (Math.Abs(ratio - want) <= want * 0.01) lin.Add(s);
                                else if (Math.Sign(d1) == Math.Sign(d2) && Math.Abs(d2) > Math.Abs(d1) && (fr == 0 || fr == 1 || fr == 100 || fr == -1)) mono.Add(s);
                            }
                        }
                        if (o % 8 == 0 && o + 8 <= n)
                        {
                            double dx = BitConverter.ToDouble(d[0], o), dr = BitConverter.ToDouble(d[2], o), dy = BitConverter.ToDouble(d[4], o);
                            Func<double, bool> okd = v => v == 0 || (Math.Abs(v) > 1e-9 && Math.Abs(v) < 1e7);
                            if (okd(dx) && okd(dr) && okd(dy) && Math.Abs(dx - dr) > 1e-10 && Math.Abs((dy - dr) / (dx - dr) - want) <= want * 0.01 && BitConverter.ToUInt64(d[0], o) == BitConverter.ToUInt64(d[1], o))
                                lin.Add(string.Format("0x{0:X} d: repaired {1:G8} dmg {2:G8} dmg {3:G8}", rb + (ulong)o, dr, dx, dy));
                        }
                    }
                }
                Console.WriteLine(string.Format("{0} chunks in all three; {1} change in step with the damage, {2} more that grow from 0/1/100:", regions, lin.Count, mono.Count));
                foreach (var s in lin.Take(400)) Console.WriteLine("  LIN " + s);
                foreach (var s in mono.Take(400)) Console.WriteLine("  MONO " + s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "snapdmg")
            {
                // --mem-probe evo snapdmg A|B|diff. A/B: find the car's objects (bodies of type exe+0x606B390 over 100 kg), follow their
                // pointers one and two levels, and save every memory region they land in, twice a second apart, to the temp folder.
                // diff: 4-byte values steady within A and within B but different between them (damaged A, repaired B).
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ghostcoach_dmg"); System.IO.Directory.CreateDirectory(dir);
                string phase = args[3];
                if (phase == "diff4")
                {
                    // B damaged, C repaired (session restart), D damaged again: steady in each, B != C, D != C
                    var res4 = new List<string>(); int both = 0;
                    foreach (var fb1 in System.IO.Directory.GetFiles(dir, "B1_*.bin"))
                    {
                        string key = System.IO.Path.GetFileName(fb1).Substring(3);
                        var nm = new[] { "B1_", "B2_", "C1_", "C2_", "D1_", "D2_" }.Select(x => System.IO.Path.Combine(dir, x + key)).ToArray();
                        if (nm.Any(x => !System.IO.File.Exists(x))) continue;
                        both++;
                        var d = nm.Select(x => System.IO.File.ReadAllBytes(x)).ToArray();
                        int n = d.Min(x => x.Length); ulong rb = Convert.ToUInt64(System.IO.Path.GetFileNameWithoutExtension(key), 16);
                        for (int o = 0; o + 4 <= n; o += 4)
                        {
                            uint b1 = BitConverter.ToUInt32(d[0], o), b2 = BitConverter.ToUInt32(d[1], o), c1 = BitConverter.ToUInt32(d[2], o), c2 = BitConverter.ToUInt32(d[3], o), d1 = BitConverter.ToUInt32(d[4], o), d2 = BitConverter.ToUInt32(d[5], o);
                            if (b1 != b2 || c1 != c2 || d1 != d2 || b1 == c1 || d1 == c1) continue;
                            res4.Add(string.Format("0x{0:X}: float {1:G5} / {2:G5} / {3:G5}   int {4} / {5} / {6}", rb + (ulong)o, BitConverter.ToSingle(d[0], o), BitConverter.ToSingle(d[2], o), BitConverter.ToSingle(d[4], o), b1, c1, d1));
                        }
                    }
                    Console.WriteLine(string.Format("{0} regions in all three; {1} values damaged / repaired / damaged:", both, res4.Count));
                    foreach (var s in res4) Console.WriteLine("  " + s);
                    CloseHandle(h); return 0;
                }
                if (phase == "diff3")
                {
                    // A undamaged, B damaged, C after a session restart (repaired): steady in each, A == C, B different, A zero
                    var res3 = new List<string>(); int sameRegions = 0;
                    foreach (var fa in System.IO.Directory.GetFiles(dir, "A1_*.bin"))
                    {
                        string key = System.IO.Path.GetFileName(fa).Substring(3);
                        var snapNames = new[] { "A2_", "B1_", "B2_", "C1_", "C2_" }.Select(x => System.IO.Path.Combine(dir, x + key)).ToArray();
                        if (snapNames.Any(x => !System.IO.File.Exists(x))) continue;
                        sameRegions++;
                        var d = new[] { System.IO.File.ReadAllBytes(fa) }.Concat(snapNames.Select(x => System.IO.File.ReadAllBytes(x))).ToArray();
                        int n = d.Min(x => x.Length); ulong rb = Convert.ToUInt64(System.IO.Path.GetFileNameWithoutExtension(key), 16);
                        for (int o = 0; o + 4 <= n; o += 4)
                        {
                            uint a1 = BitConverter.ToUInt32(d[0], o), a2 = BitConverter.ToUInt32(d[1], o), b1 = BitConverter.ToUInt32(d[2], o), b2 = BitConverter.ToUInt32(d[3], o), c1 = BitConverter.ToUInt32(d[4], o), c2 = BitConverter.ToUInt32(d[5], o);
                            if (a1 != a2 || b1 != b2 || c1 != c2 || a1 != c1 || a1 == b1) continue;
                            res3.Add(string.Format("0x{0:X}: {1} -> {2} -> {3} | float {4:G5} -> {5:G5}", rb + (ulong)o, a1, b1, c1, BitConverter.ToSingle(d[0], o), BitConverter.ToSingle(d[2], o)));
                        }
                    }
                    Console.WriteLine(string.Format("{0} regions present in all three; {1} values back to their undamaged value after the restart:", sameRegions, res3.Count));
                    foreach (var s in res3) Console.WriteLine("  " + s);
                    CloseHandle(h); return 0;
                }
                if (phase == "diff")
                {
                    var outl = new List<string>();
                    foreach (var fa in System.IO.Directory.GetFiles(dir, "A1_*.bin"))
                    {
                        string key = System.IO.Path.GetFileName(fa).Substring(3);
                        string fa2 = System.IO.Path.Combine(dir, "A2_" + key), fb1 = System.IO.Path.Combine(dir, "B1_" + key), fb2 = System.IO.Path.Combine(dir, "B2_" + key);
                        if (!System.IO.File.Exists(fb1) || !System.IO.File.Exists(fb2) || !System.IO.File.Exists(fa2)) continue;
                        byte[] a1 = System.IO.File.ReadAllBytes(fa), a2 = System.IO.File.ReadAllBytes(fa2), b1 = System.IO.File.ReadAllBytes(fb1), b2 = System.IO.File.ReadAllBytes(fb2);
                        ulong rb = Convert.ToUInt64(System.IO.Path.GetFileNameWithoutExtension(key), 16);
                        int n = new[] { a1.Length, a2.Length, b1.Length, b2.Length }.Min();
                        for (int o = 0; o + 4 <= n; o += 4)
                        {
                            uint x1 = BitConverter.ToUInt32(a1, o), x2 = BitConverter.ToUInt32(a2, o), y1 = BitConverter.ToUInt32(b1, o), y2 = BitConverter.ToUInt32(b2, o);
                            if (x1 != x2 || y1 != y2 || x1 == y1) continue;
                            if (args.Length > 4 && args[4] == "zero")
                            {
                                // damage-like: zero before (A), a small positive value after (B), as float or double
                                float fa0 = BitConverter.ToSingle(a1, o), fb0 = BitConverter.ToSingle(b1, o);
                                bool fl = fa0 == 0 && fb0 > 1e-4 && fb0 <= 100;
                                bool db = o % 8 == 0 && o + 8 <= n && BitConverter.ToDouble(a1, o) == 0 && BitConverter.ToDouble(b1, o) > 1e-4 && BitConverter.ToDouble(b1, o) <= 100
                                          && BitConverter.ToUInt64(a2, o) == BitConverter.ToUInt64(a1, o) && BitConverter.ToUInt64(b2, o) == BitConverter.ToUInt64(b1, o);
                                if (!fl && !db) continue;
                            }
                            float fa_ = BitConverter.ToSingle(a1, o), fb_ = BitConverter.ToSingle(b1, o);
                            string dv = o % 8 == 0 ? string.Format(" | as double {0:G5} -> {1:G5}", BitConverter.ToDouble(a1, o), BitConverter.ToDouble(b1, o)) : "";
                            outl.Add(string.Format("0x{0:X}: {1} -> {2} | float {3:G5} -> {4:G5}{5}", rb + (ulong)o, x1, y1, fa_, fb_, dv));
                        }
                    }
                    Console.WriteLine(outl.Count + " values steady while damaged, steady after repair, and different:");
                    foreach (var s in outl.Take(200000)) Console.WriteLine("  " + s);
                    CloseHandle(h); return 0;
                }
                ulong ilo = (ulong)p.MainModule.BaseAddress.ToInt64(), ihi = ilo + (ulong)p.MainModule.ModuleMemorySize, vt = ilo + 0x606B390;
                var objs = new List<ulong>(); var buf = new byte[0x1000000]; ulong a8 = 0;
                while (a8 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a8), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 0x240 <= (int)got; o += 8)
                                if (BitConverter.ToUInt64(buf, o) == vt && BitConverter.ToDouble(buf, o + 0x48) > 100 || BitConverter.ToUInt64(buf, o) == ilo + 0x605B230) objs.Add(c + (ulong)o);
                        }
                    a8 = next;
                }
                // pointers out of each chassis object, then out of what they point to: collect the allocation regions
                Func<ulong, KeyValuePair<ulong, ulong>?> region = ad =>
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)ad), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) return null;
                    if (m.State != MEM_COMMIT || m.Type != 0x20000 || m.Protect != 0x04) return null;
                    return new KeyValuePair<ulong, ulong>(m.BaseAddress, m.RegionSize);
                };
                var regions = new Dictionary<ulong, ulong>(); var frontier = new List<ulong>(objs);
                for (int depth = 0; depth < 3; depth++)
                {
                    var nextF = new List<ulong>();
                    foreach (var ob in frontier.Distinct())
                    {
                        var rgn = region(ob); if (rgn == null) continue;
                        if (!regions.ContainsKey(rgn.Value.Key)) regions[rgn.Value.Key] = rgn.Value.Value;
                        if (depth == 2) continue;
                        var b = new byte[0x800]; IntPtr got;
                        if (!ReadProcessMemory(h, new IntPtr((long)ob), b, new IntPtr(b.Length), out got)) continue;
                        for (int o = 0; o + 8 <= (int)got; o += 8)
                        {
                            ulong v = BitConverter.ToUInt64(b, o);
                            if (v > 0x10000000 && v < 0x7FFFFFFFFFFF && v % 8 == 0 && (v < ilo || v >= ihi)) nextF.Add(v);
                        }
                    }
                    frontier = nextF;
                }
                long total = regions.Sum(r => (long)r.Value);
                Console.WriteLine(string.Format("{0} chassis objects, {1} regions, {2} MB", objs.Count, regions.Count, total >> 20));
                if (total > 3000L << 20) { Console.WriteLine("Too much to save; refusing."); CloseHandle(h); return 1; }
                foreach (string tag in new[] { "1", "2" })
                {
                    foreach (var r in regions)
                    {
                        var b = new byte[r.Value]; IntPtr got;
                        if (ReadProcessMemory(h, new IntPtr((long)r.Key), b, new IntPtr(b.Length), out got))
                            System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, phase + tag + "_" + r.Key.ToString("X") + ".bin"), b);
                    }
                    if (tag == "1") Thread.Sleep(1000);
                }
                Console.WriteLine("Saved snapshot " + phase + " (two copies a second apart).");
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "damage")
            {
                // --mem-probe evo damage: telemetry damage values, then every float/double in private read-write memory equal to the
                // non-zero ones (damage doesn't change by itself, so three identical checks keep the stable copies), grouped by area
                Func<float[]> dmg = () =>
                {
                    int off = (int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage");
                    using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(AcEvoSource.GfxName, System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                    using (var v = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read))
                        return Enumerable.Range(0, 9).Select(i => v.ReadSingle(off + i * 4)).ToArray();
                };
                string[] nm = { "front", "rear", "left", "right", "centre", "susp LF", "susp RF", "susp LR", "susp RR" };
                var d0 = dmg();
                Console.WriteLine("telemetry damage: " + string.Join(", ", Enumerable.Range(0, 9).Select(i => nm[i] + " " + d0[i].ToString("0.####"))));
                var want = Enumerable.Range(0, 9).Where(i => Math.Abs(d0[i]) > 1e-4).ToList();
                if (want.Count == 0) { Console.WriteLine("No damage right now: give the car a knock first."); CloseHandle(h); return 1; }
                var hits2 = new List<KeyValuePair<ulong, string>>(); ulong a7 = 0; var buf = new byte[0x1000000];
                while (a7 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a7), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            for (int o = 0; o + 8 <= (int)got; o += 4)
                            {
                                float fv = BitConverter.ToSingle(buf, o);
                                foreach (int i in want)
                                {
                                    if (fv == d0[i]) hits2.Add(new KeyValuePair<ulong, string>(c + (ulong)o, "f " + nm[i]));
                                    if (o % 8 == 0 && Math.Abs(BitConverter.ToDouble(buf, o) - d0[i]) < 1e-6) hits2.Add(new KeyValuePair<ulong, string>(c + (ulong)o, "d " + nm[i]));
                                }
                            }
                        }
                    a7 = next;
                }
                Console.WriteLine(hits2.Count + " copies of the damage values:");
                foreach (var g in hits2.GroupBy(x => x.Key >> 12).OrderByDescending(g => g.Select(x => x.Value).Distinct().Count()).Take(25))
                    Console.WriteLine(string.Format("  page 0x{0:X}000: {1}", g.Key, string.Join(", ", g.Select(x => string.Format("+0x{0:X} {1}", x.Key & 0xFFF, x.Value)))));
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "rpmfind")
            {
                // engine speed: doubles or floats equal to telemetry rpm or rpm in rad/s, in private read-write memory; kept only if they
                // follow the rpm across 15 checks (needs the revs to change: drive, or blip the throttle in neutral)
                Func<int[]> rg = () =>
                {
                    using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_physics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                    using (var v = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read)) return new[] { v.ReadInt32(20), v.ReadInt32(16) };
                };
                var cand = new List<Hit>(); ulong a6 = 0; var buf = new byte[0x1000000]; var sw6 = Stopwatch.StartNew();
                while (a6 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a6), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            double rpm = rg()[0]; if (rpm < 1500) continue;
                            double rad = rpm * Math.PI / 30;
                            for (int o = 0; o + 8 <= (int)got; o += 4)
                            {
                                float f = BitConverter.ToSingle(buf, o);
                                if (Math.Abs(f - rpm) < rpm * 0.08) cand.Add(new Hit { Addr = c + (ulong)o, Dbl = false, Gap = 0 });
                                else if (Math.Abs(f - rad) < rad * 0.08) cand.Add(new Hit { Addr = c + (ulong)o, Dbl = false, Gap = 1 });
                                if (o % 8 == 0)
                                {
                                    double d = BitConverter.ToDouble(buf, o);
                                    if (Math.Abs(d - rpm) < rpm * 0.08) cand.Add(new Hit { Addr = c + (ulong)o, Dbl = true, Gap = 0 });
                                    else if (Math.Abs(d - rad) < rad * 0.08) cand.Add(new Hit { Addr = c + (ulong)o, Dbl = true, Gap = 1 });
                                }
                            }
                        }
                    a6 = next;
                }
                Console.WriteLine(string.Format("{0} candidates in {1:0} s", cand.Count, sw6.Elapsed.TotalSeconds));
                var seenRpm = new HashSet<int>();
                for (int pass = 0; pass < 15 && cand.Count > 0; pass++)
                {
                    Thread.Sleep(400);
                    var rgv = rg(); double rpm = rgv[0], rad = rpm * Math.PI / 30; seenRpm.Add(rgv[0] / 250);
                    var keep = new List<Hit>(); var b8 = new byte[8];
                    foreach (var c in cand)
                    {
                        IntPtr got; if (!ReadProcessMemory(h, new IntPtr((long)c.Addr), b8, new IntPtr(8), out got)) continue;
                        double v = c.Dbl ? BitConverter.ToDouble(b8, 0) : BitConverter.ToSingle(b8, 0), want = c.Gap == 0 ? rpm : rad;
                        if (Math.Abs(v - want) < Math.Max(want * 0.03, 15 * (c.Gap == 0 ? 1 : Math.PI / 30))) keep.Add(c);
                    }
                    cand = keep;
                    Console.WriteLine(string.Format("check {0}: {1} rpm, gear {2}, {3} left", pass + 1, rgv[0], rgv[1] - 1, cand.Count));
                }
                Console.WriteLine(seenRpm.Count < 4 ? "The revs barely changed: run again while revving." : "Revs varied enough.");
                foreach (var c in cand.Take(40))
                {
                    var b = new byte[0x80]; IntPtr got; ReadProcessMemory(h, new IntPtr((long)c.Addr - 0x40), b, new IntPtr(0x80), out got);
                    Console.WriteLine(string.Format("  0x{0:X} {1} {2}; ints around: {3}", c.Addr, c.Dbl ? "double" : "float", c.Gap == 0 ? "rpm" : "rad/s",
                        string.Join(" ", Enumerable.Range(0, 32).Select(i => BitConverter.ToInt32(b, i * 4)).Select(i => Math.Abs(i) < 100 ? i.ToString() : "."))));
                }
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "vtscan")
            {
                // --mem-probe evo vtscan rva: every object whose first 8 bytes are exe+rva and that holds a body record at +0x138
                ulong ilo = (ulong)p.MainModule.BaseAddress.ToInt64();
                ulong vt = ilo + Convert.ToUInt64(args[3].Replace("0x", ""), 16);
                var sw5 = Stopwatch.StartNew(); long readB = 0; var found = new List<string>(); ulong a5 = 0; var buf = new byte[0x1000000];
                while (a5 < 0x7FFFFFFF0000)
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a5), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && m.Type == 0x20000 && m.Protect == 0x04)   // private read-write only
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL, next - c); IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), buf, new IntPtr(len), out got)) continue;
                            readB += (long)got;
                            for (int o = 0; o + 0x220 <= (int)got; o += 8)
                            {
                                if (BitConverter.ToUInt64(buf, o) != vt) continue;
                                double x = BitConverter.ToDouble(buf, o + 0x138), y = BitConverter.ToDouble(buf, o + 0x140), z = BitConverter.ToDouble(buf, o + 0x148);
                                double qn = 0; for (int i = 0; i < 4; i++) { double q = BitConverter.ToDouble(buf, o + 0x1B8 + i * 8); qn += q * q; }
                                found.Add(string.Format("  0x{0:X}: pos {1:0.00} {2:0.00} {3:0.00}, mass {4:0.###}, quat ok {5}", c + (ulong)o, x, y, z, BitConverter.ToDouble(buf, o + 0x48), Math.Abs(qn - 1) < 0.01));
                            }
                        }
                    a5 = next;
                }
                Console.WriteLine(string.Format("{0} objects in {1:0.0} s ({2} MB read):", found.Count, sw5.Elapsed.TotalSeconds, readB >> 20));
                foreach (var s in found.Take(60)) Console.WriteLine(s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "pausefind")
            {
                // EVO's physics page stops counting while the game is paused. Snapshot EVO's own writable data each time it settles
                // paused or running, then keep bytes that are one value every time running and another every time paused.
                var mod = p.MainModule; ulong lo = (ulong)mod.BaseAddress.ToInt64(), hi = lo + (ulong)mod.ModuleMemorySize;
                var ranges = new List<KeyValuePair<ulong, int>>();
                for (ulong a3 = lo; a3 < hi; )
                {
                    MBI m; if (VirtualQueryEx(h, new IntPtr((long)a3), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    if (m.State == MEM_COMMIT && (m.Protect & 0xCC) != 0 && (m.Protect & PAGE_GUARD) == 0) ranges.Add(new KeyValuePair<ulong, int>(m.BaseAddress, (int)m.RegionSize));
                    a3 = m.BaseAddress + m.RegionSize;
                }
                Console.WriteLine(string.Format("EVO writable data: {0} ranges, {1} KB. Pause and unpause the game a few times (2 s each).", ranges.Count, ranges.Sum(r => r.Value) >> 10));
                Func<byte[]> snap = () =>
                {
                    var all = new byte[ranges.Sum(r => r.Value)]; int at = 0;
                    foreach (var r in ranges) { var b = new byte[r.Value]; IntPtr got; ReadProcessMemory(h, new IntPtr((long)r.Key), b, new IntPtr(r.Value), out got); Buffer.BlockCopy(b, 0, all, at, r.Value); at += r.Value; }
                    return all;
                };
                Func<int> packet = () =>
                {
                    try
                    {
                        using (var mm = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Local\\acevo_pmf_physics", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read))
                        using (var v = mm.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read)) return v.ReadInt32(0);
                    }
                    catch { return int.MinValue; }
                };
                var paused = new List<byte[]>(); var running = new List<byte[]>();
                var sw3 = Stopwatch.StartNew(); bool? last = null; int lastPk = packet(); var since = Stopwatch.StartNew();
                while (sw3.ElapsedMilliseconds < 120000 && (paused.Count < 3 || running.Count < 3))
                {
                    Thread.Sleep(250);
                    int pk = packet(); bool isPaused = pk == lastPk; lastPk = pk;
                    if (last != isPaused) { last = isPaused; since.Restart(); continue; }
                    if (since.ElapsedMilliseconds < 700 || since.ElapsedMilliseconds > 1100) continue;
                    var list = isPaused ? paused : running;
                    if (list.Count < 3) { list.Add(snap()); Console.WriteLine((isPaused ? "paused" : "running") + " snapshot " + list.Count); }
                }
                if (paused.Count == 0 || running.Count == 0) { Console.WriteLine("Need at least one paused and one running snapshot."); CloseHandle(h); return 1; }
                var found = new List<string>();
                for (int i = 0; i < paused[0].Length && found.Count < 40; i++)
                {
                    byte pv = paused[0][i], rv = running[0][i];
                    if (pv == rv || paused.Any(s => s[i] != pv) || running.Any(s => s[i] != rv)) continue;
                    int at = i; ulong addr = 0;
                    foreach (var r in ranges) { if (at < r.Value) { addr = r.Key + (ulong)at; break; } at -= r.Value; }
                    found.Add(string.Format("  rva 0x{0:X}: running {1}, paused {2}", addr - lo, rv, pv));
                }
                Console.WriteLine(string.Format("{0} paused / {1} running snapshots; bytes that flip with pause:", paused.Count, running.Count));
                foreach (var s in found) Console.WriteLine(s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "bodyscan")
            {
                // full sweep for rigid-body records near the car: doubles x,y,z then three padded rotation rows and a unit quaternion
                var all = new List<string>(); ulong a2 = 0; var sw2 = Stopwatch.StartNew();
                while (a2 < 0x7FFFFFFF0000)
                {
                    MBI m;
                    if (VirtualQueryEx(h, new IntPtr((long)a2), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    if (m.State == MEM_COMMIT && (m.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0 && (m.Protect & 0xCC) != 0)
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL + 0x200, next - c);
                            var b = new byte[len]; IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), b, new IntPtr(len), out got)) continue;
                            var now = Quick(src) ?? pos;
                            for (int o = 0x100; o + 0xE0 <= (int)got; o += 8)
                            {
                                double x = BitConverter.ToDouble(b, o);
                                if (!(Math.Abs(x - now[0]) <= 8)) continue;   // also drops NaN
                                if (!(Math.Abs(BitConverter.ToDouble(b, o + 16) - now[1]) <= 8)) continue;
                                Func<int, double> D = k => BitConverter.ToDouble(b, o + k);
                                bool ok = true;
                                foreach (int r in new[] { 0x20, 0x40, 0x60 }) { double n = D(r) * D(r) + D(r + 8) * D(r + 8) + D(r + 16) * D(r + 16); if (!(Math.Abs(n - 1) <= 0.01)) ok = false; }
                                double qn = D(0x80) * D(0x80) + D(0x88) * D(0x88) + D(0x90) * D(0x90) + D(0x98) * D(0x98);
                                if (!ok || !(Math.Abs(qn - 1) <= 0.01)) continue;
                                all.Add(string.Format("0x{0:X}: pos {1:0.00} {2:0.00} {3:0.00}, vel {4:0.00} {5:0.00} {6:0.00}, mass {7:0.###}, inertia {8:0.###} {9:0.###} {10:0.###}",
                                    c + (ulong)o, D(0), D(8), D(16), D(0xA0), D(0xA8), D(0xB0), D(-0xF0), D(-0xC8), D(-0xA0), D(-0x78)));
                            }
                        }
                    a2 = next;
                }
                Console.WriteLine(string.Format("{0} body records near the car ({1:0} s):", all.Count, sw2.Elapsed.TotalSeconds));
                foreach (var s in all) Console.WriteLine("  " + s);
                CloseHandle(h); return 0;
            }
            if (args.Length > 2 && args[2] == "structs")
            {
                // every cached position copy laid out like a rigid body: rotation rows at +0x20/+0x40/+0x60, unit quaternion +0x80,
                // velocity +0xA0, spin +0xC0; mass at -0xF0 and inertia diagonal at -0xC8/-0xA0/-0x78 (as seen on the chassis)
                string cache = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ghostcoach_memprobe_" + p.Id + ".txt");
                if (!System.IO.File.Exists(cache)) { Console.WriteLine("Run the scan first."); CloseHandle(h); return 1; }
                var vel = game == "evo" ? EvoVelocity() : null;
                var seenB = new HashSet<ulong>();
                foreach (var line in System.IO.File.ReadAllLines(cache))
                {
                    var q = line.Split(' '); if (q[1] != "d") continue;
                    ulong ad = Convert.ToUInt64(q[0], 16);
                    if (!seenB.Add(ad)) continue;
                    var b = new byte[0x1E0]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(ad - 0x100)), b, new IntPtr(b.Length), out got)) continue;
                    Func<int, double> D = o => BitConverter.ToDouble(b, 0x100 + o);
                    double[][] R = { new[] { D(0x20), D(0x28), D(0x30) }, new[] { D(0x40), D(0x48), D(0x50) }, new[] { D(0x60), D(0x68), D(0x70) } };
                    bool ortho = R.All(r => Math.Abs(r.Sum(x => x * x) - 1) < 0.01) && Math.Abs(R[0][0] * R[1][0] + R[0][1] * R[1][1] + R[0][2] * R[1][2]) < 0.01;
                    double qn = D(0x80) * D(0x80) + D(0x88) * D(0x88) + D(0x90) * D(0x90) + D(0x98) * D(0x98);
                    if (!ortho || Math.Abs(qn - 1) > 0.01) continue;
                    Console.WriteLine(string.Format("0x{0:X} {1}: pos {2:0.00} {3:0.00} {4:0.00}, vel {5:0.00} {6:0.00} {7:0.00}, spin {8:0.00} {9:0.00} {10:0.00}, mass {11:0.###}, inertia {12:0.###} {13:0.###} {14:0.###}",
                        ad, q[3], D(0), D(8), D(16), D(0xA0), D(0xA8), D(0xB0), D(0xC0), D(0xC8), D(0xD0), D(-0xF0), D(-0xC8), D(-0xA0), D(-0x78)));
                }
                if (vel != null) Console.WriteLine(string.Format("telemetry velocity {0:0.00} {1:0.00} {2:0.00}", vel[0], vel[1], vel[2]));
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "fdump")
            {
                foreach (var s in args.Skip(3))
                {
                    ulong ad = Convert.ToUInt64(s.Replace("0x", ""), 16); var b = new byte[0x100]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(ad - 0x40)), b, new IntPtr(b.Length), out got)) { Console.WriteLine(s + ": unreadable"); continue; }
                    var sb = new System.Text.StringBuilder(s + " floats from -0x40:");
                    for (int i = 0; i < b.Length; i += 4) { if (i % 32 == 0) sb.Append("\n   " + (i - 0x40).ToString("+0;-0") + ":"); float v = BitConverter.ToSingle(b, i); sb.Append(" " + (float.IsNaN(v) || Math.Abs(v) > 1e7 || (v != 0 && Math.Abs(v) < 1e-7) ? "~" : v.ToString("0.####"))); }
                    Console.WriteLine(sb.ToString());
                }
                CloseHandle(h); return 0;
            }
            if (args.Length > 3 && args[2] == "dump")
            {
                // --mem-probe evo dump addr [addr...]: doubles from -0x100 to +0x300 around each address, with telemetry velocity
                var vel = game == "evo" ? EvoVelocity() : null;
                if (vel != null) Console.WriteLine(string.Format("telemetry velocity {0:0.00} {1:0.00} {2:0.00}, speed {3:0.00} m/s", vel[0], vel[1], vel[2], vel[3]));
                foreach (var s in args.Skip(3))
                {
                    ulong ad = Convert.ToUInt64(s.Replace("0x", ""), 16);
                    var b = new byte[0x400]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(ad - 0x100)), b, new IntPtr(b.Length), out got)) { Console.WriteLine(s + ": unreadable"); continue; }
                    var sb = new System.Text.StringBuilder(s + ":");
                    for (int i = 0; i < b.Length; i += 8)
                    {
                        if (i % 64 == 0) sb.Append("\n   " + (i < 0x100 ? "-0x" + (0x100 - i).ToString("X") : "+0x" + (i - 0x100).ToString("X")) + ":");
                        double v = BitConverter.ToDouble(b, i);
                        sb.Append(" " + (double.IsNaN(v) || Math.Abs(v) > 1e9 || (v != 0 && Math.Abs(v) < 1e-9) ? "~" + BitConverter.ToUInt64(b, i).ToString("X") : v.ToString("0.####")));
                    }
                    Console.WriteLine(sb.ToString());
                }
                CloseHandle(h); return 0;
            }
            try
            {
                ulong imgLo = (ulong)p.MainModule.BaseAddress.ToInt64(), imgHi = imgLo + (ulong)p.MainModule.ModuleMemorySize;
                Console.WriteLine(string.Format("{0} pid {1}, telemetry x {2:0.00} z {3:0.00}", p.ProcessName, p.Id, pos[0], pos[1]));
                string cache = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ghostcoach_memprobe_" + p.Id + ".txt");
                var hits = new List<Hit>();
                bool cached = System.IO.File.Exists(cache);
                if (cached)
                    foreach (var line in System.IO.File.ReadAllLines(cache))
                    { var q = line.Split(' '); hits.Add(new Hit { Addr = Convert.ToUInt64(q[0], 16), Dbl = q[1] == "d", Gap = int.Parse(q[2]), Region = q[3] }); }
                // pass 1: every float / double x with z 4, 8 or 16 bytes later, within 60 m (the car moves while scanning)
                ulong a = cached ? 0x7FFFFFFF0000UL : 0; long scanned = 0; var sw = Stopwatch.StartNew();
                while (a < 0x7FFFFFFF0000)
                {
                    MBI m;
                    if (VirtualQueryEx(h, new IntPtr((long)a), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                    ulong next = m.BaseAddress + m.RegionSize;
                    bool ok = m.State == MEM_COMMIT && (m.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0 && (m.Protect & 0xCC) != 0;  // writable
                    if (ok)
                    {
                        string region = m.BaseAddress >= imgLo && m.BaseAddress < imgHi ? "exe" : m.Type == 0x20000 ? "private" : m.Type == 0x40000 ? "mapped" : "image";
                        for (ulong c = m.BaseAddress; c < next; c += 0x1000000)
                        {
                            int len = (int)Math.Min(0x1000000UL + 32, next - c);
                            var b = new byte[len]; IntPtr got;
                            if (!ReadProcessMemory(h, new IntPtr((long)c), b, new IntPtr(len), out got)) continue;
                            scanned += len;
                            var now = Quick(src) ?? pos;
                            double x = now[0], z = now[1];
                            for (int o = 0; o + 24 <= (int)got; o += 4)
                            {
                                float fx = BitConverter.ToSingle(b, o);
                                if (Math.Abs(fx - x) < 60)
                                    foreach (int gap in new[] { 4, 8 })
                                        if (Math.Abs(BitConverter.ToSingle(b, o + gap) - z) < 60 && Math.Abs(fx) > 1)
                                            hits.Add(new Hit { Addr = c + (ulong)o, Dbl = false, Gap = gap, Region = region });
                                if (o % 8 == 0)
                                {
                                    double dx = BitConverter.ToDouble(b, o);
                                    if (Math.Abs(dx - x) < 60 && Math.Abs(dx) > 1)
                                        foreach (int gap in new[] { 8, 16 })
                                            if (Math.Abs(BitConverter.ToDouble(b, o + gap) - z) < 60)
                                                hits.Add(new Hit { Addr = c + (ulong)o, Dbl = true, Gap = gap, Region = region });
                                }
                            }
                        }
                    }
                    a = next;
                    if (sw.ElapsedMilliseconds / 5000 != (sw.ElapsedMilliseconds - 1) / 5000 || scanned >> 30 != (scanned - (long)m.RegionSize) >> 30)
                        Console.WriteLine(string.Format("  ... {0} MB read, {1:0} s, {2} candidates", scanned >> 20, sw.Elapsed.TotalSeconds, hits.Count));
                }
                Console.WriteLine(string.Format("pass 1: {0} MB in {1:0.0} s, {2} candidates", scanned >> 20, sw.Elapsed.TotalSeconds, hits.Count));
                // refine: 12 checks over 6 s, each right after a fresh telemetry sample; keep copies within 3 m every time
                for (int pass = 0; pass < 12 && hits.Count > 0; pass++)
                {
                    Thread.Sleep(500);
                    var now = Pos(src); if (now == null) break;
                    var keep = new List<Hit>();
                    foreach (var hh in hits)
                    {
                        var b = new byte[24]; IntPtr got;
                        if (!ReadProcessMemory(h, new IntPtr((long)hh.Addr), b, new IntPtr(24), out got)) continue;
                        double x = hh.Dbl ? BitConverter.ToDouble(b, 0) : BitConverter.ToSingle(b, 0);
                        double z = hh.Dbl ? BitConverter.ToDouble(b, hh.Gap) : BitConverter.ToSingle(b, hh.Gap);
                        if (Math.Abs(x - now[0]) > 3 || Math.Abs(z - now[1]) > 3) continue;
                        if (pass == 0) hh.FirstX = x; else if (Math.Abs(x - hh.FirstX) > 0.5) hh.Moved++;
                        keep.Add(hh);
                    }
                    hits = keep;
                    Console.WriteLine(string.Format("check {0}: telemetry x {1:0.0} z {2:0.0}, {3} copies left", pass + 1, now[0], now[1], hits.Count));
                }
                if (!cached || hits.Count > 0) System.IO.File.WriteAllLines(cache, hits.Where(x => x.Moved > 0).Select(x => string.Format("{0:X} {1} {2} {3}", x.Addr, x.Dbl ? "d" : "f", x.Gap, x.Region)));
                bool moving = hits.Any(x => x.Moved > 0);
                Console.WriteLine(moving ? "Car moved during the checks: copies marked live follow it." : "Car didn't move: run again while driving to tell live copies from stale ones.");
                foreach (var g in hits.GroupBy(x => x.Region))
                    Console.WriteLine(string.Format("{0}: {1} copies ({2} live)", g.Key, g.Count(), g.Count(x => x.Moved > 0)));
                foreach (var hh in hits.OrderByDescending(x => x.Moved).ThenBy(x => x.Addr).Take(60))
                    Console.WriteLine(string.Format("  0x{0:X} {1} z at +{2} {3}{4}", hh.Addr, hh.Dbl ? "double" : "float", hh.Gap, hh.Region, hh.Moved > 0 ? " live" : ""));
                if (game == "evo") Bodies(h, hits);
                // every live double copy with its neighbourhood: a physics body is position next to a rotation matrix and velocities
                var dbl = hits.Where(x => x.Dbl && x.Moved > 0).OrderBy(x => x.Addr).ToList();
                Console.WriteLine(dbl.Count + " live double copies:");
                foreach (var hh in dbl)
                {
                    var b = new byte[0x140]; IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr((long)(hh.Addr - 0xA0)), b, new IntPtr(b.Length), out got)) continue;
                    var sb = new System.Text.StringBuilder(string.Format("0x{0:X}:", hh.Addr));
                    for (int i = 0; i < b.Length; i += 8)
                    {
                        if (i % 64 == 0) sb.Append("\n   " + (i - 0xA0 < 0 ? "-0x" + (0xA0 - i).ToString("X") : "+0x" + (i - 0xA0).ToString("X")) + ":");
                        double v = BitConverter.ToDouble(b, i);
                        sb.Append(" " + (double.IsNaN(v) || Math.Abs(v) > 1e9 || (v != 0 && Math.Abs(v) < 1e-9) ? "~" : v.ToString("0.###")));
                    }
                    Console.WriteLine(sb.ToString());
                }
                return 0;
            }
            finally { CloseHandle(h); src.Dispose(); }
        }
    }
}
