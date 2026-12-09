// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgVec4Int.h - Integer and unsigned vectors (Vec4Int, Vec2UInt, Vec3UInt, Vec4UInt)
// Grid/voxel coordinates, GPU dispatch sizes, packed indices. Mirrored in C# (Vector4Int, ...).

#include <cstdint>
#include "xgMathCommon.h"
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgVec4.h"
#include "xgVec2Int.h"
#include "xgVec3Int.h"

namespace xg
{
    //============================================================
    // Vec4Int
    //============================================================
    struct Vec4Int
    {
        int32_t x = 0;
        int32_t y = 0;
        int32_t z = 0;
        int32_t w = 0;

        constexpr Vec4Int() noexcept = default;
        constexpr Vec4Int(int32_t x_, int32_t y_, int32_t z_, int32_t w_) noexcept : x(x_), y(y_), z(z_), w(w_) {}
        constexpr explicit Vec4Int(int32_t v) noexcept : x(v), y(v), z(v), w(v) {}

        constexpr int32_t& operator[](size_t i) noexcept { return (&x)[i]; }
        constexpr const int32_t& operator[](size_t i) const noexcept { return (&x)[i]; }

        constexpr bool operator==(const Vec4Int& o) const noexcept { return x == o.x && y == o.y && z == o.z && w == o.w; }
        constexpr bool operator!=(const Vec4Int& o) const noexcept { return !(*this == o); }

        constexpr Vec4Int operator+(const Vec4Int& o) const noexcept { return Vec4Int(x + o.x, y + o.y, z + o.z, w + o.w); }
        constexpr Vec4Int operator-(const Vec4Int& o) const noexcept { return Vec4Int(x - o.x, y - o.y, z - o.z, w - o.w); }
        constexpr Vec4Int operator*(const Vec4Int& o) const noexcept { return Vec4Int(x * o.x, y * o.y, z * o.z, w * o.w); }
        constexpr Vec4Int operator*(int32_t s) const noexcept { return Vec4Int(x * s, y * s, z * s, w * s); }
        constexpr Vec4Int operator/(int32_t s) const noexcept { return Vec4Int(x / s, y / s, z / s, w / s); }
        constexpr Vec4Int operator-() const noexcept { return Vec4Int(-x, -y, -z, -w); }
        constexpr Vec4Int& operator+=(const Vec4Int& o) noexcept { x += o.x; y += o.y; z += o.z; w += o.w; return *this; }
        constexpr Vec4Int& operator-=(const Vec4Int& o) noexcept { x -= o.x; y -= o.y; z -= o.z; w -= o.w; return *this; }

        constexpr int32_t LengthSq() const noexcept { return x * x + y * y + z * z + w * w; }
        constexpr Vec4 ToVec4() const noexcept { return Vec4(static_cast<float>(x), static_cast<float>(y), static_cast<float>(z), static_cast<float>(w)); }
        constexpr Vec3Int XYZ() const noexcept { return Vec3Int(x, y, z); }

        constexpr Vec4Int FloorDiv(int32_t d) const noexcept { return Vec4Int(xg::FloorDiv(x, d), xg::FloorDiv(y, d), xg::FloorDiv(z, d), xg::FloorDiv(w, d)); }
        constexpr Vec4Int FloorMod(int32_t d) const noexcept { return Vec4Int(xg::FloorMod(x, d), xg::FloorMod(y, d), xg::FloorMod(z, d), xg::FloorMod(w, d)); }

        constexpr uint32_t Hash() const noexcept
        {
            return static_cast<uint32_t>(x) * 73856093u ^ static_cast<uint32_t>(y) * 19349663u ^
                   static_cast<uint32_t>(z) * 83492791u ^ static_cast<uint32_t>(w) * 2654435761u;
        }

        static constexpr Vec4Int Min(const Vec4Int& a, const Vec4Int& b) noexcept { return Vec4Int(xg::Min(a.x, b.x), xg::Min(a.y, b.y), xg::Min(a.z, b.z), xg::Min(a.w, b.w)); }
        static constexpr Vec4Int Max(const Vec4Int& a, const Vec4Int& b) noexcept { return Vec4Int(xg::Max(a.x, b.x), xg::Max(a.y, b.y), xg::Max(a.z, b.z), xg::Max(a.w, b.w)); }
        static constexpr Vec4Int Abs(const Vec4Int& v) noexcept { return Vec4Int(xg::Abs(v.x), xg::Abs(v.y), xg::Abs(v.z), xg::Abs(v.w)); }
        static constexpr Vec4Int Clamp(const Vec4Int& v, const Vec4Int& lo, const Vec4Int& hi) noexcept
        {
            return Vec4Int(xg::Clamp(v.x, lo.x, hi.x), xg::Clamp(v.y, lo.y, hi.y), xg::Clamp(v.z, lo.z, hi.z), xg::Clamp(v.w, lo.w, hi.w));
        }

        static Vec4Int FloorToInt(const Vec4& v) noexcept
        {
            return Vec4Int(static_cast<int32_t>(floorf(v.x)), static_cast<int32_t>(floorf(v.y)), static_cast<int32_t>(floorf(v.z)), static_cast<int32_t>(floorf(v.w)));
        }

        static Vec4Int RoundToInt(const Vec4& v) noexcept
        {
            return Vec4Int(static_cast<int32_t>(roundf(v.x)), static_cast<int32_t>(roundf(v.y)), static_cast<int32_t>(roundf(v.z)), static_cast<int32_t>(roundf(v.w)));
        }

        static constexpr Vec4Int Zero() noexcept { return Vec4Int(0, 0, 0, 0); }
        static constexpr Vec4Int One() noexcept { return Vec4Int(1, 1, 1, 1); }
    };

    static_assert(std::is_trivially_copyable_v<Vec4Int> && sizeof(Vec4Int) == 16, "Vec4Int layout");

    //============================================================
    // Unsigned vectors (wrap-around arithmetic like uint32_t)
    //============================================================
    struct Vec2UInt
    {
        uint32_t x = 0u;
        uint32_t y = 0u;

        constexpr Vec2UInt() noexcept = default;
        constexpr Vec2UInt(uint32_t x_, uint32_t y_) noexcept : x(x_), y(y_) {}
        constexpr explicit Vec2UInt(uint32_t v) noexcept : x(v), y(v) {}

        constexpr uint32_t& operator[](size_t i) noexcept { return (&x)[i]; }
        constexpr const uint32_t& operator[](size_t i) const noexcept { return (&x)[i]; }
        constexpr bool operator==(const Vec2UInt& o) const noexcept { return x == o.x && y == o.y; }
        constexpr bool operator!=(const Vec2UInt& o) const noexcept { return !(*this == o); }
        constexpr Vec2UInt operator+(const Vec2UInt& o) const noexcept { return Vec2UInt(x + o.x, y + o.y); }
        constexpr Vec2UInt operator-(const Vec2UInt& o) const noexcept { return Vec2UInt(x - o.x, y - o.y); }
        constexpr Vec2UInt operator*(const Vec2UInt& o) const noexcept { return Vec2UInt(x * o.x, y * o.y); }
        constexpr Vec2UInt operator*(uint32_t s) const noexcept { return Vec2UInt(x * s, y * s); }
        constexpr Vec2UInt operator/(uint32_t s) const noexcept { return Vec2UInt(x / s, y / s); }

        constexpr uint64_t Product() const noexcept { return static_cast<uint64_t>(x) * y; }
        constexpr Vec2 ToVec2() const noexcept { return Vec2(static_cast<float>(x), static_cast<float>(y)); }

        // Number of groups of size group needed to cover the count (compute dispatch)
        static constexpr Vec2UInt DivideRoundUp(const Vec2UInt& count, const Vec2UInt& group) noexcept
        {
            return Vec2UInt((count.x + group.x - 1u) / group.x, (count.y + group.y - 1u) / group.y);
        }

        static constexpr Vec2UInt Min(const Vec2UInt& a, const Vec2UInt& b) noexcept { return Vec2UInt(xg::Min(a.x, b.x), xg::Min(a.y, b.y)); }
        static constexpr Vec2UInt Max(const Vec2UInt& a, const Vec2UInt& b) noexcept { return Vec2UInt(xg::Max(a.x, b.x), xg::Max(a.y, b.y)); }
        static constexpr Vec2UInt Zero() noexcept { return Vec2UInt(0u, 0u); }
        static constexpr Vec2UInt One() noexcept { return Vec2UInt(1u, 1u); }
    };

    struct Vec3UInt
    {
        uint32_t x = 0u;
        uint32_t y = 0u;
        uint32_t z = 0u;

        constexpr Vec3UInt() noexcept = default;
        constexpr Vec3UInt(uint32_t x_, uint32_t y_, uint32_t z_) noexcept : x(x_), y(y_), z(z_) {}
        constexpr explicit Vec3UInt(uint32_t v) noexcept : x(v), y(v), z(v) {}

        constexpr uint32_t& operator[](size_t i) noexcept { return (&x)[i]; }
        constexpr const uint32_t& operator[](size_t i) const noexcept { return (&x)[i]; }
        constexpr bool operator==(const Vec3UInt& o) const noexcept { return x == o.x && y == o.y && z == o.z; }
        constexpr bool operator!=(const Vec3UInt& o) const noexcept { return !(*this == o); }
        constexpr Vec3UInt operator+(const Vec3UInt& o) const noexcept { return Vec3UInt(x + o.x, y + o.y, z + o.z); }
        constexpr Vec3UInt operator-(const Vec3UInt& o) const noexcept { return Vec3UInt(x - o.x, y - o.y, z - o.z); }
        constexpr Vec3UInt operator*(const Vec3UInt& o) const noexcept { return Vec3UInt(x * o.x, y * o.y, z * o.z); }
        constexpr Vec3UInt operator*(uint32_t s) const noexcept { return Vec3UInt(x * s, y * s, z * s); }
        constexpr Vec3UInt operator/(uint32_t s) const noexcept { return Vec3UInt(x / s, y / s, z / s); }

        constexpr uint64_t Product() const noexcept { return static_cast<uint64_t>(x) * y * z; }
        constexpr Vec3 ToVec3() const noexcept { return Vec3(static_cast<float>(x), static_cast<float>(y), static_cast<float>(z)); }

        static constexpr Vec3UInt DivideRoundUp(const Vec3UInt& count, const Vec3UInt& group) noexcept
        {
            return Vec3UInt((count.x + group.x - 1u) / group.x, (count.y + group.y - 1u) / group.y, (count.z + group.z - 1u) / group.z);
        }

        // Linear index of (x, y, z) in a grid of size dims (x fastest)
        static constexpr uint32_t Flatten(const Vec3UInt& p, const Vec3UInt& dims) noexcept
        {
            return p.x + dims.x * (p.y + dims.y * p.z);
        }

        static constexpr Vec3UInt Unflatten(uint32_t index, const Vec3UInt& dims) noexcept
        {
            return Vec3UInt(index % dims.x, (index / dims.x) % dims.y, index / (dims.x * dims.y));
        }

        static constexpr Vec3UInt Min(const Vec3UInt& a, const Vec3UInt& b) noexcept { return Vec3UInt(xg::Min(a.x, b.x), xg::Min(a.y, b.y), xg::Min(a.z, b.z)); }
        static constexpr Vec3UInt Max(const Vec3UInt& a, const Vec3UInt& b) noexcept { return Vec3UInt(xg::Max(a.x, b.x), xg::Max(a.y, b.y), xg::Max(a.z, b.z)); }
        static constexpr Vec3UInt Zero() noexcept { return Vec3UInt(0u, 0u, 0u); }
        static constexpr Vec3UInt One() noexcept { return Vec3UInt(1u, 1u, 1u); }
    };

    static_assert(std::is_trivially_copyable_v<Vec2UInt> && sizeof(Vec2UInt) == 8, "Vec2UInt layout");
    static_assert(std::is_trivially_copyable_v<Vec3UInt> && sizeof(Vec3UInt) == 12, "Vec3UInt layout");

    //============================================================
    // Component-wise comparisons (All = every component, Any = at least one)
    //============================================================
#define XG_VECTOR_COMPARE(Type, N)                                                                                            \
    constexpr bool AllLess(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (!(a[i] < b[i])) return false; return true; }        \
    constexpr bool AllLessEqual(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (!(a[i] <= b[i])) return false; return true; }  \
    constexpr bool AllGreater(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (!(a[i] > b[i])) return false; return true; }     \
    constexpr bool AllGreaterEqual(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (!(a[i] >= b[i])) return false; return true; } \
    constexpr bool AnyLess(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (a[i] < b[i]) return true; return false; }           \
    constexpr bool AnyGreater(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (a[i] > b[i]) return true; return false; }        \
    constexpr bool AnyEqual(const Type& a, const Type& b) noexcept { for (int i = 0; i < N; ++i) if (a[i] == b[i]) return true; return false; }

    XG_VECTOR_COMPARE(Vec2, 2)
    XG_VECTOR_COMPARE(Vec3, 3)
    XG_VECTOR_COMPARE(Vec4, 4)
    XG_VECTOR_COMPARE(Vec2Int, 2)
    XG_VECTOR_COMPARE(Vec3Int, 3)
    XG_VECTOR_COMPARE(Vec4Int, 4)
    XG_VECTOR_COMPARE(Vec2UInt, 2)
    XG_VECTOR_COMPARE(Vec3UInt, 3)

#undef XG_VECTOR_COMPARE
} // namespace xg
