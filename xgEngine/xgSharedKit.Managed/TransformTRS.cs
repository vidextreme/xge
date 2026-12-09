// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// Managed mirror of xg::Transform (xgBase/math/xgTransform.h): position, rotation and scale
// as a value. Applied scale, then rotation, then translation. Pure C#. Not the actor
// transform component (Transform / TransformData in Transform.cs).

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    public struct TransformTRS : IEquatable<TransformTRS>
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;

        public TransformTRS(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            this.position = position;
            this.rotation = rotation;
            this.scale = scale;
        }

        public TransformTRS(Vector3 position, Quaternion rotation) : this(position, rotation, new Vector3(1f)) { }

        public static TransformTRS Identity => new(new Vector3(0f), Quaternion.Identity, new Vector3(1f));

        // Parent * child: the child's pose expressed in the parent's space (exact for uniform parent scale)
        public static TransformTRS operator *(TransformTRS parent, TransformTRS child) => new(
            parent.TransformPoint(child.position),
            parent.rotation * child.rotation,
            parent.scale * child.scale);

        public static bool operator ==(TransformTRS a, TransformTRS b) => a.position == b.position && a.rotation == b.rotation && a.scale == b.scale;
        public static bool operator !=(TransformTRS a, TransformTRS b) => !(a == b);
        public readonly bool Equals(TransformTRS other) => this == other;
        public override readonly bool Equals([NotNullWhen(true)] object? obj) => obj is TransformTRS other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(position, rotation, scale);

        public readonly Matrix4x4 ToMatrix() => Matrix4x4.TRS(position, rotation, scale);

        public static TransformTRS FromMatrix(Matrix4x4 m)
        {
            m.Decompose(out Vector3 s, out Quaternion r, out Vector3 t);
            return new TransformTRS(t, r, s);
        }

        // Exact for uniform scale; with non-uniform scale and rotation this is the usual approximation
        public readonly TransformTRS Inverse()
        {
            Vector3 invScale = new(MathX.SafeDivide(1f, scale.x), MathX.SafeDivide(1f, scale.y), MathX.SafeDivide(1f, scale.z));
            Quaternion invRotation = rotation.Inverse();
            return new TransformTRS(invRotation.RotateVector(-position) * invScale, invRotation, invScale);
        }

        public readonly Vector3 TransformPoint(Vector3 point) => rotation.RotateVector(point * scale) + position;
        public readonly Vector3 TransformVector(Vector3 vector) => rotation.RotateVector(vector * scale);
        public readonly Vector3 TransformDirection(Vector3 direction) => rotation.RotateVector(direction);

        // Inverse transpose for non-uniform scale; unit length
        public readonly Vector3 TransformNormal(Vector3 normal)
            => rotation.RotateVector(DivideByScale(normal)).Normalized();

        public readonly Vector3 InverseTransformPoint(Vector3 point) => DivideByScale(rotation.Inverse().RotateVector(point - position));
        public readonly Vector3 InverseTransformVector(Vector3 vector) => DivideByScale(rotation.Inverse().RotateVector(vector));
        public readonly Vector3 InverseTransformDirection(Vector3 direction) => rotation.Inverse().RotateVector(direction);

        private readonly Vector3 DivideByScale(Vector3 v)
            => new(MathX.SafeDivide(v.x, scale.x), MathX.SafeDivide(v.y, scale.y), MathX.SafeDivide(v.z, scale.z));

        // Linear position/scale, nlerp rotation
        public static TransformTRS Lerp(TransformTRS a, TransformTRS b, float t) => new(
            Vector3.Lerp(a.position, b.position, t), Quaternion.Nlerp(a.rotation, b.rotation, t), Vector3.Lerp(a.scale, b.scale, t));

        // Linear position/scale, slerp rotation
        public static TransformTRS Slerp(TransformTRS a, TransformTRS b, float t) => new(
            Vector3.Lerp(a.position, b.position, t), Quaternion.Slerp(a.rotation, b.rotation, t), Vector3.Lerp(a.scale, b.scale, t));

        // Turns forward (+Z) towards target
        public void LookAt(Vector3 target) => LookAt(target, new Vector3(0f, 1f, 0f));

        public void LookAt(Vector3 target, Vector3 up)
        {
            Vector3 dir = target - position;
            if (dir.LengthSquared() > 1e-12f)
                rotation = Quaternion.LookRotation(dir, up);
        }

        public readonly Vector3 Forward() => rotation.Forward();
        public readonly Vector3 Up() => rotation.Up();
        public readonly Vector3 Right() => rotation.Right();

        public readonly bool IsEqual(TransformTRS other, float epsilon = MathX.Epsilon)
            => position.IsEqual(other.position, epsilon) && scale.IsEqual(other.scale, epsilon) &&
               (rotation.IsEqual(other.rotation, epsilon) || rotation.IsEqual(-other.rotation, epsilon));

        public override readonly string ToString() => $"TransformTRS(position: {position}, rotation: {rotation}, scale: {scale})";
    }
}
