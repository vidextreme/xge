// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System;
using System.Linq;
using xg;
using xg.math;

namespace xg.editor
{
    // Test hook XG_AUDIO_TEST=managed (with an AudioModule, e.g. xgAudioMiniaudio; add XG_AUDIO_RENDER=<file.wav> to render
    // instead of using the device): makes a 440 Hz tone in C#, plays it 2D for 0.5 s, then a looping spatial copy on an actor
    // 3 m to the right for 0.5 s, destroys the actor (which ends the play) and logs [AudioManaged] lines.
    internal static class AudioSmoke
    {
        static int _frames = -1;
        static AudioSound _tone;
        static AudioPlay _flat, _spatial;
        static Actor? _emitter;
        static System.Diagnostics.Stopwatch? _clock;
        static int _stage;

        static float[] Tone(float hz, float seconds, int rate)
        {
            float[] samples = new float[(int)(seconds * rate)];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = 0.25f * MathF.Sin(2.0f * MathF.PI * hz * i / rate);
            return samples;
        }

        static int _clipFrames = -1;
        static AudioPlay _clipPlay, _eventPlay;

        // XG_AUDIO_TEST=clip:<Event ID>[,<Event ID>...] (in a project with those clips): waits until the Event IDs are
        // known, plays the first by name at an actor 3 m to the right and the others by their AudioEvent, then logs
        // [AudioClip] lines.
        static void UpdateClips(string ids)
        {
            _clipFrames++;
            string[] names = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (_stage == 1 && _clock is { } clock && clock.Elapsed.TotalSeconds >= 1.5)
            {
                AudioStats stats = Audio.Stats;
                Debug.Log($"[AudioClip] after 1.5 s: event play {_eventPlay.IsPlaying}, by-name play {_clipPlay.IsPlaying}, sounds {stats.Sounds}, plays {stats.Plays}");
                Debug.Log($"[AudioClip] unknown ID plays {Audio.Play("NoSuchEvent").IsValid}");
                _stage = 3;
            }
            if (_stage != 0 || _clipFrames < 60 || _clipFrames % 30 != 0)
                return;
            foreach (string name in names)
                if (Audio.Find(name).IsNone)
                {
                    if (_clipFrames % 300 == 0)
                        Debug.Log($"[AudioClip] waiting for the event '{name}'");
                    return;
                }
            Audio.SetListener(Vector3.Zero(), new Vector3(0, 0, 1), new Vector3(0, 1, 0));
            _emitter = Actor.Create("ClipEmitter");
            _emitter.AddTransform().LocalPosition = new Vector3(3, 0, 0);
            _clipPlay = Audio.Play(names[0], _emitter);
            Debug.Log($"[AudioClip] '{names[0]}' by name at the actor: {_clipPlay.IsValid}, playing {_clipPlay.IsPlaying}");
            foreach (string name in names.Skip(1))
            {
                AudioEvent e = Audio.Find(name);
                _eventPlay = e.Play();
                Debug.Log($"[AudioClip] '{name}' by AudioEvent {e}: {_eventPlay.IsValid}");
            }
            AudioStats s = Audio.Stats;
            Debug.Log($"[AudioClip] sounds {s.Sounds}, plays {s.Plays}, emitters {s.Emitters}, backend voices {s.BackendVoices}");
            _clock = System.Diagnostics.Stopwatch.StartNew();
            _stage = 1;
        }

        public static void Update()
        {
            string? mode = Environment.GetEnvironmentVariable("XG_AUDIO_TEST");
            if (mode is not null && mode.StartsWith("clip:", StringComparison.Ordinal))
            {
                UpdateClips(mode[5..]);
                return;
            }
            if (mode is not null && mode.StartsWith("stream:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioStreamSmoke.Update(mode[7..]);
                return;
            }
            if (mode is not null && mode.StartsWith("walls:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioWallsSmoke.Update(mode[6..]);
                return;
            }
            if (mode is not null && mode.StartsWith("play:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioPlaySmoke.Update(mode[5..]);
                return;
            }
            if (mode is not null && mode.StartsWith("rooms:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioRoomsSmoke.Update(mode[6..]);
                return;
            }
            if (mode is not null && mode.StartsWith("source:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioSourceSmoke.Update(mode[7..]);
                return;
            }
            if (mode is not null && mode.StartsWith("variations:", StringComparison.Ordinal))
            {
                xgEditor.CoreCLR.AudioEventsSmoke.Update(mode[11..]);
                return;
            }
            if (mode != "managed")
                return;
            _frames++;
            if (_frames == 30)
            {
                Debug.Log($"[AudioManaged] available {Audio.IsAvailable}, backend '{Audio.BackendName}', caps {Audio.Capabilities}");
                _tone = Audio.CreateClip("tone440", Tone(440.0f, 0.25f, 48000), 1, 48000);
                _flat = Audio.Play(_tone);
                _clock = System.Diagnostics.Stopwatch.StartNew();
                Debug.Log($"[AudioManaged] tone {_tone.IsValid}, 2D play {_flat.IsValid}, playing {_flat.IsPlaying}");
                _stage = 1;
            }
            if (_clock is null)
                return;
            double t = _clock.Elapsed.TotalSeconds;
            if (_stage == 1 && t >= 0.5)
            {
                Debug.Log($"[AudioManaged] 2D play finished by itself {!_flat.IsPlaying}");
                Audio.SetListener(Vector3.Zero(), new Vector3(0, 0, 1), new Vector3(0, 1, 0));
                _emitter = Actor.Create("AudioEmitter");
                _emitter.AddTransform().LocalPosition = new Vector3(3, 0, 0);
                AudioPlayOptions options = AudioPlayOptions.At(_emitter);
                options.Loop = true;
                _spatial = Audio.Play(_tone, options);
                AudioStats stats = Audio.Stats;
                Debug.Log($"[AudioManaged] spatial play {_spatial.IsValid}, plays {stats.Plays}, emitters {stats.Emitters}, backend voices {stats.BackendVoices}");
                _stage = 2;
            }
            else if (_stage == 2 && t >= 1.0)
            {
                Debug.Log($"[AudioManaged] looping play still playing {_spatial.IsPlaying}");
                _emitter?.Destroy();
                _stage = 3;
            }
            else if (_stage == 3 && t >= 1.1)
            {
                AudioStats stats = Audio.Stats;
                Debug.Log($"[AudioManaged] after destroying the emitter: playing {_spatial.IsPlaying}, plays {stats.Plays}, emitters {stats.Emitters}");
                Audio.Destroy(_tone);
                Debug.Log($"[AudioManaged] done, sounds {Audio.Stats.Sounds}");
                _stage = 4;
            }
        }
    }
}
