// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Serialization;

namespace xg.editor
{
    // Recent picks, favourites and the last tab of every picker kind ("asset:material", "component"), per user and per
    // project in <Project>/UserSettings/Pickers.json. The editor sets Folder when a project opens; without one the
    // history lives in memory only.
    public static class PickerHistory
    {
        public const int MaxRecent = 12;
        public const string FileName = "Pickers.json";

        public sealed class Entry
        {
            [JsonPropertyName("recent")]
            public List<string> Recent { get; set; } = new();
            [JsonPropertyName("favorites")]
            public List<string> Favorites { get; set; } = new();
            [JsonPropertyName("tab")]
            public string? Tab { get; set; }
        }

        private static Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private static string? _folder;
        private static bool _loaded;

        public static int Version { get; private set; }

        // The UserSettings folder of the open project, or null.
        public static string? Folder
        {
            get => _folder;
            set
            {
                if (string.Equals(_folder, value, StringComparison.OrdinalIgnoreCase))
                    return;
                _folder = value;
                _loaded = false;
                _entries = new(StringComparer.OrdinalIgnoreCase);
                Version++;
            }
        }

        public static Entry Get(string kind)
        {
            Load();
            if (!_entries.TryGetValue(kind, out Entry? entry))
            {
                entry = new Entry();
                _entries[kind] = entry;
            }
            return entry;
        }

        public static bool IsFavorite(string kind, string key) => Get(kind).Favorites.Contains(key, StringComparer.OrdinalIgnoreCase);

        public static void ToggleFavorite(string kind, string key)
        {
            Entry entry = Get(kind);
            if (entry.Favorites.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) == 0)
                entry.Favorites.Add(key);
            Changed();
        }

        public static void Picked(string kind, string key)
        {
            if (key.Length == 0)
                return;
            Entry entry = Get(kind);
            entry.Recent = PickerModel.PushRecent(entry.Recent, key, MaxRecent);
            Changed();
        }

        public static void SetTab(string kind, PickerTab tab)
        {
            Entry entry = Get(kind);
            string name = tab.ToString();
            if (entry.Tab == name)
                return;
            entry.Tab = name;
            Changed();
        }

        public static PickerTab? TabOf(string kind) => Enum.TryParse(Get(kind).Tab, true, out PickerTab tab) ? tab : null;

        private static void Load()
        {
            if (_loaded)
                return;
            _loaded = true;
            if (_folder is null)
                return;
            string path = Path.Combine(_folder, FileName);
            try
            {
                if (File.Exists(path) && JSONFile.Read<Dictionary<string, Entry>>(path) is { } read)
                    _entries = new Dictionary<string, Entry>(read, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Pickers] Could not read {path}: {e.Message}");
            }
        }

        private static void Changed()
        {
            Version++;
            if (_folder is null)
                return;
            try
            {
                Directory.CreateDirectory(_folder);
                JSONFile.Write(Path.Combine(_folder, FileName), _entries.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Key, p => p.Value));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Pickers] Could not write {FileName}: {e.Message}");
            }
        }
    }
}
