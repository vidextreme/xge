// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgMat2x2.h - 2x2 matrix (2D rotation/scale, 2D inertia, UV transforms)
// Row-major storage, row-vector convention (v' = v * M), like Mat3x3 and Mat4x4.
// 16 bytes, trivially copyable; mirrored by Matrix2x2 in C#.

#include "xgMathCommon.h"
#include "xgVec2.h"

namespace xg
{
    struct Mat2x2
    {
        float m00 = 1.0f, m01 = 0.0f;
        float m10 = 0.0f, m11 = 1.0f;

        constexpr Mat2x2() noexcept = default;
        constexpr Mat2x2(float m00_, float m01_, float m10_, float m11_) noexcept
            : m00(m00_), m01(m01_), m10(m10_), m11(m11_) {}
        constexpr Mat2x2(const Vec2& row0, const Vec2& row1) noexcept
            : m00(row0.x), m01(row0.y), m10(row1.x), m11(row1.y) {}

        constexpr Vec2 Row(int i) const noexcept { return i == 0 ? Vec2(m00, m01) : Vec2(m10, m11); }
        constexpr Vec2 Column(int j) const noexcept { return j == 0 ? Vec2(m00, m10) : Vec2(m01, m11); }

        constexpr bool operator==(const Mat2x2& o) const noexcept { return m00 == o.m00 && m01 == o.m01 && m10 == o.m10 && m11 == o.m11; }
        constexpr bool operator!=(const Mat2x2& o) const noexcept { return !(*this == o); }

        constexpr bool IsApproxEqual(const Mat2x2& o, float epsilon = EPSILON_POS) const noexcept
        {
            return IsEqual(m00, o.m00, epsilon) && IsEqual(m01, o.m01, epsilon) && IsEqual(m10, o.m10, epsilon) && IsEqual(m11, o.m11, epsilon);
        }

        // a then b (row vectors): v * (a * b) == (v * a) * b
        static constexpr Mat2x2 Multiply(const Mat2x2& a, const Mat2x2& b) noexcept
        {
            return Mat2x2(
                a.m00 * b.m00 + a.m01 * b.m10, a.m00 * b.m01 + a.m01 * b.m11,
                a.m10 * b.m00 + a.m11 * b.m10, a.m10 * b.m01 + a.m11 * b.m11);
        }

        constexpr Mat2x2 operator*(const Mat2x2& o) const noexcept { return Multiply(*this, o); }
        constexpr Mat2x2 operator*(float s) const noexcept { return Mat2x2(m00 * s, m01 * s, m10 * s, m11 * s); }
        constexpr Mat2x2 operator+(const Mat2x2& o) const noexcept { return Mat2x2(m00 + o.m00, m01 + o.m01, m10 + o.m10, m11 + o.m11); }
        constexpr Mat2x2 operator-(const Mat2x2& o) const noexcept { return Mat2x2(m00 - o.m00, m01 - o.m01, m10 - o.m10, m11 - o.m11); }

        // v * M
        constexpr Vec2 Transform(const Vec2& v) const noexcept
        {
            return Vec2(v.x * m00 + v.y * m10, v.x * m01 + v.y * m11);
        }

        constexpr Mat2x2 Transposed() const noexcept { return Mat2x2(m00, m10, m01, m11); }
        constexpr float Determinant() const noexcept { return m00 * m11 - m01 * m10; }
        constexpr float Trace() const noexcept { return m00 + m11; }

        // Returns false (and leaves out untouched) if singular
        constexpr bool Inverse(Mat2x2& out) const noexcept
        {
            float det = Determinant();
            if (Abs(det) < 1e-12f)
                return false;
            float inv = 1.0f / det;
            out = Mat2x2(m11 * inv, -m01 * inv, -m10 * inv, m00 * inv);
            return true;
        }

        // Identity if singular
        constexpr Mat2x2 Inverse() const noexcept
        {
            Mat2x2 r;
            Inverse(r);
            return r;
        }

        // Counter-clockwise rotation by radians (same as Vec2::Rotate)
        static Mat2x2 Rotation(float radians) noexcept
        {
            float c = cosf(radians), s = sinf(radians);
            return Mat2x2(c, s, -s, c);
        }

        // Angle of a rotation(-scale) matrix
        float ToAngle() const noexcept { return atan2f(m01, m00); }

        static constexpr Mat2x2 Scaling(const Vec2& s) noexcept { return Mat2x2(s.x, 0.0f, 0.0f, s.y); }
        static constexpr Mat2x2 Identity() noexcept { return Mat2x2(); }
        static constexpr Mat2x2 Zero() noexcept { return Mat2x2(0.0f, 0.0f, 0.0f, 0.0f); }

        // M[i][j] = a[i] * b[j]
        static constexpr Mat2x2 OuterProduct(const Vec2& a, const Vec2& b) noexcept
        {
            return Mat2x2(a.x * b.x, a.x * b.y, a.y * b.x, a.y * b.y);
        }
    };

    static_assert(std::is_standard_layout_v<Mat2x2> && std::is_trivially_copyable_v<Mat2x2> && sizeof(Mat2x2) == 16, "Mat2x2 layout");

    constexpr Vec2 operator*(const Vec2& v, const Mat2x2& m) noexcept { return m.Transform(v); }
} // namespace xg
