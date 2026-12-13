// LMU active reset: puts the car back at a saved point by moving its whole physics state while LMU's physics is paused.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset: DirectReset.cs, DirectPosePlan.cs,
// PhysicsPause.cs, WheelRotationPlan.cs, ProcessMemory.cs), MIT License, Copyright (c) 2026 Kyraws.
//  * Only with LMU started WITHOUT Easy Anti-Cheat (offline). If EAC runs anywhere, or is loaded in LMU, everything refuses.
//  * Only offline Practice with the player driving (LMU's own REST API says so), pedals released, wheel centred.
//  * Steps: pause physics with LMU's own pause flag, check time stopped, rotate and move every body of the car (chassis,
//    linked bodies, tyre contact bodies), reset the tyre contact records and road / collision caches, mark the pose dirty,
//    verify every write by reading it back, unpause, then watch 2 s of telemetry to confirm the car settled there.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class LmuResetRefused : Exception { public LmuResetRefused(string m) : base(m) { } }

    public partial class LmuPoseReset : IDisposable
    {
        // ---------------- process memory ----------------
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, [Out] byte[] buf, IntPtr size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, IntPtr len);
        [StructLayout(LayoutKind.Sequential)]
        struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public IntPtr RegionSize; public uint State, Protect, Type; }

        IntPtr _h = IntPtr.Zero;
        int _pid;
        ulong _base;
        LmuMotion.Result _m;
        public Action<string> Log = delegate { };

        public void Dispose() { if (_h != IntPtr.Zero) { CloseHandle(_h); _h = IntPtr.Zero; } }

        byte[] Read(ulong a, int n)
        {
            var b = new byte[n]; IntPtr got;
            if (!ReadProcessMemory(_h, new IntPtr((long)a), b, new IntPtr(n), out got) || got.ToInt64() != n) throw new LmuResetRefused("Couldn't read LMU's memory at 0x" + a.ToString("X") + ".");
            return b;
        }
        ulong U64(ulong a) { return BitConverter.ToUInt64(Read(a, 8), 0); }
        int I32(ulong a) { return BitConverter.ToInt32(Read(a, 4), 0); }
        double[] D(ulong a, int n) { var b = Read(a, n * 8); var d = new double[n]; for (int i = 0; i < n; i++) d[i] = BitConverter.ToDouble(b, i * 8); return d; }

        void RequireWritable(ulong a, int n)
        {
            if (a == 0) throw new LmuResetRefused("Refusing to write to address 0.");
            MBI m;
            if (VirtualQueryEx(_h, new IntPtr((long)a), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) == IntPtr.Zero) throw new LmuResetRefused("Can't check LMU's memory page.");
            ulong start = (ulong)m.BaseAddress.ToInt64(), end = start + (ulong)m.RegionSize.ToInt64();
            uint prot = m.Protect & 0xFF;
            if (m.State != 0x1000 || (prot != 0x04 && prot != 0x08) || (m.Protect & 0x100) != 0 || a < start || a + (ulong)n > end)
                throw new LmuResetRefused("Refusing to write outside LMU's writable data.");
        }

        void WriteVerified(ulong a, byte[] payload)
        {
            RequireWritable(a, payload.Length);
            IntPtr w;
            if (!WriteProcessMemory(_h, new IntPtr((long)a), payload, new IntPtr(payload.Length), out w) || w.ToInt64() != payload.Length)
                throw new LmuResetRefused("A write into LMU failed.");
            if (!Read(a, payload.Length).SequenceEqual(payload)) throw new LmuResetRefused("A write into LMU didn't read back the same.");
        }

        // ---------------- anti-cheat and session gates ----------------

        /// EAC running anywhere on the PC, or its module loaded inside LMU: no reset, no writes, no memory access.
        public static string AntiCheatProblem(Process lmu)
        {
            if (LmuReset.AntiCheatRunning()) return "Easy Anti-Cheat is running, so active reset is off. Quit LMU and start it with \"Start LMU offline\".";
            if (lmu != null)
                try
                {
                    foreach (ProcessModule m in lmu.Modules)
                        if (m.ModuleName.IndexOf("EasyAntiCheat", StringComparison.OrdinalIgnoreCase) >= 0 || m.ModuleName.StartsWith("eac", StringComparison.OrdinalIgnoreCase))
                            return "LMU has Easy Anti-Cheat loaded, so active reset is off.";
                }
                catch (Exception) { return "Couldn't check LMU for Easy Anti-Cheat, so active reset is off."; }
            return null;
        }

        static Dictionary<string, object> Rest(string path)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:6397" + path);
                req.Timeout = 1500; req.ReadWriteTimeout = 1500; req.Proxy = null;
                using (var resp = req.GetResponse()) using (var s = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(s.ReadToEnd());
            }
            catch (Exception) { return null; }
        }
        static string Str(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) && v != null ? v.ToString() : null; }

        /// Driving in offline Practice, in control, not in the monitor or a replay (as Inactive Reset requires).
        static void RequireDriving()
        {
            var nav = Rest("/navigation/state");
            object st; var state = nav != null && nav.TryGetValue("state", out st) ? st as Dictionary<string, object> : null;
            if (state == null || Str(state, "settingMode") != "SETTING_GRANDPRIX" ||
                (Str(state, "gameSession") ?? "").IndexOf("PRACTICE", StringComparison.Ordinal) != 0 || Str(state, "gameState") != "GSTATE_DYN")
                throw new LmuResetRefused("Reset only works in an offline Practice session.");
            var g = Rest("/rest/sessions/GetGameState");
            if (g == null) throw new LmuResetRefused("LMU's game state isn't available (is LMU on track?).");
            if (Str(g, "MultiStintState") != "DRIVING" || Str(g, "playerVehicleLoaded") != "True" || Str(g, "inControlOfVehicle") != "True" ||
                Str(g, "inMonitor") != "False" || Str(g, "isReplayActive") != "False" || string.IsNullOrEmpty(Str(g, "PitState")))
                throw new LmuResetRefused("Reset only works while you're driving on track (not in the garage, monitor or a replay).");
        }

        static void RequireReleased(LmuTelemetry t, bool rolling)
        {
            // physics is paused during the write, so inputs can't affect it; rolling resets let you stay flat out and keep steering
            if (!rolling && Math.Abs(t.mUnfilteredThrottle) > 0.01) throw new LmuResetRefused("Release the throttle, then reset.");
            if (Math.Abs(t.mUnfilteredBrake) > 0.01) throw new LmuResetRefused("Release the brake, then reset.");
            if (Math.Abs(t.mUnfilteredClutch) > 0.01) throw new LmuResetRefused("Release the clutch, then reset.");
            if (!rolling && Math.Abs(t.mUnfilteredSteering) > 0.02) throw new LmuResetRefused("Centre the wheel, then reset.");
        }

        static LmuTelemetry Tel()
        {
            LmuTelemetry t;
            if (!LmuReset.ReadPlayer(out t)) throw new LmuResetRefused("No LMU telemetry.");
            return t;
        }

        // ---------------- attach and find the layout ----------------

        public void Attach(Action<string> progress)
        {
            var procs = Process.GetProcessesByName(LmuReset.Exe);
            if (procs.Length != 1) { foreach (var x in procs) x.Dispose(); throw new LmuResetRefused(procs.Length == 0 ? "LMU isn't running." : "More than one LMU is running."); }
            using (var p = procs[0])
            {
                string eac = AntiCheatProblem(p);
                if (eac != null) throw new LmuResetRefused(eac);
                if (_h != IntPtr.Zero && _pid == p.Id && _m != null) return;
                Dispose();
                _pid = p.Id;
                _h = OpenProcess(0x0400 | 0x0010 | 0x0020 | 0x0008, false, _pid);
                if (_h == IntPtr.Zero) throw new LmuResetRefused("Windows didn't allow GhostCoach to open LMU.");
                var mod = p.MainModule;
                _base = (ulong)mod.BaseAddress.ToInt64();
                string exe = mod.FileName;
                string hash = LmuMotion.FileHash(exe);
                var m = LmuMotion.Load(hash);
                if (m == null)
                {
                    progress("Finding LMU's physics layout (first time for this LMU version, about a minute)...");
                    int size = mod.ModuleMemorySize;
                    if (size < 0x1000 || size > 0x20000000) throw new LmuResetRefused("LMU's module size looks wrong.");
                    var image = new byte[size];
                    for (int off = 0; off < size; off += 0x10000)
                    {
                        int n = Math.Min(0x10000, size - off);
                        Buffer.BlockCopy(Read(_base + (ulong)off, n), 0, image, off, n);
                    }
                    try { m = LmuMotion.Discover(image, hash); }
                    catch (LmuMotionException ex) { throw new LmuResetRefused("This LMU version isn't supported yet: " + ex.Message); }
                    LmuMotion.Save(m);
                }
                if (m.ImageSize != mod.ModuleMemorySize) throw new LmuResetRefused("LMU's code doesn't match what was found before. Restart LMU.");
                foreach (var probe in m.Probes)
                {
                    var b = Read(_base + probe.Key, probe.Value.Length / 2);
                    if (BitConverter.ToString(b).Replace("-", "") != probe.Value) throw new LmuResetRefused("LMU's code changed since its layout was found. Restart LMU.");
                }
                _m = m;
            }
        }

        // ---------------- the player's car ----------------

        ulong Container(int slot) { return _base + _m["ContainerArrayRva"] + (ulong)slot * _m["ContainerStride"]; }
        int PlayerSlot()
        {
            int s = I32(Container(0) + _m["SlotIndex"]);
            if (s != 0) s = I32(Container(s) + _m["SlotIndex"]);
            if (s < 0 || s >= 104) throw new LmuResetRefused("Couldn't find your car's slot.");
            return s;
        }

        /// Read-only summary: layout values and the player's car as found right now.
        public string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine("layout: " + string.Join(", ", _m.F.Select(f => f.Key + "=0x" + f.Value.ToString("X"))));
            int slot = PlayerSlot();
            ulong vehicle = Container(slot) + 8, physics = U64(vehicle + _m["VehiclePhysics"]);
            sb.AppendLine("slot " + slot + ", control owner " + I32(Container(slot) + _m["ControlOwner"]) + ", pause flag " + Read(_base + _m["PauseFlagRva"], 1)[0]);
            ulong begin = U64(physics + _m["PhysicsBodiesBegin"]), end = U64(physics + _m["PhysicsBodiesEnd"]);
            sb.AppendLine("physics 0x" + physics.ToString("X") + ", linked bodies " + ((end - begin) / 8));
            if (!_m.HasLap) sb.AppendLine("lap state: not found (" + (_m.LapProblem ?? "?") + ")");
            else
            {
                ulong c = Container(slot);
                sb.AppendLine("lap state: sector " + I32(c + _m["LapSector"]) + ", lap counting " + I32(c + _m["LapCountFlag"]) + ", next counts " + Read(c + _m["LapCountFlag"] + 4, 1)[0] +
                    ", pit state " + I32(c + _m["PitState"]) + ", pit flag " + Read(c + _m["PitFlag"], 1)[0]);
            }
            sb.AppendLine(_m.HasTrackLimits ? "track-limits state: " + I32(Container(slot) + _m["TrackLimitState"]) + " (5 = nothing pending)"
                : "track-limits state: not found (" + (_m.TrackLimitProblem ?? "?") + ")");
            if (!_m.HasGear) sb.AppendLine("gearbox: not found (" + (_m.GearProblem ?? "?") + ")");
            else
            {
                int max = I32(physics + _m["GearMax"]), engaged = I32(physics + _m["GearEngaged"]);
                var ratios = D(physics + _m["GearRatios"], Math.Max(1, Math.Min(10, max + 2)));
                sb.AppendLine("gearbox: engaged " + engaged + ", requested " + I32(physics + _m["GearRequested"]) + ", max " + max + ", drive " + I32(physics + _m["GearDriveType"]) +
                    ", idle " + D(physics + _m["GearIdle"], 1)[0].ToString("0.0") + " rad/s, ratios " + string.Join(" ", ratios.Select(r => r.ToString("0.00"))));
            }
            LmuTelemetry t;
            if (LmuReset.ReadPlayer(out t))
            {
                var vp = Read(vehicle + _m["VehiclePosition"], 12);
                var agg = D(physics + _m["PhysicsAggregateBody"] + _m["BodyPosition"], 3);
                sb.AppendLine(string.Format("telemetry pos {0:0.00} {1:0.00} {2:0.00}; vehicle pos {3:0.00} {4:0.00} {5:0.00}; physics body {6:0.00} {7:0.00} {8:0.00}",
                    t.mPos.x, t.mPos.y, t.mPos.z, BitConverter.ToSingle(vp, 0), BitConverter.ToSingle(vp, 4), BitConverter.ToSingle(vp, 8), agg[0], agg[1], agg[2]));
            }
            return sb.ToString();
        }

        /// Research, read only: where does LMU keep fuel and tyre temperatures? Matches telemetry values against the car's own
        /// memory blocks over several samples and keeps the places that match every time.
        public string FindValues(int samples, bool paused, Action<string> progress)
        {
            int slot = PlayerSlot();
            ulong vehicle = Container(slot) + 8, physics = U64(vehicle + _m["VehiclePhysics"]);
            var regions = new List<KeyValuePair<string, ulong[]>>   // name, { address, size }
            {
                new KeyValuePair<string, ulong[]>("vehicle", new[] { vehicle, 0x1A000UL }),
                new KeyValuePair<string, ulong[]>("physics", new[] { physics, 0x10000UL }),
            };
            ulong engine = _m.HasGear ? U64(physics + _m["PhysicsEngine"]) : 0;
            if (engine != 0) regions.Add(new KeyValuePair<string, ulong[]>("engine", new[] { engine, 0x2000UL }));
            for (int i = 0; i < 4; i++)
            {
                ulong tyre = U64(physics + (ulong)i * _m["WheelStride"] + _m["WheelTyre"]);
                if (tyre != 0) regions.Add(new KeyValuePair<string, ulong[]>("tyre" + i, new[] { tyre, 0x8000UL }));
            }
            Dictionary<string, HashSet<string>> found = null;
            string[] wn = { "FL", "FR", "RL", "RR" };
            for (int s = 0; s < samples; s++)
            {
                // snapshot telemetry and memory together; with paused, inside a ~0.1 s physics pause so fast values agree exactly
                LmuTelemetry t;
                var snap = new byte[regions.Count][];
                if (paused)
                {
                    ulong pause = _base + _m["PauseFlagRva"];
                    if (Read(pause, 1)[0] != 0) throw new LmuResetRefused("LMU is paused; unpause it first.");
                    if (LmuReset.AntiCheatRunning()) throw new LmuResetRefused("Easy Anti-Cheat is running.");
                    WriteVerified(pause, new byte[] { 1 });
                    try
                    {
                        Thread.Sleep(60);
                        double et = Tel().mElapsedTime; Thread.Sleep(25);
                        if (Tel().mElapsedTime != et) throw new LmuResetRefused("LMU's physics didn't pause.");
                        t = Tel();
                        for (int ri = 0; ri < regions.Count; ri++) { try { snap[ri] = Read(regions[ri].Value[0], (int)regions[ri].Value[1]); } catch (LmuResetRefused) { } }
                    }
                    finally { WriteVerified(pause, new byte[] { 0 }); }
                }
                else
                {
                    t = Tel();
                    for (int ri = 0; ri < regions.Count; ri++) { try { snap[ri] = Read(regions[ri].Value[0], (int)regions[ri].Value[1]); } catch (LmuResetRefused) { } }
                }
                var targets = new List<KeyValuePair<string, double[]>>();   // name, { value, tolerance }
                targets.Add(new KeyValuePair<string, double[]>("fuel L", new[] { t.mFuel, 0.02 }));
                for (int w = 0; w < 4; w++)
                {
                    var wh = t.mWheels[w];
                    string[] lmr = { "left", "middle", "right" };
                    for (int k = 0; k < 3; k++)
                    {
                        targets.Add(new KeyValuePair<string, double[]>(wn[w] + " surface " + lmr[k] + " K", new[] { wh.mTemperature[k], 0.05 }));
                        targets.Add(new KeyValuePair<string, double[]>(wn[w] + " inner " + lmr[k] + " K", new[] { wh.mTireInnerLayerTemperature[k], 0.05 }));
                    }
                    targets.Add(new KeyValuePair<string, double[]>(wn[w] + " carcass K", new[] { wh.mTireCarcassTemperature, 0.05 }));
                    targets.Add(new KeyValuePair<string, double[]>(wn[w] + " pressure kPa", new[] { wh.mPressure, 0.05 }));
                    targets.Add(new KeyValuePair<string, double[]>(wn[w] + " wear", new[] { wh.mWear, 0.00005 }));
                }
                var now = new Dictionary<string, HashSet<string>>();
                foreach (var tg in targets) now[tg.Key] = new HashSet<string>();
                for (int ri = 0; ri < regions.Count; ri++)
                {
                    var r = regions[ri]; byte[] b = snap[ri];
                    if (b == null) continue;
                    for (int off = 0; off + 8 <= b.Length; off += 4)
                    {
                        double dv = BitConverter.ToDouble(b, off); float fv = BitConverter.ToSingle(b, off);
                        foreach (var tg in targets)
                        {
                            double want = tg.Value[0], tol = tg.Value[1];
                            if (Math.Abs(want) < 1e-6 && tg.Key.EndsWith("wear")) continue;
                            if (off % 8 == 0 && Math.Abs(dv - want) <= tol) now[tg.Key].Add(r.Key + "+0x" + off.ToString("X") + " double");
                            if (Math.Abs(fv - want) <= Math.Max(tol, Math.Abs(want) * 2e-7)) now[tg.Key].Add(r.Key + "+0x" + off.ToString("X") + " float");
                            if (tg.Key.EndsWith(" K"))
                            {
                                double c = want - 273.15;
                                if (off % 8 == 0 && Math.Abs(dv - c) <= tol) now[tg.Key].Add(r.Key + "+0x" + off.ToString("X") + " double °C");
                                if (Math.Abs(fv - c) <= tol) now[tg.Key].Add(r.Key + "+0x" + off.ToString("X") + " float °C");
                            }
                        }
                    }
                }
                if (found == null) found = now;
                else foreach (var k in found.Keys.ToList()) found[k].IntersectWith(now[k]);
                progress(string.Format("sample {0}/{1}: fuel {2:0.00} L, FL middle {3:0.0} °C, speed {4:0} km/h", s + 1, samples, t.mFuel, t.mWheels[0].mTemperature[1] - 273.15,
                    Math.Sqrt(t.mLocalVel.x * t.mLocalVel.x + t.mLocalVel.z * t.mLocalVel.z) * 3.6));
                Thread.Sleep(paused ? 3000 : 2000);
            }
            var sb = new StringBuilder();
            foreach (var kv in found)
                sb.AppendLine(kv.Key + ": " + (kv.Value.Count == 0 ? "no match" : string.Join(", ", kv.Value.OrderBy(x => x).Take(8)) + (kv.Value.Count > 8 ? " (+" + (kv.Value.Count - 8) + " more)" : "")));
            return sb.ToString();
        }

        /// Research, read only: where is the tyre's real thermal state? Follows pointers out of the front-left tyre object and wheel
        /// block and counts doubles / floats that look like this tyre's temperatures in each block they point to.
        public string FindTyreNodes()
        {
            int slot = PlayerSlot();
            ulong physics = U64(Container(slot) + 8 + _m["VehiclePhysics"]);
            var t = Tel(); var wh = t.mWheels[0];
            double lo = new[] { wh.mTemperature.Min(), wh.mTireInnerLayerTemperature.Min(), wh.mTireCarcassTemperature }.Min() - 25;
            double hi = new[] { wh.mTemperature.Max(), wh.mTireInnerLayerTemperature.Max(), wh.mTireCarcassTemperature }.Max() + 25;
            var sb = new StringBuilder();
            sb.AppendLine(string.Format("FL telemetry: surface {0:0.0}/{1:0.0}/{2:0.0} K, inner {3:0.0}/{4:0.0}/{5:0.0}, carcass {6:0.0}, wear {7:0.0000}; counting values {8:0}-{9:0} K",
                wh.mTemperature[0], wh.mTemperature[1], wh.mTemperature[2], wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2], wh.mTireCarcassTemperature, wh.mWear, lo, hi));
            var sources = new List<KeyValuePair<string, ulong[]>>
            {
                new KeyValuePair<string, ulong[]>("tyre", new[] { U64(physics + _m["WheelTyre"]), 0x8000UL }),
                new KeyValuePair<string, ulong[]>("wheel", new[] { physics + _m["WheelRecordBase"], _m["WheelStride"] }),
            };
            var results = new List<Tuple<int, string>>();
            var seen = new HashSet<ulong>();
            Func<byte[], int[]> count = b =>
            {
                int d = 0, f = 0, wear = 0;
                for (int o = 0; o + 8 <= b.Length; o += 4)
                {
                    if (o % 8 == 0) { double v = BitConverter.ToDouble(b, o); if (v > lo && v < hi) d++; if (Math.Abs(v - wh.mWear) < 0.002) wear++; }
                    float x = BitConverter.ToSingle(b, o); if (x > lo && x < hi) f++;
                }
                return new[] { d, f, wear };
            };
            foreach (var src in sources)
            {
                byte[] b; try { b = Read(src.Value[0], (int)src.Value[1]); } catch (LmuResetRefused) { continue; }
                var own = count(b);
                results.Add(Tuple.Create(own[0] + own[1], string.Format("{0} itself (0x{1:X} bytes): {2} doubles, {3} floats in range, {4} wear-like", src.Key, src.Value[1], own[0], own[1], own[2])));
                for (int o = 0; o + 8 <= b.Length; o += 8)
                {
                    ulong p = BitConverter.ToUInt64(b, o);
                    if (p < 0x10000000 || p > 0x7FFFFFFFFFFF || p % 8 != 0 || (p >= _base && p < _base + (ulong)_m.ImageSize) || !seen.Add(p)) continue;
                    byte[] tb; try { tb = Read(p, 0x4000); } catch (LmuResetRefused) { try { tb = Read(p, 0x800); } catch (LmuResetRefused) { continue; } }
                    var c = count(tb);
                    if (c[0] + c[1] >= 12) results.Add(Tuple.Create(c[0] + c[1], string.Format("{0}+0x{1:X} -> 0x{2:X} (0x{3:X} bytes): {4} doubles, {5} floats in range, {6} wear-like", src.Key, o, p, tb.Length, c[0], c[1], c[2])));
                }
            }
            foreach (var r in results.OrderByDescending(x => x.Item1).Take(20)) sb.AppendLine(r.Item2);
            return sb.ToString();
        }

        /// Research, read only: the pointer fields around the tyre's node arrays, and what the arrays hold.
        public string DescribeTyreArrays()
        {
            int slot = PlayerSlot();
            ulong physics = U64(Container(slot) + 8 + _m["VehiclePhysics"]);
            var sb = new StringBuilder();
            for (int w = 0; w < 4; w++)
            {
                ulong tyre = U64(physics + (ulong)w * _m["WheelStride"] + _m["WheelTyre"]);
                var q = Read(tyre + 0xA00, 0xC0);
                var line = new StringBuilder("wheel " + w + " tyre+0xA00..:");
                for (int i = 0; i < q.Length; i += 8) line.Append((i % 64 == 0 ? "\n   +0x" + (0xA00 + i).ToString("X") + ":" : "") + " " + BitConverter.ToUInt64(q, i).ToString("X"));
                sb.AppendLine(line.ToString());
                sb.AppendLine("   ints +0xA80..: " + string.Join(" ", Enumerable.Range(0, 16).Select(i => BitConverter.ToInt32(q, 0x80 + i * 4))));
                foreach (int off in new[] { 0xA98, 0xAA8, 0xA10, 0xA18 })
                {
                    ulong p = BitConverter.ToUInt64(q, off - 0xA00);
                    byte[] b; try { b = Read(p, 0x4000); } catch (LmuResetRefused) { sb.AppendLine("   +0x" + off.ToString("X") + ": unreadable"); continue; }
                    var fl = Enumerable.Range(0, 0x1000).Select(i => BitConverter.ToSingle(b, i * 4)).ToArray();
                    var db = Enumerable.Range(0, 0x800).Select(i => BitConverter.ToDouble(b, i * 8)).ToArray();
                    int lastF = Array.FindLastIndex(fl, x => x > 200 && x < 600), lastD = Array.FindLastIndex(db, x => x > 200 && x < 600);
                    sb.AppendLine(string.Format("   +0x{0:X} -> 0x{1:X}: floats in 200-600 K up to index {2}, doubles up to {3}; first floats {4}; first doubles {5}", off, p, lastF, lastD,
                        string.Join(" ", fl.Take(12).Select(x => x.ToString("G5"))), string.Join(" ", db.Take(10).Select(x => x.ToString("G5")))));
                }
            }
            return sb.ToString();
        }

        /// Research: one paused snapshot of each wheel's tyre block next to telemetry's tyre values.
        public string DumpWheels()
        {
            int slot = PlayerSlot();
            ulong physics = U64(Container(slot) + 8 + _m["VehiclePhysics"]);
            ulong pause = _base + _m["PauseFlagRva"];
            if (Read(pause, 1)[0] != 0) throw new LmuResetRefused("LMU is paused; unpause it first.");
            if (LmuReset.AntiCheatRunning()) throw new LmuResetRefused("Easy Anti-Cheat is running.");
            LmuTelemetry t; var blocks = new double[4][];
            WriteVerified(pause, new byte[] { 1 });
            try
            {
                Thread.Sleep(80);
                t = Tel();
                for (int w = 0; w < 4; w++) blocks[w] = D(physics + (ulong)w * _m["WheelStride"] + 0x940, 0x30);
            }
            finally { WriteVerified(pause, new byte[] { 0 }); }
            var sb = new StringBuilder();
            string[] wn = { "FL", "FR", "RL", "RR" };
            for (int w = 0; w < 4; w++)
            {
                var wh = t.mWheels[w];
                sb.AppendLine(string.Format("{0} telemetry: surface {1:0.00} {2:0.00} {3:0.00} K, inner {4:0.00} {5:0.00} {6:0.00} K, carcass {7:0.00} K, pressure {8:0.00}, wear {9:0.00000}, optimal {10:0.0}",
                    wn[w], wh.mTemperature[0], wh.mTemperature[1], wh.mTemperature[2], wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2],
                    wh.mTireCarcassTemperature, wh.mPressure, wh.mWear, wh.mOptimalTemp));
                var line = new StringBuilder("   block from +0x940:");
                for (int i = 0; i < blocks[w].Length; i++) { if (i % 8 == 0) line.Append("\n    +0x" + (0x940 + i * 8).ToString("X") + ":"); line.Append(" " + blocks[w][i].ToString("G6")); }
                sb.AppendLine(line.ToString());
            }
            return sb.ToString();
        }

        // ---------------- saved point ----------------
        public class Point { public double[] Pos, Matrix, LocalVel; public string Track, Car; public double Speed; public int Gear; public double[][] Tyres; public double Fuel = double.NaN; public TyreGrid[] Grids; public TyreHeat[] Heat; public string HeatWhy; }

        /// Experimental: each tyre object points (at +0xA10 and +0xA18) to two 8 KB arrays that look like the tread's temperature
        /// grid (rows of five temperatures through the rubber, then compound constants). Saved whole and written back only if the
        /// tyre object, both pointers and the counts next to them are unchanged and the contents are plain numbers.
        public class TyreGrid { public ulong Tyre, A, B; public uint CountA, CountB; public byte[] DataA, DataB; }
        const int GridBytes = 0x2000, RowBytes = 14 * 8;

        static bool PlainNumbers(byte[] b)
        {
            for (int i = 0; i + 8 <= b.Length; i += 8)
            {
                double v = BitConverter.ToDouble(b, i);
                if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e7 || (v != 0 && Math.Abs(v) < 1e-30)) return false;
            }
            return true;
        }

        /// Research: why a tyre grid is or isn't accepted (first value that isn't a plain number, and where).
        public string GridReport()
        {
            ulong physics = U64(Container(PlayerSlot()) + 8 + _m["VehiclePhysics"]);
            var sb = new StringBuilder();
            for (int w = 0; w < 4; w++)
            {
                ulong tyre = U64(physics + (ulong)w * _m["WheelStride"] + _m["WheelTyre"]);
                var h = Read(tyre + 0xA00, 0x28);
                ulong a = BitConverter.ToUInt64(h, 0x10), b = BitConverter.ToUInt64(h, 0x18);
                sb.Append(string.Format("wheel {0}: A 0x{1:X} B 0x{2:X} counts {3} {4};", w, a, b, BitConverter.ToUInt32(h, 8), BitConverter.ToUInt32(h, 0x20)));
                foreach (var p in new[] { a, b })
                {
                    var d = Read(p, GridBytes); int bad = -1;
                    for (int i = 0; i + 8 <= d.Length; i += 8)
                    {
                        double v = BitConverter.ToDouble(d, i);
                        if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e7 || (v != 0 && Math.Abs(v) < 1e-30)) { bad = i; break; }
                    }
                    sb.Append(bad < 0 ? " plain;" : string.Format(" first odd value at +0x{0:X}: 0x{1:X16} ({2:G4});", bad, BitConverter.ToUInt64(d, bad), BitConverter.ToDouble(d, bad)));
                    // where do rows of temperatures stop?
                    int lastT = -1; for (int i = 0; i + 8 <= d.Length; i += 8) { double v = BitConverter.ToDouble(d, i); if (v > 250 && v < 500) lastT = i; }
                    sb.Append(" last temperature at +0x" + lastT.ToString("X") + ";");
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        TyreGrid ReadGrid(ulong physics, int w)
        {
            ulong tyre = U64(physics + (ulong)w * _m["WheelStride"] + _m["WheelTyre"]);
            if (tyre == 0) return null;
            var h = Read(tyre + 0xA00, 0x28);
            var g = new TyreGrid { Tyre = tyre, CountA = BitConverter.ToUInt32(h, 0x08), A = BitConverter.ToUInt64(h, 0x10), B = BitConverter.ToUInt64(h, 0x18), CountB = BitConverter.ToUInt32(h, 0x20) };
            // 72 rows of 14 doubles (0x1F80 bytes) on your LMU: sized from LMU's own row count next to the pointer
            if (g.CountA < 8 || g.CountA > 512) return null;
            int bytes = (int)g.CountA * RowBytes;
            if (g.A < 0x10000 || g.B < 0x10000 || g.A % 8 != 0 || g.B % 8 != 0 || g.A == g.B || (g.A < g.B ? g.B - g.A : g.A - g.B) < (ulong)bytes) return null;
            g.DataA = Read(g.A, bytes); g.DataB = Read(g.B, bytes);
            if (!PlainNumbers(g.DataA) || !PlainNumbers(g.DataB)) return null;
            return g;
        }

        // ---------------- tyres and fuel (GhostCoach research, Dec 2026; not part of Inactive Reset) ----------------
        // Each wheel block in the physics object (physics + wheel * WheelStride) holds the tyre's thermal state. Found by matching
        // telemetry during a physics pause: carcass, a second carcass temperature, inner layer L/M/R, surface L/M/R, gas(?),
        // pressure, then wear. Fuel is a double in the physics object. Nothing is trusted blindly: every use first checks these
        // values equal LMU's own telemetry, and skips tyres / fuel if they don't.
        static readonly ulong[] TyreOffsets = { 0x988, 0x990, 0x998, 0x9A0, 0x9A8, 0x9B0, 0x9B8, 0x9C0, 0x9C8, 0x9D0, 0x9E0 };
        const ulong FuelOffset = 0x448;

        double[][] ReadTyres(ulong physics)
        {
            var r = new double[4][];
            for (int w = 0; w < 4; w++) r[w] = TyreOffsets.Select(o => D(physics + (ulong)w * _m["WheelStride"] + o, 1)[0]).ToArray();
            return r;
        }

        /// Do the tyre values in memory match telemetry? tolK: temperature tolerance (exact while paused, looser while driving).
        static bool TyresMatch(double[][] m, LmuTelemetry t, double tolK) { return TyreMismatch(m, t, tolK) == null; }

        /// null when they match, else which value differs (for the log).
        static string TyreMismatch(double[][] m, LmuTelemetry t, double tolK)
        {
            string[] wn = { "FL", "FR", "RL", "RR" }, names = { "carcass", "inner left", "inner middle", "inner right", "surface left", "surface middle", "surface right" };
            for (int w = 0; w < 4; w++)
            {
                var wh = t.mWheels[w]; var v = m[w];
                double[] want = { wh.mTireCarcassTemperature, wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2],
                    wh.mTemperature[0], wh.mTemperature[1], wh.mTemperature[2] };
                double[] got = { v[0], v[2], v[3], v[4], v[5], v[6], v[7] };
                for (int i = 0; i < want.Length; i++)
                    if (Math.Abs(want[i] - got[i]) > tolK) return string.Format("{0} {1} {2:0.00} K in memory, {3:0.00} K in telemetry", wn[w], names[i], got[i], want[i]);
                if (Math.Abs(wh.mPressure - v[9]) > tolK * 2) return string.Format("{0} pressure {1:0.00} in memory, {2:0.00} in telemetry", wn[w], v[9], wh.mPressure);
                if (Math.Abs(wh.mWear - v[10]) > tolK / 500) return string.Format("{0} wear {1:0.0000} in memory, {2:0.0000} in telemetry", wn[w], v[10], wh.mWear);
                if (v.Take(9).Any(x => x < 200 || x > 600) || v[9] < 20 || v[9] > 500 || v[10] < 0 || v[10] > 1) return wn[w] + " values out of range";
            }
            return null;
        }
        public Point Saved;

        static string Name(byte[] b) { int n = Array.IndexOf(b, (byte)0); return Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n); }

        public string SetPoint()
        {
            Attach(Log);
            var t = Tel();
            var o = t.mOri;
            var p = new Point
            {
                Pos = new[] { t.mPos.x, t.mPos.y, t.mPos.z },
                Matrix = new[] { o[0].x, o[0].y, o[0].z, o[1].x, o[1].y, o[1].z, o[2].x, o[2].y, o[2].z },
                LocalVel = new[] { t.mLocalVel.x, t.mLocalVel.y, t.mLocalVel.z },
                Track = Name(t.mTrackName), Car = Name(t.mVehicleName), Gear = t.mGear
            };
            RequireRotation(p.Matrix);
            p.Speed = Math.Sqrt(p.LocalVel.Sum(v => v * v));
            // fuel as it is now (tyres aren't restored: every tyre value found is recalculated by LMU from state not yet found)
            try
            {
                ulong physics = U64(Container(PlayerSlot()) + 8 + _m["VehiclePhysics"]);
                var t2 = Tel();
                double fuel = D(physics + FuelOffset, 1)[0];
                if (Math.Abs(fuel - t2.mFuel) < 0.05 && fuel >= 0 && fuel <= Math.Max(1, t2.mFuelCapacity) + 0.5) p.Fuel = fuel;
            }
            catch (LmuResetRefused) { }
            // tyre temperatures (Inactive Reset's thermal nodes), checked against telemetry
            p.Heat = SaveHeat(out p.HeatWhy);
            Saved = p;
            return string.Format("Reset point set ({0:0} km/h, {1}{2}{3}).", p.Speed * 3.6, GearName(p.Gear),
                !double.IsNaN(p.Fuel) ? string.Format(", fuel {0:0.0} L", p.Fuel) : ", fuel not saved",
                p.Heat == null ? ", tyre temperatures not saved: " + p.HeatWhy
                : p.Heat.All(h => h.Depth != null) ? ", tyre temperatures and wear saved" : ", tyre temperatures saved, wear not: " + p.Heat[0].WearWhy);
        }

        // ---------------- maths (from DirectPosePlan) ----------------
        static void Vec(double[] v, int n) { if (v.Length != n || v.Any(x => double.IsNaN(x) || double.IsInfinity(x))) throw new LmuResetRefused("Invalid vector."); }
        public static void RequireRotation(double[] m)
        {
            Vec(m, 9);
            for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++)
                {
                    double dot = 0; for (int r = 0; r < 3; r++) dot += m[r * 3 + a] * m[r * 3 + b];
                    if (Math.Abs(dot - (a == b ? 1 : 0)) > 0.0001) throw new LmuResetRefused("Orientation isn't a rotation.");
                }
            double det = m[0] * (m[4] * m[8] - m[5] * m[7]) - m[1] * (m[3] * m[8] - m[5] * m[6]) + m[2] * (m[3] * m[7] - m[4] * m[6]);
            if (Math.Abs(det - 1) > 0.0001) throw new LmuResetRefused("Orientation is reflected.");
        }
        static double[] T(double[] m) { var r = new double[9]; for (int i = 0; i < 9; i++) r[i] = m[(i % 3) * 3 + i / 3]; return r; }
        static double[] Mul(double[] a, double[] b) { var r = new double[9]; for (int i = 0; i < 9; i++) for (int k = 0; k < 3; k++) r[i] += a[(i / 3) * 3 + k] * b[k * 3 + i % 3]; return r; }
        static double[] Rot(double[] m, double[] v) { var r = new double[3]; for (int i = 0; i < 3; i++) for (int c = 0; c < 3; c++) r[i] += m[i * 3 + c] * v[c]; return r; }
        static double[] Euler(double[] m) { return new[] { Math.Asin(Math.Max(-1, Math.Min(1, -m[5]))), Math.Atan2(m[2], m[8]), Math.Atan2(m[3], m[4]) }; }

        internal class Body { public double[] Pos, Mat, Vel, Mom, InvDiag; }
        internal class TBody { public double[] Pos, Mat, Vel, Mom, InvInertia, Omega; }

        internal static TBody Transform(Body b, double[] oldPos, double[] oldMat, double[] tPos, double[] tMat)
        {
            Vec(b.Pos, 3); Vec(b.Vel, 3); Vec(b.Mom, 3); Vec(b.InvDiag, 3); RequireRotation(oldMat); RequireRotation(tMat); RequireRotation(b.Mat);
            if (b.InvDiag.Any(v => v <= 0)) throw new LmuResetRefused("Invalid rigid-body inertia.");
            var R = Mul(tMat, T(oldMat));
            var rel = new[] { b.Pos[0] - oldPos[0], b.Pos[1] - oldPos[1], b.Pos[2] - oldPos[2] };
            var rp = Rot(R, rel);
            var pos = new[] { rp[0] + tPos[0], rp[1] + tPos[1], rp[2] + tPos[2] };
            var mat = Mul(R, b.Mat); RequireRotation(mat);
            var inv = new double[9];
            for (int i = 0; i < 9; i++) for (int k = 0; k < 3; k++) inv[i] += mat[(i / 3) * 3 + k] * b.InvDiag[k] * mat[(i % 3) * 3 + k];
            var mom = Rot(R, b.Mom);
            var omega = Rot(inv, mom);
            var r = new TBody { Pos = pos, Mat = mat, Vel = Rot(R, b.Vel), Mom = mom, InvInertia = new[] { inv[0], inv[1], inv[4], inv[2], inv[5], inv[8] }, Omega = omega };
            foreach (var v in new[] { r.Pos, r.Mat, r.Vel, r.Mom, r.InvInertia, r.Omega }) Vec(v, v.Length);
            return r;
        }

        internal static double[] WheelOmega(double vz, double radius, double[] mat, double[] inertia, out double rate, out double[] momentum)
        {
            if (radius < 0.15 || radius > 0.75 || inertia.Any(v => v < 0.001 || v > 100)) throw new LmuResetRefused("Unexpected wheel radius or inertia.");
            rate = vz / radius;    // SDK forward z and the engine's wheel rate are both negative going forwards
            var omega = new double[3]; for (int r = 0; r < 3; r++) omega[r] = rate * mat[r * 3];
            var local = new double[3]; for (int c = 0; c < 3; c++) { double s = 0; for (int r = 0; r < 3; r++) s += mat[r * 3 + c] * omega[r]; local[c] = inertia[c] * s; }
            momentum = Rot(mat, local);
            return omega;
        }

        // ---------------- the plan ----------------
        class Field { public string Name; public ulong Addr; public byte[] Payload; public bool Invalidation; public int FloatSize; public bool Thermal; }

        Body ReadBody(ulong p)
        {
            return new Body { Pos = D(p + _m["BodyPosition"], 3), Mat = D(p + _m["BodyMatrix"], 9), Vel = D(p + _m["BodyVelocity"], 3), Mom = D(p + _m["BodyMomentum"], 3), InvDiag = D(p + _m["BodyInverseDiagonal"], 3) };
        }

        void RequireNoCollision(ulong vehicle)
        {
            ulong begin = U64(_base + _m["CollisionBeginRva"]), end = U64(_base + _m["CollisionEndRva"]), stride = _m["CollisionEntryStride"];
            if (end < begin || (end - begin) % stride != 0 || (end - begin) / stride > 65536 || (end > begin && begin == 0)) throw new LmuResetRefused("LMU's collision list looks wrong.");
            for (ulong e = begin; e < end; e += stride)
                foreach (var off in new[] { _m["CollisionDescriptor0"], _m["CollisionDescriptor1"] })
                {
                    ulong d = U64(e + off);
                    if (d != 0 && I32(d + _m["CollisionDescriptorType"]) == 6 && U64(d + _m["CollisionDescriptorVehicle"]) == vehicle)
                        throw new LmuResetRefused("Move clear of the collision, then reset.");
                }
        }

        List<Field> Prepare(int slot, Point target, bool keepSpeed, bool restoreTyres, LmuTelemetry pausedTel, out ulong vehicle, out ulong physics, out ulong[] bodies, out int gearSet, out string tyreNote)
        {
            vehicle = Container(slot) + 8;
            physics = U64(vehicle + _m["VehiclePhysics"]);
            if (physics == 0) throw new LmuResetRefused("No physics object for your car.");
            ulong begin = U64(physics + _m["PhysicsBodiesBegin"]), end = U64(physics + _m["PhysicsBodiesEnd"]);
            if (begin < 0x10000 || begin % 8 != 0 || end < begin || (end - begin) % 8 != 0) throw new LmuResetRefused("Invalid linked-body list.");
            ulong count = (end - begin) / 8;
            if (count != 12 && count != 13) throw new LmuResetRefused("This car has " + count + " linked bodies; only the tested 12- and 13-body layouts are supported.");
            var lb = Read(begin, (int)count * 8);
            bodies = Enumerable.Range(0, (int)count).Select(i => BitConverter.ToUInt64(lb, i * 8)).ToArray();
            if (bodies.Any(b => b < 0x10000 || b % 8 != 0) || bodies.Distinct().Count() != bodies.Length) throw new LmuResetRefused("Invalid linked-body membership.");

            ulong ws = _m["WheelStride"];
            var tyres = new ulong[4]; var tyreCount = new int[4]; var tyreRecords = new ulong[4]; var tyreCacheBegin = new ulong[4];
            for (int i = 0; i < 4; i++)
            {
                ulong ptr = U64(physics + (ulong)i * ws + _m["WheelTyre"]);
                if (ptr == 0) throw new LmuResetRefused("Missing tyre contact object.");
                int cnt = I32(ptr + _m["TyreCount"]); ulong rec = U64(ptr + _m["TyreRecords"]);
                ulong cb = U64(ptr + _m["TyreCacheBegin"]), ce = U64(ptr + _m["TyreCacheEnd"]);
                if (cnt < 0 || cnt > 4096 || (cnt > 0 && rec == 0) || cb == 0 || ce < cb || ce - cb > 1048576) throw new LmuResetRefused("Invalid tyre contact cache.");
                tyres[i] = ptr; tyreCount[i] = cnt; tyreRecords[i] = rec; tyreCacheBegin[i] = cb;
            }
            var contacts = tyres.Select(t => t + _m["TyreContactBody"]).ToArray();
            var all = bodies.Concat(contacts).Concat(new[] { physics + _m["PhysicsAggregateBody"] }).ToArray();
            if (contacts.Any(p => p % 8 != 0) || all.Distinct().Count() != all.Length) throw new LmuResetRefused("Invalid body membership.");

            var aggregate = ReadBody(physics + _m["PhysicsAggregateBody"]);
            var tMat = target.Matrix;
            var origin = Rot(tMat, D(physics + _m["PhysicsOriginOffset"], 3));
            var tPos = new[] { target.Pos[0] - origin[0], target.Pos[1] - origin[1], target.Pos[2] - origin[2] };
            var lv = keepSpeed ? target.LocalVel : new double[3];
            var worldVel = Rot(tMat, lv);
            Func<TBody, TBody> resetMotion = s => { s.Vel = (double[])worldVel.Clone(); s.Mom = new double[3]; s.Omega = new double[3]; return s; };
            var tr = new Dictionary<ulong, TBody>();
            foreach (var b in bodies) tr[b] = resetMotion(Transform(ReadBody(b), aggregate.Pos, aggregate.Mat, tPos, tMat));
            var rates = new double[4];
            for (int i = 0; i < 4; i++)
            {
                ulong wheel = physics + (ulong)i * ws; ulong spin = U64(wheel + _m["WheelSpin"]);
                TBody st; if (!tr.TryGetValue(spin, out st)) throw new LmuResetRefused("Wheel body isn't a linked body.");
                double rate; double[] mom;
                st.Omega = WheelOmega(lv[2], D(wheel + _m["WheelRadius"], 1)[0], st.Mat, D(spin + _m["BodyInertia"], 3), out rate, out mom);
                st.Mom = mom; rates[i] = rate;
            }

            var fields = new List<Field>();
            Action<string, ulong, byte[], bool, int> bytes = (name, p, payload, inval, fsize) =>
            {
                if (inval || !Read(p, payload.Length).SequenceEqual(payload)) fields.Add(new Field { Name = name, Addr = p, Payload = payload, Invalidation = inval, FloatSize = fsize });
            };
            Action<string, ulong, double[], bool> doubles = (name, p, v, cache) => bytes(name, p, v.SelectMany(BitConverter.GetBytes).ToArray(), false, cache ? 8 : 0);
            Action<string, ulong, double[]> floats = (name, p, v) => bytes(name, p, v.SelectMany(x => BitConverter.GetBytes((float)x)).ToArray(), false, 4);
            Action<ulong, TBody, bool> addBody = (p, b, cache) =>
            {
                doubles("position", p + _m["BodyPosition"], b.Pos, cache); doubles("orientation", p + _m["BodyMatrix"], b.Mat, cache);
                doubles("linear velocity", p + _m["BodyVelocity"], b.Vel, cache); doubles("angular momentum", p + _m["BodyMomentum"], b.Mom, cache);
                doubles("inverse inertia", p + _m["BodyInverseInertia"], b.InvInertia, cache); doubles("angular velocity", p + _m["BodyOmega"], b.Omega, cache);
            };

            RequireNoCollision(vehicle);
            var sdkPos = target.Pos;
            floats("vehicle orientation", vehicle + _m["VehicleMatrix"], tMat);
            floats("vehicle position", vehicle + _m["VehiclePosition"], sdkPos);
            floats("vehicle Euler angles", vehicle + _m["VehicleEuler"], Euler(tMat));
            floats("vehicle world velocity", vehicle + _m["VehicleWorldVelocity"], worldVel);
            floats("vehicle local velocity", vehicle + _m["VehicleLocalVelocity"], lv);
            floats("vehicle local angular velocity", vehicle + _m["VehicleLocalOmega"], new double[3]);
            var cbody = vehicle + _m["VehicleCollisionBody"];
            var collision = Transform(new Body { Pos = sdkPos, Mat = tMat, Vel = worldVel, Mom = new double[3], InvDiag = D(cbody + _m["BodyInverseDiagonal"], 3) }, sdkPos, tMat, sdkPos, tMat);
            addBody(cbody, collision, true);
            for (int i = 0; i < 4; i++) bytes("wheel road cache", vehicle + (ulong)i * _m.WheelCacheStride + _m["VehicleWheelRoad0"], BitConverter.GetBytes(0), true, 0);
            bytes("road lookup invalidation", vehicle + _m["VehicleRoadPointer"], BitConverter.GetBytes(0UL), true, 0);
            bytes("collision overlap invalidation", vehicle + _m["VehicleOverlapFlag"], new byte[] { 0 }, true, 0);
            bytes("pending collision response", vehicle + _m["VehiclePendingCollision"], new byte[] { 0 }, true, 0);
            addBody(physics + _m["PhysicsAggregateBody"], resetMotion(Transform(aggregate, aggregate.Pos, aggregate.Mat, tPos, tMat)), false);
            foreach (var b in bodies) addBody(b, tr[b], false);
            ulong stride = _m["TyreRecordStride"], f0 = _m["TyreFlag0"], f1 = _m["TyreFlag1"];
            for (int i = 0; i < 4; i++)
            {
                ulong spin = U64(physics + (ulong)i * ws + _m["WheelSpin"]);
                var s = tr[spin];
                var diag = D(contacts[i] + _m["BodyInverseDiagonal"], 3);
                Vec(diag, 3); if (diag.Any(v => v <= 0)) throw new LmuResetRefused("Invalid contact-body inertia.");
                var localOmega = Rot(T(s.Mat), s.Omega);
                var mom = Rot(s.Mat, new[] { localOmega[0] / diag[0], localOmega[1] / diag[1], localOmega[2] / diag[2] });
                addBody(contacts[i], Transform(new Body { Pos = s.Pos, Mat = s.Mat, Vel = s.Vel, Mom = mom, InvDiag = diag }, tPos, tMat, tPos, tMat), false);
                if (tyreCount[i] > 0)
                {
                    var rec = Read(tyreRecords[i], checked(tyreCount[i] * (int)stride));
                    for (int k = 0; k < tyreCount[i]; k++)
                    {
                        int st = k * (int)stride;
                        if (rec[st + (int)f0] != 0) fields.Add(new Field { Name = "contact reset flag", Addr = tyreRecords[i] + (ulong)st + f0, Payload = new byte[] { 0 } });
                        if (rec[st + (int)f1] != 0) fields.Add(new Field { Name = "contact reset flag", Addr = tyreRecords[i] + (ulong)st + f1, Payload = new byte[] { 0 } });
                    }
                }
                bytes("contact cache end", tyres[i] + _m["TyreCacheEnd"], BitConverter.GetBytes(tyreCacheBegin[i]), false, 0);
                doubles("wheel reset marker", physics + (ulong)i * ws + _m.WheelResetMarker, new[] { -double.MaxValue }, false);
                doubles("wheel rotation rate", physics + (ulong)i * ws + _m["WheelRate"], new[] { rates[i] }, false);
            }
            doubles("native pose reset field", physics + _m["PhysicsPoseReset"], new double[] { 0 }, false);
            bytes("vehicle pose dirty", vehicle + _m["VehiclePoseDirty"], new byte[] { 1 }, true, 0);
            // gearbox: the saved gear on a rolling reset, neutral on a standing one (as Inactive Reset does)
            gearSet = int.MinValue;
            if (_m.HasGear) { gearSet = keepSpeed ? target.Gear : 0; fields.AddRange(GearFields(vehicle, physics, gearSet, rates)); }
            // fuel back to the saved point, only if LMU's fuel value still equals telemetry (physics is paused)
            tyreNote = "";
            _heatWritten = _wearWritten = false; _heatNote = "";
            if (restoreTyres)
            {
                double fuelNow = D(physics + FuelOffset, 1)[0];
                if (double.IsNaN(target.Fuel)) tyreNote += " Fuel wasn't saved with this point.";
                else if (Math.Abs(fuelNow - pausedTel.mFuel) > 0.02) tyreNote += " Fuel skipped: LMU's fuel value didn't match telemetry.";
                else fields.Add(new Field { Name = "fuel", Addr = physics + FuelOffset, Payload = BitConverter.GetBytes(target.Fuel) });
                if (tyreNote == "") tyreNote = "FUEL";   // replaced after the reset with what telemetry shows
                // tyre temperatures (every thermal node's 5 layers, the bulk temperature and the 7 channels: Inactive Reset's layout) and
                // wear (every node's rubber depth and the wheel's wear value)
                if (target.Heat == null) _heatNote = " Tyre temperatures and wear weren't saved with this point" + (target.HeatWhy != null ? " (" + target.HeatWhy + ")." : ".");
                else
                {
                    var tyreFix = TyreFields(physics, target.Heat, pausedTel);
                    _heatNote = tyreFix.Note;
                    foreach (var f in tyreFix.Fields) f.Thermal = true;
                    fields.AddRange(tyreFix.Fields);
                    _heatWritten = tyreFix.Heat; _wearWritten = tyreFix.Wear;
                }
            }
            // lap repair (Inactive Reset's DirectReset.LapRepair): drop the jumped partial lap, put the car in the last sector so the
            // next line crossing counts as a new lap (untimed), and the lap after that is timed again
            if (_m.HasLap)
            {
                ulong c = Container(slot);
                int sector = I32(c + _m["LapSector"]), lapCount = I32(c + _m["LapCountFlag"]);
                if (sector < 0 || sector > 2 || lapCount < 0 || lapCount > 2) throw new LmuResetRefused("LMU's lap state doesn't look as expected.");
                fields.Add(new Field { Name = "pit state", Addr = c + _m["PitState"], Payload = BitConverter.GetBytes(0) });
                fields.Add(new Field { Name = "pit flag", Addr = c + _m["PitFlag"], Payload = new byte[] { 0 } });
                fields.Add(new Field { Name = "sector", Addr = c + _m["LapSector"], Payload = BitConverter.GetBytes(2) });
                fields.Add(new Field { Name = "lap counting", Addr = c + _m["LapCountFlag"], Payload = BitConverter.GetBytes(1) });
                fields.Add(new Field { Name = "next lap counts", Addr = c + _m["LapCountFlag"] + 4, Payload = new byte[] { 1 } });
            }
            // track limits (GhostCoach research, not Inactive Reset): end a cut's evaluation / warning that's still running, the way LMU
            // does when the car enters the garage. Otherwise the line crossing after the reset happens mid-evaluation and LMU makes that
            // lap untimed too ("lap not counted").
            _tlCleared = false;
            if (_m.HasTrackLimits)
            {
                ulong c = Container(slot);
                int tl = I32(c + _m["TrackLimitState"]);
                if (tl >= 0 && tl <= 7 && tl != LmuMotion.TrackLimitIdle)
                {
                    fields.Add(new Field { Name = "track-limits state", Addr = c + _m["TrackLimitState"], Payload = BitConverter.GetBytes(LmuMotion.TrackLimitIdle) });
                    _tlCleared = true;
                }
            }
            foreach (var f in fields) RequireWritable(f.Addr, f.Payload.Length);
            return fields;
        }

        public static string GearName(int g) { return g == 0 ? "neutral" : g < 0 ? "reverse" : "gear " + g; }

        /// Engine revs and clutch for a gear at the given wheel speeds (Inactive Reset's GearMotionPlan.Calculate).
        /// Wheel rates are negative going forwards; driveType 0 = rear, 1 = all, 2 = front wheels driven.
        internal static void GearTarget(int gear, int maxGear, double ratio, double[] w, int driveType, double idle, double revLimit, out double omega, out double clutch)
        {
            if (maxGear < 1 || maxGear > 8 || gear < -1 || gear > maxGear || double.IsNaN(ratio) || double.IsInfinity(ratio) || w.Length != 4 || w.Any(v => double.IsNaN(v) || double.IsInfinity(v)) ||
                double.IsNaN(idle) || double.IsNaN(revLimit) || double.IsInfinity(revLimit) || idle <= 0 || revLimit < idle || (gear > 0 && ratio <= 0) || (gear < 0 && ratio >= 0) || (gear == 0 && ratio != 0))
                throw new LmuResetRefused("The car's gearbox or engine values look wrong.");
            double driven;
            if (driveType == 0) driven = (w[2] + w[3]) / 2;
            else if (driveType == 1) driven = w.Average();
            else if (driveType == 2) driven = (w[0] + w[1]) / 2;
            else throw new LmuResetRefused("Unsupported driven wheels.");
            double coupled = -driven * ratio;
            if (double.IsNaN(coupled) || coupled < 0 || coupled > revLimit)
                throw new LmuResetRefused(GearName(gear) + " at the saved speed would over-rev the engine or turn it backwards. Set the point in a gear that fits the speed.");
            omega = Math.Max(idle, coupled);
            clutch = gear == 0 || coupled < idle ? 1 : 0;
        }

        List<Field> GearFields(ulong vehicle, ulong physics, int gear, double[] rates)
        {
            ulong engine = U64(physics + _m["PhysicsEngine"]);
            if (engine == 0 || engine % 8 != 0) throw new LmuResetRefused("No engine state for your car.");
            ulong size = (ulong)_m.ImageSize, slotOff = _m["EngineSetterSlot"];
            ulong table = U64(engine);
            if (table < _base || table - _base > size - slotOff - 8) throw new LmuResetRefused("Unsupported engine layout.");
            ulong fn = U64(table + slotOff);
            if (fn < _base || fn - _base > size - 9) throw new LmuResetRefused("The engine speed setter isn't LMU code.");
            var code = Read(fn, 9);
            if (code[0] != 0xF2 || code[1] != 0x0F || code[2] != 0x11 || code[3] != 0x89 || code[8] != 0xC3) throw new LmuResetRefused("Unsupported engine speed setter.");
            int omegaOff = BitConverter.ToInt32(code, 4);
            if (omegaOff <= 0 || omegaOff > 0x10000 || omegaOff % 8 != 0) throw new LmuResetRefused("Invalid engine speed field.");
            int maxGear = I32(physics + _m["GearMax"]);
            if (gear < -1 || gear > maxGear) throw new LmuResetRefused("The saved gear doesn't exist in this car.");
            double ratio = D(physics + _m["GearRatios"] + (ulong)(gear + 1) * 8, 1)[0];
            float revOverride = BitConverter.ToSingle(Read(physics + _m["GearRevOverrides"] + (ulong)(gear + 1) * 4, 4), 0);
            double revBase = D(physics + _m["GearRevBase"], 1)[0];
            double omega, clutch;
            GearTarget(gear, maxGear, ratio, rates, I32(physics + _m["GearDriveType"]), D(physics + _m["GearIdle"], 1)[0], revBase + revOverride, out omega, out clutch);
            Func<string, ulong, byte[], Field> f = (n, a, p) => new Field { Name = n, Addr = a, Payload = p };
            return new List<Field>
            {
                f("engine angular velocity", engine + (ulong)omegaOff, BitConverter.GetBytes(omega)),
                f("cached engine angular velocity", physics + _m["GearCachedOmega"], BitConverter.GetBytes(omega)),
                f("effective clutch", physics + _m["GearClutch"], BitConverter.GetBytes(clutch)),
                f("active gear rev adjustment", physics + _m["GearActiveRevOverride"], BitConverter.GetBytes((double)revOverride)),
                f("shift direction", physics + _m["GearShiftDirection"], BitConverter.GetBytes(0)),
                f("shift state", physics + _m["GearShiftState"], BitConverter.GetBytes(0)),
                f("input gear", physics + _m["GearInput"], BitConverter.GetBytes(gear)),
                f("requested gear", physics + _m["GearRequested"], BitConverter.GetBytes(gear)),
                f("previous gear", physics + _m["GearPrevious"], BitConverter.GetBytes(gear)),
                f("engaged gear", physics + _m["GearEngaged"], BitConverter.GetBytes(gear)),
                f("cached engaged gear", vehicle + _m["VehicleEngagedGear"], BitConverter.GetBytes(gear)),
                f("cached requested gear", vehicle + _m["VehicleRequestedGear"], BitConverter.GetBytes(gear)),
            };
        }

        static bool CacheMatches(byte[] e, byte[] a, int fs)
        {
            if (e.SequenceEqual(a)) return true;
            if (e.Length != a.Length || (fs != 4 && fs != 8) || e.Length % fs != 0) return false;
            for (int i = 0; i < e.Length; i += fs)
            {
                double x = fs == 4 ? BitConverter.ToSingle(e, i) : BitConverter.ToDouble(e, i), y = fs == 4 ? BitConverter.ToSingle(a, i) : BitConverter.ToDouble(a, i);
                if (double.IsNaN(x) || double.IsNaN(y) || Math.Abs(x - y) > 5e-7 * Math.Max(1, Math.Abs(x))) return false;
            }
            return true;
        }

        // ---------------- reset ----------------

        public string Reset(bool keepSpeed, bool restoreTyres)
        {
            if (Saved == null) throw new LmuResetRefused("Set a reset point first.");
            Attach(Log);
            RequireDriving();
            var first = Tel();
            if (Name(first.mTrackName) != Saved.Track || Name(first.mVehicleName) != Saved.Car) throw new LmuResetRefused("The reset point was set on another track or car.");
            RequireReleased(first, keepSpeed);
            int slot = PlayerSlot();
            if (I32(Container(slot) + _m["ControlOwner"]) != 0) throw new LmuResetRefused("You're not in control of the car.");
            Thread.Sleep(50);
            if (Tel().mElapsedTime <= first.mElapsedTime) throw new LmuResetRefused("Unpause LMU first.");

            ulong pause = _base + _m["PauseFlagRva"];
            RequireWritable(pause, 1);
            if (Read(pause, 1)[0] != 0) throw new LmuResetRefused("LMU is paused; unpause it first.");
            var sw = Stopwatch.StartNew();
            WriteVerified(pause, new byte[] { 1 });
            bool started = false;
            double frozen = 0;
            int gearSet = int.MinValue;
            string tyreNote = "";
            try
            {
                Thread.Sleep(100);
                var paused = Tel(); frozen = paused.mElapsedTime;
                Thread.Sleep(25);
                if (Tel().mElapsedTime != frozen || Read(pause, 1)[0] != 1) throw new LmuResetRefused("LMU's physics didn't pause.");
                if (AntiCheatProblem(null) != null) throw new LmuResetRefused(AntiCheatProblem(null));
                RequireReleased(paused, keepSpeed);
                ulong vehicle, physics; ulong[] bodies;
                var fields = Prepare(slot, Saved, keepSpeed, restoreTyres, paused, out vehicle, out physics, out bodies, out gearSet, out tyreNote);
                // the state must hold still while paused (if only tyre temperatures keep moving, they're left out instead)
                var before = fields.Select(f => Read(f.Addr, f.Payload.Length)).ToList();
                Thread.Sleep(25);
                bool heatMoved = false;
                for (int i = 0; i < fields.Count; i++)
                    if (!Read(fields[i].Addr, fields[i].Payload.Length).SequenceEqual(before[i]))
                    {
                        if (!fields[i].Thermal) throw new LmuResetRefused("LMU's physics state moved while paused.");
                        heatMoved = true;
                    }
                if (heatMoved) { fields.RemoveAll(f => f.Thermal); _heatWritten = _wearWritten = false; _heatNote = " Tyre temperatures and wear skipped: LMU kept changing them while paused."; }
                Action boundary = () => { if (Read(pause, 1)[0] != 1 || Tel().mElapsedTime != frozen) throw new LmuResetRefused("LMU's pause ended during the reset."); };
                started = true;
                int thermal = 0;
                foreach (var f in fields) { if (!f.Thermal || thermal++ % 64 == 0) boundary(); WriteVerified(f.Addr, f.Payload); }
                boundary();
                foreach (var f in fields.Where(f => !f.Invalidation))
                    if (!CacheMatches(f.Payload, Read(f.Addr, f.Payload.Length), f.FloatSize)) throw new LmuResetRefused("The " + f.Name + " changed after writing.");
                Log("LMU reset: wrote " + fields.Count + " fields in " + sw.ElapsedMilliseconds + " ms.");
            }
            catch (Exception ex)
            {
                if (!started) { try { WriteVerified(pause, new byte[] { 0 }); } catch (Exception) { } }
                throw new LmuResetRefused((started ? "Reset failed partway, so LMU's physics is left paused to be safe. Restart LMU before driving again. " : "Reset refused: ") + ex.Message);
            }
            WriteVerified(pause, new byte[] { 0 });

            // watch it settle: the car must stay near the point for 2 s of simulation
            var wait = Stopwatch.StartNew();
            double speed0 = keepSpeed ? Saved.Speed : 0;
            int firstGear = int.MinValue;
            while (wait.ElapsedMilliseconds < 6000)
            {
                var t = Tel();
                double el = t.mElapsedTime - frozen;
                if (el > 0)
                {
                    if (firstGear == int.MinValue)
                    {
                        firstGear = t.mGear;
                        if (tyreNote == "FUEL")
                            tyreNote = Math.Abs(t.mFuel - Saved.Fuel) < 0.1 ? string.Format(" Fuel put back ({0:0.0} L).", t.mFuel)
                                : string.Format(" Fuel was written but LMU shows {0:0.0} L (saved {1:0.0}).", t.mFuel, Saved.Fuel);
                        if (_heatWritten || _wearWritten) _heatNote += HeatResult(Saved.Heat, t, _heatWritten, _wearWritten);
                    }
                    double dist = Math.Sqrt(Math.Pow(t.mPos.x - Saved.Pos[0], 2) + Math.Pow(t.mPos.y - Saved.Pos[1], 2) + Math.Pow(t.mPos.z - Saved.Pos[2], 2));
                    double sp = Math.Sqrt(t.mLocalVel.x * t.mLocalVel.x + t.mLocalVel.y * t.mLocalVel.y + t.mLocalVel.z * t.mLocalVel.z);
                    if (dist > 5 + el * (Math.Max(speed0, sp) + 10)) return "The reset was written, but the car didn't stay at the point (it moved " + dist.ToString("0") + " m).";
                    if (el >= 2)
                    {
                        if (gearSet == int.MinValue) return "Reset done (gear not restored: " + (_m.GearProblem ?? "gearbox not found in this LMU version") + ")." + (tyreNote == "FUEL" ? "" : tyreNote) + _heatNote + (_tlCleared ? " Track-limits warning cleared." : "");
                        string lap = tyreNote + _heatNote + (_tlCleared ? " Track-limits warning cleared." : "") + (_m.HasLap ? "" : " Lap counting wasn't repaired (" + (_m.LapProblem ?? "not found") + "), so the next line crossing may not count.");
                        return (firstGear == gearSet ? "Reset done, in " + GearName(gearSet) + "." : "Reset done, but LMU showed " + GearName(firstGear) + " instead of " + GearName(gearSet) + ".") + lap;
                    }
                }
                Thread.Sleep(20);
            }
            return "The reset was written, but LMU's simulation didn't resume for 2 s to confirm it.";
        }
    }
}
