// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgTransform.h - Transform component (position, rotation, scale)
// POD-friendly, trivially copyable, STL-free

#include "xgMathCommon.h"
#include "xgVec3.h"
#include "xgQuat.h"
#include "xgMat4x4.h"

namespace xg
{
    // Forward declarations
    struct Vec3;
    struct Quat;
    struct Mat4x4;

    //============================================================
    // Transform - Position, Rotation, Scale
    //============================================================
    struct alignas(16) Transform
    {
        Vec3 Position;
        Quat Rotation;
        Vec3 Scale;

        //--------------------------------------------------------
        // Constructors
        //--------------------------------------------------------
        constexpr Transform() noexcept
            : Position(), Rotation(Quat::Identity()), Scale(Vec3::One()) {}

        constexpr Transform(const Vec3& pos, const Quat& rot, const Vec3& scl) noexcept
            : Position(pos), Rotation(rot), Scale(scl) {}

        constexpr Transform(const Vec3& pos, const Quat& rot) noexcept
            : Position(pos), Rotation(rot), Scale(Vec3::One()) {}

        constexpr Transform(const Vec3& pos) noexcept
            : Position(pos), Rotation(Quat::Identity()), Scale(Vec3::One()) {}

        constexpr Transform(const Transform&) noexcept = default;
        constexpr Transform(Transform&&) noexcept = default;
        constexpr Transform& operator=(const Transform&) noexcept = default;
        constexpr Transform& operator=(Transform&&) noexcept = default;

        //--------------------------------------------------------
        // Comparison
        //--------------------------------------------------------
        constexpr bool operator==(const Transform& other) const noexcept
        {
            return Position == other.Position && Rotation == other.Rotation && Scale == other.Scale;
        }

        constexpr bool operator!=(const Transform& other) const noexcept
        {
            return !(*this == other);
        }

        //--------------------------------------------------------
        // Transform operations
        //--------------------------------------------------------

        // Convert to matrix (scale, then rotation, then translation)
        Mat4x4 ToMatrix() const noexcept
        {
            return Mat4x4::TRS(Position, Rotation, Scale);
        }

        // Convert to matrix (no allocation)
        void ToMatrix(Mat4x4& out) const noexcept
        {
            out = ToMatrix();
        }

        // Inverse transform (exact for uniform scale; with non-uniform scale and rotation the
        // true inverse is not a TRS, and this is the usual approximation)
        Transform Inverse() const noexcept
        {
            Vec3 invScale(SafeDivide(1.0f, Scale.x), SafeDivide(1.0f, Scale.y), SafeDivide(1.0f, Scale.z));
            Quat invRotation = Rotation.Inverse();
            Vec3 invPosition = invRotation.RotateVector(-Position) * invScale;
            return Transform(invPosition, invRotation, invScale);
        }

        // Transform a point (scale, rotation, then translation)
        Vec3 TransformPoint(const Vec3& point) const noexcept
        {
            return Rotation.RotateVector(point * Scale) + Position;
        }

        // Transform a vector (rotation + scale only, no translation)
        Vec3 TransformVector(const Vec3& vector) const noexcept
        {
            return Rotation.RotateVector(vector * Scale);
        }

        // Transform a direction (rotation only)
        Vec3 TransformDirection(const Vec3& direction) const noexcept
        {
            return Rotation.RotateVector(direction);
        }

        // Transform a normal (inverse transpose for non-uniform scale), result is unit length
        Vec3 TransformNormal(const Vec3& normal) const noexcept
        {
            Vec3 n(SafeDivide(normal.x, Scale.x), SafeDivide(normal.y, Scale.y), SafeDivide(normal.z, Scale.z));
            return Rotation.RotateVector(n).Normalized();
        }

        // Exact inverses of TransformPoint / TransformVector / TransformDirection
        Vec3 InverseTransformPoint(const Vec3& point) const noexcept
        {
            Vec3 local = Rotation.Inverse().RotateVector(point - Position);
            return Vec3(SafeDivide(local.x, Scale.x), SafeDivide(local.y, Scale.y), SafeDivide(local.z, Scale.z));
        }

        Vec3 InverseTransformVector(const Vec3& vector) const noexcept
        {
            Vec3 local = Rotation.Inverse().RotateVector(vector);
            return Vec3(SafeDivide(local.x, Scale.x), SafeDivide(local.y, Scale.y), SafeDivide(local.z, Scale.z));
        }

        Vec3 InverseTransformDirection(const Vec3& direction) const noexcept
        {
            return Rotation.Inverse().RotateVector(direction);
        }

        // Interpolate (linear for position/scale, nlerp for rotation)
        static Transform Lerp(const Transform& a, const Transform& b, float t) noexcept
        {
            return Transform(Vec3::Lerp(a.Position, b.Position, t), Quat::Nlerp(a.Rotation, b.Rotation, t), Vec3::Lerp(a.Scale, b.Scale, t));
        }

        // Interpolate (linear for position/scale, slerp for rotation)
        static Transform Slerp(const Transform& a, const Transform& b, float t) noexcept
        {
            return Transform(Vec3::Lerp(a.Position, b.Position, t), Quat::Slerp(a.Rotation, b.Rotation, t), Vec3::Lerp(a.Scale, b.Scale, t));
        }

        // Turns forward (+Z) towards target
        void LookAt(const Vec3& target, const Vec3& up = Vec3::Up()) noexcept
        {
            Vec3 dir = target - Position;
            if (dir.LengthSq() > 1e-12f)
                Rotation = Quat::LookRotation(dir, up);
        }

        // Get direction vectors
        Vec3 Forward() const noexcept { return Rotation.RotateVector(Vec3::Forward()); }
        Vec3 Up() const noexcept { return Rotation.RotateVector(Vec3::Up()); }
        Vec3 Right() const noexcept { return Rotation.RotateVector(Vec3::Right()); }

        // Set from matrix (decompose)
        void FromMatrix(const Mat4x4& m) noexcept
        {
            m.Decompose(Scale, Rotation, Position);
        }

        static Transform CreateFromMatrix(const Mat4x4& m) noexcept
        {
            Transform t;
            t.FromMatrix(m);
            return t;
        }

        bool IsApproxEqual(const Transform& other, float epsilon = EPSILON_POS) const noexcept
        {
            return Position.IsEqual(other.Position, epsilon) && Scale.IsEqual(other.Scale, epsilon) &&
                   (Rotation.IsApproxEqual(other.Rotation, epsilon) || Rotation.IsApproxEqual(-other.Rotation, epsilon));
        }

        // Static constants
        static constexpr Transform Identity() noexcept
        {
            return Transform(Vec3::Zero(), Quat::Identity(), Vec3::One());
        }
    };

    // Static assertions
    //static_assert(std::is_trivial_v<Transform>, "Transform must be trivial");
    //static_assert(std::is_standard_layout_v<Transform>, "Transform must be standard layout");
    //static_assert(std::is_trivially_copyable_v<Transform>, "Transform must be trivially copyable");
} // namespace xg

// Non-member functions
namespace xg
{
    // Lerp
    inline Transform Lerp(const Transform& a, const Transform& b, float t) noexcept
    {
        return Transform::Lerp(a, b, t);
    }

    // Slerp
    inline Transform Slerp(const Transform& a, const Transform& b, float t) noexcept
    {
        return Transform::Slerp(a, b, t);
    }

    // Inverse
    inline Transform Inverse(const Transform& t) noexcept
    {
        return t.Inverse();
    }

    // Multiply (compose): a * b = apply b then a
    inline Transform operator*(const Transform& a, const Transform& b) noexcept
    {
        Transform result;
        result.Scale = a.Scale * b.Scale;
        result.Rotation = a.Rotation * b.Rotation;
        result.Position = a.Rotation.RotateVector(a.Scale * b.Position) + a.Position;
        return result;
    }
} // namespace xg