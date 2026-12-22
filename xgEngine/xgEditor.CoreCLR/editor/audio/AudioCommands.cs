// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

[assembly: ToolCategory("Audio", Icon = "Audio", Priority = 20, Tooltip = "Sound in the scene")]
[assembly: ToolGroup("Audio", "Create", Width = 170.0f, Priority = 0, Tooltip = "Add sound to the scene")]
[assembly: ToolGroup("Audio", "Panels", Width = 170.0f, Priority = 1, Tooltip = "The project's sounds, their mix, and what plays now")]
[assembly: ToolGroup("Audio", "Overlays", Width = 170.0f, Priority = 2, Tooltip = "What the audio components draw in the Scene view")]

namespace xgEditor.CoreCLR
{
    // Tools ribbon > Audio.
    public static class AudioCommands
    {
        [ToolButton("Create Audio Source", Category = "Audio", Group = "Create", Icon = nameof(Icon.Audio), Priority = 0,
            Tooltip = "Add an actor that plays an audio event, next to the selected actor or group")]
        public static void CreateSource() => Create<AudioSource>("Audio Source");

        [ToolButton("Create Audio Portal", Category = "Audio", Group = "Create", Icon = nameof(Icon.Rect), Priority = 1,
            Tooltip = "Add an opening that sound passes, such as a doorway")]
        public static void CreatePortal() => Create<AudioPortal>("Audio Portal");

        [ToolButton("Create Reverb Zone", Category = "Audio", Group = "Create", Icon = nameof(Icon.Sphere), Priority = 2,
            Tooltip = "Add a room's echo")]
        public static void CreateZone() => Create<ReverbZone>("Reverb Zone");

        [ToolButton("Audio Events", Category = "Audio", Group = "Panels", Icon = nameof(Icon.Note), Priority = 0, Tooltip = "Open the Audio Events panel")]
        public static void OpenEvents() => AudioEventsPanel.Open(null);

        [ToolButton("Audio Mixer", Category = "Audio", Group = "Panels", Icon = nameof(Icon.Stack), Priority = 1, Tooltip = "Open the Audio Mixer panel")]
        public static void OpenMixer() => AudioMixerPanel.Open();

        [ToolButton("Audio", Category = "Audio", Group = "Panels", Icon = nameof(Icon.Stats), Priority = 2, Tooltip = "Open the Audio panel: what plays now")]
        public static void OpenAudio() => AudioPanel.Show();

        [ToolToggle("Distances", Category = "Audio", Group = "Overlays", Icon = nameof(Icon.Move), Priority = 0, State = nameof(ShowsDistances),
            Tooltip = "The selected Audio Source's distances and cone")]
        public static bool Distances(bool on) => Show(AudioOverlays.Distances, on);

        [ToolToggle("Rays", Category = "Audio", Group = "Overlays", Icon = nameof(Icon.Link), Priority = 1, State = nameof(ShowsRays),
            Tooltip = "The selected Audio Source's rays during play: green clear, amber through a wall, red blocked, cyan through a portal")]
        public static bool Rays(bool on) => Show(AudioOverlays.Rays, on);

        [ToolToggle("Reverb Zones", Category = "Audio", Group = "Overlays", Icon = nameof(Icon.Sphere), Priority = 2, State = nameof(ShowsZones),
            Tooltip = "Every Reverb Zone")]
        public static bool Zones(bool on) => Show(AudioOverlays.ReverbZones, on);

        [ToolToggle("Portals", Category = "Audio", Group = "Overlays", Icon = nameof(Icon.Rect), Priority = 3, State = nameof(ShowsPortals),
            Tooltip = "Every Audio Portal, and the selected one's handles")]
        public static bool Portals(bool on) => Show(AudioOverlays.Portals, on);

        public static bool ShowsDistances() => AudioGizmos.Shows(AudioOverlays.Distances);
        public static bool ShowsRays() => AudioGizmos.Shows(AudioOverlays.Rays);
        public static bool ShowsZones() => AudioGizmos.Shows(AudioOverlays.ReverbZones);
        public static bool ShowsPortals() => AudioGizmos.Shows(AudioOverlays.Portals);

        private static bool Show(AudioOverlays overlay, bool on)
        {
            AudioGizmos.Shown = on ? AudioGizmos.Shown | overlay : AudioGizmos.Shown & ~overlay;
            return on;
        }

        private static void Create<T>(string name) where T : Component, new()
        {
            if (SceneManager.CreateActor(name, SceneManager.CurrentPlace()) is not { } actor)
                return;
            actor.AddTransform();
            actor.AddComponent<T>();
            SceneManager.Touch(SceneManager.SceneOf(actor.ID));
            SceneCommands.Select(actor);
        }
    }
}
