// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's mixer being edited (ProjectSettings/Audio.json), shared by the Audio Mixer panel and the Audio settings
    // page. Edits are heard at once; Save writes the file and moves the events of renamed and removed buses.
    public sealed class AudioMixerDriver : IUndoDraft
    {
        private SettingsFile? _file;
        private string _savedText = string.Empty;
        private string _draftText = string.Empty;
        private DateTime _stamp;
        private long _lastCheck;
        // What each save did to the bus names, so undo past a save still moves the events back.
        private readonly List<(HashSet<string> Buses, Dictionary<string, string> Moves)> _saves = new();
        private HashSet<string> _savedBuses = new();

        private AudioMixerDriver() => UndoDrafts.Add(this);

        public static AudioMixerDriver Shared { get; } = new();

        public AudioProjectSettings Draft { get; private set; } = new();
        public bool HasPendingChanges => _draftText != _savedText;
        public string? Error => _file?.Error;
        // The bus names in the order the engine has them (AudioVoiceInfo.Bus, AudioMixer.GetStatus).
        public IReadOnlyList<string> Applied { get; private set; } = Array.Empty<string>();
        public IEnumerable<string> Soloed => Draft.Buses.Where(b => b.Solo).Select(b => b.Name);

        public void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string path = AudioProjectSettings.PathIn(assets.Index.ProjectRoot);
            long now = Environment.TickCount64;
            bool opened = _file?.Path == path;
            if (opened && now - _lastCheck < 1000)
                return;
            _lastCheck = now;
            DateTime stamp = StampOf(path);
            if (opened && stamp == _stamp)
                return;
            _stamp = stamp;
            if (opened && HasPendingChanges)
            {
                Debug.LogWarning("[AudioMixer] Audio.json changed on disk; your unsaved edits are kept");
                return;
            }
            _file = new SettingsFile(path);
            _file.Reload();
            Load();
            UndoDrafts.Settle(this);
            Debug.Log($"[AudioMixer] {Draft.Buses.Count} buses, {Draft.MaxVoices} voices");
        }

        // After any edit of Draft: the engine gets it.
        public void Changed()
        {
            _draftText = TextOf(Draft);
            Apply();
        }

        public string? Save()
        {
            if (_file is null)
                return "No project is open";
            if (_file.Error is { } error)
                return $"Audio.json can't be read, so it's left as it is: {error}";
            Draft.WriteTo(_file.Draft);
            if (!_file.Apply())
                return _file.Error ?? "Audio.json can't be written";
            _stamp = StampOf(_file.Path);
            MoveEvents();
            _saves.Add((_savedBuses, Draft.Moves.ToDictionary(m => m.From, m => m.To, StringComparer.Ordinal)));
            _savedBuses = Draft.Buses.Select(b => b.Name).ToHashSet();
            Draft.ClearMoves();
            _savedText = _draftText = TextOf(Draft);
            UndoDrafts.Settle(this);
            AudioProjectSettings.Active = AudioProjectSettings.FromJSON(_file.Draft);
            Debug.Log($"[AudioMixer] Saved {Draft.Buses.Count} buses, {Draft.MaxVoices} voices");
            return null;
        }

        public void Revert()
        {
            if (_file is null)
                return;
            HashSet<string> soloed = Soloed.ToHashSet();
            _file.Reload();
            _stamp = StampOf(_file.Path);
            Load();
            foreach (AudioBus bus in Draft.Buses)
                bus.Solo = soloed.Contains(bus.Name);
            Apply();
        }

        // The events that play on a bus, unsaved edits included.
        public IEnumerable<AudioEventEntry> UsersOf(string bus) =>
            AudioEventLibrary.Entries.Where(e => Draft.Resolve(BusOf(e)) == bus);

        public static string BusOf(AudioEventEntry e) =>
            (e.File is not null ? AudioEventsDriver.Shared.Draft(e.Guid)?.Bus : e.Clip?.Bus) ?? AudioMixer.DefaultBus;

        // The bus names to pick from, with a missing one an event still names at the end.
        public string[] Choices(string current)
        {
            List<string> names = Draft.Tree().Select(t => t.Bus.Name).ToList();
            if (!names.Contains(current))
                names.Add(current);
            return names.ToArray();
        }

        private void Load()
        {
            Draft = AudioProjectSettings.FromJSON(_file!.Draft);
            AudioProjectSettings.Active = AudioProjectSettings.FromJSON(_file.Draft);
            _savedText = _draftText = TextOf(Draft);
            _savedBuses = Draft.Buses.Select(b => b.Name).ToHashSet();
            Apply();
        }

        string IUndoDraft.UndoName => "Audio Mixer";
        string IUndoDraft.UndoKind => "Audio";

        string? IUndoDraft.CaptureUndo() => _file is null || _file.Error is not null ? null : new JsonObject
        {
            [UndoLabels.ContentKey] = JsonNode.Parse(TextOf(Draft)),
            ["moves"] = new JsonObject(Draft.Followed.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => KeyValuePair.Create(m.Key, (JsonNode?)m.Value))),
            ["saves"] = _saves.Count,
        }.ToJsonString();

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject root = JsonNode.Parse(state)!.AsObject();
            Dictionary<string, string> moves = root["moves"]!.AsObject().ToDictionary(m => m.Key, m => m.Value!.GetValue<string>(), StringComparer.Ordinal);
            HashSet<string> soloed = Soloed.ToHashSet();
            Draft = AudioProjectSettings.FromJSON(root[UndoLabels.ContentKey]!.AsObject());
            Draft.RestoreMoves(MovesFromSaved(root["saves"]!.GetValue<int>(), moves));
            foreach (AudioBus bus in Draft.Buses)
                bus.Solo = soloed.Contains(bus.Name);
            Changed();
        }

        string? IUndoDraft.DescribeUndo(string before, string after)
        {
            JsonArray was = JsonNode.Parse(before)![UndoLabels.ContentKey]![AudioProjectSettings.BusesKey]!.AsArray(), now = JsonNode.Parse(after)![UndoLabels.ContentKey]![AudioProjectSettings.BusesKey]!.AsArray();
            string NameOf(JsonNode? bus) => bus!["name"]!.GetValue<string>();
            string[] added = now.Select(NameOf).Except(was.Select(NameOf)).ToArray(), removed = was.Select(NameOf).Except(now.Select(NameOf)).ToArray();
            if (added.Length == 1 && removed.Length == 1)
                return $"Rename Bus {removed[0]} to {added[0]}";
            if (added.Length + removed.Length == 1)
                return added.Length == 1 ? $"Create Bus {added[0]}" : $"Remove Bus {removed[0]}";
            if (added.Length + removed.Length > 0 || was.Count != now.Count)
                return null;
            JsonNode?[] changed = now.Where((bus, i) => !JsonNode.DeepEquals(bus, was[i])).ToArray();
            return changed.Length == 1 ? UndoLabels.Describe($"Bus {NameOf(changed[0])}", was.First(b => NameOf(b) == NameOf(changed[0])) as JsonObject, changed[0] as JsonObject) : null;
        }

        // Where the bus names of the file go in a state taken after an older save: back through the saves since, then
        // through the state's own moves. Events of a bus removed by one of them stay where they went.
        private Dictionary<string, string> MovesFromSaved(int saves, Dictionary<string, string> moves)
        {
            if (saves == _saves.Count)
                return moves;
            Dictionary<string, string> result = new(StringComparer.Ordinal);
            foreach (string bus in _savedBuses)
            {
                string name = bus;
                for (int i = _saves.Count - 1; i >= saves; i--)
                    if (!_saves[i].Buses.Contains(name) && _saves[i].Moves.FirstOrDefault(m => m.Value == name).Key is { } before)
                        name = before;
                name = moves.GetValueOrDefault(name, name);
                if (name != bus)
                    result[bus] = name;
            }
            return result;
        }

        private void Apply()
        {
            Applied = Draft.Buses.Select(b => b.Name).ToArray();
            AudioMixer.Apply(Draft.Buses, Draft.MaxVoices, Draft.RaysPerFrame, Draft.OcclusionLayers);
        }

        private void MoveEvents()
        {
            Dictionary<string, string> moves = Draft.Moves.ToDictionary(m => m.From, m => m.To, StringComparer.Ordinal);
            if (moves.Count == 0)
                return;
            foreach (string error in AudioEventsDriver.Shared.MoveBuses(moves))
                Debug.LogWarning($"[AudioMixer] Event not moved: {error}");
            foreach (string clip in AudioEventLibrary.ClipPaths.ToList())
                if (AudioEventLibrary.ClipSettings(clip) is { } settings && moves.TryGetValue(settings.Bus, out string? to))
                    AudioEventLibrary.SetClipBus(clip, to);
            AudioEventLibrary.RebuildNow();
        }

        private static DateTime StampOf(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

        private static string TextOf(AudioProjectSettings settings)
        {
            JsonObject root = new();
            settings.WriteTo(root);
            return root.ToJsonString();
        }
    }
}
