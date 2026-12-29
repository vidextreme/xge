// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.TemporalAA: the scene is drawn shifted by another part of a pixel every frame, and every frame is mixed into the ones before
// it, which follow what moved (View.Velocity). For views drawn every frame, before post effects.
#pragma once
#include "features/RenderResources.h"

namespace xg {

    // Whether the view is smoothed over time (AntiAliasing::TAA, and a view it works for). Others get SMAA.
    bool WantsTemporalAntiAliasing(RenderResources& resources, const RenderViewState& state, rg::ViewKind kind);

    // Sets the shift, the new frame's share and so on in view from the view's history. still: nothing that moves by itself runs before
    // the pass, so a picture whose parts are all the same stays the same.
    void PlanTemporalAntiAliasing(ViewData& view, bool still);

    void AddTemporalAntiAliasing(rg::ViewSetup& setup, RenderResources& resources);

}
