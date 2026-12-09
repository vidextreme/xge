// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Meshes: an FBX source becomes <guid>.xrv (submeshes, one channel per chunk) and <guid>.xrh (the node hierarchy),
    // both kept in Library so reprocessing never reads the FBX again, then <guid>.xdv and <guid>.xdh.
    //   .xrv item "submesh", path "<mesh>/<material>" (an unnamed mesh takes its first node's name): MSHD (mesh index, material index, vertex and index counts,
    //        channel flags, bounds), PVEC float3, NVEC float3, TVEC float4, UVC0 float2, CVEC RGBA8, IVEC uint32
    //   .xrh item "hierarchy": NODE (count, version, then per node parent, mesh, name offset and length, local and
    //        geometry 4x4) and NAME (UTF-8 names)
    //   .xdv item "submesh": VHDR (vertex and index counts, stride, layout version, mesh index, material index, channel
    //        flags, bounds), VTXS (position, normal, tangent, uv0, color interleaved, Stride bytes), IX16 or IX32, and the
    //        meshlets (MeshletBuilder): MLET (48-byte records), MLVX (uint32 vertex indices), MLTR (uint8 local triangles)
    //   .xdh item "hierarchy": NODE with each node's world matrix appended, and NAME
    // Matrices are row-major for row vectors (v * M); parts and nodes link by mesh index.
    public static class MeshAssets
    {
        public const string SubmeshKind = "submesh";
        public const string HierarchyKind = "hierarchy";
        public const string RawMeshExtension = ".xrv";
        public const string RawHierarchyExtension = ".xrh";
        public const string ProcessedExtension = ".xdv";
        public const string HierarchyExtension = ".xdh";
        public const int Stride = 52;
        public const int LayoutVersion = 1;
        public const int RawNodeSize = 144;
        public const int ProcessedNodeSize = 208;
        public const uint ChannelNormals = 1;
        public const uint ChannelTangents = 2;
        public const uint ChannelUV0 = 4;
        public const uint ChannelColors = 8;
        public const string ImportTagPrefix = "@mesh:";

        public static readonly uint RawMeshKind = ChunkTag.Make("XRV ");
        public static readonly uint RawHierarchyKind = ChunkTag.Make("XRH ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDV ");
        public static readonly uint HierarchyFileKind = ChunkTag.Make("XDH ");
        public static readonly uint MeshHeaderChunk = ChunkTag.Make("MSHD");
        public static readonly uint PositionsChunk = ChunkTag.Make("PVEC");
        public static readonly uint NormalsChunk = ChunkTag.Make("NVEC");
        public static readonly uint TangentsChunk = ChunkTag.Make("TVEC");
        public static readonly uint UVChunk = ChunkTag.Make("UVC0");
        public static readonly uint ColorsChunk = ChunkTag.Make("CVEC");
        public static readonly uint IndicesChunk = ChunkTag.Make("IVEC");
        public static readonly uint NodesChunk = ChunkTag.Make("NODE");
        public static readonly uint NamesChunk = ChunkTag.Make("NAME");
        public static readonly uint VertexHeaderChunk = ChunkTag.Make("VHDR");
        public static readonly uint VerticesChunk = ChunkTag.Make("VTXS");
        public static readonly uint Indices16Chunk = ChunkTag.Make("IX16");
        public static readonly uint Indices32Chunk = ChunkTag.Make("IX32");
        public static readonly uint MeshletsChunk = ChunkTag.Make("MLET");
        public static readonly uint MeshletVerticesChunk = ChunkTag.Make("MLVX");
        public static readonly uint MeshletTrianglesChunk = ChunkTag.Make("MLTR");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new FbxImporter());
            pipeline.Register(new MeshProcessor());
            pipeline.Register(new HierarchyProcessor());
            CollisionAssets.Register(pipeline);
        }

        // ------------------------------------------------------------
        // Raw data (in memory)
        // ------------------------------------------------------------
        public sealed class RawPart
        {
            public string MeshName = string.Empty;
            public string MaterialName = string.Empty;
            public int MeshIndex;
            public int MaterialIndex;
            public uint Channels;
            public float[] Positions = Array.Empty<float>();
            public float[]? Normals;
            public float[]? Tangents;
            public float[]? UV0;
            public byte[]? Colors;
            public uint[] Indices = Array.Empty<uint>();
            public int VertexCount => Positions.Length / 3;
        }

        public sealed class RawNode
        {
            public string Name = string.Empty;
            public int Parent = -1;
            public int Mesh = -1;
            public float[] Local = Identity();
            public float[] Geometry = Identity();
        }

        // Builds the raw files from parts and nodes (the FBX importer's output, also used by tests).
        public static List<AssetDataFile> ToRawFiles(IReadOnlyList<RawPart> parts, IReadOnlyList<RawNode> nodes)
        {
            List<AssetDataItem> items = new();
            foreach (RawPart part in parts)
            {
                string mesh = part.MeshName.Length > 0 ? part.MeshName : $"mesh{part.MeshIndex}";
                string material = part.MaterialName.Length > 0 ? part.MaterialName : $"material{part.MaterialIndex}";
                List<ChunkData> chunks = new()
                {
                    new(MeshHeaderChunk, MeshHeader(part)),
                    new(PositionsChunk, Floats(part.Positions)),
                };
                if (part.Normals is not null)
                    chunks.Add(new ChunkData(NormalsChunk, Floats(part.Normals)));
                if (part.Tangents is not null)
                    chunks.Add(new ChunkData(TangentsChunk, Floats(part.Tangents)));
                if (part.UV0 is not null)
                    chunks.Add(new ChunkData(UVChunk, Floats(part.UV0)));
                if (part.Colors is not null)
                    chunks.Add(new ChunkData(ColorsChunk, part.Colors));
                chunks.Add(new ChunkData(IndicesChunk, UInts(part.Indices)));
                items.Add(new AssetDataItem(SubmeshKind, $"{mesh}/{material}", chunks));
            }
            (byte[] nodeData, byte[] names) = NodeTable(nodes, null);
            AssetDataItem hierarchy = new(HierarchyKind, string.Empty, new List<ChunkData> { new(NodesChunk, nodeData), new(NamesChunk, names) });
            return new List<AssetDataFile>
            {
                new(RawMeshExtension, RawMeshKind, items),
                new(RawHierarchyExtension, RawHierarchyKind, new List<AssetDataItem> { hierarchy }),
            };
        }

        public static RawPart ReadRawPart(AssetDataItem item)
        {
            byte[] header = Find(item, MeshHeaderChunk).Data;
            RawPart part = new()
            {
                MeshIndex = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0)),
                MaterialIndex = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)),
                Channels = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)),
                Positions = ToFloats(Find(item, PositionsChunk).Data),
                Normals = TryFind(item, NormalsChunk) is { } normals ? ToFloats(normals.Data) : null,
                Tangents = TryFind(item, TangentsChunk) is { } tangents ? ToFloats(tangents.Data) : null,
                UV0 = TryFind(item, UVChunk) is { } uv ? ToFloats(uv.Data) : null,
                Colors = TryFind(item, ColorsChunk)?.Data,
                Indices = ToUInts(Find(item, IndicesChunk).Data),
            };
            int slash = item.Path.IndexOf('/');
            part.MeshName = slash < 0 ? item.Path : item.Path[..slash];
            part.MaterialName = slash < 0 ? string.Empty : item.Path[(slash + 1)..];
            return part;
        }

        public static List<RawNode> ReadNodes(AssetDataItem item)
        {
            byte[] data = Find(item, NodesChunk).Data;
            byte[] names = Find(item, NamesChunk).Data;
            int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0));
            int size = data.Length > 8 ? (data.Length - 8) / Math.Max(count, 1) : RawNodeSize;
            List<RawNode> nodes = new(count);
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> node = data.AsSpan(8 + i * size, size);
                int nameOffset = BinaryPrimitives.ReadInt32LittleEndian(node[8..]);
                int nameLength = BinaryPrimitives.ReadInt32LittleEndian(node[12..]);
                nodes.Add(new RawNode
                {
                    Parent = BinaryPrimitives.ReadInt32LittleEndian(node),
                    Mesh = BinaryPrimitives.ReadInt32LittleEndian(node[4..]),
                    Name = Encoding.UTF8.GetString(names, nameOffset, nameLength),
                    Local = ToFloats(node.Slice(16, 64).ToArray()),
                    Geometry = ToFloats(node.Slice(80, 64).ToArray()),
                });
            }
            return nodes;
        }

        // Each node's world matrix: local times the parent's world (parents come first; a bad parent counts as root).
        public static float[][] WorldMatrices(IReadOnlyList<RawNode> nodes)
        {
            float[][] world = new float[nodes.Count][];
            for (int i = 0; i < nodes.Count; i++)
            {
                int parent = nodes[i].Parent;
                world[i] = parent >= 0 && parent < i ? Multiply(nodes[i].Local, world[parent]) : (float[])nodes[i].Local.Clone();
            }
            return world;
        }

        public static float[] Multiply(float[] a, float[] b)
        {
            float[] result = new float[16];
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                {
                    float sum = 0.0f;
                    for (int k = 0; k < 4; k++)
                        sum += a[row * 4 + k] * b[k * 4 + column];
                    result[row * 4 + column] = sum;
                }
            return result;
        }

        public static float[] Identity() => new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        public static IEnumerable<string> ImportTags(IReadOnlyList<RawPart> parts)
        {
            if (parts.Any(p => (p.Channels & ChannelNormals) != 0))
                yield return ImportTagPrefix + "normals";
            if (parts.Any(p => (p.Channels & ChannelUV0) != 0))
                yield return ImportTagPrefix + "uv";
            if (parts.Any(p => (p.Channels & ChannelColors) != 0))
                yield return ImportTagPrefix + "colors";
        }

        // ------------------------------------------------------------
        // Processing
        // ------------------------------------------------------------
        public static byte[] Interleave(RawPart part)
        {
            int count = part.VertexCount;
            byte[] data = new byte[count * Stride];
            Span<byte> span = data;
            for (int i = 0; i < count; i++)
            {
                Span<byte> v = span.Slice(i * Stride, Stride);
                for (int k = 0; k < 3; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(v[(k * 4)..], part.Positions[i * 3 + k]);
                for (int k = 0; k < 3; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(v[(12 + k * 4)..], part.Normals is null ? (k == 1 ? 1.0f : 0.0f) : part.Normals[i * 3 + k]);
                for (int k = 0; k < 4; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(v[(24 + k * 4)..], part.Tangents is null ? (k == 0 || k == 3 ? 1.0f : 0.0f) : part.Tangents[i * 4 + k]);
                for (int k = 0; k < 2; k++)
                    BinaryPrimitives.WriteSingleLittleEndian(v[(40 + k * 4)..], part.UV0 is null ? 0.0f : part.UV0[i * 2 + k]);
                for (int k = 0; k < 4; k++)
                    v[48 + k] = part.Colors is null ? (byte)255 : part.Colors[i * 4 + k];
            }
            return data;
        }

        public static ChunkData IndexChunk(uint[] indices)
        {
            if (indices.All(i => i <= ushort.MaxValue))
            {
                byte[] small = new byte[indices.Length * 2];
                for (int i = 0; i < indices.Length; i++)
                    BinaryPrimitives.WriteUInt16LittleEndian(small.AsSpan(i * 2), (ushort)indices[i]);
                return new ChunkData(Indices16Chunk, small);
            }
            return new ChunkData(Indices32Chunk, UInts(indices));
        }

        private static byte[] MeshHeader(RawPart part)
        {
            byte[] header = new byte[44];
            Span<byte> h = header;
            BinaryPrimitives.WriteInt32LittleEndian(h, part.MeshIndex);
            BinaryPrimitives.WriteInt32LittleEndian(h[4..], part.MaterialIndex);
            BinaryPrimitives.WriteInt32LittleEndian(h[8..], part.VertexCount);
            BinaryPrimitives.WriteInt32LittleEndian(h[12..], part.Indices.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(h[16..], part.Channels);
            WriteBounds(h[20..], part.Positions);
            return header;
        }

        private static byte[] VertexHeader(RawPart part)
        {
            byte[] header = new byte[52];
            Span<byte> h = header;
            BinaryPrimitives.WriteInt32LittleEndian(h, part.VertexCount);
            BinaryPrimitives.WriteInt32LittleEndian(h[4..], part.Indices.Length);
            BinaryPrimitives.WriteInt32LittleEndian(h[8..], Stride);
            BinaryPrimitives.WriteInt32LittleEndian(h[12..], LayoutVersion);
            BinaryPrimitives.WriteInt32LittleEndian(h[16..], part.MeshIndex);
            BinaryPrimitives.WriteInt32LittleEndian(h[20..], part.MaterialIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(h[24..], part.Channels);
            WriteBounds(h[28..], part.Positions);
            return header;
        }

        private static void WriteBounds(Span<byte> target, float[] positions)
        {
            float[] min = { 0, 0, 0 };
            float[] max = { 0, 0, 0 };
            for (int i = 0; i < positions.Length; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    float value = positions[i + k];
                    if (i == 0 || value < min[k])
                        min[k] = value;
                    if (i == 0 || value > max[k])
                        max[k] = value;
                }
            for (int k = 0; k < 3; k++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(target[(k * 4)..], min[k]);
                BinaryPrimitives.WriteSingleLittleEndian(target[(12 + k * 4)..], max[k]);
            }
        }

        private static (byte[] Nodes, byte[] Names) NodeTable(IReadOnlyList<RawNode> nodes, float[][]? world)
        {
            int size = world is null ? RawNodeSize : ProcessedNodeSize;
            byte[] data = new byte[8 + nodes.Count * size];
            BinaryPrimitives.WriteInt32LittleEndian(data, nodes.Count);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), LayoutVersion);
            using MemoryStream names = new();
            for (int i = 0; i < nodes.Count; i++)
            {
                Span<byte> n = data.AsSpan(8 + i * size, size);
                byte[] name = Encoding.UTF8.GetBytes(nodes[i].Name);
                BinaryPrimitives.WriteInt32LittleEndian(n, nodes[i].Parent);
                BinaryPrimitives.WriteInt32LittleEndian(n[4..], nodes[i].Mesh);
                BinaryPrimitives.WriteInt32LittleEndian(n[8..], (int)names.Length);
                BinaryPrimitives.WriteInt32LittleEndian(n[12..], name.Length);
                names.Write(name);
                Floats(nodes[i].Local).CopyTo(n[16..]);
                Floats(nodes[i].Geometry).CopyTo(n[80..]);
                if (world is not null)
                    Floats(world[i]).CopyTo(n[144..]);
            }
            return (data, names.ToArray());
        }

        private static ChunkData Find(AssetDataItem item, uint type) =>
            TryFind(item, type) ?? throw new InvalidDataException($"Mesh data has no {ChunkTag.Name(type)} chunk");

        private static ChunkData? TryFind(AssetDataItem item, uint type) => item.Chunks.FirstOrDefault(c => c.Type == type);

        private static byte[] Floats(float[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        private static byte[] UInts(uint[] values)
        {
            byte[] bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        private static float[] ToFloats(byte[] bytes)
        {
            float[] values = new float[bytes.Length / 4];
            for (int i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * 4));
            return values;
        }

        private static uint[] ToUInts(byte[] bytes)
        {
            uint[] values = new uint[bytes.Length / 4];
            for (int i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4));
            return values;
        }

        // ------------------------------------------------------------
        // Pipeline steps
        // ------------------------------------------------------------
        private sealed class MeshProcessor : IAssetProcessor
        {
            public string Id => "mesh.interleave";
            public int Version => 3;
            public bool Accepts(string rawExtension) => rawExtension.Equals(RawMeshExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<RawPart> parts = raw.Items.Select(ReadRawPart).ToList();
                List<AssetDataItem> items = new();
                for (int i = 0; i < parts.Count; i++)
                {
                    RawPart part = parts[i];
                    var meshlets = MeshletBuilder.Pack(MeshletBuilder.Build(part.Positions, part.Indices));
                    items.Add(new AssetDataItem(raw.Items[i].Kind, raw.Items[i].Path, new List<ChunkData>
                    {
                        new(VertexHeaderChunk, VertexHeader(part)),
                        new(VerticesChunk, Interleave(part)),
                        IndexChunk(part.Indices),
                        new(MeshletsChunk, meshlets.Records),
                        new(MeshletVerticesChunk, meshlets.Vertices),
                        new(MeshletTrianglesChunk, meshlets.Triangles),
                    }));
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: ImportTags(parts).ToList());
            }
        }

        private sealed class HierarchyProcessor : IAssetProcessor
        {
            public string Id => "mesh.hierarchy";
            public int Version => 1;
            public bool Accepts(string rawExtension) => rawExtension.Equals(RawHierarchyExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    List<RawNode> nodes = ReadNodes(item);
                    (byte[] data, byte[] names) = NodeTable(nodes, WorldMatrices(nodes));
                    items.Add(new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(NodesChunk, data), new(NamesChunk, names) }));
                }
                return new AssetDataFile(HierarchyExtension, HierarchyFileKind, items);
            }
        }

        private sealed class FbxImporter : IAssetImporter
        {
            public string Id => "mesh.fbx";
            public int Version => 6;
            public string DataFolder => "Models";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase);

            public void WriteDefaultSettings(JsonObject import, JsonObject process) => new ModelImportSettings().WriteTo(import);

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                ModelImportSettings import = ModelImportSettings.FromJSON(settings);
                (List<RawPart> parts, List<RawNode> nodes) = FbxReader.Read(sourcePath, import.Scale, import.SourceZUp ? FbxReader.FlagSourceZUp : 0);
                List<RawPart> kept = ApplySettings(parts, import, Path.GetFileName(sourcePath));
                List<AssetDataFile> files = ToRawFiles(kept, nodes);
                if (CollisionAssets.ToRawFile(kept, nodes, import) is { } collision)
                    files.Add(collision);
                return files;
            }
        }

        // The import settings applied to the parts read from the file: meshes turned off are dropped (their submesh
        // items stay in the meta as missing, so their GUIDs come back when they are turned on again) and normals are
        // recalculated when asked.
        public static List<RawPart> ApplySettings(IReadOnlyList<RawPart> parts, ModelImportSettings settings, string fileName)
        {
            List<RawPart> kept = parts.Where(p => settings.IsMeshImported(MeshNameOf(p))).ToList();
            if (kept.Count == 0 && parts.Count > 0)
                throw new InvalidDataException($"Every mesh of {fileName} is turned off in its import settings");
            if (settings.RecalculateNormals)
                foreach (RawPart part in kept)
                    RecalculateNormals(part);
            return kept;
        }

        public static string MeshNameOf(RawPart part) => part.MeshName.Length > 0 ? part.MeshName : $"mesh{part.MeshIndex}";

        // Smooth normals from the triangles: each vertex gets the area-weighted sum of its faces' normals, flipped to
        // agree with the file's normals when it has any.
        public static void RecalculateNormals(RawPart part)
        {
            int count = part.VertexCount;
            float[] normals = new float[count * 3];
            float[] p = part.Positions;
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
            {
                uint a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                if (a >= count || b >= count || c >= count)
                    continue;
                float e1x = p[b * 3] - p[a * 3], e1y = p[b * 3 + 1] - p[a * 3 + 1], e1z = p[b * 3 + 2] - p[a * 3 + 2];
                float e2x = p[c * 3] - p[a * 3], e2y = p[c * 3 + 1] - p[a * 3 + 1], e2z = p[c * 3 + 2] - p[a * 3 + 2];
                float nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x;
                foreach (uint v in new[] { a, b, c })
                {
                    normals[v * 3] += nx;
                    normals[v * 3 + 1] += ny;
                    normals[v * 3 + 2] += nz;
                }
            }
            for (int v = 0; v < count; v++)
            {
                float x = normals[v * 3], y = normals[v * 3 + 1], z = normals[v * 3 + 2];
                float length = MathF.Sqrt(x * x + y * y + z * z);
                if (length > 1e-12f)
                {
                    normals[v * 3] = x / length;
                    normals[v * 3 + 1] = y / length;
                    normals[v * 3 + 2] = z / length;
                }
                else
                    normals[v * 3 + 1] = 1.0f;
            }
            if (part.Normals is not null && part.Normals.Length == normals.Length)
            {
                double dot = 0.0;
                for (int i = 0; i < normals.Length; i++)
                    dot += normals[i] * part.Normals[i];
                if (dot < 0.0)
                    for (int i = 0; i < normals.Length; i++)
                        normals[i] = -normals[i];
            }
            part.Normals = normals;
            part.Channels |= ChannelNormals;
        }
    }

    // One FBX material or texture to extract: whether it's extracted (default yes), an optional destination folder
    // relative to the FBX's folder (empty = the default folder), and the project asset it was extracted to (or linked).
    public sealed class ModelExtractEntry
    {
        public bool Extract = true;
        public string Folder = string.Empty;
        public string Asset = string.Empty;

        public bool IsDefault => Extract && Folder.Length == 0 && Asset.Length == 0;
        public ModelExtractEntry Clone() => new() { Extract = Extract, Folder = Folder, Asset = Asset };
        public bool SameAs(ModelExtractEntry other) => Extract == other.Extract && Folder == other.Folder && Asset == other.Asset;
    }

    // One mesh's collision override: Mode "" = the model's, else none|convex|mesh; MaxHullVertices 0 = the model's.
    public sealed class ModelCollisionOverride
    {
        public string Mode = string.Empty;
        public int MaxHullVertices;

        public bool IsDefault => Mode.Length == 0 && MaxHullVertices == 0;
        public ModelCollisionOverride Clone() => new() { Mode = Mode, MaxHullVertices = MaxHullVertices };
        public bool SameAs(ModelCollisionOverride other) => Mode == other.Mode && MaxHullVertices == other.MaxHullVertices;
    }

    // A model's import settings (the meta's importer.import): scale, source up axis, normals, the meshes turned off, the
    // FBX materials and textures to extract (with their destinations and the assets they became) and each submesh's
    // starting material: an .xcm GUID, or an FBX material not extracted yet. The materials only pre-fill new Mesh
    // Renderers and archetypes; the importer and the runtime never read them. Folders are relative to the FBX's folder.
    public sealed class ModelImportSettings
    {
        public const string PendingPrefix = "fbx:";

        public float Scale = 1.0f;
        public string UpAxis = "y";
        public string Normals = "import";
        public string MaterialFolder = ".";
        public string TextureFolder = ".";
        public bool ExtractOnSave = true;
        // Cooked collision: "none", "convex" (hull) or "mesh" (triangles; static and kinematic bodies only).
        public string Collision = "none";
        public int MaxHullVertices = CollisionAssets.DefaultMaxHullVertices;
        // Mesh name -> collision override (collision.meshes).
        public readonly SortedDictionary<string, ModelCollisionOverride> CollisionMeshes = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, bool> Meshes = new(StringComparer.Ordinal);
        // Item GUID -> an .xcm GUID, or PendingPrefix + an FBX material name (PendingPrefix alone = None, the default material).
        public readonly SortedDictionary<string, string> Submeshes = new(StringComparer.OrdinalIgnoreCase);
        public readonly SortedDictionary<string, ModelExtractEntry> Materials = new(StringComparer.Ordinal);
        public readonly SortedDictionary<string, ModelExtractEntry> Textures = new(StringComparer.OrdinalIgnoreCase);

        public bool SourceZUp => UpAxis.Equals("z", StringComparison.OrdinalIgnoreCase);
        public bool RecalculateNormals => Normals.Equals("recalculate", StringComparison.OrdinalIgnoreCase);
        public bool IsMeshImported(string mesh) => !Meshes.TryGetValue(mesh, out bool on) || on;

        public string CollisionModeOf(string mesh) =>
            CollisionMeshes.TryGetValue(mesh, out ModelCollisionOverride? o) && o.Mode.Length > 0 ? o.Mode : Collision;

        public int MaxHullOf(string mesh) =>
            CollisionMeshes.TryGetValue(mesh, out ModelCollisionOverride? o) && o.MaxHullVertices > 0 ? o.MaxHullVertices : MaxHullVertices;

        public ModelCollisionOverride CollisionOverrideOf(string mesh) =>
            CollisionMeshes.TryGetValue(mesh, out ModelCollisionOverride? o) ? o.Clone() : new ModelCollisionOverride();

        public void SetCollisionOverride(string mesh, ModelCollisionOverride value)
        {
            if (value.IsDefault)
                CollisionMeshes.Remove(mesh);
            else
                CollisionMeshes[mesh] = value.Clone();
        }

        // Whether any collision is cooked: the model's mode, or a mesh turned on by its override.
        public bool CooksCollision => Collision != "none" || CollisionMeshes.Values.Any(o => o.Mode.Length > 0 && o.Mode != "none");

        public void SetMeshImported(string mesh, bool on)
        {
            if (on)
                Meshes.Remove(mesh);
            else
                Meshes[mesh] = false;
        }

        // The explicit .xcm GUID of a submesh, or null (none set, or an FBX material still pending).
        public string? MaterialOf(string submesh) =>
            Submeshes.TryGetValue(submesh, out string? value) && value.Length > 0 && !value.StartsWith(PendingPrefix, StringComparison.Ordinal) ? value : null;

        // The FBX material a submesh points at while it isn't extracted, or null.
        public string? PendingOf(string submesh) =>
            Submeshes.TryGetValue(submesh, out string? value) && value.StartsWith(PendingPrefix, StringComparison.Ordinal) ? value[PendingPrefix.Length..] : null;

        public void SetMaterial(string submesh, string? guid)
        {
            if (string.IsNullOrEmpty(guid))
                Submeshes.Remove(submesh);
            else
                Submeshes[submesh] = guid;
        }

        public void SetPending(string submesh, string fbxMaterial) => Submeshes[submesh] = PendingPrefix + fbxMaterial;

        // What a submesh draws with: its explicit material; else the FBX material it points at (its own slot by default)
        // once that is extracted. Returns the .xcm GUID, or null with the pending FBX material name.
        public string? Resolve(string submesh, string slot, out string? pending)
        {
            pending = null;
            if (MaterialOf(submesh) is string explicitGuid)
                return explicitGuid;
            string? chosen = PendingOf(submesh);
            if (chosen is { Length: 0 })
                return null;
            string fbx = chosen ?? slot;
            if (fbx.Length == 0)
                return null;
            if (Materials.TryGetValue(fbx, out ModelExtractEntry? entry) && entry.Asset.Length > 0)
                return entry.Asset;
            pending = fbx;
            return null;
        }

        public ModelExtractEntry MaterialEntry(string name) => Entry(Materials, name);
        public ModelExtractEntry TextureEntry(string name) => Entry(Textures, name);

        private static ModelExtractEntry Entry(SortedDictionary<string, ModelExtractEntry> table, string name)
        {
            if (!table.TryGetValue(name, out ModelExtractEntry? entry))
                table[name] = entry = new ModelExtractEntry();
            return entry;
        }

        // Drops entries that only hold defaults, so they aren't written.
        public void Prune()
        {
            foreach (var table in new[] { Materials, Textures })
                foreach (string key in table.Where(p => p.Value.IsDefault).Select(p => p.Key).ToList())
                    table.Remove(key);
        }

        // An Assets/... folder from a folder relative to the FBX's folder ("." = that folder), or null when it leaves Assets/.
        public static string? ResolveFolder(string fbxFolder, string relative)
        {
            List<string> parts = fbxFolder.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (string part in (relative.Length == 0 ? "." : relative).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".")
                    continue;
                if (part == "..")
                {
                    if (parts.Count <= 1)
                        return null;
                    parts.RemoveAt(parts.Count - 1);
                }
                else
                    parts.Add(part);
            }
            return parts.Count > 0 && parts[0] == "Assets" ? string.Join('/', parts) : null;
        }

        // The relative form of an Assets/... folder, seen from the FBX's folder ("." when they're the same).
        public static string RelativeFolder(string fbxFolder, string folder)
        {
            string[] from = fbxFolder.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            string[] to = folder.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            int common = 0;
            while (common < from.Length && common < to.Length && string.Equals(from[common], to[common], StringComparison.OrdinalIgnoreCase))
                common++;
            List<string> parts = Enumerable.Repeat("..", from.Length - common).Concat(to.Skip(common)).ToList();
            return parts.Count == 0 ? "." : string.Join('/', parts);
        }

        public static ModelImportSettings FromJSON(JsonObject? import)
        {
            ModelImportSettings settings = new();
            if (import is null)
                return settings;
            if (import["scale"] is JsonValue scale && scale.TryGetValue(out double s) && s > 0.0)
                settings.Scale = (float)s;
            if (import["upAxis"] is JsonValue up && up.TryGetValue(out string? axis) && (axis == "y" || axis == "z"))
                settings.UpAxis = axis;
            if (import["normals"] is JsonValue normals && normals.TryGetValue(out string? mode) && (mode == "import" || mode == "recalculate"))
                settings.Normals = mode;
            if (import["materialFolder"] is JsonValue materialFolder && materialFolder.TryGetValue(out string? mf) && !string.IsNullOrEmpty(mf))
                settings.MaterialFolder = mf;
            if (import["textureFolder"] is JsonValue textureFolder && textureFolder.TryGetValue(out string? tf) && !string.IsNullOrEmpty(tf))
                settings.TextureFolder = tf;
            if (import["extractOnSave"] is JsonValue onSave && onSave.TryGetValue(out bool extractOnSave))
                settings.ExtractOnSave = extractOnSave;
            if (import["collision"] is JsonObject collision)
            {
                if (collision["mode"] is JsonValue cm && cm.TryGetValue(out string? collisionMode) && CollisionAssets.Modes.Contains(collisionMode))
                    settings.Collision = collisionMode!;
                if (collision["maxHullVertices"] is JsonValue hv && (hv.TryGetValue(out int hull) || (hv.TryGetValue(out double hullValue) && (hull = (int)hullValue) == hull)))
                    settings.MaxHullVertices = Math.Clamp(hull, 4, 255);
                if (collision["meshes"] is JsonObject collisionMeshes)
                    foreach ((string name, JsonNode? node) in collisionMeshes)
                    {
                        if (node is not JsonObject entry)
                            continue;
                        ModelCollisionOverride value = new();
                        if (entry["mode"] is JsonValue om && om.TryGetValue(out string? overrideMode) && CollisionAssets.Modes.Contains(overrideMode))
                            value.Mode = overrideMode!;
                        if (entry["maxHullVertices"] is JsonValue ov && (ov.TryGetValue(out int overrideHull) || (ov.TryGetValue(out double overrideValue) && (overrideHull = (int)overrideValue) == overrideHull)))
                            value.MaxHullVertices = overrideHull <= 0 ? 0 : Math.Clamp(overrideHull, 4, 255);
                        settings.SetCollisionOverride(name, value);
                    }
            }
            if (import["meshes"] is JsonObject meshes)
                foreach ((string name, JsonNode? node) in meshes)
                    if (node is JsonObject mesh && mesh["import"] is JsonValue on && on.TryGetValue(out bool value) && !value)
                        settings.Meshes[name] = false;
            if (import["submeshes"] is JsonObject submeshes)
                foreach ((string item, JsonNode? node) in submeshes)
                {
                    if (node is not JsonObject entry)
                        continue;
                    if (entry["material"] is JsonValue guid && guid.TryGetValue(out string? text) && !string.IsNullOrEmpty(text))
                        settings.Submeshes[item] = text;
                    else if (entry["fbx"] is JsonValue fbx && fbx.TryGetValue(out string? name))
                        settings.SetPending(item, name ?? string.Empty);
                }
            ReadEntries(import["materials"] as JsonObject, settings.Materials, "material");
            ReadEntries(import["textures"] as JsonObject, settings.Textures, "texture");
            return settings;
        }

        private static void ReadEntries(JsonObject? json, SortedDictionary<string, ModelExtractEntry> table, string assetKey)
        {
            if (json is null)
                return;
            foreach ((string name, JsonNode? node) in json)
            {
                if (node is not JsonObject item)
                    continue;
                ModelExtractEntry entry = new();
                if (item["extract"] is JsonValue extract && extract.TryGetValue(out bool on))
                    entry.Extract = on;
                if (item["folder"] is JsonValue folder && folder.TryGetValue(out string? text))
                    entry.Folder = text ?? string.Empty;
                if (item[assetKey] is JsonValue asset && asset.TryGetValue(out string? guid))
                    entry.Asset = guid ?? string.Empty;
                table[name] = entry;
            }
        }

        private static JsonObject WriteEntries(SortedDictionary<string, ModelExtractEntry> table, string assetKey)
        {
            JsonObject json = new();
            foreach ((string name, ModelExtractEntry entry) in table.Where(p => !p.Value.IsDefault))
            {
                JsonObject item = new() { ["extract"] = entry.Extract };
                if (entry.Folder.Length > 0)
                    item["folder"] = entry.Folder;
                if (entry.Asset.Length > 0)
                    item[assetKey] = entry.Asset;
                json[name] = item;
            }
            return json;
        }

        // Writes the settings into import, keeping the keys this class doesn't own (skeleton, animations).
        public void WriteTo(JsonObject import)
        {
            import["scale"] = Math.Round((double)Scale, 6);
            import["upAxis"] = UpAxis;
            import["normals"] = Normals;
            import["materialFolder"] = MaterialFolder;
            import["textureFolder"] = TextureFolder;
            import["extractOnSave"] = ExtractOnSave;
            if (Collision != "none" || MaxHullVertices != CollisionAssets.DefaultMaxHullVertices || CollisionMeshes.Count > 0)
            {
                JsonObject collision = new() { ["mode"] = Collision, ["maxHullVertices"] = MaxHullVertices };
                if (CollisionMeshes.Count > 0)
                {
                    JsonObject collisionMeshes = new();
                    foreach ((string name, ModelCollisionOverride value) in CollisionMeshes)
                    {
                        JsonObject entry = new();
                        if (value.Mode.Length > 0)
                            entry["mode"] = value.Mode;
                        if (value.MaxHullVertices > 0)
                            entry["maxHullVertices"] = value.MaxHullVertices;
                        collisionMeshes[name] = entry;
                    }
                    collision["meshes"] = collisionMeshes;
                }
                import["collision"] = collision;
            }
            else
                import.Remove("collision");
            JsonObject meshes = new();
            foreach ((string name, bool on) in Meshes)
                meshes[name] = new JsonObject { ["import"] = on };
            import["meshes"] = meshes;
            JsonObject submeshes = new();
            foreach ((string item, string value) in Submeshes)
                submeshes[item] = value.StartsWith(PendingPrefix, StringComparison.Ordinal)
                    ? new JsonObject { ["fbx"] = value[PendingPrefix.Length..] }
                    : new JsonObject { ["material"] = value };
            import["submeshes"] = submeshes;
            import["materials"] = WriteEntries(Materials, "material");
            import["textures"] = WriteEntries(Textures, "texture");
        }

        public ModelImportSettings Clone()
        {
            ModelImportSettings copy = new()
            {
                Scale = Scale, UpAxis = UpAxis, Normals = Normals, MaterialFolder = MaterialFolder, TextureFolder = TextureFolder, ExtractOnSave = ExtractOnSave,
                Collision = Collision, MaxHullVertices = MaxHullVertices,
            };
            foreach ((string name, bool on) in Meshes)
                copy.Meshes[name] = on;
            foreach ((string name, ModelCollisionOverride value) in CollisionMeshes)
                copy.CollisionMeshes[name] = value.Clone();
            foreach ((string item, string value) in Submeshes)
                copy.Submeshes[item] = value;
            foreach ((string name, ModelExtractEntry entry) in Materials)
                copy.Materials[name] = entry.Clone();
            foreach ((string name, ModelExtractEntry entry) in Textures)
                copy.Textures[name] = entry.Clone();
            return copy;
        }

        private static bool SameEntries(SortedDictionary<string, ModelExtractEntry> a, SortedDictionary<string, ModelExtractEntry> b)
        {
            List<KeyValuePair<string, ModelExtractEntry>> left = a.Where(p => !p.Value.IsDefault).ToList();
            List<KeyValuePair<string, ModelExtractEntry>> right = b.Where(p => !p.Value.IsDefault).ToList();
            return left.Count == right.Count && left.Zip(right).All(p => p.First.Key == p.Second.Key && p.First.Value.SameAs(p.Second.Value));
        }

        public bool SameAs(ModelImportSettings other) =>
            Scale == other.Scale && UpAxis == other.UpAxis && Normals == other.Normals && MaterialFolder == other.MaterialFolder &&
            TextureFolder == other.TextureFolder && ExtractOnSave == other.ExtractOnSave &&
            Collision == other.Collision && MaxHullVertices == other.MaxHullVertices && Meshes.SequenceEqual(other.Meshes) &&
            CollisionMeshes.Count == other.CollisionMeshes.Count &&
            CollisionMeshes.Zip(other.CollisionMeshes).All(p => p.First.Key == p.Second.Key && p.First.Value.SameAs(p.Second.Value)) &&
            Submeshes.SequenceEqual(other.Submeshes) && SameEntries(Materials, other.Materials) && SameEntries(Textures, other.Textures);
    }

    // What an FBX file holds, read without importing it (for the Model Import view).
    public sealed class FbxContents
    {
        public sealed record Material(string Name, float[] BaseColor, string? ColorTexture, string? NormalTexture);
        public sealed record Clip(string Name, double Start, double End);
        // A texture file the materials reference. Name is the file name alone ("wood_albedo.png"); EmbeddedSize is 0 when
        // the FBX only points at an external file.
        public sealed record Texture(int Index, string Name, string RelativePath, long EmbeddedSize);
        public sealed record Part(string Mesh, string Material, int MaterialIndex, int Vertices, int Triangles, uint Channels, float[] BoundsMin, float[] BoundsMax);

        public int Meshes;
        public int Bones;
        public int Skins;
        public int Textures;
        public int EmbeddedTextures;
        public int Cameras;
        public int Lights;
        public int Nodes;
        public uint FileVersion;
        public float UnitMeters;
        public float FramesPerSecond;
        public readonly List<Material> Materials = new();
        public readonly List<Clip> Clips = new();
        public readonly List<Texture> TextureFiles = new();

        // The file name alone of a texture path from the FBX ("..\\tex\\wood.png" -> "wood.png").
        public static string FileNameOf(string? path) => string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path.Replace('\\', '/'));

        // The materials that reference a texture file (by file name, colour or normal map).
        public IEnumerable<Material> MaterialsUsing(Texture texture) =>
            Materials.Where(m => string.Equals(FileNameOf(m.ColorTexture), texture.Name, StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(FileNameOf(m.NormalTexture), texture.Name, StringComparison.OrdinalIgnoreCase));
        public readonly List<Part> Parts = new();
        public readonly List<MeshAssets.RawNode> NodeList = new();

        public IEnumerable<string> MeshNames => Parts.Select(p => p.Mesh).Distinct(StringComparer.Ordinal);
    }

    // The editor kernel's ufbx exports (xgEditorKernel/EditorMeshExports.cpp).
    public static unsafe partial class FbxReader
    {
        private const string Native = "xgEditorKernel";

        [StructLayout(LayoutKind.Sequential)]
        private struct ImportOptions
        {
            public float Scale;
            public uint Flags;
        }

        public const uint FlagSourceZUp = 1;
        public const uint FlagListContents = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct ContentsAbi
        {
            public int Meshes;
            public int Materials;
            public int Bones;
            public int Skins;
            public int Clips;
            public int Textures;
            public int EmbeddedTextures;
            public int Cameras;
            public int Lights;
            public int Nodes;
            public uint FileVersion;
            public float UnitMeters;
            public float FramesPerSecond;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MaterialAbi
        {
            public byte* Name;
            public fixed float BaseColor[4];
            public byte* ColorTexture;
            public byte* NormalTexture;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TextureAbi
        {
            public byte* FileName;
            public byte* RelativeFileName;
            public ulong EmbeddedSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ClipAbi
        {
            public byte* Name;
            public double Start;
            public double End;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Counts
        {
            public int Nodes;
            public int Meshes;
            public int Materials;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Node
        {
            public byte* Name;
            public int Parent;
            public int Mesh;
            public fixed float Local[16];
            public fixed float Geometry[16];
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PartInfo
        {
            public byte* MeshName;
            public byte* MaterialName;
            public int MaterialIndex;
            public int VertexCount;
            public int IndexCount;
            public uint Channels;
            public fixed float BoundsMin[3];
            public fixed float BoundsMax[3];
        }

        private static nint Open(string path, float scale, uint flags)
        {
            byte* error = stackalloc byte[512];
            ImportOptions options = new() { Scale = scale, Flags = flags };
            nint handle = XG_EditorFbxOpen(path, &options, error, 512);
            if (handle == 0)
                throw new InvalidDataException($"Could not read {Path.GetFileName(path)}: {Marshal.PtrToStringUTF8((nint)error)?.Trim()}");
            return handle;
        }

        private static List<MeshAssets.RawNode> ReadNodes(nint handle, int count)
        {
            List<MeshAssets.RawNode> nodes = new(count);
            for (int i = 0; i < count; i++)
            {
                Node node;
                if (!XG_EditorFbxGetNode(handle, i, &node))
                    continue;
                nodes.Add(new MeshAssets.RawNode
                {
                    Name = Marshal.PtrToStringUTF8((nint)node.Name) ?? string.Empty,
                    Parent = node.Parent,
                    Mesh = node.Mesh,
                    Local = new ReadOnlySpan<float>(node.Local, 16).ToArray(),
                    Geometry = new ReadOnlySpan<float>(node.Geometry, 16).ToArray(),
                });
            }
            return nodes;
        }

        private static string MeshNameOf(byte* name, int mesh, List<MeshAssets.RawNode> nodes)
        {
            string meshName = Marshal.PtrToStringUTF8((nint)name) ?? string.Empty;
            if (meshName.Length == 0)
                meshName = nodes.FirstOrDefault(n => n.Mesh == mesh && n.Name.Length > 0)?.Name ?? string.Empty;
            return meshName;
        }

        // Lists what the file holds (meshes and their parts, materials, clips, counts) without reading vertex data.
        public static FbxContents ReadContents(string path, uint flags = 0)
        {
            nint handle = Open(path, 1.0f, flags | FlagListContents);
            try
            {
                FbxContents contents = new();
                ContentsAbi abi;
                if (XG_EditorFbxGetContents(handle, &abi))
                {
                    contents.Meshes = abi.Meshes;
                    contents.Bones = abi.Bones;
                    contents.Skins = abi.Skins;
                    contents.Textures = abi.Textures;
                    contents.EmbeddedTextures = abi.EmbeddedTextures;
                    contents.Cameras = abi.Cameras;
                    contents.Lights = abi.Lights;
                    contents.Nodes = abi.Nodes;
                    contents.FileVersion = abi.FileVersion;
                    contents.UnitMeters = abi.UnitMeters;
                    contents.FramesPerSecond = abi.FramesPerSecond;
                    for (int i = 0; i < abi.Materials; i++)
                    {
                        MaterialAbi material;
                        if (XG_EditorFbxGetMaterial(handle, i, &material))
                            contents.Materials.Add(new FbxContents.Material(Marshal.PtrToStringUTF8((nint)material.Name) ?? $"material{i}",
                                new ReadOnlySpan<float>(material.BaseColor, 4).ToArray(),
                                TextureName(material.ColorTexture), TextureName(material.NormalTexture)));
                    }
                    for (int i = 0; i < abi.Textures; i++)
                    {
                        TextureAbi texture;
                        if (!XG_EditorFbxGetTexture(handle, i, &texture))
                            continue;
                        string relative = Marshal.PtrToStringUTF8((nint)texture.RelativeFileName) ?? string.Empty;
                        string full = Marshal.PtrToStringUTF8((nint)texture.FileName) ?? string.Empty;
                        string name = FbxContents.FileNameOf(relative.Length > 0 ? relative : full);
                        if (name.Length > 0)
                            contents.TextureFiles.Add(new FbxContents.Texture(i, name, relative.Length > 0 ? relative : full, (long)texture.EmbeddedSize));
                    }
                    for (int i = 0; i < abi.Clips; i++)
                    {
                        ClipAbi clip;
                        if (XG_EditorFbxGetClip(handle, i, &clip))
                            contents.Clips.Add(new FbxContents.Clip(Marshal.PtrToStringUTF8((nint)clip.Name) ?? $"clip{i}", clip.Start, clip.End));
                    }
                }
                Counts counts;
                XG_EditorFbxGetCounts(handle, &counts);
                contents.NodeList.AddRange(ReadNodes(handle, counts.Nodes));
                for (int mesh = 0; mesh < counts.Meshes; mesh++)
                {
                    int partCount = XG_EditorFbxGetPartCount(handle, mesh);
                    for (int p = 0; p < partCount; p++)
                    {
                        PartInfo info;
                        if (!XG_EditorFbxGetPart(handle, mesh, p, &info) || info.VertexCount == 0 || info.IndexCount == 0)
                            continue;
                        string meshName = MeshNameOf(info.MeshName, mesh, contents.NodeList);
                        string material = Marshal.PtrToStringUTF8((nint)info.MaterialName) ?? string.Empty;
                        contents.Parts.Add(new FbxContents.Part(meshName.Length > 0 ? meshName : $"mesh{mesh}",
                            material.Length > 0 ? material : $"material{info.MaterialIndex}", info.MaterialIndex, info.VertexCount, info.IndexCount / 3,
                            info.Channels, new ReadOnlySpan<float>(info.BoundsMin, 3).ToArray(), new ReadOnlySpan<float>(info.BoundsMax, 3).ToArray()));
                    }
                }
                return contents;
            }
            finally
            {
                XG_EditorFbxClose(handle);
            }
        }

        // The embedded bytes of texture file index (FbxContents.Texture.Index), or null when it has none.
        public static byte[]? ReadEmbeddedTexture(string path, int index, uint flags = 0)
        {
            nint handle = Open(path, 1.0f, flags | FlagListContents);
            try
            {
                TextureAbi texture;
                if (!XG_EditorFbxGetTexture(handle, index, &texture) || texture.EmbeddedSize == 0 || texture.EmbeddedSize > int.MaxValue)
                    return null;
                byte[] bytes = new byte[texture.EmbeddedSize];
                fixed (byte* p = bytes)
                    return XG_EditorFbxReadTexture(handle, index, p, (ulong)bytes.Length) == (ulong)bytes.Length ? bytes : null;
            }
            finally
            {
                XG_EditorFbxClose(handle);
            }
        }

        private static string? TextureName(byte* name)
        {
            string? text = Marshal.PtrToStringUTF8((nint)name);
            return string.IsNullOrEmpty(text) ? null : text;
        }

        public static (List<MeshAssets.RawPart> Parts, List<MeshAssets.RawNode> Nodes) Read(string path, float scale, uint flags = 0)
        {
            nint handle = Open(path, scale, flags & ~FlagListContents);
            try
            {
                Counts counts;
                XG_EditorFbxGetCounts(handle, &counts);
                List<MeshAssets.RawNode> nodes = ReadNodes(handle, counts.Nodes);

                List<MeshAssets.RawPart> parts = new();
                for (int mesh = 0; mesh < counts.Meshes; mesh++)
                {
                    int partCount = XG_EditorFbxGetPartCount(handle, mesh);
                    for (int p = 0; p < partCount; p++)
                    {
                        PartInfo info;
                        if (!XG_EditorFbxGetPart(handle, mesh, p, &info) || info.VertexCount == 0 || info.IndexCount == 0)
                            continue;
                        string meshName = MeshNameOf(info.MeshName, mesh, nodes);
                        MeshAssets.RawPart part = new()
                        {
                            MeshName = meshName,
                            MaterialName = Marshal.PtrToStringUTF8((nint)info.MaterialName) ?? string.Empty,
                            MeshIndex = mesh,
                            MaterialIndex = info.MaterialIndex,
                            Channels = info.Channels,
                            Positions = new float[info.VertexCount * 3],
                            Normals = (info.Channels & MeshAssets.ChannelNormals) != 0 ? new float[info.VertexCount * 3] : null,
                            Tangents = (info.Channels & MeshAssets.ChannelTangents) != 0 ? new float[info.VertexCount * 4] : null,
                            UV0 = (info.Channels & MeshAssets.ChannelUV0) != 0 ? new float[info.VertexCount * 2] : null,
                            Colors = (info.Channels & MeshAssets.ChannelColors) != 0 ? new byte[info.VertexCount * 4] : null,
                            Indices = new uint[info.IndexCount],
                        };
                        fixed (float* positions = part.Positions)
                        fixed (float* normals = part.Normals)
                        fixed (float* tangents = part.Tangents)
                        fixed (float* uv = part.UV0)
                        fixed (byte* colors = part.Colors)
                        fixed (uint* indices = part.Indices)
                        {
                            if (!XG_EditorFbxReadPart(handle, mesh, p, positions, normals, tangents, uv, colors, indices))
                                throw new InvalidDataException($"Could not read mesh {part.MeshName} of {Path.GetFileName(path)}");
                        }
                        parts.Add(part);
                    }
                }
                if (parts.Count == 0)
                    throw new InvalidDataException($"{Path.GetFileName(path)} has no mesh");
                return (parts, nodes);
            }
            finally
            {
                XG_EditorFbxClose(handle);
            }
        }

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxOpen", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint XG_EditorFbxOpen(string path, ImportOptions* options, byte* error, int capacity);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxClose")]
        private static partial void XG_EditorFbxClose(nint handle);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetCounts")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetCounts(nint handle, Counts* counts);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetNode")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetNode(nint handle, int index, Node* node);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetPartCount")]
        private static partial int XG_EditorFbxGetPartCount(nint handle, int mesh);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetPart")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetPart(nint handle, int mesh, int part, PartInfo* info);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetContents")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetContents(nint handle, ContentsAbi* contents);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetMaterial")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetMaterial(nint handle, int index, MaterialAbi* material);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetTexture")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetTexture(nint handle, int index, TextureAbi* texture);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxReadTexture")]
        private static partial ulong XG_EditorFbxReadTexture(nint handle, int index, byte* buffer, ulong capacity);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxGetClip")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxGetClip(nint handle, int index, ClipAbi* clip);

        [LibraryImport(Native, EntryPoint = "XG_EditorFbxReadPart")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_EditorFbxReadPart(nint handle, int mesh, int part, float* positions, float* normals, float* tangents,
            float* uv0, byte* colors, uint* indices);
    }
}
