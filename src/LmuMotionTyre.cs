// Tyre fields for the LMU reset and tyre preparation: the fitted tyre inventory records, and each tyre's thermal nodes.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset: discovery-tyres.json, AutomaticTyreOffsets.cs,
// CodeAnchor.cs), MIT License, Copyright (c) 2026 Kyraws.
// Every field must match exactly once and agree across its patterns, and the fields must fit together the way Inactive Reset
// checks; a miss only turns the tyre features off.
using System;
using System.Collections.Generic;
using System.Linq;

namespace GhostCoach
{
    static partial class LmuMotion
    {
        /// One tyre pattern. BaseOperand (if set): a lea in the match must point at the module base, as Inactive Reset proves it.
        class T
        {
            public A Anchor; public int BaseOperand = -1, BaseNext;
            public T(A anchor) { Anchor = anchor; }
            public T(A anchor, int baseOperand, int baseNext) { Anchor = anchor; BaseOperand = baseOperand; BaseNext = baseNext; }
        }

        static readonly Dictionary<string, T[]> TyreSeeds = new Dictionary<string, T[]>
        {
            { "TyrePhysicsPointer", new[] {
                new T(new A("F3 0F 11 81 ?? ?? ?? ?? 83 B9 ?? ?? ?? ?? 00 75 ?? 48 8B 89 ?? ?? ?? ?? 0F 28 DF 0F 5A D0 33 D2", 20, 4, "value", 24, false, null)),
                new T(new A("F3 0F 11 00 83 BB ?? ?? ?? ?? 00 75 ?? 48 8B 8B ?? ?? ?? ?? 0F 28 DF 0F 5A D0 BA 01 00 00 00", 16, 4, "value", 20, false, null)) } },
            { "TyreInventoryRva", new[] {
                new T(new A("E8 ?? ?? ?? ?? 48 8D 0C 7F C6 84 24 ?? ?? ?? ?? 00 48 8D 05 ?? ?? ?? ?? 44 89 74 24 ?? 48 8D 2C C8 48 8B CD", 20, 4, "rip", 24, false, null)),
                new T(new A("48 63 F2 49 8B E9 49 63 F8 48 8D 15 ?? ?? ?? ?? 48 69 CF ?? ?? ?? ?? 0F 29 74 24 ?? 4C 8D 14 76", 12, 4, "rip", 16, false, null)) } },
            { "TyreSelectedRva", new[] {
                new T(new A("4C 63 EA 0F 29 B4 24 ?? ?? ?? ?? 4D 8B F0 48 8D 05 ?? ?? ?? ?? 4C 8B E1 49 8B DD 4D 85 C0 75 ?? 4E 63 84 A8 ?? ?? ?? ?? 4A 8D 14 6D ?? ?? ?? ?? 49 03 D5 4C 8B 8C D0 ?? ?? ?? ?? 48 8B 94 D0 ?? ?? ?? ?? 48 B8 99 C1 35 89 DB F8 5A 5E 49 2B D1 48 C1 FA 03 48 0F AF D0", 36, 4, "value", 40, false, null), 17, 21),
                new T(new A("48 69 F3 ?? ?? ?? ?? 48 89 B4 24 ?? ?? ?? ?? F2 42 0F 11 B4 26 ?? ?? ?? ?? 45 38 7E ?? 74 ?? E8 ?? ?? ?? ?? 48 8D 3D ?? ?? ?? ?? 0F 28 D6 4A 63 84 AF ?? ?? ?? ?? 41 8B D5 48 69 C8 ?? ?? ?? ?? 4A 8D 04 6D ?? ?? ?? ?? 49 03 C5 48 8B 84 C7 ?? ?? ?? ?? F2 0F 10 9C 01 ?? ?? ?? ?? 44 88 7C 01 ?? 49 8B CC", 50, 4, "value", 54, false, null), 39, 43) } },
            { "TyreInvStride", new[] {
                new T(new A("45 8B F7 4C 89 BC 24 ?? ?? ?? ?? EB ?? 4D 69 F0 ?? ?? ?? ?? 4D 03 F1 4C 89 B4 24 ?? ?? ?? ?? E8 ?? ?? ?? ??", 16, 4, "value", 20, false, null)),
                new T(new A("49 8B E9 49 63 F8 48 8D 15 ?? ?? ?? ?? 48 69 CF ?? ?? ?? ?? 0F 29 74 24 ?? 4C 8D 14 76 4A 8B 1C D2", 16, 4, "value", 20, false, null)) } },
            { "TyreInvCompound", new[] {
                new T(new A("41 B8 ?? ?? ?? ?? F2 41 0F 10 86 ?? ?? ?? ?? 89 4C 24 ?? 41 8B 4E ?? 89 54 24 ?? 48 8D 15 ?? ?? ?? ?? 89 4C 24 ??", 22, 1, "value", 23, true, null)),
                new T(new A("E8 ?? ?? ?? ?? F2 0F 10 B4 24 ?? ?? ?? ?? 83 78 ?? 02 7C ?? E8 ?? ?? ?? ?? 8B 4B ?? 4C 8D 0D ?? ?? ?? ?? F2 0F 10 83 ?? ?? ?? ?? 48 8D 15 ?? ?? ?? ?? F2 0F 11 74 24 ?? 41 B8 95 00 00 00", 27, 1, "value", 28, true, null)) } },
            { "TyreInvFresh", new[] {
                new T(new A("83 78 ?? 02 7C ?? E8 ?? ?? ?? ?? 41 0F B6 4E ?? 4C 8D 0D ?? ?? ?? ?? 41 0F B6 56 ?? 41 B8 ?? ?? ?? ??", 15, 1, "value", 16, true, null)),
                new T(new A("49 8B CC E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 45 38 7E ?? 0F 84 ?? ?? ?? ?? E8 ?? ?? ?? ?? 4A 8B 8C 26 ?? ?? ?? ??", 16, 1, "value", 17, true, null)) } },
            { "TyreInvUniform", new[] {
                new T(new A("E8 ?? ?? ?? ?? 41 0F B6 4E ?? 4C 8D 0D ?? ?? ?? ?? 41 0F B6 56 ?? 41 B8 ?? ?? ?? ?? F2 41 0F 10 86 ?? ?? ?? ?? 89 4C 24 ??", 21, 1, "value", 22, true, null)),
                new T(new A("48 69 F3 ?? ?? ?? ?? 48 89 B4 24 ?? ?? ?? ?? F2 42 0F 11 B4 26 ?? ?? ?? ?? 45 38 7E ?? 74 ?? E8 ?? ?? ?? ?? 48 8D 3D ?? ?? ?? ??", 28, 1, "value", 29, true, null)) } },
            { "TyreInvHeatWear", new[] {
                new T(new A("4A 8D 04 6D ?? ?? ?? ?? 49 03 C5 48 8B 84 C7 ?? ?? ?? ?? F2 0F 10 9C 01 ?? ?? ?? ?? 44 88 7C 01 ?? 49 8B CC E8 ?? ?? ?? ??", 24, 4, "value", 28, false, null)),
                new T(new A("49 8D 96 ?? ?? ?? ?? 48 85 C9 74 ?? F2 41 0F 10 96 ?? ?? ?? ?? E8 ?? ?? ?? ?? EB ?? E8 ?? ?? ?? ??", 17, 4, "value", 21, false, new A("4E 8B 94 26 ?? ?? ?? ?? 4D 8D 8E ?? ?? ?? ?? F2 41 0F 10 86 ?? ?? ?? ?? 0F 57 F6 4D 85 D2 0F 84 ?? ?? ?? ??", 20, 4, "value", 24, false, null))) } },
            { "TyreInvSavedWear", new[] {
                new T(new A("4C 8D 0D ?? ?? ?? ?? 41 0F B6 56 ?? 41 B8 ?? ?? ?? ?? F2 41 0F 10 86 ?? ?? ?? ?? 89 4C 24 ?? 41 8B 4E ?? 89 54 24 ??", 23, 4, "value", 27, false, null)),
                new T(new A("F2 0F 11 44 24 ?? 44 89 6C 24 ?? E8 ?? ?? ?? ?? F2 41 0F 10 B6 ?? ?? ?? ?? F2 0F 59 35 ?? ?? ?? ?? 48 69 F3 ?? ?? ?? ?? 48 89 B4 24 ?? ?? ?? ??", 21, 4, "value", 25, false, null)) } },
            { "TyreWheelStride", new[] {
                new T(new A("4C 69 E3 ?? ?? ?? ?? 49 83 C4 38 4C 03 E7 4C 69 EB ?? ?? ?? ?? 49 8B 84 24 ?? ?? ?? ?? 4B 89 84 2F ?? ?? ?? ?? F2 43 0F 10 B4 2F ?? ?? ?? ??", 17, 4, "value", 21, false, null)),
                new T(new A("48 8D 15 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 48 69 CF ?? ?? ?? ?? F2 0F 11 B4 19 ?? ?? ?? ?? 48 8B 8C 19 ?? ?? ?? ?? 48 85 C9", 18, 4, "value", 22, false, null)) } },
            { "TyreModelPointer", new[] {
                new T(new A("0F 28 D6 4B 8B 8C 2F ?? ?? ?? ?? E8 ?? ?? ?? ?? 4F 8B 8C 2F ?? ?? ?? ?? F2 43 0F 10 84 2F ?? ?? ?? ?? 66 0F 14 C0 F2 41 0F 11 81 ?? ?? ?? ??", 20, 4, "value", 24, false, null)),
                new T(new A("E8 ?? ?? ?? ?? 48 69 CF ?? ?? ?? ?? F2 0F 11 B4 19 ?? ?? ?? ?? 48 8B 8C 19 ?? ?? ?? ?? 48 85 C9 74 ?? 0F 28 D7", 25, 4, "value", 29, false, null)) } },
            { "TyreNodeCount", new[] {
                new T(new A("66 0F 14 C0 F2 41 0F 11 81 ?? ?? ?? ?? 45 33 C0 45 39 81 ?? ?? ?? ?? 76 ?? 0F 1F 80 ?? ?? ?? ?? 49 8B 81 ?? ?? ?? ??", 19, 4, "value", 23, false, null)),
                new T(new A("0F 11 42 ?? F2 0F 11 42 ?? 41 FF C0 45 3B 81 ?? ?? ?? ?? 72 ?? 48 8B 15 ?? ?? ?? ?? 8B 8A ?? ?? ?? ??", 15, 4, "value", 19, false, null)) } },
            { "TyreNodeTable", new[] {
                new T(new A("45 39 81 ?? ?? ?? ?? 76 ?? 0F 1F 80 ?? ?? ?? ?? 49 8B 81 ?? ?? ?? ?? 4A 8B 14 C0 0F 11 02 0F 11 42 ??", 19, 4, "value", 23, false, null)),
                new T(new A("44 8B DB 41 3B DA 0F 8D ?? ?? ?? ?? 4C 8B 8D ?? ?? ?? ?? 41 8B C2 2B C3 83 F8 04", 15, 4, "value", 19, false, new A("44 8B D3 41 3B DB 0F 8D ?? ?? ?? ?? 4C 8B 8D ?? ?? ?? ?? 41 8B C3 2B C3 83 F8 04", 15, 4, "value", 19, false, null))) } },
            { "TyreBulkTemp", new[] {
                new T(new A("4F 8B 8C 2F ?? ?? ?? ?? F2 43 0F 10 84 2F ?? ?? ?? ?? 66 0F 14 C0 F2 41 0F 11 81 ?? ?? ?? ?? 45 33 C0 45 39 81 ?? ?? ?? ?? 76 ??", 27, 4, "value", 31, false, null)),
                new T(new A("66 0F 2E C1 74 ?? 4A 8B 84 26 ?? ?? ?? ?? F2 0F 11 80 ?? ?? ?? ?? F2 0F 10 84 24 ?? ?? ?? ?? 66 0F 2E C1 4C 8B B4 24 ?? ?? ?? ??", 18, 4, "value", 22, false, new A("66 0F 2E C6 74 ?? 4A 8B 84 26 ?? ?? ?? ?? F2 0F 11 80 ?? ?? ?? ?? F2 0F 10 84 24 ?? ?? ?? ?? 66 0F 2E C6 4C 8B B4 24 ?? ?? ?? ??", 18, 4, "value", 22, false, null))) } },
            { "TyreInitialTemp", new[] {
                new T(new A("74 ?? F2 0F 10 05 ?? ?? ?? ?? E8 ?? ?? ?? ?? F2 43 0F 10 9C 2F ?? ?? ?? ?? F2 0F 11 85 ?? ?? ?? ?? 0F 57 C9 F2 0F 10 C8", 21, 4, "value", 25, false, null)),
                new T(new A("4B 8B 8C 2F ?? ?? ?? ?? E8 ?? ?? ?? ?? 4F 8B 8C 2F ?? ?? ?? ?? F2 43 0F 10 84 2F ?? ?? ?? ?? 66 0F 14 C0 F2 41 0F 11 81 ?? ?? ?? ?? 45 33 C0", 27, 4, "value", 31, false, null)) } },
            { "TyreSurfaceTemp", new[] {
                new T(new A("F2 0F 11 9D ?? ?? ?? ?? F2 43 0F 11 9C 2F ?? ?? ?? ?? 66 0F 14 C0 43 0F 11 84 2F ?? ?? ?? ?? 43 0F 11 84 2F ?? ?? ?? ?? 4B 8B 84 2F ?? ?? ?? ?? 4B 89 84 2F ?? ?? ?? ??", 27, 4, "value", 31, false, null)) } },
            { "TyreSurfaceTail", new[] {
                new T(new A("F2 43 0F 11 9C 2F ?? ?? ?? ?? 66 0F 14 C0 43 0F 11 84 2F ?? ?? ?? ?? 43 0F 11 84 2F ?? ?? ?? ?? 4B 8B 84 2F ?? ?? ?? ?? 4B 89 84 2F ?? ?? ?? ?? 43 C6 84 2F ?? ?? ?? ?? 00", 28, 4, "value", 32, false, null)) } },
            { "TyreLayerShape", new[] {
                new T(new A("0F 1F 80 ?? ?? ?? ?? 49 8B 81 ?? ?? ?? ?? 4A 8B 14 C0 0F 11 02 0F 11 42 10 F2 0F 11 42 20 41 FF C0", 18, 0, "shape", 21, false, null)) } },
        };

        public static readonly string[] TyreKeys = { "TyreInventoryRva", "TyreSelectedRva", "TyreInvStride", "TyreInvCompound", "TyreInvFresh", "TyreInvUniform",
            "TyreInvHeatWear", "TyreInvSavedWear", "TyreNodeCount", "TyreNodeTable", "TyreBulkTemp", "TyreInitialTemp", "TyreSurfaceTemp", "TyreSurfaceTail" };

        /// The 7 wheel temperature channels Inactive Reset writes and checks against telemetry, as offsets from the initial temperature:
        /// carcass, inner left / centre / right, surface left / centre / right.
        public static readonly ulong[] TyreChannelDeltas = { 8, 24, 32, 40, 48, 56, 64 };

        static void DiscoverTyre(byte[] image, Ranges ranges, Result res)
        {
            try
            {
                var v = new Dictionary<string, ulong>();
                var probes = new List<KeyValuePair<ulong, string>>();
                foreach (var field in TyreSeeds)
                {
                    ulong? found = null;
                    foreach (var t in field.Value)
                    {
                        var a = t.Anchor;
                        int at = Match(image, ranges, a.Pattern, field.Key);
                        if (a.Alternate != null)
                        {
                            int other = Match(image, ranges, a.Alternate.Pattern, field.Key);
                            if (other >= 0) { if (at >= 0) throw new LmuMotionException("Ambiguous pattern for " + field.Key); at = other; a = a.Alternate; }
                        }
                        if (at < 0) throw new LmuMotionException("Can't find " + field.Key + " in this LMU version.");
                        probes.Add(new KeyValuePair<ulong, string>((ulong)at, Hex(image, at, Math.Min(16, a.Pattern.Length))));
                        if (a.Kind == "shape") { found = 1; continue; }
                        ulong value = Resolve(image, ranges, t.Anchor, field.Key);
                        if (t.BaseOperand >= 0 && (long)at + t.BaseNext + BitConverter.ToInt32(image, at + t.BaseOperand) != 0)
                            throw new LmuMotionException("The tyre selection table isn't addressed from the module base.");
                        if (found.HasValue && found.Value != value) throw new LmuMotionException("Patterns disagree on " + field.Key);
                        found = value;
                    }
                    v[field.Key] = found.Value;
                }
                // Inactive Reset's BuildProfile checks, plus: the same wheel stride, tyre pointer and physics pointer the reset already found
                if (v["TyreInvUniform"] != v["TyreInvFresh"] + 1 || v["TyreInvSavedWear"] != v["TyreInvHeatWear"] + 8 ||
                    v["TyreSurfaceTail"] != v["TyreSurfaceTemp"] + 16 || v["TyreSurfaceTemp"] != v["TyreInitialTemp"] + 48 ||
                    v["TyreInvStride"] < v["TyreInvSavedWear"] + 8 || v["TyreInvStride"] % 8 != 0 || v["TyreWheelStride"] < 0x100 || v["TyreWheelStride"] > 0x10000)
                    throw new LmuMotionException("Unsupported tyre record or thermal layout.");
                foreach (var k in new[] { "TyreInventoryRva", "TyreSelectedRva" })
                    if (v[k] + (k == "TyreInventoryRva" ? 96UL : 16UL) > (ulong)image.Length || InCode(ranges, (long)v[k]))
                        throw new LmuMotionException("Invalid tyre data address " + k + ".");
                if (v["TyreWheelStride"] != res["WheelStride"] || v["TyreModelPointer"] != res["WheelTyre"] || v["TyrePhysicsPointer"] != res["VehiclePhysics"])
                    throw new LmuMotionException("The tyre layout disagrees with the car layout found for the reset.");
                if (v["TyreInitialTemp"] + 72 > v["TyreWheelStride"] + res["WheelRecordBase"] || v["TyreInitialTemp"] < res["WheelRecordBase"])
                    throw new LmuMotionException("The tyre temperatures aren't inside the wheel block.");
                foreach (var k in TyreKeys) res.F[k] = v[k];
                res.Probes.AddRange(probes);
            }
            catch (LmuMotionException ex) { res.TyreProblem = ex.Message; }
        }
    }
}
