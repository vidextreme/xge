// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <algorithm>
#include <cmath>
#include "xgNavigation.h"

namespace xg
{
    // Between the world and navigation space, where Y is up on either plane.
    inline void ToNavigation(NavigationPlane plane, const float* world, float* point)
    {
        const float x = world[0], y = world[1], z = world[2];
        point[0] = x;
        point[1] = plane == NavigationPlane::XY ? -z : y;
        point[2] = plane == NavigationPlane::XY ? y : z;
    }

    inline void ToWorld(NavigationPlane plane, const float* point, float* world)
    {
        const float x = point[0], y = point[1], z = point[2];
        world[0] = x;
        world[1] = plane == NavigationPlane::XY ? z : y;
        world[2] = plane == NavigationPlane::XY ? -y : z;
    }

    inline bool AreFinite(const float* values, int count)
    {
        return std::all_of(values, values + count, [](float value) { return std::isfinite(value); });
    }

    // v turned by the quaternion q (xyzw).
    inline void Turn(const float* q, const float* v, float* out)
    {
        const float tx = 2.0f * (q[1] * v[2] - q[2] * v[1]);
        const float ty = 2.0f * (q[2] * v[0] - q[0] * v[2]);
        const float tz = 2.0f * (q[0] * v[1] - q[1] * v[0]);
        const float x = v[0] + q[3] * tx + q[1] * tz - q[2] * ty;
        const float y = v[1] + q[3] * ty + q[2] * tx - q[0] * tz;
        const float z = v[2] + q[3] * tz + q[0] * ty - q[1] * tx;
        out[0] = x;
        out[1] = y;
        out[2] = z;
    }
}
