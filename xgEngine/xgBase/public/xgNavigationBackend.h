// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgNavigation.h"

namespace xg
{
    class Logger;

    // What a navigation backend module (EngineConfig.NavigationModule) implements for the engine's NavigationSystem.
    // Only C types cross. Everything here is in navigation space: Y is up, whatever the navmesh's plane is in the world.
    // New virtuals are appended.

    // How a navmesh is cut into cells and tiles. Tile (x, z) starts at Origin + (x, z) * TileCells * CellSize.
    struct NavigationBuildSettings
    {
        uint32_t Size;
        uint32_t TileCells;
        float CellSize;
        float CellHeight;
        float AgentRadius;
        float AgentHeight;
        float StepHeight;
        // Degrees.
        float MaxSlope;
        float Origin[3];
        // Ground outside isn't walkable.
        float BoundsMin[3];
        float BoundsMax[3];
    };

    // The triangles that touch a tile, or lie within its agent radius plus NavigationBorderCells around it: three indices
    // into Vertices (xyz) each. Loose triangles are a surface. A solid is a closed convex shape with its triangles facing
    // out, filled inside, so there is never ground in it; SolidTriangleCounts has one count for each.
    inline constexpr uint32_t NavigationBorderCells = 4;

    // An upright convex column that gives the ground inside it another area. NavigationAreaNotWalkable cuts a hole that
    // also keeps the agent's radius away.
    inline constexpr uint32_t MaxNavigationVolumePoints = 32;

    struct NavigationVolume
    {
        // The outline seen from above: x and z of each corner.
        float Points[MaxNavigationVolumePoints * 2];
        uint32_t PointCount;
        float Bottom;
        float Top;
        uint32_t Area;
    };

    struct NavigationLinkDesc
    {
        float Start[3];
        float End[3];
        // How far each end may be from the navmesh.
        float Radius;
        uint32_t Area;
        uint32_t BothWays;
    };

    struct NavigationTileInput
    {
        int32_t X;
        int32_t Z;
        const float* Vertices;
        uint32_t VertexCount;
        uint32_t LooseTriangleCount;
        const uint32_t* LooseIndices;
        const uint32_t* SolidIndices;
        const uint32_t* SolidTriangleCounts;
        uint32_t SolidCount;
        // Later volumes win over earlier ones, holes over every other. Volumes and links that don't touch the tile are skipped.
        uint32_t VolumeCount;
        const NavigationVolume* Volumes;
        const NavigationLinkDesc* Links;
        uint32_t LinkCount;
        uint32_t Reserved;
    };

    // A built tile, in the backend's own format. Data is null for a tile without ground.
    struct NavigationTileData
    {
        void* Data;
        int32_t Size;
        int32_t PolygonCount;
    };

    // A tile in a navmesh. The data stays the navmesh's and changes with it.
    struct NavigationTileView
    {
        int32_t X;
        int32_t Z;
        const void* Data;
        int32_t Size;
        int32_t PolygonCount;
    };

    struct NavigationAgentParams
    {
        float Radius;
        float Height;
        float Speed;
        float Acceleration;
        int32_t Priority;
        uint32_t Avoidance;
        uint32_t IgnoredAreas;
    };

    struct NavigationAgentState
    {
        float Position[3];
        float Velocity[3];
        uint32_t IsOnLink;
        // The search for the way to the target still runs.
        uint32_t IsSearching;
        // The way ends before the target, at PathEnd.
        uint32_t IsPartial;
        float PathEnd[3];
    };

    // Agents that walk on one navmesh and avoid each other.
    class NavigationCrowd
    {
    public:
        virtual ~NavigationCrowd() = default;

        // -1 when position isn't on the navmesh or there are too many agents.
        virtual int32_t AddAgent(const float* position, float maxDistance, const NavigationAgentParams* params) = 0;
        virtual void RemoveAgent(int32_t agent) = 0;
        virtual void SetParams(int32_t agent, const NavigationAgentParams* params) = 0;
        // False when target isn't on the navmesh; the agent then keeps doing what it did.
        virtual bool MoveTo(int32_t agent, const float* target, float maxDistance) = 0;
        virtual void Stop(int32_t agent) = 0;
        virtual bool GetState(int32_t agent, NavigationAgentState* state) const = 0;
        virtual void Update(float dt) = 0;
    };

    // One navmesh. Used by one thread at a time. A point counts as on the navmesh when it is within maxDistance of it.
    class NavigationMesh
    {
    public:
        virtual ~NavigationMesh() = default;

        // Takes over tile's data and clears it. On false the data stays the caller's.
        virtual bool AddTile(NavigationTileData* tile) = 0;

        // True when there was a tile.
        virtual bool RemoveTile(int32_t x, int32_t z) = 0;
        // Tiles by index, 0 to GetTileCount() - 1; adding or removing one changes the order.
        virtual int32_t GetTileCount() const = 0;
        virtual bool GetTile(int32_t index, NavigationTileView* tile) const = 0;
        virtual bool GetTileMesh(int32_t index, NavigationTileMesh* tile) const = 0;
        // NavigationAreaCount costs.
        virtual void SetAreaCosts(const float* costs) = 0;

        virtual bool Sample(const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest) = 0;
        // points gets up to capacity corners; result->PointCount is how many there are.
        virtual void FindPath(const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity, NavigationPathResult* result) = 0;
        virtual bool Raycast(const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, NavigationHit* hit) = 0;

        // Destroy it before the navmesh. Null when it can't be made.
        virtual NavigationCrowd* CreateCrowd(float maxRadius) = 0;
        virtual void DestroyCrowd(NavigationCrowd* crowd) = 0;
    };

    class NavigationBackend
    {
    public:
        virtual ~NavigationBackend() = default;

        virtual const char* GetName() const = 0;

        // The rest may be called from any thread, also at the same time.
        virtual bool BuildTile(const NavigationBuildSettings* settings, const NavigationTileInput* input, NavigationTileData* tile) = 0;
        virtual void FreeTile(NavigationTileData* tile) = 0;
        // A tile from bytes that GetTile gave, maybe in an earlier run. False when they aren't one of this backend's.
        virtual bool LoadTile(const void* bytes, int32_t size, NavigationTileData* tile) = 0;
        // An empty navmesh with room for tileCount tiles; null when it can't be made.
        virtual NavigationMesh* CreateMesh(const NavigationBuildSettings* settings, int32_t tileCount) = 0;
        virtual void DestroyMesh(NavigationMesh* mesh) = 0;
    };

    XG_DECLARE_MODULE_FUNCTION(XG_CreateNavigationBackend, NavigationBackend*);
    XG_DECLARE_MODULE_FUNCTION(XG_DestroyNavigationBackend, void, NavigationBackend*);
    // Optional: backend modules link their own xgBase, so the engine hands them its logger before XG_CreateNavigationBackend.
    XG_DECLARE_MODULE_FUNCTION(XG_NavigationSetLogger, void, Logger*);
}
