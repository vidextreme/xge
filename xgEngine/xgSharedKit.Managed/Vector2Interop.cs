// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgVec2.h. All operations are pure C#; NativeVec2 binds the
// XG_Vec2_* exports, kept as the reference the verify suite compares against.

namespace xg.math
{
    // 8 bytes, matches C++ Vec2 (alignas(4)). No padding: an 8-byte struct is returned
    // in a register by native code, a 16-byte one through a hidden pointer.
    [StructLayout(LayoutKind.Sequential)]
    public struct Vector2 : IEquatable<Vector2>, IFormattable,
        System.Numerics.IAdditionOperators<Vector2, Vector2, Vector2>, System.Numerics.ISubtractionOperators<Vector2, Vector2, Vector2>,
        System.Numerics.IMultiplyOperators<Vector2, float, Vector2>, System.Numerics.IDivisionOperators<Vector2, float, Vector2>
    {
        public float x;
        public float y;

        public Vector2(float x, float y)
        {
            this.x = x;
            this.y = y;
        }

        public Vector2(float v) : this(v, v) { }

        public static implicit operator Vector2(Vector3 v)
        {
            return new Vector2(v.x, v.y);
        }

        public float this[int index]
        {
            readonly get => index switch { 0 => x, 1 => y, _ => throw new IndexOutOfRangeException() };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        // ------------------------------------------------------------
        // Standard static constructors
        // ------------------------------------------------------------
        public static Vector2 Zero() => new(0f, 0f);
        public static Vector2 One() => new(1f, 1f);
        public static Vector2 UnitX() => new(1f, 0f);
        public static Vector2 UnitY() => new(0f, 1f);
        public static Vector2 Up() => new(0f, 1f);
        public static Vector2 Down() => new(0f, -1f);
        public static Vector2 Left() => new(-1f, 0f);
        public static Vector2 Right() => new(1f, 0f);

        public static Vector2 FromAngle(float radians) => new(MathF.Cos(radians), MathF.Sin(radians));
        public static Vector2 FromPolar(float radius, float angle) => new(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);

        // ------------------------------------------------------------
        // Operators
        // ------------------------------------------------------------
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.x + b.x, a.y + b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.x - b.x, a.y - b.y);
        public static Vector2 operator -(Vector2 v) => new(-v.x, -v.y);
        public static Vector2 operator *(Vector2 a, Vector2 b) => new(a.x * b.x, a.y * b.y);
        public static Vector2 operator /(Vector2 a, Vector2 b) => new(a.x / b.x, a.y / b.y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector2 operator *(Vector2 v, float s) => new(v.x * s, v.y * s);
        public static Vector2 operator *(float s, Vector2 v) => new(v.x * s, v.y * s);
        public static Vector2 operator /(Vector2 v, float s) { float inv = 1.0f / s; return new(v.x * inv, v.y * inv); }
        public static bool operator ==(Vector2 a, Vector2 b) => a.x == b.x && a.y == b.y;
        public static bool operator !=(Vector2 a, Vector2 b) => !(a == b);

        public readonly bool Equals(Vector2 other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector2 other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y);

        // ------------------------------------------------------------
        // Instance operations
        // ------------------------------------------------------------
        public readonly float LengthSquared() => x * x + y * y;
        public readonly float Length() => MathF.Sqrt(x * x + y * y);

        public readonly Vector2 Normalized()
        {
            float len = Length();
            return len > MathX.Epsilon ? this / len : new Vector2(0f, 0f);
        }

        public void Normalize() => this = Normalized();

        // 90 degrees counter-clockwise / clockwise
        public readonly Vector2 Perpendicular() => new(-y, x);
        public readonly Vector2 PerpendicularCW() => new(y, -x);

        // Counter-clockwise rotation by radians
        public readonly Vector2 Rotate(float radians)
        {
            float c = MathF.Cos(radians), s = MathF.Sin(radians);
            return new Vector2(x * c - y * s, x * s + y * c);
        }

        public readonly void ToPolar(out float radius, out float angle)
        {
            radius = Length();
            angle = MathF.Atan2(y, x);
        }

        public readonly bool IsFinite() => float.IsFinite(x) && float.IsFinite(y);
        public readonly bool IsZero(float epsilon = MathX.Epsilon) => MathF.Abs(x) < epsilon && MathF.Abs(y) < epsilon;
        public readonly bool IsEqual(Vector2 other, float epsilon = MathX.Epsilon) => MathF.Abs(x - other.x) <= epsilon && MathF.Abs(y - other.y) <= epsilon;

        // ------------------------------------------------------------
        // Static operations
        // ------------------------------------------------------------
        public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;

        // z of the 3D cross product (signed parallelogram area)
        public static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        public static float Distance(Vector2 a, Vector2 b) => (a - b).Length();
        public static float DistanceSquared(Vector2 a, Vector2 b) => (a - b).LengthSquared();
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        public static Vector2 LerpClamped(Vector2 a, Vector2 b, float t) => Lerp(a, b, MathX.Clamp01(t));
        public static Vector2 Min(Vector2 a, Vector2 b) => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y));
        public static Vector2 Max(Vector2 a, Vector2 b) => new(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y));
        public static Vector2 Clamp(Vector2 v, Vector2 min, Vector2 max) => new(MathX.Clamp(v.x, min.x, max.x), MathX.Clamp(v.y, min.y, max.y));
        public static Vector2 Abs(Vector2 v) => new(MathF.Abs(v.x), MathF.Abs(v.y));
        public static Vector2 Sign(Vector2 v) => new(MathX.Sign(v.x), MathX.Sign(v.y));
        public static Vector2 Floor(Vector2 v) => new(MathF.Floor(v.x), MathF.Floor(v.y));
        public static Vector2 Ceil(Vector2 v) => new(MathF.Ceiling(v.x), MathF.Ceiling(v.y));
        public static Vector2 Round(Vector2 v) => new(MathF.Round(v.x, MidpointRounding.AwayFromZero), MathF.Round(v.y, MidpointRounding.AwayFromZero));
        public static Vector2 Reflect(Vector2 v, Vector2 normal) => v - normal * (2.0f * Dot(v, normal));

        public static Vector2 Project(Vector2 v, Vector2 on)
        {
            float lenSq = on.LengthSquared();
            return lenSq > MathX.Epsilon ? on * (Dot(v, on) / lenSq) : new Vector2(0f, 0f);
        }

        public static Vector2 Reject(Vector2 v, Vector2 on) => v - Project(v, on);

        // Unsigned angle in [0, PI]
        public static float Angle(Vector2 a, Vector2 b)
        {
            float denom = MathF.Sqrt(a.LengthSquared() * b.LengthSquared());
            return denom < 1e-15f ? 0.0f : MathF.Acos(MathX.Clamp(Dot(a, b) / denom, -1.0f, 1.0f));
        }

        // Signed angle from a to b in (-PI, PI], counter-clockwise positive
        public static float SignedAngle(Vector2 a, Vector2 b) => MathF.Atan2(Cross(a, b), Dot(a, b));

        public static Vector2 ClampMagnitude(Vector2 v, float maxLength)
        {
            float lenSq = v.LengthSquared();
            return lenSq > maxLength * maxLength && lenSq > 0.0f ? v * (maxLength / MathF.Sqrt(lenSq)) : v;
        }

        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDelta)
        {
            Vector2 delta = target - current;
            float dist = delta.Length();
            return dist <= maxDelta || dist < 1e-12f ? target : current + delta * (maxDelta / dist);
        }

        // ------------------------------------------------------------
        // Formatting
        // ------------------------------------------------------------
        public override readonly string ToString() => ToString(null, null);
        public readonly string ToString(string? format, IFormatProvider? provider = null)
            => MathFormat.Format(nameof(Vector2), format, provider, [x, y]);

        public static bool TryParse(ReadOnlySpan<char> text, out Vector2 value, IFormatProvider? provider = null)
        {
            Span<float> c = stackalloc float[2];
            bool ok = MathFormat.TryParse(text, c, provider);
            value = ok ? new Vector2(c[0], c[1]) : default;
            return ok;
        }

        public static Vector2 Parse(ReadOnlySpan<char> text, IFormatProvider? provider = null)
            => TryParse(text, out Vector2 v, provider) ? v : throw new FormatException($"Invalid Vector2: '{text.ToString()}'");
    }

    internal static partial class NativeVec2
    {
        private const string DLL = "xgScriptNative";

        // Arithmetic
        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Add")]
        [SuppressGCTransition]
        public static partial Vector2 Add(ref Vector2 a, ref Vector2 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Sub")]
        [SuppressGCTransition]
        public static partial Vector2 Sub(ref Vector2 a, ref Vector2 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_MulScalar")]
        [SuppressGCTransition]
        public static partial Vector2 MulScalar(ref Vector2 v, float s);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_DivScalar")]
        [SuppressGCTransition]
        public static partial Vector2 DivScalar(ref Vector2 v, float s);

        // Vector math
        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Length")]
        [SuppressGCTransition]
        public static partial float Length(ref Vector2 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_LengthSquared")]
        [SuppressGCTransition]
        public static partial float LengthSquared(ref Vector2 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Normalized")]
        [SuppressGCTransition]
        public static partial Vector2 Normalized(ref Vector2 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Dot")]
        [SuppressGCTransition]
        public static partial float Dot(ref Vector2 a, ref Vector2 b);

        // Distance
        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Distance")]
        [SuppressGCTransition]
        public static partial float Distance(ref Vector2 a, ref Vector2 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_DistanceSquared")]
        [SuppressGCTransition]
        public static partial float DistanceSquared(ref Vector2 a, ref Vector2 b);

        // Lerp / Min / Max / Clamp
        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Lerp")]
        [SuppressGCTransition]
        public static partial Vector2 Lerp(ref Vector2 a, ref Vector2 b, float t);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Min")]
        [SuppressGCTransition]
        public static partial Vector2 Min(ref Vector2 a, ref Vector2 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Max")]
        [SuppressGCTransition]
        public static partial Vector2 Max(ref Vector2 a, ref Vector2 b);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_Clamp")]
        [SuppressGCTransition]
        public static partial Vector2 Clamp(ref Vector2 v, ref Vector2 min, ref Vector2 max);

        // Utility
        [LibraryImport(DLL, EntryPoint = "XG_Vec2_IsZero")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsZero(ref Vector2 v);

        [LibraryImport(DLL, EntryPoint = "XG_Vec2_IsEqual")]
        [SuppressGCTransition]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool IsEqual(ref Vector2 a, ref Vector2 b, float epsilon);
    }

    // Instance-style helpers kept for existing callers; every one is pure C#
    public static class Vec2Extensions
    {
        public static Vector2 Add(this Vector2 a, Vector2 b) => a + b;
        public static Vector2 Sub(this Vector2 a, Vector2 b) => a - b;
        public static Vector2 Mul(this Vector2 v, float s) => v * s;
        public static Vector2 Div(this Vector2 v, float s) => v / s;
        public static float Dot(this Vector2 a, Vector2 b) => Vector2.Dot(a, b);
        public static float Distance(this Vector2 a, Vector2 b) => Vector2.Distance(a, b);
        public static float DistanceSquared(this Vector2 a, Vector2 b) => Vector2.DistanceSquared(a, b);
        public static Vector2 Lerp(this Vector2 a, Vector2 b, float t) => Vector2.Lerp(a, b, t);
        public static Vector2 Min(this Vector2 a, Vector2 b) => Vector2.Min(a, b);
        public static Vector2 Max(this Vector2 a, Vector2 b) => Vector2.Max(a, b);
        public static Vector2 Clamp(this Vector2 v, Vector2 min, Vector2 max) => Vector2.Clamp(v, min, max);
    }
}
