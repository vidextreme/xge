// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "features/SettingVolumes.h"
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

        const VolumeProfile* FindProfile(const std::vector<VolumeProfile>& profiles, uint64_t id)
        {
            for (const VolumeProfile& profile : profiles)
                if (profile.Id == id)
                    return &profile;
            return nullptr;
        }

        void Apply(const VolumeSettingInfo& setting, const float* value, float t, uint8_t* block)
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

    float VolumeInfluence(const SceneVolume& volume, const float* position)
    {
        float outside = 0.0f;
        const float d[3] = { position[0] - volume.Center[0], position[1] - volume.Center[1], position[2] - volume.Center[2] };
        switch (volume.Shape)
        {
        case VolumeShape::Global:
            return 1.0f;
        case VolumeShape::Box:
        {
            float sum = 0.0f;
            for (int axis = 0; axis < 3; ++axis)
            {
                const float* a = volume.Axes + axis * 3;
                const float local = std::fabs(d[0] * a[0] + d[1] * a[1] + d[2] * a[2]);
                const float past = (std::max)(local - volume.Extents[axis], 0.0f);
                sum += past * past;
            }
            outside = std::sqrt(sum);
            break;
        }
        case VolumeShape::Sphere:
            outside = (std::max)(std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) - volume.Extents[0], 0.0f);
            break;
        default:
            return 0.0f;
        }
        if (outside <= 0.0f)
            return 1.0f;
        if (volume.BlendDistance <= 0.0f || outside >= volume.BlendDistance)
            return 0.0f;
        return 1.0f - outside / volume.BlendDistance;
    }

    void SortVolumes(std::vector<SceneVolume>& volumes)
    {
        std::stable_sort(volumes.begin(), volumes.end(), [](const SceneVolume& a, const SceneVolume& b) { return a.Priority < b.Priority; });
    }

    bool BlendVolumeSettings(std::string_view typeId, const VolumeSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneVolume>& volumes, const std::vector<VolumeProfile>& profiles)
    {
        bool touched = false;
        for (const SceneVolume& volume : volumes)
        {
            const float weight = (std::min)((std::max)(volume.Weight, 0.0f), 1.0f);
            if (weight <= 0.0f)
                continue;
            const VolumeProfile* profile = FindProfile(profiles, volume.Profile);
            if (!profile)
                continue;
            const float t = weight * VolumeInfluence(volume, position);
            if (t <= 0.0f)
                continue;
            for (const VolumeOverride& entry : profile->Overrides)
            {
                if (entry.Type != typeId)
                    continue;
                for (uint32_t i = 0; i < settingCount; ++i)
                {
                    const VolumeSettingInfo& setting = settings[i];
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
