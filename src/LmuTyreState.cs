// LMU tyre state: put the tyre temperatures back on an active reset, and prepare the fitted tyres in the garage (condition and
// starting temperature) for LMU's next Drive.
// Ported from Inactive Reset (https://github.com/kyraws/inactive-reset: TyreReset.cs TyreResetPreparation and SetTemperature,
// TyreInventoryTransaction), MIT License, Copyright (c) 2026 Kyraws.
//  * Temperature: each tyre model has a table of thermal nodes, each holding 5 layer temperatures (Kelvin). Inactive Reset writes
//    every node's layers, the model's bulk temperature and the wheel's 7 reported channels. The reported channels alone are
//    recalculated from the nodes by LMU, which is why writing only them doesn't stick.
//  * Condition (wear) in the garage: Inactive Reset edits the 4 fitted tyre inventory records (wear in percent and the "fresh"
//    flags) before Drive, and LMU's own Drive loader rebuilds the tyres from them.
//  * Wear on a reset (GhostCoach research, Dec 2026, not Inactive Reset): every thermal node also holds its remaining rubber depth
//    (metres, node + 0x30). It's what LMU's inventory saves per tyre (the record's 648 doubles from + 0x100) and it only goes down
//    while driving; the wheel's wear value (telemetry mWear) sits at the tyre channels + 0x60. A reset puts both back.
//  * Same gates as the reset: no Easy Anti-Cheat, offline Practice, every pattern matched once, every value checked against
//    LMU's own telemetry before writing, and every write read back.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GhostCoach
{
    public partial class LmuPoseReset
    {
        static readonly string[] WheelNames = { "FL", "FR", "RL", "RR" };

        /// One tyre's thermal state as it was: the model, its node table and node pointers (to check nothing was rebuilt), every
        /// node's 5 layers, the bulk temperature and the wheel's 7 reported channels.
        public class TyreHeat
        {
            public ulong Model, Table; public int Count; public ulong[] Nodes; public byte[][] Layers; public double Bulk; public double[] Channels;
            // wear: each node's rubber depth (null when it can't be used, with why), the 8 bytes between the layers and the depth, and
            // the wheel's wear value
            public double[] Depth; public byte[][] Gap; public double Wear; public string WearWhy;
        }

        const int NodeLayerBytes = 5 * 8, NodeDepth = 0x30, NodeReadBytes = NodeDepth + 8;
        const ulong WearDelta = 0x60;   // the wheel's wear value, from TyreInitialTemp (LMU 1.5: wheel + 0x9E0, as Inactive Reset found it)
        bool _tlCleared;            // this reset ended a track-limits evaluation that was still running
        bool _heatWritten;          // this reset wrote tyre temperatures (checked against telemetry once LMU resumes)
        bool _wearWritten;          // ... and tyre wear
        string _heatNote = "";

        ulong WheelBase(ulong physics, int w) { return physics + (ulong)w * _m["WheelStride"]; }
        ulong Channel(ulong physics, int w, int ch) { return WheelBase(physics, w) + _m["TyreInitialTemp"] + LmuMotion.TyreChannelDeltas[ch]; }
        ulong WearAddr(ulong physics, int w) { return WheelBase(physics, w) + _m["TyreInitialTemp"] + WearDelta; }
        static bool PlainDepth(double v) { return v > 0 && v < 0.05; }      // metres of rubber
        static byte[] Part(byte[] b, int at, int n) { var r = new byte[n]; Buffer.BlockCopy(b, at, r, 0, n); return r; }
        static bool SameBytes(byte[] a, int at, byte[] b) { for (int i = 0; i < b.Length; i++) if (a[at + i] != b[i]) return false; return true; }

        static bool PlainKelvin(double v) { return !double.IsNaN(v) && v > 150 && v < 700; }

        TyreHeat ReadHeat(ulong physics, int w)
        {
            var h = new TyreHeat();
            h.Model = U64(WheelBase(physics, w) + _m["WheelTyre"]);
            if (h.Model == 0 || h.Model % 8 != 0) throw new LmuResetRefused(WheelNames[w] + " tyre model is missing.");
            h.Count = I32(h.Model + _m["TyreNodeCount"]);
            if (h.Count <= 0 || h.Count > 4096) throw new LmuResetRefused(WheelNames[w] + " tyre has an invalid thermal node count (" + h.Count + ").");
            h.Table = U64(h.Model + _m["TyreNodeTable"]);
            if (h.Table == 0 || h.Table % 8 != 0) throw new LmuResetRefused(WheelNames[w] + " tyre thermal node table is missing.");
            var ptrs = Read(h.Table, h.Count * 8);
            h.Nodes = Enumerable.Range(0, h.Count).Select(i => BitConverter.ToUInt64(ptrs, i * 8)).ToArray();
            if (h.Nodes.Any(n => n < 0x10000 || n % 8 != 0) || h.Nodes.Distinct().Count() != h.Count) throw new LmuResetRefused(WheelNames[w] + " tyre has invalid thermal nodes.");
            var raw = ReadNodeLayers(h.Nodes);
            h.Layers = raw.Select(b => Part(b, 0, NodeLayerBytes)).ToArray();
            h.Gap = raw.Select(b => Part(b, NodeLayerBytes, NodeDepth - NodeLayerBytes)).ToArray();
            h.Depth = raw.Select(b => BitConverter.ToDouble(b, NodeDepth)).ToArray();
            if (!h.Depth.All(PlainDepth)) { h.Depth = null; h.WearWhy = "the tyre wear data looks wrong"; }
            h.Wear = D(WearAddr(physics, w), 1)[0];
            for (int i = 0; i < h.Count; i++)
                for (int l = 0; l < 5; l++)
                    if (!PlainKelvin(BitConverter.ToDouble(h.Layers[i], l * 8))) throw new LmuResetRefused(WheelNames[w] + " tyre node values aren't temperatures.");
            h.Bulk = D(h.Model + _m["TyreBulkTemp"], 1)[0];
            h.Channels = Enumerable.Range(0, 7).Select(ch => D(Channel(physics, w, ch), 1)[0]).ToArray();
            if (!PlainKelvin(h.Bulk) || h.Channels.Any(c => !PlainKelvin(c))) throw new LmuResetRefused(WheelNames[w] + " tyre temperatures look wrong.");
            return h;
        }

        /// Each node's first NodeReadBytes (layers, then the rubber depth). The nodes sit in a few runs (288 bytes apart on LMU 1.5),
        /// so nearby nodes are read together.
        byte[][] ReadNodeLayers(ulong[] nodes)
        {
            var r = new byte[nodes.Length][];
            var order = Enumerable.Range(0, nodes.Length).OrderBy(i => nodes[i]).ToArray();
            for (int g = 0; g < order.Length; )
            {
                ulong lo = nodes[order[g]]; int e = g;
                while (e + 1 < order.Length && nodes[order[e + 1]] - lo + NodeReadBytes <= 0x10000) e++;
                byte[] block = null;
                try { block = Read(lo, (int)(nodes[order[e]] - lo) + NodeReadBytes); } catch (LmuResetRefused) { }   // a gap between runs: read one by one
                for (int k = g; k <= e; k++)
                {
                    int i = order[k];
                    if (block == null) { r[i] = Read(nodes[i], NodeReadBytes); continue; }
                    r[i] = new byte[NodeReadBytes]; Buffer.BlockCopy(block, (int)(nodes[i] - lo), r[i], 0, NodeReadBytes);
                }
                g = e + 1;
            }
            return r;
        }

        /// Inactive Reset's layout check before any thermal write: the 7 channels must equal telemetry within 2 K
        /// (carcass, inner left / centre / right, surface left / centre / right).
        static string ChannelMismatch(double[] ch, LmuWheel wh, int w)
        {
            double[] want = { wh.mTireCarcassTemperature, wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2],
                wh.mTemperature[0], wh.mTemperature[1], wh.mTemperature[2] };
            string[] names = { "carcass", "inner left", "inner centre", "inner right", "surface left", "surface centre", "surface right" };
            for (int i = 0; i < 7; i++)
                if (double.IsNaN(want[i]) || Math.Abs(ch[i] - want[i]) > 2)
                    return string.Format("{0} {1} is {2:0.0} K in memory but {3:0.0} K in telemetry", WheelNames[w], names[i], ch[i], want[i]);
            return null;
        }

        /// Research, read only: are the tyre fields found for this LMU, and do the nodes agree with telemetry?
        public string TyreReport()
        {
            var sb = new StringBuilder();
            if (!_m.HasTyre) return "Tyre fields not found: " + (_m.TyreProblem ?? "(cached layout from before tyre support; delete the lmu_reset_motion cache)");
            sb.AppendLine("tyre fields: " + string.Join(", ", LmuMotion.TyreKeys.Select(k => k + "=0x" + _m[k].ToString("X"))));
            ulong physics = U64(Container(PlayerSlot()) + 8 + _m["VehiclePhysics"]);
            var t = Tel();
            for (int w = 0; w < 4; w++)
            {
                try
                {
                    var h = ReadHeat(physics, w);
                    var wh = t.mWheels[w];
                    var all = h.Layers.SelectMany(b => Enumerable.Range(0, 5).Select(l => BitConverter.ToDouble(b, l * 8))).ToArray();
                    var gaps = h.Nodes.Zip(h.Nodes.Skip(1), (a, b) => (long)b - (long)a).Distinct().Take(4).ToArray();
                    sb.AppendLine(string.Format("{0}: {1} nodes (spacing {2}), layers {3:0.0}-{4:0.0} K (mean {5:0.0}), bulk {6:0.0} K; channels {7}; telemetry carcass {8:0.0} inner {9:0.0}/{10:0.0}/{11:0.0} surface {12:0.0}/{13:0.0}/{14:0.0} wear {15:0.0000}; {16}",
                        WheelNames[w], h.Count, string.Join("/", gaps), all.Min(), all.Max(), all.Average(), h.Bulk, string.Join(" ", h.Channels.Select(c => c.ToString("0.0"))),
                        wh.mTireCarcassTemperature, wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2],
                        wh.mTemperature[0], wh.mTemperature[1], wh.mTemperature[2], wh.mWear, ChannelMismatch(h.Channels, wh, w) ?? "channels match telemetry"));
                    sb.AppendLine(h.Depth == null ? "    wear: " + h.WearWhy : string.Format("    wear value {0:0.000000} (telemetry {1:0.000000}); rubber depth {2:0.000}-{3:0.000} mm (mean {4:0.0000})",
                        h.Wear, wh.mWear, h.Depth.Min() * 1000, h.Depth.Max() * 1000, h.Depth.Average() * 1000));
                }
                catch (LmuResetRefused ex) { sb.AppendLine(WheelNames[w] + ": " + ex.Message); }
            }
            return sb.ToString();
        }

        /// The tyre temperatures for a reset point, or null with why not (the reset then just doesn't touch them).
        TyreHeat[] SaveHeat(out string why)
        {
            why = null;
            if (!_m.HasTyre) { why = "tyre layout not found (" + (_m.TyreProblem ?? "?") + ")"; return null; }
            try
            {
                ulong physics = U64(Container(PlayerSlot()) + 8 + _m["VehiclePhysics"]);
                var heat = Enumerable.Range(0, 4).Select(w => ReadHeat(physics, w)).ToArray();
                var t = Tel();
                for (int w = 0; w < 4; w++) { var m = ChannelMismatch(heat[w].Channels, t.mWheels[w], w); if (m != null) { why = m; return null; } }
                // wear: the wheel's value must equal telemetry (telemetry lags a few frames: a hard-worked tyre loses up to about 1e-4 a second)
                string wearWhy = heat.Select(h => h.WearWhy).FirstOrDefault(x => x != null);
                for (int w = 0; w < 4 && wearWhy == null; w++)
                    if (Math.Abs(heat[w].Wear - t.mWheels[w].mWear) > 3e-4)
                        wearWhy = string.Format("{0} wear is {1:0.000000} in memory but {2:0.000000} in telemetry", WheelNames[w], heat[w].Wear, t.mWheels[w].mWear);
                if (wearWhy != null) foreach (var h in heat) { h.Depth = null; h.WearWhy = wearWhy; }
                return heat;
            }
            catch (LmuResetRefused ex) { why = ex.Message; return null; }
        }

        class TyreRestore { public List<Field> Fields = new List<Field>(); public string Note = ""; public bool Heat, Wear; }

        /// Fields that put a saved point's tyre temperatures and wear back. Called with physics paused. Skips (with a note) rather than
        /// refusing the reset when the tyres were rebuilt since the point was set, or memory doesn't match telemetry.
        TyreRestore TyreFields(ulong physics, TyreHeat[] saved, LmuTelemetry pausedTel)
        {
            var r = new TyreRestore();
            if (saved == null) return r;
            try
            {
                bool heat = true, wear = saved.All(h => h.Depth != null);
                if (!wear) r.Note += " Tyre wear wasn't saved with this point (" + (saved.Select(h => h.WearWhy).FirstOrDefault(x => x != null) ?? "?") + ").";
                var live = new byte[4][][];
                for (int w = 0; w < 4; w++)
                {
                    var s = saved[w];
                    if (U64(WheelBase(physics, w) + _m["WheelTyre"]) != s.Model || I32(s.Model + _m["TyreNodeCount"]) != s.Count || U64(s.Model + _m["TyreNodeTable"]) != s.Table ||
                        !Read(s.Table, s.Count * 8).SequenceEqual(s.Nodes.SelectMany(BitConverter.GetBytes)))
                        return new TyreRestore { Note = " Tyre temperatures and wear skipped: LMU rebuilt the tyres since the point was set (pit stop or garage?). Set the point again." };
                    var now = Enumerable.Range(0, 7).Select(ch => D(Channel(physics, w, ch), 1)[0]).ToArray();
                    var m = ChannelMismatch(now, pausedTel.mWheels[w], w);
                    if (m != null && heat) { heat = false; r.Note += " Tyre temperatures skipped: memory didn't match telemetry (" + m + ")."; }
                    live[w] = ReadNodeLayers(s.Nodes);
                    if (!wear) continue;
                    double wearNow = D(WearAddr(physics, w), 1)[0];
                    if (Math.Abs(wearNow - pausedTel.mWheels[w].mWear) > 1e-4)      // paused: telemetry is the last frame
                    { wear = false; r.Note += string.Format(" Tyre wear skipped: {0} wear is {1:0.000000} in memory but {2:0.000000} in telemetry.", WheelNames[w], wearNow, pausedTel.mWheels[w].mWear); continue; }
                    // rubber only wears away: more now than at the point means these aren't the same tyres (or not wear at all)
                    for (int i = 0; i < s.Count; i++)
                    {
                        double d = BitConverter.ToDouble(live[w][i], NodeDepth);
                        if (!PlainDepth(d) || d > s.Depth[i] * (1 + 1e-6))
                        { wear = false; r.Note += " Tyre wear skipped: " + WheelNames[w] + " has more rubber than when the point was set (new tyres?)."; break; }
                    }
                }
                for (int w = 0; w < 4; w++)
                {
                    var s = saved[w];
                    for (int i = 0; i < s.Count; i++)
                    {
                        var lv = live[w][i];
                        bool layers = heat && !SameBytes(lv, 0, s.Layers[i]);
                        bool depth = wear && BitConverter.ToDouble(lv, NodeDepth) != s.Depth[i];
                        if (layers && depth && SameBytes(lv, NodeLayerBytes, s.Gap[i]))      // one write: layers, the unchanged bytes between, depth
                            r.Fields.Add(new Field { Name = WheelNames[w] + " tyre node", Addr = s.Nodes[i], Payload = s.Layers[i].Concat(s.Gap[i]).Concat(BitConverter.GetBytes(s.Depth[i])).ToArray(), FloatSize = 8 });
                        else
                        {
                            if (layers) r.Fields.Add(new Field { Name = WheelNames[w] + " tyre thermal node", Addr = s.Nodes[i], Payload = s.Layers[i], FloatSize = 8 });
                            if (depth) r.Fields.Add(new Field { Name = WheelNames[w] + " tyre rubber depth", Addr = s.Nodes[i] + NodeDepth, Payload = BitConverter.GetBytes(s.Depth[i]), FloatSize = 8 });
                        }
                    }
                    if (heat)
                    {
                        r.Fields.Add(new Field { Name = WheelNames[w] + " tyre bulk temperature", Addr = s.Model + _m["TyreBulkTemp"], Payload = BitConverter.GetBytes(s.Bulk), FloatSize = 8 });
                        for (int ch = 0; ch < 7; ch++)
                            r.Fields.Add(new Field { Name = WheelNames[w] + " tyre temperature", Addr = Channel(physics, w, ch), Payload = BitConverter.GetBytes(s.Channels[ch]), FloatSize = 8 });
                    }
                    if (wear) r.Fields.Add(new Field { Name = WheelNames[w] + " tyre wear", Addr = WearAddr(physics, w), Payload = BitConverter.GetBytes(s.Wear), FloatSize = 8 });
                }
                r.Heat = heat; r.Wear = wear;
            }
            catch (LmuResetRefused ex) { return new TyreRestore { Note = " Tyre temperatures and wear skipped: " + ex.Message }; }
            return r;
        }

        /// After the reset resumes: do LMU's carcass and inner temperatures show the saved values (within 2 K, Inactive Reset's check),
        /// and does telemetry show the saved wear (within 0.05 %: the tyres keep wearing while this is checked)?
        static string HeatResult(TyreHeat[] saved, LmuTelemetry t, bool heat, bool wear)
        {
            string r = "";
            if (heat)
            {
                string bad = null;
                for (int w = 0; w < 4 && bad == null; w++)
                {
                    var wh = t.mWheels[w]; var c = saved[w].Channels;
                    double[] got = { wh.mTireCarcassTemperature, wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2] };
                    for (int i = 0; i < 4 && bad == null; i++)
                        if (Math.Abs(got[i] - c[i]) > 2)
                            bad = string.Format(" Tyre temperatures were written, but LMU shows {0} {1:0.0} °C (saved {2:0.0}).", WheelNames[w], got[i] - 273.15, c[i] - 273.15);
                }
                r += bad ?? string.Format(" Tyre temperatures put back (carcass {0}).", string.Join(" ", saved.Select((h, w) => WheelNames[w] + " " + (h.Channels[0] - 273.15).ToString("0") + "°")));
            }
            if (wear)
            {
                string bad = null;
                for (int w = 0; w < 4 && bad == null; w++)
                    if (Math.Abs(t.mWheels[w].mWear - saved[w].Wear) > 0.0005)
                        bad = string.Format(" Tyre wear was written, but LMU shows {0} {1:0.00}% (saved {2:0.00}%).", WheelNames[w], t.mWheels[w].mWear * 100, saved[w].Wear * 100);
                r += bad ?? string.Format(" Tyre wear put back ({0}).", string.Join(" ", saved.Select((h, w) => WheelNames[w] + " " + (h.Wear * 100).ToString("0.00") + "%")));
            }
            return r;
        }

        // ---------------- garage tyre preparation (Inactive Reset's TyreResetPreparation) ----------------

        class InvPatch { public ulong Addr; public byte[] Before, After; }
        class StagedTyres
        {
            public int Slot; public string Track, Car; public double[] Condition; public double?[] Temp;
            public ulong[] Vector = new ulong[4], Begin = new ulong[4], IndexAddr = new ulong[4], Record = new ulong[4];
            public int[] Index = new int[4], Compound = new int[4];
            public List<InvPatch> Patches = new List<InvPatch>(); public int Touched;
        }
        StagedTyres _staged;
        public bool TyresStaged { get { return _staged != null; } }

        int OwnerOf(int slot) { return I32(Container(slot) + _m["ControlOwner"]); }

        static void RequirePracticeLoaded()
        {
            var nav = Rest("/navigation/state");
            object st, ld; var state = nav != null && nav.TryGetValue("state", out st) ? st as Dictionary<string, object> : null;
            var loading = nav != null && nav.TryGetValue("loadingStatus", out ld) ? ld as Dictionary<string, object> : null;
            if (state == null || Str(state, "settingMode") != "SETTING_GRANDPRIX" || (Str(state, "gameSession") ?? "").IndexOf("PRACTICE", StringComparison.Ordinal) != 0 ||
                Str(state, "gameState") != "GSTATE_DYN" || Str(loading, "loading") == "True")
                throw new LmuResetRefused("Tyre preparation only works in a loaded offline Practice session.");
        }

        static int? Int(object o) { try { return o == null ? (int?)null : Convert.ToInt32(o); } catch (Exception) { return null; } }
        static object Get(object o, string k) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(k, out v) ? v : null; }

        /// LMU's garage tyre screen must show the fitted set (type 2) on all four wheels, not a pending change; and LMU resets a fitted
        /// Wet set in the reserved inventory slot to 100% on Drive (Inactive Reset's RequireFittedGarageTyres).
        static void RequireFittedGarageTyres(double[] condition, int[] index)
        {
            var g = Rest("/rest/garage/UIScreen/TireManagement");
            var selected = Get(Get(g, "tireInvGarageOptions"), "selectedTires") as IList;
            var compounds = Get(Get(g, "optimalCompoundConditions"), "compounds") as IList;
            if (selected == null || selected.Count != 4 || compounds == null) throw new LmuResetRefused("LMU didn't report the garage tyre selection.");
            for (int i = 0; i < 4; i++)
            {
                int? type = Int(Get(selected[i], "type")), ci = Int(Get(selected[i], "compoundIndex"));
                if (type == null || ci == null || ci < 0 || ci >= compounds.Count || !(Get(compounds[ci.Value], "type") is string))
                    throw new LmuResetRefused("LMU reported an invalid garage tyre selection.");
                if (type != 2) throw new LmuResetRefused("LMU has a tyre change pending. Press Drive to fit the selected tyres, come back to the garage and try again.");
                if (index[i] == 0 && (string)Get(compounds[ci.Value], "type") == "Wet" && condition[i] != 100)
                    throw new LmuResetRefused("LMU resets this fitted Wet set to 100% on Drive. Set its condition to 100% to set its temperature.");
            }
        }

        bool SameStaged(StagedTyres st, bool checkTelemetry)
        {
            try
            {
                if (PlayerSlot() != st.Slot) return false;
                for (int i = 0; i < 4; i++)
                    if (U64(st.Vector[i]) != st.Begin[i] || I32(st.IndexAddr[i]) != st.Index[i] || I32(st.Record[i] + _m["TyreInvCompound"]) != st.Compound[i]) return false;
                if (!checkTelemetry) return true;
                LmuTelemetry t;
                return LmuReset.ReadPlayer(out t) && Name(t.mTrackName) == st.Track && Name(t.mVehicleName) == st.Car;
            }
            catch (LmuResetRefused) { return false; }
        }

        static string Plan(double[] condition, double?[] temp)
        {
            return string.Join(", ", Enumerable.Range(0, 4).Select(i => WheelNames[i] + " " + condition[i].ToString("0.#") + "%" + (temp[i].HasValue ? " / " + temp[i].Value.ToString("0.#") + " °C" : "")));
        }

        /// In the garage: write each fitted tyre's condition (and "fresh" flags) into LMU's tyre inventory, so LMU's own Drive loader
        /// builds the tyres from them. Temperatures are applied right after Drive. Cancel puts the records back if Drive isn't pressed.
        public string PrepareTyres(double[] condition, double?[] temp)
        {
            if (_staged != null) throw new LmuResetRefused("Tyres are already prepared: press Drive in LMU, or Cancel.");
            if (condition == null || temp == null || condition.Length != 4 || temp.Length != 4) throw new LmuResetRefused("Give four tyre settings.");
            for (int i = 0; i < 4; i++)
            {
                if (double.IsNaN(condition[i]) || condition[i] < 0 || condition[i] > 100) throw new LmuResetRefused("Tyre condition must be 0 to 100%.");
                if (temp[i].HasValue && (double.IsNaN(temp[i].Value) || temp[i].Value < 0 || temp[i].Value > 150)) throw new LmuResetRefused("Tyre temperature must be 0 to 150 °C.");
            }
            Attach(Log);
            if (!_m.HasTyre) throw new LmuResetRefused("This LMU version's tyre layout wasn't found (" + (_m.TyreProblem ?? "?") + ").");
            RequirePracticeLoaded();
            int slot = PlayerSlot();
            if (OwnerOf(slot) != 1) throw new LmuResetRefused("Return to the garage before preparing tyres.");
            var t = Tel();
            var st = new StagedTyres { Slot = slot, Track = Name(t.mTrackName), Car = Name(t.mVehicleName), Condition = (double[])condition.Clone(), Temp = (double?[])temp.Clone() };
            ulong stride = _m["TyreInvStride"];
            for (int i = 0; i < 4; i++)
            {
                st.Vector[i] = _base + _m["TyreInventoryRva"] + (ulong)i * 24;
                ulong begin = U64(st.Vector[i]), end = U64(st.Vector[i] + 8);
                st.IndexAddr[i] = _base + _m["TyreSelectedRva"] + (ulong)i * 4;
                int index = I32(st.IndexAddr[i]);
                if (begin == 0 || end < begin || (end - begin) % stride != 0 || index < 0 || (ulong)index >= (end - begin) / stride)
                    throw new LmuResetRefused("Invalid fitted tyre inventory selection.");
                st.Begin[i] = begin; st.Index[i] = index;
                st.Record[i] = begin + (ulong)index * stride;
                st.Compound[i] = I32(st.Record[i] + _m["TyreInvCompound"]);
                if (st.Compound[i] != t.mWheels[i].mCompoundIndex)
                    throw new LmuResetRefused("Fitted compound and tyre inventory disagree. After loading a session, press Drive once, come back to the garage and try again.");
                var wear = new byte[16];
                BitConverter.GetBytes(-1d).CopyTo(wear, 0);             // negative skips LMU's separate heat-index setter
                BitConverter.GetBytes(condition[i]).CopyTo(wear, 8);    // inventory keeps wear in percent
                foreach (var pa in new[] { new InvPatch { Addr = st.Record[i] + _m["TyreInvHeatWear"], After = wear }, new InvPatch { Addr = st.Record[i] + _m["TyreInvFresh"], After = new byte[] { 1, 1 } } })
                {
                    RequireWritable(pa.Addr, pa.After.Length);
                    pa.Before = Read(pa.Addr, pa.After.Length);
                    st.Patches.Add(pa);
                }
            }
            if (OwnerOf(slot) != 1) throw new LmuResetRefused("Drive was pressed before the tyres were prepared.");
            RequireFittedGarageTyres(condition, st.Index);
            if (AntiCheatProblem(null) != null) throw new LmuResetRefused(AntiCheatProblem(null));
            try
            {
                foreach (var pa in st.Patches)
                {
                    if (!SameStaged(st, true) || OwnerOf(slot) != 1) throw new LmuResetRefused("The tyre session changed before Drive.");
                    st.Touched++;
                    WriteVerified(pa.Addr, pa.After);
                }
            }
            catch (Exception ex)
            {
                try { Unstage(st); } catch (Exception) { throw new LmuResetRefused("Preparing the tyres failed and the original tyre records couldn't be put back: " + ex.Message); }
                throw new LmuResetRefused("Preparing the tyres failed (nothing changed): " + ex.Message);
            }
            _staged = st;
            return "Tyres prepared: " + Plan(condition, temp) + ". Now press Drive in LMU; GhostCoach checks them when the car leaves the garage.";
        }

        void Unstage(StagedTyres st)
        {
            if (st.Touched == 0) return;
            if (!SameStaged(st, false) || OwnerOf(st.Slot) != 1) { st.Touched = 0; return; }   // LMU has consumed or replaced them
            while (st.Touched > 0) { var pa = st.Patches[st.Touched - 1]; WriteVerified(pa.Addr, pa.Before); st.Touched--; }
        }

        /// Before Drive: put the tyre records back as they were.
        public string CancelTyres()
        {
            var st = _staged;
            if (st == null) return "No tyres are prepared.";
            _staged = null;
            Attach(Log);
            bool garage = SameStaged(st, false) && OwnerOf(st.Slot) == 1;
            Unstage(st);
            return garage ? "Tyre preparation cancelled; the tyre records are back as they were." : "Drive was already pressed, so LMU has fitted the prepared tyres.";
        }

        /// Called every ~100 ms while tyres are prepared. Null while still in the garage; once Drive is pressed, applies the
        /// temperatures and checks the fitted tyres against telemetry, and returns the result.
        public string PollTyres()
        {
            var st = _staged;
            if (st == null) return null;
            try
            {
                Attach(Log);
                if (!SameStaged(st, false)) { _staged = null; return "LMU's session or tyre selection changed, so the tyre preparation was dropped."; }
                if (OwnerOf(st.Slot) != 0) return null;
            }
            catch (LmuResetRefused ex) { _staged = null; return "Tyre preparation dropped: " + ex.Message; }
            _staged = null;   // Drive consumed the records: never put the old ones back now
            try { return AfterDrive(st); }
            catch (LmuResetRefused ex) { return "The tyres couldn't be checked after Drive: " + ex.Message; }
        }

        string AfterDrive(StagedTyres st)
        {
            var sw = Stopwatch.StartNew();
            while (st.Record.Any(r => Read(r + _m["TyreInvFresh"] + 1, 1)[0] != 0))
            {
                if (!SameStaged(st, true)) throw new LmuResetRefused("the tyre selection or session changed.");
                if (sw.Elapsed.TotalSeconds > 2) throw new LmuResetRefused("LMU didn't use the prepared tyre records on Drive.");
                Thread.Sleep(20);
            }
            if (!SameStaged(st, true)) throw new LmuResetRefused("the tyre selection or session changed.");
            if (st.Temp.Any(x => x.HasValue)) SetStartTemperature(st);
            Thread.Sleep(100);
            var t = Tel();
            for (int i = 0; i < 4; i++)
            {
                var wh = t.mWheels[i];
                bool ok = wh.mFlat == 0 && wh.mDetached == 0 && Math.Abs(wh.mWear * 100 - st.Condition[i]) <= 1;
                if (ok && st.Temp[i].HasValue)
                {
                    double k = st.Temp[i].Value + 273.15;
                    ok = new[] { wh.mTireCarcassTemperature, wh.mTireInnerLayerTemperature[0], wh.mTireInnerLayerTemperature[1], wh.mTireInnerLayerTemperature[2] }.All(x => Math.Abs(x - k) <= 2);
                }
                if (!ok) throw new LmuResetRefused(string.Format("{0} tyre didn't match: condition {1:0.0}% (asked {2:0.#}%), carcass {3:0.0} °C, flat {4}, detached {5}.",
                    WheelNames[i], wh.mWear * 100, st.Condition[i], wh.mTireCarcassTemperature - 273.15, wh.mFlat != 0, wh.mDetached != 0));
            }
            return "Tyres fitted and checked: " + Plan(st.Condition, st.Temp) + ".";
        }

        /// Right after Drive: every thermal node's 5 layers, the bulk temperature and the 7 channels to the asked temperature, on the
        /// wheels that have one. Physics keeps running (as in Inactive Reset), so read-back allows 2 K.
        void SetStartTemperature(StagedTyres st)
        {
            ulong vehicle = Container(st.Slot) + 8, physics = U64(vehicle + _m["VehiclePhysics"]);
            if (physics == 0) throw new LmuResetRefused("the car's tyre physics isn't ready.");
            var t = Tel();
            for (int w = 0; w < 4; w++)
            {
                var m = ChannelMismatch(Enumerable.Range(0, 7).Select(ch => D(Channel(physics, w, ch), 1)[0]).ToArray(), t.mWheels[w], w);
                if (m != null) throw new LmuResetRefused("the tyre temperature layout disagrees with telemetry (" + m + "), so no temperatures were written.");
            }
            var targets = new List<KeyValuePair<ulong, byte[]>>();
            var models = new List<KeyValuePair<ulong, ulong>>();
            for (int w = 0; w < 4; w++)
            {
                if (!st.Temp[w].HasValue) continue;
                var kelvin = BitConverter.GetBytes(st.Temp[w].Value + 273.15);
                var layers = new byte[NodeLayerBytes];
                for (int l = 0; l < 5; l++) kelvin.CopyTo(layers, l * 8);
                var h = ReadHeat(physics, w);
                models.Add(new KeyValuePair<ulong, ulong>(WheelBase(physics, w) + _m["WheelTyre"], h.Model));
                foreach (var n in h.Nodes) targets.Add(new KeyValuePair<ulong, byte[]>(n, layers));
                targets.Add(new KeyValuePair<ulong, byte[]>(h.Model + _m["TyreBulkTemp"], kelvin));
                for (int ch = 0; ch < 7; ch++) targets.Add(new KeyValuePair<ulong, byte[]>(Channel(physics, w, ch), kelvin));
            }
            foreach (var x in targets) RequireWritable(x.Key, x.Value.Length);
            Func<bool> same = () => OwnerOf(st.Slot) == 0 && U64(vehicle + _m["VehiclePhysics"]) == physics && models.All(m => U64(m.Key) == m.Value);
            if (!same()) throw new LmuResetRefused("the tyre physics changed before the temperatures were applied.");
            int written = 0;
            foreach (var x in targets)
            {
                if (written++ % 64 == 0 && (!same() || !SameStaged(st, false))) throw new LmuResetRefused("the tyre physics changed while applying temperatures.");
                WriteNear(x.Key, x.Value, 2);
            }
        }

        /// Write doubles and read them back, allowing a small drift because physics keeps running.
        void WriteNear(ulong a, byte[] payload, double tol)
        {
            RequireWritable(a, payload.Length);
            IntPtr w;
            if (!WriteProcessMemory(_h, new IntPtr((long)a), payload, new IntPtr(payload.Length), out w) || w.ToInt64() != payload.Length)
                throw new LmuResetRefused("A write into LMU failed.");
            var back = Read(a, payload.Length);
            for (int i = 0; i + 8 <= payload.Length; i += 8)
                if (Math.Abs(BitConverter.ToDouble(back, i) - BitConverter.ToDouble(payload, i)) > tol) throw new LmuResetRefused("A tyre temperature didn't read back.");
        }
    }
}
