// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "RenderResources.h"

namespace xg {

    // A number that stands for the picture a view would draw: its camera (resolved), size, flags and draws, and the lights,
    // environment, draws and debug lines of the world it shows. Equal numbers mean the same picture. resourceVersion
    // changes when a mesh, texture, shader, material or render feature does; these aren't looked at one by one.
    // sceneOnly leaves out what is drawn over the scene (UI, debug lines).
    uint64_t ViewFingerprint(const RenderViewState& view, RenderResources& resources, uint64_t resourceVersion, bool sceneOnly = false);

}
