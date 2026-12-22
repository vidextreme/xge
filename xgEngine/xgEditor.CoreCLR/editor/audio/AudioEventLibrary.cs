// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    public enum AudioEventKind
    {
        Clip,
        Variations,
    }

    // One playable event: a clip used as an event (Event or Both), or a .xcu event with variations. Id is the ID it plays
    // under (a clash adds "_2"), DeclaredId the one it asks for.
    public sealed class AudioEventEntry
    {
        public AudioEventKind Kind { get; init; }
        public string Guid { get; init; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public string DeclaredId { get; init; } = string.Empty;
        // Clips: the asset path. Events with variations: the .xcu's full path.
        public string Path { get; init; } = string.Empty;
        public AudioEventFile? File { get; init; }
        public AudioEventSettings? Clip { get; init; }
        public string? Error { get; init; }
        public bool IsClash => Id != DeclaredId;
        public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    }

    // The project's audio events: every clip used as an event (from the metas) and every ProjectSettings/AudioEvents/*.xcu.
    // Keeps the engine's tables in step (Event IDs, events with variations, Old Uses Play redirects), writes the built
    // table Library/Data/AudioEvents.xde for the player, and re-reads the folder when it changes (a Git pull), checked
    // twice a second. Main thread only.
    public static class AudioEventLibrary
    {
        private static readonly List<AudioEventEntry> _entries = new();
        private static readonly List<AudioEventEntry> _broken = new();
        private static readonly Dictionary<string, AudioEventEntry> _byGuid = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, AudioEventEntry> _byId = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, AudioEventEntry> _clipByPath = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, AudioEventSettings> _clipSettings = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _clipPathByGuid = new(StringComparer.Ordinal);
        private static readonly HashSet<string> _warned = new(StringComparer.Ordinal);
        private static HashSet<string> _pushedEvents = new(StringComparer.Ordinal);
        private static HashSet<string> _pushedNames = new(StringComparer.Ordinal);
        private static HashSet<string> _pushedRedirects = new(StringComparer.Ordinal);
        private static byte[]? _table;
        private static int _assetsVersion = -1;
        private static string _folderStamp = string.Empty;
        private static int _frames;
        private static bool _dirty;

        // Changes after every rebuild.
        public static int Version { get; private set; }
        public static IReadOnlyList<AudioEventEntry> Entries => _entries;
        // .xcu files that can't be read, with their error.
        public static IReadOnlyList<AudioEventEntry> Broken => _broken;

        public static string? Folder => ProjectService.Current is { } project ? System.IO.Path.Combine(project.Root, "ProjectSettings", AudioEventFile.FolderName) : null;

        public static AudioEventEntry? Find(string guid) => _byGuid.TryGetValue(guid, out AudioEventEntry? e) ? e : null;
        public static AudioEventEntry? FindId(string id) => _byId.TryGetValue(id, out AudioEventEntry? e) ? e : null;

        // The Event ID a clip plays under, or null (not an event).
        public static string? IdOf(string clipPath) => _clipByPath.TryGetValue(clipPath, out AudioEventEntry? e) ? e.Id : null;

        // A clip's saved event settings (from its meta), or null when it isn't an audio clip.
        public static AudioEventSettings? ClipSettings(string clipPath) => _clipSettings.TryGetValue(clipPath, out AudioEventSettings? s) ? s : null;
        public static string? ClipPath(string clipGuid) => _clipPathByGuid.TryGetValue(clipGuid, out string? p) ? p : null;
        public static IEnumerable<string> ClipPaths => _clipSettings.Keys;

        // The events with variations a clip is in.
        public static IEnumerable<AudioEventEntry> UsedIn(string clipGuid) =>
            _entries.Where(e => e.File is { } f && f.Variations.Any(v => v.Clip == clipGuid));

        public static void Update()
        {
            if (++_frames < 30 || ProjectService.Assets is not { } assets)
                return;
            _frames = 0;
            string stamp = FolderStamp();
            if (!_dirty && assets.Version == _assetsVersion && stamp == _folderStamp)
                return;
            _dirty = false;
            _assetsVersion = assets.Version;
            _folderStamp = stamp;
            Rebuild(assets);
        }

        // Rebuilds at the next Update (after a save).
        public static void Invalidate()
        {
            _dirty = true;
            _frames = 30;
        }

        public static void RebuildNow()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            _assetsVersion = assets.Version;
            _folderStamp = FolderStamp();
            _dirty = false;
            Rebuild(assets);
        }

        // Writes an event (renaming its file when its Event ID changed). Returns the error, or null.
        public static string? Save(AudioEventFile file)
        {
            if (Folder is not { } folder)
                return "No project is open";
            if (file.Problem() is { } problem)
                return problem;
            string target = System.IO.Path.Combine(folder, AudioEventFile.FileNameOf(file.Id));
            AudioEventEntry? old = Find(file.Guid);
            try
            {
                Directory.CreateDirectory(folder);
                if (old is not null && !string.Equals(old.Path, target, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(old.Path))
                {
                    if (System.IO.File.Exists(target))
                        return $"{System.IO.Path.GetFileName(target)} already exists";
                    System.IO.File.Move(old.Path, target);
                }
                else if (old is null && System.IO.File.Exists(target) && !SameGuid(target, file.Guid))
                    return $"{System.IO.Path.GetFileName(target)} already exists";
                file.Write(target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            RebuildNow();
            return null;
        }

        public static string? Delete(string guid)
        {
            if (Find(guid) is not { Kind: AudioEventKind.Variations } entry)
                return "Not an event with variations";
            try
            {
                System.IO.File.Delete(entry.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            RebuildNow();
            return null;
        }

        // Writes a clip's Use As (and Old Uses Play) into its meta, which rebuilds it.
        public static bool SetClipUseAs(string clipPath, AudioUseAs useAs, string? oldUsesPlay = null) => ChangeClip(clipPath, settings =>
            settings with { UseAs = useAs, OldUsesPlay = useAs == AudioUseAs.Variation ? oldUsesPlay ?? settings.OldUsesPlay : string.Empty });

        // Writes the bus of a clip's own event.
        public static bool SetClipBus(string clipPath, string bus) => ChangeClip(clipPath, settings => settings with { Bus = bus });

        private static bool ChangeClip(string clipPath, Func<AudioEventSettings, AudioEventSettings> change)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            try
            {
                AssetMeta meta = AssetMetaStore.Read(assets.FullPath(clipPath));
                var process = meta.ProcessSettings;
                change(AudioEventSettings.From(process, clipPath)).WriteTo(process);
                if (!assets.SetProcessSettings(clipPath, process))
                    return false;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
            {
                Debug.LogError($"[Audio] Could not change {clipPath}: {e.Message}");
                return false;
            }
            Invalidate();
            return true;
        }

        // A clip joins an event: an Event clip becomes a Variation whose old uses play this event; Both stays Both.
        public static void OnVariationAdded(string clipGuid, string eventGuid)
        {
            if (ClipPath(clipGuid) is not { } path || ClipSettings(path) is not { } settings)
                return;
            if (settings.UseAs == AudioUseAs.Event)
                SetClipUseAs(path, AudioUseAs.Variation, eventGuid);
            else if (settings.UseAs == AudioUseAs.Variation && settings.OldUsesPlay.Length == 0)
                SetClipUseAs(path, AudioUseAs.Variation, eventGuid);
        }

        // A clip left an event: Both turns into Event when it is in no event any more; a Variation keeps its Old Uses Play
        // only while it still names an event that holds it.
        public static void OnVariationRemoved(string clipGuid, string eventGuid, IEnumerable<AudioEventFile> eventsAfter)
        {
            if (ClipPath(clipGuid) is not { } path || ClipSettings(path) is not { } settings)
                return;
            List<AudioEventFile> holding = eventsAfter.Where(e => e.Variations.Any(v => v.Clip == clipGuid)).ToList();
            if (settings.UseAs == AudioUseAs.Both && holding.Count == 0)
                SetClipUseAs(path, AudioUseAs.Event);
            else if (settings.UseAs == AudioUseAs.Variation && settings.OldUsesPlay == eventGuid)
                SetClipUseAs(path, AudioUseAs.Variation, holding.FirstOrDefault()?.Guid ?? string.Empty);
        }

        private static bool SameGuid(string path, string guid)
        {
            try
            {
                return AudioEventFile.Read(path).Guid == guid;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return false;
            }
        }

        private static string FolderStamp()
        {
            if (Folder is not { } folder || !Directory.Exists(folder))
                return string.Empty;
            return string.Join("|", new DirectoryInfo(folder).GetFiles("*" + AudioEventFile.Extension)
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => $"{f.Name}:{f.LastWriteTimeUtc.Ticks}:{f.Length}"));
        }

        private static void Rebuild(AssetDatabase assets)
        {
            _entries.Clear();
            _broken.Clear();
            _byGuid.Clear();
            _byId.Clear();
            _clipByPath.Clear();
            _clipSettings.Clear();
            _clipPathByGuid.Clear();

            List<(AudioEventFile File, string Path)> files = new();
            HashSet<string> guids = new(StringComparer.Ordinal);
            if (Folder is { } folder && Directory.Exists(folder))
                foreach (string path in Directory.GetFiles(folder, "*" + AudioEventFile.Extension).OrderBy(p => p, StringComparer.Ordinal))
                {
                    try
                    {
                        AudioEventFile file = AudioEventFile.Read(path);
                        if (!guids.Add(file.Guid))
                        {
                            file.Guid = AudioEventFile.NewGuid();
                            guids.Add(file.Guid);
                            file.Write(path);
                            Debug.LogWarning($"[Audio] {System.IO.Path.GetFileName(path)} had the GUID of another event; it got a new one");
                        }
                        files.Add((file, path));
                    }
                    catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        _broken.Add(new AudioEventEntry { Kind = AudioEventKind.Variations, Path = path, DeclaredId = System.IO.Path.GetFileNameWithoutExtension(path), Id = System.IO.Path.GetFileNameWithoutExtension(path), Error = e.Message });
                        if (_warned.Add("broken|" + path + "|" + e.Message))
                            Debug.LogWarning($"[Audio] {System.IO.Path.GetFileName(path)} can't be read: {e.Message}");
                    }
                }

            List<(string Path, string Guid, AudioEventSettings Settings)> clips = new();
            foreach (AssetEntry entry in assets.Index.Entries.Where(e => e.Kind == AssetKind.Audio && AudioClipAssets.IsAudioClip(e.RelPath)).OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase))
            {
                AudioEventSettings settings;
                try
                {
                    settings = AudioEventSettings.From(AssetMetaStore.Read(entry.FullPath).ProcessSettings, entry.RelPath);
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                    continue;
                }
                _clipSettings[entry.RelPath] = settings;
                if (assets.GuidOf(entry.RelPath) is { } guid)
                {
                    _clipPathByGuid[guid] = entry.RelPath;
                    clips.Add((entry.RelPath, guid, settings));
                }
            }

            string Unique(string id, string what)
            {
                if (!_byId.ContainsKey(id))
                    return id;
                int n = 2;
                while (_byId.ContainsKey($"{id}_{n}"))
                    n++;
                string unique = $"{id}_{n}";
                if (_warned.Add("clash|" + what + "|" + id))
                    Debug.LogWarning($"[Audio] {what} has the Event ID '{id}' of {_byId[id].Path}; it plays as '{unique}' until one is renamed");
                return unique;
            }

            foreach ((AudioEventFile file, string path) in files.OrderBy(f => f.File.Id, StringComparer.Ordinal))
            {
                AudioEventEntry entry = new()
                {
                    Kind = AudioEventKind.Variations,
                    Guid = file.Guid,
                    DeclaredId = file.Id,
                    Path = path,
                    File = file,
                    Tags = file.Tags,
                };
                entry.Id = Unique(file.Id, System.IO.Path.GetFileName(path));
                Add(entry);
            }
            foreach ((string path, string guid, AudioEventSettings settings) in clips)
            {
                if (settings.UseAs == AudioUseAs.Variation)
                    continue;
                AudioEventEntry entry = new()
                {
                    Kind = AudioEventKind.Clip,
                    Guid = guid,
                    DeclaredId = settings.Id,
                    Path = path,
                    Clip = settings,
                    Tags = assets.TagsOf(path).ToList(),
                };
                entry.Id = Unique(settings.Id, path);
                Add(entry);
                _clipByPath[path] = entry;
            }
            Push(clips);
            WriteTable(clips);
            Version++;
            if (Environment.GetEnvironmentVariable("XG_AUDIO_TEST") is { Length: > 0 })
                Debug.Log($"[Audio] {_entries.Count} audio event(s): {string.Join(", ", _entries.Select(e => e.Id).OrderBy(k => k, StringComparer.Ordinal))}");
        }

        private static void Add(AudioEventEntry entry)
        {
            _entries.Add(entry);
            _byGuid[entry.Guid] = entry;
            _byId[entry.Id] = entry;
        }

        private static IEnumerable<(string Clip, string Event)> Redirects(List<(string Path, string Guid, AudioEventSettings Settings)> clips) =>
            clips.Where(c => c.Settings.UseAs == AudioUseAs.Variation && c.Settings.OldUsesPlay.Length > 0 && _byGuid.ContainsKey(c.Settings.OldUsesPlay))
                .Select(c => (c.Guid, c.Settings.OldUsesPlay));

        private static void Push(List<(string Path, string Guid, AudioEventSettings Settings)> clips)
        {
            HashSet<string> events = new(StringComparer.Ordinal), names = new(StringComparer.Ordinal), redirects = new(StringComparer.Ordinal);
            foreach (string guid in _pushedEvents)
                Audio.DefineEvent(AudioEvent.FromText(guid), null);
            foreach (string name in _pushedNames)
                Audio.SetEventName(name, default);
            foreach (string clip in _pushedRedirects)
                Audio.SetRedirect(AudioEvent.FromText(clip), default);
            foreach (AudioEventEntry entry in _entries)
            {
                if (entry.File is { } file)
                {
                    Audio.DefineEvent(AudioEvent.FromText(entry.Guid), Definition(file, entry.Id));
                    events.Add(entry.Guid);
                }
                else
                    Audio.SetEventName(entry.Id, AudioEvent.FromText(entry.Guid));
                names.Add(entry.Id);
            }
            foreach ((string clip, string target) in Redirects(clips))
            {
                Audio.SetRedirect(AudioEvent.FromText(clip), AudioEvent.FromText(target));
                redirects.Add(clip);
            }
            _pushedEvents = events;
            _pushedNames = names;
            _pushedRedirects = redirects;
        }

        public static AudioEventDefinition Definition(AudioEventFile file, string? name = null)
        {
            AudioEventDefinition definition = new()
            {
                Name = name ?? file.Id,
                Loop = file.Loop,
                Spatial = file.Spatial,
                ExcludeFromBuild = file.ExcludeFromBuild,
                VolumeMin = file.VolumeMin,
                VolumeMax = file.VolumeMax,
                PitchMin = file.PitchMin,
                PitchMax = file.PitchMax,
                MinDistance = file.MinDistance,
                MaxDistance = file.MaxDistance,
                MaxPlaying = file.MaxPlaying,
                Bus = file.Bus,
            };
            foreach (AudioVariationEntry v in file.Variations)
                definition.Variations.Add((AudioEvent.FromText(v.Clip).Guid, v.Weight));
            return definition;
        }

        private static void WriteTable(List<(string Path, string Guid, AudioEventSettings Settings)> clips)
        {
            if (ProjectService.Current is not { } project)
                return;
            List<AudioEventFile> events = _entries.Where(e => e.File is not null).Select(e =>
            {
                AudioEventFile copy = e.File!.Clone();
                copy.Id = e.Id;
                return copy;
            }).ToList();
            List<AudioClipEventEntry> clipEvents = _entries.Where(e => e.Kind == AudioEventKind.Clip)
                .Select(e => new AudioClipEventEntry(e.Guid, e.Id, e.Clip?.ExcludeFromBuild == true)).ToList();
            byte[] table = AudioEventTable.Build(events, clipEvents, Redirects(clips).ToList());
            if (_table is not null && table.AsSpan().SequenceEqual(_table))
                return;
            string path = System.IO.Path.Combine(project.LibraryPath, "Data", AudioEventTable.FileName);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                if (!System.IO.File.Exists(path) || !System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(table))
                    System.IO.File.WriteAllBytes(path, table);
                _table = table;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Audio] Could not write {path}: {e.Message}");
            }
        }
    }
}
