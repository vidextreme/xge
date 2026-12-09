// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgPhysics.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* PhysicsMaterialResourceType = "physicsmaterial";

    // A physics material (.xpm asset): how a collider's surface touches others.
    struct PhysicsMaterialInfo
    {
        float Friction;
        float Restitution;
        float Density;
        PhysicsCombineMode FrictionCombine;
        PhysicsCombineMode RestitutionCombine;
        uint32_t Reserved[3];
    };

    // Registers the "physicsmaterial" resource type (synchronous; the file is a few bytes): reads <file-guid>.xdf and its
    // PMHD chunk (layout version, friction, restitution, density, friction and restitution combine modes). The data is
    // a PhysicsMaterialInfo.
    ResourceTypeID RegisterPhysicsMaterialResources(ResourceSystem& resources, uint32_t moduleId);
}
