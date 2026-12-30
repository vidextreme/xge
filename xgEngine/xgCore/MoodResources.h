// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "MoodReverb.h"
#include "xgRenderer.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* MoodResourceType = "mood";

    // A loaded mood (.xcl asset): MoodId is a Renderer::CreateRenderMood id of its visuals (0 without a renderer).
    struct MoodResourceInfo
    {
        uint64_t MoodId;
        uint32_t OverrideCount;
        MoodReverb Reverb;
    };

    // Registers the "mood" resource type (Async): a job worker reads <file-guid>.xdl (PFHD, PFOV override records
    // into the PFST string table); the main thread creates the renderer mood. The data is a MoodResourceInfo. The
    // renderer must outlive the type; without one (null) moods still load for their audio.
    ResourceTypeID RegisterMoodResources(ResourceSystem& resources, uint32_t moduleId, Renderer* renderer);
}
