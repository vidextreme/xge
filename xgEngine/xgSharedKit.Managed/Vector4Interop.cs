// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgVec4.h, pure C#.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vector4 : IEquatable<Vector4>, IFormattable,
        System.Numerics.IAdditionOperators<Vector4, Vector4, Vector4>, System.Numerics.ISubtractionOperators<Vector4, Vector4, Vector4>,
        System.Numerics.IMultiplyOperators<Vector4, float, Vector4>, System.Numerics.IDivisionOperators<Vector4, float, Vector4>
    {
        public float x;
        public float y;
        public float z;
        public float w;

        public Vector4(float x, float y, float z, float w)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.w = w;
        }

        public Vector4(float v) : this(v, v, v, v) { }
        public Vector4(Vector3 xyz, float w) : this(xyz.x, xyz.y, xyz.z, w) { }
        public Vector4(Vector2 xy, float z, float w) : this(xy.x, xy.y, z, w) { }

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

        public readonly Vector3 XYZ => new(x, y, z);
        public readonly Vector2 XY => new(x, y);

        public static Vector4 Zero() => new(0f, 0f, 0f, 0f);
        public static Vector4 One() => new(1f, 1f, 1f, 1f);
        public static Vector4 UnitX() => new(1f, 0f, 0f, 0f);
        public static Vector4 UnitY() => new(0f, 1f, 0f, 0f);
        public static Vector4 UnitZ() => new(0f, 0f, 1f, 0f);
        public static Vector4 UnitW() => new(0f, 0f, 0f, 1f);
        public static Vector4 Point(Vector3 p) => new(p, 1f);
        public static Vector4 Direction(Vector3 d) => new(d, 0f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public static Vector4 operator -(Vector4 v) => new(-v.x, -v.y, -v.z, -v.w);
        public static Vector4 operator *(Vector4 a, Vector4 b) => new(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
        public static Vector4 operator /(Vector4 a, Vector4 b) => new(a.x / b.x, a.y / b.y, a.z / b.z, a.w / b.w);
        public static Vector4 operator *(Vector4 v, float s) => new(v.x * s, v.y * s, v.z * s, v.w * s);
        public static Vector4 operator *(float s, Vector4 v) => new(v.x * s, v.y * s, v.z * s, v.w * s);
        public static Vector4 operator /(Vector4 v, float s) { float inv = 1.0f / s; return v * inv; }
        public static bool operator ==(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        public static bool operator !=(Vector4 a, Vector4 b) => !(a == b);

        public readonly bool Equals(Vector4 other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector4 other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y, z, w);

        public readonly float LengthSquared() => x * x + y * y + z * z + w * w;
        public readonly float Length() => MathF.Sqrt(LengthSquared());

        public readonly Vector4 Normalized()
        {
            float len = Length();
            return len > MathX.Epsilon ? this / len : new Vector4(0f);
        }

        public void Normalize() => this = Normalized();

        // Row-vector transform v * M
        public readonly Vector4 Transform(Matrix4x4 m) => new(
            x * m.m00 + y * m.m10 + z * m.m20 + w * m.m30,
            x * m.m01 + y * m.m11 + z * m.m21 + w * m.m31,
            x * m.m02 + y * m.m12 + z * m.m22 + w * m.m32,
            x * m.m03 + y * m.m13 + z * m.m23 + w * m.m33);

        // xyz / w
        public readonly Vector3 PerspectiveDivide()
        {
            float inv = MathF.Abs(w) > 1e-20f ? 1.0f / w : 0.0f;
            return new Vector3(x * inv, y * inv, z * inv);
        }

        public readonly bool IsFinite() => float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) && float.IsFinite(w);
        public readonly bool IsZero(float epsilon = MathX.Epsilon) => Length() <= epsilon;
        public readonly bool IsEqual(Vector4 o, float epsilon = MathX.Epsilon)
            => MathF.Abs(x - o.x) <= epsilon && MathF.Abs(y - o.y) <= epsilon && MathF.Abs(z - o.z) <= epsilon && MathF.Abs(w - o.w) <= epsilon;

        public static float Dot(Vector4 a, Vector4 b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
        public static float Distance(Vector4 a, Vector4 b) => (a - b).Length();
        public static float DistanceSquared(Vector4 a, Vector4 b) => (a - b).LengthSquared();
        public static Vector4 Lerp(Vector4 a, Vector4 b, float t) => a + (b - a) * t;
        public static Vector4 LerpClamped(Vector4 a, Vector4 b, float t) => Lerp(a, b, MathX.Clamp01(t));
        public static Vector4 Min(Vector4 a, Vector4 b) => new(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Min(a.z, b.z), MathF.Min(a.w, b.w));
        public static Vector4 Max(Vector4 a, Vector4 b) => new(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y), MathF.Max(a.z, b.z), MathF.Max(a.w, b.w));
        public static Vector4 Clamp(Vector4 v, Vector4 min, Vector4 max) => Min(Max(v, min), max);
        public static Vector4 Abs(Vector4 v) => new(MathF.Abs(v.x), MathF.Abs(v.y), MathF.Abs(v.z), MathF.Abs(v.w));
        public static Vector4 Floor(Vector4 v) => new(MathF.Floor(v.x), MathF.Floor(v.y), MathF.Floor(v.z), MathF.Floor(v.w));
        public static Vector4 Ceil(Vector4 v) => new(MathF.Ceiling(v.x), MathF.Ceiling(v.y), MathF.Ceiling(v.z), MathF.Ceiling(v.w));
        public static Vector4 Round(Vector4 v) => new(
            MathF.Round(v.x, MidpointRounding.AwayFromZero), MathF.Round(v.y, MidpointRounding.AwayFromZero),
            MathF.Round(v.z, MidpointRounding.AwayFromZero), MathF.Round(v.w, MidpointRounding.AwayFromZero));

        public static Vector4 Project(Vector4 v, Vector4 on)
        {
            float lenSq = on.LengthSquared();
            return lenSq > MathX.Epsilon ? on * (Dot(v, on) / lenSq) : new Vector4(0f);
        }

        public static Vector4 MoveTowards(Vector4 current, Vector4 target, float maxDelta)
        {
            Vector4 delta = target - current;
            float dist = delta.Length();
            return dist <= maxDelta || dist < 1e-12f ? target : current + delta * (maxDelta / dist);
        }

        public override readonly string ToString() => ToString(null, null);
        public readonly string ToString(string? format, IFormatProvider? provider = null)
            => MathFormat.Format(nameof(Vector4), format, provider, [x, y, z, w]);

        public static bool TryParse(ReadOnlySpan<char> text, out Vector4 value, IFormatProvider? provider = null)
        {
            Span<float> c = stackalloc float[4];
            bool ok = MathFormat.TryParse(text, c, provider);
            value = ok ? new Vector4(c[0], c[1], c[2], c[3]) : default;
            return ok;
        }

        public static Vector4 Parse(ReadOnlySpan<char> text, IFormatProvider? provider = null)
            => TryParse(text, out Vector4 v, provider) ? v : throw new FormatException($"Invalid Vector4: '{text.ToString()}'");
    }
}
