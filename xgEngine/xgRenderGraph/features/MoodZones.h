// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Mood zones (xg::SceneMoodZone): how much a zone applies at a point, and the blend of the moods of every
// zone into one feature instance's settings block. Pure math over the renderer ABI records, so the headless verify
// suite compiles it directly.
#pragma once
#include <map>
#include <string>
#include <string_view>
#include <vector>
#include "xgRenderer.h"

namespace xg {

    struct MoodOverride
    {
        std::string Type;
        std::string Setting;
        float Value[4] = {};
    };

    struct MoodOverrides
    {
        uint64_t Id = 0;
        std::vector<MoodOverride> Overrides;
    };

    // One setting of the instance's type (XG_RenderSettingType, byte offset in the block, range when Min < Max).
    struct MoodSettingInfo
    {
        std::string_view Name;
        uint32_t Type = 0;
        uint32_t Offset = 0;
        float Min = 0.0f;
        float Max = 0.0f;
    };

    // 1 inside the shape, falling to 0 over BlendDistance outside it (0 past it). Weight is applied by
    // BlendMoodSettings.
    float MoodZoneInfluence(const SceneMoodZone& zone, const float* position);

    // Sorts by priority, keeping the given order between equal priorities.
    void SortMoodZones(std::vector<SceneMoodZone>& zones);

    // Blends the overrides of typeId's settings from every zone (sorted by SortMoodZones) that applies at position into
    // block: floats, vectors and colours interpolate by Weight x influence, Ints interpolate and round, Bools take the
    // override when it applies at all. Returns whether any override touched the block (it isn't clamped here).
    bool BlendMoodSettings(std::string_view typeId, const MoodSettingInfo* settings, uint32_t settingCount, uint8_t* block,
        uint32_t blockSize, const float* position, const std::vector<SceneMoodZone>& zones, const std::vector<MoodOverrides>& moods);

}
