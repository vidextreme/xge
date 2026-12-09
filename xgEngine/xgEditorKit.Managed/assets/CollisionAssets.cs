// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Collision data cooked from a model (import setting "collision"): a raw .xrc file of model-space triangles per
    // submesh, processed by "mesh.collision" into Library/Data/Models/<guid>.xdc. Each item holds a convex hull (points
    // and faces) and, in mesh mode, the welded triangle mesh. The first item (path "") combines every submesh.
    public static class CollisionAssets
    {
        public const string Kind = "collision";
        public const string RawExtension = ".xrc";
        public const string ProcessedExtension = ".xdc";
        public const int LayoutVersion = 1;
        public const int HeaderSize = 48;
        public const int DefaultMaxHullVertices = 64;
        public const uint ModeNone = 0;
        public const uint ModeConvex = 1;
        public const uint ModeMesh = 2;

        public static readonly uint RawKind = ChunkTag.Make("XRC ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDC ");
        public static readonly uint HeaderChunk = ChunkTag.Make("CLHD");
        public static readonly uint PositionsChunk = ChunkTag.Make("CPOS");
        public static readonly uint IndicesChunk = ChunkTag.Make("CIDX");
        public static readonly uint HullPointsChunk = ChunkTag.Make("HPTS");
        public static readonly uint HullTrianglesChunk = ChunkTag.Make("HTRI");
        public static readonly uint MeshVerticesChunk = ChunkTag.Make("MVTX");
        public static readonly uint MeshIndicesChunk = ChunkTag.Make("MIDX");

        public static readonly string[] Modes = { "none", "convex", "mesh" };

        public static uint ModeOf(string name) => name switch { "convex" => ModeConvex, "mesh" => ModeMesh, _ => ModeNone };

        public static void Register(AssetPipeline pipeline) => pipeline.Register(new CollisionProcessor());

        // What a cooked .xdc holds for its combined item (the first): hull vertices and faces, mesh triangles, and how many
        // submesh items follow it.
        public readonly record struct Summary(int HullPoints, int HullFaces, int MeshTriangles, int SubmeshItems)
        {
            public bool HasHull => HullPoints >= 4;
            public bool HasMesh => MeshTriangles > 0;
        }

        // Reads a cooked .xdc's summary; null when the file is missing or unreadable.
        public static Summary? ReadSummary(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                ChunkFile file = ChunkFile.Parse(File.ReadAllBytes(path));
                if (file.Items.Count == 0)
                    return null;
                byte[] header = file.Items[0].Chunks.First(c => c.Type == HeaderChunk).Data;
                if (header.Length < 24)
                    return null;
                return new Summary(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)), BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12)),
                    BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20)), file.Items.Count - 1);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // Every item of a cooked .xdc with its GUID, in file order (the first is the combined item); empty when the file is
        // missing or unreadable. The meta's collision items map GUIDs to mesh names.
        public static List<(string Guid, Summary Summary)> ReadItems(string path)
        {
            List<(string, Summary)> result = new();
            try
            {
                if (!File.Exists(path))
                    return result;
                ChunkFile file = ChunkFile.Parse(File.ReadAllBytes(path));
                foreach (ChunkItem item in file.Items)
                {
                    byte[] header = item.Chunks.First(c => c.Type == HeaderChunk).Data;
                    if (header.Length < 24)
                        continue;
                    result.Add((item.Guid, new Summary(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8)), BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12)),
                        BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20)), 0)));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                result.Clear();
            }
            return result;
        }

        public sealed class Cooked
        {
            public string Path = string.Empty;
            public uint Mode;
            public ConvexHull3D Hull = new();
            public float[] Vertices = Array.Empty<float>();
            public uint[] Indices = Array.Empty<uint>();
            public float[] Min = new float[3];
            public float[] Max = new float[3];
        }

        // The raw collision file: the combined item (path "") and one item per mesh that cooks collision (its parts merged,
        // model space, every node that places them), each with its own mode and hull limit, followed by one item per submesh
        // ("mesh/material") when the mesh has two or more, with the mesh's mode; null when nothing cooks. The
        // combined item uses the model's mode (convex when the model's is none but a mesh is on) and carries the geometry of
        // the meshes without an item, so it always covers what the model's mode covers.
        public static AssetDataFile? ToRawFile(IReadOnlyList<MeshAssets.RawPart> parts, IReadOnlyList<MeshAssets.RawNode> nodes, ModelImportSettings settings)
        {
            if (!settings.CooksCollision)
                return null;
            uint wholeMode = ModeOf(settings.Collision);
            List<AssetDataItem> items = new();
            float[][] world = MeshAssets.WorldMatrices(nodes);
            List<(float[] Positions, uint[] Indices)> uncovered = new();
            foreach (IGrouping<string, MeshAssets.RawPart> mesh in parts.GroupBy(MeshAssets.MeshNameOf))
            {
                List<(MeshAssets.RawPart Part, float[] Positions, uint[] Indices)> placed = mesh.Select(part =>
                {
                    (float[] p, uint[] i) = PlacePart(part, nodes, world);
                    return (part, p, i);
                }).ToList();
                (float[] positions, uint[] indices) = Combine(placed.Select(p => (p.Positions, p.Indices)));
                uint mode = ModeOf(settings.CollisionModeOf(mesh.Key));
                if (mode == ModeNone)
                {
                    if (wholeMode != ModeNone)
                        uncovered.Add((positions, indices));
                    continue;
                }
                byte[] header = RawHeader(mode, settings.MaxHullOf(mesh.Key));
                items.Add(new AssetDataItem(Kind, mesh.Key, new List<ChunkData>
                {
                    new(HeaderChunk, header),
                    new(PositionsChunk, Floats(positions)),
                    new(IndicesChunk, UInts(indices)),
                }));
                if (placed.Count < 2)
                    continue;
                foreach ((MeshAssets.RawPart part, float[] p, uint[] i) in placed)
                {
                    string material = part.MaterialName.Length > 0 ? part.MaterialName : $"material{part.MaterialIndex}";
                    items.Add(new AssetDataItem(Kind, $"{mesh.Key}/{material}", new List<ChunkData>
                    {
                        new(HeaderChunk, header),
                        new(PositionsChunk, Floats(p)),
                        new(IndicesChunk, UInts(i)),
                    }));
                }
            }
            List<ChunkData> whole = new() { new(HeaderChunk, RawHeader(wholeMode == ModeNone ? ModeConvex : wholeMode, settings.MaxHullVertices)) };
            if (uncovered.Count > 0)
            {
                (float[] positions, uint[] indices) = Combine(uncovered);
                whole.Add(new ChunkData(PositionsChunk, Floats(positions)));
                whole.Add(new ChunkData(IndicesChunk, UInts(indices)));
            }
            items.Insert(0, new AssetDataItem(Kind, string.Empty, whole));
            return new AssetDataFile(RawExtension, RawKind, items);
        }

        // A part's triangles in model space: once per node that places its mesh (geometry x world), else as stored.
        public static (float[] Positions, uint[] Indices) PlacePart(MeshAssets.RawPart part, IReadOnlyList<MeshAssets.RawNode> nodes, float[][] world)
        {
            List<float[]> placements = new();
            for (int n = 0; n < nodes.Count; n++)
                if (nodes[n].Mesh == part.MeshIndex)
                    placements.Add(MeshAssets.Multiply(nodes[n].Geometry, world[n]));
            if (placements.Count == 0)
                placements.Add(MeshAssets.Identity());
            int vertexCount = part.VertexCount;
            float[] positions = new float[vertexCount * 3 * placements.Count];
            uint[] indices = new uint[part.Indices.Length * placements.Count];
            for (int k = 0; k < placements.Count; k++)
            {
                float[] m = placements[k];
                for (int v = 0; v < vertexCount; v++)
                {
                    float x = part.Positions[v * 3], y = part.Positions[v * 3 + 1], z = part.Positions[v * 3 + 2];
                    int o = (k * vertexCount + v) * 3;
                    positions[o] = x * m[0] + y * m[4] + z * m[8] + m[12];
                    positions[o + 1] = x * m[1] + y * m[5] + z * m[9] + m[13];
                    positions[o + 2] = x * m[2] + y * m[6] + z * m[10] + m[14];
                }
                for (int i = 0; i < part.Indices.Length; i++)
                    indices[k * part.Indices.Length + i] = part.Indices[i] + (uint)(k * vertexCount);
            }
            return (positions, indices);
        }

        public static List<Cooked> Cook(AssetDataFile raw)
        {
            List<(string Path, uint Mode, int MaxHull, float[] Positions, uint[] Indices)> parts = new();
            foreach (AssetDataItem item in raw.Items)
            {
                byte[] header = item.Chunks.First(c => c.Type == HeaderChunk).Data;
                uint mode = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                int maxHull = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
                float[] positions = item.Chunks.FirstOrDefault(c => c.Type == PositionsChunk) is { } p ? ToFloats(p.Data) : Array.Empty<float>();
                uint[] indices = item.Chunks.FirstOrDefault(c => c.Type == IndicesChunk) is { } i ? ToUInts(i.Data) : Array.Empty<uint>();
                parts.Add((item.Path, mode, maxHull, positions, indices));
            }
            List<Cooked> cooked = new();
            foreach (var part in parts)
            {
                float[] positions = part.Positions;
                uint[] indices = part.Indices;
                if (part.Path.Length == 0)
                    (positions, indices) = Combine(parts.Where(p => p.Path.Length > 0 && !p.Path.Contains('/')).Select(p => (p.Positions, p.Indices)).Prepend((part.Positions, part.Indices)));
                cooked.Add(CookPart(part.Path, part.Mode, part.MaxHull, positions, indices));
            }
            return cooked;
        }

        public static Cooked CookPart(string path, uint mode, int maxHullVertices, float[] positions, uint[] indices)
        {
            Cooked result = new() { Path = path, Mode = mode };
            result.Hull = ConvexHull3D.Build(positions, Math.Clamp(maxHullVertices, 4, 255));
            if (mode == ModeMesh)
                (result.Vertices, result.Indices) = WeldMesh(positions, indices);
            (result.Min, result.Max) = ConvexHull3D.Bounds(positions);
            return result;
        }

        public static (float[] Positions, uint[] Indices) Combine(IEnumerable<(float[] Positions, uint[] Indices)> parts)
        {
            List<float> positions = new();
            List<uint> indices = new();
            foreach ((float[] p, uint[] i) in parts)
            {
                uint offset = (uint)(positions.Count / 3);
                positions.AddRange(p);
                foreach (uint index in i)
                    indices.Add(index + offset);
            }
            return (positions.ToArray(), indices.ToArray());
        }

        // Merges vertices at the same position and drops triangles that collapse or point outside the vertices.
        public static (float[] Vertices, uint[] Indices) WeldMesh(float[] positions, uint[] indices)
        {
            Dictionary<(float, float, float), uint> map = new();
            List<float> vertices = new();
            uint[] remap = new uint[positions.Length / 3];
            for (int v = 0; v < remap.Length; v++)
            {
                (float, float, float) key = (positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);
                if (!map.TryGetValue(key, out uint index))
                {
                    index = (uint)map.Count;
                    map[key] = index;
                    vertices.Add(key.Item1);
                    vertices.Add(key.Item2);
                    vertices.Add(key.Item3);
                }
                remap[v] = index;
            }
            List<uint> triangles = new();
            for (int t = 0; t + 2 < indices.Length; t += 3)
            {
                if (indices[t] >= remap.Length || indices[t + 1] >= remap.Length || indices[t + 2] >= remap.Length)
                    continue;
                uint a = remap[indices[t]], b = remap[indices[t + 1]], c = remap[indices[t + 2]];
                if (a == b || b == c || a == c)
                    continue;
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }
            return (vertices.ToArray(), triangles.ToArray());
        }

        public static byte[] Header(Cooked cooked)
        {
            byte[] header = new byte[HeaderSize];
            Span<byte> h = header;
            BinaryPrimitives.WriteInt32LittleEndian(h, LayoutVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(h[4..], cooked.Mode);
            BinaryPrimitives.WriteInt32LittleEndian(h[8..], cooked.Hull.IsValid ? cooked.Hull.PointCount : 0);
            BinaryPrimitives.WriteInt32LittleEndian(h[12..], cooked.Hull.IsValid ? cooked.Hull.TriangleCount : 0);
            BinaryPrimitives.WriteInt32LittleEndian(h[16..], cooked.Vertices.Length / 3);
            BinaryPrimitives.WriteInt32LittleEndian(h[20..], cooked.Indices.Length / 3);
            for (int c = 0; c < 3; c++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(h[(24 + c * 4)..], cooked.Min[c]);
                BinaryPrimitives.WriteSingleLittleEndian(h[(36 + c * 4)..], cooked.Max[c]);
            }
            return header;
        }

        private static byte[] RawHeader(uint mode, int maxHullVertices)
        {
            byte[] header = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(header, LayoutVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), mode);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), maxHullVertices);
            return header;
        }

        private sealed class CollisionProcessor : IAssetProcessor
        {
            public string Id => "mesh.collision";
            public int Version => 1;
            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<Cooked> cooked = Cook(raw);
                List<AssetDataItem> items = new();
                for (int i = 0; i < cooked.Count; i++)
                {
                    Cooked part = cooked[i];
                    List<ChunkData> chunks = new() { new(HeaderChunk, Header(part)) };
                    if (part.Hull.IsValid)
                    {
                        chunks.Add(new ChunkData(HullPointsChunk, Floats(part.Hull.Points)));
                        chunks.Add(new ChunkData(HullTrianglesChunk, UInts(part.Hull.Triangles)));
                    }
                    if (part.Mode == ModeMesh && part.Indices.Length > 0)
                    {
                        chunks.Add(new ChunkData(MeshVerticesChunk, Floats(part.Vertices)));
                        chunks.Add(new ChunkData(MeshIndicesChunk, UInts(part.Indices)));
                    }
                    items.Add(new AssetDataItem(raw.Items[i].Kind, raw.Items[i].Path, chunks));
                }
                List<string> tags = new();
                if (cooked.Any(c => c.Hull.IsValid))
                    tags.Add("@collision:convex");
                if (cooked.Any(c => c.Mode == ModeMesh && c.Indices.Length > 0))
                    tags.Add("@collision:mesh");
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }

        public static byte[] Floats(float[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        public static byte[] UInts(uint[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        public static float[] ToFloats(byte[] bytes)
        {
            float[] values = new float[bytes.Length / 4];
            for (int i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4));
            return values;
        }

        public static uint[] ToUInts(byte[] bytes)
        {
            uint[] values = new uint[bytes.Length / 4];
            for (int i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4));
            return values;
        }
    }
}
