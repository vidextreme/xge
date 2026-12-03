// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;

namespace xg.editor
{
    // One meshlet: a run of the meshlet vertex list (indices into the mesh's vertices) and of the meshlet triangle list
    // (three local vertex indices per triangle), with a bounding sphere and a normal cone: every triangle's normal n has
    // dot(n, ConeAxis) >= ConeCutoff (a cutoff of 0 or less means the cone can't reject the meshlet).
    public readonly record struct Meshlet(uint VertexOffset, uint VertexCount, uint TriangleOffset, uint TriangleCount,
        float CenterX, float CenterY, float CenterZ, float Radius, float ConeX, float ConeY, float ConeZ, float ConeCutoff);

    // The meshlets of one submesh, in triangle order.
    public sealed class MeshletSet
    {
        public List<Meshlet> Meshlets { get; } = new();
        public List<uint> Vertices { get; } = new();
        public List<byte> Triangles { get; } = new();
    }

    // Splits indexed triangles into meshlets of at most MaxVertices vertices and MaxTriangles triangles. Each meshlet
    // starts at the first triangle not taken yet and grows through shared vertices, taking the neighbour that adds the
    // fewest new vertices (then the one nearest the seed) among those facing within ConeLimit of the meshlet's average
    // normal, so meshlets are compact patches with tight normal cones. Pure;
    // the importer stores the result in the model data (MLET, MLVX, MLTR chunks) for later GPU culling.
    public static class MeshletBuilder
    {
        public const int MaxVertices = 64;
        public const int MaxTriangles = 124;
        public const int RecordSize = 48;
        // The least cosine between a new triangle's normal and the meshlet's average normal.
        public const float ConeLimit = 0.5f;

        public static MeshletSet Build(float[] positions, uint[] indices)
        {
            MeshletSet set = new();
            int vertexCount = positions.Length / 3;
            int triangleCount = indices.Length / 3;
            if (vertexCount == 0 || triangleCount == 0)
                return set;
            uint[] corners = new uint[triangleCount * 3];
            for (int i = 0; i < corners.Length; i++)
                corners[i] = Math.Min(indices[i], (uint)(vertexCount - 1));

            int[] adjacencyStart = new int[vertexCount + 1];
            foreach (uint v in corners)
                adjacencyStart[v + 1]++;
            for (int v = 0; v < vertexCount; v++)
                adjacencyStart[v + 1] += adjacencyStart[v];
            int[] adjacency = new int[corners.Length];
            int[] fill = (int[])adjacencyStart.Clone();
            for (int i = 0; i < corners.Length; i++)
                adjacency[fill[corners[i]]++] = i / 3;

            float[] centroids = new float[triangleCount * 3];
            float[] normals = new float[triangleCount * 3];
            for (int t = 0; t < triangleCount; t++)
            {
                for (int c = 0; c < 3; c++)
                    centroids[t * 3 + c] = (positions[corners[t * 3] * 3 + c] + positions[corners[t * 3 + 1] * 3 + c] + positions[corners[t * 3 + 2] * 3 + c]) / 3.0f;
                if (TriangleNormal(positions, corners[t * 3], corners[t * 3 + 1], corners[t * 3 + 2]) is { } n)
                    (normals[t * 3], normals[t * 3 + 1], normals[t * 3 + 2]) = n;
            }

            bool[] taken = new bool[triangleCount];
            int[] local = new int[vertexCount];
            Array.Fill(local, -1);
            List<uint> current = new();
            List<byte> triangles = new();
            int seed = 0;
            while (true)
            {
                while (seed < triangleCount && taken[seed])
                    seed++;
                if (seed == triangleCount)
                    break;
                int next = seed;
                float sx = 0.0f, sy = 0.0f, sz = 0.0f;
                while (next >= 0)
                {
                    Take(next, corners, taken, local, current, triangles);
                    sx += normals[next * 3];
                    sy += normals[next * 3 + 1];
                    sz += normals[next * 3 + 2];
                    next = -1;
                    if (triangles.Count / 3 >= MaxTriangles)
                        break;
                    float sumLength = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
                    int bestNew = int.MaxValue;
                    float bestDistance = float.MaxValue;
                    foreach (uint v in current)
                        for (int a = adjacencyStart[v]; a < adjacencyStart[v + 1]; a++)
                        {
                            int candidate = adjacency[a];
                            if (taken[candidate])
                                continue;
                            int added = NewVertices(candidate, corners, local);
                            if (current.Count + added > MaxVertices || added > bestNew)
                                continue;
                            float facing = normals[candidate * 3] * sx + normals[candidate * 3 + 1] * sy + normals[candidate * 3 + 2] * sz;
                            bool degenerate = normals[candidate * 3] == 0.0f && normals[candidate * 3 + 1] == 0.0f && normals[candidate * 3 + 2] == 0.0f;
                            if (sumLength > 1e-6f && !degenerate && facing < ConeLimit * sumLength)
                                continue;
                            float dx = centroids[candidate * 3] - centroids[seed * 3];
                            float dy = centroids[candidate * 3 + 1] - centroids[seed * 3 + 1];
                            float dz = centroids[candidate * 3 + 2] - centroids[seed * 3 + 2];
                            float distance = dx * dx + dy * dy + dz * dz;
                            if (added < bestNew || distance < bestDistance)
                            {
                                bestNew = added;
                                bestDistance = distance;
                                next = candidate;
                            }
                        }
                }
                Flush(set, positions, current, triangles, local);
            }
            return set;
        }

        // The unit normal of a triangle, or null when it is degenerate (its corners' angle has a sine under 1e-6).
        private static (float X, float Y, float Z)? TriangleNormal(float[] positions, uint a, uint b, uint c)
        {
            float ux = positions[b * 3] - positions[a * 3], uy = positions[b * 3 + 1] - positions[a * 3 + 1], uz = positions[b * 3 + 2] - positions[a * 3 + 2];
            float vx = positions[c * 3] - positions[a * 3], vy = positions[c * 3 + 1] - positions[a * 3 + 1], vz = positions[c * 3 + 2] - positions[a * 3 + 2];
            float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            float length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            float edges = MathF.Sqrt((ux * ux + uy * uy + uz * uz) * (vx * vx + vy * vy + vz * vz));
            if (length <= 1e-6f * edges || length <= 1e-20f)
                return null;
            return (nx / length, ny / length, nz / length);
        }

        private static int NewVertices(int triangle, uint[] corners, int[] local)
        {
            uint a = corners[triangle * 3], b = corners[triangle * 3 + 1], c = corners[triangle * 3 + 2];
            int added = local[a] < 0 ? 1 : 0;
            added += local[b] < 0 && b != a ? 1 : 0;
            added += local[c] < 0 && c != a && c != b ? 1 : 0;
            return added;
        }

        private static void Take(int triangle, uint[] corners, bool[] taken, int[] local, List<uint> current, List<byte> triangles)
        {
            taken[triangle] = true;
            for (int k = 0; k < 3; k++)
            {
                uint index = corners[triangle * 3 + k];
                if (local[index] < 0)
                {
                    local[index] = current.Count;
                    current.Add(index);
                }
                triangles.Add((byte)local[index]);
            }
        }

        // Packs the records (48 bytes each), the vertex list (uint32) and the triangle list (uint8, padded to 4 bytes).
        public static (byte[] Records, byte[] Vertices, byte[] Triangles) Pack(MeshletSet set)
        {
            byte[] records = new byte[set.Meshlets.Count * RecordSize];
            for (int i = 0; i < set.Meshlets.Count; i++)
            {
                Meshlet m = set.Meshlets[i];
                Span<byte> r = records.AsSpan(i * RecordSize, RecordSize);
                BinaryPrimitives.WriteUInt32LittleEndian(r, m.VertexOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(r[4..], m.VertexCount);
                BinaryPrimitives.WriteUInt32LittleEndian(r[8..], m.TriangleOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(r[12..], m.TriangleCount);
                float[] floats = { m.CenterX, m.CenterY, m.CenterZ, m.Radius, m.ConeX, m.ConeY, m.ConeZ, m.ConeCutoff };
                for (int k = 0; k < floats.Length; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(r[(16 + k * 4)..], floats[k]);
            }
            byte[] vertices = new byte[set.Vertices.Count * 4];
            for (int i = 0; i < set.Vertices.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(vertices.AsSpan(i * 4), set.Vertices[i]);
            byte[] triangles = new byte[(set.Triangles.Count + 3) & ~3];
            set.Triangles.CopyTo(triangles);
            return (records, vertices, triangles);
        }

        private static void Flush(MeshletSet set, float[] positions, List<uint> vertices, List<byte> triangles, int[] local)
        {
            if (triangles.Count == 0)
                return;
            float[] min = { float.MaxValue, float.MaxValue, float.MaxValue };
            float[] max = { float.MinValue, float.MinValue, float.MinValue };
            foreach (uint v in vertices)
                for (int c = 0; c < 3; c++)
                {
                    min[c] = MathF.Min(min[c], positions[v * 3 + c]);
                    max[c] = MathF.Max(max[c], positions[v * 3 + c]);
                }
            float cx = (min[0] + max[0]) * 0.5f, cy = (min[1] + max[1]) * 0.5f, cz = (min[2] + max[2]) * 0.5f;
            float radius = 0.0f;
            foreach (uint v in vertices)
            {
                float dx = positions[v * 3] - cx, dy = positions[v * 3 + 1] - cy, dz = positions[v * 3 + 2] - cz;
                radius = MathF.Max(radius, MathF.Sqrt(dx * dx + dy * dy + dz * dz));
            }

            List<(float X, float Y, float Z)> normals = new();
            float ax = 0.0f, ay = 0.0f, az = 0.0f;
            for (int t = 0; t + 2 < triangles.Count; t += 3)
            {
                if (TriangleNormal(positions, vertices[triangles[t]], vertices[triangles[t + 1]], vertices[triangles[t + 2]]) is not { } n)
                    continue;
                normals.Add(n);
                ax += n.X;
                ay += n.Y;
                az += n.Z;
            }
            float axisLength = MathF.Sqrt(ax * ax + ay * ay + az * az);
            float cutoff = -1.0f;
            if (axisLength > 1e-6f && normals.Count > 0)
            {
                ax /= axisLength;
                ay /= axisLength;
                az /= axisLength;
                cutoff = 1.0f;
                foreach (var n in normals)
                    cutoff = MathF.Min(cutoff, n.X * ax + n.Y * ay + n.Z * az);
            }
            else
            {
                ax = ay = az = 0.0f;
            }

            set.Meshlets.Add(new Meshlet((uint)set.Vertices.Count, (uint)vertices.Count, (uint)(set.Triangles.Count / 3), (uint)(triangles.Count / 3),
                cx, cy, cz, radius, ax, ay, az, cutoff));
            set.Vertices.AddRange(vertices);
            set.Triangles.AddRange(triangles);
            foreach (uint v in vertices)
                local[v] = -1;
            vertices.Clear();
            triangles.Clear();
        }
    }
}
