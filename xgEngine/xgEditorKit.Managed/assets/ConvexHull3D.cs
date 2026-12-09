// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System;
using System.Collections.Generic;

namespace xg.editor
{
    // A 3D convex hull (incremental QuickHull) of a point cloud, for convex collision shapes. Points are xyz triples.
    // Each step adds the point farthest outside the hull, so stopping at MaxVertices keeps the points that matter most.
    public sealed class ConvexHull3D
    {
        public float[] Points = Array.Empty<float>();
        public uint[] Triangles = Array.Empty<uint>();
        public string? Problem;

        public int PointCount => Points.Length / 3;
        public int TriangleCount => Triangles.Length / 3;
        public bool IsValid => Problem is null && Triangles.Length >= 12;

        private sealed class Face
        {
            public int A, B, C;
            public double NX, NY, NZ, D;
            public bool Alive = true;
            public List<int> Outside = new();
            public int Farthest = -1;
            public double FarthestDistance;
        }

        public static ConvexHull3D Build(ReadOnlySpan<float> points, int maxVertices = 64)
        {
            ConvexHull3D result = new();
            List<double> p = Weld(points);
            int count = p.Count / 3;
            if (count < 4)
            {
                result.Problem = $"{count} distinct point(s); a convex hull needs at least 4";
                return result;
            }
            double extent = 0.0;
            for (int i = 0; i < p.Count; i++)
                extent = Math.Max(extent, Math.Abs(p[i]));
            double eps = Math.Max(extent, 1e-6) * 1e-6 * 3.0;

            int i0 = 0, i1 = 0;
            double best = -1.0;
            int[] extremes = new int[6];
            for (int axis = 0; axis < 3; axis++)
            {
                int lo = 0, hi = 0;
                for (int i = 1; i < count; i++)
                {
                    if (p[i * 3 + axis] < p[lo * 3 + axis])
                        lo = i;
                    if (p[i * 3 + axis] > p[hi * 3 + axis])
                        hi = i;
                }
                extremes[axis * 2] = lo;
                extremes[axis * 2 + 1] = hi;
            }
            foreach (int a in extremes)
                foreach (int b in extremes)
                {
                    double d = DistanceSquared(p, a, b);
                    if (d > best)
                    {
                        best = d;
                        i0 = a;
                        i1 = b;
                    }
                }
            int i2 = -1;
            best = eps * eps;
            for (int i = 0; i < count; i++)
            {
                double d = LineDistanceSquared(p, i0, i1, i);
                if (d > best)
                {
                    best = d;
                    i2 = i;
                }
            }
            if (i2 < 0)
            {
                result.Problem = "the points lie on a line";
                return result;
            }
            Face basePlane = MakeFace(p, i0, i1, i2);
            int i3 = -1;
            best = eps;
            for (int i = 0; i < count; i++)
            {
                double d = Math.Abs(Distance(basePlane, p, i));
                if (d > best)
                {
                    best = d;
                    i3 = i;
                }
            }
            if (i3 < 0)
            {
                result.Problem = "the points are flat";
                return result;
            }

            List<Face> faces = new();
            if (Distance(basePlane, p, i3) > 0.0)
                (i1, i2) = (i2, i1);
            faces.Add(MakeFace(p, i0, i1, i2));
            faces.Add(MakeFace(p, i0, i3, i1));
            faces.Add(MakeFace(p, i1, i3, i2));
            faces.Add(MakeFace(p, i2, i3, i0));
            List<int> all = new(count);
            for (int i = 0; i < count; i++)
                if (i != i0 && i != i1 && i != i2 && i != i3)
                    all.Add(i);
            Assign(p, all, faces, eps);

            int limit = Math.Max(maxVertices, 4);
            int vertices = 4;
            while (vertices < limit)
            {
                Face? source = null;
                foreach (Face face in faces)
                    if (face.Alive && face.Farthest >= 0 && (source is null || face.FarthestDistance > source.FarthestDistance))
                        source = face;
                if (source is null)
                    break;
                int eye = source.Farthest;
                List<Face> visible = new();
                foreach (Face face in faces)
                    if (face.Alive && Distance(face, p, eye) > eps)
                        visible.Add(face);
                HashSet<(int, int)> edges = new();
                foreach (Face face in visible)
                {
                    edges.Add((face.A, face.B));
                    edges.Add((face.B, face.C));
                    edges.Add((face.C, face.A));
                }
                List<int> orphans = new();
                foreach (Face face in visible)
                {
                    face.Alive = false;
                    foreach (int o in face.Outside)
                        if (o != eye)
                            orphans.Add(o);
                    face.Outside.Clear();
                }
                List<Face> created = new();
                foreach ((int a, int b) in edges)
                    if (!edges.Contains((b, a)))
                        created.Add(MakeFace(p, a, b, eye));
                faces.AddRange(created);
                Assign(p, orphans, created, eps);
                faces.RemoveAll(f => !f.Alive);
                HashSet<int> used = new();
                foreach (Face face in faces)
                {
                    used.Add(face.A);
                    used.Add(face.B);
                    used.Add(face.C);
                }
                vertices = used.Count;
            }

            Dictionary<int, uint> remap = new();
            List<float> outPoints = new();
            List<uint> outTriangles = new();
            foreach (Face face in faces)
                foreach (int v in new[] { face.A, face.B, face.C })
                {
                    if (!remap.TryGetValue(v, out uint index))
                    {
                        index = (uint)remap.Count;
                        remap[v] = index;
                        outPoints.Add((float)p[v * 3]);
                        outPoints.Add((float)p[v * 3 + 1]);
                        outPoints.Add((float)p[v * 3 + 2]);
                    }
                    outTriangles.Add(index);
                }
            result.Points = outPoints.ToArray();
            result.Triangles = outTriangles.ToArray();
            return result;
        }

        // Bounds of xyz points: min then max, or zeros when empty.
        public static (float[] Min, float[] Max) Bounds(ReadOnlySpan<float> points)
        {
            float[] min = new float[3], max = new float[3];
            for (int i = 0; i + 2 < points.Length; i += 3)
                for (int c = 0; c < 3; c++)
                {
                    float v = points[i + c];
                    if (i == 0 || v < min[c])
                        min[c] = v;
                    if (i == 0 || v > max[c])
                        max[c] = v;
                }
            return (min, max);
        }

        private static List<double> Weld(ReadOnlySpan<float> points)
        {
            HashSet<(float, float, float)> seen = new();
            List<double> result = new();
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                (float, float, float) key = (points[i], points[i + 1], points[i + 2]);
                if (float.IsFinite(key.Item1) && float.IsFinite(key.Item2) && float.IsFinite(key.Item3) && seen.Add(key))
                {
                    result.Add(key.Item1);
                    result.Add(key.Item2);
                    result.Add(key.Item3);
                }
            }
            return result;
        }

        private static void Assign(List<double> p, List<int> points, List<Face> faces, double eps)
        {
            foreach (int i in points)
            {
                Face? best = null;
                double bestDistance = eps;
                foreach (Face face in faces)
                {
                    if (!face.Alive)
                        continue;
                    double d = Distance(face, p, i);
                    if (d > bestDistance)
                    {
                        bestDistance = d;
                        best = face;
                    }
                }
                if (best is null)
                    continue;
                best.Outside.Add(i);
                if (bestDistance > best.FarthestDistance)
                {
                    best.FarthestDistance = bestDistance;
                    best.Farthest = i;
                }
            }
        }

        private static Face MakeFace(List<double> p, int a, int b, int c)
        {
            double ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
            double vx = p[c * 3] - p[a * 3], vy = p[c * 3 + 1] - p[a * 3 + 1], vz = p[c * 3 + 2] - p[a * 3 + 2];
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (length > 0.0)
            {
                nx /= length;
                ny /= length;
                nz /= length;
            }
            return new Face { A = a, B = b, C = c, NX = nx, NY = ny, NZ = nz, D = -(nx * p[a * 3] + ny * p[a * 3 + 1] + nz * p[a * 3 + 2]) };
        }

        private static double Distance(Face face, List<double> p, int i) => face.NX * p[i * 3] + face.NY * p[i * 3 + 1] + face.NZ * p[i * 3 + 2] + face.D;

        private static double DistanceSquared(List<double> p, int a, int b)
        {
            double x = p[a * 3] - p[b * 3], y = p[a * 3 + 1] - p[b * 3 + 1], z = p[a * 3 + 2] - p[b * 3 + 2];
            return x * x + y * y + z * z;
        }

        private static double LineDistanceSquared(List<double> p, int a, int b, int i)
        {
            double ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
            double vx = p[i * 3] - p[a * 3], vy = p[i * 3 + 1] - p[a * 3 + 1], vz = p[i * 3 + 2] - p[a * 3 + 2];
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            double length = ux * ux + uy * uy + uz * uz;
            return length > 0.0 ? (cx * cx + cy * cy + cz * cz) / length : 0.0;
        }
    }
}
