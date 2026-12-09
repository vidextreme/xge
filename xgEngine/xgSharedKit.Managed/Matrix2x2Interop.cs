// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgMat2x2.h: 2D rotation/scale (row vectors, v * M). Pure C#.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix2x2 : IEquatable<Matrix2x2>
    {
        public float m00, m01;
        public float m10, m11;

        public Matrix2x2(float m00, float m01, float m10, float m11)
        {
            this.m00 = m00;
            this.m01 = m01;
            this.m10 = m10;
            this.m11 = m11;
        }

        public static Matrix2x2 Identity => new(1f, 0f, 0f, 1f);
        public static Matrix2x2 Zero => new(0f, 0f, 0f, 0f);

        public readonly Vector2 Row(int i) => i == 0 ? new Vector2(m00, m01) : new Vector2(m10, m11);
        public readonly Vector2 Column(int j) => j == 0 ? new Vector2(m00, m10) : new Vector2(m01, m11);

        public static Matrix2x2 operator *(Matrix2x2 a, Matrix2x2 b) => new(
            a.m00 * b.m00 + a.m01 * b.m10, a.m00 * b.m01 + a.m01 * b.m11,
            a.m10 * b.m00 + a.m11 * b.m10, a.m10 * b.m01 + a.m11 * b.m11);

        public static Matrix2x2 operator *(Matrix2x2 m, float s) => new(m.m00 * s, m.m01 * s, m.m10 * s, m.m11 * s);
        public static Matrix2x2 operator +(Matrix2x2 a, Matrix2x2 b) => new(a.m00 + b.m00, a.m01 + b.m01, a.m10 + b.m10, a.m11 + b.m11);
        public static Matrix2x2 operator -(Matrix2x2 a, Matrix2x2 b) => new(a.m00 - b.m00, a.m01 - b.m01, a.m10 - b.m10, a.m11 - b.m11);
        public static Vector2 operator *(Vector2 v, Matrix2x2 m) => m.Transform(v);
        public static bool operator ==(Matrix2x2 a, Matrix2x2 b) => a.m00 == b.m00 && a.m01 == b.m01 && a.m10 == b.m10 && a.m11 == b.m11;
        public static bool operator !=(Matrix2x2 a, Matrix2x2 b) => !(a == b);

        public readonly bool Equals(Matrix2x2 other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Matrix2x2 other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(m00, m01, m10, m11);

        // v * M
        public readonly Vector2 Transform(Vector2 v) => new(v.x * m00 + v.y * m10, v.x * m01 + v.y * m11);

        public readonly Matrix2x2 Transposed() => new(m00, m10, m01, m11);
        public readonly float Determinant() => m00 * m11 - m01 * m10;
        public readonly float Trace() => m00 + m11;

        // False (and identity) when singular
        public readonly bool TryInverse(out Matrix2x2 result)
        {
            float det = Determinant();
            if (MathF.Abs(det) < 1e-12f)
            {
                result = Identity;
                return false;
            }
            float inv = 1f / det;
            result = new Matrix2x2(m11 * inv, -m01 * inv, -m10 * inv, m00 * inv);
            return true;
        }

        // Identity when singular
        public readonly Matrix2x2 Inverse()
        {
            TryInverse(out Matrix2x2 r);
            return r;
        }

        // Counter-clockwise rotation by radians (same as Vector2.Rotate)
        public static Matrix2x2 Rotation(float radians)
        {
            float c = MathF.Cos(radians), s = MathF.Sin(radians);
            return new Matrix2x2(c, s, -s, c);
        }

        public readonly float ToAngle() => MathF.Atan2(m01, m00);

        public static Matrix2x2 Scaling(Vector2 s) => new(s.x, 0f, 0f, s.y);

        // M[i][j] = a[i] * b[j]
        public static Matrix2x2 OuterProduct(Vector2 a, Vector2 b) => new(a.x * b.x, a.x * b.y, a.y * b.x, a.y * b.y);

        public readonly bool IsEqual(Matrix2x2 o, float epsilon = MathX.Epsilon)
            => MathF.Abs(m00 - o.m00) <= epsilon && MathF.Abs(m01 - o.m01) <= epsilon &&
               MathF.Abs(m10 - o.m10) <= epsilon && MathF.Abs(m11 - o.m11) <= epsilon;

        public override readonly string ToString() => $"Matrix2x2(({m00:F4}, {m01:F4}), ({m10:F4}, {m11:F4}))";
    }
}
