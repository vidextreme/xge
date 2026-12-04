// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Settings volumes (xg::SceneVolume): how much a volume applies at a point, and the blend of the profiles of every
// volume into one feature instance's settings block. Pure math over the renderer ABI records, so the headless verify
// suite compiles it directly.
#pragma once
#include <map>
#include <string>
#include <string_view>
#include <vector>
#include "xgRenderer.h"

namespace xg {

    struct VolumeOverride
    {
        std::string Type;
        std::string Setting;
        float Value[4] = {};
    };

    struct VolumeProfile
    {
        uint64_t Id = 0;
        std::vector<VolumeOverride> Overrides;
    };

    // One setting of the instance's type (XG_RenderSettingType, byte offset in the block, range when Min < Max).
    struct VolumeSettingInfo
    {
        std::string_view Name;
        uint32_t Type = 0;
        uint32_t Offset = 0;
        float Min = 0.0f;
        float Max = 0.0f;
    };

    // 1 inside the shape, falling to 0 over BlendDistance outside it (0 past it). Weight is applied by
    // BlendVolumeSettings.
    float VolumeInfluence(const SceneVolume& volume, const float* position);

    // Sorts by priority, keeping the given order between equal priorities.
    void SortVolumes(std::vector<SceneVolume>& volumes);

    // Blends the overrides of typeId's settings from every volume (sorted by SortVolumes) that applies at position into
    // block: floats, vectors and colours interpolate by Weight x influence, Ints interpolate and round, Bools take the
    // override when it applies at all. Returns whether any override touched the block (it isn't clamped here).
    bool BlendVolumeSettings(std::string_view typeId, const VolumeSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneVolume>& volumes, const std::vector<VolumeProfile>& profiles);

}
