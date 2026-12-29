// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/MoodZones.h"
#include <algorithm>
#include <cmath>
#include <cstddef>
#include <cstring>

namespace xg {

    namespace
    {
        uint32_t ComponentCount(uint32_t type)
        {
            switch (type)
            {
            case XG_RenderSettingFloat:
            case XG_RenderSettingInt:
            case XG_RenderSettingBool: return 1;
            case XG_RenderSettingFloat2: return 2;
            case XG_RenderSettingFloat3: return 3;
            case XG_RenderSettingFloat4:
            case XG_RenderSettingColor: return 4;
            }
            return 0;
        }

        const MoodOverrides* FindMood(const std::vector<MoodOverrides>& moods, uint64_t id)
        {
            for (const MoodOverrides& mood : moods)
                if (mood.Id == id)
                    return &mood;
            return nullptr;
        }

        // Returns whether the value changed anything (a choice under half weight doesn't).
        bool Apply(const MoodSettingInfo& setting, const float* value, float t, uint8_t* block)
        {
            uint8_t* target = block + setting.Offset;
            if (setting.Switch || setting.Type == XG_RenderSettingBool)
            {
                if (t < 0.5f)
                    return false;
                t = 1.0f;
            }
            if (setting.Type == XG_RenderSettingBool)
            {
                const int32_t flag = value[0] != 0.0f ? 1 : 0;
                std::memcpy(target, &flag, sizeof(flag));
                return true;
            }
            if (setting.Type == XG_RenderSettingInt)
            {
                int32_t number = 0;
                std::memcpy(&number, target, sizeof(number));
                const double blended = static_cast<double>(number) + (std::round(static_cast<double>(value[0])) - number) * t;
                number = static_cast<int32_t>(std::lround(blended));
                std::memcpy(target, &number, sizeof(number));
                return true;
            }
            const uint32_t count = ComponentCount(setting.Type);
            for (uint32_t i = 0; i < count; ++i)
            {
                float component = 0.0f;
                std::memcpy(&component, target + i * 4, sizeof(component));
                component += (value[i] - component) * t;
                std::memcpy(target + i * 4, &component, sizeof(component));
            }
            return count != 0;
        }

        // How much a zone's mood counts at position, 0 to 1.
        float WeightAt(const SceneMoodZone& zone, const float* position)
        {
            const float weight = (std::min)((std::max)(zone.Weight, 0.0f), 1.0f);
            return weight > 0.0f ? weight * MoodZoneInfluence(zone, position) : 0.0f;
        }

        const MoodOverride* FindOverride(const MoodOverrides& mood, std::string_view type, std::string_view setting)
        {
            const MoodOverride* found = nullptr;
            for (const MoodOverride& entry : mood.Overrides)
                if (entry.Type == type && entry.Setting == setting)
                    found = &entry;
            return found;
        }

        void Read(const MoodSettingInfo& setting, const uint8_t* block, float* value)
        {
            for (uint32_t i = 0; i < ComponentCount(setting.Type); ++i)
            {
                if (setting.Type == XG_RenderSettingInt || setting.Type == XG_RenderSettingBool)
                {
                    int32_t number = 0;
                    std::memcpy(&number, block + setting.Offset, sizeof(number));
                    value[i] = static_cast<float>(number);
                }
                else
                    std::memcpy(value + i, block + setting.Offset + i * 4, sizeof(float));
            }
        }

        // The scenes' looks, in order: each pulls the value towards its own, or back to the one under the layer.
        bool BlendLooks(const MoodSettingInfo& setting, std::string_view typeId, const SceneMoodZone* zones, size_t count, const std::vector<MoodOverrides>& moods, uint8_t* block)
        {
            float under[4] = {};
            Read(setting, block, under);
            bool any = false;
            for (size_t i = 0; i < count; ++i)
            {
                const float t = (std::min)((std::max)(zones[i].Weight, 0.0f), 1.0f);
                const MoodOverrides* mood = FindMood(moods, zones[i].Mood);
                const MoodOverride* entry = mood ? FindOverride(*mood, typeId, setting.Name) : nullptr;
                if (t <= 0.0f || (!entry && !any))
                    continue;
                any |= Apply(setting, entry ? entry->Value : under, t, block);
            }
            return any;
        }

        // Zones of one priority: the weighted average of those that set the value, over what is below by their combined
        // weight. A choice takes the heaviest one's value (between equal weights the first one's).
        bool BlendGroup(const MoodSettingInfo& setting, std::string_view typeId, const SceneMoodZone* zones, const float* weights, size_t count,
            const std::vector<MoodOverrides>& moods, uint8_t* block)
        {
            const bool choice = setting.Switch || setting.Type == XG_RenderSettingBool;
            const MoodOverride* only = nullptr;
            uint32_t used = 0;
            double sum[4] = {};
            double total = 0.0;
            float open = 1.0f;
            float heaviest = 0.0f;
            for (size_t i = 0; i < count; ++i)
            {
                const MoodOverrides* mood = weights[i] > 0.0f ? FindMood(moods, zones[i].Mood) : nullptr;
                const MoodOverride* entry = mood ? FindOverride(*mood, typeId, setting.Name) : nullptr;
                if (!entry)
                    continue;
                ++used;
                if (weights[i] > heaviest)
                {
                    heaviest = weights[i];
                    only = entry;
                }
                open *= 1.0f - weights[i];
                total += weights[i];
                for (int c = 0; c < 4; ++c)
                    sum[c] += static_cast<double>(entry->Value[c]) * weights[i];
            }
            if (used == 0)
                return false;
            if (used == 1)
                return Apply(setting, only->Value, heaviest, block);
            float value[4];
            for (int c = 0; c < 4; ++c)
                value[c] = choice ? only->Value[c] : static_cast<float>(sum[c] / total);
            return Apply(setting, value, 1.0f - open, block);
        }

        XG_RenderSettingDesc SectionSetting(const char* name, const char* label, uint32_t type, size_t offset, float min = 0.0f, float max = 0.0f, uint32_t flags = 0)
        {
            XG_RenderSettingDesc desc = {};
            desc.Size = sizeof(desc);
            desc.Type = type;
            desc.Offset = static_cast<uint32_t>(offset);
            desc.Flags = XG_RenderSettingInMood | flags;
            desc.Name = name;
            desc.DisplayName = label;
            desc.Min = min;
            desc.Max = max;
            return desc;
        }

        std::vector<MoodSettingInfo> InfosOf(const std::vector<XG_RenderSettingDesc>& settings)
        {
            std::vector<MoodSettingInfo> infos;
            for (const XG_RenderSettingDesc& desc : settings)
                infos.push_back({ desc.Name, desc.Type, desc.Offset, desc.Min, desc.Max, (desc.Flags & XG_RenderSettingSwitch) != 0 });
            return infos;
        }
    }

    EnvironmentSection DefaultEnvironmentSection()
    {
        EnvironmentSection section = {};
        section.Ambient[0] = section.Ambient[1] = section.Ambient[2] = DefaultAmbientLight;
        section.Ambient[3] = 1.0f;
        section.AmbientIntensity = 1.0f;
        section.SkyColor[0] = 0.45f;
        section.SkyColor[1] = 0.6f;
        section.SkyColor[2] = 0.8f;
        section.SkyColor[3] = 1.0f;
        section.FogColor[0] = 0.62f;
        section.FogColor[1] = 0.7f;
        section.FogColor[2] = 0.8f;
        section.FogColor[3] = 1.0f;
        section.FogStart = 10.0f;
        section.FogDensity = 0.02f;
        section.Exposure = 1.0f;
        return section;
    }

    const std::vector<XG_RenderSettingDesc>& EnvironmentSectionSettings()
    {
        static const std::vector<XG_RenderSettingDesc> _settings = {
            SectionSetting("Ambient", "Ambient", XG_RenderSettingColor, offsetof(EnvironmentSection, Ambient)),
            SectionSetting("AmbientIntensity", "Ambient Intensity", XG_RenderSettingFloat, offsetof(EnvironmentSection, AmbientIntensity), 0.0f, 4.0f),
            SectionSetting("SkyColor", "Sky Color", XG_RenderSettingColor, offsetof(EnvironmentSection, SkyColor)),
            SectionSetting("Fog", "Fog", XG_RenderSettingBool, offsetof(EnvironmentSection, Fog), 0.0f, 0.0f, XG_RenderSettingSwitch),
            SectionSetting("FogColor", "Fog Color", XG_RenderSettingColor, offsetof(EnvironmentSection, FogColor)),
            SectionSetting("FogStart", "Fog Start", XG_RenderSettingFloat, offsetof(EnvironmentSection, FogStart), 0.0f, 10000.0f),
            SectionSetting("FogDensity", "Fog Density", XG_RenderSettingFloat, offsetof(EnvironmentSection, FogDensity), 0.0f, 1.0f),
            SectionSetting("Exposure", "Exposure", XG_RenderSettingFloat, offsetof(EnvironmentSection, Exposure), 0.0f, 8.0f),
        };
        return _settings;
    }

    const std::vector<XG_RenderSettingDesc>& OutputSectionSettings()
    {
        static const std::vector<XG_RenderSettingDesc> _settings = {
            SectionSetting("Tonemap", "Tonemap", XG_RenderSettingInt, offsetof(OutputSection, Tonemap), 0.0f, 3.0f, XG_RenderSettingSwitch),
        };
        return _settings;
    }

    float MoodZoneInfluence(const SceneMoodZone& zone, const float* position)
    {
        float outside = 0.0f;
        const float d[3] = { position[0] - zone.Center[0], position[1] - zone.Center[1], position[2] - zone.Center[2] };
        switch (zone.Shape)
        {
        case MoodZoneShape::Global:
            return 1.0f;
        case MoodZoneShape::Box:
        {
            float sum = 0.0f;
            for (int axis = 0; axis < 3; ++axis)
            {
                const float* a = zone.Axes + axis * 3;
                const float local = std::fabs(d[0] * a[0] + d[1] * a[1] + d[2] * a[2]);
                const float past = (std::max)(local - zone.Extents[axis], 0.0f);
                sum += past * past;
            }
            outside = std::sqrt(sum);
            break;
        }
        case MoodZoneShape::Sphere:
            outside = (std::max)(std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) - zone.Extents[0], 0.0f);
            break;
        default:
            return 0.0f;
        }
        if (outside <= 0.0f)
            return 1.0f;
        if (zone.BlendDistance <= 0.0f || outside >= zone.BlendDistance)
            return 0.0f;
        return 1.0f - outside / zone.BlendDistance;
    }

    void SortMoodZones(std::vector<SceneMoodZone>& zones)
    {
        std::stable_sort(zones.begin(), zones.end(), [](const SceneMoodZone& a, const SceneMoodZone& b) { return a.Layer != b.Layer ? a.Layer < b.Layer : a.Priority < b.Priority; });
    }

    bool BlendMoodSettings(std::string_view typeId, const MoodSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneMoodZone>& zones, const std::vector<MoodOverrides>& moods,
        MoodLayer from, uint32_t* touched)
    {
        bool any = false;
        if (touched)
            *touched = 0;
        std::vector<float> weights;
        for (size_t start = 0, end = 0; start < zones.size(); start = end)
        {
            const SceneMoodZone& first = zones[start];
            const bool looks = first.Layer == MoodLayer::Scene;
            end = start + 1;
            while (end < zones.size() && zones[end].Layer == first.Layer && (looks || zones[end].Priority == first.Priority))
                ++end;
            if (first.Layer < from)
                continue;
            weights.clear();
            for (size_t i = start; i < end; ++i)
                weights.push_back(WeightAt(zones[i], position));
            if (std::none_of(weights.begin(), weights.end(), [](float w) { return w > 0.0f; }))
                continue;
            for (uint32_t i = 0; i < settingCount; ++i)
            {
                const MoodSettingInfo& setting = settings[i];
                if (setting.Offset + ComponentCount(setting.Type) * 4 > blockSize)
                    continue;
                const bool changed = looks ? BlendLooks(setting, typeId, zones.data() + start, end - start, moods, block)
                    : BlendGroup(setting, typeId, zones.data() + start, weights.data(), end - start, moods, block);
                any |= changed;
                if (changed && touched && i < 32)
                    *touched |= 1u << i;
            }
        }
        return any;
    }

    uint64_t FindMoodAt(std::string_view typeId, std::string_view setting, const float* position, const std::vector<SceneMoodZone>& zones,
        const std::vector<MoodOverrides>& moods, MoodLayer from)
    {
        for (size_t end = zones.size(), start = 0; end > 0; end = start)
        {
            const SceneMoodZone& last = zones[end - 1];
            if (last.Layer < from)
                break;
            const bool looks = last.Layer == MoodLayer::Scene;
            start = end - 1;
            while (start > 0 && zones[start - 1].Layer == last.Layer && (looks || zones[start - 1].Priority == last.Priority))
                --start;
            uint64_t found = 0;
            float heaviest = 0.0f;
            for (size_t i = start; i < end; ++i)
            {
                const float weight = WeightAt(zones[i], position);
                if (weight <= 0.0f)
                    continue;
                if (looks && weight >= 1.0f)
                    found = 0;
                const MoodOverrides* mood = FindMood(moods, zones[i].Mood);
                if (!mood || !FindOverride(*mood, typeId, setting) || (!looks && weight <= heaviest))
                    continue;
                heaviest = weight;
                found = mood->Id;
            }
            if (found != 0)
                return found;
        }
        return 0;
    }

    ViewEnvironment ResolveViewEnvironment(const ViewEnvironmentInput& input, const float* position, const std::vector<SceneMoodZone>& zones,
        const std::vector<MoodOverrides>& moods)
    {
        EnvironmentSection section = DefaultEnvironmentSection();
        std::copy_n(input.ClearColor, 4, section.SkyColor);
        if (const SceneEnvironment* scene = input.Scene)
        {
            const bool split = scene->AmbientIntensity != 0.0f || scene->AmbientColor[0] != 0.0f || scene->AmbientColor[1] != 0.0f || scene->AmbientColor[2] != 0.0f;
            std::copy_n(split ? scene->AmbientColor : scene->Ambient, 3, section.Ambient);
            section.AmbientIntensity = split ? scene->AmbientIntensity : 1.0f;
            section.Fog = (static_cast<uint32_t>(scene->Flags) & static_cast<uint32_t>(SceneEnvironmentFlags::Fog)) != 0 ? 1 : 0;
            std::copy_n(scene->FogColor, 3, section.FogColor);
            section.FogDensity = scene->FogColor[3];
            section.FogStart = scene->FogStart;
            section.Exposure = scene->Exposure > 0.0f ? scene->Exposure : 1.0f;
        }
        else if (input.AmbientLights)
            std::fill_n(section.Ambient, 3, 0.0f);
        OutputSection output = { input.Tonemap >= 0 ? input.Tonemap : input.Scene ? static_cast<int32_t>(input.Scene->Tonemap) : 0 };

        static const std::vector<MoodSettingInfo> _environment = InfosOf(EnvironmentSectionSettings());
        static const std::vector<MoodSettingInfo> _output = InfosOf(OutputSectionSettings());
        uint32_t touched = 0;
        if (position)
        {
            const MoodLayer from = input.Scene ? MoodLayer::Scene : MoodLayer::Project;
            BlendMoodSettings(EnvironmentSectionId, _environment.data(), static_cast<uint32_t>(_environment.size()), reinterpret_cast<uint8_t*>(&section), sizeof(section),
                position, zones, moods, from, &touched);
            BlendMoodSettings(OutputSectionId, _output.data(), static_cast<uint32_t>(_output.size()), reinterpret_cast<uint8_t*>(&output), sizeof(output),
                position, zones, moods, from);
        }

        ViewEnvironment result;
        SceneEnvironment& values = result.Values;
        values.Size = sizeof(SceneEnvironment);
        values.ShadowLight = -1;
        values.Flags = section.Fog != 0 ? SceneEnvironmentFlags::Fog : SceneEnvironmentFlags::None;
        const float intensity = (std::max)(section.AmbientIntensity, 0.0f);
        for (int c = 0; c < 3; ++c)
        {
            values.AmbientColor[c] = section.Ambient[c];
            values.Ambient[c] = section.Ambient[c] * intensity;
            values.FogColor[c] = section.FogColor[c];
        }
        values.AmbientIntensity = intensity;
        values.Ambient[3] = 1.0f;
        values.FogColor[3] = (std::max)(section.FogDensity, 0.0f);
        values.FogStart = (std::max)(section.FogStart, 0.0f);
        std::copy_n(section.SkyColor, 4, values.SkyColor);
        values.Exposure = (std::max)(section.Exposure, 0.0f);
        values.Tonemap = static_cast<TonemapCurve>((std::min)((std::max)(output.Tonemap, 0), 3));
        result.HasAmbient = input.Scene || (touched & 3u) != 0;
        result.Lit = result.HasAmbient || section.Fog != 0;
        return result;
    }

}
