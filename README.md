<div align="center">

<img src="build/icons/png/256.png" width="128" height="128" alt="EliteLevel Game Asset Studio icon">

# EliteLevel Game Asset Studio

by Elite Level Software

[![License: MIT](https://img.shields.io/badge/license-MIT-b48c28)](LICENSE)
[![Release](https://img.shields.io/github/v/release/EliteLevelSoftware/EliteLevelGameAssetStudio?color=b48c28)](https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-10-512bd4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-3a3335)](#download)

Open a game folder or a disc image, detect the game, and browse, view and export its assets.

</div>

<p align="center">
  <img src="docs/screenshot.png" width="860" alt="EliteLevel Game Asset Studio showing a 3D character model from a game disc, with the detection card, asset list and hex view">
</p>

Game Asset Studio is a read-only explorer for game files. Point it at a disc image, a console dump or a game folder you own. It works out which game it is, lists every asset it can read, shows models with their textures in a 3D viewer, plays their animations, and exports raw bytes or glTF. It ships with no game content and no keys. You bring both.

## Quick Start

1. Download the installer for your system from the [latest release](https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio/releases/latest) and run it.
2. Open **Game Asset Studio**, then drop a disc image or game folder on the window, or press **Open**.
3. Pick a model or texture in the list. Orbit with the mouse, scroll to zoom, double-click to frame it.
4. Press **Export glTF** for the model in the viewer, or **Export raw** for the original bytes.

Using Nintendo Switch images? Point **Settings > Switch keys** at your own `prod.keys`. See [Your own games and keys](#your-own-games-and-keys).

## Download

Get the installer for your system from the [latest release](https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio/releases/latest). Every release lists the SHA-256 of each file in `SHA256SUMS.txt` and in the release notes.

**Windows, version 0.3.1:** [GameAssetStudio-0.3.0-Windows-Setup.exe](https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio/releases/download/v0.3.0/GameAssetStudio-0.3.0-Windows-Setup.exe)

SHA-256: `72436d4373f4299a19e6208ca4bece816ccdd55b3b63df9736e114bb83a996c3`

| System | File |
| --- | --- |
| Windows 10 and 11 (x64) | `GameAssetStudio-<version>-Windows-Setup.exe` |
| macOS (Apple silicon) | `GameAssetStudio-<version>-macOS-AppleSilicon.pkg` |
| Linux (x64) | `GameAssetStudio-<version>-Linux-x64.AppImage` |

The Windows installer puts the app and the `egas` command line in `%LocalAppData%\Programs\EliteLevelSoftware\GameAssetStudio`, with no administrator needed. Choose **Change location** in the installer to use another folder or drive, such as `D:\Apps`. The app then goes in `D:\Apps\EliteLevelSoftware\GameAssetStudio`. Settings live in `%AppData%\EliteLevelSoftware\GameAssetStudio`. On macOS and Linux the matching Application Support and `.config` folders are used. The macOS package is unsigned and the Linux AppImage is best-effort.

## Features

- **Detects the game.** Platform, title id, game, engine and the plugin that matched, with the rules that matched, so you can see why.
- **3D viewer.** Orbit, pan, zoom and frame. Textures, wireframe, skeleton and collision toggles. Play, pause and scrub animation clips, including clips shared by every character on the same rig, and hold the root in place.
- **Export.** Raw member bytes, or glTF binary (`.glb`) with textures, skin and clips. Existing files can be skipped, and a protected-file policy keeps console system files out unless you ask.
- **Command line.** `egas` does the same from a terminal, including PNG renders of models. See [Command line](#command-line).
- **Plugins.** Each game family is a plugin that reads a read-only file tree. The two bundled plugins are listed below. Community plugins stay disabled until you enable them.
- **Read-only.** The source is never modified. Export writes only to the folder you choose.

## Compatibility

| Game | Platform | Source | What opens |
| --- | --- | --- | --- |
| Diablo III | Xbox 360, PS3 | disc image or folder | CPK archives, models, textures, skinned pieces |
| Diablo III | Nintendo Switch | extracted RomFS folder, or NSP/XCI with your own keys | CPK archives, models, textures |
| Pirates of the Caribbean: At World's End | Xbox 360 | disc image or folder | textures, static, skinned and level meshes with diffuse textures, skeletons, skin weights and animations |
| Pirates of the Caribbean: At World's End | PC | installed game folder | Filelist v5 to v10, EDB v252 meshes, textures, skins and animations |
| Ice Age 2 | PC | installed game folder | EDB v252 (best effort) |
| The Spiderwick Chronicles | PS2 | disc image or folder | ZWD archives and PSW worlds; all textures (8-bit, 4-bit and IPU-compressed), textured props, skinned and textured characters with skeletons and animation clips, and level geometry with vertex colours (level textures not mapped yet) |

<details>
<summary>What each bundled plugin reads</summary>

| Plugin | Reads |
| --- | --- |
| Diablo III (console) | CPK versions 6 and 7 in both byte orders, CoreTOC and Prefetch. `.app` models and `.tex` textures with Xbox 360 tiling, Switch block-linear and PS3 split-stream layouts undone. DXT1/3/5, ARGB8, ARGB1555 and L8. |
| Eurocom (At World's End) | Filelist packs, EDB resources, SBNK banks, MUSX headers and MJP frames. Textures (DXT1, DXT5, DXN, L8), meshes, skeletons, skinning and animation on PC and Xbox 360. Xbox 360 EDBs are big-endian and EDL-compressed. |
| Spiderwick (PS2) | SFZC/ZLIB wrappers, AWAD archives inside ZWD files, PSW worlds. `pb` textures (PSMT8 with the CSM1 palette order, PSMT4, GS-swizzled storage, IPU-compressed RGBA32), PSPB props and PSW level geometry from their VIF packets. NM40 skinned characters with aniz skeletons and adat clips, linked and named through the AMAP tables. Other asset names stay as hashes. |

Format notes: [Diablo III](docs/formats/diablo3/README.md), [Eurocom](docs/formats/eurocom/README.md), [Eurocom on Xbox 360](docs/formats/eurocom/xbox360.md), [Spiderwick](docs/formats/spiderwick/README.md).

</details>

If no plugin matches, the files are still listed and the detection card says so. Nothing is guessed.

## Your own games and keys

Game Asset Studio opens what you give it. Nothing of any game ships with the app, and nothing is downloaded.

- **Disc images and folders.** Open Xbox, Xbox 360 and PS3 images, PC game folders and extracted dumps directly. A missing file or folder is reported with its path.
- **Nintendo Switch keys.** NSP and XCI contents stay encrypted unless you supply your own `prod.keys` (or a folder holding `prod.keys` and `title.keys`). Game Asset Studio looks, in order, at:
  1. `egas ... --keys <path>`
  2. the `EGAS_KEYS` environment variable
  3. **Settings > Switch keys**
  4. the standard location, `~/.switch/prod.keys` (`%USERPROFILE%\.switch\prod.keys` on Windows)

  Only the path is saved, never a key. If keys are missing or unusable, the app and `egas` say what to do, and `egas` exits with code 3.

## Command line

`egas` is the same core and the same plugins. It is installed next to the app on Windows.

```text
egas detect <path> [--json] [--plugin <id>]
egas info <path> [--json]
egas list <path> [--kind raw|container|model|texture|animation|audio|map|text|table] [--pattern <glob>] [--json]
egas export <path> --out <dir> [--format raw|gltf] [--clips same|matching|none] [--pattern <glob>] [--skip-existing] [--include-protected]
egas render <path> --out <dir> [--pattern <glob>] [--size 1280x720] [--clip <name>] [--frame <n>] [--yaw <deg>] [--pitch <deg>] [--skeleton] [--wireframe] [--collision] [--no-textures]
egas hash <path> [--algo sha256] [--pattern <glob>] [--json]
egas d3 toc|prefetch <path> [--json]
egas plugins list | enable <id> | disable <id>

Every command that opens a path also takes:  --keys <prod.keys or folder>
```

Exit codes: `0` success, `1` usage, `2` the path could not be read, `3` keys needed or not found, `4` no plugin matched.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```text
git clone --recurse-submodules https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio.git
cd EliteLevelGameAssetStudio
dotnet test
dotnet run --project src/EliteLevel.AssetStudio.App
dotnet run --project src/EliteLevel.AssetStudio.Cli -- detect path/to/folder
```

Game Asset Studio mounts images through [EliteLevel Discfolio](https://github.com/EliteLevelSoftware/EliteLevelDiscfolio)'s core, a git submodule pinned to Discfolio 0.7.2 (see [external](external/README.md)). Tests use synthetic archives. A few tests read a real game and are skipped, with the reason, until you point an environment variable at your own copy:

| Variable | Points at |
| --- | --- |
| `EGAS_EUROCOM_AWE_ROOT` | a Pirates of the Caribbean: At World's End PC game folder |
| `EGAS_EUROCOM_AWE360` | an At World's End Xbox 360 disc image or folder |
| `EGAS_D3_SOURCES` | Diablo III console images or folders, separated by `;` |
| `EGAS_SPIDERWICK_PS2` | a The Spiderwick Chronicles PS2 disc image or folder |

To build the Windows installer yourself, see [docs/RELEASING.md](docs/RELEASING.md).

## Legal

Use Game Asset Studio only with games and dumps you are allowed to possess. It includes no game content and no encryption keys, and it cannot get them for you. It does not dump discs, derive keys, bypass protection or modify your files. Game art in screenshots belongs to its owners. Sony, Microsoft, Nintendo, Blizzard Entertainment, Disney, Eurocom and other names are trademarks of their owners, and Elite Level Software is not affiliated with them.

The full stance is in [LEGAL.md](LEGAL.md). Third-party licenses, including the D3CPKUnpack and Eurochef notices, are in [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES). This project is [MIT](LICENSE) licensed, copyright Elite Level Software.

<div align="center">

Made with ❤️ by Elite Level Software

</div>
