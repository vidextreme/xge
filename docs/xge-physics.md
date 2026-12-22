# XGE Physics

> Status: current implementation (2026-12). Future work is listed at the end. See the [README](../README.md) for the overall status table.

Physics is part of the engine, not a script module. The engine owns a backend-neutral root subsystem, `xg::PhysicsSystem`. The simulation itself runs in a backend DLL that `EngineConfig` names, the same way the renderer is chosen. The only backend today is `xgPhysicsJolt` ([Jolt Physics](https://github.com/jrouwe/JoltPhysics) 5.7.0, MIT, vendored in `xgEngine/3rdparty/JoltPhysics`).

| Piece | State |
|---|---|
| `PhysicsSystem` subsystem, backend DLL from config | Working |
| `xg.RigidBody`, `xg.ColliderShape` (box, sphere, capsule, cylinder) and `xg.ColliderMesh` (convex hull or triangle mesh from a model) native pools | Working |
| Physics materials (`.xpm`), project physics settings, physics zones | Working |
| Fixed update clock (`OnFixedUpdate`, `[GameFixedUpdate]`) | Working, also without a backend |
| Ray casts, sphere overlaps, forces, velocities, teleport | Working |
| Contact and trigger events (`IPhysicsContacts`) | Working |
| Play mode (bodies reset at Stop) | Working |
| Collider and zone gizmos in the Scene view | Working |
| Colliders and joints on archetype elements, character controller, picking through physics | Planned |

---

## Configuration

```json
"EngineConfig": {
    "PhysicsModule": "xgPhysicsJolt",
    "FixedUpdateHz": 60,
    "MaxFixedSteps": 4
}
```

- `PhysicsModule`: the backend DLL (the tracked `gameroot/bin/gameconfig.json` sets `xgPhysicsJolt`) (`.so`/`.dylib` off Windows). Leave it empty for no physics. Then `Physics.IsAvailable` is false, queries miss and body calls return false.
- `FixedUpdateHz`: the rate of the fixed clock (default 60).
- `MaxFixedSteps`: the most fixed steps one frame may run (default 4). The time a slow frame can't catch up on is dropped, so a long hitch doesn't make the next frames slower still.

## Frame order

`Engine::Run` runs the fixed steps after the per-frame updates and before transforms propagate and the frame renders:

1. module updates, then actor updates (`OnUpdate`, data updates)
2. `n` fixed steps for the frame's time, each one:
   1. `[GameFixedUpdate]` methods, then `IComponentFixedUpdate<T>.OnFixedUpdate`
   2. bodies synced from the pools and transforms, `Step(fixedDeltaTime)`, then the poses of dynamic bodies written back to their transforms
3. transform propagation, then rendering

The fixed clock follows the play-mode gate. In edit mode no fixed steps run, but bodies are still synced, so ray casts in the editor see the scene. A paused Step runs exactly one fixed step.

## Components (C#)

```csharp
Actor crate = Actor.Create("Crate");
crate.AddTransform().LocalPosition = new Vector3(0, 4, 0);

ColliderShape box = crate.AddComponent<ColliderShape>();   // a unit box by default
box.Size = new Vector3(1, 1, 1);
box.Material = AssetReference.FromText(iceGuid);           // optional: an .xpm physics material

RigidBody body = crate.AddComponent<RigidBody>();  // Dynamic, mass 1
body.AddForce(new Vector3(0, 0, 5), PhysicsForceMode.Impulse);
```

- `ColliderShape` (`xg.ColliderShape`, `ColliderShapeData`): `Shape` (`ColliderPrimitive`: Box, Sphere, Capsule, Cylinder), `Size` (box: the full extent), `Radius`, `Height` (capsule and cylinder: the full height along the actor's Y), `Center`, `Rotation` (Euler degrees), `Material`, `IsTrigger`, `Layer` (0..31). The shape is scaled by the actor's world scale when its body is made. Older scenes' `xg.Collider` components load as `ColliderShape` with their shape, radius, height and layer (set the size, centre and rotation again).
- `ColliderMesh` (`xg.ColliderMesh`, `ColliderMeshData`): `Mode` (`ColliderMeshMode`: ConvexHull, TriangleMesh), `Mesh` (a model with Collision turned on in its import settings), `MeshItem` (zero = the whole model, else one mesh or submesh), `Center`, `Rotation`, `Material`, `IsTrigger`, `Layer`. A triangle mesh is for static and kinematic bodies; a dynamic body uses the model's convex hull instead. The Mesh field is one drill-down picker for both: models with thumbnails (Built-in, then the project by folder; clicking one picks its Whole Model, and the arrow on a model with several meshes or submeshes opens them), then a model's Whole Model and meshes, then a mesh's Whole mesh and submeshes, with a breadcrumb to go back. It opens at the level of the current pick, with that entry highlighted; search at the top lists matching meshes and submeshes too. It offers only what the mode needs: in the Model Editor's Collision card, Convex Hull cooks a hull, Convex Hull and Triangle Mesh cooks both. The built-in cube and sphere come with a hull, the flat plane and quad with a triangle mesh.

Collision per mesh: the Model Editor's Collision tab has the Collision card (the whole model: Mode and Max Hull Vertices) and the Mesh Collision card, a tree of the file's meshes with their submeshes and, for the selected mesh, its own Mode (Same as Whole Model, None, Convex Hull, Convex Hull and Triangle Mesh) and Max Hull Vertices (Same as Whole Model, or 16 to 255). They are saved as `collision.meshes` in the model's import settings. The cook writes the combined item (path ""), one item per mesh that cooks collision (its submeshes merged) and, for a mesh with two or more submeshes, one item per submesh ("mesh/material", with the mesh's mode). The combined item uses the model's mode and still covers meshes set to None; when the model's mode is None but a mesh is on, the combined item is a hull of the meshes that are on. The preview's gear menu has a Collision overlay (Hull, or Hull and Triangles) that draws what the unsaved settings would cook. The eye on the Collision card shows the whole model's hull; the eyes in the tree show or hide each mesh's collision and, for a mesh with two or more submeshes, each submesh's own hull (blue) and triangles. Selecting a submesh shows its mesh's settings read-only and what was built for it.
- An actor's `ColliderShape` and `ColliderMesh` make one body (a compound when it has both); its layer and trigger flag come from the `ColliderShape`. Without a rigid body it is static.
- Surface values come only from physics materials: the collider's `Material`, else the project's default material (Project Settings > Physics), else friction 0.5, no bounce, density 1000 kg/m³. Colliders have no friction, restitution or density of their own.
- A physics material also says how much sound gets through (`"acoustics": { "preset": "Brick", "transmission": [low, mid, high] }`, each the share of sound energy from 0 to 1). Presets (Generic, Brick, Concrete, Ceramic, Gravel, Carpet, Glass, Plaster, Wood, Metal, Rock) fill the three values; the Inspector's Acoustics card has Listen Through to hear them. A material without the section, or a collider without a material, is Generic.
- Walls and sound: rays from the listener find the colliders in front of each 3D sound. Their transmissions multiply: the low band sets how loud the sound still is, the drop from low to high how dull. An `AudioSource` has Occlusion, Transmission (off = walls block it whole) and Source Radius (more rays, for sounds a wall hides only in part). The body a source or the listener belongs to never counts. Project Settings > Audio sets the rays per frame and the layers that count as walls. It needs a physics module; triggers never count.
- `RigidBody` (`xg.RigidBody`, `RigidBodyData`): `MotionType` (Dynamic, Kinematic, Static), `Mass` (0 derives it from the colliders' volume and their materials' density), `LinearDamping`, `AngularDamping`, `GravityFactor`, `Flags` (ContinuousCollision, NoSleep, LockRotationX/Y/Z, Disabled). Methods: `AddForce`, `AddTorque`, `Velocity`, `AngularVelocity`, `Teleport`. It requires a Transform; without a `ColliderShape` or `ColliderMesh` the actor has no body.
- Dynamic bodies own their pose: the simulation writes it to the transform. Setting the transform of a dynamic body teleports it. Kinematic and static bodies follow their transforms.
- Changing a field of `RigidBodyData`, `ColliderShapeData` or `ColliderMeshData`, a material, or the actor's scale rebuilds the body.

These are data components, so native code and NativeAOT modules use the same pools (`PhysicsSystem::GetRigidBodyType`/`GetColliderShapeType`/`GetColliderMeshType`).

### Fixed updates

```csharp
public sealed class Thruster : Component, IComponentFixedUpdate<Thruster>
{
    public float Force = 20.0f;

    public static void OnFixedUpdate(Thruster self, float fixedDeltaTime)
    {
        self.GetComponent<RigidBody>()?.AddForce(new Vector3(0, self.Force, 0));
    }
}

public static class Wind
{
    [GameFixedUpdate]
    static void Blow(float fixedDeltaTime) { /* ... */ }
}
```

`OnFixedUpdate` runs 0, 1 or several times a frame, always with the same `fixedDeltaTime` (`Physics.FixedDeltaTime`). Push bodies (forces, velocities) here, and keep frame-rate work such as input and visuals in `OnUpdate`.

### Contacts and triggers

```csharp
public sealed class Pickup : Component, IPhysicsContacts
{
    public void OnTriggerEnter(in PhysicsContact contact, ActorID other) => Debug.Log($"picked up by {other}");
}
```

The events of a frame's fixed steps are handed out once, at the start of the next frame's actor update. Each side gets its own call: `other` is the other actor, and `contact.Normal` points away from the receiving actor. The methods are `OnContactBegin`, `OnContactEnd`, `OnTriggerEnter` and `OnTriggerExit`, all optional. `Physics.ReadContacts(list)` reads the raw events instead.

### Queries and world settings

```csharp
if (Physics.Raycast(origin, Vector3.down, out PhysicsHit hit, 100.0f))
    Debug.Log($"{hit.Actor} at {hit.Point}, normal {hit.Normal}");

var through = new List<PhysicsHit>();
Physics.RaycastAll(origin, forward, through, 100.0f);   // every collider on the way, nearest first
foreach (PhysicsHit each in through)
    Debug.Log($"{each.Actor}'s {each.Collider} at {each.Distance} m");

var near = new List<ActorID>();
Physics.OverlapSphere(position, 3.0f, near);

Physics.Gravity = new Vector3(0, -9.81f, 0);
Physics.SetLayerCollision(2, 3, false);
var (bodies, active, steps, stepMs) = Physics.Stats;
```

Ray casts skip triggers. `RaycastAll` reports each collider once, where the ray enters it, and `Collider` says whether it is the actor's Collider Shape or its Collider Mesh. Layer masks have one bit per collider layer (`Physics.AllLayers` = every layer).

## Native

- `xgBase/public/xgPhysics.h`: the enums, the `RigidBodyData`/`ColliderShapeData`/`ColliderMeshData`/`PhysicsZoneData` pools (mirrored to C# by xgReflectGen) and `xg::PhysicsSystem`.
- `xgBase/public/xgPhysicsBackend.h`: the backend interface (`PhysicsBackend`, `PhysicsBodyDesc`) and the exports a backend DLL provides: `XG_CreatePhysicsBackend(JobSystem*)`, `XG_DestroyPhysicsBackend` and `XG_PhysicsSetLogger`. A backend only sees bodies, poses and queries, never actors or pools.
- `xgCore/PhysicsSystemImpl.*`: maps actors to bodies, syncs them from the pools and transforms, and writes poses back. It loads the backend through `Engine::SetPhysicsModule`.
- `xgPhysicsJolt/JoltBackend.cpp`: Jolt's job system runs on `xg::JobSystem` workers. Object layers are the collider layer times two plus a moving bit, over two broad-phase layers (static, moving). Triggers are Jolt sensors.
- C exports `XG_Physics*` in `xgScriptNative/interop/xgPhysicsInterop.cpp`; fixed updates use `XG_RegisterActorFixedUpdate`/`XG_UnregisterActorFixedUpdate`/`XG_GetFixedDeltaTime` (`xgSharedKit/xgActorSystem.cpp`) and `ActorRegistry::AddFixedUpdateCallback`.

## Checks

- `XG_PHYSICS_TEST=1` (native, `xgGameKernel`): a ground and ten falling spheres. It logs `[PhysicsTest]` lines with the resting height, the fixed-update rate, a ray cast and a paused Step. Without a backend the body checks are skipped.
- `XG_PHYSICS_TEST=managed` with `XG_UI_TEST_PLAY=play` (editor, `ScriptEntry.cs`): a ball built from C# components. It logs `[PhysicsManaged]` lines for the resting height, `OnFixedUpdate`, the contact callback, a ray cast and the pose restored after Stop.

Both run with the default gameconfig, which loads the Jolt backend.

## Planned

Colliders and joints on archetype elements, several colliders of one kind per actor, a character controller, interpolation between fixed steps, `IComponentDataFixedUpdate` (data updates at the fixed rate), and Scene view picking through physics.
