# XGE Prefabs

> Status: current implementation (2026-12). Future design is listed at the end. See [Scenes](xge-scenes.md) for the scene format prefabs build on, [Actors and components](xge-components.md) for the actor API, and the [README](../README.md) for the overall status table.

A prefab (`.xcf`) is a saved tree of actors with their components and values that you place many times. Each placed copy (an **instance**) stays linked to its prefab: editing the prefab updates every instance, and each instance records only what it changes (its **overrides**). Prefabs can be based on other prefabs (**variants**) and contain other prefabs (**nested prefabs**). At runtime, game code loads and spawns them through `xg.Prefab`, synchronously or over several frames.

| Piece | State |
|---|---|
| `.xcf` format (JSON, embedded meta) | Working |
| Convert to Prefab (one actor or a selection), Create Empty Prefab | Working |
| Prefab Editor (actor tree, preview, cards, Parameters and Locks) | Working |
| Variants and nested prefabs, with loop checks | Working |
| Instance overrides: set, add/remove components and actors, rename, reparent, order, active | Working |
| Override display: layer colours, notches, the "Overrides only" lens, Hierarchy marks | Working |
| Apply to prefab, Revert, Save as Variant, Unpack | Working |
| Builds to `Library/Data/Prefabs/<guid>.xdb`; scenes expand their instances | Working |
| Runtime `Prefab.Load` / `LoadAsync` / `Spawn` / `SpawnAsync` / `Capture` | Working |
| [Undo](xge-undo.md) for edits, applies and reverts | Working |
| Prefab data in a player package | Planned |

---

## Terms

| Term | Meaning |
|---|---|
| Prefab | An `.xcf` asset: a root actor, the actors under it, and nested prefab instances. |
| Instance | A placed copy in a scene. Its root actor carries the link; the actors under it are its **members**. |
| Override | A change an instance (or a variant, or a prefab containing a nested one) makes to the content below it. |
| Variant | A prefab with a `base` prefab: it starts as the base and stores only its own overrides. |
| Nested prefab | An instance of another prefab inside a prefab. |
| Layer | Where a value comes from, lowest first: **Base** (the prefab's own content), **Nested** (a containing prefab's changes to a nested instance), **Variant** (a variant's changes to its base), **Instance** (the placed instance's changes). |

---

## Making prefabs

- **Convert to Prefab** (Tools ribbon Scene > Prefabs, and the Hierarchy's right-click menu): asks for a name and a destination folder in the standard Save As dialog (the Folder row can create folders), then saves the prefab and turns the actors into its instance.
  - **One actor:** it becomes the prefab's root, with everything under it.
  - **Several actors** ("Convert N Actors to Prefab..." when you right-click inside a multi-selection): a new root actor, named after the file, is created next to the last selected actor at the centre of the selection; the actors move under it with their world poses kept, and that root becomes the prefab. Actors under another selected actor come with it.
  - Instance roots in the selection become nested prefabs (their overrides are kept). Refused: actors from different scenes, Composition Actors, members of a prefab instance (unpack it first), locked actors, play mode. The disabled menu entry's tooltip says why.
- **Create Empty Prefab** (ribbon, or Create Prefab in the Navigator's right-click menu): a prefab with one actor, in the Navigator's folder, opened in the Prefab Editor.
- **Create Variant** (ribbon, Navigator menu, Prefab Editor): a variant of the selected prefab, saved through the Save As dialog and opened in the Prefab Editor.
- **Save as Variant...** (an instance's Inspector or Hierarchy menu): the instance's overrides become a new variant, and the instance is relinked to it with nothing left to override.

## Placing instances

- **Add Selected Prefab** (ribbon) places the prefab selected in the Navigator next to the selected actor or group, or in the selected scene.
- Instances save in the scene as one entry with the prefab's GUID and the instance's overrides, not as copies of their actors. Their members get scene ids derived from the instance id and their path in the prefab, so references to them keep working without saving the members.
- **Unpack Prefab** turns an instance into plain scene actors.

## The Prefab Editor

A unique Center panel (Navigator double-click, Edit Prefab, Open Prefab):

- **Header:** name, unsaved dot, path, and a breadcrumb through a variant's bases.
- **Tools:** Save, Revert, Add Actor, Add Prefab (nests another prefab), Remove, Save As..., Create Variant, and for a variant Rebase... (pick another base) and Flatten... (turn it into a plain prefab). Add Prefab and Rebase open the standard prefab picker (Recent, Favorites, Directory); prefabs that would make a loop are hidden, and the picker's note says why.
- **Actor tree:** layer colours on each row, actors a variant removed as struck-through rows (Restore brings them back).
- **Tags** of the prefab, saved with it.
- **Preview** and a short **Summary** (kind, actors, nested, parameters, locked, instances; tooltips give the details).
- **Cards** for the selected actor, with side tabs All, Actor, Parameters and Locks, one tab per component, and **+** (Add Component, the standard component picker). Each component card has a menu (kebab, header right-click or tab right-click): Move Up, Move Down, Open Script, Remove Component. A badge on the card says where a component comes from (base prefab, variant, nested prefab).
- **Field marks**, before the label: the layer strip, a ◆ on values this prefab overrides (click to revert), then a star (**Parameter**: instances show it first) and a lock (**Locked**: instances and variants can't change it), dim until they are on. A legend above the component cards names them. Right-click a field for Make Parameter, Lock and Revert.
- **Data elements** (Mesh Renderer, Camera and other data components) are edited right here, with the same editors as the Inspector; each change is stored as a `data[i].<field>` value of the prefab, marked like any other field. No placed instance is needed.
- Switching to another prefab with unsaved changes asks Save, Discard or Cancel.

Selecting a `.xcf` in the Navigator shows a compact Prefab view in the Inspector: thumbnail, kind and base, counts, the parameters and locks, the tags, and Open in the Prefab Editor.

Saving a prefab reloads every open instance of it (and of the prefabs that nest or extend it).

## Seeing overrides

The Inspector marks every field row of an instance member, before the label (values stay right-aligned):

- a 2 px strip in the colour of the layer that set the value: amber for this instance, violet for a variant, teal for a nested prefab;
- on values this instance overrides, a faint tint and a ◆. Click it to revert; hover to see the chain of values from the base up; right-click the row for the field menu: the chain, **Revert** and **Apply to <prefab>** (each prefab of the chain). Data rows (the Mesh Renderer's Visible, Model and each submesh's material) are marked the same way;
- a star on parameters and a lock on locked fields;
- an **Overrides only** lens that hides every field that isn't overridden.

On the instance root, a **Parameters** card comes first: the prefab's parameters grouped by actor, editable in place. Component cards carry badges: **Added** (green) and **N overrides** (amber). Components the instance removed show as red ghost cards with **Restore**.

The prefab bar above the cards names the prefab chain (click to open, Alt+click to show it in the Navigator), says "in <root>" on members (click selects the root) and has an "N overrides" chip that opens the **Overrides** tab. Its menu (kebab or right-click) holds Open Prefab, Select Prefab Asset (selects it and shows it in the Navigator), Select Instance Root, Apply All to <prefab>, Revert All Overrides, Save as Variant... and Unpack Prefab, each disabled with its reason when it can't run.

The **Overrides** side tab (after All, on any member of an instance) lists the whole instance:

- a header with the root, the count, the scene and the prefab chain, and **Revert All** and **Apply All to <prefab>** for each prefab of the chain;
- a card per actor, one row per override: the layer strip, a chip (**Set** amber, **Added** green, **Removed** red, Renamed, Order), the component and field with the old value → the new one, **Revert** (**Restore** for removals) and **Apply ▾** (one entry per prefab of the chain, disabled with the reason);
- an **Orphaned** card for overrides that no longer apply (their field, component or actor is gone, or the prefab locked it). They are kept until you **Remap...** them (to another field of the same component, or a field with the same name elsewhere in the instance) or **Discard** them.

The Hierarchy marks:

- instance roots get the prefab icon (rose; red when the prefab is missing or broken), a dim prefab-name chip when renamed, an amber dot when the instance has overrides, and a red "N removed" chip for actors it removed;
- members get a rose rail by the icon (teal when they come from a nested prefab), added actors a green `+`, members with their own overrides an amber dot;
- actors an instance removed show as struck-through ghost rows under their parent; right-click one for **Restore**, Select Instance Root and Open Prefab;
- a collapsed row with overrides below it gets a hollow amber dot and their count;
- the prefab button in the toolbar opens **Show Removed Actors** (ghost rows on or off) and **Overridden Only** (a flat list of actors with overrides);
- searches: `@prefab` (every instance actor), `@prefab:<name>` (instances of one prefab), `@overrides`, `@added`, `@removed`.

---

## File format

```json
{
  "version": 1,
  "meta": { "guid": "<prefab guid>", "tags": [] },
  "base": "<base prefab guid, variants only>",
  "root": "<actor id>",
  "actors": [
    {
      "id": "<32 hex, prefab-local>",
      "name": "Turret",
      "transform": { "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] },
      "components": [ { "id": "<16 hex>", "type": "Game.Health, Game", "fields": { "Value": { "type": "System.Single", "value": 100 } } } ]
    },
    { "id": "<actor id>", "name": "Light", "parent": "<root id>", "active": false, "components": [] }
  ],
  "instances": [
    { "id": "<actor id>", "prefab": "<nested prefab guid>", "parent": "<root id>", "name": "Barrel", "transform": { }, "overrides": [ ] }
  ],
  "overrides": [ ],
  "parameters": [ { "target": "<actor path>", "component": "<16 hex>", "field": "Value" } ],
  "locked": [ ]
}
```

- Actors use the scene actor entry (see [Scenes](xge-scenes.md#file-format)); `"active": false` is written only for inactive actors.
- **Actor paths** are prefab-local ids joined by `/` through nested instances (`<instance id>/<actor id in the nested prefab>`), so renaming or reordering never breaks an override.
- **Overrides** (in `overrides[]` of a variant, a nested instance or a scene instance):

| `op` | Fields | Meaning |
|---|---|---|
| `set` | `target`, `component`, `field`, `value` | a field value (capture form `{type, value}`); `data[i].<field>` for a data element |
| `add` / `remove` | `target`, `component` | add a component entry / remove a component by id |
| `addActor` / `removeActor` | `parent` + `actor` / `target` | add a whole actor entry / remove an actor and its subtree |
| `addInstance` | `parent`, `instance` | nest another prefab |
| `rename` | `target`, `name` | rename an actor |
| `reparent` | `target`, `parent` | move an actor under another |
| `order` | `target`, `components` | component display order |
| `active` | `target`, `value` | the actor's own active flag |

A scene instance entry:

```json
{ "id": "<scene id>", "name": "Turret (2)", "parent": null, "transform": { },
  "prefab": { "guid": "<prefab guid>", "overrides": [ { "op": "set", "target": "<actor path>", "component": "<16 hex>", "field": "Value", "value": { "type": "System.Single", "value": 150 } } ] } }
```

**Validation:** a variant or nested chain that loops, a missing base or nested prefab, a chain deeper than 16, duplicate ids or a root with a parent are errors. The editor refuses edits that would make a loop, and a build fails on them.

## Builds

Each `.xcf` builds to `Library/Data/Prefabs/<guid>.xdb`: the resolved prefab (base, variants and nested prefabs applied) as a flat actor list in the scene data layout, root at the origin. A prefab's build hash includes every prefab it depends on, so changing a base or a nested prefab rebuilds the prefabs and scenes that use it. Scenes expand their instances into plain actors when they build, so `SceneLoader` needs nothing prefab-specific.

---

## Runtime API

Everything here is in `xgSharedKit.Managed` (`Prefab.cs`, `PrefabSpawn.cs`, `Operation.cs`, `SceneLoader.cs`) and spawns into the calling module. Spawned actors keep no link to the prefab.

### A prefab field

```csharp
using xg;
using xg.math;

public sealed class Spawner : Component
{
    public PrefabRef Enemy;           // drawn as a prefab picker in the Inspector; blittable, so data components can hold one too
    public float Interval = 2.0f;
}
```

### Prefab and PrefabRef

```csharp
PrefabRef none = default;
bool empty = none.IsNone;                                         // no prefab picked
PrefabRef byText = PrefabRef.FromText("1d2bc15ff7584c6d9d22ade9ea5b6f79");   // 32 hex digits; bad text gives None
ResourceGUID guid = byText.Guid;

Prefab? byGuid = Prefab.Load(guid);                               // the same as byText.Load()
if (byGuid is not null)
{
    Debug.Log($"{byGuid.Name} ({byGuid.Guid}): {byGuid.ActorCount} actors, {byGuid.RootCount} roots");
    if (byGuid.SkippedOverrides > 0)
        Debug.LogWarning($"{byGuid.SkippedOverrides} Composition Actor overrides aren't supported at runtime");
}
```

- `Name` is the prefab's file name (or the name given to `Capture`/`FromJSON`), `Guid` is zero for captures.
- `ActorCount` counts every actor, `RootCount` the actors without a parent in the prefab (one for a prefab, any number for a built scene).

### Load and spawn

```csharp
Prefab? enemy = spawner.Enemy.Load();                 // reads <guid>.xdb once; cached by GUID until Prefab.ClearCache()
if (enemy is null)
    return;                                            // not built, or unreadable (logged)

Actor a = enemy.Spawn();                               // root with its own local pose, at the root of the scene
Actor b = enemy.Spawn(spawner.Actor);                  // under the spawner
Actor c = enemy.Spawn(new Vector3(0, 0, 10), Quaternion.Euler(0, 90, 0), configure: root =>
{
    root.Name = "Enemy (boss)";
    root.GetComponentInChildren<Health>()!.Value = 500;   // runs once every component has its values, before the first update
});

Actor? d = Actor.Spawn(spawner.Enemy, new Vector3(5, 0, 0), Quaternion.Identity);   // load + spawn in one call
List<Actor> roots = enemy.SpawnAll();                  // every root (a prefab with several roots, like a built scene)
Actor e = enemy.Spawn(spawner.ActorID, (new Vector3(0, 0, 4), Quaternion.Identity));   // by id; a null pose keeps the prefab's
```

- Spawn creates every actor first (names, parents, active flags, transforms), then the components with their field and data values. Components a `[RequireComponent]` already added are reused. A component type this module doesn't have is added through the module that defines it.
- References between the prefab's actors point at the new copies, references to other actors stay as they are, and self references follow each copy.
- Problems (a type that's gone, a field that no longer exists) are logged once per prefab as `[Prefabs] <name>: not spawned: ...`.

### Async: `Operation`

`Prefab.LoadAsync`, `SpawnAsync`, `SpawnAllAsync` and `SceneLoader.LoadAsync` return an `xg.Operation<T>`. Await it from main-thread code (the code after `await` resumes on the main thread), poll `IsDone` and `Progress`, or handle `Completed`:

```csharp
public sealed class Wave : Component
{
    public PrefabRef Enemy;

    public async void Begin()
    {
        try
        {
            Prefab enemy = await Enemy.LoadAsync();                    // read and parsed on a job worker
            for (int i = 0; i < 20; i++)
            {
                Actor spawned = await enemy.SpawnAsync(new Vector3(i * 2, 0, 0), Quaternion.Identity);
                Debug.Log($"{spawned.Name} ready");
            }
        }
        catch (OperationCanceledException)
        {
            Debug.Log("Wave canceled");
        }
    }
}

Operation<Actor> boss = Actor.SpawnAsync(bossPrefab);                    // load + spawn
boss.Completed += op => Debug.Log($"Boss: {op.Status}");
Debug.Log($"{boss.Progress:P0}");                                        // 0..1
boss.Cancel();                                                           // destroys what was made

Operation<List<Actor>> level = SceneLoader.LoadAsync(sceneGuid);         // a built scene, over several frames
```

Polling instead of awaiting, from a component update:

```csharp
public sealed class Level : Component, IComponentUpdate<Level>
{
    public PrefabRef Layout;
    private Operation<List<Actor>>? _spawning;

    public void Begin()
    {
        Prefab.SpawnBudgetMs = 4.0f;                                        // every async spawn shares it, per frame
        _spawning = Layout.Load()?.SpawnAllAsync(ActorID);                  // every root, under this actor
    }

    public static void OnUpdate(Level level, float dt)
    {
        if (level._spawning is not { IsDone: true } op)
            return;
        switch (op.Status)
        {
            case OperationStatus.Succeeded: Debug.Log($"{op.Result!.Count} roots ready"); break;
            case OperationStatus.Failed: Debug.LogError(op.Error ?? "failed"); break;
            case OperationStatus.Canceled: Debug.Log("canceled"); break;
        }
        level._spawning = null;
    }
}

Operation<Prefab> loading = Prefab.LoadAsync(guid);                         // by GUID; the same as a PrefabRef's LoadAsync()
Prefab loaded = await loading.AsTask().WaitAsync(loading.CancellationToken); // the token is canceled with the operation
Operation<Actor> byId = loaded.SpawnAsync(spawner.ActorID, null);           // by parent id, keeping the prefab's pose
```

`Status` is `Running` until it ends as `Succeeded`, `Failed` or `Canceled`; `Result` is set on success, `Error` on failure, and `CancellationToken` is canceled with the operation (pass it to your own work).

- **Budget:** async spawns run inside the game update (before the component updates), sharing `Prefab.SpawnBudgetMs` (default 2 ms) per frame in the order they started, with at least one actor or component made per frame. They wait while updates are paused (edit mode, a paused game). `Prefab.SpawningCount` is how many are running.
- **No half-built actors:** the roots stay inactive until every actor and component exists, then turn active in one frame: nothing updates, draws or simulates half built, and components get `OnActivated` then. `configure` runs just before that.
- **Cancel** ends the operation as canceled and destroys what it made. Awaiting a canceled operation throws `OperationCanceledException`, a failed one `InvalidOperationException` with `Error`.
- Loads of the same prefab share one read, but each caller gets its own operation to cancel. A loaded prefab completes at once.
- When the module shuts down (hot reload, unload), running operations end as canceled without resuming anything awaiting them.
- `AsTask()` gives a `Task<T>` for `Task.WhenAll`; its continuations don't resume on the main thread. `Operation.FromResult` and `FromError` make finished ones.

### Capture, clone and JSON

```csharp
Prefab copy = Prefab.Capture(player);                 // the actor and its subtree as they are now (or player.Capture())
Prefab one = Prefab.Capture(player, children: false);
Prefab byIdCapture = Prefab.Capture(player.ID);              // by id, also an actor another module made
Actor twin = copy.Spawn(new Vector3(3, 0, 0), Quaternion.Identity);

JsonArray json = copy.ToJSON();                       // the runtime actor list (the form scenes and prefab builds store)
Prefab again = Prefab.FromJSON(json, "Player copy");
```

- Captures leave out Composition Actors (the copy's Archetype Driver spawns its own) and `[DontCopy]` fields, and keep inactive actors inactive.
- `Actor.Clone()` is a capture and spawn in one step, next to the original.

### From data updates

```csharp
ctx.Commands.Spawn(prefabRef, position, rotation, parent, configure);   // loads once, spawns at playback on the main thread
ctx.Commands.Clone(ctx.Actor, configure);
```

### Cost

Debug build, warm cache, per actor: about 18 µs for an actor with a Transform, about 44 µs with a MeshRenderer and a managed component, or with a game component (10,000-actor spawns). Use `SpawnAsync` to spread large spawns over frames. The `XG_PREFAB_BENCH=<count>[,...]` editor hook prints the numbers for parse, spawn, capture and destroy.

---

## Code map

| Piece | Where |
|---|---|
| Format, overrides, resolve, diff, apply | `xgEditorKit.Managed/assets/PrefabAssets.cs`, `PrefabResolver.cs`, `PrefabDiff.cs`, `PrefabApply.cs` |
| Builds and scene expansion | `xgEditorKit.Managed/assets/PrefabDataAssets.cs` (`PrefabFlatten`, `PrefabSources`) |
| Creating prefabs and variants, ribbon commands | `xgEditor.CoreCLR/editor/prefab/PrefabCommands.cs` (`PrefabCreate`, `PrefabCommands`) |
| Instances in scenes (link, capture, apply, revert, unpack) | `xgEditor.CoreCLR/editor/prefab/PrefabInstances.cs`, `PrefabCache.cs` |
| Prefab Editor | `xgEditor.CoreCLR/editor/prefab/PrefabEditorPanel.cs`, `PrefabEditorDriver.cs` |
| Inspector marks and card, Hierarchy marks and menu | `PrefabInspector.cs`, `PrefabHierarchy.cs` |
| Prefab menus (bar, fields, Prefab Editor components and fields) | `PrefabMenus.cs` |
| Inspector Overrides tab, Apply and Remap menus | `PrefabOverridesTab.cs` |
| Prefab picker, compact Prefab inspector | `PrefabPicker.cs`, `PrefabInspectorTool.cs` |
| Thumbnails | `PrefabThumbnails.cs` (`Library/Data/Prefabs/<guid>.thumb.png`) |
| Runtime | `xgSharedKit.Managed/Prefab.cs`, `PrefabSpawn.cs`, `Operation.cs`, `SceneLoader.cs`, `ActorHierarchy.cs` |

## Future design

Not implemented yet:

- **Player packaging** of the built prefabs with the rest of the data.
- **Composition overrides at runtime:** overrides of Composition Actors inside prefabs are kept in the editor, but builds leave them out.
- **Remapping orphaned overrides** onto a new target, instead of only listing them.
