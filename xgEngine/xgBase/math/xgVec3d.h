// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgVec3d.h - Double-precision 3D vector for large worlds
// Keep absolute positions in Vec3d and do rendering/physics in float relative to a nearby origin
// (floating origin): ToRelative turns an absolute position into a float offset, FromRelative back.
// 24 bytes, mirrored by Vector3d in C#.

#include "xgMathCommon.h"
#include "xgVec3.h"

namespace xg
{
    struct Vec3d
    {
        double x = 0.0;
        double y = 0.0;
        double z = 0.0;

        constexpr Vec3d() noexcept = default;
        constexpr Vec3d(double x_, double y_, double z_) noexcept : x(x_), y(y_), z(z_) {}
        constexpr explicit Vec3d(double v) noexcept : x(v), y(v), z(v) {}
        constexpr explicit Vec3d(const Vec3& v) noexcept : x(v.x), y(v.y), z(v.z) {}

        constexpr double& operator[](size_t i) noexcept { return (&x)[i]; }
        constexpr const double& operator[](size_t i) const noexcept { return (&x)[i]; }

        constexpr bool operator==(const Vec3d& o) const noexcept { return x == o.x && y == o.y && z == o.z; }
        constexpr bool operator!=(const Vec3d& o) const noexcept { return !(*this == o); }

        constexpr Vec3d operator+(const Vec3d& o) const noexcept { return Vec3d(x + o.x, y + o.y, z + o.z); }
        constexpr Vec3d operator-(const Vec3d& o) const noexcept { return Vec3d(x - o.x, y - o.y, z - o.z); }
        constexpr Vec3d operator*(const Vec3d& o) const noexcept { return Vec3d(x * o.x, y * o.y, z * o.z); }
        constexpr Vec3d operator*(double s) const noexcept { return Vec3d(x * s, y * s, z * s); }
        constexpr Vec3d operator/(double s) const noexcept { return Vec3d(x / s, y / s, z / s); }
        constexpr Vec3d operator-() const noexcept { return Vec3d(-x, -y, -z); }
        constexpr Vec3d& operator+=(const Vec3d& o) noexcept { x += o.x; y += o.y; z += o.z; return *this; }
        constexpr Vec3d& operator-=(const Vec3d& o) noexcept { x -= o.x; y -= o.y; z -= o.z; return *this; }
        constexpr Vec3d& operator*=(double s) noexcept { x *= s; y *= s; z *= s; return *this; }

        // Mixed precision: adding a float offset to an absolute position
        constexpr Vec3d operator+(const Vec3& o) const noexcept { return Vec3d(x + o.x, y + o.y, z + o.z); }
        constexpr Vec3d operator-(const Vec3& o) const noexcept { return Vec3d(x - o.x, y - o.y, z - o.z); }

        constexpr double Dot(const Vec3d& o) const noexcept { return x * o.x + y * o.y + z * o.z; }
        constexpr Vec3d Cross(const Vec3d& o) const noexcept { return Vec3d(y * o.z - z * o.y, z * o.x - x * o.z, x * o.y - y * o.x); }
        constexpr double LengthSq() const noexcept { return x * x + y * y + z * z; }
        double Length() const noexcept { return sqrt(LengthSq()); }
        constexpr double DistanceSq(const Vec3d& o) const noexcept { return (*this - o).LengthSq(); }
        double Distance(const Vec3d& o) const noexcept { return sqrt(DistanceSq(o)); }

        Vec3d Normalized() const noexcept
        {
            double len = Length();
            return len > 1e-15 ? *this / len : Vec3d();
        }

        static constexpr Vec3d Lerp(const Vec3d& a, const Vec3d& b, double t) noexcept { return a + (b - a) * t; }
        static constexpr Vec3d Min(const Vec3d& a, const Vec3d& b) noexcept { return Vec3d(a.x < b.x ? a.x : b.x, a.y < b.y ? a.y : b.y, a.z < b.z ? a.z : b.z); }
        static constexpr Vec3d Max(const Vec3d& a, const Vec3d& b) noexcept { return Vec3d(a.x > b.x ? a.x : b.x, a.y > b.y ? a.y : b.y, a.z > b.z ? a.z : b.z); }

        // Narrowing conversion (loses precision far from the origin)
        constexpr Vec3 ToVec3() const noexcept { return Vec3(static_cast<float>(x), static_cast<float>(y), static_cast<float>(z)); }
        static constexpr Vec3d FromVec3(const Vec3& v) noexcept { return Vec3d(v.x, v.y, v.z); }

        // Float offset of this absolute position from origin (precise while the two are close)
        constexpr Vec3 ToRelative(const Vec3d& origin) const noexcept { return (*this - origin).ToVec3(); }
        static constexpr Vec3d FromRelative(const Vec3d& origin, const Vec3& offset) noexcept { return origin + offset; }

        // Snaps the origin to a grid of cellSize (rebasing in steps keeps origin shifts rare)
        static Vec3d SnapOrigin(const Vec3d& position, double cellSize) noexcept
        {
            return Vec3d(floor(position.x / cellSize + 0.5) * cellSize, floor(position.y / cellSize + 0.5) * cellSize, floor(position.z / cellSize + 0.5) * cellSize);
        }

        static constexpr Vec3d Zero() noexcept { return Vec3d(0.0, 0.0, 0.0); }
        static constexpr Vec3d One() noexcept { return Vec3d(1.0, 1.0, 1.0); }
    };

    static_assert(std::is_trivially_copyable_v<Vec3d> && sizeof(Vec3d) == 24, "Vec3d layout");

    constexpr Vec3d operator*(double s, const Vec3d& v) noexcept { return v * s; }
} // namespace xg
