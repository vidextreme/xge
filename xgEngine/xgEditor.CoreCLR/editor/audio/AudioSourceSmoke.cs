// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=source:<Event ID> (in a project with that 3D event): an AudioListener at the origin and a
    // looping AudioSource 5 m to its left, then through play mode, one second each: left, right, far, at half volume,
    // paused, resumed, listener turned around, stopped. Selects the source, and logs [AudioSource] lines.
    internal static class AudioSourceSmoke
    {
        private const double Step = 1.0;

        private static int _frames;
        private static int _stage = -1;
        private static double _time;
        private static long _last;
        private static Actor? _source;
        private static Actor? _listener;

        public static void Update(string id)
        {
            if (_stage < 0)
            {
                if (++_frames < 60 || _frames % 30 != 0 || Audio.Find(id).IsNone)
                    return;
                _listener = Actor.Create("Listener");
                _listener.AddTransform();
                _listener.AddComponent<AudioListener>();
                _source = Actor.Create("Source");
                _source.AddTransform().LocalPosition = new Vector3(-5.0f, 0.0f, 0.0f);
                AudioSource source = _source.AddComponent<AudioSource>();
                source.Event = Audio.Find(id);
                source.Loop = true;
                Selection.Set(_source.ID);
                Debug.Log($"[AudioSource] distances {Audio.TryGetDistances(source.Event, out float min, out float max, out bool spatial)}: {min} to {max} m, 3D {spatial}");
                _stage = 0;
                _last = Environment.TickCount64;
                return;
            }
            long now = Environment.TickCount64;
            _time += (now - _last) / 1000.0;
            _last = now;
            if (_time < Step || _source is null || _listener is null)
                return;
            _time = 0.0;
            AudioSource component = _source.GetComponent<AudioSource>()!;
            Transform place = _source.GetComponent<Transform>()!;
            Debug.Log($"[AudioSource] stage {_stage} ends at {PlayMode.State}: playing {component.IsPlaying}, plays {Audio.Stats.Plays}, voices {Audio.Stats.BackendVoices}");
            switch (_stage++)
            {
                case 0: PlayMode.Play(); break;
                case 1: place.LocalPosition = new Vector3(5.0f, 0.0f, 0.0f); break;
                case 2: place.LocalPosition = new Vector3(20.0f, 0.0f, 0.0f); break;
                case 3:
                    place.LocalPosition = new Vector3(5.0f, 0.0f, 0.0f);
                    component.Volume = 0.5f;
                    break;
                case 4: PlayMode.Pause(); break;
                case 5: PlayMode.Resume(); break;
                case 6: _listener.GetComponent<Transform>()!.LocalRotation = new Quaternion(0.0f, 1.0f, 0.0f, 0.0f); break;
                case 7: component.Stop(0.1f); break;
                case 8:
                    component.Play();
                    PlayMode.Stop();
                    break;
                case 9:
                    Debug.Log("[AudioSource] done");
                    _source = null;
                    break;
            }
        }
    }
}
