// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgMathExtInterop.h - C ABI exports for the extended math library (implemented in xgScriptNative)
// Consumed by xgSharedKit.Managed (NativeMathExt in MathExtInterop.cs) via LibraryImport.
// Heavy or table-free-but-long operations (noise, fitting, hulls, Poisson disk, batches) are called
// by managed code; the rest are reference implementations the managed ports are checked against.
// Arguments are passed by pointer; results go through out pointers; bool is 1 byte.

#include <cstdint>
#include "xgBase.h"
#include "xgMath.h"

namespace xg
{
    // Projection kinds for XG_Mat4x4_Perspective (keep in sync with ProjectionKind in Matrix4x4Interop.cs)
    enum class ProjectionKind : int32_t
    {
        PerspectiveLH = 0, PerspectiveRH, ReversedZLH, ReversedZRH,
        InfiniteLH, InfiniteRH, InfiniteReversedZLH, InfiniteReversedZRH,
    };

    // Quaternion
    XG_MODULE_EXPORT void XG_Quat_FromEulerOrder(const Vec3* euler, int32_t order, Quat* out);
    XG_MODULE_EXPORT void XG_Quat_ToEulerOrder(const Quat* q, int32_t order, Vec3* out);
    XG_MODULE_EXPORT void XG_Quat_LookRotation(const Vec3* forward, const Vec3* up, Quat* out);
    XG_MODULE_EXPORT void XG_Quat_FromToRotation(const Vec3* from, const Vec3* to, Quat* out);
    XG_MODULE_EXPORT void XG_Quat_Squad(const Quat* q1, const Quat* a, const Quat* b, const Quat* q2, float t, Quat* out);
    XG_MODULE_EXPORT void XG_Quat_SquadIntermediate(const Quat* prev, const Quat* q, const Quat* next, Quat* out);
    XG_MODULE_EXPORT void XG_Quat_SwingTwist(const Quat* q, const Vec3* axis, Quat* outSwing, Quat* outTwist);

    // Matrices
    XG_MODULE_EXPORT void XG_Mat4x4_Perspective(int32_t kind, float fovY, float aspect, float nearZ, float farZ, Mat4x4* out);
    XG_MODULE_EXPORT void XG_Mat4x4_OrthographicOffCenter(bool leftHanded, float left, float right, float bottom, float top, float nearZ, float farZ, Mat4x4* out);
    XG_MODULE_EXPORT void XG_Mat4x4_LookAt(bool leftHanded, const Vec3* eye, const Vec3* at, const Vec3* up, Mat4x4* out);
    XG_MODULE_EXPORT void XG_Mat4x4_TRS(const Vec3* translation, const Quat* rotation, const Vec3* scale, Mat4x4* out);
    XG_MODULE_EXPORT void XG_Mat4x4_InverseOut(const Mat4x4* m, Mat4x4* out);

    // Camera (depthRange: 0 = ZeroToOne, 1 = MinusOneToOne)
    XG_MODULE_EXPORT bool XG_WorldToScreen(const Vec3* world, const Mat4x4* viewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Vec3* outScreen);
    XG_MODULE_EXPORT void XG_ScreenToWorld(const Vec3* screen, const Mat4x4* invViewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Vec3* outWorld);
    XG_MODULE_EXPORT void XG_ScreenPointToRay(const Vec2* screen, const Mat4x4* invViewProj, const Viewport* viewport, int32_t depthRange, bool reversedZ, Ray* outRay);
    XG_MODULE_EXPORT void XG_FrustumCorners(const Mat4x4* invViewProj, int32_t depthRange, bool reversedZ, Vec3* outCorners8);

    // Noise
    XG_MODULE_EXPORT float XG_Noise2D(int32_t type, float x, float y, uint32_t seed);
    XG_MODULE_EXPORT float XG_Noise3D(int32_t type, float x, float y, float z, uint32_t seed);
    XG_MODULE_EXPORT float XG_NoiseFbm2D(int32_t type, float x, float y, uint32_t seed, const FractalSettings* settings);
    XG_MODULE_EXPORT float XG_NoiseFbm3D(int32_t type, float x, float y, float z, uint32_t seed, const FractalSettings* settings);
    XG_MODULE_EXPORT float XG_NoiseRidged2D(int32_t type, float x, float y, uint32_t seed, const FractalSettings* settings);
    XG_MODULE_EXPORT float XG_NoiseRidged3D(int32_t type, float x, float y, float z, uint32_t seed, const FractalSettings* settings);
    XG_MODULE_EXPORT void  XG_NoiseDomainWarp2D(int32_t type, const Vec2* p, uint32_t seed, float amplitude, const FractalSettings* settings, Vec2* out);
    XG_MODULE_EXPORT void  XG_NoiseDomainWarp3D(int32_t type, const Vec3* p, uint32_t seed, float amplitude, const FractalSettings* settings, Vec3* out);
    XG_MODULE_EXPORT void  XG_NoiseFillFbm(int32_t type, uint32_t seed, const FractalSettings* settings, float originX, float originY, float step, int32_t width, int32_t height, float* out);

    // Curves
    XG_MODULE_EXPORT float XG_CurveEvaluate(const CurveKey* keys, int32_t count, float time, int32_t preWrap, int32_t postWrap);
    XG_MODULE_EXPORT void  XG_CurveSmoothTangents(CurveKey* keys, int32_t count);

    // Packing
    XG_MODULE_EXPORT uint16_t XG_FloatToHalf(float value);
    XG_MODULE_EXPORT float    XG_HalfToFloat(uint16_t half);
    XG_MODULE_EXPORT uint32_t XG_PackR11G11B10F(const Vec3* rgb);
    XG_MODULE_EXPORT void     XG_UnpackR11G11B10F(uint32_t packed, Vec3* out);
    XG_MODULE_EXPORT uint32_t XG_PackRGBE(const Vec3* rgb);
    XG_MODULE_EXPORT void     XG_UnpackRGBE(uint32_t packed, Vec3* out);
    XG_MODULE_EXPORT uint32_t XG_PackOct32(const Vec3* n);
    XG_MODULE_EXPORT void     XG_UnpackOct32(uint32_t packed, Vec3* out);
    XG_MODULE_EXPORT uint32_t XG_PackQuatSmallest3(const Quat* q);
    XG_MODULE_EXPORT void     XG_UnpackQuatSmallest3(uint32_t packed, Quat* out);

    // Random (rng state is advanced in place)
    XG_MODULE_EXPORT int32_t XG_PoissonDisk2D(Pcg32* rng, float width, float height, float minDistance, Vec2* out, int32_t maxCount, int32_t attempts);

    // Geometry and fitting
    XG_MODULE_EXPORT void    XG_OBBFromPoints(const Vec3* points, int32_t count, OBB* out);
    XG_MODULE_EXPORT void    XG_SphereFromPoints(const Vec3* points, int32_t count, Sphere* out);
    XG_MODULE_EXPORT void    XG_AABBFromPoints(const Vec3* points, int32_t count, AABB* out);
    XG_MODULE_EXPORT int32_t XG_ConvexHull2D(const Vec2* points, int32_t count, Vec2* outHull);
    XG_MODULE_EXPORT float   XG_DistanceSqSegmentAABB(const Vec3* a, const Vec3* b, const AABB* box, float* outT);
    XG_MODULE_EXPORT bool    XG_IntersectsCapsuleAABB(const Capsule* cap, const AABB* box);
    XG_MODULE_EXPORT bool    XG_IntersectPlanes3(const Plane* a, const Plane* b, const Plane* c, Vec3* outPoint);

    // Batch
    XG_MODULE_EXPORT void    XG_TransformPoints(const Mat4x4* m, const Vec3* in, Vec3* out, int32_t count);
    XG_MODULE_EXPORT void    XG_TransformDirections(const Mat4x4* m, const Vec3* in, Vec3* out, int32_t count);
    XG_MODULE_EXPORT int32_t XG_FrustumCullAABBs(const Frustum* frustum, const AABB* boxes, int32_t count, uint8_t* outVisible);

    // Dual quaternions
    XG_MODULE_EXPORT void XG_DualQuat_Blend(const DualQuat* transforms, const float* weights, int32_t count, DualQuat* out);
}
