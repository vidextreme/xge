// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The asset pickers' view of the open project (AssetBrowser.Current while a project is open).
    public sealed class ProjectAssetBrowser : IAssetBrowser
    {
        private readonly AssetDatabase _assets;
        private readonly Dictionary<string, (int Version, List<AssetChoice> List)> _lists = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, AssetEntry> _engineEntries = new(StringComparer.OrdinalIgnoreCase);

        public ProjectAssetBrowser(AssetDatabase assets) => _assets = assets;

        public string? PathOf(string guid) => _assets.PathOf(guid);

        public IReadOnlyList<AssetChoice> List(string kind)
        {
            if (_lists.TryGetValue(kind, out var cached) && cached.Version == _assets.Version)
                return cached.List;
            bool any = !AssetTags.TryParseType(kind, out AssetKind wanted);
            List<AssetChoice> list = new();
            foreach (AssetEntry entry in _assets.Index.Entries)
            {
                if (entry.IsFolder || (!any && entry.Kind != wanted))
                    continue;
                string? guid = _assets.GuidOf(entry.RelPath);
                if (guid is not null)
                    list.Add(new AssetChoice(guid, entry.RelPath, entry.Name));
            }
            list.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            _lists[kind] = (_assets.Version, list);
            return list;
        }

        public string? SelectedGuid(string kind)
        {
            for (int i = Selection.Objects.Length - 1; i >= 0; i--)
            {
                if (Selection.Objects[i] is not AssetRef asset)
                    continue;
                if (AssetTags.TryParseType(kind, out AssetKind wanted) && AssetIndex.KindOf(Path.GetExtension(asset.Path).TrimStart('.')) != wanted)
                    continue;
                return _assets.GuidOf(asset.Path);
            }
            return null;
        }

        public Icon IconOf(string kind) => AssetTags.TryParseType(kind, out AssetKind wanted) ? AssetIndex.IconOf(wanted) : Icon.File;

        public Color32 IconColorOf(string kind) =>
            AssetTags.TryParseType(kind, out AssetKind wanted) ? AssetIndex.IconColorOf(wanted) : Style.Color(StyleColor.Icon);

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
