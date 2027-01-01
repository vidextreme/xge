// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <functional>
#include <map>
#include <memory>
#include <set>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include "NavigationBake.h"
#include "NavmeshResources.h"
#include "xgModules.h"
#include "xgNavigation.h"
#include "xgNavigationBackend.h"
#include "xgPhysics.h"
#include "xgTransforms.h"

namespace xg
{
    class ComponentDataRegistry;

    class NavigationSystemImpl : public NavigationSystem
    {
        XG_DECLARE_SUBSYSTEM(NavigationSystemImpl, NavigationSystem)
    public:
        // physics finds the collision of Collider Meshes; without it they are left out.
        NavigationSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, PhysicsSystem* physics, JobSystem* jobs, uint32_t ownerModuleId);
        ~NavigationSystemImpl() override;
        // Where the actors' layers and traits come from.
        void SetEngine(ScriptEngine* engine) { _engine = engine; }

        void Shutdown() override;

        // Loads the backend module (a null or empty path unloads it, and with it every baked navmesh).
        bool SetBackendModule(const char* path);

        // Without it surfaces keep only what they baked themselves.
        void SetResources(ResourceSystem* resources, ResourceTypeID navmeshType);

        // Swaps in the navmeshes whose bake is done, loads the ones of new surfaces and, when dt is above 0, moves the
        // agents and cuts the obstacles out. The engine calls it once a frame with the game time.
        void Update(float dt);

        bool IsAvailable() const override { return _backend != nullptr; }
        const char* GetBackendName() const override { return _backendName.c_str(); }
        uint32_t CreateNavmesh(const NavmeshDesc* desc) override;
        void DestroyNavmesh(uint32_t navmesh) override;
        bool GetInfo(uint32_t navmesh, NavmeshInfo* info) const override;
        bool Bake(uint32_t navmesh) override;
        bool WaitBake(uint32_t navmesh) override;
        void CancelBake(uint32_t navmesh) override;
        bool Sample(uint32_t navmesh, const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest) override;
        NavigationPathStatus FindPath(uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity,
            NavigationPathResult* result) override;
        bool Raycast(uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, NavigationHit* hit) override;

        void SetSettings(const NavigationSettings* settings) override;
        void GetSettings(NavigationSettings* settings) const override;
        bool GetTile(uint32_t navmesh, int32_t index, NavigationTileMesh* tile) override;
        uint32_t GetNavmeshVersion(uint32_t navmesh) const override;

        uint32_t GetSurfaceNavmesh(ActorID surface) const override;
        bool BakeSurface(ActorID surface) override;
        void ClearSurface(ActorID surface) override;
        bool GetSurfaceInputs(ActorID surface, NavigationInputs* inputs) override;
        bool GetBakedInputs(ActorID surface, NavigationInputs* inputs) const override;
        uint64_t SaveSurface(ActorID surface, void* bytes, uint64_t capacity) override;
        uint32_t FindNavmesh(uint32_t agentType, const float* point, float maxDistance) override;

        bool MoveAgent(ActorID agent, const float* target) override;
        void StopAgent(ActorID agent) override;
        bool GetAgent(ActorID agent, NavigationAgentInfo* info) const override;
        void Rebuild(const float* min, const float* max) override;
        int32_t GetPendingTiles() const override;
        void ResetPlay() override;

    private:
        struct Navmesh
        {
            NavmeshDesc Desc = {};
            NavmeshInfo Info = {};
            // The state to go back to when a bake is cancelled.
            NavmeshState Before = NavmeshState::Empty;
            NavigationMesh* Mesh = nullptr;
            std::unique_ptr<NavigationBake> Bake;
            uint32_t Version = 0;
            // How Mesh was built, for rebuilding tiles of it.
            NavigationBuildSettings Settings = {};
            int32_t Capacity = 0;

            NavigationCrowd* Crowd = nullptr;
            // Only what changed since the bake; ResetPlay puts the first bytes of each changed tile back (empty: no tile).
            std::shared_ptr<const NavigationGeometry> Geometry;
            std::unique_ptr<NavigationBake> Patch;
            std::set<NavigationTilePlace> Dirty;
            std::map<NavigationTilePlace, std::vector<uint8_t>> Originals;
            std::unordered_map<ActorID, NavigationVolume> Obstacles;
        };

        struct Surface
        {
            uint32_t Navmesh = 0;
            ResourceGUID Asset = {};
            ResourceHandle Resource = 0;
            // Baked here and not loaded from Asset.
            bool Unsaved = false;
            uint32_t AgentType = 0;
            NavigationInputs Baked = {};
            bool Seen = false;
        };

        struct Agent
        {
            uint32_t Navmesh = 0;
            uint32_t NavmeshVersion = 0;
            int32_t Index = -1;
            NavigationAgentParams Params = {};
            bool HasTarget = false;
            // The crowd was told about Target; Goal is the point of the navmesh nearest to it.
            bool IsSent = false;
            float Target[3] = {};
            float Goal[3] = {};
            NavigationAgentStatus Status = NavigationAgentStatus::Idle;
            NavigationAgentState State = {};
            // The actor's height over the navmesh.
            float Offset = 0.0f;
            TransformData Written = {};
            float RetryIn = 0.0f;
            bool Seen = false;
        };

        Navmesh* Find(uint32_t navmesh);
        const Navmesh* Find(uint32_t navmesh) const;
        void Finish(Navmesh& navmesh);
        void Clear(Navmesh& navmesh);
        void UnloadBackend();
        // Every collider that belongs in the navmesh.
        NavigationGeometry Collect(const NavmeshDesc& desc, int32_t& colliders, int32_t& missing) const;
        // The colliders Collect reads.
        using ColliderVisitor = std::function<void(ActorID actor, const ColliderShapeData* shape, const ColliderMeshData* mesh)>;
        void VisitColliders(uint32_t layerMask, NodeTraits ignoredTraits, const ColliderVisitor& visit) const;
        // Every active Nav Area and Nav Link.
        NavigationMarks CollectMarks(const NavmeshDesc& desc) const;
        const void* Active(DataTypeID type, const ActorID** owners, uint32_t* count) const;
        TransformData WorldOf(ActorID actor) const;
        void MakeSettings(const NavmeshDesc& desc, NavigationBuildSettings& settings, bool& bounded) const;

        NavmeshDesc SurfaceDesc(ActorID actor, const NavSurfaceData& surface) const;
        const NavigationAgentType* FindAgentType(uint32_t id) const;
        void SyncSurfaces();
        bool LoadSurface(Surface& surface, const std::vector<uint8_t>& bytes, const NavmeshDesc& desc);
        void DropSurface(Surface& surface);

        void SyncObstacles();
        void MarkDirty(Navmesh& navmesh, const float* low, const float* high);
        void UpdatePatches();
        void ApplyPatch(uint32_t id, Navmesh& navmesh);
        void ReplaceTile(Navmesh& navmesh, const NavigationTilePlace& place, NavigationTileData& tile);
        void DropCrowd(Navmesh& navmesh);

        void UpdateAgents(float dt);
        bool JoinNavmesh(ActorID actor, const NavAgentData& data, const TransformData& world, Agent& agent);
        void LeaveNavmesh(Agent& agent);
        void Steer(ActorID actor, const NavAgentData& data, Agent& agent, float dt);

        ComponentDataRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        PhysicsSystem* _physics = nullptr;
        JobSystem* _jobs = nullptr;
        uint32_t _ownerModuleId = 0;
        ScriptEngine* _engine = nullptr;

        ModuleHandle _module = nullptr;
        NavigationBackend* _backend = nullptr;
        XG_DestroyNavigationBackendFunc _destroy = nullptr;
        std::string _backendName;

        std::unordered_map<uint32_t, Navmesh> _navmeshes;
        uint32_t _nextNavmesh = 1;

        ResourceSystem* _resources = nullptr;
        ResourceTypeID _navmeshType = 0;
        DataTypeID _surfaceType = 0;
        DataTypeID _agentType = 0;
        DataTypeID _linkType = 0;
        DataTypeID _obstacleType = 0;
        DataTypeID _areaType = 0;
        NavigationSettings _settings = DefaultNavigationSettings();
        std::unordered_map<ActorID, Surface> _surfaces;
        std::unordered_map<ActorID, Agent> _agents;
        std::unordered_set<ActorID> _warned;
        bool _playing = false;
        // Play stops in the middle of a frame that still has game time: that frame mustn't start it again.
        bool _stopped = false;
    };
}
