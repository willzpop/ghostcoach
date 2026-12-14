// Settings for the relative, standings and weather overlays, after iR Dashies' widget settings (Display, Options, Header,
// Footer, Styling, Visibility; MIT, Copyright (c) 2024 Tarik Alani, https://github.com/tariknz/irdashies). Kept per game
// like GhostCoach's other overlays (Config.Timing is in Config.PerGame).
using System;
using System.Collections.Generic;
using System.Linq;

namespace GhostCoach
{
    /// One column or header item: its id and whether it's shown. The list order is the display order.
    public class TimingItem
    {
        public string Id = "";
        public bool On;
        public TimingItem() { }
        public TimingItem(string id, bool on) { Id = id; On = on; }
    }

    /// What a column or item is, for the settings page.
    public class TimingDef
    {
        public string Id, Label, Note;
        public double Width;
        public bool On;
        public TimingDef(string id, string label, double width, bool on, string note) { Id = id; Label = label; Width = width; On = on; Note = note; }
    }

    public class TimingWidget
    {
        public string Kind = "relative";            // relative / standings / weather
        public bool On = true;
        public double Left = 80, Top = 80, Scale = 1.0, Opacity = 88;     // background opacity, %
        public List<TimingItem> Columns = new List<TimingItem>(), Header = new List<TimingItem>(), Footer = new List<TimingItem>();
        public bool ShowHeader = true, ShowFooter = true;

        // display
        public string NameFormat = "full";          // full / middleinitial / firstlast / initiallast / lastinitial / last
        public string NameSub = "none";             // a second line under the name: none / team / car
        public bool StripNumbers;                   // "Max Verstappen1" -> "Max Verstappen"
        public bool HideSingleMake = true;          // no manufacturer column when every car is the same make
        public int GapDecimals = 1, LapDecimals = 3;
        public string GapRef = "class";             // standings gap: class / overall leader
        public string TimeMode = "remaining";       // header session time: remaining / elapsed

        // options
        public int CarsEachSide = 5;                // relative
        public int AroundPlayer = 5, TopInClass = 3, MinInClass = 10, OtherClasses = 3;   // standings
        public string ClassOrder = "position";      // position (fastest class first) / player (yours first)
        public bool LivePositions = true;           // race order from track position, not only at the line
        public bool TopDivider = true;
        public string TempUnit = "C";               // weather and header temperatures: C / F
        public bool Horizontal;                     // weather layout

        // visibility
        public bool InRace = true, InQualify = true, InPractice = true, InTest = true, OnTrackOnly = true;
        public List<string> HiddenIn = new List<string>();     // games it never shows in

        /// Bumped by every change in the settings page: the overlay redraws.
        [System.Web.Script.Serialization.ScriptIgnore] public int Version;

        // ---------------- the catalogue ----------------

        public static readonly TimingDef[] RelativeColumns =
        {
            new TimingDef("pos", "Position", 34, true, "Place in class"),
            new TimingDef("num", "Car number", 50, true, "In the class colour"),
            new TimingDef("flag", "Country", 30, false, "iRacing (flair)"),
            new TimingDef("name", "Driver name", 200, true, null),
            new TimingDef("team", "Team name", 150, false, null),
            new TimingDef("pit", "Pit status", 38, true, "PIT while in the pit lane"),
            new TimingDef("brand", "Car manufacturer", 26, true, "Logos from your LMU install where it has the make"),
            new TimingDef("ai", "AI badge", 30, true, "LMU and iRacing AI races"),
            new TimingDef("rating", "Rating", 92, true, "iRacing licence and iRating"),
            new TimingDef("gap", "Relative gap", 62, true, "Seconds on the road, + = ahead"),
            new TimingDef("best", "Best time", 76, true, null),
            new TimingDef("last", "Last time", 76, true, null),
            new TimingDef("delta", "Lap delta", 58, false, "Their last lap against yours"),
            new TimingDef("avg", "Average lap", 76, false, "Since GhostCoach saw the session start"),
            new TimingDef("laps", "Lap count", 40, false, null),
            new TimingDef("tyre", "Tyre compound", 24, false, "iRacing and LMU; AMS2 only yours"),
            new TimingDef("limits", "Track limits", 46, false, "LMU points"),
            new TimingDef("energy", "LMU virtual energy / fuel", 70, true, "LMU only: virtual energy, or fuel for cars without it")
        };

        public static readonly TimingDef[] StandingsColumns =
        {
            new TimingDef("pos", "Position", 34, true, "Place in class"),
            new TimingDef("num", "Car number", 50, true, "In the class colour"),
            new TimingDef("flag", "Country", 30, false, "iRacing (flair)"),
            new TimingDef("name", "Driver name", 230, true, null),
            new TimingDef("team", "Team name", 160, false, null),
            new TimingDef("pit", "Pit status", 38, true, "PIT while in the pit lane"),
            new TimingDef("brand", "Car manufacturer", 26, true, "Logos from your LMU install where it has the make"),
            new TimingDef("ai", "AI badge", 30, true, "LMU and iRacing AI races"),
            new TimingDef("rating", "Rating", 92, true, "iRacing licence and iRating"),
            new TimingDef("gap", "Gap", 62, true, "To the leader; best-lap gap outside races"),
            new TimingDef("int", "Interval", 56, true, "To the car ahead"),
            new TimingDef("best", "Best time", 76, true, "Fastest in class in purple"),
            new TimingDef("last", "Last time", 76, true, null),
            new TimingDef("delta", "Lap delta", 58, false, "Their last lap against yours"),
            new TimingDef("avg", "Average lap", 76, false, "Since GhostCoach saw the session start"),
            new TimingDef("laps", "Lap count", 40, false, null),
            new TimingDef("tyre", "Tyre compound", 24, true, "iRacing and LMU; AMS2 only yours"),
            new TimingDef("limits", "Track limits", 46, false, "LMU points"),
            new TimingDef("energy", "LMU virtual energy / fuel", 70, true, "LMU only: virtual energy, or fuel for cars without it")
        };

        public static readonly TimingDef[] WeatherItems =
        {
            new TimingDef("track", "Track temperature", 0, true, null),
            new TimingDef("air", "Air temperature", 0, true, null),
            new TimingDef("wind", "Wind", 0, true, "iRacing, LMU, AMS2"),
            new TimingDef("humidity", "Humidity", 0, true, "iRacing"),
            new TimingDef("rain", "Precipitation", 0, true, null),
            new TimingDef("wetness", "Track wetness", 0, true, "iRacing and LMU"),
            new TimingDef("rubber", "Track state (rubber)", 0, true, "iRacing and LMU, as a percentage"),
            new TimingDef("tyre", "Your tyres", 0, true, null)
        };

        public static readonly TimingDef[] BarItems =
        {
            new TimingDef("session", "Session name", 0, true, null),
            new TimingDef("time", "Session time", 0, true, "Remaining or elapsed (Display)"),
            new TimingDef("laps", "Session laps", 0, true, "Your lap, and the laps the session will run"),
            new TimingDef("incidents", "Incident count", 0, true, "LMU: track-limits points"),
            new TimingDef("bb", "Brake bias", 0, true, null),
            new TimingDef("local", "Local time", 0, false, "Your PC's clock"),
            new TimingDef("clock", "Session clock time", 0, false, "Time of day in the game"),
            new TimingDef("wetness", "Track wetness", 0, false, null),
            new TimingDef("rubber", "Track state (rubber)", 0, false, "Percentage of rubber laid down"),
            new TimingDef("rain", "Precipitation", 0, false, null),
            new TimingDef("humidity", "Humidity", 0, false, null),
            new TimingDef("air", "Air temperature", 0, false, null),
            new TimingDef("track", "Track temperature", 0, false, null),
            new TimingDef("wind", "Wind", 0, false, null),
            new TimingDef("trackname", "Track name", 0, false, null),
            new TimingDef("fuel", "Fuel level", 0, false, null),
            new TimingDef("last", "Last lap", 0, false, "Yours"),
            new TimingDef("best", "Best lap", 0, false, "Yours"),
            new TimingDef("position", "Position", 0, false, "Yours, overall"),
            new TimingDef("classpos", "Class position", 0, false, "Yours")
        };

        public TimingDef[] ColumnDefs
        {
            get { return Kind == "standings" ? StandingsColumns : Kind == "weather" ? WeatherItems : RelativeColumns; }
        }

        public static TimingDef Def(TimingDef[] defs, string id) { return defs.FirstOrDefault(d => d.Id == id); }

        // ---------------- defaults and repair ----------------

        public static TimingWidget Relative()
        {
            var w = new TimingWidget { Kind = "relative", Left = 2560, Top = 5 };
            w.Header = Bar(new[] { "session", "time", "laps", "incidents", "bb" });
            w.Footer = Bar(new[] { "clock", "wetness", "rubber", "air", "track" });
            w.Repair();
            return w;
        }

        public static TimingWidget Standings()
        {
            var w = new TimingWidget { Kind = "standings", Left = -792, Top = -1, NameSub = "team" };
            w.Header = Bar(new[] { "session", "laps", "incidents" });
            w.Footer = Bar(new[] { "time", "clock", "wetness", "rubber", "air", "track" });
            w.Repair();
            return w;
        }

        public static TimingWidget Weather()
        {
            var w = new TimingWidget { Kind = "weather", Left = 8, Top = 443, Opacity = 25, ShowHeader = false, ShowFooter = false };
            w.Repair();
            return w;
        }

        static List<TimingItem> Bar(string[] on)
        {
            var l = on.Select(id => new TimingItem(id, true)).ToList();
            foreach (var d in BarItems) if (!on.Contains(d.Id)) l.Add(new TimingItem(d.Id, false));
            return l;
        }

        /// Puts back anything a saved list is missing (a newer version's columns, switched off at the end) and drops
        /// what this version doesn't know; keeps the numbers in range.
        public void Repair()
        {
            if (Kind != "standings" && Kind != "weather") Kind = "relative";
            Columns = Fix(Columns, ColumnDefs);
            Header = Fix(Header, BarItems);
            Footer = Fix(Footer, BarItems);
            if (HiddenIn == null) HiddenIn = new List<string>();
            if (!(Scale >= 0.4 && Scale <= 3)) Scale = 1;
            if (!(Opacity >= 0 && Opacity <= 100)) Opacity = 88;
            if (double.IsNaN(Left) || double.IsInfinity(Left)) Left = 80;
            if (double.IsNaN(Top) || double.IsInfinity(Top)) Top = 80;
            CarsEachSide = Math.Max(1, Math.Min(15, CarsEachSide));
            AroundPlayer = Math.Max(0, Math.Min(30, AroundPlayer));
            TopInClass = Math.Max(0, Math.Min(30, TopInClass));
            MinInClass = Math.Max(1, Math.Min(64, MinInClass));
            OtherClasses = Math.Max(0, Math.Min(30, OtherClasses));
            GapDecimals = Math.Max(0, Math.Min(3, GapDecimals));
            LapDecimals = Math.Max(1, Math.Min(3, LapDecimals));
        }

        static List<TimingItem> Fix(List<TimingItem> have, TimingDef[] defs)
        {
            var res = new List<TimingItem>();
            if (have != null)
                foreach (var it in have)
                    if (it != null && defs.Any(d => d.Id == it.Id) && !res.Any(r => r.Id == it.Id)) res.Add(new TimingItem(it.Id, it.On));
            if (res.Count == 0) return defs.Select(d => new TimingItem(d.Id, d.On)).ToList();
            foreach (var d in defs) if (!res.Any(r => r.Id == d.Id)) res.Add(new TimingItem(d.Id, false));
            return res;
        }

        /// The columns in the default order and state.
        public void ResetColumns() { Columns = ColumnDefs.Select(d => new TimingItem(d.Id, d.On)).ToList(); }

        public bool ColumnOn(string id) { var c = Columns.FirstOrDefault(x => x.Id == id); return c != null && c.On; }

        /// Shown in this game and this kind of session (Test / Practice / Qualify / Race).
        public bool ShowsIn(string sim, string kind)
        {
            if (!On || (HiddenIn != null && HiddenIn.Contains(sim))) return false;
            switch (kind)
            {
                case "Race": return InRace;
                case "Qualify": return InQualify;
                case "Test": return InTest;
                default: return InPractice;
            }
        }
    }

    /// The three overlays' settings for one game.
    public class TimingWidgets
    {
        public TimingWidget Relative = TimingWidget.Relative(), Standings = TimingWidget.Standings(), Weather = TimingWidget.Weather();

        public void Repair()
        {
            if (Relative == null) Relative = TimingWidget.Relative();
            if (Standings == null) Standings = TimingWidget.Standings();
            if (Weather == null) Weather = TimingWidget.Weather();
            Relative.Kind = "relative"; Standings.Kind = "standings"; Weather.Kind = "weather";
            Relative.Repair(); Standings.Repair(); Weather.Repair();
        }
    }
}
