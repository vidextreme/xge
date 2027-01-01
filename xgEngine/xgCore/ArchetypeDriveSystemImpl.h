// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <deque>
#include <string>
#include <unordered_map>
#include <vector>
#include "xgMeshRenderer.h"
#include "xgArchetypeDriver.h"
#include "SceneDrawList.h"

namespace xg
{
    class TransformSystem;
    class TransformSystemImpl;
    class MeshRenderSystemImpl;
    class ScriptEngine;
    class ArchetypeBodies;
    class PhysicsSystemImpl;
    class SceneGraph;
    struct ArchetypeResourceData;

    class ArchetypeDriveSystemImpl : public ArchetypeDriveSystem
    {
        XG_DECLARE_SUBSYSTEM(ArchetypeDriveSystemImpl, ArchetypeDriveSystem)
    public:
        ArchetypeDriveSystemImpl(ScriptEngine* engine, ComponentDataRegistry* registry, ResourceSystem* resources, TransformSystem* transforms, uint32_t ownerModuleId);
        ~ArchetypeDriveSystemImpl() override;

        void Shutdown() override;
        // Releases every resource and stops listening (the engine calls it before subsystems shut down in any order).
        void Detach();

        DataTypeID GetDataType() const override { return _type; }
        int32_t GetDrawCount() const override { return _drawCount; }
        int32_t GetReadyCount() const override { return _readyCount; }
        bool GetNodeWorld(ActorID actor, const char* name, float* outWorld) override;
        bool GetModelPartItem(ResourceHandle model, int32_t index, ResourceGUID* outItem) const override;
        ActorID GetCompositionActor(ActorID driver, const char* name) const override;
        ActorID GetCompositionOwner(ActorID actor) const override;
        int32_t TakeSpawned(ActorID* outActor, char* json, int32_t capacity) override;

        // Updates the draws of the drivers that changed (the engine calls it after the transform update, before the mesh
        // renderers, whose editor flags the draws share).
        void Update(Renderer* renderer, SceneDrawList& list, const MeshRenderSystemImpl* meshes);

        // Where simulated Objects are. Null lets go of it.
        void SetPhysics(const PhysicsSystemImpl* physics) { _physics = physics; }
        // Moves the Composition Actors of these drivers to their simulated Objects, and has the next Update draw them.
        void HoldMoved(const std::vector<ActorID>& drivers);

        // Calls visit(node index, actor) for each Composition Actor of a driver.
        template<typename Visit>
        void ForEachCompositionActor(ActorID driver, Visit&& visit) const
        {
            const int32_t slot = _registry ? _registry->GetSlot(_type, driver) : -1;
            if (slot >= 0 && static_cast<size_t>(slot) < _slots.size())
                for (const SpawnedActor& actor : _slots[static_cast<size_t>(slot)].Actors)
                    visit(actor.Node, actor.Id);
        }

    private:
        struct PartState
        {
            ResourceHandle Model = 0;
            ResourceHandle Material = 0;
        };

        struct SpawnedActor
        {
            ActorID Id = 0;
            int32_t Node = -1;
        };

        struct SlotState
        {
            ResourceGUID ArchetypeGuid = {};
            ResourceHandle Archetype = 0;
            std::vector<PartState> Parts;
            bool PartsAcquired = false;
            ActorID Owner = 0;
            std::vector<SpawnedActor> Actors;
            bool ActorsSpawned = false;
            // Its slots in the scene's draw list.
            std::vector<uint32_t> Draws;
            bool Ready = false;
            uint64_t Pass = 0;
        };

        struct PendingComponents
        {
            ActorID Actor = 0;
            std::string JSON;
        };

        static void OnRemoved(void* user, ActorID actor, uint32_t slot);
        static void OnMoved(void* user, ActorID actor, uint32_t from, uint32_t to);
        static void OnSwapped(void* user, uint32_t a, uint32_t b);

        void ReleaseParts(SlotState& state);
        void DespawnActors(SlotState& state);
        void SpawnActors(SlotState& state, ActorID owner, const ArchetypeResourceData& object);
        void HoldActors(SlotState& state, const ArchetypeResourceData& object);
        SceneGraph* Graph() const;
        void ReleaseState(SlotState& state);
        void UpdateDriver(SceneDrawList& list, ActorID actor, const MeshRenderSystemImpl* meshes);
        void CollectDraws(const SlotState& state, const ArchetypeResourceData& object, ActorID owner, SceneDrawFlags flags, uint32_t layer);
        void Track(SlotState& state, const ArchetypeDriverData& data);
        void RefreshPart(PartState& part, const ResourceGUID& model, const ResourceGUID& material);
        void ResetAll();
        const ArchetypeResourceData* ReadyObject(const SlotState& state) const;
        void ActorWorld(ActorID actor, float* out) const;
        const ArchetypeBodies* SimulatedBodies(ActorID driver) const;

        ScriptEngine* _engine = nullptr;
        ComponentDataRegistry* _registry = nullptr;
        ResourceSystem* _resources = nullptr;
        TransformSystem* _transforms = nullptr;
        uint32_t _ownerModuleId = 0;
        DataTypeID _type = 0;
        DataPoolListener _listener = {};
        Renderer* _renderer = nullptr;
        ResourceTypeID _archetypeType = 0;
        ResourceTypeID _modelType = 0;
        ResourceTypeID _materialType = 0;
        std::vector<SlotState> _slots;
        std::unordered_map<ActorID, ActorID> _owners;
        std::deque<PendingComponents> _pending;
        // One driver's draws while it updates.
        std::vector<SceneDraw> _draws;
        // Slots of removed drivers, freed by the next Update.
        std::vector<uint32_t> _freed;
        std::vector<uint32_t> _touched;
        TransformSystemImpl* _worlds = nullptr;
        const PhysicsSystemImpl* _physics = nullptr;
        std::vector<ActorID> _worldChanges;
        std::vector<ActorID> _moved;
        std::vector<ActorID> _changedActors;
        uint64_t _resourceVersion = 0;
        uint64_t _pass = 0;
        bool _updateAll = true;
        int32_t _drawCount = 0;
        int32_t _readyCount = 0;
    };
}
