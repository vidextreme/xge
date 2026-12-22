// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Audio: the voice limit, occlusion and the buses at a glance (ProjectSettings/Audio.json); the Audio Mixer panel edits the buses.
    // It works on the mixer's own draft, so Apply also saves what the panel changed.
    [ProjectSettingsPage("Audio", Icon = "Audio", Priority = 26, Id = AudioProjectSettings.Id, Tooltip = "The voice limit, walls and the mixer's buses")]
    internal sealed class AudioSettingsPage : ISettingsPage
    {
        private sealed class Driver : ISettingsDriver
        {
            public Driver(string label) => Label = label;

            public string Label { get; }
            public bool HasPendingChanges => AudioMixerDriver.Shared.HasPendingChanges;
            public string? LoadError => AudioMixerDriver.Shared.Error is { } error ? $"Audio.json can't be read, so it's left as it is: {error}" : null;

            public void Apply()
            {
                if (AudioMixerDriver.Shared.Save() is { } error)
                    Debug.LogWarning($"[AudioMixer] Not saved: {error}");
            }

            public void Revert() => AudioMixerDriver.Shared.Revert();

            public void Dispose() { }
        }

        private readonly LayerMaskField _layers = new();

        public ISettingsDriver CreateDriver(SettingsPageContext context) => new Driver(context.Relative(context.DefaultPath(SettingsScope.Shared)));

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            AudioMixerDriver mixer = AudioMixerDriver.Shared;
            SettingsCard voices = new SettingsCard("Limits and Occlusion", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.Clock,
                Description = "Past the voice limit, low priorities go silent. Rays find walls between sounds and the listener.",
            }
                .Add(Setting.Int(AudioProjectSettings.MaxVoicesKey, "Max Voices", () => mixer.Draft.MaxVoices, value =>
                {
                    mixer.Draft.MaxVoices = value;
                    mixer.Changed();
                }, value => value < 1 || value > AudioProjectSettings.MostVoices ? $"Between 1 and {AudioProjectSettings.MostVoices}" : null,
                    "How many sounds are heard at once in the whole project", "voices limit polyphony virtual priority", "voices"))
                .Add(Setting.Int(AudioProjectSettings.RaysPerFrameKey, "Rays Per Frame", () => mixer.Draft.RaysPerFrame, value =>
                {
                    mixer.Draft.RaysPerFrame = value;
                    mixer.Changed();
                }, value => value < 1 || value > AudioProjectSettings.MostRays ? $"Between 1 and {AudioProjectSettings.MostRays}" : null,
                    "How many rays look for walls each frame. The sounds share them, close and important ones first; with fewer, walls are noticed later", "occlusion walls ray budget", "rays"))
                .Add(new Setting(AudioProjectSettings.IgnoredLayersKey, "Occlusion Layers", () =>
                {
                    uint mask = mixer.Draft.OcclusionLayers;
                    if (_layers.Draw("occlusion", "Occlusion Layers", ref mask, "Colliders on these layers muffle sound; leave out layers such as foliage"))
                    {
                        mixer.Draft.OcclusionLayers = mask;
                        mixer.Changed();
                    }
                }) { Tooltip = "Which collision layers are walls for sound", Keywords = "occlusion transmission walls layer mask" });
            SettingsCard buses = new SettingsCard("Buses", SettingsScope.Shared, driver.Label) { Icon = Icon.Stack }
                .Add(new Setting(AudioProjectSettings.BusesKey, "Buses", () =>
                {
                    foreach ((AudioBus bus, int depth) in mixer.Draft.Tree())
                    {
                        string limit = bus.MaxVoices > 0 ? $", at most {bus.MaxVoices} voices" : string.Empty;
                        Gui.PropertyLabel(new string(' ', depth * 3) + bus.Name, $"{AudioProjectSettings.ToDecibels(bus.Volume)} dB{(bus.Mute ? ", muted" : string.Empty)}{limit}");
                    }
                    if (Gui.Button("Open Audio Mixer"))
                        AudioMixerPanel.Open();
                }) { Tooltip = "Edited in the Audio Mixer", Keywords = "bus mixer volume mute music effects voice ui" });
            return new[] { voices, buses };
        }
    }
}
