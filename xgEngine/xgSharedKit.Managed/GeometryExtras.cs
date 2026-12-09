// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Additions to Geometry (xgBase/math/xgGeometry.h): lines, rays, plane and circle
// intersections in pure C#; point fitting, capsule/segment vs AABB and batch operations
// through xgScriptNative.

namespace xg.math
{
    public static partial class Geometry
    {
        // ------------------------------------------------------------
        // Lines and rays
        // ------------------------------------------------------------

        // Closest point to p on the infinite line through origin along direction; t in direction units
        public static Vector3 ClosestPointOnLine(Vector3 p, Vector3 origin, Vector3 direction, out float t)
        {
            float lenSq = direction.LengthSquared();
            t = lenSq > 1e-12f ? Vector3.Dot(p - origin, direction) / lenSq : 0f;
            return origin + direction * t;
        }

        public static Vector3 ClosestPointOnLine(Vector3 p, Vector3 origin, Vector3 direction) => ClosestPointOnLine(p, origin, direction, out _);

        // Closest point on the ray (t >= 0 along the unit direction)
        public static Vector3 ClosestPointOnRay(Vector3 p, in Ray ray, out float t)
        {
            t = MathF.Max(0f, Vector3.Dot(p - ray.origin, ray.direction));
            return ray.GetPoint(t);
        }

        public static Vector3 ClosestPointOnRay(Vector3 p, in Ray ray) => ClosestPointOnRay(p, ray, out _);

        // Closest points between lines p1 + s * d1 and p2 + t * d2; false when parallel
        public static bool ClosestPointsLines(Vector3 p1, Vector3 d1, Vector3 p2, Vector3 d2, out float s, out float t)
        {
            Vector3 r = p1 - p2;
            float a = Vector3.Dot(d1, d1), b = Vector3.Dot(d1, d2), c = Vector3.Dot(d1, r);
            float e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float denom = a * e - b * b;
            if (MathF.Abs(denom) < 1e-12f * MathF.Max(1f, a * e))
            {
                s = 0f;
                t = e > 1e-12f ? f / e : 0f;
                return false;
            }
            s = (b * f - c * e) / denom;
            t = (a * f - b * c) / denom;
            return true;
        }

        // Closest points between two rays (parameters >= 0); returns the squared distance
        public static float ClosestPointsRays(in Ray a, in Ray b, out float ta, out float tb, out Vector3 pa, out Vector3 pb)
        {
            ClosestPointsLines(a.origin, a.direction, b.origin, b.direction, out ta, out tb);
            if (ta < 0f)
            {
                ta = 0f;
                tb = MathF.Max(0f, Vector3.Dot(a.origin - b.origin, b.direction));
            }
            if (tb < 0f)
            {
                tb = 0f;
                ta = MathF.Max(0f, Vector3.Dot(b.origin - a.origin, a.direction));
            }
            pa = a.GetPoint(ta);
            pb = b.GetPoint(tb);
            return (pa - pb).LengthSquared();
        }

        // ------------------------------------------------------------
        // Planes and circles
        // ------------------------------------------------------------

        // Line where two planes meet (point, unit direction); false if parallel
        public static bool IntersectPlanes(in Plane a, in Plane b, out Vector3 point, out Vector3 direction)
        {
            Vector3 dir = Vector3.Cross(a.normal, b.normal);
            float lenSq = dir.LengthSquared();
            if (lenSq < 1e-12f)
            {
                point = default;
                direction = default;
                return false;
            }
            point = (Vector3.Cross(dir, b.normal) * a.distance + Vector3.Cross(a.normal, dir) * b.distance) / lenSq;
            direction = dir / MathF.Sqrt(lenSq);
            return true;
        }

        // Point shared by three planes; false if any two are parallel
        public static bool IntersectPlanes(in Plane a, in Plane b, in Plane c, out Vector3 point)
        {
            Vector3 bc = Vector3.Cross(b.normal, c.normal);
            float denom = Vector3.Dot(a.normal, bc);
            if (MathF.Abs(denom) < 1e-12f)
            {
                point = default;
                return false;
            }
            point = (bc * -a.distance + Vector3.Cross(c.normal, a.normal) * -b.distance + Vector3.Cross(a.normal, b.normal) * -c.distance) / denom;
            return true;
        }

        // Intersection points of two circles; returns 0, 1 or 2 (0 for coincident circles)
        public static int IntersectCircles(in Circle a, in Circle b, out Vector2 p0, out Vector2 p1)
        {
            p0 = default;
            p1 = default;
            Vector2 d = b.center - a.center;
            float dist = d.Length();
            if (dist < 1e-12f || dist > a.radius + b.radius || dist < MathF.Abs(a.radius - b.radius))
                return 0;
            float along = (a.radius * a.radius - b.radius * b.radius + dist * dist) / (2f * dist);
            float h = MathF.Sqrt(MathF.Max(0f, a.radius * a.radius - along * along));
            Vector2 dir = d / dist;
            Vector2 mid = a.center + dir * along;
            Vector2 off = dir.Perpendicular() * h;
            p0 = mid + off;
            p1 = mid - off;
            return h < 1e-6f ? 1 : 2;
        }

        // ------------------------------------------------------------
        // Segment / capsule vs AABB (native)
        // ------------------------------------------------------------
        public static float DistanceSqSegmentAABB(Vector3 a, Vector3 b, in AABB box, out float t)
            => NativeMathExt.DistanceSqSegmentAABB(a, b, box, out t);

        public static bool Intersects(in Capsule capsule, in AABB box) => NativeMathExt.IntersectsCapsuleAABB(capsule, box);
        public static bool Intersects(in AABB box, in Capsule capsule) => NativeMathExt.IntersectsCapsuleAABB(capsule, box);

        // ------------------------------------------------------------
        // Fitting (native)
        // ------------------------------------------------------------

        // Oriented box along the principal axes of the point covariance
        public static unsafe OBB OBBFromPoints(ReadOnlySpan<Vector3> points)
        {
            fixed (Vector3* p = points)
            {
                NativeMathExt.OBBFromPoints(p, points.Length, out OBB r);
                return r;
            }
        }

        // Ritter's bounding sphere (close to minimal)
        public static unsafe Sphere SphereFromPoints(ReadOnlySpan<Vector3> points)
        {
            fixed (Vector3* p = points)
            {
                NativeMathExt.SphereFromPoints(p, points.Length, out Sphere r);
                return r;
            }
        }

        public static unsafe AABB AABBFromPoints(ReadOnlySpan<Vector3> points)
        {
            fixed (Vector3* p = points)
            {
                NativeMathExt.AABBFromPoints(p, points.Length, out AABB r);
                return r;
            }
        }

        // ------------------------------------------------------------
        // Batch (native)
        // ------------------------------------------------------------
        public static unsafe void TransformPoints(in Matrix4x4 m, ReadOnlySpan<Vector3> input, Span<Vector3> output)
        {
            if (output.Length < input.Length)
                throw new ArgumentException("output is shorter than input", nameof(output));
            fixed (Vector3* i = input)
            fixed (Vector3* o = output)
                NativeMathExt.TransformPoints(m, i, o, input.Length);
        }

        public static unsafe void TransformDirections(in Matrix4x4 m, ReadOnlySpan<Vector3> input, Span<Vector3> output)
        {
            if (output.Length < input.Length)
                throw new ArgumentException("output is shorter than input", nameof(output));
            fixed (Vector3* i = input)
            fixed (Vector3* o = output)
                NativeMathExt.TransformDirections(m, i, o, input.Length);
        }

        // visible[i] = 1 when boxes[i] is at least partly inside; returns the visible count
        public static unsafe int CullAABBs(in Frustum frustum, ReadOnlySpan<AABB> boxes, Span<byte> visible)
        {
            if (visible.Length < boxes.Length)
                throw new ArgumentException("visible is shorter than boxes", nameof(visible));
            fixed (AABB* b = boxes)
            fixed (byte* v = visible)
                return NativeMathExt.FrustumCullAABBs(frustum, b, boxes.Length, v);
        }
    }
}
