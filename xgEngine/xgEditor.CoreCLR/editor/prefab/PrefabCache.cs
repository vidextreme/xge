// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's prefabs by GUID, read from their .xcf files on first use and dropped when a file changes (checked once
    // a second), so every instance resolves against the saved prefab. Invalidate after writing a prefab.
    public static class PrefabCache
    {
        private const long CheckMilliseconds = 1000;

        private static readonly Dictionary<string, (string Path, DateTime Write)> _files = new(StringComparer.OrdinalIgnoreCase);
        private static long _checkedAt;
        private static PrefabGraph? _graph;
        private static int _graphIndexVersion = -1;

        public static PrefabLibrary Library { get; } = new() { Loader = Load };

        // Changes whenever a cached prefab is added or dropped.
        public static int Version { get; private set; }

        public static PrefabAsset? Get(string guid) => guid.Length > 0 ? Library.Get(guid) : null;

        public static string? PathOf(string guid) => ProjectService.Assets?.PathOf(guid);

        public static string NameOf(string guid)
        {
            if (PathOf(guid) is string path)
                return AssetNames.DisplayName(path);
            return guid.Length > 8 ? guid[..8] : guid;
        }

        private static (string Name, PrefabAsset? Asset)? Load(string guid)
        {
            if (ProjectService.Assets is not { } assets || assets.PathOf(guid) is not string path)
                return null;
            string full = assets.FullPath(path);
            DateTime write = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            _files[guid] = (path, write);
            try
            {
                return (AssetNames.DisplayName(path), PrefabAsset.Read(full));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Prefabs] Could not read {path}: {e.Message}");
                return (AssetNames.DisplayName(path), null);
            }
        }

        // Puts a prefab that was just written in the cache (the asset index may not know its GUID yet).
        public static void Put(string guid, string path, PrefabAsset asset)
        {
            string? full = ProjectService.Assets?.FullPath(path);
            _files[guid] = (path, full is not null && File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue);
            Library.Add(guid, AssetNames.DisplayName(path), asset);
            Version++;
            _graph = null;
        }

        public static void Update()
        {
            long now = Environment.TickCount64;
            if (now - _checkedAt < CheckMilliseconds || ProjectService.Assets is not { } assets)
                return;
            _checkedAt = now;
            List<string> changed = new();
            foreach ((string guid, (string path, DateTime write)) in _files)
            {
                string full = assets.FullPath(path);
                DateTime current = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
                if (current != write || assets.PathOf(guid) is not string moved || !string.Equals(moved, path, StringComparison.OrdinalIgnoreCase))
                    changed.Add(guid);
            }
            if (changed.Count > 0)
                Invalidate(changed);
        }

        // Drops the cached prefabs and updates every instance that uses them (their overrides are kept).
        public static void Invalidate(IReadOnlyCollection<string> guids) => PrefabInstances.Reload(guids, () =>
        {
            foreach (string guid in guids)
            {
                Library.Forget(guid);
                _files.Remove(guid);
            }
            Version++;
            _graph = null;
            Debug.Log($"[Prefabs] Reloaded {string.Join(", ", guids.Select(NameOf))}");
            RebuildDependents();
        });

        // Scenes and prefabs may contain the changed prefabs: their builds hash every prefab they use, so the unaffected
        // ones finish as up to date.
        private static void RebuildDependents()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            assets.RequestBuilds(assets.Index.Entries.Where(e => e.Kind is AssetKind.Prefab or AssetKind.Scene).Select(e => e.RelPath).ToList());
        }

        public static void Invalidate(string guid) => Invalidate(new[] { guid });

        // Every project prefab's dependencies (base and nested prefabs), for refusing loops while authoring.
        public static PrefabGraph Graph()
        {
            if (ProjectService.Assets is not { } assets)
                return new PrefabGraph();
            if (_graph is not null && _graphIndexVersion == assets.Index.Version)
                return _graph;
            PrefabGraph graph = new();
            foreach (AssetEntry entry in assets.Index.Entries)
                if (entry.Kind == AssetKind.Prefab && assets.GuidOf(entry.RelPath) is string guid && Get(guid) is PrefabAsset asset)
                    graph.Set(guid, asset);
            foreach (string guid in _files.Keys.ToList())
                if (Get(guid) is PrefabAsset asset)
                    graph.Set(guid, asset);
            _graph = graph;
            _graphIndexVersion = assets.Index.Version;
            return graph;
        }

        // Every loop between project prefabs, logged once per loop.
        private static readonly HashSet<string> _reportedLoops = new(StringComparer.Ordinal);

        public static List<List<string>> ReportLoops()
        {
            List<List<string>> loops = Graph().Cycles();
            foreach (List<string> loop in loops)
            {
                List<string> closed = loop.Append(loop[0]).ToList();
                string text = PrefabGraph.LoopText(closed, NameOf);
                if (_reportedLoops.Add(text))
                    Debug.LogError($"[Prefabs] Cycle: {text}");
            }
            return loops;
        }

        private static readonly Dictionary<string, string> _problems = new(StringComparer.OrdinalIgnoreCase);
        private static int _problemsIndexVersion = -1;
        private static int _problemsVersion = -1;

        // Checks every project prefab for loops and missing prefabs whenever the asset index or a prefab changes
        // (logs "[Prefabs] Cycle: A -> B -> A" once per loop); ProblemOf gives the Navigator its error badge.
        public static void CheckProject()
        {
            if (ProjectService.Assets is not { } assets || (_problemsIndexVersion == assets.Index.Version && _problemsVersion == Version))
                return;
            _problemsIndexVersion = assets.Index.Version;
            _problemsVersion = Version;
            _problems.Clear();
            PrefabGraph graph = Graph();
            foreach (List<string> loop in ReportLoops())
            {
                string text = "Loop: " + PrefabGraph.LoopText(loop.Append(loop[0]), NameOf);
                foreach (string guid in loop)
                    if (PathOf(guid) is string path)
                        _problems[path] = text;
            }
            foreach (string guid in graph.Prefabs)
            {
                if (PathOf(guid) is not string path || _problems.ContainsKey(path))
                    continue;
                string? missing = graph.DependenciesOf(guid).FirstOrDefault(d => Get(d) is null);
                if (missing is not null)
                    _problems[path] = $"Uses a prefab that can't be found ({missing})";
                else if (Get(guid) is PrefabAsset asset && asset.Validate() is { Count: > 0 } errors)
                    _problems[path] = string.Join("\n", errors);
            }
        }

        public static string? ProblemOf(string path) => _problems.TryGetValue(path, out string? problem) ? problem : null;

        public static void Clear()
        {
            foreach (string guid in _files.Keys.ToList())
                Library.Forget(guid);
            _files.Clear();
            _graph = null;
            Version++;
        }
    }
}
