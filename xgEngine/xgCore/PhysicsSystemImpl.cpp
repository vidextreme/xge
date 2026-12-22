// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "PhysicsSystemImpl.h"
#include "xgModules.h"
#include "xgTransforms.h"
#include "xgLog.h"
#include <chrono>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <unordered_map>

namespace xg
{
    namespace
    {
        constexpr uint64_t RigidBodyLayoutHash = 0x7262'0001'0020ull;
        constexpr uint64_t ColliderShapeLayoutHash = 0x6373'0001'0060ull;
        constexpr uint64_t ColliderMeshLayoutHash = 0x636d'0001'0068ull;
        constexpr uint64_t ZoneLayoutHash = 0x707a'0002'0060ull;
        constexpr float DegreesToRadians = 0.01745329252f;
        constexpr float PoseEpsilon = 1e-4f;
        constexpr float ScaleEpsilon = 1e-4f;
        constexpr float DefaultDensity = 1000.0f;
        constexpr float DefaultFriction = 0.5f;
        constexpr float MinExtent = 0.001f;
        constexpr int32_t OptimizeAfterAdds = 16;

        bool Near(const float* a, const float* b, int count, float epsilon)
        {
            for (int i = 0; i < count; ++i)
                if (std::fabs(a[i] - b[i]) > epsilon)
                    return false;
            return true;
        }

        bool SameRotation(const float* a, const float* b)
        {
            const float dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3];
            return std::fabs(dot) > 1.0f - PoseEpsilon * PoseEpsilon;
        }

        float Positive(float value, float fallback)
        {
            return value > 0.0f ? value : fallback;
        }

        uint32_t LayerBit(uint32_t layer)
        {
            return 1u << (layer % PhysicsLayerCount);
        }

        void EulerToQuat(const float* degrees, float* q)
        {
            const float hp = degrees[0] * DegreesToRadians * 0.5f;
            const float hy = degrees[1] * DegreesToRadians * 0.5f;
            const float hr = degrees[2] * DegreesToRadians * 0.5f;
            const float cp = std::cos(hp), sp = std::sin(hp);
            const float cy = std::cos(hy), sy = std::sin(hy);
            const float cr = std::cos(hr), sr = std::sin(hr);
            q[0] = cr * sp * cy + sr * cp * sy;
            q[1] = cr * cp * sy - sr * sp * cy;
            q[2] = sr * cp * cy - cr * sp * sy;
            q[3] = cr * cp * cy + sr * sp * sy;
        }
    }

    PhysicsSystemImpl::PhysicsSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, JobSystem* jobs, uint32_t ownerModuleId)
        : _registry(registry)
        , _transforms(transforms)
        , _jobs(jobs)
    {
        _ownerModuleId = ownerModuleId;
        const DataTypeDesc rigidBody = { RigidBodyDataKey, sizeof(RigidBodyData), alignof(RigidBodyData), RigidBodyLayoutHash, DataTypeFlags::None };
        _rigidBodyType = _registry->RegisterType(ownerModuleId, &rigidBody);
        const DataTypeDesc colliderShape = { ColliderShapeDataKey, sizeof(ColliderShapeData), alignof(ColliderShapeData), ColliderShapeLayoutHash, DataTypeFlags::None };
        _colliderShapeType = _registry->RegisterType(ownerModuleId, &colliderShape);
        const DataTypeDesc colliderMesh = { ColliderMeshDataKey, sizeof(ColliderMeshData), alignof(ColliderMeshData), ColliderMeshLayoutHash, DataTypeFlags::None };
        _colliderMeshType = _registry->RegisterType(ownerModuleId, &colliderMesh);
        const DataTypeDesc zone = { PhysicsZoneDataKey, sizeof(PhysicsZoneData), alignof(PhysicsZoneData), ZoneLayoutHash, DataTypeFlags::None };
        _zoneType = _registry->RegisterType(ownerModuleId, &zone);
    }

    PhysicsSystemImpl::~PhysicsSystemImpl()
    {
        UnloadBackend();
    }

    void PhysicsSystemImpl::Shutdown()
    {
        UnloadBackend();
        SetResources(nullptr, 0, 0);
        _registry = nullptr;
        _transforms = nullptr;
        _jobs = nullptr;
    }

    void PhysicsSystemImpl::SetResources(ResourceSystem* resources, ResourceTypeID materialType, ResourceTypeID collisionType)
    {
        ReleaseMaterials(false);
        _resources = resources;
        _materialType = resources ? materialType : 0;
        _collisionType = resources ? collisionType : 0;
    }

    void PhysicsSystemImpl::ReleaseMaterials(bool unseenOnly)
    {
        for (auto it = _materials.begin(); it != _materials.end();)
        {
            if (unseenOnly && it->Seen)
            {
                ++it;
                continue;
            }
            if (_resources && it->Handle != 0)
                _resources->Release(_ownerModuleId, it->Handle);
            it = _materials.erase(it);
        }
    }

    const void* PhysicsSystemImpl::UseResource(ResourceTypeID type, const ResourceGUID& file, const ResourceGUID& chunk)
    {
        if (!_resources || type == 0 || IsZero(file))
            return nullptr;
        MaterialUse* use = nullptr;
        for (MaterialUse& existing : _materials)
            if (existing.Type == type && existing.Material.Hi == file.Hi && existing.Material.Lo == file.Lo && existing.Chunk.Hi == chunk.Hi
                && existing.Chunk.Lo == chunk.Lo)
                use = &existing;
        const ResourceID id = { file, chunk };
        if (!use)
        {
            _materials.push_back({ type, file, chunk, _resources->Acquire(_ownerModuleId, type, &id), false });
            use = &_materials.back();
        }
        else if (!use->Seen && use->Handle != 0 && _resources->IsStale(use->Handle))
        {
            _resources->Release(_ownerModuleId, use->Handle);
            use->Handle = _resources->Acquire(_ownerModuleId, type, &id);
        }
        use->Seen = true;
        if (use->Handle == 0 || _resources->GetState(use->Handle) != ResourceState::Ready)
            return nullptr;
        return _resources->GetData(use->Handle);
    }

    const PhysicsMaterialInfo* PhysicsSystemImpl::UseMaterial(const ResourceGUID& material)
    {
        return static_cast<const PhysicsMaterialInfo*>(UseResource(_materialType, material, {}));
    }

    const CollisionInfo* PhysicsSystemImpl::UseCollision(const ColliderMeshData& collider)
    {
        return static_cast<const CollisionInfo*>(UseResource(_collisionType, collider.Mesh, collider.MeshItem));
    }

    bool PhysicsSystemImpl::GetCollision(const ResourceGUID* model, const ResourceGUID* item, CollisionInfo* info)
    {
        if (!model || !info)
            return false;
        const auto* collision = static_cast<const CollisionInfo*>(UseResource(_collisionType, *model, item ? *item : ResourceGUID{}));
        if (!collision)
            return false;
        *info = *collision;
        return true;
    }

    PhysicsSystemImpl::SurfaceValues PhysicsSystemImpl::ResolveSurface(const ResourceGUID& materialGuid, float* transmission)
    {
        SurfaceValues surface;
        const PhysicsMaterialInfo* material = UseMaterial(materialGuid);
        if (!material && IsZero(materialGuid))
            material = UseMaterial(_settings.DefaultMaterial);
        std::memcpy(transmission, material ? material->Transmission : GenericTransmission, sizeof(GenericTransmission));
        if (material)
        {
            surface.Friction = material->Friction;
            surface.Restitution = material->Restitution;
            surface.Density = Positive(material->Density, DefaultDensity);
            surface.FrictionCombine = material->FrictionCombine;
            surface.RestitutionCombine = material->RestitutionCombine;
            return surface;
        }
        surface.Friction = DefaultFriction;
        surface.Restitution = 0.0f;
        surface.Density = DefaultDensity;
        return surface;
    }

    const char* PhysicsSystemImpl::GetBackendName() const
    {
        return _backend ? _backendName.c_str() : "";
    }

    bool PhysicsSystemImpl::SetBackendModule(const char* path)
    {
        UnloadBackend();
        if (!path || !*path)
            return true;

        _module = LoadModule(path);
        if (!_module)
        {
            xg::Log(MessageType::Error, "[Physics] Can't load the physics module %s", path);
            return false;
        }
        if (auto setLogger = reinterpret_cast<XG_PhysicsSetLoggerFunc>(GetSymbol(_module, "XG_PhysicsSetLogger")))
            setLogger(xg::GetLogger());
        auto create = reinterpret_cast<XG_CreatePhysicsBackendFunc>(GetSymbol(_module, "XG_CreatePhysicsBackend"));
        _destroy = reinterpret_cast<XG_DestroyPhysicsBackendFunc>(GetSymbol(_module, "XG_DestroyPhysicsBackend"));
        if (!create || !_destroy)
        {
            xg::Log(MessageType::Error, "[Physics] %s has no XG_CreatePhysicsBackend/XG_DestroyPhysicsBackend export", path);
            UnloadBackend();
            return false;
        }
        _backend = create(_jobs);
        if (!_backend)
        {
            xg::Log(MessageType::Error, "[Physics] %s failed to create its backend", path);
            UnloadBackend();
            return false;
        }
        _backendName = _backend->GetName() ? _backend->GetName() : path;
        PushSettings();
        xg::Log(MessageType::Info, "[Physics] Backend %s", _backendName.c_str());
        return true;
    }

    void PhysicsSystemImpl::PushSettings()
    {
        if (!_backend)
            return;
        _backend->SetGravity(_settings.Gravity);
        for (uint32_t a = 0; a < PhysicsLayerCount; ++a)
            for (uint32_t b = a; b < PhysicsLayerCount; ++b)
                _backend->SetLayerCollision(a, b, (_settings.CollisionMatrix[a] & LayerBit(b)) != 0);
        _backend->SetSolverSteps(_settings.VelocitySteps, _settings.PositionSteps, _settings.AllowSleep != 0);
    }

    void PhysicsSystemImpl::ApplySettings(const PhysicsSettings* settings)
    {
        if (!settings)
            return;
        _settings = *settings;
        for (uint32_t a = 0; a < PhysicsLayerCount; ++a)
            for (uint32_t b = 0; b < PhysicsLayerCount; ++b)
                if ((_settings.CollisionMatrix[a] & LayerBit(b)) == 0)
                    _settings.CollisionMatrix[b] &= ~LayerBit(a);
        if (_settings.VelocitySteps == 0)
            _settings.VelocitySteps = 10;
        if (_settings.PositionSteps == 0)
            _settings.PositionSteps = 2;
        PushSettings();
    }

    void PhysicsSystemImpl::GetSettings(PhysicsSettings* settings) const
    {
        if (settings)
            *settings = _settings;
    }

    void PhysicsSystemImpl::UnloadBackend()
    {
        _bodies.clear();
        _contacts.clear();
        if (_backend && _destroy)
            _destroy(_backend);
        _backend = nullptr;
        _destroy = nullptr;
        _backendName.clear();
        if (_module)
            UnloadModule(_module);
        _module = nullptr;
    }

    void PhysicsSystemImpl::BeginFrame()
    {
        _contacts.clear();
        _lastStepCount = 0;
        _lastStepMs = 0.0f;
    }

    void PhysicsSystemImpl::Step(float fixedDt, bool simulate)
    {
        if (!_backend || !_registry)
            return;
        const auto start = std::chrono::steady_clock::now();
        Sync(fixedDt, simulate);
        if (simulate)
        {
            ApplyZones(fixedDt);
            _backend->Step(fixedDt);
            WriteBack();
            DrainContacts();
            ++_lastStepCount;
        }
        _lastStepMs += std::chrono::duration<float, std::milli>(std::chrono::steady_clock::now() - start).count();
    }

    bool PhysicsSystemImpl::ReadWorld(ActorID actor, float* position, float* rotation, float* scale)
    {
        const TransformData identity = IdentityTransformData();
        TransformData world = identity;
        const bool has = _transforms && _transforms->Has(actor) && _transforms->GetWorld(actor, &world);
        if (!has)
            world = identity;
        std::memcpy(position, world.Position, sizeof(world.Position));
        std::memcpy(rotation, world.Rotation, sizeof(world.Rotation));
        std::memcpy(scale, world.Scale, sizeof(world.Scale));
        return has;
    }

    bool PhysicsSystemImpl::FillPrimitive(const ColliderShapeData& collider, const SurfaceValues& surface, const float* scale, PhysicsShapeDesc& shape) const
    {
        const float sx = std::fabs(scale[0]);
        const float sy = std::fabs(scale[1]);
        const float sz = std::fabs(scale[2]);
        shape = {};
        shape.Shape = static_cast<PhysicsShapeType>(collider.Shape);
        shape.Density = surface.Density;
        shape.HalfExtents[0] = (std::max)(Positive(collider.Size[0], 1.0f) * sx * 0.5f, MinExtent);
        shape.HalfExtents[1] = (std::max)(Positive(collider.Size[1], 1.0f) * sy * 0.5f, MinExtent);
        shape.HalfExtents[2] = (std::max)(Positive(collider.Size[2], 1.0f) * sz * 0.5f, MinExtent);
        const float radius = Positive(collider.Radius, 0.5f);
        const float height = Positive(collider.Height, 2.0f);
        switch (collider.Shape)
        {
        case ColliderPrimitive::Sphere:
            shape.Radius = (std::max)(radius * (std::max)({ sx, sy, sz }), MinExtent);
            break;
        case ColliderPrimitive::Capsule:
            shape.Radius = (std::max)(radius * (std::max)(sx, sz), MinExtent);
            shape.HalfHeight = (std::max)(height * sy * 0.5f - shape.Radius, MinExtent);
            break;
        case ColliderPrimitive::Cylinder:
            shape.Radius = (std::max)(radius * (std::max)(sx, sz), MinExtent);
            shape.HalfHeight = (std::max)(height * sy * 0.5f, MinExtent);
            break;
        default:
            shape.Shape = PhysicsShapeType::Box;
            break;
        }
        for (int c = 0; c < 3; ++c)
            shape.Position[c] = collider.Center[c] * scale[c];
        EulerToQuat(collider.Rotation, shape.Rotation);
        std::memcpy(shape.Scale, scale, sizeof(shape.Scale));
        shape.Friction = surface.Friction;
        shape.Restitution = surface.Restitution;
        shape.FrictionCombine = surface.FrictionCombine;
        shape.RestitutionCombine = surface.RestitutionCombine;
        return true;
    }

    bool PhysicsSystemImpl::FillMesh(const ColliderMeshData& collider, const SurfaceValues& surface, const CollisionInfo* collision, bool dynamic,
        const float* scale, PhysicsShapeDesc& shape) const
    {
        shape = {};
        if (!collision)
            return false;
        const bool mesh = collider.Mode == ColliderMeshMode::TriangleMesh && !dynamic && collision->MeshTriangleCount > 0;
        if (mesh)
        {
            shape.Shape = PhysicsShapeType::Mesh;
            shape.Points = collision->MeshVertices;
            shape.PointCount = collision->MeshVertexCount;
            shape.Indices = collision->MeshIndices;
            shape.TriangleCount = collision->MeshTriangleCount;
        }
        else
        {
            shape.Shape = PhysicsShapeType::ConvexHull;
            shape.Points = collision->HullPoints;
            shape.PointCount = collision->HullPointCount;
        }
        if (!shape.Points || shape.PointCount < 4)
            return false;
        shape.ShapeKey = (collider.Mesh.Hi * 31u + collider.Mesh.Lo) ^ (collider.MeshItem.Hi * 17u + collider.MeshItem.Lo)
            ^ static_cast<uint64_t>(reinterpret_cast<uintptr_t>(collision)) ^ (mesh ? 0x9e37'79b9ull : 0ull);
        shape.Density = surface.Density;
        for (int c = 0; c < 3; ++c)
            shape.Position[c] = collider.Center[c] * scale[c];
        EulerToQuat(collider.Rotation, shape.Rotation);
        std::memcpy(shape.Scale, scale, sizeof(shape.Scale));
        shape.Friction = surface.Friction;
        shape.Restitution = surface.Restitution;
        shape.FrictionCombine = surface.FrictionCombine;
        shape.RestitutionCombine = surface.RestitutionCombine;
        return true;
    }

    bool PhysicsSystemImpl::BuildBody(ActorID actor, Body& body, const ActorColliders& colliders, const SurfaceValues* surfaces, const CollisionInfo* collision,
        const RigidBodyData* rigidBody, const float* position, const float* rotation, const float* scale)
    {
        body.HasRigidBody = rigidBody != nullptr;
        body.MotionType = rigidBody ? rigidBody->MotionType : PhysicsMotionType::Static;
        body.RigidBody = rigidBody ? *rigidBody : RigidBodyData{};
        body.Colliders = colliders;
        body.Surfaces[0] = surfaces[0];
        body.Surfaces[1] = surfaces[1];
        body.Collision = collision;
        body.Layer = (colliders.HasShape ? colliders.Shape.Layer : colliders.Mesh.Layer) % PhysicsLayerCount;
        std::memcpy(body.Scale, scale, sizeof(body.Scale));
        std::memcpy(body.Position, position, sizeof(body.Position));
        std::memcpy(body.Rotation, rotation, sizeof(body.Rotation));

        PhysicsShapeDesc shapes[2];
        uint32_t shapeCount = 0;
        if (colliders.HasShape && FillPrimitive(colliders.Shape, surfaces[0], scale, shapes[shapeCount]))
            body.ShapeKinds[shapeCount++] = PhysicsColliderKind::Shape;
        if (colliders.HasMesh && FillMesh(colliders.Mesh, surfaces[1], collision, body.MotionType == PhysicsMotionType::Dynamic, scale, shapes[shapeCount]))
            body.ShapeKinds[shapeCount++] = PhysicsColliderKind::Mesh;
        if (shapeCount == 0)
            return false;
        const PhysicsShapeDesc& first = shapes[0];

        PhysicsBodyDesc desc = {};
        desc.Size = sizeof(PhysicsBodyDesc);
        desc.MotionType = body.MotionType;
        desc.BodyFlags = rigidBody ? rigidBody->Flags : RigidBodyFlags::None;
        desc.Shape = first.Shape;
        desc.ShapeFlags = colliders.HasShape ? colliders.Shape.Flags : colliders.Mesh.Flags;
        desc.Layer = body.Layer;
        std::memcpy(desc.HalfExtents, first.HalfExtents, sizeof(desc.HalfExtents));
        desc.Radius = first.Radius;
        desc.HalfHeight = first.HalfHeight;
        std::memcpy(desc.ShapeOffset, first.Position, sizeof(desc.ShapeOffset));
        std::memcpy(desc.Position, position, sizeof(desc.Position));
        std::memcpy(desc.Rotation, rotation, sizeof(desc.Rotation));
        desc.Mass = rigidBody ? (std::max)(rigidBody->Mass, 0.0f) : 0.0f;
        desc.LinearDamping = rigidBody ? (std::max)(rigidBody->LinearDamping, 0.0f) : 0.0f;
        desc.AngularDamping = rigidBody ? (std::max)(rigidBody->AngularDamping, 0.0f) : 0.0f;
        desc.GravityFactor = rigidBody ? rigidBody->GravityFactor : 1.0f;
        desc.Friction = first.Friction;
        desc.Restitution = first.Restitution;
        desc.Density = first.Density;
        desc.UserData = actor;
        desc.Shapes = shapes;
        desc.ShapeCount = shapeCount;

        body.Id = _backend->CreateBody(&desc);
        return body.Id != 0;
    }

    void PhysicsSystemImpl::Sync(float fixedDt, bool simulate)
    {
        ++_serial;
        int32_t added = 0;
        std::vector<std::pair<ActorID, ActorColliders>> pending;
        std::unordered_map<ActorID, size_t> index;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* shapes = static_cast<const ColliderShapeData*>(_registry->GetDenseActive(_colliderShapeType, &owners, &count));
        pending.reserve(count);
        for (uint32_t i = 0; i < count && shapes; ++i)
        {
            index[owners[i]] = pending.size();
            ActorColliders colliders;
            colliders.HasShape = true;
            colliders.Shape = shapes[i];
            pending.emplace_back(owners[i], colliders);
        }
        const auto* meshes = static_cast<const ColliderMeshData*>(_registry->GetDenseActive(_colliderMeshType, &owners, &count));
        for (uint32_t i = 0; i < count && meshes; ++i)
        {
            auto found = index.find(owners[i]);
            if (found == index.end())
            {
                index[owners[i]] = pending.size();
                pending.emplace_back(owners[i], ActorColliders{});
                found = index.find(owners[i]);
            }
            ActorColliders& colliders = pending[found->second].second;
            colliders.HasMesh = true;
            colliders.Mesh = meshes[i];
        }
        for (MaterialUse& use : _materials)
            use.Seen = false;

        for (const auto& [actor, colliders] : pending)
        {
            const auto* rigidBodyPtr = static_cast<const RigidBodyData*>(_registry->Get(_rigidBodyType, actor));
            if (rigidBodyPtr && (static_cast<uint32_t>(rigidBodyPtr->Flags) & static_cast<uint32_t>(RigidBodyFlags::Disabled)) != 0)
                continue;
            const RigidBodyData rigidBodyCopy = rigidBodyPtr ? *rigidBodyPtr : RigidBodyData{};
            const RigidBodyData* rigidBody = rigidBodyPtr ? &rigidBodyCopy : nullptr;

            float position[3];
            float rotation[4];
            float scale[3];
            ReadWorld(actor, position, rotation, scale);
            SurfaceValues surfaces[2];
            float transmission[2][3] = {};
            if (colliders.HasShape)
                surfaces[0] = ResolveSurface(colliders.Shape.Material, transmission[0]);
            if (colliders.HasMesh)
                surfaces[1] = ResolveSurface(colliders.Mesh.Material, transmission[1]);
            const CollisionInfo* collision = colliders.HasMesh ? UseCollision(colliders.Mesh) : nullptr;

            auto found = _bodies.find(actor);
            bool rebuild = found == _bodies.end()
                || found->second.HasRigidBody != (rigidBody != nullptr)
                || (rigidBody && std::memcmp(&found->second.RigidBody, rigidBody, sizeof(RigidBodyData)) != 0)
                || found->second.Colliders.HasShape != colliders.HasShape
                || found->second.Colliders.HasMesh != colliders.HasMesh
                || std::memcmp(found->second.Surfaces, surfaces, sizeof(surfaces)) != 0
                || found->second.Collision != collision
                || !Near(found->second.Scale, scale, 3, ScaleEpsilon);
            if (!rebuild && colliders.HasShape)
                rebuild = std::memcmp(&found->second.Colliders.Shape, &colliders.Shape, sizeof(ColliderShapeData)) != 0;
            if (!rebuild && colliders.HasMesh)
                rebuild = std::memcmp(&found->second.Colliders.Mesh, &colliders.Mesh, sizeof(ColliderMeshData)) != 0;
            if (rebuild)
            {
                if (found != _bodies.end() && found->second.Id != 0)
                    _backend->DestroyBody(found->second.Id);
                Body& body = _bodies[actor];
                body = Body();
                if (BuildBody(actor, body, colliders, surfaces, collision, rigidBody, position, rotation, scale))
                    ++added;
                std::memcpy(body.Transmission, transmission, sizeof(transmission));
                body.Seen = _serial;
                continue;
            }

            Body& body = found->second;
            std::memcpy(body.Transmission, transmission, sizeof(transmission));
            body.Seen = _serial;
            if (body.Id == 0 || (Near(body.Position, position, 3, PoseEpsilon) && SameRotation(body.Rotation, rotation)))
                continue;
            if (simulate && body.MotionType == PhysicsMotionType::Kinematic)
                _backend->MoveKinematic(body.Id, position, rotation, fixedDt);
            else
                _backend->SetBodyPose(body.Id, position, rotation);
            std::memcpy(body.Position, position, sizeof(body.Position));
            std::memcpy(body.Rotation, rotation, sizeof(body.Rotation));
        }

        for (auto it = _bodies.begin(); it != _bodies.end();)
        {
            if (it->second.Seen != _serial)
            {
                if (it->second.Id != 0)
                    _backend->DestroyBody(it->second.Id);
                it = _bodies.erase(it);
            }
            else
            {
                ++it;
            }
        }

        ReleaseMaterials(true);
        if (added >= OptimizeAfterAdds)
            _backend->OptimizeBroadPhase();
    }

    void PhysicsSystemImpl::CollectZones()
    {
        _zones.clear();
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* zones = static_cast<const PhysicsZoneData*>(_registry->GetDenseActive(_zoneType, &owners, &count));
        for (uint32_t i = 0; i < count && zones; ++i)
        {
            if (zones[i].Weight <= 0.0f)
                continue;
            Zone zone;
            zone.Data = zones[i];
            float scale[3] = { 1.0f, 1.0f, 1.0f };
            TransformData world;
            if (_transforms && _transforms->Has(owners[i]) && _transforms->GetWorld(owners[i], &world))
            {
                const float x = world.Rotation[0], y = world.Rotation[1], z = world.Rotation[2], w = world.Rotation[3];
                const float axes[9] = {
                    1.0f - 2.0f * (y * y + z * z), 2.0f * (x * y + w * z), 2.0f * (x * z - w * y),
                    2.0f * (x * y - w * z), 1.0f - 2.0f * (x * x + z * z), 2.0f * (y * z + w * x),
                    2.0f * (x * z + w * y), 2.0f * (y * z - w * x), 1.0f - 2.0f * (x * x + y * y),
                };
                std::memcpy(zone.Axes, axes, sizeof(axes));
                for (int c = 0; c < 3; ++c)
                {
                    zone.Center[c] = world.Position[c];
                    scale[c] = std::fabs(world.Scale[c]);
                }
            }
            for (int c = 0; c < 3; ++c)
                zone.Extents[c] = std::fabs(zone.Data.Size[c]) * 0.5f * scale[c];
            if (zone.Data.Shape == PhysicsZoneShape::Sphere)
                zone.Extents[0] = std::fabs(zone.Data.Size[0]) * 0.5f * (std::max)({ scale[0], scale[1], scale[2] });
            _zones.push_back(zone);
        }
        std::stable_sort(_zones.begin(), _zones.end(), [](const Zone& a, const Zone& b) { return a.Data.Priority < b.Data.Priority; });
    }

    PhysicsSystemImpl::ZoneBlend PhysicsSystemImpl::BlendZones(const float* position, uint32_t layer) const
    {
        ZoneBlend blend;
        std::memcpy(blend.Gravity, _settings.Gravity, sizeof(blend.Gravity));
        for (const Zone& zone : _zones)
        {
            if (zone.Data.LayerMask != 0 && (zone.Data.LayerMask & LayerBit(layer)) == 0)
                continue;
            const float d[3] = { position[0] - zone.Center[0], position[1] - zone.Center[1], position[2] - zone.Center[2] };
            float outside = 0.0f;
            if (zone.Data.Shape == PhysicsZoneShape::Box)
            {
                float sum = 0.0f;
                for (int axis = 0; axis < 3; ++axis)
                {
                    const float* a = zone.Axes + axis * 3;
                    const float past = (std::max)(std::fabs(d[0] * a[0] + d[1] * a[1] + d[2] * a[2]) - zone.Extents[axis], 0.0f);
                    sum += past * past;
                }
                outside = std::sqrt(sum);
            }
            else if (zone.Data.Shape == PhysicsZoneShape::Sphere)
            {
                outside = (std::max)(std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) - zone.Extents[0], 0.0f);
            }
            float influence = 1.0f;
            if (outside > 0.0f)
                influence = zone.Data.BlendDistance > 0.0f && outside < zone.Data.BlendDistance ? 1.0f - outside / zone.Data.BlendDistance : 0.0f;
            const float t = (std::min)(zone.Data.Weight, 1.0f) * influence;
            if (t <= 0.0f)
                continue;
            const uint32_t flags = static_cast<uint32_t>(zone.Data.Flags);
            if (flags & (static_cast<uint32_t>(PhysicsZoneFlags::OverrideGravity) | static_cast<uint32_t>(PhysicsZoneFlags::PointGravity)))
            {
                float target[3] = { zone.Data.Gravity[0], zone.Data.Gravity[1], zone.Data.Gravity[2] };
                if (flags & static_cast<uint32_t>(PhysicsZoneFlags::PointGravity))
                {
                    const float strength = std::sqrt(target[0] * target[0] + target[1] * target[1] + target[2] * target[2]);
                    const float distance = std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
                    for (int c = 0; c < 3; ++c)
                        target[c] = distance > 1e-4f ? -d[c] / distance * strength : 0.0f;
                }
                for (int c = 0; c < 3; ++c)
                    blend.Gravity[c] += (target[c] - blend.Gravity[c]) * t;
            }
            blend.LinearDrag += ((std::max)(zone.Data.LinearDrag, 0.0f) - blend.LinearDrag) * t;
            blend.AngularDrag += ((std::max)(zone.Data.AngularDrag, 0.0f) - blend.AngularDrag) * t;
            for (int c = 0; c < 3; ++c)
                blend.Wind[c] += (zone.Data.Wind[c] - blend.Wind[c]) * t;
        }
        return blend;
    }

    void PhysicsSystemImpl::ApplyZones(float fixedDt)
    {
        CollectZones();
        if (_zones.empty())
            return;
        for (auto& [actor, body] : _bodies)
        {
            if (body.Id == 0 || body.MotionType != PhysicsMotionType::Dynamic || !_backend->IsBodyActive(body.Id))
                continue;
            float position[3];
            float rotation[4];
            if (!_backend->GetBodyPose(body.Id, position, rotation))
                continue;
            const ZoneBlend blend = BlendZones(position, body.Layer);
            const float factor = body.HasRigidBody ? body.RigidBody.GravityFactor : 1.0f;
            float acceleration[3];
            bool push = false;
            for (int c = 0; c < 3; ++c)
            {
                acceleration[c] = (blend.Gravity[c] - _settings.Gravity[c]) * factor + blend.Wind[c];
                push |= std::fabs(acceleration[c]) > 1e-5f;
            }
            if (push)
                _backend->AddForce(body.Id, acceleration, PhysicsForceMode::Acceleration);
            if (blend.LinearDrag > 0.0f)
            {
                float velocity[3];
                _backend->GetLinearVelocity(body.Id, velocity);
                const float keep = (std::max)(1.0f - blend.LinearDrag * fixedDt, 0.0f);
                for (float& v : velocity)
                    v *= keep;
                _backend->SetLinearVelocity(body.Id, velocity);
            }
            if (blend.AngularDrag > 0.0f)
            {
                float velocity[3];
                _backend->GetAngularVelocity(body.Id, velocity);
                const float keep = (std::max)(1.0f - blend.AngularDrag * fixedDt, 0.0f);
                for (float& v : velocity)
                    v *= keep;
                _backend->SetAngularVelocity(body.Id, velocity);
            }
        }
    }

    void PhysicsSystemImpl::GetGravityAt(const float* position, uint32_t layer, float* gravity)
    {
        if (!position || !gravity)
            return;
        if (_registry)
            CollectZones();
        const ZoneBlend blend = BlendZones(position, layer % PhysicsLayerCount);
        std::memcpy(gravity, blend.Gravity, sizeof(blend.Gravity));
    }

    void PhysicsSystemImpl::WriteBack()
    {
        for (auto& [actor, body] : _bodies)
        {
            if (body.Id == 0 || body.MotionType != PhysicsMotionType::Dynamic || !_backend->IsBodyActive(body.Id))
                continue;
            float position[3];
            float rotation[4];
            if (!_backend->GetBodyPose(body.Id, position, rotation))
                continue;
            std::memcpy(body.Position, position, sizeof(body.Position));
            std::memcpy(body.Rotation, rotation, sizeof(body.Rotation));
            if (!_transforms || !_transforms->Has(actor))
                continue;
            TransformData world = {};
            std::memcpy(world.Position, position, sizeof(world.Position));
            std::memcpy(world.Rotation, rotation, sizeof(world.Rotation));
            std::memcpy(world.Scale, body.Scale, sizeof(world.Scale));
            _transforms->SetWorld(actor, &world);
        }
    }

    void PhysicsSystemImpl::DrainContacts()
    {
        if (_drain.empty())
            _drain.resize(256);
        for (;;)
        {
            const int32_t drained = _backend->DrainContacts(_drain.data(), static_cast<int32_t>(_drain.size()));
            for (int32_t i = 0; i < drained; ++i)
            {
                const PhysicsBackendContact& c = _drain[i];
                PhysicsContact contact = {};
                contact.A = c.UserDataA;
                contact.B = c.UserDataB;
                contact.Event = c.Event;
                std::memcpy(contact.Point, c.Point, sizeof(contact.Point));
                std::memcpy(contact.Normal, c.Normal, sizeof(contact.Normal));
                _contacts.push_back(contact);
            }
            if (drained < static_cast<int32_t>(_drain.size()))
                break;
        }
    }

    void PhysicsSystemImpl::DestroyBodies()
    {
        if (_backend)
            for (auto& [actor, body] : _bodies)
                if (body.Id != 0)
                    _backend->DestroyBody(body.Id);
        _bodies.clear();
    }

    void PhysicsSystemImpl::ResetWorld()
    {
        DestroyBodies();
        _contacts.clear();
    }

    void PhysicsSystemImpl::SetGravity(const float* xyz)
    {
        if (!xyz)
            return;
        std::memcpy(_settings.Gravity, xyz, sizeof(_settings.Gravity));
        if (_backend)
            _backend->SetGravity(_settings.Gravity);
    }

    void PhysicsSystemImpl::GetGravity(float* xyz) const
    {
        if (xyz)
            std::memcpy(xyz, _settings.Gravity, sizeof(_settings.Gravity));
    }

    void PhysicsSystemImpl::SetLayerCollision(uint32_t a, uint32_t b, bool collide)
    {
        a %= PhysicsLayerCount;
        b %= PhysicsLayerCount;
        if (collide)
        {
            _settings.CollisionMatrix[a] |= LayerBit(b);
            _settings.CollisionMatrix[b] |= LayerBit(a);
        }
        else
        {
            _settings.CollisionMatrix[a] &= ~LayerBit(b);
            _settings.CollisionMatrix[b] &= ~LayerBit(a);
        }
        if (_backend)
            _backend->SetLayerCollision(a, b, collide);
    }

    bool PhysicsSystemImpl::GetLayerCollision(uint32_t a, uint32_t b) const
    {
        return (_settings.CollisionMatrix[a % PhysicsLayerCount] & LayerBit(b)) != 0;
    }

    namespace
    {
        bool MakeRay(const float* direction, float maxDistance, float* ray)
        {
            if (!direction || maxDistance <= 0.0f)
                return false;
            const float length = std::sqrt(direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2]);
            if (length <= 0.0f)
                return false;
            for (int i = 0; i < 3; ++i)
                ray[i] = direction[i] / length * maxDistance;
            return true;
        }
    }

    PhysicsHit PhysicsSystemImpl::ToHit(const PhysicsBackendHit& hit) const
    {
        PhysicsHit out = {};
        out.Actor = hit.UserData;
        std::memcpy(out.Point, hit.Point, sizeof(out.Point));
        std::memcpy(out.Normal, hit.Normal, sizeof(out.Normal));
        out.Distance = hit.Distance;
        const auto found = _bodies.find(out.Actor);
        if (found != _bodies.end() && hit.ShapeIndex < 2)
            out.Collider = found->second.ShapeKinds[hit.ShapeIndex];
        return out;
    }

    bool PhysicsSystemImpl::RayCast(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* hit)
    {
        float ray[3];
        if (!_backend || !origin || !MakeRay(direction, maxDistance, ray))
            return false;
        PhysicsBackendHit result = {};
        if (!_backend->RayCast(origin, ray, layerMask, &result))
            return false;
        if (hit)
            *hit = ToHit(result);
        return true;
    }

    int32_t PhysicsSystemImpl::RayCastAll(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* out, int32_t capacity)
    {
        float ray[3];
        if (!_backend || !origin || !MakeRay(direction, maxDistance, ray))
            return 0;
        const int32_t room = out ? (std::max)(capacity, 0) : 0;
        _hits.resize(static_cast<size_t>(room));
        const int32_t total = _backend->RayCastAll(origin, ray, layerMask, _hits.data(), room);
        for (int32_t i = 0; i < (std::min)(total, room); ++i)
            out[i] = ToHit(_hits[i]);
        return total;
    }

    bool PhysicsSystemImpl::GetTransmission(ActorID actor, PhysicsColliderKind collider, float* transmission) const
    {
        const auto found = _bodies.find(actor);
        const auto kind = static_cast<uint32_t>(collider);
        if (found == _bodies.end() || !transmission || kind > 1 || !(kind == 0 ? found->second.Colliders.HasShape : found->second.Colliders.HasMesh))
            return false;
        std::memcpy(transmission, found->second.Transmission[kind], sizeof(found->second.Transmission[kind]));
        return true;
    }

    int32_t PhysicsSystemImpl::OverlapSphere(const float* center, float radius, uint32_t layerMask, ActorID* out, int32_t capacity)
    {
        if (!_backend || !center || radius <= 0.0f)
            return 0;
        return _backend->OverlapSphere(center, radius, layerMask, out, out ? capacity : 0);
    }

    PhysicsSystemImpl::Body* PhysicsSystemImpl::FindDynamic(ActorID actor)
    {
        if (!_backend)
            return nullptr;
        auto found = _bodies.find(actor);
        if (found == _bodies.end() || found->second.Id == 0 || found->second.MotionType != PhysicsMotionType::Dynamic)
            return nullptr;
        return &found->second;
    }

    bool PhysicsSystemImpl::AddForce(ActorID actor, const float* force, PhysicsForceMode mode)
    {
        Body* body = force ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->AddForce(body->Id, force, mode);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::AddTorque(ActorID actor, const float* torque, PhysicsForceMode mode)
    {
        Body* body = torque ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->AddTorque(body->Id, torque, mode);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::SetLinearVelocity(ActorID actor, const float* velocity)
    {
        Body* body = velocity ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->SetLinearVelocity(body->Id, velocity);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::GetLinearVelocity(ActorID actor, float* velocity)
    {
        Body* body = velocity ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->GetLinearVelocity(body->Id, velocity);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::SetAngularVelocity(ActorID actor, const float* velocity)
    {
        Body* body = velocity ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->SetAngularVelocity(body->Id, velocity);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::GetAngularVelocity(ActorID actor, float* velocity)
    {
        Body* body = velocity ? FindDynamic(actor) : nullptr;
        if (body)
            _backend->GetAngularVelocity(body->Id, velocity);
        return body != nullptr;
    }

    bool PhysicsSystemImpl::Teleport(ActorID actor)
    {
        if (!_backend)
            return false;
        auto found = _bodies.find(actor);
        if (found == _bodies.end() || found->second.Id == 0)
            return false;
        float position[3];
        float rotation[4];
        float scale[3];
        ReadWorld(actor, position, rotation, scale);
        _backend->SetBodyPose(found->second.Id, position, rotation);
        std::memcpy(found->second.Position, position, sizeof(position));
        std::memcpy(found->second.Rotation, rotation, sizeof(rotation));
        return true;
    }

    int32_t PhysicsSystemImpl::ReadContacts(PhysicsContact* out, int32_t capacity) const
    {
        const int32_t total = static_cast<int32_t>(_contacts.size());
        if (out && capacity > 0)
            std::memcpy(out, _contacts.data(), sizeof(PhysicsContact) * static_cast<size_t>((std::min)(capacity, total)));
        return total;
    }

    int32_t PhysicsSystemImpl::GetBodyCount() const
    {
        return _backend ? _backend->GetBodyCount() : 0;
    }

    int32_t PhysicsSystemImpl::GetActiveBodyCount() const
    {
        return _backend ? _backend->GetActiveBodyCount() : 0;
    }
}
