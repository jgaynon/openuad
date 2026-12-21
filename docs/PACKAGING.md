# OpenUAD packaging & deployment proposal

Status: proposal only. No public release, licence decision or packaging pipeline has been changed or run. Owner-gated items remain owner-gated.

## Goals

- Ship a self-contained Godot 4.8 (.NET) desktop client per OS (Windows x64 first) that contains only original OpenUAD code and synthetic assets.
- Require the player's own legal Ultimate Admiral: Dreadnoughts installation for data, meshes, textures and map; never bundle `resources.assets`, `resources.assets.resS`, extracted tables, saves or game art.
- Make the install path discoverable and overridable so non-default Steam libraries and copied installs work.

## Proposed artifact layout

```
OpenUAD-<version>-win-x64.zip
  OpenUAD.exe (+ Godot .NET export template files)
  LICENSE (MIT for OpenUAD source; review owner decision)
  README.md / docs/PLAYTEST.md
  THIRD-PARTY-NOTICES.md (engine/.NET components only)
  SHA256SUMS.txt
```

The archive must be scanned before publishing: reject if it contains `resources.assets*`, `*.resS`, `UAD_Files`, `*.bin` vanilla saves, screenshots of the real game, or extracted game strings/catalogues.

## Build and export flow (proposed)

1. Freeze a release tag in `openuad` (`dotnet build` each project: Core, Assets, Data, Client; run Core/Assets/Data/Client tests; record counts and commit hashes).
2. Prepare a Godot 4.8 .NET export preset for `src/OpenUad.Client.Godot` targeting Windows x64 first, embedding the exported PCK and the .NET runtime. Export with the matching Godot export templates; do not include `.godot`, `bin`, `obj`, test projects or `work/`.
3. Smoke-test the exported build on a clean machine/VM against a read-only *copy* of the game install: menu -> New Campaign -> map pan/zoom -> constructor -> battle -> Next Turn -> feedback file creation -> quit/reopen/Continue.
4. Generate `SHA256SUMS.txt`, attach to a GitHub Release (once owner approves publishing) or keep as a local handoff artifact until then.
5. Repeat per platform once Linux/macOS export support and install discovery are verified; Steam Deck/Proton is a later option.

## Install discovery prerequisite

`UadInstallLocator.DefaultSteamPath` currently points at `C:\Games\Steam\steamapps\common\Ultimate Admiral Dreadnoughts`. Before a general release, add an ordered resolver:

1. `--install <dir>` CLI override (also useful for copied installs).
2. `OPENUAD_UAD_ROOT` environment variable.
3. User settings file (`user://settings.cfg`) set from a first-run folder picker when discovery fails.
4. Steam library folders (`libraryfolders.vdf`) and `DefaultSteamPath` fallback.

Show the resolved path and data-source status on the main menu/loading screen; never write into the install directory.

## Parked owner decisions (not changed here)

- **Open Question 3:** exact TAF and DIP releases to pin as the compatibility baseline (owner confirmation outstanding).
- **Open Question 5 / licence and publication:** whether to publish publicly, under which licence, and where to host artifacts (owner-gated; no publishing action taken).
- **Phase 7a observations:** turn 11 HUD and turn 13 save copy plus a naturally ended campaign on the unmodified install; Phase 10 clean-machine contributor trial.
- **Runtime probe (7b):** remains tied to the copied-install sandbox and owner approval; the exported client must never depend on MelonLoader or the probe.

## Risks / validation checklist

- No game-derived data in the repository or archive (run the artifact scan above).
- Default install discovery works on a clean Windows profile; error states explain how to supply the install path.
- Startup loading screen remains responsive through first map load (~1 s) and first shipyard preview.
- Autosave/feedback paths stay under `user://`; CLI/screenshot modes never write campaign saves.
- Deterministic parity test suites remain green on the release commit; human playtest guide (`docs/PLAYTEST.md`) is exercised on the exported build before calling it a release candidate.
