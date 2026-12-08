# XGE Archetypes and the Archetype Editor

> Status: current implementation (2026-12), early. Future design is listed at the end. See the [README](../README.md) for the overall status table, and [Data and assets](xge-data.md#archetypes-xco) for the build format.

An **archetype** (`.xco`) is an authored object made of parts: a tree of **Objects** (meshes and named points) joined by **Jointers**, built once into a compact data file and drawn by a single `ArchetypeDriver` component on one actor. A character, a turret, a door with its frame, a tower: anything that is one thing in the game but several pieces in the art.

![The Archetype Editor](images/archetype-editor.png)

---

## Why archetypes

Building a multi-part object out of scene actors works, but it scales badly. Every part becomes an actor with a transform, a mesh renderer and a place in the Hierarchy; every copy of the object repeats all of them; and nothing says which parts belong together, which are meant to be reached by scripts, and which are only art. Archetypes split those concerns:

- **One actor per instance.** The composition lives in an asset. Placing it adds one actor with an `ArchetypeDriver`; the parts are drawn by the native `ArchetypeDriveSystem` from baked poses, without an actor, transform or component each. Instances share the loaded data.
- **An explicit surface.** Each Object says how visible it is outside the composition. Most parts are internal and cost nothing. A part that scripts need to find is exposed as a **Composition Proxy** (a named point, such as a muzzle or a grip). A part that needs behaviour is exposed as a **Composition Actor**, a real actor with components.
- **Authored in one place.** The Archetype Editor edits the tree, poses, meshes, materials and components of exposed parts together, with a live preview, and nothing is written until Save.
- **Room to grow.** Jointers are fixed today. The same tree is where animation (bones, animated Jointers, a timeline) and physics (bodies and joints) will attach, which is why the parts are joined by Jointers rather than plain parenting.

The name: an Archetype is the authored template, and an instance is an actor driven by it. (xge's ECS-style data pools are a separate thing; see [Actors and components](xge-components.md).)

---

## The model

| Term | Meaning |
|---|---|
| **Object** | A node of the archetype tree. Has a name, a parent and a Jointer pose. |
| **Mesh Object** | Draws chosen submeshes of a model asset, each with its own material. Unticked submeshes keep their material but aren't built or drawn. |
| **Proxy** | A named point with no geometry (the root of a new archetype is one). |
| **Jointer** | How an Object hangs from its parent. Today always **Fixed**: a position, rotation and scale relative to the parent. |
| **Expose** | `None` (internal: drawn, invisible outside the composition), `Actor` (a Composition Actor) or `Proxy` (a Composition Proxy). |
| **Composition Actor** | A real actor spawned under the driving actor, held at the Object's pose, with the components authored on the Object. Shown locked in the Hierarchy. |
| **Composition Proxy** | A named point a script queries with `ArchetypeDriver.TryGetProxy(name, out pose)`. |

```
Blocky.xco                                  Hierarchy (one placed instance)
  Root            Proxy                       Blocky              ArchetypeDriver, Bobber
  ├─ Neck         Proxy                       └─ Torso  🔒        Composition Actor (if exposed)
  │  ├─ Head      Mesh  cube / BlockySkin
  │  ├─ LeftEye   Mesh
  │  └─ RightEye  Mesh
  ├─ RightShoulder Proxy
  │  ├─ RightArm  Mesh
  │  └─ RightGrip Proxy  (exposed: Proxy)    ← scripts: driver.TryGetProxy("RightGrip", out pose)
  └─ Torso        Mesh
```

### From asset to screen

1. **Author**: the `.xco` is JSON with an embedded meta: Objects with node GUIDs, name, kind, expose mode, Jointer pose, model and parts, and the authored components of exposed actors.
2. **Build**: the background pipeline writes `Library/Data/Archetypes/<guid>.xdo`: nodes parents first with poses baked relative to the root and to the nearest exposed actor, parts, names with hashes for fast proxy lookups, and authored components. Duplicate exposed names, missing parents and cycles fail the build with a message.
3. **Load**: the asynchronous `archetype` resource loads the `.xdo`, and reloads it when it's rebuilt.
4. **Draw**: `ArchetypeDriveSystem` draws every instance each frame: a part's world matrix is model part × baked node pose × actor world. Its draws go to the renderer in the same list as `MeshRenderer` draws.
5. **Spawn**: exposed actors are spawned under the driver with transforms held at the composition's pose, and get their authored components. They are despawned with the driver, when its archetype changes, or when the asset is rebuilt.

---

## The Archetype Editor

Open it by double-clicking an `.xco` in the Navigator, with Scene > Assets > Edit Archetype, or with **Edit Archetype** on an Archetype Driver's Inspector card. It opens as a tab in the centre, next to Scene and Game. New archetypes come from Scene > Assets > **Create Archetype** (a root proxy) or **Archetype from Model** (a root proxy plus one Mesh Object per mesh of the selected model).

The header shows the archetype's name, its build status chip and its path; a dot after the name marks unsaved changes. The editor is split into four parts: tools and the Objects tree on the left, the preview in the middle, and the Object's properties under side tabs on the right.

### Tools, Objects and Tags

![Tools card, Objects tree and Tags](images/archetype-tools-objects.png)

- **Save / Revert / Save As...**: the editor edits a draft. Save writes the `.xco` and starts its rebuild; Revert drops the draft; Save As writes a copy (through the shared Save As dialog, with a folder picker) and continues editing the copy.
- **Select, Move, Rotate, Scale**: Select is active. The transform gizmos for Objects come later; until then, poses are edited in the Jointer card.
- **Add Mesh / Add Proxy** add a new Object under the selected one; **Remove** removes the selected Object with its children.
- **Objects**: the tree. Mesh Objects have the mesh icon, proxies the pink gizmo icon. A marker on the right of a row shows its expose mode: a pink proxy mark for a Composition Proxy (RightGrip above), a green actor mark for a Composition Actor.
- **Tags**: the archetype's user tags, stored in its embedded meta, used by the Navigator's tag search like any asset's.

### Preview

![Preview](images/archetype-preview.png)

The preview draws the **unsaved draft**, so every edit shows at once, through the editor's own render world (its own light and environment, untouched by the scene). Proxy axes and Object names are drawn over it, and the selected Object gets a marker. Left or right drag orbits, middle drag pans, the wheel zooms. The gear menu toggles the overlays (Proxy Axes, Names). The footer counts proxies, draws and triangles.

### Properties

![Properties: Naming, Jointer, Mesh and Material, Components](images/archetype-properties.png)

The right side is laid out like the Inspector: a vertical tab strip (All, Naming, Jointer, Mesh and Material, Components) and cards for the selected Object, with its name and kind at the top.

- **Naming**: the Object's name and its **Expose** mode. Names of exposed Objects must be unique, because scripts and scenes find them by name.
- **Jointer**: the parent (reparenting keeps the Object's place in the composition), the type (Fixed), and the pose. The number fields carry x/y/z notch tags; rotation is in degrees with a -180..180 range line. Bone binding is reserved for animation.
- **Mesh and Material**: the model picker, then a Mesh / Submesh | Material table: the tick says whether a submesh is drawn, the picker sets its material. This is the same control as the Mesh Renderer's Inspector card and the Model Editor.
- **Components**: the components of a Composition Actor (below).

### Editing a material in place

![Edit Here: the Material Editor inside the Archetype Editor](images/archetype-edit-here.png)

**Edit Here** mounts the Material Editor for one of the Object's materials inside the card: its own preview sphere, the shader, the parameters and textures, and Save / Revert. With **Auto Apply** on, the archetype preview draws the material's unsaved draft too, so a colour change can be judged on the actual object before it's saved. Nothing is written until the material's own Save.

### Components of a Composition Actor

![Authored components](images/archetype-components.png)

Expose an Object as **Actor** and the Components card lists the components it will have, with **Add component** (the same catalogue as the Inspector's Add Component) and **Remove** per component. The fields are drawn by the usual property drawers, so attributes such as `[NotchTags]` and custom drawers (the Orbiter's `[Angle]` dial above) work here as in the Inspector. Values are stored in the `.xco` in the same form a scene uses, and a component type whose script isn't loaded is kept as authored, with a note.

Every placed instance spawns that actor with those components. In a scene, an instance can override the fields of an authored component or add components to a Composition Actor; the scene stores only the differences (see [Scenes](xge-scenes.md#composition-overrides)).

---

## Placing archetypes

![Archetype Driver card in the Inspector](images/archetype-driver-card.png)

Select an `.xco` in the Navigator, then use Scene > Actors > **Add Selected Archetype** (or "Add <name>" in the Hierarchy's right-click menu). The new actor goes where new actors go (next to the selected actor or group, else the active scene's root). An instance is an ordinary actor with a Transform and an **Archetype Driver** component: the Archetype picker, Hidden, and **Edit Archetype**. Other components sit beside it as usual (SampleGame's Blocky also has a Bobber).

- Composition Actors appear under the instance in the Hierarchy with a green link icon instead of a lock. Their transform is driven by the composition: the Inspector says so, and the transform tools leave them alone. Their components can still be edited per instance.
- A Composition Actor can't be removed from the scene, and Remove Component is disabled on it; change the archetype instead.

## From the Inspector

![Archetype inspector tool](images/archetype-inspector.png)

Selecting an `.xco` in the Navigator shows a compact Archetype Editor in the Inspector: tools (with **Open in Archetype Editor**), a smaller preview, the Objects tree and the selected Object's cards under the same side tabs. It works on the same draft model, so small fixes don't need the full editor.

---

## Scripting

```csharp
public sealed class Shooter : Component, IComponentUpdate<Shooter>
{
    public static void OnUpdate(Shooter shooter, float deltaTime)
    {
        if (shooter.GetComponent<ArchetypeDriver>() is not ArchetypeDriver driver)
            return;
        if (driver.TryGetProxy("Muzzle", out TransformData muzzle))
            Debug.Log($"muzzle at {muzzle.PositionX}, {muzzle.PositionY}, {muzzle.PositionZ}");
    }
}
```

| `ArchetypeDriver` | |
|---|---|
| `Archetype`, `Hidden` | The asset (by GUID) and visibility |
| `TryGetProxy(name, out TransformData)` | World pose of a Composition Proxy |
| `TryGetNodeMatrix(name, world)` | World matrix of any node, into a 16-float span |
| `GetCompositionActor(name)`, `ArchetypeDriver.IsCompositionActor(id)`, `ArchetypeDriver.CompositionOwner(id)` | Reach exposed actors, and find the driver of one |
| `ArchetypeDriver.DrawCount(out readyObjects)` | Parts drawn last frame, across every instance |

The driver data lives in the engine pool `xg.ArchetypeDriver`, so native modules can drive archetypes the same way.

---

## Code map

| Piece | Where |
|---|---|
| Asset format and build | `xgEditorKit.Managed/assets/ArchetypeAssets.cs` |
| Runtime resource and drawing | `xgCore/ArchetypeResources.*`, `ArchetypeDriveSystemImpl.*`, `xgBase/public/xgArchetypeDriver.h` |
| Managed component | `xgSharedKit.Managed/ArchetypeDriver.cs` |
| Editor | `xgEditor.CoreCLR/editor/archetype/` (`ArchetypeEditorView`, `ArchetypeEditorPanel`, `ArchetypePreview`, `ArchetypeToolDriver`, `ArchetypeDriverEditor`, `CompositionComponents`) |
| Scene overrides | `xgEditor.CoreCLR/editor/scene/SceneManager.cs`, `xgEditorKit.Managed/assets/SceneAssets.cs` |

---

## Future design

Not implemented yet:

- **Gizmos in the preview:** move, rotate and scale Objects in the preview with the Scene view's transform tools.
- **Animation:** `.xda` animation data, skinned meshes, Objects bound to bones, animated Jointers, and the Timeline under the editor (a placeholder today).
- **Physics:** bodies on Objects and Jointers that are joints (hinge, slider, ball) instead of fixed.
- **Variants:** archetypes that derive from another and change a few Objects.
- **Nested archetypes:** an Object that is itself an archetype.
