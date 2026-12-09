// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgGeometry.h - Geometric queries between shapes
// Closest points, overlap tests, plane classification, ray casts,
// swept (moving) tests and 2D tests.
// Algorithms follow Ericson, "Real-Time Collision Detection" (section noted per function).

#include "xgMathCommon.h"
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgMat3x3.h"
#include "xgBounds.h"
#include "xgRay.h"
#include "xgShapes.h"
#include "xgRect.h"

namespace xg
{
    //============================================================
    // Closest points
    //============================================================

    // Closest point on segment ab to p; outT receives the segment parameter [0, 1] (5.1.2)
    inline Vec3 ClosestPointOnSegment(const Vec3& p, const Vec3& a, const Vec3& b, float* outT = nullptr) noexcept
    {
        Vec3 ab = b - a;
        float lenSq = ab.LengthSq();
        float t = (lenSq > 1e-12f) ? Clamp((p - a).Dot(ab) / lenSq, 0.0f, 1.0f) : 0.0f;
        if (outT) *outT = t;
        return a + ab * t;
    }

    inline Vec3 ClosestPointOnSegment(const Vec3& p, const Segment& seg, float* outT = nullptr) noexcept
    {
        return ClosestPointOnSegment(p, seg.a, seg.b, outT);
    }

    // Closest points between segments p1q1 and p2q2 (5.1.9).
    // Returns the squared distance; s/t are the segment parameters, c1/c2 the points.
    inline float ClosestPointsSegmentSegment(const Vec3& p1, const Vec3& q1, const Vec3& p2, const Vec3& q2,
        float& s, float& t, Vec3& c1, Vec3& c2) noexcept
    {
        Vec3 d1 = q1 - p1;
        Vec3 d2 = q2 - p2;
        Vec3 r = p1 - p2;
        float a = d1.Dot(d1);
        float e = d2.Dot(d2);
        float f = d2.Dot(r);
        const float eps = 1e-12f;

        if (a <= eps && e <= eps)
        {
            s = t = 0.0f;
            c1 = p1;
            c2 = p2;
            return (c1 - c2).LengthSq();
        }

        if (a <= eps)
        {
            s = 0.0f;
            t = Clamp(f / e, 0.0f, 1.0f);
        }
        else
        {
            float c = d1.Dot(r);
            if (e <= eps)
            {
                t = 0.0f;
                s = Clamp(-c / a, 0.0f, 1.0f);
            }
            else
            {
                float b = d1.Dot(d2);
                float denom = a * e - b * b;
                s = (denom != 0.0f) ? Clamp((b * f - c * e) / denom, 0.0f, 1.0f) : 0.0f;
                t = (b * s + f) / e;
                if (t < 0.0f)
                {
                    t = 0.0f;
                    s = Clamp(-c / a, 0.0f, 1.0f);
                }
                else if (t > 1.0f)
                {
                    t = 1.0f;
                    s = Clamp((b - c) / a, 0.0f, 1.0f);
                }
            }
        }

        c1 = p1 + d1 * s;
        c2 = p2 + d2 * t;
        return (c1 - c2).LengthSq();
    }

    // Closest point on triangle abc to p (5.1.5)
    inline Vec3 ClosestPointOnTriangle(const Vec3& p, const Vec3& a, const Vec3& b, const Vec3& c) noexcept
    {
        Vec3 ab = b - a;
        Vec3 ac = c - a;
        Vec3 ap = p - a;
        float d1 = ab.Dot(ap);
        float d2 = ac.Dot(ap);
        if (d1 <= 0.0f && d2 <= 0.0f) return a;

        Vec3 bp = p - b;
        float d3 = ab.Dot(bp);
        float d4 = ac.Dot(bp);
        if (d3 >= 0.0f && d4 <= d3) return b;

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0.0f && d1 >= 0.0f && d3 <= 0.0f)
            return a + ab * (d1 / (d1 - d3));

        Vec3 cp = p - c;
        float d5 = ab.Dot(cp);
        float d6 = ac.Dot(cp);
        if (d6 >= 0.0f && d5 <= d6) return c;

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0.0f && d2 >= 0.0f && d6 <= 0.0f)
            return a + ac * (d2 / (d2 - d6));

        float va = d3 * d6 - d5 * d4;
        if (va <= 0.0f && (d4 - d3) >= 0.0f && (d5 - d6) >= 0.0f)
            return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));

        float denom = 1.0f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    inline Vec3 ClosestPointOnTriangle(const Vec3& p, const Triangle& tri) noexcept
    {
        return ClosestPointOnTriangle(p, tri.a, tri.b, tri.c);
    }

    // Closest point on (or in) the OBB to p (5.1.4)
    inline Vec3 ClosestPointOnOBB(const Vec3& p, const OBB& box) noexcept
    {
        Vec3 ax[3];
        box.Axes(ax);
        Vec3 d = p - box.center;
        Vec3 q = box.center;
        for (int i = 0; i < 3; ++i)
        {
            float dist = Clamp(d.Dot(ax[i]), -box.halfExtents[i], box.halfExtents[i]);
            q += ax[i] * dist;
        }
        return q;
    }

    inline Vec3 ClosestPointOnPlane(const Vec3& p, const Plane& plane) noexcept
    {
        return plane.Project(p);
    }

    // Closest point on the capsule surface; returns p itself if p is inside
    inline Vec3 ClosestPointOnCapsule(const Vec3& p, const Capsule& cap) noexcept
    {
        Vec3 q = ClosestPointOnSegment(p, cap.a, cap.b);
        Vec3 d = p - q;
        float len = d.Length();
        if (len <= cap.radius)
            return p;
        return q + d * (cap.radius / len);
    }

    //============================================================
    // Overlap tests
    //============================================================

    inline bool Intersects(const Sphere& s, const Capsule& cap) noexcept
    {
        Vec3 q = ClosestPointOnSegment(s.center, cap.a, cap.b);
        float r = s.radius + cap.radius;
        return (s.center - q).LengthSq() <= r * r;
    }

    inline bool Intersects(const Capsule& a, const Capsule& b) noexcept
    {
        float s, t;
        Vec3 c1, c2;
        float distSq = ClosestPointsSegmentSegment(a.a, a.b, b.a, b.b, s, t, c1, c2);
        float r = a.radius + b.radius;
        return distSq <= r * r;
    }

    inline bool Intersects(const Sphere& s, const OBB& box) noexcept
    {
        Vec3 q = ClosestPointOnOBB(s.center, box);
        return (q - s.center).LengthSq() <= s.radius * s.radius;
    }

    inline bool Intersects(const Sphere& s, const Triangle& tri) noexcept
    {
        Vec3 q = ClosestPointOnTriangle(s.center, tri);
        return (q - s.center).LengthSq() <= s.radius * s.radius;
    }

    // Separating axis test with the 15 candidate axes (4.4.1)
    inline bool Intersects(const OBB& a, const OBB& b) noexcept
    {
        const float eps = 1e-6f;
        Vec3 A[3], B[3];
        a.Axes(A);
        b.Axes(B);

        float R[3][3], AbsR[3][3];
        for (int i = 0; i < 3; ++i)
            for (int j = 0; j < 3; ++j)
            {
                R[i][j] = A[i].Dot(B[j]);
                AbsR[i][j] = Abs(R[i][j]) + eps; // epsilon guards near-parallel edges
            }

        Vec3 d = b.center - a.center;
        float t[3] = { d.Dot(A[0]), d.Dot(A[1]), d.Dot(A[2]) };
        const Vec3& ea = a.halfExtents;
        const Vec3& eb = b.halfExtents;
        float ra, rb;

        // Axes A0, A1, A2
        for (int i = 0; i < 3; ++i)
        {
            ra = ea[i];
            rb = eb[0] * AbsR[i][0] + eb[1] * AbsR[i][1] + eb[2] * AbsR[i][2];
            if (Abs(t[i]) > ra + rb) return false;
        }

        // Axes B0, B1, B2
        for (int j = 0; j < 3; ++j)
        {
            ra = ea[0] * AbsR[0][j] + ea[1] * AbsR[1][j] + ea[2] * AbsR[2][j];
            rb = eb[j];
            if (Abs(t[0] * R[0][j] + t[1] * R[1][j] + t[2] * R[2][j]) > ra + rb) return false;
        }

        // A0 x B0..B2
        ra = ea[1] * AbsR[2][0] + ea[2] * AbsR[1][0]; rb = eb[1] * AbsR[0][2] + eb[2] * AbsR[0][1];
        if (Abs(t[2] * R[1][0] - t[1] * R[2][0]) > ra + rb) return false;
        ra = ea[1] * AbsR[2][1] + ea[2] * AbsR[1][1]; rb = eb[0] * AbsR[0][2] + eb[2] * AbsR[0][0];
        if (Abs(t[2] * R[1][1] - t[1] * R[2][1]) > ra + rb) return false;
        ra = ea[1] * AbsR[2][2] + ea[2] * AbsR[1][2]; rb = eb[0] * AbsR[0][1] + eb[1] * AbsR[0][0];
        if (Abs(t[2] * R[1][2] - t[1] * R[2][2]) > ra + rb) return false;

        // A1 x B0..B2
        ra = ea[0] * AbsR[2][0] + ea[2] * AbsR[0][0]; rb = eb[1] * AbsR[1][2] + eb[2] * AbsR[1][1];
        if (Abs(t[0] * R[2][0] - t[2] * R[0][0]) > ra + rb) return false;
        ra = ea[0] * AbsR[2][1] + ea[2] * AbsR[0][1]; rb = eb[0] * AbsR[1][2] + eb[2] * AbsR[1][0];
        if (Abs(t[0] * R[2][1] - t[2] * R[0][1]) > ra + rb) return false;
        ra = ea[0] * AbsR[2][2] + ea[2] * AbsR[0][2]; rb = eb[0] * AbsR[1][1] + eb[1] * AbsR[1][0];
        if (Abs(t[0] * R[2][2] - t[2] * R[0][2]) > ra + rb) return false;

        // A2 x B0..B2
        ra = ea[0] * AbsR[1][0] + ea[1] * AbsR[0][0]; rb = eb[1] * AbsR[2][2] + eb[2] * AbsR[2][1];
        if (Abs(t[1] * R[0][0] - t[0] * R[1][0]) > ra + rb) return false;
        ra = ea[0] * AbsR[1][1] + ea[1] * AbsR[0][1]; rb = eb[0] * AbsR[2][2] + eb[2] * AbsR[2][0];
        if (Abs(t[1] * R[0][1] - t[0] * R[1][1]) > ra + rb) return false;
        ra = ea[0] * AbsR[1][2] + ea[1] * AbsR[0][2]; rb = eb[0] * AbsR[2][1] + eb[1] * AbsR[2][0];
        if (Abs(t[1] * R[0][2] - t[0] * R[1][2]) > ra + rb) return false;

        return true;
    }

    inline bool Intersects(const AABB& a, const OBB& b) noexcept
    {
        return Intersects(OBB::FromAABB(a), b);
    }

    //============================================================
    // Plane classification
    //============================================================
    enum class PlaneSide : uint8_t
    {
        Back = 0,         // entirely on the negative side
        Front = 1,        // entirely on the normal side
        Intersecting = 2  // straddles the plane
    };

    namespace detail
    {
        inline PlaneSide ClassifyAgainstPlane(float signedDist, float radius) noexcept
        {
            if (signedDist > radius) return PlaneSide::Front;
            if (signedDist < -radius) return PlaneSide::Back;
            return PlaneSide::Intersecting;
        }
    }

    inline PlaneSide Classify(const Plane& plane, const Sphere& s) noexcept
    {
        return detail::ClassifyAgainstPlane(plane.Distance(s.center), s.radius);
    }

    inline PlaneSide Classify(const Plane& plane, const AABB& box) noexcept
    {
        Vec3 e = box.Extents();
        float r = e.x * Abs(plane.normal.x) + e.y * Abs(plane.normal.y) + e.z * Abs(plane.normal.z);
        return detail::ClassifyAgainstPlane(plane.Distance(box.Center()), r);
    }

    inline PlaneSide Classify(const Plane& plane, const OBB& box) noexcept
    {
        Vec3 ax[3];
        box.Axes(ax);
        float r = box.halfExtents.x * Abs(plane.normal.Dot(ax[0]))
                + box.halfExtents.y * Abs(plane.normal.Dot(ax[1]))
                + box.halfExtents.z * Abs(plane.normal.Dot(ax[2]));
        return detail::ClassifyAgainstPlane(plane.Distance(box.center), r);
    }

    //============================================================
    // Ray casts (ray.direction is unit length; t is distance along the ray)
    // A ray starting inside the shape hits at t = 0.
    //============================================================

    namespace detail
    {
        // Slab test against [-e, e] in local space; returns entry distance
        inline bool RaySlabs(const Vec3& o, const Vec3& d, const Vec3& lo, const Vec3& hi, float tMax, float& tHit) noexcept
        {
            float tMin = 0.0f;
            for (int i = 0; i < 3; ++i)
            {
                if (Abs(d[i]) < 1e-12f)
                {
                    if (o[i] < lo[i] || o[i] > hi[i])
                        return false;
                }
                else
                {
                    float inv = 1.0f / d[i];
                    float t1 = (lo[i] - o[i]) * inv;
                    float t2 = (hi[i] - o[i]) * inv;
                    if (t1 > t2) Swap(t1, t2);
                    tMin = Max(tMin, t1);
                    tMax = Min(tMax, t2);
                    if (tMin > tMax)
                        return false;
                }
            }
            tHit = tMin;
            return true;
        }

        // Ray (unit dir) vs sphere; t = 0 if origin is inside
        inline bool RaySphere(const Vec3& o, const Vec3& d, const Vec3& c, float r, float& t) noexcept
        {
            Vec3 m = o - c;
            float b = m.Dot(d);
            float cc = m.Dot(m) - r * r;
            if (cc > 0.0f && b > 0.0f)
                return false;
            float disc = b * b - cc;
            if (disc < 0.0f)
                return false;
            t = Max(0.0f, -b - sqrtf(disc));
            return true;
        }
    }

    inline bool Raycast(const Ray& ray, const OBB& box, float& t) noexcept
    {
        Vec3 ax[3];
        box.Axes(ax);
        Vec3 rel = ray.origin - box.center;
        Vec3 o(rel.Dot(ax[0]), rel.Dot(ax[1]), rel.Dot(ax[2]));
        Vec3 d(ray.direction.Dot(ax[0]), ray.direction.Dot(ax[1]), ray.direction.Dot(ax[2]));
        return detail::RaySlabs(o, d, -box.halfExtents, box.halfExtents, INFINITY_F, t);
    }

    inline bool Raycast(const Ray& ray, const Capsule& cap, float& t) noexcept
    {
        const Vec3& ro = ray.origin;
        const Vec3& rd = ray.direction;
        float best = INFINITY_F;
        float hit;

        // Cylindrical body
        Vec3 ba = cap.b - cap.a;
        Vec3 oa = ro - cap.a;
        float baba = ba.Dot(ba);
        float bard = ba.Dot(rd);
        float baoa = ba.Dot(oa);
        float rdoa = rd.Dot(oa);
        float oaoa = oa.Dot(oa);
        float A = baba - bard * bard;
        if (A > 1e-12f)
        {
            float B = baba * rdoa - baoa * bard;
            float C = baba * oaoa - baoa * baoa - cap.radius * cap.radius * baba;
            float h = B * B - A * C;
            if (h >= 0.0f)
            {
                float tb = (-B - sqrtf(h)) / A;
                float y = baoa + tb * bard;
                if (y > 0.0f && y < baba)
                {
                    if (tb >= 0.0f)
                        best = tb;
                    else if (C <= 0.0f)
                        best = 0.0f; // origin inside the body
                }
            }
        }

        // End caps
        if (detail::RaySphere(ro, rd, cap.a, cap.radius, hit)) best = Min(best, hit);
        if (detail::RaySphere(ro, rd, cap.b, cap.radius, hit)) best = Min(best, hit);

        if (best == INFINITY_F)
            return false;
        t = best;
        return true;
    }

    //============================================================
    // Swept tests
    // The first shape moves by `motion` over t in [0, 1]; the second is static.
    // Shapes already touching at t = 0 report t = 0.
    //============================================================

    // Moving sphere vs static sphere
    inline bool Sweep(const Sphere& moving, const Vec3& motion, const Sphere& target, SweepHit& hit) noexcept
    {
        Vec3 s = moving.center - target.center;
        float r = moving.radius + target.radius;
        float c = s.Dot(s) - r * r;

        float t;
        if (c <= 0.0f)
        {
            t = 0.0f;
        }
        else
        {
            float a = motion.Dot(motion);
            float b = motion.Dot(s);
            if (a < 1e-12f || b >= 0.0f)
                return false; // not moving, or moving apart
            float disc = b * b - a * c;
            if (disc < 0.0f)
                return false;
            t = (-b - sqrtf(disc)) / a;
            if (t > 1.0f)
                return false;
        }

        Vec3 centerAtT = moving.center + motion * t;
        Vec3 n = (centerAtT - target.center).Normalized();
        hit.t = t;
        hit.normal = n;
        hit.point = target.center + n * target.radius;
        return true;
    }

    // Moving sphere vs plane (5.5.3)
    inline bool Sweep(const Sphere& moving, const Vec3& motion, const Plane& plane, SweepHit& hit) noexcept
    {
        float dist = plane.Distance(moving.center);
        if (Abs(dist) <= moving.radius)
        {
            hit.t = 0.0f;
            hit.normal = dist >= 0.0f ? plane.normal : -plane.normal;
            hit.point = moving.center - plane.normal * dist;
            return true;
        }

        float denom = plane.normal.Dot(motion);
        if (denom * dist >= 0.0f)
            return false; // parallel or moving away

        float r = dist > 0.0f ? moving.radius : -moving.radius;
        float t = (r - dist) / denom;
        if (t > 1.0f)
            return false;

        hit.t = t;
        hit.normal = dist > 0.0f ? plane.normal : -plane.normal;
        hit.point = moving.center + motion * t - plane.normal * r;
        return true;
    }

    namespace detail
    {
        inline Vec3 AABBCorner(const AABB& b, int n) noexcept
        {
            return Vec3((n & 1) ? b.max.x : b.min.x, (n & 2) ? b.max.y : b.min.y, (n & 4) ? b.max.z : b.min.z);
        }

        // Segment p0 -> p0 + motion (t in [0, 1]) vs capsule
        inline bool SegmentCapsule(const Vec3& p0, const Vec3& motion, const Vec3& a, const Vec3& b, float r, float& t) noexcept
        {
            float len = motion.Length();
            if (len < 1e-12f)
                return false;
            Ray ray;
            ray.origin = p0;
            ray.direction = motion / len;
            float dist;
            if (!Raycast(ray, Capsule(a, b, r), dist) || dist > len)
                return false;
            t = dist / len;
            return true;
        }
    }

    // Moving sphere vs static AABB (5.5.7)
    inline bool Sweep(const Sphere& moving, const Vec3& motion, const AABB& box, SweepHit& hit) noexcept
    {
        float t;
        float r = moving.radius;

        if (box.DistanceSq(moving.center) <= r * r)
        {
            t = 0.0f;
        }
        else
        {
            // Ray vs box expanded by r
            Vec3 rv(r, r, r);
            float tSlab;
            if (!detail::RaySlabs(moving.center, motion, box.min - rv, box.max + rv, 1.0f, tSlab))
                return false;

            Vec3 p = moving.center + motion * tSlab;
            int u = 0, v = 0;
            if (p.x < box.min.x) u |= 1;
            if (p.x > box.max.x) v |= 1;
            if (p.y < box.min.y) u |= 2;
            if (p.y > box.max.y) v |= 2;
            if (p.z < box.min.z) u |= 4;
            if (p.z > box.max.z) v |= 4;
            int m = u + v;

            if (m == 7)
            {
                // Vertex region: test the three edge capsules meeting at the vertex
                float best = INFINITY_F, te;
                Vec3 corner = detail::AABBCorner(box, v);
                if (detail::SegmentCapsule(moving.center, motion, corner, detail::AABBCorner(box, v ^ 1), r, te)) best = Min(best, te);
                if (detail::SegmentCapsule(moving.center, motion, corner, detail::AABBCorner(box, v ^ 2), r, te)) best = Min(best, te);
                if (detail::SegmentCapsule(moving.center, motion, corner, detail::AABBCorner(box, v ^ 4), r, te)) best = Min(best, te);
                if (best == INFINITY_F)
                    return false;
                t = best;
            }
            else if ((m & (m - 1)) == 0)
            {
                t = tSlab; // face region
            }
            else
            {
                // Edge region: test the capsule along that edge
                if (!detail::SegmentCapsule(moving.center, motion, detail::AABBCorner(box, u ^ 7), detail::AABBCorner(box, v), r, t))
                    return false;
            }
        }

        Vec3 centerAtT = moving.center + motion * t;
        Vec3 q = box.ClosestPoint(centerAtT);
        Vec3 n = centerAtT - q;
        hit.t = t;
        hit.point = q;
        hit.normal = (n.LengthSq() > 1e-12f) ? n.Normalized() : (-motion).Normalized();
        return true;
    }

    // Moving AABB vs static AABB (5.5.8)
    inline bool Sweep(const AABB& moving, const Vec3& motion, const AABB& target, SweepHit& hit) noexcept
    {
        if (moving.Intersects(target))
        {
            hit.t = 0.0f;
            hit.point = target.ClosestPoint(moving.Center());
            hit.normal = (moving.Center() - target.Center()).Normalized();
            return true;
        }

        float tFirst = 0.0f;
        float tLast = 1.0f;
        int hitAxis = -1;

        for (int i = 0; i < 3; ++i)
        {
            float v = motion[i];
            if (v < 0.0f)
            {
                if (moving.max[i] < target.min[i]) return false; // moving away
                if (moving.min[i] > target.max[i])
                {
                    float tEnter = (target.max[i] - moving.min[i]) / v;
                    if (tEnter > tFirst) { tFirst = tEnter; hitAxis = i; }
                }
                if (moving.max[i] > target.min[i])
                    tLast = Min(tLast, (target.min[i] - moving.max[i]) / v);
            }
            else if (v > 0.0f)
            {
                if (moving.min[i] > target.max[i]) return false;
                if (moving.max[i] < target.min[i])
                {
                    float tEnter = (target.min[i] - moving.max[i]) / v;
                    if (tEnter > tFirst) { tFirst = tEnter; hitAxis = i; }
                }
                if (moving.min[i] < target.max[i])
                    tLast = Min(tLast, (target.max[i] - moving.min[i]) / v);
            }
            else if (moving.max[i] < target.min[i] || moving.min[i] > target.max[i])
            {
                return false; // separated on a static axis
            }

            if (tFirst > tLast)
                return false;
        }

        if (hitAxis < 0)
            return false;

        Vec3 n = Vec3::Zero();
        n[hitAxis] = motion[hitAxis] > 0.0f ? -1.0f : 1.0f;
        hit.t = tFirst;
        hit.normal = n;
        hit.point = target.ClosestPoint(moving.Center() + motion * tFirst);
        return true;
    }

    //============================================================
    // 2D
    //============================================================

    inline Vec2 ClosestPointOnSegment2D(const Vec2& p, const Vec2& a, const Vec2& b, float* outT = nullptr) noexcept
    {
        Vec2 ab = b - a;
        float lenSq = ab.LengthSq();
        float t = (lenSq > 1e-12f) ? Clamp((p - a).Dot(ab) / lenSq, 0.0f, 1.0f) : 0.0f;
        if (outT) *outT = t;
        return a + ab * t;
    }

    constexpr bool Intersects(const Circle& a, const Circle& b) noexcept
    {
        float r = a.radius + b.radius;
        return (a.center - b.center).LengthSq() <= r * r;
    }

    constexpr bool Intersects(const Circle& c, const Rect& r) noexcept
    {
        return (r.ClosestPoint(c.center) - c.center).LengthSq() <= c.radius * c.radius;
    }

    constexpr bool Intersects(const Rect& a, const Rect& b) noexcept
    {
        return a.Overlaps(b);
    }

    // Proper intersection of segments ab and cd. Collinear overlaps are reported as no hit.
    inline bool SegmentIntersect2D(const Vec2& a, const Vec2& b, const Vec2& c, const Vec2& d,
        Vec2* outPoint = nullptr, float* outT = nullptr) noexcept
    {
        Vec2 r = b - a;
        Vec2 s = d - c;
        float denom = r.Cross(s);
        if (Abs(denom) < 1e-12f)
            return false;
        Vec2 ac = c - a;
        float t = ac.Cross(s) / denom;
        float u = ac.Cross(r) / denom;
        if (t < 0.0f || t > 1.0f || u < 0.0f || u > 1.0f)
            return false;
        if (outPoint) *outPoint = a + r * t;
        if (outT) *outT = t;
        return true;
    }

    // Works for either winding; points on an edge count as inside
    constexpr bool PointInTriangle2D(const Vec2& p, const Vec2& a, const Vec2& b, const Vec2& c) noexcept
    {
        float d1 = (b - a).Cross(p - a);
        float d2 = (c - b).Cross(p - b);
        float d3 = (a - c).Cross(p - c);
        bool hasNeg = d1 < 0.0f || d2 < 0.0f || d3 < 0.0f;
        bool hasPos = d1 > 0.0f || d2 > 0.0f || d3 > 0.0f;
        return !(hasNeg && hasPos);
    }

    // Intersection points of two circles; returns how many (0, 1 or 2; 0 for coincident circles)
    inline int IntersectCircles(const Circle& a, const Circle& b, Vec2& p0, Vec2& p1) noexcept
    {
        Vec2 d = b.center - a.center;
        float dist = d.Length();
        if (dist < 1e-12f || dist > a.radius + b.radius || dist < Abs(a.radius - b.radius))
            return 0;
        float along = (a.radius * a.radius - b.radius * b.radius + dist * dist) / (2.0f * dist);
        float h = sqrtf(Max(0.0f, a.radius * a.radius - along * along));
        Vec2 dir = d / dist;
        Vec2 mid = a.center + dir * along;
        Vec2 off = dir.Perpendicular() * h;
        p0 = mid + off;
        p1 = mid - off;
        return h < 1e-6f ? 1 : 2;
    }

    // Winding-number test; handles concave and self-intersecting polygons
    inline bool PointInPolygon(const Vec2* points, int count, const Vec2& p) noexcept
    {
        int winding = 0;
        for (int i = 0; i < count; ++i)
        {
            const Vec2& a = points[i];
            const Vec2& b = points[(i + 1) % count];
            float side = (b - a).Cross(p - a);
            if (a.y <= p.y)
            {
                if (b.y > p.y && side > 0.0f)
                    ++winding;
            }
            else if (b.y <= p.y && side < 0.0f)
            {
                --winding;
            }
        }
        return winding != 0;
    }

    //============================================================
    // Lines and rays
    //============================================================

    // Closest point to p on the infinite line through origin along direction; outT in direction units
    inline Vec3 ClosestPointOnLine(const Vec3& p, const Vec3& origin, const Vec3& direction, float* outT = nullptr) noexcept
    {
        float lenSq = direction.LengthSq();
        float t = lenSq > 1e-12f ? (p - origin).Dot(direction) / lenSq : 0.0f;
        if (outT) *outT = t;
        return origin + direction * t;
    }

    // Closest point to p on the ray (t >= 0, distance along the unit direction)
    inline Vec3 ClosestPointOnRay(const Vec3& p, const Ray& ray, float* outT = nullptr) noexcept
    {
        float t = Max(0.0f, (p - ray.origin).Dot(ray.direction));
        if (outT) *outT = t;
        return ray.GetPoint(t);
    }

    // Closest points between infinite lines p1 + s * d1 and p2 + t * d2.
    // Returns false (and s = t = 0 projections) when the lines are parallel.
    inline bool ClosestPointsLines(const Vec3& p1, const Vec3& d1, const Vec3& p2, const Vec3& d2, float& s, float& t) noexcept
    {
        Vec3 r = p1 - p2;
        float a = d1.Dot(d1), b = d1.Dot(d2), c = d1.Dot(r), e = d2.Dot(d2), f = d2.Dot(r);
        float denom = a * e - b * b;
        if (Abs(denom) < 1e-12f * Max(1.0f, a * e))
        {
            s = 0.0f;
            t = e > 1e-12f ? f / e : 0.0f;
            return false;
        }
        s = (b * f - c * e) / denom;
        t = (a * f - b * c) / denom;
        return true;
    }

    // Closest points between two rays (both parameters clamped to >= 0); returns the squared distance
    inline float ClosestPointsRays(const Ray& a, const Ray& b, float& ta, float& tb, Vec3& pa, Vec3& pb) noexcept
    {
        ClosestPointsLines(a.origin, a.direction, b.origin, b.direction, ta, tb);
        if (ta < 0.0f)
        {
            ta = 0.0f;
            tb = Max(0.0f, (a.origin - b.origin).Dot(b.direction));
        }
        if (tb < 0.0f)
        {
            tb = 0.0f;
            ta = Max(0.0f, (b.origin - a.origin).Dot(a.direction));
        }
        pa = a.GetPoint(ta);
        pb = b.GetPoint(tb);
        return (pa - pb).LengthSq();
    }

    //============================================================
    // Plane intersections
    //============================================================

    // Line where two planes meet (point on the line, unit direction); false if parallel
    inline bool IntersectPlanes(const Plane& a, const Plane& b, Vec3& point, Vec3& direction) noexcept
    {
        Vec3 dir = a.normal.Cross(b.normal);
        float lenSq = dir.LengthSq();
        if (lenSq < 1e-12f)
            return false;
        point = (dir.Cross(b.normal) * a.distance + a.normal.Cross(dir) * b.distance) / lenSq;
        direction = dir / sqrtf(lenSq);
        return true;
    }

    // Point shared by three planes; false if any two are parallel
    inline bool IntersectPlanes(const Plane& a, const Plane& b, const Plane& c, Vec3& point) noexcept
    {
        Vec3 bc = b.normal.Cross(c.normal);
        float denom = a.normal.Dot(bc);
        if (Abs(denom) < 1e-12f)
            return false;
        point = (bc * -a.distance + c.normal.Cross(a.normal) * -b.distance + a.normal.Cross(b.normal) * -c.distance) / denom;
        return true;
    }

    //============================================================
    // Segment / capsule vs AABB
    //============================================================

    // Squared distance between segment ab and box (0 when they touch); outT is the segment parameter
    inline float DistanceSqSegmentAABB(const Vec3& a, const Vec3& b, const AABB& box, float* outT = nullptr) noexcept
    {
        float segLen = (b - a).Length();
        if (box.Contains(a) || segLen < 1e-6f)
        {
            if (outT) *outT = 0.0f;
            return (Vec3::Clamp(a, box.min, box.max) - a).LengthSq();
        }
        float t;
        if (Raycast(Ray(a, b - a), OBB::FromAABB(box), t) && t <= segLen)
        {
            if (outT) *outT = t / segLen;
            return 0.0f;
        }
        constexpr float invPhi = 0.6180339887f;
        float lo = 0.0f, hi = 1.0f;
        auto distSq = [&](float s) { Vec3 p = a + (b - a) * s; return (Vec3::Clamp(p, box.min, box.max) - p).LengthSq(); };
        float x1 = hi - (hi - lo) * invPhi, x2 = lo + (hi - lo) * invPhi;
        float f1 = distSq(x1), f2 = distSq(x2);
        for (int i = 0; i < 40; ++i)
        {
            if (f1 < f2)
            {
                hi = x2; x2 = x1; f2 = f1;
                x1 = hi - (hi - lo) * invPhi; f1 = distSq(x1);
            }
            else
            {
                lo = x1; x1 = x2; f1 = f2;
                x2 = lo + (hi - lo) * invPhi; f2 = distSq(x2);
            }
        }
        float s = (lo + hi) * 0.5f;
        float best = distSq(s);
        float d0 = distSq(0.0f), d1 = distSq(1.0f);
        if (d0 < best) { best = d0; s = 0.0f; }
        if (d1 < best) { best = d1; s = 1.0f; }
        if (outT) *outT = s;
        return best;
    }

    inline bool Intersects(const Capsule& cap, const AABB& box) noexcept
    {
        return DistanceSqSegmentAABB(cap.a, cap.b, box) <= cap.radius * cap.radius;
    }

    inline bool Intersects(const AABB& box, const Capsule& cap) noexcept
    {
        return Intersects(cap, box);
    }

    //============================================================
    // Fitting
    //============================================================

    // Eigen decomposition of a symmetric 3x3 matrix (cyclic Jacobi). Eigenvectors are the rows of vectors.
    inline void SymmetricEigen(const Mat3x3& matrix, Vec3& values, Mat3x3& vectors) noexcept
    {
        float a[3][3];
        for (int i = 0; i < 3; ++i)
            for (int j = 0; j < 3; ++j)
                a[i][j] = matrix.m[i][j];
        float v[3][3] = { { 1.0f, 0.0f, 0.0f }, { 0.0f, 1.0f, 0.0f }, { 0.0f, 0.0f, 1.0f } };
        for (int sweep = 0; sweep < 32; ++sweep)
        {
            float off = a[0][1] * a[0][1] + a[0][2] * a[0][2] + a[1][2] * a[1][2];
            if (off < 1e-20f)
                break;
            for (int p = 0; p < 2; ++p)
                for (int q = p + 1; q < 3; ++q)
                {
                    if (Abs(a[p][q]) < 1e-20f)
                        continue;
                    float theta = (a[q][q] - a[p][p]) / (2.0f * a[p][q]);
                    float t = (theta >= 0.0f ? 1.0f : -1.0f) / (Abs(theta) + sqrtf(theta * theta + 1.0f));
                    float c = 1.0f / sqrtf(t * t + 1.0f);
                    float s = t * c;
                    for (int k = 0; k < 3; ++k)
                    {
                        float akp = a[k][p], akq = a[k][q];
                        a[k][p] = c * akp - s * akq;
                        a[k][q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < 3; ++k)
                    {
                        float apk = a[p][k], aqk = a[q][k];
                        a[p][k] = c * apk - s * aqk;
                        a[q][k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < 3; ++k)
                    {
                        float vkp = v[k][p], vkq = v[k][q];
                        v[k][p] = c * vkp - s * vkq;
                        v[k][q] = s * vkp + c * vkq;
                    }
                }
        }
        values = Vec3(a[0][0], a[1][1], a[2][2]);
        vectors = Mat3x3(v[0][0], v[1][0], v[2][0], v[0][1], v[1][1], v[2][1], v[0][2], v[1][2], v[2][2]);
    }

    // Covariance matrix of a point set (about its mean)
    inline Mat3x3 Covariance(const Vec3* points, int count, Vec3* outMean = nullptr) noexcept
    {
        Vec3 mean = Vec3::Zero();
        for (int i = 0; i < count; ++i)
            mean += points[i];
        if (count > 0)
            mean = mean / static_cast<float>(count);
        if (outMean) *outMean = mean;
        float c[6] = {};
        for (int i = 0; i < count; ++i)
        {
            Vec3 d = points[i] - mean;
            c[0] += d.x * d.x; c[1] += d.x * d.y; c[2] += d.x * d.z;
            c[3] += d.y * d.y; c[4] += d.y * d.z; c[5] += d.z * d.z;
        }
        float inv = count > 0 ? 1.0f / static_cast<float>(count) : 0.0f;
        return Mat3x3(c[0] * inv, c[1] * inv, c[2] * inv, c[1] * inv, c[3] * inv, c[4] * inv, c[2] * inv, c[4] * inv, c[5] * inv);
    }

    // Oriented box from the principal axes of the points (PCA); tight for elongated sets, never smaller than needed
    inline OBB OBBFromPoints(const Vec3* points, int count) noexcept
    {
        if (count <= 0)
            return OBB();
        Mat3x3 cov = Covariance(points, count);
        Vec3 values;
        Mat3x3 axes;
        SymmetricEigen(cov, values, axes);
        Vec3 r0 = axes.Row(0).Normalized();
        Vec3 r1 = (axes.Row(1) - r0 * r0.Dot(axes.Row(1))).Normalized();
        if (r1.LengthSq() < 0.5f)
        {
            Vec3 b;
            Vec3::OrthonormalBasis(r0, r1, b);
        }
        Vec3 r2 = r0.Cross(r1);
        Mat3x3 basis(r0, r1, r2);
        Vec3 lo(INFINITY_F), hi(-INFINITY_F);
        for (int i = 0; i < count; ++i)
        {
            Vec3 local(points[i].Dot(r0), points[i].Dot(r1), points[i].Dot(r2));
            lo = Vec3::Min(lo, local);
            hi = Vec3::Max(hi, local);
        }
        Vec3 localCenter = (lo + hi) * 0.5f;
        Vec3 center = r0 * localCenter.x + r1 * localCenter.y + r2 * localCenter.z;
        return OBB(center, (hi - lo) * 0.5f, basis.ToQuat());
    }

    // Bounding sphere (Ritter 1990): close to minimal, two passes
    inline Sphere SphereFromPoints(const Vec3* points, int count) noexcept
    {
        if (count <= 0)
            return Sphere();
        const Vec3& start = points[0];
        int far1 = 0;
        float best = -1.0f;
        for (int i = 0; i < count; ++i)
        {
            float d = (points[i] - start).LengthSq();
            if (d > best) { best = d; far1 = i; }
        }
        int far2 = far1;
        best = -1.0f;
        for (int i = 0; i < count; ++i)
        {
            float d = (points[i] - points[far1]).LengthSq();
            if (d > best) { best = d; far2 = i; }
        }
        Vec3 center = (points[far1] + points[far2]) * 0.5f;
        float radius = sqrtf(best) * 0.5f;
        for (int i = 0; i < count; ++i)
        {
            float d = (points[i] - center).Length();
            if (d > radius)
            {
                float newRadius = (radius + d) * 0.5f;
                center = center + (points[i] - center) * ((newRadius - radius) / d);
                radius = newRadius;
            }
        }
        return Sphere(center, radius);
    }

    //============================================================
    // Batch operations
    //============================================================

    inline void TransformPoints(const Mat4x4& m, const Vec3* in, Vec3* out, int count) noexcept
    {
        for (int i = 0; i < count; ++i)
            out[i] = m.TransformPoint(in[i]);
    }

    inline void TransformDirections(const Mat4x4& m, const Vec3* in, Vec3* out, int count) noexcept
    {
        for (int i = 0; i < count; ++i)
            out[i] = m.TransformDirection(in[i]);
    }

    // outVisible[i] = 1 when boxes[i] is at least partially inside; returns the visible count
    inline int FrustumCullAABBs(const Frustum& frustum, const AABB* boxes, int count, uint8_t* outVisible) noexcept
    {
        int visible = 0;
        for (int i = 0; i < count; ++i)
        {
            bool inside = frustum.Contains(boxes[i]) != Frustum::ContainmentType::Disjoint;
            outVisible[i] = inside ? 1 : 0;
            visible += inside ? 1 : 0;
        }
        return visible;
    }

    inline int FrustumCullSpheres(const Frustum& frustum, const Sphere* spheres, int count, uint8_t* outVisible) noexcept
    {
        int visible = 0;
        for (int i = 0; i < count; ++i)
        {
            bool inside = frustum.Intersects(spheres[i]);
            outVisible[i] = inside ? 1 : 0;
            visible += inside ? 1 : 0;
        }
        return visible;
    }
} // namespace xg
