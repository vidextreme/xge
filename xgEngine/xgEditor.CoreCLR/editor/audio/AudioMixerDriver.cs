// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's mixer being edited (ProjectSettings/Audio.json), shared by the Audio Mixer panel and the Audio settings
    // page. Edits are heard at once; Save writes the file and moves the events of renamed and removed buses.
    public sealed class AudioMixerDriver
    {
        private SettingsFile? _file;
        private string _savedText = string.Empty;
        private string _draftText = string.Empty;
        private DateTime _stamp;
        private long _lastCheck;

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
            Draft.ClearMoves();
            _savedText = _draftText = TextOf(Draft);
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
            Apply();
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
