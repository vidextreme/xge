// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "MeshRenderSystemImpl.h"
#include "FrameSteps.h"
#include "MaterialResources.h"
#include "ModelResources.h"
#include "TransformSystemImpl.h"

namespace xg
{
    namespace
    {
        constexpr uint64_t MeshRendererLayoutHash = 0x6d72'0002'01a8ull;

        bool SameGuid(const ResourceGUID& a, const ResourceGUID& b)
        {
            return a.Hi == b.Hi && a.Lo == b.Lo;
        }

        // Makes set hold exactly these actors and appends the ones that joined or left it to changes.
        void ReplaceActors(std::unordered_set<ActorID>& set, const ActorID* actors, uint32_t count, std::vector<ActorID>& changes)
        {
            std::unordered_set<ActorID> next;
            for (uint32_t i = 0; actors && i < count; ++i)
                if (next.insert(actors[i]).second && set.erase(actors[i]) == 0)
                    changes.push_back(actors[i]);
            changes.insert(changes.end(), set.begin(), set.end());
            set = std::move(next);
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

    MeshRenderSystemImpl::MeshRenderSystemImpl(ComponentDataRegistry* registry, ResourceSystem* resources, TransformSystem* transforms, uint32_t ownerModuleId)
        : _registry(registry)
        , _resources(resources)
        , _transforms(transforms)
        , _ownerModuleId(ownerModuleId)
    {
        const DataTypeDesc desc = { MeshRendererDataKey, sizeof(MeshRendererData), alignof(uint64_t), MeshRendererLayoutHash, DataTypeFlags::None };
        _type = _registry->RegisterType(ownerModuleId, &desc);
        _listener = { nullptr, &MeshRenderSystemImpl::OnRemoved, &MeshRenderSystemImpl::OnMoved, this, &MeshRenderSystemImpl::OnSwapped };
        _registry->AddListener(_type, &_listener);
        _worlds = static_cast<TransformSystemImpl*>(transforms);
        if (_worlds)
            _worlds->AddWorldQueue(&_worldChanges);
    }

    MeshRenderSystemImpl::~MeshRenderSystemImpl() = default;

    void MeshRenderSystemImpl::Shutdown()
    {
        Detach();
    }

    void MeshRenderSystemImpl::Detach()
    {
        DestroyAllRuntime();
        _runtimeRenderer = nullptr;
        if (_registry)
            _registry->RemoveListener(_type, &_listener);
        if (_worlds)
            _worlds->RemoveWorldQueue(&_worldChanges);
        _worlds = nullptr;
        ResetAll();
        _registry = nullptr;
        _resources = nullptr;
        _transforms = nullptr;
    }

    void MeshRenderSystemImpl::ReleaseState(SlotState& state)
    {
        FreeDraws(state);
        if (_resources)
        {
            if (state.Model != 0)
                _resources->Release(_ownerModuleId, state.Model);
            for (ResourceHandle material : state.Materials)
                if (material != 0)
                    _resources->Release(_ownerModuleId, material);
        }
        state = SlotState();
    }

    void MeshRenderSystemImpl::ResetAll()
    {
        for (SlotState& state : _slots)
            ReleaseState(state);
        _slots.clear();
    }

    void MeshRenderSystemImpl::OnRemoved(void* user, ActorID, uint32_t slot)
    {
        auto* self = static_cast<MeshRenderSystemImpl*>(user);
        if (slot < self->_slots.size())
            self->ReleaseState(self->_slots[slot]);
    }

    void MeshRenderSystemImpl::OnSwapped(void* user, uint32_t a, uint32_t b)
    {
        auto* self = static_cast<MeshRenderSystemImpl*>(user);
        const size_t needed = static_cast<size_t>((std::max)(a, b)) + 1;
        if (self->_slots.size() < needed)
            self->_slots.resize(needed);
        std::swap(self->_slots[a], self->_slots[b]);
    }

    void MeshRenderSystemImpl::OnMoved(void* user, ActorID, uint32_t from, uint32_t to)
    {
        auto* self = static_cast<MeshRenderSystemImpl*>(user);
        if (from >= self->_slots.size())
            return;
        if (to >= self->_slots.size())
            self->_slots.resize(static_cast<size_t>(to) + 1);
        self->_slots[to] = std::move(self->_slots[from]);
        self->_slots[from] = SlotState();
    }

    void MeshRenderSystemImpl::Track(SlotState& state, const MeshRendererData& data)
    {
        if (!SameGuid(state.ModelGuid, data.Model) || (state.Model != 0 && _resources->IsStale(state.Model)))
        {
            if (state.Model != 0)
                _resources->Release(_ownerModuleId, state.Model);
            state.Model = 0;
            state.ModelGuid = data.Model;
            if (!IsZero(data.Model) && _modelType != 0)
            {
                const ResourceID id{ data.Model, {} };
                state.Model = _resources->Acquire(_ownerModuleId, _modelType, &id);
            }
        }
        TrackMaterial(state, 0, data.Material);
        const uint32_t submeshes = (std::min)(data.SubmeshCount, MeshRendererMaxSubmeshes);
        for (uint32_t i = 0; i < MeshRendererMaxSubmeshes; ++i)
            TrackMaterial(state, i + 1, i < submeshes ? data.Submeshes[i].Material : ResourceGUID{});
    }

    void MeshRenderSystemImpl::TrackMaterial(SlotState& state, uint32_t index, const ResourceGUID& guid)
    {
        ResourceHandle& handle = state.Materials[index];
        if (SameGuid(state.MaterialGuids[index], guid) && (handle == 0 || !_resources->IsStale(handle)))
            return;
        if (handle != 0)
            _resources->Release(_ownerModuleId, handle);
        handle = 0;
        state.MaterialGuids[index] = guid;
        if (!IsZero(guid) && _materialType != 0)
        {
            const ResourceID id{ guid, {} };
            handle = _resources->Acquire(_ownerModuleId, _materialType, &id);
        }
    }

    uint64_t MeshRenderSystemImpl::DrawMaterial(const SlotState& state, uint32_t index, const ResourceGUID& guid, ActorID owner)
    {
        if (!_overrides.empty() && !IsZero(guid))
        {
            auto found = _overrides.find(owner);
            if (found != _overrides.end() && SameGuid(found->second.Material, guid))
                return found->second.RendererMaterial;
        }
        if (state.Materials[index] != 0)
            return ResolveMaterial(state.Materials[index]);
        return IsZero(guid) ? xg::ResolveDefaultMaterial() : 0;
    }

    void MeshRenderSystemImpl::SetEditorMaterialOverride(ActorID actor, const ResourceGUID* material, uint64_t rendererMaterial)
    {
        _flagChanges.push_back(actor);
        if (!material || IsZero(*material) || rendererMaterial == 0)
            _overrides.erase(actor);
        else
            _overrides[actor] = { *material, rendererMaterial };
    }

    uint64_t MeshRenderSystemImpl::ResolveMaterial(ResourceHandle material)
    {
        if (!_resources)
            return 0;
        const uint64_t resolved = _resources->GetState(material) == ResourceState::Ready ? xg::ResolveMaterial(material) : 0;
        return resolved == 0 && xg::IsMaterialBroken(material) ? xg::ResolveErrorMaterial() : resolved;
    }

    void MeshRenderSystemImpl::SetEditorHidden(const ActorID* actors, uint32_t count)
    {
        ReplaceActors(_editorHidden, actors, count, _flagChanges);
    }

    void MeshRenderSystemImpl::SetEditorSelected(const ActorID* actors, uint32_t count)
    {
        ReplaceActors(_editorSelected, actors, count, _flagChanges);
    }

    SceneDrawFlags MeshRenderSystemImpl::EditorFlagsOf(ActorID actor) const
    {
        uint32_t flags = 0;
        if (IsEditorHidden(actor))
            flags |= static_cast<uint32_t>(SceneDrawFlags::EditorHidden);
        if (IsEditorSelected(actor))
            flags |= static_cast<uint32_t>(SceneDrawFlags::EditorSelected);
        return static_cast<SceneDrawFlags>(flags);
    }

    void MeshRenderSystemImpl::TakeLayerChanges(const SceneGraph* graph)
    {
        if (graph != _graph)
        {
            _graph = graph;
            _layerChanges = 0;
        }
        if (!graph)
            return;
        uint64_t next = 0;
        const uint32_t count = graph->GetLayerChanges(_layerChanges, nullptr, 0, &next);
        if (count == UINT32_MAX)
            _layersUnknown = true;
        else if (count != 0)
        {
            const size_t before = _flagChanges.size();
            _flagChanges.resize(before + count);
            graph->GetLayerChanges(_layerChanges, _flagChanges.data() + before, count, nullptr);
        }
        _layerChanges = next;
    }

    void MeshRenderSystemImpl::FreeDraws(SlotState& state)
    {
        _freed.insert(_freed.end(), state.Draws.begin(), state.Draws.end());
        _drawCount -= static_cast<int32_t>(state.Draws.size());
        _materialDrawCount -= state.MaterialDraws;
        state.Draws.clear();
        state.MaterialDraws = 0;
    }

    bool MeshRenderSystemImpl::NeedsTrack(const SlotState& state, const MeshRendererData& data) const
    {
        if (!SameGuid(state.ModelGuid, data.Model) || (state.Model != 0 && _resources->IsStale(state.Model)))
            return true;
        const uint32_t submeshes = (std::min)(data.SubmeshCount, MeshRendererMaxSubmeshes);
        for (uint32_t i = 0; i < MaterialCount; ++i)
        {
            const ResourceGUID guid = i == 0 ? data.Material : i <= submeshes ? data.Submeshes[i - 1].Material : ResourceGUID{};
            if (!SameGuid(state.MaterialGuids[i], guid) || (state.Materials[i] != 0 && _resources->IsStale(state.Materials[i])))
                return true;
        }
        return false;
    }

    const ModelResourceInfo* MeshRenderSystemImpl::DrawnModel(const SlotState& state, const MeshRendererData& data, bool active) const
    {
        if (!active || (static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(MeshRendererFlags::Hidden)) != 0 || state.Model == 0
            || _resources->GetState(state.Model) != ResourceState::Ready)
            return nullptr;
        const auto* model = static_cast<const ModelResourceInfo*>(_resources->GetData(state.Model));
        return model && model->Parts ? model : nullptr;
    }

    void MeshRenderSystemImpl::BuildDraws(const MeshRendererData& data, const ModelResourceInfo& model, const float* world, SceneDrawFlags flags, uint32_t layer, std::vector<SceneDraw>& draws) const
    {
        const uint32_t submeshes = (std::min)(data.SubmeshCount, MeshRendererMaxSubmeshes);
        const ResourceGUID* items = submeshes != 0 ? GetModelPartItems(&model) : nullptr;
        for (int32_t part = 0; part < model.PartCount; ++part)
        {
            uint64_t material = 0;
            for (uint32_t s = 0; items && s < submeshes; ++s)
            {
                const MeshRendererSubmesh& entry = data.Submeshes[s];
                if (!SameGuid(entry.Submesh, items[part]))
                    continue;
                material = (static_cast<uint32_t>(entry.Flags) & static_cast<uint32_t>(MeshRendererSubmeshFlags::Hidden)) != 0 ? UINT64_MAX : s + 1;
                break;
            }
            if (material == UINT64_MAX)
                continue;
            SceneDraw draw = {};
            draw.Mesh = model.Parts[part].Mesh;
            draw.Material = material;
            draw.Flags = flags;
            draw.Layer = layer;
            Multiply(model.Parts[part].World, world, draw.World);
            draws.push_back(draw);
        }
    }

    void MeshRenderSystemImpl::AssignDraws(SceneDrawList& list, SlotState& state, const MeshRendererData& data, ActorID owner, bool drawn, SceneDraw* draws, size_t count)
    {
        int32_t materialDraws = 0;
        const uint64_t fallback = drawn ? DrawMaterial(state, 0, data.Material, owner) : 0;
        for (size_t i = 0; i < count; ++i)
        {
            const uint32_t index = static_cast<uint32_t>(draws[i].Material);
            draws[i].Material = index == 0 ? fallback : DrawMaterial(state, index, data.Submeshes[index - 1].Material, owner);
            if (draws[i].Material != 0)
                ++materialDraws;
        }
        _drawCount += static_cast<int32_t>(count) - static_cast<int32_t>(state.Draws.size());
        _materialDrawCount += materialDraws - state.MaterialDraws;
        state.MaterialDraws = materialDraws;
        list.Assign(state.Draws, draws, count, owner);
    }

    void MeshRenderSystemImpl::UpdateElement(SceneDrawList& list, uint32_t slot, const MeshRendererData& data, ActorID owner, bool active)
    {
        SlotState& state = _slots[slot];
        _draws.clear();
        if (active)
            Track(state, data);
        const ModelResourceInfo* model = DrawnModel(state, data, active);
        if (model)
        {
            float world[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            if (_transforms && _transforms->Has(owner))
                _transforms->GetWorldMatrix(owner, world);
            BuildDraws(data, *model, world, EditorFlagsOf(owner), LayerOf(owner), _draws);
        }
        AssignDraws(list, state, data, owner, model != nullptr, _draws.data(), _draws.size());
    }

    void MeshRenderSystemImpl::UpdateOnWorkers(SceneDrawList& list, FrameSteps& steps, const MeshRendererData* elements, const ActorID* owners, uint32_t activeCount)
    {
        const uint32_t count = static_cast<uint32_t>(_work.size());
        const uint32_t batches = (count + BatchSize - 1) / BatchSize;
        if (_built.size() < batches)
            _built.resize(batches);
        steps.ForEachBatch(count, BatchSize, [&](uint32_t begin, uint32_t end)
        {
            BuiltBatch& built = _built[begin / BatchSize];
            built.Draws.clear();
            built.Counts.assign(end - begin, 0);
            built.Kinds.assign(end - begin, BuiltKind::NotDrawn);
            for (uint32_t i = begin; i < end; ++i)
            {
                const uint32_t slot = _work[i];
                const SlotState& state = _slots[slot];
                const MeshRendererData& data = elements[slot];
                const bool active = slot < activeCount;
                BuiltKind& kind = built.Kinds[i - begin];
                if (active && NeedsTrack(state, data))
                {
                    kind = BuiltKind::MainThread;
                    continue;
                }
                const ModelResourceInfo* model = DrawnModel(state, data, active);
                if (!model)
                    continue;
                float world[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
                if (_worlds && _worlds->PeekWorldMatrix(owners[slot], world) == TransformSystemImpl::Peek::Outdated)
                {
                    kind = BuiltKind::MainThread;
                    continue;
                }
                kind = BuiltKind::Drawn;
                const size_t before = built.Draws.size();
                BuildDraws(data, *model, world, EditorFlagsOf(owners[slot]), LayerOf(owners[slot]), built.Draws);
                built.Counts[i - begin] = static_cast<uint32_t>(built.Draws.size() - before);
            }
        });
        const uint64_t version = _resources->GetChangeVersion();
        for (uint32_t batch = 0; batch < batches; ++batch)
        {
            BuiltBatch& built = _built[batch];
            SceneDraw* draws = built.Draws.data();
            for (uint32_t i = 0; i < built.Counts.size(); ++i)
            {
                const uint32_t slot = _work[static_cast<size_t>(batch) * BatchSize + i];
                if (built.Kinds[i] == BuiltKind::MainThread || _resources->GetChangeVersion() != version)
                    UpdateElement(list, slot, elements[slot], owners[slot], slot < activeCount);
                else
                    AssignDraws(list, _slots[slot], elements[slot], owners[slot], built.Kinds[i] == BuiltKind::Drawn, draws, built.Counts[i]);
                draws += built.Counts[i];
            }
        }
    }

    void MeshRenderSystemImpl::Update(Renderer* renderer, SceneDrawList& list, FrameSteps* steps)
    {
        if (!_registry || !_resources)
            return;
        if (renderer != _renderer)
        {
            for (SlotState& state : _slots)
                state = SlotState();
            _slots.clear();
            _freed.clear();
            _runtimeSlots.clear();
            _renderer = renderer;
            _modelType = 0;
            _materialType = 0;
            _drawCount = 0;
            _materialDrawCount = 0;
            _updateAll = true;
        }
        _changedActors.clear();
        _changedActors.swap(_worldChanges);
        _changedActors.insert(_changedActors.end(), _flagChanges.begin(), _flagChanges.end());
        _flagChanges.clear();
        if (!renderer)
            return;
        if (_modelType == 0)
            _modelType = _resources->FindType(ModelResourceType);
        if (_materialType == 0)
            _materialType = _resources->FindType(MaterialResourceType);

        const uint64_t resourceVersion = _resources->GetChangeVersion();
        const bool all = _updateAll || _layersUnknown || resourceVersion != _resourceVersion;
        _resourceVersion = resourceVersion;
        _updateAll = false;
        _layersUnknown = false;
        ++_pass;

        const ActorID* owners = nullptr;
        uint32_t count = 0;
        uint32_t activeCount = 0;
        const auto* elements = static_cast<const MeshRendererData*>(_registry->PeekDense(_type, &owners, &count, &activeCount));
        if (_slots.size() < count)
            _slots.resize(count);
        list.Assign(_freed, nullptr, 0);
        _touched.resize(count);
        const uint32_t touched = _registry->TakeTouched(_type, _touched.data(), count);
        _work.clear();
        const auto add = [this](uint32_t slot)
        {
            if (_slots[slot].Pass == _pass)
                return;
            _slots[slot].Pass = _pass;
            _work.push_back(slot);
        };
        if (all)
        {
            for (uint32_t i = 0; i < count; ++i)
                add(i);
        }
        else
        {
            for (uint32_t i = 0; i < touched; ++i)
                add(_touched[i]);
            for (ActorID actor : _changedActors)
                if (const int32_t slot = _registry->GetSlot(_type, actor); slot >= 0)
                    add(static_cast<uint32_t>(slot));
        }
        if (steps && steps->HasWorkers() && _work.size() >= SmallestSplit)
            UpdateOnWorkers(list, *steps, elements, owners, activeCount);
        else
            for (const uint32_t slot : _work)
                UpdateElement(list, slot, elements[slot], owners[slot], slot < activeCount);

        const size_t runtimeDraws = renderer == _runtimeRenderer ? _runtimeDraws.size() : 0;
        _drawCount += static_cast<int32_t>(runtimeDraws) - static_cast<int32_t>(_runtimeSlots.size());
        list.Assign(_runtimeSlots, _runtimeDraws.data(), runtimeDraws);
        _runtimeDraws.clear();
    }

    void MeshRenderSystemImpl::SetRenderer(Renderer* renderer)
    {
        if (renderer == _runtimeRenderer)
            return;
        DestroyAllRuntime();
        _runtimeRenderer = renderer;
    }

    MeshRenderSystemImpl::RuntimeObject* MeshRenderSystemImpl::FindRuntime(RuntimeObjectKind kind, uint64_t id)
    {
        for (RuntimeObject& object : _runtime)
            if (object.Kind == kind && object.Id == id)
                return &object;
        return nullptr;
    }

    void MeshRenderSystemImpl::DestroyRuntime(const RuntimeObject& object)
    {
        if (!_runtimeRenderer)
            return;
        switch (object.Kind)
        {
        case RuntimeObjectKind::Mesh: _runtimeRenderer->DestroyMesh(object.Id); break;
        case RuntimeObjectKind::Texture: _runtimeRenderer->DestroyTexture(object.Id); break;
        case RuntimeObjectKind::Material: _runtimeRenderer->DestroyMaterial(object.Id); break;
        }
    }

    void MeshRenderSystemImpl::DestroyAllRuntime()
    {
        for (const RuntimeObject& object : _runtime)
            DestroyRuntime(object);
        _runtime.clear();
        _runtimeDraws.clear();
    }

    uint64_t MeshRenderSystemImpl::CreateRuntimeMesh(uint32_t module, const RuntimeMeshDesc* desc)
    {
        if (!_runtimeRenderer || !desc || desc->Size < sizeof(RuntimeMeshDesc) || !desc->Vertices || !desc->Indices || desc->VertexCount == 0
            || desc->IndexCount == 0 || desc->IndexCount % 3 != 0 || desc->VertexCount > static_cast<uint32_t>(INT32_MAX)
            || desc->IndexCount > static_cast<uint32_t>(INT32_MAX))
            return 0;
        for (uint32_t i = 0; i < desc->IndexCount; ++i)
            if (desc->Indices[i] >= desc->VertexCount)
                return 0;
        MeshDesc mesh = {};
        mesh.VertexCount = static_cast<int32_t>(desc->VertexCount);
        mesh.Stride = static_cast<int32_t>(RuntimeMeshVertexSize);
        mesh.Vertices = desc->Vertices;
        mesh.IndexCount = static_cast<int32_t>(desc->IndexCount);
        mesh.Format = IndexFormat::UInt32;
        mesh.Indices = desc->Indices;
        const uint64_t id = _runtimeRenderer->CreateMesh(&mesh);
        if (id != 0)
            _runtime.push_back({ RuntimeObjectKind::Mesh, module, id });
        return id;
    }

    uint64_t MeshRenderSystemImpl::CreateRuntimeTexture(uint32_t module, const RuntimeTextureDesc* desc)
    {
        if (!_runtimeRenderer || !desc || desc->Size < sizeof(RuntimeTextureDesc) || !desc->Pixels || desc->Width == 0 || desc->Height == 0
            || desc->Width > 16384 || desc->Height > 16384)
            return 0;
        TextureDesc texture = {};
        texture.Width = static_cast<int32_t>(desc->Width);
        texture.Height = static_cast<int32_t>(desc->Height);
        texture.MipCount = 1;
        texture.Format = TextureFormat::RGBA8;
        texture.Flags = (static_cast<uint32_t>(desc->Flags) & static_cast<uint32_t>(RuntimeTextureFlags::SRGB)) != 0 ? TextureFlags::SRGB : TextureFlags::None;
        TextureMip mip = {};
        mip.Data = desc->Pixels;
        mip.RowPitch = desc->Width * 4;
        mip.Size = static_cast<uint64_t>(mip.RowPitch) * desc->Height;
        const uint64_t id = _runtimeRenderer->CreateTexture(&texture, &mip);
        if (id != 0)
            _runtime.push_back({ RuntimeObjectKind::Texture, module, id });
        return id;
    }

    uint64_t MeshRenderSystemImpl::CreateRuntimeMaterial(uint32_t module, const RuntimeMaterialDesc* desc)
    {
        if (!_runtimeRenderer || !desc || desc->Size < sizeof(RuntimeMaterialDesc) || desc->Shader == 0)
            return 0;
        MaterialDesc material = {};
        material.Shader = desc->Shader;
        std::memcpy(material.Textures, desc->Textures, sizeof(material.Textures));
        std::memcpy(material.Params, desc->Params, sizeof(material.Params));
        const uint64_t id = _runtimeRenderer->CreateMaterial(&material);
        if (id != 0)
            _runtime.push_back({ RuntimeObjectKind::Material, module, id });
        return id;
    }

    bool MeshRenderSystemImpl::UpdateRuntimeMaterial(uint32_t module, uint64_t material, const RuntimeMaterialDesc* desc)
    {
        const RuntimeObject* object = FindRuntime(RuntimeObjectKind::Material, material);
        if (!_runtimeRenderer || !object || object->Module != module || !desc || desc->Size < sizeof(RuntimeMaterialDesc) || desc->Shader == 0)
            return false;
        MaterialDesc updated = {};
        updated.Shader = desc->Shader;
        std::memcpy(updated.Textures, desc->Textures, sizeof(updated.Textures));
        std::memcpy(updated.Params, desc->Params, sizeof(updated.Params));
        return _runtimeRenderer->UpdateMaterial(material, &updated);
    }

    bool MeshRenderSystemImpl::DestroyRuntimeObject(uint32_t module, RuntimeObjectKind kind, uint64_t id)
    {
        for (size_t i = 0; i < _runtime.size(); ++i)
        {
            if (_runtime[i].Kind != kind || _runtime[i].Id != id || _runtime[i].Module != module)
                continue;
            DestroyRuntime(_runtime[i]);
            _runtime.erase(_runtime.begin() + static_cast<std::ptrdiff_t>(i));
            return true;
        }
        return false;
    }

    bool MeshRenderSystemImpl::DrawRuntimeMesh(uint64_t mesh, uint64_t material, const float* world)
    {
        if (!world || !FindRuntime(RuntimeObjectKind::Mesh, mesh))
            return false;
        SceneDraw draw = {};
        draw.Mesh = mesh;
        draw.Material = material;
        std::memcpy(draw.World, world, sizeof(draw.World));
        _runtimeDraws.push_back(draw);
        return true;
    }

    void MeshRenderSystemImpl::ReleaseRuntimeObjects(uint32_t module)
    {
        for (size_t i = _runtime.size(); i-- > 0;)
        {
            if (_runtime[i].Module != module)
                continue;
            DestroyRuntime(_runtime[i]);
            _runtime.erase(_runtime.begin() + static_cast<std::ptrdiff_t>(i));
        }
    }

    uint32_t MeshRenderSystemImpl::GetRuntimeObjectCount(uint32_t module) const
    {
        uint32_t count = 0;
        for (const RuntimeObject& object : _runtime)
            if (object.Module == module)
                ++count;
        return count;
    }
}
