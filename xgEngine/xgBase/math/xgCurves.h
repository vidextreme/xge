// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgCurves.h - Parametric curves and keyed float curves
// Bezier, Hermite, Catmull-Rom (uniform and centripetal) and uniform cubic B-spline segments
// work on any type with +, - and * float (float, Vec2, Vec3, Vec4, Color).
// ArcLengthTable reparameterizes a curve by distance. CurveKey/EvaluateCurve is a keyed
// Hermite curve (animation curves for tweens, VFX and camera rails).
// The C# mirrors in CurvesInterop.cs use the same formulas.

#include <cstdint>
#include "xgMathCommon.h"
#include "xgVec3.h"

// XG_ENUM lives in xgBase.h; keep the math headers free of that dependency
#ifndef XG_ENUM
#define XG_ENUM(...)
#endif

namespace xg
{
    //============================================================
    // Segments
    //============================================================
    template<typename T>
    constexpr T BezierQuadratic(const T& p0, const T& p1, const T& p2, float t) noexcept
    {
        float u = 1.0f - t;
        return p0 * (u * u) + p1 * (2.0f * u * t) + p2 * (t * t);
    }

    template<typename T>
    constexpr T BezierQuadraticTangent(const T& p0, const T& p1, const T& p2, float t) noexcept
    {
        return (p1 - p0) * (2.0f * (1.0f - t)) + (p2 - p1) * (2.0f * t);
    }

    template<typename T>
    constexpr T BezierCubic(const T& p0, const T& p1, const T& p2, const T& p3, float t) noexcept
    {
        float u = 1.0f - t;
        return p0 * (u * u * u) + p1 * (3.0f * u * u * t) + p2 * (3.0f * u * t * t) + p3 * (t * t * t);
    }

    // First derivative (not normalized)
    template<typename T>
    constexpr T BezierCubicTangent(const T& p0, const T& p1, const T& p2, const T& p3, float t) noexcept
    {
        float u = 1.0f - t;
        return (p1 - p0) * (3.0f * u * u) + (p2 - p1) * (6.0f * u * t) + (p3 - p2) * (3.0f * t * t);
    }

    // Splits a cubic Bezier at t into two cubics (de Casteljau)
    template<typename T>
    constexpr void BezierCubicSplit(const T p[4], float t, T left[4], T right[4]) noexcept
    {
        T p01 = p[0] + (p[1] - p[0]) * t;
        T p12 = p[1] + (p[2] - p[1]) * t;
        T p23 = p[2] + (p[3] - p[2]) * t;
        T p012 = p01 + (p12 - p01) * t;
        T p123 = p12 + (p23 - p12) * t;
        T mid = p012 + (p123 - p012) * t;
        left[0] = p[0]; left[1] = p01; left[2] = p012; left[3] = mid;
        right[0] = mid; right[1] = p123; right[2] = p23; right[3] = p[3];
    }

    // Cubic Hermite from p0 (tangent m0) to p1 (tangent m1)
    template<typename T>
    constexpr T Hermite(const T& p0, const T& m0, const T& p1, const T& m1, float t) noexcept
    {
        float t2 = t * t, t3 = t2 * t;
        return p0 * (2.0f * t3 - 3.0f * t2 + 1.0f) + m0 * (t3 - 2.0f * t2 + t) + p1 * (-2.0f * t3 + 3.0f * t2) + m1 * (t3 - t2);
    }

    template<typename T>
    constexpr T HermiteTangent(const T& p0, const T& m0, const T& p1, const T& m1, float t) noexcept
    {
        float t2 = t * t;
        return p0 * (6.0f * t2 - 6.0f * t) + m0 * (3.0f * t2 - 4.0f * t + 1.0f) + p1 * (-6.0f * t2 + 6.0f * t) + m1 * (3.0f * t2 - 2.0f * t);
    }

    // Uniform Catmull-Rom segment between p1 and p2
    template<typename T>
    constexpr T CatmullRom(const T& p0, const T& p1, const T& p2, const T& p3, float t) noexcept
    {
        float t2 = t * t, t3 = t2 * t;
        return (p1 * 2.0f + (p2 - p0) * t + (p0 * 2.0f - p1 * 5.0f + p2 * 4.0f - p3) * t2 + (p1 * 3.0f - p0 - p2 * 3.0f + p3) * t3) * 0.5f;
    }

    template<typename T>
    constexpr T CatmullRomTangent(const T& p0, const T& p1, const T& p2, const T& p3, float t) noexcept
    {
        float t2 = t * t;
        return ((p2 - p0) + (p0 * 2.0f - p1 * 5.0f + p2 * 4.0f - p3) * (2.0f * t) + (p1 * 3.0f - p0 - p2 * 3.0f + p3) * (3.0f * t2)) * 0.5f;
    }

    // Non-uniform Catmull-Rom (alpha 0 = uniform, 0.5 = centripetal, 1 = chordal); no cusps or
    // self-intersections within a segment for alpha 0.5. T needs LengthSq() (Vec2, Vec3, Vec4).
    template<typename T>
    inline T CatmullRomCentripetal(const T& p0, const T& p1, const T& p2, const T& p3, float t, float alpha = 0.5f) noexcept
    {
        float d01 = powf((p1 - p0).LengthSq(), alpha * 0.5f);
        float d12 = powf((p2 - p1).LengthSq(), alpha * 0.5f);
        float d23 = powf((p3 - p2).LengthSq(), alpha * 0.5f);
        if (d12 < 1e-6f)
            return p1 + (p2 - p1) * t;
        if (d01 < 1e-6f) d01 = d12;
        if (d23 < 1e-6f) d23 = d12;
        T m1 = ((p1 - p0) / d01 - (p2 - p0) / (d01 + d12)) * d12 + (p2 - p1);
        T m2 = ((p3 - p2) / d23 - (p3 - p1) / (d12 + d23)) * d12 + (p2 - p1);
        return Hermite(p1, m1, p2, m2, t);
    }

    // Uniform cubic B-spline segment (C2, does not pass through the control points)
    template<typename T>
    constexpr T BSpline(const T& p0, const T& p1, const T& p2, const T& p3, float t) noexcept
    {
        float t2 = t * t, t3 = t2 * t;
        float b0 = (1.0f - 3.0f * t + 3.0f * t2 - t3) / 6.0f;
        float b1 = (4.0f - 6.0f * t2 + 3.0f * t3) / 6.0f;
        float b2 = (1.0f + 3.0f * t + 3.0f * t2 - 3.0f * t3) / 6.0f;
        float b3 = t3 / 6.0f;
        return p0 * b0 + p1 * b1 + p2 * b2 + p3 * b3;
    }

    // Evaluates a Catmull-Rom spline through points[0..count) at u in [0, 1] (endpoints duplicated)
    template<typename T>
    constexpr T CatmullRomSpline(const T* points, int count, float u) noexcept
    {
        if (count <= 0)
            return T();
        if (count == 1)
            return points[0];
        float f = Clamp(u, 0.0f, 1.0f) * static_cast<float>(count - 1);
        int i = Min(static_cast<int>(f), count - 2);
        float t = f - static_cast<float>(i);
        const T& p0 = points[Max(i - 1, 0)];
        const T& p3 = points[Min(i + 2, count - 1)];
        return CatmullRom(p0, points[i], points[i + 1], p3, t);
    }

    //============================================================
    // ArcLengthTable - constant-speed parameterization
    //============================================================
    template<int Samples = 64>
    struct ArcLengthTable
    {
        static_assert(Samples >= 2, "ArcLengthTable needs at least 2 samples");

        float lengths[Samples + 1] = {};
        float totalLength = 0.0f;

        // curve(t) returns the Vec3 position for t in [0, 1]
        template<typename Curve>
        void Build(Curve&& curve) noexcept
        {
            Vec3 prev = curve(0.0f);
            lengths[0] = 0.0f;
            for (int i = 1; i <= Samples; ++i)
            {
                Vec3 p = curve(static_cast<float>(i) / static_cast<float>(Samples));
                lengths[i] = lengths[i - 1] + (p - prev).Length();
                prev = p;
            }
            totalLength = lengths[Samples];
        }

        // Curve parameter t that is the given distance along the curve (clamped)
        float DistanceToT(float distance) const noexcept
        {
            if (totalLength <= 0.0f || distance <= 0.0f)
                return 0.0f;
            if (distance >= totalLength)
                return 1.0f;
            int lo = 0, hi = Samples;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (lengths[mid] < distance)
                    lo = mid;
                else
                    hi = mid;
            }
            float seg = lengths[hi] - lengths[lo];
            float f = seg > 0.0f ? (distance - lengths[lo]) / seg : 0.0f;
            return (static_cast<float>(lo) + f) / static_cast<float>(Samples);
        }

        // t for a normalized distance in [0, 1]
        float NormalizedToT(float s) const noexcept { return DistanceToT(s * totalLength); }
    };

    //============================================================
    // Keyed float curve
    //============================================================

    // What the curve does before the first and after the last key
    XG_ENUM(inherit = byte)
    enum class CurveWrapMode : uint8_t
    {
        Clamp,    // hold the end value
        Loop,     // repeat the key range
        PingPong, // repeat, mirrored every other cycle
        Linear,   // extrapolate along the end tangent
    };

    // One key; tangents are slopes (value per unit time)
    struct CurveKey
    {
        float time = 0.0f;
        float value = 0.0f;
        float inTangent = 0.0f;
        float outTangent = 0.0f;

        constexpr CurveKey() noexcept = default;
        constexpr CurveKey(float time_, float value_, float inTangent_ = 0.0f, float outTangent_ = 0.0f) noexcept
            : time(time_), value(value_), inTangent(inTangent_), outTangent(outTangent_) {}
    };

    static_assert(std::is_trivially_copyable_v<CurveKey> && sizeof(CurveKey) == 16, "CurveKey layout");

    namespace detail
    {
        inline float WrapCurveTime(float time, float start, float end, CurveWrapMode mode) noexcept
        {
            float length = end - start;
            if (length <= 0.0f)
                return start;
            switch (mode)
            {
            case CurveWrapMode::Loop:     return start + Repeat(time - start, length);
            case CurveWrapMode::PingPong: return start + PingPong(time - start, length);
            default:                      return Clamp(time, start, end);
            }
        }
    }

    // Evaluates keys (sorted by time) at time
    inline float EvaluateCurve(const CurveKey* keys, int count, float time,
        CurveWrapMode preWrap = CurveWrapMode::Clamp, CurveWrapMode postWrap = CurveWrapMode::Clamp) noexcept
    {
        if (count <= 0)
            return 0.0f;
        if (count == 1)
            return keys[0].value;

        const CurveKey& first = keys[0];
        const CurveKey& last = keys[count - 1];
        if (time < first.time)
        {
            if (preWrap == CurveWrapMode::Linear)
                return first.value + first.inTangent * (time - first.time);
            time = detail::WrapCurveTime(time, first.time, last.time, preWrap);
        }
        else if (time > last.time)
        {
            if (postWrap == CurveWrapMode::Linear)
                return last.value + last.outTangent * (time - last.time);
            time = detail::WrapCurveTime(time, first.time, last.time, postWrap);
        }

        int lo = 0, hi = count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (keys[mid].time <= time)
                lo = mid;
            else
                hi = mid;
        }
        const CurveKey& a = keys[lo];
        const CurveKey& b = keys[hi];
        float dt = b.time - a.time;
        if (dt <= 0.0f)
            return b.value;
        float t = (time - a.time) / dt;
        return Hermite(a.value, a.outTangent * dt, b.value, b.inTangent * dt, t);
    }

    // Sets every key's tangents to the smooth (Catmull-Rom style) slope through its neighbours;
    // the end keys get the slope to their single neighbour
    inline void SmoothCurveTangents(CurveKey* keys, int count) noexcept
    {
        for (int i = 0; i < count; ++i)
        {
            int a = Max(i - 1, 0);
            int b = Min(i + 1, count - 1);
            float dt = keys[b].time - keys[a].time;
            float slope = dt > 0.0f ? (keys[b].value - keys[a].value) / dt : 0.0f;
            keys[i].inTangent = slope;
            keys[i].outTangent = slope;
        }
    }

    // Straight-line tangents (piecewise linear curve)
    inline void LinearCurveTangents(CurveKey* keys, int count) noexcept
    {
        for (int i = 0; i < count; ++i)
        {
            if (i > 0)
            {
                float dt = keys[i].time - keys[i - 1].time;
                keys[i].inTangent = dt > 0.0f ? (keys[i].value - keys[i - 1].value) / dt : 0.0f;
            }
            if (i + 1 < count)
            {
                float dt = keys[i + 1].time - keys[i].time;
                keys[i].outTangent = dt > 0.0f ? (keys[i + 1].value - keys[i].value) / dt : 0.0f;
            }
        }
        if (count > 1)
        {
            keys[0].inTangent = keys[0].outTangent;
            keys[count - 1].outTangent = keys[count - 1].inTangent;
        }
    }
} // namespace xg
