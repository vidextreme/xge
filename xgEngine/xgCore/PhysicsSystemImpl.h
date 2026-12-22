// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <string>
#include <unordered_map>
#include <vector>
#include "xgPhysics.h"
#include "xgPhysicsBackend.h"
#include "xgResources.h"
#include "PhysicsMaterialResources.h"

namespace xg
{
    class TransformSystem;
    class JobSystem;

    class PhysicsSystemImpl : public PhysicsSystem
    {
        XG_DECLARE_SUBSYSTEM(PhysicsSystemImpl, PhysicsSystem)
    public:
        PhysicsSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, JobSystem* jobs, uint32_t ownerModuleId);
        ~PhysicsSystemImpl() override;

        void Shutdown() override;

        // Where colliders find their physics materials (the "physicsmaterial" resource type). Null releases them (before
        // the resource system goes away).
        void SetResources(ResourceSystem* resources, ResourceTypeID materialType, ResourceTypeID collisionType);

        // Loads the backend module (a null or empty path unloads it). False when it can't be loaded or created.
        bool SetBackendModule(const char* path);

        // Clears the previous frame's contacts and stats; the engine calls it once a frame before the fixed steps.
        void BeginFrame();
        // Makes and updates bodies from the pools and the transforms; with simulate, steps the world by fixedDt and writes
        // the dynamic bodies' poses back. Without, every body is just placed (edit mode, for queries).
        void Step(float fixedDt, bool simulate);

        bool IsAvailable() const override { return _backend != nullptr; }
        const char* GetBackendName() const override;
        DataTypeID GetRigidBodyType() const override { return _rigidBodyType; }
        DataTypeID GetColliderShapeType() const override { return _colliderShapeType; }
        DataTypeID GetColliderMeshType() const override { return _colliderMeshType; }
        void SetGravity(const float* xyz) override;
        void GetGravity(float* xyz) const override;
        void SetLayerCollision(uint32_t a, uint32_t b, bool collide) override;
        bool GetLayerCollision(uint32_t a, uint32_t b) const override;
        bool RayCast(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* hit) override;
        int32_t OverlapSphere(const float* center, float radius, uint32_t layerMask, ActorID* out, int32_t capacity) override;
        bool AddForce(ActorID actor, const float* force, PhysicsForceMode mode) override;
        bool AddTorque(ActorID actor, const float* torque, PhysicsForceMode mode) override;
        bool SetLinearVelocity(ActorID actor, const float* velocity) override;
        bool GetLinearVelocity(ActorID actor, float* velocity) override;
        bool SetAngularVelocity(ActorID actor, const float* velocity) override;
        bool GetAngularVelocity(ActorID actor, float* velocity) override;
        bool Teleport(ActorID actor) override;
        int32_t ReadContacts(PhysicsContact* out, int32_t capacity) const override;
        void ResetWorld() override;
        int32_t GetBodyCount() const override;
        int32_t GetActiveBodyCount() const override;
        int32_t GetLastStepCount() const override { return _lastStepCount; }
        float GetLastStepMs() const override { return _lastStepMs; }
        void ApplySettings(const PhysicsSettings* settings) override;
        void GetSettings(PhysicsSettings* settings) const override;
        DataTypeID GetZoneType() const override { return _zoneType; }
        void GetGravityAt(const float* position, uint32_t layer, float* gravity) override;
        bool GetCollision(const ResourceGUID* model, const ResourceGUID* item, CollisionInfo* info) override;
        int32_t RayCastAll(const float* origin, const float* direction, float maxDistance, uint32_t layerMask, PhysicsHit* out, int32_t capacity) override;
        bool GetTransmission(ActorID actor, PhysicsColliderKind collider, float* transmission) const override;

    private:
        struct SurfaceValues
        {
            float Friction = 0.0f;
            float Restitution = 0.0f;
            float Density = 0.0f;
            PhysicsCombineMode FrictionCombine = PhysicsCombineMode::Average;
            PhysicsCombineMode RestitutionCombine = PhysicsCombineMode::Average;
        };

        struct Zone
        {
            PhysicsZoneData Data = {};
            float Center[3] = {};
            float Axes[9] = { 1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f };
            float Extents[3] = {};
        };

        struct ZoneBlend
        {
            float Gravity[3] = {};
            float LinearDrag = 0.0f;
            float AngularDrag = 0.0f;
            float Wind[3] = {};
        };

        struct MaterialUse
        {
            ResourceTypeID Type = 0;
            ResourceGUID Material = {};
            ResourceGUID Chunk = {};
            ResourceHandle Handle = 0;
            bool Seen = false;
        };

        struct ActorColliders
        {
            bool HasShape = false;
            bool HasMesh = false;
            ColliderShapeData Shape = {};
            ColliderMeshData Mesh = {};
        };

        struct Body
        {
            uint32_t Id = 0;
            bool HasRigidBody = false;
            PhysicsMotionType MotionType = PhysicsMotionType::Static;
            RigidBodyData RigidBody = {};
            ActorColliders Colliders = {};
            SurfaceValues Surfaces[2] = {};
            uint32_t Layer = 0;
            PhysicsColliderKind ShapeKinds[2] = {};
            // By PhysicsColliderKind; low, mid, high.
            float Transmission[2][3] = {};
            const CollisionInfo* Collision = nullptr;
            float Scale[3] = { 1.0f, 1.0f, 1.0f };
            float Position[3] = {};
            float Rotation[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
            uint32_t Seen = 0;
        };

        void Sync(float fixedDt, bool simulate);
        void CollectZones();
        void ApplyZones(float fixedDt);
        ZoneBlend BlendZones(const float* position, uint32_t layer) const;
        void WriteBack();
        void DrainContacts();
        bool BuildBody(ActorID actor, Body& body, const ActorColliders& colliders, const SurfaceValues* surfaces, const CollisionInfo* collision,
            const RigidBodyData* rigidBody, const float* position, const float* rotation, const float* scale);
        bool FillPrimitive(const ColliderShapeData& collider, const SurfaceValues& surface, const float* scale, PhysicsShapeDesc& shape) const;
        bool FillMesh(const ColliderMeshData& collider, const SurfaceValues& surface, const CollisionInfo* collision, bool dynamic, const float* scale,
            PhysicsShapeDesc& shape) const;
        const void* UseResource(ResourceTypeID type, const ResourceGUID& file, const ResourceGUID& chunk);
        const CollisionInfo* UseCollision(const ColliderMeshData& collider);
        SurfaceValues ResolveSurface(const ResourceGUID& material, float* transmission);
        const PhysicsMaterialInfo* UseMaterial(const ResourceGUID& material);
        void ReleaseMaterials(bool unseenOnly);
        void DestroyBodies();
        void UnloadBackend();
        void PushSettings();
        bool ReadWorld(ActorID actor, float* position, float* rotation, float* scale);
        Body* FindDynamic(ActorID actor);
        PhysicsHit ToHit(const PhysicsBackendHit& hit) const;

        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        JobSystem* _jobs = nullptr;
        DataTypeID _rigidBodyType = 0;
        DataTypeID _colliderShapeType = 0;
        DataTypeID _colliderMeshType = 0;
        DataTypeID _zoneType = 0;
        std::vector<Zone> _zones;
        uint32_t _ownerModuleId = 0;
        ResourceSystem* _resources = nullptr;
        ResourceTypeID _materialType = 0;
        ResourceTypeID _collisionType = 0;
        std::vector<MaterialUse> _materials;

        void* _module = nullptr;
        PhysicsBackend* _backend = nullptr;
        XG_DestroyPhysicsBackendFunc _destroy = nullptr;
        std::string _backendName;

        std::unordered_map<ActorID, Body> _bodies;
        std::vector<PhysicsContact> _contacts;
        std::vector<PhysicsBackendContact> _drain;
        std::vector<PhysicsBackendHit> _hits;
        uint32_t _serial = 0;
        PhysicsSettings _settings = DefaultPhysicsSettings();
        int32_t _lastStepCount = 0;
        float _lastStepMs = 0.0f;
    };
}
