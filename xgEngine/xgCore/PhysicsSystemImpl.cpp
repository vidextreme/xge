// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "PhysicsSystemImpl.h"
#include "ArchetypeDriveSystemImpl.h"
#include "xgModules.h"
#include "xgSceneGraph.h"
#include "xgScriptEngine.h"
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
        constexpr float PoseEpsilon = 1e-4f;
        constexpr float ScaleEpsilon = 1e-4f;
        constexpr float DefaultDensity = 1000.0f;
        constexpr float DefaultFriction = 0.5f;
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
            const float side = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3] < 0.0f ? -1.0f : 1.0f;
            const float same[4] = { b[0] * side, b[1] * side, b[2] * side, b[3] * side };
            return Near(a, same, 4, PoseEpsilon);
        }

        float Positive(float value, float fallback)
        {
            return value > 0.0f ? value : fallback;
        }

        uint32_t LayerBit(uint32_t layer)
        {
            return 1u << (layer % PhysicsLayerCount);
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
        _objects.clear();
        ReleaseMaterials(false);
        _resources = resources;
        _archetypeType = 0;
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

    const CollisionInfo* PhysicsSystemImpl::CollisionOf(const ResourceGUID& model, const ResourceGUID& item)
    {
        return static_cast<const CollisionInfo*>(UseResource(_collisionType, model, item));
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

    PhysicsSurface PhysicsSystemImpl::SurfaceOf(const ResourceGUID& materialGuid)
    {
        PhysicsSurface surface;
        const PhysicsMaterialInfo* material = UseMaterial(materialGuid);
        if (!material && IsZero(materialGuid))
            material = UseMaterial(_settings.DefaultMaterial);
        std::memcpy(surface.Transmission, material ? material->Transmission : GenericTransmission, sizeof(GenericTransmission));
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
        _create = reinterpret_cast<XG_CreatePhysicsBackendFunc>(GetSymbol(_module, "XG_CreatePhysicsBackend"));
        _destroy = reinterpret_cast<XG_DestroyPhysicsBackendFunc>(GetSymbol(_module, "XG_DestroyPhysicsBackend"));
        if (!_create || !_destroy)
        {
            xg::Log(MessageType::Error, "[Physics] %s has no XG_CreatePhysicsBackend/XG_DestroyPhysicsBackend export", path);
            UnloadBackend();
            return false;
        }
        _backend = _create(_jobs);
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
        if (_backend)
            PushSettings(_backend);
        for (const auto& [id, simulation] : _simulations)
            PushSettings(simulation->GetBackend());
    }

    void PhysicsSystemImpl::PushSettings(PhysicsBackend* backend) const
    {
        backend->SetGravity(_settings.Gravity);
        for (uint32_t a = 0; a < PhysicsLayerCount; ++a)
            for (uint32_t b = a; b < PhysicsLayerCount; ++b)
                backend->SetLayerCollision(a, b, (_settings.CollisionMatrix[a] & LayerBit(b)) != 0);
        backend->SetSolverSteps(_settings.VelocitySteps, _settings.PositionSteps, _settings.AllowSleep != 0);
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
        ClearObjects();
        _simulations.clear();
        _bodies.clear();
        _contacts.clear();
        if (_backend && _destroy)
            _destroy(_backend);
        _backend = nullptr;
        _create = nullptr;
        _destroy = nullptr;
        _backendName.clear();
        if (_module)
            UnloadModule(_module);
        _module = nullptr;
    }

    void PhysicsSystemImpl::SmoothActor(ActorID actor, const TransformData& last, const TransformData& exact, float alpha)
    {
        TransformData world = {};
        if (!_transforms || !_transforms->Has(actor) || !_transforms->GetWorld(actor, &world)
            || !Near(world.Position, exact.Position, 3, PoseEpsilon) || !SameRotation(world.Rotation, exact.Rotation))
            return;
        SmoothedActor entry = { actor, exact, exact };
        float dot = 0.0f;
        for (int i = 0; i < 4; ++i)
            dot += last.Rotation[i] * exact.Rotation[i];
        const float side = dot < 0.0f ? -1.0f : 1.0f;
        float length = 0.0f;
        for (int i = 0; i < 3; ++i)
            entry.Shown.Position[i] = last.Position[i] + (exact.Position[i] - last.Position[i]) * alpha;
        for (int i = 0; i < 4; ++i)
        {
            entry.Shown.Rotation[i] = last.Rotation[i] * side + (exact.Rotation[i] - last.Rotation[i] * side) * alpha;
            length += entry.Shown.Rotation[i] * entry.Shown.Rotation[i];
        }
        if (length < 1.0e-6f)
            return;
        for (float& part : entry.Shown.Rotation)
            part /= std::sqrt(length);
        std::memcpy(entry.Exact.Scale, world.Scale, sizeof(world.Scale));
        std::memcpy(entry.Shown.Scale, world.Scale, sizeof(world.Scale));
        _transforms->SetWorld(actor, &entry.Shown);
        _smoothed.push_back(entry);
    }

    void PhysicsSystemImpl::Smooth(float alpha)
    {
        if (alpha >= 1.0f || !_transforms)
            return;
        TransformData last = {};
        TransformData exact = {};
        for (const auto& [actor, body] : _bodies)
        {
            if (body.Id == 0 || body.MotionType != PhysicsMotionType::Dynamic
                || (std::memcmp(body.LastPosition, body.Position, sizeof(body.Position)) == 0 && std::memcmp(body.LastRotation, body.Rotation, sizeof(body.Rotation)) == 0))
                continue;
            std::memcpy(last.Position, body.LastPosition, sizeof(last.Position));
            std::memcpy(last.Rotation, body.LastRotation, sizeof(last.Rotation));
            std::memcpy(exact.Position, body.Position, sizeof(exact.Position));
            std::memcpy(exact.Rotation, body.Rotation, sizeof(exact.Rotation));
            SmoothActor(actor, last, exact, alpha);
        }
        for (auto& [actor, entry] : _objects)
        {
            if (entry.Moving)
                SmoothActor(actor, entry.LastPose, entry.Pose, alpha);
            if (entry.Bodies && entry.Bodies->SmoothNodes(alpha))
                _movedObjects.push_back(actor);
        }
    }

    void PhysicsSystemImpl::BeginFrame()
    {
        for (const SmoothedActor& entry : _smoothed)
        {
            TransformData world = {};
            if (_transforms && _transforms->Has(entry.Actor) && _transforms->GetWorld(entry.Actor, &world)
                && Near(world.Position, entry.Shown.Position, 3, PoseEpsilon) && SameRotation(world.Rotation, entry.Shown.Rotation))
                _transforms->SetWorld(entry.Actor, &entry.Exact);
        }
        _smoothed.clear();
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

    bool PhysicsSystemImpl::BuildBody(ActorID actor, Body& body, const ActorColliders& colliders, const PhysicsSurface* surfaces, const CollisionInfo* collision,
        const RigidBodyData* rigidBody, uint32_t layer, const float* position, const float* rotation, const float* scale)
    {
        body.HasRigidBody = rigidBody != nullptr;
        body.MotionType = rigidBody ? rigidBody->MotionType : PhysicsMotionType::Static;
        body.RigidBody = rigidBody ? *rigidBody : RigidBodyData{};
        body.Colliders = colliders;
        body.Surfaces[0] = surfaces[0];
        body.Surfaces[1] = surfaces[1];
        body.Collision = collision;
        body.Layer = layer % PhysicsLayerCount;
        std::memcpy(body.Scale, scale, sizeof(body.Scale));
        std::memcpy(body.Position, position, sizeof(body.Position));
        std::memcpy(body.Rotation, rotation, sizeof(body.Rotation));
        std::memcpy(body.LastPosition, position, sizeof(body.LastPosition));
        std::memcpy(body.LastRotation, rotation, sizeof(body.LastRotation));

        PhysicsShapeDesc shapes[2];
        uint32_t shapeCount = 0;
        if (colliders.HasShape && FillPrimitiveShape(colliders.Shape, surfaces[0], scale, shapes[shapeCount]))
            body.ShapeKinds[shapeCount++] = PhysicsColliderKind::Shape;
        if (colliders.HasMesh && FillMeshShape(colliders.Mesh, surfaces[1], collision, body.MotionType == PhysicsMotionType::Dynamic, scale, shapes[shapeCount]))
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
        _rebuilt.clear();
        const SceneGraph* graph = _engine ? _engine->GetSubsystem<SceneGraph>(_ownerModuleId) : nullptr;
        const uint64_t traitsVersion = graph ? graph->GetTraitsVersion() : 0;
        const bool layersChanged = traitsVersion != _traitsVersion;
        _traitsVersion = traitsVersion;
        for (const auto& [id, simulation] : _simulations)
            simulation->Touch(*this);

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
            PhysicsSurface surfaces[2];
            if (colliders.HasShape)
                surfaces[0] = SurfaceOf(colliders.Shape.Material);
            if (colliders.HasMesh)
                surfaces[1] = SurfaceOf(colliders.Mesh.Material);
            const CollisionInfo* collision = colliders.HasMesh ? CollisionOf(colliders.Mesh.Mesh, colliders.Mesh.MeshItem) : nullptr;

            auto found = _bodies.find(actor);
            bool rebuild = found == _bodies.end()
                || found->second.HasRigidBody != (rigidBody != nullptr)
                || (rigidBody && std::memcmp(&found->second.RigidBody, rigidBody, sizeof(RigidBodyData)) != 0)
                || found->second.Colliders.HasShape != colliders.HasShape
                || found->second.Colliders.HasMesh != colliders.HasMesh
                || !SameSurface(found->second.Surfaces[0], surfaces[0])
                || !SameSurface(found->second.Surfaces[1], surfaces[1])
                || found->second.Collision != collision
                || !Near(found->second.Scale, scale, 3, ScaleEpsilon);
            if (!rebuild && colliders.HasShape)
                rebuild = std::memcmp(&found->second.Colliders.Shape, &colliders.Shape, sizeof(ColliderShapeData)) != 0;
            if (!rebuild && colliders.HasMesh)
                rebuild = std::memcmp(&found->second.Colliders.Mesh, &colliders.Mesh, sizeof(ColliderMeshData)) != 0;
            const bool moveLayer = !rebuild && layersChanged && found->second.Layer != (graph ? graph->GetLayer(actor) % PhysicsLayerCount : 0);
            if (rebuild || moveLayer)
            {
                float linear[3] = {};
                float angular[3] = {};
                const bool keepsMoving = moveLayer && found->second.Id != 0 && found->second.MotionType == PhysicsMotionType::Dynamic;
                if (keepsMoving)
                {
                    _backend->GetLinearVelocity(found->second.Id, linear);
                    _backend->GetAngularVelocity(found->second.Id, angular);
                }
                if (found != _bodies.end() && found->second.Id != 0)
                    _backend->DestroyBody(found->second.Id);
                Body& body = _bodies[actor];
                body = Body();
                if (BuildBody(actor, body, colliders, surfaces, collision, rigidBody, graph ? graph->GetLayer(actor) : 0, position, rotation, scale))
                {
                    ++added;
                    if (keepsMoving)
                    {
                        _backend->SetLinearVelocity(body.Id, linear);
                        _backend->SetAngularVelocity(body.Id, angular);
                    }
                }
                _rebuilt.push_back(actor);
                body.Seen = _serial;
                continue;
            }

            Body& body = found->second;
            std::memcpy(body.Surfaces, surfaces, sizeof(surfaces));
            body.Seen = _serial;
            if (body.Id == 0 || (Near(body.Position, position, 3, PoseEpsilon) && SameRotation(body.Rotation, rotation)))
                continue;
            if (simulate && body.MotionType == PhysicsMotionType::Kinematic)
                _backend->MoveKinematic(body.Id, position, rotation, fixedDt);
            else
                _backend->SetBodyPose(body.Id, position, rotation);
            std::memcpy(body.Position, position, sizeof(body.Position));
            std::memcpy(body.Rotation, rotation, sizeof(body.Rotation));
            std::memcpy(body.LastPosition, position, sizeof(body.LastPosition));
            std::memcpy(body.LastRotation, rotation, sizeof(body.LastRotation));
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

        added += SyncObjects(fixedDt, simulate);
        ReleaseMaterials(true);
        if (added >= OptimizeAfterAdds)
            _backend->OptimizeBroadPhase();
    }

    int32_t PhysicsSystemImpl::SyncObjects(float fixedDt, bool simulate)
    {
        int32_t added = 0;
        if (_archetypeType == 0 && _resources)
            _archetypeType = _resources->FindType(ArchetypeResourceType);
        const DataTypeID driverType = _registry->FindType(ArchetypeDriverDataKey);
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* dense = driverType != 0 && _archetypeType != 0
            ? static_cast<const ArchetypeDriverData*>(_registry->GetDenseActive(driverType, &owners, &count)) : nullptr;
        for (uint32_t i = 0; dense && i < count; ++i)
        {
            const ActorID actor = owners[i];
            const auto* object = static_cast<const ArchetypeResourceData*>(UseResource(_archetypeType, dense[i].Archetype, {}));
            if (!object || object->Physics.Bodies.empty())
                continue;
            TransformData world = {};
            ReadWorld(actor, world.Position, world.Rotation, world.Scale);
            ObjectBodies& entry = _objects[actor];
            if (!entry.Bodies)
                entry.Bodies = std::make_unique<ArchetypeBodies>(_backend, actor);
            entry.Seen = _serial;
            ArchetypeBodies& bodies = *entry.Bodies;
            const bool built = bodies.Update(*object, world, *this);
            added += static_cast<int32_t>(built);
            const auto own = _bodies.find(actor);
            if (own != _bodies.end() && own->second.Id != 0
                && (built || std::find(_rebuilt.begin(), _rebuilt.end(), actor) != _rebuilt.end()))
                bodies.ForEachBody([&](uint32_t id) { _backend->IgnoreCollision(own->second.Id, id); });
            if (simulate)
            {
                bodies.Follow(world, fixedDt);
                if (_archetypes)
                    MoveScripted(actor, bodies, fixedDt);
            }
            else if (bodies.IsSimulated())
            {
                bodies.MoveWith(world);
            }
            else
            {
                bodies.Place(world);
            }
        }
        for (auto it = _objects.begin(); it != _objects.end();)
        {
            if (it->second.Seen == _serial)
            {
                ++it;
                continue;
            }
            _movedObjects.push_back(it->first);
            it = _objects.erase(it);
        }
        return added;
    }

    void PhysicsSystemImpl::MoveScripted(ActorID owner, ArchetypeBodies& bodies, float fixedDt)
    {
        bool moved = false;
        _archetypes->ForEachCompositionActor(owner, [&](int32_t node, ActorID actor)
        {
            float world[16];
            if (bodies.IsScripted(node) && _transforms && _transforms->GetWorldMatrix(actor, world))
                moved = bodies.SetNodePose(node, world, fixedDt) || moved;
        });
        if (moved)
            _movedObjects.push_back(owner);
    }

    void PhysicsSystemImpl::ClearObjects()
    {
        for (const auto& [actor, entry] : _objects)
            _movedObjects.push_back(actor);
        _objects.clear();
    }

    void PhysicsSystemImpl::TakeMovedObjects(std::vector<ActorID>& out)
    {
        out.clear();
        out.swap(_movedObjects);
    }

    const ArchetypeBodies* PhysicsSystemImpl::GetObjectBodies(ActorID owner) const
    {
        const auto found = _objects.find(owner);
        return found == _objects.end() ? nullptr : found->second.Bodies.get();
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
        const auto apply = [&](uint32_t id, uint32_t layer, float factor)
        {
            float position[3];
            float rotation[4];
            if (id == 0 || !_backend->IsBodyActive(id) || !_backend->GetBodyPose(id, position, rotation))
                return;
            const ZoneBlend blend = BlendZones(position, layer);
            float acceleration[3];
            bool push = false;
            for (int c = 0; c < 3; ++c)
            {
                acceleration[c] = (blend.Gravity[c] - _settings.Gravity[c]) * factor + blend.Wind[c];
                push |= std::fabs(acceleration[c]) > 1e-5f;
            }
            if (push)
                _backend->AddForce(id, acceleration, PhysicsForceMode::Acceleration);
            if (blend.LinearDrag > 0.0f)
            {
                float velocity[3];
                _backend->GetLinearVelocity(id, velocity);
                const float keep = (std::max)(1.0f - blend.LinearDrag * fixedDt, 0.0f);
                for (float& v : velocity)
                    v *= keep;
                _backend->SetLinearVelocity(id, velocity);
            }
            if (blend.AngularDrag > 0.0f)
            {
                float velocity[3];
                _backend->GetAngularVelocity(id, velocity);
                const float keep = (std::max)(1.0f - blend.AngularDrag * fixedDt, 0.0f);
                for (float& v : velocity)
                    v *= keep;
                _backend->SetAngularVelocity(id, velocity);
            }
        };
        for (const auto& [actor, body] : _bodies)
            if (body.MotionType == PhysicsMotionType::Dynamic)
                apply(body.Id, body.Layer, body.HasRigidBody ? body.RigidBody.GravityFactor : 1.0f);
        for (const auto& [actor, entry] : _objects)
            entry.Bodies->ForEachDynamic([&](uint32_t id, uint32_t layer) { apply(id, layer, 1.0f); });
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
            std::memcpy(body.LastPosition, body.Position, sizeof(body.Position));
            std::memcpy(body.LastRotation, body.Rotation, sizeof(body.Rotation));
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
        for (auto& [actor, entry] : _objects)
        {
            TransformData world = {};
            bool nodesMoved = false;
            const bool actorMoved = entry.Bodies->Read(world, nodesMoved);
            const auto own = _bodies.find(actor);
            const bool held = own != _bodies.end() && own->second.HasRigidBody;
            if (actorMoved && !held && _transforms && _transforms->Has(actor))
            {
                if (!_transforms->GetWorld(actor, &entry.LastPose))
                    entry.LastPose = world;
                entry.Pose = world;
                entry.Moving = true;
                _transforms->SetWorld(actor, &world);
            }
            else
            {
                entry.Moving = false;
            }
            if (nodesMoved)
                _movedObjects.push_back(actor);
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
        uint32_t broken[32];
        for (;;)
        {
            const int32_t drained = _backend->DrainBrokenJoints(broken, 32);
            for (int32_t i = 0; i < drained; ++i)
                for (const auto& [actor, entry] : _objects)
                {
                    const int32_t node = entry.Bodies->GetJointNode(broken[i]);
                    if (node < 0)
                        continue;
                    PhysicsContact contact = {};
                    contact.A = actor;
                    contact.B = actor;
                    contact.Event = PhysicsContactEvent::JointBreak;
                    contact.Element = static_cast<uint32_t>(node);
                    _contacts.push_back(contact);
                    break;
                }
            if (drained < 32)
                break;
        }
    }

    void PhysicsSystemImpl::DestroyBodies()
    {
        ClearObjects();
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
        if (hit.ShapeIndex >= static_cast<uint32_t>(PhysicsColliderKind::Element))
        {
            out.Collider = static_cast<PhysicsColliderKind>(hit.ShapeIndex);
            return out;
        }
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
        const auto kind = static_cast<uint32_t>(collider);
        if (transmission && kind >= static_cast<uint32_t>(PhysicsColliderKind::Element))
        {
            const ArchetypeBodies* bodies = GetObjectBodies(actor);
            const PhysicsSurface* surface = bodies ? bodies->GetColliderSurface(kind - static_cast<uint32_t>(PhysicsColliderKind::Element)) : nullptr;
            if (surface)
                std::memcpy(transmission, surface->Transmission, sizeof(surface->Transmission));
            return surface != nullptr;
        }
        const auto found = _bodies.find(actor);
        if (found == _bodies.end() || !transmission || kind > 1 || !(kind == 0 ? found->second.Colliders.HasShape : found->second.Colliders.HasMesh))
            return false;
        std::memcpy(transmission, found->second.Surfaces[kind].Transmission, sizeof(found->second.Surfaces[kind].Transmission));
        return true;
    }

    int32_t PhysicsSystemImpl::OverlapSphere(const float* center, float radius, uint32_t layerMask, ActorID* out, int32_t capacity)
    {
        if (!_backend || !center || radius <= 0.0f)
            return 0;
        return _backend->OverlapSphere(center, radius, layerMask, out, out ? capacity : 0);
    }

    const char* PhysicsSystemImpl::GetHitElement(ActorID actor, PhysicsColliderKind collider) const
    {
        const auto kind = static_cast<uint32_t>(collider);
        const ArchetypeBodies* bodies = GetObjectBodies(actor);
        if (!bodies || kind < static_cast<uint32_t>(PhysicsColliderKind::Element))
            return "";
        return GetElementName(actor, bodies->GetColliderNode(kind - static_cast<uint32_t>(PhysicsColliderKind::Element)));
    }

    const char* PhysicsSystemImpl::GetElementName(ActorID actor, int32_t element) const
    {
        const ArchetypeBodies* bodies = GetObjectBodies(actor);
        const ArchetypeResourceData* object = bodies ? bodies->GetObject() : nullptr;
        return object && element >= 0 && static_cast<size_t>(element) < object->Nodes.size() ? object->Nodes[static_cast<size_t>(element)].Name.c_str() : "";
    }

    int32_t PhysicsSystemImpl::GetArchetypeColliders(ActorID actor, ArchetypeColliderInfo* out, int32_t capacity) const
    {
        const ArchetypeBodies* bodies = GetObjectBodies(actor);
        const ArchetypeResourceData* object = bodies ? bodies->GetObject() : nullptr;
        if (!object)
            return 0;
        Mat4x4 placed = Mat4x4::Identity();
        if (_transforms)
            _transforms->GetWorldMatrix(actor, reinterpret_cast<float*>(&placed));
        const std::vector<ArchetypeCollider>& colliders = object->Physics.Colliders;
        for (size_t i = 0; i < colliders.size() && static_cast<int32_t>(i) < capacity; ++i)
        {
            const ArchetypeCollider& collider = colliders[i];
            Mat4x4 baked;
            std::memcpy(&baked, object->Nodes[static_cast<size_t>(collider.Node)].Baked, sizeof(float) * 16);
            const Mat4x4* live = bodies->GetNodeWorld(collider.Node);
            const Mat4x4 world = live ? *live : baked * placed;
            ArchetypeColliderInfo& info = out[i];
            info = {};
            std::memcpy(info.World, &world, sizeof(info.World));
            info.Shape = static_cast<uint32_t>(collider.Shape);
            info.Body = collider.Body;
            info.Object = collider.Node;
            info.Trigger = collider.Trigger ? 1u : 0u;
            std::memcpy(info.Size, collider.Size, sizeof(info.Size));
            info.Radius = collider.Radius;
            info.Height = collider.Height;
            std::memcpy(info.Center, collider.Center, sizeof(info.Center));
            std::memcpy(info.Rotation, collider.Rotation, sizeof(info.Rotation));
            info.Dynamic = object->Physics.Bodies[static_cast<size_t>(collider.Body)].Motion == PhysicsMotionType::Dynamic ? 1u : 0u;
            info.Mesh = collider.Mesh;
            info.MeshItem = collider.MeshItem;
        }
        return static_cast<int32_t>(colliders.size());
    }

    bool PhysicsSystemImpl::SetJointMotor(ActorID actor, const char* element, PhysicsMotorMode mode, float target)
    {
        const auto found = _objects.find(actor);
        ArchetypeBodies* bodies = found != _objects.end() ? found->second.Bodies.get() : nullptr;
        for (const auto& [id, simulation] : _simulations)
            if (actor != 0 && simulation->GetRoot() == actor)
                bodies = simulation->GetBodies();
        const ArchetypeResourceData* object = bodies ? bodies->GetObject() : nullptr;
        if (!object || !element)
            return false;
        for (size_t i = 0; i < object->Nodes.size(); ++i)
            if (object->Nodes[i].Name == element && bodies->SetMotor(static_cast<int32_t>(i), mode, target))
                return true;
        return false;
    }

    PhysicsSystemImpl::DynamicBody PhysicsSystemImpl::FindDynamic(ActorID actor) const
    {
        if (!_backend)
            return {};
        for (const auto& [id, simulation] : _simulations)
            if (simulation->Holds(actor))
                return { simulation->GetBackend(), simulation->GetDynamicBody(actor) };
        const auto found = _bodies.find(actor);
        if (found != _bodies.end() && found->second.Id != 0 && found->second.MotionType == PhysicsMotionType::Dynamic)
            return { _backend, found->second.Id };
        if (const ArchetypeBodies* bodies = GetObjectBodies(actor))
            return { _backend, bodies->GetActorBody() };
        const ActorID owner = _archetypes ? _archetypes->GetCompositionOwner(actor) : 0;
        const ArchetypeBodies* bodies = owner != 0 ? GetObjectBodies(owner) : nullptr;
        uint32_t result = 0;
        if (bodies)
            _archetypes->ForEachCompositionActor(owner, [&](int32_t node, ActorID composition)
            {
                if (composition == actor)
                    result = bodies->GetNodeBody(node);
            });
        return { _backend, result };
    }

    bool PhysicsSystemImpl::AddForce(ActorID actor, const float* force, PhysicsForceMode mode)
    {
        const DynamicBody body = force ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->AddForce(body.Id, force, mode);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::AddTorque(ActorID actor, const float* torque, PhysicsForceMode mode)
    {
        const DynamicBody body = torque ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->AddTorque(body.Id, torque, mode);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::SetLinearVelocity(ActorID actor, const float* velocity)
    {
        const DynamicBody body = velocity ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->SetLinearVelocity(body.Id, velocity);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::GetLinearVelocity(ActorID actor, float* velocity)
    {
        const DynamicBody body = velocity ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->GetLinearVelocity(body.Id, velocity);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::SetAngularVelocity(ActorID actor, const float* velocity)
    {
        const DynamicBody body = velocity ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->SetAngularVelocity(body.Id, velocity);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::GetAngularVelocity(ActorID actor, float* velocity)
    {
        const DynamicBody body = velocity ? FindDynamic(actor) : DynamicBody{};
        if (body.Id != 0)
            body.Backend->GetAngularVelocity(body.Id, velocity);
        return body.Id != 0;
    }

    bool PhysicsSystemImpl::Teleport(ActorID actor)
    {
        if (!_backend)
            return false;
        float position[3];
        float rotation[4];
        float scale[3];
        ReadWorld(actor, position, rotation, scale);
        const auto object = _objects.find(actor);
        if (object != _objects.end())
        {
            TransformData world = {};
            std::memcpy(world.Position, position, sizeof(position));
            std::memcpy(world.Rotation, rotation, sizeof(rotation));
            object->second.Bodies->MoveWith(world);
            _movedObjects.push_back(actor);
        }
        auto found = _bodies.find(actor);
        if (found == _bodies.end() || found->second.Id == 0)
            return object != _objects.end();
        _backend->SetBodyPose(found->second.Id, position, rotation);
        std::memcpy(found->second.Position, position, sizeof(position));
        std::memcpy(found->second.Rotation, rotation, sizeof(rotation));
        return true;
    }

    ArchetypeSimulation* PhysicsSystemImpl::FindSimulation(uint32_t simulation) const
    {
        const auto found = _simulations.find(simulation);
        return found == _simulations.end() ? nullptr : found->second.get();
    }

    uint32_t PhysicsSystemImpl::CreateSimulation()
    {
        PhysicsBackend* backend = _backend && _create ? _create(_jobs) : nullptr;
        if (!backend)
            return 0;
        PushSettings(backend);
        _simulations[++_nextSimulation] = std::make_unique<ArchetypeSimulation>(backend, _destroy);
        return _nextSimulation;
    }

    void PhysicsSystemImpl::DestroySimulation(uint32_t simulation)
    {
        _simulations.erase(simulation);
    }

    bool PhysicsSystemImpl::SetSimulationArchetype(uint32_t simulation, const void* data, uint64_t size)
    {
        ArchetypeSimulation* found = FindSimulation(simulation);
        auto object = std::make_unique<ArchetypeResourceData>();
        if (!found || !data || !ReadArchetype(data, size, *object))
            return false;
        found->SetObject(std::move(object), *this);
        return true;
    }

    void PhysicsSystemImpl::SetSimulationGround(uint32_t simulation, bool on, float height)
    {
        if (ArchetypeSimulation* found = FindSimulation(simulation))
            found->SetGround(on, height, _settings.CollisionMatrix);
    }

    void PhysicsSystemImpl::SetSimulationActors(uint32_t simulation, ActorID root, const ActorID* objects, int32_t count)
    {
        if (ArchetypeSimulation* found = FindSimulation(simulation))
            found->SetActors(root, objects, count);
    }

    bool PhysicsSystemImpl::SetSimulationObject(uint32_t simulation, int32_t object, const float* world, float dt)
    {
        ArchetypeSimulation* found = FindSimulation(simulation);
        return found && found->SetNode(object, world, dt);
    }

    void PhysicsSystemImpl::StepSimulation(uint32_t simulation, float dt)
    {
        if (ArchetypeSimulation* found = FindSimulation(simulation))
            found->Step(dt, *this);
    }

    bool PhysicsSystemImpl::GetSimulationObject(uint32_t simulation, int32_t object, float* world) const
    {
        const ArchetypeSimulation* found = FindSimulation(simulation);
        return found && found->GetNodeWorld(object, world);
    }

    int32_t PhysicsSystemImpl::GrabSimulation(uint32_t simulation, const float* origin, const float* ray, float* point)
    {
        ArchetypeSimulation* found = FindSimulation(simulation);
        return found ? found->Grab(origin, ray, point) : -1;
    }

    void PhysicsSystemImpl::MoveSimulationGrab(uint32_t simulation, const float* target)
    {
        ArchetypeSimulation* found = FindSimulation(simulation);
        if (!found)
            return;
        if (target)
            found->MoveGrab(target);
        else
            found->ReleaseGrab();
    }

    ActorID PhysicsSystemImpl::GetSimulationRoot(ActorID actor) const
    {
        for (const auto& [id, simulation] : _simulations)
            if (simulation->Holds(actor) && simulation->GetRoot() != actor)
                return simulation->GetRoot();
        return 0;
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
