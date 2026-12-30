# xge command line and config files

> Status: current implementation (2026-12). See the [README](../README.md) for build steps and the [runtime architecture](xge-architecture.md) for how modules run once loaded.

`xge.exe` is the launcher. It reads a config file, creates the main window, starts the engine and loads the module tree the config describes. Everything that differs between the editor, the Project Hub or a game runtime comes from the config file and a few command-line options.

```
xge.exe [--config <file>] [--project <folder> | --new-project <folder>] [--build-game [folder]] [--build-profile <name>] [--no-script-build] [--no-splash]
```

---

## Options

| Option | Argument | Effect |
|---|---|---|
| `--config <file>` | Config file, relative to the **current working directory** or absolute. | Uses this file instead of the default `gameconfig.json` next to `xge.exe`. A missing or unreadable file is an error: xge logs it and exits with code 1. |
| `--project <folder>` | Game project folder, relative to the working directory or absolute. | Opens that project in the editor (overrides `EngineConfig.ProjectPath`). |
| `--new-project <folder>` | Folder to create, relative to the working directory or absolute. | Creates a project there from the template, builds its scripts, then opens it. |
| `--build-game [folder]` | Output folder, relative to the working directory or absolute. Without it, the folder of the build profile. | Builds the open project as a game, then quits. Returns 1 when it fails. See [Building a game](xge-player.md). |
| `--build-profile <name>` | A build profile of the project. | The profile `--build-game` builds, instead of the active one. On its own it builds too. |
| `--no-script-build` | None | Skips the automatic script build when a project opens (same as `"ProjectAutoBuild": false`). The last good build is loaded. |
| `--no-splash` | None | Skips the startup splash (same as `"Splash": false`). |

- Pass either `--project` or `--new-project`, not both. When both appear, the last one wins, but any `--new-project` makes the open a create.
- Unknown arguments are ignored, and so is an option that is missing its value at the end of the line.
- Paths with spaces need quotes: `xge.exe --project "D:\My Games\Space Shooter"`.

---

## Startup order

1. **Config file:** `--config <file>` if given; otherwise `gameconfig.json` in xge.exe's own folder (found through `GetModuleFileNameW`, so the launch folder doesn't matter). A missing **default** file isn't an error: xge warns and continues with built-in settings, which load no modules.
2. **Engine settings:** the `EngineConfig` table is read into the reflected `xg::EngineConfig` (`xgCore/public/xgEngineDef.h`).
3. **Paths:** the command-line paths are made absolute against the current working directory. A relative `EngineConfig.ProjectPath` or `DataPath` is resolved against the **config file's folder**. `--project` / `--new-project` override the project, `--no-script-build` turns `ProjectAutoBuild` off and `--no-splash` turns `Splash` off.
4. **Game settings:** when `DataPath` names a folder holding `GameSettings.xgs` (a built game, see [Game settings](#game-settings-gamesettingsxgs)), its window size and title, render tier, game pipeline, physics settings and start scene replace the config's.
5. **Working directory:** set to xge.exe's folder, because module DLLs and fonts (`../editor/fonts`) are found relative to it.
6. **Window:** created from `WindowTitle`, `WindowWidth` and `WindowHeight`.
7. **Engine:** `Engine::Initialize` runs (the renderer module, the physics module, the engine subsystems). If it fails, xge exits with code -1.
8. **Modules:** the `ScriptModules` table is loaded depth-first in file order, so each parent's `Init` runs before its children load. Then the frame loop runs until the main window closes.

Useful log lines (stdout) to confirm what was loaded:

```
INFO: D:\...\gameroot\bin\gameconfig.json: RendererModule=xgRendererDX12 EditorUI=false ...
INFO: Config: D:\...\gameroot\bin\gameconfig.json
INFO: Project: D:\...\samples\SampleGame
INFO: Module editor.kernel from gameconfig.json (group group.main, dispatch main)
```

| Exit code | Meaning |
|---|---|
| 0 | Normal shutdown (main window closed). |
| 1 | The `--config` file is missing or isn't a valid config, or the game build failed. |
| -1 | `Engine::Initialize` failed. |

---

## Config file format

A config file is JSON with two tables. Table names keep their case. `EngineConfig` keys are PascalCase and module keys are lowercase. Keys are matched exactly first, then ignoring case. Member order is preserved, and it matters for `ScriptModules`.

### `EngineConfig`

| Key | Type | Default | Effect |
|---|---|---|---|
| `RendererModule` | string | empty | Renderer DLL to load, for example `xgRendererDX12` or `xgRendererVulkan`. When it's empty, the UI draws through xgPlatform's SDL GPU fallback (D3D12 on Windows, Vulkan on Linux; no 3D views). Outside Windows, xge uses `xgRendererVulkan` when the renderer isn't there, and the same fallback when there's no Vulkan renderer either. |
| `PhysicsModule` | string | empty | Physics backend DLL, for example `xgPhysicsJolt`. Empty runs without simulation. See [Physics](xge-physics.md). |
| `NavigationModule` | string | empty | Navigation backend DLL, for example `xgNavigationRecast`. Empty finds no paths. See [Navigation](xge-navigation.md). |
| `FixedUpdateHz` | int | `60` | Fixed steps per second (`OnFixedUpdate`, `[GameFixedUpdate]`, physics). |
| `MaxFixedSteps` | int | `4` | The most fixed steps one frame runs; time beyond that is dropped. |
| `JobWorkers` | int | `0` | Worker threads of the job system; 0 is automatic, one less than the processor has. |
| `EditorUI` | bool | `true` | `true` shows the editor shell (title bar, main menu, toolbar, status bar and the dock layout). `false` leaves an empty dockspace with the OS frame, where the registered panels (Console, Hierarchy, ...) still dock. |
| `EditorMultiViewport` | bool | `true` | Panels dragged outside the main window become OS windows. |
| `ProjectPath` | string | empty | Game project to open. A relative path is resolved against the config file's folder. `--project` overrides it. |
| `ProjectAutoBuild` | bool | `true` | Build stale project scripts before loading them. `--no-script-build` sets it to false. |
| `Splash` | bool | `true` | Show the startup splash while modules load. `--no-splash` sets it to false. |
| `FocusPanel` | string | empty | An editor panel (by title, for example `Modules`) to open and focus after startup. |
| `StandalonePanel` | string | empty | An editor panel shown alone: no editor shell, the hub's window frame and only that panel filling the window, and no saved editor layout. Only `Modules` uses it so far (`emptytree.config`). |
| `DataPath` | string | empty | A folder of built data (a project's `Library/Data`), mounted as a resource source; relative to the config file. A built game gets its data this way, and its `GameSettings.xgs` is read from there. |
| `RenderPipeline` | string | empty | The default render pipeline by asset GUID; empty runs the engine's `forward.xrp`. |
| `RenderTier` | string | empty | `low`, `medium` or `high`; empty keeps the renderer's. |
| `RenderScale` | number | 0 | The resolution 3D draws at, relative to its size: 0.25 to 1. 0 is automatic: half without a GPU, full with one. |
| `LightShadowAtlas` | int | 4096 | The edge in pixels of the texture with the shadow maps of point and spot lights, 1024 to 8192; 0 turns those shadows off. An open project and a built game use their own setting. |
| `ShadowResolution` | int | 2048 | The width in pixels of the texture the sun's shadow cascades share, one per view: 1024, 2048 or 4096 (4, 16 or 64 MB). An open project and a built game use their own setting. |
| `SoftwareRendering` | bool | true | Whether to draw with the processor when there's no graphics card: Windows' software renderer for DX12, an installed CPU driver for Vulkan. When it's false, xge exits with an error there. |
| `WindowTitle` | string | `xgEngine` | Main window title. |
| `WindowWidth` | int | `1280` | Initial main window width. The editor goes back to the window it remembers from last time. |
| `WindowHeight` | int | `720` | Initial main window height. |

xge also sets a few hidden fields itself (`ConfigPath`, `StartScene`, `PlayerView`); values for them in a file are ignored.

An optional `PhysicsSettings` table (gravity, solver steps, sleeping, the default material, the layer matrix and the fixed clock, in the same form as `ProjectSettings/Physics.json`) sets the physics world. A `GameSettings.xgs` replaces it.

A file without an `EngineConfig` table is still read as a flat list of these keys, with a deprecation warning.

### `ScriptModules`

The module tree, keyed by module id. Each member's value is either:
- the module path, as a string
- an object with these keys:

| Key | Meaning |
|---|---|
| `path` | Module file, relative to xge.exe's folder. A file with `.CoreCLR.` in its name loads through the CoreCLR host. Other DLLs load through the native host, which handles both plain native DLLs and NativeAOT modules. |
| `group` | Script host group; modules in one group share a host (for example one CoreCLR runtime). Defaults to the parent's group. |
| `dispatchgroup` | The [Dispatch Graph](xge-dispatch-graph.md) group the module's own Update runs in. A name the project has no group for changes nothing. Defaults to the parent's. |
| `paused` | `true` pauses the node after it loads: it and its subtree skip their updates until resumed. |
| `tab` | Editor only (xge ignores it): `"editor"` lists the node and its subtree in the Modules panel's Editor tab. |
| `children` | Child modules, in the same form. |

An entry without a `path` (`{}`, an object with only `children` or `group`, or `null`) is a **null node**: a code-less node that groups children, scopes subsystems and can be paused as a unit. The editor's Modules panel writes configs in this form (Save Config).

Loading rules:
- Members load in file order, depth-first, and each parent is initialized before its children.
- A module that fails to load is logged, and its subtree is skipped.
- Nothing is hard-coded in xge. The editor kernel does reserve the id `editor` for the managed editor module: it removes that module before shutting the UI host down.
- Modules can add children at runtime with `ScriptRuntime.AddScriptModule` (outside a frame update). The editor uses it to load an open project's scripts as `game.project`. The editor's Modules panel starts, stops, restarts, pauses, adds and removes nodes while xge runs; see [runtime architecture](xge-architecture.md#modules-panel).

---

## Shipped configs

### `gameroot/bin/gameconfig.json` (the editor, the default)

```json
{
    "EngineConfig": {
        "RendererModule": "xgRendererDX12",
        "PhysicsModule": "xgPhysicsJolt",
        "EditorUI": true,
        "EditorMultiViewport": true
    },
    "ScriptModules": {
        "editor.kernel": { "path": "xgEditorKernel.dll", "group": "group.main", "dispatchgroup": "main", "children": {
            "game.kernel": { "path": "xgGameKernel.dll", "children": {
                "editor": "xgEditor.CoreCLR.dll"
            } }
        } }
    }
}
```

The NativeAOT test module (`GameDemoModule.dll`) isn't loaded by default; add `"game.demo": "GameDemoModule.dll"` under `game.kernel` in a copy of this file to run it.

### `gameroot/bin/linux.config` (the editor on Linux)

`gameconfig.json` with the Vulkan renderer.

### `gameroot/bin/hub.config` (the Project Hub)

```json
{
    "EngineConfig": {
        "RendererModule": "xgRendererDX12",
        "EditorUI": false,
        "EditorMultiViewport": false,
        "WindowTitle": "xge",
        "WindowWidth": 1100,
        "WindowHeight": 680,
        "Splash": false
    },
    "ScriptModules": {
        "hub": { "path": "xgHub.CoreCLR.dll", "group": "group.main" }
    }
}
```

The hub module starts the UI host itself (no editor kernel). Its project list lives in `%USERPROFILE%\ExtremeFocusGames\XGE\hub.json`. Opening or creating a project starts a separate `xge.exe --project` / `--new-project` with the default config, then the hub closes. The hub's Run Config... runs any config file (with optional renderer and project overrides; it lists the renderers installed next to xge) and keeps a list of recent configs.

### `gameroot/bin/emptytree.config` (the module tree on its own)

The editor tree without a project, shown as the Modules panel alone (`"StandalonePanel": "Modules"`, title "xge - Modules", 1100x700). The hub's Empty Tree button runs it: a place to build a module tree by hand and save it as a config.

### `standalone.config` (Play Standalone)

Play Standalone copies the project's build to `Library/Play/Standalone/run-<time>/` and writes a config there with only `game.kernel` > `game.project`, `EditorUI` and `Splash` off, and `DataPath` pointing at the project's `Library/Data`. Everything else comes from the data folder's `GameSettings.xgs`. The project's runtime kits are copied along, and `runtime-kits.txt` names the ones to load before the scripts start.

**Debug Standalone** (Scene > Play, Shift+F8, or Play and Wait for Debugger in the menu of the arrow beside the toolbar's Play Standalone button) starts the same game, but no script runs until a C# debugger is attached, so breakpoints in `[GameInit]` methods and the start scene's components are hit too. The game's window shows the process to attach to.

- With Visual Studio as the script editor and the project's solution open in it, the editor attaches it. Otherwise attach any .NET debugger to that process yourself (in Visual Studio: Debug > Attach to Process, "Managed (.NET Core, .NET 5+)").
- Enter in the game's window starts it without a debugger.
- The x on the task in the status bar, or closing the window, cancels.

The editor passes the path of a file to the game in `XGE_WAIT_FOR_DEBUGGER`; the game waits while the file exists. Built games ignore it, because their scripts are native code.

---

## Game settings (`GameSettings.xgs`)

The editor writes `Library/Data/GameSettings.xgs` from Project Settings > Game (`ProjectSettings/Game.json`: start scene, window title and size), Project Settings > Physics, the game's render pipeline and tier, and Shadow Resolution, whenever the Game page is applied and before every standalone launch. It's a chunk file (`XGS `: `GSHD` header, `GSTX` title, `GSPH` physics JSON; `xgBase/public/xgGameSettings.h`).

When xge mounts a `DataPath` that holds one, it overrides the config's window, tier, pipeline, shadow resolution and physics, and it sets the start scene: the game module (`game.project`) loads that scene's built data (`Library/Data/Scenes/<guid>.xdn`) at startup. Without `EditorUI`, the main window then shows the main scene camera full size (the player view). The editor has no `DataPath`, so it never reads the file.

---

## Examples

Run these from `gameroot/bin`, or from anywhere using the full path to xge.exe. On Linux the options are the same: `./xge --config linux.config` for the editor, `./xge --config hub.config` for the Project Hub, or the [shortcuts](xge-build-linux.md#shortcuts) the build writes.

```powershell
# Editor (default gameconfig.json next to xge.exe)
.\xge.exe

# Project Hub
.\xge.exe --config hub.config

# Open a project; the scripts are built first if they changed
.\xge.exe --project ..\..\samples\SampleGame

# Open without building (load the last good build)
.\xge.exe --project ..\..\samples\SampleGame --no-script-build

# Create a project from the template, build it and open it
.\xge.exe --new-project "D:\Games\SpaceShooter"

# A config kept somewhere else (relative to the current folder)
cd D:\Work\Configs
D:\XFG\XFGames\XGE\gameroot\bin\xge.exe --config renderer-test.json
```

A config with a project set inside it (`ProjectPath` is relative to this file's folder):

```json
{
    "EngineConfig": { "RendererModule": "xgRendererDX12", "ProjectPath": "..\\..\\samples\\SampleGame" },
    "ScriptModules": {
        "editor.kernel": { "path": "xgEditorKernel.dll", "group": "group.main", "children": {
            "game.kernel": { "path": "xgGameKernel.dll", "children": { "editor": "xgEditor.CoreCLR.dll" } }
        } }
    }
}
```

A runtime-only tree without the editor: no editor kernel, so no UI. The window shows only what the modules render.

```json
{
    "EngineConfig": { "RendererModule": "xgRendererDX12", "WindowTitle": "Game Demo" },
    "ScriptModules": {
        "game.kernel": { "path": "xgGameKernel.dll", "group": "group.main", "children": {
            "game.demo": "GameDemoModule.dll"
        } }
    }
}
```

---

## Visual Studio

`xgEngine/xgHub.CoreCLR/Properties/launchSettings.json` defines two launch profiles. Set **xgHub.CoreCLR** as the startup project, and its Start button gets a dropdown:

| Profile | Runs |
|---|---|
| XGE (default config) | `xge.exe` (the editor) |
| XGE Project Hub | `xge.exe --config hub.config` |

Both start `$(TargetDir)xge.exe` in `gameroot/bin` with native debugging enabled.
