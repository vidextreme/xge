// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgRenderer.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* MoodResourceType = "mood";

    // A mood (.xpp asset) loaded into the renderer: MoodId is a Renderer::CreateRenderMood id.
    struct MoodResourceInfo
    {
        uint64_t MoodId;
        uint32_t OverrideCount;
        uint32_t Reserved;
    };

    // Registers the "mood" resource type (Async): a job worker reads <file-guid>.xdp (PFHD, PFOV override records
    // into the PFST string table); the main thread creates the renderer mood. The data is a MoodResourceInfo. The
    // renderer must outlive the type.
    ResourceTypeID RegisterMoodResources(ResourceSystem& resources, uint32_t moduleId, Renderer* renderer);
}
