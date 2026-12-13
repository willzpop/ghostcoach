// Driving reminders shown on the coach overlay (and spoken if voice is on):
//  * pit limiter: off while on pit road, or not yet on when approaching the pit entry
//  * pit entry: when you need to pit this lap, a countdown to your pit entry point (learned from your own pit stops)
//  * ABS / TC: warns if traction control is switched off, or ABS/TC is turned to 0 after being on
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace GhostCoach
{
    public class Reminder
    {
        public string Key, Text;
        public int Level;    // 0 info, 1 warning, 2 urgent
    }

    public class Reminders
    {
        readonly Config _cfg;
        public List<Reminder> Active = new List<Reminder>();
        public event Action<string> Speak = delegate { };
        readonly HashSet<string> _spoken = new HashSet<string>();

        string _track = "";
        double _pitEntryPct = double.NaN;
        int _prevSurface = -1;
        double _absBase = double.NaN, _tcBase = double.NaN;

        public Reminders(Config cfg) { _cfg = cfg; }

        public Action<string> Log = delegate { };
        bool _loggedAids;
        static string Fmt(double v) { return double.IsNaN(v) ? "n/a" : v.ToString("0.##", CultureInfo.InvariantCulture); }

        public double PitEntryPct { get { return _pitEntryPct; } }

        bool _prevOnPit, _limiterSeenThisVisit;
        double _exitPct = double.NaN;

        /// "Approaching the pits" is also reported on the pit exit / blend line (iRacing) and can stay set after a stop (LMU's
        /// pit state). So: never within 1 km after leaving the pit lane, and, once the pit entry is known, only in the
        /// last 800 m before it.
        bool NotJustExited(double pct, double L)
        {
            if (double.IsNaN(_exitPct)) return true;
            double since = pct - _exitPct; if (since < 0) since += 1;
            return since * L >= Math.Min(1000, 0.5 * L);
        }

        bool ApproachingEntry(double pct, double L)
        {
            if (!NotJustExited(pct, L)) return false;
            if (!double.IsNaN(_pitEntryPct))
            {
                double to = _pitEntryPct - pct; if (to < 0) to += 1;
                if (to * L > 800 && (1 - to) * L > 50) return false;
            }
            return true;
        }

        static string PitFile(string trackDir)
        {
            string safe = trackDir;
            foreach (var c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            return Path.Combine(Controller.DataRoot, "tracks", safe, "pit_entry.json");
        }

        void LoadTrack(SessionContext ctx)
        {
            _track = ctx.TrackKey;
            _pitEntryPct = double.NaN;
            _exitPct = double.NaN; _prevOnPit = false;
            _absBase = _tcBase = double.NaN;
            _loggedAids = false;
            try
            {
                string f = PitFile(ctx.TrackKey);
                if (File.Exists(f)) _pitEntryPct = new JavaScriptSerializer().Deserialize<Dictionary<string, double>>(File.ReadAllText(f))["pct"];
            }
            catch { }
        }

        void SavePitEntry(SessionContext ctx, double pct)
        {
            _pitEntryPct = double.IsNaN(_pitEntryPct) ? pct : 0.7 * _pitEntryPct + 0.3 * pct;   // average over your stops
            try
            {
                string f = PitFile(ctx.TrackKey);
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                File.WriteAllText(f, new JavaScriptSerializer().Serialize(new Dictionary<string, double> { { "pct", _pitEntryPct } }));
            }
            catch { }
        }

        /// on(feature) = whether that reminder runs in the current session type (Sessions page).
        public void Process(Frame f, SessionContext ctx, FuelState fuel, Func<string, bool> on)
        {
            bool limiterOn = _cfg.RemindLimiter && on("RemindLimiter"), pitOn = _cfg.RemindPitEntry && on("RemindPitEntry"), aidsOn = _cfg.RemindAids && on("RemindAids");
            if (ctx != null && !Sims.HasAidLevels(ctx.Sim)) aidsOn = false;     // AC reports no usable ABS / TC levels
            bool enabled = limiterOn || pitOn || aidsOn;
            var list = new List<Reminder>();
            if (!enabled || ctx == null || !f.Connected || !f.OnTrack) { Active = list; _prevSurface = -1; return; }
            if (ctx.TrackKey != _track) LoadTrack(ctx);
            double L = ctx.TrackLengthM > 0 ? ctx.TrackLengthM : 4000;

            // learn the pit entry: the point where you leave the racing surface towards the pits
            // (not the "approaching pits" flag that some sims leave set on the pit exit, which would teach a wrong entry point)
            // (only on the transition: in AC the pit lane itself reads as racing surface, which used to re-learn it all along the lane)
            if (_prevSurface == 3 && !_prevOnPit && (f.OnPitRoad || (f.Surface == 2 && NotJustExited(f.Pct, L)))) SavePitEntry(ctx, f.Pct);
            _prevSurface = f.Surface;

            // pit visits: was the limiter on during this visit, and where did you leave the pit lane
            if (f.OnPitRoad)
            {
                if (!_prevOnPit) _limiterSeenThisVisit = false;
                if (f.PitLimiter) _limiterSeenThisVisit = true;
            }
            else if (_prevOnPit) _exitPct = f.Pct;
            _prevOnPit = f.OnPitRoad;

            // ---- pit limiter ----
            if (limiterOn)
            {
                double lim = double.IsNaN(ctx.PitLimitKph) ? 60 : ctx.PitLimitKph;
                // switched off after having it on during this visit = you're at the pit exit line on purpose
                // (several sims still report "pit lane" past the end of the speed limit zone)
                if (f.OnPitRoad && !f.PitLimiter && f.Speed * 3.6 > lim * 0.7 && !_limiterSeenThisVisit)
                    list.Add(new Reminder { Key = "limiter", Level = 2, Text = "PIT LIMITER OFF" });
                else if (f.Surface == 2 && !f.OnPitRoad && !f.PitLimiter && ApproachingEntry(f.Pct, L))
                    list.Add(new Reminder { Key = "limiter-soon", Level = 1, Text = "Pit limiter on before the pit lane (" + lim.ToString("0") + " km/h)" });
            }

            // ---- pit entry countdown when you need to pit ----
            if (pitOn && fuel != null && fuel.MustPitThisLap && !f.OnPitRoad)
            {
                if (!double.IsNaN(_pitEntryPct))
                {
                    double d = _pitEntryPct - f.Pct; if (d < 0) d += 1;
                    double m = d * L;
                    if (m < 700) list.Add(new Reminder { Key = "pit-entry", Level = m < 150 ? 2 : 1, Text = "PIT ENTRY in " + m.ToString("0") + " m" });
                    else list.Add(new Reminder { Key = "pit-lap", Level = 1, Text = "Box this lap" });
                }
                else list.Add(new Reminder { Key = "pit-lap", Level = 1, Text = "Box this lap (pit entry not learned yet)" });
            }

            // ---- ABS / TC ----
            if (aidsOn && !f.OnPitRoad)
            {
                if (!double.IsNaN(f.AbsSetting) && f.AbsSetting > 0) _absBase = f.AbsSetting;
                if (!double.IsNaN(f.TcSetting) && f.TcSetting > 0) _tcBase = f.TcSetting;
                // note: iRacing's "dcTractionControlToggle" isn't an on/off state on many cars (it reads 0 with TC on),
                // so only a level change to 0 after using a higher level counts as "off"
                if (!_loggedAids && (!double.IsNaN(f.AbsSetting) || !double.IsNaN(f.TcSetting)))
                {
                    _loggedAids = true;
                    Log("Driver aids reported by " + ctx.SimName + ": ABS " + Fmt(f.AbsSetting) + ", TC " + Fmt(f.TcSetting) + ", TC switch " + Fmt(f.TcToggle));
                }
                if (!double.IsNaN(f.AbsSetting) && f.AbsSetting == 0 && !double.IsNaN(_absBase))
                    list.Add(new Reminder { Key = "abs-off", Level = 1, Text = "ABS turned to 0 (was " + _absBase.ToString("0") + ")" });
                if (!double.IsNaN(f.TcSetting) && f.TcSetting == 0 && !double.IsNaN(_tcBase))
                    list.Add(new Reminder { Key = "tc0", Level = 1, Text = "TC turned to 0 (was " + _tcBase.ToString("0") + ")" });
            }

            // speak each new warning once while it lasts
            var keys = new HashSet<string>();
            foreach (var r in list)
            {
                keys.Add(r.Key);
                if (r.Level >= 1 && !_spoken.Contains(r.Key))
                {
                    _spoken.Add(r.Key);
                    Speak(r.Key == "limiter" ? "Pit limiter" : r.Key == "pit-entry" ? "Pit entry coming up" : r.Key == "pit-lap" ? "Box this lap" : r.Text);
                }
            }
            _spoken.RemoveWhere(k => !keys.Contains(k));
            Active = list;
        }
    }
}
