// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The drafts of the events with variations being edited (no UI, so hooks and commands use it too). Each draft
    // remembers the saved file it started from: when the file changes on disk (a Git pull) a clean draft follows it and an
    // edited one keeps its edits with a notice. Save writes only the changed events, then applies the clips' Use As rules.
    public sealed class AudioEventsDriver
    {
        private readonly Dictionary<string, AudioEventFile> _drafts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AudioEventFile> _bases = new(StringComparer.Ordinal);
        private readonly HashSet<string> _changedOnDisk = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EventUndo> _undo = new(StringComparer.Ordinal);
        private int _version = -1;

        // The undo of one event's draft.
        private sealed class EventUndo(AudioEventsDriver driver, string guid) : IUndoDraft
        {
            public string UndoName => driver._drafts.GetValueOrDefault(guid)?.Id ?? guid;
            public string UndoKind => "Audio Event";

            public string? CaptureUndo() => driver._drafts.GetValueOrDefault(guid)?.ToJSON().ToJsonString();

            public void RestoreUndo(string state)
            {
                if (driver._drafts.ContainsKey(guid))
                    driver._drafts[guid] = AudioEventFile.Parse(state);
            }
        }

        private AudioEventFile Track(string guid, AudioEventFile draft)
        {
            _drafts[guid] = draft;
            if (_undo.TryAdd(guid, new EventUndo(this, guid)))
                UndoDrafts.Add(_undo[guid]);
            return draft;
        }

        private void Forget(string guid)
        {
            _drafts.Remove(guid);
            _bases.Remove(guid);
            if (_undo.Remove(guid, out EventUndo? undo))
                UndoDrafts.Remove(undo);
        }

        public static AudioEventsDriver Shared { get; } = new();

        public bool HasPendingChanges => _drafts.Any(d => IsDirty(d.Key));
        public IEnumerable<string> DirtyGuids => _drafts.Keys.Where(IsDirty).ToList();

        public bool IsDirty(string guid) =>
            _drafts.TryGetValue(guid, out AudioEventFile? draft) && (!_bases.TryGetValue(guid, out AudioEventFile? b) || !draft.SameAs(b));

        public bool ChangedOnDisk(string guid) => _changedOnDisk.Contains(guid);

        // The editable copy of an event with variations (null for clips and unknown GUIDs).
        public AudioEventFile? Draft(string guid)
        {
            Sync();
            if (_drafts.TryGetValue(guid, out AudioEventFile? draft))
                return draft;
            if (AudioEventLibrary.Find(guid)?.File is not { } saved)
                return null;
            _bases[guid] = saved.Clone();
            return Track(guid, saved.Clone());
        }

        public void Sync()
        {
            if (_version == AudioEventLibrary.Version)
                return;
            _version = AudioEventLibrary.Version;
            foreach (string guid in _drafts.Keys.ToList())
            {
                AudioEventFile? saved = AudioEventLibrary.Find(guid)?.File;
                bool isNew = !_bases.ContainsKey(guid);
                if (saved is null)
                {
                    if (!isNew && !IsDirty(guid))
                        Forget(guid);
                    continue;
                }
                if (!_bases.TryGetValue(guid, out AudioEventFile? b) || b.SameAs(saved))
                {
                    _bases[guid] = saved.Clone();
                    continue;
                }
                if (IsDirty(guid))
                {
                    _changedOnDisk.Add(guid);
                    Debug.LogWarning($"[AudioEvents] {saved.Id} changed on disk; your unsaved edits are kept");
                }
                else
                {
                    _drafts[guid] = saved.Clone();
                    UndoDrafts.Settle(_undo[guid]);
                }
                _bases[guid] = saved.Clone();
            }
        }

        // A new event, kept as a draft until saved. Returns its GUID, or null with the reason.
        public string? Create(string id, out string? error)
        {
            error = ValidateNewId(id);
            if (error is not null)
                return null;
            AudioEventFile file = AudioEventFile.Create(id.Trim());
            error = AudioEventLibrary.Save(file);
            if (error is not null)
                return null;
            _bases[file.Guid] = file.Clone();
            Track(file.Guid, file.Clone());
            Debug.Log($"[AudioEvents] Created {file.Id}");
            AssetUndo.Record($"Create {file.Id}", $"Audio Event: {file.Id}", () =>
            {
                if (Draft(file.Guid) is { } now && !now.SameAs(file))
                    throw new InvalidOperationException($"{file.Id} was changed after it was created, so it stays");
                Check(Remove(file.Guid));
            }, () => PutBack(file, file, []));
            return file.Guid;
        }

        public static string? ValidateNewId(string id)
        {
            id = id.Trim();
            if (id.Length == 0)
                return "Enter an Event ID";
            if (AudioEventLibrary.FindId(id) is not null)
                return $"An event is already called {id}";
            if (AudioEventLibrary.Folder is { } folder && File.Exists(Path.Combine(folder, AudioEventFile.FileNameOf(id))))
                return $"{AudioEventFile.FileNameOf(id)} already exists";
            return null;
        }

        public bool AddVariation(string eventGuid, string clipPath, float weight = 1.0f)
        {
            if (Draft(eventGuid) is not { } draft || ProjectService.Assets?.GuidOf(clipPath) is not { } clip || !AudioClipAssets.IsAudioClip(clipPath))
                return false;
            if (draft.Variations.Any(v => v.Clip == clip))
                return false;
            draft.Variations.Add(new AudioVariationEntry(clip, AssetNames.DisplayName(clipPath), weight));
            return true;
        }

        public void RemoveVariation(string eventGuid, int index)
        {
            if (Draft(eventGuid) is { } draft && index >= 0 && index < draft.Variations.Count)
                draft.Variations.RemoveAt(index);
        }

        public void SetWeight(string eventGuid, int index, float weight)
        {
            if (Draft(eventGuid) is { } draft && index >= 0 && index < draft.Variations.Count)
                draft.Variations[index] = draft.Variations[index] with { Weight = MathF.Max(weight, 0.0f) };
        }

        // Saves every changed event. Returns the errors (empty when all saved).
        public List<string> Save()
        {
            List<string> errors = new();
            List<(string Event, HashSet<string> Before, HashSet<string> After)> changes = new();
            foreach (string guid in DirtyGuids)
            {
                AudioEventFile draft = _drafts[guid];
                HashSet<string> before = _bases.TryGetValue(guid, out AudioEventFile? b) ? b.Variations.Select(v => v.Clip).ToHashSet() : new();
                if (AudioEventLibrary.Save(draft) is { } error)
                {
                    errors.Add($"{draft.Id}: {error}");
                    continue;
                }
                _bases[guid] = draft.Clone();
                _changedOnDisk.Remove(guid);
                changes.Add((guid, before, draft.Variations.Select(v => v.Clip).ToHashSet()));
                Debug.Log($"[AudioEvents] Saved {draft.Id} ({draft.Variations.Count} variation(s))");
            }
            List<AudioEventFile> after = AudioEventLibrary.Entries.Where(e => e.File is not null).Select(e => e.File!).ToList();
            foreach ((string ev, HashSet<string> before, HashSet<string> now) in changes)
            {
                foreach (string clip in now.Except(before))
                    AudioEventLibrary.OnVariationAdded(clip, ev);
                foreach (string clip in before.Except(now))
                    AudioEventLibrary.OnVariationRemoved(clip, ev, after);
            }
            _version = -1;
            return errors;
        }

        // Moves every event on a renamed or removed bus, on disk and in the drafts; other unsaved edits stay unsaved.
        public List<string> MoveBuses(IReadOnlyDictionary<string, string> moves)
        {
            List<string> errors = new();
            foreach (AudioEventEntry entry in AudioEventLibrary.Entries.Where(e => e.File is not null).ToList())
            {
                AudioEventFile? draft = Draft(entry.Guid);
                if (draft is not null && moves.TryGetValue(draft.Bus, out string? draftBus))
                {
                    draft.Bus = draftBus;
                    UndoDrafts.Settle(_undo[entry.Guid]);
                }
                if (!moves.TryGetValue(entry.File!.Bus, out string? bus))
                    continue;
                AudioEventFile saved = entry.File.Clone();
                saved.Bus = bus;
                if (AudioEventLibrary.Save(saved) is { } error)
                    errors.Add($"{saved.Id}: {error}");
                else
                    _bases[entry.Guid] = saved.Clone();
            }
            return errors;
        }

        public void Revert()
        {
            foreach (string guid in _drafts.Keys.ToList())
                if (_bases.TryGetValue(guid, out AudioEventFile? b))
                    _drafts[guid] = b.Clone();
            _changedOnDisk.Clear();
        }

        public string? Delete(string guid)
        {
            if (AudioEventLibrary.Find(guid)?.File?.Clone() is not { } saved)
                return Remove(guid);
            AudioEventFile draft = Draft(guid)?.Clone() ?? saved;
            List<(string Clip, AudioEventSettings Settings)> clips = saved.Variations
                .Select(v => (v.Clip, AudioEventLibrary.ClipPath(v.Clip) is { } path ? AudioEventLibrary.ClipSettings(path) : null))
                .Where(c => c.Item2 is not null).Select(c => (c.Clip, c.Item2!)).ToList();
            if (Remove(guid) is { } error)
                return error;
            AssetUndo.Record($"Remove {saved.Id}", $"Audio Event: {saved.Id}", () => PutBack(saved, draft, clips), () => Check(Remove(guid)));
            return null;
        }

        private static void Check(string? error)
        {
            if (error is not null)
                throw new InvalidOperationException(error);
        }

        // Writes a removed event again, with its unsaved edits and what its clips were used as.
        private void PutBack(AudioEventFile saved, AudioEventFile draft, IEnumerable<(string Clip, AudioEventSettings Settings)> clips)
        {
            Check(AudioEventLibrary.Save(saved.Clone()));
            _bases[saved.Guid] = saved.Clone();
            Track(saved.Guid, draft.Clone());
            foreach ((string clip, AudioEventSettings settings) in clips)
                if (AudioEventLibrary.ClipPath(clip) is { } path && AudioEventLibrary.ClipSettings(path) != settings)
                    AudioEventLibrary.SetClipUseAs(path, settings.UseAs, settings.OldUsesPlay);
        }

        private string? Remove(string guid)
        {
            AudioEventFile? saved = AudioEventLibrary.Find(guid)?.File;
            string? error = AudioEventLibrary.Delete(guid);
            if (error is not null)
                return error;
            Forget(guid);
            if (saved is not null)
            {
                List<AudioEventFile> after = AudioEventLibrary.Entries.Where(e => e.File is not null).Select(e => e.File!).ToList();
                foreach (AudioVariationEntry v in saved.Variations)
                    AudioEventLibrary.OnVariationRemoved(v.Clip, guid, after);
                Debug.Log($"[AudioEvents] Removed {saved.Id}");
            }
            return null;
        }
    }
}
