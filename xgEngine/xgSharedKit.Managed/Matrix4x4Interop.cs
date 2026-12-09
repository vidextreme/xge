// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgMat4x4.h: row vectors (v * M), DirectX conventions,
// depth 0..1. Everything is pure C# except Decompose and GetRotation, which use
// XMMatrixDecompose through xgScriptNative so editor gizmos match the native result.

namespace xg.math
{
    // Keep in sync with ProjectionKind in xgBase/math/xgMathExtInterop.h
    public enum ProjectionKind : int
    {
        PerspectiveLH = 0,
        PerspectiveRH,
        ReversedZLH,
        ReversedZRH,
        InfiniteLH,
        InfiniteRH,
        InfiniteReversedZLH,
        InfiniteReversedZRH,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix4x4 : IEquatable<Matrix4x4>, IFormattable
    {
        public float m00, m01, m02, m03;
        public float m10, m11, m12, m13;
        public float m20, m21, m22, m23;
        public float m30, m31, m32, m33;

        public Matrix4x4(
            float m00, float m01, float m02, float m03,
            float m10, float m11, float m12, float m13,
            float m20, float m21, float m22, float m23,
            float m30, float m31, float m32, float m33)
        {
            this.m00 = m00; this.m01 = m01; this.m02 = m02; this.m03 = m03;
            this.m10 = m10; this.m11 = m11; this.m12 = m12; this.m13 = m13;
            this.m20 = m20; this.m21 = m21; this.m22 = m22; this.m23 = m23;
            this.m30 = m30; this.m31 = m31; this.m32 = m32; this.m33 = m33;
        }

        public Matrix4x4(Vector4 row0, Vector4 row1, Vector4 row2, Vector4 row3)
            : this(row0.x, row0.y, row0.z, row0.w, row1.x, row1.y, row1.z, row1.w,
                   row2.x, row2.y, row2.z, row2.w, row3.x, row3.y, row3.z, row3.w) { }

        // Element by flat row-major index (0..15)
        public float this[int index]
        {
            readonly get => GetElement(index);
            set => SetElement(index, value);
        }

        public float this[int row, int column]
        {
            readonly get => GetElement(row * 4 + column);
            set => SetElement(row * 4 + column, value);
        }

        public readonly float GetElement(int index)
        {
            if ((uint)index >= 16u)
                throw new IndexOutOfRangeException();
            return MemoryMarshal.CreateReadOnlySpan(in m00, 16)[index];
        }

        public void SetElement(int index, float value)
        {
            if ((uint)index >= 16u)
                throw new IndexOutOfRangeException();
            MemoryMarshal.CreateSpan(ref m00, 16)[index] = value;
        }

        public readonly Vector4 Row(int i) => new(GetElement(i * 4), GetElement(i * 4 + 1), GetElement(i * 4 + 2), GetElement(i * 4 + 3));
        public readonly Vector4 Column(int j) => new(GetElement(j), GetElement(4 + j), GetElement(8 + j), GetElement(12 + j));

        // ------------------------------------------------------------
        // Construction
        // ------------------------------------------------------------
        public static Matrix4x4 Identity() => new(
            1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0f, 0f, 0f, 1f);

        public static Matrix4x4 Translation(float x, float y, float z) => new(
            1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            x, y, z, 1f);

        public static Matrix4x4 Translation(Vector3 t) => Translation(t.x, t.y, t.z);

        public static Matrix4x4 Scaling(float x, float y, float z) => new(
            x, 0f, 0f, 0f,
            0f, y, 0f, 0f,
            0f, 0f, z, 0f,
            0f, 0f, 0f, 1f);

        public static Matrix4x4 Scaling(Vector3 s) => Scaling(s.x, s.y, s.z);

        public static Matrix4x4 RotationX(float angle)
        {
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            return new(1f, 0f, 0f, 0f, 0f, c, s, 0f, 0f, -s, c, 0f, 0f, 0f, 0f, 1f);
        }

        public static Matrix4x4 RotationY(float angle)
        {
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            return new(c, 0f, -s, 0f, 0f, 1f, 0f, 0f, s, 0f, c, 0f, 0f, 0f, 0f, 1f);
        }

        public static Matrix4x4 RotationZ(float angle)
        {
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            return new(c, s, 0f, 0f, -s, c, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f);
        }

        public static Matrix4x4 RotationQuaternion(Quaternion q) => TRS(new Vector3(0f), q, new Vector3(1f));
        public static Matrix4x4 RotationAxis(Vector3 axis, float angle) => RotationQuaternion(Quaternion.FromAxisAngle(axis, angle));

        // Radians, the XMMatrixRotationRollPitchYaw convention (roll, pitch, then yaw)
        public static Matrix4x4 RotationRollPitchYaw(float pitch, float yaw, float roll)
            => RotationQuaternion(Quaternion.FromEuler(new Vector3(pitch, yaw, roll)));

        // Scale, then rotate, then translate (v * TRS)
        public static Matrix4x4 TRS(Vector3 translation, Quaternion rotation, Vector3 scale)
        {
            float xx = rotation.x * rotation.x, yy = rotation.y * rotation.y, zz = rotation.z * rotation.z;
            float xy = rotation.x * rotation.y, xz = rotation.x * rotation.z, yz = rotation.y * rotation.z;
            float wx = rotation.w * rotation.x, wy = rotation.w * rotation.y, wz = rotation.w * rotation.z;
            return new(
                (1f - 2f * (yy + zz)) * scale.x, 2f * (xy + wz) * scale.x, 2f * (xz - wy) * scale.x, 0f,
                2f * (xy - wz) * scale.y, (1f - 2f * (xx + zz)) * scale.y, 2f * (yz + wx) * scale.y, 0f,
                2f * (xz + wy) * scale.z, 2f * (yz - wx) * scale.z, (1f - 2f * (xx + yy)) * scale.z, 0f,
                translation.x, translation.y, translation.z, 1f);
        }

        public static Matrix4x4 LookAtLH(Vector3 eye, Vector3 at, Vector3 up) => LookTo(eye, (at - eye).Normalized(), up);
        public static Matrix4x4 LookAtRH(Vector3 eye, Vector3 at, Vector3 up) => LookTo(eye, (eye - at).Normalized(), up);

        private static Matrix4x4 LookTo(Vector3 eye, Vector3 z, Vector3 up)
        {
            Vector3 x = Vector3.Cross(up, z).Normalized();
            Vector3 y = Vector3.Cross(z, x);
            return new(
                x.x, y.x, z.x, 0f,
                x.y, y.y, z.y, 0f,
                x.z, y.z, z.z, 0f,
                -Vector3.Dot(x, eye), -Vector3.Dot(y, eye), -Vector3.Dot(z, eye), 1f);
        }

        public static Matrix4x4 PerspectiveFovLH(float fovY, float aspect, float nearZ, float farZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            float range = farZ / (farZ - nearZ);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, range, 1f, 0f, 0f, -range * nearZ, 0f);
        }

        public static Matrix4x4 PerspectiveFovRH(float fovY, float aspect, float nearZ, float farZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            float range = farZ / (nearZ - farZ);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, range, -1f, 0f, 0f, range * nearZ, 0f);
        }

        // Near maps to depth 1 and far to 0
        public static Matrix4x4 PerspectiveFovReversedZLH(float fovY, float aspect, float nearZ, float farZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            float range = nearZ / (nearZ - farZ);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, range, 1f, 0f, 0f, -range * farZ, 0f);
        }

        public static Matrix4x4 PerspectiveFovReversedZRH(float fovY, float aspect, float nearZ, float farZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            float range = nearZ / (farZ - nearZ);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, range, -1f, 0f, 0f, range * farZ, 0f);
        }

        // No far plane
        public static Matrix4x4 PerspectiveInfiniteLH(float fovY, float aspect, float nearZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, 1f, 1f, 0f, 0f, -nearZ, 0f);
        }

        public static Matrix4x4 PerspectiveInfiniteRH(float fovY, float aspect, float nearZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, -1f, -1f, 0f, 0f, -nearZ, 0f);
        }

        public static Matrix4x4 PerspectiveInfiniteReversedZLH(float fovY, float aspect, float nearZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, nearZ, 0f);
        }

        public static Matrix4x4 PerspectiveInfiniteReversedZRH(float fovY, float aspect, float nearZ)
        {
            float h = 1f / MathF.Tan(fovY * 0.5f);
            return new(h / aspect, 0f, 0f, 0f, 0f, h, 0f, 0f, 0f, 0f, 0f, -1f, 0f, 0f, nearZ, 0f);
        }

        // farZ is ignored by the infinite kinds
        public static Matrix4x4 Perspective(ProjectionKind kind, float fovY, float aspect, float nearZ, float farZ) => kind switch
        {
            ProjectionKind.PerspectiveRH => PerspectiveFovRH(fovY, aspect, nearZ, farZ),
            ProjectionKind.ReversedZLH => PerspectiveFovReversedZLH(fovY, aspect, nearZ, farZ),
            ProjectionKind.ReversedZRH => PerspectiveFovReversedZRH(fovY, aspect, nearZ, farZ),
            ProjectionKind.InfiniteLH => PerspectiveInfiniteLH(fovY, aspect, nearZ),
            ProjectionKind.InfiniteRH => PerspectiveInfiniteRH(fovY, aspect, nearZ),
            ProjectionKind.InfiniteReversedZLH => PerspectiveInfiniteReversedZLH(fovY, aspect, nearZ),
            ProjectionKind.InfiniteReversedZRH => PerspectiveInfiniteReversedZRH(fovY, aspect, nearZ),
            _ => PerspectiveFovLH(fovY, aspect, nearZ, farZ),
        };

        public static Matrix4x4 OrthographicLH(float width, float height, float nearZ, float farZ)
        {
            float range = 1f / (farZ - nearZ);
            return new(2f / width, 0f, 0f, 0f, 0f, 2f / height, 0f, 0f, 0f, 0f, range, 0f, 0f, 0f, -range * nearZ, 1f);
        }

        public static Matrix4x4 OrthographicRH(float width, float height, float nearZ, float farZ)
        {
            float range = 1f / (nearZ - farZ);
            return new(2f / width, 0f, 0f, 0f, 0f, 2f / height, 0f, 0f, 0f, 0f, range, 0f, 0f, 0f, range * nearZ, 1f);
        }

        public static Matrix4x4 OrthographicOffCenterLH(float left, float right, float bottom, float top, float nearZ, float farZ)
        {
            float rw = 1f / (right - left), rh = 1f / (top - bottom), range = 1f / (farZ - nearZ);
            return new(2f * rw, 0f, 0f, 0f, 0f, 2f * rh, 0f, 0f, 0f, 0f, range, 0f,
                -(left + right) * rw, -(top + bottom) * rh, -range * nearZ, 1f);
        }

        public static Matrix4x4 OrthographicOffCenterRH(float left, float right, float bottom, float top, float nearZ, float farZ)
        {
            float rw = 1f / (right - left), rh = 1f / (top - bottom), range = 1f / (nearZ - farZ);
            return new(2f * rw, 0f, 0f, 0f, 0f, 2f * rh, 0f, 0f, 0f, 0f, range, 0f,
                -(left + right) * rw, -(top + bottom) * rh, range * nearZ, 1f);
        }

        // ------------------------------------------------------------
        // Operators
        // ------------------------------------------------------------
        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b) => new(
            a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30,
            a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31,
            a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32,
            a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33,
            a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30,
            a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31,
            a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32,
            a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33,
            a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30,
            a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31,
            a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32,
            a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33,
            a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30,
            a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31,
            a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32,
            a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33);

        // Matrix * Vector3 is TransformPoint (row vector v * M)
        public static Vector3 operator *(Matrix4x4 m, Vector3 v) => m.TransformPoint(v);
        public static Vector4 operator *(Vector4 v, Matrix4x4 m) => v.Transform(m);

        public static bool operator ==(Matrix4x4 a, Matrix4x4 b) => a.Row(0) == b.Row(0) && a.Row(1) == b.Row(1) && a.Row(2) == b.Row(2) && a.Row(3) == b.Row(3);
        public static bool operator !=(Matrix4x4 a, Matrix4x4 b) => !(a == b);

        public readonly bool Equals(Matrix4x4 other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is Matrix4x4 other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(Row(0), Row(1), Row(2), Row(3));

        // ------------------------------------------------------------
        // Operations
        // ------------------------------------------------------------
        public readonly Matrix4x4 Mul(Matrix4x4 b) => this * b;

        public readonly Matrix4x4 Transposed() => new(
            m00, m10, m20, m30,
            m01, m11, m21, m31,
            m02, m12, m22, m32,
            m03, m13, m23, m33);

        public readonly float Determinant()
        {
            float s0 = m00 * m11 - m10 * m01, s1 = m00 * m12 - m10 * m02, s2 = m00 * m13 - m10 * m03;
            float s3 = m01 * m12 - m11 * m02, s4 = m01 * m13 - m11 * m03, s5 = m02 * m13 - m12 * m03;
            float c5 = m22 * m33 - m32 * m23, c4 = m21 * m33 - m31 * m23, c3 = m21 * m32 - m31 * m22;
            float c2 = m20 * m33 - m30 * m23, c1 = m20 * m32 - m30 * m22, c0 = m20 * m31 - m30 * m21;
            return s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
        }

        // False (and identity) when singular
        public readonly bool TryInverse(out Matrix4x4 result)
        {
            float s0 = m00 * m11 - m10 * m01, s1 = m00 * m12 - m10 * m02, s2 = m00 * m13 - m10 * m03;
            float s3 = m01 * m12 - m11 * m02, s4 = m01 * m13 - m11 * m03, s5 = m02 * m13 - m12 * m03;
            float c5 = m22 * m33 - m32 * m23, c4 = m21 * m33 - m31 * m23, c3 = m21 * m32 - m31 * m22;
            float c2 = m20 * m33 - m30 * m23, c1 = m20 * m32 - m30 * m22, c0 = m20 * m31 - m30 * m21;
            float det = s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
            if (det == 0.0f || !float.IsFinite(det))
            {
                result = Identity();
                return false;
            }
            float inv = 1.0f / det;
            result = new(
                (m11 * c5 - m12 * c4 + m13 * c3) * inv,
                (-m01 * c5 + m02 * c4 - m03 * c3) * inv,
                (m31 * s5 - m32 * s4 + m33 * s3) * inv,
                (-m21 * s5 + m22 * s4 - m23 * s3) * inv,
                (-m10 * c5 + m12 * c2 - m13 * c1) * inv,
                (m00 * c5 - m02 * c2 + m03 * c1) * inv,
                (-m30 * s5 + m32 * s2 - m33 * s1) * inv,
                (m20 * s5 - m22 * s2 + m23 * s1) * inv,
                (m10 * c4 - m11 * c2 + m13 * c0) * inv,
                (-m00 * c4 + m01 * c2 - m03 * c0) * inv,
                (m30 * s4 - m31 * s2 + m33 * s0) * inv,
                (-m20 * s4 + m21 * s2 - m23 * s0) * inv,
                (-m10 * c3 + m11 * c1 - m12 * c0) * inv,
                (m00 * c3 - m01 * c1 + m02 * c0) * inv,
                (-m30 * s3 + m31 * s1 - m32 * s0) * inv,
                (m20 * s3 - m21 * s1 + m22 * s0) * inv);
            return true;
        }

        // Identity when singular
        public readonly Matrix4x4 Inverse()
        {
            TryInverse(out Matrix4x4 r);
            return r;
        }

        public readonly Vector3 TransformPoint(Vector3 v) => v.Transform(this);
        public readonly Vector3 TransformDirection(Vector3 v) => v.TransformDirection(this);
        public readonly Vector4 Transform(Vector4 v) => v.Transform(this);

        // Inverse transpose, for normals under non-uniform scale
        public readonly Vector3 TransformNormal(Vector3 normal) => Inverse().Transposed().TransformDirection(normal);

        // Point with perspective divide (projection matrices)
        public readonly Vector3 TransformCoord(Vector3 point) => new Vector4(point, 1f).Transform(this).PerspectiveDivide();

        public readonly Vector3 GetTranslation() => new(m30, m31, m32);

        public readonly Vector3 GetScale() => new(
            new Vector3(m00, m01, m02).Length(),
            new Vector3(m10, m11, m12).Length(),
            new Vector3(m20, m21, m22).Length());

        public readonly Quaternion GetRotation()
        {
            Decompose(out _, out Quaternion r, out _);
            return r;
        }

        public readonly void Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 translation)
        {
            Matrix4x4 m = this;
            NativeMatrix4x4.Decompose(ref m, out scale, out rotation, out translation);
        }

        public readonly bool IsIdentity(float epsilon = MathX.Epsilon) => IsEqual(Identity(), epsilon);

        public readonly bool IsEqual(Matrix4x4 other, float epsilon = MathX.Epsilon)
        {
            for (int i = 0; i < 16; ++i)
                if (MathF.Abs(GetElement(i) - other.GetElement(i)) > epsilon)
                    return false;
            return true;
        }

        public readonly bool IsFinite()
        {
            for (int i = 0; i < 16; ++i)
                if (!float.IsFinite(GetElement(i)))
                    return false;
            return true;
        }

        public static Matrix4x4 Lerp(Matrix4x4 a, Matrix4x4 b, float t)
        {
            Matrix4x4 r = default;
            for (int i = 0; i < 16; ++i)
                r.SetElement(i, MathX.Lerp(a.GetElement(i), b.GetElement(i), t));
            return r;
        }

        // ------------------------------------------------------------
        // Formatting
        // ------------------------------------------------------------
        public override readonly string ToString() => ToString(null, null);

        public readonly string ToString(string? format, IFormatProvider? provider = null)
        {
            provider ??= System.Globalization.CultureInfo.InvariantCulture;
            format ??= "F4";
            var sb = new System.Text.StringBuilder(160);
            for (int r = 0; r < 4; ++r)
            {
                if (r > 0)
                    sb.Append('\n');
                for (int c = 0; c < 4; ++c)
                {
                    if (c > 0)
                        sb.Append(' ');
                    sb.Append(GetElement(r * 4 + c).ToString(format, provider).PadLeft(8));
                }
            }
            return sb.ToString();
        }

        // 16 components, row-major
        public static bool TryParse(ReadOnlySpan<char> text, out Matrix4x4 value, IFormatProvider? provider = null)
        {
            Span<float> c = stackalloc float[16];
            value = default;
            if (!MathFormat.TryParse(text, c, provider))
                return false;
            for (int i = 0; i < 16; ++i)
                value.SetElement(i, c[i]);
            return true;
        }
    }

    // ------------------------------------------------------------
    // Native P/Invoke bindings
    // ------------------------------------------------------------
    internal static partial class NativeMatrix4x4
    {
        private const string DLL = "xgScriptNative";

        // Creation
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Identity")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Identity();

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Translation")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Translation(float x, float y, float z);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Scaling")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Scaling(float x, float y, float z);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_RotationX")]
        [SuppressGCTransition]
        public static partial Matrix4x4 RotationX(float angle);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_RotationY")]
        [SuppressGCTransition]
        public static partial Matrix4x4 RotationY(float angle);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_RotationZ")]
        [SuppressGCTransition]
        public static partial Matrix4x4 RotationZ(float angle);

        // Arithmetic
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Multiply")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Multiply(ref Matrix4x4 a, ref Matrix4x4 b);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Transposed")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Transposed(ref Matrix4x4 m);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Inverse")]
        [SuppressGCTransition]
        public static partial Matrix4x4 Inverse(ref Matrix4x4 m);

        // Determinant
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Determinant")]
        [SuppressGCTransition]
        public static partial float Determinant(ref Matrix4x4 m);

        // Transform helpers
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_TransformPoint")]
        [SuppressGCTransition]
        public static partial Vector3 TransformPoint(ref Matrix4x4 m, ref Vector3 v);

        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_TransformDirection")]
        [SuppressGCTransition]
        public static partial Vector3 TransformDirection(ref Matrix4x4 m, ref Vector3 v);

        // Decompose
        [LibraryImport(DLL, EntryPoint = "XG_Mat4x4_Decompose")]
        [SuppressGCTransition]
        public static partial void Decompose(
            ref Matrix4x4 m,
            out Vector3 scale,
            out Quaternion rotation,
            out Vector3 translation);
    }

    // Static creation helpers and instance-style aliases kept for existing callers
    public static class Matrix4x4Extensions
    {
        public static Matrix4x4 Identity() => Matrix4x4.Identity();
        public static Matrix4x4 Translation(float x, float y, float z) => Matrix4x4.Translation(x, y, z);
        public static Matrix4x4 Scaling(float x, float y, float z) => Matrix4x4.Scaling(x, y, z);
        public static Matrix4x4 RotationX(float angle) => Matrix4x4.RotationX(angle);
        public static Matrix4x4 RotationY(float angle) => Matrix4x4.RotationY(angle);
        public static Matrix4x4 RotationZ(float angle) => Matrix4x4.RotationZ(angle);
    }
}
