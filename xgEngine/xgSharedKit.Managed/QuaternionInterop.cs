// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgQuat.h. All operations are pure C#; NativeQuat binds the
// XG_Quat_* exports, kept as the reference the verify suite compares against.
// Hamilton product: a * b applies b first, then a. Euler angles are radians with
// x = pitch, y = yaw, z = roll; the default order is EulerOrder.ZXY (roll, pitch, then yaw).

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Quaternion : IEquatable<Quaternion>, IFormattable
    {
        public float x;
        public float y;
        public float z;
        public float w;

        public Quaternion(float x, float y, float z, float w)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.w = w;
        }

        public float this[int index]
        {
            readonly get => index switch { 0 => x, 1 => y, 2 => z, 3 => w, _ => throw new IndexOutOfRangeException() };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    case 3: w = value; break;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public static Quaternion Identity => new(0f, 0f, 0f, 1f);

        // ------------------------------------------------------------
        // Operators
        // ------------------------------------------------------------
        public static Quaternion operator +(Quaternion a, Quaternion b) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        public static Quaternion operator -(Quaternion a, Quaternion b) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public static Quaternion operator -(Quaternion q) => new(-q.x, -q.y, -q.z, -q.w);
        public static Quaternion operator *(Quaternion q, float s) => new(q.x * s, q.y * s, q.z * s, q.w * s);
        public static Quaternion operator *(float s, Quaternion q) => new(q.x * s, q.y * s, q.z * s, q.w * s);
        public static Quaternion operator /(Quaternion q, float s) { float inv = 1.0f / s; return q * inv; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion operator *(Quaternion a, Quaternion b) => new(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

        public static Vector3 operator *(Quaternion q, Vector3 v) => q.RotateVector(v);

        public static bool operator ==(Quaternion a, Quaternion b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        public static bool operator !=(Quaternion a, Quaternion b) => !(a == b);

        public readonly bool Equals(Quaternion other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Quaternion other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y, z, w);

        // ------------------------------------------------------------
        // Instance operations
        // ------------------------------------------------------------
        public readonly float LengthSquared() => x * x + y * y + z * z + w * w;
        public readonly float Length() => MathF.Sqrt(LengthSquared());

        public readonly Quaternion Normalized()
        {
            float len = Length();
            return len > MathX.Epsilon ? this / len : Identity;
        }

        public void Normalize() => this = Normalized();
        public readonly Quaternion Conjugate() => new(-x, -y, -z, w);

        public readonly Quaternion Inverse()
        {
            float lenSq = LengthSquared();
            return lenSq > MathX.Epsilon ? Conjugate() / lenSq : Identity;
        }

        // q v q^-1 (a non-unit quaternion rotates without scaling)
        public readonly Vector3 RotateVector(Vector3 v)
        {
            float lenSq = LengthSquared();
            if (lenSq < MathX.Epsilon)
                return v;
            float inv = 1.0f / MathF.Sqrt(lenSq);
            Vector3 u = new(x * inv, y * inv, z * inv);
            Vector3 t = Vector3.Cross(u, v) * 2.0f;
            return v + t * (w * inv) + Vector3.Cross(u, t);
        }

        public readonly Vector3 Forward() => RotateVector(new Vector3(0f, 0f, 1f));
        public readonly Vector3 Up() => RotateVector(new Vector3(0f, 1f, 0f));
        public readonly Vector3 Right() => RotateVector(new Vector3(1f, 0f, 0f));

        public readonly void ToAxisAngle(out Vector3 axis, out float angle)
        {
            Quaternion q = (w < 0.0f ? -this : this).Normalized();
            angle = 2.0f * MathF.Acos(MathX.Clamp(q.w, -1.0f, 1.0f));
            float s = MathF.Sqrt(MathF.Max(0.0f, 1.0f - q.w * q.w));
            axis = s < 1e-6f ? new Vector3(1f, 0f, 0f) : new Vector3(q.x / s, q.y / s, q.z / s);
        }

        // Radians, inverse of FromEuler(euler)
        public readonly Vector3 ToEuler() => ToEuler(EulerOrder.ZXY);

        // Radians, inverse of FromEuler(euler, order)
        public readonly Vector3 ToEuler(EulerOrder order)
        {
            EulerAxes(order, out int i, out int j, out int k, out float s);
            float xx = x * x, yy = y * y, zz = z * z;
            float xy = x * y, xz = x * z, yz = y * z;
            float wx = w * x, wy = w * y, wz = w * z;
            Span<float> r = stackalloc float[9]
            {
                1.0f - 2.0f * (yy + zz), 2.0f * (xy - wz),        2.0f * (xz + wy),
                2.0f * (xy + wz),        1.0f - 2.0f * (xx + zz), 2.0f * (yz - wx),
                2.0f * (xz - wy),        2.0f * (yz + wx),        1.0f - 2.0f * (xx + yy),
            };
            Vector3 e = default;
            float sinB = MathX.Clamp(-s * r[k * 3 + i], -1.0f, 1.0f);
            e[j] = MathF.Asin(sinB);
            if (MathF.Abs(sinB) > 0.99999f)
            {
                e[k] = 0.0f;
                e[i] = MathF.Atan2(-s * r[j * 3 + k], r[j * 3 + j]);
            }
            else
            {
                e[i] = MathF.Atan2(s * r[k * 3 + j], r[k * 3 + k]);
                e[k] = MathF.Atan2(s * r[j * 3 + i], r[i * 3 + i]);
            }
            return e;
        }

        // Euler angles in degrees (x = pitch, y = yaw, z = roll), default order
        public readonly Vector3 EulerDegrees => ToEuler() * MathX.Rad2Deg;

        // Splits this rotation into swing (perpendicular to axis) and twist (around unit axis): q = swing * twist
        public readonly void SwingTwist(Vector3 axis, out Quaternion swing, out Quaternion twist)
        {
            Vector3 p = axis * Vector3.Dot(new Vector3(x, y, z), axis);
            twist = new Quaternion(p.x, p.y, p.z, w);
            float lenSq = twist.LengthSquared();
            twist = lenSq < 1e-12f ? Identity : twist / MathF.Sqrt(lenSq);
            swing = this * twist.Conjugate();
        }

        // Rotation angle (radians) around a unit axis, from the twist part
        public readonly float TwistAngle(Vector3 axis)
        {
            SwingTwist(axis, out _, out Quaternion twist);
            float a = 2.0f * MathF.Atan2(Vector3.Dot(new Vector3(twist.x, twist.y, twist.z), axis), twist.w);
            return a > MathX.PI ? a - MathX.TwoPI : (a < -MathX.PI ? a + MathX.TwoPI : a);
        }

        public readonly bool IsFinite() => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) && float.IsFinite(w);
        public readonly bool IsIdentity(float epsilon = MathX.Epsilon) => IsEqual(Identity, epsilon);
        public readonly bool IsEqual(Quaternion o, float epsilon = MathX.Epsilon)
            => MathF.Abs(x - o.x) <= epsilon && MathF.Abs(y - o.y) <= epsilon && MathF.Abs(z - o.z) <= epsilon && MathF.Abs(w - o.w) <= epsilon;

        // Same rotation (q and -q are equal)
        public readonly bool IsSameRotation(Quaternion o, float epsilon = MathX.Epsilon) => 1.0f - MathF.Abs(Dot(this, o)) <= epsilon;

        // ------------------------------------------------------------
        // Construction
        // ------------------------------------------------------------
        public static Quaternion FromAxisAngle(Vector3 axis, float angle)
        {
            float half = angle * 0.5f;
            float s = MathF.Sin(half);
            Vector3 n = axis.Normalized();
            return new Quaternion(n.x * s, n.y * s, n.z * s, MathF.Cos(half));
        }

        public static Quaternion AngleAxis(float angle, Vector3 axis) => FromAxisAngle(axis, angle);

        // Radians (x = pitch, y = yaw, z = roll), applied roll, pitch, then yaw (XMQuaternionRotationRollPitchYaw)
        public static Quaternion FromEuler(Vector3 euler)
        {
            float sp = MathF.Sin(euler.x * 0.5f), cp = MathF.Cos(euler.x * 0.5f);
            float sy = MathF.Sin(euler.y * 0.5f), cy = MathF.Cos(euler.y * 0.5f);
            float sr = MathF.Sin(euler.z * 0.5f), cr = MathF.Cos(euler.z * 0.5f);
            return new Quaternion(
                sp * cy * cr + cp * sy * sr,
                cp * sy * cr - sp * cy * sr,
                cp * cy * sr - sp * sy * cr,
                cp * cy * cr + sp * sy * sr);
        }

        public static Quaternion FromEuler(float pitch, float yaw, float roll) => FromEuler(new Vector3(pitch, yaw, roll));

        // Radians applied in the given order
        public static Quaternion FromEuler(Vector3 euler, EulerOrder order)
        {
            EulerAxes(order, out int i, out int j, out int k, out _);
            return AxisQuat(k, euler[k]) * AxisQuat(j, euler[j]) * AxisQuat(i, euler[i]);
        }

        // Degrees, default order
        public static Quaternion Euler(Vector3 degrees) => FromEuler(degrees * MathX.Deg2Rad);
        public static Quaternion Euler(float pitch, float yaw, float roll) => FromEuler(new Vector3(pitch, yaw, roll) * MathX.Deg2Rad);

        // Shortest rotation that turns direction from into direction to
        public static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            Vector3 f = from.Normalized();
            Vector3 t = to.Normalized();
            float d = Vector3.Dot(f, t);
            if (d >= 1.0f - 1e-6f)
                return Identity;
            if (d <= -1.0f + 1e-6f)
            {
                Vector3 axis = Vector3.Cross(new Vector3(1f, 0f, 0f), f);
                if (axis.LengthSquared() < 1e-6f)
                    axis = Vector3.Cross(new Vector3(0f, 1f, 0f), f);
                return FromAxisAngle(axis, MathX.PI);
            }
            Vector3 c = Vector3.Cross(f, t);
            return new Quaternion(c.x, c.y, c.z, 1.0f + d).Normalized();
        }

        // Rotation that turns +Z to forward and keeps +Y as close to up as possible
        public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, new Vector3(0f, 1f, 0f));

        public static Quaternion LookRotation(Vector3 forward, Vector3 up)
        {
            Vector3 f = forward.Normalized();
            if (f.LengthSquared() < 1e-12f)
                return Identity;
            Vector3 r = Vector3.Cross(up, f);
            if (r.LengthSquared() < 1e-12f)
            {
                Vector3 helper = MathF.Abs(f.y) < 0.9f ? new Vector3(0f, 1f, 0f) : new Vector3(1f, 0f, 0f);
                r = Vector3.Cross(helper, f);
            }
            r.Normalize();
            Vector3 u = Vector3.Cross(f, r);
            return FromBasisRows(r, u, f);
        }

        // From the rotation part of a row-vector matrix (rows are normalized first, so scale is ignored)
        public static Quaternion FromRotationMatrix(Matrix4x4 m)
        {
            Vector3 r0 = new Vector3(m.m00, m.m01, m.m02).Normalized();
            Vector3 r1 = new Vector3(m.m10, m.m11, m.m12).Normalized();
            Vector3 r2 = new Vector3(m.m20, m.m21, m.m22).Normalized();
            return FromBasisRows(r0, r1, r2);
        }

        private static Quaternion FromBasisRows(Vector3 r0, Vector3 r1, Vector3 r2)
        {
            float m00 = r0.x, m01 = r0.y, m02 = r0.z;
            float m10 = r1.x, m11 = r1.y, m12 = r1.z;
            float m20 = r2.x, m21 = r2.y, m22 = r2.z;
            float trace = m00 + m11 + m22;
            Quaternion q;
            if (trace > 0.0f)
            {
                float s = MathF.Sqrt(trace + 1.0f) * 2.0f;
                q = new Quaternion((m12 - m21) / s, (m20 - m02) / s, (m01 - m10) / s, 0.25f * s);
            }
            else if (m00 > m11 && m00 > m22)
            {
                float s = MathF.Sqrt(1.0f + m00 - m11 - m22) * 2.0f;
                q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m12 - m21) / s);
            }
            else if (m11 > m22)
            {
                float s = MathF.Sqrt(1.0f + m11 - m00 - m22) * 2.0f;
                q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m20 - m02) / s);
            }
            else
            {
                float s = MathF.Sqrt(1.0f + m22 - m00 - m11) * 2.0f;
                q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m01 - m10) / s);
            }
            return q.Normalized();
        }

        // ------------------------------------------------------------
        // Static operations
        // ------------------------------------------------------------
        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        // Angle between two rotations (radians)
        public static float Angle(Quaternion a, Quaternion b) => 2.0f * MathF.Acos(MathF.Abs(MathX.Clamp(Dot(a, b), -1.0f, 1.0f)));

        // Component lerp, not normalized
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t) => new(
            a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);

        // Normalized lerp along the shortest arc
        public static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
            => Lerp(a, Dot(a, b) < 0.0f ? -b : b, t).Normalized();

        public static Quaternion Slerp(Quaternion a, Quaternion b, float t)
        {
            float cosTheta = Dot(a, b);
            Quaternion end = b;
            if (cosTheta < 0.0f)
            {
                end = -b;
                cosTheta = -cosTheta;
            }
            if (cosTheta > 1.0f - 1e-6f)
                return Lerp(a, end, t).Normalized();
            float theta = MathF.Acos(cosTheta);
            float invSin = 1.0f / MathF.Sin(theta);
            float w1 = MathF.Sin((1.0f - t) * theta) * invSin;
            float w2 = MathF.Sin(t * theta) * invSin;
            return (a * w1 + end * w2).Normalized();
        }

        public static Quaternion SlerpClamped(Quaternion a, Quaternion b, float t) => Slerp(a, b, MathX.Clamp01(t));

        // Slerp that keeps the sign of b (needed by Squad)
        public static Quaternion SlerpNoInvert(Quaternion a, Quaternion b, float t)
        {
            float cosTheta = MathX.Clamp(Dot(a, b), -1.0f, 1.0f);
            if (MathF.Abs(cosTheta) > 1.0f - 1e-6f)
                return Lerp(a, b, t).Normalized();
            float theta = MathF.Acos(cosTheta);
            float invSin = 1.0f / MathF.Sin(theta);
            return a * (MathF.Sin((1.0f - t) * theta) * invSin) + b * (MathF.Sin(t * theta) * invSin);
        }

        // Rotates from towards to by at most maxRadians
        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxRadians)
        {
            float angle = Angle(from, to);
            if (angle < 1e-6f)
                return to;
            return Slerp(from, to, MathF.Min(1.0f, maxRadians / angle));
        }

        // Exponential and logarithm of a unit quaternion (log returns (axis * angle / 2, 0))
        public static Quaternion Exp(Quaternion q)
        {
            float theta = MathF.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z);
            float e = MathF.Exp(q.w);
            if (theta < 1e-6f)
                return new Quaternion(q.x * e, q.y * e, q.z * e, e);
            float s = e * MathF.Sin(theta) / theta;
            return new Quaternion(q.x * s, q.y * s, q.z * s, e * MathF.Cos(theta));
        }

        public static Quaternion Log(Quaternion q)
        {
            float len = q.Length();
            float vlen = MathF.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z);
            float w = MathF.Log(len);
            if (vlen < 1e-6f)
                return new Quaternion(0f, 0f, 0f, w);
            float s = MathF.Atan2(vlen, q.w) / vlen;
            return new Quaternion(q.x * s, q.y * s, q.z * s, w);
        }

        // Squad control point for q given its neighbours (Shoemake)
        public static Quaternion SquadIntermediate(Quaternion prev, Quaternion q, Quaternion next)
        {
            Quaternion qi = q.Conjugate();
            Quaternion n = Dot(next, q) < 0.0f ? -next : next;
            Quaternion p = Dot(prev, q) < 0.0f ? -prev : prev;
            Quaternion sum = (Log(qi * n) + Log(qi * p)) * -0.25f;
            sum.w = 0.0f;
            return (q * Exp(sum)).Normalized();
        }

        // Spherical quadrangle interpolation from q1 to q2 with control points a and b
        public static Quaternion Squad(Quaternion q1, Quaternion a, Quaternion b, Quaternion q2, float t)
        {
            Quaternion s1 = SlerpNoInvert(q1, q2, t);
            Quaternion s2 = SlerpNoInvert(a, b, t);
            return SlerpNoInvert(s1, s2, 2.0f * t * (1.0f - t)).Normalized();
        }

        // ------------------------------------------------------------
        // Euler helpers (mirror detail::EulerAxes / AxisQuat)
        // ------------------------------------------------------------
        private static void EulerAxes(EulerOrder order, out int i, out int j, out int k, out float parity)
        {
            switch (order)
            {
                case EulerOrder.XYZ: i = 0; j = 1; k = 2; parity = 1.0f; break;
                case EulerOrder.YZX: i = 1; j = 2; k = 0; parity = 1.0f; break;
                case EulerOrder.ZXY: i = 2; j = 0; k = 1; parity = 1.0f; break;
                case EulerOrder.XZY: i = 0; j = 2; k = 1; parity = -1.0f; break;
                case EulerOrder.YXZ: i = 1; j = 0; k = 2; parity = -1.0f; break;
                default: i = 2; j = 1; k = 0; parity = -1.0f; break;
            }
        }

        private static Quaternion AxisQuat(int axis, float angle)
        {
            Quaternion q = new(0f, 0f, 0f, MathF.Cos(angle * 0.5f));
            q[axis] = MathF.Sin(angle * 0.5f);
            return q;
        }

        // ------------------------------------------------------------
        // Formatting
        // ------------------------------------------------------------
        public override readonly string ToString() => ToString(null, null);
        public readonly string ToString(string? format, IFormatProvider? provider = null)
            => MathFormat.Format(nameof(Quaternion), format, provider, [x, y, z, w]);

        public static bool TryParse(ReadOnlySpan<char> text, out Quaternion value, IFormatProvider? provider = null)
        {
            Span<float> c = stackalloc float[4];
            bool ok = MathFormat.TryParse(text, c, provider);
            value = ok ? new Quaternion(c[0], c[1], c[2], c[3]) : default;
            return ok;
        }

        public static Quaternion Parse(ReadOnlySpan<char> text, IFormatProvider? provider = null)
            => TryParse(text, out Quaternion q, provider) ? q : throw new FormatException($"Invalid Quaternion: '{text.ToString()}'");
    }

    internal static partial class NativeQuat
    {
        private const string DLL = "xgScriptNative";

        // Arithmetic
        [LibraryImport(DLL, EntryPoint = "XG_Quat_Add")]
        [SuppressGCTransition]
        public static partial Quaternion Add(ref Quaternion a, ref Quaternion b);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Sub")]
        [SuppressGCTransition]
        public static partial Quaternion Sub(ref Quaternion a, ref Quaternion b);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_MulScalar")]
        [SuppressGCTransition]
        public static partial Quaternion MulScalar(ref Quaternion q, float s);

        // Quaternion math
        [LibraryImport(DLL, EntryPoint = "XG_Quat_Dot")]
        [SuppressGCTransition]
        public static partial float Dot(ref Quaternion a, ref Quaternion b);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Length")]
        [SuppressGCTransition]
        public static partial float Length(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_LengthSquared")]
        [SuppressGCTransition]
        public static partial float LengthSquared(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Normalized")]
        [SuppressGCTransition]
        public static partial Quaternion Normalized(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Slerp")]
        [SuppressGCTransition]
        public static partial Quaternion Slerp(ref Quaternion a, ref Quaternion b, float t);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Inverse")]
        [SuppressGCTransition]
        public static partial Quaternion Inverse(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_Conjugate")]
        [SuppressGCTransition]
        public static partial Quaternion Conjugate(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_MulQuat")]
        [SuppressGCTransition]
        public static partial Quaternion MulQuat(ref Quaternion a, ref Quaternion b);

        // Transform helpers
        [LibraryImport(DLL, EntryPoint = "XG_Quat_RotateVec3")]
        [SuppressGCTransition]
        public static partial Vector3 RotateVec3(ref Quaternion q, ref Vector3 v);

        // Utility
        [LibraryImport(DLL, EntryPoint = "XG_Quat_IsIdentity")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsIdentity(ref Quaternion q);

        [LibraryImport(DLL, EntryPoint = "XG_Quat_IsEqual")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsEqual(ref Quaternion a, ref Quaternion b, float epsilon);
    }

    // Instance-style helpers kept for existing callers; every one is pure C#
    public static class QuatExtensions
    {
        public static Quaternion Add(this Quaternion a, Quaternion b) => a + b;
        public static Quaternion Sub(this Quaternion a, Quaternion b) => a - b;
        public static Quaternion Mul(this Quaternion q, float s) => q * s;
        public static Quaternion Mul(this Quaternion a, Quaternion b) => a * b;
        public static float Dot(this Quaternion a, Quaternion b) => Quaternion.Dot(a, b);
        public static Quaternion Slerp(this Quaternion a, Quaternion b, float t) => Quaternion.Slerp(a, b, t);
        public static Vector3 RotateVec3(this Quaternion q, Vector3 v) => q.RotateVector(v);
    }
}
