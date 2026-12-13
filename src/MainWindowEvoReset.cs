// AC EVO active reset card and keys (see EvoReset.cs). Experimental; offline sessions only.
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GhostCoach
{
    public partial class MainWindow
    {
        const int EvoSetHotkeyId = 0x6C0E, EvoResetHotkeyId = 0x6C0F, EvoRepairHotkeyId = 0x6C10;
        readonly EvoReset _evo = new EvoReset();
        bool _evoKeysOn, _evoBusy;
        DateTime _evoCheck = DateTime.MinValue;
        TextBlock _evoStatus;

        string EvoStatusText()
        {
            if (!_cfg.GameOn(Sims.AcEvo)) return "GhostCoach is switched off for AC EVO (the switch next to the game buttons at the top): reset is off.";
            using (var p = EvoReset.Game())
            {
                string why = EvoReset.Problem(p);
                if (why != null) return why;
            }
            return _evo.Saved == null ? "AC EVO is running offline. No reset point set yet."
                : string.Format("Reset point set on {0} ({1:0} km/h).", _evo.Saved.Track, _evo.Saved.Speed * 3.6);
        }

        /// The keys are only taken while EVO runs, so they work normally the rest of the time.
        void EvoKeysTick()
        {
            if ((DateTime.UtcNow - _evoCheck).TotalSeconds < 2) return;
            _evoCheck = DateTime.UtcNow;
            bool want = _cfg.GameOn(Sims.AcEvo) && EvoReset.Running();
            if (want != _evoKeysOn) EvoKeys(want);
            if (want) EvoSpanTick();
            if (_evoStatus != null && !_evoBusy && !want) _evoStatus.Text = EvoStatusText();
        }

        void EvoKeys(bool on)
        {
            _evoKeysOn = on;
            if (_hotkeyHwnd == IntPtr.Zero) return;
            UnregisterHotKey(_hotkeyHwnd, EvoSetHotkeyId); UnregisterHotKey(_hotkeyHwnd, EvoResetHotkeyId); UnregisterHotKey(_hotkeyHwnd, EvoRepairHotkeyId);
            if (!on) return;
            uint mods, vk;
            if (HotkeyText.Parse(_cfg.EvoSetKey, out mods, out vk) && !RegisterHotKey(_hotkeyHwnd, EvoSetHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.EvoSetKey + " for the EVO reset point (another app uses it).");
            if (HotkeyText.Parse(_cfg.EvoResetKey, out mods, out vk) && !RegisterHotKey(_hotkeyHwnd, EvoResetHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.EvoResetKey + " for the EVO reset (another app uses it).");
            if (HotkeyText.Parse(_cfg.EvoRepairKey, out mods, out vk) && !RegisterHotKey(_hotkeyHwnd, EvoRepairHotkeyId, mods | 0x4000, vk))
                _ctl.Log("Could not register " + _cfg.EvoRepairKey + " for the EVO damage repair (another app uses it).");
        }

        ResetFeedback _resetFb;
        /// Sound and on-screen text after a Set point / Reset (LMU and EVO), see ResetFeedback.cs.
        ResetFeedback ResetFb { get { return _resetFb ?? (_resetFb = new ResetFeedback(_cfg)); } }

        /// The two feedback switches, shown on both reset cards (one setting for both games).
        void AddResetFeedbackRows(Panel body)
        {
            var cfg = _cfg;
            body.Children.Add(Toggle("Sound when it works", "A rising chime after a reset, a short blip after Set point, and a low buzz if either fails. Uses the audio volume from the Audio settings.",
                cfg.ResetSound, v => { cfg.ResetSound = v; cfg.Save(); }));
            body.Children.Add(Toggle("Show it on screen", "A short green message near the top of the main screen when it works, red with the reason when it doesn't. Shows over borderless or windowed games, not exclusive full screen.",
                cfg.ResetToast, v => { cfg.ResetToast = v; cfg.Save(); }));
            var r = Row();
            r.Children.Add(Btn("Test feedback", () => ResetFb.Test()));
            body.Children.Add(r);
        }

        void EvoRun(Func<string> work, bool isSet)
        {
            if (_evoBusy) return;
            if (!_cfg.GameOn(Sims.AcEvo)) { if (_evoStatus != null) _evoStatus.Text = EvoStatusText(); return; }
            _evoBusy = true;
            _evo.Log = s => Dispatcher.BeginInvoke(new Action(() => { _ctl.Log("EVO reset: " + s); if (_evoStatus != null) _evoStatus.Text = s; }));
            if (_evoStatus != null) _evoStatus.Text = "Working...";
            Task.Run(work).ContinueWith(t =>
            {
                _evoBusy = false;
                string msg = t.Exception != null ? t.Exception.GetBaseException().Message : t.Result;
                if (!string.IsNullOrEmpty(msg)) _ctl.Log("EVO reset: " + msg);
                if (_evoStatus != null) _evoStatus.Text = msg ?? EvoStatusText();
                ResetFb.Show("EVO", msg, isSet);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void EvoSetPoint() { EvoRun(() => _evo.SetPoint(), true); }
        void EvoDoReset() { bool keep = _cfg.EvoKeepSpeed, fix = _cfg.EvoRepairDamage; EvoRun(() => _evo.Reset(keep, fix), false); }

        void EvoRepair() { EvoRun(() => _evo.RepairNow(), false); }

        UIElement EvoResetCard()
        {
            var cfg = _cfg;
            var c = Card("Active reset (experimental)",
                "Set a point on track and jump back to it, to practise one corner or sector again and again. EVO has no way for other programs to move the car, " +
                "so GhostCoach freezes EVO for a split second, puts every part of the car (body, wheels, fuel tank) back where it was in the game's memory, " +
                "puts the tyres back as they were (temperatures, pressures, wear, dirt) and the gear, and lets it run again. " +
                "Offline sessions only: it refuses online sessions and anything with anti-cheat loaded.");
            var steps = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4), Foreground = BodyTextB,
                Text = "Press Set point where you want to start, then Reset to jump back. The first time for each EVO version GhostCoach spends up to a minute finding where EVO keeps the car. " +
                       "A point lasts until EVO is restarted or the session changes." };
            Body(c).Children.Add(steps);
            var r2 = Row();
            r2.Children.Add(Btn("Set point", EvoSetPoint));
            r2.Children.Add(Btn("Reset", EvoDoReset));
            r2.Children.Add(Btn("Repair damage", EvoRepair));
            Body(c).Children.Add(r2);
            Body(c).Children.Add(Toggle("Keep speed", "Put the car back moving at the speed and direction it had when you set the point, in the gear and at the revs it had. Without this it comes back standing still, in neutral.",
                cfg.EvoKeepSpeed, v => { cfg.EvoKeepSpeed = v; cfg.Save(); }));
            Body(c).Children.Add(Toggle("Repair damage on reset", "Clear the body and suspension damage as you jump back. Only written where it exactly matches the damage EVO reports for your car.",
                cfg.EvoRepairDamage, v => { cfg.EvoRepairDamage = v; cfg.Save(); }));
            _evoStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8), Foreground = DimB, Text = EvoStatusText() };
            Body(c).Children.Add(_evoStatus);
            AddResetFeedbackRows(Body(c));
            Body(c).Children.Add(KeyRow("Set point key", () => cfg.EvoSetKey, v => { cfg.EvoSetKey = v; cfg.Save(); if (_evoKeysOn) EvoKeys(true); }));
            Body(c).Children.Add(KeyRow("Reset key", () => cfg.EvoResetKey, v => { cfg.EvoResetKey = v; cfg.Save(); if (_evoKeysOn) EvoKeys(true); }));
            Body(c).Children.Add(KeyRow("Repair damage key", () => cfg.EvoRepairKey, v => { cfg.EvoRepairKey = v; cfg.Save(); if (_evoKeysOn) EvoKeys(true); }));
            Body(c).Children.Add(WheelRow("Set point wheel", () => cfg.EvoSetButton, v => { cfg.EvoSetButton = v; cfg.Save(); }));
            Body(c).Children.Add(WheelRow("Reset wheel", () => cfg.EvoResetButton, v => { cfg.EvoResetButton = v; cfg.Save(); }));
            Body(c).Children.Add(WheelRow("Repair damage wheel", () => cfg.EvoRepairButton, v => { cfg.EvoRepairButton = v; cfg.Save(); }));
            Body(c).Children.Add(new TextBlock { Foreground = DimB, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0),
                Text = "Experimental, made without EVO's makers. Before writing, GhostCoach checks every part is still the same object; if anything changed it refuses. " +
                       "Tyres and gear are only written when they still match what EVO's telemetry shows for your car. " +
                       "Repair damage fixes the body and suspension where the car is, without a reset point. Fuel isn't put back, and the lap after a reset may be timed oddly. The keys only work while EVO runs." });
            return c;
        }
    }
}
