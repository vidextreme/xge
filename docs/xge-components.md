# XGE Actors and Components (C#)

> Status: current implementation (2026-12). Future design is listed at the end. See the [README](../README.md) for the overall status table.

Gameplay code is written in C# against `xgSharedKit.Managed`, and runs the same way in CoreCLR modules (editor) and NativeAOT modules (runtime). Native identity, the scene graph and transforms are covered in [SceneGraph and Actors](xge-scenegraph.md); the native data pools behind data components are in [Native component data](xge-components2.md).

| Piece | State |
|---|---|
| `Actor` API (create, hierarchy, components, move/copy, clone, destroy later) | Working |
| Active and inactive actors (`SetActive`, `ActiveInHierarchy`, `OnActivated`/`OnDeactivated`) | Working: packed active elements per native pool |
| Prefabs at runtime (`Prefab`, `Spawn`, `SpawnAsync`, `Capture`) | Working, see [Prefabs](xge-prefabs.md) |
| Object components (any object, `IComponent`, `Component`) | Working, including runtime attachment |
| Behaviour updates (`IComponentUpdate<T>`, CRTP) | Working, every frame in play |
| Native `Transform` (optional per actor) | Working: proxy over the engine's `TransformSystem` |
| Data components (`ComponentDataSet<...>`, `IComponentData`) | Working: data lives in native pools |
| Data updates (`IComponentDataUpdate<...>`) | Working: inline or as parallel job ranges, with command buffers |
| Scheduling data updates by declared access across groups | Planned |

---

## Actor

An `Actor` is a handle on a native actor (a global `ActorID`) plus the components this module attached to it. Everything below lives in `xgSharedKit.Managed` (`Actor.cs`, `ActorHierarchy.cs`, `ActorComponents.cs`) and works the same in the editor and in a game run. Structural changes (create, destroy, add or remove components, reparent) are main-thread only; from parallel data updates, record them in the `CommandBuffer` (see [Deferred changes](#deferred-changes-from-data-updates)).

The examples use these namespaces and a few sample components:

```csharp
using xg;
using xg.math;

public sealed class Health : Component { public float Value = 100.0f; }
public sealed class Armor : Component { public float Rating = 5.0f; }
public sealed class Weapon : Component { public float Damage = 10.0f; }
```

### Create, name and destroy

```csharp
Actor player = Actor.Create("Player");                                          // a root actor, no Transform
Actor gun = Actor.Create("Gun", player);                                        // under player
Actor crate = Actor.Create("Crate", new Vector3(2, 0, 5), Quaternion.Identity); // with a Transform at a world pose

player.Name = "Hero";
bool alive = player.IsValid;          // false once destroyed

crate.Destroy();                      // now, with everything under it
gun.Destroy(3.0f);                    // after 3 s of game time (0 = once this frame's updates are done)
player.DestroyChildren();             // everything under player; player stays
```

- `Actor.Create` asks the engine for a new global `ActorID` and registers the managed `Actor` in the module's `ActorRegistry`. A new actor has no Transform unless the overload with a position makes one (or `AddTransform` adds it).
- `Destroy` detaches every component, unregisters the actor and destroys it natively. Native destruction takes the whole subtree, children first; every module hears about each destroyed actor through a destroy listener and releases its own `Actor` object. Using a destroyed actor throws `ObjectDisposedException`.
- `Destroy(seconds)` counts down with the component updates, so it waits while they're paused (edit mode, a paused game).

### Hierarchy

```csharp
gun.SetParent(player, keepWorld: true);     // keep the world pose (false keeps the local pose)
gun.Parent = player;                         // same as keepWorld: true
gun.SetParent(null, keepWorld: true);        // back to the root

Actor? barrel = player.Find("Gun/Barrel");   // a path of child names under player
ActorID? anyId = player.FindID("Gun/Barrel"); // the same path, also through actors other modules made
Actor top = gun.Root;                        // the topmost ancestor this module knows
bool under = gun.IsChildOf(player);          // at any depth

foreach (Actor child in player.Children)     // direct children, in order
    Debug.Log(child.Name);
List<Actor> children = new();
player.GetChildren(children);                // the same, into a reused list
int count = player.ChildCount;
```

`Find`, `Root`, `Children` and `GetChildren` return the actors this module knows; `FindID(path)` and `ActorTree` (`GetRoots`, `GetChildren`, `GetParent`, `SetParent(child, parent, keepWorld)`, `GetComponents`) see every module's actors.

### Active and inactive actors

```csharp
Actor door = Actor.Create("Door");
door.SetActive(false);                // its own flag
bool self = door.ActiveSelf;          // false
bool live = door.ActiveInHierarchy;   // false when it or any ancestor is inactive
door.SetActive(true);

ActorID other = door.ID;              // any actor, whichever module made it
ActorTree.SetActive(other, false);
bool otherSelf = ActorTree.IsActiveSelf(other);
bool otherLive = ActorTree.IsActiveInHierarchy(other);
```

An actor is active in the hierarchy only when it and every ancestor are active. While it's inactive:

- its components get no updates or fixed updates, and nothing draws, lights or simulates it: mesh renderers, archetype drivers, lights, cameras, colliders and physics bodies skip it. Each native data pool keeps its active elements packed first, so systems loop over active elements only (the Transform pool is the exception: poses stay readable and writable).
- components hear about the change through `OnDeactivated` and, later, `OnActivated`:

```csharp
public sealed class Beacon : Component
{
    protected override void OnActivated() => Debug.Log($"{Actor.Name} is on");
    protected override void OnDeactivated() => Debug.Log($"{Actor.Name} is off");
}
```

`IComponent` has the same two methods as default interface methods. Components added to an inactive actor start detached from the updates. The active flag is saved in scenes and prefabs (`"active": false`), restored at Stop, and toggled by the checkbox before the actor's name in the Inspector; the Hierarchy dims inactive actors.

### Components

```csharp
Health health = player.AddComponent<Health>();       // a new instance
player.AddComponent(typeof(Armor));                   // by type
player.AddComponent(new Weapon { Damage = 25 });      // an existing object

Health? h = player.GetComponent<Health>();            // the first that `is Health` (interfaces work)
bool armored = player.HasComponent<Armor>();
bool armoredToo = player.HasComponent(typeof(Armor));     // by type
if (player.TryGetComponent(out Weapon? weapon))
    weapon.Damage *= 2;
Armor armor = player.GetOrAddComponent<Armor>();

List<Component> all = new();
player.GetComponents(all);                            // every match, in order (the Transform first when it matches)
IReadOnlyList<object> attached = player.Components;  // what this module attached

Weapon? held = player.GetComponentInChildren<Weapon>();                     // this actor, then its subtree depth first
Weapon? any = player.GetComponentInChildren<Weapon>(includeInactive: true); // inactive actors too
Health? owner = gun.GetComponentInParent<Health>(includeSelf: false);       // up the ancestors

player.RemoveComponent<Armor>();
player.RemoveComponent(health);

Transform transform = crate.AddTransform();           // the optional native Transform
transform.LocalPosition = new Vector3(0, 1, 0);
Transform? same = crate.Transform;
crate.RemoveTransform();
```

### Move and copy components

```csharp
Actor left = Actor.Create("Left");
Actor right = Actor.Create("Right");
Weapon sword = left.AddComponent<Weapon>();

left.MoveComponent(sword, right);                         // the same object, detached here and attached there
Weapon? copy = right.CopyComponent<Weapon>(left);         // a new Weapon on left with the same values
Actor.CopyComponent(sword, left, CopyMode.Overwrite);     // paste into left's existing Weapon (static: any actor's component)
right.CopyComponents(left, CopyMode.SkipIfPresent);       // every component (and the Transform's pose)
Actor.CopyValues(sword, copy!);                           // values only, between two components of one type
```

- `CopyMode.Add` adds another component, `Overwrite` pastes into the existing one (adding one when there's none), `SkipIfPresent` keeps the existing one.
- Copies carry the Inspector-visible fields and the data elements of data components. `[DontCopy]` keeps a field out (also out of `Clone` and `Capture`), and `IComponentCopy.OnCopied(source)` copies whatever else a copy needs:

```csharp
public sealed class Inventory : Component, IComponentCopy
{
    public int Slots = 8;
    [DontCopy] public int CachedWeight;
    private readonly List<string> _items = new();

    public void OnCopied(object source) => _items.AddRange(((Inventory)source)._items);
}
```

- `MoveComponent` can't move the Transform: the target gets this actor's pose and this actor loses its Transform. A component from another module (a game script, seen from the editor) is copied through the module that defines it.

### Clone, capture and spawn

```csharp
Actor clone = player.Clone();                                    // next to it: same parent, same local pose
Actor moved = player.Clone(parent: gun, keepWorld: false);       // under gun, with player's local pose

Prefab snapshot = player.Capture();                              // the actor and its subtree, as they are now
Actor fromSnapshot = snapshot.Spawn(new Vector3(0, 0, 10), Quaternion.Identity);

PrefabRef turret = PrefabRef.FromText("1d2bc15ff7584c6d9d22ade9ea5b6f79");   // usually a field set in the Inspector
Actor? placed = Actor.Spawn(turret, new Vector3(4, 0, 0), Quaternion.Identity, configure: a => a.Name = "Turret 1");
Operation<Actor> loading = Actor.SpawnAsync(turret);             // loads and spawns over several frames; await it
```

References between the copied actors (`ActorRef`, `ComponentRef<T>`) point at the copies, references to other actors stay as they are, and self references follow each copy. Prefabs, async spawning and `Operation` are covered in [Prefabs](xge-prefabs.md).

### Deferred changes from data updates

Parallel data updates can't change structure directly; they record it and the main thread plays it back after the pass:

```csharp
public struct Fuse : IComponentData { public float Seconds; }

public sealed class Bomb : ComponentDataSet<Fuse>, IComponentDataUpdate<Bomb, Fuse>
{
    public static PrefabRef Explosion;

    public static void OnDataUpdate(ref Fuse fuse, in DataUpdateContext ctx)
    {
        fuse.Seconds -= ctx.DeltaTime;
        if (fuse.Seconds > 0)
            return;
        ctx.Commands.Spawn(Explosion, Vector3.Zero(), Quaternion.Identity, configure: blast => blast.Destroy(2.0f));
        ctx.Commands.Destroy(ctx.Actor);
    }
}
```

`CommandBuffer` also has `Clone(actor, configure)`, `SetData`, `AddData`, `RemoveData`, `SetLocalTransform`, `SetWorldTransform` and `Invoke(action)`.

### References to actors and components

```csharp
public sealed class Turret : Component
{
    public ActorRef Target = new();                       // any actor
    public ComponentRef<Health> TargetHealth = new();     // a component found through its actor

    public void Aim()
    {
        if (Target.Actor is { } target && TargetHealth.Value is { } life && life.Value > 0)
            Debug.Log($"Aiming at {target.Name}");
    }
}
```

Reference fields are saved by scene-local id and drawn with an actor picker and drop target. Details in [Scenes](xge-scenes.md#actor-references).

### Queries

- `ActorRegistry.Count`, `Actors`, `TryGet(id, out actor)`, `GetOwner(component)` and `FrameCount` query the module's actors.
- `ActorTree` reads the hierarchy across every module.

---

## Components

A component is **any object** attached to an actor. Nothing has to derive from a base class:

```csharp
actor.AddComponent<Health>();                 // a new instance (public parameterless constructor)
actor.AddComponent(typeof(Health));           // same, by type
actor.AddComponent(new PathAgent(navMesh));   // runtime attachment of an existing object
```

- An object has **one owner** at a time. Attaching an object that is already on another actor throws; remove it there first.
- `GetComponent<T>()` matches by `is T`, so interfaces work.
- `ActorRegistry.GetOwner(obj)` returns the owner of any attached object.

### `IComponent` and `Component`

Both are optional:

| Type | What it adds |
|---|---|
| `IComponent` | Default methods `OnAttached(Actor)` and `OnDetached()`, called on attach and removal. Good for managers or types with their own base class. |
| `Component` (abstract class) | Implements `IComponent` and keeps the owner: `Actor`, `ActorID`, `Transform`, `GetComponent<T>()`, `IsAttached`, plus protected virtual `OnAttached()` / `OnDetached()`. |
| `[RequireComponent(typeof(T))]` | `AddComponent` adds `T` first when the actor lacks it (`Transform` included). |

```csharp
public class SpawnManager : MyServiceBase, IComponent          // own base class, still attachable
{
    private Actor? _host;
    void IComponent.OnAttached(Actor actor) => _host = actor;
    void IComponent.OnDetached() => _host = null;
}

[RequireComponent(typeof(Transform))]
public class Follower : Component
{
    protected override void OnAttached() => Transform!.LocalPosition = new Vector3(0, 1, 0);
}
```

The editor's Add Component list shows public, non-abstract types with a parameterless constructor that have `[ComponentIcon]` or implement `IComponent` / `IComponentUpdate`, plus `Transform`. Other types can still be attached from code.

---

## Inspector: attributes and drawers

The Inspector draws a component's visible fields (public, or `[SerializeField]`; not static, const, readonly or `[HideInInspector]`) through property drawers, and saves their values with the scene. How a field is shown is decided by **attributes** in runtime code and **drawers** in editor code:

- Runtime code only sees `xgSharedKit.Managed`, so attributes are metadata only. They cost nothing at run time, and a player build carries them unused (or not at all, for `[InspectorButton]`).
- Drawing code lives in a project's `Editor` folders (`Assets/**/Editor/`), which build into `<Name>.Editor.dll`. Only the editor loads it, and it never ships.

### Attribute reference

| Attribute | On | Effect |
|---|---|---|
| `[Tooltip("...")]` | field | Hover text on the field's label. |
| `[Header("...")]` | field | A bold label above the field (several allowed). |
| `[Range(min, max)]` | number field | Clamps the value and draws a range line under each element (float, int, `Vector2/3/4`). |
| `[NotchTags("...")]` | number field | A shaded tag in front of each element: a unit or an element name (below). |
| `[ColorField]` | `Vector3` / `Vector4` | Draws the vector as a colour: a swatch with a picker, then its r/g/b(/a). `Color` fields get this without the attribute. |
| `[AssetType("material")]` | `AssetReference` | Which asset kind the picker lists: `mesh`, `material`, `image`, `shader`, ... (the Navigator's kinds, lower case). |
| `[HideInInspector]` / `[SerializeField]` | field | Hide a public field / show a non-public one. |
| `[ShowIf(nameof(Mode), Mode.Orbit)]` | field | Shows the field only while another field of the same object has one of the given values. A hidden field keeps its value. With several actors selected, all of them need the same value. |
| `[FormerlyNamed("Old")]` | field, component class, struct, enum | Values saved under the old name (or a class's old full name) still load after a rename. |
| `[AddedLater]` | field of a data struct | The struct got this field after projects were saved with it. Values saved before read as zero instead of the default for new ones. |
| `[InspectorButton("Label", Tooltip = ...)]` | parameterless method | A button under the component's fields that calls it on the live component, in edit and play mode. `[Conditional("XGE_EDITOR")]`, so player builds drop it. |
| `[ComponentIcon("Physics", Color = "#RRGGBB")]` | component class | Icon of its tabs and cards and in Add Component; also lists the class in Add Component. A built-in icon name or a PNG/BMP/TGA path. |
| `[ComponentDescription("...")]` | component class | What the component is for, in a sentence or two. Metadata for tools that list components; the Inspector doesn't show it yet. |
| `[RequireComponent(typeof(T))]` | component class | `AddComponent` adds `T` first when the actor lacks it. |
| `[ComponentDataKey("xg.Name")]` | data struct | A fixed pool name, shared by every module (see Data components). |
| `[Description("...")]` (`System.ComponentModel`) | enum member | The label combos and option buttons show for that member. |
| `[ScriptBase("...", Kind = ...)]` | class, interface, virtual method | Offers the type or method as a starting point in the Create Script dialog. |
| Your own `PropertyAttribute` subclass | field | A marker that picks a custom drawer. |

Enum and flags fields show their choices as words: `CastShadows` is "Cast Shadows".

### Info Cards

An **Info Card** explains one choice: a title, a subtitle, some text, facts and, if it helps, a picture with a zoom. In an open list it shows beside the highlighted option, by mouse or arrow keys. It stays while the mouse moves to it, and its links can be clicked without closing the list.

```csharp
private static readonly InfoCard _hull = new("Convex Hull")
{
    Body = "One closed shape stretched around the mesh.",
    Facts = [new("Good for", "Everything that moves"), new("Weak at", "Rooms and arches")],
};

Gui.Combo("Shape", ref index, _names, i => _cards[i]);   // one card per option
Gui.InfoCard(_hull);                                     // after any other control, instead of Gui.Tooltip
EnumCards.Set(new Dictionary<Shape, InfoCard> { [Shape.Hull] = _hull });   // every field of an enum type
```

- **Tooltip or card:** a tooltip says in a sentence what a control does. Use a card where someone has to choose between options and needs to know how they differ.
- Nothing may depend on a card: it only explains.
- `Subtitle` shows `**bold**` letters in blue, for spelling out an acronym. `Body` and facts take bold, lists and links.
- `Picture` is asked for only while the card shows, so load it there. `Zoom` adds an enlarged part beside it, which follows the mouse and starts at `ZoomStart`.

Native structs mirrored to C# get the same attributes from their `XG_FIELD` markers (`min`/`max` become `[Range]`, `hide` becomes `[HideInInspector]`, `former` becomes `[FormerlyNamed]`), so engine components such as `Light` and `Camera` are drawn by the same code as a project's.

### Notch tags

![Notch tags on a Wave field: m, Hz and deg](images/inspector-notch-tags-wave.png)

Number fields are drawn as a row of elements. `[NotchTags]` puts a short tag in a shaded notch at the left of each element, so a value carries its unit or meaning right where it's edited:

```csharp
public struct Wave
{
    [NotchTags("m")]     public float Amplitude;
    [NotchTags("Hz")]    public float Frequency;
    [NotchTags("deg")]   public float Phase;
}

public sealed class Spotlight : Component
{
    [NotchTags("near,far")]                   public Vector2 Clip;
    [NotchTags("near=#c8a040, far=#a060c8")]  public Vector2 Fade;      // own colours
    [NotchTags("x,y,z")]                      public Vector3 Offset;    // the axis colours
    [NotchTags("deg/s"), Range(-360, 360)]    public float Speed;       // tag and range line
}
```

- One tag per element, comma separated, in element order; elements past the last tag have none. When the elements are too narrow for their tags, the row drops them.
- `x/y/z/w` and `r/g/b/a` use the axis and channel colours. Other tags get a stable colour derived from their text, so `m` always looks the same; `name=#RRGGBB` picks one.
- Tags are labels only: the value is never converted. A field without the attribute shows no tags, except colours (`r,g,b,a`) and the built-in cards that set their own (the Transform and the Archetype Editor's Jointer use `x,y,z`).
- Material parameters use the same notches: a shader's `//@param` line takes `notchtags=<tags>` and `range=<min>,<max>`.

### Curves

A `FloatCurve` field (`xg.FloatCurve`, an `ISerializedValue` holding `CurveKey`s with time, value and in/out tangents, plus pre- and post-wrap modes) is drawn as a foldout with a curve preview, the wrap modes, a row per key and Add Key / Smooth / Linear. In the preview, keys are dragged with the left button (time and value); a right-click adds a key on empty space, or removes a key and picks its tangents. A null field offers Create Curve. `Curves` also has Bezier, Hermite, Catmull-Rom and B-spline helpers and an `ArcLengthTable` for constant-speed travel along a spline.

### Custom drawers

A drawer is a `PropertyDrawer` with `[CustomPropertyDrawer(typeof(...))]`, given either an attribute (every field marked with it) or a type (every field of that type). It reads and writes the value through a `SerializedProperty`, which writes straight into the live component. `NumberFieldDrawing.Draw` draws the standard number row, notch tags and range included, so a drawer can add to the default look instead of replacing it:

```csharp
// Scripts/Common/AngleAttribute.cs (runtime)
public sealed class AngleAttribute : PropertyAttribute { }

// Editor/AngleDrawer.cs (editor only)
[CustomPropertyDrawer(typeof(AngleAttribute))]
public sealed class AngleDrawer : PropertyDrawer
{
    public override void OnGUI(SerializedProperty property, string label)
    {
        NumberFieldDrawing.Draw(property, label);
        using var canvas = Gui.Canvas("##angle_dial", new Vector2(0.0f, 44.0f));
        // ... draw a dial; dragging sets property.FloatValue
    }
}
```

Lookup order: an attribute drawer, then a type drawer, then the built-in drawers (numbers, bool, string, enums, asset references, nested structs). Later registrations win, so a project can replace a built-in drawer for its own types.

### Cards: previews, data editors and buttons

![Orbiter: notch tags, a custom drawer, Inspector buttons and a preview card](images/inspector-orbiter.png)

| Extension | What it does |
|---|---|
| `[InspectorButton]` on a component method | A button under the fields (Reset Phase, Reverse, Snap to Orbit above). |
| `IComponentPreview` (editor class) | An extra card under a component, by the component's full type name (the Orbit card above). |
| `IComponentDataEditor` (editor class) | Replaces the field list of one data struct (the Camera's card is one). |

Editor classes are found when the editor scripts load and dropped on reload; nothing registers them by hand.

```csharp
// Editor/OrbiterPreview.cs (editor only)
public sealed class OrbiterPreview : IComponentPreview
{
    public string ComponentType => "SampleGame.Orbiter";
    public string Title => "Orbit";

    public void OnGUI(ActorID actor, object component)
    {
        SerializedObject orbiter = new(component);   // not a cast: the component comes from the game's load context
        float radius = orbiter.FindProperty("Radius")!.FloatValue;
        // ... draw the orbit
    }
}
```

Editor scripts get the game's components from another assembly load context, so they read and write them through `SerializedObject` / `SerializedProperty`, never by casting. `samples/SampleGame` uses each of these (see its `Assets/README.txt`).

---

## Gizmos

A component draws gizmos in the Scene view by implementing `IDrawGizmos`. The editor calls `OnDrawGizmos` every frame, in edit and play mode, for every shown (not hidden) actor's components in every module. A player build never calls it.

```csharp
[RequireComponent(typeof(Transform))]
public sealed class Orbiter : Component, IComponentUpdate<Orbiter>, IDrawGizmos
{
    public float Radius = 3.0f;
    public float Height = 0.0f;

    // The orbit circle in the parent's space, brighter when selected, with a spoke to the actor's place on it.
    public void OnDrawGizmos(in GizmoContext context)
    {
        if (ActorTree.GetParent(context.Actor) is not ActorID parent || !Transform.Exists(parent))
            return;
        using (Gizmos.Local(Transform.Of(parent).World))
        {
            Vector3 center = new(0.0f, Height, 0.0f);
            Gizmos.Color = new Color(0.08f, 0.37f, 0.75f, context.IsSelected ? 1.0f : 0.35f);
            Gizmos.DrawWireCircle(center, new Vector3(0.0f, 1.0f, 0.0f), Radius, 64);
            if (context.IsSelected)
                Gizmos.DrawLine(center, OrbitPosition);
        }
    }
}
```

| `GizmoContext` | |
|---|---|
| `Actor` | The actor being drawn |
| `IsSelected` | Whether the editor has it selected: draw more, or brighter |
| `HasTransform`, `World` | Its world pose (identity without a Transform) |
| `CameraPosition` | The Scene camera, for size-by-distance or facing |

| `Gizmos` | |
|---|---|
| `Color` | Linear colour; alpha blends. Reset to white before each component. |
| `Overlay` | Draw over everything instead of being hidden by nearer geometry. |
| `Space`, `Local(pose)` | The space shapes are given in; `using (Gizmos.Local(world))` draws in an actor's space until disposed. |
| `DrawLine`, `DrawRay`, `DrawCross` | Lines |
| `DrawWireCube(center, size)` | The 12 edges of a box |
| `DrawWireCircle(center, normal, radius)`, `DrawWireSphere(center, radius)` | Circles and three-circle spheres |

- Gizmo lines go through the render graph's `View.DebugLines` pass with a Scene-only flag, so they're depth-tested against the scene, drawn by both backends and never show in the Game view.
- `DebugDraw` (`Line`, `Ray`, `Cross`, `Box`, `WireSphere`) is the run-time counterpart: lines from game code that show in the Game view too, for one frame.
- An exception in `OnDrawGizmos` is logged once per component type; the others keep drawing.
- Built-in examples: the `MoodZone` component draws its box or sphere and, when selected, its blend shell; cameras draw a small film camera, and their frustum through the editor's `CameraGizmos`.
- **Create Point Light**, **Create Spot Light** and **Create Directional Light** (Tools > Scene > Actors, and the right-click menus of the Hierarchy and the Scene view) add a light in the same place as Create Actor and select it. Point and spot lights start 3 m up, or at their parent when they are made under an actor; a spot points down. A light's actor shows the icon of its type (bulb, spotlight or sun with rays) in the Hierarchy and the Inspector until you choose another. Turn on Cast Shadows in Flags for shadows.
- Lights draw a small marker in the light's color, grey while disabled: a star for point lights, a cone for spot lights, a disc with rays for directional lights and a small sphere for ambient ones. A selected point light also shows its Range, a selected spot light its Range, Spot Angle and, fainter, Inner Spot Angle, and a selected directional light longer rays, all in the same color. A dark color is drawn at full brightness so the lines stay visible. The two cones of a spot light end in circles, which also show faintly through models. Clicking a marker or a range line selects its light, unless a model in front hides it there. When the light is already selected, a click on its line selects the model behind it. **Show Light Ranges** (Tools > Scene > Visibility, `L` in the Scene view) shows the range, cone or direction of every light, not only the selected ones. It is off when the editor starts.

---

## Component tools

Editor scripts can add tools that act on components. They plug into the editor's tool system (`xg.editor`), the same one the built-in Select, Move, Rotate and Scale tools use, so they get a ribbon item in the Tools panel, can float as a palette, and follow the selection.

| Kind | How | Use for |
|---|---|---|
| **Editor tool** | `[EditorTool(name, Category, Group, Icon, ...)]` on a class deriving from `EditorTool`. `OnSelectItems(selection)` returns Usable, Unusable or NotApplicable. One tool is active at a time; while active it receives `IEditorGUIDraw.OnGUI` (options in the ribbon), `IEditorSceneDraw.OnSceneGUI` (draw over the Scene view) and pointer events (`IPointerDown/Move/Up/Click`, `IBeginDrag/IDrag/IEndDrag`, `IScroll`; call `data.Use()` to consume). | Interactive work in the Scene view: placing, painting, handles. |
| **Tool button / toggle** | `[ToolButton(label, Category, Group, Validate = ...)]` on a static method, or `[ToolToggle]` on `bool M(bool requested)`. `[ToolValidator]` says when it's enabled. | One-shot commands on the selection. |
| **Inspector tool** | `[InspectorTool(name, Icon, Priority)]` on an `IInspectorTool`: replaces the Inspector's content for selections it's Usable for, with a driver that keeps pending edits. | A different view of a selection (the texture, material and archetype inspectors are ones). |
| **Context menu** | A class implementing `IContextMenuTool`: adds entries (`menu.Item`, `menu.Toggle`, `menu.List`) to right-click menus by source (`inspector.component` for a component card's header, `hierarchy.item`, `navigator.item`, ...), and can name what the menu acts on with `OnContextMenuTarget`. | Commands where the user already points at the thing. |

A tool that works on actors with a given component checks the selection's components in `OnSelectItems`, and edits them through `SerializedObject`, because the components come from the game's load context:

```csharp
[assembly: ToolGroup("Sample", "Orbits", Tooltip = "Edit orbiters")]

[EditorTool("Orbit Radius", Category = "Sample", Group = "Orbits", Icon = "Globe",
    Tooltip = "Set the radius of every selected Orbiter")]
[ToolGUI(Group = "Orbits")]
public sealed class OrbitRadiusTool : EditorTool, IEditorGUIDraw
{
    private float _radius = 3.0f;

    public override ToolUsability OnSelectItems(object[] selection) =>
        Orbiters().Count > 0 ? ToolUsability.Usable : ToolUsability.NotApplicable;

    public void OnGUI()
    {
        Gui.Field("Radius", ref _radius, 0.05f);
        if (Gui.Button("Apply"))
            foreach (object orbiter in Orbiters())
                new SerializedObject(orbiter).FindProperty("Radius")!.FloatValue = _radius;
    }

    private static List<object> Orbiters()
    {
        List<object> found = new(), components = new();
        foreach (ActorID actor in Selection.Actors)
        {
            components.Clear();
            ActorTree.GetComponents(actor, components);
            found.AddRange(components.Where(c => c.GetType().FullName == "SampleGame.Orbiter"));
        }
        return found;
    }
}
```

- `NotApplicable` hides the tool's ribbon item while nothing fits; `Unusable` shows it disabled.
- Tools must not keep the selection in `OnSelectItems`; read `Selection` when acting, or keep per-item data in a tool driver (`CreateDriver`).
- Edits made through tools mark the scene dirty like any other edit, and locked actors make tools Unusable unless they declare `AllowLocked`.
- SampleGame's `Editor/ArrangeTool.cs` is a complete example: an `[EditorTool]` with ribbon options and a `[ToolButton]` with a `[ToolValidator]`, under its own ribbon category.
- See [Runtime architecture](xge-architecture.md#edit-tools-and-gizmos) for the built-in transform tools and their handle drawing (`GizmoPainter`, `ViewProjector`).

---

## Behaviour updates (CRTP)

A component that needs per-instance logic every frame implements `IComponentUpdate<T>`, where `T` is its own type:

```csharp
public class EnemyComponent : IComponentUpdate<EnemyComponent>
{
    public int UpdateCount;

    public static void OnUpdate(EnemyComponent component, float deltaTime) => component.UpdateCount++;
}
```

1. Attaching adds the component to `ComponentUpdateGroup<T>.Instance`, one group per type.
2. Each group caches `&T.OnUpdate` in a `delegate* managed<T, float, void>`: a tight loop of direct calls, no virtual dispatch, boxing or reflection per frame. NativeAOT-safe.
3. Every frame `Engine::Run` calls `ActorRegistry::UpdateActorsPerModule`, which calls each module's callback (`XG_RegisterActorUpdate`) and so `ActorRegistry.Update(dt)`. In the editor this only happens in play mode.
4. Removals during the pass are deferred until every group has run.
5. A throwing function is reported once; the others keep running.

`OnUpdate` runs on the main thread and may do anything: touch other actors, add components, destroy actors.

By default types update in the order they were first used. To set the order yourself, give a component extra `[Tick]` functions, or run them on several cores, use named groups: see [Dispatch Graph](xge-dispatch-graph.md).

### Fixed updates

`IComponentFixedUpdate<T>` works the same way, at the fixed rate (`FixedUpdateHz`, default 60): `static void OnFixedUpdate(T self, float fixedDeltaTime)` runs 0, 1 or several times a frame, after the frame updates and before the physics step. Static methods marked `[GameFixedUpdate]` run first. Use it for forces and velocities; keep input and visuals in `OnUpdate`. See [Physics](xge-physics.md#fixed-updates).

---

## Transform

Transforms are optional and native. `Transform` is a thin proxy that holds only the actor id; every read or write goes to the engine's `TransformSystem`, so all modules see the same values and nothing needs saving across a hot reload.

```csharp
Transform t = actor.AddTransform();               // or AddComponent<Transform>()
t.LocalPosition = new Vector3(1, 2, 3);
t.LocalEulerAngles = new Vector3(0, 90, 0);       // degrees: x pitch, y yaw, z roll
Vector3 world = t.Position;
t.SetParent(parent.Transform, keepWorld: true);
actor.RemoveTransform();
```

| Member | Notes |
|---|---|
| `Local`, `World` | Whole poses as `TransformData` (position, quaternion, scale; 40 bytes, the native layout) |
| `LocalPosition`, `LocalRotation`, `LocalScale`, `LocalEulerAngles` | Local pose |
| `Position`, `Rotation`, `LocalToWorld` | World pose and matrix (row vectors, `v * M`) |
| `GetLocal` / `SetLocal(position, rotation, scale)` | One call for the whole local pose |
| `Parent`, `SetParent(parent, keepWorld = true)` | Nearest ancestor with a transform; reparenting goes through the hierarchy |
| `Transform.Of(id)`, `Exists(id)`, `IsValid` | Proxies for any actor, including other modules' |
| `GetLocals` / `SetLocals` / `GetWorlds` / `SetWorlds` | Span batches |
| `CurrentVersion`, `CollectChanged(since, list)` | Change tracking, e.g. for a physics sync |
| `FromEuler`, `ToEuler`, `GetActors`, `Snapshot` | Helpers; `Snapshot` is what play mode restores at Stop |

`actor.Transform` is null when the actor has none, and `GetComponent<Transform>()` / `RemoveComponent<Transform>()` route to the same calls. The Inspector shows the transform as the first card (Euler angles stay as typed while the rotation doesn't change elsewhere).

---

## Data components

Data components keep blittable structs in **native memory**: one tightly packed pool per struct type, owned by the engine and keyed by actor. The component class holds behaviour and managed state; its data is reached by reference, with no copies and nothing to commit.

```csharp
public struct NPCData : IComponentData
{
    public float Health;
    public float Awareness;
    public float AwarenessGainRate;
    public float HealthRegenRate;
}

public class NPCComponent : ComponentDataSet<NPCData>
{
    public void Heal(float amount) => Data1.Health += amount;     // ref NPCData into the pool
}
```

- `ComponentDataSet<T1>` up to `<T1, T2, T3, T4>` derive from `Component`. Attaching adds one reference to the actor's element of each declared type (created zero-filled); detaching releases it. Two components declaring the same struct share the element.
- `Data1` … `Data4` return `ref Ti` straight into the pool. Elements move when others are removed, so don't keep pointers or `ref` locals across frames; reading `DataN` again is cheap.
- Structs are `unmanaged` and implement `IComponentData`. The type registers itself on first use in each module (key `"Full.Name, Assembly"`, with its field layout). `[ComponentDataKey("xg.Name")]` gives it a fixed pool name instead: it binds to the engine's pool of that name (`TransformData` is `"xg.Transform"`) or registers a shared pool under it, so every module reads the same pool (`CameraData` is `"xg.Camera"`).
- Raw API without a component: `ComponentData.Get<T>(actor)` (ref), `Has`, `TryGet`, `Add` (one reference), `Release`, `Remove` (whatever the count), `All<T>(out owners)` (the whole pool as a span) and `AllActive<T>(out owners)` (only the elements of active actors, packed at the start of the pool):

```csharp
Span<NPCData> live = ComponentData.AllActive<NPCData>(out ReadOnlySpan<ActorID> owners);
for (int i = 0; i < live.Length; i++)
    live[i].Awareness += live[i].AwarenessGainRate;   // owners[i] is the actor of live[i]
```

  Both spans are valid until the next add, remove or active change of that type.
- **Saving only what's used:** a data struct (or component) that implements `ISerializedFieldFilter` leaves out fields that carry nothing when it's captured into a scene, prefab or play-mode snapshot. Left-out fields keep the value of the object they're read into (zero for a new data element). `MeshRendererData` uses it to skip the unused submesh slots:

```csharp
public struct Loadout : IComponentData, ISerializedFieldFilter
{
    public int SlotCount;
    public int Slot0, Slot1, Slot2, Slot3;

    public readonly bool WritesField(string name) =>
        !name.StartsWith("Slot") || name == "SlotCount" || name[4] - '0' < SlotCount;
}
```
- The Inspector draws each data struct under the component's own fields and writes edits back, for components from any module (a project's included). An editor can replace that list for one struct with an `IComponentDataEditor`, or add a card under a component with an `IComponentPreview` (`xg.editor.ComponentEditors.Register`, or any such class in a project's Editor scripts; see Camera below and [Inspector: attributes and drawers](#inspector-attributes-and-drawers) above).
- **Hot reload:** pools are shared, so data survives. If a struct's layout changes, the registry migrates the pool in place: fields matched by name, type and size are kept, the others start at zero, and a warning lists dropped fields.
- **Play mode:** every script data pool is captured at Play and restored at Stop; elements created during play are removed.

---

## Camera

`xg.Camera` is a built-in data component (`ComponentDataSet<CameraData>`, pool `"xg.Camera"`) that needs a `Transform`. The camera sits at its actor's world position and looks down the actor's +Z with +Y up.

| `CameraData` field | Meaning |
|---|---|
| `Flags` | `Main` (a candidate for the main camera), `ShowFrustum` (draw the frustum in the Scene view) |
| `Priority` | The Main camera with the highest priority wins |
| `Projection` | `Perspective` or `Orthographic` |
| `FieldOfView`, `FovAxis` | Degrees (1..179) along the vertical or horizontal axis |
| `OrthographicSize` | Half the view's height in world units |
| `Near`, `Far` | Clipping planes |
| `IgnoredLayers` | The layers it doesn't draw, one bit each (0 = draws all). `camera.Layers` is the opposite: the layers it draws. Actors on the others still cast shadows |
| `Clear`, `Background` | `Color` (clear to `Background`), `None` (keep the previous contents); `Skybox` is reserved until the engine has a sky |
| `Viewport` | The part of the target it draws into, 0..1 (x, y from the top-left, width, height) |
| `Target` | `GameView` (render textures come later) |

```csharp
Actor actor = Actor.Create("Camera");
actor.AddTransform().LocalPosition = new Vector3(0, 1.5f, -5);
Camera camera = actor.AddComponent<Camera>();      // defaults: Main, perspective 60°, 0.1..1000
camera.FieldOfView = 45;
ActorID main = Camera.Main;                         // from any module
```

- **Game view:** renders through `Camera.Main`; without one it shows a fixed view and says "No main camera". A partial viewport is letterboxed inside the panel. Orthographic projection goes through `Renderer::SetRenderViewProjection`, and `Clear = None` through the render view flag `NoClear`, on DX12 and Vulkan.
- **Editor:** Scene > Actors > Create Camera (also in the Hierarchy's menu). The Inspector card is drawn by `CameraDataEditor` (icon radio buttons for Mode and Clear, a `deg` field of view, near/far clipping planes, the background colour picker, the viewport rect) with a 16:9 Camera Preview card under it. Cameras with Show frustum, and the selected camera, draw their frustum over the Scene view, cut 10 units past the near plane. Every camera also shows a small blue film camera, about the same size at any distance. Clicking it or a frustum line selects the camera, unless a model in front hides it there. When the camera is already selected, a click on its frustum selects the model behind it.
- Scenes save the camera like any data component, and play mode restores it at Stop.

---

## Mesh Renderer

`xg.MeshRenderer` (`ComponentDataSet<MeshRendererData>`, the engine pool `"xg.MeshRenderer"`, needs a `Transform`) draws a model asset in every view, edit mode included.

- `Model`, a fallback `Material`, `Flags` (`Hidden`) and up to 8 submesh entries (`Submesh0..7`, the first `SubmeshCount` used): each holds a submesh item GUID from the model's meta, its material and `MeshRendererSubmeshFlags.Hidden`.
- Per model part: an entry for its submesh sets the material (None = the default material) or hides it; a submesh without an entry draws with `Material` (None = the default material).
- `SubmeshMaterial`, `SetSubmeshMaterial` and `SetSubmeshVisible` edit entries from code.
- **Inspector:** Visible, then Mesh and Material: the Model picker, a Submesh | Material table (a draw check and a material per submesh) and Edit Here, which mounts the material editor (preview, properties, Auto Apply, Save, Revert, Save As). With Auto Apply on, the actor draws the edited material's unsaved draft in every view until Save or Revert (`MeshRenderer.SetEditorMaterialOverride`, editor only). The Archetype Editor's Mesh and Material card uses the same control.

---

## Data updates (ECS-style, parallel)

A data component can update **every element** of one of its struct types in a dense loop by implementing `IComponentDataUpdate<TSelf, TWrite, ...>`. `TSelf` is the component's own type (as in `IComponentUpdate<T>`; this keeps registration free of reflection for NativeAOT), `TWrite` is the struct it updates, and up to three more type arguments are read-only inputs:

```csharp
public class NPCComponent : ComponentDataSet<NPCData, LiftData>,
                            IComponentDataUpdate<NPCComponent, NPCData>,
                            IComponentDataUpdate<NPCComponent, LiftData, TransformData>
{
    public static void OnDataUpdate(ref NPCData data, in DataUpdateContext context)
    {
        data.Awareness += data.AwarenessGainRate * context.DeltaTime;
    }

    public static void OnDataUpdate(ref LiftData lift, in TransformData transform, in DataUpdateContext context)
    {
        lift.Height = transform.PositionY;
    }
}
```

How it runs:

1. Attaching a `ComponentDataSet` registers each data update whose `TWrite` the component declares. Each update is its own group with its own read set.
2. Groups run from `ActorRegistry.Update` after the behaviour updates (in the editor: play mode only). One module updates a data type: the first to claim it; later claims are ignored with a warning.
3. The group walks the **whole** `TWrite` pool, whichever component added each element. Reads are matched by actor; an element whose actor lacks a read type is skipped for that update.
4. Below 2048 elements the update runs inline; above, it is split into 512-element ranges scheduled as jobs on the worker threads, and the main thread waits for them.
5. `DataUpdateContext` carries `DeltaTime`, the element's `Actor` and the range's `CommandBuffer`.
6. Afterwards the command buffers are played back on the main thread in range order (deterministic), and the pool is stamped as changed.
7. A throwing update is reported once.

The Frame panel's **CPU** mode shows how long each component type and data update takes, next to the engine systems.

Rules inside `OnDataUpdate`:

- Write only your own element. Reads come in as `in` parameters.
- Structural changes (adding or removing components or data, destroying actors) and transform writes throw during the pass and off the main thread (`ScriptThread.CheckMain`). Record them instead:

| `CommandBuffer` call | Effect at playback |
|---|---|
| `SetData<T>(actor, value)` | Writes the actor's element, if it has one |
| `AddData<T>(actor, value)` | Adds a reference (creating the element) and writes it |
| `RemoveData<T>(actor)` | Removes the element |
| `SetLocalTransform` / `SetWorldTransform(actor, value)` | Sets the transform |
| `Destroy(actor)` | Destroys the actor (and its children) |
| `Invoke(action)` | Runs the action on the main thread |

- Physics and navigation queries and input reads throw. Read them in `OnUpdate` first.
- Engine-owned types such as `TransformData` can be reads but never `TWrite`.

See the [hybrid component sample](xge-component-sample.md) for a component that uses both update paths.

---

## Future design

Not implemented yet:

- **Declared-access scheduling:** build job dependencies from each group's read and write types so groups that don't conflict run at the same time (the read types are already part of the signature).
- **`ComponentDataLookup<T>`:** read-only random access to other actors' elements inside a data update.
- **Double-buffered pools:** read the previous frame and write the current one, for updates that read neighbouring elements.
- **Native component sources:** pools owned by native modules (physics bodies) shown in the Inspector through their reflection schema.
- **Chunk layouts:** actors with a fixed set of data types stored together in one block (what other ECS engines call archetypes; in xge, Archetype names the `.xco` asset), if profiling ever asks for it.
- **Native systems** (physics, rendering, animation, audio) registering their own updates on the same pools from C++.
- **Interactive component handles:** `IDrawGizmos` only draws; dragging a component's own handles (a light's range, a Mood Zone's box) in the Scene view without writing an editor tool.
- **`[ComponentDescription]` in the editor:** shown in Add Component and on the card.
