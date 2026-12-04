// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // One overridden setting of a profile: the setting's name and its value (1 to 4 floats; a bool is 0 or 1).
    public sealed class ProfileOverride
    {
        public ProfileOverride(string setting, params float[] value)
        {
            Setting = setting;
            Value = value.Length is >= 1 and <= 4 ? value : new float[] { value.Length > 0 ? value[0] : 0.0f };
        }

        public string Setting { get; }
        public float[] Value { get; set; }

        public ProfileOverride Clone() => new(Setting, (float[])Value.Clone());
    }

    // The overrides of one render feature type (its type id, e.g. "sample.ColorAdjust").
    public sealed class ProfileFeature
    {
        public ProfileFeature(string type) => Type = type;

        public string Type { get; }
        public List<ProfileOverride> Overrides { get; } = new();

        public ProfileOverride? Find(string setting) => Overrides.Find(o => o.Setting == setting);

        public ProfileFeature Clone()
        {
            ProfileFeature copy = new(Type);
            copy.Overrides.AddRange(Overrides.Select(o => o.Clone()));
            return copy;
        }
    }

    // A settings profile asset (.xpp): JSON with an embedded meta block and overrides of render feature settings by
    // feature type id and setting name. Volumes blend it over every instance of those types. Unknown top-level keys are
    // kept.
    public sealed class ProfileAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xpp";

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public List<ProfileFeature> Features { get; } = new();
        public JsonObject Extra { get; private set; } = new();

        public static bool IsProfile(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public int OverrideCount => Features.Sum(f => f.Overrides.Count);

        public ProfileFeature? Find(string type) => Features.Find(f => f.Type == type);

        public ProfileFeature GetOrAdd(string type)
        {
            if (Find(type) is { } feature)
                return feature;
            feature = new ProfileFeature(type);
            Features.Add(feature);
            return feature;
        }

        // Sets (or adds) an override.
        public void Set(string type, string setting, params float[] value)
        {
            ProfileFeature feature = GetOrAdd(type);
            if (feature.Find(setting) is { } entry)
                entry.Value = (float[])value.Clone();
            else
                feature.Overrides.Add(new ProfileOverride(setting, (float[])value.Clone()));
        }

        // Removes an override; a feature left without overrides is removed too.
        public bool Remove(string type, string setting)
        {
            if (Find(type) is not { } feature || feature.Overrides.RemoveAll(o => o.Setting == setting) == 0)
                return false;
            if (feature.Overrides.Count == 0)
                Features.Remove(feature);
            return true;
        }

        public ProfileAsset Clone()
        {
            ProfileAsset copy = new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Extra = Extra.DeepClone().AsObject() };
            copy.Features.AddRange(Features.Select(f => f.Clone()));
            return copy;
        }

        // Same content, ignoring the meta block.
        public bool SameAs(ProfileAsset other) => ContentJSON() == other.ContentJSON();

        public static ProfileAsset Read(string path) => Parse(File.ReadAllText(path));

        public static ProfileAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A profile is a JSON object");
            ProfileAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
            };
            if (asset.Version > CurrentVersion)
                throw new InvalidDataException($"Profile version {asset.Version} is newer than {CurrentVersion}");
            if (document["features"] is JsonObject features)
            {
                foreach ((string type, JsonNode? settings) in features)
                {
                    if (type.Length == 0 || settings is not JsonObject list)
                        throw new InvalidDataException($"Profile feature '{type}' needs an object of settings");
                    ProfileFeature feature = asset.GetOrAdd(type);
                    foreach ((string setting, JsonNode? value) in list)
                    {
                        if (setting.Length == 0)
                            throw new InvalidDataException($"Profile feature '{type}' has a setting without a name");
                        feature.Overrides.Add(new ProfileOverride(setting, ReadValue(type, setting, value)));
                    }
                }
            }
            else if (document["features"] is not null)
                throw new InvalidDataException("A profile's \"features\" is an object");
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "features") && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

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
            JsonObject features = new();
            foreach (ProfileFeature feature in Features)
            {
                JsonObject settings = new();
                foreach (ProfileOverride entry in feature.Overrides)
                    settings[entry.Setting] = WriteValue(entry.Value);
                features[feature.Type] = settings;
            }
            document["features"] = features;
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        private static JsonNode WriteValue(float[] value)
        {
            if (value.Length == 1)
                return JSONNumber.Write(value[0]);
            JsonArray array = new();
            foreach (float component in value)
                array.Add(JSONNumber.Write(component));
            return array;
        }

        private static float[] ReadValue(string type, string setting, JsonNode? node)
        {
            try
            {
                switch (node)
                {
                    case JsonValue value when value.TryGetValue(out bool flag):
                        return new[] { flag ? 1.0f : 0.0f };
                    case JsonValue value:
                        return new[] { JSONNumber.ReadSingle(value) };
                    case JsonArray array when array.Count is >= 1 and <= 4:
                        return array.Select(item => item is null ? 0.0f : JSONNumber.ReadSingle(item)).ToArray();
                }
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
            }
            throw new InvalidDataException($"Profile setting {type}.{setting} needs a number, a bool or 1 to 4 numbers");
        }
    }

    // Builds .xpp assets into Library/Data/Profiles/<guid>.xdp: one item with PFHD (layout version, override count), PFOV
    // (24-byte records: type and setting offsets into PFST, then 4 floats) and PFST (null-terminated UTF-8 strings), read
    // by the engine's "profile" resource type.
    public static class ProfileAssets
    {
        public const string ItemKind = "profile";
        public const string RawExtension = ".xpr";
        public const string ProcessedExtension = ".xdp";
        public const int LayoutVersion = 1;
        public const int RecordSize = 24;

        public static readonly uint RawKind = ChunkTag.Make("XPR ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDP ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint HeaderChunk = ChunkTag.Make("PFHD");
        public static readonly uint OverridesChunk = ChunkTag.Make("PFOV");
        public static readonly uint StringsChunk = ChunkTag.Make("PFST");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        // The PFHD, PFOV and PFST chunks of a profile.
        public static List<ChunkData> Chunks(ProfileAsset asset)
        {
            List<(string Type, string Setting, float[] Value)> entries = new();
            foreach (ProfileFeature feature in asset.Features)
                foreach (ProfileOverride entry in feature.Overrides)
                    entries.Add((feature.Type, entry.Setting, entry.Value));
            Dictionary<string, int> offsets = new(StringComparer.Ordinal);
            using MemoryStream strings = new();
            int StringOffset(string text)
            {
                if (offsets.TryGetValue(text, out int offset))
                    return offset;
                offset = (int)strings.Length;
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                strings.Write(bytes);
                strings.WriteByte(0);
                offsets[text] = offset;
                return offset;
            }
            byte[] records = new byte[entries.Count * RecordSize];
            for (int i = 0; i < entries.Count; i++)
            {
                Span<byte> record = records.AsSpan(i * RecordSize, RecordSize);
                BitConverter.TryWriteBytes(record, StringOffset(entries[i].Type));
                BitConverter.TryWriteBytes(record[4..], StringOffset(entries[i].Setting));
                for (int c = 0; c < 4; c++)
                    BitConverter.TryWriteBytes(record[(8 + c * 4)..], c < entries[i].Value.Length ? entries[i].Value[c] : 0.0f);
            }
            byte[] header = new byte[8];
            BitConverter.TryWriteBytes(header.AsSpan(0), LayoutVersion);
            BitConverter.TryWriteBytes(header.AsSpan(4), entries.Count);
            return new List<ChunkData> { new(HeaderChunk, header), new(OverridesChunk, records), new(StringsChunk, strings.ToArray()) };
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "profile.xpp";
            public int Version => 1;
            public string DataFolder => "Profiles";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(ProfileAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    ProfileAsset asset = ProfileAsset.Read(sourcePath);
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
                    ProfileAsset.Parse(Encoding.UTF8.GetString(text));
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid profile JSON: {e.Message}");
                }
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(SourceChunk, text) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "profile.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    ProfileAsset asset = ProfileAsset.Parse(Encoding.UTF8.GetString(item.Chunks.First(c => c.Type == SourceChunk).Data));
                    items.Add(new AssetDataItem(item.Kind, item.Path, Chunks(asset)));
                    foreach (ProfileFeature feature in asset.Features)
                        tags.Add("@profile:" + feature.Type.ToLowerInvariant());
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
