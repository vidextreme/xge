// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // The .xcf files of a project's Assets folder by GUID, for builds on worker threads: each file is read again only
    // when its write time or size changes. Library() gives a resolver library over them; DependencyHash ties a build
    // to the content of every prefab it uses, so editing a base or nested prefab rebuilds what contains it.
    public sealed class PrefabSources
    {
        private sealed record Source(string Path, string Guid, string Name, DateTime Modified, long Size, string Hash, PrefabAsset? Asset);

        private static readonly Dictionary<string, PrefabSources> _byFolder = new(StringComparer.OrdinalIgnoreCase);

        private readonly object _lock = new();
        private readonly string _folder;
        private Dictionary<string, Source> _byPath = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, Source> _byGuid = new(StringComparer.OrdinalIgnoreCase);

        private PrefabSources(string folder) => _folder = folder;

        // The index of the Assets folder that holds sourcePath (null when it isn't under one).
        public static PrefabSources? For(string sourcePath)
        {
            string? folder = AssetsFolderOf(sourcePath);
            if (folder is null)
                return null;
            lock (_byFolder)
            {
                if (!_byFolder.TryGetValue(folder, out PrefabSources? sources))
                    _byFolder[folder] = sources = new PrefabSources(folder);
                return sources;
            }
        }

        public static string? AssetsFolderOf(string path)
        {
            for (DirectoryInfo? dir = new FileInfo(path).Directory; dir is not null; dir = dir.Parent)
                if (dir.Name.Equals("Assets", StringComparison.OrdinalIgnoreCase))
                    return dir.FullName;
            return null;
        }

        // Rescans the folder; call once per build.
        public void Refresh()
        {
            lock (_lock)
            {
                Dictionary<string, Source> byPath = new(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, Source> byGuid = new(StringComparer.OrdinalIgnoreCase);
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(_folder, "*" + PrefabAsset.Extension, SearchOption.AllDirectories).ToList();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    files = Array.Empty<string>();
                }
                foreach (string file in files)
                {
                    FileInfo info = new(file);
                    if (!_byPath.TryGetValue(file, out Source? source) || source.Modified != info.LastWriteTimeUtc || source.Size != info.Length)
                        source = Read(file, info);
                    if (source is null)
                        continue;
                    byPath[file] = source;
                    if (source.Guid.Length > 0)
                        byGuid[source.Guid] = source;
                }
                _byPath = byPath;
                _byGuid = byGuid;
            }
        }

        private static Source? Read(string file, FileInfo info)
        {
            try
            {
                PrefabAsset asset = PrefabAsset.Read(file);
                string hash = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(asset.ContentJSON())));
                return new Source(file, asset.Guid, Path.GetFileNameWithoutExtension(file), info.LastWriteTimeUtc, info.Length, hash, asset);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                return new Source(file, string.Empty, Path.GetFileNameWithoutExtension(file), info.LastWriteTimeUtc, info.Length, string.Empty, null);
            }
        }

        // A resolver library over the indexed prefabs (clones, so a build can't change the index).
        public PrefabLibrary Library()
        {
            lock (_lock)
            {
                Dictionary<string, Source> byGuid = _byGuid;
                return new PrefabLibrary
                {
                    Loader = guid => byGuid.TryGetValue(guid, out Source? source) ? (source.Name, source.Asset?.Clone()) : null,
                };
            }
        }

        // A hash of every prefab reachable from guids (base chains and nested prefabs), missing ones included.
        public string DependencyHash(IEnumerable<string> guids)
        {
            lock (_lock)
            {
                SortedDictionary<string, string> seen = new(StringComparer.OrdinalIgnoreCase);
                Stack<string> open = new(guids);
                while (open.Count > 0)
                {
                    string guid = open.Pop().ToLowerInvariant();
                    if (seen.ContainsKey(guid))
                        continue;
                    if (!_byGuid.TryGetValue(guid, out Source? source) || source.Asset is null)
                    {
                        seen[guid] = "missing";
                        continue;
                    }
                    seen[guid] = source.Hash;
                    foreach (string next in source.Asset.Dependencies())
                        open.Push(next);
                }
                return string.Join(";", seen.Select(p => $"{p.Key}:{p.Value}"));
            }
        }
    }

    // Turns resolved prefabs into plain actors for builds: the runtime has no prefab layers, so a prefab or a scene's
    // instance becomes the actors it resolves to.
    public static class PrefabFlatten
    {
        // References inside a resolved prefab point at prefab-local paths; nested prefabs' own references get their
        // instance's prefix, so every reference names a full path in the resolved tree.
        public static void Normalize(PrefabResolved resolved)
        {
            foreach (PrefabResolvedActor actor in resolved.Actors)
            {
                string prefix = actor.Instance.Length > 0 ? actor.Instance + "/" : string.Empty;
                JsonNode? Map(JsonValue value)
                {
                    if (!value.TryGetValue(out string? local))
                        return value.DeepClone();
                    if (prefix.Length > 0 && resolved.Find(prefix + local) is not null)
                        return JsonValue.Create(prefix + local);
                    return JsonValue.Create(local);
                }
                foreach (SceneComponentAsset component in actor.Actor.Components)
                {
                    ActorRef.MapIds(component.Fields, Map);
                    foreach (JsonObject data in component.Data)
                        ActorRef.MapIds(data, Map);
                }
            }
        }

        // The scene-local id of an instance's actor: the instance's own id for the root, an added actor's own id, else
        // PrefabLink.MemberId of the instance and the actor's path.
        public static string SceneIdOf(string instanceId, PrefabResolved resolved, PrefabResolvedActor actor)
        {
            if (string.Equals(actor.Path, resolved.Root, StringComparison.OrdinalIgnoreCase))
                return instanceId;
            if (!actor.Path.Contains('/') && actor.Layer == PrefabLayer.Instance && actor.Prefab.Length == 0)
                return actor.Path;
            return PrefabLink.MemberId(instanceId, actor.Path);
        }

        // The live actors (no placeholders) as scene actors, root first, parents before children: ids from idOf,
        // parents and references mapped through it. A normalized resolve is expected.
        public static List<SceneActorAsset> Actors(PrefabResolved resolved, Func<PrefabResolvedActor, string> idOf)
        {
            Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
            List<PrefabResolvedActor> live = resolved.Live.Where(a => a.Placeholder == PrefabPlaceholder.None).ToList();
            foreach (PrefabResolvedActor actor in live)
                ids[actor.Path] = idOf(actor);
            JsonNode? Map(JsonValue value) =>
                value.TryGetValue(out string? path) && ids.TryGetValue(path, out string? id) ? JsonValue.Create(id) : null;
            List<SceneActorAsset> result = new();
            HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase);
            void Place(PrefabResolvedActor actor)
            {
                if (!placed.Add(actor.Path))
                    return;
                SceneActorAsset copy = actor.Actor.Clone();
                copy.Id = ids[actor.Path];
                copy.Parent = actor.Parent.Length > 0 && ids.TryGetValue(actor.Parent, out string? parent) ? parent : string.Empty;
                foreach (SceneComponentAsset component in copy.Components)
                {
                    ActorRef.MapIds(component.Fields, Map);
                    foreach (JsonObject data in component.Data)
                        ActorRef.MapIds(data, Map);
                }
                result.Add(copy);
                foreach (PrefabResolvedActor child in live.Where(a => string.Equals(a.Parent, actor.Path, StringComparison.OrdinalIgnoreCase)))
                    Place(child);
            }
            if (resolved.RootActor is PrefabResolvedActor root && root.Placeholder == PrefabPlaceholder.None)
                Place(root);
            return result;
        }

        // A prefab built for the runtime: resolved, flattened, its root at the origin (each spawn places it).
        public static SceneData Build(string guid, PrefabLibrary library)
        {
            PrefabResolved resolved = PrefabResolver.Resolve(guid, library);
            if (resolved.Errors.Count > 0)
                throw new InvalidDataException(string.Join("; ", resolved.Errors));
            Normalize(resolved);
            List<SceneActorAsset> actors = Actors(resolved, a => a.Path);
            if (actors.Count == 0)
                throw new InvalidDataException("The prefab has no actors");
            actors[0].Position = new[] { 0.0f, 0.0f, 0.0f };
            actors[0].Parent = string.Empty;
            return SceneData.FromActors(actors);
        }

        // Replaces every prefab instance entry of a scene's ordered actors with the actors it resolves to (its root keeps
        // the entry's id, name, parent and transform). Throws InvalidDataException when an instance can't resolve.
        public static List<SceneActorAsset> ExpandInstances(List<SceneActorAsset> ordered, PrefabLibrary? library)
        {
            List<SceneActorAsset> result = new();
            foreach (SceneActorAsset actor in ordered)
            {
                if (PrefabLink.Of(actor) is not PrefabLink link)
                {
                    result.Add(actor);
                    continue;
                }
                if (library is null)
                    throw new InvalidDataException($"{actor.Name} is a prefab instance, and its prefabs aren't available");
                PrefabResolved resolved = PrefabResolver.Resolve(link.Guid, library, link.Overrides);
                if (resolved.Errors.Count > 0)
                    throw new InvalidDataException($"{actor.Name}: {string.Join("; ", resolved.Errors)}");
                Normalize(resolved);
                List<SceneActorAsset> members = Actors(resolved, a => SceneIdOf(actor.Id, resolved, a));
                if (members.Count == 0)
                    continue;
                SceneActorAsset root = members[0];
                root.Name = actor.Name;
                root.Parent = actor.Parent;
                root.Active = actor.Active;
                root.HasTransform = actor.HasTransform || root.HasTransform;
                if (actor.HasTransform)
                {
                    root.Position = (float[])actor.Position.Clone();
                    root.Rotation = (float[])actor.Rotation.Clone();
                    root.Scale = (float[])actor.Scale.Clone();
                }
                root.Compositions.AddRange(actor.Compositions);
                result.AddRange(members);
            }
            return result;
        }

        // The prefab GUIDs a scene's instances use directly.
        public static IEnumerable<string> InstanceGuids(SceneAsset scene) =>
            scene.Actors.Select(PrefabLink.Of).Where(l => l is not null && l.Guid.Length > 0)
                .SelectMany(l => l!.Overrides.Where(o => o.Instance is not null).Select(o => o.Instance!.Prefab).Append(l.Guid))
                .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    // Builds .xcf prefabs into Library/Data/Prefabs/<guid>.xdb: the flattened actor list (the scene layout: ITEM, SCHD
    // header, SCAC actors JSON), read by the runtime Prefab.Load (xgSharedKit.Managed).
    public static class PrefabDataAssets
    {
        public const string ItemKind = "prefab";
        public const string RawExtension = ".xrb";
        public const string ProcessedExtension = ".xdb";

        public static readonly uint RawKind = ChunkTag.Make("XRB ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDB ");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "prefab.xcf";
            public int Version => 1;
            public string DataFolder => "Prefabs";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(PrefabAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    PrefabAsset asset = PrefabAsset.Read(sourcePath);
                    PrefabSources? sources = PrefabSources.For(sourcePath);
                    sources?.Refresh();
                    string deps = sources?.DependencyHash(asset.Dependencies()) ?? string.Empty;
                    return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(asset.ContentJSON() + "|" + deps)));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                PrefabAsset asset;
                try
                {
                    asset = PrefabAsset.Read(sourcePath);
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid prefab JSON: {e.Message}");
                }
                PrefabSources? sources = PrefabSources.For(sourcePath);
                sources?.Refresh();
                PrefabLibrary library = sources?.Library() ?? new PrefabLibrary();
                if (asset.Guid.Length == 0)
                    throw new InvalidDataException("The prefab has no GUID in its meta");
                library.Add(asset.Guid, Path.GetFileNameWithoutExtension(sourcePath), asset);
                SceneData data = PrefabFlatten.Build(asset.Guid, library);
                AssetDataItem item = new(ItemKind, string.Empty, SceneDataAssets.Pack(data));
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "prefab.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings) =>
                new(ProcessedExtension, ProcessedKind, raw.Items.Select(i => new AssetDataItem(i.Kind, i.Path, i.Chunks)).ToList());
        }
    }
}
