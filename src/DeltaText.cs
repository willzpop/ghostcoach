// Text-only lap delta, like iRacing's: "+0.24" in red when slower, "-0.31" in green when faster, near the middle of
// the screen, about the size of iRacing's own. Against the reference lap, your optimal lap (all-time or this session's best
// sectors), or your best lap (all-time or this session). Bests are per car/track and kept apart for wet and dry.
// The mode is switched with a keyboard shortcut or a wheel button (Coach page).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GhostCoach
{
    public class DeltaTextView : FrameworkElement, IOverlayView
    {
        readonly Coach _coach;
        readonly SectorTimer _sectors;
        readonly Config _cfg;
        public bool Editing { get; set; }
        public event Action LayoutEdited = delegate { };
        DateTime _flash = DateTime.MinValue;

        const double W = 200, H = 50;
        const double NumSize = 26, LabelSize = 11, LabelY = 32;

        /// The choices, in the order the key / wheel button cycles through them.
        public static readonly string[] Modes = { "ref", "optimal", "sessopt", "best", "sessbest" };
        public static string NameOf(string mode)
        {
            switch (mode)
            {
                case "optimal": return "vs optimal lap (all time)";
                case "sessopt": return "vs optimal lap (this session)";
                case "best": return "vs best lap (all time)";
                case "sessbest": return "vs best lap (this session)";
                default: return "vs reference";
            }
        }
        static string EmptyNote(string mode)
        {
            switch (mode)
            {
                case "optimal": return ": no best sectors yet";
                case "sessopt": return ": no clean sectors this session yet";
                case "best": return ": no clean lap yet";
                case "sessbest": return ": no clean lap this session yet";
                default: return ": no reference";
            }
        }
        static Brush F(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static readonly Brush Green = F(255, 60, 214, 120), Red = F(255, 240, 80, 76), White = F(255, 232, 236, 240), Dim = F(255, 175, 184, 194),
            Amber = F(255, 245, 176, 65), EditBg = F(120, 14, 17, 22);
        static readonly Pen Outline = new Pen(F(230, 0, 0, 0), 4) { LineJoin = PenLineJoin.Round };
        static readonly Pen ThinOutline = new Pen(F(220, 0, 0, 0), 2.5) { LineJoin = PenLineJoin.Round };
        static readonly Typeface Num = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        static readonly Typeface Semi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public DeltaTextView(Coach coach, SectorTimer sectors, Config cfg) { _coach = coach; _sectors = sectors; _cfg = cfg; }

        public string Mode { get { return Array.IndexOf(Modes, _cfg.DeltaTextMode) >= 0 ? _cfg.DeltaTextMode : "ref"; } }
        public string ModeName { get { return NameOf(Mode); } }

        /// Shows the mode name for a few seconds (after switching).
        public void Flash() { _flash = DateTime.Now; InvalidateVisual(); }

        /// The number shown: seconds, positive = slower. NaN = nothing to compare with.
        public double Value
        {
            get
            {
                var s = _sectors.State;
                switch (Mode)
                {
                    case "optimal": return s.OptimalDelta;
                    case "sessopt": return s.SessionOptimalDelta;
                    case "best": return s.BestLapDelta;
                    case "sessbest": return s.SessionBestLapDelta;
                    default: return _coach.Snapshot().Delta;
                }
            }
        }

        protected override Size MeasureOverride(Size s) { return new Size(W, H + (Editing ? 16 : 0)); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (!Editing) return;
            var w = Window.GetWindow(this);
            if (w != null) { w.DragMove(); LayoutEdited(); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            try { RenderCore(dc); }
            catch (Exception ex) { RenderGuard.Report(GetType().Name, ex); }
        }

        void Centered(DrawingContext dc, string s, double size, Brush fill, Pen pen, Typeface tf, double y)
        {
#pragma warning disable 618
            var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, fill);
#pragma warning restore 618
            var geo = ft.BuildGeometry(new Point((W - ft.Width) / 2, y));
            dc.DrawGeometry(null, pen, geo);     // dark edge so it reads over any background
            dc.DrawGeometry(fill, null, geo);
        }

        void RenderCore(DrawingContext dc)
        {
            if (Editing) dc.DrawRoundedRectangle(EditBg, new Pen(Amber, 2), new Rect(0, 0, W, H), 8, 8);
            double v = Value;
            bool flash = (DateTime.Now - _flash).TotalSeconds < 3;
            if (double.IsNaN(v))
            {
                if (Editing || flash)
                {
                    Centered(dc, "-.--", NumSize, Dim, ThinOutline, Num, 0);
                    Centered(dc, ModeName + EmptyNote(Mode), LabelSize, Dim, ThinOutline, Semi, LabelY);
                }
            }
            else
            {
                double r = Math.Round(v, 2);
                Brush b = r > 0 ? Red : r < 0 ? Green : White;
                string txt = Math.Abs(v) >= 100 ? (v > 0 ? "+99.9" : "-99.9") : r.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);
                Centered(dc, txt, NumSize, b, ThinOutline, Num, 0);
                if (flash || Editing) Centered(dc, ModeName, LabelSize, White, ThinOutline, Semi, LabelY);
            }
            if (Editing)
            {
#pragma warning disable 618
                dc.DrawText(new FormattedText("Lap delta. Drag to move.", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Semi, 10, Amber), new Point(6, H + 2));
#pragma warning restore 618
            }
        }
    }

    /// Wheel and button-box buttons through Windows' joystick API (first 32 buttons of each device).
    public class WheelButtons
    {
        [StructLayout(LayoutKind.Sequential)]
        struct JOYINFOEX
        {
            public int dwSize, dwFlags, dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos, dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2;
        }
        [DllImport("winmm.dll")] static extern int joyGetPosEx(int id, ref JOYINFOEX info);
        [DllImport("winmm.dll")] static extern int joyGetNumDevs();

        readonly uint[] _prev = new uint[16];
        readonly bool[] _present = new bool[16];
        DateTime _rescan = DateTime.MinValue;

        // ---- Raw Input: every HID button (MOZA and similar rims put rotary pushes and encoders above button 32) ----
        [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICELIST { public IntPtr Device; public uint Type; }
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr dev, uint cmd, System.Text.StringBuilder data, ref uint size);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] static extern uint GetRawInputDeviceInfoPtr(IntPtr dev, uint cmd, IntPtr data, ref uint size);
        [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] list, ref uint n, uint size);
        [DllImport("hid.dll")] static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint len, IntPtr pp, byte[] report, uint reportLen);
        [DllImport("hid.dll")] static extern bool HidD_GetProductString(IntPtr file, byte[] buf, uint len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        class HidDev { public string Id; public IntPtr Pre; public HashSet<ushort> Down = new HashSet<ushort>(); }
        readonly Dictionary<IntPtr, HidDev> _hid = new Dictionary<IntPtr, HidDev>();
        readonly List<string> _hidPressed = new List<string>();
        static readonly Dictionary<string, string> Names = new Dictionary<string, string>();
        bool _raw;

        /// Listen for wheel / button box input even while the game is in front (RIDEV_INPUTSINK).
        public void Register(IntPtr hwnd)
        {
            var d = new[] { 4, 5, 8 }.Select(u => new RAWINPUTDEVICE { Page = 1, Usage = (ushort)u, Flags = 0x100, Target = hwnd }).ToArray();
            try { _raw = RegisterRawInputDevices(d, (uint)d.Length, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))); } catch { _raw = false; }
            try
            {
                uint n = 0, sz = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
                GetRawInputDeviceList(null, ref n, sz);
                var list = new RAWINPUTDEVICELIST[n];
                if (n > 0 && GetRawInputDeviceList(list, ref n, sz) != uint.MaxValue)
                    foreach (var x in list) if (x.Type == 2) Device(x.Device);
            }
            catch { }
        }

        HidDev Device(IntPtr h)
        {
            HidDev d;
            if (_hid.TryGetValue(h, out d)) return d;
            uint n = 0;
            GetRawInputDeviceInfo(h, 0x20000007, null, ref n);
            var sb = new System.Text.StringBuilder((int)n + 1);
            GetRawInputDeviceInfo(h, 0x20000007, sb, ref n);
            string path = sb.ToString();
            var m = System.Text.RegularExpressions.Regex.Match(path, @"VID_([0-9A-Fa-f]{4}).*?PID_([0-9A-Fa-f]{4})");
            string id = m.Success ? (m.Groups[1].Value + "-" + m.Groups[2].Value).ToUpperInvariant() : path.GetHashCode().ToString("X8");
            uint ps = 0;
            GetRawInputDeviceInfoPtr(h, 0x20000005, IntPtr.Zero, ref ps);
            IntPtr pre = IntPtr.Zero;
            if (ps > 0) { pre = Marshal.AllocHGlobal((int)ps); if (GetRawInputDeviceInfoPtr(h, 0x20000005, pre, ref ps) == uint.MaxValue) { Marshal.FreeHGlobal(pre); pre = IntPtr.Zero; } }
            if (!Names.ContainsKey(id))
            {
                string name = null;
                IntPtr f = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (f != new IntPtr(-1)) { var b = new byte[256]; if (HidD_GetProductString(f, b, 256)) name = System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0').Trim(); CloseHandle(f); }
                if (!string.IsNullOrEmpty(name)) Names[id] = name;
            }
            d = new HidDev { Id = id, Pre = pre };
            _hid[h] = d;
            return d;
        }

        /// WM_INPUT: note every button that went down.
        public void OnRawInput(IntPtr lParam)
        {
            if (!_raw) return;
            try
            {
                int hs = IntPtr.Size == 8 ? 24 : 16;
                uint size = 0;
                GetRawInputData(lParam, 0x10000003, null, ref size, (uint)hs);
                if (size == 0 || size > 65536) return;
                var buf = new byte[size];
                if (GetRawInputData(lParam, 0x10000003, buf, ref size, (uint)hs) != size) return;
                if (BitConverter.ToInt32(buf, 0) != 2) return;
                var dev = Device(IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(buf, 8)) : new IntPtr(BitConverter.ToInt32(buf, 8)));
                if (dev.Pre == IntPtr.Zero) return;
                int each = BitConverter.ToInt32(buf, hs), count = BitConverter.ToInt32(buf, hs + 4);
                var usages = new ushort[256];
                for (int i = 0; i < count; i++)
                {
                    int off = hs + 8 + i * each;
                    if (each <= 0 || off + each > buf.Length) return;
                    var report = new byte[each];
                    Buffer.BlockCopy(buf, off, report, 0, each);
                    uint len = (uint)usages.Length;
                    if (HidP_GetUsages(0, 0x09, 0, usages, ref len, dev.Pre, report, (uint)each) != 0x00110000) continue;   // report without buttons
                    var now = new HashSet<ushort>(usages.Take((int)len));
                    foreach (var u in now) if (!dev.Down.Contains(u)) _hidPressed.Add("hid:" + dev.Id + ":" + u);
                    dev.Down = now;
                }
            }
            catch { }
        }

        /// Buttons that went down since the last call: "hid:VID-PID:button" (1-based, all buttons) first, then "joy:device:button" (0-based, first 32).
        public List<string> Pressed()
        {
            var list = new List<string>(_hidPressed);
            _hidPressed.Clear();
            bool rescan = DateTime.UtcNow >= _rescan;
            if (rescan) _rescan = DateTime.UtcNow.AddSeconds(5);
            int n = 16;
            try { n = Math.Min(16, Math.Max(0, joyGetNumDevs())); } catch { return list; }
            for (int id = 0; id < n; id++)
            {
                if (!_present[id] && !rescan) continue;
                var ji = new JOYINFOEX { dwSize = Marshal.SizeOf(typeof(JOYINFOEX)), dwFlags = 0x80 };   // JOY_RETURNBUTTONS
                bool ok;
                try { ok = joyGetPosEx(id, ref ji) == 0; } catch { ok = false; }
                if (!ok) { _present[id] = false; _prev[id] = 0; continue; }
                uint now = (uint)ji.dwButtons;
                if (_present[id])
                {
                    uint down = now & ~_prev[id];
                    for (int b = 0; b < 32; b++) if ((down & (1u << b)) != 0) list.Add("joy:" + id + ":" + b);
                }
                _present[id] = true; _prev[id] = now;
            }
            return list;
        }

        public static string Describe(string code)
        {
            if (string.IsNullOrEmpty(code)) return "none";
            var p = code.Split(':');
            int d, b;
            if (p.Length == 3 && p[0] == "hid")
            {
                string n; if (!Names.TryGetValue(p[1], out n)) n = "Controller " + p[1];
                return n + ", button " + p[2];
            }
            if (p.Length == 3 && int.TryParse(p[1], out d) && int.TryParse(p[2], out b)) return "Controller " + (d + 1) + ", button " + (b + 1);
            return code;
        }
    }

    /// "Ctrl+Shift+D" and the like, for RegisterHotKey.
    public static class HotkeyText
    {
        public static bool Parse(string s, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var part in s.Split('+'))
            {
                string p = part.Trim();
                if (p.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) mods |= 0x2;
                else if (p.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= 0x4;
                else if (p.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= 0x1;
                else if (p.Equals("Win", StringComparison.OrdinalIgnoreCase)) mods |= 0x8;
                else
                {
                    Key k;
                    if (!Enum.TryParse(p, true, out k) || k == Key.None) return false;
                    vk = (uint)KeyInterop.VirtualKeyFromKey(k);
                }
            }
            return vk != 0;
        }

        public static string From(ModifierKeys m, Key k)
        {
            var parts = new List<string>();
            if ((m & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((m & ModifierKeys.Shift) != 0) parts.Add("Shift");
            if ((m & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((m & ModifierKeys.Windows) != 0) parts.Add("Win");
            parts.Add(k.ToString());
            return string.Join("+", parts);
        }
    }
}
