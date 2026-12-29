// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using xg.editor;
using xg.imui;
using xg.math;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // TagQuery over the project's tag index and asset entries.
    public static class TagQueryExtensions
    {
        public static HashSet<string>? MatchingPaths(this TagQuery query, AssetTags tags) => query.MatchingPaths(tags.PathsWithTag);

        public static bool Matches(this TagQuery query, AssetEntry entry, AssetTags tags) => query.Matches(tag => tags.HasTag(entry, tag));
    }

    // The project's tags for a TagField: user tags, and the @type/@ext/import tags of an index.
    public sealed class AssetTagSource : ITagSource
    {
        private static AssetTagSource? _last;

        private AssetTagSource(AssetTags tags, AssetIndex? index)
        {
            Tags = tags;
            Index = index;
        }

        public AssetTags Tags { get; }
        public AssetIndex? Index { get; }

        public static AssetTagSource Of(AssetTags tags, AssetIndex? index)
        {
            if (_last is null || _last.Tags != tags || _last.Index != index)
                _last = new AssetTagSource(tags, index);
            return _last;
        }

        public IReadOnlyList<TagCount> UserTags() => Tags.UserTags();

        public IReadOnlyList<TagCount> AttributeTags() => Index is null ? Array.Empty<TagCount>() : Tags.AttributeTags(Index);

        public Icon IconOf(string tag)
        {
            if (tag.StartsWith("@type:") && AssetTags.TryParseType(tag[6..], out AssetKind kind))
                return AssetIndex.IconOf(kind);
            if (tag.StartsWith("@ext:"))
                return Icon.File;
            if (tag.StartsWith("@texture:"))
                return Icon.Image;
            return Icon.Tag;
        }

        public Color32 ColorOf(string tag)
        {
            if (tag.StartsWith("@type:") && AssetTags.TryParseType(tag[6..], out AssetKind kind))
                return AssetIndex.IconColorOf(kind);
            return tag.StartsWith('@') ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconComponent);
        }
    }

    // TagField over the project's tags: the Navigator's filter and the user tags of an asset or one of its items.
    public static class TagFieldExtensions
    {
        public static bool OnGUI(this TagField field, AssetTags tags, AssetIndex index, string matchSummary) =>
            field.OnGUI(AssetTagSource.Of(tags, index), matchSummary);

        public static void OnAssetGUI(this TagField field, AssetTags tags, AssetIndex? index, string path) =>
            field.OnListGUI(AssetTagSource.Of(tags, index), tags.Get(path), tags.ImportTags(path), "Add a tag", t => tags.Add(path, t), t => tags.Remove(path, t));

        public static void OnItemGUI(this TagField field, AssetTags tags, AssetIndex? index, string path, string itemGuid) =>
            field.OnListGUI(AssetTagSource.Of(tags, index), tags.GetItem(path, itemGuid), Array.Empty<string>(), "Add an item tag",
                t => tags.AddItem(path, itemGuid, t), t => tags.RemoveItem(path, itemGuid, t));

        // An editor's tag field: edits go to the driver's draft and are written by its Apply.
        public static void OnDraftGUI(this TagField field, AssetTags tags, AssetIndex? index, TagDraft draft) =>
            field.OnListGUI(AssetTagSource.Of(tags, index), draft.Get(), tags.ImportTags(draft.Path), "Add a tag", t => draft.Add(t), t => draft.Remove(t));

        public static void OnDraftItemGUI(this TagField field, AssetTags tags, AssetIndex? index, TagDraft draft, string itemGuid) =>
            field.OnListGUI(AssetTagSource.Of(tags, index), draft.Get(itemGuid), Array.Empty<string>(), "Add an item tag",
                t => draft.Add(t, itemGuid), t => draft.Remove(t, itemGuid));
    }

    // Unsaved edits to the user tags of an asset and its items, owned by an editor's driver: they count as pending
    // changes, Apply writes them to the meta file and Revert drops them. Tags nobody edited follow the meta file.
    public sealed class TagDraft
    {
        private readonly Func<string> _path;
        private readonly Dictionary<string, List<string>> _edits = new(StringComparer.OrdinalIgnoreCase);

        public TagDraft(Func<string> path)
        {
            _path = path;
            ApplyTestEdits();
        }

        public string Path => _path();

        public bool IsDirty => _edits.Any(e => !e.Value.SequenceEqual(Saved(ItemOf(e.Key)), StringComparer.OrdinalIgnoreCase));

        // The asset's tags (itemGuid null) or an item's, with the edits.
        public IReadOnlyList<string> Get(string? itemGuid = null) => _edits.TryGetValue(itemGuid ?? string.Empty, out List<string>? edited) ? edited : Saved(itemGuid);

        public void Add(string tag, string? itemGuid = null)
        {
            tag = AssetTags.NormalizeTag(tag);
            if (tag.Length == 0 || tag.StartsWith('@'))
                return;
            List<string> tags = Edit(itemGuid);
            if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                tags.Add(tag);
        }

        public void Remove(string tag, string? itemGuid = null) =>
            Edit(itemGuid).RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

        public void Revert() => _edits.Clear();

        // The tags of the asset ("") and of its items by GUID, sorted as they are saved. Saving them changes nothing here.
        internal string CaptureUndo()
        {
            JsonObject state = new() { [string.Empty] = Sorted(Get()) };
            foreach (string item in Items().Where(i => Get(i).Count > 0))
                state[item] = Sorted(Get(item));
            return state.ToJsonString();
        }

        internal void RestoreUndo(JsonObject state)
        {
            foreach (string key in Items().Prepend(string.Empty).Union(state.Select(p => p.Key)).ToArray())
            {
                List<string> tags = (state[key] as JsonArray)?.Select(t => t!.GetValue<string>()).ToList() ?? new List<string>();
                if (tags.SequenceEqual(Saved(ItemOf(key)), StringComparer.OrdinalIgnoreCase))
                    _edits.Remove(key);
                else
                    _edits[key] = tags;
            }
        }

        private IEnumerable<string> Items() => (ProjectService.Assets?.ItemsOf(Path).Select(i => i.Guid) ?? Array.Empty<string>())
            .Union(_edits.Keys.Where(k => k.Length > 0), StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();

        private static JsonArray Sorted(IEnumerable<string> tags) => new(tags.Order(StringComparer.OrdinalIgnoreCase).Select(t => (JsonNode?)t).ToArray());

        public void Apply()
        {
            if (ProjectService.Assets is { } assets)
            {
                foreach ((string key, List<string> tags) in _edits)
                {
                    if (tags.SequenceEqual(Saved(ItemOf(key)), StringComparer.OrdinalIgnoreCase))
                        continue;
                    if (key.Length == 0)
                        assets.SetTags(Path, tags);
                    else
                        assets.SetItemTags(Path, key, tags);
                }
            }
            _edits.Clear();
        }

        // XG_UI_TEST_TAG_DRAFT=<asset path>:<tag,-tag,...>: edits the draft of that asset's driver when it is made.
        private void ApplyTestEdits()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_TAG_DRAFT") is not string test || test.LastIndexOf(':') is not (> 0 and int colon)
                || !string.Equals(test[..colon], Path, StringComparison.OrdinalIgnoreCase))
                return;
            foreach (string tag in test[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (tag.StartsWith('-'))
                    Remove(tag[1..]);
                else
                    Add(tag);
            }
            Debug.Log($"[Debug] Tag draft of {Path}: {string.Join(" ", Get())} (saved: {string.Join(" ", Saved(null))}), dirty {IsDirty}");
        }

        private static string? ItemOf(string key) => key.Length == 0 ? null : key;

        private IReadOnlyList<string> Saved(string? itemGuid) => ProjectService.Assets is not { } assets ? Array.Empty<string>()
            : itemGuid is null ? assets.TagsOf(Path) : assets.ItemTagsOf(Path, itemGuid);

        private List<string> Edit(string? itemGuid)
        {
            string key = itemGuid ?? string.Empty;
            if (!_edits.TryGetValue(key, out List<string>? tags))
                _edits[key] = tags = Saved(itemGuid).ToList();
            return tags;
        }
    }

    // User tags of the project's assets, stored in each asset's meta file and indexed by the asset database, plus
    // built-in attribute tags computed from the index and never stored: @type:<kind> and @ext:<extension>. Optional
    // per-tag settings (description, colour) live in ProjectSettings/Tags.json.
    public sealed class AssetTags
    {
        private sealed class TagInfo
        {
            [JsonPropertyName("description")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public string Description { get; set; } = string.Empty;

            [JsonPropertyName("color")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Color { get; set; }
        }

        private sealed class SettingsFile
        {
            [JsonPropertyName("tags")]
            public SortedDictionary<string, TagInfo> Tags { get; set; } = new(StringComparer.Ordinal);
        }

        private sealed class LegacyTagFile
        {
            [JsonPropertyName("tags")]
            public Dictionary<string, List<string>> Tags { get; set; } = new();
        }

        private readonly AssetDatabase _db;
        private readonly string _settingsPath;
        private readonly SettingsFile _settings = new();
        private bool _settingsReadable = true;
        private List<TagCount>? _userTags;
        private int _userVersion = -1;
        private List<TagCount>? _attributeTags;
        private long _attributeVersion = -1;

        internal AssetTags(AssetDatabase db)
        {
            _db = db;
            _settingsPath = Path.Combine(db.ProjectRoot, "ProjectSettings", "Tags.json");
            if (!File.Exists(_settingsPath))
                return;
            try
            {
                SettingsFile? file = JSONFile.Read<SettingsFile>(_settingsPath);
                if (file is not null)
                    foreach (KeyValuePair<string, TagInfo> pair in file.Tags)
                        _settings.Tags[NormalizeTag(pair.Key)] = pair.Value;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                _settingsReadable = false;
                Debug.LogError($"[Navigator] Could not read {_settingsPath}: {e.Message}");
            }
        }

        public string SettingsPath => _settingsPath;
        // False when Tags.json exists but couldn't be read; it's then never written.
        public bool SettingsReadable => _settingsReadable;

        // Every tag with a description or a colour.
        public IReadOnlyList<(string Tag, string Description, string? Color)> TagSettings() =>
            _settings.Tags.Select(p => (p.Key, p.Value.Description, p.Value.Color)).ToList();

        // Replaces every tag's description and colour ("#RRGGBB" or null) and saves Tags.json.
        public void SetTagSettings(IEnumerable<(string Tag, string Description, string? Color)> tags)
        {
            _settings.Tags.Clear();
            foreach ((string tag, string description, string? color) in tags)
                if (description.Trim().Length > 0 || color is not null)
                    _settings.Tags[NormalizeTag(tag)] = new TagInfo { Description = description.Trim(), Color = color };
            SaveSettings();
        }

        public static string NormalizeTag(string tag) => TagQuery.Normalize(tag);

        public IReadOnlyList<string> Get(string relPath) => _db.TagsOf(relPath);

        // Read-only tags from the asset's last build ("@texture:bc1").
        public IReadOnlyList<string> ImportTags(string relPath) => _db.ImportTagsOf(relPath);

        public bool IsUntagged(string relPath) => Get(relPath).Count == 0;

        public IReadOnlyList<string> GetItem(string relPath, string itemGuid) => _db.ItemTagsOf(relPath, itemGuid);

        public void AddItem(string relPath, string itemGuid, string tag)
        {
            tag = NormalizeTag(tag);
            if (tag.Length == 0 || tag.StartsWith('@'))
                return;
            Edit($"Add Tag {tag}", [relPath], () => _db.SetItemTags(relPath, itemGuid, GetItem(relPath, itemGuid).Append(tag)));
        }

        public void RemoveItem(string relPath, string itemGuid, string tag) =>
            Edit($"Remove Tag {tag}", [relPath], () => _db.SetItemTags(relPath, itemGuid, GetItem(relPath, itemGuid).Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))));

        // Items carrying the tag, as (asset path, item GUID).
        public IEnumerable<(string Path, string Item)> ItemsWithTag(string tag)
        {
            foreach (string key in _db.ItemsWithTag(tag))
            {
                int slash = key.IndexOf('/');
                if (slash > 0 && _db.PathOf(key[..slash]) is string path)
                    yield return (path, key[(slash + 1)..]);
            }
        }

        public void Add(string relPath, string tag)
        {
            tag = NormalizeTag(tag);
            if (tag.Length == 0 || tag.StartsWith('@'))
                return;
            IReadOnlyList<string> tags = Get(relPath);
            if (tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                return;
            Edit($"Add Tag {tag} to {AssetNames.DisplayName(relPath)}", [relPath], () => _db.SetTags(relPath, tags.Append(tag)));
        }

        // Replaces an asset's tags at once.
        public bool Set(string relPath, IEnumerable<string> tags)
        {
            bool saved = false;
            Edit($"Edit Tags of {AssetNames.DisplayName(relPath)}", [relPath], () => saved = _db.SetTags(relPath, tags));
            return saved;
        }

        public void Remove(string relPath, string tag)
        {
            IReadOnlyList<string> tags = Get(relPath);
            if (tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                Edit($"Remove Tag {tag} from {AssetNames.DisplayName(relPath)}", [relPath], () => _db.SetTags(relPath, tags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))));
        }

        public bool HasTag(AssetEntry entry, string tag)
        {
            if (tag.StartsWith('@'))
            {
                int colon = tag.IndexOf(':');
                if (colon < 0)
                    return false;
                string group = tag[1..colon];
                string value = tag[(colon + 1)..];
                return group switch
                {
                    "type" => !entry.IsFolder && string.Equals(TypeName(entry.Kind), value, StringComparison.OrdinalIgnoreCase),
                    "ext" => string.Equals(entry.Extension, value, StringComparison.OrdinalIgnoreCase),
                    _ => !entry.IsFolder && ImportTags(entry.RelPath).Contains(tag, StringComparer.OrdinalIgnoreCase),
                };
            }
            IReadOnlyList<string> tags = Get(entry.RelPath);
            for (int i = 0; i < tags.Count; i++)
                if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // Paths of the assets with this user tag (from the tag index).
        public IEnumerable<string> PathsWithTag(string tag)
        {
            foreach (string guid in _db.GuidsWithTag(tag))
                if (_db.PathOf(guid) is string path)
                    yield return path;
        }

        public static string TypeName(AssetKind kind) => kind.ToString().ToLowerInvariant();

        public static bool TryParseType(string value, out AssetKind kind)
        {
            if (string.Equals(value, "object", StringComparison.OrdinalIgnoreCase))
            {
                kind = AssetKind.Archetype;
                return true;
            }
            if (string.Equals(value, "profile", StringComparison.OrdinalIgnoreCase))
            {
                kind = AssetKind.Mood;
                return true;
            }
            if (string.Equals(value, ControlProfileAssets.ItemKind, StringComparison.OrdinalIgnoreCase))
            {
                kind = AssetKind.ControlProfile;
                return true;
            }
            foreach (AssetKind candidate in Enum.GetValues<AssetKind>())
            {
                if (candidate != AssetKind.Folder && string.Equals(TypeName(candidate), value, StringComparison.OrdinalIgnoreCase))
                {
                    kind = candidate;
                    return true;
                }
            }
            kind = AssetKind.Other;
            return false;
        }

        // User tags with the number of assets carrying each, by count then name.
        public IReadOnlyList<TagCount> UserTags()
        {
            if (_userTags is not null && _userVersion == _db.Version)
                return _userTags;
            _userTags = _db.TagCounts.OrderByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.OrdinalIgnoreCase).ToList();
            _userVersion = _db.Version;
            return _userTags;
        }

        // @type and @ext tags of the files in the index, then the import tags (@texture:...), by group then value.
        public IReadOnlyList<TagCount> AttributeTags(AssetIndex index)
        {
            long version = ((long)index.Version << 32) | (uint)_db.ImportTagVersion;
            if (_attributeTags is not null && _attributeVersion == version)
                return _attributeTags;
            Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
            foreach (AssetEntry entry in index.Entries)
            {
                if (entry.IsFolder)
                    continue;
                string type = "@type:" + TypeName(entry.Kind);
                counts[type] = counts.TryGetValue(type, out int n) ? n + 1 : 1;
                if (entry.Extension.Length > 0)
                {
                    string ext = "@ext:" + entry.Extension;
                    counts[ext] = counts.TryGetValue(ext, out int m) ? m + 1 : 1;
                }
            }
            foreach (TagCount tag in _db.ImportTagCounts)
                counts[tag.Tag] = tag.Count;
            _attributeTags = counts.Select(p => new TagCount(p.Key, p.Value))
                .OrderBy(t => t.Tag.StartsWith("@type:") ? 0 : t.Tag.StartsWith("@ext:") ? 1 : 2).ThenBy(t => t.Tag, StringComparer.OrdinalIgnoreCase).ToList();
            _attributeVersion = version;
            return _attributeTags;
        }

        public string Description(string tag) => _settings.Tags.TryGetValue(tag, out TagInfo? info) ? info.Description : string.Empty;

        public void SetDescription(string tag, string description)
        {
            description = description.Trim();
            if (Description(tag) == description)
                return;
            Edit($"Describe Tag {tag}", [], () => WriteDescription(tag, description));
        }

        private void WriteDescription(string tag, string description)
        {
            if (!_settings.Tags.TryGetValue(tag, out TagInfo? info))
                _settings.Tags[tag] = info = new TagInfo();
            info.Description = description;
            if (info.Description.Length == 0 && info.Color is null)
                _settings.Tags.Remove(tag);
            SaveSettings();
        }

        // The tag's colour from Tags.json ("#RRGGBB"), if any.
        public Color32? Color(string tag)
        {
            if (!_settings.Tags.TryGetValue(tag, out TagInfo? info) || info.Color is not { Length: 7 } hex || hex[0] != '#'
                || !uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
                return null;
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        // Renames a user tag on every asset (and its settings). Returns the number of assets changed.
        public int Rename(string from, string to)
        {
            to = NormalizeTag(to);
            if (to.Length == 0 || to.StartsWith('@') || string.Equals(from, to, StringComparison.Ordinal))
                return 0;
            int count = 0;
            Edit($"Rename Tag {from} to {to}", UsersOf(from), () =>
            {
                count = _db.RenameTag(from, to);
                if (_settings.Tags.Remove(from, out TagInfo? info))
                {
                    _settings.Tags.TryAdd(to, info);
                    SaveSettings();
                }
            });
            Debug.Log($"[Assets] Renamed tag '{from}' to '{to}' on {count} asset(s)");
            return count;
        }

        // Removes a user tag from every asset (and its settings). Returns the number of assets changed.
        public int Delete(string tag)
        {
            int count = 0;
            Edit($"Delete Tag {tag}", UsersOf(tag), () =>
            {
                count = _db.DeleteTag(tag);
                if (_settings.Tags.Remove(tag))
                    SaveSettings();
            });
            Debug.Log($"[Assets] Deleted tag '{tag}' from {count} asset(s)");
            return count;
        }

        private List<string> UsersOf(string tag) => PathsWithTag(tag).Concat(ItemsWithTag(tag).Select(i => i.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // The tags of some assets by GUID, with those of their items, and Tags.json.
        private sealed record TagState(Dictionary<string, (string[] Tags, Dictionary<string, string[]> Items)> Assets, string Settings);

        // Runs a change that is written at once and records it as an entry. An open draft of the asset takes the new tags
        // as saved.
        private void Edit(string label, IReadOnlyList<string> paths, Action change)
        {
            SceneUndo.System?.Sync();
            string[] guids = paths.Select(_db.GuidOf).OfType<string>().ToArray();
            TagState before = Read(guids);
            change();
            TagState after = Read(guids);
            foreach (string path in paths)
                AssetDrafts.Settle(path);
            AssetUndo.Record(label, "Tags", () => Write(before), () => Write(after));
        }

        private TagState Read(string[] guids) => new(guids.Where(g => _db.PathOf(g) is not null).Distinct().ToDictionary(g => g, g =>
        {
            string path = _db.PathOf(g)!;
            return (Get(path).ToArray(), _db.ItemsOf(path).ToDictionary(i => i.Guid, i => GetItem(path, i.Guid).ToArray()));
        }), JsonSerializer.Serialize(_settings));

        private void Write(TagState state)
        {
            foreach ((string guid, (string[] tags, Dictionary<string, string[]> items)) in state.Assets)
            {
                if (_db.PathOf(guid) is not { } path)
                    continue;
                if (!tags.SequenceEqual(Get(path)))
                    _db.SetTags(path, tags);
                foreach ((string item, string[] itemTags) in items)
                    if (!itemTags.SequenceEqual(GetItem(path, item)))
                        _db.SetItemTags(path, item, itemTags);
            }
            if (state.Settings == JsonSerializer.Serialize(_settings))
                return;
            _settings.Tags.Clear();
            foreach ((string tag, TagInfo info) in JsonSerializer.Deserialize<SettingsFile>(state.Settings)!.Tags)
                _settings.Tags[tag] = info;
            SaveSettings();
        }

        // Moves the tags of the old ProjectSettings/AssetTags.json (path -> tags) into the meta files once, then renames
        // the old file to AssetTags.json.migrated.
        internal void Migrate()
        {
            string legacy = Path.Combine(_db.ProjectRoot, "ProjectSettings", "AssetTags.json");
            if (!File.Exists(legacy))
                return;
            try
            {
                LegacyTagFile? file = JSONFile.Read<LegacyTagFile>(legacy);
                int moved = 0;
                int missing = 0;
                if (file is not null)
                {
                    foreach (KeyValuePair<string, List<string>> pair in file.Tags)
                    {
                        string path = AssetIndex.Normalize(pair.Key);
                        if (_db.GuidOf(path) is null)
                        {
                            missing++;
                            continue;
                        }
                        if (_db.SetTags(path, Get(path).Concat(pair.Value)))
                            moved++;
                    }
                }
                File.Move(legacy, legacy + ".migrated", true);
                Debug.Log($"[Assets] Moved the tags of {moved} asset(s) from AssetTags.json into their meta files"
                    + (missing > 0 ? $" ({missing} path(s) no longer exist)" : string.Empty) + "; the old file is AssetTags.json.migrated");
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Assets] Could not migrate {legacy}: {e.Message}");
            }
        }

        private void SaveSettings()
        {
            if (!_settingsReadable)
            {
                Debug.LogError($"[Navigator] {_settingsPath} wasn't changed, because it couldn't be read. Fix or delete it first.");
                return;
            }
            try
            {
                JSONFile.Write(_settingsPath, _settings);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Navigator] Could not save {_settingsPath}: {e.Message}");
            }
        }
    }
}
