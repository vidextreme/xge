// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A Dispatch Graph asset (.xgx): JSON with an embedded meta block and the groups functions run in
    // (DispatchProjectSettings). The project has a default one and a scene can name another. Unknown top-level keys are kept.
    public sealed class DispatchGraphAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xgx";

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public DispatchProjectSettings Groups { get; set; } = new();
        public JsonObject Extra { get; private set; } = new();

        public static bool IsDispatchGraph(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public DispatchGraphAsset Clone() => Parse(ToJSON());

        // Same content, ignoring the meta block.
        public bool SameAs(DispatchGraphAsset other) => ContentJSON() == other.ContentJSON();

        public static DispatchGraphAsset Read(string path) => Parse(File.ReadAllText(path));

        public static DispatchGraphAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('\uFEFF'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A Dispatch Graph is a JSON object");
            DispatchGraphAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
                Groups = DispatchProjectSettings.FromJSON(document),
            };
            if (asset.Version > CurrentVersion)
                throw new InvalidDataException($"Dispatch Graph version {asset.Version} is newer than {CurrentVersion}");
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or DispatchProjectSettings.BeforePhysicsKey or DispatchProjectSettings.AfterPhysicsKey) && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

        public string ToJSON() => Document(true).ToJsonString(JSONFile.Options) + "\r\n";

        public string ContentJSON() => Document(false).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        private JsonObject Document(bool withMeta)
        {
            JsonObject document = new() { ["version"] = Version };
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = Meta?.DeepClone() ?? new JsonObject();
            Groups.WriteTo(document);
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }
    }

    // Builds .xgx assets into Library/Data/DispatchGraphs/<guid>.xdx: one item with DGGR, the groups table as JSON text and
    // the graph's "Name" for messages, read by the engine's DispatchGraph.
    public static class DispatchGraphAssets
    {
        public const string ItemKind = "dispatchgraph";
        public const string RawExtension = ".xrx";
        public const string ProcessedExtension = ".xdx";

        public static readonly uint RawKind = ChunkTag.Make("XRX ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDX ");
        public static readonly uint GroupsChunk = ChunkTag.Make("DGGR");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        public static List<ChunkData> Chunks(DispatchGraphAsset asset, string name)
        {
            JsonObject table = asset.Groups.ToConfigTable();
            table["Name"] = name;
            return new List<ChunkData> { new(GroupsChunk, Encoding.UTF8.GetBytes(table.ToJsonString())) };
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "dispatchgraph.xgx";
            public int Version => 1;
            public string DataFolder => "DispatchGraphs";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(DispatchGraphAsset.Extension, StringComparison.OrdinalIgnoreCase);

            // With the name, which the built file holds.
            public string? HashSource(string sourcePath)
            {
                try
                {
                    string text = Path.GetFileNameWithoutExtension(sourcePath) + "|" + DispatchGraphAsset.Read(sourcePath).ContentJSON();
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(text)));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                DispatchGraphAsset asset;
                try
                {
                    asset = DispatchGraphAsset.Read(sourcePath);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid Dispatch Graph JSON: {e.Message}");
                }
                if (asset.Groups.Problem() is { } problem)
                    throw new InvalidDataException(problem);
                AssetDataItem item = new(ItemKind, string.Empty, Chunks(asset, Path.GetFileNameWithoutExtension(sourcePath)));
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "dispatchgraph.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings) => new(ProcessedExtension, ProcessedKind, raw.Items);
        }
    }
}
