// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;
using Matrix = System.Numerics.Matrix4x4;
using V3 = System.Numerics.Vector3;

namespace xg.editor
{
    // A world ray: where it starts and its unit direction.
    public readonly record struct ViewRay(V3 Origin, V3 Direction);

    // Projects world points into a view rect for a look-at camera (perspective with a vertical field of view, or
    // orthographic with a half height in world units), with near-plane clipping for segments, and the other way: the
    // world ray through a point of the rect.
    public readonly struct ViewProjector
    {
        private const float NearPlane = 0.01f;
        private readonly Rect _rect;
        private readonly float _tan;
        private readonly float _orthographicSize;

        public ViewProjector(Rect rect, Vector3 eye, Vector3 target, Vector3 up, float fovY, float orthographicSize = 0.0f)
        {
            _orthographicSize = MathF.Max(orthographicSize, 0.0f);
            _rect = rect;
            Eye = GizmoMath.V(eye);
            Forward = GizmoMath.Normalize(GizmoMath.V(target) - Eye, V3.UnitZ);
            Right = GizmoMath.Normalize(V3.Cross(GizmoMath.V(up), Forward), V3.UnitX);
            Up = V3.Cross(Forward, Right);
            _tan = MathF.Tan(fovY * 0.5f);
        }

        public V3 Eye { get; }
        public V3 Forward { get; }
        public V3 Right { get; }
        public V3 Up { get; }
        public bool IsOrthographic => _orthographicSize > 0.0f;

        // The unit direction from p toward the viewer.
        public V3 ToEye(V3 p) => IsOrthographic ? -Forward : GizmoMath.Normalize(Eye - p, -Forward);

        public float Depth(V3 p) => V3.Dot(p - Eye, Forward);

        // Cuts the segment to the part in front of the camera; false when none is.
        public bool Clip(ref V3 a, ref V3 b)
        {
            float da = Depth(a), db = Depth(b);
            if (da < NearPlane && db < NearPlane)
                return false;
            if (da < NearPlane || db < NearPlane)
            {
                V3 cut = V3.Lerp(a, b, (NearPlane - da) / (db - da));
                if (da < NearPlane)
                    a = cut;
                else
                    b = cut;
            }
            return true;
        }

        public bool Project(V3 p, out Vector2 screen)
        {
            screen = default;
            V3 d = p - Eye;
            float z = V3.Dot(d, Forward);
            if (z < NearPlane * 0.5f || _rect.max.y <= _rect.min.y)
                return false;
            float scale = IsOrthographic ? PixelsPerUnit : PixelsPerTan / z;
            screen = new Vector2(
                (_rect.min.x + _rect.max.x) * 0.5f + V3.Dot(d, Right) * scale,
                (_rect.min.y + _rect.max.y) * 0.5f - V3.Dot(d, Up) * scale);
            return true;
        }

        // How far a point of the rect is from the segment in pixels, and the segment's nearest visible point; false when the
        // segment is behind the camera.
        public bool PixelsToSegment(Vector2 screen, V3 a, V3 b, out float pixels, out V3 nearest)
        {
            pixels = float.MaxValue;
            nearest = a;
            if (!Clip(ref a, ref b) || !Project(a, out Vector2 from) || !Project(b, out Vector2 to))
                return false;
            float x = to.x - from.x, y = to.y - from.y;
            float length = x * x + y * y;
            float t = length > 0.0f ? Math.Clamp(((screen.x - from.x) * x + (screen.y - from.y) * y) / length, 0.0f, 1.0f) : 0.0f;
            pixels = MathF.Sqrt(MathF.Pow(from.x + x * t - screen.x, 2.0f) + MathF.Pow(from.y + y * t - screen.y, 2.0f));
            float da = Depth(a), db = Depth(b);
            nearest = V3.Lerp(a, b, IsOrthographic ? t : t * da / (db + t * (da - db)));
            return true;
        }

        // The unit direction of the ray through a point of the rect (Forward when orthographic).
        public V3 Ray(Vector2 screen) => IsOrthographic ? Forward : V3.Normalize(Forward
            + Right * ((screen.x - (_rect.min.x + _rect.max.x) * 0.5f) / PixelsPerTan)
            + Up * (((_rect.min.y + _rect.max.y) * 0.5f - screen.y) / PixelsPerTan));

        // The ray through a point of the rect: from the eye, or from the eye's plane when orthographic.
        public ViewRay RayAt(Vector2 screen) => new(IsOrthographic
            ? Eye + Right * ((screen.x - (_rect.min.x + _rect.max.x) * 0.5f) / PixelsPerUnit)
                + Up * (((_rect.min.y + _rect.max.y) * 0.5f - screen.y) / PixelsPerUnit)
            : Eye, Ray(screen));

        // How long one pixel is at the point's depth.
        public float WorldPerPixel(V3 p) => IsOrthographic ? 1.0f / PixelsPerUnit : MathF.Max(Depth(p), NearPlane) / PixelsPerTan;

        private float PixelsPerTan => (_rect.max.y - _rect.min.y) * 0.5f / _tan;

        private float PixelsPerUnit => (_rect.max.y - _rect.min.y) * 0.5f / MathF.Max(_orthographicSize, 1e-6f);
    }

    // Math of the Scene view's transform gizmos: picking, dragging, snapping, and moving a world change into a parent's
    // space. Matrices are for row vectors.
    public static class GizmoMath
    {
        public static V3 V(Vector3 v) => new(v.x, v.y, v.z);

        public static Vector3 V(V3 v) => new(v.X, v.Y, v.Z);

        public static V3 Normalize(V3 v, V3 fallback)
        {
            float length = v.Length();
            return length > 1e-12f && float.IsFinite(length) ? v / length : fallback;
        }

        public static V3 Perpendicular(V3 unit) => V3.Normalize(V3.Cross(unit, MathF.Abs(unit.Y) < 0.9f ? V3.UnitY : V3.UnitX));

        // Distance along the axis (unit) from origin to the point of the axis nearest to the ray; false when nearly parallel.
        public static bool AxisPoint(V3 eye, V3 ray, V3 origin, V3 axis, out float distance)
        {
            V3 w = origin - eye;
            float b = V3.Dot(axis, ray);
            float q = 1.0f - b * b;
            distance = q < 1e-4f ? 0.0f : (b * V3.Dot(ray, w) - V3.Dot(axis, w)) / q;
            return q >= 1e-4f;
        }

        // Where the ray meets the plane in front of the eye.
        public static bool PlanePoint(V3 eye, V3 ray, V3 origin, V3 normal, out V3 point)
        {
            float q = V3.Dot(ray, normal);
            float t = MathF.Abs(q) < 1e-4f ? -1.0f : V3.Dot(origin - eye, normal) / q;
            point = eye + ray * t;
            return t > 0.0f;
        }

        // The signed angle about the unit axis that turns from into to.
        public static float Angle(V3 axis, V3 from, V3 to) => MathF.Atan2(V3.Dot(axis, V3.Cross(from, to)), V3.Dot(from, to));

        // Adds a new angle to a running total across the +-180 degree seam.
        public static float Unwrap(float total, float last, float angle)
        {
            float step = angle - last;
            if (step > MathF.PI)
                step -= MathF.Tau;
            else if (step < -MathF.PI)
                step += MathF.Tau;
            return total + step;
        }

        public static float Snap(float value, float step) => step > 0.0f ? MathF.Round(value / step) * step : value;

        public static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            float dx = b.x - a.x, dy = b.y - a.y;
            float length = dx * dx + dy * dy;
            float t = length > 0.0f ? Math.Clamp(((p.x - a.x) * dx + (p.y - a.y) * dy) / length, 0.0f, 1.0f) : 0.0f;
            return MathF.Sqrt(MathF.Pow(p.x - a.x - dx * t, 2.0f) + MathF.Pow(p.y - a.y - dy * t, 2.0f));
        }

        // The unit axes a world matrix turns x, y and z into (world axes for a matrix squashed flat).
        public static V3[] Axes(in Matrix world) =>
        [
            Normalize(new V3(world.M11, world.M12, world.M13), V3.UnitX),
            Normalize(new V3(world.M21, world.M22, world.M23), V3.UnitY),
            Normalize(new V3(world.M31, world.M32, world.M33), V3.UnitZ),
        ];

        // The local position of a world point under a parent; false when the parent is squashed flat.
        public static bool ToLocalPoint(in Matrix parent, V3 world, out V3 local)
        {
            bool ok = Matrix.Invert(parent, out Matrix inverse);
            local = V3.Transform(world, inverse);
            return ok && float.IsFinite(local.X + local.Y + local.Z);
        }

        // Turns a local rotation by an angle about a world axis, under a parent. A mirrored parent turns the other way.
        public static System.Numerics.Quaternion RotateLocal(in Matrix parent, System.Numerics.Quaternion local, V3 axis, float angle)
        {
            V3[] rows = Axes(parent);
            V3 x = rows[0];
            V3 y = Normalize(rows[1] - x * V3.Dot(rows[1], x), Perpendicular(x));
            V3 z = V3.Cross(x, y);
            float sign = V3.Dot(z, rows[2]) < 0.0f ? -1.0f : 1.0f;
            V3 localAxis = new(V3.Dot(axis, x) * sign, V3.Dot(axis, y) * sign, V3.Dot(axis, z));
            System.Numerics.Quaternion turn = System.Numerics.Quaternion.CreateFromAxisAngle(localAxis, angle);
            return System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Concatenate(local, turn));
        }
    }
}
