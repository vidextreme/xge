# XGE Navigation

> Status: current implementation (2026-12). Future work is listed at the end. See the [README](../README.md) for the overall status table.

Agents find their way over a **navmesh**: the ground they can stand on, baked from the scene's colliders. It works in 3D, in side views and in top-down 2D. Tile and board games can use `NavGrid` instead, which needs no scene.

The backend-neutral `xg::NavigationSystem` is a subsystem of the game kernel module. The work is done by a backend DLL that `EngineConfig` names, like physics. The only backend today is `xgNavigationRecast` ([Recast Navigation](https://github.com/recastnavigation/recastnavigation), zlib license, vendored in `xgEngine/3rdparty/recastnavigation`).

## Quick start

1. Give the level colliders: `Collider Shape` or `Collider Mesh`, without a moving `Rigid Body`.
2. **Tools > Navigation > Create Nav Surface**, then press **Bake** in its Navmesh card. The Scene view tints the ground agents can reach.
3. **Create Nav Agent**. Its Path Test card shows the way to a target that you drag in the Scene view.
4. Send it from a script:

```csharp
NavAgent agent = GetComponent<NavAgent>()!;
agent.MoveTo(target.Position);

if (agent.HasArrived)
    Debug.Log("There");
```

`samples/SampleGame` has three scenes: **Navigation** (3D), **NavigationTopDown** (the XY plane) and **NavigationSideView**.

## Components

| Component | What it does |
| --- | --- |
| **Nav Surface** | Ground for one agent type. Plane: XZ for 3D and side views, XY for top-down 2D, where up is towards a camera that looks along +Z. Bounds, Layers and Cell Size limit what is read and how finely |
| **Nav Agent** | Walks its actor. Speed, Acceleration, Turn Speed (0 = the game turns it), Stopping Distance, Avoidance with a Priority, and the areas it may enter |
| **Nav Link** | A jump, a drop or a ladder between two points, one way or both. Agents cross it on their own; `IsOnLink` says when, to play an animation |
| **Nav Obstacle** | A box or cylinder that cuts a hole while the game runs, and closes it when it moves on. No bake is needed |
| **Nav Area** | Ground inside the box is of another area: it costs more, or agents never enter it |

An agent stands with its actor's origin on the ground, so put its model in a child actor. With a `Rigid Body`, that must be Kinematic.

## Baking

- Bake runs on worker threads and shows its progress in the status bar. The result is saved next to the scene, `<Scene>/<Scene> Navmesh.xcn`, and set on the surface.
- A scene that was never saved keeps its navmesh in memory. Save the scene to write the file.
- The Navmesh card says **Out of Date**, and why, when the colliders, the areas, the links, the agent type or the surface changed since the bake.
- Clear takes the navmesh off the surface. The file stays.
- Bake once per agent type, with one Nav Surface each.

A surface can also be baked by the game, for levels it makes itself: `surface.Bake()`, and paths use it once `surface.Info.State` is `Ready`.

## Agent types and areas

**Project Settings > Navigation** (`ProjectSettings/Navigation.json`):

- **Agent Types**: Radius, Height, Step (the highest step it walks up) and Slope (the steepest ground).
- **Areas**: kinds of ground with a colour and a cost. An agent takes the cheapest path, so a cost of 4 makes one metre count as four. Walkable, Not Walkable and Jump are built in; there can be 16.

## From C#

```csharp
var path = new NavPath();                       // reuse it: no allocations
if (Navigation.FindPath(from, to, path))        // false, with a partial path, when to can't be reached
    foreach (Vector3 corner in path.Points)
        Debug.Log(corner.ToString());

if (Navigation.Sample(point, out Vector3 ground, maxDistance: 2.0f)) { }   // the nearest ground
if (Navigation.Raycast(from, to, out NavHit edge)) { }                     // true: an edge is in the way

NavPath later = await Navigation.FindPathAsync(from, to);   // spread over frames (PathBudgetMs)

Navigation.Rebuild(min, max);                   // the game moved, added or removed ground in this box
```

`agentType` picks the navmesh, and `ignoredAreas` leaves areas out: `Navigation.AreaMask(Navigation.Jump)`.

In a Choreo Graph, the Step **Move To** (Navigation) walks a Nav Agent to an actor and fails when there is no way.

## Grids

`NavGrid` finds paths over cells, for tile maps, tactics and board games.

```csharp
var grid = new NavGrid(32, 32) { AllowDiagonals = false };
grid.SetBlocked(4, 7);
grid[5, 7] = 3.0f;                              // costs three steps

var way = new List<NavCell>();
if (grid.FindPath(new NavCell(0, 0), new NavCell(10, 10), way)) { }

var moves = new Dictionary<NavCell, float>();
grid.FindReachable(unit, budget: 5.0f, moves);  // where a unit can go this turn
```

## In the Scene view

**Tools > Navigation > Show** has Show Navmesh, Show Tiles, Show Links and Show Paths. The navmesh is hatched in the colours of its areas. A Nav Link is red when one of its ends isn't on a navmesh. Drag a selected link's ends, or a selected agent's test target, with any tool; Escape puts it back.

## Configuration

```json
"EngineConfig": {
    "NavigationModule": "xgNavigationRecast"
}
```

Leave it empty for no navigation. Then `Navigation.IsAvailable` is false, nothing can be baked and no path is found. A built game gets the module and the project's settings with the rest of its data.

## Limits

- Colliders on archetype elements aren't baked. Give the actor a Collider Shape or a Collider Mesh.
- Top-down 2D needs a collider behind the level as its floor.
- `Rebuild` covers the box the surface was baked over, and grows only in height.
- A Nav Link much longer than a tile (about 17 m for a Humanoid) may not connect. The Console says so.
- A model whose collision was built again doesn't mark a navmesh out of date. Bake again.

## Native

- `xgBase/public/xgNavigation.h`: the component data, the settings and `xg::NavigationSystem`. `xgBase/public/xgNavigationBackend.h`: what a backend DLL implements (`XG_CreateNavigationBackend`, `XG_DestroyNavigationBackend`, `XG_NavigationSetLogger`).
- `xgCore/NavigationSystemImpl.*`, `NavigationScene.cpp`, `NavigationBake.*` and `NavmeshResources.*`: reading colliders, baking tiles as jobs, agents, obstacles and the `navmesh` resource.
- `xgNavigationRecast/RecastBackend.cpp`: Recast builds the tiles, Detour finds paths and steers. Local changes to the vendored sources are marked `[XGE]` and listed in its `VERSION.txt`.
- C exports `XG_Navigation*` in `xgScriptNative/interop/xgNavigationInterop.cpp`.

## Checks

- `xgVerify navigation`: baking, paths, areas, links, saving, agents and obstacles, on both planes.
- `xgVerify.Managed`: `TestNavigationSettings`, `TestNavmeshAsset` and `TestNavGrid`.
- `XG_NAVIGATION_TEST=scene:Assets/Scenes/Navigation.xcs,bake,log,play:20,stop` (editor): bakes and plays a scene, and logs `[NavigationTest]` lines.

## Planned

Flying agents, jump links found on their own, navmesh edges exact enough for pixel-precise 2D, and crowds of thousands.
