// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.editor
{
    // Where a dragged asset sits on the surface under the mouse. bottom is how far the lowest point of the asset lies
    // below its pivot at its own (source) rotation: pivot.y minus the bounds' min y. Upright keeps the source rotation
    // and lifts the pivot by bottom along +Y; aligned turns +Y onto the surface normal first and lifts along the normal,
    // which keeps the same lowest point on the surface because the turn is rigid.
    public static class PlacementMath
    {
        public static readonly Vector3 Up = new(0.0f, 1.0f, 0.0f);

        public static (Vector3 Position, Quaternion Rotation) RestOn(Vector3 hit, Vector3 normal, Quaternion source, float bottom, bool align)
        {
            if (!align || !(normal.LengthSquared() > 1e-8f))
                return (new Vector3(hit.x, hit.y + bottom, hit.z), source);
            Vector3 n = normal.Normalized();
            Quaternion turn = Quaternion.FromToRotation(Up, n);
            return (new Vector3(hit.x + n.x * bottom, hit.y + n.y * bottom, hit.z + n.z * bottom), (turn * source).Normalized());
        }

        // The distance along the ray (direction need not be unit length; the result is in its units) to the triangle
        // a, b, c, either side facing; null when it misses.
        public static float? RayTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = new(b.x - a.x, b.y - a.y, b.z - a.z);
            Vector3 e2 = new(c.x - a.x, c.y - a.y, c.z - a.z);
            Vector3 p = Vector3.Cross(direction, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f)
                return null;
            float inv = 1.0f / det;
            Vector3 s = new(origin.x - a.x, origin.y - a.y, origin.z - a.z);
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0.0f || u > 1.0f)
                return null;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(direction, q) * inv;
            if (v < 0.0f || u + v > 1.0f)
                return null;
            float t = Vector3.Dot(e2, q) * inv;
            return t >= 0.0f ? t : null;
        }
    }
}
