// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include <chrono>
#include <cstdint>
#include <memory>
#include <vector>
#include "xgJobs.h"
#include "xgNavigationBackend.h"

namespace xg
{
    // The triangles a navmesh is baked from, in navigation space (Y up).
    struct NavigationGeometry
    {
        struct Solid
        {
            uint32_t FirstTriangle = 0;
            uint32_t TriangleCount = 0;
        };

        std::vector<float> Vertices;
        std::vector<uint32_t> LooseIndices;
        std::vector<uint32_t> SolidIndices;
        std::vector<Solid> Solids;
    };

    // What changes the ground without being ground: areas, holes and links, in navigation space.
    struct NavigationMarks
    {
        std::vector<NavigationVolume> Volumes;
        std::vector<NavigationLinkDesc> Links;
    };

    struct NavigationTilePlace
    {
        int32_t X = 0;
        int32_t Z = 0;

        bool operator<(const NavigationTilePlace& other) const { return Z != other.Z ? Z < other.Z : X < other.X; }
    };

    // How far outside a tile things still change it.
    inline float NavigationTileMargin(const NavigationBuildSettings& settings)
    {
        return settings.AgentRadius + static_cast<float>(NavigationBorderCells) * settings.CellSize;
    }

    // One bake: sorts the geometry into tiles, builds each tile in a job of its own and puts the navmesh together, all on
    // the workers. The owner starts it, asks IsFinished once a frame and takes the result.
    class NavigationBake
    {
    public:
        // bounded: settings' bounds are the user's; otherwise they are set to the geometry's.
        NavigationBake(NavigationBackend* backend, JobSystem* jobs, uint32_t moduleId, const NavigationBuildSettings& settings, bool bounded,
            std::shared_ptr<const NavigationGeometry> geometry, NavigationMarks&& marks);
        // Builds only these tiles of a navmesh with these settings, for TakeTiles.
        NavigationBake(NavigationBackend* backend, JobSystem* jobs, uint32_t moduleId, const NavigationBuildSettings& settings, std::vector<NavigationTilePlace>&& tiles,
            std::shared_ptr<const NavigationGeometry> geometry, NavigationMarks&& marks);
        // Stops the jobs that haven't started and waits for the others.
        ~NavigationBake();

        NavigationBake(const NavigationBake&) = delete;
        NavigationBake& operator=(const NavigationBake&) = delete;

        void Start();
        bool IsFinished() const { return _finished.load(std::memory_order_acquire); }
        void Wait();
        // After Wait. Null when the bake failed; the caller destroys it with the backend.
        NavigationMesh* TakeMesh();
        // After Wait. The tiles that were asked for and built; one without ground has no data. The caller frees them.
        std::vector<std::pair<NavigationTilePlace, NavigationTileData>> TakeTiles();
        // After Wait: with the bounds and the origin that were used.
        const NavigationBuildSettings& GetSettings() const { return _settings; }
        // Room in the navmesh, in tiles.
        int32_t GetCapacity() const { return _capacity; }

        int32_t GetTilesDone() const { return _tilesDone.load(std::memory_order_relaxed); }
        int32_t GetTilesTotal() const { return _tilesTotal.load(std::memory_order_relaxed); }
        int32_t GetFailedTiles() const { return _failedTiles.load(std::memory_order_relaxed); }
        int32_t GetTileCount() const { return _tileCount; }
        int32_t GetPolygonCount() const { return _polygonCount; }
        float GetMs() const { return _ms; }

    private:
        struct Tile
        {
            NavigationBake* Bake = nullptr;
            int32_t X = 0;
            int32_t Z = 0;
            std::vector<uint32_t> LooseIndices;
            std::vector<uint32_t> SolidIndices;
            std::vector<uint32_t> SolidTriangleCounts;
            NavigationTileData Data = {};
            bool Built = false;
        };

        JobHandle Run(void (*run)(void* user), void* user);
        void Prepare();
        bool PlaceTiles();
        void SortTriangles();
        void BuildTile(Tile& tile);
        void Finish();

        NavigationBackend* _backend = nullptr;
        JobSystem* _jobs = nullptr;
        uint32_t _moduleId = 0;
        NavigationBuildSettings _settings = {};
        bool _bounded = false;
        bool _only = false;
        std::vector<NavigationTilePlace> _places;
        std::shared_ptr<const NavigationGeometry> _geometry;
        NavigationMarks _marks;
        int32_t _capacity = 0;
        int64_t _tilesX = 0;
        int64_t _tilesZ = 0;
        std::vector<Tile> _tiles;
        std::vector<JobHandle> _handles;
        JobHandle _prepare = 0;
        NavigationMesh* _mesh = nullptr;
        int32_t _tileCount = 0;
        int32_t _polygonCount = 0;
        float _ms = 0.0f;
        std::chrono::steady_clock::time_point _started;
        std::atomic<int32_t> _remaining = 0;
        std::atomic<int32_t> _tilesDone = 0;
        std::atomic<int32_t> _tilesTotal = 0;
        std::atomic<int32_t> _failedTiles = 0;
        std::atomic<bool> _cancelled = false;
        std::atomic<bool> _finished = false;
    };
}
