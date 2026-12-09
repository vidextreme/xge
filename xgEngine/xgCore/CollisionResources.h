// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgPhysics.h"
#include "xgResources.h"

namespace xg
{
    // Registers the "collision" resource type (synchronous): reads a model's <file-guid>.xdc and keeps one item's
    // convex hull and triangle mesh in memory (breadcrumb <model guid>/<collision item guid>, zero chunk = the first,
    // combined item). The data starts with a CollisionInfo.
    ResourceTypeID RegisterCollisionResources(ResourceSystem& resources, uint32_t moduleId);
}
