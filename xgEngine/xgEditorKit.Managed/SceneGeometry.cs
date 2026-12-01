// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.editor
{
    // An axis-aligned box in world space.
    public readonly record struct WorldBounds(Vector3 Min, Vector3 Max)
    {
        public Vector3 Center => new((Min.x + Max.x) * 0.5f, (Min.y + Max.y) * 0.5f, (Min.z + Max.z) * 0.5f);
        public Vector3 Size => new(Max.x - Min.x, Max.y - Min.y, Max.z - Min.z);

        public WorldBounds Union(WorldBounds other) => new(
            new Vector3(MathF.Min(Min.x, other.Min.x), MathF.Min(Min.y, other.Min.y), MathF.Min(Min.z, other.Min.z)),
            new Vector3(MathF.Max(Max.x, other.Max.x), MathF.Max(Max.y, other.Max.y), MathF.Max(Max.z, other.Max.z)));
    }

    // A box in world space with its own orientation: a model's local bounds placed by a world matrix (row vectors). A
    // sheared matrix gives the axis-aligned box around it instead.
    public sealed class WorldBox
    {
        // How far boxes may touch or sink into each other before they count as overlapping.
        public const double Tolerance = 1e-3;

        private readonly double[] _center = new double[3];
        private readonly double[][] _axes = [new double[3], new double[3], new double[3]];
        private readonly double[] _half = new double[3];

        private WorldBox()
        {
        }

        public WorldBounds Bounds { get; private init; }

        public static WorldBox From(Vector3 min, Vector3 max, ReadOnlySpan<float> world)
        {
            double[] lo = [double.MaxValue, double.MaxValue, double.MaxValue];
            double[] hi = [double.MinValue, double.MinValue, double.MinValue];
            for (int corner = 0; corner < 8; corner++)
            {
                double x = (corner & 1) != 0 ? max.x : min.x;
                double y = (corner & 2) != 0 ? max.y : min.y;
                double z = (corner & 4) != 0 ? max.z : min.z;
                for (int i = 0; i < 3; i++)
                {
                    double v = x * world[i] + y * world[4 + i] + z * world[8 + i] + world[12 + i];
                    lo[i] = Math.Min(lo[i], v);
                    hi[i] = Math.Max(hi[i], v);
                }
            }
            WorldBox box = new()
            {
                Bounds = new WorldBounds(new Vector3((float)lo[0], (float)lo[1], (float)lo[2]), new Vector3((float)hi[0], (float)hi[1], (float)hi[2])),
            };
            double[] size = [(max.x - min.x) * 0.5, (max.y - min.y) * 0.5, (max.z - min.z) * 0.5];
            bool straight = true;
            int known = 0;
            for (int a = 0; a < 3; a++)
            {
                double[] axis = [world[a * 4], world[a * 4 + 1], world[a * 4 + 2]];
                double length = Math.Sqrt(Dot(axis, axis));
                box._half[a] = Math.Abs(size[a]) * length;
                box._center[a] = (lo[a] + hi[a]) * 0.5;
                if (length < 1e-12)
                    continue;
                box._axes[a] = [axis[0] / length, axis[1] / length, axis[2] / length];
                known |= 1 << a;
            }
            for (int a = 0; a < 3; a++)
                if ((known & (1 << a)) != 0 && (known & (1 << ((a + 1) % 3))) != 0 && Math.Abs(Dot(box._axes[a], box._axes[(a + 1) % 3])) > 1e-3)
                    straight = false;
            for (int a = 0; a < 3 && straight; a++)
                if ((known & (1 << a)) == 0)
                {
                    box._axes[a] = Cross(box._axes[(a + 1) % 3], box._axes[(a + 2) % 3]);
                    straight = Dot(box._axes[a], box._axes[a]) > 0.5;
                }
            if (straight)
                return box;
            for (int a = 0; a < 3; a++)
            {
                box._half[a] = (hi[a] - lo[a]) * 0.5;
                box._axes[a] = [a == 0 ? 1 : 0, a == 1 ? 1 : 0, a == 2 ? 1 : 0];
            }
            return box;
        }

        public static WorldBox From(WorldBounds bounds) =>
            From(bounds.Min, bounds.Max, [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);

        // Where a ray enters the box: the distance along the unit direction and the surface normal. A ray that starts
        // inside doesn't hit.
        public bool Raycast(Vector3 origin, Vector3 direction, out float distance, out Vector3 normal)
        {
            distance = 0.0f;
            normal = default;
            double[] toCenter = [_center[0] - origin.x, _center[1] - origin.y, _center[2] - origin.z];
            double[] d = [direction.x, direction.y, direction.z];
            double enter = double.NegativeInfinity;
            double exit = double.PositiveInfinity;
            int axis = -1;
            double sign = 0.0;
            for (int a = 0; a < 3; a++)
            {
                double e = Dot(_axes[a], toCenter);
                double f = Dot(_axes[a], d);
                double half = _half[a] + 1e-6;
                if (Math.Abs(f) < 1e-12)
                {
                    if (Math.Abs(e) > half)
                        return false;
                    continue;
                }
                double t1 = (e - half) / f;
                double t2 = (e + half) / f;
                if (t1 > t2)
                    (t1, t2) = (t2, t1);
                if (t1 > enter)
                {
                    enter = t1;
                    axis = a;
                    sign = f > 0.0 ? -1.0 : 1.0;
                }
                exit = Math.Min(exit, t2);
                if (enter > exit)
                    return false;
            }
            if (axis < 0 || enter < -1e-5)
                return false;
            distance = (float)Math.Max(enter, 0.0);
            normal = new Vector3((float)(_axes[axis][0] * sign), (float)(_axes[axis][1] * sign), (float)(_axes[axis][2] * sign));
            return true;
        }

        // Bit 0, 1, 2 of the index = the far end along the box's first, second, third axis.
        public Vector3[] Corners()
        {
            Vector3[] corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
            {
                double[] p = [_center[0], _center[1], _center[2]];
                for (int a = 0; a < 3; a++)
                    for (int c = 0; c < 3; c++)
                        p[c] += _axes[a][c] * ((i >> a & 1) != 0 ? _half[a] : -_half[a]);
                corners[i] = new Vector3((float)p[0], (float)p[1], (float)p[2]);
            }
            return corners;
        }

        // Boxes that only touch don't overlap.
        public bool Overlaps(WorldBox other)
        {
            double[] t = [other._center[0] - _center[0], other._center[1] - _center[1], other._center[2] - _center[2]];
            for (int a = 0; a < 3; a++)
                if (Separates(_axes[a], other, t) || Separates(other._axes[a], other, t))
                    return false;
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                {
                    double[] axis = Cross(_axes[a], other._axes[b]);
                    double length = Math.Sqrt(Dot(axis, axis));
                    if (length > 1e-6 && Separates([axis[0] / length, axis[1] / length, axis[2] / length], other, t))
                        return false;
                }
            return true;
        }

        private bool Separates(double[] axis, WorldBox other, double[] t)
        {
            double reach = 0.0;
            for (int i = 0; i < 3; i++)
                reach += _half[i] * Math.Abs(Dot(axis, _axes[i])) + other._half[i] * Math.Abs(Dot(axis, other._axes[i]));
            return Math.Abs(Dot(axis, t)) >= reach - Tolerance;
        }

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        private static double[] Cross(double[] a, double[] b) =>
            [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
    }
}
