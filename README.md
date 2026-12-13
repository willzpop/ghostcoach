# GhostCoach

Garage 61 reference laps + ghost + live coaching overlay for iRacing.

![overlay](docs/overlay.png)

## What it does

1. **Detects your session.** It watches iRacing's telemetry (read-only). When you join a **Test Drive** it reads the car, track, track/air temperature, wetness and rubber level.
2. **Builds a reference group from Garage 61.** It doesn't copy one alien's lap:
   - Searches Garage 61 laps for that car/track with telemetry, dry or wet to match your session.
   - Scores each lap by how close its conditions are to yours (track temp, air temp, wetness, rubber, age).
   - Picks up to **5 different drivers** who are faster than you but within reach: **0.3–3% quicker than your best**, widened to 5% if needed. Your best comes from GhostCoach history and your own Garage 61 laps.
   - If your pace is unknown, it uses the **10th–40th percentile** of the field, so the very fastest outliers are left out.
   - Combines them into a **consensus lap**: the median speed, brake and throttle at every point of the lap.
   - For each corner it learns the **fast-driver window**: the range of brake points, minimum speeds, apexes, turn-in and throttle points across the group.
3. **Installs a ghost.** It downloads the iRacing ghost file of the group member **closest to the median pace** into `Documents\iRacing\lapfiles\<track>\`, using the same naming as Garage 61's site. Optionally it also replaces your own `.olap`, after backing it up.
4. **Live overlay:**
   - Delta to the consensus lap.
   - Your speed and pedal traces against the reference.
   - The group's brake window, shaded.
   - A countdown to the next brake point, with a tip drawn from your history (e.g. "brake later (~15 m)").
   - A verdict after every corner, e.g. `T3 braked 17 m late (group 1145–1149 m) · min -6 km/h +0.17s`. A corner is only flagged when you're **outside what the fast drivers do**.
5. **Analyses your laps over time.** Every lap's corner metrics are stored per car/track. The control window ranks your recurring mistakes by time lost: braking early, over-slowing, early apex, late throttle, inconsistent brake points. It also shows whether each one is improving.

Without a token, it uses your own best lap as the reference, and you can load any telemetry CSV by hand.

## Overlays and views

| | |
|---|---|
| **Coach overlay**: one big instruction: `BRAKE 86 m` counting down to the group's brake point, then `THROTTLE 40 m` to where they're back on power. Your history tip sits under it. The pseudo driver shows the group's steering and pedals at this exact spot (shaded) under yours (solid). The previous corner's feedback is in small text at the bottom. | ![coach](docs/coach_brake.png) |
| **Telemetry overlay**: delta; speed and inputs with the reference as a **shaded area** and you as a **thick line**; shaded group brake windows. | ![telemetry](docs/overlay.png) |

**Track map & charts** (button in the main window): the track drawn from Garage 61's GPS data, with every corner numbered and coloured by the time you lose there. A ranked list shows the biggest losses. Click a corner to see your brake point on each lap against the fast drivers' window, your minimum speed against theirs, and time lost per lap.

![patterns](docs/patterns.png)

**Audio** (off by default):
- **Brake countdown beeps:** two ticks, then a high tone at the brake point. They're timed by speed, so they're always ~1 s and ~0.5 s out.
- **Voice feedback:** after a corner that needs work only, e.g. "Turn 3, brake 15 metres earlier".

## Setup

1. Build it. This uses the C# compiler that ships with Windows, so there's nothing to install:
   ```
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```
   `duckdb.dll` (DuckDB v1.5.6, Windows x64, from duckdb.org / DuckDB's GitHub releases) isn't in the repository: put it next to `GhostCoach.exe`. It's only needed for LMU's telemetry files.
2. Run `GhostCoach.exe`.
3. Get a **Garage 61 personal access token** (garage61.net → Developer). Paste it in, then click **Save** and **Test**. The token is stored encrypted for your Windows user.
4. Run iRacing in **borderless/windowed** mode. Exclusive fullscreen hides overlays, and VR isn't supported.
5. Join a Test Drive. The log shows the group it picked and why.
6. Press **Ctrl+Shift+O** to edit the overlay. This works even while iRacing has focus, or use the **Edit overlay** checkbox.
   - Drag anywhere to move it.
   - Drag the orange handle under a section to resize it.
   - Drag the right edge to change the width.
   - Press Ctrl+Shift+O again when you're done; the overlay becomes click-through again.
   - Use the **Sections** checkboxes to hide Delta, Speed, Inputs or Coach, and **Scale** to zoom the whole overlay.
   - **Reset layout** restores the defaults. The layout is saved automatically.

## Without API access (while your token request is pending)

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

## Bloops

I couldn't find a documented import format for Bloops. The overlay covers the same job: delta plus traces against a reference.

Every downloaded reference CSV is kept in `Documents\GhostCoach\reference\<car>\<track>\` if you want to load them in Bloops or another tool by hand.

## Files

| Where | What |
|---|---|
| `%APPDATA%\GhostCoach\config.json` | settings + encrypted token |
| `Documents\GhostCoach\history\<car>\<track>\laps.jsonl` | every lap's per-corner metrics |
| `Documents\GhostCoach\history\<car>\<track>\laps\*.csv` | full traces of your last 30 valid laps |
| `Documents\GhostCoach\tracks\<track>\corner_names.json` | corner names you set (override built-ins) |
| `Documents\GhostCoach\history\<car>\<track>\best_lap.csv` | your best lap (fallback reference) |
| `Documents\GhostCoach\reference\…` | downloaded Garage 61 telemetry |
| `Documents\GhostCoach\ghostcoach.log` | log |

## Developer modes

```
GhostCoach.exe --selftest [--yaml session.yaml] [--csv lap.csv]   # whole pipeline on simulated laps
GhostCoach.exe --render <dir>                                      # overlay snapshots to PNG
GhostCoach.exe --live-check                                        # 3 s headless read of live iRacing
GhostCoach.exe --test-g61 --car <iRacingCarID> --track <iRacingTrackID>   # token, search, CSV parse
GhostCoach.exe --replay [lap.csv]                                  # full UI driven by simulated laps
```

## How "line" is judged

iRacing's live telemetry doesn't include the car's position, so the line can't be measured as a lateral offset. Line is judged from where you turn in, where you apex (your minimum-speed point), and when you're back on throttle, each compared with the group.

## Credits

The LMU active reset (`src/LmuMotion*.cs`, `src/LmuPoseReset.cs`) is ported from [Inactive Reset](https://github.com/kyraws/inactive-reset) by Kyraws, MIT licence.
