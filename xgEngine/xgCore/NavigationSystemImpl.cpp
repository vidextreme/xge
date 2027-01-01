// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "NavigationSystemImpl.h"
#include <algorithm>
#include <cmath>
#include <cstring>
#include "ArchetypeBodies.h"
#include "NavigationSpace.h"
#include "xgComponentData.h"
#include "xgLog.h"
#include "xgPhysics.h"
#include "xgSceneGraph.h"
#include "xgScriptEngine.h"
#include "xgTransforms.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t DefaultTileCells = 128;
        constexpr uint32_t MinTileCells = 16;
        constexpr uint32_t MaxTileCells = 1024;
        constexpr float MinCell = 0.001f;
        constexpr float MaxSlopeLimit = 89.0f;
        constexpr uint64_t SurfaceLayoutHash = 0x6e617653757266ull;
        constexpr uint64_t AgentLayoutHash = 0x6e61764167656eull;
        constexpr uint64_t LinkLayoutHash = 0x6e61764c696e6bull;
        constexpr uint64_t ObstacleLayoutHash = 0x6e61764f627374ull;
        constexpr uint64_t AreaLayoutHash = 0x6e617641726561ull;
        constexpr float Pi = 3.14159265359f;
        constexpr int RoundSides = 24;
        constexpr int RoundRings = 6;

        struct ShapeMesh
        {
            std::vector<float> Points;
            std::vector<uint32_t> Indices;

            uint32_t Add(float x, float y, float z)
            {
                Points.insert(Points.end(), { x, y, z });
                return static_cast<uint32_t>(Points.size() / 3 - 1);
            }
        };

        ShapeMesh BoxMesh(const float* half)
        {
            ShapeMesh mesh;
            for (int i = 0; i < 8; ++i)
                mesh.Add((i & 1) ? half[0] : -half[0], (i & 2) ? half[1] : -half[1], (i & 4) ? half[2] : -half[2]);
            mesh.Indices = { 0, 1, 3, 0, 3, 2, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 3, 7, 1, 7, 5 };
            return mesh;
        }

        // Rings of points around Y, bottom to top, closed at both ends. Each ring is a radius and a height.
        ShapeMesh RoundMesh(const std::vector<std::pair<float, float>>& rings, float bottom, float top)
        {
            ShapeMesh mesh;
            const uint32_t low = mesh.Add(0.0f, bottom, 0.0f);
            const uint32_t high = mesh.Add(0.0f, top, 0.0f);
            for (const auto& [radius, height] : rings)
                for (int side = 0; side < RoundSides; ++side)
                {
                    const float angle = 2.0f * Pi * static_cast<float>(side) / RoundSides;
                    mesh.Add(std::cos(angle) * radius, height, std::sin(angle) * radius);
                }
            const auto at = [](size_t ring, int side) { return static_cast<uint32_t>(2 + ring * RoundSides + static_cast<size_t>(side % RoundSides)); };
            for (int side = 0; side < RoundSides; ++side)
            {
                mesh.Indices.insert(mesh.Indices.end(), { low, at(0, side), at(0, side + 1) });
                mesh.Indices.insert(mesh.Indices.end(), { high, at(rings.size() - 1, side), at(rings.size() - 1, side + 1) });
                for (size_t ring = 0; ring + 1 < rings.size(); ++ring)
                    mesh.Indices.insert(mesh.Indices.end(), { at(ring, side), at(ring + 1, side), at(ring + 1, side + 1), at(ring, side), at(ring + 1, side + 1), at(ring, side + 1) });
            }
            return mesh;
        }

        // A sphere pulled apart by halfHeight each way.
        ShapeMesh CapsuleMesh(float radius, float halfHeight)
        {
            std::vector<std::pair<float, float>> rings;
            for (int half = -1; half <= 1; half += 2)
                for (int i = 0; i < RoundRings; ++i)
                {
                    const int step = half < 0 ? RoundRings - 1 - i : i;
                    const float angle = Pi * 0.5f * static_cast<float>(step) / RoundRings;
                    rings.emplace_back(std::cos(angle) * radius, static_cast<float>(half) * (halfHeight + std::sin(angle) * radius));
                }
            return RoundMesh(rings, -halfHeight - radius, halfHeight + radius);
        }

        class GeometryWriter
        {
        public:
            GeometryWriter(NavigationPlane plane, NavigationGeometry& geometry)
                : _plane(plane)
                , _geometry(geometry)
            {}

            bool Add(const PhysicsShapeDesc& shape, const CollisionInfo* collision, const TransformData& world)
            {
                switch (shape.Shape)
                {
                case PhysicsShapeType::Box:
                    return AddSolid(BoxMesh(shape.HalfExtents), shape, world);
                case PhysicsShapeType::Sphere:
                    return AddSolid(CapsuleMesh(shape.Radius, 0.0f), shape, world);
                case PhysicsShapeType::Capsule:
                    return AddSolid(CapsuleMesh(shape.Radius, shape.HalfHeight), shape, world);
                case PhysicsShapeType::Cylinder:
                    return AddSolid(RoundMesh({ { shape.Radius, -shape.HalfHeight }, { shape.Radius, shape.HalfHeight } }, -shape.HalfHeight, shape.HalfHeight), shape, world);
                case PhysicsShapeType::ConvexHull:
                    return collision && AddTriangles(shape.Points, shape.PointCount, collision->HullTriangles, collision->HullTriangleCount, shape.Scale, true, shape, world);
                case PhysicsShapeType::Mesh:
                    return AddTriangles(shape.Points, shape.PointCount, shape.Indices, shape.TriangleCount, shape.Scale, false, shape, world);
                }
                return false;
            }

        private:
            bool AddSolid(const ShapeMesh& mesh, const PhysicsShapeDesc& shape, const TransformData& world)
            {
                const float scale[3] = { 1.0f, 1.0f, 1.0f };
                return AddTriangles(mesh.Points.data(), static_cast<uint32_t>(mesh.Points.size() / 3), mesh.Indices.data(), static_cast<uint32_t>(mesh.Indices.size() / 3), scale, true, shape,
                    world);
            }

            bool AddTriangles(const float* points, uint32_t pointCount, const uint32_t* indices, uint32_t triangleCount, const float* scale, bool solid, const PhysicsShapeDesc& shape,
                const TransformData& world)
            {
                if (!points || !indices || pointCount == 0 || triangleCount == 0)
                    return false;
                std::vector<float>& vertices = _geometry.Vertices;
                const size_t firstValue = vertices.size();
                const auto firstVertex = static_cast<uint32_t>(firstValue / 3);
                vertices.reserve(firstValue + size_t(pointCount) * 3);
                double center[3] = {};
                for (uint32_t i = 0; i < pointCount; ++i)
                {
                    float point[3] = { points[i * 3] * scale[0], points[i * 3 + 1] * scale[1], points[i * 3 + 2] * scale[2] };
                    Turn(shape.Rotation, point, point);
                    for (int c = 0; c < 3; ++c)
                        point[c] += shape.Position[c];
                    Turn(world.Rotation, point, point);
                    for (int c = 0; c < 3; ++c)
                        point[c] += world.Position[c];
                    ToNavigation(_plane, point, point);
                    if (!AreFinite(point, 3))
                    {
                        vertices.resize(firstValue);
                        return false;
                    }
                    for (int c = 0; c < 3; ++c)
                        center[c] += static_cast<double>(point[c]) / pointCount;
                    vertices.insert(vertices.end(), point, point + 3);
                }

                const bool mirrored = scale[0] * scale[1] * scale[2] < 0.0f;
                std::vector<uint32_t>& target = solid ? _geometry.SolidIndices : _geometry.LooseIndices;
                const size_t firstIndex = target.size();
                target.reserve(firstIndex + size_t(triangleCount) * 3);
                for (uint32_t t = 0; t < triangleCount; ++t)
                {
                    const uint32_t* index = indices + size_t(t) * 3;
                    if (index[0] >= pointCount || index[1] >= pointCount || index[2] >= pointCount)
                        continue;
                    const uint32_t a = firstVertex + index[0], b = firstVertex + index[1], c = firstVertex + index[2];
                    const bool flip = solid ? FacesTo(a, b, c, center) : mirrored;
                    target.insert(target.end(), { a, flip ? c : b, flip ? b : c });
                }
                const auto added = static_cast<uint32_t>((target.size() - firstIndex) / 3);
                if (solid && added > 0)
                    _geometry.Solids.push_back({ static_cast<uint32_t>(firstIndex / 3), added });
                return added > 0;
            }

            bool FacesTo(uint32_t a, uint32_t b, uint32_t c, const double* center) const
            {
                const float* pa = &_geometry.Vertices[size_t(a) * 3];
                const float* pb = &_geometry.Vertices[size_t(b) * 3];
                const float* pc = &_geometry.Vertices[size_t(c) * 3];
                const double u[3] = { double(pb[0]) - pa[0], double(pb[1]) - pa[1], double(pb[2]) - pa[2] };
                const double v[3] = { double(pc[0]) - pa[0], double(pc[1]) - pa[1], double(pc[2]) - pa[2] };
                const double normal[3] = { u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0] };
                return normal[0] * (center[0] - pa[0]) + normal[1] * (center[1] - pa[1]) + normal[2] * (center[2] - pa[2]) > 0.0;
            }

            NavigationPlane _plane;
            NavigationGeometry& _geometry;
        };
    }

    NavigationSystemImpl::NavigationSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, PhysicsSystem* physics, JobSystem* jobs, uint32_t ownerModuleId)
        : _registry(registry)
        , _transforms(transforms)
        , _physics(physics)
        , _jobs(jobs)
        , _ownerModuleId(ownerModuleId)
    {
        if (!_registry)
            return;
        const auto add = [&](const char* key, uint32_t size, uint32_t align, uint64_t layout)
        {
            const DataTypeDesc desc = { key, size, align, layout, DataTypeFlags::None };
            return _registry->RegisterType(ownerModuleId, &desc);
        };
        _surfaceType = add(NavSurfaceDataKey, sizeof(NavSurfaceData), alignof(NavSurfaceData), SurfaceLayoutHash);
        _agentType = add(NavAgentDataKey, sizeof(NavAgentData), alignof(NavAgentData), AgentLayoutHash);
        _linkType = add(NavLinkDataKey, sizeof(NavLinkData), alignof(NavLinkData), LinkLayoutHash);
        _obstacleType = add(NavObstacleDataKey, sizeof(NavObstacleData), alignof(NavObstacleData), ObstacleLayoutHash);
        _areaType = add(NavAreaDataKey, sizeof(NavAreaData), alignof(NavAreaData), AreaLayoutHash);
    }

    NavigationSystemImpl::~NavigationSystemImpl()
    {
        UnloadBackend();
    }

    void NavigationSystemImpl::Shutdown()
    {
        SetResources(nullptr, 0);
        UnloadBackend();
        _surfaces.clear();
        _agents.clear();
        _navmeshes.clear();
        _registry = nullptr;
        _transforms = nullptr;
        _physics = nullptr;
        _jobs = nullptr;
    }

    bool NavigationSystemImpl::SetBackendModule(const char* path)
    {
        UnloadBackend();
        if (!path || !*path)
            return true;

        _module = LoadModule(path);
        if (!_module)
        {
            xg::Log(MessageType::Error, "[Navigation] Can't load the navigation module %s", path);
            return false;
        }
        if (const auto setLogger = reinterpret_cast<XG_NavigationSetLoggerFunc>(GetSymbol(_module, "XG_NavigationSetLogger")))
            setLogger(xg::GetLogger());
        const auto create = reinterpret_cast<XG_CreateNavigationBackendFunc>(GetSymbol(_module, "XG_CreateNavigationBackend"));
        _destroy = reinterpret_cast<XG_DestroyNavigationBackendFunc>(GetSymbol(_module, "XG_DestroyNavigationBackend"));
        if (!create || !_destroy)
        {
            xg::Log(MessageType::Error, "[Navigation] %s has no XG_CreateNavigationBackend/XG_DestroyNavigationBackend export", path);
            UnloadBackend();
            return false;
        }
        _backend = create();
        if (!_backend)
        {
            xg::Log(MessageType::Error, "[Navigation] %s failed to create its backend", path);
            UnloadBackend();
            return false;
        }
        _backendName = _backend->GetName() ? _backend->GetName() : path;
        xg::Log(MessageType::Info, "[Navigation] Backend %s", _backendName.c_str());
        return true;
    }

    void NavigationSystemImpl::UnloadBackend()
    {
        for (auto& [id, navmesh] : _navmeshes)
            Clear(navmesh);
        for (auto& [actor, agent] : _agents)
            agent.Index = -1;
        for (auto& [actor, surface] : _surfaces)
            DropSurface(surface);
        _surfaces.clear();
        if (_backend && _destroy)
            _destroy(_backend);
        _backend = nullptr;
        _destroy = nullptr;
        _backendName.clear();
        if (_module)
            UnloadModule(_module);
        _module = nullptr;
    }

    void NavigationSystemImpl::Clear(Navmesh& navmesh)
    {
        navmesh.Bake.reset();
        navmesh.Patch.reset();
        navmesh.Dirty.clear();
        navmesh.Originals.clear();
        navmesh.Obstacles.clear();
        navmesh.Geometry.reset();
        DropCrowd(navmesh);
        if (navmesh.Mesh)
            _backend->DestroyMesh(navmesh.Mesh);
        navmesh.Mesh = nullptr;
        ++navmesh.Version;
        navmesh.Info = {};
        navmesh.Before = NavmeshState::Empty;
    }

    NavigationSystemImpl::Navmesh* NavigationSystemImpl::Find(uint32_t navmesh)
    {
        const auto found = _navmeshes.find(navmesh);
        return found == _navmeshes.end() ? nullptr : &found->second;
    }

    const NavigationSystemImpl::Navmesh* NavigationSystemImpl::Find(uint32_t navmesh) const
    {
        const auto found = _navmeshes.find(navmesh);
        return found == _navmeshes.end() ? nullptr : &found->second;
    }

    uint32_t NavigationSystemImpl::CreateNavmesh(const NavmeshDesc* desc)
    {
        if (!desc || desc->Size < sizeof(NavmeshDesc) || desc->Plane > NavigationPlane::XY || !AreFinite(&desc->AgentRadius, 6) || !AreFinite(desc->BoundsMin, 3)
            || !AreFinite(desc->BoundsMax, 3) || desc->AgentRadius <= 0.0f || desc->AgentHeight <= 0.0f || desc->StepHeight < 0.0f || desc->MaxSlope < 0.0f || desc->CellSize < 0.0f
            || desc->CellHeight < 0.0f)
            return 0;
        const uint32_t id = _nextNavmesh++;
        Navmesh& navmesh = _navmeshes[id];
        navmesh.Desc = *desc;
        NavmeshDesc& used = navmesh.Desc;
        used.MaxSlope = (std::min)(used.MaxSlope, MaxSlopeLimit);
        used.TileCells = std::clamp(used.TileCells == 0 ? DefaultTileCells : used.TileCells, MinTileCells, MaxTileCells);
        used.CellSize = (std::max)(used.CellSize > 0.0f ? used.CellSize : used.AgentRadius / 3.0f, MinCell);
        used.CellHeight = (std::max)(used.CellHeight > 0.0f ? used.CellHeight : used.CellSize * 0.5f, MinCell);
        return id;
    }

    void NavigationSystemImpl::DestroyNavmesh(uint32_t navmesh)
    {
        Navmesh* found = Find(navmesh);
        if (!found)
            return;
        Clear(*found);
        _navmeshes.erase(navmesh);
    }

    bool NavigationSystemImpl::GetInfo(uint32_t navmesh, NavmeshInfo* info) const
    {
        const auto found = _navmeshes.find(navmesh);
        if (!info || found == _navmeshes.end())
            return false;
        *info = found->second.Info;
        if (const NavigationBake* bake = found->second.Bake.get())
        {
            info->TilesDone = bake->GetTilesDone();
            info->TilesTotal = bake->GetTilesTotal();
            info->FailedTiles = bake->GetFailedTiles();
        }
        return true;
    }

    const void* NavigationSystemImpl::Active(DataTypeID type, const ActorID** owners, uint32_t* count) const
    {
        uint32_t all = 0;
        *count = 0;
        return _registry && type != 0 ? _registry->PeekDense(type, owners, &all, count) : nullptr;
    }

    TransformData NavigationSystemImpl::WorldOf(ActorID actor) const
    {
        TransformData world = IdentityTransformData();
        if (!_transforms || !_transforms->Has(actor) || !_transforms->GetWorld(actor, &world))
            world = IdentityTransformData();
        return world;
    }

    void NavigationSystemImpl::VisitColliders(uint32_t layerMask, NodeTraits ignoredTraits, const ColliderVisitor& visit) const
    {
        if (!_registry)
            return;
        const SceneGraph* graph = _engine ? _engine->GetSubsystem<SceneGraph>(_ownerModuleId) : nullptr;
        const NodeTraits ignored = WithTraits(ignoredTraits, NodeTraits::IgnoreNavigation, true);
        const DataTypeID shapeType = _registry->FindType(ColliderShapeDataKey);
        const DataTypeID meshType = _registry->FindType(ColliderMeshDataKey);
        const DataTypeID bodyType = _registry->FindType(RigidBodyDataKey);
        const ActorID* bodyOwners = nullptr;
        uint32_t bodyCount = 0;
        const auto* bodies = static_cast<const RigidBodyData*>(Active(bodyType, &bodyOwners, &bodyCount));
        const auto wanted = [&](ActorID actor, ColliderFlags flags)
        {
            if ((static_cast<uint32_t>(flags) & static_cast<uint32_t>(ColliderFlags::Trigger)) != 0)
                return false;
            if (graph && layerMask != 0 && (layerMask & (1u << (graph->GetLayer(actor) % PhysicsLayerCount))) == 0)
                return false;
            if (graph && HasAny(graph->GetTraits(actor), ignored))
                return false;
            const int32_t slot = bodies ? _registry->GetSlot(bodyType, actor) : -1;
            if (slot < 0)
                return true;
            const RigidBodyData& body = bodies[slot];
            return body.MotionType == PhysicsMotionType::Static && (static_cast<uint32_t>(body.Flags) & static_cast<uint32_t>(RigidBodyFlags::Disabled)) == 0;
        };

        const ActorID* shapeOwners = nullptr;
        uint32_t shapeCount = 0;
        const auto* shapes = static_cast<const ColliderShapeData*>(Active(shapeType, &shapeOwners, &shapeCount));
        for (uint32_t i = 0; shapes && i < shapeCount; ++i)
            if (wanted(shapeOwners[i], shapes[i].Flags))
                visit(shapeOwners[i], &shapes[i], static_cast<const ColliderMeshData*>(nullptr));

        const ActorID* meshOwners = nullptr;
        uint32_t meshCount = 0;
        const auto* meshes = static_cast<const ColliderMeshData*>(Active(meshType, &meshOwners, &meshCount));
        for (uint32_t i = 0; meshes && i < meshCount; ++i)
        {
            const int32_t slot = shapes ? _registry->GetSlot(shapeType, meshOwners[i]) : -1;
            if (!IsZero(meshes[i].Mesh) && wanted(meshOwners[i], slot >= 0 ? shapes[slot].Flags : meshes[i].Flags))
                visit(meshOwners[i], static_cast<const ColliderShapeData*>(nullptr), &meshes[i]);
        }
    }

    NavigationGeometry NavigationSystemImpl::Collect(const NavmeshDesc& desc, int32_t& colliders, int32_t& missing) const
    {
        NavigationGeometry geometry;
        colliders = 0;
        missing = 0;
        GeometryWriter writer(desc.Plane, geometry);
        VisitColliders(desc.LayerMask, desc.IgnoredTraits, [&](ActorID actor, const ColliderShapeData* primitive, const ColliderMeshData* mesh)
        {
            const TransformData world = WorldOf(actor);
            PhysicsShapeDesc shape;
            if (primitive)
            {
                if (FillPrimitiveShape(*primitive, {}, world.Scale, shape) && writer.Add(shape, nullptr, world))
                    ++colliders;
                return;
            }
            CollisionInfo collision = {};
            if (!_physics || !_physics->GetCollision(&mesh->Mesh, &mesh->MeshItem, &collision))
                ++missing;
            else if (FillMeshShape(*mesh, {}, &collision, false, world.Scale, shape) && writer.Add(shape, &collision, world))
                ++colliders;
        });
        return geometry;
    }

    void NavigationSystemImpl::MakeSettings(const NavmeshDesc& desc, NavigationBuildSettings& settings, bool& bounded) const
    {
        settings = {};
        settings.Size = sizeof(NavigationBuildSettings);
        settings.TileCells = desc.TileCells;
        settings.CellSize = desc.CellSize;
        settings.CellHeight = desc.CellHeight;
        settings.AgentRadius = desc.AgentRadius;
        settings.AgentHeight = desc.AgentHeight;
        settings.StepHeight = desc.StepHeight;
        settings.MaxSlope = desc.MaxSlope;
        bounded = true;
        float low[3];
        float high[3];
        ToNavigation(desc.Plane, desc.BoundsMin, low);
        ToNavigation(desc.Plane, desc.BoundsMax, high);
        for (int axis = 0; axis < 3; ++axis)
        {
            bounded = bounded && desc.BoundsMax[axis] > desc.BoundsMin[axis];
            settings.BoundsMin[axis] = (std::min)(low[axis], high[axis]);
            settings.BoundsMax[axis] = (std::max)(low[axis], high[axis]);
        }
    }

    bool NavigationSystemImpl::Bake(uint32_t id)
    {
        Navmesh* navmesh = Find(id);
        if (!navmesh || !_backend)
            return false;
        CancelBake(id);

        const NavmeshDesc& desc = navmesh->Desc;
        NavigationBuildSettings settings;
        bool bounded = false;
        MakeSettings(desc, settings, bounded);
        NavmeshInfo& info = navmesh->Info;
        auto geometry = std::make_shared<NavigationGeometry>(Collect(desc, info.ColliderCount, info.MissingCollisions));
        if (info.MissingCollisions > 0)
            xg::Log(MessageType::Warning, "[Navigation] %d Collider Meshes are left out of the navmesh: their collision isn't loaded", info.MissingCollisions);
        navmesh->Before = info.State;
        info.State = NavmeshState::Baking;
        navmesh->Bake = std::make_unique<NavigationBake>(_backend, _jobs, _ownerModuleId, settings, bounded, std::move(geometry), CollectMarks(desc));
        navmesh->Bake->Start();
        return true;
    }

    void NavigationSystemImpl::Finish(Navmesh& navmesh)
    {
        NavigationBake& bake = *navmesh.Bake;
        bake.Wait();
        NavmeshInfo& info = navmesh.Info;
        info.TilesDone = bake.GetTilesDone();
        info.TilesTotal = bake.GetTilesTotal();
        info.FailedTiles = bake.GetFailedTiles();
        info.BakeMs = bake.GetMs();
        NavigationMesh* mesh = bake.TakeMesh();
        info.State = mesh ? NavmeshState::Ready : NavmeshState::Failed;
        if (mesh)
        {
            const NavmeshInfo baked = info;
            std::unique_ptr<NavigationBake> done = std::move(navmesh.Bake);
            Clear(navmesh);
            navmesh.Bake = std::move(done);
            info = baked;
            navmesh.Mesh = mesh;
            navmesh.Settings = bake.GetSettings();
            navmesh.Capacity = bake.GetCapacity();
            mesh->SetAreaCosts(_settings.AreaCosts);
            info.TileCount = bake.GetTileCount();
            info.PolygonCount = bake.GetPolygonCount();
        }
        if (info.FailedTiles > 0)
            xg::Log(MessageType::Warning, "[Navigation] %d of %d tiles couldn't be built and are holes in the navmesh", info.FailedTiles, info.TilesTotal);
        navmesh.Bake.reset();
    }

    void NavigationSystemImpl::Update(float dt)
    {
        if (_stopped)
            dt = 0.0f;
        _stopped = false;
        for (auto& [id, navmesh] : _navmeshes)
            if (navmesh.Bake && navmesh.Bake->IsFinished())
                Finish(navmesh);
        if (!_backend)
            return;
        SyncSurfaces();
        if (dt > 0.0f)
        {
            _playing = true;
            SyncObstacles();
        }
        if (_playing)
            UpdatePatches();
        if (dt > 0.0f)
            UpdateAgents(dt);
    }

    bool NavigationSystemImpl::WaitBake(uint32_t id)
    {
        Navmesh* navmesh = Find(id);
        if (!navmesh || !navmesh->Bake)
            return false;
        Finish(*navmesh);
        return navmesh->Info.State == NavmeshState::Ready;
    }

    void NavigationSystemImpl::CancelBake(uint32_t id)
    {
        Navmesh* navmesh = Find(id);
        if (!navmesh || !navmesh->Bake)
            return;
        navmesh->Bake.reset();
        navmesh->Info.State = navmesh->Before;
    }

    bool NavigationSystemImpl::Sample(uint32_t id, const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest)
    {
        Navmesh* navmesh = Find(id);
        if (!navmesh || !navmesh->Mesh || !point || !nearest || !AreFinite(point, 3))
            return false;
        float local[3];
        float found[3];
        ToNavigation(navmesh->Desc.Plane, point, local);
        if (!navmesh->Mesh->Sample(local, maxDistance, ignoredAreas, found))
            return false;
        ToWorld(navmesh->Desc.Plane, found, nearest);
        return true;
    }

    NavigationPathStatus NavigationSystemImpl::FindPath(uint32_t id, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity, NavigationPathResult* result)
    {
        NavigationPathResult found = {};
        Navmesh* navmesh = Find(id);
        if (navmesh && navmesh->Mesh && from && to && AreFinite(from, 3) && AreFinite(to, 3))
        {
            float start[3];
            float end[3];
            ToNavigation(navmesh->Desc.Plane, from, start);
            ToNavigation(navmesh->Desc.Plane, to, end);
            const int32_t room = points ? (std::max)(capacity, 0) : 0;
            navmesh->Mesh->FindPath(start, end, maxDistance, ignoredAreas, points, room, &found);
            for (int32_t i = 0; i < (std::min)(room, found.PointCount); ++i)
                ToWorld(navmesh->Desc.Plane, points + i * 3, points + i * 3);
        }
        if (result)
            *result = found;
        return found.Status;
    }

    bool NavigationSystemImpl::Raycast(uint32_t id, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, NavigationHit* hit)
    {
        NavigationHit found = {};
        Navmesh* navmesh = Find(id);
        bool clear = false;
        if (navmesh && navmesh->Mesh && from && to && AreFinite(from, 3) && AreFinite(to, 3))
        {
            float start[3];
            float end[3];
            ToNavigation(navmesh->Desc.Plane, from, start);
            ToNavigation(navmesh->Desc.Plane, to, end);
            clear = navmesh->Mesh->Raycast(start, end, maxDistance, ignoredAreas, &found);
            ToWorld(navmesh->Desc.Plane, found.Point, found.Point);
            ToWorld(navmesh->Desc.Plane, found.Normal, found.Normal);
        }
        if (hit)
            *hit = found;
        return clear;
    }
}
