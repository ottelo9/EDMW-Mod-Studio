# EDMW Mod Studio

EDMW Mod Studio is a Windows tool for creating maps and civilization edits for **Empires: Dawn of the Modern World**. It includes a visual Map Designer, a Civilization Editor, LAN sharing, online friends, and game matchmaking.

> **This is a fork** of [jfh24/EDMW-Mod-Studio](https://github.com/jfh24/EDMW-Mod-Studio). A big thank you to [Joshua Helt (jfh24)](https://github.com/jfh24), who created EDMW Mod Studio, for the great work!

## Changes in this fork

- Adds a [mod launcher](#mods) that installs mods, switches between them, and starts the game with the chosen one.
- Adds an optional window mode with a choice of sizes.
- Fixes a startup crash that occurs when the toolbar does not fit the initial window width.
- Starts in a normal window instead of maximized.
- Finds the game on any local drive, and adds a Settings button to the start page.
- Adds an optional custom camera zoom, based on the values found by j-frei's [EmpiresDMWZoomChanger](https://github.com/j-frei/EmpiresDMWZoomChanger).
- Adds an optional setting that unlocks widescreen resolutions in the game's video options.
- Adds an optional setting that runs the game through [DXVK](https://github.com/doitsujin/dxvk) (Vulkan), which makes 2560x1440 usable.
- Adds an optional setting that downloads and uses [dgVoodoo2](https://github.com/dege-diosg/dgVoodoo2), for laptops where the game ignores the faster graphics card and for graphics cards without DXVK support.
- Adds an optional setting that skips the two intro videos when the game starts.
- Lets each map set how much gold, stone, wood and food its resources contain (25 to 400 %).
- Adds a setting that removes the stored CD key, so that the game asks for a new one.
- Shows its version on the start page and can update itself from the releases of this fork.
- Fits its windows and dialogs to the Windows display scaling (125 %, 150 %).
- Builds the executable, and optionally a release, with a manually started GitHub Actions workflow.

These changes were made with Claude, Anthropic's AI assistant.

## Download

[Download the latest release for Windows](https://github.com/ottelo9/EDMW-Mod-Studio/releases/latest)

The self-contained executable runs on 64-bit Windows 10 or later. A compatible game installation is required for game data, installation, and gameplay features.

## Mods

**Mods** on the start page turns Mod Studio into a mod launcher for the game:

- Add a mod from a ZIP file or a folder. Each mod gets its own copy of the game, and the original game stays unchanged.
- Switch between the mods and the game without a mod with a few clicks, and start the game from Mod Studio.
- Share a mod with the other PCs in the local network. If they already have it, only its files are updated; saved games and own maps stay.
- A mod can replace game files and change the running game in memory. `Empires_DMW.exe` is not modified.
- A check number shows whether all players have the same mod. In online rooms, Mod Studio compares the mods itself.

Mod Studio contains no mods. The [wiki](https://github.com/ottelo9/EDMW-Mod-Studio/wiki/Mods) explains how to use and make one.

## German language patch

The GOG version of the game is English only. A [German patch with texts and speech](https://www.compiware-forum.de/downloads/file/264-empires-dawn-of-the-modern-world-deutsch-patch/#overview) is available from the Compiware forum. It is a separate download that is neither included in nor maintained by this project, and it has not been tested with every Mod Studio feature.

## Features

- Paint terrain, elevation, ramps, resources, wildlife, and player starts; generate random or seeded maps.
- Use standard brushes or any of the 50 US state silhouettes.
- Edit supported civilization data, assets, and custom effects.
- Preview game models, textures, player colors, and animation clips.
- Install mods, switch between them, and start the game with the chosen one.
- Collaborate on maps and share map or civilization packages over a LAN or with online friends.
- Optionally zoom the in-game camera further out when launching from Mod Studio, without changing the game files.
- Manage installed content from Home, including sharing, merge/unmerge, and uninstall actions.
- Create public or friends-only matchmaking rooms and invite accepted friends.
- Route game traffic over direct ICE or the authenticated WSS relay; choose transports and optional gameplay traffic logging in Matchmaking settings.

## Build from source

Requirements: 64-bit Windows, .NET SDK 9.0 or later, PowerShell, Git, and Visual Studio or Build Tools with the C++ workload and Windows SDK.

```powershell
git clone https://github.com/ottelo9/EDMW-Mod-Studio.git
Set-Location EDMW-Mod-Studio
.\build.ps1
```

The self-contained application is written to `dist/EDMW Mod Studio.exe`. See [development](docs/development.md) for the build layout and [dist/README.md](dist/README.md) for distribution details.

## Documentation

- [User guide](https://github.com/ottelo9/EDMW-Mod-Studio/wiki)
- [Online sharing and relay setup](https://github.com/ottelo9/EDMW-Mod-Studio/wiki/Online-sharing-and-relay)
- [Online protocol](docs/online-protocol.md)
- [Releases](https://github.com/ottelo9/EDMW-Mod-Studio/releases)
- [Geographic and artwork credits](docs/credits.md)
- [Third-party notices](THIRD-PARTY-NOTICES.md)

The relay is a separate Node.js service; see the [deployment guide](https://github.com/ottelo9/EDMW-Mod-Studio/wiki/Online-sharing-and-relay#host-a-relay). Game files and generated executables are not included in the source repository. The game-facing generator and multiplayer bridge are x86 to match the supported game process; the editor is x64.
