// Parses the bits of iRacing's session-info YAML we need, plus live track conditions.
using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GhostCoach
{
    public class Conditions
    {
        public double TrackTempC = double.NaN;
        public double AirTempC = double.NaN;
        public int WetnessPct;          // 0 dry .. 100 fully wet (Garage 61 scale)
        public int UsagePct = 50;       // 0 clean .. 100 rubbered in
        public int Clouds = 1;          // 1 clear .. 4 overcast (Garage 61 scale)
        public double WindVel;
        public double Precipitation;

        public bool IsWet { get { return WetnessPct >= 25; } }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "track {0:0.#}°C, air {1:0.#}°C, {2}, rubber {3}%",
                TrackTempC, AirTempC, WetnessPct == 0 ? "dry" : ("wet " + WetnessPct + "%"), UsagePct);
        }

        // iRacing irsdk_TrackWetness enum -> approximate percentage.
        public static int WetnessFromIRacing(int v)
        {
            switch (v)
            {
                case 2: return 10;   // mostly dry
                case 3: return 25;   // very lightly wet
                case 4: return 40;   // lightly wet
                case 5: return 60;   // moderately wet
                case 6: return 80;   // very wet
                case 7: return 100;  // extremely wet
                default: return 0;   // unknown / dry
            }
        }

        public static int UsageFromRubberState(string s)
        {
            if (string.IsNullOrEmpty(s)) return 50;
            s = s.ToLowerInvariant();
            if (s.Contains("clean")) return 0;
            if (s.Contains("moderately low")) return 30;
            if (s.Contains("moderately high")) return 70;
            if (s.Contains("low")) return 15;
            if (s.Contains("high")) return 90;
            if (s.Contains("moderate")) return 50;
            return 50; // "carry over" / unknown
        }
    }

    public class SessionContext
    {
        public int TrackId;
        public string TrackDir = "";        // folder name under lapfiles, e.g. "silverstone 2019 gp"
        public string TrackDisplay = "";
        public string TrackConfig = "";
        public double TrackLengthM;
        public int CarId;
        public string CarPath = "";
        public string CarName = "";
        public int UserId;
        public string UserName = "";
        public string EventType = "";
        public string SessionType = "";
        public string RubberState = "";
        public int SessionNum;
        public Conditions StaticConditions = new Conditions();
        public double PitLimitKph = double.NaN;
        public double FuelMaxL = double.NaN;        // usable tank size
        public double[] SectorStarts;               // iRacing: where sectors 2, 3... start (SplitTimeInfo); null otherwise

        public bool IsTestDrive
        {
            get { return EventType == "Test" || SessionType == "Offline Testing"; }
        }

        /// "Test", "Practice", "Qualify" or "Race": used for the per-session feature settings.
        public string Kind
        {
            get
            {
                var s = (SessionType ?? "").ToLowerInvariant();
                if (IsTestDrive) return "Test";
                if (s.Contains("qualif") || s.Contains("time trial")) return "Qualify";
                if (s.Contains("race")) return "Race";
                return "Practice";
            }
        }

        /// Which sim this session comes from: "iracing", "lmu" or "ac" (see Sims).
        public string Sim = Sims.IRacing;
        public bool IsIRacing { get { return string.IsNullOrEmpty(Sim) || Sim == Sims.IRacing; } }
        /// Nürburgring layouts in AC / AC EVO (tourist / Bridge-to-Gantry and others) start from the pits: the lap counts
        /// from when the game starts timing and ends when it stops, using the game's own lap timer instead of the line.
        public bool TimedByGame
        {
            get
            {
                if (IsIRacing) return false;
                string t = ((TrackDir ?? "") + " " + (TrackDisplay ?? "") + " " + (TrackConfig ?? "")).ToLowerInvariant();
                return t.Contains("nurburg") || t.Contains("nürburg") || t.Contains("nordschleife") || t.Contains("tourist");
            }
        }
        public string SimName { get { return Sims.Name(Sim); } }

        /// Unique key for history/reference storage (iRacing keys are unchanged; other sims get a prefix).
        public string Key { get { return (IsIRacing ? "" : Sim + ":") + CarPath + "@" + TrackDir; } }

        /// Per car/track folder under root\kind ("history", "reference"). iRacing keeps the original
        /// root\kind\car\track layout; other sims live in root\kind\sim-xx\car\track.
        public string ComboDir(string root, string kind)
        {
            string p = System.IO.Path.Combine(root, kind);
            if (!IsIRacing) p = System.IO.Path.Combine(p, Sims.Folder(Sim));
            return System.IO.Path.Combine(p, Sims.SafeName(CarPath), Sims.SafeName(TrackDir));
        }

        /// Per track folder key (pit entry, corner names): iRacing track folder as before, others prefixed.
        public string TrackKey { get { return IsIRacing ? TrackDir : Sims.Folder(Sim) + "-" + TrackDir; } }

        public string Describe()
        {
            return CarName + " @ " + TrackDisplay + (string.IsNullOrEmpty(TrackConfig) ? "" : " - " + TrackConfig);
        }

        static string Field(string yaml, string key)
        {
            var m = Regex.Match(yaml, @"^\s*" + Regex.Escape(key) + @":\s*(.*?)\s*$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value.Trim('"') : "";
        }

        static double Num(string s)
        {
            var m = Regex.Match(s ?? "", @"-?\d+(\.\d+)?");
            double d;
            if (m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            return double.NaN;
        }

        public static SessionContext Parse(string yaml, int sessionNum)
        {
            var c = new SessionContext();
            if (string.IsNullOrEmpty(yaml)) return c;
            c.TrackId = (int)Num(Field(yaml, "TrackID"));
            c.TrackDir = Field(yaml, "TrackName");
            c.TrackDisplay = Field(yaml, "TrackDisplayName");
            c.TrackConfig = Field(yaml, "TrackConfigName");
            double km = Num(Field(yaml, "TrackLength"));
            c.TrackLengthM = double.IsNaN(km) ? 0 : km * 1000.0;
            c.EventType = Field(yaml, "EventType");
            string sim = Field(yaml, "Sim");      // only written by the LMU / AC adapters
            c.Sim = sim.Length > 0 ? sim : Sims.IRacing;
            if (c.IsIRacing) c.SectorStarts = IRacingSectors.Parse(yaml);
            c.UserId = (int)Num(Field(yaml, "DriverUserID"));
            c.SessionNum = sessionNum;

            c.StaticConditions.TrackTempC = Num(Field(yaml, "TrackSurfaceTemp"));
            c.StaticConditions.AirTempC = Num(Field(yaml, "TrackAirTemp"));
            c.StaticConditions.WindVel = Num(Field(yaml, "TrackWindVel"));
            c.PitLimitKph = Num(Field(yaml, "TrackPitSpeedLimit"));
            double fmax = Num(Field(yaml, "DriverCarFuelMaxLtr")), fpct = Num(Field(yaml, "DriverCarMaxFuelPct"));
            c.FuelMaxL = double.IsNaN(fmax) ? double.NaN : fmax * (double.IsNaN(fpct) || fpct <= 0 ? 1 : fpct);

            // session block
            var sm = Regex.Match(yaml, @"-\s*SessionNum:\s*" + sessionNum + @"\s*$(.*?)(?=^\s*-\s*SessionNum:|^\S|\z)",
                RegexOptions.Multiline | RegexOptions.Singleline);
            if (sm.Success)
            {
                c.SessionType = Field(sm.Groups[1].Value, "SessionType");
                c.RubberState = Field(sm.Groups[1].Value, "SessionTrackRubberState");
            }
            c.StaticConditions.UsagePct = Conditions.UsageFromRubberState(c.RubberState);

            // player driver block
            int carIdx = (int)Num(Field(yaml, "DriverCarIdx"));
            int dpos = yaml.IndexOf("\nDrivers:", StringComparison.Ordinal);
            if (dpos < 0) dpos = yaml.IndexOf(" Drivers:", StringComparison.Ordinal);
            if (dpos >= 0)
            {
                var dm = Regex.Match(yaml.Substring(dpos), @"-\s*CarIdx:\s*" + carIdx + @"\s*$(.*?)(?=^\s*-\s*CarIdx:|^\S|\z)",
                    RegexOptions.Multiline | RegexOptions.Singleline);
                if (dm.Success)
                {
                    var b = dm.Groups[1].Value;
                    c.UserName = Field(b, "UserName");
                    c.CarPath = Field(b, "CarPath");
                    c.CarName = Field(b, "CarScreenName");
                    c.CarId = (int)Num(Field(b, "CarID"));
                }
            }
            return c;
        }
    }
}
