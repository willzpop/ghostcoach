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
            if (!_cfg.GameOn(Sims.Lmu)) return "GhostCoach is switched off for LMU (the switch next to the game buttons at the top): reset is off.";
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
            bool running = LmuReset.GameRunning(), eac = LmuReset.AntiCheatRunning();
            bool want = _cfg.GameOn(Sims.Lmu) && running && !eac;
            if (want != _lmuKeysOn) LmuKeys(want);
            if (_lmuStatus != null && !_lmuBusy && !want) _lmuStatus.Text = LmuStatusText();
            LsMode(running, eac);   // the Practice session card's launch button and line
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
            if (!_cfg.GameOn(Sims.Lmu)) { if (_lmuStatus != null) _lmuStatus.Text = LmuStatusText(); return; }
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
            // the same start (or restart) as the Practice session card above, which shows its progress and reads the setup
            r1.Children.Add(Btn("Start LMU offline (no anti-cheat)", () =>
            {
                bool was = _lsBusy;
                LsLaunch();
                if (_lmuStatus != null && !was && _lsBusy) _lmuStatus.Text = "Starting LMU without anti-cheat: its progress shows under Practice session above.";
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
            Body(c).Children.Add(Toggle("Restore fuel, tyre temperatures and wear (experimental)", "Put the fuel, the tyre temperatures (every layer of every tyre, as Inactive Reset sets them) and the tyre wear (the rubber left on every part of every tyre) back to what they were when you set the point, so every run starts the same. Checked against LMU's own telemetry first and skipped if it doesn't match.",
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
                       "Damage isn't put back on a reset (tyre wear can also be set in the garage below). After a reset the lap isn't timed, and the delta counts from the reset point; " +
                       "a track-limits warning still being evaluated is cleared, so the next lap counts. " +
                       "The keys only work while LMU runs without anti-cheat. Method ported from Inactive Reset (MIT licence, by Kyraws)." });
            var r3 = Row();
            r3.Children.Add(Btn("Inactive Reset (GitHub)", () => Open("https://github.com/kyraws/inactive-reset")));
            Body(c).Children.Add(r3);
            LmuTyrePrepRows(Body(c));
            return c;
        }

        // ---------------- tyres for the next Drive (Inactive Reset's tyre preparation) ----------------

        readonly double[] _lmuTyreCond = { 100, 100, 100, 100 };
        readonly double?[] _lmuTyreTemp = new double?[4];
        TextBlock _lmuTyreStatus;
        DispatcherTimer _lmuTyreTimer;
        bool _lmuTyrePolling;

        void LmuTyrePrepRows(Panel body)
        {
            body.Children.Add(new TextBlock { Text = "Tyres for the next Drive (garage, experimental)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 2) });
            body.Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6),
                Text = "In the garage of an offline Practice session, set each fitted tyre's condition (100% is new) and, if you like, a starting temperature, then press Prepare tyres and Drive in LMU. " +
                       "GhostCoach edits LMU's own tyre records so LMU builds the tyres from them on Drive, then checks them against telemetry. Cancel before Drive puts them back. " +
                       "Temperature is only a starting point: the tyres heat and cool normally after that. Inactive Reset's method." });
            string[] names = { "Front left", "Front right", "Rear left", "Rear right" };
            var conds = new TextBox[4]; var temps = new TextBox[4]; var heats = new CheckBox[4];
            for (int i = 0; i < 4; i++)
            {
                int w = i;
                var r = Row();
                r.Children.Add(new TextBlock { Text = names[w], Width = 110, VerticalAlignment = VerticalAlignment.Center });
                conds[w] = new TextBox { Text = _lmuTyreCond[w].ToString("0.#"), Width = 56, VerticalAlignment = VerticalAlignment.Center };
                r.Children.Add(conds[w]);
                r.Children.Add(new TextBlock { Text = "% condition", Foreground = DimB, Margin = new Thickness(6, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center });
                heats[w] = new CheckBox { Content = "start at", IsChecked = _lmuTyreTemp[w].HasValue, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                r.Children.Add(heats[w]);
                temps[w] = new TextBox { Text = (_lmuTyreTemp[w] ?? 60).ToString("0.#"), Width = 56, VerticalAlignment = VerticalAlignment.Center };
                r.Children.Add(temps[w]);
                r.Children.Add(new TextBlock { Text = "°C", Foreground = DimB, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                body.Children.Add(r);
            }
            var br = Row();
            br.Children.Add(Btn("Prepare tyres", () =>
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                for (int w = 0; w < 4; w++)
                {
                    double v, t;
                    if (!double.TryParse(conds[w].Text.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, inv, out v) || v < 0 || v > 100) { _lmuTyreStatus.Text = names[w] + ": condition must be 0 to 100."; return; }
                    _lmuTyreCond[w] = v;
                    if (heats[w].IsChecked == true)
                    {
                        if (!double.TryParse(temps[w].Text.Trim(), System.Globalization.NumberStyles.Float, inv, out t) || t < 0 || t > 150) { _lmuTyreStatus.Text = names[w] + ": temperature must be 0 to 150 °C."; return; }
                        _lmuTyreTemp[w] = t;
                    }
                    else _lmuTyreTemp[w] = null;
                }
                var cond = (double[])_lmuTyreCond.Clone(); var temp = (double?[])_lmuTyreTemp.Clone();
                LmuTyreRun(() => _lmu.PrepareTyres(cond, temp), true);
            }));
            br.Children.Add(Btn("Cancel", () => LmuTyreRun(() => _lmu.CancelTyres(), false)));
            body.Children.Add(br);
            _lmuTyreStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8), Foreground = DimB,
                Text = _lmu.TyresStaged ? "Tyres prepared: press Drive in LMU." : "No tyres prepared." };
            body.Children.Add(_lmuTyreStatus);
        }

        void LmuTyreRun(Func<string> work, bool watch)
        {
            if (_lmuBusy) { _lmuTyreStatus.Text = "Busy with a reset; try again."; return; }
            if (!_cfg.GameOn(Sims.Lmu)) { _lmuTyreStatus.Text = "GhostCoach is switched off for LMU."; return; }
            _lmuBusy = true;
            _lmu.Log = s => Dispatcher.BeginInvoke(new Action(() => _ctl.Log(s)));
            _lmuTyreStatus.Text = "Working...";
            Task.Run(work).ContinueWith(t =>
            {
                _lmuBusy = false;
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : t.Result;
                _ctl.Log("LMU tyres: " + msg);
                _lmuTyreStatus.Text = msg;
                if (watch && _lmu.TyresStaged) LmuTyreWatch();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// While tyres are prepared: check a few times a second whether Drive was pressed, then show the result.
        void LmuTyreWatch()
        {
            if (_lmuTyreTimer == null)
            {
                _lmuTyreTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _lmuTyreTimer.Tick += (s, e) =>
                {
                    if (!_lmu.TyresStaged) { _lmuTyreTimer.Stop(); return; }
                    if (_lmuBusy || _lmuTyrePolling) return;
                    _lmuTyrePolling = true; _lmuBusy = true;
                    Task.Run(() => _lmu.PollTyres()).ContinueWith(t =>
                    {
                        _lmuTyrePolling = false; _lmuBusy = false;
                        string msg = t.Exception != null ? t.Exception.GetBaseException().Message : t.Result;
                        if (msg == null) return;
                        _ctl.Log("LMU tyres: " + msg);
                        if (_lmuTyreStatus != null) _lmuTyreStatus.Text = msg;
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                };
            }
            _lmuTyreTimer.Start();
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
