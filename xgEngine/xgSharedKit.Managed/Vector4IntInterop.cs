// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// Managed mirrors of xgBase/math/xgVec4Int.h: Vector4Int, Vector2UInt, Vector3UInt (grids,
// voxels, compute dispatch) and component-wise comparisons for the vector types. Pure C#.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vector4Int : IEquatable<Vector4Int>
    {
        public int x, y, z, w;

        public Vector4Int(int x, int y, int z, int w)
        {
            this.x = x;
            this.y = y;
            this.z = z;
            this.w = w;
        }

        public Vector4Int(int v) : this(v, v, v, v) { }

        public int this[int index]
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

        public static Vector4Int Zero => new(0);
        public static Vector4Int One => new(1);

        public static Vector4Int operator +(Vector4Int a, Vector4Int b) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        public static Vector4Int operator -(Vector4Int a, Vector4Int b) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public static Vector4Int operator *(Vector4Int a, Vector4Int b) => new(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
        public static Vector4Int operator *(Vector4Int v, int s) => new(v.x * s, v.y * s, v.z * s, v.w * s);
        public static Vector4Int operator /(Vector4Int v, int s) => new(v.x / s, v.y / s, v.z / s, v.w / s);
        public static Vector4Int operator -(Vector4Int v) => new(-v.x, -v.y, -v.z, -v.w);
        public static bool operator ==(Vector4Int a, Vector4Int b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;
        public static bool operator !=(Vector4Int a, Vector4Int b) => !(a == b);

        public readonly bool Equals(Vector4Int other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector4Int other && this == other;
        public override readonly int GetHashCode() => unchecked((int)Hash());

        // Same hash as xg::Vec4Int::Hash()
        public readonly uint Hash() => unchecked((uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u ^ (uint)w * 2654435761u);

        public readonly int LengthSquared() => x * x + y * y + z * z + w * w;
        public readonly Vector4 ToVector4() => new(x, y, z, w);
        public readonly Vector3Int XYZ => new(x, y, z);

        public readonly Vector4Int FloorDiv(int d) => new(Vector2Int.FloorDiv(x, d), Vector2Int.FloorDiv(y, d), Vector2Int.FloorDiv(z, d), Vector2Int.FloorDiv(w, d));
        public readonly Vector4Int FloorMod(int d) => this - FloorDiv(d) * d;

        public static Vector4Int Min(Vector4Int a, Vector4Int b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z), Math.Min(a.w, b.w));
        public static Vector4Int Max(Vector4Int a, Vector4Int b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z), Math.Max(a.w, b.w));
        public static Vector4Int Abs(Vector4Int v) => new(Math.Abs(v.x), Math.Abs(v.y), Math.Abs(v.z), Math.Abs(v.w));
        public static Vector4Int Clamp(Vector4Int v, Vector4Int lo, Vector4Int hi) => Min(Max(v, lo), hi);
        public static Vector4Int FloorToInt(Vector4 v) => new((int)MathF.Floor(v.x), (int)MathF.Floor(v.y), (int)MathF.Floor(v.z), (int)MathF.Floor(v.w));
        public static Vector4Int RoundToInt(Vector4 v) => new(MathX.RoundToInt(v.x), MathX.RoundToInt(v.y), MathX.RoundToInt(v.z), MathX.RoundToInt(v.w));

        public override readonly string ToString() => $"Vector4Int({x}, {y}, {z}, {w})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector2UInt : IEquatable<Vector2UInt>
    {
        public uint x, y;

        public Vector2UInt(uint x, uint y)
        {
            this.x = x;
            this.y = y;
        }

        public static Vector2UInt Zero => new(0u, 0u);
        public static Vector2UInt One => new(1u, 1u);

        public static Vector2UInt operator +(Vector2UInt a, Vector2UInt b) => new(a.x + b.x, a.y + b.y);
        public static Vector2UInt operator -(Vector2UInt a, Vector2UInt b) => new(a.x - b.x, a.y - b.y);
        public static Vector2UInt operator *(Vector2UInt a, Vector2UInt b) => new(a.x * b.x, a.y * b.y);
        public static Vector2UInt operator *(Vector2UInt v, uint s) => new(v.x * s, v.y * s);
        public static Vector2UInt operator /(Vector2UInt v, uint s) => new(v.x / s, v.y / s);
        public static bool operator ==(Vector2UInt a, Vector2UInt b) => a.x == b.x && a.y == b.y;
        public static bool operator !=(Vector2UInt a, Vector2UInt b) => !(a == b);

        public readonly bool Equals(Vector2UInt other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector2UInt other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y);

        public readonly ulong Product() => (ulong)x * y;
        public readonly Vector2 ToVector2() => new(x, y);

        // Groups of size group needed to cover count (compute dispatch)
        public static Vector2UInt DivideRoundUp(Vector2UInt count, Vector2UInt group)
            => new((count.x + group.x - 1u) / group.x, (count.y + group.y - 1u) / group.y);

        public static Vector2UInt Min(Vector2UInt a, Vector2UInt b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y));
        public static Vector2UInt Max(Vector2UInt a, Vector2UInt b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y));

        public override readonly string ToString() => $"Vector2UInt({x}, {y})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector3UInt : IEquatable<Vector3UInt>
    {
        public uint x, y, z;

        public Vector3UInt(uint x, uint y, uint z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public static Vector3UInt Zero => new(0u, 0u, 0u);
        public static Vector3UInt One => new(1u, 1u, 1u);

        public static Vector3UInt operator +(Vector3UInt a, Vector3UInt b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3UInt operator -(Vector3UInt a, Vector3UInt b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3UInt operator *(Vector3UInt a, Vector3UInt b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3UInt operator *(Vector3UInt v, uint s) => new(v.x * s, v.y * s, v.z * s);
        public static Vector3UInt operator /(Vector3UInt v, uint s) => new(v.x / s, v.y / s, v.z / s);
        public static bool operator ==(Vector3UInt a, Vector3UInt b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public static bool operator !=(Vector3UInt a, Vector3UInt b) => !(a == b);

        public readonly bool Equals(Vector3UInt other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Vector3UInt other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(x, y, z);

        public readonly ulong Product() => (ulong)x * y * z;
        public readonly Vector3 ToVector3() => new(x, y, z);

        public static Vector3UInt DivideRoundUp(Vector3UInt count, Vector3UInt group)
            => new((count.x + group.x - 1u) / group.x, (count.y + group.y - 1u) / group.y, (count.z + group.z - 1u) / group.z);

        // Linear index of p in a grid of size dims (x fastest)
        public static uint Flatten(Vector3UInt p, Vector3UInt dims) => p.x + dims.x * (p.y + dims.y * p.z);
        public static Vector3UInt Unflatten(uint index, Vector3UInt dims) => new(index % dims.x, index / dims.x % dims.y, index / (dims.x * dims.y));

        public static Vector3UInt Min(Vector3UInt a, Vector3UInt b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vector3UInt Max(Vector3UInt a, Vector3UInt b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));

        public override readonly string ToString() => $"Vector3UInt({x}, {y}, {z})";
    }

    // Component-wise comparisons with a single bool result
    public static class VectorCompare
    {
        public static bool AllLess(Vector2 a, Vector2 b) => a.x < b.x && a.y < b.y;
        public static bool AllLessEqual(Vector2 a, Vector2 b) => a.x <= b.x && a.y <= b.y;
        public static bool AllGreater(Vector2 a, Vector2 b) => a.x > b.x && a.y > b.y;
        public static bool AllGreaterEqual(Vector2 a, Vector2 b) => a.x >= b.x && a.y >= b.y;
        public static bool AnyLess(Vector2 a, Vector2 b) => a.x < b.x || a.y < b.y;
        public static bool AnyGreater(Vector2 a, Vector2 b) => a.x > b.x || a.y > b.y;
        public static bool AnyEqual(Vector2 a, Vector2 b) => a.x == b.x || a.y == b.y;

        public static bool AllLess(Vector3 a, Vector3 b) => a.x < b.x && a.y < b.y && a.z < b.z;
        public static bool AllLessEqual(Vector3 a, Vector3 b) => a.x <= b.x && a.y <= b.y && a.z <= b.z;
        public static bool AllGreater(Vector3 a, Vector3 b) => a.x > b.x && a.y > b.y && a.z > b.z;
        public static bool AllGreaterEqual(Vector3 a, Vector3 b) => a.x >= b.x && a.y >= b.y && a.z >= b.z;
        public static bool AnyLess(Vector3 a, Vector3 b) => a.x < b.x || a.y < b.y || a.z < b.z;
        public static bool AnyGreater(Vector3 a, Vector3 b) => a.x > b.x || a.y > b.y || a.z > b.z;
        public static bool AnyEqual(Vector3 a, Vector3 b) => a.x == b.x || a.y == b.y || a.z == b.z;

        public static bool AllLess(Vector4 a, Vector4 b) => a.x < b.x && a.y < b.y && a.z < b.z && a.w < b.w;
        public static bool AllLessEqual(Vector4 a, Vector4 b) => a.x <= b.x && a.y <= b.y && a.z <= b.z && a.w <= b.w;
        public static bool AllGreater(Vector4 a, Vector4 b) => a.x > b.x && a.y > b.y && a.z > b.z && a.w > b.w;
        public static bool AllGreaterEqual(Vector4 a, Vector4 b) => a.x >= b.x && a.y >= b.y && a.z >= b.z && a.w >= b.w;
        public static bool AnyLess(Vector4 a, Vector4 b) => a.x < b.x || a.y < b.y || a.z < b.z || a.w < b.w;
        public static bool AnyGreater(Vector4 a, Vector4 b) => a.x > b.x || a.y > b.y || a.z > b.z || a.w > b.w;
        public static bool AnyEqual(Vector4 a, Vector4 b) => a.x == b.x || a.y == b.y || a.z == b.z || a.w == b.w;

        public static bool AllLess(Vector2Int a, Vector2Int b) => a.x < b.x && a.y < b.y;
        public static bool AllLessEqual(Vector2Int a, Vector2Int b) => a.x <= b.x && a.y <= b.y;
        public static bool AllGreater(Vector2Int a, Vector2Int b) => a.x > b.x && a.y > b.y;
        public static bool AllGreaterEqual(Vector2Int a, Vector2Int b) => a.x >= b.x && a.y >= b.y;
        public static bool AnyLess(Vector2Int a, Vector2Int b) => a.x < b.x || a.y < b.y;
        public static bool AnyGreater(Vector2Int a, Vector2Int b) => a.x > b.x || a.y > b.y;
        public static bool AnyEqual(Vector2Int a, Vector2Int b) => a.x == b.x || a.y == b.y;

        public static bool AllLess(Vector3Int a, Vector3Int b) => a.x < b.x && a.y < b.y && a.z < b.z;
        public static bool AllLessEqual(Vector3Int a, Vector3Int b) => a.x <= b.x && a.y <= b.y && a.z <= b.z;
        public static bool AllGreater(Vector3Int a, Vector3Int b) => a.x > b.x && a.y > b.y && a.z > b.z;
        public static bool AllGreaterEqual(Vector3Int a, Vector3Int b) => a.x >= b.x && a.y >= b.y && a.z >= b.z;
        public static bool AnyLess(Vector3Int a, Vector3Int b) => a.x < b.x || a.y < b.y || a.z < b.z;
        public static bool AnyGreater(Vector3Int a, Vector3Int b) => a.x > b.x || a.y > b.y || a.z > b.z;
        public static bool AnyEqual(Vector3Int a, Vector3Int b) => a.x == b.x || a.y == b.y || a.z == b.z;

        public static bool AllLess(Vector4Int a, Vector4Int b) => a.x < b.x && a.y < b.y && a.z < b.z && a.w < b.w;
        public static bool AllLessEqual(Vector4Int a, Vector4Int b) => a.x <= b.x && a.y <= b.y && a.z <= b.z && a.w <= b.w;
        public static bool AllGreater(Vector4Int a, Vector4Int b) => a.x > b.x && a.y > b.y && a.z > b.z && a.w > b.w;
        public static bool AllGreaterEqual(Vector4Int a, Vector4Int b) => a.x >= b.x && a.y >= b.y && a.z >= b.z && a.w >= b.w;
        public static bool AnyLess(Vector4Int a, Vector4Int b) => a.x < b.x || a.y < b.y || a.z < b.z || a.w < b.w;
        public static bool AnyGreater(Vector4Int a, Vector4Int b) => a.x > b.x || a.y > b.y || a.z > b.z || a.w > b.w;
        public static bool AnyEqual(Vector4Int a, Vector4Int b) => a.x == b.x || a.y == b.y || a.z == b.z || a.w == b.w;

        public static bool AllLess(Vector2UInt a, Vector2UInt b) => a.x < b.x && a.y < b.y;
        public static bool AllLessEqual(Vector2UInt a, Vector2UInt b) => a.x <= b.x && a.y <= b.y;
        public static bool AnyGreater(Vector2UInt a, Vector2UInt b) => a.x > b.x || a.y > b.y;
        public static bool AllLess(Vector3UInt a, Vector3UInt b) => a.x < b.x && a.y < b.y && a.z < b.z;
        public static bool AllLessEqual(Vector3UInt a, Vector3UInt b) => a.x <= b.x && a.y <= b.y && a.z <= b.z;
        public static bool AnyGreater(Vector3UInt a, Vector3UInt b) => a.x > b.x || a.y > b.y || a.z > b.z;
    }
}
