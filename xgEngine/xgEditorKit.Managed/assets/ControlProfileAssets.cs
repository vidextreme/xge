// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A control ID as the enum declares it: its name, earlier names ([ControlFormer]) and default paths ([Bind]).
    public sealed record ControlMember(string Name, IReadOnlyList<string> Formers, IReadOnlyList<string> Defaults);

    // What Sync changed: IDs added (with their defaults), entries renamed from a former name, and entries the enum no
    // longer has (kept until removed).
    public sealed class ControlSyncResult
    {
        public List<string> Added { get; } = new();
        public List<(string From, string To)> Renamed { get; } = new();
        public List<string> Orphans { get; } = new();

        public bool Changed => Added.Count > 0 || Renamed.Count > 0;
    }

    // A Control Profile asset (.xcc): JSON with an embedded meta block, the enum's full name and the bindings of each
    // control ID by member name. Unknown top-level keys are kept.
    public sealed class ControlProfileAsset
    {
        public const string Extension = ControlProfileFiles.Extension;

        public int Version { get; set; } = ControlProfileData.Version;
        public JsonObject? Meta { get; set; }
        public ControlProfileData Data { get; set; } = new();
        public JsonObject Extra { get; private set; } = new();

        public static bool IsControlProfile(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public ControlProfileAsset Clone() => new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Data = Data.Clone(), Extra = Extra.DeepClone().AsObject() };

        public bool SameAs(ControlProfileAsset other) => ContentJSON() == other.ContentJSON();

        public static ControlProfileAsset Read(string path) => Parse(File.ReadAllText(path));

        public static ControlProfileAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A control profile is a JSON object");
            ControlProfileAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : ControlProfileData.Version,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
            };
            if (asset.Version > ControlProfileData.Version)
                throw new InvalidDataException($"Control profile version {asset.Version} is newer than {ControlProfileData.Version}");
            if (document["controls"] is not null and not JsonObject)
                throw new InvalidDataException("A control profile's \"controls\" is an object");
            try
            {
                asset.Data = ControlProfileData.FromJSON(document);
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException($"Invalid control profile: {e.Message}");
            }
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "enum" or "controls") && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

        public string ToJSON() => Document(withMeta: true).ToJsonString(JSONFile.Options) + "\r\n";

        // The document without its meta block (the build hash, SameAs).
        public string ContentJSON() => Document(withMeta: false).ToJsonString(JSONFile.Options) + "\r\n";

        // The runtime form written into the built file.
        public string RuntimeJSON() => Data.ToJSON().ToJsonString();

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        private JsonObject Document(bool withMeta)
        {
            JsonObject data = Data.ToJSON();
            JsonObject document = new() { ["version"] = Version };
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = Meta?.DeepClone() ?? new JsonObject();
            document["enum"] = Data.EnumName;
            document["controls"] = data["controls"]?.DeepClone();
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        // Brings the entries in line with the enum: missing IDs are added with their [Bind] defaults, entries saved under
        // a former name are renamed in place, and entries the enum lacks are left alone (reported as orphans).
        public static ControlSyncResult Sync(ControlProfileData data, IReadOnlyList<ControlMember> members)
        {
            ControlSyncResult result = new();
            HashSet<string> names = new(members.Select(m => m.Name), StringComparer.Ordinal);
            foreach (ControlMember member in members)
            {
                if (data.Find(member.Name) is not null)
                    continue;
                int former = data.Controls.FindIndex(pair => member.Formers.Contains(pair.Key) && !names.Contains(pair.Key));
                if (former >= 0)
                {
                    string from = data.Controls[former].Key;
                    data.Controls[former] = new KeyValuePair<string, ControlEntry>(member.Name, data.Controls[former].Value);
                    result.Renamed.Add((from, member.Name));
                    continue;
                }
                ControlEntry entry = data.GetOrAdd(member.Name);
                foreach (string path in member.Defaults)
                    entry.Bindings.Add(ControlBinding.FromPath(path));
                result.Added.Add(member.Name);
            }
            foreach (var pair in data.Controls)
                if (!names.Contains(pair.Key))
                    result.Orphans.Add(pair.Key);
            return result;
        }

        // Problems the editor shows: unbound IDs, orphans, unreadable paths and processors.
        public static List<string> Problems(ControlProfileData data, IReadOnlyList<ControlMember>? members)
        {
            List<string> problems = new();
            HashSet<string>? names = members is null ? null : new(members.Select(m => m.Name), StringComparer.Ordinal);
            foreach (var (name, entry) in data.Controls)
            {
                if (names is not null && !names.Contains(name))
                    problems.Add($"{name} is not in {ShortName(data.EnumName)}");
                else if (entry.Bindings.Count == 0)
                    problems.Add($"{name} has no bindings");
                foreach (ControlBinding binding in entry.Bindings)
                {
                    if (binding.IsComposite)
                    {
                        if (binding.Parts.All(p => !ControlPath.TryParse(p, out _)))
                            problems.Add($"{name}: {binding.DisplayName} has no valid parts");
                    }
                    else if (!ControlPath.TryParse(binding.Path, out _))
                        problems.Add(binding.Path.Length == 0 ? $"{name}: a binding has no path" : $"{name}: \"{binding.Path}\" isn't a control path");
                    if (ControlBindingRuntime.ValidateProcessors(binding.Processors) is string error)
                        problems.Add($"{name}: {error}");
                }
            }
            return problems;
        }

        public static string ShortName(string fullName)
        {
            int dot = fullName.LastIndexOf('.');
            return dot >= 0 ? fullName[(dot + 1)..] : fullName;
        }
    }

    // Builds .xcc assets into Library/Data/Controls/<guid>.xdk: one item with a CCJS chunk (the runtime JSON, no meta),
    // read by ControlProfile<T>.Load.
    public static class ControlProfileAssets
    {
        public const string ItemKind = "controls";
        public const string RawExtension = ".xrk";
        public const string ProcessedExtension = "." + ControlProfileFiles.DataExtension;

        public static readonly uint RawKind = ChunkTag.Make("XRK ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDK ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint JSONChunk = ChunkTag.Make(ControlProfileFiles.JSONChunkName);

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "controls.xcc";
            public int Version => 2;
            public string DataFolder => "Controls";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(ControlProfileAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    ControlProfileAsset asset = ControlProfileAsset.Read(sourcePath);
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
                    ControlProfileAsset.Parse(Encoding.UTF8.GetString(text));
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid control profile JSON: {e.Message}");
                }
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(SourceChunk, text) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "controls.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    ControlProfileAsset asset = ControlProfileAsset.Parse(Encoding.UTF8.GetString(item.Chunks.First(c => c.Type == SourceChunk).Data));
                    items.Add(new AssetDataItem(item.Kind, item.Path, new List<ChunkData> { new(JSONChunk, Encoding.UTF8.GetBytes(asset.RuntimeJSON())) }));
                    if (asset.Data.EnumName.Length > 0)
                        tags.Add("@controls:" + ControlProfileAsset.ShortName(asset.Data.EnumName).ToLowerInvariant());
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
