# OpenUAD human playtest guide

This guide is for a manual playtest of the Godot client against a local read-only Ultimate Admiral: Dreadnoughts install. It has not been run as part of the automated UI work; run it manually and send findings through the in-client **Send Feedback** form.

## Before starting

1. Build the client (project by project): `dotnet build src/OpenUad.Client.Godot/OpenUad.Client.Godot.csproj -c Debug`.
2. Launch interactively with no CLI flags (autosave is enabled only in this mode):
   `.\scripts\run_godot.ps1 --path src\OpenUad.Client.Godot`
3. Confirm the loading screen appears first ("Loading game data…", "Loading vanilla map…", "Preparing shipyard…") and then the main menu. The game install is opened read-only; no Steam files or vanilla saves are changed.
4. Note the data-source label on the New Campaign screen (Steam UAD vs synthetic fallback) so feedback can say which mode was tested.

## Suggested playtest loop

1. **Menu and save flow:** start a New Campaign, return to menu (autosave), choose Continue, then try Load Game. Check date, nation and cash match before/after.
2. **WORLD map:** pan by dragging (left/right/middle), zoom with the wheel around a port, click a port/province, check owner flags, sea/province labels, ship tokens and the minimap view frame. Select a distant place from the port list and confirm the map scrolls it into view.
3. **Other category tabs:** check POLITICS (overview, diplomacy), FINANCES, RESEARCH, FLEET, SUBMARINES and the top-right Save/Load/Feedback/Menu actions.
4. **SHIP DESIGN:** pick a hull and a design thumbnail, move every slider, toggle fittings, click Components tiles, use Undo/Redo (Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z), Save Design (Ctrl+S), Exit, and Order ship when the yard allows. Check weight/cost/overview/Crew Info update and the 3D preview stays usable.
5. **Fleet and battle:** fight a tactical battle; try mouse orbit/zoom, Space pause, W/S speed, A/D turning, the numbered order badges/keys 1–0 and the letter hotkeys, then `Resolve remaining`, `Leave battle`, and `Return to fleet` (or dismiss the after-action card). Check the Crew card, Division card, objective/vanquished readout, Shoot Info and Report.
6. **Turn loop and notifications:** press Next Turn, check the map Log event feed entries (Turn/Economy/Research/Battle/Diplomacy categories), and advance several months to see income/research/events update.

## Off-screen automated visual playtest

For repeatable visual/UI checks without taking over the mouse and keyboard, run:

`.\scripts\run_offscreen_playtest.ps1`

It launches the built client hidden at `(-4000,-4000)` and 1920x1080, with an isolated `APPDATA` folder, and drives the real UI through Godot's internal `Input.ParseInputEvent` pipeline. It never injects OS input or activates the window. The harness writes screenshots, `playtest-log.txt`, `playtest-summary.json` (pass/fail checks, notes, facts) and the generated feedback JSON to a new temp folder (or `-OutDir <path>`); options include `-Resolution 1440x900`, `-TimeoutSeconds`, and `-VanillaSave <path>` (adds the Inspect preview and read-only import checks for a real `.bin` save, verified unchanged by SHA-256). The `PlaytestDriver` autoload is inert during normal launches unless `OPENUAD_PLAYTEST_DIR` is set by the script. The scripted checks live in `src/OpenUad.Client.Godot/scripts/PlaytestDriver.cs`; update them when screens or controls change.

## Sending feedback

- Use **Send Feedback** on the main menu or **Feedback** in the top bar. Describe what you did, what you expected and what happened; include the date/turn and tab if relevant.
- Feedback is saved locally as timestamped JSON under `user://feedback/` (on Windows: `%APPDATA%\Godot\app_userdata\OpenUAD\feedback\`). It is not transmitted automatically.
- If the client logs errors, attach the matching `%APPDATA%\Godot\app_userdata\OpenUAD\logs\godot.log`.
- For screenshots, launch the Godot `*_console.exe` directly with `--` before user arguments (PowerShell strips a bare `--` when invoking `.ps1` wrappers) and pass `--screenshot <path> --tab <tab>`; add `--world-map` for the whole world.

## What to watch for

- Map labels or flags colliding, clipped text, or markers off the coastline.
- Battle HUD cards overlapping or extending past 1440x900, hotkeys not acting on the commanded ship, or crew/division values that disagree with the Shoot Info/Report.
- Constructor cards overflowing, thumbnails blurry or mislabelled, undo/redo skipping a step, or an order leaving the design state inconsistent.
- Slow startup or long first-map hiccups, incorrect loading-screen status, and feedback files not appearing where expected.
