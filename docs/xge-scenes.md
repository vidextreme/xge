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
| Runtime data (`Library/Data/Scenes/<guid>.xdn`) and loading (`xg.SceneLoader.Load(guid)`) | Working (Play Standalone opens the start scene); composition overrides not applied yet |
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
- **Field values** use the hot-reload capture form: `{ field: { type, value } }` for the Inspector-visible fields. Data components (`ComponentDataSet`) also save one `data` entry per element, captured from the boxed struct.
- **Unknown top-level keys** are kept on rewrite, so scene-wide settings can be added later.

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

- **File menu:** New Scene, Open Scene... (a list of the project's scenes), Save Scene, Save Scene As... (the editor's standard Save As dialog: a name, and a folder picker that starts in the scene's folder or `Assets/Scenes` and can create folders). New and Open ask to save, discard or cancel when a loaded scene has unsaved changes.
- **Navigator:** double-click a `.xcs` to open it. Scene > Assets and the background menu have "Create scene".
- **Hierarchy:**
  - the `+` button and right-click menu: Create Actor (next to the actor or group, or at the root of the scene), plus "Create Actor in <group> (Group)" or "Create Child Actor of <actor> (Actor)", Add selected object (the `.xco` selected in the Navigator), Rename..., Delete Groups are listed under "Move to" in a scrollable list (also for actors already in a group: the list then starts with the scene root, and the current group is disabled); new groups ask for a name first.
  - scenes are selectable: clicking a header (or empty space, for the active scene) selects it. The last selected scene is the active one (marked with a chip when several are open), and the footer shows where new actors go
  - Rename and Delete apply to scene members only
- **Toolbar:** the active scene's name (with the unsaved dot) follows the project name.
- The last opened scene is stored in `Library/EditorState.json` (per user, not in source control) and reopened with the project. Without one, the editor starts with an Untitled scene.
- **Unsaved changes** are found by comparing a fresh capture of the scene with the last saved or loaded content, at most once a second.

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
| Component ids | `xgEditor.CoreCLR/editor/scene/ComponentIds.cs` |
| Actor and group icons | `xgEditor.CoreCLR/editor/scene/EditorIcons.cs`, `IconPicker.cs`, `editor/project/IconLibrary.cs`; state in `ActorEditorState` |
| Menus, ribbon, Hierarchy menu | `xgEditor.CoreCLR/editor/scene/SceneCommands.cs` |
| Modals (save as, open, unsaved) | `xgEditor.CoreCLR/editor/scene/SceneDialogs.cs`; actors rename through the shared `RenameDialog` |
| Composition Actor spawn hook | `CompositionComponents.Spawned` (`xgEditor.CoreCLR/editor/archetype/`) |

---

## Runtime loading

Each scene builds to `Library/Data/Scenes/<guid>.xdn`: its actors with their parents, transforms and components, and the saved field and data values, without editor-only data. `xg.SceneLoader.Load(guid)` creates them in the calling module. The start scene (Project Settings > Game) goes into `GameSettings.xgs`, and the project's game module opens it when a game run starts (`GameScriptHost.Init`), as in Play Standalone.

## Future design

Not implemented yet:

- **Additive scenes:** loading several scenes at once (`SceneManager.LoadAdditive` exists, with no UI), choosing the active scene, and moving actors between scenes.
- **Player packing:** packing the built scenes with the rest of the data, and applying composition overrides at load.
- **Removing an authored component per instance.**
- **Class renames:** a `[FormerlyNamed("Old.Name, Assembly")]` attribute checked on load.
- **References between components or actors** stored as (actor id, component id).
- **Scene-wide settings** (lighting, environment) in their own top-level keys.

## Renamed types and fields

A scene stores each component by its type key (`"Full.Name, Assembly"`) and its fields by name. When code renames them, `[FormerlyNamed("Old.Name")]` keeps older scenes loading: on a component type it maps the old type key to the new one, and on a field, enum or struct the saved value is applied under the new name. For example, `xg.ArchetypeDriver` (formerly `xg.ObjectDriverComponent`) reads data saved with the old `Object` field.
