// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Recast navigation backend (EngineConfig.NavigationModule = "xgNavigationRecast"): Recast builds the tiles, Detour
// searches them. Built with 64-bit polygon references, so a navmesh isn't limited in tiles.
#include <algorithm>
#include <cfloat>
#include <climits>
#include <cmath>
#include <cstring>
#include <memory>
#include <vector>
#include "DetourAlloc.h"
#include "DetourCommon.h"
#include "DetourCrowd.h"
#include "DetourNavMesh.h"
#include "DetourNavMeshBuilder.h"
#include "DetourNavMeshQuery.h"
#include "Recast.h"
#include "xgLog.h"
#include "xgNavigationBackend.h"

namespace xg
{
    namespace
    {
        constexpr float Rounding = 1.0e-3f;
        constexpr float MaxEdgeLength = 12.0f;
        constexpr float MaxSimplificationError = 1.3f;
        constexpr float DetailSampleCells = 6.0f;
        constexpr int MergeRegionCells = 400;
        constexpr int MinWalkableHeight = 3;
        constexpr int SearchNodes = 16384;
        constexpr float SamePoint = 1.0e-4f;
        constexpr float HopCells = 0.05f;
        constexpr int MaxHops = 256;
        constexpr int MaxAgents = 512;
        constexpr float MaxCrowdStep = 0.05f;
        constexpr float MinSpeed = 0.01f;
        constexpr float AvoidanceSeconds = 1.5f;
        constexpr float OptimizeRadii = 30.0f;
        constexpr uint32_t AreaMask = (1u << NavigationAreaCount) - 1;
        static_assert(NavigationAreaCount <= 16, "Detour has 16 polygon flags, one for each area");

        using HeightfieldPtr = std::unique_ptr<rcHeightfield, decltype(&rcFreeHeightField)>;
        using CompactPtr = std::unique_ptr<rcCompactHeightfield, decltype(&rcFreeCompactHeightfield)>;
        using ContoursPtr = std::unique_ptr<rcContourSet, decltype(&rcFreeContourSet)>;
        using PolyMeshPtr = std::unique_ptr<rcPolyMesh, decltype(&rcFreePolyMesh)>;
        using DetailPtr = std::unique_ptr<rcPolyMeshDetail, decltype(&rcFreePolyMeshDetail)>;

        int CellsUp(float length, float cell)
        {
            return static_cast<int>(std::ceil(length / cell - Rounding));
        }

        int CellsDown(float length, float cell)
        {
            return static_cast<int>(std::floor(length / cell + Rounding));
        }

        void Grow(const float* vertices, const uint32_t* indices, uint32_t triangleCount, float* low, float* high)
        {
            for (uint32_t i = 0; i < triangleCount * 3; ++i)
            {
                rcVmin(low, vertices + indices[i] * 3);
                rcVmax(high, vertices + indices[i] * 3);
            }
        }

        class TileBuilder
        {
        public:
            TileBuilder(const NavigationBuildSettings& settings, const NavigationTileInput& input)
                : _settings(settings)
                , _input(input)
                , _heightfield(rcAllocHeightfield(), &rcFreeHeightField)
                , _height((std::max)(CellsUp(settings.AgentHeight, settings.CellHeight), MinWalkableHeight))
                , _climb((std::max)(CellsDown(settings.StepHeight, settings.CellHeight), 0))
                , _radius((std::max)(CellsUp(settings.AgentRadius, settings.CellSize), 0))
                , _border(_radius + 3)
            {}

            bool Build(NavigationTileData& tile)
            {
                uint32_t solidTriangles = 0;
                for (uint32_t i = 0; i < _input.SolidCount; ++i)
                    solidTriangles += _input.SolidTriangleCounts[i];
                float low[3] = { FLT_MAX, FLT_MAX, FLT_MAX };
                float high[3] = { -FLT_MAX, -FLT_MAX, -FLT_MAX };
                Grow(_input.Vertices, _input.LooseIndices, _input.LooseTriangleCount, low, high);
                Grow(_input.Vertices, _input.SolidIndices, solidTriangles, low, high);
                const float cellHeight = _settings.CellHeight;
                low[1] = (std::max)(low[1], _settings.BoundsMin[1]);
                high[1] = (std::min)(high[1], _settings.BoundsMax[1]);
                if (low[1] > high[1])
                    return true;

                const float side = static_cast<float>(_settings.TileCells) * _settings.CellSize;
                const float border = static_cast<float>(_border) * _settings.CellSize;
                _low[0] = _settings.Origin[0] + static_cast<float>(_input.X) * side - border;
                _low[2] = _settings.Origin[2] + static_cast<float>(_input.Z) * side - border;
                _low[1] = (std::floor(low[1] / cellHeight) - 1.0f) * cellHeight;
                _high[0] = _low[0] + side + border * 2.0f;
                _high[2] = _low[2] + side + border * 2.0f;
                _high[1] = (std::ceil(high[1] / cellHeight) + 1.0f) * cellHeight;
                if ((_high[1] - _low[1]) / cellHeight >= static_cast<float>(RC_SPAN_MAX_HEIGHT))
                {
                    xg::Log(MessageType::Warning, "[Navigation] Tile %d, %d is %.0f m high, too much for a cell height of %.3f m", _input.X, _input.Z,
                        _high[1] - _low[1], cellHeight);
                    return false;
                }
                _heightCells = static_cast<int>(std::lround((_high[1] - _low[1]) / cellHeight));
                _cells = static_cast<int>(_settings.TileCells) + _border * 2;
                if (!_heightfield || !rcCreateHeightfield(&_context, *_heightfield, _cells, _cells, _low, _high, _settings.CellSize, cellHeight))
                    return false;
                return AddLoose() && AddSolids() && BuildPolygons(tile);
            }

        private:
            bool Rasterize(const uint32_t* indices, uint32_t triangleCount, rcHeightfield& target)
            {
                if (triangleCount == 0)
                    return true;
                const int* triangles = reinterpret_cast<const int*>(indices);
                const int vertexCount = static_cast<int>(_input.VertexCount);
                _areas.assign(triangleCount, RC_NULL_AREA);
                rcMarkWalkableTriangles(&_context, _settings.MaxSlope, _input.Vertices, vertexCount, triangles, static_cast<int>(triangleCount), _areas.data());
                return rcRasterizeTriangles(&_context, _input.Vertices, vertexCount, triangles, _areas.data(), static_cast<int>(triangleCount), target, _climb);
            }

            bool AddLoose()
            {
                return Rasterize(_input.LooseIndices, _input.LooseTriangleCount, *_heightfield);
            }

            bool AddSolids()
            {
                const uint32_t* indices = _input.SolidIndices;
                for (uint32_t i = 0; i < _input.SolidCount; ++i)
                {
                    if (!AddSolid(indices, _input.SolidTriangleCounts[i]))
                        return false;
                    indices += _input.SolidTriangleCounts[i] * 3;
                }
                return true;
            }

            bool AddSolid(const uint32_t* indices, uint32_t triangleCount)
            {
                const float cellSize = _settings.CellSize;
                const float cellHeight = _settings.CellHeight;
                float low[3] = { FLT_MAX, FLT_MAX, FLT_MAX };
                float high[3] = { -FLT_MAX, -FLT_MAX, -FLT_MAX };
                Grow(_input.Vertices, indices, triangleCount, low, high);
                int first[3];
                int last[3];
                for (int axis = 0; axis < 3; axis += 2)
                {
                    const float from = std::floor((low[axis] - _low[axis]) / cellSize);
                    const float to = std::floor((high[axis] - _low[axis]) / cellSize);
                    if (to < 0.0f || from >= static_cast<float>(_cells))
                        return true;
                    first[axis] = static_cast<int>((std::max)(from, 0.0f));
                    last[axis] = static_cast<int>((std::min)(to, static_cast<float>(_cells - 1)));
                }
                const float bottom = std::floor((low[1] - _low[1]) / cellHeight);
                const float top = std::ceil((high[1] - _low[1]) / cellHeight) + 1.0f;
                if (top < 0.0f || bottom > static_cast<float>(_heightCells))
                    return true;
                if (top - bottom >= static_cast<float>(RC_SPAN_MAX_HEIGHT))
                {
                    xg::Log(MessageType::Warning, "[Navigation] A collider %.0f m high is too much for a cell height of %.3f m", high[1] - low[1], cellHeight);
                    return false;
                }

                const float gridLow[3] = { _low[0] + static_cast<float>(first[0]) * cellSize, _low[1] + bottom * cellHeight,
                    _low[2] + static_cast<float>(first[2]) * cellSize };
                const float gridHigh[3] = { _low[0] + static_cast<float>(last[0] + 1) * cellSize, _low[1] + top * cellHeight,
                    _low[2] + static_cast<float>(last[2] + 1) * cellSize };
                const int width = last[0] - first[0] + 1;
                const int depth = last[2] - first[2] + 1;
                HeightfieldPtr solid(rcAllocHeightfield(), &rcFreeHeightField);
                if (!solid || !rcCreateHeightfield(&_context, *solid, width, depth, gridLow, gridHigh, cellSize, cellHeight)
                    || !Rasterize(indices, triangleCount, *solid))
                    return false;

                const int offset = static_cast<int>(bottom);
                for (int z = 0; z < depth; ++z)
                {
                    for (int x = 0; x < width; ++x)
                    {
                        const rcSpan* span = solid->spans[x + z * width];
                        if (!span)
                            continue;
                        const int from = (std::max)(static_cast<int>(span->smin) + offset, 0);
                        while (span->next)
                            span = span->next;
                        const int end = static_cast<int>(span->smax) + offset;
                        const int to = (std::min)(end, _heightCells);
                        if (to <= from)
                            continue;
                        const auto area = static_cast<unsigned char>(end > _heightCells ? RC_NULL_AREA : span->area);
                        if (!rcAddSpan(&_context, *_heightfield, x + first[0], z + first[2], static_cast<unsigned short>(from), static_cast<unsigned short>(to), area, _climb))
                            return false;
                    }
                }
                return true;
            }

            void CutBounds(rcCompactHeightfield& compact) const
            {
                for (int z = 0; z < compact.height; ++z)
                {
                    const float worldZ = _low[2] + (static_cast<float>(z) + 0.5f) * _settings.CellSize;
                    const bool outsideZ = worldZ < _settings.BoundsMin[2] || worldZ > _settings.BoundsMax[2];
                    for (int x = 0; x < compact.width; ++x)
                    {
                        const float worldX = _low[0] + (static_cast<float>(x) + 0.5f) * _settings.CellSize;
                        if (!outsideZ && worldX >= _settings.BoundsMin[0] && worldX <= _settings.BoundsMax[0])
                            continue;
                        const rcCompactCell& cell = compact.cells[x + z * compact.width];
                        for (unsigned int i = cell.index; i < cell.index + cell.count; ++i)
                            compact.areas[i] = RC_NULL_AREA;
                    }
                }
            }

            void MarkVolumes(rcCompactHeightfield& compact, bool holes)
            {
                for (uint32_t i = 0; i < _input.VolumeCount; ++i)
                {
                    const NavigationVolume& volume = _input.Volumes[i];
                    if ((volume.Area == NavigationAreaNotWalkable) != holes || volume.Area >= NavigationAreaCount || volume.PointCount < 3
                        || volume.PointCount > MaxNavigationVolumePoints)
                        continue;
                    float corners[MaxNavigationVolumePoints * 3];
                    for (uint32_t p = 0; p < volume.PointCount; ++p)
                    {
                        corners[p * 3] = volume.Points[p * 2];
                        corners[p * 3 + 1] = volume.Bottom;
                        corners[p * 3 + 2] = volume.Points[p * 2 + 1];
                    }
                    const auto area = static_cast<unsigned char>(holes ? RC_NULL_AREA : volume.Area == NavigationAreaWalkable ? RC_WALKABLE_AREA : volume.Area);
                    rcMarkConvexPolyArea(&_context, corners, static_cast<int>(volume.PointCount), volume.Bottom, volume.Top, area, compact);
                }
            }

            void CollectLinks()
            {
                for (uint32_t i = 0; i < _input.LinkCount; ++i)
                {
                    const NavigationLinkDesc& link = _input.Links[i];
                    if (link.Area >= NavigationAreaCount || link.Area == NavigationAreaNotWalkable)
                        continue;
                    _linkEnds.insert(_linkEnds.end(), link.Start, link.Start + 3);
                    _linkEnds.insert(_linkEnds.end(), link.End, link.End + 3);
                    _linkRadii.push_back(link.Radius);
                    _linkFlags.push_back(static_cast<unsigned short>(1u << link.Area));
                    _linkAreas.push_back(static_cast<unsigned char>(link.Area));
                    _linkDirections.push_back(link.BothWays ? DT_OFFMESH_CON_BIDIR : 0);
                    _linkIds.push_back(i);
                }
            }

            bool BuildPolygons(NavigationTileData& tile)
            {
                rcFilterLowHangingWalkableObstacles(&_context, _climb, *_heightfield);
                rcFilterLedgeSpans(&_context, _height, _climb, *_heightfield);
                rcFilterWalkableLowHeightSpans(&_context, _height, *_heightfield);

                CompactPtr compact(rcAllocCompactHeightfield(), &rcFreeCompactHeightfield);
                if (!compact || !rcBuildCompactHeightfield(&_context, _height, _climb, *_heightfield, *compact))
                    return false;
                _heightfield.reset();
                if (compact->spanCount == 0)
                    return true;
                MarkVolumes(*compact, true);
                if (_radius > 0 && !rcErodeWalkableArea(&_context, _radius, *compact))
                    return false;
                CutBounds(*compact);
                MarkVolumes(*compact, false);
                const int minRegion = (std::max)(_radius * _radius * 4, 4);
                if (!rcBuildDistanceField(&_context, *compact) || !rcBuildRegions(&_context, *compact, _border, minRegion, MergeRegionCells))
                    return false;

                ContoursPtr contours(rcAllocContourSet(), &rcFreeContourSet);
                if (!contours || !rcBuildContours(&_context, *compact, MaxSimplificationError, static_cast<int>(MaxEdgeLength / _settings.CellSize), *contours))
                    return false;
                if (contours->nconts == 0)
                    return true;
                PolyMeshPtr mesh(rcAllocPolyMesh(), &rcFreePolyMesh);
                if (!mesh || !rcBuildPolyMesh(&_context, *contours, DT_VERTS_PER_POLYGON, *mesh))
                    return false;
                if (mesh->npolys == 0)
                    return true;
                DetailPtr detail(rcAllocPolyMeshDetail(), &rcFreePolyMeshDetail);
                if (!detail || !rcBuildPolyMeshDetail(&_context, *mesh, *compact, _settings.CellSize * DetailSampleCells, _settings.CellHeight, *detail))
                    return false;

                for (int i = 0; i < mesh->npolys; ++i)
                {
                    if (mesh->areas[i] == RC_WALKABLE_AREA)
                        mesh->areas[i] = 0;
                    mesh->flags[i] = static_cast<unsigned short>(1u << mesh->areas[i]);
                }

                dtNavMeshCreateParams params = {};
                params.verts = mesh->verts;
                params.vertCount = mesh->nverts;
                params.polys = mesh->polys;
                params.polyFlags = mesh->flags;
                params.polyAreas = mesh->areas;
                params.polyCount = mesh->npolys;
                params.nvp = mesh->nvp;
                params.detailMeshes = detail->meshes;
                params.detailVerts = detail->verts;
                params.detailVertsCount = detail->nverts;
                params.detailTris = detail->tris;
                params.detailTriCount = detail->ntris;
                params.tileX = _input.X;
                params.tileY = _input.Z;
                rcVcopy(params.bmin, mesh->bmin);
                rcVcopy(params.bmax, mesh->bmax);
                params.walkableHeight = _settings.AgentHeight;
                params.walkableRadius = _settings.AgentRadius;
                params.walkableClimb = _settings.StepHeight;
                params.cs = _settings.CellSize;
                params.ch = _settings.CellHeight;
                params.buildBvTree = true;
                CollectLinks();
                params.offMeshConVerts = _linkEnds.data();
                params.offMeshConRad = _linkRadii.data();
                params.offMeshConFlags = _linkFlags.data();
                params.offMeshConAreas = _linkAreas.data();
                params.offMeshConDir = _linkDirections.data();
                params.offMeshConUserID = _linkIds.data();
                params.offMeshConCount = static_cast<int>(_linkIds.size());
                unsigned char* data = nullptr;
                int size = 0;
                if (!dtCreateNavMeshData(&params, &data, &size))
                    return false;
                tile.Data = data;
                tile.Size = size;
                tile.PolygonCount = mesh->npolys;
                return true;
            }

            const NavigationBuildSettings& _settings;
            const NavigationTileInput& _input;
            rcContext _context{ false };
            HeightfieldPtr _heightfield;
            std::vector<unsigned char> _areas;
            int _height;
            int _climb;
            int _radius;
            int _border;
            int _cells = 0;
            int _heightCells = 0;
            float _low[3] = {};
            float _high[3] = {};
            std::vector<float> _linkEnds;
            std::vector<float> _linkRadii;
            std::vector<unsigned short> _linkFlags;
            std::vector<unsigned char> _linkAreas;
            std::vector<unsigned char> _linkDirections;
            std::vector<unsigned int> _linkIds;
        };

        class NearestPolygon final : public dtPolyQuery
        {
        public:
            NearestPolygon(const dtNavMeshQuery& query, const float* point, float maxDistance)
                : _query(query)
                , _point(point)
                , _best(maxDistance * maxDistance)
            {}

            void process(const dtMeshTile*, dtPoly**, dtPolyRef* refs, int count) override
            {
                for (int i = 0; i < count; ++i)
                {
                    float closest[3];
                    if (dtStatusFailed(_query.closestPointOnPoly(refs[i], _point, closest, nullptr)))
                        continue;
                    const float distance = dtVdistSqr(_point, closest);
                    if (distance > _best || (Polygon != 0 && distance == _best))
                        continue;
                    _best = distance;
                    Polygon = refs[i];
                    dtVcopy(Point, closest);
                }
            }

            dtPolyRef Polygon = 0;
            float Point[3] = {};

        private:
            const dtNavMeshQuery& _query;
            const float* _point;
            float _best;
        };

        dtPolyRef FindPolygon(const dtNavMeshQuery& query, const dtQueryFilter& filter, const float* point, float maxDistance, float* nearest)
        {
            const float reach = (std::max)(maxDistance, SamePoint);
            const float extents[3] = { reach, reach, reach };
            NearestPolygon search(query, point, reach);
            if (dtStatusFailed(query.queryPolygons(point, extents, &filter, &search)) || search.Polygon == 0)
                return 0;
            dtVcopy(nearest, search.Point);
            return search.Polygon;
        }

        void SetCosts(dtQueryFilter& filter, const float* costs)
        {
            for (uint32_t area = 0; area < NavigationAreaCount; ++area)
                filter.setAreaCost(static_cast<int>(area), (std::max)(costs[area], 1.0f));
        }

        class RecastCrowd final : public NavigationCrowd
        {
        public:
            bool Create(dtNavMesh& mesh, const dtNavMeshQuery& query, const float* costs, float maxRadius)
            {
                _query = &query;
                if (!_crowd.init(MaxAgents, (std::max)(maxRadius, 0.01f), &mesh))
                    return false;
                for (int i = 0; i < DT_CROWD_MAX_QUERY_FILTER_TYPE; ++i)
                    SetCosts(*_crowd.getEditableFilter(i), costs);
                return true;
            }

            void SetAreaCosts(const float* costs)
            {
                for (int i = 0; i < DT_CROWD_MAX_QUERY_FILTER_TYPE; ++i)
                    SetCosts(*_crowd.getEditableFilter(i), costs);
            }

            int32_t AddAgent(const float* position, float maxDistance, const NavigationAgentParams* params) override
            {
                const int filter = UseFilter(params->IgnoredAreas);
                float nearest[3];
                int agent = -1;
                if (FindPolygon(*_query, *_crowd.getFilter(filter), position, maxDistance, nearest) != 0)
                {
                    const dtCrowdAgentParams made = Make(*params, filter);
                    agent = _crowd.addAgent(nearest, &made);
                }
                if (agent < 0)
                    --_filterUsers[filter];
                return agent;
            }

            void RemoveAgent(int32_t agent) override
            {
                if (!IsAgent(agent))
                    return;
                --_filterUsers[_crowd.getAgent(agent)->params.queryFilterType];
                _crowd.removeAgent(agent);
            }

            void SetParams(int32_t agent, const NavigationAgentParams* params) override
            {
                if (!IsAgent(agent))
                    return;
                --_filterUsers[_crowd.getAgent(agent)->params.queryFilterType];
                const dtCrowdAgentParams made = Make(*params, UseFilter(params->IgnoredAreas));
                _crowd.updateAgentParameters(agent, &made);
            }

            bool MoveTo(int32_t agent, const float* target, float maxDistance) override
            {
                if (!IsAgent(agent))
                    return false;
                float nearest[3];
                const dtPolyRef polygon = FindPolygon(*_query, *_crowd.getFilter(_crowd.getAgent(agent)->params.queryFilterType), target, maxDistance, nearest);
                return polygon != 0 && _crowd.requestMoveTarget(agent, polygon, nearest);
            }

            void Stop(int32_t agent) override
            {
                if (IsAgent(agent))
                    _crowd.resetMoveTarget(agent);
            }

            bool GetState(int32_t index, NavigationAgentState* state) const override
            {
                *state = {};
                if (!IsAgent(index))
                    return false;
                const dtCrowdAgent& agent = *_crowd.getAgent(index);
                if (agent.state == DT_CROWDAGENT_STATE_INVALID)
                    return false;
                dtVcopy(state->Position, agent.npos);
                dtVcopy(state->Velocity, agent.vel);
                state->IsOnLink = agent.state == DT_CROWDAGENT_STATE_OFFMESH;
                const unsigned char target = agent.targetState;
                state->IsSearching = target == DT_CROWDAGENT_TARGET_REQUESTING || target == DT_CROWDAGENT_TARGET_WAITING_FOR_QUEUE
                    || target == DT_CROWDAGENT_TARGET_WAITING_FOR_PATH;
                state->IsPartial = target == DT_CROWDAGENT_TARGET_FAILED
                    || (target == DT_CROWDAGENT_TARGET_VALID && agent.corridor.getLastPoly() != agent.targetRef);
                dtVcopy(state->PathEnd, target == DT_CROWDAGENT_TARGET_VALID ? agent.corridor.getTarget() : agent.npos);
                return true;
            }

            void Update(float dt) override
            {
                const int steps = (std::max)(static_cast<int>(std::ceil(dt / MaxCrowdStep - Rounding)), 1);
                for (int i = 0; i < steps; ++i)
                    _crowd.update(dt / static_cast<float>(steps), nullptr);
            }

        private:
            bool IsAgent(int32_t agent) const
            {
                return agent >= 0 && agent < MaxAgents && _crowd.getAgent(agent)->active;
            }

            static dtCrowdAgentParams Make(const NavigationAgentParams& params, int filter)
            {
                dtCrowdAgentParams made = {};
                made.radius = params.Radius;
                made.height = params.Height;
                made.maxSpeed = (std::max)(params.Speed, MinSpeed);
                made.maxAcceleration = params.Acceleration;
                made.collisionQueryRange = params.Avoidance ? params.Radius * 4.0f + made.maxSpeed * AvoidanceSeconds : SamePoint;
                made.pathOptimizationRange = params.Radius * OptimizeRadii;
                made.updateFlags = DT_CROWD_ANTICIPATE_TURNS | DT_CROWD_OPTIMIZE_VIS | DT_CROWD_OPTIMIZE_TOPO;
                if (params.Avoidance)
                    made.updateFlags |= DT_CROWD_OBSTACLE_AVOIDANCE;
                made.queryFilterType = static_cast<unsigned char>(filter);
                made.priority = params.Priority;
                return made;
            }

            int UseFilter(uint32_t ignoredAreas)
            {
                ignoredAreas &= AreaMask;
                int free = -1;
                for (int i = 0; i < DT_CROWD_MAX_QUERY_FILTER_TYPE; ++i)
                {
                    if (_filterUsers[i] > 0 && _filterAreas[i] == ignoredAreas)
                    {
                        ++_filterUsers[i];
                        return i;
                    }
                    if (_filterUsers[i] == 0 && free < 0)
                        free = i;
                }
                if (free < 0)
                {
                    xg::Log(MessageType::Warning, "[Navigation] Agents use more than %d sets of Allowed Areas. The others get the first set", DT_CROWD_MAX_QUERY_FILTER_TYPE);
                    free = 0;
                }
                else
                {
                    _filterAreas[free] = ignoredAreas;
                    _crowd.getEditableFilter(free)->setExcludeFlags(static_cast<unsigned short>(ignoredAreas));
                }
                ++_filterUsers[free];
                return free;
            }

            mutable dtCrowd _crowd;
            const dtNavMeshQuery* _query = nullptr;
            uint32_t _filterAreas[DT_CROWD_MAX_QUERY_FILTER_TYPE] = {};
            int _filterUsers[DT_CROWD_MAX_QUERY_FILTER_TYPE] = {};
        };

        class RecastMesh final : public NavigationMesh
        {
        public:
            ~RecastMesh() override
            {
                for (RecastCrowd* crowd : _crowds)
                    delete crowd;
            }

            bool Create(const NavigationBuildSettings& settings, int32_t tileCount)
            {
                _hop = settings.CellSize * HopCells;
                _step = settings.StepHeight + settings.CellHeight;
                dtNavMeshParams params = {};
                dtVcopy(params.orig, settings.Origin);
                params.tileWidth = static_cast<float>(settings.TileCells) * settings.CellSize;
                params.tileHeight = params.tileWidth;
                params.maxTiles = (std::max)(tileCount, 1);
                params.maxPolys = 1 << DT_POLY_BITS;
                return dtStatusSucceed(_mesh.init(&params)) && dtStatusSucceed(_query.init(&_mesh, SearchNodes));
            }

            bool AddTile(NavigationTileData* tile) override
            {
                if (!tile || !tile->Data || dtStatusFailed(_mesh.addTile(static_cast<unsigned char*>(tile->Data), tile->Size, DT_TILE_FREE_DATA, 0, nullptr)))
                    return false;
                *tile = {};
                return true;
            }

            bool RemoveTile(int32_t x, int32_t z) override
            {
                const dtTileRef tile = _mesh.getTileRefAt(x, z, 0);
                return tile != 0 && dtStatusSucceed(_mesh.removeTile(tile, nullptr, nullptr));
            }

            int32_t GetTileCount() const override
            {
                int32_t count = 0;
                for (int i = 0; i < _mesh.getMaxTiles(); ++i)
                    count += At(i) != nullptr;
                return count;
            }

            bool GetTile(int32_t index, NavigationTileView* tile) const override
            {
                const dtMeshTile* found = TileOf(index);
                if (!found || !tile)
                    return false;
                *tile = { found->header->x, found->header->y, found->data, found->dataSize, found->header->offMeshBase };
                return true;
            }

            bool GetTileMesh(int32_t index, NavigationTileMesh* tile) const override
            {
                const dtMeshTile* found = TileOf(index);
                if (!found || !tile)
                    return false;
                tile->TriangleCount = 0;
                tile->EdgeCount = 0;
                dtVcopy(tile->Min, found->header->bmin);
                dtVcopy(tile->Max, found->header->bmax);
                for (int p = 0; p < found->header->offMeshBase; ++p)
                {
                    const dtPoly& polygon = found->polys[p];
                    const dtPolyDetail& detail = found->detailMeshes[p];
                    const auto corner = [&](int vertex)
                    {
                        return vertex < polygon.vertCount ? &found->verts[polygon.verts[vertex] * 3]
                                                          : &found->detailVerts[(detail.vertBase + static_cast<unsigned int>(vertex - polygon.vertCount)) * 3];
                    };
                    for (unsigned int t = 0; t < detail.triCount; ++t)
                    {
                        const int at = tile->TriangleCount++;
                        if (at >= tile->TriangleCapacity)
                            continue;
                        const unsigned char* indices = &found->detailTris[(detail.triBase + t) * 4];
                        for (int c = 0; tile->Triangles && c < 3; ++c)
                            dtVcopy(tile->Triangles + size_t(at) * 9 + size_t(c) * 3, corner(indices[c]));
                        if (tile->Areas)
                            tile->Areas[at] = polygon.getArea();
                    }
                    for (int e = 0; e < polygon.vertCount; ++e)
                    {
                        if (!IsOutline(*found, polygon, e))
                            continue;
                        const int at = tile->EdgeCount++;
                        if (at >= tile->EdgeCapacity || !tile->Edges)
                            continue;
                        dtVcopy(tile->Edges + size_t(at) * 6, corner(e));
                        dtVcopy(tile->Edges + size_t(at) * 6 + 3, corner((e + 1) % polygon.vertCount));
                    }
                }
                return true;
            }

            void SetAreaCosts(const float* costs) override
            {
                std::copy(costs, costs + NavigationAreaCount, _costs);
                SetCosts(_filter, _costs);
                for (RecastCrowd* crowd : _crowds)
                    crowd->SetAreaCosts(_costs);
            }

            NavigationCrowd* CreateCrowd(float maxRadius) override
            {
                auto crowd = std::make_unique<RecastCrowd>();
                if (!crowd->Create(_mesh, _query, _costs, maxRadius))
                    return nullptr;
                return _crowds.emplace_back(crowd.release());
            }

            void DestroyCrowd(NavigationCrowd* crowd) override
            {
                const auto found = std::find(_crowds.begin(), _crowds.end(), crowd);
                if (found == _crowds.end())
                    return;
                delete *found;
                _crowds.erase(found);
            }

            bool Sample(const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest) override
            {
                Ignore(ignoredAreas);
                return Find(point, maxDistance, nearest) != 0;
            }

            void FindPath(const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity, NavigationPathResult* result) override
            {
                *result = {};
                Ignore(ignoredAreas);
                float start[3];
                float end[3];
                const dtPolyRef startPolygon = Find(from, maxDistance, start);
                const dtPolyRef endPolygon = startPolygon != 0 ? Find(to, maxDistance, end) : 0;
                if (endPolygon == 0)
                    return;
                _polygons.resize(SearchNodes);
                int polygonCount = 0;
                const dtStatus status = _query.findPath(startPolygon, endPolygon, start, end, &_filter, _polygons.data(), &polygonCount, SearchNodes);
                if (dtStatusFailed(status) || polygonCount == 0)
                    return;
                const bool complete = _polygons[polygonCount - 1] == endPolygon;
                if (!complete)
                {
                    float reached[3];
                    if (dtStatusFailed(_query.closestPointOnPoly(_polygons[polygonCount - 1], end, reached, nullptr)))
                        return;
                    dtVcopy(end, reached);
                }
                const int maxCorners = polygonCount + 2;
                _corners.resize(static_cast<size_t>(maxCorners) * 3);
                _cornerFlags.resize(static_cast<size_t>(maxCorners));
                int cornerCount = 0;
                if (dtStatusFailed(_query.findStraightPath(start, end, _polygons.data(), polygonCount, _corners.data(), _cornerFlags.data(), nullptr, &cornerCount, maxCorners))
                    || cornerCount == 0)
                    return;
                for (int i = 1; i < cornerCount; ++i)
                {
                    result->Length += dtVdist(&_corners[(i - 1) * 3], &_corners[i * 3]);
                    result->LinkCount += (_cornerFlags[i - 1] & DT_STRAIGHTPATH_OFFMESH_CONNECTION) != 0;
                }
                if (points && capacity > 0)
                    std::memcpy(points, _corners.data(), sizeof(float) * 3 * static_cast<size_t>((std::min)(capacity, static_cast<int32_t>(cornerCount))));
                result->PointCount = cornerCount;
                result->Cost = CostOf(start, end, polygonCount);
                result->Status = complete ? NavigationPathStatus::Complete : NavigationPathStatus::Partial;
            }

            bool Raycast(const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, NavigationHit* hit) override
            {
                *hit = {};
                Ignore(ignoredAreas);
                float start[3];
                dtPolyRef polygon = Find(from, maxDistance, start);
                if (polygon == 0)
                {
                    dtVcopy(hit->Point, from);
                    return false;
                }
                float at[3];
                dtVcopy(at, start);
                bool stopped = Walk(polygon, at, to, hit);
                for (int hops = 0; stopped && hops < MaxHops && Hop(hit->Point, to, polygon, at); ++hops)
                    stopped = Walk(polygon, at, to, hit);
                hit->Distance = dtVdist(start, hit->Point);
                if (!stopped)
                    dtVset(hit->Normal, 0.0f, 0.0f, 0.0f);
                return !stopped && dtVdist(hit->Point, to) <= maxDistance;
            }

        private:
            const dtMeshTile* At(int slot) const
            {
                const dtMeshTile* tile = _mesh.getTile(slot);
                return tile && tile->header ? tile : nullptr;
            }

            const dtMeshTile* TileOf(int32_t index) const
            {
                for (int i = 0; index >= 0 && i < _mesh.getMaxTiles(); ++i)
                    if (const dtMeshTile* tile = At(i); tile && index-- == 0)
                        return tile;
                return nullptr;
            }

            static bool IsOutline(const dtMeshTile& tile, const dtPoly& polygon, int edge)
            {
                if (polygon.neis[edge] == 0)
                    return true;
                if ((polygon.neis[edge] & DT_EXT_LINK) == 0)
                    return false;
                for (unsigned int link = polygon.firstLink; link != DT_NULL_LINK; link = tile.links[link].next)
                    if (tile.links[link].edge == edge)
                        return false;
                return true;
            }

            void Ignore(uint32_t areas)
            {
                _filter.setExcludeFlags(static_cast<unsigned short>(areas & AreaMask));
            }

            float CostOf(const float* start, const float* end, int polygonCount)
            {
                const int maxCorners = polygonCount * 2 + 2;
                std::vector<float> corners(static_cast<size_t>(maxCorners) * 3);
                std::vector<dtPolyRef> polygons(static_cast<size_t>(maxCorners));
                int count = 0;
                if (dtStatusFailed(_query.findStraightPath(start, end, _polygons.data(), polygonCount, corners.data(), nullptr, polygons.data(), &count, maxCorners,
                        DT_STRAIGHTPATH_AREA_CROSSINGS)))
                    return 0.0f;
                float cost = 0.0f;
                for (int i = 1; i < count; ++i)
                {
                    unsigned char area = 0;
                    _mesh.getPolyArea(polygons[i - 1], &area);
                    cost += dtVdist(&corners[(i - 1) * 3], &corners[i * 3]) * _costs[area % NavigationAreaCount];
                }
                return cost;
            }

            // Walks straight from start, on polygon, until an edge or to. True when it stopped before to.
            bool Walk(dtPolyRef polygon, const float* start, const float* to, NavigationHit* hit)
            {
                float t = FLT_MAX;
                _polygons.resize(SearchNodes);
                int polygonCount = 0;
                if (dtVdist2D(start, to) > SamePoint
                    && dtStatusFailed(_query.raycast(polygon, start, to, &_filter, &t, hit->Normal, _polygons.data(), &polygonCount, SearchNodes)))
                    t = 0.0f;
                const bool stopped = t <= 1.0f;
                float point[3];
                dtVcopy(point, to);
                if (stopped)
                    dtVlerp(point, start, to, t);
                const dtPolyRef last = polygonCount > 0 ? _polygons[polygonCount - 1] : polygon;
                if (dtStatusFailed(_query.closestPointOnPoly(last, point, hit->Point, nullptr)))
                    dtVcopy(hit->Point, point);
                return stopped;
            }

            // Detour's ray also stops where it passes through a corner that polygons share. When there is ground a little
            // further on the line, that was no edge: gives the point and its polygon. The gap at a real edge is a cell or more.
            bool Hop(const float* stop, const float* to, dtPolyRef& polygon, float* at) const
            {
                const float left = dtVdist2D(stop, to);
                if (left <= SamePoint)
                    return false;
                const float share = (std::min)(_hop / left, 1.0f);
                const float ahead[3] = { stop[0] + (to[0] - stop[0]) * share, stop[1], stop[2] + (to[2] - stop[2]) * share };
                float ground[3];
                const dtPolyRef next = Find(ahead, _step, ground);
                if (next == 0 || dtVdist2D(ahead, ground) > SamePoint)
                    return false;
                polygon = next;
                dtVcopy(at, ground);
                return true;
            }

            dtPolyRef Find(const float* point, float maxDistance, float* nearest) const
            {
                return FindPolygon(_query, _filter, point, maxDistance, nearest);
            }

            dtNavMesh _mesh;
            dtNavMeshQuery _query;
            dtQueryFilter _filter;
            std::vector<dtPolyRef> _polygons;
            std::vector<float> _corners;
            std::vector<unsigned char> _cornerFlags;
            std::vector<RecastCrowd*> _crowds;
            float _costs[NavigationAreaCount] = { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 };
            float _hop = 0.0f;
            float _step = 0.0f;
        };

        class RecastBackend final : public NavigationBackend
        {
        public:
            const char* GetName() const override { return "Recast"; }

            bool BuildTile(const NavigationBuildSettings* settings, const NavigationTileInput* input, NavigationTileData* tile) override
            {
                if (!settings || settings->Size < sizeof(NavigationBuildSettings) || !input || !tile)
                    return false;
                *tile = {};
                return TileBuilder(*settings, *input).Build(*tile);
            }

            void FreeTile(NavigationTileData* tile) override
            {
                if (!tile)
                    return;
                dtFree(tile->Data);
                *tile = {};
            }

            bool LoadTile(const void* bytes, int32_t size, NavigationTileData* tile) override
            {
                if (!tile || !bytes || !IsTile(static_cast<const unsigned char*>(bytes), size))
                    return false;
                void* data = dtAlloc(static_cast<size_t>(size), DT_ALLOC_PERM);
                if (!data)
                    return false;
                std::memcpy(data, bytes, static_cast<size_t>(size));
                *tile = { data, size, static_cast<const dtMeshHeader*>(data)->offMeshBase };
                return true;
            }

            NavigationMesh* CreateMesh(const NavigationBuildSettings* settings, int32_t tileCount) override
            {
                if (!settings || settings->Size < sizeof(NavigationBuildSettings))
                    return nullptr;
                auto mesh = std::make_unique<RecastMesh>();
                return mesh->Create(*settings, tileCount) ? mesh.release() : nullptr;
            }

            void DestroyMesh(NavigationMesh* mesh) override
            {
                delete mesh;
            }

        private:
            static bool IsTile(const unsigned char* bytes, int32_t size)
            {
                dtMeshHeader header;
                if (size < static_cast<int32_t>(sizeof(header)))
                    return false;
                std::memcpy(&header, bytes, sizeof(header));
                const int counts[] = { header.vertCount, header.polyCount, header.maxLinkCount, header.detailMeshCount, header.detailVertCount, header.detailTriCount, header.bvNodeCount,
                    header.offMeshConCount };
                if (header.magic != DT_NAVMESH_MAGIC || header.version != DT_NAVMESH_VERSION
                    || std::any_of(std::begin(counts), std::end(counts), [size](int count) { return count < 0 || count > size; }))
                    return false;
                const auto part = [](size_t each, int count) { return static_cast<int64_t>((each * static_cast<size_t>(count) + 3) & ~size_t(3)); };
                const int64_t needed = part(sizeof(dtMeshHeader), 1) + part(sizeof(float) * 3, header.vertCount) + part(sizeof(dtPoly), header.polyCount)
                    + part(sizeof(dtLink), header.maxLinkCount) + part(sizeof(dtPolyDetail), header.detailMeshCount) + part(sizeof(float) * 3, header.detailVertCount)
                    + part(4, header.detailTriCount) + part(sizeof(dtBVNode), header.bvNodeCount) + part(sizeof(dtOffMeshConnection), header.offMeshConCount);
                return needed == size && header.offMeshBase >= 0 && header.offMeshBase <= header.polyCount;
            }
        };
    }
}

XG_MODULE_EXPORT void XG_NavigationSetLogger(xg::Logger* logger)
{
    xg::SetLogger(logger);
    xg::SetLogModule("root");
}

XG_MODULE_EXPORT xg::NavigationBackend* XG_CreateNavigationBackend()
{
    return new xg::RecastBackend();
}

XG_MODULE_EXPORT void XG_DestroyNavigationBackend(xg::NavigationBackend* backend)
{
    delete backend;
}
