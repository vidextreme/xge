// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=walls:<Event ID>:<physics material GUID> (in a project with both, with a PhysicsModule): an
    // AudioListener at the origin, a looping AudioSource 6 m ahead and a wall between them, then through play mode, two
    // seconds each: open, a Generic wall, one of the material, open again. Selects the source, and logs [AudioWalls] lines.
    internal static class AudioWallsSmoke
    {
        private const double Step = 2.0;
        private static readonly Vector3 _away = new(50.0f, 0.0f, 3.0f);
        private static readonly Vector3 _between = new(0.0f, 0.0f, 3.0f);

        private static int _frames;
        private static int _stage = -1;
        private static double _time;
        private static long _last;
        private static Actor? _source;
        private static Actor? _wall;

        public static void Update(string mode)
        {
            string[] parts = mode.Split(':');
            if (_stage < 0)
            {
                if (++_frames < 60 || _frames % 30 != 0 || parts.Length < 2 || Audio.Find(parts[0]).IsNone)
                    return;
                Actor listener = Actor.Create("Listener");
                listener.AddTransform();
                listener.AddComponent<AudioListener>();
                _source = Actor.Create("Source");
                _source.AddTransform().LocalPosition = new Vector3(0.0f, 0.0f, 6.0f);
                AudioSource source = _source.AddComponent<AudioSource>();
                source.Event = Audio.Find(parts[0]);
                source.Loop = true;
                _wall = Actor.Create("Wall");
                _wall.AddTransform().LocalPosition = _away;
                ref ColliderShapeData shape = ref _wall.AddComponent<ColliderShape>().Data1;
                shape.Shape = ColliderPrimitive.Box;
                shape.Size = new Vector3(6.0f, 6.0f, 0.2f);
                Selection.Set(_source.ID);
                _stage = 0;
                _last = Environment.TickCount64;
                PlayMode.Play();
                return;
            }
            long now = Environment.TickCount64;
            _time += (now - _last) / 1000.0;
            _last = now;
            if (_time < Step || _source is null || _wall is null)
                return;
            _time = 0.0;
            AudioPlay play = _source.GetComponent<AudioSource>()!.Current;
            bool traced = Audio.TryGetAcoustics(play, out AudioAcoustics a);
            Debug.Log($"[AudioWalls] stage {_stage} at {PlayMode.State}: traced {traced}, walls {a.Walls}, gain {a.DirectGain:0.###}, low-pass {a.LowPassHz:0} Hz");
            switch (_stage++)
            {
                case 0: _wall.GetComponent<Transform>()!.LocalPosition = _between; break;
                case 1: _wall.GetComponent<ColliderShape>()!.Data1.Material = AssetReference.FromText(parts[1]); break;
                case 2: _wall.GetComponent<Transform>()!.LocalPosition = _away; break;
                case 3:
                    PlayMode.Stop();
                    _source = null;
                    Debug.Log("[AudioWalls] done");
                    break;
            }
        }
    }
}
