// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "RenderSceneSystemImpl.h"
#include "MoodResources.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg
{
    namespace
    {
        constexpr uint64_t CameraLayoutHash = 0x6361'0003'0060ull;
        constexpr uint64_t MoodZoneLayoutHash = 0x766f'0002'0030ull;
        constexpr float DefaultShadowDistance = 50.0f;
        constexpr float DefaultShadowBias = 0.0005f;
        constexpr float DefaultShadowNormalBias = 0.02f;
        constexpr uint32_t DefaultShadowCascades = 4;
    }

    RenderSceneSystemImpl::RenderSceneSystemImpl(ComponentDataRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId)
        : _registry(registry)
        , _transforms(transforms)
        , _moduleId(ownerModuleId)
    {
        const DataTypeDesc desc = { CameraDataKey, sizeof(CameraData), alignof(CameraData), CameraLayoutHash, DataTypeFlags::None };
        _cameraType = registry ? registry->RegisterType(ownerModuleId, &desc) : 0;
        const DataTypeDesc zone = { MoodZoneDataKey, sizeof(MoodZoneData), alignof(MoodZoneData), MoodZoneLayoutHash, DataTypeFlags::None };
        _moodZoneType = registry ? registry->RegisterType(ownerModuleId, &zone) : 0;
    }

    RenderSceneSystemImpl::~RenderSceneSystemImpl() = default;

    void RenderSceneSystemImpl::Shutdown()
    {
        Detach();
    }

    void RenderSceneSystemImpl::Detach()
    {
        ReleaseTargets();
        ReleaseMoods();
        _pipelines.Forget();
        _pipelines.SetResources(nullptr, 0, 0);
        _noCode.SetResources(nullptr, 0, 0, 0);
        _resources = nullptr;
        _textureType = 0;
        _moodResources = nullptr;
        _moodType = 0;
        _moodZones.clear();
        _moodEntries.clear();
        _lines.clear();
        _lines.shrink_to_fit();
        _cameras.clear();
        _hasEnvironment = false;
        _registry = nullptr;
        _transforms = nullptr;
        _hasStats = false;
        _renderer = nullptr;
        _detached = true;
    }

    uint64_t RenderSceneSystemImpl::RegisterRenderFeatureType(uint32_t moduleId, const XG_RenderFeatureTypeDesc* desc)
    {
        return _renderer ? _renderer->RegisterRenderFeatureType(moduleId, desc) : 0;
    }

    void RenderSceneSystemImpl::UnregisterRenderFeatureType(uint64_t type)
    {
        if (_renderer)
            _renderer->UnregisterRenderFeatureType(type);
    }

    uint64_t RenderSceneSystemImpl::FindRenderFeatureType(const char* id) const
    {
        return _renderer ? _renderer->FindRenderFeatureType(id) : 0;
    }

    uint32_t RenderSceneSystemImpl::GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const
    {
        return _renderer ? _renderer->GetRenderFeatureTypes(infos, capacity) : 0;
    }

    bool RenderSceneSystemImpl::GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const
    {
        return _renderer && _renderer->GetRenderFeatureTypeSlot(type, slot, desc);
    }

    uint64_t RenderSceneSystemImpl::AddRenderFeature(uint32_t moduleId, uint64_t type, const XG_RenderFeatureDesc* desc)
    {
        return _renderer ? _renderer->AddRenderFeature(moduleId, type, desc) : 0;
    }

    void RenderSceneSystemImpl::RemoveRenderFeature(uint64_t feature)
    {
        if (_renderer)
            _renderer->RemoveRenderFeature(feature);
    }

    void RenderSceneSystemImpl::SetRenderFeatureEnabled(uint64_t feature, bool enabled)
    {
        if (_renderer)
            _renderer->SetRenderFeatureEnabled(feature, enabled);
    }

    int32_t RenderSceneSystemImpl::GetRenderFeatureState(uint64_t feature) const
    {
        return _renderer ? _renderer->GetRenderFeatureState(feature) : XG_RenderFeatureUnknown;
    }

    bool RenderSceneSystemImpl::GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const
    {
        return _renderer && _renderer->GetRenderFeatureTypeSetting(type, setting, desc);
    }

    uint64_t RenderSceneSystemImpl::GetRenderFeatureType(uint64_t feature) const
    {
        return _renderer ? _renderer->GetRenderFeatureType(feature) : 0;
    }

    uint32_t RenderSceneSystemImpl::GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const
    {
        return _renderer ? _renderer->GetRenderFeatureSettings(feature, data, size) : 0;
    }

    bool RenderSceneSystemImpl::SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size)
    {
        return _renderer && _renderer->SetRenderFeatureSettings(feature, offset, data, size);
    }

    uint32_t RenderSceneSystemImpl::GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const
    {
        return _renderer ? _renderer->GetRenderPipelineLayout(entries, capacity) : 0;
    }

    bool RenderSceneSystemImpl::SetRenderBasePipeline(uint32_t viewKinds, const char* base)
    {
        return _renderer && _renderer->SetRenderBasePipeline(viewKinds, base);
    }

    const char* RenderSceneSystemImpl::GetRenderBasePipeline(uint32_t index) const
    {
        return _renderer ? _renderer->GetRenderBasePipeline(index) : nullptr;
    }

    uint32_t RenderSceneSystemImpl::GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const
    {
        return _renderer ? _renderer->GetRenderBasePipelineLayout(base, entries, capacity) : 0;
    }

    const char* RenderSceneSystemImpl::GetRenderBasePipelineOf(uint32_t viewKind) const
    {
        return _renderer ? _renderer->GetRenderBasePipelineOf(viewKind) : nullptr;
    }

    uint32_t RenderSceneSystemImpl::GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const
    {
        return _renderer ? _renderer->GetRenderFeatures(infos, capacity) : 0;
    }

    uint32_t RenderSceneSystemImpl::GetRenderQualityTier() const
    {
        return _renderer ? _renderer->GetRenderQualityTier() : XG_RenderQualityHigh;
    }

    void RenderSceneSystemImpl::SetRenderQualityTier(uint32_t tier)
    {
        if (_renderer)
            _renderer->SetRenderQualityTier(tier);
    }

    uint32_t RenderSceneSystemImpl::GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const
    {
        return _renderer ? _renderer->GetRenderFeatureTypeDefaults(type, data, size) : 0;
    }

    uint32_t RenderSceneSystemImpl::GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const
    {
        return _renderer ? _renderer->GetRenderFeatureSettingsAt(feature, position, data, size) : 0;
    }

    bool RenderSceneSystemImpl::AddDebugLines(const DebugLine* lines, uint32_t count)
    {
        if (_detached || !lines || count == 0)
            return count == 0;
        if (_lines.size() + count > MaxDebugLines)
        {
            if (!_overflowReported)
                xg::Log(xg::MessageType::Warning, "[Render] More than %u debug lines in one frame; the rest are dropped", MaxDebugLines);
            _overflowReported = true;
            return false;
        }
        _lines.insert(_lines.end(), lines, lines + count);
        return true;
    }

    void RenderSceneSystemImpl::SetTextureResources(ResourceSystem* resources, ResourceTypeID textureType)
    {
        ReleaseTargets();
        _boundTextures.clear();
        _resources = resources;
        _textureType = textureType;
    }

    void RenderSceneSystemImpl::SetRenderer(Renderer* renderer)
    {
        const bool changed = renderer != _renderer;
        if (changed)
        {
            _pipelines.Forget();
            for (ScriptMood& mood : _scriptMoods)
                mood.Rendered = 0;
        }
        _renderer = renderer;
        if (changed && renderer)
            _noCode.Register(*this);
        if (changed && renderer && _hasPipelineBudget)
            renderer->SetPipelineBudget(_pipelineBudget);
        if (changed && renderer && _renderScale > 0.0f)
            renderer->SetRenderScale(_renderScale);
        if (changed && renderer)
        {
            renderer->SetLightShadowAtlas(_lightShadowAtlas);
            renderer->SetSoftShadows(_softShadows);
            renderer->SetAntiAliasing(_antiAliasing);
            std::fill_n(_sentTonemaps, 4, -1);
        }
    }

    void RenderSceneSystemImpl::SetLightShadowAtlas(uint32_t size)
    {
        _lightShadowAtlas = size;
        if (_renderer)
            _renderer->SetLightShadowAtlas(size);
    }

    void RenderSceneSystemImpl::SetSoftShadows(uint32_t way)
    {
        _softShadows = way;
        if (_renderer)
            _renderer->SetSoftShadows(way);
    }

    void RenderSceneSystemImpl::SetAntiAliasing(uint32_t way)
    {
        _antiAliasing = way;
        if (_renderer)
            _renderer->SetAntiAliasing(way);
    }

    void RenderSceneSystemImpl::SetRenderScale(float scale)
    {
        _renderScale = scale;
        if (_renderer)
            _renderer->SetRenderScale(scale);
    }

    float RenderSceneSystemImpl::GetRenderScale() const
    {
        return _renderer ? _renderer->GetRenderScale() : 1.0f;
    }

    void RenderSceneSystemImpl::SetPipelineBudget(uint32_t budget)
    {
        _pipelineBudget = budget;
        _hasPipelineBudget = true;
        if (_renderer)
            _renderer->SetPipelineBudget(budget);
    }

    void RenderSceneSystemImpl::SetPassResources(ResourceSystem* resources, ResourceTypeID shaderType, ResourceTypeID materialType)
    {
        _noCode.SetResources(resources, shaderType, materialType, _moduleId);
    }

    void RenderSceneSystemImpl::SetPipelineResources(ResourceSystem* resources, ResourceTypeID pipelineType)
    {
        _pipelines.SetResources(resources, pipelineType, _moduleId);
    }

    void RenderSceneSystemImpl::SetMoodResources(ResourceSystem* resources, ResourceTypeID moodType)
    {
        ReleaseMoods();
        _moodResources = resources;
        _moodType = moodType;
    }

    void RenderSceneSystemImpl::ReleaseMoods()
    {
        for (const MoodUse& use : _moods)
            ReleaseMood(use);
        _moods.clear();
    }

    void RenderSceneSystemImpl::ReleaseMood(const MoodUse& use)
    {
        if (!_moodResources)
            return;
        if (use.Handle != 0)
            _moodResources->Release(_moduleId, use.Handle);
        if (use.Next != 0)
            _moodResources->Release(_moduleId, use.Next);
    }

    RenderSceneSystemImpl::MoodContent RenderSceneSystemImpl::UseMood(const ResourceGUID& mood)
    {
        const MoodContent asset = UseMoodAsset(mood);
        for (const MoodDraft& draft : _moodDrafts)
            if (draft.Mood.Hi == mood.Hi && draft.Mood.Lo == mood.Lo)
                return UseScriptMood(draft.Script);
        return asset;
    }

    void RenderSceneSystemImpl::SetMoodDraft(const ResourceGUID* mood, uint64_t scriptMood)
    {
        if (!mood || IsZero(*mood))
            return;
        std::erase_if(_moodDrafts, [&](const MoodDraft& draft) { return draft.Mood.Hi == mood->Hi && draft.Mood.Lo == mood->Lo; });
        const ScriptMood* made = scriptMood != 0 ? FindScriptMood(scriptMood) : nullptr;
        if (made && !made->Released)
            _moodDrafts.push_back({ *mood, scriptMood });
    }

    RenderSceneSystemImpl::MoodContent RenderSceneSystemImpl::UseMoodAsset(const ResourceGUID& mood)
    {
        if (!_moodResources || _moodType == 0 || IsZero(mood))
            return {};
        const ResourceID id = { mood, {} };
        auto use = std::find_if(_moods.begin(), _moods.end(), [&](const MoodUse& entry) { return entry.Mood.Hi == mood.Hi && entry.Mood.Lo == mood.Lo; });
        if (use == _moods.end())
        {
            MoodUse added;
            added.Mood = mood;
            added.Handle = _moodResources->Acquire(_moduleId, _moodType, &id);
            use = _moods.insert(_moods.end(), added);
        }
        else if (!use->Seen && use->Next == 0 && use->Handle != 0 && _moodResources->IsStale(use->Handle))
            use->Next = _moodResources->Acquire(_moduleId, _moodType, &id);
        use->Seen = true;
        if (use->Next != 0)
        {
            const ResourceState next = _moodResources->GetState(use->Next);
            if (next != ResourceState::Pending)
            {
                _moodResources->Release(_moduleId, use->Handle);
                use->Handle = use->Next;
                use->Next = 0;
            }
        }
        if (use->Handle == 0 || _moodResources->GetState(use->Handle) != ResourceState::Ready)
            return {};
        const auto* info = static_cast<const MoodResourceInfo*>(_moodResources->GetData(use->Handle));
        return info ? MoodContent{ true, info->MoodId, info->Reverb } : MoodContent{};
    }

    bool RenderSceneSystemImpl::IsMoodSettled(const ResourceGUID& mood)
    {
        if (!_moodResources || _moodType == 0 || IsZero(mood) || UseMood(mood).Ready)
            return true;
        const auto use = std::find_if(_moods.begin(), _moods.end(), [&](const MoodUse& entry) { return entry.Mood.Hi == mood.Hi && entry.Mood.Lo == mood.Lo; });
        return use == _moods.end() || use->Handle == 0 || _moodResources->GetState(use->Handle) == ResourceState::Failed;
    }

    SceneMoodZone RenderSceneSystemImpl::LayerZone(MoodLayer layer, float weight, int32_t priority)
    {
        SceneMoodZone zone = {};
        zone.Shape = MoodZoneShape::Global;
        zone.Weight = weight;
        zone.Layer = layer;
        zone.Priority = priority;
        zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
        return zone;
    }

    float RenderSceneSystemImpl::PreviewKeeps(MoodLayer layer, uint64_t id, float weight) const
    {
        if (_moodPreview.Layer == static_cast<uint32_t>(MoodLayer::Project))
            return weight * (1.0f - _moodPreview.Weight);
        return _moodPreview.Layer == static_cast<uint32_t>(layer) && _moodPreview.Id == id ? weight * _moodPreview.Weight : weight;
    }

    MoodEntry& RenderSceneSystemImpl::AddMood(const MoodContent& mood, const ResourceGUID& asset, const SceneMoodZone& zone, uint64_t id, ActorID actor)
    {
        MoodEntry entry;
        entry.Zone = zone;
        entry.Zone.Mood = mood.Rendered;
        entry.Mood = asset;
        entry.Reverb = mood.Reverb;
        entry.Actor = actor;
        entry.Id = id;
        _moodEntries.push_back(entry);
        return _moodEntries.back();
    }

    uint32_t RenderSceneSystemImpl::GetMoodStack(const float* position, MoodStackEntry* entries, uint32_t capacity) const
    {
        for (size_t i = 0; entries && position && i < _moodEntries.size() && i < capacity; ++i)
        {
            const MoodEntry& entry = _moodEntries[i];
            MoodStackEntry& out = entries[i];
            out = {};
            out.Mood = entry.Mood;
            out.Actor = entry.Actor;
            out.Id = entry.Id;
            out.Script = entry.Script;
            out.Layer = static_cast<uint32_t>(entry.Zone.Layer);
            out.Priority = entry.Zone.Priority;
            out.Weight = MoodZoneWeight(entry.Zone, position);
        }
        return static_cast<uint32_t>(_moodEntries.size());
    }

    bool RenderSceneSystemImpl::GetScriptMoodValue(uint64_t mood, const char* type, const char* setting, float* value) const
    {
        for (const ScriptMood& made : _scriptMoods)
        {
            if (made.Id != mood || !type || !setting)
                continue;
            for (const ScriptMood::Value& held : made.Values)
            {
                if (held.Type != type || held.Setting != setting)
                    continue;
                if (value)
                    std::copy_n(held.Data, 4, value);
                return true;
            }
        }
        return false;
    }

    void RenderSceneSystemImpl::SetSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings* scenes, uint32_t count)
    {
        _stack.SetScenes(moduleId, scenes, count);
    }

    void RenderSceneSystemImpl::AddSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings& scene)
    {
        _stack.AddScene(moduleId, scene);
    }

    uint64_t RenderSceneSystemImpl::CreateScriptMood(uint32_t moduleId)
    {
        ScriptMood mood;
        mood.Id = _nextScriptMood++;
        mood.ModuleId = moduleId;
        _scriptMoods.push_back(std::move(mood));
        return _scriptMoods.back().Id;
    }

    RenderSceneSystemImpl::ScriptMood* RenderSceneSystemImpl::FindScriptMood(uint64_t id)
    {
        for (ScriptMood& mood : _scriptMoods)
            if (mood.Id == id)
                return &mood;
        return nullptr;
    }

    bool RenderSceneSystemImpl::SetScriptMoodValue(uint64_t id, const char* type, const char* setting, const float* value)
    {
        ScriptMood* mood = FindScriptMood(id);
        if (!mood || mood->Released || !type || !setting)
            return false;
        const auto at = std::find_if(mood->Values.begin(), mood->Values.end(), [&](const ScriptMood::Value& v) { return v.Type == type && v.Setting == setting; });
        if (!value)
        {
            if (at == mood->Values.end())
                return false;
            mood->Values.erase(at);
            mood->Changed = true;
            return true;
        }
        for (int i = 0; i < 4; ++i)
            if (!std::isfinite(value[i]))
                return false;
        if (at != mood->Values.end())
        {
            if (std::memcmp(at->Data, value, sizeof(at->Data)) == 0)
                return true;
            std::memcpy(at->Data, value, sizeof(at->Data));
        }
        else
        {
            ScriptMood::Value added{ type, setting };
            std::memcpy(added.Data, value, sizeof(added.Data));
            mood->Values.push_back(std::move(added));
        }
        mood->Changed = true;
        return true;
    }

    void RenderSceneSystemImpl::ReleaseScriptMood(uint64_t id)
    {
        if (ScriptMood* mood = FindScriptMood(id))
            mood->Released = true;
        PruneScriptMoods();
    }

    RenderSceneSystemImpl::MoodContent RenderSceneSystemImpl::UseScriptMood(uint64_t id)
    {
        ScriptMood* mood = FindScriptMood(id);
        if (!mood)
            return {};
        if (mood->Changed || (_renderer && mood->Rendered == 0))
        {
            std::vector<RenderMoodOverride> records;
            mood->Reverb = {};
            for (const ScriptMood::Value& value : mood->Values)
            {
                if (mood->Reverb.Read(value.Type.c_str(), value.Setting.c_str(), value.Data[0]))
                    continue;
                RenderMoodOverride record = {};
                record.Type = value.Type.c_str();
                record.Setting = value.Setting.c_str();
                std::memcpy(record.Value, value.Data, sizeof(record.Value));
                records.push_back(record);
            }
            RenderMoodDesc desc = {};
            desc.Size = sizeof(RenderMoodDesc);
            desc.OverrideCount = static_cast<uint32_t>(records.size());
            desc.Overrides = records.data();
            if (_renderer && mood->Rendered != 0)
                _renderer->DestroyRenderMood(mood->Rendered);
            mood->Rendered = _renderer ? _renderer->CreateRenderMood(&desc) : 0;
            mood->Changed = false;
        }
        return { true, mood->Rendered, mood->Reverb };
    }

    void RenderSceneSystemImpl::PruneScriptMoods()
    {
        for (size_t i = _scriptMoods.size(); i > 0; --i)
        {
            const ScriptMood& mood = _scriptMoods[i - 1];
            if (!mood.Released || _stack.IsPushed(mood.Id))
                continue;
            std::erase_if(_moodDrafts, [&](const MoodDraft& draft) { return draft.Script == mood.Id; });
            if (_renderer && mood.Rendered != 0)
                _renderer->DestroyRenderMood(mood.Rendered);
            _scriptMoods.erase(_scriptMoods.begin() + static_cast<std::ptrdiff_t>(i - 1));
        }
    }

    uint64_t RenderSceneSystemImpl::PushMood(uint32_t moduleId, const ResourceGUID* mood, uint64_t scriptMood, float fadeSeconds)
    {
        const ScriptMood* made = scriptMood != 0 ? FindScriptMood(scriptMood) : nullptr;
        if (scriptMood != 0 ? !made || made->Released : !mood || IsZero(*mood))
            return 0;
        return _stack.Push(moduleId, scriptMood != 0 ? ResourceGUID{} : *mood, scriptMood, fadeSeconds);
    }

    void RenderSceneSystemImpl::ClearMoods(uint32_t moduleId)
    {
        _stack.Clear(moduleId);
        for (ScriptMood& mood : _scriptMoods)
            mood.Released |= mood.ModuleId == moduleId;
        PruneScriptMoods();
    }

    bool RenderSceneSystemImpl::GetRenderMoodAt(const char* type, const char* setting, const float* position, ResourceGUID* mood) const
    {
        const uint64_t id = _renderer && _moodResources ? _renderer->GetRenderMoodAt(type, setting, position) : 0;
        if (id == 0)
            return false;
        for (const ScriptMood& made : _scriptMoods)
            if (made.Rendered == id)
            {
                const auto draft = std::find_if(_moodDrafts.begin(), _moodDrafts.end(), [&](const MoodDraft& d) { return d.Script == made.Id; });
                if (mood)
                    *mood = draft != _moodDrafts.end() ? draft->Mood : ResourceGUID{};
                return true;
            }
        for (const MoodUse& use : _moods)
        {
            const auto* info = use.Handle != 0 && _moodResources->GetState(use.Handle) == ResourceState::Ready
                ? static_cast<const MoodResourceInfo*>(_moodResources->GetData(use.Handle)) : nullptr;
            if (!info || info->MoodId != id)
                continue;
            if (mood)
                *mood = use.Mood;
            return true;
        }
        return false;
    }

    void RenderSceneSystemImpl::SubmitTonemaps()
    {
        for (uint32_t kind = 0; kind < 4; ++kind)
        {
            const int32_t curve = _pipelines.Tonemap(kind);
            if (!_renderer || curve == _sentTonemaps[kind])
                continue;
            _renderer->SetRenderViewTonemap(1u << kind, curve);
            _sentTonemaps[kind] = curve;
        }
    }

    void RenderSceneSystemImpl::CollectMoodZones()
    {
        _moodZones.clear();
        _moodEntries.clear();
        for (MoodUse& use : _moods)
            use.Seen = false;
        if (const MoodContent project = UseMood(_projectMood); project.Ready)
            AddMood(project, _projectMood, LayerZone(MoodLayer::Project, 1.0f, 0), 0);
        std::vector<MoodStack::Look> looks = _stack.Looks();
        if (_moodPreview.Layer == static_cast<uint32_t>(MoodLayer::Scene))
            looks = { { _moodPreview.From }, { _moodPreview.To, static_cast<uint32_t>(_moodPreview.Id), _moodPreview.Weight } };
        else if (_moodPreview.Layer == static_cast<uint32_t>(MoodLayer::Project))
            looks.push_back({ {}, 0, _moodPreview.Weight });
        for (const MoodStack::Look& look : looks)
            if (const MoodContent mood = UseMood(look.Mood); mood.Ready || looks.size() > 1)
                AddMood(mood, look.Mood, LayerZone(MoodLayer::Scene, look.Weight, 0), look.Scene);
        const size_t firstZone = _moodEntries.size();
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* elements = _registry && _moodZoneType != 0 ? static_cast<const MoodZoneData*>(_registry->GetDenseActive(_moodZoneType, &owners, &count)) : nullptr;
        for (uint32_t i = 0; i < count && elements; ++i)
        {
            const MoodZoneData& data = elements[i];
            const MoodContent mood = UseMood(data.Mood);
            SceneMoodZone zone = {};
            zone.Layer = MoodLayer::Zone;
            zone.Shape = _moodPreview.Layer == static_cast<uint32_t>(MoodLayer::Zone) && _moodPreview.Id == owners[i] ? MoodZoneShape::Global : data.Shape;
            zone.Priority = data.Priority;
            zone.Weight = PreviewKeeps(MoodLayer::Zone, owners[i], data.Weight);
            zone.BlendDistance = std::fmax(data.BlendDistance, 0.0f);
            zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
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
            if (data.Shape == MoodZoneShape::Sphere)
                zone.Extents[0] = std::fabs(data.Size[0]) * 0.5f * std::fmax(scale[0], std::fmax(scale[1], scale[2]));
            else
                for (int c = 0; c < 3; ++c)
                    zone.Extents[c] = std::fabs(data.Size[c]) * 0.5f * scale[c];
            AddMood(mood, data.Mood, zone, 0, owners[i]);
        }
        std::stable_sort(_moodEntries.begin() + static_cast<std::ptrdiff_t>(firstZone), _moodEntries.end(),
            [](const MoodEntry& a, const MoodEntry& b) { return a.Mood.Hi != b.Mood.Hi ? a.Mood.Hi < b.Mood.Hi : a.Mood.Lo < b.Mood.Lo; });
        int32_t order = 0;
        for (const MoodStack::Pushed& pushed : _stack.PushedMoods())
            if (const MoodContent mood = pushed.Script != 0 ? UseScriptMood(pushed.Script) : UseMood(pushed.Asset); mood.Ready)
                AddMood(mood, pushed.Asset, LayerZone(MoodLayer::Script, PreviewKeeps(MoodLayer::Script, pushed.Id, pushed.Weight), order++), pushed.Id).Script = pushed.Script;
        std::stable_sort(_moodEntries.begin(), _moodEntries.end(), [](const MoodEntry& a, const MoodEntry& b) { return MoodZoneBefore(a.Zone, b.Zone); });
        const bool fading = looks.size() > 1;
        for (const MoodEntry& entry : _moodEntries)
            if (entry.Zone.Mood != 0 || (fading && entry.Zone.Layer == MoodLayer::Scene))
                _moodZones.push_back(entry.Zone);
        for (size_t i = _moods.size(); i > 0; --i)
        {
            if (_moods[i - 1].Seen)
                continue;
            ReleaseMood(_moods[i - 1]);
            _moods.erase(_moods.begin() + static_cast<std::ptrdiff_t>(i - 1));
        }
    }

    void RenderSceneSystemImpl::ReleaseTargets()
    {
        if (_resources)
            for (const TextureTarget& target : _targets)
                if (target.Handle != 0)
                    _resources->Release(_moduleId, target.Handle);
        _targets.clear();
    }

    void RenderSceneSystemImpl::UseTarget(ActorID actor, const ResourceGUID& texture)
    {
        if (!_resources || _textureType == 0)
            return;
        const ResourceID id = { texture, {} };
        for (TextureTarget& target : _targets)
        {
            if (target.Actor != actor)
                continue;
            target.Seen = true;
            const bool changed = target.Texture.Hi != texture.Hi || target.Texture.Lo != texture.Lo;
            if (changed || (target.Handle != 0 && _resources->IsStale(target.Handle)))
            {
                if (target.Handle != 0)
                    _resources->Release(_moduleId, target.Handle);
                target.Texture = texture;
                target.Handle = _resources->Acquire(_moduleId, _textureType, &id);
            }
            return;
        }
        TextureTarget target;
        target.Actor = actor;
        target.Texture = texture;
        target.Handle = _resources->Acquire(_moduleId, _textureType, &id);
        target.Seen = true;
        _targets.push_back(target);
    }

    void RenderSceneSystemImpl::SubmitTargets(Renderer* renderer)
    {
        if (!renderer)
            return;
        std::vector<std::pair<uint64_t, ActorID>> bound;
        for (const TextureTarget& target : _targets)
        {
            if (!_resources || target.Handle == 0 || _resources->GetState(target.Handle) != ResourceState::Ready)
                continue;
            const auto* info = static_cast<const TextureResourceInfo*>(_resources->GetData(target.Handle));
            if (info && (static_cast<uint32_t>(info->Flags) & static_cast<uint32_t>(TextureFlags::RenderTarget)) != 0)
                bound.emplace_back(info->TextureId, target.Actor);
        }
        for (uint64_t texture : _boundTextures)
        {
            bool still = false;
            for (const auto& entry : bound)
                still = still || entry.first == texture;
            if (!still)
                renderer->SetRenderTargetCamera(texture, 0);
        }
        _boundTextures.clear();
        for (const auto& entry : bound)
        {
            renderer->SetRenderTargetCamera(entry.first, entry.second);
            _boundTextures.push_back(entry.first);
        }
    }

    void RenderSceneSystemImpl::CollectCameras()
    {
        _cameras.clear();
        for (TextureTarget& target : _targets)
            target.Seen = false;
        if (!_registry || !_transforms || _cameraType == 0)
        {
            ReleaseTargets();
            return;
        }
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* elements = static_cast<const CameraData*>(_registry->GetDenseActive(_cameraType, &owners, &count));
        uint32_t main = UINT32_MAX;
        for (uint32_t i = 0; i < count && elements; ++i)
            if ((static_cast<uint32_t>(elements[i].Flags) & static_cast<uint32_t>(CameraFlags::Main)) != 0 && elements[i].Target != CameraTarget::RenderTexture
                && (main == UINT32_MAX || elements[i].Priority > elements[main].Priority))
                main = i;
        for (uint32_t i = 0; i < count && elements; ++i)
        {
            const CameraData& data = elements[i];
            if (data.Target == CameraTarget::RenderTexture && !IsZero(data.TargetTexture))
                UseTarget(owners[i], data.TargetTexture);
            TransformData world;
            if (!_transforms->Has(owners[i]) || !_transforms->GetWorld(owners[i], &world))
                continue;
            const float x = world.Rotation[0], y = world.Rotation[1], z = world.Rotation[2], w = world.Rotation[3];
            const float forward[3] = { 2.0f * (x * z + w * y), 2.0f * (y * z - w * x), 1.0f - 2.0f * (x * x + y * y) };

            SceneCamera camera = {};
            camera.Actor = owners[i];
            camera.Flags = static_cast<SceneCameraFlags>((data.Clear == CameraClear::None ? static_cast<uint32_t>(SceneCameraFlags::NoClear) : 0u)
                | (data.Clear == CameraClear::Skybox ? static_cast<uint32_t>(SceneCameraFlags::Sky) : 0u)
                | (i == main ? static_cast<uint32_t>(SceneCameraFlags::Main) : 0u));
            camera.FovAxis = data.FovAxis == CameraFovAxis::Horizontal ? 1u : 0u;
            camera.Eye[0] = world.Position[0];
            camera.Eye[1] = world.Position[1];
            camera.Eye[2] = world.Position[2];
            camera.Target[0] = world.Position[0] + forward[0];
            camera.Target[1] = world.Position[1] + forward[1];
            camera.Target[2] = world.Position[2] + forward[2];
            camera.Up[0] = 2.0f * (x * y - w * z);
            camera.Up[1] = 1.0f - 2.0f * (x * x + z * z);
            camera.Up[2] = 2.0f * (y * z + w * x);
            const float degrees = std::fmin(std::fmax(data.FieldOfView, 1.0f), 179.0f);
            camera.IgnoredLayers = data.IgnoredLayers;
            camera.FieldOfView = degrees * 3.14159265358979323846f / 180.0f;
            camera.OrthographicSize = data.Projection == CameraProjection::Orthographic ? std::fmax(data.OrthographicSize, 0.001f) : 0.0f;
            camera.NearZ = std::fmax(data.Near, 0.0001f);
            camera.FarZ = std::fmax(data.Far, camera.NearZ + 0.001f);
            for (int c = 0; c < 4; ++c)
                camera.ClearColor[c] = data.Clear == CameraClear::Skybox && _hasEnvironment ? _environment.SkyColor[c] : data.Background[c];
            _cameras.push_back(camera);
        }
        for (size_t i = _targets.size(); i > 0; --i)
        {
            if (_targets[i - 1].Seen)
                continue;
            if (_resources && _targets[i - 1].Handle != 0)
                _resources->Release(_moduleId, _targets[i - 1].Handle);
            _targets.erase(_targets.begin() + static_cast<std::ptrdiff_t>(i - 1));
        }
    }

    bool RenderSceneSystemImpl::CollectSun(const LightSystemImpl* lights)
    {
        LightData sun = {};
        const int32_t index = lights ? lights->GetSun(&sun) : -1;
        if (index < 0)
            return false;
        SceneEnvironment& environment = _environment;
        environment = {};
        environment.Size = sizeof(SceneEnvironment);
        environment.Flags = SceneEnvironmentFlags::SunOnly;
        environment.ShadowLight = index;
        environment.ShadowResolution = _shadowResolution;
        environment.Exposure = 1.0f;
        environment.ShadowDistance = sun.ShadowDistance > 0.0f ? sun.ShadowDistance : DefaultShadowDistance;
        environment.ShadowBias = sun.ShadowBias > 0.0f ? sun.ShadowBias : DefaultShadowBias;
        environment.ShadowNormalBias = sun.ShadowNormalBias > 0.0f ? sun.ShadowNormalBias : DefaultShadowNormalBias;
        environment.ShadowStrength = sun.ShadowStrength > 0.0f ? std::fmin(sun.ShadowStrength, 1.0f) : 1.0f;
        environment.ShadowCascades = sun.ShadowCascades ? (std::min)(sun.ShadowCascades, 4u) : DefaultShadowCascades;
        for (int i = 0; i < 3; ++i)
            environment.ShadowCascadeSplits[i] = sun.ShadowCascades ? sun.ShadowCascadeSplits[i] : 0.0f;
        return true;
    }

    void RenderSceneSystemImpl::Submit(Renderer* renderer, const LightSystemImpl* lights, float dt)
    {
        _noCode.Collect();
        if (renderer)
            renderer->SetFrameTime(dt);
        if (renderer && renderer == _renderer)
        {
            const SceneRenderSettings* scene = _stack.InUse();
            _pipelines.SetScene(scene ? scene->Pipeline : ResourceGUID{});
            _pipelines.Update(*this);
            SubmitTonemaps();
        }
        _hasEnvironment = CollectSun(lights);
        if (renderer && (_hasEnvironment || _environmentSubmitted))
        {
            renderer->SetSceneEnvironment(_hasEnvironment ? &_environment : nullptr);
            _environmentSubmitted = _hasEnvironment;
        }
        CollectCameras();
        if (renderer && (!_cameras.empty() || _camerasSubmitted))
        {
            renderer->SetSceneCameras(_cameras.data(), static_cast<uint32_t>(_cameras.size()));
            _camerasSubmitted = !_cameras.empty();
        }
        if (!_targets.empty() || !_boundTextures.empty())
            SubmitTargets(renderer);
        _stack.Update(dt, [this](const ResourceGUID& mood) { return IsMoodSettled(mood); });
        PruneScriptMoods();
        CollectMoodZones();
        if (renderer && (!_moodZones.empty() || _moodZonesSubmitted))
        {
            renderer->SetSceneMoodZones(_moodZones.data(), static_cast<uint32_t>(_moodZones.size()));
            _moodZonesSubmitted = !_moodZones.empty();
        }
        if (renderer && (!_lines.empty() || _submitted))
        {
            renderer->SubmitDebugDraw(_lines.data(), static_cast<uint32_t>(_lines.size()));
            _submitted = !_lines.empty();
        }
        _lines.clear();
        _overflowReported = false;
    }

    void RenderSceneSystemImpl::ReadStats(Renderer* renderer)
    {
        RenderStats stats = {};
        stats.Size = sizeof(RenderStats);
        _hasStats = renderer && renderer->GetRenderStats(&stats);
        if (_hasStats)
            _stats = stats;
    }

    bool RenderSceneSystemImpl::GetRenderStats(RenderStats* stats) const
    {
        if (!stats || stats->Size < sizeof(uint32_t) || !_hasStats)
            return false;
        const uint32_t size = (std::min)(stats->Size, static_cast<uint32_t>(sizeof(RenderStats)));
        std::memcpy(reinterpret_cast<uint8_t*>(stats) + sizeof(uint32_t), reinterpret_cast<const uint8_t*>(&_stats) + sizeof(uint32_t), size - sizeof(uint32_t));
        return true;
    }
}
