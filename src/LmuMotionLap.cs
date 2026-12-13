// Lap repair fields for the LMU reset: lap counting, sector and pit state in the car's container, so the line crossing after a reset counts.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset: discovery-seeds.json, AutomaticOffsets.ResolveField,
// SpotTableResolver.FindPitState, DirectReset.LapRepair), MIT License, Copyright (c) 2026 Kyraws.
using System;
using System.Collections.Generic;
using System.Linq;

namespace GhostCoach
{
    static partial class LmuMotion
    {
        static readonly Dictionary<string, string[]> LapSeeds = new Dictionary<string, string[]>
        {
            { "LapCountFlag", new[] {
                "3:0F B6 81 ?? ?? ?? ?? 48 8B CB C0 E0 04 41 88 43 ?? 48 83 C4 40 5B E9 ?? ?? ?? ?? 48 83 C4 40 5B C3 CC CC CC CC CC CC CC",
                "2:83 BB ?? ?? ?? ?? 02 0F 84 ?? ?? ?? ?? 83 BA ?? ?? ?? ?? 06 0F 85 ?? ?? ?? ?? 83 BA ?? ?? ?? ?? 02 0F 85 ?? ?? ?? ?? EB ??",
                "2:83 B9 ?? ?? ?? ?? 02 0F 94 C0 C3 32 C0 C3 CC CC CC CC CC CC CC CC CC CC CC 33 C0 48 89 81 ?? ?? ?? ?? 48 89 81 ?? ?? ?? ??",
                "3:41 83 BE ?? ?? ?? ?? 02 75 ?? 41 C7 86 ?? ?? ?? ?? 01 00 00 00 41 80 BF ?? ?? ?? ?? 00 74 ?? C6 44 24 ?? 00 C6 44 24 ?? 00" } },
            { "LapSector", new[] {
                "4:43 89 84 04 ?? ?? ?? ?? 41 FF C7 33 C0 38 05 ?? ?? ?? ?? 0F 95 C0 44 3B F8 0F 8C ?? ?? ?? ?? 48 8D 4C 24 ?? E8 ?? ?? ?? ??",
                "3:41 8B 88 ?? ?? ?? ?? 8D 41 ?? 83 F9 02 44 0F 45 F0 B8 56 55 55 55 41 F7 EE 8B C2 C1 E8 1F 03 D0 8D 04 52 44 2B F0 41 FF C6",
                "2:8B 97 ?? ?? ?? ?? 8D 42 ?? 8B CE 83 FA 02 0F 45 C8 89 8D ?? ?? ?? ?? 84 DB 74 ?? 80 BF ?? ?? ?? ?? 00 74 ?? F2 0F 10 05 ?? ?? ?? ??",
                "3:44 8B 82 ?? ?? ?? ?? 33 C0 41 83 F8 02 41 8D 48 ?? 0F 45 C1 C3 CC CC CC CC CC CC CC CC CC CC CC 48 8D 05 ?? ?? ?? ?? C3" } },
            // LMU's driving-standards (track limits) state per car: 5 = nothing pending; a cut starts an evaluation (0, 2, 3 ...) that
            // shows "Off Track" / "Evaluating..." and makes a lap started during it untimed. GhostCoach research (Dec 2026), not Inactive
            // Reset. The first pattern is LMU's own "mov dword [car+state], 5" when the car enters the garage: it must match.
            { "TrackLimitState", new[] {
                "17:80 8B ?? ?? ?? ?? 02 BA FF FF FF FF 48 8B CB C7 83 ?? ?? ?? ?? 05 00 00 00",
                "2:8B 8E ?? ?? ?? ?? 8D 41 FE 0F 57 F6",
                "2:83 BE ?? ?? ?? ?? 00 75 ?? E8 ?? ?? ?? ?? 48 8D 15",
                "2:83 B8 ?? ?? ?? ?? 04 75 0B 83 B8 ?? ?? ?? ?? 06 0F 9E C0 C3",
                "2:83 B8 ?? ?? ?? ?? 04 75 16 83 B8 ?? ?? ?? ?? 06 7F" } },
        };

        /// The track-limits state LMU itself writes when the car goes to the garage: no evaluation, warning or penalty pending.
        public const int TrackLimitIdle = 5;

        static void DiscoverTrackLimits(byte[] image, Ranges ranges, Result res)
        {
            try
            {
                string s = LapSeeds["TrackLimitState"][0];
                var clear = new A(s.Substring(s.IndexOf(':') + 1), 17, 4, "value", 21, false, null);
                int at = Match(image, ranges, clear.Pattern, "TrackLimitState");
                if (at < 0) throw new LmuMotionException("Can't find where LMU clears its track-limits state.");
                uint v = SeedField(image, ranges, "TrackLimitState");
                if (BitConverter.ToUInt32(image, at + 17) != v || v % 4 != 0 || v + 4 > res["ContainerStride"] || LapKeys.Any(k => res.F.ContainsKey(k) && res.F[k] == v))
                    throw new LmuMotionException("The track-limits state doesn't fit the car layout.");
                res.F["TrackLimitState"] = v;
                res.Probes.Add(new KeyValuePair<ulong, string>((ulong)at, Hex(image, at, 16)));
            }
            catch (LmuMotionException ex) { res.TrackLimitProblem = ex.Message; }
        }

        /// At least two readers must be found, each once, and agree (as ResolveField).
        static uint SeedField(byte[] image, Ranges ranges, string name)
        {
            uint? found = null; int sites = 0;
            foreach (var s in LapSeeds[name])
            {
                int colon = s.IndexOf(':');
                int operand = int.Parse(s.Substring(0, colon));
                var a = new A(s.Substring(colon + 1), operand, 4, "value", operand + 4, false, null);
                int at = Match(image, ranges, a.Pattern, name);
                if (at < 0) continue;
                uint v = BitConverter.ToUInt32(image, at + operand);
                if (v < 0x20 || v > 0x50000 || (found.HasValue && found.Value != v)) throw new LmuMotionException("Disagreeing readers for " + name);
                found = v; sites++;
            }
            if (!found.HasValue || sites < 2) throw new LmuMotionException("Can't find " + name);
            return found.Value;
        }

        /// Pit state and the pit flag 0x10 after it: the reset writer "mov [rdi+state],ebp; mov word [rdi+flag],0" whose state is compared in 5+ places.
        static void PitState(byte[] image, Ranges ranges, out uint state, out uint flag)
        {
            var writers = new List<uint[]>();
            var compares = new Dictionary<uint, List<int>>();
            foreach (var r in ranges.Code)
                for (int at = r[0]; at < r[1] - 16; at++)
                {
                    if (image[at] == 0x89 && image[at + 1] == 0xAF && image[at + 6] == 0x66 && image[at + 7] == 0xC7 && image[at + 8] == 0x87 && image[at + 13] == 0 && image[at + 14] == 0)
                    {
                        uint s = BitConverter.ToUInt32(image, at + 2), f = BitConverter.ToUInt32(image, at + 9);
                        if (s >= 0x8000 && s < 0xB000 && f == s + 0x10) writers.Add(new[] { s, f });
                    }
                    if (image[at] == 0x83 && (image[at + 1] & 0xF8) == 0xB8 && image[at + 1] != 0xBC && image[at + 6] >= 1 && image[at + 6] <= 6)
                    {
                        uint s = BitConverter.ToUInt32(image, at + 2);
                        if (s < 0x8000 || s >= 0xB000) continue;
                        List<int> l; if (!compares.TryGetValue(s, out l)) compares[s] = l = new List<int>();
                        l.Add(at);
                    }
                }
            var m = writers.Where(w => { List<int> l; return compares.TryGetValue(w[0], out l) && l.Count >= 5 && l[l.Count - 1] - l[0] > 0x1000; }).ToArray();
            if (m.Length != 1) throw new LmuMotionException("Can't find the pit state uniquely.");
            state = m[0][0]; flag = m[0][1];
        }

        public static readonly string[] LapKeys = { "LapCountFlag", "LapSector", "PitState", "PitFlag" };

        static void DiscoverLap(byte[] image, Ranges ranges, Result res)
        {
            try
            {
                uint count = SeedField(image, ranges, "LapCountFlag"), sector = SeedField(image, ranges, "LapSector"), state, flag;
                PitState(image, ranges, out state, out flag);
                if (new[] { count, count + 4, sector, state, flag }.Distinct().Count() != 5) throw new LmuMotionException("Lap fields overlap.");
                res.F["LapCountFlag"] = count; res.F["LapSector"] = sector; res.F["PitState"] = state; res.F["PitFlag"] = flag;
            }
            catch (LmuMotionException ex) { res.LapProblem = ex.Message; }
        }
    }
}
