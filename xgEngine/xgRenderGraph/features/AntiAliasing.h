// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.AntiAliasing: smooths the edges in a view's finished picture (FXAA, or SMAA 1x), right after the output transform and
// before what is drawn over it. The project's setting picks the way (RenderResources::AntiAliasing).
#pragma once
#include "features/RenderResources.h"

namespace xg {

    // Whether the view's picture gets smoothed: the output transform then writes a texture of its own for it.
    bool WantsAntiAliasing(RenderResources& resources, const RenderViewState& state);

    // Adds the passes from the view's color into its output, which is the view color from here on. Nothing when they are the same.
    void AddAntiAliasing(rg::ViewSetup& setup, RenderResources& resources);

}
