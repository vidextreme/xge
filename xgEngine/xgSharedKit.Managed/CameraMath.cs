// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgCamera.h: world <-> screen, picking rays and frustum corners.
// Screen pixels have a top-left origin with y down; viewport points are (0, 0) bottom-left.
// Pure C#; the XG_WorldToScreen / XG_ScreenPointToRay exports are kept for the verify suite.

namespace xg.math
{
    // Pixels plus the depth-buffer range (24 bytes, matches C++ Viewport)
    [StructLayout(LayoutKind.Sequential)]
    public struct Viewport
    {
        public float x;
        public float y;
        public float width;
        public float height;
        public float minDepth;
        public float maxDepth;

        public Viewport(float x, float y, float width, float height, float minDepth = 0f, float maxDepth = 1f)
        {
            this.x = x;
            this.y = y;
            this.width = width;
            this.height = height;
            this.minDepth = minDepth;
            this.maxDepth = maxDepth;
        }

        public readonly float AspectRatio => height != 0f ? width / height : 0f;

        public override readonly string ToString() => $"Viewport({x}, {y}, {width}x{height}, depth {minDepth}..{maxDepth})";
    }

    // Clip-space depth convention of a projection (how near and far map to NDC z)
    public struct DepthConvention
    {
        public DepthRange range;
        public bool reversedZ;

        public DepthConvention(DepthRange range, bool reversedZ = false)
        {
            this.range = range;
            this.reversedZ = reversedZ;
        }

        public static DepthConvention Default => new(DepthRange.ZeroToOne, false);
        public static DepthConvention ReversedZ => new(DepthRange.ZeroToOne, true);

        public readonly float NearNdc => reversedZ ? 1f : (range == DepthRange.ZeroToOne ? 0f : -1f);

        // A depth strictly between near and far (finite even for infinite projections)
        public readonly float MidNdc => range == DepthRange.ZeroToOne ? 0.5f : 0f;

        public readonly float FarNdc => reversedZ ? (range == DepthRange.ZeroToOne ? 0f : -1f) : 1f;

        public readonly float NdcToDepth01(float z) => range == DepthRange.ZeroToOne ? z : z * 0.5f + 0.5f;
        public readonly float Depth01ToNdc(float d) => range == DepthRange.ZeroToOne ? d : d * 2f - 1f;
    }

    public static class CameraMath
    {
        // World point to screen pixels; z is the depth-buffer value in [minDepth, maxDepth].
        // False when the point is behind the camera (clip w <= 0).
        public static bool WorldToScreen(Vector3 world, Matrix4x4 viewProj, Viewport vp, out Vector3 screen)
            => WorldToScreen(world, viewProj, vp, DepthConvention.Default, out screen);

        public static bool WorldToScreen(Vector3 world, Matrix4x4 viewProj, Viewport vp, DepthConvention depth, out Vector3 screen)
        {
            Vector4 clip = new Vector4(world, 1f).Transform(viewProj);
            if (clip.w <= 1e-12f)
            {
                screen = default;
                return false;
            }
            float invW = 1f / clip.w;
            float nx = clip.x * invW, ny = clip.y * invW, nz = clip.z * invW;
            screen = new Vector3(
                vp.x + (nx * 0.5f + 0.5f) * vp.width,
                vp.y + (0.5f - ny * 0.5f) * vp.height,
                vp.minDepth + depth.NdcToDepth01(nz) * (vp.maxDepth - vp.minDepth));
            return true;
        }

        // Inverse of WorldToScreen: screen pixels plus depth-buffer value to world
        public static Vector3 ScreenToWorld(Vector3 screen, Matrix4x4 invViewProj, Viewport vp)
            => ScreenToWorld(screen, invViewProj, vp, DepthConvention.Default);

        public static Vector3 ScreenToWorld(Vector3 screen, Matrix4x4 invViewProj, Viewport vp, DepthConvention depth)
        {
            float nx = (screen.x - vp.x) / vp.width * 2f - 1f;
            float ny = 1f - (screen.y - vp.y) / vp.height * 2f;
            float d01 = vp.maxDepth != vp.minDepth ? (screen.z - vp.minDepth) / (vp.maxDepth - vp.minDepth) : 0f;
            return invViewProj.TransformCoord(new Vector3(nx, ny, depth.Depth01ToNdc(d01)));
        }

        // Ray from the near plane through a screen pixel (perspective, orthographic, reversed-Z and infinite)
        public static Ray ScreenPointToRay(Vector2 screen, Matrix4x4 invViewProj, Viewport vp)
            => ScreenPointToRay(screen, invViewProj, vp, DepthConvention.Default);

        public static Ray ScreenPointToRay(Vector2 screen, Matrix4x4 invViewProj, Viewport vp, DepthConvention depth)
        {
            float nx = (screen.x - vp.x) / vp.width * 2f - 1f;
            float ny = 1f - (screen.y - vp.y) / vp.height * 2f;
            Vector3 nearPoint = invViewProj.TransformCoord(new Vector3(nx, ny, depth.NearNdc));
            Vector3 midPoint = invViewProj.TransformCoord(new Vector3(nx, ny, depth.MidNdc));
            return new Ray(nearPoint, midPoint - nearPoint);
        }

        // Normalized viewport point ((0, 0) bottom-left, (1, 1) top-right, z = NDC depth) to world
        public static Vector3 ViewportToWorld(Vector3 viewport, Matrix4x4 invViewProj)
            => invViewProj.TransformCoord(new Vector3(viewport.x * 2f - 1f, viewport.y * 2f - 1f, viewport.z));

        // World to normalized viewport point (z = NDC depth); false behind the camera
        public static bool WorldToViewport(Vector3 world, Matrix4x4 viewProj, out Vector3 viewport)
        {
            Vector4 clip = new Vector4(world, 1f).Transform(viewProj);
            if (clip.w <= 1e-12f)
            {
                viewport = default;
                return false;
            }
            float invW = 1f / clip.w;
            viewport = new Vector3(clip.x * invW * 0.5f + 0.5f, clip.y * invW * 0.5f + 0.5f, clip.z * invW);
            return true;
        }

        public static Ray ViewportPointToRay(Vector2 viewport, Matrix4x4 invViewProj)
            => ViewportPointToRay(viewport, invViewProj, DepthConvention.Default);

        public static Ray ViewportPointToRay(Vector2 viewport, Matrix4x4 invViewProj, DepthConvention depth)
        {
            Vector3 nearPoint = ViewportToWorld(new Vector3(viewport.x, viewport.y, depth.NearNdc), invViewProj);
            Vector3 midPoint = ViewportToWorld(new Vector3(viewport.x, viewport.y, depth.MidNdc), invViewProj);
            return new Ray(nearPoint, midPoint - nearPoint);
        }

        // World-space corners: 0-3 near (bottom-left, bottom-right, top-left, top-right), 4-7 far, same order.
        // Far corners of an infinite projection are not finite; use FrustumCornersAtDistance instead.
        public static void FrustumCorners(Matrix4x4 invViewProj, Span<Vector3> corners)
            => FrustumCorners(invViewProj, corners, DepthConvention.Default);

        public static void FrustumCorners(Matrix4x4 invViewProj, Span<Vector3> corners, DepthConvention depth)
        {
            if (corners.Length < 8)
                throw new ArgumentException("FrustumCorners needs 8 elements", nameof(corners));
            float nz = depth.NearNdc, fz = depth.FarNdc;
            for (int i = 0; i < 2; ++i)
            {
                float z = i == 0 ? nz : fz;
                corners[i * 4 + 0] = invViewProj.TransformCoord(new Vector3(-1f, -1f, z));
                corners[i * 4 + 1] = invViewProj.TransformCoord(new Vector3(1f, -1f, z));
                corners[i * 4 + 2] = invViewProj.TransformCoord(new Vector3(-1f, 1f, z));
                corners[i * 4 + 3] = invViewProj.TransformCoord(new Vector3(1f, 1f, z));
            }
        }

        // Corners of a view slice between two distances along the camera forward axis (cascade splits)
        public static void FrustumCornersAtDistance(Matrix4x4 invViewProj, Vector3 cameraPosition, Vector3 cameraForward,
            float nearDistance, float farDistance, Span<Vector3> corners)
            => FrustumCornersAtDistance(invViewProj, cameraPosition, cameraForward, nearDistance, farDistance, corners, DepthConvention.Default);

        public static void FrustumCornersAtDistance(Matrix4x4 invViewProj, Vector3 cameraPosition, Vector3 cameraForward,
            float nearDistance, float farDistance, Span<Vector3> corners, DepthConvention depth)
        {
            if (corners.Length < 8)
                throw new ArgumentException("FrustumCornersAtDistance needs 8 elements", nameof(corners));
            Vector3 fwd = cameraForward.Normalized();
            for (int c = 0; c < 4; ++c)
            {
                float nx = (c & 1) != 0 ? 1f : -1f;
                float ny = (c & 2) != 0 ? 1f : -1f;
                Vector3 a = invViewProj.TransformCoord(new Vector3(nx, ny, depth.NearNdc));
                Vector3 b = invViewProj.TransformCoord(new Vector3(nx, ny, depth.MidNdc));
                Vector3 dir = b - a;
                float along = Vector3.Dot(dir, fwd);
                float aDist = Vector3.Dot(a - cameraPosition, fwd);
                if (MathF.Abs(along) < 1e-12f)
                {
                    corners[c] = a;
                    corners[c + 4] = a;
                    continue;
                }
                corners[c] = a + dir * ((nearDistance - aDist) / along);
                corners[c + 4] = a + dir * ((farDistance - aDist) / along);
            }
        }

        // Vertical field of view (radians) from a horizontal one and an aspect ratio (width / height)
        public static float VerticalFov(float horizontalFov, float aspect) => 2f * MathF.Atan(MathF.Tan(horizontalFov * 0.5f) / aspect);
        public static float HorizontalFov(float verticalFov, float aspect) => 2f * MathF.Atan(MathF.Tan(verticalFov * 0.5f) * aspect);

        // World-space size of one screen pixel at a view distance (perspective, vertical fov in radians)
        public static float PixelSizeAtDistance(float distance, float verticalFov, float viewportHeight)
            => 2f * distance * MathF.Tan(verticalFov * 0.5f) / viewportHeight;
    }
}
