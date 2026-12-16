// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // The tabs a picker offers: recently picked, starred, the source/folder drill and the namespace drill.
    public enum PickerTab
    {
        Recent,
        Favorites,
        Directory,
        Namespace,
    }

    // One thing a picker offers (an asset, a component type). Path is folders and the item's own name separated by '/';
    // the first RootDepth folders are the source's root. Pickable false keeps it out of every list (editor-only assets for
    // a runtime referrer); they are counted as hidden. Data is the front's own object.
    public sealed class PickerItem
    {
        public required string Key { get; init; }
        public required string Path { get; init; }
        public required string Name { get; init; }
        public string? Namespace { get; init; }
        public string SourceKey { get; init; } = "project";
        public string SourceLabel { get; init; } = "Project";
        public int SourceOrder { get; init; }
        public int RootDepth { get; init; } = 1;
        public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
        public bool EditorOnly { get; init; }
        public bool Pickable { get; init; } = true;
        public object? Data { get; init; }
    }

    public readonly record struct PickerLevel(string Source, string Folder);

    // A folder level's content: subfolders with their item counts, the items in it, and how many were hidden.
    public sealed record PickerFolder(SortedDictionary<string, int> Folders, List<PickerItem> Here, int Hidden);

    // The picker's list logic, with no UI: sources, folder drilling (single-child folders collapse), breadcrumb stops,
    // the namespace tree, text search, recent and favourite lists.
    public static class PickerModel
    {
        public const string GlobalNamespace = "(global)";
        public const string NamespaceSource = "namespace";

        public static List<IGrouping<string, PickerItem>> Sources(IEnumerable<PickerItem> items) =>
            items.GroupBy(i => i.SourceKey).OrderBy(g => g.First().SourceOrder).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();

        // The first RootDepth folders every item of a source shares ("Assets", "engine", "Kits/<kit>"), or "".
        public static string RootOf(IEnumerable<PickerItem> source)
        {
            string? root = null;
            foreach (PickerItem item in source)
            {
                int slash = -1;
                for (int depth = 0; depth < item.RootDepth; depth++)
                {
                    int next = item.Path.IndexOf('/', slash + 1);
                    if (next < 0)
                        break;
                    slash = next;
                }
                string first = slash > 0 ? item.Path[..slash] : string.Empty;
                if (root is null)
                    root = first;
                else if (!string.Equals(root, first, StringComparison.OrdinalIgnoreCase))
                    return string.Empty;
            }
            return root ?? string.Empty;
        }

        public static string FolderOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path[..slash] : string.Empty;
        }

        public static string RelativeFolder(string root, string folder) =>
            root.Length == 0 ? folder : folder.Length > root.Length ? folder[(root.Length + 1)..] : string.Empty;

        public static bool IsUnder(string path, string folder) =>
            folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

        // The only subfolder of a folder with no items of its own (pickable or not), or null.
        public static string? SoleFolder(IEnumerable<PickerItem> source, string folder)
        {
            string? only = null;
            foreach (PickerItem item in source)
            {
                if (!IsUnder(item.Path, folder))
                    continue;
                string rest = folder.Length == 0 ? item.Path : item.Path[(folder.Length + 1)..];
                int slash = rest.IndexOf('/');
                if (slash < 0)
                    return null;
                if (!item.Pickable)
                    continue;
                string sub = folder.Length == 0 ? rest[..slash] : folder + "/" + rest[..slash];
                if (only is null)
                    only = sub;
                else if (!string.Equals(only, sub, StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            return only;
        }

        public static PickerLevel Collapse(IEnumerable<PickerItem> source, PickerLevel level)
        {
            while (SoleFolder(source, level.Folder) is string sub)
                level = level with { Folder = sub };
            return level;
        }

        // The levels Back and the breadcrumb stop at on the way to a folder: top (the sources list, or none when topLabel
        // is null), then every folder that doesn't lead straight on, labelled with the folders it covers.
        public static List<(string Label, PickerLevel? Level)> Stops(IEnumerable<PickerItem> source, PickerLevel at, string? topLabel = "Sources")
        {
            string root = RootOf(source);
            string relative = RelativeFolder(root, at.Folder);
            string[] parts = relative.Length == 0 ? Array.Empty<string>() : relative.Split('/');
            List<(string Label, PickerLevel? Level)> stops = new();
            if (topLabel is not null)
                stops.Add((topLabel, null));
            string label = source.First().SourceLabel;
            string path = root;
            for (int i = 0; ; i++)
            {
                bool last = i == parts.Length;
                if (last || SoleFolder(source, path) is null)
                {
                    stops.Add((label, new PickerLevel(at.Source, path)));
                    label = string.Empty;
                }
                if (last)
                    break;
                path = path.Length == 0 ? parts[i] : path + "/" + parts[i];
                label = label.Length == 0 ? parts[i] : label + "/" + parts[i];
            }
            return stops;
        }

        public static PickerFolder List(IEnumerable<PickerItem> source, string folder)
        {
            SortedDictionary<string, int> folders = new(StringComparer.OrdinalIgnoreCase);
            List<PickerItem> here = new();
            int hidden = 0;
            foreach (PickerItem item in source)
            {
                if (!IsUnder(item.Path, folder))
                    continue;
                if (!item.Pickable)
                {
                    hidden++;
                    continue;
                }
                string rest = folder.Length == 0 ? item.Path : item.Path[(folder.Length + 1)..];
                int slash = rest.IndexOf('/');
                if (slash < 0)
                    here.Add(item);
                else
                {
                    string name = rest[..slash];
                    folders[name] = folders.TryGetValue(name, out int n) ? n + 1 : 1;
                }
            }
            return new PickerFolder(folders, here, hidden);
        }

        // The items re-pathed by namespace ("SampleGame.Motion" -> "SampleGame/Motion/<name>") as one source.
        public static List<PickerItem> ByNamespace(IEnumerable<PickerItem> items, string label = "Namespaces") =>
            items.Select(i => new PickerItem
            {
                Key = i.Key,
                Path = (string.IsNullOrEmpty(i.Namespace) ? GlobalNamespace : i.Namespace.Replace('.', '/')) + "/" + i.Name,
                Name = i.Name,
                Namespace = i.Namespace,
                SourceKey = NamespaceSource,
                SourceLabel = label,
                RootDepth = 0,
                Tags = i.Tags,
                EditorOnly = i.EditorOnly,
                Pickable = i.Pickable,
                Data = i.Data,
            }).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();

        // Text matches the name, the path or the namespace, ignoring case.
        public static bool MatchesText(PickerItem item, string text) =>
            text.Length == 0 || item.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || item.Path.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (item.Namespace?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);

        // The pickable items with these keys, in the keys' order (missing keys skipped).
        public static List<PickerItem> ByKeys(IEnumerable<PickerItem> items, IEnumerable<string> keys)
        {
            Dictionary<string, PickerItem> byKey = new(StringComparer.OrdinalIgnoreCase);
            foreach (PickerItem item in items)
                byKey.TryAdd(item.Key, item);
            List<PickerItem> result = new();
            foreach (string key in keys)
                if (byKey.TryGetValue(key, out PickerItem? item) && item.Pickable && !result.Contains(item))
                    result.Add(item);
            return result;
        }

        public static List<PickerItem> Favorites(IEnumerable<PickerItem> items, IEnumerable<string> keys) =>
            ByKeys(items, keys).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();

        // A new recent list with key first, without duplicates, at most max long.
        public static List<string> PushRecent(IEnumerable<string> recent, string key, int max)
        {
            List<string> result = new() { key };
            foreach (string k in recent)
                if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && result.Count < max)
                    result.Add(k);
            return result;
        }
    }
}
