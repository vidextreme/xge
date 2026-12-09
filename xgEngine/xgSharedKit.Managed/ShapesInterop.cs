// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

// Blittable mirrors of the native shapes (xgBounds.h, xgRay.h, xgShapes.h).
// Vector3 is 16 bytes (matches C++ alignas(16)), so a float after a Vector3 sits at offset 16
// and the native structs are padded to a multiple of 16. Explicit Size values below match the
// C++ static_asserts; MathLayout.Validate() checks them against XG_MathSizeOf at startup.
// The member helpers are pure C# ports of the native members; heavier queries are in GeometryInterop.cs.

namespace xg.math
{
    public enum PlaneSide : int
    {
        Back = 0,
        Front = 1,
        Intersecting = 2,
    }

    public enum ContainmentType : int
    {
        Disjoint = 0,
        Contains = 1,
        Intersects = 2,
    }

    public enum DepthRange : int
    {
        ZeroToOne = 0,     // D3D / DirectXMath / Vulkan
        MinusOneToOne = 1, // OpenGL
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AABB : IEquatable<AABB>
    {
        public Vector3 min;
        public Vector3 max;

        public AABB(Vector3 min, Vector3 max)
        {
            this.min = min;
            this.max = max;
        }

        public AABB(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
            : this(new Vector3(minX, minY, minZ), new Vector3(maxX, maxY, maxZ)) { }

        public static AABB FromCenterExtents(Vector3 center, Vector3 extents) => new(center - extents, center + extents);

        // Empty box (min = +inf, max = -inf) that any Encapsulate replaces
        public static AABB Invalid => new(
            new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity),
            new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity));
        public static AABB Zero => new(Vector3.Zero(), Vector3.Zero());
        public static AABB Unit => new(Vector3.Zero(), Vector3.One());
        public static AABB UnitCentered => new(new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, 0.5f));

        public static AABB FromPoints(ReadOnlySpan<Vector3> points)
        {
            AABB box = Invalid;
            foreach (Vector3 p in points)
                box.Encapsulate(p);
            return box;
        }

        public static AABB Union(AABB a, AABB b) => new(Vector3.Min(a.min, b.min), Vector3.Max(a.max, b.max));

        // Overlap of the two boxes; IsValid is false when they don't overlap
        public static AABB Intersection(AABB a, AABB b) => new(Vector3.Max(a.min, b.min), Vector3.Min(a.max, b.max));

        public readonly Vector3 Center => (min + max) * 0.5f;
        public readonly Vector3 Extents => (max - min) * 0.5f;
        public readonly Vector3 Size => max - min;

        public readonly float Volume()
        {
            Vector3 s = Size;
            return s.x * s.y * s.z;
        }

        public readonly float SurfaceArea()
        {
            Vector3 s = Size;
            return 2.0f * (s.x * s.y + s.y * s.z + s.z * s.x);
        }

        public readonly bool IsValid => min.x <= max.x && min.y <= max.y && min.z <= max.z;
        public readonly bool IsEmpty => !IsValid;

        public readonly bool Contains(Vector3 point)
            => point.x >= min.x && point.x <= max.x &&
               point.y >= min.y && point.y <= max.y &&
               point.z >= min.z && point.z <= max.z;

        public readonly bool Contains(in AABB other)
            => other.min.x >= min.x && other.max.x <= max.x &&
               other.min.y >= min.y && other.max.y <= max.y &&
               other.min.z >= min.z && other.max.z <= max.z;

        public readonly bool Contains(in Sphere s)
            => s.center.x - s.radius >= min.x && s.center.x + s.radius <= max.x &&
               s.center.y - s.radius >= min.y && s.center.y + s.radius <= max.y &&
               s.center.z - s.radius >= min.z && s.center.z + s.radius <= max.z;

        public readonly Vector3 ClosestPoint(Vector3 point) => Vector3.Clamp(point, min, max);
        public readonly float DistanceSquared(Vector3 point) => (ClosestPoint(point) - point).LengthSquared();
        public readonly float Distance(Vector3 point) => MathF.Sqrt(DistanceSquared(point));

        public void Encapsulate(Vector3 point)
        {
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }

        public void Encapsulate(in AABB other)
        {
            min = Vector3.Min(min, other.min);
            max = Vector3.Max(max, other.max);
        }

        public void Expand(float amount) => Expand(new Vector3(amount, amount, amount));

        public void Expand(Vector3 amount)
        {
            min -= amount;
            max += amount;
        }

        public readonly AABB Expanded(float amount)
        {
            AABB box = this;
            box.Expand(amount);
            return box;
        }

        public void SetInvalid() => this = Invalid;

        public readonly bool Intersects(in AABB other)
            => !(max.x < other.min.x || min.x > other.max.x ||
                 max.y < other.min.y || min.y > other.max.y ||
                 max.z < other.min.z || min.z > other.max.z);

        public readonly bool Intersects(in Sphere s) => DistanceSquared(s.center) <= s.radius * s.radius;

        public readonly bool Intersects(in Ray ray, out float tNear, out float tFar) => ray.Intersects(this, out tNear, out tFar);

        public readonly ContainmentType Classify(in AABB other)
        {
            if (!Intersects(other))
                return ContainmentType.Disjoint;
            return Contains(other) ? ContainmentType.Contains : ContainmentType.Intersects;
        }

        // Bounds of the 8 transformed corners (with perspective divide, like the native AABB::Transform)
        public readonly AABB Transform(in Matrix4x4 matrix)
        {
            AABB result = Invalid;
            Span<Vector3> corners = stackalloc Vector3[8];
            GetCorners(corners);
            foreach (Vector3 c in corners)
                result.Encapsulate(matrix.TransformCoord(c));
            return result;
        }

        // Corner i takes max on x when bit 0 is set, on y for bit 1, on z for bit 2
        public readonly void GetCorners(Span<Vector3> corners)
        {
            if (corners.Length < 8)
                throw new ArgumentException("GetCorners needs 8 elements", nameof(corners));
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = new Vector3(
                    (i & 1) != 0 ? max.x : min.x,
                    (i & 2) != 0 ? max.y : min.y,
                    (i & 4) != 0 ? max.z : min.z);
            }
        }

        public static bool operator ==(AABB a, AABB b) => a.min == b.min && a.max == b.max;
        public static bool operator !=(AABB a, AABB b) => !(a == b);
        public readonly bool Equals(AABB other) => this == other;
        public override readonly bool Equals(object? obj) => obj is AABB other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(min, max);
        public override readonly string ToString() => $"AABB(min {min}, max {max})";
    }

    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct Sphere : IEquatable<Sphere>
    {
        public Vector3 center;
        public float radius;

        public Sphere(Vector3 center, float radius)
        {
            this.center = center;
            this.radius = radius;
        }

        public Sphere(float x, float y, float z, float radius) : this(new Vector3(x, y, z), radius) { }

        public static Sphere Unit => new(Vector3.Zero(), 1.0f);
        public static Sphere UnitCentered => new(Vector3.Zero(), 0.5f);
        public static Sphere Invalid => new(Vector3.Zero(), -1.0f);

        // Centered on the points' bounds (the native Sphere::FromPoints); Geometry.SphereFromPoints is tighter
        public static Sphere FromPoints(ReadOnlySpan<Vector3> points)
        {
            if (points.Length == 0)
                return default;
            Vector3 c = AABB.FromPoints(points).Center;
            float r2 = 0f;
            foreach (Vector3 p in points)
                r2 = MathF.Max(r2, (p - c).LengthSquared());
            return new Sphere(c, MathF.Sqrt(r2));
        }

        public static Sphere FromAABB(in AABB box) => new(box.Center, box.Extents.Length());

        public readonly float Diameter => radius * 2.0f;
        public readonly float Volume() => (4.0f / 3.0f) * MathF.PI * radius * radius * radius;
        public readonly float SurfaceArea() => 4.0f * MathF.PI * radius * radius;
        public readonly bool IsValid => radius >= 0.0f;

        public readonly bool Contains(Vector3 point) => (point - center).LengthSquared() <= radius * radius;
        public readonly bool Contains(in Sphere other) => (center - other.center).Length() + other.radius <= radius;

        public readonly Vector3 ClosestPoint(Vector3 point)
        {
            Vector3 dir = point - center;
            float dist = dir.Length();
            if (dist > radius && dist > MathX.Epsilon)
                return center + dir * (radius / dist);
            return point;
        }

        // Signed: negative inside
        public readonly float Distance(Vector3 point) => (point - center).Length() - radius;

        public void Encapsulate(Vector3 point)
        {
            Vector3 dir = point - center;
            float dist = dir.Length();
            if (radius < 0.0f)
            {
                center = point;
                radius = 0.0f;
                return;
            }
            if (dist <= radius)
                return;
            float newRadius = (radius + dist) * 0.5f;
            center += dir * ((newRadius - radius) / dist);
            radius = newRadius;
        }

        public void Encapsulate(in Sphere other)
        {
            Vector3 dir = other.center - center;
            float dist = dir.Length();
            if (dist + other.radius <= radius)
                return;
            if (dist + radius <= other.radius)
            {
                this = other;
                return;
            }
            float newRadius = (radius + other.radius + dist) * 0.5f;
            center += dir * ((newRadius - radius) / dist);
            radius = newRadius;
        }

        public void Expand(float amount) => radius += amount;

        public readonly bool Intersects(in Sphere other)
        {
            float sum = radius + other.radius;
            return (center - other.center).LengthSquared() <= sum * sum;
        }

        public readonly bool Intersects(in AABB box) => box.Intersects(this);
        public readonly bool Intersects(in Ray ray, out float tNear, out float tFar) => ray.Intersects(this, out tNear, out tFar);

        public readonly AABB ToAABB()
        {
            Vector3 r = new(radius, radius, radius);
            return new AABB(center - r, center + r);
        }

        // Radius grows by the largest axis scale (exact for uniform scale)
        public readonly Sphere Transform(in Matrix4x4 matrix)
        {
            Vector3 s = Vector3.Abs(matrix.GetScale());
            return new Sphere(matrix.TransformPoint(center), radius * MathF.Max(MathF.Max(s.x, s.y), s.z));
        }

        public static bool operator ==(Sphere a, Sphere b) => a.center == b.center && a.radius == b.radius;
        public static bool operator !=(Sphere a, Sphere b) => !(a == b);
        public readonly bool Equals(Sphere other) => this == other;
        public override readonly bool Equals(object? obj) => obj is Sphere other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(center, radius);
        public override readonly string ToString() => $"Sphere(center {center}, radius {radius})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Ray : IEquatable<Ray>
    {
        public Vector3 origin;
        public Vector3 direction; // unit length

        // Normalizes direction (same as the C++ constructor)
        public Ray(Vector3 origin, Vector3 direction)
        {
            this.origin = origin;
            this.direction = direction.Normalized();
        }

        public static Ray FromPoints(Vector3 from, Vector3 to) => new(from, to - from);

        public readonly Vector3 GetPoint(float t) => origin + direction * t;

        // Slab test; tNear is negative when the origin is inside the box
        public readonly bool Intersects(in AABB box, out float tNear, out float tFar)
        {
            tNear = float.NegativeInfinity;
            tFar = float.PositiveInfinity;
            for (int axis = 0; axis < 3; ++axis)
            {
                float o = origin[axis], d = direction[axis], lo = box.min[axis], hi = box.max[axis];
                if (MathF.Abs(d) < 1e-12f)
                {
                    if (o < lo || o > hi)
                        return false;
                    continue;
                }
                float inv = 1.0f / d;
                float t1 = (lo - o) * inv, t2 = (hi - o) * inv;
                tNear = MathF.Max(tNear, MathF.Min(t1, t2));
                tFar = MathF.Min(tFar, MathF.Max(t1, t2));
            }
            return tNear <= tFar && tFar >= 0.0f;
        }

        public readonly bool Intersects(in AABB box) => Intersects(box, out _, out _);

        public readonly bool Intersects(in Sphere sphere, out float tNear, out float tFar)
        {
            Vector3 oc = origin - sphere.center;
            float a = Vector3.Dot(direction, direction);
            float b = 2.0f * Vector3.Dot(oc, direction);
            float c = Vector3.Dot(oc, oc) - sphere.radius * sphere.radius;
            float disc = b * b - 4.0f * a * c;
            if (disc < 0.0f || a <= 0.0f)
            {
                tNear = tFar = 0f;
                return false;
            }
            float sq = MathF.Sqrt(disc);
            float inv2a = 1.0f / (2.0f * a);
            tNear = (-b - sq) * inv2a;
            tFar = (-b + sq) * inv2a;
            return tFar >= 0.0f;
        }

        public readonly bool Intersects(in Sphere sphere) => Intersects(sphere, out _, out _);

        // t may be negative (the plane is behind the origin); false only when parallel
        public readonly bool Intersects(in Plane plane, out float t)
        {
            float denom = Vector3.Dot(plane.normal, direction);
            if (MathF.Abs(denom) < MathX.Epsilon)
            {
                t = 0f;
                return false;
            }
            t = -plane.Distance(origin) / denom;
            return true;
        }

        // Moller-Trumbore, both faces; (u, v) are the weights of b and c
        public readonly bool IntersectsTriangle(Vector3 a, Vector3 b, Vector3 c, out float t, out float u, out float v)
        {
            t = u = v = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 h = Vector3.Cross(direction, e2);
            float det = Vector3.Dot(e1, h);
            if (MathF.Abs(det) < MathX.Epsilon)
                return false;
            float f = 1.0f / det;
            Vector3 s = origin - a;
            u = f * Vector3.Dot(s, h);
            if (u < 0.0f || u > 1.0f)
                return false;
            Vector3 q = Vector3.Cross(s, e1);
            v = f * Vector3.Dot(direction, q);
            if (v < 0.0f || u + v > 1.0f)
                return false;
            t = f * Vector3.Dot(e2, q);
            return t >= 0.0f;
        }

        public readonly bool Intersects(in Triangle tri, out float t, out float u, out float v)
            => IntersectsTriangle(tri.a, tri.b, tri.c, out t, out u, out v);

        // Planes point inward, as Geometry.FrustumFromMatrix builds them
        public readonly bool Intersects(in Frustum frustum, out float tNear, out float tFar)
        {
            tNear = float.NegativeInfinity;
            tFar = float.PositiveInfinity;
            for (int i = 0; i < 6; ++i)
            {
                Vector4 p = frustum[i];
                Vector3 n = new(p.x, p.y, p.z);
                float denom = Vector3.Dot(direction, n);
                float numer = Vector3.Dot(origin, n) + p.w;
                if (MathF.Abs(denom) < MathX.Epsilon)
                {
                    if (numer < 0.0f)
                        return false;
                    continue;
                }
                float t = -numer / denom;
                if (denom > 0.0f)
                    tNear = MathF.Max(tNear, t);
                else
                    tFar = MathF.Min(tFar, t);
                if (tNear > tFar)
                    return false;
            }
            return tFar >= 0.0f;
        }

        // First hit distance in front of the origin (0 when it starts inside)
        public readonly bool Raycast(in AABB box, out float t)
        {
            bool hit = Intersects(box, out float tNear, out _);
            t = hit ? MathF.Max(tNear, 0f) : 0f;
            return hit;
        }

        public readonly bool Raycast(in Sphere sphere, out float t)
        {
            bool hit = Intersects(sphere, out float tNear, out _);
            t = hit ? MathF.Max(tNear, 0f) : 0f;
            return hit;
        }

        public readonly bool Raycast(in Plane plane, out float t) => Intersects(plane, out t) && t >= 0.0f;

        public readonly bool Raycast(in Triangle tri, out float t) => IntersectsTriangle(tri.a, tri.b, tri.c, out t, out _, out _);

        public readonly bool Raycast(in Triangle tri, out RaycastHit hit)
        {
            hit = default;
            if (!IntersectsTriangle(tri.a, tri.b, tri.c, out float t, out float u, out float v))
                return false;
            Vector3 n = tri.Normal;
            hit = new RaycastHit { point = GetPoint(t), normal = Vector3.Dot(n, direction) > 0f ? -n : n, distance = t };
            return true;
        }

        public readonly bool Raycast(in Sphere sphere, out RaycastHit hit)
        {
            hit = default;
            if (!Raycast(sphere, out float t))
                return false;
            Vector3 p = GetPoint(t);
            hit = new RaycastHit { point = p, normal = (p - sphere.center).Normalized(), distance = t };
            return true;
        }

        public readonly bool Raycast(in AABB box, out RaycastHit hit)
        {
            hit = default;
            if (!Raycast(box, out float t))
                return false;
            Vector3 p = GetPoint(t);
            Vector3 c = box.Center, e = box.Extents;
            Vector3 local = p - c;
            int axis = 0;
            float best = -1f;
            for (int i = 0; i < 3; ++i)
            {
                float k = e[i] > 0f ? MathF.Abs(local[i]) / e[i] : 0f;
                if (k > best)
                {
                    best = k;
                    axis = i;
                }
            }
            Vector3 n = Vector3.Zero();
            n[axis] = local[axis] >= 0f ? 1f : -1f;
            hit = new RaycastHit { point = p, normal = n, distance = t };
            return true;
        }

        public readonly bool Raycast(in Plane plane, out RaycastHit hit)
        {
            hit = default;
            if (!Raycast(plane, out float t))
                return false;
            hit = new RaycastHit { point = GetPoint(t), normal = Vector3.Dot(plane.normal, direction) > 0f ? -plane.normal : plane.normal, distance = t };
            return true;
        }

        public readonly Ray Transform(in Matrix4x4 matrix) => new(matrix.TransformPoint(origin), matrix.TransformDirection(direction));

        public static bool operator ==(Ray a, Ray b) => a.origin == b.origin && a.direction == b.direction;
        public static bool operator !=(Ray a, Ray b) => !(a == b);
        public readonly bool Equals(Ray other) => this == other;
        public override readonly bool Equals(object? obj) => obj is Ray other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(origin, direction);
        public override readonly string ToString() => $"Ray(origin {origin}, direction {direction})";
    }

    // Result of a managed Ray.Raycast; normal faces the ray
    public struct RaycastHit
    {
        public Vector3 point;
        public Vector3 normal;
        public float distance;
    }

    // dot(normal, p) + distance = 0, normal is unit length
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct Plane : IEquatable<Plane>
    {
        public Vector3 normal;
        public float distance;

        // Normalizes (normal, distance) together, like the C++ constructor
        public Plane(Vector3 normal, float distance)
        {
            float len = normal.Length();
            float inv = len > VecMath.EpsilonPos ? 1.0f / len : 0.0f;
            this.normal = normal * inv;
            this.distance = distance * inv;
        }

        public Plane(float nx, float ny, float nz, float d) : this(new Vector3(nx, ny, nz), d) { }

        // Assumes the normal is already unit length
        public static Plane FromRaw(Vector3 unitNormal, float distance) => new() { normal = unitNormal, distance = distance };

        public static Plane FromPointNormal(Vector3 point, Vector3 normal)
        {
            Vector3 n = normal.Normalized();
            return FromRaw(n, -Vector3.Dot(n, point));
        }

        // Normal follows the right-hand rule: Cross(b - a, c - a)
        public static Plane FromPoints(Vector3 a, Vector3 b, Vector3 c) => FromPointNormal(a, Vector3.Cross(b - a, c - a));

        public static Plane FromVector4(Vector4 v) => new(new Vector3(v.x, v.y, v.z), v.w);

        // Signed distance (positive on the normal side)
        public readonly float Distance(Vector3 p) => Vector3.Dot(normal, p) + distance;

        // Closest point on the plane
        public readonly Vector3 Project(Vector3 p) => p - normal * Distance(p);
        public readonly Vector3 ClosestPoint(Vector3 p) => Project(p);

        public readonly Vector3 Reflect(Vector3 p) => p - normal * (2.0f * Distance(p));

        public readonly bool IsInFront(Vector3 p) => Distance(p) > 0.0f;

        public readonly PlaneSide Side(Vector3 p, float epsilon = 0.0f)
        {
            float d = Distance(p);
            return d > epsilon ? PlaneSide.Front : d < -epsilon ? PlaneSide.Back : PlaneSide.Intersecting;
        }

        public readonly Vector3 PointOnPlane => normal * -distance;

        public readonly Plane Flipped() => FromRaw(-normal, -distance);
        public readonly Vector4 ToVector4() => new(normal.x, normal.y, normal.z, distance);

        public readonly Plane Translated(Vector3 offset) => FromRaw(normal, distance - Vector3.Dot(normal, offset));

        // Normal through the inverse transpose, so non-uniform scale keeps it perpendicular
        public readonly Plane Transform(in Matrix4x4 matrix)
            => FromPointNormal(matrix.TransformPoint(PointOnPlane), matrix.TransformNormal(normal));

        public readonly bool Intersects(in Segment s, out Vector3 point, out float t)
        {
            float da = Distance(s.a), db = Distance(s.b);
            point = default;
            t = 0f;
            if ((da > 0f && db > 0f) || (da < 0f && db < 0f) || da == db)
                return false;
            t = da / (da - db);
            point = s.GetPoint(t);
            return true;
        }

        public static bool operator ==(Plane a, Plane b) => a.normal == b.normal && a.distance == b.distance;
        public static bool operator !=(Plane a, Plane b) => !(a == b);
        public readonly bool Equals(Plane other) => this == other;
        public override readonly bool Equals(object? obj) => obj is Plane other && this == other;
        public override readonly int GetHashCode() => HashCode.Combine(normal, distance);
        public override readonly string ToString() => $"Plane(normal {normal}, distance {distance})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Segment
    {
        public Vector3 a;
        public Vector3 b;

        public Segment(Vector3 a, Vector3 b)
        {
            this.a = a;
            this.b = b;
        }

        public readonly Vector3 Direction => b - a;
        public readonly Vector3 Center => (a + b) * 0.5f;
        public readonly float Length() => (b - a).Length();
        public readonly float LengthSquared() => (b - a).LengthSquared();
        public readonly Vector3 GetPoint(float t) => a + (b - a) * t;

        public readonly Vector3 ClosestPoint(Vector3 p) => ClosestPoint(p, out _);

        public readonly Vector3 ClosestPoint(Vector3 p, out float t)
        {
            Vector3 ab = b - a;
            float len2 = ab.LengthSquared();
            t = len2 > 0f ? Math.Clamp(Vector3.Dot(p - a, ab) / len2, 0f, 1f) : 0f;
            return a + ab * t;
        }

        public readonly float DistanceSquared(Vector3 p) => (ClosestPoint(p) - p).LengthSquared();
        public readonly float Distance(Vector3 p) => MathF.Sqrt(DistanceSquared(p));

        public readonly AABB ToAABB() => new(Vector3.Min(a, b), Vector3.Max(a, b));
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Triangle
    {
        public Vector3 a;
        public Vector3 b;
        public Vector3 c;

        public Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            this.a = a;
            this.b = b;
            this.c = c;
        }

        // Unit normal, right-hand rule: Cross(b - a, c - a)
        public readonly Vector3 Normal => Vector3.Cross(b - a, c - a).Normalized();
        public readonly float Area() => Vector3.Cross(b - a, c - a).Length() * 0.5f;
        public readonly Vector3 Center => (a + b + c) * (1.0f / 3.0f);
        public readonly Plane ToPlane() => Plane.FromPoints(a, b, c);
        public readonly AABB ToAABB() => new(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));

        // Barycentric weights (u, v, w) with p = u*a + v*b + w*c (p assumed on the plane)
        public readonly Vector3 Barycentric(Vector3 p)
        {
            Vector3 v0 = b - a, v1 = c - a, v2 = p - a;
            float d00 = Vector3.Dot(v0, v0);
            float d01 = Vector3.Dot(v0, v1);
            float d11 = Vector3.Dot(v1, v1);
            float d20 = Vector3.Dot(v2, v0);
            float d21 = Vector3.Dot(v2, v1);
            float denom = d00 * d11 - d01 * d01;
            if (MathF.Abs(denom) < 1e-12f)
                return new Vector3(1.0f, 0.0f, 0.0f);
            float v = (d11 * d20 - d01 * d21) / denom;
            float w = (d00 * d21 - d01 * d20) / denom;
            return new Vector3(1.0f - v - w, v, w);
        }

        public readonly Vector3 FromBarycentric(Vector3 weights) => a * weights.x + b * weights.y + c * weights.z;

        // p projected onto the plane lies inside the triangle
        public readonly bool ContainsProjected(Vector3 p, float epsilon = 1e-5f)
        {
            Vector3 w = Barycentric(p);
            return w.x >= -epsilon && w.y >= -epsilon && w.z >= -epsilon;
        }

        public readonly Vector3 ClosestPoint(Vector3 p) => Geometry.ClosestPointOnTriangle(p, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OBB
    {
        public Vector3 center;
        public Vector3 halfExtents;
        public Quaternion orientation;

        public OBB(Vector3 center, Vector3 halfExtents, Quaternion orientation)
        {
            this.center = center;
            this.halfExtents = halfExtents;
            this.orientation = orientation;
        }

        // Axis-aligned (identity orientation)
        public OBB(Vector3 center, Vector3 halfExtents)
            : this(center, halfExtents, new Quaternion(0f, 0f, 0f, 1f)) { }

        public static OBB FromAABB(in AABB box) => new(box.Center, box.Extents);

        public readonly Vector3 AxisX => orientation.Right();
        public readonly Vector3 AxisY => orientation.Up();
        public readonly Vector3 AxisZ => orientation.Forward();

        // Corner i takes +x when bit 0 is set, +y for bit 1, +z for bit 2
        public readonly void GetCorners(Span<Vector3> corners)
        {
            if (corners.Length < 8)
                throw new ArgumentException("GetCorners needs 8 elements", nameof(corners));
            Vector3 ex = AxisX * halfExtents.x, ey = AxisY * halfExtents.y, ez = AxisZ * halfExtents.z;
            for (int i = 0; i < 8; ++i)
                corners[i] = center + ((i & 1) != 0 ? ex : -ex) + ((i & 2) != 0 ? ey : -ey) + ((i & 4) != 0 ? ez : -ez);
        }

        // World point -> box-local point
        public readonly Vector3 ToLocal(Vector3 p)
        {
            Vector3 d = p - center;
            return new Vector3(Vector3.Dot(d, AxisX), Vector3.Dot(d, AxisY), Vector3.Dot(d, AxisZ));
        }

        public readonly Vector3 ToWorld(Vector3 local) => center + AxisX * local.x + AxisY * local.y + AxisZ * local.z;

        public readonly bool Contains(Vector3 p)
        {
            Vector3 l = ToLocal(p);
            return MathF.Abs(l.x) <= halfExtents.x && MathF.Abs(l.y) <= halfExtents.y && MathF.Abs(l.z) <= halfExtents.z;
        }

        public readonly Vector3 ClosestPoint(Vector3 p) => ToWorld(Vector3.Clamp(ToLocal(p), -halfExtents, halfExtents));

        public readonly float Volume() => 8.0f * halfExtents.x * halfExtents.y * halfExtents.z;
    }

    [StructLayout(LayoutKind.Sequential, Size = 48)]
    public struct Capsule
    {
        public Vector3 a;
        public Vector3 b;
        public float radius;

        public Capsule(Vector3 a, Vector3 b, float radius)
        {
            this.a = a;
            this.b = b;
            this.radius = radius;
        }

        public readonly Segment Axis => new(a, b);
        public readonly Vector3 Center => (a + b) * 0.5f;
        public readonly float Height() => (b - a).Length() + 2.0f * radius;

        public readonly AABB ToAABB()
        {
            Vector3 r = new(radius, radius, radius);
            return new AABB(Vector3.Min(a, b) - r, Vector3.Max(a, b) + r);
        }

        public readonly bool Contains(Vector3 p) => Axis.DistanceSquared(p) <= radius * radius;

        public readonly float Volume()
        {
            float len = (b - a).Length();
            return MathF.PI * radius * radius * (len + (4.0f / 3.0f) * radius);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 48)]
    public struct Cylinder
    {
        public Vector3 a;
        public Vector3 b;
        public float radius;

        public Cylinder(Vector3 a, Vector3 b, float radius)
        {
            this.a = a;
            this.b = b;
            this.radius = radius;
        }

        public readonly Vector3 Center => (a + b) * 0.5f;
        public readonly float Height() => (b - a).Length();

        // Exact bounds of the end discs
        public readonly AABB ToAABB()
        {
            Vector3 d = (b - a).Normalized();
            Vector3 e = new(
                radius * MathF.Sqrt(MathF.Max(0.0f, 1.0f - d.x * d.x)),
                radius * MathF.Sqrt(MathF.Max(0.0f, 1.0f - d.y * d.y)),
                radius * MathF.Sqrt(MathF.Max(0.0f, 1.0f - d.z * d.z)));
            return new AABB(Vector3.Min(a, b) - e, Vector3.Max(a, b) + e);
        }

        public readonly bool Contains(Vector3 p)
        {
            Vector3 ab = b - a;
            float len2 = ab.LengthSquared();
            if (len2 <= 0f)
                return false;
            float t = Vector3.Dot(p - a, ab) / len2;
            if (t < 0f || t > 1f)
                return false;
            return (p - (a + ab * t)).LengthSquared() <= radius * radius;
        }

        public readonly float Volume() => MathF.PI * radius * radius * Height();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Circle
    {
        public Vector2 center;
        public float radius;

        public Circle(Vector2 center, float radius)
        {
            this.center = center;
            this.radius = radius;
        }

        public readonly float Area() => MathF.PI * radius * radius;
        public readonly float Circumference() => 2.0f * MathF.PI * radius;
        public readonly bool Contains(Vector2 p) => (p - center).LengthSquared() <= radius * radius;

        public readonly Vector2 ClosestPoint(Vector2 p)
        {
            Vector2 d = p - center;
            float len = d.Length();
            return len > radius && len > MathX.Epsilon ? center + d * (radius / len) : p;
        }
    }

    // Result of a swept (moving) shape test
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    public struct SweepHit
    {
        public Vector3 point;  // contact point at time of impact
        public Vector3 normal; // points away from the static shape
        public float t;        // time of impact in [0, 1] along the motion
    }

    // Six planes (x, y, z = normal, w = distance), same order as xg::Frustum::PlaneIndex
    [StructLayout(LayoutKind.Sequential)]
    public struct Frustum
    {
        public Vector4 near;
        public Vector4 far;
        public Vector4 left;
        public Vector4 right;
        public Vector4 top;
        public Vector4 bottom;

        public Vector4 this[int index]
        {
            readonly get => index switch
            {
                0 => near,
                1 => far,
                2 => left,
                3 => right,
                4 => top,
                5 => bottom,
                _ => throw new IndexOutOfRangeException(),
            };
            set
            {
                switch (index)
                {
                    case 0: near = value; break;
                    case 1: far = value; break;
                    case 2: left = value; break;
                    case 3: right = value; break;
                    case 4: top = value; break;
                    case 5: bottom = value; break;
                    default: throw new IndexOutOfRangeException();
                }
            }
        }

        public readonly Plane GetPlane(int index) => Plane.FromVector4(this[index]);

        public readonly bool Contains(Vector3 point)
        {
            for (int i = 0; i < 6; ++i)
            {
                Vector4 p = this[i];
                if (p.x * point.x + p.y * point.y + p.z * point.z + p.w < 0.0f)
                    return false;
            }
            return true;
        }
    }
}
