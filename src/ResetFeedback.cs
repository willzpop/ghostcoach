// Feedback for active reset (LMU and AC EVO): a short sound and a text pop-up over the game,
// so you know a Set point / Reset worked without looking at GhostCoach's window.
using System;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace GhostCoach
{
    public class ResetFeedback
    {
        readonly Config _cfg;
        ResetToast _toast;
        readonly object _soundLock = new object();

        public ResetFeedback(Config cfg) { _cfg = cfg; }

        /// True when an LMU / EVO reset message says the action happened (even with a note attached).
        public static bool Worked(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            return msg.StartsWith("Reset done", StringComparison.Ordinal) || msg.StartsWith("Reset point set", StringComparison.Ordinal) || msg.StartsWith("Damage repaired", StringComparison.Ordinal);
        }

        /// Call on the UI thread with the message the reset returned. isSet = it was Set point, not Reset.
        public void Show(string game, string msg, bool isSet)
        {
            bool ok = Worked(msg);
            if (_cfg.ResetSound) PlayAsync(ok ? (isSet ? Sound.Set : Sound.Reset) : Sound.Fail);
            if (_cfg.ResetToast)
            {
                string head = ok ? (isSet ? "Reset point set" : "Reset") : (isSet ? "Set point failed" : "Reset failed");
                string detail = ok ? Short(msg) : msg;
                try
                {
                    if (_toast == null) _toast = new ResetToast();
                    _toast.Flash(game + "  \u00b7  " + head, detail, ok, ok ? 1.6 : 4.0);
                }
                catch { }
            }
        }

        public void Test() { Show("Test", "Reset done, standing still.", false); }

        /// The bit of a success message worth seeing in the pop-up ("at 142 km/h", "in 3rd", notes).
        static string Short(string msg)
        {
            foreach (var p in new[] { "Reset point set ", "Reset done, ", "Reset done " })
                if (msg.StartsWith(p, StringComparison.Ordinal)) { msg = msg.Substring(p.Length).Trim(); break; }
            msg = msg.TrimEnd('.');
            if (msg.StartsWith("(") && msg.EndsWith(")")) msg = msg.Substring(1, msg.Length - 2);
            return msg.Length > 160 ? msg.Substring(0, 157) + "..." : msg;
        }

        enum Sound { Set, Reset, Fail }

        void PlayAsync(Sound s)
        {
            double vol = Math.Max(0, Math.Min(100, _cfg.AudioVolume)) / 100.0;
            var t = new Thread(() =>
            {
                try
                {
                    byte[] wav;
                    if (s == Sound.Set) wav = Wav(vol, new[] { 1046.5, 0 }, new[] { 0.09, 0.0 });                       // one high blip
                    else if (s == Sound.Reset) wav = Wav(vol, new[] { 784.0, 1174.7, 1568.0 }, new[] { 0.07, 0.07, 0.12 }); // rising chime
                    else wav = Wav(vol, new[] { 220.0, 0, 196.0 }, new[] { 0.16, 0.05, 0.22 });                        // low double buzz
                    lock (_soundLock)
                        using (var ms = new MemoryStream(wav))
                        using (var p = new SoundPlayer(ms)) p.PlaySync();
                }
                catch { }
            }) { IsBackground = true, Name = "reset sound" };
            t.Start();
        }

        /// Mono 16-bit WAV of tones played one after another (0 Hz = silence).
        static byte[] Wav(double vol, double[] hz, double[] secs)
        {
            const int rate = 44100;
            int total = 0;
            foreach (var s in secs) total += (int)(rate * s);
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + total * 2); w.Write(new[] { 'W', 'A', 'V', 'E' });
            w.Write(new[] { 'f', 'm', 't', ' ' }); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(total * 2);
            double amp = 0.5 * vol;
            for (int k = 0; k < hz.Length; k++)
            {
                int n = (int)(rate * secs[k]);
                for (int i = 0; i < n; i++)
                {
                    double env = Math.Min(1, Math.Min(i / 300.0, (n - i) / 300.0));   // click-free fade in/out
                    double v = hz[k] <= 0 ? 0 : Math.Sin(2 * Math.PI * hz[k] * i / rate) * env * amp;
                    w.Write((short)(v * short.MaxValue));
                }
            }
            w.Flush();
            return ms.ToArray();
        }
    }

    /// A click-through, never-focused text box near the top of the main screen, above the game.
    /// Works over borderless / windowed games (not exclusive full screen).
    class ResetToast : Window
    {
        readonly TextBlock _head, _detail;
        readonly System.Windows.Shapes.Ellipse _dot;
        readonly Border _box;
        readonly DispatcherTimer _hide;

        public ResetToast()
        {
            Title = "GhostCoach reset";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            // one compact line: coloured dot, what happened, then the detail dimmed; dark and see-through
            _dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 9, 0) };
            _head = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
            _detail = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(10, 0, 0, 0) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(_dot); sp.Children.Add(_head); sp.Children.Add(_detail);
            _box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 7, 16, 8), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.FromArgb(0x78, 0x0C, 0x0E, 0x12)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), Child = sp };
            Opacity = 0;
            Content = _box;
            SourceInitialized += (s, e) => ClickThrough();
            SizeChanged += (s, e) => Place();
            _hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            _hide.Tick += (s, e) => { _hide.Stop(); Fade(0, 260); };
        }

        public void Flash(string head, string detail, bool ok, double seconds)
        {
            _head.Text = head;
            _detail.Text = detail ?? "";
            _detail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
            _dot.Fill = new SolidColorBrush(ok ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0xF8, 0x71, 0x71));
            if (!IsVisible) Show();
            Place();
            KeepOnTop();
            Fade(1, 120);
            _hide.Stop();
            _hide.Interval = TimeSpan.FromSeconds(seconds);
            _hide.Start();
        }

        void Fade(double to, int ms)
        {
            var a = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
            if (to == 0) a.Completed += (s, e) => { if (Opacity == 0) Hide(); };
            BeginAnimation(OpacityProperty, a);
        }

        void Place()
        {
            Left = SystemParameters.PrimaryScreenWidth / 2 - ActualWidth / 2;
            Top = SystemParameters.PrimaryScreenHeight * 0.12;
        }

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        void ClickThrough()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE);
        }

        void KeepOnTop()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h != IntPtr.Zero) SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }
}
