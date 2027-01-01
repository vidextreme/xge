// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The part of the navigation system that follows the scene: Nav Surfaces and their assets, areas, links, obstacles, agents.
#include "pch.h"
#include "NavigationSystemImpl.h"
#include <cfloat>
#include <cstring>
#include "NavigationSpace.h"
#include "xgLog.h"
#include "xgPhysics.h"

namespace xg
{
    namespace
    {
        constexpr float Pi = 3.14159265359f;
        constexpr int CylinderSides = 16;
        constexpr float RetrySeconds = 0.5f;
        constexpr float MovedDistance = 1.0e-3f;
        constexpr float StillSpeed = 1.0e-3f;
        constexpr float TurningSpeed = 0.05f;
        // How far a target may be from the navmesh, in agent heights.
        constexpr float TargetReach = 2.0f;

        // An order-free hash: each thing is mixed on its own, then added. Numbers are rounded, so a value that was saved and
        // read again is the same.
        class Hash
        {
        public:
            void Add(uint64_t value)
            {
                _value ^= value + 0x9e3779b97f4a7c15ull + (_value << 12) + (_value >> 4);
                _value *= 0xff51afd7ed558ccdull;
                _value ^= _value >> 33;
            }

            void Add(float value)
            {
                Add(static_cast<uint64_t>(std::llround(static_cast<double>(value) * 2000.0)));
            }

            void Add(const float* values, int count)
            {
                for (int i = 0; i < count; ++i)
                    Add(values[i]);
            }

            void Add(const TransformData& world)
            {
                Add(world.Position, 3);
                const float sign = world.Rotation[3] < 0.0f ? -1.0f : 1.0f;
                for (float part : world.Rotation)
                    Add(part * sign);
                Add(world.Scale, 3);
            }

            void Add(const ResourceGUID& guid)
            {
                Add(guid.Hi);
                Add(guid.Lo);
            }

            uint64_t Value() const { return _value; }

        private:
            uint64_t _value = 0xcbf29ce484222325ull;
        };

        float Cross(const float* o, const float* a, const float* b)
        {
            return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }

        // The outline around points (x, z each), into volume.
        void SetOutline(std::vector<std::pair<float, float>> points, NavigationVolume& volume)
        {
            std::sort(points.begin(), points.end());
            std::vector<std::pair<float, float>> outline;
            for (int side = 0; side < 2; ++side)
            {
                const size_t first = outline.size();
                for (const auto& point : points)
                {
                    while (outline.size() >= first + 2 && Cross(&outline[outline.size() - 2].first, &outline.back().first, &point.first) <= 0.0f)
                        outline.pop_back();
                    outline.push_back(point);
                }
                outline.pop_back();
                std::reverse(points.begin(), points.end());
            }
            volume.PointCount = static_cast<uint32_t>((std::min)(outline.size(), size_t(MaxNavigationVolumePoints)));
            for (uint32_t i = 0; i < volume.PointCount; ++i)
            {
                volume.Points[i * 2] = outline[i].first;
                volume.Points[i * 2 + 1] = outline[i].second;
            }
        }

        // The column over local points of an actor.
        NavigationVolume MakeVolume(NavigationPlane plane, const std::vector<float>& local, const TransformData& world, uint32_t area)
        {
            NavigationVolume volume = {};
            volume.Area = area;
            volume.Bottom = FLT_MAX;
            volume.Top = -FLT_MAX;
            std::vector<std::pair<float, float>> seen;
            for (size_t i = 0; i + 2 < local.size(); i += 3)
            {
                float point[3] = { local[i] * world.Scale[0], local[i + 1] * world.Scale[1], local[i + 2] * world.Scale[2] };
                Turn(world.Rotation, point, point);
                for (int axis = 0; axis < 3; ++axis)
                    point[axis] += world.Position[axis];
                ToNavigation(plane, point, point);
                seen.emplace_back(point[0], point[2]);
                volume.Bottom = (std::min)(volume.Bottom, point[1]);
                volume.Top = (std::max)(volume.Top, point[1]);
            }
            SetOutline(std::move(seen), volume);
            return volume;
        }

        std::vector<float> BoxPoints(const float* size)
        {
            std::vector<float> points;
            for (int i = 0; i < 8; ++i)
                points.insert(points.end(), { (i & 1 ? 0.5f : -0.5f) * size[0], (i & 2 ? 0.5f : -0.5f) * size[1], (i & 4 ? 0.5f : -0.5f) * size[2] });
            return points;
        }

        std::vector<float> CylinderPoints(NavigationPlane plane, float radius, float height)
        {
            std::vector<float> points;
            for (int i = 0; i < CylinderSides * 2; ++i)
            {
                const float angle = 2.0f * Pi * static_cast<float>(i % CylinderSides) / CylinderSides;
                const float up = (i < CylinderSides ? -0.5f : 0.5f) * height;
                float point[3] = { std::cos(angle) * radius, up, std::sin(angle) * radius };
                ToWorld(plane, point, point);
                points.insert(points.end(), point, point + 3);
            }
            return points;
        }

        bool SameVolume(const NavigationVolume& a, const NavigationVolume& b, float slack)
        {
            if (a.PointCount != b.PointCount || std::fabs(a.Bottom - b.Bottom) > slack || std::fabs(a.Top - b.Top) > slack)
                return false;
            for (uint32_t i = 0; i < a.PointCount * 2; ++i)
                if (std::fabs(a.Points[i] - b.Points[i]) > slack)
                    return false;
            return true;
        }

        void BoundsOf(const NavigationVolume& volume, float* low, float* high)
        {
            low[0] = low[2] = FLT_MAX;
            high[0] = high[2] = -FLT_MAX;
            low[1] = volume.Bottom;
            high[1] = volume.Top;
            for (uint32_t i = 0; i < volume.PointCount * 2; ++i)
            {
                const uint32_t axis = (i % 2) * 2;
                low[axis] = (std::min)(low[axis], volume.Points[i]);
                high[axis] = (std::max)(high[axis], volume.Points[i]);
            }
        }

        float Distance(const float* a, const float* b)
        {
            const float x = a[0] - b[0], y = a[1] - b[1], z = a[2] - b[2];
            return std::sqrt(x * x + y * y + z * z);
        }

        float FlatDistance(const float* a, const float* b)
        {
            return std::hypot(a[0] - b[0], a[2] - b[2]);
        }

        void Multiply(const float* a, const float* b, float* out)
        {
            const float x = a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1];
            const float y = a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0];
            const float z = a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3];
            const float w = a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2];
            out[0] = x;
            out[1] = y;
            out[2] = z;
            out[3] = w;
        }

        // Turns towards velocity (world) by up to most radians, around the plane's up axis. Forward is +Z on XZ and +Y on XY.
        void Face(NavigationPlane plane, const float* velocity, float most, float* rotation)
        {
            const bool flat = plane == NavigationPlane::XY;
            const float ahead[3] = { 0.0f, flat ? 1.0f : 0.0f, flat ? 0.0f : 1.0f };
            float now[3];
            Turn(rotation, ahead, now);
            const float from = flat ? std::atan2(-now[0], now[1]) : std::atan2(now[0], now[2]);
            const float to = flat ? std::atan2(-velocity[0], velocity[1]) : std::atan2(velocity[0], velocity[2]);
            const float turn = (std::clamp)(std::remainder(to - from, 2.0f * Pi), -most, most);
            float delta[4] = { 0.0f, 0.0f, 0.0f, std::cos(turn * 0.5f) };
            delta[flat ? 2 : 1] = std::sin(turn * 0.5f);
            Multiply(delta, rotation, rotation);
            const float length = std::sqrt(rotation[0] * rotation[0] + rotation[1] * rotation[1] + rotation[2] * rotation[2] + rotation[3] * rotation[3]);
            for (int i = 0; i < 4 && length > 0.0f; ++i)
                rotation[i] /= length;
        }
    }

    // Settings

    void NavigationSystemImpl::SetSettings(const NavigationSettings* settings)
    {
        if (!settings)
            return;
        _settings = *settings;
        _settings.AgentTypeCount = (std::min)(_settings.AgentTypeCount, MaxNavigationAgentTypes);
        for (float& cost : _settings.AreaCosts)
            cost = std::isfinite(cost) ? (std::max)(cost, 1.0f) : 1.0f;
        for (auto& [id, navmesh] : _navmeshes)
            if (navmesh.Mesh)
                navmesh.Mesh->SetAreaCosts(_settings.AreaCosts);
    }

    void NavigationSystemImpl::GetSettings(NavigationSettings* settings) const
    {
        if (settings)
            *settings = _settings;
    }

    const NavigationAgentType* NavigationSystemImpl::FindAgentType(uint32_t id) const
    {
        for (uint32_t i = 0; i < _settings.AgentTypeCount; ++i)
            if (_settings.AgentTypes[i].ID == id)
                return &_settings.AgentTypes[i];
        return nullptr;
    }

    // Drawing

    bool NavigationSystemImpl::GetTile(uint32_t id, int32_t index, NavigationTileMesh* tile)
    {
        Navmesh* navmesh = Find(id);
        if (!navmesh || !navmesh->Mesh || !tile || !navmesh->Mesh->GetTileMesh(index, tile))
            return false;
        const NavigationPlane plane = navmesh->Desc.Plane;
        for (int32_t i = 0; tile->Triangles && i < (std::min)(tile->TriangleCount, tile->TriangleCapacity) * 3; ++i)
            ToWorld(plane, tile->Triangles + i * 3, tile->Triangles + i * 3);
        for (int32_t i = 0; tile->Edges && i < (std::min)(tile->EdgeCount, tile->EdgeCapacity) * 2; ++i)
            ToWorld(plane, tile->Edges + i * 3, tile->Edges + i * 3);
        float low[3];
        float high[3];
        ToWorld(plane, tile->Min, low);
        ToWorld(plane, tile->Max, high);
        for (int axis = 0; axis < 3; ++axis)
        {
            tile->Min[axis] = (std::min)(low[axis], high[axis]);
            tile->Max[axis] = (std::max)(low[axis], high[axis]);
        }
        return true;
    }

    uint32_t NavigationSystemImpl::GetNavmeshVersion(uint32_t id) const
    {
        const auto found = _navmeshes.find(id);
        return found == _navmeshes.end() ? 0 : found->second.Version;
    }

    // Surfaces

    void NavigationSystemImpl::SetResources(ResourceSystem* resources, ResourceTypeID navmeshType)
    {
        for (auto& [actor, surface] : _surfaces)
        {
            if (_resources && surface.Resource != 0)
                _resources->Release(_ownerModuleId, surface.Resource);
            surface.Resource = 0;
            surface.Asset = {};
        }
        _resources = resources;
        _navmeshType = resources ? navmeshType : 0;
    }

    NavmeshDesc NavigationSystemImpl::SurfaceDesc(ActorID actor, const NavSurfaceData& surface) const
    {
        NavmeshDesc desc = DefaultNavmeshDesc();
        desc.Plane = surface.Plane == NavigationPlane::XY ? NavigationPlane::XY : NavigationPlane::XZ;
        const NavigationAgentType* type = FindAgentType(surface.AgentType);
        if (!type && _settings.AgentTypeCount > 0)
            type = &_settings.AgentTypes[0];
        if (type)
        {
            desc.AgentRadius = type->Radius;
            desc.AgentHeight = type->Height;
            desc.StepHeight = type->StepHeight;
            desc.MaxSlope = type->MaxSlope;
        }
        desc.LayerMask = ~surface.IgnoredLayers;
        desc.IgnoredTraits = surface.IgnoredTraits;
        desc.CellSize = (std::max)(surface.CellSize, 0.0f);
        if (surface.Bounds == NavSurfaceBounds::Box)
        {
            const TransformData world = WorldOf(actor);
            for (int axis = 0; axis < 3; ++axis)
            {
                const float half = std::fabs(surface.Size[axis] * world.Scale[axis]) * 0.5f;
                desc.BoundsMin[axis] = world.Position[axis] - half;
                desc.BoundsMax[axis] = world.Position[axis] + half;
            }
        }
        return desc;
    }

    void NavigationSystemImpl::DropSurface(Surface& surface)
    {
        if (_resources && surface.Resource != 0)
            _resources->Release(_ownerModuleId, surface.Resource);
        surface.Resource = 0;
        if (surface.Navmesh != 0)
            DestroyNavmesh(surface.Navmesh);
        surface.Navmesh = 0;
    }

    void NavigationSystemImpl::SyncSurfaces()
    {
        for (auto& [actor, surface] : _surfaces)
            surface.Seen = false;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* data = static_cast<const NavSurfaceData*>(Active(_surfaceType, &owners, &count));
        for (uint32_t i = 0; data && i < count; ++i)
        {
            Surface& surface = _surfaces[owners[i]];
            surface.Seen = true;
            const bool changed = std::memcmp(&surface.Asset, &data[i].Navmesh, sizeof(ResourceGUID)) != 0;
            const bool stale = surface.Resource != 0 && _resources && _resources->IsStale(surface.Resource);
            if (!changed && !stale)
                continue;
            if (_resources && surface.Resource != 0)
                _resources->Release(_ownerModuleId, surface.Resource);
            surface.Resource = 0;
            surface.Asset = data[i].Navmesh;
            const ResourceID id = { surface.Asset, {} };
            if (_resources && _navmeshType != 0 && !IsZero(surface.Asset))
                surface.Resource = _resources->Acquire(_ownerModuleId, _navmeshType, &id);
            const auto* bytes = surface.Resource != 0 && _resources->GetState(surface.Resource) == ResourceState::Ready
                ? static_cast<const std::vector<uint8_t>*>(_resources->GetData(surface.Resource))
                : nullptr;
            if (bytes && LoadSurface(surface, *bytes, SurfaceDesc(owners[i], data[i])))
                surface.Unsaved = false;
            else if (!surface.Unsaved && surface.Navmesh != 0)
            {
                DestroyNavmesh(surface.Navmesh);
                surface.Navmesh = 0;
            }
        }
        for (auto it = _surfaces.begin(); it != _surfaces.end();)
        {
            if (it->second.Seen)
            {
                ++it;
                continue;
            }
            DropSurface(it->second);
            it = _surfaces.erase(it);
        }
    }

    bool NavigationSystemImpl::LoadSurface(Surface& surface, const std::vector<uint8_t>& bytes, const NavmeshDesc& like)
    {
        NavmeshFileHeader header = {};
        std::vector<std::pair<NavmeshFileTile, const uint8_t*>> tiles;
        if (!_backend || !ReadNavmeshFile(bytes.data(), bytes.size(), header, tiles))
            return false;
        NavmeshDesc desc = like;
        desc.Plane = header.Plane;
        desc.TileCells = header.Settings.TileCells;
        desc.AgentRadius = header.Settings.AgentRadius;
        desc.AgentHeight = header.Settings.AgentHeight;
        desc.StepHeight = header.Settings.StepHeight;
        desc.MaxSlope = header.Settings.MaxSlope;
        desc.CellSize = header.Settings.CellSize;
        desc.CellHeight = header.Settings.CellHeight;
        const uint32_t id = CreateNavmesh(&desc);
        Navmesh* navmesh = Find(id);
        NavigationMesh* mesh = navmesh ? _backend->CreateMesh(&header.Settings, header.Capacity) : nullptr;
        if (!mesh)
        {
            DestroyNavmesh(id);
            return false;
        }
        navmesh->Mesh = mesh;
        navmesh->Settings = header.Settings;
        navmesh->Capacity = header.Capacity;
        navmesh->Version = 1;
        navmesh->Info.State = NavmeshState::Ready;
        navmesh->Info.ColliderCount = header.ColliderCount;
        for (const auto& [place, data] : tiles)
        {
            NavigationTileData tile = {};
            if (_backend->LoadTile(data, place.Size, &tile))
            {
                const int32_t polygons = tile.PolygonCount;
                if (mesh->AddTile(&tile))
                {
                    ++navmesh->Info.TileCount;
                    navmesh->Info.PolygonCount += polygons;
                    continue;
                }
                _backend->FreeTile(&tile);
            }
            ++navmesh->Info.FailedTiles;
        }
        mesh->SetAreaCosts(_settings.AreaCosts);
        if (navmesh->Info.FailedTiles > 0)
            xg::Log(MessageType::Warning, "[Navigation] %d tiles of a navmesh can't be read. Bake it again", navmesh->Info.FailedTiles);
        if (surface.Navmesh != 0)
            DestroyNavmesh(surface.Navmesh);
        surface.Navmesh = id;
        surface.AgentType = header.AgentType;
        surface.Baked = header.Inputs;
        return true;
    }

    uint32_t NavigationSystemImpl::GetSurfaceNavmesh(ActorID actor) const
    {
        const auto found = _surfaces.find(actor);
        return found == _surfaces.end() ? 0 : found->second.Navmesh;
    }

    bool NavigationSystemImpl::BakeSurface(ActorID actor)
    {
        if (!_backend)
            return false;
        SyncSurfaces();
        const auto found = _surfaces.find(actor);
        const auto* data = _registry ? static_cast<const NavSurfaceData*>(_registry->Get(_surfaceType, actor)) : nullptr;
        if (found == _surfaces.end() || !data)
            return false;
        Surface& surface = found->second;
        NavigationInputs inputs = {};
        GetSurfaceInputs(actor, &inputs);
        const NavmeshDesc desc = SurfaceDesc(actor, *data);
        const uint32_t id = CreateNavmesh(&desc);
        if (id == 0)
            return false;
        if (surface.Navmesh != 0)
        {
            Navmesh& made = *Find(id);
            Navmesh& last = *Find(surface.Navmesh);
            CancelBake(surface.Navmesh);
            last.Desc = made.Desc;
            DestroyNavmesh(id);
        }
        else
        {
            surface.Navmesh = id;
        }
        surface.Unsaved = true;
        surface.AgentType = data->AgentType;
        surface.Baked = inputs;
        return Bake(surface.Navmesh);
    }

    void NavigationSystemImpl::ClearSurface(ActorID actor)
    {
        const auto found = _surfaces.find(actor);
        if (found == _surfaces.end())
            return;
        if (found->second.Navmesh != 0)
            DestroyNavmesh(found->second.Navmesh);
        found->second.Navmesh = 0;
        found->second.Unsaved = false;
    }

    bool NavigationSystemImpl::GetSurfaceInputs(ActorID actor, NavigationInputs* inputs)
    {
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* surfaces = static_cast<const NavSurfaceData*>(Active(_surfaceType, &owners, &count));
        const int32_t slot = surfaces ? _registry->GetSlot(_surfaceType, actor) : -1;
        if (!inputs || slot < 0)
            return false;
        const NavSurfaceData& surface = surfaces[slot];
        *inputs = {};

        Hash own;
        own.Add(uint64_t(surface.Plane));
        own.Add(uint64_t(surface.AgentType));
        own.Add(uint64_t(surface.Bounds));
        own.Add(uint64_t(surface.IgnoredLayers));
        if (surface.IgnoredTraits != NodeTraits::None)
            own.Add(uint64_t(surface.IgnoredTraits));
        own.Add(surface.CellSize * 10.0f);
        if (surface.Bounds == NavSurfaceBounds::Box)
        {
            const NavmeshDesc desc = SurfaceDesc(actor, surface);
            own.Add(desc.BoundsMin, 3);
            own.Add(desc.BoundsMax, 3);
        }
        inputs->Surface = own.Value();

        Hash size;
        if (const NavigationAgentType* type = FindAgentType(surface.AgentType))
        {
            size.Add(type->Radius);
            size.Add(type->Height);
            size.Add(type->StepHeight);
            size.Add(type->MaxSlope);
        }
        inputs->AgentType = size.Value();

        VisitColliders(~surface.IgnoredLayers == 0 ? 0 : ~surface.IgnoredLayers, surface.IgnoredTraits, [&](ActorID owner, const ColliderShapeData* primitive, const ColliderMeshData* mesh)
        {
            Hash collider;
            collider.Add(WorldOf(owner));
            if (primitive)
            {
                collider.Add(uint64_t(primitive->Shape));
                if (primitive->Shape == ColliderPrimitive::Box)
                    collider.Add(primitive->Size, 3);
                else
                    collider.Add(primitive->Radius);
                if (primitive->Shape == ColliderPrimitive::Capsule || primitive->Shape == ColliderPrimitive::Cylinder)
                    collider.Add(primitive->Height);
                collider.Add(primitive->Center, 3);
                collider.Add(primitive->Rotation, 3);
            }
            else
            {
                collider.Add(uint64_t(mesh->Mode) + 100);
                collider.Add(mesh->Mesh);
                collider.Add(mesh->MeshItem);
                collider.Add(mesh->Center, 3);
                collider.Add(mesh->Rotation, 3);
            }
            inputs->Colliders += collider.Value();
        });

        const auto* areas = static_cast<const NavAreaData*>(Active(_areaType, &owners, &count));
        for (uint32_t i = 0; areas && i < count; ++i)
        {
            Hash area;
            area.Add(WorldOf(owners[i]));
            area.Add(uint64_t(areas[i].Area));
            area.Add(areas[i].Size, 3);
            inputs->Areas += area.Value();
        }
        const auto* links = static_cast<const NavLinkData*>(Active(_linkType, &owners, &count));
        for (uint32_t i = 0; links && i < count; ++i)
        {
            Hash link;
            link.Add(WorldOf(owners[i]));
            link.Add(links[i].Start, 3);
            link.Add(links[i].End, 3);
            link.Add(uint64_t(links[i].Direction));
            link.Add(uint64_t(links[i].Area));
            inputs->Links += link.Value();
        }
        return true;
    }

    bool NavigationSystemImpl::GetBakedInputs(ActorID actor, NavigationInputs* inputs) const
    {
        const auto found = _surfaces.find(actor);
        if (!inputs || found == _surfaces.end() || found->second.Navmesh == 0)
            return false;
        *inputs = found->second.Baked;
        return true;
    }

    uint64_t NavigationSystemImpl::SaveSurface(ActorID actor, void* bytes, uint64_t capacity)
    {
        const auto found = _surfaces.find(actor);
        const Navmesh* navmesh = found == _surfaces.end() ? nullptr : Find(found->second.Navmesh);
        if (!navmesh || !navmesh->Mesh)
            return 0;
        const auto padded = [](int32_t size) { return (static_cast<uint64_t>(size) + 7) & ~uint64_t(7); };
        const int32_t tiles = navmesh->Mesh->GetTileCount();
        std::vector<NavigationTileView> views(static_cast<size_t>(tiles));
        uint64_t size = sizeof(NavmeshFileHeader);
        for (int32_t i = 0; i < tiles; ++i)
        {
            if (!navmesh->Mesh->GetTile(i, &views[i]))
                return 0;
            size += sizeof(NavmeshFileTile) + padded(views[i].Size);
        }
        if (!bytes || capacity < size)
            return size;

        std::sort(views.begin(), views.end(), [](const NavigationTileView& a, const NavigationTileView& b) { return a.Z != b.Z ? a.Z < b.Z : a.X < b.X; });
        NavmeshFileHeader header = {};
        header.Magic = NavmeshFileMagic;
        header.Layout = NavmeshFileLayout;
        header.Plane = navmesh->Desc.Plane;
        header.AgentType = found->second.AgentType;
        header.Settings = navmesh->Settings;
        header.Capacity = navmesh->Capacity;
        header.TileCount = tiles;
        header.PolygonCount = navmesh->Info.PolygonCount;
        header.ColliderCount = navmesh->Info.ColliderCount;
        header.Inputs = found->second.Baked;
        auto* out = static_cast<uint8_t*>(bytes);
        std::memset(out, 0, size);
        std::memcpy(out, &header, sizeof(header));
        out += sizeof(header);
        for (const NavigationTileView& view : views)
        {
            const NavmeshFileTile tile = { view.X, view.Z, view.Size, view.PolygonCount };
            std::memcpy(out, &tile, sizeof(tile));
            std::memcpy(out + sizeof(tile), view.Data, static_cast<size_t>(view.Size));
            out += sizeof(tile) + padded(view.Size);
        }
        return size;
    }

    uint32_t NavigationSystemImpl::FindNavmesh(uint32_t agentType, const float* point, float maxDistance)
    {
        if (!_backend || !point)
            return 0;
        SyncSurfaces();
        uint32_t best = 0;
        float nearest = FLT_MAX;
        for (const auto& [actor, surface] : _surfaces)
        {
            float found[3];
            if (surface.AgentType != agentType || surface.Navmesh == 0 || !Sample(surface.Navmesh, point, maxDistance, 0, found))
                continue;
            const float distance = Distance(point, found);
            if (distance < nearest || (distance == nearest && surface.Navmesh < best))
            {
                nearest = distance;
                best = surface.Navmesh;
            }
        }
        return best;
    }

    // Areas and links

    NavigationMarks NavigationSystemImpl::CollectMarks(const NavmeshDesc& desc) const
    {
        NavigationMarks marks;
        const float slack = desc.CellHeight * 2.0f;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* areas = static_cast<const NavAreaData*>(Active(_areaType, &owners, &count));
        for (uint32_t i = 0; areas && i < count; ++i)
        {
            NavigationVolume volume = MakeVolume(desc.Plane, BoxPoints(areas[i].Size), WorldOf(owners[i]), areas[i].Area);
            volume.Bottom -= areas[i].Area == NavigationAreaNotWalkable ? desc.AgentHeight : slack;
            volume.Top += slack;
            marks.Volumes.push_back(volume);
        }
        const auto* links = static_cast<const NavLinkData*>(Active(_linkType, &owners, &count));
        const float reach = static_cast<float>(desc.TileCells) * desc.CellSize;
        for (uint32_t i = 0; links && i < count; ++i)
        {
            const TransformData world = WorldOf(owners[i]);
            NavigationLinkDesc link = {};
            const auto place = [&](const float* local, float* point)
            {
                float at[3] = { local[0] * world.Scale[0], local[1] * world.Scale[1], local[2] * world.Scale[2] };
                Turn(world.Rotation, at, at);
                for (int axis = 0; axis < 3; ++axis)
                    at[axis] += world.Position[axis];
                ToNavigation(desc.Plane, at, point);
            };
            place(links[i].Start, link.Start);
            place(links[i].End, link.End);
            link.Radius = desc.AgentRadius;
            link.Area = links[i].Area;
            link.BothWays = links[i].Direction == NavLinkDirection::BothWays;
            if (FlatDistance(link.Start, link.End) > reach)
                xg::Log(MessageType::Warning, "[Navigation] A Nav Link is %.1f m long. This navmesh may only connect up to %.1f m", FlatDistance(link.Start, link.End), reach);
            marks.Links.push_back(link);
        }
        return marks;
    }

    // Obstacles and rebuilt tiles

    void NavigationSystemImpl::MarkDirty(Navmesh& navmesh, const float* low, const float* high)
    {
        const NavigationBuildSettings& settings = navmesh.Settings;
        const float side = static_cast<float>(settings.TileCells) * settings.CellSize;
        const float margin = NavigationTileMargin(settings);
        const auto first = [&](int axis) { return static_cast<int32_t>((std::max)(std::floor((low[axis] - settings.Origin[axis] - margin) / side), 0.0f)); };
        const auto last = [&](int axis)
        {
            const float tiles = (std::max)(std::ceil((settings.BoundsMax[axis] - settings.Origin[axis]) / side), 1.0f);
            return static_cast<int32_t>((std::clamp)(std::floor((high[axis] - settings.Origin[axis] + margin) / side), -1.0f, tiles - 1.0f));
        };
        for (int32_t z = first(2); z <= last(2); ++z)
            for (int32_t x = first(0); x <= last(0); ++x)
                navmesh.Dirty.insert({ x, z });
    }

    void NavigationSystemImpl::SyncObstacles()
    {
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* obstacles = static_cast<const NavObstacleData*>(Active(_obstacleType, &owners, &count));
        for (auto& [id, navmesh] : _navmeshes)
        {
            if (!navmesh.Mesh || (count == 0 && navmesh.Obstacles.empty()))
                continue;
            const auto mark = [&, &mesh = navmesh](const NavigationVolume& volume)
            {
                float low[3];
                float high[3];
                BoundsOf(volume, low, high);
                MarkDirty(mesh, low, high);
            };
            std::unordered_map<ActorID, NavigationVolume> last;
            last.swap(navmesh.Obstacles);
            for (uint32_t i = 0; obstacles && i < count; ++i)
            {
                const NavObstacleData& data = obstacles[i];
                const std::vector<float> points = data.Shape == NavObstacleShape::Cylinder ? CylinderPoints(navmesh.Desc.Plane, data.Radius, data.Height) : BoxPoints(data.Size);
                NavigationVolume volume = MakeVolume(navmesh.Desc.Plane, points, WorldOf(owners[i]), NavigationAreaNotWalkable);
                volume.Bottom -= navmesh.Desc.AgentHeight;
                const auto before = last.find(owners[i]);
                const bool same = before != last.end() && SameVolume(before->second, volume, navmesh.Settings.CellSize * 0.5f);
                if (!same)
                {
                    mark(volume);
                    if (before != last.end())
                        mark(before->second);
                }
                navmesh.Obstacles[owners[i]] = same ? before->second : volume;
                if (before != last.end())
                    last.erase(before);
            }
            for (const auto& [actor, volume] : last)
                mark(volume);
        }
    }

    void NavigationSystemImpl::UpdatePatches()
    {
        for (auto& [id, navmesh] : _navmeshes)
        {
            if (navmesh.Patch && navmesh.Patch->IsFinished())
                ApplyPatch(id, navmesh);
            if (navmesh.Patch || navmesh.Bake || !navmesh.Mesh || navmesh.Dirty.empty())
                continue;
            if (!navmesh.Geometry)
            {
                int32_t colliders = 0;
                int32_t missing = 0;
                navmesh.Geometry = std::make_shared<NavigationGeometry>(Collect(navmesh.Desc, colliders, missing));
                if (missing > 0)
                    xg::Log(MessageType::Warning, "[Navigation] %d Collider Meshes are left out of the rebuilt tiles: their collision isn't loaded", missing);
            }
            NavigationMarks marks = CollectMarks(navmesh.Desc);
            for (const auto& [actor, volume] : navmesh.Obstacles)
                marks.Volumes.push_back(volume);
            std::vector<NavigationTilePlace> places(navmesh.Dirty.begin(), navmesh.Dirty.end());
            navmesh.Dirty.clear();
            NavigationBuildSettings settings = navmesh.Settings;
            const NavmeshDesc& desc = navmesh.Desc;
            const bool boxed = desc.BoundsMin[0] < desc.BoundsMax[0] && desc.BoundsMin[1] < desc.BoundsMax[1] && desc.BoundsMin[2] < desc.BoundsMax[2];
            for (size_t i = 1; !boxed && i < navmesh.Geometry->Vertices.size(); i += 3)
            {
                const float height = navmesh.Geometry->Vertices[i];
                settings.BoundsMax[1] = (std::max)(settings.BoundsMax[1], height);
                if (height < settings.BoundsMin[1])
                    settings.BoundsMin[1] -= std::ceil((settings.BoundsMin[1] - height) / settings.CellHeight) * settings.CellHeight;
            }
            navmesh.Patch = std::make_unique<NavigationBake>(_backend, _jobs, _ownerModuleId, settings, std::move(places), navmesh.Geometry, std::move(marks));
            navmesh.Patch->Start();
        }
    }

    void NavigationSystemImpl::ReplaceTile(Navmesh& navmesh, const NavigationTilePlace& place, NavigationTileData& tile)
    {
        navmesh.Mesh->RemoveTile(place.X, place.Z);
        if (tile.Data && !navmesh.Mesh->AddTile(&tile))
        {
            _backend->FreeTile(&tile);
            ++navmesh.Info.FailedTiles;
        }
    }

    void NavigationSystemImpl::ApplyPatch(uint32_t id, Navmesh& navmesh)
    {
        navmesh.Patch->Wait();
        auto tiles = navmesh.Patch->TakeTiles();
        navmesh.Patch.reset();
        std::map<NavigationTilePlace, NavigationTileView> views;
        const auto look = [&]
        {
            views.clear();
            navmesh.Info.PolygonCount = 0;
            navmesh.Info.TileCount = navmesh.Mesh->GetTileCount();
            NavigationTileView view = {};
            for (int32_t i = 0; navmesh.Mesh->GetTile(i, &view); ++i)
            {
                views[{ view.X, view.Z }] = view;
                navmesh.Info.PolygonCount += view.PolygonCount;
            }
        };
        look();
        for (auto& [place, tile] : tiles)
        {
            if (!navmesh.Originals.contains(place))
            {
                std::vector<uint8_t>& original = navmesh.Originals[place];
                if (const auto view = views.find(place); view != views.end())
                    original.assign(static_cast<const uint8_t*>(view->second.Data), static_cast<const uint8_t*>(view->second.Data) + view->second.Size);
            }
            ReplaceTile(navmesh, place, tile);
        }
        look();
        ++navmesh.Version;
        for (auto& [actor, agent] : _agents)
            if (agent.Navmesh == id && agent.Index >= 0)
            {
                agent.NavmeshVersion = navmesh.Version;
                if (agent.State.IsPartial || agent.Status == NavigationAgentStatus::Unreachable)
                    agent.IsSent = false;
            }
    }

    void NavigationSystemImpl::Rebuild(const float* min, const float* max)
    {
        if (!_playing || !min || !max || !AreFinite(min, 3) || !AreFinite(max, 3))
            return;
        for (auto& [id, navmesh] : _navmeshes)
        {
            if (!navmesh.Mesh)
                continue;
            float a[3];
            float b[3];
            ToNavigation(navmesh.Desc.Plane, min, a);
            ToNavigation(navmesh.Desc.Plane, max, b);
            for (int axis = 0; axis < 3; ++axis)
                if (a[axis] > b[axis])
                    std::swap(a[axis], b[axis]);
            navmesh.Geometry.reset();
            MarkDirty(navmesh, a, b);
        }
    }

    int32_t NavigationSystemImpl::GetPendingTiles() const
    {
        int32_t pending = 0;
        for (const auto& [id, navmesh] : _navmeshes)
            pending += static_cast<int32_t>(navmesh.Dirty.size()) + (navmesh.Patch ? (std::max)(navmesh.Patch->GetTilesTotal() - navmesh.Patch->GetTilesDone(), 1) : 0);
        return pending;
    }

    void NavigationSystemImpl::ResetPlay()
    {
        _playing = false;
        _stopped = true;
        _agents.clear();
        _warned.clear();
        for (auto& [id, navmesh] : _navmeshes)
        {
            DropCrowd(navmesh);
            navmesh.Patch.reset();
            navmesh.Dirty.clear();
            navmesh.Obstacles.clear();
            navmesh.Geometry.reset();
            if (navmesh.Originals.empty() || !navmesh.Mesh)
                continue;
            for (const auto& [place, bytes] : navmesh.Originals)
            {
                NavigationTileData tile = {};
                if (!bytes.empty())
                    _backend->LoadTile(bytes.data(), static_cast<int32_t>(bytes.size()), &tile);
                ReplaceTile(navmesh, place, tile);
            }
            navmesh.Originals.clear();
            navmesh.Info.PolygonCount = 0;
            navmesh.Info.TileCount = navmesh.Mesh->GetTileCount();
            NavigationTileView view = {};
            for (int32_t i = 0; navmesh.Mesh->GetTile(i, &view); ++i)
                navmesh.Info.PolygonCount += view.PolygonCount;
            ++navmesh.Version;
        }
    }

    // Agents

    void NavigationSystemImpl::DropCrowd(Navmesh& navmesh)
    {
        if (navmesh.Crowd && navmesh.Mesh)
            navmesh.Mesh->DestroyCrowd(navmesh.Crowd);
        navmesh.Crowd = nullptr;
    }

    bool NavigationSystemImpl::MoveAgent(ActorID actor, const float* target)
    {
        if (!target || !AreFinite(target, 3) || !_registry || _registry->GetSlot(_agentType, actor) < 0 || !_registry->IsActorActive(actor))
            return false;
        Agent& agent = _agents[actor];
        std::copy(target, target + 3, agent.Target);
        agent.HasTarget = true;
        agent.IsSent = false;
        agent.RetryIn = 0.0f;
        agent.Status = agent.Index >= 0 || agent.Status != NavigationAgentStatus::OffNavmesh ? NavigationAgentStatus::Moving : NavigationAgentStatus::OffNavmesh;
        return true;
    }

    void NavigationSystemImpl::StopAgent(ActorID actor)
    {
        const auto found = _agents.find(actor);
        if (found == _agents.end())
            return;
        Agent& agent = found->second;
        agent.HasTarget = false;
        agent.IsSent = false;
        if (agent.Status != NavigationAgentStatus::OffNavmesh)
            agent.Status = NavigationAgentStatus::Idle;
        Navmesh* navmesh = Find(agent.Navmesh);
        if (navmesh && navmesh->Crowd && agent.Index >= 0 && agent.NavmeshVersion == navmesh->Version)
            navmesh->Crowd->Stop(agent.Index);
    }

    bool NavigationSystemImpl::GetAgent(ActorID actor, NavigationAgentInfo* info) const
    {
        if (!info)
            return false;
        *info = {};
        const auto found = _agents.find(actor);
        if (found == _agents.end())
            return _registry && _registry->GetSlot(_agentType, actor) >= 0;
        const Agent& agent = found->second;
        info->Status = agent.Status;
        std::copy(agent.Target, agent.Target + 3, info->Target);
        const auto navmesh = _navmeshes.find(agent.Navmesh);
        if (agent.Index >= 0 && navmesh != _navmeshes.end())
        {
            info->IsOnLink = agent.State.IsOnLink;
            ToWorld(navmesh->second.Desc.Plane, agent.State.Velocity, info->Velocity);
        }
        if (agent.HasTarget)
            info->Distance = Distance(WorldOf(actor).Position, agent.Target);
        return true;
    }

    void NavigationSystemImpl::LeaveNavmesh(Agent& agent)
    {
        Navmesh* navmesh = Find(agent.Navmesh);
        if (navmesh && navmesh->Crowd && agent.Index >= 0 && agent.NavmeshVersion == navmesh->Version)
            navmesh->Crowd->RemoveAgent(agent.Index);
        agent.Index = -1;
        agent.Navmesh = 0;
        agent.IsSent = false;
        agent.State = {};
    }

    bool NavigationSystemImpl::JoinNavmesh(ActorID actor, const NavAgentData& data, const TransformData& world, Agent& agent)
    {
        const NavigationAgentType* type = FindAgentType(data.AgentType);
        const float height = type ? type->Height : DefaultNavmeshDesc().AgentHeight;
        const uint32_t id = FindNavmesh(data.AgentType, world.Position, height);
        Navmesh* navmesh = Find(id);
        if (!navmesh || !navmesh->Mesh)
            return false;
        if (!navmesh->Crowd)
            navmesh->Crowd = navmesh->Mesh->CreateCrowd(navmesh->Settings.AgentRadius);
        if (!navmesh->Crowd)
            return false;
        float at[3];
        float ground[3];
        ToNavigation(navmesh->Desc.Plane, world.Position, at);
        if (!navmesh->Mesh->Sample(at, height, data.IgnoredAreas, ground))
            return false;
        agent.Index = navmesh->Crowd->AddAgent(ground, navmesh->Settings.CellSize, &agent.Params);
        if (agent.Index < 0)
        {
            if (_warned.insert(actor).second)
                xg::Log(MessageType::Warning, "[Navigation] No room for another Nav Agent on this Nav Surface");
            return false;
        }
        agent.Navmesh = id;
        agent.NavmeshVersion = navmesh->Version;
        agent.Offset = (std::clamp)(at[1] - ground[1], 0.0f, height);
        agent.Written = world;
        agent.IsSent = false;
        return true;
    }

    void NavigationSystemImpl::UpdateAgents(float dt)
    {
        for (auto& [actor, agent] : _agents)
            agent.Seen = false;
        const ActorID* active = nullptr;
        uint32_t count = 0;
        const auto* pool = static_cast<const NavAgentData*>(Active(_agentType, &active, &count));
        const std::vector<ActorID> owners(active, active + (pool ? count : 0));
        const std::vector<NavAgentData> agents(pool, pool + (pool ? count : 0));
        const DataTypeID bodyType = _registry ? _registry->FindType(RigidBodyDataKey) : 0;

        for (size_t i = 0; i < owners.size(); ++i)
        {
            const NavAgentData& data = agents[i];
            Agent& agent = _agents[owners[i]];
            agent.Seen = true;
            const Navmesh* navmesh = Find(agent.Navmesh);
            if (agent.Index >= 0 && (!navmesh || !navmesh->Crowd || navmesh->Version != agent.NavmeshVersion))
                agent.Index = -1;
            const TransformData world = WorldOf(owners[i]);
            if (agent.Index >= 0 && Distance(world.Position, agent.Written.Position) > MovedDistance)
                LeaveNavmesh(agent);

            const NavigationAgentType* type = FindAgentType(data.AgentType);
            NavigationAgentParams params = {};
            params.Radius = type ? type->Radius : DefaultNavmeshDesc().AgentRadius;
            params.Height = type ? type->Height : DefaultNavmeshDesc().AgentHeight;
            params.Speed = data.Speed;
            params.Acceleration = data.Acceleration;
            params.Priority = data.Priority;
            params.Avoidance = (static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(NavAgentFlags::Avoidance)) != 0;
            params.IgnoredAreas = data.IgnoredAreas;
            const bool changed = std::memcmp(&params, &agent.Params, sizeof(params)) != 0;
            agent.Params = params;
            if (agent.Index >= 0 && changed)
            {
                navmesh->Crowd->SetParams(agent.Index, &params);
                agent.IsSent = false;
            }

            if (agent.Index < 0)
            {
                agent.RetryIn -= dt;
                if (agent.RetryIn > 0.0f || !_transforms || !_transforms->Has(owners[i]))
                    continue;
                if (!JoinNavmesh(owners[i], data, world, agent))
                {
                    agent.RetryIn = RetrySeconds;
                    agent.Status = NavigationAgentStatus::OffNavmesh;
                    continue;
                }
                agent.RetryIn = 0.0f;
                if (agent.Status == NavigationAgentStatus::OffNavmesh)
                    agent.Status = agent.HasTarget ? NavigationAgentStatus::Moving : NavigationAgentStatus::Idle;
                const auto* body = bodyType != 0 ? static_cast<const RigidBodyData*>(_registry->Get(bodyType, owners[i])) : nullptr;
                if (body && body->MotionType == PhysicsMotionType::Dynamic && _warned.insert(owners[i]).second)
                    xg::Log(MessageType::Warning, "[Navigation] A Nav Agent has a Dynamic Rigid Body, which pulls it off its way. Make the body Kinematic");
            }

            Navmesh& mesh = *Find(agent.Navmesh);
            agent.RetryIn -= dt;
            if (agent.HasTarget && !agent.IsSent && agent.RetryIn <= 0.0f)
            {
                float target[3];
                ToNavigation(mesh.Desc.Plane, agent.Target, target);
                const float reach = params.Height * TargetReach;
                agent.IsSent = mesh.Mesh->Sample(target, reach, data.IgnoredAreas, agent.Goal) && mesh.Crowd->MoveTo(agent.Index, target, reach);
                agent.Status = agent.IsSent ? NavigationAgentStatus::Moving : NavigationAgentStatus::Unreachable;
                agent.RetryIn = agent.IsSent ? 0.0f : RetrySeconds;
            }
        }

        for (auto it = _agents.begin(); it != _agents.end();)
        {
            if (it->second.Seen)
            {
                ++it;
                continue;
            }
            LeaveNavmesh(it->second);
            it = _agents.erase(it);
        }
        for (auto& [id, navmesh] : _navmeshes)
            if (navmesh.Crowd)
                navmesh.Crowd->Update(dt);
        for (size_t i = 0; i < owners.size(); ++i)
            if (Agent& agent = _agents[owners[i]]; agent.Index >= 0)
                Steer(owners[i], agents[i], agent, dt);
    }

    void NavigationSystemImpl::Steer(ActorID actor, const NavAgentData& data, Agent& agent, float dt)
    {
        Navmesh& navmesh = *Find(agent.Navmesh);
        if (!navmesh.Crowd->GetState(agent.Index, &agent.State))
        {
            LeaveNavmesh(agent);
            agent.Status = NavigationAgentStatus::OffNavmesh;
            return;
        }
        const NavigationAgentState& state = agent.State;
        if (agent.HasTarget && agent.IsSent && !state.IsOnLink)
        {
            const float close = (std::max)(data.StoppingDistance, navmesh.Settings.CellSize * 0.5f);
            const bool level = std::fabs(state.Position[1] - agent.Goal[1]) <= navmesh.Settings.AgentHeight;
            if (level && FlatDistance(state.Position, agent.Goal) <= close)
            {
                navmesh.Crowd->Stop(agent.Index);
                agent.HasTarget = false;
                agent.IsSent = false;
                agent.Status = NavigationAgentStatus::Arrived;
            }
            else if (!state.IsSearching)
            {
                const bool stuck = state.IsPartial && FlatDistance(state.Position, state.PathEnd) <= close + navmesh.Settings.AgentRadius;
                agent.Status = stuck ? NavigationAgentStatus::Unreachable : NavigationAgentStatus::Moving;
            }
        }

        TransformData world = WorldOf(actor);
        float point[3] = { state.Position[0], state.Position[1] + agent.Offset, state.Position[2] };
        ToWorld(navmesh.Desc.Plane, point, point);
        const float speed = std::hypot(state.Velocity[0], state.Velocity[2]);
        const bool turns = data.TurnSpeed > 0.0f && speed > TurningSpeed;
        if (speed <= StillSpeed && !state.IsOnLink && Distance(point, world.Position) <= MovedDistance)
            return;
        std::copy(point, point + 3, world.Position);
        if (turns)
        {
            float velocity[3];
            ToWorld(navmesh.Desc.Plane, state.Velocity, velocity);
            Face(navmesh.Desc.Plane, velocity, data.TurnSpeed * dt * Pi / 180.0f, world.Rotation);
        }
        _transforms->SetWorld(actor, &world);
        agent.Written = WorldOf(actor);
    }
}
