// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "RenderPipelines.h"
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <map>
#include "EngineAssets.h"
#include "xgChunkFile.h"
#include "xgEnv.h"
#include "xgLog.h"
#include "xgRenderPass.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('P', 'L', 'H', 'D');
        constexpr uint32_t TagFeatures = MakeChunkTag('P', 'L', 'F', 'T');
        constexpr uint32_t TagSettings = MakeChunkTag('P', 'L', 'S', 'V');
        constexpr uint32_t TagBindings = MakeChunkTag('P', 'L', 'B', 'D');
        constexpr uint32_t TagCode = MakeChunkTag('P', 'L', 'C', 'D');
        constexpr uint32_t TagCodeEnabled = MakeChunkTag('P', 'L', 'C', 'E');
        constexpr uint32_t TagStrings = MakeChunkTag('P', 'L', 'S', 'T');
        constexpr uint32_t LayoutVersion = 1;
        constexpr uint64_t FeatureRecordSize = 48;
        constexpr uint64_t SettingRecordSize = 28;
        constexpr uint64_t BindingRecordSize = 8;
        constexpr uint64_t CodeRecordSize = 12;
        constexpr uint32_t NoString = 0xFFFFFFFFu;
        constexpr const char* TierNames[3] = { "Low", "Medium", "High" };
        constexpr const char* ForwardBase = "xg.Forward";

        struct PipelineContext
        {
            ResourceSystem* Resources = nullptr;
        };

        PipelineContext _context;

        // XG_RENDER_BASE_TEST=<base>: every view runs that base pipeline, whatever the assigned pipelines name.
        const char* TestBase()
        {
            static char _base[64] = {};
            static bool _read = false;
            if (!_read)
            {
                _read = true;
                if (!GetEnv("XG_RENDER_BASE_TEST", _base, sizeof(_base)))
                    _base[0] = 0;
            }
            return _base[0] ? _base : nullptr;
        }

        uint32_t ReadU32(const uint8_t* data, uint64_t offset)
        {
            uint32_t value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        bool ReadString(const uint8_t* data, const ChunkView& strings, uint32_t offset, std::string& out)
        {
            out.clear();
            if (offset == NoString)
                return true;
            if (offset >= strings.Size)
                return false;
            const char* start = reinterpret_cast<const char*>(data + strings.Offset + offset);
            const size_t length = strnlen(start, static_cast<size_t>(strings.Size - offset));
            if (offset + length >= strings.Size)
                return false;
            out.assign(start, length);
            return true;
        }

        bool ReadSettings(const uint8_t* data, const ChunkView& records, const ChunkView& strings, uint32_t total, uint32_t first, uint32_t count,
            std::vector<PipelineSettingValue>& out)
        {
            if (first > total || count > total - first)
                return false;
            for (uint32_t i = 0; i < count; ++i)
            {
                const uint64_t record = records.Offset + (first + i) * SettingRecordSize;
                PipelineSettingValue value;
                if (!ReadString(data, strings, ReadU32(data, record), value.Name) || value.Name.empty())
                    return false;
                value.Tier = ReadU32(data, record + 4);
                value.Count = (std::min)(ReadU32(data, record + 8), 4u);
                std::memcpy(value.Value, data + record + 12, sizeof(value.Value));
                out.push_back(std::move(value));
            }
            return true;
        }

        bool ReadItem(const uint8_t* data, const ChunkView& item, PipelineData& out)
        {
            uint32_t counts[4] = {};
            uint32_t baseString = NoString;
            bool header = false;
            ChunkView features = {}, settings = {}, bindings = {}, code = {}, codeEnabled = {}, strings = {};
            uint64_t inner = item.Offset + sizeof(ResourceGUID);
            const uint64_t end = item.Offset + item.Size;
            while (inner < end)
            {
                ChunkView child;
                if (!chunkfile::ReadChunk(data, end, inner, child))
                    return false;
                if (child.Type == TagHeader && child.Size >= 20)
                {
                    header = ReadU32(data, child.Offset) == LayoutVersion;
                    for (uint32_t i = 0; i < 4; ++i)
                        counts[i] = ReadU32(data, child.Offset + 4 + i * 4);
                    if (child.Size >= 24)
                        baseString = ReadU32(data, child.Offset + 20);
                }
                else if (child.Type == TagFeatures)
                    features = child;
                else if (child.Type == TagSettings)
                    settings = child;
                else if (child.Type == TagBindings)
                    bindings = child;
                else if (child.Type == TagCode)
                    code = child;
                else if (child.Type == TagCodeEnabled)
                    codeEnabled = child;
                else if (child.Type == TagStrings)
                    strings = child;
            }
            const uint32_t featureCount = counts[0], settingCount = counts[1], bindingCount = counts[2], codeCount = counts[3];
            if (!header || features.Size < featureCount * FeatureRecordSize || settings.Size < settingCount * SettingRecordSize
                || bindings.Size < bindingCount * BindingRecordSize || code.Size < codeCount * CodeRecordSize)
                return false;
            if (baseString != NoString && (!ReadString(data, strings, baseString, out.Base) || out.Base.empty()))
                return false;
            for (uint32_t i = 0; i < featureCount; ++i)
            {
                const uint64_t record = features.Offset + i * FeatureRecordSize;
                PipelineFeatureData feature;
                if (!ReadString(data, strings, ReadU32(data, record), feature.Id) || !ReadString(data, strings, ReadU32(data, record + 4), feature.Type)
                    || !ReadString(data, strings, ReadU32(data, record + 8), feature.Name))
                    return false;
                feature.Enabled = (ReadU32(data, record + 12) & 1u) != 0;
                feature.Gap = ReadU32(data, record + 16);
                feature.Views = ReadU32(data, record + 20);
                feature.MinTier = ReadU32(data, record + 24);
                std::memcpy(feature.TierStates, data + record + 28, sizeof(feature.TierStates));
                if (!ReadSettings(data, settings, strings, settingCount, ReadU32(data, record + 32), ReadU32(data, record + 36), feature.Settings))
                    return false;
                const uint32_t firstBinding = ReadU32(data, record + 40);
                const uint32_t bindingsOf = ReadU32(data, record + 44);
                if (firstBinding > bindingCount || bindingsOf > bindingCount - firstBinding)
                    return false;
                for (uint32_t b = 0; b < bindingsOf; ++b)
                {
                    const uint64_t binding = bindings.Offset + (firstBinding + b) * BindingRecordSize;
                    std::pair<std::string, std::string> entry;
                    if (!ReadString(data, strings, ReadU32(data, binding), entry.first) || !ReadString(data, strings, ReadU32(data, binding + 4), entry.second))
                        return false;
                    feature.Bindings.push_back(std::move(entry));
                }
                out.Features.push_back(std::move(feature));
            }
            for (uint32_t i = 0; i < codeCount; ++i)
            {
                const uint64_t record = code.Offset + i * CodeRecordSize;
                PipelineCodeData entry;
                if (!ReadString(data, strings, ReadU32(data, record), entry.Key) || entry.Key.empty()
                    || !ReadSettings(data, settings, strings, settingCount, ReadU32(data, record + 4), ReadU32(data, record + 8), entry.Settings))
                    return false;
                if (codeEnabled.Size >= (static_cast<uint64_t>(i) + 1) * 4)
                    entry.Enabled = (std::min)(ReadU32(data, codeEnabled.Offset + i * 4), 2u);
                out.Code.push_back(std::move(entry));
            }
            return true;
        }

        bool LoadPipeline(const ResourceID* id, void* user, void** outData)
        {
            auto* context = static_cast<PipelineContext*>(user);
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!context->Resources->ReadFile(&id->File, "xdp", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Pipelines] %s: no .xdp in the resource sources", text);
                return false;
            }
            auto* pipeline = new PipelineData();
            const bool valid = ParsePipelineData(static_cast<const uint8_t*>(blob.Data), blob.Size, *pipeline);
            context->Resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Pipelines] %s: not a valid render pipeline", text);
                delete pipeline;
                return false;
            }
            *outData = pipeline;
            return true;
        }

        void UnloadPipeline(void* data, void*)
        {
            delete static_cast<PipelineData*>(data);
        }

        bool SameGuid(const ResourceGUID& a, const ResourceGUID& b)
        {
            return a.Hi == b.Hi && a.Lo == b.Lo;
        }

        std::string GuidText(const ResourceGUID& guid)
        {
            char text[40];
            std::snprintf(text, sizeof(text), "%016llx%016llx", static_cast<unsigned long long>(guid.Hi), static_cast<unsigned long long>(guid.Lo));
            return text;
        }

        void AppendValues(std::string& text, const PipelineSettingValue& value)
        {
            char number[16];
            for (uint32_t c = 0; c < value.Count; ++c)
            {
                uint32_t bits = 0;
                std::memcpy(&bits, &value.Value[c], sizeof(bits));
                std::snprintf(number, sizeof(number), "%08x ", bits);
                text += number;
            }
        }

        uint32_t SettingSize(uint32_t type)
        {
            switch (type)
            {
            case XG_RenderSettingFloat2: return 8;
            case XG_RenderSettingFloat3: return 12;
            case XG_RenderSettingFloat4:
            case XG_RenderSettingColor:
            case XG_RenderSettingAsset: return 16;
            default: return 4;
            }
        }

        bool FindSetting(const RenderSceneSystem& scene, uint64_t type, const std::string& name, XG_RenderSettingDesc& out)
        {
            for (uint32_t i = 0;; ++i)
            {
                XG_RenderSettingDesc desc = {};
                desc.Size = sizeof(desc);
                if (!scene.GetRenderFeatureTypeSetting(type, i, &desc))
                    return false;
                if (desc.Name && name == desc.Name)
                {
                    out = desc;
                    return true;
                }
            }
        }

        // The Tonemap a pipeline stores for its output transform at a tier; -1 = none.
        int32_t StoredTonemap(const PipelineData& data, uint32_t tier)
        {
            int32_t curve = -1;
            for (const PipelineCodeData& code : data.Code)
            {
                if (code.Key != OutputTransformKey)
                    continue;
                for (const PipelineSettingValue& value : code.Settings)
                {
                    if (value.Name != "Tonemap" || value.Count == 0)
                        continue;
                    if (value.Tier == tier + 1)
                        return static_cast<int32_t>(value.Value[0]);
                    if (value.Tier == 0)
                        curve = static_cast<int32_t>(value.Value[0]);
                }
            }
            return curve;
        }

        bool WriteSetting(RenderSceneSystem& scene, uint64_t feature, uint64_t type, const PipelineSettingValue& value)
        {
            XG_RenderSettingDesc desc = {};
            if (value.Count == 0 || !FindSetting(scene, type, value.Name, desc))
                return false;
            uint8_t bytes[16] = {};
            const uint32_t size = SettingSize(desc.Type);
            if (desc.Type == XG_RenderSettingInt || desc.Type == XG_RenderSettingBool)
            {
                const int32_t number = desc.Type == XG_RenderSettingBool ? (value.Value[0] != 0.0f ? 1 : 0) : static_cast<int32_t>(value.Value[0]);
                std::memcpy(bytes, &number, sizeof(number));
                return scene.SetRenderFeatureSettings(feature, desc.Offset, bytes, size);
            }
            std::vector<uint8_t> current(scene.GetRenderFeatureSettings(feature, nullptr, 0));
            if (!current.empty())
                scene.GetRenderFeatureSettings(feature, current.data(), static_cast<uint32_t>(current.size()));
            if (current.size() >= desc.Offset + size)
                std::memcpy(bytes, current.data() + desc.Offset, size);
            std::memcpy(bytes, value.Value, (std::min)(value.Count * 4u, size));
            return scene.SetRenderFeatureSettings(feature, desc.Offset, bytes, size);
        }
    }

    bool PipelineFeatureData::RunsAt(uint32_t tier) const
    {
        if (tier < MinTier)
            return false;
        const uint8_t state = tier < 3 ? TierStates[tier] : 0;
        return state == 0 ? Enabled : state == 1;
    }

    const PipelineSettingValue* PipelineFeatureData::SettingAt(const std::string& name, uint32_t tier) const
    {
        const PipelineSettingValue* own = nullptr;
        for (const PipelineSettingValue& value : Settings)
        {
            if (value.Name != name)
                continue;
            if (value.Tier == tier + 1)
                return &value;
            if (value.Tier == 0)
                own = &value;
        }
        return own;
    }

    std::vector<std::string> PipelineFeatureData::SettingNames(uint32_t tier) const
    {
        std::vector<std::string> names;
        for (const PipelineSettingValue& value : Settings)
            if ((value.Tier == 0 || value.Tier == tier + 1) && std::find(names.begin(), names.end(), value.Name) == names.end())
                names.push_back(value.Name);
        std::sort(names.begin(), names.end());
        return names;
    }

    bool ParsePipelineData(const uint8_t* data, uint64_t size, PipelineData& out)
    {
        if (!data || ValidateChunkFile(data, size) != ChunkFileStatus::Valid)
            return false;
        uint64_t cursor = sizeof(ChunkFileHeader);
        while (cursor < size)
        {
            ChunkView item;
            if (!chunkfile::ReadChunk(data, size, cursor, item))
                return false;
            if (item.Type == ChunkTagItem)
                return ReadItem(data, item, out);
        }
        return false;
    }

    ResourceTypeID RegisterPipelineResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _context.Resources = &resources;
        const ResourceTypeDesc desc{ PipelineResourceType, &LoadPipeline, &UnloadPipeline, &_context, nullptr, ResourceTypeFlags::Async };
        return resources.RegisterType(moduleId, &desc);
    }

    RenderPipelines::~RenderPipelines()
    {
        ReleaseResources();
    }

    void RenderPipelines::SetResources(ResourceSystem* resources, ResourceTypeID type, uint32_t moduleId)
    {
        ReleaseResources();
        _resources = resources;
        _type = type;
        _moduleId = moduleId;
    }

    bool RenderPipelines::Assign(uint32_t slot, const ResourceGUID* pipeline)
    {
        if (slot >= 3)
            return false;
        _slots[slot] = pipeline ? *pipeline : ResourceGUID{};
        return true;
    }

    bool RenderPipelines::SetDraft(const ResourceGUID* pipeline, const void* data, uint64_t size)
    {
        if (!pipeline || IsZero(*pipeline))
            return false;
        if (!data)
        {
            if (Loaded* loaded = Find(*pipeline); loaded && loaded->Draft)
                loaded->DropDraft = true;
            return true;
        }
        auto draft = xgMakeUnique<PipelineData>();
        if (!ParsePipelineData(static_cast<const uint8_t*>(data), size, *draft))
            return false;
        Loaded& loaded = Use(*pipeline);
        loaded.Draft = std::move(draft);
        loaded.DropDraft = false;
        return true;
    }

    uint64_t RenderPipelines::FeatureOf(const ResourceGUID* pipeline, const char* id) const
    {
        if (!pipeline || !id)
            return 0;
        for (const Applied& applied : _applied)
            if (SameGuid(applied.Pipeline, *pipeline) && applied.Feature == id)
                return applied.Handle;
        return 0;
    }

    bool RenderPipelines::IsApplied(uint64_t feature) const
    {
        if (feature == 0)
            return false;
        for (const Applied& applied : _applied)
            if (applied.Handle == feature)
                return true;
        return false;
    }

    RenderPipelines::Loaded* RenderPipelines::Find(const ResourceGUID& guid)
    {
        for (Loaded& pipeline : _pipelines)
            if (SameGuid(pipeline.Guid, guid))
                return &pipeline;
        return nullptr;
    }

    RenderPipelines::Loaded& RenderPipelines::Use(const ResourceGUID& guid)
    {
        if (Loaded* found = Find(guid))
            return *found;
        Loaded& added = _pipelines.emplace_back();
        added.Guid = guid;
        return added;
    }

    void RenderPipelines::ReleaseHandles(Loaded& pipeline)
    {
        if (_resources)
        {
            if (pipeline.Handle != 0)
                _resources->Release(_moduleId, pipeline.Handle);
            if (pipeline.Next != 0)
                _resources->Release(_moduleId, pipeline.Next);
        }
        pipeline.Handle = 0;
        pipeline.Next = 0;
    }

    const PipelineData* RenderPipelines::DataOf(Loaded& pipeline)
    {
        const PipelineData* data = ResourceOf(pipeline);
        if (pipeline.Draft)
        {
            const bool current = !_resources || (pipeline.Next == 0 && pipeline.Handle != 0 && !_resources->IsStale(pipeline.Handle)
                && _resources->GetState(pipeline.Handle) != ResourceState::Pending);
            if (!pipeline.DropDraft || !current)
                return pipeline.Draft.get();
            pipeline.Draft.reset();
            pipeline.DropDraft = false;
        }
        return data;
    }

    const PipelineData* RenderPipelines::ResourceOf(Loaded& pipeline)
    {
        if (!_resources || _type == 0)
            return nullptr;
        if (pipeline.Handle == 0)
        {
            const ResourceID id{ pipeline.Guid, {} };
            pipeline.Handle = _resources->Acquire(_moduleId, _type, &id);
        }
        else if (pipeline.Next == 0 && _resources->IsStale(pipeline.Handle))
        {
            const ResourceID id{ pipeline.Guid, {} };
            pipeline.Next = _resources->Acquire(_moduleId, _type, &id);
            pipeline.Reported = false;
        }
        if (pipeline.Next != 0)
        {
            const ResourceState next = _resources->GetState(pipeline.Next);
            if (next != ResourceState::Pending)
            {
                if (next == ResourceState::Ready || _resources->GetState(pipeline.Handle) != ResourceState::Ready)
                {
                    _resources->Release(_moduleId, pipeline.Handle);
                    pipeline.Handle = pipeline.Next;
                }
                else
                    _resources->Release(_moduleId, pipeline.Next);
                pipeline.Next = 0;
            }
        }
        const ResourceState state = _resources->GetState(pipeline.Handle);
        if (state == ResourceState::Failed && !pipeline.Reported)
        {
            pipeline.Reported = true;
            xg::Log(xg::MessageType::Warning, "[Pipelines] The pipeline %s can't be loaded", GuidText(pipeline.Guid).c_str());
        }
        if (state != ResourceState::Ready)
            return nullptr;
        const auto* data = static_cast<const PipelineData*>(_resources->GetData(pipeline.Handle));
        if (data && pipeline.Logged != pipeline.Handle)
        {
            pipeline.Logged = pipeline.Handle;
            xg::Log(xg::MessageType::Info, "[Pipelines] Loaded %s: %u feature(s), stored settings for %u instance(s) added from code",
                GuidText(pipeline.Guid).c_str(), static_cast<uint32_t>(data->Features.size()), static_cast<uint32_t>(data->Code.size()));
        }
        return data;
    }

    void RenderPipelines::Update(RenderSceneSystem& scene)
    {
        const uint32_t tier = (std::min)(scene.GetRenderQualityTier(), 2u);
        const ResourceGUID defaults = IsZero(_slots[0]) ? ForwardPipelineGuid : _slots[0];
        const std::pair<uint32_t, ResourceGUID> assignments[3] = {
            { XG_RenderViewScene, !IsZero(_scene) ? _scene : IsZero(_slots[1]) ? defaults : _slots[1] },
            { XG_RenderViewGame, !IsZero(_scene) ? _scene : IsZero(_slots[2]) ? defaults : _slots[2] },
            { XG_RenderViewPreview | XG_RenderViewThumbnail, PreviewPipelineGuid },
        };
        for (Loaded& pipeline : _pipelines)
            pipeline.Used = false;

        std::vector<Wanted> wanted;
        std::vector<const PipelineData*> ordered;
        std::vector<ResourceGUID> seen;
        for (const ResourceGUID& guid : { defaults, assignments[0].second, assignments[1].second, assignments[2].second })
        {
            if (std::any_of(seen.begin(), seen.end(), [&](const ResourceGUID& g) { return SameGuid(g, guid); }))
                continue;
            seen.push_back(guid);
            uint32_t kinds = 0;
            for (const auto& [kind, assigned] : assignments)
                if (SameGuid(assigned, guid))
                    kinds |= kind;
            Loaded& loaded = Use(guid);
            loaded.Used = true;
            if (kinds == 0)
                continue;
            const PipelineData* data = DataOf(loaded);
            const char* base = TestBase() ? TestBase() : data ? data->Base.c_str() : ForwardBase;
            if (!scene.SetRenderBasePipeline(kinds, base) && scene.GetRenderBasePipeline(0))
            {
                if (_reportedBase != base)
                    xg::Log(xg::MessageType::Warning, "[Pipelines] %s: unknown base pipeline %s; its views run %s", GuidText(guid).c_str(), base, ForwardBase);
                _reportedBase = base;
                scene.SetRenderBasePipeline(kinds, ForwardBase);
            }
            if (!data)
                continue;
            for (uint32_t kind = 0; kind < 4; ++kind)
                if ((kinds & (1u << kind)) != 0)
                    _tonemaps[kind] = StoredTonemap(*data, tier);
            ordered.push_back(data);
            int32_t orders[8] = {};
            for (const PipelineFeatureData& feature : data->Features)
            {
                int32_t order = 0;
                if (feature.Gap < 8)
                    order = orders[feature.Gap]++;
                if (!feature.RunsAt(tier) || feature.Type.empty())
                    continue;
                const uint32_t views = (feature.Views == 0 ? XG_RenderViewAll : feature.Views) & kinds;
                const uint64_t type = scene.FindRenderFeatureType(feature.Type.c_str());
                if (views == 0 || type == 0)
                    continue;
                wanted.push_back(Wanted{ guid, &feature, type, views, order });
            }
        }
        for (size_t i = _pipelines.size(); i-- > 0;)
        {
            if (_pipelines[i].Used)
                continue;
            ReleaseHandles(_pipelines[i]);
            if (_pipelines[i].DropDraft)
                _pipelines[i].Draft.reset();
            if (!_pipelines[i].Draft)
                _pipelines.erase(_pipelines.begin() + static_cast<std::ptrdiff_t>(i));
        }

        std::string structure;
        std::string values;
        for (const Wanted& item : wanted)
        {
            const PipelineFeatureData& feature = *item.Feature;
            structure += GuidText(item.Pipeline) + '|' + feature.Id + '|' + std::to_string(item.Type) + '|' + std::to_string(feature.Gap) + '|'
                + std::to_string(item.Views) + '|' + std::to_string(item.Order) + '|' + feature.Name + '|';
            for (const auto& [slot, entry] : feature.Bindings)
                structure += slot + '=' + entry + ',';
            structure += '|';
            for (const std::string& name : feature.SettingNames(tier))
            {
                structure += name + ',';
                values += name + '=';
                AppendValues(values, *feature.SettingAt(name, tier));
            }
            structure += '\n';
            values += '\n';
        }
        const bool lost = std::any_of(_applied.begin(), _applied.end(),
            [&](const Applied& a) { return a.Handle != 0 && scene.GetRenderFeatureState(a.Handle) < 0; });
        if (structure != _structure || lost)
        {
            Rebuild(scene, wanted, tier);
            _structure = std::move(structure);
            _values.clear();
        }
        if (_restore)
        {
            for (const Applied& applied : _applied)
                if (applied.Handle != 0 && scene.GetRenderFeatureState(applied.Handle) >= 0)
                    scene.SetRenderFeatureEnabled(applied.Handle, true);
            _values.clear();
            _restore = false;
        }
        if (values != _values)
        {
            for (const Wanted& item : wanted)
            {
                const uint64_t handle = FeatureOf(&item.Pipeline, item.Feature->Id.c_str());
                if (handle == 0)
                    continue;
                for (const std::string& name : item.Feature->SettingNames(tier))
                    WriteSetting(scene, handle, item.Type, *item.Feature->SettingAt(name, tier));
            }
            _values = std::move(values);
        }
        ApplyCode(scene, ordered);
    }

    void RenderPipelines::Rebuild(RenderSceneSystem& scene, const std::vector<Wanted>& wanted, uint32_t tier)
    {
        for (const Applied& applied : _applied)
            if (applied.Handle != 0 && scene.GetRenderFeatureState(applied.Handle) >= 0)
                scene.RemoveRenderFeature(applied.Handle);
        _applied.clear();
        uint32_t running = 0;
        for (const Wanted& item : wanted)
        {
            const PipelineFeatureData& feature = *item.Feature;
            std::vector<const char*> bindings;
            if (!feature.Bindings.empty())
            {
                for (uint32_t slot = 0;; ++slot)
                {
                    XG_RenderSlotDesc desc = {};
                    desc.Size = sizeof(desc);
                    if (!scene.GetRenderFeatureTypeSlot(item.Type, slot, &desc))
                        break;
                    const char* entry = nullptr;
                    for (const auto& [name, value] : feature.Bindings)
                        if (desc.Name && name == desc.Name)
                            entry = value.c_str();
                    bindings.push_back(entry);
                }
            }
            XG_RenderFeatureDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Gap = feature.Gap;
            desc.ViewKinds = item.Views;
            desc.Order = item.Order;
            desc.Name = feature.Name.empty() ? nullptr : feature.Name.c_str();
            desc.Bindings = bindings.empty() ? nullptr : bindings.data();
            desc.BindingCount = static_cast<uint32_t>(bindings.size());
            const uint64_t handle = scene.AddRenderFeature(_moduleId, item.Type, &desc);
            if (handle != 0)
                ++running;
            _applied.push_back(Applied{ item.Pipeline, feature.Id, handle });
        }
        ++_version;
        const uint32_t failed = static_cast<uint32_t>(_applied.size()) - running;
        if (failed > 0)
            xg::Log(xg::MessageType::Info, "[Pipelines] Applied %u feature(s) at tier %s, %u failed", running, TierNames[tier], failed);
        else
            xg::Log(xg::MessageType::Info, "[Pipelines] Applied %u feature(s) at tier %s", running, TierNames[tier]);
    }

    void RenderPipelines::ApplyCode(RenderSceneSystem& scene, const std::vector<const PipelineData*>& ordered)
    {
        std::map<std::string, std::map<std::string, const PipelineSettingValue*>> stored;
        std::map<std::string, uint32_t> enabled;
        for (const PipelineData* data : ordered)
            for (const PipelineCodeData& code : data->Code)
            {
                for (const PipelineSettingValue& value : code.Settings)
                    stored[code.Key][value.Name] = &value;
                if (code.Enabled != 0)
                    enabled[code.Key] = code.Enabled;
            }
        if (stored.empty() && enabled.empty() && _code.empty())
            return;
        std::vector<XG_RenderFeatureInfo> instances(scene.GetRenderFeatures(nullptr, 0));
        for (XG_RenderFeatureInfo& info : instances)
            info.Size = sizeof(XG_RenderFeatureInfo);
        instances.resize((std::min)(static_cast<size_t>(scene.GetRenderFeatures(instances.data(), static_cast<uint32_t>(instances.size()))), instances.size()));
        std::vector<uint64_t> seen;
        for (const XG_RenderFeatureInfo& instance : instances)
        {
            if (IsApplied(instance.Feature) || !instance.Key)
                continue;
            seen.push_back(instance.Feature);
            const auto settings = stored.find(instance.Key);
            const auto held = enabled.find(instance.Key);
            const uint32_t hold = held != enabled.end() ? held->second : 0;
            std::string signature;
            if (settings != stored.end())
                for (const auto& [name, value] : settings->second)
                {
                    signature += name + '=';
                    AppendValues(signature, *value);
                    signature += ';';
                }
            auto known = std::find_if(_code.begin(), _code.end(), [&](const auto& entry) { return entry.first == instance.Feature; });
            if (known == _code.end())
            {
                if (signature.empty() && hold == 0)
                    continue;
                CodeState state;
                state.Original.resize(scene.GetRenderFeatureSettings(instance.Feature, nullptr, 0));
                if (!state.Original.empty())
                    scene.GetRenderFeatureSettings(instance.Feature, state.Original.data(), static_cast<uint32_t>(state.Original.size()));
                state.CodeEnabled = instance.State != XG_RenderFeatureDisabled;
                _code.emplace_back(instance.Feature, std::move(state));
                known = _code.end() - 1;
            }
            CodeState& state = known->second;
            if (state.Written != signature)
            {
                if (!state.Original.empty())
                    scene.SetRenderFeatureSettings(instance.Feature, 0, state.Original.data(), static_cast<uint32_t>(state.Original.size()));
                uint32_t written = 0;
                if (settings != stored.end())
                    for (const auto& [name, value] : settings->second)
                        if (WriteSetting(scene, instance.Feature, instance.Type, *value))
                            ++written;
                if (settings == stored.end())
                    xg::Log(xg::MessageType::Info, "[Pipelines] %s (added from code) is back to its code's settings", instance.Key);
                else
                    xg::Log(xg::MessageType::Info, "[Pipelines] Applied %u stored setting(s) to %s (added from code)", written, instance.Key);
                state.Written = signature;
            }
            const bool switchable = instance.State == XG_RenderFeatureEnabled || instance.State == XG_RenderFeatureDisabled;
            const bool on = instance.State == XG_RenderFeatureEnabled;
            if (hold != 0)
            {
                if (state.Enabled == hold && switchable && on != (hold == 1))
                    state.CodeEnabled = on;
                if (switchable && on != (hold == 1))
                    scene.SetRenderFeatureEnabled(instance.Feature, hold == 1);
                if (state.Enabled != hold)
                    xg::Log(xg::MessageType::Info, "[Pipelines] %s (added from code) is held %s by the pipeline", instance.Key, hold == 1 ? "on" : "off");
                state.Enabled = hold;
            }
            else if (state.Enabled != 0)
            {
                if (switchable && on != state.CodeEnabled)
                    scene.SetRenderFeatureEnabled(instance.Feature, state.CodeEnabled);
                xg::Log(xg::MessageType::Info, "[Pipelines] %s (added from code) is back to its code's Enabled state (%s)", instance.Key, state.CodeEnabled ? "on" : "off");
                state.Enabled = 0;
            }
            if (signature.empty() && state.Enabled == 0)
                _code.erase(known);
        }
        _code.erase(std::remove_if(_code.begin(), _code.end(),
            [&](const auto& entry) { return std::find(seen.begin(), seen.end(), entry.first) == seen.end(); }), _code.end());
    }

    void RenderPipelines::Forget()
    {
        _applied.clear();
        _code.clear();
        _structure.clear();
        _values.clear();
        ++_version;
    }

    void RenderPipelines::ReleaseResources()
    {
        for (Loaded& pipeline : _pipelines)
            ReleaseHandles(pipeline);
        _pipelines.clear();
    }
}
