// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A render texture asset (.xrt): JSON with an embedded meta block, the size of its colour target and when it's
    // rendered. A camera whose Target is RenderTexture draws into it; materials and the UI sample it like a texture.
    // Unknown top-level keys are kept.
    public sealed class RenderTextureAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xrt";
        public const int MaxSize = 8192;
        public const int DefaultSize = 512;

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public int Width { get; set; } = DefaultSize;
        public int Height { get; set; } = DefaultSize;
        public RenderTextureUpdate Update { get; set; } = RenderTextureUpdate.WhenRead;
        public JsonObject Extra { get; private set; } = new();

        public static bool IsRenderTexture(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public RenderTextureAsset Clone() => new()
        {
            Version = Version,
            Meta = Meta?.DeepClone().AsObject(),
            Width = Width,
            Height = Height,
            Update = Update,
            Extra = Extra.DeepClone().AsObject(),
        };

        // Same content, ignoring the meta block.
        public bool SameAs(RenderTextureAsset other) => ContentJSON() == other.ContentJSON();

        // Colour target bytes (RGBA8).
        public long ByteSize => (long)Width * Height * 4;

        public static RenderTextureAsset Read(string path) => Parse(File.ReadAllText(path));

        public static RenderTextureAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A render texture is a JSON object");
            RenderTextureAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
                Width = Size(document["width"]),
                Height = Size(document["height"]),
                Update = ParseUpdate(Text(document["update"])),
            };
            if (asset.Version > CurrentVersion)
                throw new InvalidDataException($"Render texture version {asset.Version} is newer than {CurrentVersion}");
            string format = Text(document["format"]);
            if (format.Length > 0 && format != "rgba8srgb")
                throw new InvalidDataException($"Unknown render texture format '{format}' (rgba8srgb)");
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "width" or "height" or "format" or "update") && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

        public static int ClampSize(int size) => Math.Clamp(size, 1, MaxSize);

        public static RenderTextureUpdate ParseUpdate(string text) => text.ToLowerInvariant() switch
        {
            "everyframe" => RenderTextureUpdate.EveryFrame,
            "once" => RenderTextureUpdate.Once,
            _ => RenderTextureUpdate.WhenRead,
        };

        public static string UpdateKey(RenderTextureUpdate update) => update switch
        {
            RenderTextureUpdate.EveryFrame => "everyFrame",
            RenderTextureUpdate.Once => "once",
            _ => "whenRead",
        };

        public static string UpdateLabel(RenderTextureUpdate update) => update switch
        {
            RenderTextureUpdate.EveryFrame => "Every Frame",
            RenderTextureUpdate.Once => "Once",
            _ => "When Read",
        };

        public string ToJSON() => Document(withMeta: true).ToJsonString(JSONFile.Options) + "\r\n";

        // The document without its meta block (the build hash, SameAs).
        public string ContentJSON() => Document(withMeta: false).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        private JsonObject Document(bool withMeta)
        {
            JsonObject document = new();
            document["version"] = Version;
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = Meta?.DeepClone() ?? new JsonObject();
            document["width"] = ClampSize(Width);
            document["height"] = ClampSize(Height);
            document["format"] = "rgba8srgb";
            document["update"] = UpdateKey(Update);
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        private static int Size(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out int size) ? ClampSize(size) : DefaultSize;

        private static string Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
    }

    // Builds .xrt assets into Library/Data/RenderTextures/<guid>.xdr: one item with an RTHD chunk (width, height, format
    // 0 = RGBA8 sRGB, update mode, flags, layout version), read by the engine's texture resource type.
    public static class RenderTextureAssets
    {
        public const string ItemKind = "rendertexture";
        public const string RawExtension = ".xrr";
        public const string ProcessedExtension = ".xdr";
        public const int LayoutVersion = 1;

        public static readonly uint RawKind = ChunkTag.Make("XRR ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDR ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint HeaderChunk = ChunkTag.Make("RTHD");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        public static byte[] Header(RenderTextureAsset asset)
        {
            byte[] bytes = new byte[24];
            BitConverter.TryWriteBytes(bytes.AsSpan(0), RenderTextureAsset.ClampSize(asset.Width));
            BitConverter.TryWriteBytes(bytes.AsSpan(4), RenderTextureAsset.ClampSize(asset.Height));
            BitConverter.TryWriteBytes(bytes.AsSpan(8), 0);
            BitConverter.TryWriteBytes(bytes.AsSpan(12), (uint)asset.Update);
            BitConverter.TryWriteBytes(bytes.AsSpan(16), 0);
            BitConverter.TryWriteBytes(bytes.AsSpan(20), LayoutVersion);
            return bytes;
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "rendertexture.xrt";
            public int Version => 1;
            public string DataFolder => "RenderTextures";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(RenderTextureAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    RenderTextureAsset asset = RenderTextureAsset.Read(sourcePath);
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
                    RenderTextureAsset.Parse(Encoding.UTF8.GetString(text));
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid render texture JSON: {e.Message}");
                }
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(SourceChunk, text) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "rendertexture.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    RenderTextureAsset asset = RenderTextureAsset.Parse(Encoding.UTF8.GetString(item.Chunks.First(c => c.Type == SourceChunk).Data));
                    items.Add(new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(HeaderChunk, Header(asset)) }));
                    tags.Add($"@rendertexture:{RenderTextureAsset.ClampSize(asset.Width)}x{RenderTextureAsset.ClampSize(asset.Height)}");
                    tags.Add("@rendertexture:" + RenderTextureAsset.UpdateKey(asset.Update).ToLowerInvariant());
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
