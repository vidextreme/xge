# XGE Runtime Architecture

> Status: current implementation (2026-12). Future design is listed at the end. See the [README](../README.md) for build steps and the overall status table.

This document covers the runtime backbone: the module tree (HSM), scoped subsystems, script hosts, the UI host, messaging, reflection and logging. How xge starts and reads its config is in [command line and config files](xge-command-line.md).

| Piece | State |
|---|---|
| ScriptTree (HSM) | Working: pause, step, null nodes, start/shutdown/restart and removal at runtime |
| Modules panel (editor) | Working |
| Scoped subsystems | Working |
| Messenger + routes | Working (native); the managed route API has no factory functions |
| Codec registry | Working for numbers and bools; string fields need work |
| Reflection (`xgReflectGen`) | Working for scalar fields and enums |
| Engine-owned logger | Working |
| [Dispatch Graph](xge-dispatch-graph.md) | Working: named groups set the order of updates, Parallel groups run on workers |

---

## Hierarchical Script Modules (HSM)

Every script module lives in one tree, the **ScriptTree**. A node's position defines its update order and the scope of the subsystems it sees.

The tree comes from the config file's `ScriptModules` table. Nothing is hard-coded in xge. With the default `gameconfig.json` and a project open, it looks like this:

```
root                    (null host; owns the engine subsystems)
└── editor.kernel       xgEditorKernel.dll     native
    └── game.kernel     xgGameKernel.dll       native
        ├── editor        xgEditor.CoreCLR.dll   CoreCLR
        └── game.project  <Name>.CoreCLR.dll     CoreCLR   (added at runtime when a project opens)
```

The NativeAOT test module `game.demo` (`GameDemoModule.dll`) is no longer in the default config; a scratch config adds it under `game.kernel`.

`hub.config` loads only `hub` (`xgHub.CoreCLR.dll`, CoreCLR) under the root.

- After `Engine::Initialize`, `LoadScriptModules` (`xge/xge.cpp`) walks the table depth-first in file order. Each entry fills a reflected `ScriptModuleDesc` (`Id` from the key, `Path`, `Group`, `DispatchGroup`; group values are inherited from the parent) and calls `Engine::AddScriptModule(id, path, parent, group)`. A parent is initialized before its children load, and a module that fails to load skips its subtree.
- Modules add modules at runtime through `XG_AddScriptModule(engine, callerModuleId, id, path, parentId, group)` (`xgScriptNative/interop/xgProjectInterop.cpp`, managed `ScriptRuntime.AddScriptModule`). A null parent means the caller's parent (`ScriptEngine::GetParentScriptModule`). This must not happen during a frame update, because `ScriptTree::Update` iterates the node list that adding appends to. The editor's `ProjectService` loads `game.project` this way during its `Init`.
- The editor kernel reserves the id `editor`: it removes that module before shutting down the UI host.
- Each module receives a module id that increases in load order. Shutdown runs in reverse load order, so children shut down before their parents.
- `Engine::Run` updates the tree every frame from the root, each node once, parents before children; then actor updates per module, then the fixed steps (`FixedUpdateHz`, at most `MaxFixedSteps` a frame: fixed actor updates, then the physics step), then transforms and rendering.
- **Null nodes:** a config entry without a `path` makes a code-less node (`ScriptModuleNull`). It groups children, scopes subsystems and pauses as a unit.
- **Pause and step:** `ScriptEngine::SetModulePaused(id, paused)` makes a node skip its update and its whole subtree, including the actor updates of the modules under it (`ActorRegistry::UpdateActorsPerModule`). `StepModule(id)` runs a paused subtree once at 1/60 s. A config entry with `"paused": true` starts paused. Play mode uses this for `game.project`.
- **Runtime lifecycle:** a node can be shut down (its module unloads, the node stays with status Stopped), started again, restarted, or removed with its subtree. Managed: `ScriptModules.Start`/`Shutdown`/`Restart`/`AddNullNode`, `ScriptRuntime.AddScriptModule`/`RemoveScriptModule`/`SetModulePaused`/`StepModule`. Tree changes must happen between frames (`ScriptRuntime.RunBetweenFrames`).
- **Snapshot:** `ScriptModules.Snapshot()` lists every node with its parent, depth, host, path, group, status (running, paused, stopped, failed) and error, update count, last and average update time, subsystem count and load time. Module log lines carry the module id (`ScriptModules.AddLogCallback`), so a console can be scoped to one module.
- Every module implements `ScriptModule` (`xgCore/public/xgScriptModule.h`):

```cpp
class ScriptModule
{
public:
    explicit ScriptModule(const char* id, uint32_t moduleID, ScriptHost* host, const char* group);

    virtual bool Init(ScriptEngine* engine) = 0;
    virtual void Update(float dt) = 0;
    virtual void Shutdown() = 0;
    virtual bool IsValid() const = 0;
    virtual void OnMessage(const ScriptMessage& msg) = 0;
    virtual SceneGraph* GetSceneGraph() = 0;
};
```

Modules talk to the engine only through `ScriptEngine*` (`xgCore/public/xgScriptEngine.h`), a pure-virtual, append-only interface.

### Modules panel

The editor's Modules panel (View > Tool Windows > Modules) controls and monitors the tree while xge runs:

- **Game | Editor tabs.** Editor shows the system branch (root down to the editor module, locked: these can't be stopped, paused or removed, though nodes can be attached under them) and nodes tagged `"tab": "editor"`. Game shows root and everything else; `game.project` appears directly under root.
- **Tree:** like the Hierarchy, with a host icon (root, null, CoreCLR, native), status dot (green running, amber paused, grey stopped, red failed), host chip and, with Live Stats on, the average update time. A filter searches ids, hosts and paths.
- **Actions** (ribbon on the left and the row context menu): Start, Shutdown, Restart, Pause/Resume, Step, Run Module... (attach a DLL under a running node; the host is picked from the file name and a CoreCLR module needs its `.runtimeconfig.json`), Null Node..., Remove... and Save Config.... An action that doesn't apply is disabled, and its tooltip says why. `game.project` restarts by reloading the project's scripts; play mode owns its pause.
- **Details:** properties and live numbers of the selected node, plus an embedded Console scoped to it ("Include Children" widens it to the subtree).
- **Save Config** writes the current tree back as a config file (the loaded `EngineConfig`, a project path or none, renderer and window size), with a live JSON preview, and can add it to the Project Hub's recent configs.

`emptytree.config` (the hub's Empty Tree button) opens the panel on its own, and `EngineConfig.FocusPanel` opens and focuses any panel after startup.

---

## Scoped subsystems

A **subsystem** is any overridable runtime service. Subsystems are registered on a module, and lookup walks up the tree until it finds one: the closest ancestor wins, and children inherit unless they override.

```cpp
struct SceneGraphFactory : public Subsystem {
    XG_DECLARE_BASE_SUBSYSTEM(SceneGraphFactory)
};

class SceneGraphFactoryImpl : public SceneGraphFactory {
    XG_DECLARE_SUBSYSTEM(SceneGraphFactoryImpl, SceneGraphFactory)
};

engine->RegisterSubsystem(module, new SceneGraphFactoryImpl());
auto* factory = engine->GetSubsystem<SceneGraphFactory>(module);
```

- The subsystem's type id is the FNV-1a hash of the base type name (`SuperTypeID`).
- `RegisterSubsystemWithAlias(module, subsystem, "name")` / `GetSubsystemWithAlias(module, "name")` register several subsystems of the same type on one module, for example one service per named context.
- Passing `nullptr` as the module registers on the root.
- The engine registers these on the root at startup: `Messenger`, `ActorRegistry`, `ComponentDataRegistry`, `TransformSystem`, `JobSystem`, `ResourceSystem`, `MeshRenderSystem`, `ArchetypeDriveSystem`, `EventDispatcher`, `SceneGraphFactory` and `EventQueue`. `game.kernel` registers the actor tree (`SceneGraph`) on the root too. See [SceneGraph and actors](xge-scenegraph.md) and [Native component data](xge-components2.md).

---

## Script hosts

A **ScriptHost** loads a kind of module and creates its `ScriptModule` objects. Hosts are ref-counted and shared by every module they load.

| Host | Loads | How |
|---|---|---|
| CoreCLR (`xgScriptCoreCLR`) | `*.CoreCLR.dll` assemblies | Starts .NET 10 through hostfxr, then binds the static `ScriptEntry.Init/Update/Shutdown/OnMessage` methods of the assembly. |
| Native (`xgScriptNative`) | Native DLLs | Calls the `XG_CreateScriptModule(id, moduleID, host, group)` export, which returns a C++ `ScriptModule`. |
| Native (`xgScriptNative`) | NativeAOT DLLs | Binds the `XG_Init`, `XG_Update`, `XG_Shutdown` and `XG_OnMessage` C exports (`[UnmanagedCallersOnly(EntryPoint = "xg:Init")]` in C#). |

The managed side of both C# hosts is `xgSharedKit.Managed` (`ScriptRuntime`, actors, components, math, `Debug`). Its interop calls go through `LibraryImport` into `xgScriptNative` and `xgGameKernel`.

- hostfxr returns 1 ("already initialized") for every CoreCLR module after the first, so only negative codes count as errors.
- The host resolves `<assembly>.runtimeconfig.json` next to each DLL.
- Every CoreCLR module loads into its own AssemblyLoadContext. Modules share one runtime and one heap, but each has its own copy of `xgSharedKit.Managed` (types and statics), so a type from one module is not the same `Type` in another. Code that crosses modules compares types by assembly and full name (`xg.editor.TypeBridge`).

### Game project assemblies

A game project builds two assemblies from `Assets/`:

| Assembly | Sources | Can reference | Loaded by |
|---|---|---|---|
| `<Name>.CoreCLR.dll` | every `*.cs` outside `Editor` folders | `xgSharedKit.Managed` | the engine, as script module `game.project` |
| `<Name>.Editor.dll` | `Assets/**/Editor/**/*.cs` | the runtime assembly, `xgSharedKit.Managed`, `xgImUIKit.Managed`, `xgEditorKit.Managed` | the editor, into its own load context (not a module) |

- Runtime code can't reference the editor API, so editor code never reaches a game build. Both assemblies define `XGE_EDITOR` in editor builds; a player build turns it off and skips the editor assembly.
- The editor assembly's drawers (`[CustomPropertyDrawer]` classes deriving from `xg.editor.PropertyDrawer`) draw fields in the Inspector. The Inspector gets live component objects from every CoreCLR module through `XG_ActorGetComponentHandles`. Each module registers a component source that hands out `GCHandle` values, and field attributes come from the editor's copy of each type, so drawers can cast them.

---

## UI host

The immediate-mode UI (`xgImUIKit`, the only library that contains Dear ImGui) needs a host that owns its lifecycle:
- pick the render target: the engine renderer, or xgPlatform's SDL GPU presenter when `RendererModule` is empty
- pass the main window, `PlatformServices` (secondary OS windows), fonts and the app icon to `XG_ImUIHostInit`
- forward platform events and call `XG_ImUIHostFrame` every frame

That logic lives in `xg::UIHostSession` (`xgEditorKit/public/xgUIHostSession.h`), which has two users:

| User | How |
|---|---|
| `xgEditorKernel` | Starts a session in `Init` with `EditorUI` / `EditorMultiViewport` from the config and no `imgui.ini` (`LayoutFile = ""`), and stops it before the managed `editor` module is removed. |
| Managed modules without a kernel | `xg.UIHost.Start/Frame/Stop` (xgSharedKit.Managed) bind `XG_UIHostStart/Frame/Stop` in `xgScriptNative/interop/xgUIHostInterop.cpp`. The Project Hub uses this, also without a layout file. |

Panels are then registered through the kit API: native `XG_ImUI*` / `xgImUIGui.hpp`, or managed `xg.imui.Panel`.

### Edit tools and gizmos

Tools > Scene > Edit holds Select, Move, Rotate and Scale, the selection commands, and the active tool's options (Space, Pivot, Snap, Step). Components draw their own gizmos and projects add their own tools: see [Gizmos](xge-components.md#gizmos) and [Component tools](xge-components.md#component-tools).

- `TransformTool` (`xgEditor.CoreCLR/editor/scene/TransformTools.cs`) is the base of Move, Rotate and Scale. A drag computes every update from the poses at the press and writes `Transform.Local`, so a stretched parent never changes the rotation or scale of what is moved. Escape puts the poses back.
- Locked actors and Composition Actors are never changed; a selection with only those shows a grey gizmo. An actor below another selected actor just follows it.
- `GizmoPainter` projects shaded shapes and paints them over the view, so gizmos stay on top, keep their size and have smooth edges with every renderer. The math (`ViewProjector`, `GizmoMath`) is in `xgEditorKit.Managed/SceneGizmos.cs`.
- A left click in the Scene view that the active tool didn't use selects a light or a camera by its marker or its range or frustum lines, unless a model hides them there, or else the nearest actor by its model boxes (`ScenePicking`); empty space clears the selection. `SelectionBoxes` outlines the selected models.

### Fullscreen panels
A docked panel can fill its window for a while. In the main window it covers everything between the toolbar and the status bar; in a floating window with several docked panels it covers that window. Click the button at the right end of the panel's tab bar (on a panel without tabs it is in the tab that shows when the mouse is over its grip), double-click the tab, or press Shift+F11 for the focused panel. Do the same to go back; every panel returns to its place. Focusing a hidden panel or dragging a tab out also ends it. It isn't remembered: the editor always starts in the normal layout.

From code: `Panel.IsFullscreen` and `Panel.SetFullscreen(bool)` (`XG_ImUIIsPanelFullscreen` / `XG_ImUISetPanelFullscreen`).

### Auto hide
A group of docked panels at an edge of the main window can fold to a strip there, which gives its room to the other panels. Click the pin (Auto Hide) beside the Fullscreen button; the Scene and Game group has none.

- At a side the strip shows the panel tabs. Hovering one slides that panel's own vertical tabs open under it; they close when the mouse leaves the strip. Click the small arrow on a panel tab to always show its vertical tabs, and again to auto-hide them. Groups at the bottom fold to a row of tabs.
- Click a panel tab to open the panel, or one of its vertical tabs to open it there. It covers its neighbours at its old size, one at a time, and folds again on a click outside or on the same tab.
- The pin of an opened panel (Keep Open) docks the group again.
- A strip that is too crowded shows icons, with the names as tooltips. So does the tab bar of a docked group, where the selected tab keeps its name.

Folded groups and the arrows are saved with the layout, and Reset Layout docks them again. Floating windows have no auto hide, and tabs can't be dragged onto or out of a strip. The slide follows the Editor Animations setting (below).

A tool palette anchored to a panel is drawn as part of it: whatever covers the panel covers the palette, and it is cut off at the panel's edges.

### Game view while playing
The arrow beside Play picks how the game is shown when it plays in the editor. The choice is remembered with the project's layout.

- **Normal**: in the Game panel where it is.
- **Expanded**: the Game panel fills the editor; the menu, the play buttons and the status bar stay.
- **Fullscreen**: the game covers the whole screen. The keys that lead back show at the top for 4 seconds, and while paused. Esc is left to the game.

Shift+F11 leaves the big view while the game keeps running, and goes back to it, without changing the choice. Stop puts the panels, the selected tab and the window back. The arrow is hidden while playing. A Game panel in a floating window of its own can't be expanded; Fullscreen works, but other floating windows stay in front of it.

### Editor animations
Settings > Interface > Animation > Editor Animations turns off everything that moves in the editor's own UI: panels that slide or grow, the play buttons, blinking highlights, spinners and the Scene camera's glide. It is per user, for every project, and doesn't change the game.

Any new editor animation, whatever its kind, follows this setting: use `xg.imui.UIAnimation` (`Enabled`, `Step`, `EaseOut`; native `XG_ImUIAreAnimationsEnabled`) and show the end state at once when it is off.

From code, `Gui.StripTabs` draws a panel's own vertical tabs into the strip; `SideTabs` and `Ribbon` already do it.

### Remembered editor UI

The editor keeps each user's UI in `UserSettings/EditorLayout.json` inside the project (never committed; the project template ignores `UserSettings/`), or in `%USERPROFILE%\ExtremeFocusGames\XGE\UserSettings\` without a project:
- the main window's rect and its maximized and fullscreen state (put back on a visible display when the saved one is gone)
- ImGui's docking and floating windows, as ImGui's own layout text (`XG_ImUIGetLayoutText` / `XG_ImUISetLayoutText`) stored as lines
- the panel tools: type, instance, open or closed
- each panel's own state through `IPersistentPanel` (`SaveState` / `LoadState`): the Scene view's eye, the Navigator's folder and view, the Console's filters, the Hierarchy's folded scenes and groups, the Inspector's tab, and the asset each editor panel had open

`EditorLayout` (`xgEditor.CoreCLR/editor/shell/`) loads it before the first frame (missing panels open on the first update, once the tool system knows the panel types; extra instances of unique panels are ignored) and saves 1 s after a change settles, and on shutdown. Runs with test hooks (`XG_*TEST*` variables other than `XG_UI_TEST_LAYOUT`) neither load nor save it. The last opened scene is kept next to it in `UserSettings/EditorState.json`.

---

## Messenger and routes

`Messenger` (`xgCore/public/xgMessenger.h`) delivers `ScriptMessage` objects to modules through `OnMessage`. A `Route` (`xgBase/public/xgRoute.h`) selects the receivers. Delivery is synchronous. From C#, `ScriptRuntime.SendMessage(type, payload, route)` sends along a route; set `DepthLimit = -1` for `Parents` to reach every parent.

```cpp
struct ScriptMessage
{
    const char* TypeName;   // reflected type name
    const void* Payload;    // encoded bytes (JSON or binary)
    int PayloadSize;
    uint32_t SourceID;
};

static Route Direct(const char* id);
static Route ChildrenOf(const char* id, int depthLimit = -1);
static Route ParentOf(const char* id, int depthLimit = -1);
static Route SiblingsOf(const char* id);
static Route Filtered(bool (*predicate)(ScriptModule*));

virtual void Send(const ScriptMessage& msg, const Route& route) = 0;
virtual void SendToAll(const ScriptMessage& msg) = 0;
```

### Example: routing a game event

```cpp
XG_SERIALIZABLE()
struct EnemySpotted
{
    XG_DECLARE_TYPE_NAME(EnemySpotted);

    XG_FIELD() float X = 0;
    XG_FIELD() float Y = 0;
    XG_FIELD() float Radius = 0;
};

class AIModule : public ScriptModule
{
public:
    using ScriptModule::ScriptModule;

    bool Init(ScriptEngine* engine) override { _engine = engine; return true; }

    void ReportEnemy(float x, float y, float radius)
    {
        EnemySpotted evt{ x, y, radius };
        const TypeSchema* schema = _engine->GetTypeRegistry()->Get(EnemySpotted::TypeName);

        ScriptMessage msg{};
        _engine->GetCodecRegistry(ScriptBackendType::Native)->Encode(EnemySpotted::TypeName, &evt, schema, msg);

        _engine->GetSubsystem<Messenger>(this)->Send(msg, Route::SiblingsOf(GetId()));
    }

private:
    ScriptEngine* _engine = nullptr;
};

void PlayerModule::OnMessage(const ScriptMessage& msg)
{
    if (std::strcmp(msg.TypeName, EnemySpotted::TypeName) != 0)
        return;

    EnemySpotted evt{};
    const TypeSchema* schema = _engine->GetTypeRegistry()->Get(EnemySpotted::TypeName);
    if (_engine->GetCodecRegistry(ScriptBackendType::Native)->Decode(msg.TypeName, msg, schema, &evt))
        ReactToThreat(evt.X, evt.Y, evt.Radius);
}
```

Codec details (native vs dynamic codecs, the `"*"` fallback) are in the [design notes](xge-design-notes.md#codec-registry--dynamic-message-encoding).

---

## Reflection

`tools/xgReflectGen` parses headers with Tree-sitter at build time and writes `Generated/*.generated.h/.cpp`.

- `XG_SERIALIZABLE()` marks a struct and `XG_FIELD()` marks each reflected field. The generator emits a `TypeSchema` with one `FieldSchema` per field (name, offset, size, value type), registered in the engine's `TypeRegistry`.
- Supported field types: `bool`, integers, `float` and `const char*`. `XG_ENUM(...)` enums are also emitted as C# enums.
- `XG_DECLARE_TYPE_NAME(Type)` gives a type its own `TypeName` and `StaticTypeID` (FNV-1a), so lookups don't repeat string literals.
- Consumers:
  - the message codecs
  - `ReadReflected` / `DescribeReflected` (`xgBase/public/xgReflectJson.h`). `xge` uses them to read the config file's `EngineConfig` table into `xg::EngineConfig`, and each `ScriptModules` entry into `ScriptModuleDesc`.
- `ReadReflected(json, schema, object, strings, table)` reads the named sub-table, or the whole document when `table` is null. It matches field names to JSON keys exactly first, then ignoring case.

---

## Logging

- The engine owns one `Logger` (`xgBase/public/xgLog.h`, implemented in `xgCore/LoggerImpl`). `ScriptEngine::GetLogger()` exposes it.
- xgBase is a static library, so every DLL has its own copy of its globals. Each module entry point calls `xg::SetLogger(engine->GetLogger())`, so all `xg::Log` calls reach the same callbacks.
- C# code logs through `Debug` (`Log`, `LogWarning`, `LogError`, `LogException`, …), which forwards to the engine logger.

---

## Engine subsystems

Besides the module tree, the engine registers root subsystems every module shares (each module reaches them through `ScriptEngine::GetSubsystem<T>()`):

- `JobSystem`: worker, frame and main-thread jobs with dependencies. `JobQueue::Frame` is for short work the current frame waits for: workers take it before `Worker` jobs such as asset builds. `Wait` runs only the job, what it depends on and, for a frame job, other frame jobs.
- `ResourceSystem`: ref-counted runtime resources with async loads, directory sources and invalidation.
- `ComponentDataRegistry` and `TransformSystem`: native component pools and transforms ([native component data](xge-components2.md)).
- `MeshRenderSystem` and `ArchetypeDriveSystem`: turn the `xg.MeshRenderer` and `xg.ArchetypeDriver` pools into scene draws each frame, in edit mode too.

See [Data and assets](xge-data.md) for the resource types and the asset pipeline.

---

## Future design

Not implemented yet:

- **Headless multi-instance servers:** a server module hosting N isolated game-instance subtrees with no renderer.
- **Shared world data:** parent modules owning shared state (world state, caches, config, services) that children request through the Messenger.
- **Hot-reload boundaries:** unloading and reloading a subtree. CoreCLR assemblies currently load into a non-collectible context, and native DLLs aren't unloaded.
- **More script hosts:** Lua, Squirrel, Python, JavaScript, WASM. The host interface is backend-agnostic, but none exist.
