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
- For a release, set `<Version>` in all three `.csproj` files and the version in `THIRD-PARTY-NOTICES.md`. The assembly and file version follow from `<Version>`; do not set them separately. The update check compares the assembly version, and 1.6.2 was first built with an old one.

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
- Only the zoom is a setting. `GameCameraPreferences.View` derives the view distance from it, through the original values and the tested pair 30 and 50. The zoom is limited to 30: the user saw the water disappear at 35 and 45, and come back when zooming in. Why was not investigated further. Larger saved values are reduced when loaded.
- The game multiplies the view distance by 0.6 to 1, depending on the current camera height. The field of view is 55.06 degrees horizontally, and the camera angle is 40, 50 or 60 degrees. The top of the screen therefore needs a view distance of 1.54 times the zoom at 16:9, and 1.87 times at 4:3 (at 40 degrees); with less, fog shows there.
- The pair 30 and 50 follows [EmpiresDMWZoomChanger](https://github.com/j-frei/EmpiresDMWZoomChanger). Its [issue 1](https://github.com/j-frei/EmpiresDMWZoomChanger/issues/1) reports smearing with view 260 at zoom factor 3, and good results with view 50.
- The 2020 version of that tool appends a `.text2` section that multiplies the zoom by a factor; the patch sets it to 1. The 2026 version changes the constants directly.
- That tool is LGPL-3.0: use its findings with credit, but do not copy its code.

## Widescreen resolutions

`GameCameraPatch.CreateWidescreen` changes six places in the game code, using the same launch mechanism (addresses for the supported executable, image base 0x400000):

- `0x67DDFF`: skips modes whose height divided by width is not exactly 0.75.
- `0x5A447B`: accepts 16-bit modes in addition to 32-bit ones.
- `0x5A44A9`: largest accepted width, raised from 1600 to 1920, or 2560 with DXVK.
- `0x5A44C4`: largest accepted height, 1200, lowered to 1080, or raised to 1440 with DXVK.
- `0x5A44E5`: skips the check that compares width x height x 12 with the reported video memory; it cut the list at 1366x768 under DXVK.
- `0x74A8E4`: bug in the original game. The bottom edge of button and panel frames uses the thickness scaled by width (`+0xE4`) instead of height (`+0xE8`), which only shows outside 4:3.
- Do not raise the limit without DXVK: at 2560x1440 the game then crashes while loading a match. The NVIDIA Direct3D 8 driver fails to compile a shader for the terrain and then reads a null pointer (`nvd3dum.dll+172971`, driver 621.47). A run with heap checking showed no buffer overrun and 1.3 GB of free address space. 1920x1080 works. The same happened to the user at 1920x1200 on an Intel HD 4000 (driver 10.18.10.4358): crashes in `igdumdim32.dll`, `igdusc32.dll` (shader compiler) and `ntdll.dll` while a match loads, but not at 1920x1080. The cause in the game is not known. With DXVK 3.2.1, hosting a match at 2560x1440 worked.
- The game opens the saved resolution without a check (`0x59F4F6`, mode selection at `0x59C4F4`) and aborts when the main screen does not offer it. When the mode is not in its list, it first saves 800x600 with 16 bits (`0x59FDF9`), which current screens do not offer either. `Generation/GameResolution.cs` therefore always sets 32 bits, and replaces a saved resolution before every launch when it is missing, or larger than 1920x1080 without DXVK.
- When the graphics device ID differs from the saved one (`0x59A560`), for example after a change between DXVK and dgVoodoo2, the game selects new graphics settings and also a small resolution with 16 bits, such as 1024x768 (`0x59A811`). `GameCameraPatch.CreateKeepResolution` changes the jump at `0x59A802`, so that the saved resolution stays. It has no setting and is left out before the first start of the game.
- The selected mode is stored in `HKCU\Software\SSSI\Empires` (`Game Window Width`, `Game Window Height`, `Game Bit Depth`). Menu fonts scale with width / 1024 and height / 768.

## Window mode

Read from the disassembly. The user confirmed that the game starts in a window with DXVK.

- The game has a window mode without an option for it: `Full Screen Mode` (DWORD) in `HKCU\Software\SSSI\Empires`, read at `0x58A9A6` into `0x99EA96`. A missing value means full screen. The window has a normal title bar, and its size is the saved resolution, which must still be a screen mode (`0x59C4F4`).
- `GameResolution.Apply` writes the value and the size before every launch, keeps the full screen resolution in `game-camera.json`, and restores it when the setting is turned off.
- `Generation/GameWindow.cs` does what the game leaves out. It centers the window, because the game changes its size without moving it (`GEWindow::Resize`), and keeps the mouse inside with `ClipCursor`, because the game never does. This needs Mod Studio to stay open.
- The game is not DPI aware, so Windows would enlarge and blur the window. In full screen with dgVoodoo2 at 125 %, the pointer was measured 1.25 times away from the position in the game, and with DXVK at 800x600 the window was 1000x750. The variable is therefore set in both modes. `__COMPAT_LAYER=HighDpiAware` prevents this, but only when no compatibility setting for the file does it already (the GOG version has one), because the variable replaces those.
- The game takes the mouse exclusively (`ISMouse::Resume`), so the pointer of Windows stops while the game is in front, and the title bar gets no clicks. In window mode, `GameCameraPatch.CreateTitleBar` sets the value at `+4` of `ISMouse` to 1, which makes the game share the mouse; the hook is at `0x59E445`, right after the mouse is created.
- The game also moves the pointer back into the picture on every frame (`UpdateMouse`, called at `0x787E5D`). The same patch skips this above the picture and only sets the vertical position to 0, so that the map still scrolls there. `GameWindow` lets the pointer reach the title bar, and releases it while the window is being moved.
- `Use Direct Input To Update Mouse` (`0x99EAB0`) must be 0 for this. With 1, the game moves the pointer itself and always back into the picture. dgVoodoo2 needs `CaptureMouse = false`.
- Dragging the title bar with a simulated mouse was measured with DXVK and dgVoodoo2 at 1024x768.
- The window has a border that can be dragged, but the game only stretches its picture then (reported by the user: the window became half as high when they wanted to move it). `GameWindow.KeepSize` removes the entries for size and maximize from the window menu, which locks the borders, and the maximize button, without which Windows does not dock the window at the edges of the screen. The border style itself stays, because `GEWindow::Resize` calculates with the fixed style `0xCF0000`.
- F10 opens the window menu of Windows in window mode, and the game stands still until Esc is pressed. Seen once with a simulated key. The user wants to keep this as a pause (2026-12-29), so do not correct it. In multiplayer, the other players would probably have to wait.
- The added code lies behind `KeyboardRetry` in the free space at `0x7E2E80`. The native launchers read `EDMW_STUDIO_PATCHES`, see **Mod file** below for its length.
- With dgVoodoo2, `dgVoodoo.conf` gets `FullScreenMode = false` and `AppControlledScreenMode = true`. DXVK needs nothing.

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

## Player starts and lobby slots

Read from the disassembly. Tried in the game on 2027-01-01 with one computer player in slot 4 and slots 2 and 3 closed; not with several PCs.

- The rows of the lobby are at `0x99F480` (16 rows of `0x44` bytes, type first: 0 computer, 1 and 2 players, 3 and 4 not occupied). `0x5862FC` creates the players from them in order and numbers only the occupied ones, so a player in slot 4 is player 2 when 2 and 3 are empty. Reported by the user, whose opponent started on the wrong island.
- Flag `0x80` of the `.edmwa` payload makes the generator DLL translate the player numbers into slots (`BindPlayersToLobbySlots`). When the occupied rows do not match the number of players, the numbers are used as before.
- Every new export of a map with placed starts has the flag, and therefore a new map ID. Without it, PCs with an older DLL for the same ID would place the players elsewhere. Maps installed by 1.6.3 and older keep their ID and their behavior (`MapProject.StartsByPlayerNumber`), also when they are shared.

## Multiplayer timing and the lag symbol

Read from the disassembly; the rate rule was confirmed by a measurement (below), the reporting of lagging players was not. The host (`NESynchronousServer` in `Low-Level Engine.dll`, object pointer at `0x99fd8c`) sends a communications tick at a send interval (`+0x1b4`) and tells all PCs how many simulation ticks per second to run (`+0x217`). It reports lagging players with the message "Lag Status" (`0x5143cd`), presumably shown as the blue snail. There are two causes:

- **Simulation too slow** (`TuneForSlowCPU`): each PC reports the average wall time of a simulation tick in ms, measured at `0x5b1ee6` to `0x5b1f36`. The simulation may use 30 % of the time, so the host allows 300 / ms ticks per second, between 15 and 125. From about 19 ms on, a counter rises by 2 per communications tick, and at 15 a player is reported. `GetSlowestClientCPU` returns the last player with data, not the slowest, so the symbol may mark the wrong player.
- **Answers too late** (`TuneForSlowNetwork`): the interval starts at 350 ms and follows the slowest average answer plus 125 ms, up to 2250 ms. When answers are missing repeatedly, it jumps to 2250 ms and players are reported. It falls again only by 10, 20 or 100 ms per tick.

The limits come from the settings object at `0x99e348`: `0x99ea38` 125, `0x99ea3c` 10, `0x99ea40` 125, `0x99ea44` 15, `0x99ea48` 2250, `0x99ea50` 30 (percent). The game lists the last one ("Physics Time Threshold") among the settings that cause an out-of-sync game when they differ, so change it only on all PCs alike. In a LAN game started without the online function, no Mod Studio network code is involved.

`Generation/GameTimingLog.cs` (setting **DebugLog**, off by default) reads these values four times per second and writes one line per second to `match-timing-*.csv` in the folder `DebugLog` of the running game, or in `%LOCALAPPDATA%\EDMW Map Designer\logs` when the game folder is write-protected. It only reads, and only when the session object has the class pointer of the supported executable (host `0x7ED080`, other players `0x7EBA10`). The host records all players. The mask of reported players is at `+0x8f2`. The last columns are the processor time of the simulation thread, the graphics thread and all threads, as a share of one core. The threads are found through their owners (`0x99FC98` + `0x34`, `0x99FC9C` + `0x08`); in the thread object, `+0x2C` is the function and `+0x38` the Windows thread ID. Read from the code, not yet tried with a running game. All launch paths start it.

Measured on 2026-12-28 with loaded matches, 2 and 3 players, LAN cable, no lag symbol: the interval stayed at 350 ms in the match and answers took a few ms (highest 59). The slowest PC alone set the rate for all: 3 ms gave 100 ticks per second, 5 ms 60, 10 ms 30, 11 ms 27. In the same match the three PCs needed up to 11, 5 and 2 ms (the last one a Ryzen 7 9800X3D), so the time per tick differs a lot between PCs.

The game already runs simulation (`RTSPhysics::Main`, `0x5C6132`) and graphics (`RTSGraphics::Main`, `0x56540F`) in separate threads, and it never sets a processor affinity (read from the code, not checked in a running game). Each simulation tick runs in one thread, draws from a shared random generator (`0x5B1D58`) and must give the same result on all PCs, so splitting it over several cores is not practical without the source code. The measured tick time is wall time and may include waiting for locks such as `0x99EF1C`.

## Later ages and Empire Earth models

Read from the files and the disassembly. One unit was tried in the game: the Leopard tank of Empire Earth for Germany in WWII, in a separate copy of the game. The user confirmed model, shadow, button, driving and firing.

- `dbtechtree.dat` still defines the ages 10 (Industrial), 11 (Modern), 12 (Digital) and 13 (Nano) of Empire Earth, with costs. Age 11 is empty, age 12 has five unused buildings (`ZZZ b ...`), and age 13 holds the hotkeys. There is no age advance after WWII; the last one is `Epoch 10 Up Button` (technology 9236).
- Empires uses CEM 5.0 models, Empire Earth 2.0 (a few 1.3). `GEModel::Load` in `Low-Level Engine.dll` still has loaders for versions 1 to 4 (`LoadLegacy2xVersion`, `0x10033B64`), and the game loads these models. The model preview of Mod Studio only reads 5.0.
- CEM 2.0 differs from 5.0: 32-bit indices, no common vertices, and full vertices (position, normal, UV, 32 bytes) in every frame. A test parser read all 100 checked models exactly to the end.
- A copied unit needs its own values in two places. The shadow size is a float 26 bytes before the end of a version 21 `.udf` file (30 in version 22) and is multiplied by the scale of the unit (`dbobjects.dat`, record offset 236); about 1.13 times the model length fits. The place in the button bar is the integer at record offset 216 in `dbbuttons.dat`; units of one building with the same place hide each other.
- A technology opens when its age and its up to four prerequisites (record offsets 148 to 160) are met (`0x67345C`). Two flags in `dbtechtree.dat` bypass this: byte 262 opens it as soon as the age is reached (`0x67035D`), and byte 263 also grants it when a match starts in that age (`0x67052C`). Upgrades and the units they unlock have both set, so a copied unit ignores its prerequisite until both are 0, as for the `Tank Factory`.
- An unlock for new units is therefore a normal research (kind 0) with the technology of the unit in its list of dependent ones, and belongs in the lists of the town center and the settlement. The user confirmed button, lock and unlocking in the game.
- The computer player picks a random research at an interval of 90 seconds (`dbcpbehavior.dat`, record 15), only among those it can pay for at that moment, and depending on its character it prefers normal researches or those of the armory and university (`0x4A468C`). In a saved game of about 16 minutes it had researched the unlock by itself. Whether it then builds the new tank was not seen yet.
- A picked research is planned in a list for its age and tried once at the next update (`0x4A5958`). It is dropped even when it could not be started (`0x6B0595`), for example because no building was free. In a savegame at about 26 minutes (`HeliJetTest`), the computer player had tens of thousands of resources left, but had researched only one of the seven researches of WWII, and not XI. Without XI it cannot build the new units.
- The place in the button bar is `row * 14 + column`, with row 0 at the bottom. Researches take it from the integers 85 to 102 of the record, two for each country (91 UK, 93 Germany, 95 Russia, 97 France, 101 USA), and only otherwise from `dbbuttons.dat`. The last column (13, 27) reaches into the minimap.
- In `dbfamily.dat`, the rows are the targets and the columns are the weapon types: integer at record offset `108 + 4 * type`, in percent. The weapon type of a unit is at record offset 228 in `dbobjects.dat` (4 tank, 5 anti-tank, 7 anti-aircraft, 31 bomb, 32 rifle, 41 fighter). 0 means no damage.
- The family `Helicopter` (16) still exists and is used by the Zeppelin and the balloon. The added helicopters are copies of the Chinese `Kite` (hovers, no fuel, shoots) with family 16 and weapon type 5; the jets are copies of the FW-190. The user built the F-15 and the Gunship in the game after the unlock and attacked with them.
- The anti-aircraft vehicles are copies of the Bofors gun of the UK (object 1505: weapon type 7, damages only aircraft), with hull values of the Panzer IV and its unit file for the flak bursts. In a version 22 `.udf` file the shadow size is 30 bytes before the end. Empire Earth has no realistic modern anti-aircraft vehicle (Skywatcher and AA Tank are hovercraft); the Stinger HMMWV comes from Empire Earth II.
- Empire Earth II stores its models and textures as Gamebryo files, version 10.1.0.0 (`.nifcache`, `.texcache` in `zips\graphics.zip` and `textures.zip`): plain triangle lists, one texture of up to 512 x 512 in DXT1 or DXT5, front at -y. They can be turned into CEM 2.0; a turret is a node of its own. Animations are not taken over.
- An `.sst` file stores its rows from the bottom up, for models, buttons and shadows. Textures of 256 x 256 with 24 bits work.
- The model of a unit needs as many frames as the animations of its `.udf` file use (table of 34 entries of 24 bytes near the end: first and last frame, time per frame). With fewer, the game reads behind the list of frames and crashes (`0x567467`, function `0x5673DF`, position of a weapon tag between two frames). The Bofors gun uses the frames 0 to 6, so the half-track and the Stinger, with only one frame, crashed the game after 15 to 17 minutes in two matches, most likely at their first shot at an aircraft. Both models now have the same frame seven times.
- The game derives the age of a technology from its ID (ID / 1000 - 1), so IDs from 11000 belong to the age after WWII. Without a complete age for them, the game crashes while starting (`0xC0000005`), also with only one such record.
- Sounds are found by the name of their `.sdf` file, not through `dbsounds.dat`; the wave files are in `Sounds\High` and `Sounds\Low`. Loose sound files seem to be read: the user believes to hear the new engine sound of the jet. The propeller sounds at take-off and landing (`Obj-Create Aircraft`, `amb-airlanding`) are replaced for the jets by `obj-xeejetstart` and `amb-xeejetland`, not tried yet. The helicopter is silent, which the user accepts.
- Do not commit or bundle models of Empire Earth. A mod has to take them from the installation of each player.

## Computer player

Read from the disassembly and the tables (addresses for the supported executable). Observations in the game or in savegames are named as such. The computer player runs inside the synchronous simulation, so every change to its code or tables must be the same on all PCs, or the game goes out of sync.

### Structure

- Class `EEComputerPlayer` (constructor `0x439820`, start values `0x43DEE2`). A scheduler (`0x43960E`) lets the computer players think in turn (`0x444F5A`); `0x442563` is the update per simulation turn.
- Parts, as pointers in the player object: `+0xFB8` combat (`EECPCombatManager`), `+0xFBC` economy and buildings (`EECPCivilizationManager`), `+0xFC0` diplomacy, `+0xFC4` exploration, `+0xFC8` player interaction, `+0xFCC` special powers. `+0xF58` is the list of towns, `+0xD58` the technologies (`+0x16D8` age), `+0xFD4` the difficulty (0 easy, 1 medium, 2 hard), `+0x1350` the map type.
- `+0xFE4` is the character. 0 uses the settings as they are; with others, many of them are picked at random between half and double (`0x43AA3F`). Character 1 never builds towers (`0x473E94`, `0x474079`).
- The civilization manager owns `+0x40` resources, `+0x44` buildings (`EECPBuildManager`), `+0x48` research, `+0x4C` units and workers, `+0x50` walls.
- Attacks are made of groups for land, air, helicopters, sea, submarines and transports, so the computer player has code for all of them.

### Settings

`dbcpbehavior.dat` has 143 records of 56 bytes, found by record number. The integers or floats at 0-based positions 4, 7 and 12 are easy, medium and hard, or minimum and maximum. All names are in the out-of-sync dump (`0x43B1F0` to `0x43C3FF`). The most useful ones:

| Record | Meaning | Values |
| --- | --- | --- |
| 1, 2 | first attack after minutes; factor easy, hard | 20 to 40; 330 %, 35 % |
| 6, 7 | minutes between attacks; factor easy, hard | 14 to 17; 110 %, 70 % |
| 11, 45 | size of attack groups; share of the army | 80, 110, 200 %; 0.1 |
| 15 | random research every | 90 seconds |
| 3, 16, 17 | citizens: share of the population limit, minimum, maximum | 45 %, 25, 60 |
| 20, 87, 88 | defense: share of the army, force, delay | 0.45; 30 to 60; 80, 30, 15 s |
| 25 to 27 | attack target: close, resources, revenge | 71, 20, 10 |
| 28, 29 | next age after; factor easy, hard | 50 to 70; 150 %, 75 % |
| 5 | ships to keep (easy, medium, hard) | 0, 2, 3 |
| 53, 110 | units chosen against the enemy; on islands | 0.8; 0.4 |
| 55 to 66 | order of spending: population buildings 300, buildings of the age 200, research 200, army 120, guards 80 | |
| 97, 121 | next town after; next island after | 600, 400, 200 s; 8, 6, 4 min |
| 98 | factor for the population limit | 70, 90, 140 % |
| 142 | chance to resign | 10 % |

Buildings, as units per building and maximum: barracks 30 (7, 7), stable 32 (5, 4), dock 33 (3, 4), siege factory 34 (4, 5), naval yard 35 (1, 7), airport 36 (4, 5), university 38 (25, 2), temple 39 (25, 3), hospital 40 (25, 5), towers 95 (2, 16), tank factory 108 (5, 6), anti-aircraft 109 (1, 14), booby traps 134 (4, 15), missile base 135 (5, 1).

### Which buildings, and where

- "Target" is a divisor, not a number of buildings: `0x478FC5` divides the number of units the building is for by it, rounds up, and limits the result by "Maximum". For towers these are all mobile units (`0x47869B`), so 32 units already lead to the maximum of 16 towers. A smaller target means more buildings.
- Missing buildings go into a queue for each age (`0x473E28`), usually one at a time. The queue is worked through every 3 seconds (`0x4745DC`), as soon as resources and a worker are there; bad building sites are remembered for 10 minutes.
- `0x47370E` selects the site by the role of the building (`0x5CEEF2` turns a role into the object of the civilization): docks (11) `0x47266F`, towers (16, 40) `0x47285D`, traps (37) `0x47243D`, others around the towns. `0x47481B` checks one site: `(continent, type, &point, size, margin, 1, startX, startY)`, with -1, -1 only on that continent. `0x470313` tells whether a tower stands within a squared distance.
- `+0x120` and `+0x124` of the build manager are begin and end of a list of shore tiles (x, y), sorted by the distance to the start (`+0x14C`, `+0x150`) and filled once by `0x471226`. In the original only docks use it.

### Map type

- The computer player knows islands only by the `StringTableID` of the map script: `0x43D548` accepts 27003, 27004, 27005, 27008 and 27011 (Large Islands, Small Islands, Oceania, Team Islands, Channels). This changes building sites, guards and the units it chooses.
- Only 27004 and 27011 make it settle on other islands (`0x43DB9C`, `0x43D4FE`); on Large Islands and Oceania it never does.
- Mod Studio wrote 27100 into every map up to version 1.5.5, because the real number would show the name of the original map in the lobby. The computer player therefore treats all these maps as land maps. Seen in three savegames: the stored type (16 bytes before the end of the player data) was 27100.
- Maps now get 27100 plus the last two digits of their template, such as 27103 for Large Islands. The game has no text for 27021 to 27200, so the lobby keeps the name of the map. Without the patch below, these numbers behave like 27100.

### Mod file

The additional units and the improved computer player are a separate mod. Its code and files do not belong in Mod Studio, which only has a general loader, `Generation/GameMod.cs`:

- A mod places `Data\edmw-mod.json`: `version` (1), `name`, `executable` (SHA-256 of the supported file) and `patches`, each with `offset` (hexadecimal, file offset and relative address are the same) and `bytes` (hexadecimal). They are applied to the memory of the game at every start from Mod Studio, never to the file.
- A damaged file, another executable or overlapping changes stop the start with a message, because a game without the changes would be out of sync with the others. Mod Studio does not check whether all players have the same mod.
- With a mod there can be several hundred patches. A variable holds at most 32767 characters, so `GameCameraPatch.AddTo` puts 1200 patches into each of up to eight (`EDMW_STUDIO_PATCHES`, `_2` to `_8`), and `native/Common/LaunchPatches.h` reads them all. `GameMod` allows 8000 patches; up to version 1.6.0 it was 1100.
- `GameMod.MapTypeOffset` is part of the maps and stays in Mod Studio: without a mod it has no effect.
- `modVersion` and `description` are optional texts for the list of mods.

### Choosing mods

`Generation/ModLibrary.cs` and `UI/ModsDialog.cs` (**Mods** on the start screen), approved by the user on 2026-12-29:

- Each mod gets its own copy of the game folder, named after the mod (requested by the user), beside the original, or in `%LOCALAPPDATA%\EDMW Mod Studio\Mods` when that place is write-protected. Choosing a mod only changes the selected game folder, so all launch paths follow. The original is never changed.
- The list and the original folder are in `%LOCALAPPDATA%\EDMW Map Designer\mods.json`. A selected folder that already contains a mod is added by itself, and is never deleted. Only copies with the marker `.edmw-mod-studio-copy` are, through the recycle bin.
- Civilization edits change the same tables as a mod, and their backups belong to one folder. A copy is therefore refused while such edits are installed in the original. Saved games, logs and the placed graphics files are not copied.
- From a ZIP, only `Data/` is unpacked (also from a folder inside the ZIP, as in a download from GitHub). Programs and paths outside the folder are refused.
- The check number covers `edmw-mod.json`, `Data\db` without tables for menus and sounds, and `Data\units`. The online start sends it with `LaunchClient` and `GameReady`: a player with another mod is asked before the start, and the host sees a warning. Older versions of Mod Studio send nothing.
- **Share on LAN…** (`Generation/ModSharing.cs`, `Generation/ModLanTransfer.cs`, `UI/ModLanReviewDialog.cs`) sends only the files of the mod, on ports 42823 (TCP) and 42824 (UDP). It is not offered online on purpose, because a mod may contain files that must not be distributed. Receiving uses the same setting as maps.
- Which files belong to a mod: the list `.edmw-mod-files.json` in the copy, written when a mod is added or updated. A folder made by hand has no list; then all files that differ from the original game are sent, also maps installed there. When such a folder is updated, only leftovers in `Data\db` and `Data\units` are removed, so that maps of the user stay.
- An update moves the previous files aside, and puts them back when the check number afterwards differs from the one of the sender.
- `--verify-mods <folder>` checks the window; with `<zip> <game> <existing copy>` behind it, it adds a real mod in that folder and compares the numbers. Tried on 2026-12-29: choosing the original and a mod in the window, starting the game from Mod Studio each time, and a match with the mod, whose changes were all in the memory of the game. Tried on one PC later that day: a match with the mod and runtime effects (8154 patches in seven variables, health and research bonus seen in the log), the online start with 128 and with 7096 patches (all in memory), and both messages about different mods, with the second player simulated. Not tried: a match between two PCs.

### Checks with a running game

- Only one game runs on a PC. `--verify-online-game-start` starts two and therefore stops with "The operation has timed out" for the second player, also without a mod.
- Without an active monitor (`nvidia-smi --query-gpu=display_active` shows Disabled), the window of the game stays white and black, with and without DXVK, but the game runs normally.
- UI Automation cannot press the cards on the start screen; a mouse click can.

## Input focus at game start

- The game acquires mouse and keyboard when its menu starts (`0x7864C1`), which Windows only allows for the foreground window. After a failure both stay marked as suspended (`+8` in `ISMouse` and `ISKeyboard` of `Low-Level Engine.dll`), and the per-frame routine at `0x787E27` skips them, so the menu ignores input until the next window activation, for example Alt+Tab.
- `GameCameraPatch.CreateInputRetry` corrects this and has no setting: the mouse check at `0x787E52` tests whether the game is deactivated (`+0x6E`) instead, and the keyboard call at `0x787E35` goes through 24 bytes in the unused end of the code section at `0x7E2E80`. A game started without Mod Studio is not covered.
- `Generation/GameFocus.cs` also brings the game window forward after a start, but only while Mod Studio itself or no window is in the foreground, and only until the player switches away from a game window that was in front.

## DXVK

- `native/DXVK/get-dxvk.ps1` downloads the pinned release and checks its SHA-256; `build.ps1` calls it. Run it once before a plain `dotnet build`. The libraries are not committed. For an update, change the version and the three hashes there, and `THIRD-PARTY-NOTICES.md`.
- `Generation/GraphicsFiles.cs` places `d3d8.dll` and `d3d9.dll` in the game folder, when the setting changes and before every launch, and removes only its own unchanged files. The path and hash of each placed file are kept in `game-camera.json`.
- `Generation/DxvkSupport.cs` asks Vulkan before every launch whether a graphics card meets the requirements of the bundled DXVK (Vulkan 1.3 and six extensions). If not, `GameCameraPreferences.UsesDxvk` is false: the files are removed, the resolution limit stays at 1920x1080, and the setting itself is kept. Reported by the user: with DXVK, the game did not start on a GeForce GT 640M LE with Intel HD 4000. When DXVK is updated, compare the required extensions with its `dxvk_device_info.cpp`.
- `--verify-dxvk-support` lists the graphics cards and what they are missing. Setting `VK_DRIVER_FILES` and `VK_ICD_FILENAMES` to a missing file simulates a PC without support.

## dgVoodoo2

- On the user's laptop (GeForce GT 640M LE with Intel HD 4000, all screens connected to Intel), the game always ran on Intel, whatever was set in Windows or the NVIDIA control panel. With dgVoodoo2 2.87.8 (`MS/x86/D3D8.dll`, adapter 1, `AppControlledScreenMode = false`, `FullscreenAttributes = fake`) it runs on the NVIDIA card. Mod Studio only offers this borderless mode. Real full screen was built and removed again: it worked there once at 1920x1200, but the game often started as an empty frame until Alt+Tab was pressed, also after a change of resolution. `DeferredScreenModeSwitch = true` made it worse.
- `Generation/DgVoodooPackage.cs` downloads the pinned official package after a click and checks it, extracts two files to `%LOCALAPPDATA%\EDMW Mod Studio\dgVoodoo2`, and prepares `dgVoodoo.conf`. `GraphicsFiles` places them like DXVK; only one of the two can be on. For an update, change the version, the size and all three checksums there.
- It always uses adapter 1. Only the one laptop was tested; on another PC, this may be the slower card.
- With dgVoodoo2, the resolution limit is 2560x1440 as with DXVK. 1920x1080 and 1920x1200 work on that laptop; larger ones were not tested.
- Do not bundle it. Its [license](http://dege.fw.hu/dgVoodoo2/ReadmeGeneral/) allows shipping unmodified files with a game or mod, but not bundling it in launchers for general use across several applications.
- In borderless mode, the taskbar can cover the game after Alt+Tab when another program, such as the NVIDIA tray window, brings it to the front. A switch that kept the game in front was built and removed again at the user's request.
