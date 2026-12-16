# GhostCoach

A sim racing coach and toolbox for **iRacing, Le Mans Ultimate, Assetto Corsa, Assetto Corsa EVO and Automobilista 2**.
It compares your driving with fast reference laps and coaches you live, and it also covers what you need around it:
lap delta and sector times (on your own sector lines if you like), fuel, tyres, setups, reminders, telemetry analysis, active reset and damage repair,
LMU practice session setup and Assetto Corsa mod backups.

![overlay](docs/overlay.png)

## Supported games

GhostCoach notices which game is running and switches to it. Each game keeps its own settings and overlay layout; the game picker at the top of the main window shows the settings of one game at a time. Next to the game buttons, each game has a master switch: switched off, GhostCoach leaves that game alone (no telemetry is read, so no overlays, coaching, sounds or reminders, and its reset keys stay free). All telemetry is read only (active reset and EVO damage repair are the exceptions, see below).

| | iRacing | LMU | AC | AC EVO | AMS2 |
|---|:-:|:-:|:-:|:-:|:-:|
| Live coaching, delta, overlays | ✓ | ✓ | ✓ | ✓ | ✓ |
| Garage 61 reference laps and ghosts | ✓ | | | | |
| Reference laps from other cars in the session | | ✓ | | | |
| Sector times (iRacing has its own) | | ✓ | ✓ | ✓ | ✓ |
| Your own sector lines | ✓ | ✓ | ✓ | ✓ | ✓ |
| Tyre temperatures and advice | | ✓ | ✓ | | ✓ |
| Setup advisor | ✓ | | | | |
| Setup builder (learns from your stints) | ✓ | ✓ | ✓ | ✓ | ✓ |
| Practice session setup | | ✓ | | | |
| Active reset | | ✓ | ✓ | ✓ | |
| Damage repair (body and suspension) | | | | ✓ | |
| Borderless window across all screens | | | | ✓ | |
| Mod / CSP / Content Manager backups | | | ✓ | | |

- **LMU:** turn on *Enable Plugins* (Settings, Gameplay) so its shared memory is available. GhostCoach can also import LMU's own telemetry recordings (`UserData\Telemetry\*.duckdb`, needs `duckdb.dll`).
- **AMS2:** set *Shared Memory* to *Project CARS 2* in Options, System.
- Run every game **borderless or windowed**: exclusive full screen hides overlays. VR isn't supported.

## Coaching against fast drivers (iRacing + Garage 61)

1. **Detects your session.** It reads the car, track, track and air temperature, wetness and rubber level.
2. **Builds a reference group from Garage 61.** It doesn't copy one alien's lap:
   - Searches Garage 61 laps for that car/track with telemetry, dry or wet to match your session.
   - Scores each lap by how close its conditions are to yours (track temp, air temp, wetness, rubber, age).
   - Picks up to **5 different drivers** who are faster than you but within reach: **0.3–3% quicker than your best**, widened to 5% if needed. Your best comes from GhostCoach history and your own Garage 61 laps.
   - If your pace is unknown, it uses the **10th–40th percentile** of the field, so the very fastest outliers are left out.
   - Combines them into a **consensus lap**: the median speed, brake and throttle at every point of the lap.
   - For each corner it learns the **fast-driver window**: the range of brake points, minimum speeds, apexes, turn-in and throttle points across the group.
3. **Installs a ghost.** It downloads the iRacing ghost file of the group member **closest to the median pace** into `Documents\iRacing\lapfiles\<track>\`, using the same naming as Garage 61's site. Optionally it also replaces your own `.olap`, after backing it up.
4. **Coaches you live** (see the overlays below) and **judges every corner** against the group's window. A corner is only flagged when you're **outside what the fast drivers do**.

Without a Garage 61 token it uses your own best lap as the reference, and you can load any telemetry CSV by hand. In the other games the reference is your own best lap, or (LMU) the fastest clean lap of another driver in your class.

## References

- **Reference page:** every lap you can compare against for this car and track, with driver, iRating, conditions, setup and date. Pick one or several.
- **Suggested reference:** GhostCoach recommends the laps that suit how you drive: closest to your racing line, brake points, gears and corner speeds, weighted by how consistent you are.
- **Matching conditions:** wet sessions use wet laps only and dry sessions dry laps only.
- **LMU field laps:** LMU shares every car's telemetry, so GhostCoach records the fastest clean lap of each driver in your class during the session and offers it as a reference.

## Overlays

All overlays are click-through and stay above the game. Which overlays run in which session types (practice, qualifying, race...) is set on the **Sessions** page.

| | |
|---|---|
| **Coach overlay**: one big instruction: `BRAKE 86 m` counting down to the group's brake point, then `THROTTLE 40 m` to where they're back on power. Your history tip sits under it. The pseudo driver shows the group's steering and pedals at this exact spot (shaded) under yours (solid). The previous corner's feedback is in small text at the bottom, and reminders and tyre tiles show here too. | ![coach](docs/coach_brake.png) |
| **Telemetry overlay**: delta; speed and inputs with the reference as a **shaded area** and you as a **thick line**; shaded group brake windows. | ![telemetry](docs/overlay.png) |

- **Lap delta**: just the time, like iRacing's own: `+0.24` in red, `-0.31` in green, near the middle of the screen. Against the reference, your optimal lap (all-time or this session's best sectors) or your best lap. A key or wheel button switches between them.
- **Sector times**: each sector's time and its delta to your best, coloured like iRacing's timing (purple = all-time best, green = session best, yellow = slower), plus your optimal lap. Kept per car and track, separately for wet and dry. iRacing's own sector lines are reused in the other games, so Spa has the same 4 sectors everywhere, unless you [set your own](#your-own-sector-lines).
- **Fuel overlay**: what to add at your stop (or how much is spare), fuel per lap, laps of fuel and laps to go.
- **Relative, standings and weather (every game)**: laid out and set up like [iR Dashies](https://github.com/tariknz/irdashies)' widgets, on their own **Overlays** page. The relative lists the cars just ahead and behind on the road with the gap in seconds; the standings list each class with gap, interval, best lap (fastest in purple), last lap and tyres; the weather panel shows temperatures, wind, humidity, rain, track wetness, the track's rubber as a percentage and your tyres. Each one has Display (size, columns in any order, name format, decimals), Options (cars each side, rows around you, other classes, live race positions, units, layout), Header and Footer (session, time, laps, incidents or LMU track-limits points, brake bias, clocks, weather, rubber, fuel, your laps and position), Styling (background opacity) and Visibility (race, qualifying, practice, testing, only on track). iRacing adds licence, iRating and country; LMU adds each car's virtual energy (or fuel) as a column you can switch off, track-limits points and AI badges; AMS2 has names, classes and laps. AC and AC EVO share only your own car's timing, so those show your row, the session and the weather. Car logos come from your own LMU install. Settings are kept per game, with a button to copy them to every game.

**Edit mode:** press **Ctrl+Shift+O** (works while the game has focus) or use the **Edit overlays** switch. Drag to move, drag a section's bottom edge to resize it, drag the right edge to change the width, then press Ctrl+Shift+O again. Layouts are saved per game.

## Your own sector lines

**Edit sector lines** (in the sector card on the **Laps** page) opens the track drawn from a recorded lap: one of yours, or a reference lap of any car there. Under it is a lap-distance bar, which works for laps without positions too.
- Click the track or the bar to add a sector line, drag a line to move it, right-click a line to remove it.
- Your lines are used before iRacing's or the game's own, in every game. iRacing shows its own sector times, so there they set the sectors for the delta to your optimal lap.
- Saved per game and track, in `Documents\GhostCoach\tracks\<track>\sectors.json`.

## Telemetry analysis

**Track map & charts** (button in the main window): the track drawn from GPS data, with every corner numbered and coloured by the time you lose there. A ranked list shows the biggest losses (corner plus the straight after it). Click a corner to see your brake point on each lap against the fast drivers' window, your minimum speed against theirs, and time lost per lap. Drag on the telemetry to measure a section; scroll to zoom.

![patterns](docs/patterns.png)

- **Your patterns:** every lap's corner metrics are stored per car and track. GhostCoach ranks your recurring mistakes by time lost (braking early, over-slowing, early apex, late throttle, inconsistent brake points, too much steering lock, sawing at the wheel) and shows whether each one is improving.
- **Racing line:** iRacing's live telemetry has no position, so the map uses your iRacing telemetry files (`.ibt`), which do. LMU recordings work too. Choose which sessions count on the **Laps** page.
- **Laps page:** delete laps you don't want in your patterns, best lap and saved traces.
- **Race starts:** lap 1 of a race is timed from the green flag and shown here as *race start*. It never counts as a best lap, a reference or part of your median lap.

## Fuel

The fuel calculator learns your fuel per lap from green-flag laps (saved per car and track), predicts use for the current conditions, works out how many laps are left from the leader's position and pace, and warns when an extra lap is likely or possible.

## Reminders

Shown on the coach overlay, and spoken if *Speak reminders* is on:
- **Pit limiter:** still off on pit road, or not yet on as you approach the pit entry.
- **Pit entry:** when you need to pit this lap, a countdown to your pit entry point (learned from your own stops).
- **ABS / TC:** traction control switched off, or ABS / TC turned to 0 after being on.

## Tyres (LMU, AC and AMS2)

Live tyre temperatures on the coach overlay, and advice after each lap from the average inside / middle / outside temperatures, carcass temperature and pressure of each tyre:
- **window:** cold or overheating (set the grip window on the game's own page),
- **balance:** fronts hotter than rears or the other way round,
- **camber:** inside edge against outside edge,
- **pressure:** middle of the tread against its edges.

## Setup builder (every game)

On the **Setup** page. It builds a setup for the car and track you are on from your own telemetry, and keeps learning.

- **What it reads.** iRacing: your telemetry files (`.ibt`, turn logging on with Alt+L), which hold the setup you drove and 60 Hz car data. New files are read in the background, so there is nothing to press. Other games: each stint is collected live (tyre temperatures and pressures, ABS, lap times) and learned when you return to the pits. Assetto Corsa's setup values come from its `last.ini`.
- **What it measures per stint.** Clean lap pace, steering needed compared with the fast drivers' reference laps, counter-steer on entry and on the throttle, rear wheelspin, time in ABS, top speed against the reference, tyre temperature across the tread, hot pressures, ride heights and splitter clearance.
- **The plan.** It starts from the setup you were fastest with here and lists up to four changes with the value to set and the reason, in the order to try them.
- **Learning.** Whenever two stints at a track differ in a few settings, the change in the car and in your lap time is credited to those settings and kept per car, so it carries to other tracks. Changes that worked are kept and pushed, ones that didn't are dropped, and each one is marked *theory*, *seen in your data* or *proven on your laps*. Change one or two things per stint and drive 3 to 5 clean laps for it to learn fastest.
- **Setup files.** iRacing's `.sto` files are encrypted, so the changes go in by hand in the garage. For Assetto Corsa, **Save as an AC setup file** writes the plan next to your current setup.
- Everything it has learned is in `Documents\GhostCoach\setuplab`. A `plan-<track>.json` there is used as the starting plan until you have driven a newer stint.

## Setup advisor (iRacing)

- **Loaded setup:** the values iRacing has loaded right now, as on the garage screen.
- **Suggestions:** setup changes from how you drive compared with the fast drivers, plus tyre temperatures. Make them in iRacing's garage and save the setup under a new name.
- **Setups you've driven here:** read from your `.ibt` files: which setup you used in each session and your best clean lap with it.
- **Setup files:** your setups folder for this car, including Garage 61 synced folders, newest first.

## Active reset (AC, LMU, AC EVO)

Set a point on track and jump back to it, to practise one corner or sector again and again. Set point and Reset each take a key or a wheel button.

- **Assetto Corsa** (single player, Custom Shaders Patch): GhostCoach installs a small CSP Lua app, *GhostCoach Active Reset*, which saves and restores the car with CSP's physics API. The speed, heading and gear come back too.
- **Le Mans Ultimate** (experimental, offline Practice without Easy Anti-Cheat only): LMU's physics is paused, the whole car is moved in the game's memory and checked, then the game resumes (the method of [Inactive Reset](https://github.com/kyraws/inactive-reset)). The gear, revs, fuel, tyre temperatures and tyre wear can be put back, lap counting is repaired, and a track-limits warning still being evaluated is cleared so the next lap counts. In the garage you can also set each tyre's condition and starting temperature for the next Drive (Inactive Reset's tyre preparation). Use **Start LMU offline** to launch it without anti-cheat; if anti-cheat is running anywhere, reset stays off and touches nothing.
- **AC EVO** (experimental, offline only): EVO is frozen for a split second while every part of the car (body, wheels, fuel tank) is put back, optionally keeping the speed it had. Set point is F6 and Reset F7 by default.
  - **Tyres and gear:** each tyre's temperatures (core and the surface nodes behind the inner/middle/outer readings), pressure, tread wear and dirt come back as they were at the point. With *Keep speed* the car also gets its gear and engine revs back; without it, it comes back in neutral. They are only written when the tyres in EVO's memory still match what EVO's telemetry shows for your car, and every write is read back.
  - **Damage repair:** the reset can also clear the body and suspension damage (on by default). **Repair damage** (F8 by default, or a wheel button) fixes it where the car is, without a reset point. Damage is only written where it exactly matches what EVO reports for your car.
- **Feedback:** a short chime and a small pop-up over the game confirm each Set point / Reset, or say why it failed. Both can be switched off; *Test feedback* plays them.

In LMU the tyre temperatures and wear can be put back, but not damage; in EVO the tyres, gear and revs come back and body and suspension damage can be repaired, but fuel isn't put back.

**LMU practice session (experimental):** on the **LMU** page, pick the car, track, practice length, start time, weather and AI, then press *Start session*. LMU doesn't have to be open: GhostCoach starts it without Easy Anti-Cheat (so the active reset works), waits until you've pressed a button at its start screen, sets the session up through LMU's local web API (the method of Inactive Reset), reads every setting back and loads it. The form and the car and track lists are remembered; *Read from LMU* refreshes them. If LMU is already running with anti-cheat, GhostCoach asks before quitting it (through its own Quit) and starting it again. LMU takes the AI from the season last chosen in its menu; if that has fewer cars than you asked for, cars of the same classes from other seasons are added. Without anti-cheat LMU plays offline only.

## AC EVO across all screens

EVO's borderless full screen only fills one screen. With *Stretch EVO across all screens* on (the **AC EVO** page, on by default), GhostCoach stretches EVO's window over all your screens when EVO starts, the way Resize Raccoon does, so you don't need to run it.
- It only acts when EVO's display mode is borderless full screen and the window fills exactly one screen. Windowed and exclusive full screen are left alone.
- Set EVO's resolution to the full width of your screens (for example 7680 × 1440 for three 1440p screens) so it renders all of it.

## Assetto Corsa backups

Back up your mod cars and tracks, Custom Shaders Patch, apps, weather and post-processing filters, AC settings and Content Manager, and go back to any earlier backup:
- Each file is stored once, compressed and named by its content, so a new backup only adds what changed.
- Point the backup folder at Google Drive for desktop's *My Drive* to keep it in the cloud.
- Kunos' own content is left out (Steam can always restore it).
- Restoring puts every file back as it was; files added since then are moved to a *restore leftovers* folder, never deleted.

## Audio

All off by default:
- **Brake countdown beeps:** two ticks, then a high tone at the brake point. They're timed by speed, so they're always ~1 s and ~0.5 s out.
- **Throttle beep:** two quick high blips where the fast drivers are back on power.
- **Voice feedback:** after a corner that needs work only, e.g. "Turn 3, brake 15 metres earlier". Choose between Windows' classic and modern voices.
- **Spoken reminders:** the reminders above, read out.

## Setup

1. Use the ready-built `GhostCoach.exe` from the [latest release](https://github.com/willzpop/ghostcoach/releases/latest) (or the copy in the repository), or build it yourself. Building uses the C# compiler that ships with Windows, so there's nothing to install:
   ```
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```
   `duckdb.dll` (DuckDB v1.5.6, Windows x64, from duckdb.org / DuckDB's GitHub releases) isn't in the repository: put it next to `GhostCoach.exe`. It's only needed for LMU's telemetry files.
2. Run `GhostCoach.exe`.
3. Get a **Garage 61 personal access token** (garage61.net → Developer). Paste it in on the **iRacing** page, then click **Save** and **Test**. The token is stored encrypted for your Windows user.
4. Run the game in **borderless/windowed** mode. Exclusive fullscreen hides overlays, and VR isn't supported.
5. In iRacing, join a Test Drive: the log shows the group it picked and why. In the other games, just drive.
6. Press **Ctrl+Shift+O** to edit the overlay. This works even while iRacing has focus, or use the **Edit overlay** checkbox.
   - Drag anywhere to move it.
   - Drag the orange handle under a section to resize it.
   - Drag the right edge to change the width.
   - Press Ctrl+Shift+O again when you're done; the overlay becomes click-through again.
   - Use the **Sections** checkboxes to hide Delta, Speed, Inputs or Coach, and **Scale** to zoom the whole overlay.
   - **Reset layout** restores the defaults. The layout is saved automatically.

## Garage 61 without API access (while your token request is pending)

1. Join the session in iRacing so GhostCoach knows the car and track.
2. On the Garage 61 website, find 3–5 laps for that car and track that are:
   - from **different drivers**,
   - **faster than you but not the very top**,
   - in **similar conditions** (track temp, wet or dry).
3. Download each lap's **telemetry CSV**. If you want a ghost, also download the **ghost file** of one middle-pace lap into `Documents\iRacing\lapfiles\<track>\`.
4. In GhostCoach, click **Load reference CSVs…** and select all of the CSVs. GhostCoach builds the consensus lap and the fast-driver windows exactly as it does with the API.
5. The files are copied to this car/track's reference folder (**Open reference folder**) and load automatically every time you join the same car and track.

With no CSVs, the reference is your own best lap. It updates every time you set a new personal best.

## Garage 61 limitations

- Telemetry and ghost downloads need a Garage 61 **Pro** plan.
- By default the Garage 61 API only lets apps see **your own and your teammates' laps**. Searching all public laps requires Garage 61 to approve the app.
  - Without that approval, the "group" comes from you and your teammates. Joining or creating a team with faster drivers widens it.
  - If the API returns fewer than 2 drivers, it falls back to a single lap.
- iRacing can't be told to load a ghost automatically. The file is put in place, and you select it in iRacing's ghost/reference lap list.
- Garage 61's CSV columns aren't formally documented. The parser matches common column names and logs the header it saw. If parsing fails, send the header line from the log.

## Files

| Where | What |
|---|---|
| `Documents\GhostCoach\config.json` | settings + encrypted token (a backup is kept next to it) |
| `Documents\GhostCoach\history\<car>\<track>\laps.jsonl` | every lap's per-corner metrics |
| `Documents\GhostCoach\history\<car>\<track>\laps\*.csv` | full traces of your last 30 valid laps |
| `Documents\GhostCoach\history\<car>\<track>\startlaps\*.csv` | your last 10 race-start laps |
| `Documents\GhostCoach\setuplab\<sim>\<car>\` | what the setup builder has learned, and its plans |
| `Documents\GhostCoach\tracks\<track>\corner_names.json` | corner names you set (override built-ins) |
| `Documents\GhostCoach\tracks\<track>\sectors.json` | your own sector lines |
| `Documents\GhostCoach\history\<car>\<track>\best_lap.csv` | your best lap (fallback reference) |
| `Documents\GhostCoach\reference\…` | downloaded Garage 61 telemetry |
| `Documents\GhostCoach\ghostcoach.log` | log |

## Developer modes

```
GhostCoach.exe --selftest [--yaml session.yaml] [--csv lap.csv]   # whole pipeline on simulated laps
GhostCoach.exe --render <dir>                                      # overlay snapshots to PNG
GhostCoach.exe --render-timing <dir>                               # relative / standings / weather for each game with sample data, to PNG
GhostCoach.exe --render-timing-page <dir>                          # the Overlays settings page, to PNG
GhostCoach.exe --lmu-session routes|read                           # LMU's menu API routes, or the session setup (read-only)
GhostCoach.exe --setuplab [--root <dir>] <car> <track> [--png file]  # the setup builder's plan for a car and track
GhostCoach.exe --live-check                                        # 3 s headless read of live iRacing
GhostCoach.exe --test-g61 --car <iRacingCarID> --track <iRacingTrackID>   # token, search, CSV parse
GhostCoach.exe --replay [lap.csv]                                  # full UI driven by simulated laps
```

## Extra tool: start a force feedback app with LMU

`tools/LmuFfbStarter.cs` is a small separate program that starts a force feedback app (such as FFBHUB, formerly LMUFFB) each time LMU starts, however you started LMU. It isn't part of `GhostCoach.exe`: the top of the file says how to build and run it.

## How "line" is judged

iRacing's live telemetry doesn't include the car's position, so the line can't be measured as a lateral offset. Line is judged from where you turn in, where you apex (your minimum-speed point), and when you're back on throttle, each compared with the group.

## Credits

The LMU active reset and tyre tools (`src/LmuMotion*.cs`, `src/LmuPoseReset.cs`, `src/LmuTyreState.cs`) and the LMU practice session setup (`src/LmuSession.cs`, `src/MainWindowLmuSession.cs`) are ported from [Inactive Reset](https://github.com/kyraws/inactive-reset) by Kyraws, MIT licence. The relative, standings and weather overlays and their settings (`src/TimingBoard.cs`, `src/TimingOverlays.cs`, `src/TimingWidgets.cs`, `src/TimingSources.cs`, `src/LmuBoard.cs`, `src/MainWindowTimingOverlays.cs`) follow [iR Dashies](https://github.com/tariknz/irdashies) by Tarik Alani, MIT licence. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
