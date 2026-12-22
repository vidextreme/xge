// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // How much sound gets through a material: the share of its energy per band, 0..1.
    public readonly record struct AcousticPreset(string Name, float Low, float Mid, float High)
    {
        public bool Matches(float[] transmission) => transmission[0] == Low && transmission[1] == Mid && transmission[2] == High;

        public static IReadOnlyList<AcousticPreset> All { get; } = new AcousticPreset[]
        {
            new("Generic", 0.1f, 0.05f, 0.03f),
            new("Brick", 0.015f, 0.015f, 0.015f),
            new("Concrete", 0.015f, 0.002f, 0.001f),
            new("Ceramic", 0.06f, 0.044f, 0.011f),
            new("Gravel", 0.031f, 0.012f, 0.008f),
            new("Carpet", 0.02f, 0.005f, 0.003f),
            new("Glass", 0.06f, 0.044f, 0.011f),
            new("Plaster", 0.056f, 0.056f, 0.004f),
            new("Wood", 0.07f, 0.014f, 0.005f),
            new("Metal", 0.2f, 0.025f, 0.01f),
            new("Rock", 0.015f, 0.002f, 0.001f),
        };

        public static AcousticPreset? Find(string name)
        {
            foreach (AcousticPreset preset in All)
                if (preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return preset;
            return null;
        }
    }

    // A physics material (.xpm): JSON with an embedded meta. Friction and restitution (0..1, restitution = bounciness),
    // density (kg/m^3), how friction and restitution combine with the other collider's material, and how much sound gets
    // through ("acoustics"; Generic when missing). Unknown top-level keys are kept.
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
        // Low, mid, high.
        public float[] Transmission { get; private set; } = { AcousticPreset.All[0].Low, AcousticPreset.All[0].Mid, AcousticPreset.All[0].High };
        public JsonObject Extra { get; private set; } = new();

        private string _preset = string.Empty;

        // The preset whose values these are (the one that was picked, where two are alike), or "" for other values.
        // Setting it fills the values.
        public string Preset
        {
            get
            {
                if (AcousticPreset.Find(_preset) is { } picked && picked.Matches(Transmission))
                    return picked.Name;
                foreach (AcousticPreset preset in AcousticPreset.All)
                    if (preset.Matches(Transmission))
                        return preset.Name;
                return string.Empty;
            }
            set
            {
                if (AcousticPreset.Find(value) is not { } preset)
                    return;
                _preset = preset.Name;
                Transmission = new[] { preset.Low, preset.Mid, preset.High };
            }
        }

        public void CopyAcoustics(PhysicsMaterialAsset from)
        {
            _preset = from._preset;
            Transmission = (float[])from.Transmission.Clone();
        }

        public static bool IsPhysicsMaterial(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public PhysicsMaterialAsset Clone() => new()
        {
            _preset = _preset,
            Transmission = (float[])Transmission.Clone(),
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
            if (Transmission.Any(t => !float.IsFinite(t) || t < 0.0f || t > 1.0f))
                return "Transmission must be between 0 and 1";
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
            ReadAcoustics(document["acoustics"], asset);
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "friction" or "restitution" or "density" or "frictionCombine" or "restitutionCombine" or "acoustics") && key != AssetMetaStore.EmbeddedKey)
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
            JsonObject acoustics = new();
            if (Preset is { Length: > 0 } preset)
                acoustics["preset"] = preset;
            acoustics["transmission"] = new JsonArray(Transmission.Select(t => (JsonNode?)JSONNumber.Write(t)).ToArray());
            document["acoustics"] = acoustics;
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        // A preset alone gives its values; "transmission" gives them as [low, mid, high].
        private static void ReadAcoustics(JsonNode? node, PhysicsMaterialAsset asset)
        {
            if (node is null)
                return;
            if (node is not JsonObject acoustics)
                throw new InvalidDataException("Physics material \"acoustics\" is an object");
            if (acoustics["preset"] is JsonValue name && name.TryGetValue(out string? preset))
                asset.Preset = preset ?? string.Empty;
            if (acoustics["transmission"] is not JsonNode values)
                return;
            if (values is not JsonArray { Count: 3 } bands)
                throw new InvalidDataException("Physics material \"transmission\" is three numbers: low, mid, high");
            try
            {
                asset.Transmission = bands.Select(b => JSONNumber.ReadSingle(b!)).ToArray();
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or NullReferenceException)
            {
                throw new InvalidDataException("Physics material \"transmission\" is three numbers: low, mid, high");
            }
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
    // restitution, density, friction combine, restitution combine, transmission low, mid, high), read by the engine's "physicsmaterial" resource type.
    public static class PhysicsMaterialAssets
    {
        public const string ItemKind = "physicsmaterial";
        public const string RawExtension = ".xrf";
        public const string ProcessedExtension = ".xdf";
        public const int LayoutVersion = 2;
        public const int HeaderSize = 36;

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
            for (int band = 0; band < 3; band++)
                BitConverter.TryWriteBytes(header.AsSpan(24 + band * 4), asset.Transmission[band]);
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
            public int Version => 2;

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
