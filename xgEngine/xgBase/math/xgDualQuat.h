// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgDualQuat.h - Unit dual quaternions (rigid transforms: rotation + translation, no scale)
// Dual-quaternion skinning blends bone transforms without the volume loss of linear blend
// skinning (Kavan et al. 2008). Composition follows Quat: a * b applies b, then a.
// 32 bytes, mirrored by DualQuaternion in C#.

#include "xgMathCommon.h"
#include "xgVec3.h"
#include "xgQuat.h"
#include "xgMat4x4.h"

namespace xg
{
    struct alignas(16) DualQuat
    {
        Quat real = Quat::Identity();
        Quat dual = Quat(0.0f, 0.0f, 0.0f, 0.0f);

        constexpr DualQuat() noexcept = default;
        constexpr DualQuat(const Quat& real_, const Quat& dual_) noexcept : real(real_), dual(dual_) {}

        // Rotate, then translate
        static DualQuat FromRotationTranslation(const Quat& rotation, const Vec3& translation) noexcept
        {
            Quat r = rotation.Normalized();
            Quat d = Quat(translation.x, translation.y, translation.z, 0.0f) * r * 0.5f;
            return DualQuat(r, d);
        }

        static DualQuat FromTranslation(const Vec3& translation) noexcept
        {
            return DualQuat(Quat::Identity(), Quat(translation.x * 0.5f, translation.y * 0.5f, translation.z * 0.5f, 0.0f));
        }

        // Rigid part of a matrix (scale is discarded)
        static DualQuat FromMatrix(const Mat4x4& m) noexcept
        {
            return FromRotationTranslation(Quat::FromRotationMatrix(m), m.GetTranslation());
        }

        Quat Rotation() const noexcept { return real; }

        Vec3 Translation() const noexcept
        {
            Quat t = dual * real.Conjugate() * 2.0f;
            return Vec3(t.x, t.y, t.z);
        }

        Mat4x4 ToMatrix() const noexcept
        {
            return Mat4x4::TRS(Translation(), real, Vec3::One());
        }

        // a * b: apply b, then a
        static DualQuat Multiply(const DualQuat& a, const DualQuat& b) noexcept
        {
            return DualQuat(a.real * b.real, a.real * b.dual + a.dual * b.real);
        }

        DualQuat operator*(const DualQuat& o) const noexcept { return Multiply(*this, o); }
        DualQuat operator*(float s) const noexcept { return DualQuat(real * s, dual * s); }
        DualQuat operator+(const DualQuat& o) const noexcept { return DualQuat(real + o.real, dual + o.dual); }

        // Unit length real part with the dual part kept orthogonal to it
        DualQuat Normalized() const noexcept
        {
            float len = real.Length();
            if (len < 1e-12f)
                return DualQuat();
            float inv = 1.0f / len;
            Quat r = real * inv;
            Quat d = dual * inv;
            d = d - r * r.Dot(d);
            return DualQuat(r, d);
        }

        // Inverse of a unit dual quaternion
        DualQuat Inverse() const noexcept
        {
            return DualQuat(real.Conjugate(), dual.Conjugate());
        }

        Vec3 TransformPoint(const Vec3& p) const noexcept
        {
            return real.RotateVector(p) + Translation();
        }

        Vec3 TransformVector(const Vec3& v) const noexcept
        {
            return real.RotateVector(v);
        }

        // Dual-quaternion linear blending (DLB): weighted sum with hemisphere alignment, normalized
        static DualQuat Blend(const DualQuat* transforms, const float* weights, int count) noexcept
        {
            if (count <= 0)
                return DualQuat();
            DualQuat sum(Quat(0.0f, 0.0f, 0.0f, 0.0f), Quat(0.0f, 0.0f, 0.0f, 0.0f));
            const Quat& pivot = transforms[0].real;
            for (int i = 0; i < count; ++i)
            {
                float w = weights[i];
                if (transforms[i].real.Dot(pivot) < 0.0f)
                    w = -w;
                sum = sum + transforms[i] * w;
            }
            return sum.Normalized();
        }

        // Screw-like interpolation approximated by DLB of two transforms
        static DualQuat Lerp(const DualQuat& a, const DualQuat& b, float t) noexcept
        {
            DualQuat items[2] = { a, b };
            float weights[2] = { 1.0f - t, t };
            return Blend(items, weights, 2);
        }

        static DualQuat Identity() noexcept { return DualQuat(); }
    };

    static_assert(std::is_trivially_copyable_v<DualQuat> && sizeof(DualQuat) == 32, "DualQuat layout");
} // namespace xg
