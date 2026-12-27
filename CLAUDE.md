# EDMW Mod Studio (fork)

Windows tool for maps and civilization edits for *Empires: Dawn of the Modern World* (EDMW).
Fork of [jfh24/EDMW-Mod-Studio](https://github.com/jfh24/EDMW-Mod-Studio) by Joshua Helt.

## Working rules

- State openly when Claude made a change: keep the `Co-Authored-By: Claude` trailer in commits and the attribution line in pull requests, and mention it in release notes.
- Work directly on `main`; do not create other branches or extra repositories. Commit, push, open pull requests and publish releases only when asked.
- The GitHub Actions workflow stays in this fork (not in upstream pull requests) and is started manually only, never on push.
- Do not put a version number in `README.md`. There is no changelog.
- Never commit game files or a modified `Empires_DMW.exe`, and never change the user's game executable on disk.

## Layout

- `EDMWMapDesigner/`: the main app (C#, .NET 9, WinForms, x64). `UI/MainForm.cs` is the main window; `Generation/`, `Civilizations/`, `Networking/` and `Collaboration/` hold the logic.
- `EDMWMultiplayerInstaller/`, `EDMWCivilizationInstaller/`: installers embedded in the main app.
- `native/`: x86 C++ DLLs and launchers for the 32-bit game, also embedded in the main app. `native/Common/` is shared.
- `relay/`: online relay server. `docs/`: credits and technical notes. The user guide is in the GitHub wiki of this fork (`EDMW-Mod-Studio.wiki.git`); update it with user-visible changes, and publish it only when asked.

## Build and test

- `build.ps1` builds everything into `dist/`. It needs the .NET SDK and the Visual Studio C++ tools; native code is compiled with `/W4 /WX /std:c++17 /MT`.
- Without a C++ compiler, build on GitHub (about 6 minutes, includes `--self-test`):
  `gh workflow run build.yml --repo ottelo9/EDMW-Mod-Studio --ref <branch>`; add `-f release_tag=vX.Y.Z` only to publish a release.
- `"EDMW Mod Studio.exe" --self-test` checks the core features. It needs the real native binaries; placeholders fail with "The embedded generator is not a valid Windows DLL".
- `Program.cs` lists more `--verify-...` checks. The settings dialog size and controls are asserted in `UI/LanExportIntegrationVerification.cs`; update it with the dialog.
- `--verify-unit-effects` fails while serializing `Outputs.Stat`, also in version 1.4.1. The cause has not been investigated.
- For a release, set `<Version>` in all three `.csproj` files and the version in `THIRD-PARTY-NOTICES.md`.

## WinForms pitfalls

- Layout events can fire in the `MainForm` constructor before the form handle exists. Call `BeginInvoke` on the control whose handle was checked, not on the form.
- The window starts at 1024x614 (minimum 1000x600). The map toolbar switches to compact mode below 1760 px and shortens further items when they do not fit; check it when changing the window size or adding buttons.
- The toolbar is added last and must stay in front (`BringToFront`), or the workspace covers it. `DrawToBitmap` paints a form in another order than the screen; check visible changes with `PrintWindow` on the real window.

## Display scaling

- Fonts are in points and grow with the Windows scaling; all other sizes are written in pixels for 100 %. `MedievalTheme.ApplyDisplayScale` scales a finished control tree once. `MedievalDialogFrame.Apply` and `MedievalDialog.Show` call it; a dialog without them has to call it before `ShowDialog`.
- Controls created later need `MedievalTheme.ScaleAdded` right after they are added. Sizes set at runtime use `ScaleOf(control)`, which is 1 until the surroundings have been scaled.
- `MedievalTheme.VerificationScale` simulates another scaling. Check 100, 125 and 150 %; at 150 % a 1920 pixel wide screen has little room.

## CD key

- The game stores its key encoded in `HKCU\Software\SSSI\Empires`, value `GameSpy CD Key`, and asks for a key when the value is empty (reported by the user). Two players with the same key cannot join one game.
- `Generation/GameCdKey.cs` only empties the value. Do not add keys, key generation, links to keys, or changes to the key check.

## Updates

- `Networking/AppUpdater.cs` reads the latest release of this fork. The asset must be named `EDMW.Mod.Studio.exe`, and its GitHub `digest` (SHA-256) and size are checked. The tag must be `vX.Y.Z` and match `<Version>`.
- A running single-file executable cannot replace itself, so the downloaded one is started with `--apply-update <old exe> <process id>`. Changing these arguments breaks updates from older versions.
- Nothing is downloaded without a click. Development builds only open the release page.

## Starting the game

There are three paths; a launch feature has to cover all of them:

1. Plain start: `CivilizationEffectsLauncher.Launch` without runtime rules.
2. With runtime effects: the same method, through `native/EDMWEffects/EffectsLauncher.cpp`.
3. Online play: `OnlineGameTrafficBridge`, through `native/EDMWRelayBridge/RelayLauncher.cpp`.

The native launchers accept only the executable with SHA-256 `9A713D50...AF4AE3`. Path 1 does not check it.

## Custom camera

`Generation/GameCameraPatch.cs` finds the constants by byte pattern and changes them only in the memory of the suspended game. Paths 2 and 3 pass the patches in `EDMW_STUDIO_PATCHES`, read by `native/Common/LaunchPatches.h`; keep both formats in step.

- In-game zoom is -10.54 and view (rear clipping) 26.29 originally. The sound fade range is 27 to 35 and is scaled with the view distance.
- Only the zoom is a setting. `GameCameraPreferences.View` derives the view distance from it, through the original values and the tested pair 30 and 50.
- The game multiplies the view distance by 0.6 to 1, depending on the current camera height. The field of view is 55.06 degrees horizontally, and the camera angle is 40, 50 or 60 degrees. The top of the screen therefore needs a view distance of 1.54 times the zoom at 16:9, and 1.87 times at 4:3 (at 40 degrees); with less, fog shows there.
- The pair 30 and 50 follows [EmpiresDMWZoomChanger](https://github.com/j-frei/EmpiresDMWZoomChanger). Its [issue 1](https://github.com/j-frei/EmpiresDMWZoomChanger/issues/1) reports smearing with view 260 at zoom factor 3, and good results with view 50.
- The 2020 version of that tool appends a `.text2` section that multiplies the zoom by a factor; the patch sets it to 1. The 2026 version changes the constants directly.
- That tool is LGPL-3.0: use its findings with credit, but do not copy its code.

## Widescreen resolutions

`GameCameraPatch.CreateWidescreen` changes six places in the game code, using the same launch mechanism (addresses for the supported executable, image base 0x400000):

- `0x67DDFF`: skips modes whose height divided by width is not exactly 0.75.
- `0x5A447B`: accepts 16-bit modes in addition to 32-bit ones.
- `0x5A44A9`: largest accepted width, raised from 1600 to 1920, or 2560 with DXVK.
- `0x5A44C4`: largest accepted height, 1200, or 1440 with DXVK.
- `0x5A44E5`: skips the check that compares width x height x 12 with the reported video memory; it cut the list at 1366x768 under DXVK.
- `0x74A8E4`: bug in the original game. The bottom edge of button and panel frames uses the thickness scaled by width (`+0xE4`) instead of height (`+0xE8`), which only shows outside 4:3.
- Do not raise the limit without DXVK: at 2560x1440 the game then crashes while loading a match. The NVIDIA Direct3D 8 driver fails to compile a shader for the terrain and then reads a null pointer (`nvd3dum.dll+172971`, driver 621.47). A run with heap checking showed no buffer overrun and 1.3 GB of free address space. 1920x1080 works. With DXVK 3.2.1, hosting a match at 2560x1440 worked.
- The selected mode is stored in `HKCU\Software\SSSI\Empires` (`Game Window Width`, `Game Window Height`, `Game Bit Depth`). Menu fonts scale with width / 1024 and height / 768.

## Intro videos

- `GameCameraPatch.CreateSkipIntros` changes the jump at `0x59F20D`, which the game takes when there is no video to play, so that it is always taken. This skips `Data\Movies\Activision.avi` and `SSSI.avi` through the same launch mechanism.

## Loading screen resolution

- The game opens its loading screen in 640x480 (`push 480` at `0x59E37D`, `push 640` at `0x59E382`) and aborts when the screen does not offer that mode: `Verification failure (theNewMode < theModeCount)`, shown by Windows as exception `0x40000015` in `Low-Level Engine.dll+0x21C2C`. The virtual display of Apollo (SudoMaker) starts at 800x600.
- `GameCameraPatch.CreateLoadingScreen` therefore uses the smallest 32-bit mode of the main screen that is large enough, but only when 640x480 is missing. It has no setting. Tested by the user over Moonlight with 800x600, then 2560x1440 with DXVK.
- The other 640x480 at `0x59FF8E` is the size of saved screenshots and stays.

## Resource amounts

- The start content of a mine is `resourceAmount` in `Data\db\dbobjects.dat` (gold 3600, stone 2800), multiplied and then changed by a random amount up to a limit (`0x5909F8`). Both come from the game variant in `db\dbgamevariant.dat` inside `data.ssa`, at record offsets 256 (float) and 292 (integer), record size 332: Standard 7 and 5000, Tournament 1.3 and 500, Scenarios 1 and 0. Trees keep their fixed amount.
- This matches eight mines measured by the user (gold 22274 to 28576, stone 14621 and 20679).
- The amounts of a map (`MapProject.ResourceAmounts`, 25 to 400 %) are stored at the end of its `.edmwa` payload, with flag `0x40`. Standard amounts store nothing, so existing map IDs do not change.
- The map's own generator DLL applies them (`PrepareResourceAmounts` in `EDMWAnchored.cpp`). It redirects the call at `0x593600` for one match, restores it, runs the original function, and then scales the units of the neutral player: resource type 2 food, 3 wood, 4 stone, 5 gold. The game calls this after generating the map and not for saved games.
- All players have the same map files and the scaling uses integers, so their amounts are equal. Mod Studio versions without this setting reject such a map over LAN.

## Input focus at game start

- The game acquires mouse and keyboard only once when its menu starts (`0x7864C1`). If its window is not in the foreground at that moment, the menu ignores input until the next window activation, for example Alt+Tab.
- `Generation/GameFocus.cs` therefore brings the game window forward after a start, but only while Mod Studio itself or no window is in the foreground.

## DXVK

- `native/DXVK/get-dxvk.ps1` downloads the pinned release and checks its SHA-256; `build.ps1` calls it. Run it once before a plain `dotnet build`. The libraries are not committed. For an update, change the version and the three hashes there, and `THIRD-PARTY-NOTICES.md`.
- `Generation/DxvkFiles.cs` places `d3d8.dll` and `d3d9.dll` in the game folder, when the setting changes and before every launch, and removes only its own unchanged files. The path and hash of each placed file are kept in `game-camera.json`.
