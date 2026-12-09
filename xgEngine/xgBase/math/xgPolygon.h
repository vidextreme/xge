// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgPolygon.h - 2D polygon utilities
// Polygons are arrays of Vec2 vertices, implicitly closed. Counter-clockwise (with y up) has
// positive signed area.

#include "xgMathCommon.h"
#include "xgVec2.h"

namespace xg
{
    // Shoelace formula; positive for counter-clockwise winding
    inline float PolygonSignedArea(const Vec2* points, int count) noexcept
    {
        float twice = 0.0f;
        for (int i = 0; i < count; ++i)
        {
            const Vec2& a = points[i];
            const Vec2& b = points[(i + 1) % count];
            twice += a.x * b.y - b.x * a.y;
        }
        return twice * 0.5f;
    }

    inline float PolygonArea(const Vec2* points, int count) noexcept
    {
        return Abs(PolygonSignedArea(points, count));
    }

    inline bool PolygonIsCounterClockwise(const Vec2* points, int count) noexcept
    {
        return PolygonSignedArea(points, count) > 0.0f;
    }

    // Area centroid (vertex average for degenerate polygons)
    inline Vec2 PolygonCentroid(const Vec2* points, int count) noexcept
    {
        if (count <= 0)
            return Vec2::Zero();
        float twice = 0.0f;
        Vec2 c = Vec2::Zero();
        for (int i = 0; i < count; ++i)
        {
            const Vec2& a = points[i];
            const Vec2& b = points[(i + 1) % count];
            float cross = a.x * b.y - b.x * a.y;
            twice += cross;
            c += (a + b) * cross;
        }
        if (Abs(twice) < 1e-12f)
        {
            Vec2 avg = Vec2::Zero();
            for (int i = 0; i < count; ++i)
                avg += points[i];
            return avg / static_cast<float>(count);
        }
        return c / (3.0f * twice);
    }

    // True when every turn has the same direction (collinear vertices allowed)
    inline bool PolygonIsConvex(const Vec2* points, int count) noexcept
    {
        if (count < 3)
            return false;
        int sign = 0;
        for (int i = 0; i < count; ++i)
        {
            const Vec2& a = points[i];
            const Vec2& b = points[(i + 1) % count];
            const Vec2& c = points[(i + 2) % count];
            float cross = (b - a).Cross(c - b);
            if (Abs(cross) < 1e-12f)
                continue;
            int s = cross > 0.0f ? 1 : -1;
            if (sign == 0)
                sign = s;
            else if (s != sign)
                return false;
        }
        return sign != 0;
    }

    inline void PolygonReverse(Vec2* points, int count) noexcept
    {
        for (int i = 0, j = count - 1; i < j; ++i, --j)
        {
            Vec2 t = points[i];
            points[i] = points[j];
            points[j] = t;
        }
    }

    namespace detail
    {
        constexpr bool HullLess(const Vec2& a, const Vec2& b) noexcept
        {
            return a.x < b.x || (a.x == b.x && a.y < b.y);
        }

        inline void HullSiftDown(Vec2* p, int start, int end) noexcept
        {
            int root = start;
            while (2 * root + 1 <= end)
            {
                int child = 2 * root + 1;
                if (child + 1 <= end && HullLess(p[child], p[child + 1]))
                    ++child;
                if (!HullLess(p[root], p[child]))
                    return;
                Vec2 t = p[root];
                p[root] = p[child];
                p[child] = t;
                root = child;
            }
        }

        // Heap sort by (x, y); deterministic, no allocation
        inline void HullSort(Vec2* p, int count) noexcept
        {
            for (int start = count / 2 - 1; start >= 0; --start)
                HullSiftDown(p, start, count - 1);
            for (int end = count - 1; end > 0; --end)
            {
                Vec2 t = p[0];
                p[0] = p[end];
                p[end] = t;
                HullSiftDown(p, 0, end - 1);
            }
        }
    }

    // Convex hull (Andrew's monotone chain), counter-clockwise without collinear points.
    // Sorts points in place; outHull needs room for count + 1 points. Returns the hull size.
    inline int ConvexHull2D(Vec2* points, int count, Vec2* outHull) noexcept
    {
        if (count <= 0)
            return 0;
        detail::HullSort(points, count);
        if (count < 3)
        {
            for (int i = 0; i < count; ++i)
                outHull[i] = points[i];
            return (count == 2 && points[0] == points[1]) ? 1 : count;
        }
        int k = 0;
        for (int i = 0; i < count; ++i)
        {
            while (k >= 2 && (outHull[k - 1] - outHull[k - 2]).Cross(points[i] - outHull[k - 2]) <= 0.0f)
                --k;
            outHull[k++] = points[i];
        }
        for (int i = count - 2, lower = k + 1; i >= 0; --i)
        {
            while (k >= lower && (outHull[k - 1] - outHull[k - 2]).Cross(points[i] - outHull[k - 2]) <= 0.0f)
                --k;
            outHull[k++] = points[i];
        }
        return k - 1;
    }
} // namespace xg
