// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.Velocity: how far every pixel of a view moved since the last frame, in uv (now - then), published as xg.View.Velocity. The
// camera's motion comes from the depth; the draws that moved are drawn over it. Nothing is drawn unless something reads it.
#pragma once
#include "features/RenderResources.h"

namespace xg {

    void AddVelocity(rg::ViewSetup& setup, RenderResources& resources);

    // The view's motion texture, empty without one.
    rg::TextureRef VelocityOf(rg::ViewSetup& setup);

}
