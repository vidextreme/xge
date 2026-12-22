// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgPhysics.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* PhysicsMaterialResourceType = "physicsmaterial";

    // A physics material (.xpm asset): how a collider's surface touches others, and how much sound gets through it.
    struct PhysicsMaterialInfo
    {
        float Friction;
        float Restitution;
        float Density;
        PhysicsCombineMode FrictionCombine;
        PhysicsCombineMode RestitutionCombine;
        // The share of sound energy that gets through: low, mid, high (0..1).
        float Transmission[3];
    };

    // Registers the "physicsmaterial" resource type (synchronous; the file is a few bytes): reads <file-guid>.xdf and its
    // PMHD chunk (layout version, friction, restitution, density, friction and restitution combine modes; from layout 2 also
    // the transmission, else GenericTransmission). The data is a PhysicsMaterialInfo.
    ResourceTypeID RegisterPhysicsMaterialResources(ResourceSystem& resources, uint32_t moduleId);
}
