// Finds where LMU keeps the car's physics state, by scanning the game's own code for byte patterns.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset: MotionLayout.cs, CodeAnchor.cs,
// AutomaticOffsets.cs, SpotTableResolver.cs), MIT License, Copyright (c) 2026 Kyraws.
// Every field must resolve to exactly one place (and agree across its patterns), or the reset refuses.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace GhostCoach
{
    public class LmuMotionException : Exception { public LmuMotionException(string m) : base(m) { } }

    static partial class LmuMotion
    {
        public const int Version = 5;   // 2: gearbox and engine fields; 3: lap repair fields; 4: tyre inventory and thermal fields; 5: track-limits state

        /// One byte pattern: ?? = any byte. operand = where the value sits in the match, width 1 or 4.
        /// kind "value" reads the number, "rip" turns it into a module address, "lea-shl" decodes a stride.
        public class A
        {
            public byte?[] Pattern; public int Operand, Width, Next; public string Kind; public bool Signed; public A Alternate;
            public A(string pattern, int operand, int width, string kind, int next, bool signed, A alternate)
            {
                Pattern = pattern.Split(' ').Select(t => t == "??" ? (byte?)null : Convert.ToByte(t, 16)).ToArray();
                Operand = operand; Width = width; Kind = kind; Next = next; Signed = signed; Alternate = alternate;
            }
        }

        public class Ranges { public List<int[]> Code = new List<int[]>(), Data = new List<int[]>(); }

        public static Ranges Sections(byte[] image)
        {
            var r = new Ranges();
            if (image.Length < 0x1000 || image[0] != 'M' || image[1] != 'Z') throw new LmuMotionException("Not a PE image.");
            int pe = BitConverter.ToInt32(image, 0x3C);
            if (pe < 0x40 || pe > image.Length - 24 || BitConverter.ToUInt32(image, pe) != 0x4550) throw new LmuMotionException("Invalid PE header.");
            int count = BitConverter.ToUInt16(image, pe + 6), optional = BitConverter.ToUInt16(image, pe + 20);
            int table = pe + 24 + optional;
            for (int i = 0; i < count; i++)
            {
                int at = table + i * 40;
                uint size = BitConverter.ToUInt32(image, at + 8), start = BitConverter.ToUInt32(image, at + 12), flags = BitConverter.ToUInt32(image, at + 36);
                if ((ulong)start + size > (ulong)image.Length) continue;
                if ((flags & 0x20000000) != 0) r.Code.Add(new[] { (int)start, (int)(start + size) });
                else if ((flags & 0x80000000) != 0) r.Data.Add(new[] { (int)start, (int)(start + size) });
            }
            if (r.Code.Count == 0) throw new LmuMotionException("No code sections.");
            return r;
        }

        /// The one place the pattern matches in code, -1 if none; throws if it matches twice.
        static int Match(byte[] image, Ranges ranges, byte?[] pattern, string name)
        {
            int prefixLen = 0; while (prefixLen < pattern.Length && pattern[prefixLen].HasValue) prefixLen++;
            if (prefixLen == 0) throw new LmuMotionException("Invalid pattern for " + name);
            byte first = pattern[0].Value;
            int match = -1;
            foreach (var range in ranges.Code)
            {
                int at = range[0], end = range[1] - pattern.Length;
                while (at <= end)
                {
                    at = Array.IndexOf(image, first, at, end - at + 1);
                    if (at < 0) break;
                    bool ok = true;
                    for (int i = 1; i < pattern.Length && ok; i++) ok = !pattern[i].HasValue || pattern[i].Value == image[at + i];
                    if (ok)
                    {
                        if (match >= 0) throw new LmuMotionException("Ambiguous pattern for " + name);
                        match = at;
                    }
                    at++;
                }
            }
            return match;
        }

        static ulong Resolve(byte[] image, Ranges ranges, A anchor, string name)
        {
            int match = Match(image, ranges, anchor.Pattern, name);
            if (anchor.Alternate != null)
            {
                int other = Match(image, ranges, anchor.Alternate.Pattern, name);
                if (other >= 0)
                {
                    if (match >= 0) throw new LmuMotionException("Ambiguous pattern for " + name);
                    match = other; anchor = anchor.Alternate;
                }
            }
            if (match < 0) throw new LmuMotionException("Can't find " + name + " in this LMU version.");
            int operand = match + anchor.Operand;
            long value = anchor.Width == 1 ? (anchor.Signed ? (long)(sbyte)image[operand] : image[operand]) : BitConverter.ToInt32(image, operand);
            if (anchor.Kind == "lea-shl")
            {
                int shift = image[operand + 4];
                if (shift > 8) throw new LmuMotionException("Invalid shift for " + name);
                value = (1 + (1 << (image[operand] >> 6))) << shift;
            }
            bool isRva = name.EndsWith("Rva", StringComparison.Ordinal);
            if (anchor.Kind == "rip") value += match + anchor.Next;
            if (value <= 0 || value > (isRva ? image.Length : 0x50000)) throw new LmuMotionException("Invalid value for " + name);
            return (ulong)value;
        }

        // ---------------- slot containers (from SpotTableResolver) ----------------

        static bool TryRip(byte[] image, int at, int disp, int length, out uint rva)
        {
            long v = (long)at + length + BitConverter.ToInt32(image, at + disp);
            rva = v >= 0 && v < image.Length ? (uint)v : 0;
            return v >= 0 && v < image.Length;
        }
        static bool InData(Ranges r, uint rva, long bytes) { return r.Data.Any(s => rva >= s[0] && rva + bytes <= s[1]); }
        static bool InCode(Ranges r, long rva) { return r.Code.Any(s => rva >= s[0] && rva < s[1]); }

        static uint ContainerStride(byte[] image, Ranges r)
        {
            var sites = new Dictionary<uint, List<int>>();
            foreach (var s in r.Code)
                for (int at = s[0]; at < s[1] - 7; at++)
                {
                    if (image[at] != 0x48 || image[at + 1] != 0x69 || (image[at + 2] & 0xC0) != 0xC0) continue;
                    uint stride = BitConverter.ToUInt32(image, at + 3);
                    if (stride < 0x40000 || stride > 0x80000 || stride % 8 != 0) continue;
                    List<int> l; if (!sites.TryGetValue(stride, out l)) sites[stride] = l = new List<int>();
                    l.Add(at);
                }
            var ranked = sites.OrderByDescending(p => p.Value.Count).ToArray();
            if (ranked.Length == 0 || ranked[0].Value.Count < 20 || ranked[0].Value.Last() - ranked[0].Value[0] <= 0x1000 ||
                (ranked.Length > 1 && ranked[0].Value.Count <= ranked[1].Value.Count * 10)) throw new LmuMotionException("Can't find the car slot size.");
            return ranked[0].Key;
        }

        static uint ContainerArray(byte[] image, Ranges r, uint stride)
        {
            var sites = new Dictionary<uint, List<int>>();
            foreach (var s in r.Code)
                for (int at = s[0] + 128; at < s[1] - 10; at++)
                {
                    if (image[at] != 0x48 || image[at + 1] != 0x69 || (image[at + 2] & 0xC0) != 0xC0 || BitConverter.ToUInt32(image, at + 3) != stride ||
                        image[at + 7] != 0x49 || image[at + 8] != 0x03 || (image[at + 9] & 0xC0) != 0xC0 || ((image[at + 9] >> 3) & 7) != ((image[at + 2] >> 3) & 7)) continue;
                    int baseReg = image[at + 9] & 7;
                    for (int lea = at - 7; lea >= at - 128; lea--)
                    {
                        uint arrayBase;
                        if (image[lea] != 0x4C || image[lea + 1] != 0x8D || image[lea + 2] != 0x05 + (baseReg << 3) ||
                            !TryRip(image, lea, 3, 7, out arrayBase) || !InData(r, arrayBase, (long)stride * 0x69)) continue;
                        List<int> l; if (!sites.TryGetValue(arrayBase, out l)) sites[arrayBase] = l = new List<int>();
                        l.Add(at);
                        break;
                    }
                }
            var ranked = sites.OrderByDescending(p => p.Value.Count).ToArray();
            if (ranked.Length == 0 || ranked[0].Value.Count < 2 || ranked[0].Value.Last() - ranked[0].Value[0] <= 0x1000 ||
                (ranked.Length > 1 && ranked[0].Value.Count <= ranked[1].Value.Count * 3)) throw new LmuMotionException("Can't find the car slot table.");
            return ranked[0].Key;
        }

        static uint SlotIndexOffset(byte[] image, Ranges r)
        {
            var found = new List<int[]>();   // site, slot, pit, garage, transform
            foreach (var s in r.Code)
                for (int site = s[0]; site < s[1] - 160; site++)
                {
                    if (image[site] != 0x83 || image[site + 1] != 0xBB || image[site + 6] != 0x68) continue;
                    uint slot = BitConverter.ToUInt32(image, site + 2);
                    for (int at = site + 7; at < site + 136; at++)
                    {
                        if (image[at] != 0x44 || image[at + 1] != 0x8B || image[at + 2] != 0x83) continue;
                        uint garage = BitConverter.ToUInt32(image, at + 3);
                        for (int p = at + 7; p < at + 27; p++)
                        {
                            if (image[p] != 0x8B || image[p + 1] != 0x93) continue;
                            uint pit = BitConverter.ToUInt32(image, p + 2);
                            if (pit <= slot || pit - slot > 0x100 || garage != pit + 4) continue;
                            for (int call = p + 6; call < p + 24; call++)
                            {
                                if (image[call] != 0xE8) continue;
                                long target = (long)call + 5 + BitConverter.ToInt32(image, call + 1);
                                if (target < 0 || target >= image.Length || !InCode(r, target)) continue;
                                found.Add(new[] { site, (int)slot, (int)pit, (int)garage, (int)target });
                                break;
                            }
                            break;
                        }
                        if (found.Count > 0 && found.Last()[0] == site) break;
                    }
                }
            if (found.Count < 2 || !found.Any(m => m[0] - found[0][0] > 0x1000) ||
                found.Any(m => m[1] != found[0][1] || m[2] != found[0][2] || m[3] != found[0][3] || m[4] != found[0][4]))
                throw new LmuMotionException("Can't find the player slot index.");
            return (uint)found[0][1];
        }

        static uint ControlOwnerOffset(byte[] image, Ranges r, uint slotIndex)
        {
            var strong = new List<int[]>(); var witnesses = new List<int[]>();
            foreach (var s in r.Code)
                for (int at = s[0]; at < s[1] - 33; at++)
                {
                    if (image[at] != 0x83 || image[at + 1] != 0xBB || image[at + 6] != 0x01) continue;
                    uint owner = BitConverter.ToUInt32(image, at + 2);
                    if (owner < 0x1000 || owner >= slotIndex || owner % 4 != 0) continue;
                    witnesses.Add(new[] { at, (int)owner });
                    if (image[at + 7] != 0x0F || image[at + 8] != 0x85) continue;
                    var tail = new byte[] { 0x41, 0xB0, 0x01, 0x33, 0xD2, 0x48, 0x8B, 0xCB };
                    bool ok = true; for (int i = 0; i < 8 && ok; i++) ok = image[at + 13 + i] == tail[i];
                    if (!ok || image[at + 21] != 0xE8 || image[at + 26] != 0x83 || image[at + 27] != 0xBB || image[at + 32] != 0x68 ||
                        BitConverter.ToUInt32(image, at + 28) != slotIndex) continue;
                    long handoff = (long)at + 26 + BitConverter.ToInt32(image, at + 22);
                    if (!InCode(r, handoff)) continue;
                    strong.Add(new[] { at, (int)owner });
                }
            if (strong.Count == 0 || strong.Any(x => x[1] != strong[0][1]) || !witnesses.Any(w => w[1] == strong[0][1] && Math.Abs(w[0] - strong[0][0]) > 0x1000))
                throw new LmuMotionException("Can't find the car control owner.");
            return (uint)strong[0][1];
        }

        // ---------------- the layout ----------------

        public class Result
        {
            public string Hash; public int ImageSize;
            public Dictionary<string, ulong> F = new Dictionary<string, ulong>();
            public List<KeyValuePair<ulong, string>> Probes = new List<KeyValuePair<ulong, string>>();   // rva, hex bytes: must still match at run time
            public ulong this[string k] { get { ulong v; if (!F.TryGetValue(k, out v)) throw new LmuMotionException("Missing " + k); return v; } }
            public ulong WheelCacheStride { get { return this["VehicleWheelRoad1"] - this["VehicleWheelRoad0"]; } }
            public ulong WheelResetMarker { get { return this["WheelRecordBase"] + this["WheelResetRelative"]; } }
            public bool HasGear { get { return GearSeeds.Keys.All(F.ContainsKey); } }
            public string GearProblem, LapProblem, TyreProblem, TrackLimitProblem;
            public bool HasLap { get { return LapKeys.All(F.ContainsKey); } }
            public bool HasTyre { get { return TyreKeys.All(F.ContainsKey); } }
            public bool HasTrackLimits { get { return F.ContainsKey("TrackLimitState"); } }
        }

        public static Result Discover(byte[] image, string hash)
        {
            var ranges = Sections(image);
            var res = new Result { Hash = hash, ImageSize = image.Length };
            foreach (var field in Seeds)
            {
                ulong? value = null;
                foreach (var anchor in field.Value)
                {
                    ulong v = Resolve(image, ranges, anchor, field.Key);
                    if (value.HasValue && value.Value != v) throw new LmuMotionException("Patterns disagree on " + field.Key);
                    value = v;
                }
                res.F[field.Key] = value.Value;
            }
            uint stride = ContainerStride(image, ranges);
            res.F["ContainerStride"] = stride;
            res.F["ContainerArrayRva"] = ContainerArray(image, ranges, stride);
            uint slot = SlotIndexOffset(image, ranges);
            res.F["SlotIndex"] = slot;
            res.F["ControlOwner"] = ControlOwnerOffset(image, ranges, slot);
            // a few code bytes to check at run time that the code is still the same
            foreach (var field in Seeds)
            {
                int at = Match(image, ranges, field.Value[0].Pattern, field.Key);
                if (at < 0 && field.Value[0].Alternate != null) at = Match(image, ranges, field.Value[0].Alternate.Pattern, field.Key);
                if (at >= 0) res.Probes.Add(new KeyValuePair<ulong, string>((ulong)at, Hex(image, at, 16)));
            }
            Validate(res);
            // gearbox and engine (Inactive Reset's GearMotionPlan): optional, a miss only turns gear restore off
            try
            {
                var g = new Dictionary<string, ulong>();
                var probes = new List<KeyValuePair<ulong, string>>();
                foreach (var field in GearSeeds)
                {
                    ulong? value = null;
                    foreach (var anchor in field.Value)
                    {
                        ulong v = Resolve(image, ranges, anchor, field.Key);
                        if (value.HasValue && value.Value != v) throw new LmuMotionException("Patterns disagree on " + field.Key);
                        value = v;
                    }
                    if (value.Value == 0 || value.Value > 0x50000) throw new LmuMotionException("Invalid " + field.Key);
                    g[field.Key] = value.Value;
                    int at = Match(image, ranges, field.Value[0].Pattern, field.Key);
                    if (at < 0 && field.Value[0].Alternate != null) at = Match(image, ranges, field.Value[0].Alternate.Pattern, field.Key);
                    if (at >= 0) probes.Add(new KeyValuePair<ulong, string>((ulong)at, Hex(image, at, 16)));
                }
                if (g["EngineSetterSlot"] % 8 != 0 || g["EngineSetterSlot"] > 0x400) throw new LmuMotionException("Invalid engine setter slot.");
                foreach (var kv in g) res.F[kv.Key] = kv.Value;
                res.Probes.AddRange(probes);
            }
            catch (LmuMotionException ex) { res.GearProblem = ex.Message; }
            DiscoverLap(image, ranges, res);
            DiscoverTyre(image, ranges, res);
            DiscoverTrackLimits(image, ranges, res);
            return res;
        }

        static string Hex(byte[] b, int at, int n) { var sb = new StringBuilder(); for (int i = 0; i < n; i++) sb.Append(b[at + i].ToString("X2")); return sb.ToString(); }

        /// The same consistency checks Inactive Reset makes: fields that must sit next to each other, wheel and body layout.
        static void Validate(Result r)
        {
            foreach (var f in r.F)
            {
                bool rva = f.Key.EndsWith("Rva", StringComparison.Ordinal);
                if (f.Value == 0 || (!rva && f.Key != "ContainerStride" && f.Value > 0x50000)) throw new LmuMotionException("Invalid " + f.Key);
            }
            Func<string, ulong> v = k => r[k];
            if (v("PhysicsBodiesEnd") != v("PhysicsBodiesBegin") + 8 || v("PhysicsChassisEnd") != v("PhysicsChassisBegin") + 8 || v("TyreCacheEnd") != v("TyreCacheBegin") + 8 ||
                v("TyreRecords") != v("TyreCount") + 8 ||
                v("PhysicsAggregatePosition") != v("PhysicsAggregateBody") + v("BodyPosition") || v("PhysicsAggregateMatrix") != v("PhysicsAggregateBody") + v("BodyMatrix") ||
                v("VehicleCollisionPosition") != v("VehicleCollisionBody") + v("BodyPosition") || v("VehicleCollisionVelocity") != v("VehicleCollisionBody") + v("BodyVelocity") ||
                v("CollisionEndRva") != v("CollisionBeginRva") + 8 || v("CollisionDescriptor1") != v("CollisionDescriptor0") + 8 ||
                v("CollisionEntryStride") < v("CollisionDescriptor1") + 8 || v("CollisionEntryStride") % 8 != 0 ||
                v("CollisionDescriptorVehicle") != v("CollisionDescriptorType") + 4 ||
                v("TyreRecordStride") < 8 || v("TyreRecordStride") > 4096 || v("TyreRecordStride") <= Math.Max(v("TyreFlag0"), v("TyreFlag1")) || v("TyreRecordStride") % 8 != 0 || v("TyreFlag0") == v("TyreFlag1") ||
                v("WheelStride") < 0x100 || v("WheelStride") > 0x10000 || v("VehicleWheelRoad1") <= v("VehicleWheelRoad0") ||
                v("VehicleWheelRoad2") != v("VehicleWheelRoad0") + 2 * r.WheelCacheStride || v("VehicleWheelRoad3") != v("VehicleWheelRoad0") + 3 * r.WheelCacheStride)
                throw new LmuMotionException("The fields found don't fit together the way they should.");
            foreach (var k in new[] { "WheelSpin", "WheelUpright", "WheelRadius", "WheelRate", "WheelTyre" })
                if (v(k) < v("WheelRecordBase") || v(k) >= v("WheelRecordBase") + v("WheelStride")) throw new LmuMotionException("Inconsistent wheel layout.");
            if (r.WheelResetMarker < v("WheelRecordBase") || r.WheelResetMarker >= v("WheelRecordBase") + v("WheelStride")) throw new LmuMotionException("Inconsistent wheel layout.");
            var body = new[] { new[] { v("BodyPosition"), 24UL }, new[] { v("BodyVelocity"), 24UL }, new[] { v("BodyMatrix"), 72UL }, new[] { v("BodyMomentum"), 24UL },
                new[] { v("BodyInverseDiagonal"), 24UL }, new[] { v("BodyInverseInertia"), 48UL }, new[] { v("BodyOmega"), 24UL }, new[] { v("BodyInertia"), 24UL } }.OrderBy(x => x[0]).ToArray();
            for (int i = 0; i < body.Length; i++)
                if (body[i][0] % 8 != 0 || (i > 0 && body[i - 1][0] + body[i - 1][1] > body[i][0])) throw new LmuMotionException("Overlapping rigid-body fields.");
        }

        // ---------------- cache per LMU exe ----------------

        static string CachePath(string hash) { return Path.Combine(Controller.DataRoot, "lmu_reset_motion_" + hash.Substring(0, 16) + ".txt"); }

        public static Result Load(string hash)
        {
            var path = CachePath(hash);
            if (!File.Exists(path)) return null;
            try
            {
                var r = new Result { Hash = hash };
                foreach (var line in File.ReadAllLines(path))
                {
                    var p = line.Split(' ');
                    if (p.Length < 2) continue;
                    if (p[0] == "version" && p[1] != Version.ToString()) return null;
                    else if (p[0] == "hash" && p[1] != hash) return null;
                    else if (p[0] == "image") r.ImageSize = int.Parse(p[1]);
                    else if (p[0] == "probe" && p.Length == 3) r.Probes.Add(new KeyValuePair<ulong, string>(ulong.Parse(p[1], NumberStyles.HexNumber), p[2]));
                    else if (p[0] != "version" && p[0] != "hash") r.F[p[0]] = ulong.Parse(p[1], NumberStyles.HexNumber);
                }
                Validate(r);
                return r;
            }
            catch (Exception) { return null; }
        }

        public static void Save(Result r)
        {
            var lines = new List<string> { "version " + Version, "hash " + r.Hash, "image " + r.ImageSize };
            lines.AddRange(r.F.Select(f => f.Key + " " + f.Value.ToString("X")));
            lines.AddRange(r.Probes.Select(p => "probe " + p.Key.ToString("X") + " " + p.Value));
            File.WriteAllLines(CachePath(r.Hash), lines);
        }

        public static string FileHash(string exe)
        {
            using (var sha = SHA256.Create()) using (var f = File.OpenRead(exe))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
        }
    }
}
