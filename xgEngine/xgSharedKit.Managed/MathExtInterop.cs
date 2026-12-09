// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Bindings for xgBase/math/xgMathExtInterop.h (xgScriptNative). Noise, Poisson disk,
// point fitting, hulls and batch operations run natively; the rest are the native
// reference implementations the verify suite compares the C# math against.

namespace xg.math
{
    internal static unsafe partial class NativeMathExt
    {
        private const string DLL = "xgScriptNative";

        // Quaternion
        [LibraryImport(DLL, EntryPoint = "XG_Quat_FromEulerOrder"), SuppressGCTransition]
        public static partial void QuatFromEulerOrder(in Vector3 euler, int order, out Quaternion result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_ToEulerOrder"), SuppressGCTransition]
        public static partial void QuatToEulerOrder(in Quaternion q, int order, out Vector3 result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_LookRotation"), SuppressGCTransition]
        public static partial void QuatLookRotation(in Vector3 forward, in Vector3 up, out Quaternion result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_FromToRotation"), SuppressGCTransition]
        public static partial void QuatFromToRotation(in Vector3 from, in Vector3 to, out Quaternion result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Squad"), SuppressGCTransition]
        public static partial void QuatSquad(in Quaternion q1, in Quaternion a, in Quaternion b, in Quaternion q2, float t, out Quaternion result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_SquadIntermediate"), SuppressGCTransition]
        public static partial void QuatSquadIntermediate(in Quaternion prev, in Quaternion q, in Quaternion next, out Quaternion result);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_SwingTwist"), SuppressGCTransition]
        public static partial void QuatSwingTwist(in Quaternion q, in Vector3 axis, out Quaternion swing, out Quaternion twist);

        // Matrix
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Perspective"), SuppressGCTransition]
        public static partial void Perspective(int kind, float fovY, float aspect, float nearZ, float farZ, out Matrix4x4 result);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_OrthographicOffCenter"), SuppressGCTransition]
        public static partial void OrthographicOffCenter([MarshalAs(UnmanagedType.U1)] bool leftHanded,
            float left, float right, float bottom, float top, float nearZ, float farZ, out Matrix4x4 result);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_LookAt"), SuppressGCTransition]
        public static partial void LookAt([MarshalAs(UnmanagedType.U1)] bool leftHanded, in Vector3 eye, in Vector3 at, in Vector3 up, out Matrix4x4 result);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_TRS"), SuppressGCTransition]
        public static partial void TRS(in Vector3 translation, in Quaternion rotation, in Vector3 scale, out Matrix4x4 result);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_InverseOut"), SuppressGCTransition]
        public static partial void Inverse(in Matrix4x4 m, out Matrix4x4 result);

        // Camera
        [LibraryImport(DLL, EntryPoint = "XG_WorldToScreen"), SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool WorldToScreen(in Vector3 world, in Matrix4x4 viewProj, in Viewport viewport,
            int depthRange, [MarshalAs(UnmanagedType.U1)] bool reversedZ, out Vector3 screen);

        [LibraryImport(DLL, EntryPoint = "XG_ScreenToWorld"), SuppressGCTransition]
        public static partial void ScreenToWorld(in Vector3 screen, in Matrix4x4 invViewProj, in Viewport viewport,
            int depthRange, [MarshalAs(UnmanagedType.U1)] bool reversedZ, out Vector3 world);

        [LibraryImport(DLL, EntryPoint = "XG_ScreenPointToRay"), SuppressGCTransition]
        public static partial void ScreenPointToRay(in Vector2 screen, in Matrix4x4 invViewProj, in Viewport viewport,
            int depthRange, [MarshalAs(UnmanagedType.U1)] bool reversedZ, out Ray ray);

        [LibraryImport(DLL, EntryPoint = "XG_FrustumCorners"), SuppressGCTransition]
        public static partial void FrustumCorners(in Matrix4x4 invViewProj, int depthRange, [MarshalAs(UnmanagedType.U1)] bool reversedZ, Vector3* corners8);

        // Noise
        [LibraryImport(DLL, EntryPoint = "XG_Noise2D"), SuppressGCTransition]
        public static partial float Noise2D(int type, float x, float y, uint seed);

        [LibraryImport(DLL, EntryPoint = "XG_Noise3D"), SuppressGCTransition]
        public static partial float Noise3D(int type, float x, float y, float z, uint seed);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseFbm2D"), SuppressGCTransition]
        public static partial float Fbm2D(int type, float x, float y, uint seed, in FractalSettings settings);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseFbm3D"), SuppressGCTransition]
        public static partial float Fbm3D(int type, float x, float y, float z, uint seed, in FractalSettings settings);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseRidged2D"), SuppressGCTransition]
        public static partial float Ridged2D(int type, float x, float y, uint seed, in FractalSettings settings);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseRidged3D"), SuppressGCTransition]
        public static partial float Ridged3D(int type, float x, float y, float z, uint seed, in FractalSettings settings);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseDomainWarp2D"), SuppressGCTransition]
        public static partial void DomainWarp2D(int type, in Vector2 p, uint seed, float amplitude, in FractalSettings settings, out Vector2 result);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseDomainWarp3D"), SuppressGCTransition]
        public static partial void DomainWarp3D(int type, in Vector3 p, uint seed, float amplitude, in FractalSettings settings, out Vector3 result);

        [LibraryImport(DLL, EntryPoint = "XG_NoiseFillFbm")]
        public static partial void FillFbm(int type, uint seed, in FractalSettings settings, float originX, float originY, float step, int width, int height, float* output);

        // Curves
        [LibraryImport(DLL, EntryPoint = "XG_CurveEvaluate"), SuppressGCTransition]
        public static partial float CurveEvaluate(CurveKey* keys, int count, float time, int preWrap, int postWrap);

        [LibraryImport(DLL, EntryPoint = "XG_CurveSmoothTangents"), SuppressGCTransition]
        public static partial void CurveSmoothTangents(CurveKey* keys, int count);

        // Packing
        [LibraryImport(DLL, EntryPoint = "XG_FloatToHalf"), SuppressGCTransition]
        public static partial ushort FloatToHalf(float value);

        [LibraryImport(DLL, EntryPoint = "XG_HalfToFloat"), SuppressGCTransition]
        public static partial float HalfToFloat(ushort half);

        [LibraryImport(DLL, EntryPoint = "XG_PackR11G11B10F"), SuppressGCTransition]
        public static partial uint PackR11G11B10F(in Vector3 rgb);

        [LibraryImport(DLL, EntryPoint = "XG_UnpackR11G11B10F"), SuppressGCTransition]
        public static partial void UnpackR11G11B10F(uint packed, out Vector3 rgb);

        [LibraryImport(DLL, EntryPoint = "XG_PackRGBE"), SuppressGCTransition]
        public static partial uint PackRGBE(in Vector3 rgb);

        [LibraryImport(DLL, EntryPoint = "XG_UnpackRGBE"), SuppressGCTransition]
        public static partial void UnpackRGBE(uint packed, out Vector3 rgb);

        [LibraryImport(DLL, EntryPoint = "XG_PackOct32"), SuppressGCTransition]
        public static partial uint PackOct32(in Vector3 n);

        [LibraryImport(DLL, EntryPoint = "XG_UnpackOct32"), SuppressGCTransition]
        public static partial void UnpackOct32(uint packed, out Vector3 n);

        [LibraryImport(DLL, EntryPoint = "XG_PackQuatSmallest3"), SuppressGCTransition]
        public static partial uint PackQuatSmallest3(in Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_UnpackQuatSmallest3"), SuppressGCTransition]
        public static partial void UnpackQuatSmallest3(uint packed, out Quaternion q);

        // Random
        [LibraryImport(DLL, EntryPoint = "XG_PoissonDisk2D")]
        public static partial int PoissonDisk2D(ref Pcg32 rng, float width, float height, float minDistance, Vector2* points, int maxCount, int attempts);

        // Geometry
        [LibraryImport(DLL, EntryPoint = "XG_OBBFromPoints")]
        public static partial void OBBFromPoints(Vector3* points, int count, out OBB result);

        [LibraryImport(DLL, EntryPoint = "XG_SphereFromPoints")]
        public static partial void SphereFromPoints(Vector3* points, int count, out Sphere result);

        [LibraryImport(DLL, EntryPoint = "XG_AABBFromPoints")]
        public static partial void AABBFromPoints(Vector3* points, int count, out AABB result);

        [LibraryImport(DLL, EntryPoint = "XG_ConvexHull2D")]
        public static partial int ConvexHull2D(Vector2* points, int count, Vector2* hull);

        [LibraryImport(DLL, EntryPoint = "XG_DistanceSqSegmentAABB"), SuppressGCTransition]
        public static partial float DistanceSqSegmentAABB(in Vector3 a, in Vector3 b, in AABB box, out float t);

        [LibraryImport(DLL, EntryPoint = "XG_IntersectsCapsuleAABB"), SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IntersectsCapsuleAABB(in Capsule capsule, in AABB box);

        [LibraryImport(DLL, EntryPoint = "XG_IntersectPlanes3"), SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IntersectPlanes3(in Plane a, in Plane b, in Plane c, out Vector3 point);

        // Batch
        [LibraryImport(DLL, EntryPoint = "XG_TransformPoints")]
        public static partial void TransformPoints(in Matrix4x4 m, Vector3* input, Vector3* output, int count);

        [LibraryImport(DLL, EntryPoint = "XG_TransformDirections")]
        public static partial void TransformDirections(in Matrix4x4 m, Vector3* input, Vector3* output, int count);

        [LibraryImport(DLL, EntryPoint = "XG_FrustumCullAABBs")]
        public static partial int FrustumCullAABBs(in Frustum frustum, AABB* boxes, int count, byte* visible);

        // Dual quaternion
        [LibraryImport(DLL, EntryPoint = "XG_DualQuat_Blend")]
        public static partial void DualQuatBlend(DualQuaternion* transforms, float* weights, int count, out DualQuaternion result);
    }
}
