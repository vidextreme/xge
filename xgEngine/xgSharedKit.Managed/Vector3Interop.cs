// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgVec3.h. All operations are pure C#; NativeVec3 binds the
// XG_Vec3_* exports, kept as the reference the verify suite compares against.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential, Size = 16)] // matches C++ alignas(16) Vec3
    public struct Vector3 : IEquatable<Vector3>, IFormattable,
        System.Numerics.IAdditionOperators<Vector3, Vector3, Vector3>, System.Numerics.ISubtractionOperators<Vector3, Vector3, Vector3>,
        System.Numerics.IMultiplyOperators<Vector3, float, Vector3>, System.Numerics.IDivisionOperators<Vector3, float, Vector3>
    {
        public float x;
        public float y;
        public float z;

        public Vector3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public Vector3(float v) : this(v, v, v) { }
        public Vector3(Vector2 xy, float z) : this(xy.x, xy.y, z) { }

        public static implicit operator Vector3(Vector2 v)
        {
            return new Vector3(v.x, v.y, 0f);
        }

        public float this[int index]
        {
            readonly get => index switch { 0 => x, 1 => y, 2 => z, _ => throw new IndexOutOfRangeException() };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public readonly Vector2 XY => new(x, y);
        public readonly Vector2 XZ => new(x, z);

        // ------------------------------------------------------------
        // Standard static constructors
        // ------------------------------------------------------------
        public static Vector3 Zero() => new(0f, 0f, 0f);
        public static Vector3 One() => new(1f, 1f, 1f);
        public static Vector3 UnitX() => new(1f, 0f, 0f);
        public static Vector3 UnitY() => new(0f, 1f, 0f);
        public static Vector3 UnitZ() => new(0f, 0f, 1f);
        public static Vector3 Right() => new(1f, 0f, 0f);
        public static Vector3 Left() => new(-1f, 0f, 0f);
        public static Vector3 Up() => new(0f, 1f, 0f);
        public static Vector3 Down() => new(0f, -1f, 0f);
        public static Vector3 Forward() => new(0f, 0f, 1f);
        public static Vector3 Back() => new(0f, 0f, -1f);

        // Spherical coordinates (theta = azimuth, phi = elevation)
        public static Vector3 FromSpherical(float theta, float phi)
        {
            float cosPhi = MathF.Cos(phi);
            return new Vector3(cosPhi * MathF.Cos(theta), MathF.Sin(phi), cosPhi * MathF.Sin(theta));
        }

        // Forward vector from yaw (Y) and pitch (X); roll does not change a direction
        public static Vector3 FromYawPitchRoll(float yaw, float pitch, float roll)
        {
            float cy = MathF.Cos(yaw), sy = MathF.Sin(yaw);
            float cp = MathF.Cos(pitch), sp = MathF.Sin(pitch);
            return new Vector3(cy * cp, sp, sy * cp);
        }

        // ------------------------------------------------------------
        // Operators
        // ------------------------------------------------------------
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(Vector3 v) => new(-v.x, -v.y, -v.z);
        public static Vector3 operator *(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 operator /(Vector3 a, Vector3 b) => new(a.x / b.x, a.y / b.y, a.z / b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 operator *(Vector3 v, float s) => new(v.x * s, v.y * s, v.z * s);
        public static Vector3 operator *(float s, Vector3 v) => new(v.x * s, v.y * s, v.z * s);
        public static Vector3 operator /(Vector3 v, float s) { float inv = 1.0f / s; return new(v.x * inv, v.y * inv, v.z * inv); }
        public static bool operator ==(Vector3 a, Vector3 b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);

        public readonly bool Equals(Vector3 other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector3 other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y, z);

        // ------------------------------------------------------------
        // Instance operations
        // ------------------------------------------------------------
        public readonly float LengthSquared() => x * x + y * y + z * z;
        public readonly float Length() => MathF.Sqrt(x * x + y * y + z * z);

        public readonly Vector3 Normalized()
        {
            float len = Length();
            return len > MathX.Epsilon ? this / len : new Vector3(0f, 0f, 0f);
        }

        public void Normalize() => this = Normalized();

        // Rodrigues rotation around a (not necessarily unit) axis
        public readonly Vector3 RotateAroundAxis(Vector3 axis, float angle)
        {
            float s = MathF.Sin(angle), c = MathF.Cos(angle);
            Vector3 u = axis.Normalized();
            return this * c + Cross(u, this) * s + u * Dot(u, this) * (1.0f - c);
        }

        // Row-vector affine transform (w = 1), no perspective divide
        public readonly Vector3 Transform(Matrix4x4 m) => new(
            x * m.m00 + y * m.m10 + z * m.m20 + m.m30,
            x * m.m01 + y * m.m11 + z * m.m21 + m.m31,
            x * m.m02 + y * m.m12 + z * m.m22 + m.m32);

        // Row-vector linear transform (w = 0)
        public readonly Vector3 TransformDirection(Matrix4x4 m) => new(
            x * m.m00 + y * m.m10 + z * m.m20,
            x * m.m01 + y * m.m11 + z * m.m21,
            x * m.m02 + y * m.m12 + z * m.m22);

        public readonly bool IsFinite() => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);
        public readonly bool IsZero(float epsilon = MathX.Epsilon) => Length() <= epsilon;
        public readonly bool IsEqual(Vector3 other, float epsilon = MathX.Epsilon)
            => MathF.Abs(x - other.x) <= epsilon && MathF.Abs(y - other.y) <= epsilon && MathF.Abs(z - other.z) <= epsilon;

        // ------------------------------------------------------------
        // Static operations
        // ------------------------------------------------------------
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 Cross(Vector3 a, Vector3 b) => new(
            a.y * b.z - a.z * b.y,
            a.z * b.x - a.x * b.z,
            a.x * b.y - a.y * b.x);

        public static float Distance(Vector3 a, Vector3 b) => (a - b).Length();
        public static float DistanceSquared(Vector3 a, Vector3 b) => (a - b).LengthSquared();
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        public static Vector3 LerpClamped(Vector3 a, Vector3 b, float t) => Lerp(a, b, MathX.Clamp01(t));
        public static Vector3 Min(Vector3 a, Vector3 b) => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y), MathF.Max(a.z, b.z));
        public static Vector3 Clamp(Vector3 v, Vector3 min, Vector3 max)
            => new(MathX.Clamp(v.x, min.x, max.x), MathX.Clamp(v.y, min.y, max.y), MathX.Clamp(v.z, min.z, max.z));
        public static Vector3 Abs(Vector3 v) => new(MathF.Abs(v.x), MathF.Abs(v.y), MathF.Abs(v.z));
        public static Vector3 Sign(Vector3 v) => new(MathX.Sign(v.x), MathX.Sign(v.y), MathX.Sign(v.z));
        public static Vector3 Floor(Vector3 v) => new(MathF.Floor(v.x), MathF.Floor(v.y), MathF.Floor(v.z));
        public static Vector3 Ceil(Vector3 v) => new(MathF.Ceiling(v.x), MathF.Ceiling(v.y), MathF.Ceiling(v.z));
        public static Vector3 Round(Vector3 v) => new(
            MathF.Round(v.x, MidpointRounding.AwayFromZero),
            MathF.Round(v.y, MidpointRounding.AwayFromZero),
            MathF.Round(v.z, MidpointRounding.AwayFromZero));

        public static Vector3 Reflect(Vector3 v, Vector3 normal) => v - normal * (2.0f * Dot(v, normal));

        // Refraction through a surface with relative index eta; zero on total internal reflection
        public static Vector3 Refract(Vector3 v, Vector3 normal, float eta)
        {
            float cosi = MathX.Clamp(Dot(v, normal), -1.0f, 1.0f);
            float etai = 1.0f, etat = eta;
            Vector3 n = normal;
            if (cosi < 0.0f)
                cosi = -cosi;
            else
            {
                (etai, etat) = (etat, etai);
                n = -normal;
            }
            float etaRatio = etai / etat;
            float k = 1.0f - etaRatio * etaRatio * (1.0f - cosi * cosi);
            if (k < 0.0f)
                return new Vector3(0f, 0f, 0f);
            return v * etaRatio + n * (etaRatio * cosi - MathF.Sqrt(k));
        }

        public static Vector3 Project(Vector3 v, Vector3 on)
        {
            float lenSq = on.LengthSquared();
            return lenSq > MathX.Epsilon ? on * (Dot(v, on) / lenSq) : new Vector3(0f, 0f, 0f);
        }

        public static Vector3 Reject(Vector3 v, Vector3 on) => v - Project(v, on);
        public static Vector3 ProjectOnPlane(Vector3 v, Vector3 planeNormal) => Reject(v, planeNormal);

        // Unsigned angle in [0, PI]
        public static float Angle(Vector3 a, Vector3 b)
        {
            float denom = MathF.Sqrt(a.LengthSquared() * b.LengthSquared());
            return denom < 1e-15f ? 0.0f : MathF.Acos(MathX.Clamp(Dot(a, b) / denom, -1.0f, 1.0f));
        }

        // Positive when the rotation from -> to is counter-clockwise looking down axis
        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            float angle = Angle(from, to);
            return Dot(Cross(from, to), axis) < 0.0f ? -angle : angle;
        }

        public static Vector3 ClampMagnitude(Vector3 v, float maxLength)
        {
            float lenSq = v.LengthSquared();
            return lenSq > maxLength * maxLength && lenSq > 0.0f ? v * (maxLength / MathF.Sqrt(lenSq)) : v;
        }

        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDelta)
        {
            Vector3 delta = target - current;
            float dist = delta.Length();
            return dist <= maxDelta || dist < 1e-12f ? target : current + delta * (maxDelta / dist);
        }

        // Spherical interpolation of directions: rotates a towards b and interpolates the length
        public static Vector3 Slerp(Vector3 a, Vector3 b, float t)
        {
            float lenA = a.Length(), lenB = b.Length();
            if (lenA < 1e-12f || lenB < 1e-12f)
                return Lerp(a, b, t);
            Vector3 na = a / lenA, nb = b / lenB;
            float d = MathX.Clamp(Dot(na, nb), -1.0f, 1.0f);
            float theta = MathF.Acos(d);
            float len = MathX.Lerp(lenA, lenB, t);
            if (theta < 1e-5f)
                return Lerp(na, nb, t).Normalized() * len;
            Vector3 ortho;
            if (theta > MathX.PI - 1e-5f)
            {
                Vector3 helper = MathF.Abs(na.x) < 0.9f ? new Vector3(1f, 0f, 0f) : new Vector3(0f, 1f, 0f);
                ortho = Cross(helper, na).Normalized();
            }
            else
                ortho = (nb - na * d).Normalized();
            float angle = theta * t;
            return (na * MathF.Cos(angle) + ortho * MathF.Sin(angle)) * len;
        }

        // Rotates current towards target by at most maxRadians and changes length by at most maxMagnitudeDelta
        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadians, float maxMagnitudeDelta)
        {
            float lenA = current.Length(), lenB = target.Length();
            float len = MathX.MoveTowards(lenA, lenB, maxMagnitudeDelta);
            if (lenA < 1e-12f || lenB < 1e-12f)
                return MoveTowards(current, target, maxMagnitudeDelta);
            float angle = Angle(current, target);
            if (angle < 1e-6f)
                return target.Normalized() * len;
            float t = MathF.Min(1.0f, maxRadians / angle);
            return Slerp(current / lenA, target / lenB, t) * len;
        }

        // Makes normal unit length and tangent unit length and perpendicular to it
        public static void OrthoNormalize(ref Vector3 normal, ref Vector3 tangent)
        {
            normal.Normalize();
            tangent = Reject(tangent, normal);
            if (tangent.LengthSquared() < 1e-12f)
            {
                OrthonormalBasis(normal, out tangent, out _);
                return;
            }
            tangent.Normalize();
        }

        // Tangent and bitangent for a unit normal (Duff et al. 2017)
        public static void OrthonormalBasis(Vector3 n, out Vector3 tangent, out Vector3 bitangent)
        {
            float sign = MathF.CopySign(1.0f, n.z);
            float a = -1.0f / (sign + n.z);
            float b = n.x * n.y * a;
            tangent = new Vector3(1.0f + sign * n.x * n.x * a, sign * b, -sign * n.x);
            bitangent = new Vector3(b, sign + n.y * n.y * a, -n.y);
        }

        // ------------------------------------------------------------
        // Formatting
        // ------------------------------------------------------------
        public override readonly string ToString() => ToString(null, null);
        public readonly string ToString(string? format, IFormatProvider? provider = null)
            => MathFormat.Format(nameof(Vector3), format, provider, [x, y, z]);

        public static bool TryParse(ReadOnlySpan<char> text, out Vector3 value, IFormatProvider? provider = null)
        {
            Span<float> c = stackalloc float[3];
            bool ok = MathFormat.TryParse(text, c, provider);
            value = ok ? new Vector3(c[0], c[1], c[2]) : default;
            return ok;
        }

        public static Vector3 Parse(ReadOnlySpan<char> text, IFormatProvider? provider = null)
            => TryParse(text, out Vector3 v, provider) ? v : throw new FormatException($"Invalid Vector3: '{text.ToString()}'");
    }

    internal static partial class NativeVec3
    {
        private const string DLL = "xgScriptNative";

        // Arithmetic
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Add")]
        [SuppressGCTransition]
        public static partial Vector3 Add(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Sub")]
        [SuppressGCTransition]
        public static partial Vector3 Sub(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_MulScalar")]
        [SuppressGCTransition]
        public static partial Vector3 MulScalar(ref Vector3 v, float s);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_DivScalar")]
        [SuppressGCTransition]
        public static partial Vector3 DivScalar(ref Vector3 v, float s);

        // Vector math
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Length")]
        [SuppressGCTransition]
        public static partial float Length(ref Vector3 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_LengthSquared")]
        [SuppressGCTransition]
        public static partial float LengthSquared(ref Vector3 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Normalized")]
        [SuppressGCTransition]
        public static partial Vector3 Normalized(ref Vector3 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Dot")]
        [SuppressGCTransition]
        public static partial float Dot(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Cross")]
        [SuppressGCTransition]
        public static partial Vector3 Cross(ref Vector3 a, ref Vector3 b);

        // Distance
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Distance")]
        [SuppressGCTransition]
        public static partial float Distance(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_DistanceSquared")]
        [SuppressGCTransition]
        public static partial float DistanceSquared(ref Vector3 a, ref Vector3 b);

        // Lerp / Min / Max / Clamp
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Lerp")]
        [SuppressGCTransition]
        public static partial Vector3 Lerp(ref Vector3 a, ref Vector3 b, float t);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Min")]
        [SuppressGCTransition]
        public static partial Vector3 Min(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Max")]
        [SuppressGCTransition]
        public static partial Vector3 Max(ref Vector3 a, ref Vector3 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Clamp")]
        [SuppressGCTransition]
        public static partial Vector3 Clamp(ref Vector3 v, ref Vector3 min, ref Vector3 max);

        // Transform
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_Transform")]
        [SuppressGCTransition]
        public static partial Vector3 Transform(ref Vector3 v, ref Matrix4x4 m);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_TransformDirection")]
        [SuppressGCTransition]
        public static partial Vector3 TransformDirection(ref Vector3 v, ref Matrix4x4 m);

        // Utility
        [LibraryImport(DLL, EntryPoint = "XG_Vec3_IsZero")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsZero(ref Vector3 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec3_IsEqual")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsEqual(ref Vector3 a, ref Vector3 b, float epsilon);
    }

    // Instance-style helpers kept for existing callers; every one is pure C#
    public static class Vec3Extensions
    {
        public static Vector3 Add(this Vector3 a, Vector3 b) => a + b;
        public static Vector3 Sub(this Vector3 a, Vector3 b) => a - b;
        public static Vector3 Mul(this Vector3 v, float s) => v * s;
        public static Vector3 Div(this Vector3 v, float s) => v / s;
        public static float Dot(this Vector3 a, Vector3 b) => Vector3.Dot(a, b);
        public static Vector3 Cross(this Vector3 a, Vector3 b) => Vector3.Cross(a, b);
        public static float Distance(this Vector3 a, Vector3 b) => Vector3.Distance(a, b);
        public static float DistanceSquared(this Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b);
        public static Vector3 Lerp(this Vector3 a, Vector3 b, float t) => Vector3.Lerp(a, b, t);
        public static Vector3 Min(this Vector3 a, Vector3 b) => Vector3.Min(a, b);
        public static Vector3 Max(this Vector3 a, Vector3 b) => Vector3.Max(a, b);
        public static Vector3 Clamp(this Vector3 v, Vector3 min, Vector3 max) => Vector3.Clamp(v, min, max);
    }
}
