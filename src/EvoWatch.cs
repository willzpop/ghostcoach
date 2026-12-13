// Research tool (offline AC EVO only): find the code that writes a value, using one hardware data watchpoint.
// --mem-probe evo watch gfx:<field index> [seconds]   watch EVO's own copy of the telemetry page, car_damage[index]
// --mem-probe evo watch <hex address> [seconds]      watch any address (4 bytes)
// Attaches as a debugger for a few seconds, sets DR0 on every thread, records the threads that write there (instruction
// address, registers, nearby code bytes, return addresses on the stack), clears DR0 everywhere and detaches. EVO keeps running.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GhostCoach
{
    public static class EvoWatch
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DebugActiveProcess(int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DebugActiveProcessStop(int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DebugSetProcessKillOnExit(bool kill);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WaitForDebugEvent(IntPtr evt, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ContinueDebugEvent(int pid, int tid, uint status);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenThread(uint access, bool inherit, int tid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetThreadContext(IntPtr h, IntPtr ctx);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetThreadContext(IntPtr h, IntPtr ctx);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint SuspendThread(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, [Out] byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, IntPtr len);
        [StructLayout(LayoutKind.Sequential)]
        struct MBI { public ulong BaseAddress, AllocationBase; public uint AllocationProtect, __a; public ulong RegionSize; public uint State, Protect, Type, __b; }

        const uint DBG_CONTINUE = 0x00010002, DBG_EXCEPTION_NOT_HANDLED = 0x80010001;
        const uint THREAD_ALL = 0x001F03FF;
        const int CTX_FLAGS = 0x30, CTX_DR0 = 0x48, CTX_DR6 = 0x68, CTX_DR7 = 0x70, CTX_RAX = 0x78, CTX_RSP = 0x98, CTX_RIP = 0xF8, CTX_XMM0 = 0x1A0, CTX_SIZE = 0x4D0;
        const uint CONTEXT_FULL_DEBUG = 0x10000B | 0x10;   // AMD64 control + integer + floating point + debug registers
        static readonly string[] Gpr = { "rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15" };

        static IntPtr _ctxMem, _ctx;   // CONTEXT must be 16-byte aligned

        static ulong Q(int off) { return (ulong)Marshal.ReadInt64(_ctx, off); }
        static void SetQ(int off, ulong v) { Marshal.WriteInt64(_ctx, off, (long)v); }

        /// Sets (addr != 0) or clears (addr == 0) DR0 on one thread. The thread must be stopped (inside a debug event).
        static bool SetDr0(IntPtr th, ulong addr) { return SetDr(th, 0, addr); }

        /// Sets (addr != 0) or clears (addr == 0) debug register slot 0..3 on one thread: break on 4-byte writes.
        static bool SetDr(IntPtr th, int slot, ulong addr)
        {
            Marshal.WriteInt32(_ctx, CTX_FLAGS, unchecked((int)0x100010));
            if (!GetThreadContext(th, _ctx)) return false;
            ulong dr7 = Q(CTX_DR7) & ~((3UL << (2 * slot)) | (0xFUL << (16 + 4 * slot)));
            SetQ(CTX_DR0 + slot * 8, addr);
            if (addr != 0) dr7 |= (1UL << (2 * slot)) | (1UL << (16 + 4 * slot)) | (3UL << (18 + 4 * slot));
            SetQ(CTX_DR7, dr7); SetQ(CTX_DR6, 0);
            return SetThreadContext(th, _ctx);
        }

        /// EVO's own mapped view of the telemetry graphics page: the mapped region whose bytes best match ours.
        static ulong FindGfxView(IntPtr h, out int size)
        {
            byte[] mine;
            using (var m = MemoryMappedFile.OpenExisting(AcEvoSource.GfxName, MemoryMappedFileRights.Read))
            using (var v = m.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
            {
                int len = Marshal.SizeOf(typeof(AcEvoGraphics)); mine = new byte[len]; v.ReadArray(0, mine, 0, len);
            }
            size = mine.Length;
            ulong best = 0; int bestScore = 0, a8 = 0; ulong a = 0;
            while (a < 0x7FFFFFFF0000)
            {
                MBI m; if (VirtualQueryEx(h, new IntPtr((long)a), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) break;
                if (m.State == 0x1000 && m.Type == 0x40000 && m.RegionSize >= (ulong)mine.Length && m.RegionSize <= 0x200000)
                {
                    var b = new byte[mine.Length]; IntPtr got;
                    if (ReadProcessMemory(h, new IntPtr((long)m.BaseAddress), b, new IntPtr(b.Length), out got) && (int)got == b.Length)
                    {
                        int score = 0; for (int i = 0; i < b.Length; i++) if (b[i] == mine[i]) score++;
                        if (score > bestScore) { bestScore = score; best = m.BaseAddress; }
                    }
                }
                a = m.BaseAddress + m.RegionSize; a8++;
            }
            return bestScore > mine.Length * 9 / 10 ? best : 0;
        }

        public static int Run(Process p, string[] args)
        {
            string why = EvoReset.Problem(p); if (why != null) { Console.WriteLine(why); return 1; }
            if (args.Length < 4) { Console.WriteLine("watch gfx:<index> | watch <hex address>"); return 1; }
            int seconds = args.Length > 4 ? int.Parse(args[4]) : 6;
            int chainReg = -1; ulong chainOff = 0, chainAt = 0; int chainHits = 0;
            if (args.Length > 7 && args[5] == "chain") { chainReg = Array.IndexOf(Gpr, args[6]); chainOff = Convert.ToUInt64(args[7].Replace("0x", ""), 16); }
            IntPtr h = OpenProcess(0x0010 | 0x0400, false, p.Id);
            var mods = new List<KeyValuePair<string, ulong[]>>();
            foreach (ProcessModule mo in p.Modules) mods.Add(new KeyValuePair<string, ulong[]>(mo.ModuleName, new[] { (ulong)mo.BaseAddress.ToInt64(), (ulong)mo.ModuleMemorySize }));
            Func<ulong, string> Where = x =>
            {
                foreach (var kv in mods) if (x >= kv.Value[0] && x < kv.Value[0] + kv.Value[1]) return kv.Key + "+0x" + (x - kv.Value[0]).ToString("X");
                return null;
            };
            ulong target;
            if (args[3].StartsWith("gfx:"))
            {
                int size; ulong view = FindGfxView(h, out size);
                if (view == 0) { Console.WriteLine("Couldn't find EVO's copy of the telemetry page."); CloseHandle(h); return 1; }
                int idx = int.Parse(args[3].Substring(4));
                target = view + (ulong)(int)Marshal.OffsetOf(typeof(AcEvoGraphics), "car_damage") + (ulong)(idx * 4);
                Console.WriteLine(string.Format("EVO's telemetry page at 0x{0:X}; watching car_damage[{1}] at 0x{2:X}", view, idx, target));
            }
            else target = Convert.ToUInt64(args[3].Replace("0x", ""), 16);

            _ctxMem = Marshal.AllocHGlobal(CTX_SIZE + 16);
            _ctx = new IntPtr((_ctxMem.ToInt64() + 15) & ~15L);
            IntPtr evt = Marshal.AllocHGlobal(256);
            var threads = new Dictionary<int, IntPtr>();
            var hits = new Dictionary<ulong, int>(); var report = new List<string>();
            if (!DebugActiveProcess(p.Id)) { Console.WriteLine("Couldn't attach: error " + Marshal.GetLastWin32Error()); CloseHandle(h); return 1; }
            DebugSetProcessKillOnExit(false);   // if this tool dies, EVO keeps running
            bool armed = false, cleared = false; var sw = Stopwatch.StartNew(); int total = 0;
            try
            {
                while (sw.Elapsed.TotalSeconds < seconds + 3)
                {
                    if (!WaitForDebugEvent(evt, 200)) continue;
                    int code = Marshal.ReadInt32(evt, 0), tid = Marshal.ReadInt32(evt, 8);
                    uint cont = DBG_CONTINUE;
                    if (code == 3)   // CREATE_PROCESS: close the file handle
                    { IntPtr f = Marshal.ReadIntPtr(evt, 16); if (f != IntPtr.Zero) CloseHandle(f); }
                    else if (code == 6)   // LOAD_DLL
                    { IntPtr f = Marshal.ReadIntPtr(evt, 16); if (f != IntPtr.Zero) CloseHandle(f); }
                    else if (code == 2 && armed)   // CREATE_THREAD: arm the new thread too
                    {
                        IntPtr th = OpenThread(THREAD_ALL, false, tid);
                        if (th != IntPtr.Zero) { threads[tid] = th; SetDr0(th, target); }
                    }
                    else if (code == 1)   // EXCEPTION
                    {
                        uint ex = (uint)Marshal.ReadInt32(evt, 16); bool first = Marshal.ReadInt32(evt, 16 + 152) != 0;
                        if (ex == 0x80000003 && !armed)   // the attach breakpoint: every thread is stopped now, arm them all
                        {
                            p.Refresh();
                            foreach (ProcessThread t in p.Threads)
                            {
                                IntPtr th = OpenThread(THREAD_ALL, false, t.Id);
                                if (th == IntPtr.Zero) continue;
                                threads[t.Id] = th;
                                SetDr0(th, target);
                            }
                            armed = true; sw.Restart();
                            Console.WriteLine("Armed " + threads.Count + " threads for " + seconds + " s."); Console.Out.Flush();
                        }
                        else if (ex == 0x80000004 && armed)   // SINGLE_STEP from our watchpoint
                        {
                            IntPtr th; if (!threads.TryGetValue(tid, out th)) { th = OpenThread(THREAD_ALL, false, tid); threads[tid] = th; }
                            Marshal.WriteInt32(_ctx, CTX_FLAGS, unchecked((int)CONTEXT_FULL_DEBUG));
                            ulong dr6 = 0;
                            if (GetThreadContext(th, _ctx)) dr6 = Q(CTX_DR6);
                            if ((dr6 & 2) != 0 && chainAt != 0) chainHits++;
                            if ((dr6 & 1) != 0 && chainReg >= 0)
                            {
                                // first watchpoint fired: move the second one to <reg>+<off> on every thread (all are stopped now)
                                ulong next = Q(CTX_RAX + chainReg * 8) + chainOff;
                                if (next != chainAt)
                                {
                                    chainAt = next;
                                    report.Add(string.Format("chain: {0}=0x{1:X}, second watchpoint now on 0x{2:X}\n", Gpr[chainReg], next - chainOff, next));
                                    foreach (var t2 in threads.Values) SetDr(t2, 1, chainAt);
                                    Marshal.WriteInt32(_ctx, CTX_FLAGS, unchecked((int)CONTEXT_FULL_DEBUG)); GetThreadContext(th, _ctx);
                                }
                                Marshal.WriteInt32(_ctx, CTX_FLAGS, unchecked((int)0x100010)); GetThreadContext(th, _ctx);
                                SetQ(CTX_DR6, 0); SetThreadContext(th, _ctx);
                            }
                            else if ((dr6 & 3) != 0)
                            {
                                Marshal.WriteInt32(_ctx, CTX_FLAGS, unchecked((int)CONTEXT_FULL_DEBUG)); GetThreadContext(th, _ctx);
                                total++;
                                ulong rip = Q(CTX_RIP); int n; hits.TryGetValue(rip, out n); hits[rip] = n + 1;
                                if (n < 2 || chainReg >= 0 && n < 4)   // full detail for the first two hits of each writer
                                {
                                    var sb = new StringBuilder();
                                    sb.AppendLine(string.Format("{4}hit {0} thread {1}: after instruction ending at 0x{2:X} ({3})", total, tid, rip, Where(rip) ?? "?", (dr6 & 2) != 0 ? "SECOND " : ""));
                                    for (int i = 0; i < 16; i++) sb.Append(string.Format("  {0}=0x{1:X}", Gpr[i], Q(CTX_RAX + i * 8))).Append(i % 4 == 3 ? "\n" : "");
                                    sb.Append("  xmm:");
                                    for (int i = 0; i < 8; i++) sb.Append(string.Format(" x{0}={1:G6}/{2:G6}", i, BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(_ctx, CTX_XMM0 + i * 16)), 0), BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(_ctx, CTX_XMM0 + i * 16 + 4)), 0)));
                                    sb.AppendLine();
                                    var code0 = new byte[96]; IntPtr got;
                                    if (ReadProcessMemory(h, new IntPtr((long)rip - 80), code0, new IntPtr(96), out got))
                                        sb.AppendLine("  code rip-80..rip+16: " + BitConverter.ToString(code0).Replace("-", " "));
                                    var stack = new byte[0x400];
                                    if (ReadProcessMemory(h, new IntPtr((long)Q(CTX_RSP)), stack, new IntPtr(stack.Length), out got))
                                    {
                                        var rets = new List<string>();
                                        for (int o = 0; o + 8 <= (int)got && rets.Count < 10; o += 8) { string w = Where(BitConverter.ToUInt64(stack, o)); if (w != null && !w.StartsWith("ntdll") && !w.StartsWith("KERNEL")) rets.Add("[rsp+0x" + o.ToString("X") + "] " + w); }
                                        sb.AppendLine("  stack: " + string.Join(", ", rets));
                                    }
                                    report.Add(sb.ToString());
                                }
                                SetQ(CTX_DR6, 0); SetThreadContext(th, _ctx);
                            }
                            else cont = DBG_EXCEPTION_NOT_HANDLED;
                        }
                        else if (ex != 0x80000003) cont = DBG_EXCEPTION_NOT_HANDLED;   // the game's own exceptions go back to the game
                        if (!first && ex != 0x80000004 && ex != 0x80000003) cont = DBG_EXCEPTION_NOT_HANDLED;
                    }
                    if (armed && (sw.Elapsed.TotalSeconds >= seconds || total >= 40 || chainReg >= 0 && chainHits >= 12))
                    {
                        // still inside this debug event, so every thread is stopped: clear DR0 everywhere, then let go
                        foreach (var th in threads.Values) { SetDr0(th, 0); SetDr(th, 1, 0); }
                        cleared = true;
                        ContinueDebugEvent(p.Id, tid, cont);
                        break;
                    }
                    ContinueDebugEvent(p.Id, tid, cont);
                }
            }
            finally
            {
                if (armed && !cleared)   // timed out between events: stop each thread briefly to clear DR0
                    foreach (var th in threads.Values) { SuspendThread(th); SetDr0(th, 0); SetDr(th, 1, 0); ResumeThread(th); }
                DebugActiveProcessStop(p.Id);
                foreach (var th in threads.Values) CloseHandle(th);
                Marshal.FreeHGlobal(evt); Marshal.FreeHGlobal(_ctxMem); CloseHandle(h);
            }
            Console.WriteLine(string.Format("Detached. {0} writes from {1} places:", total, hits.Count));
            foreach (var kv in hits.OrderByDescending(x => x.Value)) Console.WriteLine(string.Format("  0x{0:X} ({1}): {2}x", kv.Key, Where(kv.Key) ?? "?", kv.Value));
            foreach (var r in report) Console.Write(r);
            return 0;
        }
    }
}
