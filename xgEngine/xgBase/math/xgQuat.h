// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgQuat.h - Quaternion type
// POD-friendly, trivially copyable, STL-free

#include <cstdint>
#include "xgMathCommon.h"
#include "xgVec3.h"
#include "xgVec4.h"

// XG_ENUM lives in xgBase.h; keep the math headers free of that dependency
#ifndef XG_ENUM
#define XG_ENUM(...)
#endif

namespace xg
{
    // Order in which the axis rotations of an Euler triple are applied (first letter first).
    // Angles stay per axis (x = pitch, y = yaw, z = roll) whatever the order.
    // ZXY is the engine default (roll, then pitch, then yaw), the XMQuaternionRotationRollPitchYaw convention.
    XG_ENUM(inherit = byte)
    enum class EulerOrder : uint8_t
    {
        XYZ,
        XZY,
        YXZ,
        YZX,
        ZXY,
        ZYX,
    };

    struct Vec3;
    struct Vec4;
    struct Mat4x4;

    //============================================================
    // Quat - Quaternion (x, y, z, w)
    //============================================================
    struct alignas(16) Quat
    {
        float x = 0.0f;
        float y = 0.0f;
        float z = 0.0f;
        float w = 1.0f;

        //--------------------------------------------------------
        // Constructors
        //--------------------------------------------------------
        constexpr Quat() noexcept = default;

        constexpr Quat(float x_, float y_, float z_, float w_) noexcept
            : x(x_), y(y_), z(z_), w(w_) {}

        constexpr explicit Quat(const Vec4& v) noexcept
            : x(v.x), y(v.y), z(v.z), w(v.w) {}

        Quat(const Vec3& axis, float angle) noexcept
        {
            *this = FromAxisAngle(axis, angle);
        }

        Quat(const Vec3& euler) noexcept
        {
            *this = FromEuler(euler);
        }

        constexpr Quat(const Quat&) noexcept = default;
        constexpr Quat(Quat&&) noexcept = default;
        constexpr Quat& operator=(const Quat&) noexcept = default;
        constexpr Quat& operator=(Quat&&) noexcept = default;

        //--------------------------------------------------------
        // Access
        //--------------------------------------------------------
        constexpr float operator[](size_t i) const noexcept
        {
            return (&x)[i];
        }

        constexpr float& operator[](size_t i) noexcept
        {
            return (&x)[i];
        }

        //--------------------------------------------------------
        // Comparison
        //--------------------------------------------------------
        constexpr bool operator==(const Quat& other) const noexcept
        {
            return IsEqual(x, other.x) && IsEqual(y, other.y) &&
                   IsEqual(z, other.z) && IsEqual(w, other.w);
        }

        constexpr bool operator!=(const Quat& other) const noexcept
        {
            return !(*this == other);
        }

        constexpr bool IsApproxEqual(const Quat& other, float epsilon = EPSILON_POS) const noexcept
        {
            return IsEqual(x, other.x, epsilon) &&
                   IsEqual(y, other.y, epsilon) &&
                   IsEqual(z, other.z, epsilon) &&
                   IsEqual(w, other.w, epsilon);
        }

        //--------------------------------------------------------
        // Arithmetic operators
        //--------------------------------------------------------
        Quat operator*(const Quat& other) const noexcept
        {
            return Multiply(*this, other);
        }

        Quat& operator*=(const Quat& other) noexcept
        {
            *this = Multiply(*this, other);
            return *this;
        }

        constexpr Quat operator*(float scalar) const noexcept
        {
            return Quat(x * scalar, y * scalar, z * scalar, w * scalar);
        }

        constexpr Quat& operator*=(float scalar) noexcept
        {
            x *= scalar; y *= scalar; z *= scalar; w *= scalar; return *this;
        }

        constexpr Quat operator/(float scalar) const noexcept
        {
            float inv = 1.0f / scalar;
            return Quat(x * inv, y * inv, z * inv, w * inv);
        }

        constexpr Quat& operator/=(float scalar) noexcept
        {
            float inv = 1.0f / scalar;
            x *= inv; y *= inv; z *= inv; w *= inv; return *this;
        }

        constexpr Quat operator+(const Quat& other) const noexcept
        {
            return Quat(x + other.x, y + other.y, z + other.z, w + other.w);
        }

        constexpr Quat operator-(const Quat& other) const noexcept
        {
            return Quat(x - other.x, y - other.y, z - other.z, w - other.w);
        }

        constexpr Quat& operator+=(const Quat& other) noexcept
        {
            x += other.x; y += other.y; z += other.z; w += other.w; return *this;
        }

        constexpr Quat& operator-=(const Quat& other) noexcept
        {
            x -= other.x; y -= other.y; z -= other.z; w -= other.w; return *this;
        }

        //--------------------------------------------------------
        // Unary operators
        //--------------------------------------------------------
        constexpr Quat operator+() const noexcept { return *this; }
        constexpr Quat operator-() const noexcept
        {
            return Quat(-x, -y, -z, -w);
        }

        //--------------------------------------------------------
        // Quaternion operations
        //--------------------------------------------------------
        constexpr float LengthSq() const noexcept
        {
            return x * x + y * y + z * z + w * w;
        }

        float Length() const noexcept
        {
            return sqrtf(LengthSq());
        }

        Quat Normalized() const noexcept
        {
            float len = Length();
            if (len > EPSILON_POS)
                return *this / len;
            return Identity();
        }

        void Normalize() noexcept
        {
            *this = Normalized();
        }

        Quat Conjugate() const noexcept
        {
            return Quat(-x, -y, -z, w);
        }

        Quat Inverse() const noexcept
        {
            float lenSq = LengthSq();
            if (lenSq > EPSILON_POS)
                return Conjugate() / lenSq;
            return Identity();
        }

        // Dot product
        constexpr float Dot(const Quat& other) const noexcept
        {
            return x * other.x + y * other.y + z * other.z + w * other.w;
        }

        // Multiply (q * p)
        static Quat Multiply(const Quat& a, const Quat& b) noexcept
        {
            Quat result;
            result.x = a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y;
            result.y = a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x;
            result.z = a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w;
            result.w = a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z;
            return result;
        }

        // Rotate vector by quaternion
        Vec3 RotateVector(const Vec3& v) const noexcept
        {
            // q * v * q^-1

            // Convert vector to quaternion (0, v)
            Quat qv{ v.x, v.y, v.z, 0.0f };

            // Compute q * qv
            Quat t;
            t.x = w * qv.x + x * qv.w + y * qv.z - z * qv.y;
            t.y = w * qv.y - x * qv.z + y * qv.w + z * qv.x;
            t.z = w * qv.z + x * qv.y - y * qv.x + z * qv.w;
            t.w = -x * qv.x - y * qv.y - z * qv.z + w * qv.w;

            // Compute (q * qv) * q^-1
            Quat qi = this->Inverse();

            Quat r;
            r.x = t.w * qi.x + t.x * qi.w + t.y * qi.z - t.z * qi.y;
            r.y = t.w * qi.y - t.x * qi.z + t.y * qi.w + t.z * qi.x;
            r.z = t.w * qi.z + t.x * qi.y - t.y * qi.x + t.z * qi.w;

            return Vec3{ r.x, r.y, r.z };
        }


        // Spherical linear interpolation
        static Quat Slerp(const Quat& a, const Quat& b, float t) noexcept
        {
            Quat result;
            float cosTheta = a.Dot(b);

            Quat end = b;
            if (cosTheta < 0.0f)
            {
                end = -b;
                cosTheta = -cosTheta;
            }

            const float epsilon = 1e-6f;
            if (cosTheta > 1.0f - epsilon)
            {
                // Linear interpolation for small angles
                result = Lerp(a, end, t);
            }
            else
            {
                float theta = acosf(cosTheta);
                float sinTheta = sinf(theta);
                float invSinTheta = 1.0f / sinTheta;
                float w1 = sinf((1.0f - t) * theta) * invSinTheta;
                float w2 = sinf(t * theta) * invSinTheta;
                result.x = a.x * w1 + end.x * w2;
                result.y = a.y * w1 + end.y * w2;
                result.z = a.z * w1 + end.z * w2;
                result.w = a.w * w1 + end.w * w2;

            }
            return result.Normalized();
        }

        // Normalized linear interpolation (nlerp)
        static Quat Nlerp(const Quat& a, const Quat& b, float t) noexcept
        {
            float cosTheta = a.Dot(b);
            Quat end = (cosTheta < 0.0f) ? -b : b;
            return Lerp(a, end, t).Normalized();
        }

        // Linear interpolation (unnormalized)
        static constexpr Quat Lerp(const Quat& a, const Quat& b, float t) noexcept
        {
            return Quat(
                xg::Lerp(a.x, b.x, t),
                xg::Lerp(a.y, b.y, t),
                xg::Lerp(a.z, b.z, t),
                xg::Lerp(a.w, b.w, t)
            );
        }

        // Create from axis-angle
        static Quat FromAxisAngle(const Vec3& axis, float angle) noexcept
        {
            float halfAngle = angle * 0.5f;
            float s = sinf(halfAngle);
            Vec3 normAxis = axis.Normalized();
            return Quat(normAxis.x * s, normAxis.y * s, normAxis.z * s, cosf(halfAngle));
        }

        // Create from Euler angles in radians (x = pitch, y = yaw, z = roll), applied roll, pitch, then yaw
        // (EulerOrder::ZXY, same as XMQuaternionRotationRollPitchYaw)
        static Quat FromEuler(const Vec3& euler) noexcept
        {
            float sp = sinf(euler.x * 0.5f), cp = cosf(euler.x * 0.5f);
            float sy = sinf(euler.y * 0.5f), cy = cosf(euler.y * 0.5f);
            float sr = sinf(euler.z * 0.5f), cr = cosf(euler.z * 0.5f);
            return Quat(
                sp * cy * cr + cp * sy * sr,
                cp * sy * cr - sp * cy * sr,
                cp * cy * sr - sp * sy * cr,
                cp * cy * cr + sp * sy * sr);
        }

        // Euler angles in radians applied in the given order
        static Quat FromEuler(const Vec3& euler, EulerOrder order) noexcept;

        // Same as FromAxisAngle (Unity-style name)
        static Quat AngleAxis(float angle, const Vec3& axis) noexcept
        {
            return FromAxisAngle(axis, angle);
        }

        // Shortest rotation that turns direction from into direction to
        static Quat FromToRotation(const Vec3& from, const Vec3& to) noexcept
        {
            Vec3 f = from.Normalized();
            Vec3 t = to.Normalized();
            float d = f.Dot(t);
            if (d >= 1.0f - 1e-6f)
                return Identity();
            if (d <= -1.0f + 1e-6f)
            {
                Vec3 axis = Vec3(1.0f, 0.0f, 0.0f).Cross(f);
                if (axis.LengthSq() < 1e-6f)
                    axis = Vec3(0.0f, 1.0f, 0.0f).Cross(f);
                return FromAxisAngle(axis, PI);
            }
            Vec3 c = f.Cross(t);
            return Quat(c.x, c.y, c.z, 1.0f + d).Normalized();
        }

        // Rotation that turns +Z to forward and keeps +Y as close to up as possible
        static Quat LookRotation(const Vec3& forward, const Vec3& up = Vec3::Up()) noexcept
        {
            Vec3 f = forward.Normalized();
            if (f.LengthSq() < 1e-12f)
                return Identity();
            Vec3 r = up.Cross(f);
            if (r.LengthSq() < 1e-12f)
            {
                Vec3 helper = (fabsf(f.y) < 0.9f) ? Vec3(0.0f, 1.0f, 0.0f) : Vec3(1.0f, 0.0f, 0.0f);
                r = helper.Cross(f);
            }
            r.Normalize();
            Vec3 u = f.Cross(r);

            Quat q;
            float trace = r.x + u.y + f.z;
            if (trace > 0.0f)
            {
                float s = sqrtf(trace + 1.0f) * 2.0f;
                q = Quat((u.z - f.y) / s, (f.x - r.z) / s, (r.y - u.x) / s, 0.25f * s);
            }
            else if (r.x > u.y && r.x > f.z)
            {
                float s = sqrtf(1.0f + r.x - u.y - f.z) * 2.0f;
                q = Quat(0.25f * s, (r.y + u.x) / s, (f.x + r.z) / s, (u.z - f.y) / s);
            }
            else if (u.y > f.z)
            {
                float s = sqrtf(1.0f + u.y - r.x - f.z) * 2.0f;
                q = Quat((r.y + u.x) / s, 0.25f * s, (f.y + u.z) / s, (f.x - r.z) / s);
            }
            else
            {
                float s = sqrtf(1.0f + f.z - r.x - u.y) * 2.0f;
                q = Quat((f.x + r.z) / s, (f.y + u.z) / s, 0.25f * s, (r.y - u.x) / s);
            }
            return q.Normalized();
        }

        // Create from rotation matrix
        static Quat FromRotationMatrix(const Mat4x4& m) noexcept;

        // To axis-angle
        void ToAxisAngle(Vec3& axis, float& angle) const noexcept;

        // To Euler angles in radians (x = pitch, y = yaw, z = roll), inverse of FromEuler
        Vec3 ToEuler() const noexcept
        {
            return ToEuler(EulerOrder::ZXY);
        }

        // To Euler angles in radians for the given application order, inverse of FromEuler(euler, order)
        Vec3 ToEuler(EulerOrder order) const noexcept;

        // Exponential and logarithm of a unit quaternion (log returns (axis * angle / 2, 0))
        static Quat Exp(const Quat& q) noexcept
        {
            float theta = sqrtf(q.x * q.x + q.y * q.y + q.z * q.z);
            float e = expf(q.w);
            if (theta < 1e-6f)
                return Quat(q.x * e, q.y * e, q.z * e, e);
            float s = e * sinf(theta) / theta;
            return Quat(q.x * s, q.y * s, q.z * s, e * cosf(theta));
        }

        static Quat Log(const Quat& q) noexcept
        {
            float len = q.Length();
            float vlen = sqrtf(q.x * q.x + q.y * q.y + q.z * q.z);
            float w = logf(len);
            if (vlen < 1e-6f)
                return Quat(0.0f, 0.0f, 0.0f, w);
            float s = atan2f(vlen, q.w) / vlen;
            return Quat(q.x * s, q.y * s, q.z * s, w);
        }

        // Squad control point for q given its neighbours (Shoemake)
        static Quat SquadIntermediate(const Quat& prev, const Quat& q, const Quat& next) noexcept
        {
            Quat qi = q.Conjugate();
            Quat n = next.Dot(q) < 0.0f ? -next : next;
            Quat p = prev.Dot(q) < 0.0f ? -prev : prev;
            Quat l1 = Log(qi * n);
            Quat l2 = Log(qi * p);
            Quat sum = (l1 + l2) * -0.25f;
            sum.w = 0.0f;
            return (q * Exp(sum)).Normalized();
        }

        // Spherical quadrangle interpolation from q1 to q2 with control points a and b
        static Quat Squad(const Quat& q1, const Quat& a, const Quat& b, const Quat& q2, float t) noexcept
        {
            Quat s1 = SlerpNoInvert(q1, q2, t);
            Quat s2 = SlerpNoInvert(a, b, t);
            return SlerpNoInvert(s1, s2, 2.0f * t * (1.0f - t)).Normalized();
        }

        // Slerp that keeps the sign of b (needed by Squad)
        static Quat SlerpNoInvert(const Quat& a, const Quat& b, float t) noexcept
        {
            float cosTheta = Clamp(a.Dot(b), -1.0f, 1.0f);
            if (fabsf(cosTheta) > 1.0f - 1e-6f)
                return Lerp(a, b, t).Normalized();
            float theta = acosf(cosTheta);
            float invSin = 1.0f / sinf(theta);
            return a * (sinf((1.0f - t) * theta) * invSin) + b * (sinf(t * theta) * invSin);
        }

        // Splits this rotation into swing (perpendicular to axis) and twist (around unit axis): q = swing * twist
        void SwingTwist(const Vec3& axis, Quat& swing, Quat& twist) const noexcept
        {
            Vec3 r(x, y, z);
            Vec3 p = axis * r.Dot(axis);
            twist = Quat(p.x, p.y, p.z, w);
            float lenSq = twist.LengthSq();
            if (lenSq < 1e-12f)
                twist = Identity();
            else
                twist = twist / sqrtf(lenSq);
            swing = *this * twist.Conjugate();
        }

        // Rotation angle (radians) around a unit axis, from the twist part
        float TwistAngle(const Vec3& axis) const noexcept
        {
            Quat swing, twist;
            SwingTwist(axis, swing, twist);
            float a = 2.0f * atan2f(Vec3(twist.x, twist.y, twist.z).Dot(axis), twist.w);
            return a > PI ? a - TWO_PI : (a < -PI ? a + TWO_PI : a);
        }

        bool IsFinite() const noexcept
        {
            return xg::IsFinite(x) && xg::IsFinite(y) && xg::IsFinite(z) && xg::IsFinite(w);
        }

        // Get forward/up/right vectors
        Vec3 Forward() const noexcept;
        Vec3 Up() const noexcept;
        Vec3 Right() const noexcept;

        // Angle between quaternions (radians)
        inline float Angle(const Quat& other) const noexcept
        {
            float dot = Dot(other);
            dot = Clamp(dot, -1.0f, 1.0f);
            return 2.0f * acosf(fabsf(dot));
        }

        //--------------------------------------------------------
        // DirectXMath interop
        //--------------------------------------------------------
        detail::XGQuat ToXM() const noexcept
        {
            return detail::QuatToXM(*this);
        }

        static Quat FromXM(detail::XGQuat v) noexcept
        {
            Quat result;
            detail::XMToQuat(v, result);
            return result;
        }

        //--------------------------------------------------------
        // Static constants
        //--------------------------------------------------------
        static constexpr Quat Identity() noexcept { return Quat(0.0f, 0.0f, 0.0f, 1.0f); }
    };

    // Static assertions
    //static_assert(std::is_trivial_v<Quat>, "Quat must be trivial");
    //static_assert(std::is_standard_layout_v<Quat>, "Quat must be standard layout");
    static_assert(sizeof(Quat) == 4 * sizeof(float), "Quat must be 4 floats");
    //static_assert(std::is_trivially_copyable_v<Quat>, "Quat must be trivially copyable");
} // namespace xg

namespace xg
{
    //============================================================
    // Out-of-line Quat members and cross-type constructors
    //============================================================
    constexpr Vec3::Vec3(const Vec4& v) noexcept
        : x(v.x), y(v.y), z(v.z) {}

    constexpr Vec4::Vec4(const Quat& q) noexcept
        : x(q.x), y(q.y), z(q.z), w(q.w) {}

    namespace detail
    {
        // Axis indices (first, second, third applied) and parity (+1 for cyclic XYZ/YZX/ZXY)
        constexpr void EulerAxes(EulerOrder order, int& i, int& j, int& k, float& parity) noexcept
        {
            switch (order)
            {
            case EulerOrder::XYZ: i = 0; j = 1; k = 2; parity = 1.0f; break;
            case EulerOrder::YZX: i = 1; j = 2; k = 0; parity = 1.0f; break;
            case EulerOrder::ZXY: i = 2; j = 0; k = 1; parity = 1.0f; break;
            case EulerOrder::XZY: i = 0; j = 2; k = 1; parity = -1.0f; break;
            case EulerOrder::YXZ: i = 1; j = 0; k = 2; parity = -1.0f; break;
            default:              i = 2; j = 1; k = 0; parity = -1.0f; break;
            }
        }

        inline Quat AxisQuat(int axis, float angle) noexcept
        {
            float s = sinf(angle * 0.5f);
            float c = cosf(angle * 0.5f);
            Quat q(0.0f, 0.0f, 0.0f, c);
            q[axis] = s;
            return q;
        }
    }

    inline Quat Quat::FromEuler(const Vec3& euler, EulerOrder order) noexcept
    {
        int i, j, k;
        float parity;
        detail::EulerAxes(order, i, j, k, parity);
        return detail::AxisQuat(k, euler[k]) * detail::AxisQuat(j, euler[j]) * detail::AxisQuat(i, euler[i]);
    }

    inline Vec3 Quat::ToEuler(EulerOrder order) const noexcept
    {
        int i, j, k;
        float s;
        detail::EulerAxes(order, i, j, k, s);
        float xx = x * x, yy = y * y, zz = z * z;
        float xy = x * y, xz = x * z, yz = y * z;
        float wx = w * x, wy = w * y, wz = w * z;
        float r[3][3] = {
            { 1.0f - 2.0f * (yy + zz), 2.0f * (xy - wz),        2.0f * (xz + wy) },
            { 2.0f * (xy + wz),        1.0f - 2.0f * (xx + zz), 2.0f * (yz - wx) },
            { 2.0f * (xz - wy),        2.0f * (yz + wx),        1.0f - 2.0f * (xx + yy) },
        };
        Vec3 e;
        float sinB = Clamp(-s * r[k][i], -1.0f, 1.0f);
        e[j] = asinf(sinB);
        if (fabsf(sinB) > 0.99999f)
        {
            e[k] = 0.0f;
            e[i] = atan2f(-s * r[j][k], r[j][j]);
        }
        else
        {
            e[i] = atan2f(s * r[k][j], r[k][k]);
            e[k] = atan2f(s * r[j][i], r[i][i]);
        }
        return e;
    }

    inline void Quat::ToAxisAngle(Vec3& axis, float& angle) const noexcept
    {
        Quat q = (w < 0.0f) ? -*this : *this;
        q = q.Normalized();
        angle = 2.0f * acosf(Clamp(q.w, -1.0f, 1.0f));
        float s = sqrtf(Max(0.0f, 1.0f - q.w * q.w));
        if (s < 1e-6f)
            axis = Vec3(1.0f, 0.0f, 0.0f);
        else
            axis = Vec3(q.x / s, q.y / s, q.z / s);
    }

    inline Vec3 Quat::Forward() const noexcept { return RotateVector(Vec3(0.0f, 0.0f, 1.0f)); }
    inline Vec3 Quat::Up() const noexcept { return RotateVector(Vec3(0.0f, 1.0f, 0.0f)); }
    inline Vec3 Quat::Right() const noexcept { return RotateVector(Vec3(1.0f, 0.0f, 0.0f)); }
} // namespace xg

// Non-member operators and functions
namespace xg
{
    constexpr Quat operator*(float scalar, const Quat& q) noexcept
    {
        return q * scalar;
    }

    // Rotates v by q
    inline Vec3 operator*(const Quat& q, const Vec3& v) noexcept
    {
        return q.RotateVector(v);
    }

    inline Quat FromToRotation(const Vec3& from, const Vec3& to) noexcept
    {
        return Quat::FromToRotation(from, to);
    }

    // Slerp
    inline Quat Slerp(const Quat& a, const Quat& b, float t) noexcept
    {
        return Quat::Slerp(a, b, t);
    }

    // Nlerp
    inline Quat Nlerp(const Quat& a, const Quat& b, float t) noexcept
    {
        return Quat::Nlerp(a, b, t);
    }

    // Lerp
    constexpr Quat Lerp(const Quat& a, const Quat& b, float t) noexcept
    {
        return Quat::Lerp(a, b, t);
    }

    // Dot
    constexpr float Dot(const Quat& a, const Quat& b) noexcept
    {
        return a.Dot(b);
    }

    // Conjugate
    inline Quat Conjugate(const Quat& q) noexcept
    {
        return q.Conjugate();
    }

    // Inverse
    inline Quat Inverse(const Quat& q) noexcept
    {
        return q.Inverse();
    }

    // Normalize
    inline Quat Normalize(const Quat& q) noexcept
    {
        return q.Normalized();
    }

    // Rotate vector by quaternion
    inline Vec3 RotateVector(const Quat& q, const Vec3& v) noexcept
    {
        return q.RotateVector(v);
    }

    // Angle between quaternions
    inline float Angle(const Quat& a, const Quat& b) noexcept
    {
        return a.Angle(b);
    }
} // namespace xg