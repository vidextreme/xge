// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The passes of the built-in feature xg.AmbientOcclusion (SDAO, pass.sdao*.hlsl): the light the surroundings of each pixel leave it,
// from the view's depth and normals (without a G-buffer: from the depth alone), blurred and as large as the view.
// Its bounce light (pass.bounce*.hlsl) comes after the lighting: what surfaces send on to the ones around them, once.
#pragma once
#include "features/RenderResources.h"
#include "xgRenderPass.h"
#include <functional>
#include <vector>

namespace xg {

    inline constexpr const char* AmbientOcclusionTypeId = "xg.AmbientOcclusion";

    // The feature's settings block. Lengths other than Radius are shares of it.
    struct AmbientOcclusionSettings
    {
        float Intensity = 1.0f;
        // In metres.
        float Radius = 0.6f;
        float Contrast = 1.5f;
        // How much it also darkens lights (0: only ambient light).
        float DirectLight = 0.0f;
        float FalloffStart = 0.2f;
        float FalloffDistance = 1.5f;
        float Hardness = 20.0f;
        float Bias = 0.01f;
        // 8 or 16; what lies between is the nearer one.
        int32_t Samples = 16;
        int32_t HalfResolution = 0;
        // How much light surfaces send on to each other (0: none, 1: as much as they do), from as far as BounceRadius metres.
        float BounceLight = 0.0f;
        float BounceRadius = 2.0f;
    };

    const std::vector<XG_RenderSettingDesc>& AmbientOcclusionSettingDescs();

    // Adds the passes (made by addPass from a name) and returns the result, red 1 where all light arrives; none for a view whose
    // depth wasn't drawn before its lighting or when the pipelines failed.
    rg::TextureRef AddAmbientOcclusion(rg::ViewSetup& setup, RenderResources& resources, const AmbientOcclusionSettings& settings,
        const std::function<rg::PassBuilder(const char*)>& addPass);

    // Whether the view's lit picture gets bounce light (ViewBounceLight).
    bool WantsBounceLight(rg::ViewSetup& setup);

    // Adds the view's bounce light to its lit color, from that color, the depth and the G-buffer. fogged: the lit color has the view's fog.
    void AddBounceLight(rg::ViewSetup& setup, RenderResources& resources, bool fogged);

}
