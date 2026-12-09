// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Managed mirror of xgBase/math/xgPolygon.h: simple 2D polygon queries (pure C#) and the
// convex hull (native).

namespace xg.math
{
    public static class Polygon
    {
        // Positive for counter-clockwise winding
        public static float SignedArea(ReadOnlySpan<Vector2> points)
        {
            int count = points.Length;
            float twice = 0f;
            for (int i = 0; i < count; ++i)
            {
                Vector2 a = points[i], b = points[(i + 1) % count];
                twice += a.x * b.y - b.x * a.y;
            }
            return twice * 0.5f;
        }

        public static float Area(ReadOnlySpan<Vector2> points) => MathF.Abs(SignedArea(points));
        public static bool IsCounterClockwise(ReadOnlySpan<Vector2> points) => SignedArea(points) > 0f;

        // Area centroid (vertex average for degenerate polygons)
        public static Vector2 Centroid(ReadOnlySpan<Vector2> points)
        {
            int count = points.Length;
            if (count == 0)
                return new Vector2(0f, 0f);
            float twice = 0f;
            Vector2 c = new(0f, 0f);
            for (int i = 0; i < count; ++i)
            {
                Vector2 a = points[i], b = points[(i + 1) % count];
                float cross = a.x * b.y - b.x * a.y;
                twice += cross;
                c += (a + b) * cross;
            }
            if (MathF.Abs(twice) < 1e-12f)
            {
                Vector2 avg = new(0f, 0f);
                foreach (Vector2 p in points)
                    avg += p;
                return avg / count;
            }
            return c / (3f * twice);
        }

        // True when every turn has the same direction (collinear vertices allowed)
        public static bool IsConvex(ReadOnlySpan<Vector2> points)
        {
            int count = points.Length;
            if (count < 3)
                return false;
            int sign = 0;
            for (int i = 0; i < count; ++i)
            {
                Vector2 a = points[i], b = points[(i + 1) % count], c = points[(i + 2) % count];
                float cross = Vector2.Cross(b - a, c - b);
                if (MathF.Abs(cross) < 1e-12f)
                    continue;
                int s = cross > 0f ? 1 : -1;
                if (sign == 0)
                    sign = s;
                else if (s != sign)
                    return false;
            }
            return sign != 0;
        }

        public static void Reverse(Span<Vector2> points) => points.Reverse();

        // Winding-number test; handles concave and self-intersecting polygons
        public static bool Contains(ReadOnlySpan<Vector2> points, Vector2 p) => Geometry.PointInPolygon(points, p);

        // Counter-clockwise hull (monotone chain); hull needs points.Length + 1 elements. Returns the hull size.
        public static unsafe int ConvexHull(ReadOnlySpan<Vector2> points, Span<Vector2> hull)
        {
            if (hull.Length < points.Length + 1)
                throw new ArgumentException("hull needs points.Length + 1 elements", nameof(hull));
            fixed (Vector2* p = points)
            fixed (Vector2* h = hull)
                return NativeMathExt.ConvexHull2D(p, points.Length, h);
        }
    }
}
