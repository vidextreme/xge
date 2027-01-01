// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // The runtime form of a scene: what the player needs to re-create its actors, without the editor-only data (groups,
    // hidden/locked flags, icons, scene-local ids, unknown keys). Actors are parents first; Parent is the index of an
    // earlier actor or -1. Composition overrides aren't carried yet (SkippedOverrides counts them).
    public sealed class SceneData
    {
        public List<JsonObject> Actors { get; } = new();
        // The Scene Settings; empty for prefabs and scenes without a pipeline or a mood.
        public SceneRenderSettings Settings { get; private set; }
        // Empty for prefabs and scenes without a Dispatch Graph.
        public DispatchSceneGraph Graph { get; private set; }
        public int ComponentCount { get; private set; }
        public int SkippedOverrides { get; private set; }

        // Throws InvalidDataException when the scene can't load as is (SceneAsset.Ordered problems, or a prefab instance
        // that can't resolve). Prefab instances become the actors they resolve to (library = the project's prefabs).
        public static SceneData FromAsset(SceneAsset asset, PrefabLibrary? library = null)
        {
            List<string> errors = new();
            List<SceneActorAsset> ordered = asset.Ordered(errors);
            if (errors.Count > 0)
                throw new InvalidDataException(string.Join("; ", errors));
            SceneData data = FromActors(PrefabFlatten.ExpandInstances(ordered, library));
            if (asset.Settings.IsUsed)
                data.Settings = asset.Settings.ToRuntime();
            data.Graph = asset.Settings.ToRuntimeGraph();
            return data;
        }

        // From actors ordered parents first, with scene-local ids; references to them become "#<index>".
        public static SceneData FromActors(List<SceneActorAsset> ordered)
        {
            Dictionary<string, int> indices = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ordered.Count; i++)
                indices[ordered[i].Id] = i;
            SceneData data = new();
            foreach (SceneActorAsset actor in ordered)
            {
                JsonObject json = new()
                {
                    ["name"] = actor.Name,
                    ["parent"] = actor.Parent.Length > 0 ? indices[actor.Parent] : -1,
                };
                if (!actor.Active)
                    json["active"] = false;
                ActorTree.WriteTraits(json, actor.Traits, actor.Layer);
                if (actor.HasTransform)
                    json["transform"] = new JsonObject
                    {
                        ["position"] = Floats(actor.Position),
                        ["rotation"] = Floats(actor.Rotation),
                        ["scale"] = Floats(actor.Scale),
                    };
                JsonArray components = new();
                foreach (SceneComponentAsset component in actor.Components)
                {
                    JsonNode fields = component.Fields.DeepClone();
                    ActorRef.MapIds(fields, value => value.TryGetValue(out string? local) && indices.TryGetValue(local, out int index) ? JsonValue.Create($"#{index}") : null);
                    JsonObject entry = new() { ["type"] = ComponentTypeKeys.Current(component.Type), ["fields"] = fields };
                    if (component.Data.Count > 0)
                        entry["data"] = new JsonArray(component.Data.Select(d => (JsonNode)d.DeepClone()).ToArray());
                    components.Add(entry);
                    data.ComponentCount++;
                }
                json["components"] = components;
                data.SkippedOverrides += actor.Compositions.Count;
                data.Actors.Add(json);
            }
            return data;
        }

        public string ToJSON() => new JsonArray(Actors.Select(a => (JsonNode)a.DeepClone()).ToArray()).ToJsonString();

        private static JsonArray Floats(float[] values) => new(values.Select(v => JSONNumber.Write(v)).ToArray());
    }

    // Builds .xcs scenes into Library/Data/Scenes/<guid>.xds: one item with SCHD (layout version, actor count,
    // component count, skipped composition overrides), SCAC (the SceneData actors as UTF-8 JSON) and, when the scene has a
    // pipeline or a mood, SCST (a SceneRenderSettings), and when it has a Dispatch Graph, SCDG (a DispatchSceneGraph), read by the
    // runtime SceneLoader (xgSharedKit.Managed). The importer flattens prefab instances (it can read the project's
    // prefabs; the processor can't), so the raw file already holds the packed chunks.
    public static class SceneDataAssets
    {
        public const string ItemKind = "scene";
        public const string RawExtension = ".xrs";
        public const string ProcessedExtension = ".xds";
        public const int LayoutVersion = 1;
        public const int HeaderSize = 16;

        public static readonly uint RawKind = ChunkTag.Make("XRS ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDS ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint HeaderChunk = ChunkTag.Make("SCHD");
        public static readonly uint ActorsChunk = ChunkTag.Make("SCAC");
        public static readonly uint SettingsChunk = ChunkTag.Make("SCST");
        public static readonly uint GraphChunk = ChunkTag.Make("SCDG");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        public static List<ChunkData> Pack(SceneData data)
        {
            byte[] header = new byte[HeaderSize];
            BitConverter.TryWriteBytes(header.AsSpan(0), LayoutVersion);
            BitConverter.TryWriteBytes(header.AsSpan(4), data.Actors.Count);
            BitConverter.TryWriteBytes(header.AsSpan(8), data.ComponentCount);
            BitConverter.TryWriteBytes(header.AsSpan(12), data.SkippedOverrides);
            List<ChunkData> chunks = new() { new(HeaderChunk, header), new(ActorsChunk, Encoding.UTF8.GetBytes(data.ToJSON())) };
            if (!data.Settings.IsEmpty)
            {
                SceneRenderSettings settings = data.Settings;
                chunks.Add(new(SettingsChunk, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<SceneRenderSettings>(in settings)).ToArray()));
            }
            if (!data.Graph.Graph.IsZero)
            {
                DispatchSceneGraph graph = data.Graph;
                chunks.Add(new(GraphChunk, System.Runtime.InteropServices.MemoryMarshal.AsBytes(new ReadOnlySpan<DispatchSceneGraph>(in graph)).ToArray()));
            }
            return chunks;
        }

        private static SceneAsset ParseScene(string text)
        {
            try
            {
                return SceneAsset.Parse(text);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"Invalid scene JSON: {e.Message}");
            }
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "scene.xcs";
            public int Version => 2;
            public string DataFolder => "Scenes";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(SceneAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    SceneAsset asset = SceneAsset.Read(sourcePath);
                    PrefabSources? sources = PrefabSources.For(sourcePath);
                    sources?.Refresh();
                    string deps = sources?.DependencyHash(PrefabFlatten.InstanceGuids(asset)) ?? string.Empty;
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(asset.ContentJSON() + "|" + deps)));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                byte[] text = File.ReadAllBytes(sourcePath);
                PrefabSources? sources = PrefabSources.For(sourcePath);
                sources?.Refresh();
                SceneData data = SceneData.FromAsset(ParseScene(Encoding.UTF8.GetString(text)), sources?.Library());
                AssetDataItem item = new(ItemKind, string.Empty, Pack(data));
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "scene.pack";
            public int Version => 2;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    if (item.Chunks.FirstOrDefault(c => c.Type == SourceChunk) is ChunkData source)
                        items.Add(new AssetDataItem(item.Kind, item.Path, Pack(SceneData.FromAsset(ParseScene(Encoding.UTF8.GetString(source.Data))))));
                    else
                        items.Add(new AssetDataItem(item.Kind, item.Path, item.Chunks));
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items);
            }
        }
    }
}
