// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>

namespace xg
{
    struct Subsystem;
    class ResourceSystem;
}

namespace xg::ui
{
    Subsystem* NewUISystem(ResourceSystem* resources, uint32_t moduleId);
}
