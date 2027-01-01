# XGE Scenes

> Status: current implementation (2026-12). Future design is listed at the end. See [Data and assets](xge-data.md) for the asset pipeline and compositions, and the [README](../README.md) for the overall status table.

A scene (`.xcs`) records the actors a user sets up in the editor: their names, hierarchy, transforms, components with their field values, and per-instance overrides of archetypes. The editor opens and saves scenes, and builds them into runtime data that a game run loads without the editor.

| Piece | State |
|---|---|
| `.xcs` format (JSON, embedded meta) | Working |
| Save, open, new, remember the last scene | Working |
| Scene authoring in the Hierarchy (create, rename, delete, add an object) | Working |
| Composition overrides (per instance, by node and component id) | Working (field overrides and added components) |
| Several scenes loaded at once | Data model ready; one scene is opened at a time |
| Runtime data (`Library/Data/Scenes/<guid>.xds`) and loading (`xg.SceneLoader.Load(guid)`) | Working (Play Standalone opens the start scene); composition overrides not applied yet |
| Packing scenes into a player build | Planned |

---

## Membership

Only **scene members** are saved:

- actors created in the editor into a scene (Hierarchy create, "Add selected object", Scene > Actors ribbon buttons)
- actors loaded from the scene's file

Actors spawned by scripts or test code are runtime actors and are never saved. Composition Actors belong to their object (`.xco`), not to the scene: they are spawned by their driver and saved only as overrides on that driver.

Every member belongs to exactly one scene, and ids never point across scenes. That is what lets several scenes be loaded side by side later (additive scenes).

The Hierarchy groups roots under one header per loaded scene, with an amber dot while it has unsaved changes. A "Not saved (runtime)" header follows, for actors no scene owns.

## File format

```json
{
  "version": 1,
  "meta": { "guid": "<scene guid>", "tags": [], "names": { "<asset guid>": "Assets/Models/gun.xco" } },
  "actors": [
    {
      "id": "<32 hex, scene-local>",
      "name": "Gun",
      "parent": null,
      "transform": { "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] },
      "components": [
        {
          "id": "<16 hex>",
          "type": "xg.ArchetypeDriver, xgSharedKit.Managed",
          "fields": {},
          "data": [ { "Object": { "type": "xg.AssetReference", "value": { "Guid": { "Hi": 0, "Lo": 0 } } } } ]
        }
      ],
      "compositions": [
        {
          "node": "<.xco node guid>",
          "name": "Slide",
          "components": [ { "id": "<16 hex>", "type": "Game.Recoil, Game", "fields": { "Kick": { "type": "System.Single", "value": 0.5 } } } ]
        }
      ]
    }
  ]
}
```

- **Meta:** scenes are compositions, so the asset meta (GUID, tags, names tree) is embedded, and there's no `.xmd` file. The names tree records the paths of the assets the scene references, so a reference whose GUID changed can be repaired.
- **Order:** actors are written parents first, in Hierarchy order. A missing parent, a cycle, or a duplicate actor or component id stops a load with an error.
- **Actor ids** are scene-local GUIDs, stable across saves. Runtime `ActorID`s are new on every load.
- **Transforms** are optional per actor.
- **Active flag:** `"active": false` marks an inactive actor; active actors don't write the key.
- **Prefab instances** are one entry each: the root actor with a `prefab` block (`guid` plus the instance's `overrides`), not copies of the prefab's actors. Their members get scene ids derived from the instance id and their path in the prefab, so references to them resolve. See [Prefabs](xge-prefabs.md#file-format).
- **Field values** use the hot-reload capture form: `{ field: { type, value } }` for the Inspector-visible fields. Data components (`ComponentDataSet`) also save one `data` entry per element, captured from the boxed struct.
- **Scene Settings:** the optional `settings` block (see [Scene Settings](#scene-settings)).
- **Unknown top-level keys** are kept on rewrite.

## Component ids and type keys

A component entry has two identities:

- `type` is the **type key** `"Namespace.Class, Assembly"`. It identifies the class. The `.cs` file a class lives in doesn't matter: several component classes in one file are fine, and renaming or moving the file changes nothing. Renaming the class, or changing its namespace or assembly, changes the key.
- `id` (16 hex digits, unique within its actor) identifies the **instance**, for example two components of the same type, or one authored component inside a `.xco`.

Authored components in `.xco` files carry the same kind of id. Entries written before ids existed get one the next time they're saved. The editor keeps live component → id pairs in a side table. Components recreated by hot reload or play mode get the id of the same type at the same position back, so nothing changes at runtime.

## Composition overrides

An actor with an `ArchetypeDriver` spawns its object's Composition Actors. The scene saves, per Composition Actor (keyed by `.xco` node GUID), only what differs from the authored defaults:

- an authored component (matched by component id) saves only the fields whose value differs
- a component with an id the object doesn't author is saved whole, as an addition

On load, the overrides wait until the driver's object has loaded and its Composition Actor spawned with its authored components. Then the changed fields are applied and the additions are added. Authored defaults that the instance didn't change keep following the `.xco`.

## Editor workflow

- **File menu:** New Scene, Open Scene... (a list of the project's scenes), Load Scene Additive... (the same list; the scene opens next to the others), Save Scene, Save Scene As... (the editor's standard Save As dialog: a name, and a folder picker that starts in the scene's folder or `Assets/Scenes` and can create folders). New and Open ask to save, discard or cancel when a loaded scene has unsaved changes.
- **Several scenes:** right-click a scene's row for Save Scene, Load Scene Additive... and Unload Scene, which asks when it has unsaved changes and clears the undo history. Only the last opened scene is reopened with the project.
- **Navigator:** double-click a `.xcs` to open it, or right-click it for Load Additive. Scene > Assets and the background menu have "Create scene".
- **Hierarchy:**
  - the `+` button and right-click menu: Create Actor (next to the actor or group, or at the root of the scene), plus "Create Actor in <group> (Group)" or "Create Child Actor of <actor> (Actor)", Add selected object (the `.xco` selected in the Navigator), Rename..., Delete Groups are listed under "Move to" in a scrollable list (also for actors already in a group: the list then starts with the scene root, and the current group is disabled); new groups ask for a name first.
  - scenes are selectable: clicking a header (or empty space, for the active scene) selects it. The last selected scene is the active one (marked with a chip when several are open), and the footer shows where new actors go
  - Rename and Delete apply to scene members only
- **Toolbar:** the active scene's name (with the unsaved dot) follows the project name.
- The last opened scene is stored in `Library/EditorState.json` (per user, not in source control) and reopened with the project. Without one, the editor starts with an Untitled scene.
- **Unsaved changes** are found by comparing a fresh capture of the scene with the last saved or loaded content, at most once a second.

## Scene Settings

Click a scene's row in the Hierarchy to set its **Pipeline**, **Mood** and [**Dispatch Graph**](xge-dispatch-graph.md#one-graph-per-scene) in the Inspector. None keeps the project's, which is shown in brackets. The assigned mood can be edited right there (see [Moods and Mood Zones](xge-rendergraph.md#moods-and-mood-zones)). Changes are undoable and saved with the scene:

```json
"settings": { "pipeline": "<.xgp guid>", "mood": "<.xcl guid>", "dispatchGraph": "<.xgx guid>", "behavior": "retainCurrent", "priority": 1, "blendDuration": 2 }
```

Only values that differ from the defaults are written (`behavior` "override", `priority` 0, `blendDuration` 1 second). **When Added** says what happens next to other loaded scenes. Only one scene's pipeline and mood are in use at a time, and only scenes that set one of them count. The Dispatch Graph follows the same rules on its own, among the scenes that have one:

1. **Behavior:** Override beats Retain Current, which is used only while no Override scene is loaded.
2. **Priority:** then the higher one.
3. Then the scene loaded last (between two Retain Current scenes, the first).

The Hierarchy marks the scenes In Use or Waiting, and the Inspector says why a scene waits. When loading or unloading a scene changes which one is in use, its look fades in over its **Blend Duration** (after unloading the one in use, over that scene's). The pipeline switches at once, the Dispatch Graph between two frames. There is no fade for the first scene, when Open or New replaces every scene, or when you edit the settings.

## Groups, order and selection

Hierarchy groups organize actors in the editor only. They have no actor, no transform and nothing at runtime: the game, play mode and player builds see only the actors.

- **Attached groups:** a group sits at the scene root or under an actor (its owner; "New Group Inside" on an actor row). It holds some of that actor's children, and nested groups inherit the owner. A grouped actor's real parent is always the owner, so moving an actor into a group under another actor reparents it, keeping its world pose.
- **Transforming a group:** select the group and use Move, Rotate or Scale: the gizmo drives its member actors (nested groups included) around their shared center. Locked members and Composition Actors are skipped.
- **Show and focus:** double-click an actor row to move the Scene view to it, or Alt+click to blink it in the Scene view without selecting it (also Show in Scene / Focus in Scene in the row's menu). On a group row both act on all its actors together. The fold arrow still folds.
- **Copy and paste:** Ctrl+C copies the selected actors and groups with everything in them: children, components, prefab links, a group's actors and nested groups. Ctrl+V pastes next to the selected actor or group, else at the root of the active scene, as often as you like, also in another open scene or after the originals are gone. Under the same parent a pasted actor keeps its local pose, elsewhere its world pose. A name stays unless something there already has it.
- **When Paste is off:** the Paste buttons and menu entries are disabled while there is nothing to paste. They turn on as soon as you copy actors or groups, or copy their JSON text in another program.
- **What Paste adds:** Paste names the copied items after its label ("Pedestal, Sun +1"), or only counts them when there is no room. Its tooltip lists them, the number of actors and groups, and where they go.
- **Right-click in the Scene view:** a short right click opens the same menu for the actor under the mouse (and selects it), or for the active scene on empty space. Dragging, flying (right button with W/A/S/D/Q/E), using the wheel or holding the button for more than half a second moves the camera as before and opens no menu.
- **Duplicate:** Ctrl+D copies the selected actors and groups in place, each next to its original with a number ("Crate (1)").
- **Copied as JSON:** Copy puts the selection on the system clipboard as JSON text, so you can paste it in a text editor or a chat, change it, and copy it back. Paste takes that text from anywhere, also from another XGE editor. The actors look the same as in an `.xcs` file; only `format`, and `scenes` with their `actors` (each with an `id` of 32 hex digits), are required. Assets are named by GUID, so another project needs the same assets. When the clipboard holds other text, Paste uses what was last copied in this editor; broken JSON is refused with the reason in the Console. In a text field, Ctrl+C and Ctrl+V edit the text as usual.
- **Where they are:** the Tools ribbon (Scene > Actors), the Hierarchy's context menu, which also has Paste as Child and Paste in Group, and the keyboard while the Hierarchy or the Scene view has focus. References between copied actors point to the copies; other references stay, or become None in another scene. The copies are unlocked and selected, each paste or duplicate is one undo step, and nothing can be pasted into a locked place or in play mode.
- **Multi-select:** Ctrl+click adds or removes a row, Shift+click selects the range from the last clicked row. Actors and groups can be mixed. With two or more actors the Inspector shows the components they all have; a field whose values differ shows a dash (per element for vectors and colours), and an edit writes every actor. A flags field lists the flags, with "(some)" after those only some of the actors have; clicking a flag changes only that flag, and each actor keeps its others. Add Component adds to every actor that lacks the type; removing asks first.
- **Drag and drop:** drag one row, or the whole selection, onto another row. The top quarter drops before it, the bottom quarter after it, the middle inside (an actor becomes the parent, a group takes the items). A green line or outline shows a valid drop; a red outline and the reason show a refused one (play mode, locked items, Composition Actors, another scene, an item into itself).
- **Menus:** Move Up and Move Down (order among siblings), "Move out of <group>", "Move out of <actor>", "Group Selected" (actors that share a parent) and the "Move to" list of every group.
- **Order:** actors and groups interleave in a saved display order, an `order` number on the actor or group entry (written only when set). It's display only: the runtime keeps its own child order.
- **Notes:** a selected group shows its name, owner and members in the Inspector, plus a Notes card: Markdown (`**bold**`, `` `code` ``, headings, lists) with Edit and Preview. Notes are saved as `note` in the group's `editor` block. A note icon marks the row, and its tooltip shows the first lines.

```json
"groups": [
  { "id": "<guid>", "name": "Lights", "owner": "<actor id>", "order": 2, "editor": { "note": "# Lights\n- **one** lamp" } }
]
```

## Traits and layers

Every actor has its own traits (up to 32 yes-or-no labels) and is on one of 32 layers. Children don't inherit either.

- **Inspector:** the layer is the capsule under Active. The traits are the icons under the ID, and the arrow below them opens the row of named capsules, with + to add one. Clicking a capsule gives the trait to the children, its x takes it away. When the actor has children, the editor asks whether they change too, and the answer is one undo step. Locked actors and Composition Actors are read-only.
- **In Navmesh** is the engine's own trait: without it, bakes skip the actor's colliders. All actors have it to start with.
- **Project Settings > Traits and Layers** name them and give them an icon and a colour (`ProjectSettings/Traits.json`, `Layers.json`). Bits 0 to 7 belong to the engine, 8 to 31 to the project.
- **What reads layers:** collisions, ray casts, zones, Nav Surface and sound occlusion, and `Camera` > Layers. What a camera leaves out still casts shadows, and light comes from everywhere. Meshes drawn from scripts are on the Default layer.
- **Files:** `"traits"` and `"layer"` on the actor, only when they aren't the default. A prefab instance overrides single traits, and the layer on its own.

```csharp
const NodeTraits Flammable = (NodeTraits)(1u << 8);      // the first project trait

actor.SetTrait(Flammable, true);
if (actor.HasTrait(Flammable)) { }
if (actor.MatchesTraits(NodeTraits.HasTransform | Flammable, without: NodeTraits.InactiveInHierarchy)) { }
actor.Layer = 2;

camera.Layers = ~(1u << 2);                              // all but layer 2
```

`MatchesTraits` asks several things at once. `HasTransform`, `Inactive` and `InactiveInHierarchy` are kept by the engine: they can be asked for, not set. So is `Prefab`, which the editor keeps on the root of each prefab instance. The Inspector and the Hierarchy show it, `@trait:prefab` and the filter find it, and it goes when the instance is unpacked. It isn't saved, and a built game doesn't have it.

Editor scripts can use the same controls from `xg.editor`: `IconField` (an icon and its tint), `LayerMaskField`, `TraitMaskField`, and `NodeLabelLook` for a trait's or layer's icon and colour.

## Layers and traits in the Hierarchy

- **Show in Rows** (the button after the filter) shows each actor's **Layers** and **Traits** after its name. Both are off at first. The Default layer shows nothing, and a crossed-out icon means navmesh bakes skip the actor. **Layer Names** adds the layer's name while the panel is wide enough.
- **Click** an icon, or the faint one in an empty place while the mouse is over the row, to change the layer or the traits with the same lists as the Inspector. On a selected actor it changes the whole selection. Locked actors show theirs but don't change.
- **Search:** `@layer:<name>` and `@trait:<name>` find actors by either, also while the icons are off.
- **Filter** keeps the actors on any of the picked layers that have any (or all) of the picked traits, under their parents. The line under the toolbar lists what is picked; Clear shows every actor again.

These are view settings, saved with the panel's layout, so they aren't undoable. Changing a layer or a trait is.

## Actor references

`ActorRef` and `ComponentRef<T>` (`xgSharedKit.Managed/ActorRef.cs`) are fields that point at another actor, or at its first component of type T (`Value`, resolved on use and cached). The Inspector field shows the target's icon and name and the component type.

- **Arrow:** opens the actor picker (the same picker as Add Component and asset fields): Recent, Favorites and By hierarchy (scene, groups and parent actors), None, the current actor and Use Selected. Actors without T are left out, with a note saying how many. The search takes text and `@scene:<name>` / `@has:<component>`.
- **Click** anywhere else on the field: blinks the target's row in the Hierarchy (opening its parents and scrolling to it) and draws a blinking bracket around it in the Scene view, or an arrow at the view's edge when it's out of view. The selection doesn't change.
- **Double-click:** also moves the Scene view to the target.
- **Drag** an actor from the Hierarchy onto the field: outlined green when the actor qualifies, red when it lacks T. Pressing a Hierarchy row selects it only on release, so dragging keeps the Inspector on the current actor.
- **Self:** the picker's Self row (or picking or dropping the field's own actor) points the field at the actor that holds it. The field reads "Self (<name>)".

Self is a mode, not an id: it saves as `{"$actorRef": "self"}` everywhere, so a copied actor or an archetype spawn points at itself. `IsSelf`/`SetSelf()` in code; setting `ID` leaves the mode. The id is filled in when the component is attached (`Actor.AddComponent`) or has its fields applied (`ReloadState`), through `ActorRef.BindSelf`; until then the reference is unset.

- At runtime and in captures they hold the target's `ActorID`, as `{"$actorRef": <id>}`. Play, Stop and hot reload keep them.
- A scene saves the target's scene-local actor id (`{"$actorRef": "<actor id>"}`) and maps it back to the new runtime id when it loads, after every actor exists. A target outside the scene saves as 0 (none).
- Scene data built for the player stores `"#<index>"` (the actor's place in the data), which `SceneLoader` maps the same way.
- Archetypes don't keep references yet.

## Drag and drop assets

Drag an asset from the Navigator (a file tile, a Details row or a model's item) into the Scene view, onto a Hierarchy row or onto an asset field in the Inspector. A chip follows the mouse with the asset's thumbnail, its name and what a release would do there. Its edge is green when the drop is allowed and red with the reason when it isn't, and the cursor turns into a "not allowed" sign. Escape cancels.

Dragging doesn't select the asset, so the Inspector keeps showing your actor. A click selects it when you release the button.

While you drag an asset, or actors from the Hierarchy, panels open on the way:

- **Tabs:** rest on a tab for a moment to open it. That works for a folded panel in an Auto Hide strip, for a panel behind another tab, and for the component tabs of the Inspector. For example, drag a material to the folded Inspector, then to the Mesh Renderer tab, and drop it on the material field.
- **Auto Hide panels:** an opened panel folds again when the drag leaves it, so the Navigator or the Hierarchy gets out of the way. After a drop the panel stays open until you click outside it.

- **Prefabs, archetypes and models** (`.fbx`, `.xcv`) are placeable. A model becomes an actor with a Transform and a Mesh Renderer, with its submesh materials filled in from the model's import settings.
- **Scene view:** a preview of the actor follows the mouse, resting upright with the bottom of its bounds on the surface under the cursor. It looks for, in order: a physics collider, an actor's bounds, the ground plane (y = 0), and finally a point 10 units along the ray. Hold Alt to turn the actor so its up axis follows the surface normal. A ring and a short tick mark the hit point and the normal. Releasing keeps and selects the actor; leaving the view removes the preview.
- **Materials in the Scene view** show on the submesh under the cursor while you hover, and Shift puts them on the whole actor. Moving away puts the old material back. Only a release changes the scene, so hovering never marks it unsaved. Archetype parts take materials in the Archetype Editor instead.
- **Hierarchy:** drop above or below a row to place the actor beside it, or onto a row to place it under that actor, in that group or at the scene's root. A material dropped onto a row with a Mesh Renderer goes on the whole actor; it previews while you hover.
- **Inspector fields:** an asset field takes an asset of its kind. The Collider Mesh field takes a model, as the whole model. Disabled fields, the wrong kind of asset and editor-only assets in runtime fields are refused. Actor reference fields still take only Hierarchy actors.

Placing is refused while playing, into a locked scene, group or actor, under a Composition Actor, for a prefab that would contain itself, and for internal engine assets.

## Actor and group icons

Actors and Hierarchy groups can show a custom icon instead of the defaults: an orange shaded cube for actors (green for Composition Actors) and the group brackets. It's editor-only, like the hidden and locked flags: the game, play mode and player builds never see it.

- **Changing it:** click the icon on a Hierarchy row or the icon next to the actor's name in the Inspector, or use "Change Icon..." in the Hierarchy menu. The picker has a search field, the built-in icons and the project's icons, a tint row for built-in icons and Reset to Default. On a selected row, the choice applies to the whole selection.
- **Project icons:** every PNG or BMP inside a folder named `Icons` (any case, at any depth under `Assets/`, so `Assets/Icons` and `Assets/UI/ICONS` both count). New files show up when the asset index rescans. Images are shrunk to 64 px with a smooth filter when they load, and an image without any transparency gets its background removed: the colour shared by the four corners, filled in from the edges, becomes transparent with soft edges (areas of that colour enclosed by the drawing stay).
- **Not editable:** locked actors and groups (also when a parent, group or the scene is locked) and Composition Actors, which keep their archetype look.
- **Saved as** `icon` (a built-in icon name such as `"Camera"`, or a project path such as `"Assets/Icons/enemy.png"`) and an optional `iconColor` (`"#RRGGBB"`) in the actor's or group's `editor` block, written only when set:

```json
{ "id": "...", "name": "Goblin", "editor": { "icon": "Assets/Icons/enemy.png" } }
```

## Play mode and hot reload

- Save, Open, New and scene authoring are blocked while playing.
- Members keep their `ActorID`s through Play and Stop: Stop restores values and keeps ids, so the scene is unchanged after Stop.
- Components from the game project are adopted by that module. On hot reload they're recreated with their values, and their component ids come back from the last known order.

## Code map

| Piece | Where |
|---|---|
| Format (parse, write, ordering, checks, references) | `xgEditorKit.Managed/assets/SceneAssets.cs` (`SceneAsset`, `SceneActorAsset`, `SceneComponentAsset`, `SceneCompositionAsset`) |
| Loaded scenes, capture, load, save, authoring | `xgEditor.CoreCLR/editor/scene/SceneManager.cs`, `EditorScene.cs` |
| Scene Settings | `SceneSettingsAsset` in `SceneAssets.cs`, `SceneManager.EditSettings`, `xgEditor.CoreCLR/editor/inspector/SceneInspectorTool.cs` |
| Component ids | `xgEditor.CoreCLR/editor/scene/ComponentIds.cs` |
| Actor and group icons | `xgEditor.CoreCLR/editor/scene/EditorIcons.cs`, `IconPicker.cs`, `editor/project/IconLibrary.cs`; state in `ActorEditorState` |
| Menus, ribbon, Hierarchy menu | `xgEditor.CoreCLR/editor/scene/SceneCommands.cs`, `VisibilityCommands.cs` |
| Groups, order, moves | `SceneManager` ("Hierarchy order and moves"), `EditorScene` (`OwnerOf`, `MembersOf`, `Sorted`) |
| Hierarchy drag and drop | `xgEditor.CoreCLR/editor/HierarchyDrop.cs` |
| Multi-actor and group Inspector | `xgEditor.CoreCLR/editor/inspector/MultiActorInspectorTool.cs`, `GroupInspectorTool.cs`; mixed values in `SerializedProperty` |
| References | `xgSharedKit.Managed/ActorRef.cs`, `xgEditorKit.Managed/ReferenceDrawer.cs` (`ReferenceDrawer`, `DragPayload`), `ActorPicker.cs` (`ActorPicker`, `IActorBrowser`); blink and focus in `xgEditor.CoreCLR/editor/scene/ActorPing.cs` |
| Prefab instances in scenes | `xgEditor.CoreCLR/editor/prefab/PrefabInstances.cs` (see [Prefabs](xge-prefabs.md#code-map)) |
| Modals (save as, open, unsaved) | `xgEditor.CoreCLR/editor/scene/SceneDialogs.cs`; actors rename through the shared `RenameDialog` |
| Composition Actor spawn hook | `CompositionComponents.Spawned` (`xgEditor.CoreCLR/editor/archetype/`) |

---

## Runtime loading

Each scene builds to `Library/Data/Scenes/<guid>.xds`: its actors with their parents, transforms and components, and the saved field and data values, without editor-only data. Prefab instances are expanded into plain actors by the build. `xg.SceneLoader.Load(guid)` creates them in the calling module; `SceneLoader.LoadAsync(guid)` reads the file on a worker and spawns the actors over several frames, with the roots inactive until everything exists (see [Prefabs](xge-prefabs.md#async-operation)). A scene's pipeline, mood and Dispatch Graph are built with it and come into use when it loads.

`SceneLoader.Unload(guid)` destroys a loaded scene's actors and takes its pipeline, mood and Dispatch Graph away; for a scene that is still loading it cancels the load. `SceneLoader.Scenes` lists what is loaded and `IsLoaded(guid)` asks for one. This covers the scenes the module loaded itself: in a built game that includes the start scene, in play mode not the scenes open in the editor.

The start scene (Project Settings > Game) goes into `GameSettings.xgs`, and the project's game module opens it when a game run starts (`GameScriptHost.Init`), as in Play Standalone.

## Future design

Not implemented yet:

- **Additive scenes:** remembering the open scenes between editor runs, and moving actors between scenes.
- **Player packing:** packing the built scenes with the rest of the data, and applying composition overrides at load.
- **Removing an authored component per instance.**
- **Class renames:** a `[FormerlyNamed("Old.Name, Assembly")]` attribute checked on load.
- **References between components or actors** stored as (actor id, component id).

## Renamed types and fields

A scene stores each component by its type key (`"Full.Name, Assembly"`) and its fields by name. When code renames them, `[FormerlyNamed("Old.Name")]` keeps older scenes loading: on a component type it maps the old type key to the new one, and on a field, enum or struct the saved value is applied under the new name. For example, `xg.ArchetypeDriver` (formerly `xg.ObjectDriverComponent`) reads data saved with the old `Object` field.
