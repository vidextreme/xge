// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A project's build profiles: the files in ProjectSettings/BuildProfiles, what is edited but not saved, and per user
    // (UserSettings/BuildProfiles.json) which one is active, which are checked for Batch Build and where each builds to. There is always at least one: a
    // project without files gets a Release profile for this system, which becomes a file when it's saved.
    public sealed class BuildProfileStore
    {
        public sealed class Entry
        {
            internal string SavedText = string.Empty;
            internal string SavedName = string.Empty;

            // The settings as edited.
            public BuildProfile Profile { get; internal set; } = null!;
            // Whether it has a file yet.
            public bool IsSaved { get; internal set; }
            public bool HasChanges => Profile.ToJSON() != SavedText;
            // The settings of the last save.
            public BuildProfile Saved => BuildProfile.Parse(SavedName, SavedText);
        }

        private readonly string _projectRoot;
        private readonly BuildSystem _system;
        private readonly string _gamesFolder;
        private readonly List<Entry> _entries = new();
        private readonly List<string> _errors = new();
        private JsonObject _user = new();
        private string _stamp = string.Empty;

        // gamesFolder is where profiles without a folder of their own build to.
        public BuildProfileStore(string projectRoot, BuildSystem system, string gamesFolder)
        {
            _projectRoot = Path.GetFullPath(projectRoot);
            _system = system;
            _gamesFolder = gamesFolder;
            ReadUser();
            Refresh();
        }

        public string Folder => Path.Combine(_projectRoot, "ProjectSettings", "BuildProfiles");
        public string UserPath => Path.Combine(_projectRoot, "UserSettings", "BuildProfiles.json");
        // Sorted by name.
        public IReadOnlyList<Entry> Entries => _entries;
        // Files that can't be read. They are left as they are.
        public IReadOnlyList<string> Errors => _errors;

        // The one File > Build, Play Standalone and the editor's script build use.
        public Entry Active => _entries.FirstOrDefault(e => e.Profile.Guid == TextOf(_user, "active"))
            ?? _entries.FirstOrDefault(e => e.Profile.System == _system) ?? _entries[0];

        public string PathOf(string name) => Path.Combine(Folder, name + BuildProfile.Extension);

        public Entry? Find(string name) => _entries.FirstOrDefault(e => string.Equals(e.Profile.Name, name, StringComparison.OrdinalIgnoreCase));

        // Reads the files again when they changed on disk. Unsaved edits are kept. Returns whether anything changed.
        public bool Refresh()
        {
            List<FileInfo> files = Directory.Exists(Folder)
                ? new DirectoryInfo(Folder).GetFiles("*" + BuildProfile.Extension).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<FileInfo>();
            string stamp = string.Join('|', files.Select(f => $"{f.Name}:{f.LastWriteTimeUtc.Ticks}:{f.Length}"));
            if (_entries.Count > 0 && stamp == _stamp)
                return false;
            _stamp = stamp;
            List<Entry> old = _entries.ToList();
            _entries.Clear();
            _errors.Clear();
            HashSet<string> guids = new(StringComparer.OrdinalIgnoreCase);
            foreach (FileInfo file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file.Name);
                try
                {
                    BuildProfile profile = BuildProfile.Parse(name, JSONFile.ReadShared(file.FullName));
                    string saved = profile.ToJSON();
                    Entry? before = old.FirstOrDefault(e => string.Equals(e.SavedName, name, StringComparison.OrdinalIgnoreCase));
                    if (before is { HasChanges: true })
                        profile = before.Profile;
                    if (profile.Guid.Length == 0 || !guids.Add(profile.Guid))
                    {
                        profile.Guid = BuildProfile.NewGuid();
                        guids.Add(profile.Guid);
                    }
                    _entries.Add(new Entry { Profile = profile, SavedText = saved, SavedName = name, IsSaved = true });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    _errors.Add($"{file.Name}: {e.Message}");
                }
            }
            if (_entries.Count == 0)
            {
                BuildProfile profile = old.FirstOrDefault(e => !e.IsSaved)?.Profile ?? BuildProfile.Default(_system);
                _entries.Add(new Entry { Profile = profile, SavedText = BuildProfile.Default(_system).ToJSON(), SavedName = profile.Name });
            }
            return true;
        }

        public void Save(Entry entry)
        {
            string text = entry.Profile.ToJSON();
            JSONFile.WriteText(PathOf(entry.Profile.Name), text);
            entry.SavedText = text;
            entry.SavedName = entry.Profile.Name;
            entry.IsSaved = true;
            Stamp();
        }

        // Writes one change to the file and leaves other unsaved edits unsaved.
        public void SaveChange(Entry entry, Action<BuildProfile> change)
        {
            BuildProfile saved = entry.Saved;
            change(saved);
            string text = saved.ToJSON();
            JSONFile.WriteText(PathOf(entry.SavedName), text);
            entry.SavedText = text;
            entry.IsSaved = true;
            change(entry.Profile);
            Stamp();
        }

        public void Revert(Entry entry) => entry.Profile = entry.Saved;

        // Puts back settings as they were being edited (BuildProfile.ToJSON). The name stays.
        public void Restore(Entry entry, string text) => entry.Profile = BuildProfile.Parse(entry.Profile.Name, text);

        // What this user chose: the active profile, the checked ones and the folders.
        public string UserState => _user.ToJsonString();

        public void RestoreUser(string state)
        {
            _user = JsonNode.Parse(state)!.AsObject();
            WriteUser();
        }

        // Saves a new profile. The one a project without files has is saved with it, or it would be gone.
        public Entry Add(BuildProfile profile)
        {
            KeepActive();
            foreach (Entry unsaved in _entries.Where(e => !e.IsSaved).ToList())
                Save(unsaved);
            Entry entry = new() { Profile = profile };
            Save(entry);
            _entries.Add(entry);
            Sort();
            return entry;
        }

        // Renames the file; the guid stays. Unsaved edits stay unsaved.
        public void Rename(Entry entry, string name)
        {
            KeepActive();
            if (entry.IsSaved)
            {
                File.Move(PathOf(entry.SavedName), PathOf(name));
                entry.SavedName = name;
            }
            entry.Profile.Name = name;
            Sort();
            Stamp();
            if (!entry.IsSaved)
                Save(entry);
        }

        // Deletes the file. The last profile can't be removed.
        public bool Remove(Entry entry)
        {
            if (_entries.Count < 2)
                return false;
            if (entry.IsSaved)
                File.Delete(PathOf(entry.SavedName));
            _entries.Remove(entry);
            (_user["folders"] as JsonObject)?.Remove(entry.Profile.Guid);
            if (TextOf(_user, "active") == entry.Profile.Guid)
                _user.Remove("active");
            SetCheckedGuid(entry.Profile.Guid, false);
            WriteUser();
            Stamp();
            return true;
        }

        // Why a profile can't have this name, or null. except is the profile being renamed.
        public string? NameProblem(string name, Entry? except = null)
        {
            Entry? other = Find(name);
            if (other is not null && other != except)
                return $"{other.Profile.Name} already exists";
            return other is null && File.Exists(PathOf(name)) ? $"{name}{BuildProfile.Extension} already exists" : null;
        }

        public void SetActive(Entry entry)
        {
            _user["active"] = entry.Profile.Guid;
            WriteUser();
        }

        // Without a choice the first name is the active one, which another name could take over.
        private void KeepActive()
        {
            if (Active is var active && TextOf(_user, "active") != active.Profile.Guid)
                SetActive(active);
        }

        // Whether Batch Build builds it.
        public bool IsChecked(Entry entry) => CheckedGuids().Contains(entry.Profile.Guid);

        public void SetChecked(Entry entry, bool on)
        {
            SetCheckedGuid(entry.Profile.Guid, on);
            WriteUser();
        }

        private List<string> CheckedGuids() =>
            _user["checked"] is JsonArray array ? array.Select(n => n is JsonValue v && v.TryGetValue(out string? guid) ? guid : null).OfType<string>().ToList() : new List<string>();

        private void SetCheckedGuid(string guid, bool on)
        {
            IEnumerable<string> others = CheckedGuids().Where(g => g != guid);
            _user["checked"] = new JsonArray((on ? others.Append(guid) : others).Select(g => (JsonNode)JsonValue.Create(g)).ToArray());
        }

        // Where the profile builds to on this computer.
        public string FolderOf(Entry entry) =>
            _user["folders"] is JsonObject folders && TextOf(folders, entry.Profile.Guid) is { Length: > 0 } folder ? folder : DefaultFolder(entry.Profile);

        public void SetFolder(Entry entry, string folder)
        {
            if (_user["folders"] is not JsonObject folders)
                _user["folders"] = folders = new JsonObject();
            if (folder.Length > 0 && folder != DefaultFolder(entry.Profile))
                folders[entry.Profile.Guid] = folder;
            else
                folders.Remove(entry.Profile.Guid);
            WriteUser();
        }

        private string DefaultFolder(BuildProfile profile) => $"{_gamesFolder} {profile.Name}";

        private void Sort() => _entries.Sort((a, b) => string.Compare(a.Profile.Name, b.Profile.Name, StringComparison.OrdinalIgnoreCase));

        // Takes the files as they are now for known, after writing them.
        private void Stamp() => _stamp = Directory.Exists(Folder)
            ? string.Join('|', new DirectoryInfo(Folder).GetFiles("*" + BuildProfile.Extension).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => $"{f.Name}:{f.LastWriteTimeUtc.Ticks}:{f.Length}"))
            : string.Empty;

        // The Build Game window kept one folder per project (BuildGame.json); the first profile takes it over.
        private void ReadUser()
        {
            _user = ReadObject(UserPath) ?? new JsonObject();
            string old = Path.Combine(_projectRoot, "UserSettings", "BuildGame.json");
            if (!File.Exists(UserPath) && ReadObject(old) is { } before && TextOf(before, "folder") is { Length: > 0 } folder)
                _user["folders"] = new JsonObject { [BuildProfile.Default(_system).Guid] = folder };
        }

        private void WriteUser() => JSONFile.Write(UserPath, _user);

        private static JsonObject? ReadObject(string path)
        {
            try
            {
                return File.Exists(path) ? JSONFile.Read<JsonNode>(path) as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        private static string? TextOf(JsonObject table, string key) => table[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }
}
