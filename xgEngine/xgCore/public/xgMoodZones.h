// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Where a mood zone (xg::SceneMoodZone) applies and how much. Header only: the renderer blends the visuals with it per
// camera, the audio system the reverb at the listener.
#pragma once
#include <algorithm>
#include <cmath>
#include <limits>
#include <vector>
#include "xgRenderer.h"

namespace xg
{
    // 1 inside the shape, falling to 0 over BlendDistance outside it (0 past it). The zone's Weight isn't in it.
    inline float MoodZoneInfluence(const SceneMoodZone& zone, const float* position)
    {
        float outside = 0.0f;
        const float d[3] = { position[0] - zone.Center[0], position[1] - zone.Center[1], position[2] - zone.Center[2] };
        switch (zone.Shape)
        {
        case MoodZoneShape::Global:
            return 1.0f;
        case MoodZoneShape::Box:
        {
            float sum = 0.0f;
            for (int axis = 0; axis < 3; ++axis)
            {
                const float* a = zone.Axes + axis * 3;
                const float local = std::fabs(d[0] * a[0] + d[1] * a[1] + d[2] * a[2]);
                const float past = (std::max)(local - zone.Extents[axis], 0.0f);
                sum += past * past;
            }
            outside = std::sqrt(sum);
            break;
        }
        case MoodZoneShape::Sphere:
            outside = (std::max)(std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) - zone.Extents[0], 0.0f);
            break;
        default:
            return 0.0f;
        }
        if (outside <= 0.0f)
            return 1.0f;
        if (zone.BlendDistance <= 0.0f || outside >= zone.BlendDistance)
            return 0.0f;
        return 1.0f - outside / zone.BlendDistance;
    }

    // A position no zone counts at, not even a Global one: a view that ignores zones looks from here.
    inline constexpr float NoMoodZonesPosition[3] = { std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f };

    // How much a zone's mood counts at position, 0 to 1.
    inline float MoodZoneWeight(const SceneMoodZone& zone, const float* position)
    {
        if (zone.Layer == MoodLayer::Zone && std::isnan(position[0]))
            return 0.0f;
        const float weight = (std::min)((std::max)(zone.Weight, 0.0f), 1.0f);
        return weight > 0.0f ? weight * MoodZoneInfluence(zone, position) : 0.0f;
    }

    // The order of the stack: by layer, then priority. Sort stably; equal ones keep their order.
    inline bool MoodZoneBefore(const SceneMoodZone& a, const SceneMoodZone& b)
    {
        return a.Layer != b.Layer ? a.Layer < b.Layer : a.Priority < b.Priority;
    }

    inline void SortMoodZones(std::vector<SceneMoodZone>& zones)
    {
        std::stable_sort(zones.begin(), zones.end(), MoodZoneBefore);
    }
}
