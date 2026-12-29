// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "NavigationBake.h"
#include <algorithm>
#include <cfloat>
#include <cmath>
#include <unordered_map>
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr int64_t MaxGridTiles = 1 << 20;
        constexpr int64_t SpareTiles = 64;
    }

    NavigationBake::NavigationBake(NavigationBackend* backend, JobSystem* jobs, uint32_t moduleId, const NavigationBuildSettings& settings, bool bounded,
        std::shared_ptr<const NavigationGeometry> geometry, NavigationMarks&& marks)
        : _backend(backend)
        , _jobs(jobs)
        , _moduleId(moduleId)
        , _settings(settings)
        , _bounded(bounded)
        , _geometry(std::move(geometry))
        , _marks(std::move(marks))
        , _started(std::chrono::steady_clock::now())
    {}

    NavigationBake::NavigationBake(NavigationBackend* backend, JobSystem* jobs, uint32_t moduleId, const NavigationBuildSettings& settings, std::vector<NavigationTilePlace>&& tiles,
        std::shared_ptr<const NavigationGeometry> geometry, NavigationMarks&& marks)
        : NavigationBake(backend, jobs, moduleId, settings, true, std::move(geometry), std::move(marks))
    {
        _only = true;
        _places = std::move(tiles);
    }

    NavigationBake::~NavigationBake()
    {
        _cancelled.store(true, std::memory_order_relaxed);
        Wait();
        for (Tile& tile : _tiles)
            _backend->FreeTile(&tile.Data);
        if (_mesh)
            _backend->DestroyMesh(_mesh);
    }

    JobHandle NavigationBake::Run(void (*run)(void* user), void* user)
    {
        const JobDesc desc = { run, user, nullptr, 0, JobQueue::Worker, _moduleId };
        const JobHandle handle = _jobs ? _jobs->Schedule(&desc) : 0;
        if (handle == 0)
            run(user);
        return handle;
    }

    void NavigationBake::Start()
    {
        _prepare = Run([](void* user) { static_cast<NavigationBake*>(user)->Prepare(); }, this);
    }

    void NavigationBake::Wait()
    {
        if (!_jobs)
            return;
        _jobs->Wait(_prepare);
        for (const JobHandle handle : _handles)
            _jobs->Wait(handle);
    }

    NavigationMesh* NavigationBake::TakeMesh()
    {
        NavigationMesh* mesh = _mesh;
        _mesh = nullptr;
        return mesh;
    }

    std::vector<std::pair<NavigationTilePlace, NavigationTileData>> NavigationBake::TakeTiles()
    {
        std::vector<std::pair<NavigationTilePlace, NavigationTileData>> taken;
        for (Tile& tile : _tiles)
        {
            if (!tile.Built)
                continue;
            taken.push_back({ { tile.X, tile.Z }, tile.Data });
            tile.Data = {};
        }
        return taken;
    }

    void NavigationBake::Prepare()
    {
        if (!PlaceTiles())
        {
            _finished.store(true, std::memory_order_release);
            return;
        }
        SortTriangles();
        const auto count = static_cast<int32_t>(_tiles.size());
        _tilesTotal.store(count, std::memory_order_relaxed);
        if (count == 0)
        {
            Finish();
            return;
        }
        _remaining.store(count, std::memory_order_relaxed);
        _handles.reserve(_tiles.size());
        for (Tile& tile : _tiles)
            _handles.push_back(Run([](void* user)
            {
                Tile& work = *static_cast<Tile*>(user);
                work.Bake->BuildTile(work);
            }, &tile));
    }

    bool NavigationBake::PlaceTiles()
    {
        if (!_bounded)
        {
            float low[3] = { FLT_MAX, FLT_MAX, FLT_MAX };
            float high[3] = { -FLT_MAX, -FLT_MAX, -FLT_MAX };
            for (size_t i = 0; i < _geometry->Vertices.size(); ++i)
            {
                low[i % 3] = (std::min)(low[i % 3], _geometry->Vertices[i]);
                high[i % 3] = (std::max)(high[i % 3], _geometry->Vertices[i]);
            }
            for (int axis = 0; axis < 3; ++axis)
            {
                _settings.BoundsMin[axis] = _geometry->Vertices.empty() ? 0.0f : low[axis];
                _settings.BoundsMax[axis] = _geometry->Vertices.empty() ? 0.0f : high[axis];
            }
        }
        for (int axis = 0; axis < 3 && !_only; ++axis)
            _settings.Origin[axis] = std::floor(_settings.BoundsMin[axis] / _settings.CellSize) * _settings.CellSize;
        const double side = static_cast<double>(_settings.TileCells) * _settings.CellSize;
        const double tilesX = std::ceil((static_cast<double>(_settings.BoundsMax[0]) - _settings.Origin[0]) / side);
        const double tilesZ = std::ceil((static_cast<double>(_settings.BoundsMax[2]) - _settings.Origin[2]) / side);
        if (!(tilesX * tilesZ <= static_cast<double>(MaxGridTiles)))
        {
            xg::Log(MessageType::Error, "[Navigation] Can't bake: %.0f x %.0f tiles are too many. Use larger cells or smaller bounds", tilesX, tilesZ);
            return false;
        }
        _tilesX = static_cast<int64_t>(tilesX);
        _tilesZ = static_cast<int64_t>(tilesZ);
        return true;
    }

    void NavigationBake::SortTriangles()
    {
        const double side = static_cast<double>(_settings.TileCells) * _settings.CellSize;
        const double margin = NavigationTileMargin(_settings);
        std::unordered_map<int64_t, size_t> index;
        for (const NavigationTilePlace& place : _places)
        {
            index.emplace(place.Z * _tilesX + place.X, _tiles.size());
            Tile& tile = _tiles.emplace_back();
            tile.Bake = this;
            tile.X = place.X;
            tile.Z = place.Z;
        }
        const auto tileAt = [&](int64_t x, int64_t z) -> Tile*
        {
            if (_only)
            {
                const auto wanted = index.find(z * _tilesX + x);
                return wanted == index.end() ? nullptr : &_tiles[wanted->second];
            }
            const auto [found, added] = index.try_emplace(z * _tilesX + x, _tiles.size());
            if (added)
            {
                Tile& tile = _tiles.emplace_back();
                tile.Bake = this;
                tile.X = static_cast<int32_t>(x);
                tile.Z = static_cast<int32_t>(z);
            }
            return &_tiles[found->second];
        };
        const auto visit = [&](const uint32_t* indices, size_t indexCount, const auto& add)
        {
            float low[3] = { FLT_MAX, FLT_MAX, FLT_MAX };
            float high[3] = { -FLT_MAX, -FLT_MAX, -FLT_MAX };
            for (size_t i = 0; i < indexCount; ++i)
            {
                for (int axis = 0; axis < 3; ++axis)
                {
                    const float value = _geometry->Vertices[indices[i] * size_t(3) + axis];
                    low[axis] = (std::min)(low[axis], value);
                    high[axis] = (std::max)(high[axis], value);
                }
            }
            if (low[1] > _settings.BoundsMax[1] || high[1] < _settings.BoundsMin[1])
                return;
            const auto first = [&](float value, int axis) { return (std::max)(std::floor((value - _settings.Origin[axis] - margin) / side), 0.0); };
            const auto last = [&](float value, int axis, int64_t count)
            {
                return (std::min)(std::floor((value - _settings.Origin[axis] + margin) / side), static_cast<double>(count - 1));
            };
            const double lastX = last(high[0], 0, _tilesX);
            const double lastZ = last(high[2], 2, _tilesZ);
            for (double z = first(low[2], 2); z <= lastZ && !_cancelled.load(std::memory_order_relaxed); ++z)
                for (double x = first(low[0], 0); x <= lastX; ++x)
                    if (Tile* tile = tileAt(static_cast<int64_t>(x), static_cast<int64_t>(z)))
                        add(*tile);
        };

        for (size_t i = 0; i + 2 < _geometry->LooseIndices.size(); i += 3)
        {
            const uint32_t* triangle = _geometry->LooseIndices.data() + i;
            visit(triangle, 3, [&](Tile& tile) { tile.LooseIndices.insert(tile.LooseIndices.end(), triangle, triangle + 3); });
        }
        for (const NavigationGeometry::Solid& solid : _geometry->Solids)
        {
            const uint32_t* triangles = _geometry->SolidIndices.data() + size_t(solid.FirstTriangle) * 3;
            const size_t indexCount = size_t(solid.TriangleCount) * 3;
            visit(triangles, indexCount, [&](Tile& tile)
            {
                tile.SolidIndices.insert(tile.SolidIndices.end(), triangles, triangles + indexCount);
                tile.SolidTriangleCounts.push_back(solid.TriangleCount);
            });
        }
    }

    void NavigationBake::BuildTile(Tile& tile)
    {
        if (!_cancelled.load(std::memory_order_relaxed))
        {
            NavigationTileInput input = {};
            input.X = tile.X;
            input.Z = tile.Z;
            input.Vertices = _geometry->Vertices.data();
            input.VertexCount = static_cast<uint32_t>(_geometry->Vertices.size() / 3);
            input.LooseIndices = tile.LooseIndices.data();
            input.LooseTriangleCount = static_cast<uint32_t>(tile.LooseIndices.size() / 3);
            input.SolidIndices = tile.SolidIndices.data();
            input.SolidTriangleCounts = tile.SolidTriangleCounts.data();
            input.SolidCount = static_cast<uint32_t>(tile.SolidTriangleCounts.size());
            input.Volumes = _marks.Volumes.data();
            input.VolumeCount = static_cast<uint32_t>(_marks.Volumes.size());
            input.Links = _marks.Links.data();
            input.LinkCount = static_cast<uint32_t>(_marks.Links.size());
            tile.Built = _backend->BuildTile(&_settings, &input, &tile.Data);
            if (!tile.Built)
                _failedTiles.fetch_add(1, std::memory_order_relaxed);
            _tilesDone.fetch_add(1, std::memory_order_relaxed);
        }
        if (_remaining.fetch_sub(1, std::memory_order_acq_rel) == 1)
            Finish();
    }

    void NavigationBake::Finish()
    {
        if (!_cancelled.load(std::memory_order_relaxed) && !_only)
        {
            _capacity = static_cast<int32_t>((std::min)(_tilesX * _tilesZ, static_cast<int64_t>(_tiles.size()) * 2 + SpareTiles));
            _mesh = _backend->CreateMesh(&_settings, _capacity);
            for (Tile& tile : _tiles)
            {
                if (!_mesh || !tile.Data.Data)
                    continue;
                const int32_t polygons = tile.Data.PolygonCount;
                if (_mesh->AddTile(&tile.Data))
                {
                    ++_tileCount;
                    _polygonCount += polygons;
                }
                else
                {
                    _failedTiles.fetch_add(1, std::memory_order_relaxed);
                }
            }
        }
        _ms = std::chrono::duration<float, std::milli>(std::chrono::steady_clock::now() - _started).count();
        _finished.store(true, std::memory_order_release);
    }
}
