// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgVec3d.h: double-precision positions for large worlds, with
// helpers to rebase them to float offsets from a floating origin. 24 bytes, matches C++.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vector3d : IEquatable<Vector3d>
    {
        public double x, y, z;

        public Vector3d(double x, double y, double z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public Vector3d(double v) : this(v, v, v) { }

        public static explicit operator Vector3d(Vector3 v) => new(v.x, v.y, v.z);
        public static explicit operator Vector3(Vector3d v) => v.ToVector3();

        public static Vector3d Zero => new(0.0);
        public static Vector3d One => new(1.0);

        public static Vector3d operator +(Vector3d a, Vector3d b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3d operator -(Vector3d a, Vector3d b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3d operator +(Vector3d a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3d operator -(Vector3d a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3d operator *(Vector3d a, Vector3d b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3d operator *(Vector3d v, double s) => new(v.x * s, v.y * s, v.z * s);
        public static Vector3d operator *(double s, Vector3d v) => new(v.x * s, v.y * s, v.z * s);
        public static Vector3d operator /(Vector3d v, double s) => new(v.x / s, v.y / s, v.z / s);
        public static Vector3d operator -(Vector3d v) => new(-v.x, -v.y, -v.z);
        public static bool operator ==(Vector3d a, Vector3d b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public static bool operator !=(Vector3d a, Vector3d b) => !(a == b);

        public readonly bool Equals(Vector3d other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector3d other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y, z);

        public readonly double LengthSquared() => x * x + y * y + z * z;
        public readonly double Length() => Math.Sqrt(LengthSquared());

        public readonly Vector3d Normalized()
        {
            double len = Length();
            return len > 1e-15 ? this / len : default;
        }

        public static double Dot(Vector3d a, Vector3d b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3d Cross(Vector3d a, Vector3d b) => new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static double Distance(Vector3d a, Vector3d b) => (a - b).Length();
        public static double DistanceSquared(Vector3d a, Vector3d b) => (a - b).LengthSquared();
        public static Vector3d Lerp(Vector3d a, Vector3d b, double t) => a + (b - a) * t;
        public static Vector3d Min(Vector3d a, Vector3d b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vector3d Max(Vector3d a, Vector3d b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));

        // Narrowing conversion (loses precision far from the origin)
        public readonly Vector3 ToVector3() => new((float)x, (float)y, (float)z);

        // Float offset of this absolute position from origin (precise while the two are close)
        public readonly Vector3 ToRelative(Vector3d origin) => (this - origin).ToVector3();
        public static Vector3d FromRelative(Vector3d origin, Vector3 offset) => origin + offset;

        // Snaps an origin to a grid of cellSize (rebasing in steps keeps origin shifts rare)
        public static Vector3d SnapOrigin(Vector3d position, double cellSize) => new(
            Math.Floor(position.x / cellSize + 0.5) * cellSize,
            Math.Floor(position.y / cellSize + 0.5) * cellSize,
            Math.Floor(position.z / cellSize + 0.5) * cellSize);

        public override readonly string ToString() => $"Vector3d({x:F6}, {y:F6}, {z:F6})";
    }
}
