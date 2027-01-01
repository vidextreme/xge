// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ArchetypeDriveSystemImpl.h"
#include <cmath>
#include <cstring>
#include "MaterialResources.h"
#include "MeshRenderSystemImpl.h"
#include "ModelResources.h"
#include "ArchetypeResources.h"
#include "ArchetypeBodies.h"
#include "PhysicsSystemImpl.h"
#include "xgHierarchyNode.h"
#include "xgSceneGraph.h"
#include "xgScriptEngine.h"
#include "TransformSystemImpl.h"

namespace xg
{
    namespace
    {
        constexpr float HoldEpsilon = 1e-4f;
        constexpr uint64_t ArchetypeDriverLayoutHash = 0x6f64'0001'0018ull;

        bool SameGuid(const ResourceGUID& a, const ResourceGUID& b)
        {
            return a.Hi == b.Hi && a.Lo == b.Lo;
        }

        void Multiply(const float* a, const float* b, float* out)
        {
            for (int row = 0; row < 4; ++row)
                for (int column = 0; column < 4; ++column)
                {
                    float sum = 0.0f;
                    for (int k = 0; k < 4; ++k)
                        sum += a[row * 4 + k] * b[k * 4 + column];
                    out[row * 4 + column] = sum;
                }
        }
    }

    ArchetypeDriveSystemImpl::ArchetypeDriveSystemImpl(ScriptEngine* engine, ComponentDataRegistry* registry, ResourceSystem* resources, TransformSystem* transforms, uint32_t ownerModuleId)
        : _engine(engine)
        , _registry(registry)
        , _resources(resources)
        , _transforms(transforms)
        , _ownerModuleId(ownerModuleId)
    {
        const DataTypeDesc desc = { ArchetypeDriverDataKey, sizeof(ArchetypeDriverData), alignof(uint64_t), ArchetypeDriverLayoutHash, DataTypeFlags::None };
        _type = _registry->RegisterType(ownerModuleId, &desc);
        _listener = { nullptr, &ArchetypeDriveSystemImpl::OnRemoved, &ArchetypeDriveSystemImpl::OnMoved, this, &ArchetypeDriveSystemImpl::OnSwapped };
        _registry->AddListener(_type, &_listener);
        _worlds = static_cast<TransformSystemImpl*>(transforms);
        if (_worlds)
            _worlds->AddWorldQueue(&_worldChanges);
    }

    ArchetypeDriveSystemImpl::~ArchetypeDriveSystemImpl() = default;

    void ArchetypeDriveSystemImpl::Shutdown()
    {
        Detach();
    }

    void ArchetypeDriveSystemImpl::Detach()
    {
        if (_registry)
            _registry->RemoveListener(_type, &_listener);
        if (_worlds)
            _worlds->RemoveWorldQueue(&_worldChanges);
        _worlds = nullptr;
        ResetAll();
        _physics = nullptr;
        _registry = nullptr;
        _resources = nullptr;
        _transforms = nullptr;
    }

    void ArchetypeDriveSystemImpl::ReleaseParts(SlotState& state)
    {
        if (_resources)
            for (PartState& part : state.Parts)
            {
                if (part.Model != 0)
                    _resources->Release(_ownerModuleId, part.Model);
                if (part.Material != 0)
                    _resources->Release(_ownerModuleId, part.Material);
            }
        state.Parts.clear();
        state.PartsAcquired = false;
    }

    SceneGraph* ArchetypeDriveSystemImpl::Graph() const
    {
        return _engine ? _engine->GetSubsystem<SceneGraph>(_ownerModuleId) : nullptr;
    }

    void ArchetypeDriveSystemImpl::DespawnActors(SlotState& state)
    {
        SceneGraph* graph = Graph();
        const std::vector<SpawnedActor> actors = std::move(state.Actors);
        state.Actors.clear();
        state.ActorsSpawned = false;
        for (auto it = actors.rbegin(); it != actors.rend(); ++it)
        {
            _owners.erase(it->Id);
            if (SceneNode* node = graph ? graph->GetNode(it->Id) : nullptr)
                graph->DestroyNode(node);
        }
        for (auto it = _pending.begin(); it != _pending.end();)
        {
            bool mine = false;
            for (const SpawnedActor& actor : actors)
                mine = mine || actor.Id == it->Actor;
            it = mine ? _pending.erase(it) : it + 1;
        }
    }

    void ArchetypeDriveSystemImpl::SpawnActors(SlotState& state, ActorID owner, const ArchetypeResourceData& object)
    {
        state.ActorsSpawned = true;
        state.Owner = owner;
        SceneGraph* graph = Graph();
        if (!graph || !_transforms)
            return;
        std::vector<ActorID> byNode(object.Nodes.size(), 0);
        for (size_t i = 0; i < object.Nodes.size(); ++i)
        {
            const ArchetypeNode& node = object.Nodes[i];
            if (node.Expose != ArchetypeNodeExpose::Actor)
                continue;
            HierarchyNode* created = CreateNode<HierarchyNode>(*graph);
            const size_t length = node.Name.size();
            char* name = static_cast<char*>(std::malloc(length + 1));
            std::memcpy(name, node.Name.c_str(), length + 1);
            created->Name = name;
            created->OwnsName = true;
            const ActorID id = created->Id;
            byNode[i] = id;
            const ActorID parent = node.ActorParent >= 0 ? byNode[static_cast<size_t>(node.ActorParent)] : owner;
            _transforms->Add(id);
            _transforms->SetParent(id, parent, false);
            _transforms->SetLocal(id, &node.ActorPose);
            state.Actors.push_back({ id, static_cast<int32_t>(i) });
            _owners[id] = owner;
            _pending.push_back({ id, node.Components.empty() ? std::string("[]") : node.Components });
        }
    }

    const ArchetypeBodies* ArchetypeDriveSystemImpl::SimulatedBodies(ActorID driver) const
    {
        const ArchetypeBodies* bodies = _physics ? _physics->GetObjectBodies(driver) : nullptr;
        return bodies && bodies->IsSimulated() ? bodies : nullptr;
    }

    void ArchetypeDriveSystemImpl::HoldMoved(const std::vector<ActorID>& drivers)
    {
        if (!_registry || !_resources || !_transforms)
            return;
        for (const ActorID driver : drivers)
        {
            const int32_t slot = _registry->GetSlot(_type, driver);
            if (slot < 0 || static_cast<size_t>(slot) >= _slots.size())
                continue;
            SlotState& state = _slots[static_cast<size_t>(slot)];
            const ArchetypeResourceData* object = ReadyObject(state);
            if (object && state.ActorsSpawned)
                HoldActors(state, *object);
            _moved.push_back(driver);
        }
    }

    void ArchetypeDriveSystemImpl::HoldActors(SlotState& state, const ArchetypeResourceData& object)
    {
        if (const ArchetypeBodies* bodies = SimulatedBodies(state.Owner))
        {
            float actorWorld[16];
            ActorWorld(state.Owner, actorWorld);
            for (const SpawnedActor& actor : state.Actors)
            {
                if (bodies->IsScripted(actor.Node))
                    continue;
                float target[16];
                if (const Mat4x4* live = bodies->GetNodeWorld(actor.Node))
                    std::memcpy(target, live, sizeof(target));
                else
                    Multiply(object.Nodes[static_cast<size_t>(actor.Node)].Baked, actorWorld, target);
                float current[16];
                bool moved = !_transforms->GetWorldMatrix(actor.Id, current);
                for (int i = 0; i < 16 && !moved; ++i)
                    moved = std::fabs(current[i] - target[i]) > HoldEpsilon;
                if (!moved)
                    continue;
                Mat4x4 matrix;
                std::memcpy(&matrix, target, sizeof(target));
                Vec3 scale;
                Quat rotation;
                Vec3 position;
                matrix.Decompose(scale, rotation, position);
                const TransformData world = { { position.x, position.y, position.z }, { rotation.x, rotation.y, rotation.z, rotation.w },
                    { scale.x, scale.y, scale.z } };
                _transforms->SetWorld(actor.Id, &world);
            }
            return;
        }
        for (const SpawnedActor& actor : state.Actors)
        {
            const TransformData& pose = object.Nodes[static_cast<size_t>(actor.Node)].ActorPose;
            TransformData current = {};
            if (!_transforms->GetLocal(actor.Id, &current))
                continue;
            if (std::memcmp(&current, &pose, sizeof(TransformData)) != 0)
                _transforms->SetLocal(actor.Id, &pose);
        }
    }

    ActorID ArchetypeDriveSystemImpl::GetCompositionActor(ActorID driver, const char* name) const
    {
        if (!_registry || !_resources || !name)
            return 0;
        const int32_t slot = _registry->GetSlot(_type, driver);
        if (slot < 0 || static_cast<size_t>(slot) >= _slots.size())
            return 0;
        const SlotState& state = _slots[static_cast<size_t>(slot)];
        const ArchetypeResourceData* object = ReadyObject(state);
        if (!object)
            return 0;
        for (const SpawnedActor& actor : state.Actors)
            if (object->Nodes[static_cast<size_t>(actor.Node)].Name == name)
                return actor.Id;
        return 0;
    }

    ActorID ArchetypeDriveSystemImpl::GetCompositionOwner(ActorID actor) const
    {
        auto it = _owners.find(actor);
        if (it != _owners.end())
            return it->second;
        return _physics ? _physics->GetSimulationRoot(actor) : 0;
    }

    int32_t ArchetypeDriveSystemImpl::TakeSpawned(ActorID* outActor, char* json, int32_t capacity)
    {
        while (!_pending.empty() && GetCompositionOwner(_pending.front().Actor) == 0)
            _pending.pop_front();
        if (_pending.empty())
            return -1;
        const PendingComponents& front = _pending.front();
        const int32_t length = static_cast<int32_t>(front.JSON.size());
        if (outActor)
            *outActor = front.Actor;
        if (json && capacity > length)
        {
            std::memcpy(json, front.JSON.c_str(), static_cast<size_t>(length) + 1);
            _pending.pop_front();
        }
        return length;
    }

    void ArchetypeDriveSystemImpl::ReleaseState(SlotState& state)
    {
        _freed.insert(_freed.end(), state.Draws.begin(), state.Draws.end());
        _drawCount -= static_cast<int32_t>(state.Draws.size());
        _readyCount -= static_cast<int32_t>(state.Ready);
        DespawnActors(state);
        ReleaseParts(state);
        if (_resources && state.Archetype != 0)
            _resources->Release(_ownerModuleId, state.Archetype);
        state = SlotState();
    }

    void ArchetypeDriveSystemImpl::ResetAll()
    {
        for (SlotState& state : _slots)
            ReleaseState(state);
        _slots.clear();
    }

    void ArchetypeDriveSystemImpl::OnRemoved(void* user, ActorID, uint32_t slot)
    {
        auto* self = static_cast<ArchetypeDriveSystemImpl*>(user);
        if (slot < self->_slots.size())
            self->ReleaseState(self->_slots[slot]);
    }

    void ArchetypeDriveSystemImpl::OnSwapped(void* user, uint32_t a, uint32_t b)
    {
        auto* self = static_cast<ArchetypeDriveSystemImpl*>(user);
        const size_t needed = static_cast<size_t>((std::max)(a, b)) + 1;
        if (self->_slots.size() < needed)
            self->_slots.resize(needed);
        std::swap(self->_slots[a], self->_slots[b]);
    }

    void ArchetypeDriveSystemImpl::OnMoved(void* user, ActorID, uint32_t from, uint32_t to)
    {
        auto* self = static_cast<ArchetypeDriveSystemImpl*>(user);
        if (from >= self->_slots.size())
            return;
        if (to >= self->_slots.size())
            self->_slots.resize(static_cast<size_t>(to) + 1);
        self->_slots[to] = std::move(self->_slots[from]);
        self->_slots[from] = SlotState();
    }

    const ArchetypeResourceData* ArchetypeDriveSystemImpl::ReadyObject(const SlotState& state) const
    {
        if (state.Archetype == 0 || _resources->GetState(state.Archetype) != ResourceState::Ready)
            return nullptr;
        return static_cast<const ArchetypeResourceData*>(_resources->GetData(state.Archetype));
    }

    void ArchetypeDriveSystemImpl::RefreshPart(PartState& part, const ResourceGUID& model, const ResourceGUID& material)
    {
        if ((part.Model == 0 || _resources->IsStale(part.Model)) && !IsZero(model) && _modelType != 0)
        {
            if (part.Model != 0)
                _resources->Release(_ownerModuleId, part.Model);
            const ResourceID id{ model, {} };
            part.Model = _resources->Acquire(_ownerModuleId, _modelType, &id);
        }
        if ((part.Material == 0 || _resources->IsStale(part.Material)) && !IsZero(material) && _materialType != 0)
        {
            if (part.Material != 0)
                _resources->Release(_ownerModuleId, part.Material);
            const ResourceID id{ material, {} };
            part.Material = _resources->Acquire(_ownerModuleId, _materialType, &id);
        }
    }

    void ArchetypeDriveSystemImpl::Track(SlotState& state, const ArchetypeDriverData& data)
    {
        if (!SameGuid(state.ArchetypeGuid, data.Archetype) || (state.Archetype != 0 && _resources->IsStale(state.Archetype)))
        {
            DespawnActors(state);
            ReleaseParts(state);
            if (state.Archetype != 0)
                _resources->Release(_ownerModuleId, state.Archetype);
            state.Archetype = 0;
            state.ArchetypeGuid = data.Archetype;
            if (!IsZero(data.Archetype) && _archetypeType != 0)
            {
                const ResourceID id{ data.Archetype, {} };
                state.Archetype = _resources->Acquire(_ownerModuleId, _archetypeType, &id);
            }
        }
        const ArchetypeResourceData* object = ReadyObject(state);
        if (!object)
            return;
        if (!state.PartsAcquired)
        {
            state.Parts.resize(object->Parts.size());
            state.PartsAcquired = true;
        }
        for (size_t i = 0; i < object->Parts.size(); ++i)
            RefreshPart(state.Parts[i], object->Parts[i].Model, object->Parts[i].Material);
    }

    void ArchetypeDriveSystemImpl::ActorWorld(ActorID actor, float* out) const
    {
        static constexpr float Identity[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        std::memcpy(out, Identity, sizeof(Identity));
        if (_transforms && _transforms->Has(actor))
            _transforms->GetWorldMatrix(actor, out);
    }

    bool ArchetypeDriveSystemImpl::GetNodeWorld(ActorID actor, const char* name, float* outWorld)
    {
        if (!_registry || !_resources || !name || !outWorld)
            return false;
        const int32_t slot = _registry->GetSlot(_type, actor);
        if (slot < 0 || static_cast<size_t>(slot) >= _slots.size())
            return false;
        const ArchetypeResourceData* object = ReadyObject(_slots[static_cast<size_t>(slot)]);
        if (!object)
            return false;
        const uint32_t hash = HashObjectName(name);
        const ArchetypeNode* found = nullptr;
        for (const ArchetypeNode& node : object->Nodes)
        {
            if (node.NameHash != hash || node.Name != name)
                continue;
            if (!found || node.Expose == ArchetypeNodeExpose::Proxy)
                found = &node;
            if (node.Expose == ArchetypeNodeExpose::Proxy)
                break;
        }
        if (!found)
            return false;
        const ArchetypeBodies* bodies = SimulatedBodies(actor);
        if (const Mat4x4* live = bodies ? bodies->GetNodeWorld(static_cast<int32_t>(found - object->Nodes.data())) : nullptr)
        {
            std::memcpy(outWorld, live, sizeof(float) * 16);
            return true;
        }
        float actorWorld[16];
        ActorWorld(actor, actorWorld);
        Multiply(found->Baked, actorWorld, outWorld);
        return true;
    }

    bool ArchetypeDriveSystemImpl::GetModelPartItem(ResourceHandle model, int32_t index, ResourceGUID* outItem) const
    {
        if (!_resources || !outItem || _resources->GetState(model) != ResourceState::Ready)
            return false;
        const auto* info = static_cast<const ModelResourceInfo*>(_resources->GetData(model));
        const ResourceGUID* items = GetModelPartItems(info);
        if (!info || !items || index < 0 || index >= info->PartCount)
            return false;
        *outItem = items[index];
        return true;
    }

    void ArchetypeDriveSystemImpl::CollectDraws(const SlotState& state, const ArchetypeResourceData& object, ActorID owner, SceneDrawFlags flags, uint32_t layer)
    {
        float actorWorld[16];
        ActorWorld(owner, actorWorld);
        const ArchetypeBodies* bodies = SimulatedBodies(owner);
        for (size_t p = 0; p < object.Parts.size() && p < state.Parts.size(); ++p)
        {
            const ArchetypePart& part = object.Parts[p];
            const PartState& handles = state.Parts[p];
            if (handles.Model == 0 || _resources->GetState(handles.Model) != ResourceState::Ready)
                continue;
            const auto* model = static_cast<const ModelResourceInfo*>(_resources->GetData(handles.Model));
            if (!model || !model->Parts)
                continue;
            const ResourceGUID* items = GetModelPartItems(model);
            uint64_t material = 0;
            if (handles.Material != 0 && _resources->GetState(handles.Material) == ResourceState::Ready)
                material = ResolveMaterial(handles.Material);
            if (material == 0 && xg::IsMaterialBroken(handles.Material))
                material = xg::ResolveErrorMaterial();
            else if (handles.Material == 0 && IsZero(part.Material))
                material = xg::ResolveDefaultMaterial();
            float nodeWorld[16];
            if (const Mat4x4* live = bodies ? bodies->GetNodeWorld(part.Node) : nullptr)
                std::memcpy(nodeWorld, live, sizeof(nodeWorld));
            else
                Multiply(object.Nodes[static_cast<size_t>(part.Node)].Baked, actorWorld, nodeWorld);
            for (int32_t m = 0; m < model->PartCount; ++m)
            {
                if (!IsZero(part.Submesh) && (!items || !SameGuid(items[m], part.Submesh)))
                    continue;
                SceneDraw draw = {};
                draw.Mesh = model->Parts[m].Mesh;
                draw.Material = material;
                draw.Flags = flags;
                draw.Layer = layer;
                Multiply(model->Parts[m].World, nodeWorld, draw.World);
                _draws.push_back(draw);
            }
        }
    }

    void ArchetypeDriveSystemImpl::UpdateDriver(SceneDrawList& list, ActorID actor, const MeshRenderSystemImpl* meshes)
    {
        int32_t slot = _registry->GetSlot(_type, actor);
        if (slot < 0 || _slots[static_cast<size_t>(slot)].Pass == _pass)
            return;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        uint32_t activeCount = 0;
        const ArchetypeDriverData data = static_cast<const ArchetypeDriverData*>(_registry->PeekDense(_type, &owners, &count, &activeCount))[slot];
        const bool active = static_cast<uint32_t>(slot) < activeCount;
        SlotState& before = _slots[static_cast<size_t>(slot)];
        if (active && before.ActorsSpawned && (before.Owner != actor || !SameGuid(before.ArchetypeGuid, data.Archetype) || _resources->IsStale(before.Archetype)))
        {
            DespawnActors(before);
            slot = _registry->GetSlot(_type, actor);
            if (slot < 0)
                return;
        }
        SlotState& state = _slots[static_cast<size_t>(slot)];
        state.Pass = _pass;
        _draws.clear();
        if (active)
            Track(state, data);
        const ArchetypeResourceData* object = active ? ReadyObject(state) : nullptr;
        _readyCount += static_cast<int32_t>(object != nullptr) - static_cast<int32_t>(state.Ready);
        state.Ready = object != nullptr;
        if (object)
        {
            if (!state.ActorsSpawned)
                SpawnActors(state, actor, *object);
            else if (_transforms)
                HoldActors(state, *object);
            if ((static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(ArchetypeDriverFlags::Hidden)) == 0)
                CollectDraws(state, *object, actor, meshes ? meshes->EditorFlagsOf(actor) : SceneDrawFlags::None, meshes ? meshes->LayerOf(actor) : 0);
        }
        _drawCount += static_cast<int32_t>(_draws.size()) - static_cast<int32_t>(state.Draws.size());
        list.Assign(state.Draws, _draws.data(), _draws.size(), actor);
    }

    void ArchetypeDriveSystemImpl::Update(Renderer* renderer, SceneDrawList& list, const MeshRenderSystemImpl* meshes)
    {
        if (!_registry || !_resources)
            return;
        if (renderer != _renderer)
        {
            ResetAll();
            _freed.clear();
            _renderer = renderer;
            _archetypeType = 0;
            _modelType = 0;
            _materialType = 0;
            _drawCount = 0;
            _readyCount = 0;
            _updateAll = true;
        }
        _changedActors.clear();
        _changedActors.swap(_worldChanges);
        _changedActors.insert(_changedActors.end(), _moved.begin(), _moved.end());
        _moved.clear();
        if (!renderer)
            return;
        if (_archetypeType == 0)
            _archetypeType = _resources->FindType(ArchetypeResourceType);
        if (_modelType == 0)
            _modelType = _resources->FindType(ModelResourceType);
        if (_materialType == 0)
            _materialType = _resources->FindType(MaterialResourceType);

        const uint64_t resourceVersion = _resources->GetChangeVersion();
        const bool all = _updateAll || (meshes && meshes->AllLayersChanged()) || resourceVersion != _resourceVersion;
        _resourceVersion = resourceVersion;
        _updateAll = false;
        ++_pass;

        const ActorID* owners = nullptr;
        uint32_t count = 0;
        _registry->PeekDense(_type, &owners, &count, nullptr);
        if (_slots.size() < count)
            _slots.resize(count);
        list.Assign(_freed, nullptr, 0);
        _touched.resize(count);
        const uint32_t touched = _registry->TakeTouched(_type, _touched.data(), count);
        if (count == 0)
            return;
        if (all)
            _changedActors.assign(owners, owners + count);
        else
        {
            for (ActorID& actor : _changedActors)
                if (const ActorID owner = GetCompositionOwner(actor))
                    actor = owner;
            for (uint32_t i = 0; i < touched; ++i)
                _changedActors.push_back(owners[_touched[i]]);
            if (meshes)
                _changedActors.insert(_changedActors.end(), meshes->EditorFlagChanges().begin(), meshes->EditorFlagChanges().end());
        }
        for (ActorID actor : _changedActors)
            UpdateDriver(list, actor, meshes);
    }
}
