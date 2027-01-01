// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgComponentData.h"
#include "xgNodeTraits.h"
#include "xgResources.h"
#include "xgSubsystem.h"

namespace xg
{
    // The plane agents walk on.
    XG_ENUM()
    enum class NavigationPlane : uint32_t
    {
        // 3D ground and side views: up is +Y.
        XZ = 0,
        // Top-down 2D: up is -Z, towards a camera looking along +Z.
        XY = 1,
    };

    // Kinds of ground, 0 to 15. The project names them and gives each a cost (ProjectSettings/Navigation.json).
    inline constexpr uint32_t NavigationAreaCount = 16;
    inline constexpr uint32_t NavigationAreaWalkable = 0;
    // Agents never enter it.
    inline constexpr uint32_t NavigationAreaNotWalkable = 1;

    XG_ENUM()
    enum class NavSurfaceBounds : uint32_t
    {
        // As large as the colliders it reads.
        AllColliders = 0,
        // Size, around the actor.
        Box = 1,
    };

    // Ground for one agent type, baked from the static colliders into Navmesh. Lives in the "xg.NavSurface" pool.
    XG_SERIALIZABLE(managed, key = "xg.NavSurface")
    struct NavSurfaceData
    {
        XG_FIELD(tooltip = "The plane agents walk on.")
        NavigationPlane Plane;
        XG_FIELD(tooltip = "The size this navmesh is made for.")
        uint32_t AgentType;
        NavSurfaceBounds Bounds;
        // One bit per layer.
        uint32_t IgnoredLayers;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "The box's full extent on each axis, in metres.")
        float Size[4];
        XG_FIELD(min = 0, max = 10, notch = "m", tooltip = "0 = a third of the agent's radius.")
        float CellSize;
        XG_FIELD(hide)
        uint32_t Padding;
        XG_FIELD(type = AssetReference, asset = navmesh, tooltip = "Made by Bake.")
        ResourceGUID Navmesh;
        XG_FIELD(tooltip = "Actors with any of these traits are left out.")
        NodeTraits IgnoredTraits;
        XG_FIELD(hide)
        uint32_t Reserved;
    };
    static_assert(sizeof(NavSurfaceData) == 64, "NavSurfaceData is mirrored in managed code");

    inline constexpr const char* NavSurfaceDataKey = "xg.NavSurface";

    XG_ENUM(flags)
    enum class NavAgentFlags : uint32_t
    {
        None = 0,
        // Steers around other agents.
        Avoidance = 1u << 0,
    };

    // Walks its actor over the navmesh of its agent type. Lives in the "xg.NavAgent" pool.
    XG_SERIALIZABLE(managed, key = "xg.NavAgent")
    struct NavAgentData
    {
        uint32_t AgentType;
        XG_FIELD(min = 0, max = 1000, notch = "m/s")
        float Speed;
        XG_FIELD(min = 0, max = 10000, notch = "m/s²")
        float Acceleration;
        XG_FIELD(min = 0, max = 100000, notch = "°/s", tooltip = "0 = doesn't turn.")
        float TurnSpeed;
        XG_FIELD(min = 0, max = 1000, notch = "m", tooltip = "How close counts as arrived.")
        float StoppingDistance;
        NavAgentFlags Flags;
        XG_FIELD(min = 0, max = 100, tooltip = "Agents with a lower priority give way.")
        int32_t Priority;
        // One bit per area the agent may not enter.
        uint32_t IgnoredAreas;
    };
    static_assert(sizeof(NavAgentData) == 32, "NavAgentData is mirrored in managed code");

    inline constexpr const char* NavAgentDataKey = "xg.NavAgent";

    XG_ENUM()
    enum class NavLinkDirection : uint32_t
    {
        // From Start to End.
        OneWay = 0,
        BothWays = 1,
    };

    // A way between two points that aren't joined by ground: a jump, a drop, a ladder. Baked into the navmesh. Lives in the
    // "xg.NavLink" pool.
    XG_SERIALIZABLE(managed, key = "xg.NavLink")
    struct NavLinkData
    {
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Local to the actor, in metres.")
        float Start[4];
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Local to the actor, in metres.")
        float End[4];
        NavLinkDirection Direction;
        XG_FIELD(tooltip = "Its cost and which agents may use it.")
        uint32_t Area;
        XG_FIELD(hide)
        uint32_t Reserved[2];
    };
    static_assert(sizeof(NavLinkData) == 48, "NavLinkData is mirrored in managed code");

    inline constexpr const char* NavLinkDataKey = "xg.NavLink";

    XG_ENUM()
    enum class NavObstacleShape : uint32_t
    {
        Box = 0,
        // Radius and Height, along the plane's up axis.
        Cylinder = 1,
    };

    // Cuts a hole in the navmesh while the game runs. Lives in the "xg.NavObstacle" pool.
    XG_SERIALIZABLE(managed, key = "xg.NavObstacle")
    struct NavObstacleData
    {
        NavObstacleShape Shape;
        XG_FIELD(min = 0, max = 10000, notch = "m")
        float Radius;
        XG_FIELD(min = 0, max = 10000, notch = "m")
        float Height;
        XG_FIELD(hide)
        uint32_t Padding;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "The full extent on each axis, in metres.")
        float Size[4];
    };
    static_assert(sizeof(NavObstacleData) == 32, "NavObstacleData is mirrored in managed code");

    inline constexpr const char* NavObstacleDataKey = "xg.NavObstacle";

    // Ground inside this box is of another area. Baked into the navmesh. Lives in the "xg.NavArea" pool.
    XG_SERIALIZABLE(managed, key = "xg.NavArea")
    struct NavAreaData
    {
        uint32_t Area;
        XG_FIELD(hide)
        uint32_t Reserved[3];
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "The full extent on each axis, in metres.")
        float Size[4];
    };
    static_assert(sizeof(NavAreaData) == 32, "NavAreaData is mirrored in managed code");

    inline constexpr const char* NavAreaDataKey = "xg.NavArea";

    // A size that navmeshes are baked for. Distances are in metres.
    XG_SERIALIZABLE(managed)
    struct NavigationAgentType
    {
        uint32_t ID;
        float Radius;
        float Height;
        // The highest step it walks up.
        float StepHeight;
        // The steepest ground it walks on, in degrees.
        float MaxSlope;
    };

    inline constexpr uint32_t MaxNavigationAgentTypes = 32;

    // The project's navigation settings.
    XG_SERIALIZABLE(managed)
    struct NavigationSettings
    {
        uint32_t AgentTypeCount;
        // One metre of the area counts as this many; 1 or more.
        float AreaCosts[NavigationAreaCount];
        NavigationAgentType AgentTypes[MaxNavigationAgentTypes];
    };

    inline NavigationSettings DefaultNavigationSettings()
    {
        NavigationSettings settings = {};
        settings.AgentTypeCount = 1;
        settings.AgentTypes[0] = { 0, 0.4f, 1.8f, 0.35f, 45.0f };
        for (float& cost : settings.AreaCosts)
            cost = 1.0f;
        settings.AreaCosts[2] = 2.0f;
        return settings;
    }

    // What a baked navmesh was made from, one hash each: it is out of date when one differs from the scene's.
    XG_SERIALIZABLE(managed)
    struct NavigationInputs
    {
        uint64_t Surface;
        uint64_t AgentType;
        uint64_t Colliders;
        uint64_t Areas;
        uint64_t Links;
    };

    // What a navmesh is baked from and for. Distances are in metres.
    struct NavmeshDesc
    {
        uint32_t Size;
        NavigationPlane Plane;
        // One bit per layer; 0 = every layer.
        uint32_t LayerMask;
        // Cells along one side of a tile; 0 = 128.
        uint32_t TileCells;
        float AgentRadius;
        float AgentHeight;
        // The highest step an agent walks up.
        float StepHeight;
        // The steepest ground an agent walks on, in degrees.
        float MaxSlope;
        // 0 = a third of the agent's radius.
        float CellSize;
        // 0 = half the cell size.
        float CellHeight;
        // A box in the world that limits the navmesh. Without a size on every axis, it covers every collider.
        float BoundsMin[3];
        float BoundsMax[3];
        // Actors with any of these traits are left out; those with IgnoreNavigation always are.
        NodeTraits IgnoredTraits;
    };

    inline NavmeshDesc DefaultNavmeshDesc()
    {
        NavmeshDesc desc = {};
        desc.Size = sizeof(NavmeshDesc);
        desc.AgentRadius = 0.4f;
        desc.AgentHeight = 1.8f;
        desc.StepHeight = 0.35f;
        desc.MaxSlope = 45.0f;
        return desc;
    }

    enum class NavmeshState : uint32_t
    {
        // Never baked.
        Empty = 0,
        // Queries still use the last baked navmesh, if any.
        Baking = 1,
        Ready = 2,
        // The last bake failed (the log says why); queries use the one before, if any.
        Failed = 3,
    };

    struct NavmeshInfo
    {
        NavmeshState State;
        // Tiles with ground, and their polygons, in the navmesh queries use.
        int32_t TileCount;
        int32_t PolygonCount;
        // The running bake, or the last one. FailedTiles are holes in the navmesh.
        int32_t TilesDone;
        int32_t TilesTotal;
        int32_t FailedTiles;
        int32_t ColliderCount;
        // Collider Meshes left out because their collision isn't loaded (yet).
        int32_t MissingCollisions;
        float BakeMs;
    };

    enum class NavigationPathStatus : uint32_t
    {
        // No path: from or to isn't on the navmesh.
        None = 0,
        Complete = 1,
        // to can't be reached; the path ends as near to it as the search got.
        Partial = 2,
    };

    struct NavigationPathResult
    {
        NavigationPathStatus Status;
        int32_t PointCount;
        // Links the path uses.
        int32_t LinkCount;
        float Length;
        // Length times the cost of the areas it crosses.
        float Cost;
    };

    struct NavigationHit
    {
        // Where the line stops, on the navmesh.
        float Point[3];
        // Of the edge it stops at; zero when it reached to.
        float Normal[3];
        float Distance;
    };

    // One tile of a navmesh, for drawing. The arrays may be null; the counts are always the whole tile's.
    struct NavigationTileMesh
    {
        // Nine floats and one area for each.
        float* Triangles;
        uint32_t* Areas;
        int32_t TriangleCapacity;
        int32_t TriangleCount;
        // The navmesh's outline: six floats for each.
        float* Edges;
        int32_t EdgeCapacity;
        int32_t EdgeCount;
        // The box the tile fills.
        float Min[3];
        float Max[3];
    };

    enum class NavigationAgentStatus : uint32_t
    {
        // No target.
        Idle = 0,
        Moving = 1,
        // Within the stopping distance of its target.
        Arrived = 2,
        // It stands as near to its target as the navmesh gets.
        Unreachable = 3,
        // It isn't on a navmesh of its agent type, so it can't move. A target is kept until it is.
        OffNavmesh = 4,
    };

    struct NavigationAgentInfo
    {
        NavigationAgentStatus Status;
        // 1 while it crosses a Nav Link.
        uint32_t IsOnLink;
        float Target[3];
        float Velocity[3];
        // To the target in a straight line.
        float Distance;
    };

    // The engine's pathfinding: navmeshes baked from the static colliders in the "xg.ColliderShape" and "xg.ColliderMesh"
    // pools (no triggers, no Dynamic or Kinematic bodies), and queries on them. The work is done by the backend module named
    // by EngineConfig.NavigationModule; without one, IsAvailable is false, bakes don't start and queries find nothing.
    // Positions are in the world, on either plane. Main thread only.
    class NavigationSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(NavigationSystem)

    public:
        virtual ~NavigationSystem() = default;

        virtual bool IsAvailable() const = 0;
        // "" without a backend.
        virtual const char* GetBackendName() const = 0;

        // An empty navmesh; 0 for an invalid description.
        virtual uint32_t CreateNavmesh(const NavmeshDesc* desc) = 0;
        virtual void DestroyNavmesh(uint32_t navmesh) = 0;
        virtual bool GetInfo(uint32_t navmesh, NavmeshInfo* info) const = 0;

        // Reads the colliders now and builds the navmesh on the job workers. It replaces the last one at once, in a later
        // frame. Stops the navmesh's running bake first.
        virtual bool Bake(uint32_t navmesh) = 0;
        // Finishes the running bake now. False when it failed or there was none.
        virtual bool WaitBake(uint32_t navmesh) = 0;
        virtual void CancelBake(uint32_t navmesh) = 0;

        // A point counts as on the navmesh when it is within maxDistance of it.

        // ignoredAreas has one bit per area that doesn't count as ground.

        // The point of the navmesh nearest to point.
        virtual bool Sample(uint32_t navmesh, const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest) = 0;
        // The corners of the way from from to to, both included: writes up to capacity xyz points. result->PointCount is
        // how many there are, Length counts them all. Heights between two corners aren't followed.
        virtual NavigationPathStatus FindPath(uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity,
            NavigationPathResult* result) = 0;
        // Walks straight from from towards to. True when nothing is in the way. hit may be null.
        virtual bool Raycast(uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, NavigationHit* hit) = 0;

        virtual void SetSettings(const NavigationSettings* settings) = 0;
        virtual void GetSettings(NavigationSettings* settings) const = 0;

        // The tiles that have ground: index 0 to TileCount - 1, in no order. False past the end.
        virtual bool GetTile(uint32_t navmesh, int32_t index, NavigationTileMesh* tile) = 0;
        // Goes up whenever the navmesh queries use changes.
        virtual uint32_t GetNavmeshVersion(uint32_t navmesh) const = 0;

        // Nav Surfaces. Each active one has a navmesh of its own, loaded from its asset or baked here.

        // 0 without one.
        virtual uint32_t GetSurfaceNavmesh(ActorID surface) const = 0;
        // Starts a bake with the surface's settings. The result stays in memory until it is saved.
        virtual bool BakeSurface(ActorID surface) = 0;
        // Drops what BakeSurface or the asset gave, until the asset changes.
        virtual void ClearSurface(ActorID surface) = 0;
        // What a bake would read now.
        virtual bool GetSurfaceInputs(ActorID surface, NavigationInputs* inputs) = 0;
        // What the surface's navmesh was baked from.
        virtual bool GetBakedInputs(ActorID surface, NavigationInputs* inputs) const = 0;
        // Writes the baked navmesh as a file's bytes. Returns their size; writes nothing when capacity is smaller.
        virtual uint64_t SaveSurface(ActorID surface, void* bytes, uint64_t capacity) = 0;
        // The navmesh of an active surface for this agent type that point is on, the nearest one; 0 when there is none.
        virtual uint32_t FindNavmesh(uint32_t agentType, const float* point, float maxDistance) = 0;

        // Nav Agents move while the game runs.

        // False when the actor has no active Nav Agent.
        virtual bool MoveAgent(ActorID agent, const float* target) = 0;
        virtual void StopAgent(ActorID agent) = 0;
        virtual bool GetAgent(ActorID agent, NavigationAgentInfo* info) const = 0;

        // Reads the colliders in this box again and rebuilds its tiles in every surface, while the game runs. For ground that
        // is moved, added or removed by the game; Nav Obstacles do it on their own.
        virtual void Rebuild(const float* min, const float* max) = 0;
        // Tiles waiting to be rebuilt or being built.
        virtual int32_t GetPendingTiles() const = 0;
        // Play has stopped: agents forget their targets, and navmeshes go back to how they were baked.
        virtual void ResetPlay() = 0;
    };
}
