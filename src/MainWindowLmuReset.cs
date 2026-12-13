// LMU active reset page card and keys (see LmuReset.cs). Experimental; only while LMU runs without anti-cheat (offline).
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GhostCoach
{
    public partial class MainWindow
    {
        const int LmuSetHotkeyId = 0x6C0C, LmuResetHotkeyId = 0x6C0D;
        readonly LmuPoseReset _lmu = new LmuPoseReset();
        bool _lmuKeysOn, _lmuBusy;
        DateTime _lmuCheck = DateTime.MinValue;
        TextBlock _lmuStatus;

        /// Uses Inactive Reset's method (LmuPoseReset.cs): pause physics, move every body, verify, resume.
        const bool LmuResetReady = true;

        string LmuStatusText()
        {
            if (!LmuReset.GameRunning()) return "LMU isn't running.";
            if (LmuReset.AntiCheatRunning()) return "LMU is running with Easy Anti-Cheat: reset is off. Quit LMU and use Start LMU offline.";
            return _lmu.Saved == null ? "LMU is running without anti-cheat. No reset point set yet."
                : string.Format("Reset point set on {0} ({1:0} km/h).", _lmu.Saved.Track, _lmu.Saved.Speed * 3.6);
        }

        /// The keys are only taken while LMU runs without anti-cheat, so F6 / F7 work normally the rest of the time.
        void LmuKeysTick()
        {
            if (!LmuResetReady) return;
            if ((DateTime.UtcNow - _lmuCheck).TotalSeconds < 2) return;
            _lmuCheck = DateTime.UtcNow;
            bool want = LmuReset.GameRunning() && !LmuReset.AntiCheatRunning();
            if (want != _lmuKeysOn) LmuKeys(want);
            if (_lmuStatus != null && !_lmuBusy && !want) _lmuStatus.Text = LmuStatusText();
        }

        void LmuKeys(bool on)
        {
            _lmuKeysOn = on;
            if (_hotkeyHwnd == IntPtr.Zero) return;
            UnregisterHotKey(_hotkeyHwnd, LmuSetHotkeyId); UnregisterHotKey(_hotkeyHwnd, LmuResetHotkeyId);
            if (!on) return;
            uint mods, vk;
            if (HotkeyText.Parse(_cfg.LmuSetKey, out mods, out vk) && !RegisterHotKey(_hotkeyHwnd, LmuSetHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.LmuSetKey + " for the LMU reset point (another app uses it).");
            if (HotkeyText.Parse(_cfg.LmuResetKey, out mods, out vk) && !RegisterHotKey(_hotkeyHwnd, LmuResetHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.LmuResetKey + " for the LMU reset (another app uses it).");
        }

        void LmuRun(Func<string> work, bool isSet)
        {
            if (_lmuBusy || !LmuResetReady) return;
            _lmuBusy = true;
            _lmu.Log = s => Dispatcher.BeginInvoke(new Action(() => _ctl.Log(s)));
            if (_lmuStatus != null) _lmuStatus.Text = "Working...";
            Task.Run(work).ContinueWith(t =>
            {
                _lmuBusy = false;
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : t.Result;
                if (!string.IsNullOrEmpty(msg)) _ctl.Log("LMU reset: " + msg);
                if (_lmuStatus != null) _lmuStatus.Text = msg ?? LmuStatusText();
                ResetFb.Show("LMU", msg, isSet);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void LmuSetPoint() { LmuRun(() => _lmu.SetPoint(), true); }
        void LmuDoReset() { bool keep = _cfg.LmuKeepSpeed, tyres = _cfg.LmuRestoreTyres; LmuRun(() => _lmu.Reset(keep, tyres), false); }

        UIElement LmuResetCard()
        {
            var cfg = _cfg;
            var c = Card("Active reset (experimental)",
                "Set a point on track and jump back to it, to practise one corner or sector again and again. LMU has no way for other programs to move the car, " +
                "so GhostCoach pauses LMU's physics, moves the whole car in the game's memory and resumes (the method of the free app Inactive Reset). " +
                "That's only possible with LMU started without Easy Anti-Cheat, so offline Practice only: start LMU with the button below. " +
                "If anti-cheat is running anywhere, it stays off and touches nothing.");
            var r1 = Row();
            r1.Children.Add(Btn("Start LMU offline (no anti-cheat)", () =>
            {
                string e = LmuReset.StartOffline();
                _ctl.Log(e ?? "Starting LMU without anti-cheat: offline modes only. Online races need LMU started from Steam as usual.");
                if (_lmuStatus != null) _lmuStatus.Text = e ?? "Starting LMU...";
            }, true));
            Body(c).Children.Add(r1);
            var steps = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4), Foreground = BodyTextB,
                Text = "In offline Practice, press Set point where you want to start. To jump back, release the pedals, centre the wheel and press Reset. " +
                       "The first time for each LMU version GhostCoach spends about a minute finding where LMU keeps the car." };
            Body(c).Children.Add(steps);
            var r2 = Row();
            r2.Children.Add(Btn("Set point", LmuSetPoint));
            r2.Children.Add(Btn("Reset", LmuDoReset));
            Body(c).Children.Add(r2);
            Body(c).Children.Add(Toggle("Keep speed (experimental)", "Put the car back moving at the speed it had when you set the point, instead of standing still. You can stay on the throttle and keep steering when you press Reset. The gear you had at the point is put back, with matching revs. Without this the car comes back standing in neutral.",
                cfg.LmuKeepSpeed, v => { cfg.LmuKeepSpeed = v; cfg.Save(); }));
            Body(c).Children.Add(Toggle("Restore fuel (experimental)", "Put the fuel back to what it was when you set the point, so every run has the same weight. Checked against LMU's own telemetry first and skipped if it doesn't match.",
                cfg.LmuRestoreTyres, v => { cfg.LmuRestoreTyres = v; cfg.Save(); }));
            _lmuStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8), Foreground = DimB, Text = LmuStatusText() };
            Body(c).Children.Add(_lmuStatus);
            AddResetFeedbackRows(Body(c));

            Body(c).Children.Add(KeyRow("Set point key", () => cfg.LmuSetKey, v => { cfg.LmuSetKey = v; cfg.Save(); if (_lmuKeysOn) LmuKeys(true); }));
            Body(c).Children.Add(KeyRow("Reset key", () => cfg.LmuResetKey, v => { cfg.LmuResetKey = v; cfg.Save(); if (_lmuKeysOn) LmuKeys(true); }));
            Body(c).Children.Add(WheelRow("Set point wheel", () => cfg.LmuSetButton, v => { cfg.LmuSetButton = v; cfg.Save(); }));
            Body(c).Children.Add(WheelRow("Reset wheel", () => cfg.LmuResetButton, v => { cfg.LmuResetButton = v; cfg.Save(); }));
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0),
                Text = "Experimental, made without LMU's makers. If an LMU update moves things, GhostCoach finds them again or refuses: it never writes when it isn't sure. " +
                       "Tyre temperatures, wear and damage aren't put back. After a reset the lap isn't timed, and the delta counts from the reset point. " +
                       "The keys only work while LMU runs without anti-cheat. Method ported from Inactive Reset (MIT licence, by Kyraws)." });
            var r3 = Row();
            r3.Children.Add(Btn("Inactive Reset (GitHub)", () => Open("https://github.com/kyraws/inactive-reset")));
            Body(c).Children.Add(r3);
            return c;
        }

        StackPanel KeyRow(string label, Func<string> get, Action<string> set)
        {
            var kr = Row();
            kr.Children.Add(new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center });
            var keyBtn = new Button { Content = string.IsNullOrEmpty(get()) ? "none" : get(), MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
            bool waiting = false;
            keyBtn.Click += (s, e) => { waiting = true; keyBtn.Content = "Press the keys..."; keyBtn.Focus(); };
            keyBtn.PreviewKeyDown += (s, e) =>
            {
                if (!waiting) return;
                var k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftShift || k == Key.RightShift || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LWin || k == Key.RWin) return;
                e.Handled = true; waiting = false;
                if (k == Key.Escape) { keyBtn.Content = string.IsNullOrEmpty(get()) ? "none" : get(); return; }
                set(HotkeyText.From(Keyboard.Modifiers, k));
                keyBtn.Content = get();
            };
            kr.Children.Add(keyBtn);
            kr.Children.Add(Btn("No key", () => { set(""); keyBtn.Content = "none"; }));
            return kr;
        }

        StackPanel WheelRow(string label, Func<string> get, Action<string> set)
        {
            var wr = Row();
            wr.Children.Add(new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center });
            var wl = new TextBlock { Text = WheelButtons.Describe(get()), MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            wr.Children.Add(wl);
            wr.Children.Add(Btn("Assign", () => { wl.Text = "Press the button on your wheel..."; _assignWheel = code => { set(code); wl.Text = WheelButtons.Describe(code); }; }));
            wr.Children.Add(Btn("Clear", () => { _assignWheel = null; set(""); wl.Text = "none"; }));
            return wr;
        }
    }
}
