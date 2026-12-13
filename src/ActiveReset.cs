// Active reset (like iRacing's): save a point on track, then jump back to it with the same speed, heading and gear,
// to practise one corner or sector over and over.
//  * Assetto Corsa (single player, Custom Shaders Patch): GhostCoach installs a small CSP Lua app, "GhostCoach Active
//    Reset", into assettocorsa\apps\lua. The app saves and restores the car with CSP's physics API, and its two
//    buttons are assigned in the app window with CSP's own binder ("Click to assign"), which takes wheel buttons.
//    GhostCoach itself never writes to the game: shared memory is read only.
//  * LMU and AC EVO: neither game offers a way for a telemetry reader to move the car. In LMU the separate app Sector
//    (github.com/sector-lmu/Sector) does it by hooking into the game's memory, offline without Easy Anti-Cheat and only
//    on the LMU build it supports; GhostCoach points to it instead of doing that itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GhostCoach
{
    public static class ActiveReset
    {
        public const string AppFolder = "GhostCoachReset";
        public const int Version = 2;

        /// Assetto Corsa's install folder (Steam library), or null.
        public static string AcDir()
        {
            foreach (var lib in SteamLibraries())
            {
                string p = Path.Combine(lib, "steamapps", "common", "assettocorsa");
                if (File.Exists(Path.Combine(p, "acs.exe")) || Directory.Exists(Path.Combine(p, "content"))) return p;
            }
            return null;
        }

        public static IEnumerable<string> SteamLibraries()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new List<string>();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (k != null && k.GetValue("SteamPath") is string) roots.Add(((string)k.GetValue("SteamPath")).Replace('/', '\\'));
            }
            catch { }
            roots.Add(@"C:\Program Files (x86)\Steam");
            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                if (seen.Add(r)) yield return r;
                string vdf = Path.Combine(r, "steamapps", "libraryfolders.vdf");
                string text = null;
                try { if (File.Exists(vdf)) text = File.ReadAllText(vdf); } catch { }
                if (text == null) continue;
                foreach (Match m in Regex.Matches(text, "\"path\"\\s*\"([^\"]+)\""))
                {
                    string p = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(p) && seen.Add(p)) yield return p;
                }
            }
        }

        public static bool CspInstalled(string acDir) { return acDir != null && Directory.Exists(Path.Combine(acDir, "extension", "internal", "lua-sdk")); }

        public static string AppDir(string acDir) { return Path.Combine(acDir, "apps", "lua", AppFolder); }

        /// Installed version of the app (0 = not installed).
        public static int InstalledVersion(string acDir)
        {
            try
            {
                var m = Path.Combine(AppDir(acDir), "manifest.ini");
                if (!File.Exists(m)) return 0;
                var v = Regex.Match(File.ReadAllText(m), @"VERSION\s*=\s*(\d+)");
                return v.Success ? int.Parse(v.Groups[1].Value) : 1;
            }
            catch { return 0; }
        }

        public static void Install(string acDir)
        {
            string d = AppDir(acDir);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "manifest.ini"), Manifest.Replace("{V}", Version.ToString()));
            File.WriteAllText(Path.Combine(d, AppFolder + ".lua"), Lua);
        }

        public static void Uninstall(string acDir)
        {
            string d = AppDir(acDir);
            if (Directory.Exists(d)) Directory.Delete(d, true);
        }

        const string Manifest =
@"[ABOUT]
NAME = GhostCoach Active Reset
AUTHOR = GhostCoach
VERSION = {V}
DESCRIPTION = Save a point on track and jump back to it (single player). Assign the two buttons in this window.

[CORE]
LAZY = NONE

[WINDOW_...]
ID = main
NAME = GhostCoach Active Reset
FUNCTION_MAIN = windowMain
SIZE = 330, 250
MIN_SIZE = 280, 200
";

        const string Lua =
@"-- GhostCoach Active Reset: save the car's position, heading, speed and gear; jump back to it.
-- Single player only (CSP's physics API is not available online). Installed by GhostCoach.
local saveBtn = ac.ControlButton('GhostCoach/Active reset - set point')
local resetBtn = ac.ControlButton('GhostCoach/Active reset - reset')
local point = nil
local status = 'No reset point yet'

local function canMoveCar()
  local sim = ac.getSim()
  if sim.isOnlineRace then return false, 'Not available online' end
  if sim.isReplayActive then return false, 'Not in replays' end
  if not physics.allowed() then return false, 'This session does not allow it' end
  return true, nil
end

local function setPoint()
  local car = ac.getCar(0)
  if car == nil then return end
  point = {
    pos = car.position:clone(),
    look = car.look:clone(),
    vel = car.velocity:clone(),
    gear = car.gear,
    kmh = car.speedKmh
  }
  status = string.format('Point set at %.0f km/h, gear %d', point.kmh, point.gear)
  ac.setMessage('Active reset', 'Reset point set', nil, 2)
end

local function doReset()
  if point == nil then ac.setMessage('Active reset', 'Set a reset point first', nil, 2) return end
  local ok, why = canMoveCar()
  if not ok then ac.setMessage('Active reset', why, nil, 3) status = why return end
  -- setCarPosition takes the direction reversed (AC cars face -Z internally); CSP's own apps pass -look too.
  physics.setCarPosition(0, point.pos, -point.look)
  physics.setCarVelocity(0, point.vel)
  if point.gear ~= nil and point.gear > 0 then physics.engageGear(0, point.gear) end
  status = string.format('Reset to %.0f km/h, gear %d', point.kmh, point.gear)
end

function script.update(dt)
  local sim = ac.getSim()
  if sim.isInMainMenu then return end
  if saveBtn:pressed() then setPoint() end
  if resetBtn:pressed() then doReset() end
end

function script.windowMain(dt)
  ui.text('Set reset point:')
  saveBtn:control(vec2(0, 0))
  ui.text('Reset to point:')
  resetBtn:control(vec2(0, 0))
  ui.separator()
  if ui.button('Set point now') then setPoint() end
  ui.sameLine()
  if ui.button('Reset now') then doReset() end
  ui.text(status)
  local ok, why = canMoveCar()
  if not ok then ui.textColored(why, rgbm(1, 0.6, 0.2, 1)) end
  ui.textColored('Resetting invalidates the lap.', rgbm(0.6, 0.6, 0.6, 1))
end
";
    }
}
