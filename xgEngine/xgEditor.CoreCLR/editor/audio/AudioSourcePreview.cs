// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The card under an Audio Source: plays its event in the editor with the source's volume and pitch, without distance.
    public sealed class AudioSourcePreview : IComponentPreview
    {
        private AudioPlay _play;

        public string ComponentType => typeof(AudioSource).FullName!;
        public string Title => "Audio Preview";
        public Icon Icon => Icon.Audio;

        public void OnGUI(ActorID actor, object component)
        {
            if (!ComponentData.TryGet(actor, out AudioSourceData data))
                return;
            bool playing = _play.IsPlaying;
            bool usable = Audio.IsAvailable && !data.Event.IsNone;
            string tip = !Audio.IsAvailable ? "The editor has no audio backend" : data.Event.IsNone ? "Pick an event first" : "Plays the event with the source's volume and pitch, without distance";
            using (Gui.Disabled(!usable))
                if (Gui.Button(playing ? "Stop" : "Play"))
                {
                    if (playing)
                        _play.Stop(0.03f);
                    else
                    {
                        AudioPlayOptions options = AudioPlayOptions.EditorPreview;
                        options.Volume = data.Volume;
                        options.Pitch = data.Pitch > 0.0f ? data.Pitch : 1.0f;
                        options.Loop = (data.Flags & AudioSourceFlags.Loop) != 0;
                        _play = Audio.Play(data.Event, options);
                    }
                }
            Gui.Tooltip(tip);
            if (!data.Event.IsNone && Audio.TryGetDistances(data.Event, out float min, out float max, out bool spatial))
                Gui.Label(!spatial || data.SpatialBlend <= 0.0f ? "2D"
                    : $"3D: full volume up to {(data.MinDistance > 0.0f ? data.MinDistance : min):0.##} m, silent from {(data.MaxDistance > 0.0f ? data.MaxDistance : max):0.##} m");
        }

        public void Release()
        {
            _play.Stop(0.03f);
            _play = default;
        }
    }
}
