// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

// Managed mirror of xgBase/math/xgDualQuat.h: rigid transforms for skinning (no scale). Pure C#.

namespace xg.math
{
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct DualQuaternion
    {
        public Quaternion real;
        public Quaternion dual;

        public DualQuaternion(Quaternion real, Quaternion dual)
        {
            this.real = real;
            this.dual = dual;
        }

        public static DualQuaternion Identity => new(Quaternion.Identity, new Quaternion(0f, 0f, 0f, 0f));

        // Rotate, then translate
        public static DualQuaternion FromRotationTranslation(Quaternion rotation, Vector3 translation)
        {
            Quaternion r = rotation.Normalized();
            return new DualQuaternion(r, new Quaternion(translation.x, translation.y, translation.z, 0f) * r * 0.5f);
        }

        public static DualQuaternion FromTranslation(Vector3 translation)
            => new(Quaternion.Identity, new Quaternion(translation.x * 0.5f, translation.y * 0.5f, translation.z * 0.5f, 0f));

        // Rigid part of a matrix (scale is discarded)
        public static DualQuaternion FromMatrix(Matrix4x4 m)
            => FromRotationTranslation(Quaternion.FromRotationMatrix(m), m.GetTranslation());

        public readonly Quaternion Rotation => real;

        public readonly Vector3 Translation
        {
            get
            {
                Quaternion t = dual * real.Conjugate() * 2f;
                return new Vector3(t.x, t.y, t.z);
            }
        }

        public readonly Matrix4x4 ToMatrix() => Matrix4x4.TRS(Translation, real, new Vector3(1f));

        // a * b: apply b, then a
        public static DualQuaternion operator *(DualQuaternion a, DualQuaternion b)
            => new(a.real * b.real, a.real * b.dual + a.dual * b.real);

        public static DualQuaternion operator *(DualQuaternion d, float s) => new(d.real * s, d.dual * s);
        public static DualQuaternion operator +(DualQuaternion a, DualQuaternion b) => new(a.real + b.real, a.dual + b.dual);

        // Unit real part with the dual part kept orthogonal to it
        public readonly DualQuaternion Normalized()
        {
            float len = real.Length();
            if (len < 1e-12f)
                return Identity;
            float inv = 1f / len;
            Quaternion r = real * inv;
            Quaternion d = dual * inv;
            d = d - r * Quaternion.Dot(r, d);
            return new DualQuaternion(r, d);
        }

        // Inverse of a unit dual quaternion
        public readonly DualQuaternion Inverse() => new(real.Conjugate(), dual.Conjugate());

        public readonly Vector3 TransformPoint(Vector3 p) => real.RotateVector(p) + Translation;
        public readonly Vector3 TransformVector(Vector3 v) => real.RotateVector(v);

        // Dual-quaternion linear blending (DLB) with hemisphere alignment
        public static DualQuaternion Blend(ReadOnlySpan<DualQuaternion> transforms, ReadOnlySpan<float> weights)
        {
            int count = Math.Min(transforms.Length, weights.Length);
            if (count <= 0)
                return Identity;
            DualQuaternion sum = new(new Quaternion(0f, 0f, 0f, 0f), new Quaternion(0f, 0f, 0f, 0f));
            Quaternion pivot = transforms[0].real;
            for (int i = 0; i < count; ++i)
            {
                float w = Quaternion.Dot(transforms[i].real, pivot) < 0f ? -weights[i] : weights[i];
                sum = sum + transforms[i] * w;
            }
            return sum.Normalized();
        }

        // Screw-like interpolation approximated by DLB of two transforms
        public static DualQuaternion Lerp(DualQuaternion a, DualQuaternion b, float t)
        {
            ReadOnlySpan<DualQuaternion> items = [a, b];
            ReadOnlySpan<float> weights = [1f - t, t];
            return Blend(items, weights);
        }

        public override readonly string ToString() => $"DualQuaternion(real: {real}, dual: {dual})";
    }
}
