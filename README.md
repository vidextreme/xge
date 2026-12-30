![xfg xge](docs/xge-logo.png#gh-dark-mode-only)
![xfg xge](docs/xge-logo-white.png#gh-light-mode-only)

# 🎮 XGE — Cross-Game Engine

A work-in-progress, modular C++20 engine focused on **foundational architecture** and **clean systems engineering** rather than production features. XGE explores a hierarchical module runtime, reflection-driven data, and dual-runtime C# scripting (CoreCLR + NativeAOT) behind a stable C ABI.

> **Work in progress.** Windows (MSVC, .NET 10) is the main platform. The editor also builds and runs on Linux, with the Vulkan renderer. Expect APIs to change.

## Contents

- [Highlights](#highlights)
- [Status](#status)
- [Getting started](#getting-started)
- [Architecture](#architecture)
- [A taste of the API](#a-taste-of-the-api)
- [SampleGame](#samplegame)
- [Repository structure](#repository-structure)
- [Documentation](#documentation)
- [Roadmap](#roadmap)
- [License](#license)

---

## Highlights

- **HSM (Hierarchical Script Modules):** every module (native DLL, CoreCLR or NativeAOT) is a node in one ScriptTree with deterministic parent → child updates. The editor's Modules panel starts, stops, restarts, pauses, steps, adds and removes nodes while xge runs, and saves the tree back as a config.
- **Scoped subsystems:** services are registered per module and resolved by walking up the tree, so children inherit or override them.
- **Dual C# scripting:** CoreCLR for the editor, NativeAOT for the runtime, both behind the same `ScriptModule` interface.
- **Physics:** a backend-neutral `PhysicsSystem` with a Jolt backend DLL, rigid bodies and colliders (primitives, convex hulls and triangle meshes cooked from models) as data components, a fixed update clock, contacts, triggers and queries. See [Physics](docs/xge-physics.md).
- **Navigation:** pathfinding in 3D and 2D over navmeshes baked from colliders, with agents that avoid each other, links for jumps, area costs, moving obstacles, and grid paths for tile games. See [Navigation](docs/xge-navigation.md).
- **Audio:** a backend-neutral `AudioSystem` with a miniaudio backend DLL, audio events with variations, a mixer, 3D sources, walls that muffle sound by physics material, reverb zones and portals. See [Audio](docs/xge-audio.md).
- **Choreo Graph:** a node graph that directs actors: which Steps run and when, with the Steps written in C#, named slots, a Blackboard, signals, a preview in edit mode and breakpoints. See [Choreo Graph](docs/xge-choreo-graph.md).
- **Game UI:** UI Documents for layout and values, UI Themes for the look, and Choreo Graphs for what happens on screen. With a UI Designer, a UI Theme Editor, bindings to C# components, keyboard and gamepad focus, UI in the world and on textures, and text in Arabic, Hebrew, Thai and Hindi. See [Making game UI](docs/xge-ui.md).
- **Render graph:** one graph per frame on DX12 and Vulkan, with culling, barrier planning, aliased transient memory and parallel recording. Native modules and C# scripts add their own passes as render features with slots and settings, and pipeline assets arrange them without code. See [Render graph](docs/xge-rendergraph.md).
- **Reflection codegen:** a Tree-sitter tool (`xgReflectGen`) generates type schemas from `XG_SERIALIZABLE` / `XG_FIELD` / `XG_ENUM` markers, used for JSON, message codecs and C# enums.
- **Config-driven module tree:** `gameconfig.json` (or any file passed with `--config`) describes the engine settings and the whole module tree, so the editor, the Project Hub and a game runtime are just different configs.
- **Immediate UI kit:** `xgImUIKit` wraps Dear ImGui (docking + multi-viewport) behind a C ABI with C++ and C# wrappers, including Unity-style layout groups. It draws through the engine renderer or an SDL GPU fallback.
- **Data pipeline:** assets keep stable GUIDs in their metadata, build in the background into a disposable, GUID-addressed `Library/`, and reach the GPU through a shared, ref-counted resource system with async loads and live reload on rebuild. Materials, archetypes and scenes are authored in dedicated editors.
- **Prefabs:** `.xcf` prefabs with variants and nested prefabs, per-instance overrides shown by layer (instance, variant, nested) right on the Inspector's fields, Apply/Revert, and a Prefab Editor. At runtime `xg.Prefab` loads and spawns them, or spreads a spawn over frames with awaitable operations. See [Prefabs](docs/xge-prefabs.md).
- **Game projects:** Unity-style project folders whose C# scripts are compiled into a separate solution and loaded into the editor. The Project Hub creates, opens and lists them, and Play Standalone runs the project's build in its own xge process with its game settings and start scene.
- **Stable ABI:** cross-DLL interfaces are pure virtual and append-only, and only C types and function pointers cross module boundaries.

---

## Status

| Area | Status | Notes |
|---|---|---|
| ScriptTree / HSM | 🟢 Working | Native, CoreCLR and NativeAOT modules load into one tree. Null (code-less) nodes, pause and step per subtree, and start/shutdown/restart/removal at runtime. |
| Modules panel | 🟢 Working | The live module tree with Game and Editor tabs: lifecycle actions (Start, Shutdown, Restart, Pause/Resume, Step), Run Module..., Null Node..., Remove..., Save Config..., live update timings, host chips and status dots, a details pane and a Console scoped to the selected module. System nodes are locked. See [runtime architecture](docs/xge-architecture.md#modules-panel). |
| Scoped subsystems | 🟢 Working | Lookup walks up the tree; the closest ancestor wins. |
| Messenger / routes | 🟢 Working | `Direct`, `ChildrenOf`, `ParentOf`, `SiblingsOf`, `Filtered`, `SendToAll`. The managed route API is still incomplete. |
| Codec registry | 🟡 Partial | JSON and binary codecs work for numbers and bools; string fields need work. |
| Reflection (`xgReflectGen`) | 🟡 Partial | bool / int / uint / float / `const char*` fields and enums. No arrays or nested types yet. |
| Config + command line | 🟢 Working | An `EngineConfig` table (read through reflection) and a `ScriptModules` tree. `--config`, `--project`, `--new-project`, `--no-script-build`, `--no-splash`. Built games read their settings from `GameSettings.xgs` in their data folder. See [command line](docs/xge-command-line.md). |
| Actors & components (C#) | 🟢 Working | `Actor.Create`, `AddComponent` (any object, including existing instances), `GetComponent` / `RemoveComponent` / `GetComponentInChildren`, `MoveComponent` / `CopyComponent`, `Clone`, `Find`, `Destroy` (takes the subtree, now or after a delay). Active and inactive actors (`SetActive`, `OnActivated` / `OnDeactivated`): native pools keep active elements packed first, so inactive actors cost systems nothing. Optional `IComponent` callbacks and `Component` base class. Behaviour updates use **CRTP** (`IComponentUpdate<T>`, one function-pointer loop per type). **Data components** (`ComponentDataSet<T1..T4>`) keep blittable structs in native pools reached by `ref`; **data updates** (`IComponentDataUpdate<TSelf, TWrite, TRead...>`) run over a whole pool inline or as parallel job ranges, with command buffers for deferred changes. Data survives hot reload (with layout migration) and play mode restores it. Fixed updates (`IComponentFixedUpdate<T>`, `[GameFixedUpdate]`). Inspector attributes (`[NotchTags]`, `[Range]`, `[ColorField]`, `[InspectorButton]`, ...), curve fields with draggable keys, custom property drawers, `IDrawGizmos` gizmos and component tools in editor scripts. Scheduling groups by declared access is planned. See [Actors and components](docs/xge-components.md). |
| SceneGraph & transforms (native) | 🟢 Working | ActorIDs are global 64-bit IDs; the root tree graph holds hierarchy and names, and destroying an actor destroys its subtree with destroy notifications. `ComponentDataRegistry` keeps one packed pool per data type with change versions; `TransformSystem` adds optional transforms (local pose in the `"xg.Transform"` pool, world matrices from the tree, keep-world reparenting). |
| Logging | 🟢 Working | Engine-owned logger shared by every module; Unity-style C# `Debug` (`Log`, `LogWarning`, `LogError`, …). |
| Math | 🟢 Working | Native (`xgBase/math`) and pure C# managed math with parity tests: vectors (incl. `Vec3d`, `Vec4Int`), quaternions, dual quaternions, 2x2/3x3/4x4 matrices, curves and splines (Bezier, Hermite, Catmull-Rom, B-spline, arc length), noise, polygons and convex hulls, camera math, AABB/sphere/ray shapes with ray casts (hit point and normal), easing, random, statistics, packing, colour. Test suites in `tools/verify/`. |
| Physics | 🟡 Working, early | `PhysicsSystem` with the `xgPhysicsJolt` backend (Jolt 5.7.0): `RigidBody`, `ColliderShape` (box, sphere, capsule, cylinder), `ColliderMesh` (convex hull or triangle mesh per model, mesh or submesh, set up in the Model Editor's Collision tab), physics materials, zones, layers, contacts and triggers, ray casts and overlaps, play mode reset, gizmos. Bodies, colliders and joints on archetype elements. A character controller is planned. See [Physics](docs/xge-physics.md). |
| Navigation | 🟡 Working, early | `NavigationSystem` with the `xgNavigationRecast` backend (Recast and Detour): `NavSurface` with Bake, `NavAgent`, `NavLink`, `NavObstacle`, `NavArea`, agent types and area costs in Project Settings, the XZ and XY planes, tile rebuilds during play, `NavGrid`. Flying agents and automatic jump links are planned. See [Navigation](docs/xge-navigation.md). |
| Audio | 🟡 Working, early | `AudioSystem` with the `xgAudioMiniaudio` backend: clips and streaming, audio events with variations (Audio Events editor), `AudioSource` and `AudioListener`, buses and voice limits (Audio Mixer), occlusion and transmission through physics materials, `ReverbZone`, `AudioPortal`, the Audio panel and a level meter in the status bar. FMOD and Wwise backends and HRTF are planned. See [Audio](docs/xge-audio.md). |
| Choreo Graph | 🟡 Working, early | Choreo Graph Editor, `ChoreoDriver`, Steps as classes or `[Step]` functions, Step assets, compositions, slots, Blackboard, signals, subpages, preview, live values and breakpoints. More Steps, graphs in graphs and network play are planned. See [Choreo Graph](docs/xge-choreo-graph.md). |
| Game UI | 🟡 Working, early | `UIDocument` with `.xui` documents (rows, columns, grids, lists, scroll areas, nested documents), `.xuw` themes with tokens, styles and states, bindings and events, a Choreo Graph per document, gradients, shadows, masks and background blur, screen, world and render texture UI, right to left layout and fallback fonts. UI Designer and UI Theme Editor. A timeline and sprite atlases are planned. See [Making game UI](docs/xge-ui.md). |
| Immediate UI kit (`xgImUIKit`) | 🟢 Working | Panels, menus, widgets, virtualized lists, modals, layout groups (`Gui.Horizontal`/`Vertical`/`FlexibleSpace`), FreeType fonts (Noto), per-monitor DPI. Multi-viewport on DX12 and SDL GPU. |
| Editor UI | 🟡 Partial | Editor shell (`EditorUI: true`: main menu, toolbar, status bar, dock layout) with real panels: Scene and Game (render views drawing the scene's meshes and objects; the Game view renders through the main `Camera` component), Hierarchy (grouped by scene, with create, rename and delete), Inspector (drawn by Unity-style property drawers; read-only previews of scripts, shaders and Markdown documents), Console, Navigator, Tools, Modules, Material Editor, Archetype Editor, Model Editor, Pipeline Editor, UI Designer, UI Theme Editor and the Frame panel. Right-click context menus open at the cursor; tools add entries by implementing `IContextMenuTool` (the Navigator's asset and create menus use it). Asset names are shown without their file extensions; Rename is a shared dialog ("Rename Texture", with the item's thumbnail) that keeps the extension. |
| Game projects | 🟡 Working, early | Create and open project folders (`--project`, `--new-project`), auto-build the C# scripts, and load them into the editor as `game.project`. Scripts under `Editor` folders build into a separate editor-only assembly (property drawers, tools). Create Script generates a script from engine or project base types; double-clicking a script opens it in Visual Studio, VS Code, Rider or the system default. Project Settings > Game sets the start scene and window. Next: player packaging and a NativeAOT player build. |
| Project Hub | 🟢 Working | Double-click `gameroot\bin\xgHub.lnk` (written by the build) or run `xge.exe --config hub.config`: add, create, open and remove projects, with a preview image per project. Projects open without a console window; each row has an "Open with console" button. Empty Tree opens the Modules panel on its own, and Run Config... runs any config file with overrides and remembers recent ones. |
| Renderers (DX12, Vulkan) | 🟢 Working | One codebase (`xgRenderGraph`) over an internal bindless RHI: both backends have the same features and matching captures. Swap chains for every UI window, offscreen render views, BC/RGBA textures with mips, meshes, project surface shaders and materials, lights with sun shadows, HDR with an output transform, forward and deferred base pipelines, instanced draws over a bindless GPU scene, render textures, readback (thumbnails). |
| Render graph | 🟢 Working | Versioned resources, pass culling, sorted and instanced draw batches, barrier plans, compile cache, aliased transient heaps, parallel recording, history textures. Render features from C++ and C# (raster and compute passes, slots, settings), no-code features, `.xgp` pipeline assets with quality tiers and a Pipeline Editor, moods and Mood Zones, and a Frame panel with GPU timings and the frame graph. Async compute, GPU-driven geometry and ray tracing are planned. See [Render graph](docs/xge-rendergraph.md). |
| Jobs / threading | 🟡 Partial | `JobSystem` runs worker and main-thread jobs with dependencies; asset builds, resource loads and large data updates use it. Module thread affinity (dispatch groups) is still planned. |
| Resources and assets | 🟢 Working | GUID metas with item tables and name trees, chunk files, a background `Library/` pipeline with manifests, import tags and cancellation, and a shared runtime resource system with async loads and live reload. See [Data and assets](docs/xge-data.md). |
| Textures, meshes | 🟢 Working | PNG/BMP to BC1/3/4/5 or RGBA8 with mips; FBX static meshes and hierarchy (ufbx). `MeshRenderer` draws a model with a material. |
| Shaders, materials | 🟢 Working | Project HLSL surface shaders with slot annotations compiled by DXC for both backends; `.xcm` materials with a Material Editor (live preview, colour pickers, texture pickers) and generated thumbnails. Built-in shaders, materials, primitive meshes and textures (`gameroot/engine/assets`) are ordinary assets that projects reference by GUID; broken materials draw a magenta error material. |
| Archetypes | 🟡 Working, early | `.xco` trees of meshes and proxies joined by Jointers (fixed, hinge, slider and other joints), drawn by `ArchetypeDriver`; Composition Actors with authored components; an Archetype Editor with a live preview and in-place material editing. Physics per element, played in the editor with Simulate. Animation is planned. See [Archetypes and the Archetype Editor](docs/xge-archetype-editor.md). |
| Scenes | 🟢 Working | `.xcs` scenes save the actors set up in the editor (hierarchy, transforms, components and values, active flags, prefab instances with their overrides, composition overrides). File menu, Hierarchy authoring, last scene reopened. Built scenes load at once or over several frames (`SceneLoader.LoadAsync`). Additive loading is prepared in the data model. See [Scenes](docs/xge-scenes.md). |
| Prefabs | 🟢 Working | `.xcf` prefabs: Convert to Prefab (one actor or a selection, saved to a chosen folder), variants, nested prefabs with loop checks, instance overrides (fields, components, actors, names, parents, order, active) with layer-coloured field marks, Apply/Revert, Unpack, Parameters and Locks, a Prefab Editor and thumbnails. Builds to `Library/Data/Prefabs`. Runtime `Prefab.Load`/`Spawn`/`Capture` and async `LoadAsync`/`SpawnAsync` (awaitable `Operation`, a per-frame budget, roots held inactive until complete). Edits and applies can be undone. See [Prefabs](docs/xge-prefabs.md). |
| Network replication | ⚪ Planned | |
| Hot reload | 🟢 Working | Saving a script (or Assets > Build Scripts / the toolbar button) rebuilds the project in the background and swaps the new scripts in without restarting the editor. Actors and their component field values are kept; a failed build leaves the old scripts running. |
| Play mode | 🟢 Working | Toolbar transport capsule: Play in Editor (becomes Pause), +1 (step one frame while paused), Stop, and Play Standalone (copies the current build and runs it in a separate xge process without the editor, opening the start scene full-window through the main camera). Debug Standalone (Shift+F8) does the same but waits for a C# debugger before any script runs, and attaches Visual Studio when it has the project open. Component updates run only while playing (in every module), and the project's scripts are paused outside play. Everything changed during play is temporary: Stop restores the actors and component values from before Play and removes actors spawned during play. Works with or without a project. A green (playing) or amber (paused) outline frames the dock area. |

---

## Getting started

### Requirements

- Windows 10/11 x64: Visual Studio 2026 with the C++ desktop workload (toolset v145)
- Linux x64: GCC, CMake 3.25+, Ninja and SDL3 3.4+ (see [Building on Linux and WSL](docs/xge-build-linux.md))
- .NET 10 SDK

### Build

Build the full solution `xgEngine/XGE.slnx` (Debug x64) from Visual Studio, or from PowerShell:

```powershell
cd xgEngine
& (vswhere -latest -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe") XGE.slnx -restore -m -p:Configuration=Debug -p:Platform=x64 -v:minimal -nologo
```

The NativeAOT publish of `GameDemoModule` needs `C:\Program Files (x86)\Microsoft Visual Studio\Installer` (for `vswhere.exe`) on `PATH` when MSBuild is started from a plain shell.

On Linux, with the packages from [Building on Linux and WSL](docs/xge-build-linux.md):

```bash
cmake -S xgEngine -B build -G Ninja -DCMAKE_BUILD_TYPE=Debug
cmake --build build
```

Binaries go to `gameroot/bin`.

### Run

```powershell
cd gameroot\bin
.\xge.exe                                         # editor
.\xge.exe --config hub.config                     # Project Hub (or double-click xgHub.lnk: no console window)
.\xge.exe --project ..\..\samples\SampleGame      # open a game project in the editor
.\xge.exe --new-project D:\Games\SpaceShooter     # create a project from the template, then open it
```

On Linux, double-click **XGE Editor** or **XGE Hub** in the repository root (written by the build), or run `./xge --config linux.config` or `./xge --config hub.config` from `gameroot/bin`. The options are the same. If a double click opens the shortcut as text, see [Shortcuts](docs/xge-build-linux.md#shortcuts). The Vulkan renderer draws there, on a GPU or on the CPU.

By default xge reads `gameconfig.json` next to `xge.exe`, wherever it's started from. The config has two tables: engine settings, and the module tree to load:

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

| `EngineConfig` key | Meaning |
|---|---|
| `RendererModule` | Renderer DLL, `xgRendererDX12` or `xgRendererVulkan`. Empty uses the SDL GPU fallback (no 3D views). |
| `PhysicsModule` | Physics backend DLL, `xgPhysicsJolt`. Empty runs without simulation. |
| `AudioModule` | Audio backend DLL, `xgAudioMiniaudio`. Empty runs without sound. |
| `NavigationModule` | Navigation backend DLL, `xgNavigationRecast`. Empty runs without navmeshes. |
| `FixedUpdateHz`, `MaxFixedSteps` | Fixed update rate (default 60) and the most fixed steps per frame (default 4). |
| `EditorUI` | `true` shows the editor shell (title bar, main menu, toolbar, status bar and the dock layout); `false` shows an empty dockspace, where the panels still dock. |
| `EditorMultiViewport` | Panels dragged outside the main window become OS windows. |
| `ProjectPath`, `ProjectAutoBuild` | Project to open (relative to the config file) and whether to build its scripts first. |
| `FocusPanel`, `StandalonePanel` | A panel to open and focus after startup; a panel shown alone without the editor shell (`Modules`). |
| `DataPath`, `RenderPipeline`, `RenderTier` | Built data folder for a game run (with its `GameSettings.xgs`), pipeline and quality tier. |
| `Splash` | Show the startup splash. |
| `WindowTitle`, `WindowWidth`, `WindowHeight` | Main window title and size. |

The [command-line reference](docs/xge-command-line.md) covers every option, the `ScriptModules` format, the startup order and more config examples.

Module entries without a `path` are null nodes, `"paused": true` starts a node paused, and `"tab": "editor"` lists it in the Modules panel's Editor tab.

In Visual Studio, set **xgHub.CoreCLR** as the startup project. Its Start button then offers the profiles **XGE (default config)** and **XGE Project Hub**.

---

## Architecture

```
xgBase         → Base types, macros, logging, JSON, reflection, math, UI draw/render-target interfaces (static lib)
xgPlatform     → SDL3 windows and events, secondary OS windows, file dialogs, image loading, SDL GPU UI fallback, Win32 files
xgCore         → Engine runtime: ScriptTree, subsystems, Messenger, codecs, ActorRegistry, PhysicsSystem, logger
xgRenderGraph  → Internal RHI, render graph, base pipelines and render features, shared by both renderers (static lib)
Renderers      → DX12 (D3D12MA) and Vulkan (VMA, volk) devices over xgRenderGraph; xgShaders holds the built-in HLSL
Physics        → xgPhysicsJolt (Jolt Physics backend DLL)
Navigation     → xgNavigationRecast (Recast and Detour backend DLL)
Script hosts   → CoreCLR (hostfxr), Native + NativeAOT (xgScriptNative, also the C exports for managed code)
Game UI        → xgUI (retained game UI: layout, text, input, styles, animation; static lib)
Kernels        → xgEditorKernel (editor UI wiring), xgGameKernel (scene graphs, actor exports)
UI kit         → xgImUIKit (immediate-mode UI, the only Dear ImGui user), xgImUIKit.Managed (C#)
Kits           → xgSharedKit, xgEditorKit (UIHostSession), xgSharedKit.Managed (C# runtime, actors, Debug),
                 xgEditorKit.Managed (C# editor API: PropertyDrawer, SerializedProperty)
Managed apps   → xgEditor.CoreCLR (editor panels, projects), xgHub.CoreCLR (Project Hub)
Templates      → Game project template and SDK props/targets, installed to gameroot/sdk
xge            → Launcher: config file + command line → window, engine, module tree
```

### Module tree at runtime

xge doesn't hard-code any module: it loads the `ScriptModules` tree of the config file, depth-first in file order. The default `gameconfig.json` gives the editor tree. When a project is open, the editor adds the project's scripts at runtime:

```
root                      (engine subsystems)
└── editor.kernel         (xgEditorKernel.dll, native, UI host)
    └── game.kernel       (xgGameKernel.dll, native, scene graphs, actor exports)
        ├── editor        (xgEditor.CoreCLR.dll, CoreCLR, Console, Hierarchy, project service)
        └── game.project  (<Name>.CoreCLR.dll, CoreCLR, the open project's scripts; added at runtime)
```

The NativeAOT test module (`GameDemoModule.dll`) is loaded only by scratch configs. Play Standalone writes a game-only tree (`game.kernel` > `game.project`).

`hub.config` loads a single module, which runs the UI host itself:

```
root
└── hub   xgHub.CoreCLR.dll   CoreCLR   Project Hub
```

A module can add modules with `ScriptRuntime.AddScriptModule(id, path, parentId, group)`, outside a frame update. See the [command-line reference](docs/xge-command-line.md#scriptmodules) for the config format.

### Frame loop

`Engine::Run` measures the frame delta (steady clock, capped at 0.25 s), polls window events, updates the ScriptTree (every module, parent before child; paused subtrees skip), updates actors and their components per module, runs the fixed steps (fixed updates, then the physics step), then propagates transforms and renders.

---

## A taste of the API

### Subsystems

```cpp
struct SceneGraphFactory : public Subsystem {
    XG_DECLARE_BASE_SUBSYSTEM(SceneGraphFactory)
};

class SceneGraphFactoryImpl : public SceneGraphFactory {
    XG_DECLARE_SUBSYSTEM(SceneGraphFactoryImpl, SceneGraphFactory)
};

engine->RegisterSubsystem(module, new SceneGraphFactoryImpl());       // scoped to module and its children
auto* factory = engine->GetSubsystem<SceneGraphFactory>(module);      // closest ancestor wins
```

### Messages

```cpp
Messenger* messenger = engine->GetSubsystem<Messenger>(this);
messenger->Send(msg, Route::Direct("game.demo"));
messenger->Send(msg, Route::ChildrenOf("editor.kernel"));
messenger->SendToAll(msg);
```

### Reflection

```cpp
XG_SERIALIZABLE()
struct EngineConfig
{
    XG_DECLARE_TYPE_NAME(EngineConfig);

    XG_FIELD()
    const char* RendererModule = nullptr;

    XG_FIELD()
    bool EditorUI = true;

    XG_FIELD()
    const char* WindowTitle = nullptr;

    XG_FIELD()
    int WindowWidth = 1280;
    // ...
};

const TypeSchema* schema = engine.GetTypeRegistry()->Get(EngineConfig::TypeName);
ReadReflected(json, *schema, &config, strings, "EngineConfig");   // reads the "EngineConfig" table
```

### C# components and logging

```csharp
public class EnemyComponent : IComponentUpdate<EnemyComponent>
{
    public float ElapsedTime;
    public static void OnUpdate(EnemyComponent c, float dt) => c.ElapsedTime += dt;
}

var enemy = Actor.Create("enemy").AddComponent<EnemyComponent>();
Debug.Log("enemy spawned");

public struct Spin : IComponentData { public float Angle, Speed; }

public class Spinner : ComponentDataSet<Spin>, IComponentDataUpdate<Spinner, Spin>
{
    // Every Spin element in a dense loop, split across job workers when the pool is large.
    public static void OnDataUpdate(ref Spin s, in DataUpdateContext ctx) => s.Angle += s.Speed * ctx.DeltaTime;
}
```

`OnUpdate` is static and resolved through CRTP, so each component type is updated by a direct call through one function pointer per type. That keeps it devirtualized and NativeAOT-friendly.

### Prefabs

```csharp
public sealed class Spawner : Component
{
    public PrefabRef Enemy;                      // picked in the Inspector

    public async void SpawnWave()
    {
        Prefab enemy = await Enemy.LoadAsync();  // read on a job worker, cached
        for (int i = 0; i < 10; i++)
            await enemy.SpawnAsync(new Vector3(i * 2, 0, 0), Quaternion.Identity);   // spread over frames
    }
}

Actor copy = player.Clone();                     // same parent, same pose
Prefab snapshot = player.Capture();              // spawn it again later
door.SetActive(false);                           // no updates, draws or physics until reactivated
```

### Audio

```csharp
public sealed class Blaster : Component
{
    public AudioEvent Shot;                      // picked in the Inspector

    public void Fire() => Shot.Play(Actor);      // 3D, follows the actor; one of its variations each time
}

Audio.PlayOneShot("Explosion", position);        // by name, at a point
AudioPlay music = Audio.Play("MenuMusic");
music.Stop(fadeSeconds: 1.5f);
AudioMixer.SetVolume("Music", 0.5f);             // an options menu
```

Walls muffle 3D sounds by their physics material, reverb zones give rooms an echo, and portals carry sound through doorways. More samples are in [Audio](docs/xge-audio.md#code-samples).

![The AudioRooms sample in play mode](docs/images/audio-rooms.png)

### Game UI

```csharp
[RequireComponent(typeof(UIDocument))]
public sealed class RewardWindow : Component
{
    public int Reward = 250;                     // a text of the document shows "+{Self > RewardWindow.Reward}"
    public bool IsBig => Reward >= 500;          // turns on the state "Big" of its style

    public void Show() => GetComponent<UIDocument>()?.Open();

    [Step("Give Reward")]                        // a node in the document's Choreo Graph, after the Collect button
    public static void Give(SlotRef<UIDocument> document) =>
        Debug.Log($"+{document.Object.Actor.GetComponent<RewardWindow>()!.Reward} coins");
}
```

The document says what is on the screen, the theme how it looks, and the graph what happens when it opens, is used and closes. [Making game UI](docs/xge-ui.md) builds this window step by step.

| | |
|---|---|
| ![The main menu of Katamari Demo-see](docs/images/ui-katamari-menu.png) | ![The size, the clock and the keys during a level](docs/images/ui-katamari-hud.png) |
| ![The pause menu](docs/images/ui-katamari-pause.png) | ![The results of a level](docs/images/ui-katamari-complete.png) |

---

## SampleGame

`samples/SampleGame` has a scene for each feature (archetypes, physics, lights, audio, Choreo Graph, game UI) and a small game that uses them together: **Katamari Demo-see**. Roll a ball through an obstacle course, and it grows by everything that sticks to it.

![The ball in level 1, on its way to the first gate](samples/SampleGame/ProjectSettings/project-thumb.png)

```powershell
cd gameroot\bin
.\xge.exe --project ..\..\samples\SampleGame
```

Open `Assets/Scenes/MainMenu` and press **Play**.

The project also links two kits from `samples/SampleKits`:

- **DLCFun** adds a second level with boost pads, magnets, crumbling tiles and moving platforms, the way a DLC would. The game runs without it too.
- **EditorTools** adds level building tools to the editor, such as the Track Builder.

[SampleGame and the Sample Kits](docs/xge-samplegame.md) explains the scenes, the game's scripts and the kits, with tutorials for adding a toy, a mechanic, a track, a level and a kit of your own.

---

## Repository structure

```
XGE/
├── docs/                     # Architecture, command line, design notes, diagrams
├── gameroot/                 # Runtime deployment root
│   ├── bin/                  # xge.exe, engine and module DLLs, gameconfig.json, hub.config, emptytree.config
│   ├── editor/               # Editor assets (Noto/DejaVu fonts, icon)
│   ├── coreclr/              # Bundled .NET runtime for the CoreCLR host
│   └── sdk/                  # Game project SDK and template, installed by the build (generated)
├── samples/                  # SampleGame, and the kits it links (SampleKits)
└── xgEngine/                 # Engine source (XGE.slnx)
    ├── 3rdparty/             # SDL3, Dear ImGui (docking), FreeType, nlohmann/json, DirectXMath, Tree-sitter, Jolt Physics, Recast Navigation, ufbx, D3D12MA, VMA, volk, DXC, Yoga, HarfBuzz, SheenBidi, ICU (Thai word list), miniaudio, SMAA
    ├── templates/            # Game project template (GameProject/) and SDK props/targets (sdk/)
    ├── tools/xgReflectGen/   # Reflection code generator
    ├── tools/verify/         # Math test suites (native + managed), ImUIParity.ps1
    ├── xgBase/               # Base types, macros, logging, JSON, reflection, math, platform interfaces
    ├── xgPlatform/           # SDL3 windows, dialogs, images, SDL GPU UI fallback, Win32 files
    ├── xgCore/               # Engine runtime
    ├── xgUtility/            # SDL ⇄ xgEvent helpers
    ├── xgRenderGraph/        # Internal RHI, render graph, base pipelines, render features (static lib)
    ├── xgRendererDX12/       # DirectX 12 renderer module (device over xgRenderGraph)
    ├── xgRendererVulkan/     # Vulkan renderer module (device over xgRenderGraph)
    ├── xgShaders/            # Built-in HLSL shaders, compiled by DXC to DXIL and SPIR-V
    ├── xgPhysicsJolt/        # Jolt Physics backend module
    ├── xgNavigationRecast/   # Recast navigation backend module
    ├── xgUI/                 # Game UI: layout, text shaping, input, styles, animation (static lib)
    ├── xgScriptCoreCLR/      # CoreCLR script host
    ├── xgScriptNative/       # Native / NativeAOT script host + C exports (projects, UI host, dialogs)
    ├── xgImUIKit/            # Immediate-mode UI kit (Dear ImGui + FreeType, C ABI, C++ wrapper)
    ├── xgImUIKit.Managed/    # C# bindings for xgImUIKit (Gui, Painter, Panel, layouts, modals)
    ├── xgEditorKernel/       # Editor kernel module (UI host, editor wiring, test panels)
    ├── xgGameKernel/         # Game kernel module (scene graphs, actor API)
    ├── xgSharedKit/          # Shared native editor/runtime library
    ├── xgSharedKit.Managed/  # Shared C# library (runtime, actors, components, math, Debug, UIHost)
    ├── xgEditorKit/          # Editor static library (UIHostSession)
    ├── xgEditorKit.Managed/  # C# editor API for editor scripts (PropertyDrawer, SerializedProperty, EditorGUI)
    ├── xgEditor.CoreCLR/     # Managed editor module (panels, editors, Modules panel, projects, play mode)
    ├── xgHub.CoreCLR/        # Project Hub module
    ├── GameDemoModule/       # NativeAOT test module
    └── xge/                  # Launcher executable
```

---

## Documentation

- [SampleGame and the Sample Kits](docs/xge-samplegame.md) — the sample scenes, how Katamari Demo-see works, the DLCFun and EditorTools kits, and tutorials
- [Building on Linux and WSL](docs/xge-build-linux.md) — packages, copying the source into WSL, the CMake build, running the editor through WSLg, troubleshooting
- [Building a game](docs/xge-player.md) — a folder that runs without .NET or the editor: how to build it, what's in it, what differs
- [Command line and config files](docs/xge-command-line.md) — xge options, startup order, `EngineConfig` and `ScriptModules`, shipped configs, game settings, examples
- [Runtime architecture](docs/xge-architecture.md) — HSM, the Modules panel, scoped subsystems, script hosts, UI host, Messenger, reflection, logging
- [SceneGraph and actors](docs/xge-scenegraph.md) — ActorRegistry, the actor tree, destroy listeners, node mixins
- [Actors and components (C#)](docs/xge-components.md) — Actor API with examples (hierarchy, active flag, components, move/copy, clone, spawn, deferred changes, references), components, Inspector attributes (notch tags, ranges, colours, buttons), property drawers, gizmos, component tools, Transform, data components and parallel data updates
- [Native component data](docs/xge-components2.md) — ComponentDataRegistry pools, TransformSystem, cross-module use
- [Hybrid component sample](docs/xge-component-sample.md)
- [Data and assets](docs/xge-data.md) — asset GUIDs and metas, the Library pipeline, chunk files, runtime resources, textures, meshes, shaders, materials, archetypes, collision data, game settings
- [Physics](docs/xge-physics.md) — the PhysicsSystem and Jolt backend, configuration, frame order, rigid bodies and colliders, fixed updates, contacts, queries
- [Navigation](docs/xge-navigation.md) — baking navmeshes, agents, links, obstacles, areas, path queries, 2D, grids
- [Choreo Graph](docs/xge-choreo-graph.md) — the editor panel, compositions, writing Steps and conditions, signals, playing from code, preview and debugging
- [Making game UI](docs/xge-ui.md) — a reward window from start to finish, themes, layout, bindings and events, graphs for UI, world and texture UI, with Katamari Demo-see as the larger example and screenshots
- [Audio](docs/xge-audio.md) — audio events, sources and the listener, the mixer, walls, reverb zones, portals, the panels and overlays, with screenshots and code samples
- [Render graph](docs/xge-rendergraph.md) — why a graph, layers, views and base pipelines, render features in C# and C++, pass shaders, pipeline assets and the Pipeline Editor, moods and Mood Zones, render textures, the Frame panel
- [Archetypes and the Archetype Editor](docs/xge-archetype-editor.md) — what archetypes are for, Objects, Jointers and Composition Actors, a tour of the editor with screenshots, placing and scripting archetypes
- [Scenes](docs/xge-scenes.md) — the `.xcs` format, membership, component ids, composition overrides, editor workflow
- [Dispatch Graph](docs/xge-dispatch-graph.md) — the order of update functions, parallel groups, calls between groups
- [Undo and the History panel](docs/xge-undo.md) — using undo, what it covers, and adding it to new editor features
- [Prefabs](docs/xge-prefabs.md) — making and placing prefabs, variants and nested prefabs, overrides and how they're shown, the Prefab Editor, the `.xcf` format, builds, and the runtime API with examples (load, spawn, async operations, capture)
- [Design notes](docs/xge-design-notes.md) — codecs, dispatch groups, rendering and networking plans

Each document describes the current code and lists unbuilt work under "Future design".

---

## Roadmap

**Near term**
- Release engine files for games built on Windows, and packing only the assets a game uses
- Additive scenes (load several, pick the active one, move actors between them)
- Transform gizmos in the Archetype Editor's preview
- Prefab data in player packages

**Mid term**
- Animation (skinned meshes, Timeline) in archetypes
- Physics: joints, character controller, interpolation between fixed steps
- Wire up dispatch groups (thread affinity)
- Data updates scheduled by declared access, double-buffered pools, a parallel transform pass
- Async compute, GPU-driven geometry and ray tracing in the render graph
- Arrays and nested types in reflection

**Long term**
- Network replication and RPC
- Visual scripting

---

## License

[MIT](LICENSE)
