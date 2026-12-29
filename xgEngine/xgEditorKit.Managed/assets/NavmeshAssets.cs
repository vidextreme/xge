// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // Navmeshes baked from Nav Surfaces (.xnm, binary, written by Bake and read as they are). Built into
    // Library/Data/Navmeshes/<guid>.xda: one item with the file's bytes in NVMS, read by the engine's "navmesh" resource type.
    public static class NavmeshAssets
    {
        public const string ItemKind = "navmesh";
        public const string Extension = ".xnm";
        public const string RawExtension = ".xra";
        public const string ProcessedExtension = ".xda";
        public const uint Magic = 0x4D4E4758;
        public const uint Layout = 1;
        public const int HeaderSize = 144;

        public static readonly uint RawKind = ChunkTag.Make("XRA ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDA ");
        public static readonly uint FileChunk = ChunkTag.Make("NVMS");

        public static bool IsNavmesh(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        // Null for a file this version can read.
        public static string? Problem(ReadOnlySpan<byte> bytes) =>
            bytes.Length < HeaderSize || BitConverter.ToUInt32(bytes) != Magic ? "This isn't a navmesh. Bake its Nav Surface again."
            : BitConverter.ToUInt32(bytes[4..]) != Layout ? "Another version of the editor made this navmesh. Bake its Nav Surface again." : null;

        private sealed class Importer : IAssetImporter
        {
            public string Id => "navmesh.xnm";
            public int Version => 1;
            public string DataFolder => "Navmeshes";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(Extension, StringComparison.OrdinalIgnoreCase);

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                byte[] bytes = File.ReadAllBytes(sourcePath);
                if (Problem(bytes) is { } problem)
                    throw new InvalidDataException(problem);
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(FileChunk, bytes) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "navmesh.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings) => new(ProcessedExtension, ProcessedKind, raw.Items);
        }
    }
}
