// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgRenderer.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* ProfileResourceType = "profile";

    // A settings profile (.xpp asset) loaded into the renderer: ProfileId is a Renderer::CreateRenderProfile id.
    struct ProfileResourceInfo
    {
        uint64_t ProfileId;
        uint32_t OverrideCount;
        uint32_t Reserved;
    };

    // Registers the "profile" resource type (Async): a job worker reads <file-guid>.xdp (PFHD, PFOV override records
    // into the PFST string table); the main thread creates the renderer profile. The data is a ProfileResourceInfo. The
    // renderer must outlive the type.
    ResourceTypeID RegisterProfileResources(ResourceSystem& resources, uint32_t moduleId, Renderer* renderer);
}
