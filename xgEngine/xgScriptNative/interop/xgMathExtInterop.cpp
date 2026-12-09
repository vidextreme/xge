// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include <vector>
#include "xgMathExtInterop.h"
#include "xgInteropUtil.h"

// All pointer arguments come from managed callers and may be only 4-byte aligned:
// read them with interop::Load and write results with interop::Store (see xgInteropUtil.h).

namespace xg
{
    using interop::Load;
    using interop::Store;

    namespace
    {
        DepthConvention ToDepth(int32_t depthRange, bool reversedZ)
        {
            DepthConvention d;
            d.range = depthRange == 1 ? Frustum::DepthRange::MinusOneToOne : Frustum::DepthRange::ZeroToOne;
            d.reversedZ = reversedZ;
            return d;
        }

        template<typename T>
        std::vector<T> LoadArray(const T* items, int32_t count)
        {
            std::vector<T> result(static_cast<size_t>(count > 0 ? count : 0));
            for (int32_t i = 0; i < count; ++i)
                result[static_cast<size_t>(i)] = Load(items + i);
            return result;
        }

        FractalSettings LoadSettings(const FractalSettings* settings)
        {
            return settings ? Load(settings) : FractalSettings();
        }
    }

    //============================================================
    // Quaternion
    //============================================================
    void XG_Quat_FromEulerOrder(const Vec3* euler, int32_t order, Quat* out)
    {
        Store(out, Quat::FromEuler(Load(euler), static_cast<EulerOrder>(order)));
    }

    void XG_Quat_ToEulerOrder(const Quat* q, int32_t order, Vec3* out)
    {
        Store(out, Load(q).ToEuler(static_cast<EulerOrder>(order)));
    }

    void XG_Quat_LookRotation(const Vec3* forward, const Vec3* up, Quat* out)
    {
        Store(out, Quat::LookRotation(Load(forward), Load(up)));
    }

    void XG_Quat_FromToRotation(const Vec3* from, const Vec3* to, Quat* out)
    {
        Store(out, Quat::FromToRotation(Load(from), Load(to)));
    }

    void XG_Quat_Squad(const Quat* q1, const Quat* a, const Quat* b, const Quat* q2, float t, Quat* out)
    {
        Store(out, Quat::Squad(Load(q1), Load(a), Load(b), Load(q2), t));
    }

    void XG_Quat_SquadIntermediate(const Quat* prev, const Quat* q, const Quat* next, Quat* out)
    {
        Store(out, Quat::SquadIntermediate(Load(prev), Load(q), Load(next)));
    }

    void XG_Quat_SwingTwist(const Quat* q, const Vec3* axis, Quat* outSwing, Quat* outTwist)
    {
        Quat swing, twist;
        Load(q).SwingTwist(Load(axis), swing, twist);
        Store(outSwing, swing);
        Store(outTwist, twist);
    }

    //============================================================
    // Matrices
    //============================================================
    void XG_Mat4x4_Perspective(int32_t kind, float fovY, float aspect, float nearZ, float farZ, Mat4x4* out)
    {
        Mat4x4 m;
        switch (static_cast<ProjectionKind>(kind))
        {
        case ProjectionKind::PerspectiveRH:        m = Mat4x4::PerspectiveFovRH(fovY, aspect, nearZ, farZ); break;
        case ProjectionKind::ReversedZLH:          m = Mat4x4::PerspectiveFovReversedZLH(fovY, aspect, nearZ, farZ); break;
        case ProjectionKind::ReversedZRH:          m = Mat4x4::PerspectiveFovReversedZRH(fovY, aspect, nearZ, farZ); break;
        case ProjectionKind::InfiniteLH:           m = Mat4x4::PerspectiveInfiniteLH(fovY, aspect, nearZ); break;
        case ProjectionKind::InfiniteRH:           m = Mat4x4::PerspectiveInfiniteRH(fovY, aspect, nearZ); break;
        case ProjectionKind::InfiniteReversedZLH:  m = Mat4x4::PerspectiveInfiniteReversedZLH(fovY, aspect, nearZ); break;
        case ProjectionKind::InfiniteReversedZRH:  m = Mat4x4::PerspectiveInfiniteReversedZRH(fovY, aspect, nearZ); break;
        default:                                   m = Mat4x4::PerspectiveFovLH(fovY, aspect, nearZ, farZ); break;
        }
        Store(out, m);
    }

    void XG_Mat4x4_OrthographicOffCenter(bool leftHanded, float left, float right, float bottom, float top, float nearZ, float farZ, Mat4x4* out)
    {
        Store(out, leftHanded ? Mat4x4::OrthographicOffCenterLH(left, right, bottom, top, nearZ, farZ)
                              : Mat4x4::OrthographicOffCenterRH(left, right, bottom, top, nearZ, farZ));
    }

    void XG_Mat4x4_LookAt(bool leftHanded, const Vec3* eye, const Vec3* at, const Vec3* up, Mat4x4* out)
    {
        Store(out, leftHanded ? Mat4x4::LookAtLH(Load(eye), Load(at), Load(up)) : Mat4x4::LookAtRH(Load(eye), Load(at), Load(up)));
    }

    void XG_Mat4x4_TRS(const Vec3* translation, const Quat* rotation, const Vec3* scale, Mat4x4* out)
    {
        Store(out, Mat4x4::TRS(Load(translation), Load(rotation), Load(scale)));
    }

    void XG_Mat4x4_InverseOut(const Mat4x4* m, Mat4x4* out)
    {
        Store(out, Load(m).Inverse());
    }

    //============================================================
    // Camera
    //============================================================
    bool XG_WorldToScreen(const Vec3* world, const Mat4x4* viewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Vec3* outScreen)
    {
        Vec3 screen;
        bool visible = WorldToScreen(Load(world), Load(viewProj), Load(viewport), screen, ToDepth(depthRange, reversedZ));
        Store(outScreen, screen);
        return visible;
    }

    void XG_ScreenToWorld(const Vec3* screen, const Mat4x4* invViewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Vec3* outWorld)
    {
        Store(outWorld, ScreenToWorld(Load(screen), Load(invViewProj), Load(viewport), ToDepth(depthRange, reversedZ)));
    }

    void XG_ScreenPointToRay(const Vec2* screen, const Mat4x4* invViewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Ray* outRay)
    {
        Store(outRay, ScreenPointToRay(Load(screen), Load(invViewProj), Load(viewport), ToDepth(depthRange, reversedZ)));
    }

    void XG_FrustumCorners(const Mat4x4* invViewProj, int32_t depthRange, bool reversedZ, Vec3* outCorners8)
    {
        Vec3 corners[8];
        FrustumCorners(Load(invViewProj), corners, ToDepth(depthRange, reversedZ));
        for (int i = 0; i < 8; ++i)
            Store(outCorners8 + i, corners[i]);
    }

    //============================================================
    // Noise
    //============================================================
    float XG_Noise2D(int32_t type, float x, float y, uint32_t seed)
    {
        return Noise(static_cast<NoiseType>(type), x, y, seed);
    }

    float XG_Noise3D(int32_t type, float x, float y, float z, uint32_t seed)
    {
        return Noise(static_cast<NoiseType>(type), x, y, z, seed);
    }

    float XG_NoiseFbm2D(int32_t type, float x, float y, uint32_t seed, const FractalSettings* settings)
    {
        return Fbm(static_cast<NoiseType>(type), x, y, seed, LoadSettings(settings));
    }

    float XG_NoiseFbm3D(int32_t type, float x, float y, float z, uint32_t seed, const FractalSettings* settings)
    {
        return Fbm(static_cast<NoiseType>(type), x, y, z, seed, LoadSettings(settings));
    }

    float XG_NoiseRidged2D(int32_t type, float x, float y, uint32_t seed, const FractalSettings* settings)
    {
        return Ridged(static_cast<NoiseType>(type), x, y, seed, LoadSettings(settings));
    }

    float XG_NoiseRidged3D(int32_t type, float x, float y, float z, uint32_t seed, const FractalSettings* settings)
    {
        return Ridged(static_cast<NoiseType>(type), x, y, z, seed, LoadSettings(settings));
    }

    void XG_NoiseDomainWarp2D(int32_t type, const Vec2* p, uint32_t seed, float amplitude, const FractalSettings* settings, Vec2* out)
    {
        Store(out, DomainWarp(static_cast<NoiseType>(type), Load(p), seed, amplitude, LoadSettings(settings)));
    }

    void XG_NoiseDomainWarp3D(int32_t type, const Vec3* p, uint32_t seed, float amplitude, const FractalSettings* settings, Vec3* out)
    {
        Store(out, DomainWarp(static_cast<NoiseType>(type), Load(p), seed, amplitude, LoadSettings(settings)));
    }

    void XG_NoiseFillFbm(int32_t type, uint32_t seed, const FractalSettings* settings, float originX, float originY, float step, int32_t width, int32_t height, float* out)
    {
        if (width <= 0 || height <= 0 || !out)
            return;
        FillFbm(static_cast<NoiseType>(type), seed, LoadSettings(settings), originX, originY, step, width, height, out);
    }

    //============================================================
    // Curves
    //============================================================
    float XG_CurveEvaluate(const CurveKey* keys, int32_t count, float time, int32_t preWrap, int32_t postWrap)
    {
        std::vector<CurveKey> k = LoadArray(keys, count);
        return EvaluateCurve(k.data(), count, time, static_cast<CurveWrapMode>(preWrap), static_cast<CurveWrapMode>(postWrap));
    }

    void XG_CurveSmoothTangents(CurveKey* keys, int32_t count)
    {
        std::vector<CurveKey> k = LoadArray(keys, count);
        SmoothCurveTangents(k.data(), count);
        for (int32_t i = 0; i < count; ++i)
            Store(keys + i, k[static_cast<size_t>(i)]);
    }

    //============================================================
    // Packing
    //============================================================
    uint16_t XG_FloatToHalf(float value) { return FloatToHalf(value); }
    float XG_HalfToFloat(uint16_t half) { return HalfToFloat(half); }
    uint32_t XG_PackR11G11B10F(const Vec3* rgb) { return PackR11G11B10F(Load(rgb)); }
    void XG_UnpackR11G11B10F(uint32_t packed, Vec3* out) { Store(out, UnpackR11G11B10F(packed)); }
    uint32_t XG_PackRGBE(const Vec3* rgb) { return PackRGBE(Load(rgb)); }
    void XG_UnpackRGBE(uint32_t packed, Vec3* out) { Store(out, UnpackRGBE(packed)); }
    uint32_t XG_PackOct32(const Vec3* n) { return PackOct32(Load(n)); }
    void XG_UnpackOct32(uint32_t packed, Vec3* out) { Store(out, UnpackOct32(packed)); }
    uint32_t XG_PackQuatSmallest3(const Quat* q) { return PackQuatSmallest3(Load(q)); }
    void XG_UnpackQuatSmallest3(uint32_t packed, Quat* out) { Store(out, UnpackQuatSmallest3(packed)); }

    //============================================================
    // Random
    //============================================================
    int32_t XG_PoissonDisk2D(Pcg32* rng, float width, float height, float minDistance, Vec2* out, int32_t maxCount, int32_t attempts)
    {
        int scratchCount = PoissonDiskScratchSize(width, height, minDistance, maxCount);
        if (scratchCount <= 0 || !out || !rng)
            return 0;
        std::vector<int32_t> scratch(static_cast<size_t>(scratchCount));
        std::vector<Vec2> points(static_cast<size_t>(maxCount));
        Pcg32 state = Load(rng);
        int count = PoissonDisk2D(state, width, height, minDistance, points.data(), maxCount, scratch.data(), scratchCount, attempts);
        Store(rng, state);
        for (int i = 0; i < count; ++i)
            Store(out + i, points[static_cast<size_t>(i)]);
        return count;
    }

    //============================================================
    // Geometry and fitting
    //============================================================
    void XG_OBBFromPoints(const Vec3* points, int32_t count, OBB* out)
    {
        std::vector<Vec3> p = LoadArray(points, count);
        Store(out, OBBFromPoints(p.data(), count));
    }

    void XG_SphereFromPoints(const Vec3* points, int32_t count, Sphere* out)
    {
        std::vector<Vec3> p = LoadArray(points, count);
        Store(out, SphereFromPoints(p.data(), count));
    }

    void XG_AABBFromPoints(const Vec3* points, int32_t count, AABB* out)
    {
        std::vector<Vec3> p = LoadArray(points, count);
        Store(out, count > 0 ? AABB::FromPoints(p.data(), p.size()) : AABB());
    }

    int32_t XG_ConvexHull2D(const Vec2* points, int32_t count, Vec2* outHull)
    {
        if (count <= 0 || !outHull)
            return 0;
        std::vector<Vec2> p = LoadArray(points, count);
        std::vector<Vec2> hull(static_cast<size_t>(count) + 1u);
        int n = ConvexHull2D(p.data(), count, hull.data());
        for (int i = 0; i < n; ++i)
            Store(outHull + i, hull[static_cast<size_t>(i)]);
        return n;
    }

    float XG_DistanceSqSegmentAABB(const Vec3* a, const Vec3* b, const AABB* box, float* outT)
    {
        float t = 0.0f;
        float d = DistanceSqSegmentAABB(Load(a), Load(b), Load(box), &t);
        interop::StoreIf(outT, t);
        return d;
    }

    bool XG_IntersectsCapsuleAABB(const Capsule* cap, const AABB* box)
    {
        return Intersects(Load(cap), Load(box));
    }

    bool XG_IntersectPlanes3(const Plane* a, const Plane* b, const Plane* c, Vec3* outPoint)
    {
        Vec3 p;
        bool ok = IntersectPlanes(Load(a), Load(b), Load(c), p);
        Store(outPoint, p);
        return ok;
    }

    //============================================================
    // Batch
    //============================================================
    void XG_TransformPoints(const Mat4x4* m, const Vec3* in, Vec3* out, int32_t count)
    {
        Mat4x4 mat = Load(m);
        for (int32_t i = 0; i < count; ++i)
            Store(out + i, mat.TransformPoint(Load(in + i)));
    }

    void XG_TransformDirections(const Mat4x4* m, const Vec3* in, Vec3* out, int32_t count)
    {
        Mat4x4 mat = Load(m);
        for (int32_t i = 0; i < count; ++i)
            Store(out + i, mat.TransformDirection(Load(in + i)));
    }

    int32_t XG_FrustumCullAABBs(const Frustum* frustum, const AABB* boxes, int32_t count, uint8_t* outVisible)
    {
        Frustum f = Load(frustum);
        int32_t visible = 0;
        for (int32_t i = 0; i < count; ++i)
        {
            bool inside = f.Contains(Load(boxes + i)) != Frustum::ContainmentType::Disjoint;
            outVisible[i] = inside ? 1 : 0;
            visible += inside ? 1 : 0;
        }
        return visible;
    }

    //============================================================
    // Dual quaternions
    //============================================================
    void XG_DualQuat_Blend(const DualQuat* transforms, const float* weights, int32_t count, DualQuat* out)
    {
        std::vector<DualQuat> t = LoadArray(transforms, count);
        std::vector<float> w = LoadArray(weights, count);
        Store(out, DualQuat::Blend(t.data(), w.data(), count));
    }
}
