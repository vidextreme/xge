// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's audio events for the event picker and AudioEvent fields, from AudioEventLibrary.
    public sealed class ProjectAudioEventBrowser : IAudioEventBrowser
    {
        private readonly List<AudioEventChoice> _list = new();
        private int _version = -1;
        private AudioPlay _preview;

        public IReadOnlyList<AudioEventChoice> List()
        {
            if (_version != AudioEventLibrary.Version)
            {
                _version = AudioEventLibrary.Version;
                _list.Clear();
                foreach (AudioEventEntry e in AudioEventLibrary.Entries.OrderBy(e => e.Id, StringComparer.OrdinalIgnoreCase))
                    _list.Add(ToChoice(e));
            }
            return _list;
        }

        public AudioEventChoice? Find(string guid) => AudioEventLibrary.Find(guid) is { } e ? ToChoice(e) : null;

        public (string? Guid, string? Why) EventOfClip(string clipPath)
        {
            if (!AudioClipAssets.IsAudioClip(clipPath))
                return (null, $"{AssetNames.DisplayName(clipPath)} isn't an audio clip");
            if (AudioEventLibrary.ClipSettings(clipPath) is not { } settings || ProjectService.Assets?.GuidOf(clipPath) is not { } guid)
                return (null, $"{AssetNames.DisplayName(clipPath)} isn't imported yet");
            if (settings.UseAs != AudioUseAs.Variation)
                return (guid, null);
            AudioEventEntry? owner = settings.OldUsesPlay.Length > 0 ? AudioEventLibrary.Find(settings.OldUsesPlay) : AudioEventLibrary.UsedIn(guid).FirstOrDefault();
            return owner is null
                ? (null, $"{AssetNames.DisplayName(clipPath)} is a variation in no event")
                : (owner.Guid, $"{AssetNames.DisplayName(clipPath)} is a variation: sets {owner.Id}, the event it belongs to");
        }

        public void Preview(string guid)
        {
            if (_preview.IsValid)
                Audio.Stop(_preview);
            _preview = Audio.Play(AudioEvent.FromText(guid), AudioPlayOptions.EditorPreview);
        }

        private static AudioEventChoice ToChoice(AudioEventEntry e)
        {
            List<string> tags = new(e.Tags);
            return new AudioEventChoice(e.Guid, e.Id, e.File?.Variations.Count ?? 0,
                e.Kind == AudioEventKind.Variations ? "Events/" + e.Id : e.Path, tags, e.IsClash);
        }
    }
}
