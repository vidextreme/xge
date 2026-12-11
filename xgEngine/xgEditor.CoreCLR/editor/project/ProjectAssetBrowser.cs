// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The asset pickers' view of the open project (AssetBrowser.Current while a project is open). Kinds are AssetKind type
    // names; "texture" is anything a material samples (images and render textures).
    public sealed class ProjectAssetBrowser : IAssetBrowser
    {
        private readonly AssetDatabase _assets;
        private readonly Dictionary<string, (int Version, List<AssetChoice> List)> _lists = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, (int Version, List<TagCount> Tags)> _tagCounts = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, AssetEntry> _engineEntries = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, CollisionCache> _collisions = new(StringComparer.OrdinalIgnoreCase);

        private sealed class CollisionCache
        {
            public long Checked;
            public long Written;
            public int Version = -1;
            public CollisionAssets.Summary? Summary;
            public List<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> Items = new();
        }

        public ProjectAssetBrowser(AssetDatabase assets) => _assets = assets;

        // The combined item's summary (SubmeshItems = how many mesh items follow it).
        public CollisionAssets.Summary? CollisionOf(string guid) => guid.Length == 0 ? null : Collision(guid).Summary;

        public IReadOnlyList<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> CollisionItemsOf(string guid) =>
            guid.Length == 0 ? Array.Empty<(string, string, CollisionAssets.Summary)>() : Collision(guid).Items;

        private CollisionCache Collision(string guid)
        {
            long now = Environment.TickCount64;
            if (!_collisions.TryGetValue(guid, out CollisionCache? cache))
                _collisions[guid] = cache = new CollisionCache();
            else if (now - cache.Checked < 1000)
                return cache;
            cache.Checked = now;
            bool engine = EngineAssets.IsEngine(guid);
            string file = guid + CollisionAssets.ProcessedExtension;
            string path = engine
                ? Path.GetFullPath(Path.Combine(EngineAssets.Directory, "..", "data", "models", file))
                : Path.Combine(_assets.ProjectRoot, "Library", "Data", "Models", file);
            long written = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            if (written == cache.Written && cache.Version == _assets.Version)
                return cache;
            cache.Written = written;
            cache.Version = _assets.Version;
            cache.Items = new();
            cache.Summary = null;
            if (written == 0)
                return cache;
            List<(string Guid, CollisionAssets.Summary Summary)> built = CollisionAssets.ReadItems(path);
            if (built.Count == 0)
                return cache;
            IReadOnlyList<AssetItem> metaItems = Array.Empty<AssetItem>();
            if (_assets.PathOf(guid) is string assetPath)
            {
                try
                {
                    metaItems = engine ? AssetMetaStore.Read(_assets.FullPath(assetPath)).Items : _assets.ItemsOf(assetPath);
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                }
            }
            foreach (AssetItem item in metaItems)
            {
                if (item.Kind != CollisionAssets.Kind || item.Missing || item.Path.Length == 0)
                    continue;
                int at = built.FindIndex(b => string.Equals(b.Guid, item.Guid, StringComparison.OrdinalIgnoreCase));
                if (at < 0)
                    continue;
                cache.Items.Add((item.Path, item.Guid, built[at].Summary));
            }
            CollisionAssets.Summary whole = built[0].Summary;
            cache.Summary = whole with { SubmeshItems = cache.Items.Count(i => !i.Mesh.Contains('/')) };
            return cache;
        }

        public string? PathOf(string guid) => _assets.PathOf(guid);

        public string? KitOf(string path) => _assets.Index.Find(path)?.Kit is string kit ? KitService.Find(kit)?.Name ?? kit : null;

        public IReadOnlyList<AssetChoice> List(string kind)
        {
            if (_lists.TryGetValue(kind, out var cached) && cached.Version == _assets.Version)
                return cached.List;
            List<AssetChoice> list = new();
            foreach (AssetEntry entry in _assets.Index.Entries)
            {
                if (entry.IsFolder || !Matches(kind, entry.Kind))
                    continue;
                string? guid = _assets.GuidOf(entry.RelPath);
                if (guid is not null)
                    list.Add(entry.Kit is string kit
                        ? new AssetChoice(guid, entry.RelPath, entry.Name, AssetSource.Kit, KitService.Find(kit)?.Name ?? kit)
                        : new AssetChoice(guid, entry.RelPath, entry.Name));
            }
            list.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            _lists[kind] = (_assets.Version, list);
            return list;
        }

        public IReadOnlyList<string> TagsOf(string guid) =>
            _assets.PathOf(guid) is string path && !EngineAssets.IsEnginePath(path) ? _assets.TagsOf(path) : Array.Empty<string>();

        public IReadOnlyList<TagCount> TagCounts(string kind)
        {
            if (_tagCounts.TryGetValue(kind, out var cached) && cached.Version == _assets.Version)
                return cached.Tags;
            Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
            foreach (AssetChoice choice in List(kind))
                foreach (string tag in _assets.TagsOf(choice.Path))
                    counts[tag] = counts.TryGetValue(tag, out int n) ? n + 1 : 1;
            List<TagCount> tags = counts.Select(p => new TagCount(p.Key, p.Value))
                .OrderByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.OrdinalIgnoreCase).ToList();
            _tagCounts[kind] = (_assets.Version, tags);
            return tags;
        }

        public string? SelectedGuid(string kind)
        {
            for (int i = Selection.Objects.Length - 1; i >= 0; i--)
            {
                if (Selection.Objects[i] is not AssetRef asset)
                    continue;
                if (!Matches(kind, AssetIndex.KindOf(Path.GetExtension(asset.Path).TrimStart('.'))))
                    continue;
                return _assets.GuidOf(asset.Path);
            }
            return null;
        }

        public Icon IconOf(string kind) => TryKind(kind, out AssetKind wanted) ? AssetIndex.IconOf(wanted) : Icon.File;

        public Color32 IconColorOf(string kind) =>
            TryKind(kind, out AssetKind wanted) ? AssetIndex.IconColorOf(wanted) : Style.Color(StyleColor.Icon);

        public static bool Matches(string kind, AssetKind entry) =>
            kind.Equals(TextureKind, StringComparison.OrdinalIgnoreCase) ? entry is AssetKind.Image or AssetKind.RenderTexture :
            !AssetTags.TryParseType(kind, out AssetKind wanted) || entry == wanted;

        public const string TextureKind = "texture";

        private static bool TryKind(string kind, out AssetKind wanted)
        {
            if (kind.Equals(TextureKind, StringComparison.OrdinalIgnoreCase))
            {
                wanted = AssetKind.Image;
                return true;
            }
            return AssetTags.TryParseType(kind, out wanted);
        }

        public Texture? ThumbnailOf(string guid)
        {
            if (_assets.PathOf(guid) is not string path)
                return null;
            if (_assets.Index.Find(path) is AssetEntry entry)
                return AssetThumbnails.Get(entry);
            if (!EngineAssets.IsEnginePath(path))
                return null;
            if (!_engineEntries.TryGetValue(path, out AssetEntry? engine))
            {
                string full = _assets.FullPath(path);
                engine = new AssetEntry(path, full, AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')), File.GetLastWriteTime(full));
                _engineEntries[path] = engine;
            }
            return AssetThumbnails.Get(engine);
        }
    }
}
