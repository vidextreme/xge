// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A physics material (.xpm): JSON with an embedded meta. Friction and restitution (0..1, restitution = bounciness),
    // density (kg/m^3) and how friction and restitution combine with the other collider's material. Unknown top-level
    // keys are kept.
    public sealed class PhysicsMaterialAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xpm";

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public float Friction { get; set; } = 0.5f;
        public float Restitution { get; set; }
        public float Density { get; set; } = 1000.0f;
        public PhysicsCombineMode FrictionCombine { get; set; } = PhysicsCombineMode.Average;
        public PhysicsCombineMode RestitutionCombine { get; set; } = PhysicsCombineMode.Average;
        public JsonObject Extra { get; private set; } = new();

        public static bool IsPhysicsMaterial(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public PhysicsMaterialAsset Clone() => new()
        {
            Version = Version,
            Meta = Meta?.DeepClone().AsObject(),
            Friction = Friction,
            Restitution = Restitution,
            Density = Density,
            FrictionCombine = FrictionCombine,
            RestitutionCombine = RestitutionCombine,
            Extra = Extra.DeepClone().AsObject(),
        };

        // Same content, ignoring the meta block.
        public bool SameAs(PhysicsMaterialAsset other) => ContentJSON() == other.ContentJSON();

        // A problem that blocks saving, or null.
        public string? Problem()
        {
            if (!float.IsFinite(Friction) || Friction < 0.0f)
                return "Friction must be 0 or more";
            if (!float.IsFinite(Restitution) || Restitution < 0.0f || Restitution > 1.0f)
                return "Restitution must be between 0 and 1";
            if (!float.IsFinite(Density) || Density <= 0.0f)
                return "Density must be more than 0";
            return null;
        }

        public static PhysicsMaterialAsset Read(string path) => Parse(File.ReadAllText(path));

        public static PhysicsMaterialAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A physics material is a JSON object");
            PhysicsMaterialAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
            };
            if (asset.Version > CurrentVersion)
                throw new InvalidDataException($"Physics material version {asset.Version} is newer than {CurrentVersion}");
            asset.Friction = ReadNumber(document, "friction", asset.Friction);
            asset.Restitution = ReadNumber(document, "restitution", asset.Restitution);
            asset.Density = ReadNumber(document, "density", asset.Density);
            asset.FrictionCombine = ReadMode(document, "frictionCombine");
            asset.RestitutionCombine = ReadMode(document, "restitutionCombine");
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "friction" or "restitution" or "density" or "frictionCombine" or "restitutionCombine") && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

        public string ToJSON() => Document(withMeta: true).ToJsonString(JSONFile.Options) + "\r\n";

        public string ContentJSON() => Document(withMeta: false).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        private JsonObject Document(bool withMeta)
        {
            JsonObject document = new() { ["version"] = Version };
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = Meta?.DeepClone() ?? new JsonObject();
            document["friction"] = JSONNumber.Write(Friction);
            document["restitution"] = JSONNumber.Write(Restitution);
            document["density"] = JSONNumber.Write(Density);
            document["frictionCombine"] = ModeName(FrictionCombine);
            document["restitutionCombine"] = ModeName(RestitutionCombine);
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        public static string ModeName(PhysicsCombineMode mode) => mode switch
        {
            PhysicsCombineMode.Minimum => "minimum",
            PhysicsCombineMode.Multiply => "multiply",
            PhysicsCombineMode.Maximum => "maximum",
            _ => "average",
        };

        private static PhysicsCombineMode ReadMode(JsonObject document, string key)
        {
            if (document[key] is null)
                return PhysicsCombineMode.Average;
            string text = document[key] is JsonValue value && value.TryGetValue(out string? name) ? name ?? string.Empty : string.Empty;
            return text.ToLowerInvariant() switch
            {
                "average" => PhysicsCombineMode.Average,
                "minimum" or "min" => PhysicsCombineMode.Minimum,
                "multiply" => PhysicsCombineMode.Multiply,
                "maximum" or "max" => PhysicsCombineMode.Maximum,
                _ => throw new InvalidDataException($"Physics material \"{key}\" is average, minimum, multiply or maximum"),
            };
        }

        private static float ReadNumber(JsonObject document, string key, float fallback)
        {
            if (document[key] is not JsonNode node)
                return fallback;
            try
            {
                return JSONNumber.ReadSingle(node);
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                throw new InvalidDataException($"Physics material \"{key}\" needs a number");
            }
        }
    }

    // Builds .xpm assets into Library/Data/PhysicsMaterials/<guid>.xdf: one item with PMHD (layout version, friction,
    // restitution, density, friction combine, restitution combine), read by the engine's "physicsmaterial" resource type.
    public static class PhysicsMaterialAssets
    {
        public const string ItemKind = "physicsmaterial";
        public const string RawExtension = ".xrf";
        public const string ProcessedExtension = ".xdf";
        public const int LayoutVersion = 1;
        public const int HeaderSize = 24;

        public static readonly uint RawKind = ChunkTag.Make("XRF ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDF ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint HeaderChunk = ChunkTag.Make("PMHD");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        public static byte[] Header(PhysicsMaterialAsset asset)
        {
            byte[] header = new byte[HeaderSize];
            BitConverter.TryWriteBytes(header.AsSpan(0), LayoutVersion);
            BitConverter.TryWriteBytes(header.AsSpan(4), asset.Friction);
            BitConverter.TryWriteBytes(header.AsSpan(8), asset.Restitution);
            BitConverter.TryWriteBytes(header.AsSpan(12), asset.Density);
            BitConverter.TryWriteBytes(header.AsSpan(16), (uint)asset.FrictionCombine);
            BitConverter.TryWriteBytes(header.AsSpan(20), (uint)asset.RestitutionCombine);
            return header;
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "physicsmaterial.xpm";
            public int Version => 1;
            public string DataFolder => "PhysicsMaterials";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(PhysicsMaterialAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    PhysicsMaterialAsset asset = PhysicsMaterialAsset.Read(sourcePath);
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(asset.ContentJSON())));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                byte[] text = File.ReadAllBytes(sourcePath);
                try
                {
                    PhysicsMaterialAsset asset = PhysicsMaterialAsset.Parse(Encoding.UTF8.GetString(text));
                    if (asset.Problem() is { } problem)
                        throw new InvalidDataException(problem);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid physics material JSON: {e.Message}");
                }
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(SourceChunk, text) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "physicsmaterial.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    PhysicsMaterialAsset asset = PhysicsMaterialAsset.Parse(Encoding.UTF8.GetString(item.Chunks.First(c => c.Type == SourceChunk).Data));
                    items.Add(new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(HeaderChunk, Header(asset)) }));
                    if (asset.Restitution >= 0.5f)
                        tags.Add("@physics:bouncy");
                    if (asset.Friction <= 0.1f)
                        tags.Add("@physics:slippery");
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
