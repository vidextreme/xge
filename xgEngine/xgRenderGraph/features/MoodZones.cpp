// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/MoodZones.h"
#include "xgRenderPass.h"
#include <algorithm>
#include <cmath>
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

        void Apply(const MoodSettingInfo& setting, const float* value, float t, uint8_t* block)
        {
            uint8_t* target = block + setting.Offset;
            if (setting.Type == XG_RenderSettingBool)
            {
                const int32_t flag = value[0] != 0.0f ? 1 : 0;
                std::memcpy(target, &flag, sizeof(flag));
                return;
            }
            if (setting.Type == XG_RenderSettingInt)
            {
                int32_t number = 0;
                std::memcpy(&number, target, sizeof(number));
                const double blended = static_cast<double>(number) + (std::round(static_cast<double>(value[0])) - number) * t;
                number = static_cast<int32_t>(std::lround(blended));
                std::memcpy(target, &number, sizeof(number));
                return;
            }
            const uint32_t count = ComponentCount(setting.Type);
            for (uint32_t i = 0; i < count; ++i)
            {
                float component = 0.0f;
                std::memcpy(&component, target + i * 4, sizeof(component));
                component += (value[i] - component) * t;
                std::memcpy(target + i * 4, &component, sizeof(component));
            }
        }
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
        std::stable_sort(zones.begin(), zones.end(), [](const SceneMoodZone& a, const SceneMoodZone& b) { return a.Priority < b.Priority; });
    }

    bool BlendMoodSettings(std::string_view typeId, const MoodSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneMoodZone>& zones, const std::vector<MoodOverrides>& moods)
    {
        bool touched = false;
        for (const SceneMoodZone& zone : zones)
        {
            const float weight = (std::min)((std::max)(zone.Weight, 0.0f), 1.0f);
            if (weight <= 0.0f)
                continue;
            const MoodOverrides* mood = FindMood(moods, zone.Mood);
            if (!mood)
                continue;
            const float t = weight * MoodZoneInfluence(zone, position);
            if (t <= 0.0f)
                continue;
            for (const MoodOverride& entry : mood->Overrides)
            {
                if (entry.Type != typeId)
                    continue;
                for (uint32_t i = 0; i < settingCount; ++i)
                {
                    const MoodSettingInfo& setting = settings[i];
                    if (setting.Name != entry.Setting || setting.Offset + ComponentCount(setting.Type) * 4 > blockSize)
                        continue;
                    Apply(setting, entry.Value, t, block);
                    touched = true;
                    break;
                }
            }
        }
        return touched;
    }

}
