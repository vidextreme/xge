// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // What the two Choreo asset files share: JSON with a version, an embedded meta block and unknown top-level keys kept.
    internal static class ChoreoDocument
    {
        public static JsonObject Parse(string json, int newest, string what, out int version, out JsonObject? meta)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('\uFEFF'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException($"A {what} is a JSON object");
            version = document["version"] is JsonValue value && value.TryGetValue(out int number) ? number : newest;
            if (version > newest)
                throw new InvalidDataException($"{what} version {version} is newer than {newest}");
            meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject;
            return document;
        }

        public static JsonObject ExtraOf(JsonObject document, JsonObject known)
        {
            JsonObject extra = new();
            foreach ((string key, JsonNode? value) in document)
                if (key != "version" && key != AssetMetaStore.EmbeddedKey && key is not ("signals" or "whilePlaying") && !known.ContainsKey(key))
                    extra[key] = value?.DeepClone();
            return extra;
        }

        public static string Write(int version, JsonObject? meta, bool withMeta, JsonObject data, JsonObject extra)
        {
            JsonObject document = new() { ["version"] = version };
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = meta?.DeepClone() ?? new JsonObject();
            foreach ((string key, JsonNode? value) in data)
                document[key] = value?.DeepClone();
            foreach ((string key, JsonNode? value) in extra)
                document[key] = value?.DeepClone();
            return document.ToJsonString(JSONFile.Options) + "\r\n";
        }
    }

    // A Choreo Graph (.xcg).
    public sealed class ChoreoGraphAsset
    {
        public const string Extension = ChoreoFiles.GraphExtension;

        public int Version { get; set; } = ChoreoGraphData.CurrentVersion;
        public JsonObject? Meta { get; set; }
        public ChoreoGraphData Data { get; set; } = new();
        public JsonObject Extra { get; private set; } = new();

        public static bool IsChoreoGraph(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public ChoreoGraphAsset Clone() => new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Data = Data.Clone(), Extra = Extra.DeepClone().AsObject() };

        public static ChoreoGraphAsset Read(string path) => Parse(File.ReadAllText(path));

        public static ChoreoGraphAsset Parse(string json)
        {
            JsonObject document = ChoreoDocument.Parse(json, ChoreoGraphData.CurrentVersion, "Choreo Graph", out int version, out JsonObject? meta);
            try
            {
                ChoreoGraphData data = ChoreoGraphData.FromJSON(document);
                return new ChoreoGraphAsset { Version = version, Meta = meta, Data = data, Extra = ChoreoDocument.ExtraOf(document, data.ToJSON()) };
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException($"Invalid Choreo Graph: {e.Message}");
            }
        }

        public string ToJSON() => ChoreoDocument.Write(Version, Meta, true, Data.ToJSON(), Extra);

        // The document without its meta block (undo, unsaved changes).
        public string ContentJSON() => ChoreoDocument.Write(Version, null, false, Data.ToJSON(), Extra);

        // What the game reads. name shows in its Console messages.
        public static string RuntimeJSON(ChoreoGraphData data, string name)
        {
            JsonObject json = data.ToJSON(true);
            json["name"] = name;
            return json.ToJsonString();
        }

        // The Step assets it uses.
        public IEnumerable<string> StepAssets() => Data.Nodes.Where(n => n.Asset.Length > 0).Select(n => n.Asset).Distinct();

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());
    }

    // A Step asset (.xct): one Step type with its values.
    public sealed class ChoreoStepAsset
    {
        public const string Extension = ChoreoFiles.StepExtension;
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public ChoreoStepData Data { get; set; } = new();
        public JsonObject Extra { get; private set; } = new();

        public static bool IsStep(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public ChoreoStepAsset Clone() => new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Data = ChoreoStepData.FromJSON(Data.ToJSON()), Extra = Extra.DeepClone().AsObject() };

        public static ChoreoStepAsset Read(string path) => Parse(File.ReadAllText(path));

        public static ChoreoStepAsset Parse(string json)
        {
            JsonObject document = ChoreoDocument.Parse(json, CurrentVersion, "Step asset", out int version, out JsonObject? meta);
            ChoreoStepData data = ChoreoStepData.FromJSON(document);
            return new ChoreoStepAsset { Version = version, Meta = meta, Data = data, Extra = ChoreoDocument.ExtraOf(document, data.ToJSON()) };
        }

        public string ToJSON() => ChoreoDocument.Write(Version, Meta, true, Data.ToJSON(), Extra);
        public string ContentJSON() => ChoreoDocument.Write(Version, null, false, Data.ToJSON(), Extra);
        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());
    }

    // Builds .xcg into Library/Data/ChoreoGraphs/<guid>.xdg and .xct into Library/Data/Steps/<guid>.xdj: one item with the
    // JSON the game reads (no meta, positions, notes or comments).
    public static class ChoreoAssets
    {
        public const string GraphItemKind = "choreograph";
        public const string StepItemKind = "step";

        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint JSONChunk = ChunkTag.Make(ChoreoFiles.JSONChunkName);

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer("choreograph.xcg", "ChoreoGraphs", ChoreoFiles.GraphExtension, ".xrg", "XRG ", "." + ChoreoFiles.GraphDataExtension, GraphItemKind,
                path =>
                {
                    ChoreoGraphAsset asset = ChoreoGraphAsset.Read(path);
                    return ChoreoGraphAsset.RuntimeJSON(asset.Data, Path.GetFileNameWithoutExtension(path));
                }));
            pipeline.Register(new Processor("choreograph.pack", ".xrg", "." + ChoreoFiles.GraphDataExtension, "XDG "));
            pipeline.Register(new Importer("step.xct", "Steps", ChoreoFiles.StepExtension, ".xrj", "XRJ ", "." + ChoreoFiles.StepDataExtension, StepItemKind,
                path => ChoreoStepAsset.Read(path).Data.ToJSON().ToJsonString()));
            pipeline.Register(new Processor("step.pack", ".xrj", "." + ChoreoFiles.StepDataExtension, "XDJ "));
        }

        private sealed class Importer : IAssetImporter
        {
            private readonly string _source;
            private readonly string _raw;
            private readonly uint _rawKind;
            private readonly string _item;
            private readonly Func<string, string> _pack;

            public Importer(string id, string folder, string source, string raw, string rawKind, string data, string item, Func<string, string> pack)
            {
                Id = id;
                DataFolder = folder;
                DataExtension = data;
                _source = source;
                _raw = raw;
                _rawKind = ChunkTag.Make(rawKind);
                _item = item;
                _pack = pack;
            }

            public string Id { get; }
            public int Version => 1;
            public string DataFolder { get; }
            public string DataExtension { get; }

            public bool Accepts(string extension) => extension.Equals(_source, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(_pack(sourcePath))));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                string packed;
                try
                {
                    packed = _pack(sourcePath);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid JSON: {e.Message}");
                }
                AssetDataItem item = new(_item, string.Empty, new List<ChunkData> { new(SourceChunk, Encoding.UTF8.GetBytes(packed)) });
                return new[] { new AssetDataFile(_raw, _rawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            private readonly string _raw;
            private readonly string _data;
            private readonly uint _kind;

            public Processor(string id, string raw, string data, string kind)
            {
                Id = id;
                _raw = raw;
                _data = data;
                _kind = ChunkTag.Make(kind);
            }

            public string Id { get; }
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(_raw, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings) => new(_data, _kind,
                raw.Items.Select(item => new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(JSONChunk, item.Chunks.First(c => c.Type == SourceChunk).Data) })).ToList(),
                Tags: new List<string>());
        }
    }
}
