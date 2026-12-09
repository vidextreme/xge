// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgCamera.h - Screen <-> world math for cameras
// Screen coordinates are pixels with the origin at the viewport's top-left corner and y down.
// Viewport coordinates are normalized [0, 1] with the origin at the bottom-left and y up.
// Matrices use the row-vector convention (v * M) like the rest of the library.

#include "xgMathCommon.h"
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgVec4.h"
#include "xgMat4x4.h"
#include "xgBounds.h"
#include "xgRay.h"

namespace xg
{
    //============================================================
    // Viewport (pixels; depth range of the depth buffer)
    //============================================================
    struct Viewport
    {
        float x = 0.0f;
        float y = 0.0f;
        float width = 1.0f;
        float height = 1.0f;
        float minDepth = 0.0f;
        float maxDepth = 1.0f;

        constexpr Viewport() noexcept = default;
        constexpr Viewport(float x_, float y_, float width_, float height_, float minDepth_ = 0.0f, float maxDepth_ = 1.0f) noexcept
            : x(x_), y(y_), width(width_), height(height_), minDepth(minDepth_), maxDepth(maxDepth_) {}

        constexpr float AspectRatio() const noexcept { return height != 0.0f ? width / height : 0.0f; }
    };

    static_assert(std::is_trivially_copyable_v<Viewport> && sizeof(Viewport) == 24, "Viewport layout");

    // Clip-space depth convention of a projection (how near and far map to NDC z)
    struct DepthConvention
    {
        Frustum::DepthRange range = Frustum::DepthRange::ZeroToOne;
        bool reversedZ = false;

        constexpr float NearNdc() const noexcept
        {
            if (reversedZ)
                return 1.0f;
            return range == Frustum::DepthRange::ZeroToOne ? 0.0f : -1.0f;
        }

        // A depth strictly between near and far (finite even for infinite projections)
        constexpr float MidNdc() const noexcept
        {
            return range == Frustum::DepthRange::ZeroToOne ? 0.5f : 0.0f;
        }

        constexpr float FarNdc() const noexcept
        {
            if (reversedZ)
                return range == Frustum::DepthRange::ZeroToOne ? 0.0f : -1.0f;
            return 1.0f;
        }

        constexpr float NdcToDepth01(float z) const noexcept
        {
            return range == Frustum::DepthRange::ZeroToOne ? z : z * 0.5f + 0.5f;
        }

        constexpr float Depth01ToNdc(float d) const noexcept
        {
            return range == Frustum::DepthRange::ZeroToOne ? d : d * 2.0f - 1.0f;
        }
    };

    namespace detail
    {
        inline Vec3 Unproject(const Vec3& ndc, const Mat4x4& invViewProj) noexcept
        {
            return invViewProj.TransformCoord(ndc);
        }
    }

    //============================================================
    // World <-> screen
    //============================================================

    // Projects a world point to screen pixels; z is the depth-buffer value in [minDepth, maxDepth].
    // Returns false when the point is behind the camera (clip w <= 0).
    inline bool WorldToScreen(const Vec3& world, const Mat4x4& viewProj, const Viewport& vp, Vec3& outScreen,
        DepthConvention depth = {}) noexcept
    {
        Vec4 clip = viewProj.Transform(Vec4(world.x, world.y, world.z, 1.0f));
        if (clip.w <= 1e-12f)
        {
            outScreen = Vec3::Zero();
            return false;
        }
        float invW = 1.0f / clip.w;
        float nx = clip.x * invW, ny = clip.y * invW, nz = clip.z * invW;
        outScreen = Vec3(
            vp.x + (nx * 0.5f + 0.5f) * vp.width,
            vp.y + (0.5f - ny * 0.5f) * vp.height,
            vp.minDepth + depth.NdcToDepth01(nz) * (vp.maxDepth - vp.minDepth));
        return true;
    }

    // Inverse of WorldToScreen: screen pixels plus depth-buffer value to world
    inline Vec3 ScreenToWorld(const Vec3& screen, const Mat4x4& invViewProj, const Viewport& vp, DepthConvention depth = {}) noexcept
    {
        float nx = (screen.x - vp.x) / vp.width * 2.0f - 1.0f;
        float ny = 1.0f - (screen.y - vp.y) / vp.height * 2.0f;
        float d01 = (vp.maxDepth != vp.minDepth) ? (screen.z - vp.minDepth) / (vp.maxDepth - vp.minDepth) : 0.0f;
        return detail::Unproject(Vec3(nx, ny, depth.Depth01ToNdc(d01)), invViewProj);
    }

    // Ray from the near plane through a screen pixel (works for perspective, orthographic, reversed-Z and infinite)
    inline Ray ScreenPointToRay(const Vec2& screen, const Mat4x4& invViewProj, const Viewport& vp, DepthConvention depth = {}) noexcept
    {
        float nx = (screen.x - vp.x) / vp.width * 2.0f - 1.0f;
        float ny = 1.0f - (screen.y - vp.y) / vp.height * 2.0f;
        Vec3 nearPoint = detail::Unproject(Vec3(nx, ny, depth.NearNdc()), invViewProj);
        Vec3 midPoint = detail::Unproject(Vec3(nx, ny, depth.MidNdc()), invViewProj);
        return Ray(nearPoint, midPoint - nearPoint);
    }

    // Normalized viewport point ((0, 0) bottom-left, (1, 1) top-right, z = NDC depth) to world
    inline Vec3 ViewportToWorld(const Vec3& viewport, const Mat4x4& invViewProj) noexcept
    {
        return detail::Unproject(Vec3(viewport.x * 2.0f - 1.0f, viewport.y * 2.0f - 1.0f, viewport.z), invViewProj);
    }

    // World to normalized viewport point (z = NDC depth); returns false behind the camera
    inline bool WorldToViewport(const Vec3& world, const Mat4x4& viewProj, Vec3& outViewport) noexcept
    {
        Vec4 clip = viewProj.Transform(Vec4(world.x, world.y, world.z, 1.0f));
        if (clip.w <= 1e-12f)
        {
            outViewport = Vec3::Zero();
            return false;
        }
        float invW = 1.0f / clip.w;
        outViewport = Vec3(clip.x * invW * 0.5f + 0.5f, clip.y * invW * 0.5f + 0.5f, clip.z * invW);
        return true;
    }

    inline Ray ViewportPointToRay(const Vec2& viewport, const Mat4x4& invViewProj, DepthConvention depth = {}) noexcept
    {
        Vec3 nearPoint = ViewportToWorld(Vec3(viewport.x, viewport.y, depth.NearNdc()), invViewProj);
        Vec3 midPoint = ViewportToWorld(Vec3(viewport.x, viewport.y, depth.MidNdc()), invViewProj);
        return Ray(nearPoint, midPoint - nearPoint);
    }

    //============================================================
    // Frustum corners
    //============================================================

    // World-space corners: 0-3 near (bottom-left, bottom-right, top-left, top-right), 4-7 far, same order.
    // Far corners of an infinite projection are not finite; use FrustumCornersAtDistance instead.
    inline void FrustumCorners(const Mat4x4& invViewProj, Vec3 out[8], DepthConvention depth = {}) noexcept
    {
        const float zs[2] = { depth.NearNdc(), depth.FarNdc() };
        for (int i = 0; i < 2; ++i)
        {
            out[i * 4 + 0] = detail::Unproject(Vec3(-1.0f, -1.0f, zs[i]), invViewProj);
            out[i * 4 + 1] = detail::Unproject(Vec3(1.0f, -1.0f, zs[i]), invViewProj);
            out[i * 4 + 2] = detail::Unproject(Vec3(-1.0f, 1.0f, zs[i]), invViewProj);
            out[i * 4 + 3] = detail::Unproject(Vec3(1.0f, 1.0f, zs[i]), invViewProj);
        }
    }

    // Corners of a view slice between two view distances (cascade splits), ordered like FrustumCorners.
    // The rays through the four NDC corners are cut at the given distance along the camera forward axis.
    inline void FrustumCornersAtDistance(const Mat4x4& invViewProj, const Vec3& cameraPosition, const Vec3& cameraForward,
        float nearDistance, float farDistance, Vec3 out[8], DepthConvention depth = {}) noexcept
    {
        const Vec2 ndc[4] = { Vec2(-1.0f, -1.0f), Vec2(1.0f, -1.0f), Vec2(-1.0f, 1.0f), Vec2(1.0f, 1.0f) };
        Vec3 fwd = cameraForward.Normalized();
        for (int c = 0; c < 4; ++c)
        {
            Vec3 a = detail::Unproject(Vec3(ndc[c].x, ndc[c].y, depth.NearNdc()), invViewProj);
            Vec3 b = detail::Unproject(Vec3(ndc[c].x, ndc[c].y, depth.MidNdc()), invViewProj);
            Vec3 dir = b - a;
            float along = dir.Dot(fwd);
            float aDist = (a - cameraPosition).Dot(fwd);
            if (Abs(along) < 1e-12f)
            {
                out[c] = a;
                out[c + 4] = a;
                continue;
            }
            out[c] = a + dir * ((nearDistance - aDist) / along);
            out[c + 4] = a + dir * ((farDistance - aDist) / along);
        }
    }

    //============================================================
    // Projection helpers
    //============================================================

    // Vertical field of view (radians) from a horizontal one and an aspect ratio (width / height)
    inline float VerticalFov(float horizontalFov, float aspect) noexcept
    {
        return 2.0f * atanf(tanf(horizontalFov * 0.5f) / aspect);
    }

    inline float HorizontalFov(float verticalFov, float aspect) noexcept
    {
        return 2.0f * atanf(tanf(verticalFov * 0.5f) * aspect);
    }

    // World-space size of one screen pixel at a view distance (perspective, vertical fov in radians)
    inline float PixelSizeAtDistance(float distance, float verticalFov, float viewportHeight) noexcept
    {
        return 2.0f * distance * tanf(verticalFov * 0.5f) / viewportHeight;
    }
} // namespace xg
