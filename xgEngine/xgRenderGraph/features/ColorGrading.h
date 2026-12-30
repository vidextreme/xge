// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The built-in feature xg.ColorGrading: white balance and the ASC CDL (slope, offset, power, saturation), worked out by the output
// transform (pass.output.hlsl) between the exposure and the tonemap. The CDL's numbers apply to ACEScct values.
#pragma once
#include "xgRenderPass.h"
#include <cstdint>
#include <vector>

namespace xg {

    inline constexpr const char* ColorGradingTypeId = "xg.ColorGrading";

    // The feature's settings block. Slope, Offset and Power: red, green, blue, then all three (multiplied, for Offset added).
    struct ColorGradingSettings
    {
        // The light the picture is taken to be lit by, in kelvin: higher values make it warmer.
        float Temperature = 6500.0f;
        // -1 greener, 1 more magenta.
        float Tint = 0.0f;
        float Slope[4] = { 1.0f, 1.0f, 1.0f, 1.0f };
        float Offset[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
        float Power[4] = { 1.0f, 1.0f, 1.0f, 1.0f };
        float Saturation = 1.0f;
    };
    static_assert(sizeof(ColorGradingSettings) == 60, "ColorGradingSettings is mirrored in managed code (ColorGrade)");

    const std::vector<XG_RenderSettingDesc>& ColorGradingSettingDescs();

    // XGParams[1] to [5] of pass.output.hlsl.
    struct GradingConstants
    {
        // Rows of linear Rec.709 to AP1 with the white balance, and the slope of each channel.
        float ToGrade[3][4];
        float Offset[3];
        float Saturation;
        float Power[3];
        // 0: no grade.
        float Enabled;
    };
    static_assert(sizeof(GradingConstants) == 80, "GradingConstants is XGParams[1..5]");

    // Disabled when the settings change nothing.
    GradingConstants MakeGradingConstants(const ColorGradingSettings& settings);

}
