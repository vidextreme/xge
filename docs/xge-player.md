# Building a Game

> Status: current implementation (2026-12). Tested on Linux, and on Windows with the DX12 renderer. See [Command line and config files](xge-command-line.md) for all options.

A game build is a folder that runs on a computer without .NET and without the xge editor. The C# scripts are compiled to native code with NativeAOT.

## Build

**In the editor:** File > Build Profiles... Choose a profile, then Build, or Build and Run. The panel shows the progress, and afterwards what the game contains. Details are in the Console. File > Build and the list in the toolbar work with the active profile without opening the panel.

**From the command line:**

```bash
cd gameroot/bin
./xge --config linux.config --project <project folder> --build-game [output folder] [--build-profile <name>]
```

Without a folder the game goes into the profile's own. Without a profile the active one is built. The editor opens, builds the scripts, the assets and the game, and quits. The exit code is 0 when the game was built, and 1 when it wasn't; the log says why.

**Once, and after engine changes,** build the engine files for games. They're a Release build, smaller and faster than the editor's:

```bash
cmake --build build --target xge_player_engine
```

On Windows, build the project `xgPlayerEngine` in `XGE.slnx` (under tools; right-click it and choose Build). Building the whole solution skips it. From a Developer PowerShell in `xgEngine`:

```powershell
MSBuild tools\xgPlayerEngine\xgPlayerEngine.vcxproj -m -p:Configuration=Release -p:Platform=x64
```

They go into `gameroot/player` and leave the editor's own files alone. Without them the game gets the editor's engine files, with a warning. On Windows those are usually Debug files, which need the Visual C++ debug runtime that only computers with Visual Studio have.

**What it needs:**

| | |
|---|---|
| .NET 10 SDK | Compiles the scripts. The first build downloads the NativeAOT packages from NuGet |
| A C compiler | `clang` or `gcc` on Linux, the Visual Studio C++ tools on Windows |
| A Start Scene | Project Settings > Game |

**Platforms:** NativeAOT builds only for the system it runs on. A Windows game is built on Windows, a Linux game on Linux. A Linux game needs a Vulkan 1.3 driver on the player's computer; a GPU isn't needed, but without one it's slow.

**Renderer:** the build profile picks it: DX12 or Vulkan on Windows, Vulkan on Linux. Automatic is DX12 on Windows and Vulkan on Linux, whatever the editor runs with. An editor without a renderer (`RendererModule` empty) builds games without one, unless the profile names it.

**Physics and audio:** a game uses the `PhysicsModule` and `AudioModule` of the editor's `gameconfig.json`.

## Build profiles

A build profile is a named set of build settings, such as "Windows Release" or "Windows Development". Each is a file, `ProjectSettings/BuildProfiles/<name>.xgb`, that you share with the project. A new project starts with a Release profile for your system; it becomes a file when you save it.

| Setting | What |
|---|---|
| Name | The profile's name and its file's. Press Enter or leave the field to rename it |
| System | Windows or Linux. A profile for another system can be edited here and built there |
| Build | Release for players, or Development: defines `DEVELOPMENT` and ships the debug symbols of the scripts |
| Folder | Where the game goes. Kept for you only, in `UserSettings/BuildProfiles.json`. The default is `XGE Games` in your user folder |
| Renderer | Automatic, DX12 (Windows) or Vulkan |
| Without a GPU | What happens on a computer without a graphics card: No (the game doesn't start) or If Installed (it draws with the processor) |
| Compression, Downscale | The format and size of the textures, see below |
| Start Scene, Quality Tier, 3D Resolution, Window Title, Icon, Window Size, Starts As | From Project Settings, unless the profile has its own value |
| Defines | Symbols for `#if` in the scripts |
| Kits | Kits this profile leaves out |
| Version, Build Number | Written to `player.log`, and on Windows to the program's file properties |
| Console Window with the Log | Windows: shows the log in a console. Linux: the shortcut opens a terminal |
| Show the Folder, Shortcut | After the build. The shortcut is for Linux |

The **Light Shadow Atlas** (the shadows of point and spot lights), **Soft Shadows** and **Anti-Aliasing** always come from Project Settings > Rendering; a profile can't have its own.

**Own values:** the square at the left of a setting is filled when the profile has its own value. Otherwise the setting is dimmed and follows Project Settings. Changing it gives the profile its own value; click the square to go back.

**Without a GPU:** with If Installed, a DX12 game uses the software renderer that is part of Windows. A Vulkan game needs a CPU driver on the player's computer, such as Mesa's on Linux; Windows has none. Drawing with the processor is slow, so the game then draws 3D at half resolution unless the profile says otherwise. With No, the game shows a message and closes. New Windows profiles start with No, Linux ones with If Installed. To try it on a computer with a graphics card, start the game with the environment variable `XG_RENDER_NO_GPU=1`.

**Textures:** Compression and Downscale go to every texture whose Format is From the Build Profile, which is what new textures have. A texture with a format of its own keeps its settings.

| | |
|---|---|
| Automatic, BC | BC1 to BC5, what desktop graphics cards read |
| Uncompressed | RGBA8: exact, and 4 to 8 times larger |
| Downscale | Half is a quarter of the size, Quarter a sixteenth |

The editor and Play Standalone always show these textures as BC at full size. A build makes the profile's versions in `Library/BuildData`, and the next one only makes what changed. Project Settings > Rendering shows the active profile's two settings as well.

**Icon** is an image of the project, best square and at least 256 pixels wide. Other shapes get empty borders. Set it in Project Settings > Game, or per profile. On Windows it's written into the program, and Explorer, the taskbar and the window show it. On Linux the shortcut and the window have it (`icon.png`), because program files there have no icon.

**Several profiles at once:** Ctrl+click adds or removes a profile, Shift+click selects a range, Escape goes back to one. A change goes to all selected profiles. Values that differ show as Mixed and stay as they are until you change them. An outlined define or kit is only in some of them; click it to give it to all. Name and Folder are set one profile at a time. Build, Save, Revert, Duplicate and Remove work on the whole selection. Build leaves out profiles that have something to fix or are for another system.

**Add Profile...** asks for a system and what to start from: Release, Development, No Graphics Card (low quality, half resolution, half-size textures, and it draws with the processor) or a copy of the selected profile. Leave the name empty to take the suggested one.

**Batch Build** builds several profiles side by side, up to four at once (fewer on computers with less than 16 processor threads). Check them at the right of the list, then click Batch Build in Tools. Overview shows how far each one is. Cancel stops one build and the others go on; Cancel Batch stops them all. A profile that can't be built is skipped and named in the Console at the end. Profiles with the same kind of build, defines and kits take turns compiling their scripts. Give each profile a folder of its own, not inside another's; a warning under the button names the ones that clash. The checks are kept for you only. Profiles for another system can't be checked.

**The active profile** is the one Play Standalone and File > Build use. The editor compiles the scripts with the defines of its saved version, so code in `#if CHEATS` runs in the editor when the active profile defines `CHEATS`. Which profile is active is kept for you only.

**Right-click a profile** for its menu. Show Target Folder opens the folder it builds into, once that exists.

**Checks** list what stops a build and what may be wrong, with a button to fix it or to go to the setting. A build saves the profile first.

**Last Build** shows the size by kind and the largest files. **History** lists the last 30 builds of each profile. They're kept in the project's `Library` folder.

## The folder

| File | What |
|---|---|
| `<Name>` or `<Name>.exe` | Starts the game. Double-click it on Windows |
| `Play <Name>.desktop` | Linux only: a shortcut to double-click. It starts the game next to it, so the folder can be moved or shared. If a file manager opens it as text, see [Shortcuts](xge-build-linux.md#shortcuts) |
| `bin/` | Everything the program loads. The game needs it next to the program |
| `bin/<Name>.Player.so` or `.dll` | The scripts, the runtime kits and the managed engine library |
| `bin/xgCore`, `bin/xgPlatform`, ... | Only the engine modules a game needs |
| `bin/msvcp140.dll`, `bin/vcruntime140.dll`, ... | Windows only: the Visual C++ runtime, so players don't have to install it |
| `icon.png` | Linux only: the icon of the shortcut and the window |
| `gameconfig.json` | Which modules to load |
| `bin/<Name>.Player.pdb` or `.so.dbg` | Development builds only: debug symbols of the scripts |
| `gamefiles.json` | The files the build wrote. The next build replaces those and keeps the others |
| `data/` | All of the project's built data. `GameSettings.xgs` holds the window, start scene, version, physics, audio and quality |
| `engine/data/` | The built-in assets |
| `licenses/` | Licence texts of xge and the libraries in the game. Keep them when you share it |
| `player.log` | Written each time the game runs |

**When the folder isn't empty**, it depends on what's in it:

| The folder | What the build does |
|---|---|
| Is new or empty | Builds into it |
| Has an earlier build | Replaces the game's files, including any you changed, and keeps files that you or the game added, such as saves. `player.log` isn't kept |
| Has other files and no built game | Refuses before it changes anything. Checks shows it too |

If the game has a file of its own in the same place as an added one, the game's file wins, with a warning. The same goes for an added DLL next to the program that has the name of one in `bin`, because the game would load it instead. The new build is put together next to the folder and swapped in at the end, so a build that fails or is cancelled leaves the old game as it is. If the game is running, the build fails.

Builds from before there was a `bin` folder change to the new layout the next time you build into them.

## What differs from the editor

- `XGE_EDITOR` isn't defined, and scripts in `Editor` folders are left out.
- NativeAOT can't load assemblies or create code while the game runs (`Assembly.Load`, `Reflection.Emit`).
- Numbers and dates are formatted the same on every computer (invariant culture).
- The scripts and kits are kept whole, so components, fields and `[GameInit]` methods are found by name as in the editor.
- Something a scene can't restore is an error in `player.log`.
- Kits that are C# script modules are left out. Native kits are included.

## How it works

| Piece | Where |
|---|---|
| Running a build | `xgEditor.CoreCLR/editor/play/GameBuilder.cs` |
| Its steps: plan, compiling the scripts, packing | `GameBuildPlan.cs`, `GameScriptPublisher.cs`, `GamePackager.cs` next to it |
| The Build Profiles panel, the checks and the toolbar list | `xgEditor.CoreCLR/editor/profiles/` |
| Profile files, build history, version and console of the Windows program | `xgEditorKit.Managed/game/` |
| The game's native module | `<Name>.Player.csproj`, generated by `ProjectFiles.cs`; settings in `templates/sdk/xge.Player.props` and `.targets` |
| The program of a Windows game: a launcher that runs the engine from `bin/xgGameMain.dll` in the same process | `xgGameLauncher/`, `xgGameMain/` (`xge/xge.cpp` as a DLL) |
| Keeping added files, replacing the folder | `xgEditorKit.Managed/game/GameFolder.cs` |
| Engine files for games | `tools/xgPlayerEngine` (Visual Studio) and `cmake/XGEPlayer.cmake`, into `gameroot/player` |
| Comparison with the editor's build | `tools/verify/xgPlayerVerify/run.sh` |

The native module wraps the built script assembly instead of compiling the scripts again. Scenes store component types as `"Full.Name, Assembly"`, so that assembly has to keep its name.

The .NET runtime version comes from the SDK, or from `XGE_AOT_RUNTIME` when the engine was configured with it. The environment variable `XGE_AOT_RUNTIME` also sets it.

## Future design

- A CPU driver shipped with the game, and texture formats for phones.
- Only the assets a game uses, in one package.
- Play Standalone with the NativeAOT build.
