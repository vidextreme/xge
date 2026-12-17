// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "MeshRenderSystemImpl.h"
#include "MaterialResources.h"
#include "ModelResources.h"
#include "xgTransforms.h"

namespace xg
{
    namespace
    {
        constexpr uint64_t MeshRendererLayoutHash = 0x6d72'0002'01a8ull;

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
        ResetAll();
        _registry = nullptr;
        _resources = nullptr;
        _transforms = nullptr;
    }

    void MeshRenderSystemImpl::ReleaseState(SlotState& state)
    {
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
        self->_slots[to] = self->_slots[from];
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
        _editorHidden.clear();
        for (uint32_t i = 0; actors && i < count; ++i)
            _editorHidden.insert(actors[i]);
    }

    void MeshRenderSystemImpl::SetEditorSelected(const ActorID* actors, uint32_t count)
    {
        _editorSelected.clear();
        for (uint32_t i = 0; actors && i < count; ++i)
            _editorSelected.insert(actors[i]);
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

    void MeshRenderSystemImpl::Update(Renderer* renderer, const std::vector<SceneDraw>& before)
    {
        if (!_registry || !_resources)
            return;
        if (renderer != _renderer)
        {
            for (SlotState& state : _slots)
                state = SlotState();
            _slots.clear();
            _renderer = renderer;
            _modelType = 0;
            _materialType = 0;
        }
        _draws.assign(before.begin(), before.end());
        _drawCount = 0;
        _materialDrawCount = 0;
        if (!renderer)
            return;
        if (_modelType == 0)
            _modelType = _resources->FindType(ModelResourceType);
        if (_materialType == 0)
            _materialType = _resources->FindType(MaterialResourceType);

        const ActorID* owners = nullptr;
        uint32_t count = 0;
        auto* elements = static_cast<const MeshRendererData*>(_registry->GetDenseActive(_type, &owners, &count));
        if (_slots.size() < count)
            _slots.resize(count);
        for (uint32_t i = 0; i < count && elements; ++i)
        {
            const MeshRendererData& data = elements[i];
            SlotState& state = _slots[i];
            Track(state, data);
            if ((static_cast<uint32_t>(data.Flags) & static_cast<uint32_t>(MeshRendererFlags::Hidden)) != 0 || state.Model == 0
                || _resources->GetState(state.Model) != ResourceState::Ready)
                continue;
            const auto* model = static_cast<const ModelResourceInfo*>(_resources->GetData(state.Model));
            if (!model || !model->Parts)
                continue;
            float actorWorld[16] = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            if (_transforms && _transforms->Has(owners[i]))
                _transforms->GetWorldMatrix(owners[i], actorWorld);
            const uint32_t submeshes = (std::min)(data.SubmeshCount, MeshRendererMaxSubmeshes);
            const ResourceGUID* items = submeshes != 0 ? GetModelPartItems(model) : nullptr;
            const uint64_t fallback = DrawMaterial(state, 0, data.Material, owners[i]);
            const SceneDrawFlags flags = EditorFlagsOf(owners[i]);
            for (int32_t part = 0; part < model->PartCount; ++part)
            {
                uint64_t material = fallback;
                for (uint32_t s = 0; items && s < submeshes; ++s)
                {
                    const MeshRendererSubmesh& entry = data.Submeshes[s];
                    if (!SameGuid(entry.Submesh, items[part]))
                        continue;
                    if ((static_cast<uint32_t>(entry.Flags) & static_cast<uint32_t>(MeshRendererSubmeshFlags::Hidden)) != 0)
                        material = UINT64_MAX;
                    else
                        material = DrawMaterial(state, s + 1, entry.Material, owners[i]);
                    break;
                }
                if (material == UINT64_MAX)
                    continue;
                SceneDraw draw = {};
                draw.Mesh = model->Parts[part].Mesh;
                draw.Material = material;
                draw.Flags = flags;
                Multiply(model->Parts[part].World, actorWorld, draw.World);
                _draws.push_back(draw);
                if (material != 0)
                    ++_materialDrawCount;
            }
        }
        if (renderer == _runtimeRenderer)
            _draws.insert(_draws.end(), _runtimeDraws.begin(), _runtimeDraws.end());
        _runtimeDraws.clear();
        _drawCount = static_cast<int32_t>(_draws.size() - before.size());
        renderer->SetSceneDraws(_draws.data(), static_cast<uint32_t>(_draws.size()));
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
