// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook XG_AUDIO_TEST=rooms:<Event ID> (in a project with that event, with a PhysicsModule): a wall with a doorway
    // 2.0 x 2.1 m, a portal put roughly in it and fitted, a source behind the wall and a hall 40 m away. Then play mode, two
    // seconds each: open, a door in the doorway, open again, the listener in the hall. Selects the portal, then the source
    // (or the listener with :listener after the event), and logs [AudioRooms] lines. Edges can be dragged between frames 130
    // and 230 with XG_UI_TEST_GIZMO=Opening:select:drag=right,40,0.
    internal static class AudioRoomsSmoke
    {
        private const int PlayFrame = 240;
        private const double Step = 2.0;

        private static int _frames;
        private static int _playAt = -1;
        private static int _stage = -1;
        private static double _time;
        private static long _last;
        private static Actor? _source, _door, _portal, _listener;

        private static Actor Box(string name, Vector3 position, Vector3 size)
        {
            Actor actor = Actor.Create(name);
            actor.AddTransform().LocalPosition = position;
            ref ColliderShapeData shape = ref actor.AddComponent<ColliderShape>().Data1;
            shape.Shape = ColliderPrimitive.Box;
            shape.Size = size;
            return actor;
        }

        private static void Report(string when)
        {
            Vector2 size = _portal!.GetComponent<AudioPortal>()!.Size;
            Vector3 at = _portal.GetComponent<Transform>()!.Position;
            Debug.Log(FormattableString.Invariant($"[AudioRooms] portal {when}: {size.x:0.00} x {size.y:0.00} at ({at.x:0.00}, {at.y:0.00}, {at.z:0.00})"));
        }

        public static void Update(string mode)
        {
            string[] parts = mode.Split(':');
            _frames++;
            if (_portal is null)
            {
                if (_frames < 60 || _frames % 10 != 0 || Audio.Find(parts[0]).IsNone)
                    return;
                Box("Wall Left", new Vector3(-6.0f, 0.0f, 5.0f), new Vector3(10.0f, 4.0f, 0.2f));
                Box("Wall Right", new Vector3(6.0f, 0.0f, 5.0f), new Vector3(10.0f, 4.0f, 0.2f));
                Box("Lintel", new Vector3(0.0f, 1.55f, 5.0f), new Vector3(2.0f, 0.9f, 0.2f));
                Box("Ground", new Vector3(0.0f, -1.1f, 5.0f), new Vector3(20.0f, 0.2f, 20.0f));
                _door = Box("Door", new Vector3(50.0f, 0.05f, 5.0f), new Vector3(2.0f, 2.1f, 0.1f));
                _portal = Actor.Create("Opening");
                _portal.AddTransform().LocalPosition = new Vector3(0.3f, 0.2f, 5.0f);
                _portal.AddComponent<AudioPortal>();
                Actor hall = Actor.Create("Hall");
                hall.AddTransform().LocalPosition = new Vector3(0.0f, 0.0f, -40.0f);
                hall.AddComponent<ReverbZone>().Decay = 3.0f;
                _listener = Actor.Create("Listener");
                _listener.AddTransform();
                _listener.AddComponent<AudioListener>();
                _source = Actor.Create("Source");
                _source.AddTransform().LocalPosition = new Vector3(4.0f, 0.0f, 9.0f);
                AudioSource source = _source.AddComponent<AudioSource>();
                source.Event = Audio.Find(parts[0]);
                source.Loop = true;
                Selection.Set(_portal.ID);
                _playAt = Math.Max(PlayFrame, _frames + 40);
                return;
            }
            if (_stage < 0)
            {
                if (_playAt - _frames == 30 || _frames == 125)
                {
                    if (_portal.GetComponent<Transform>()!.Position.x == 0.3f)
                    {
                        bool fitted = AudioPortalFit.Fit(_portal.ID, out string message);
                        Debug.Log($"[AudioRooms] fit {fitted}: {message}");
                    }
                    Report("fitted");
                }
                if (_frames < _playAt)
                    return;
                Report("before play");
                Selection.Set(parts.Contains("listener") ? _listener!.ID : _source!.ID);
                _stage = 0;
                _last = Environment.TickCount64;
                PlayMode.Play();
                return;
            }
            long now = Environment.TickCount64;
            _time += (now - _last) / 1000.0;
            _last = now;
            if (_time < Step || _stage > 3)
                return;
            _time = 0.0;
            AudioPlay play = _source!.GetComponent<AudioSource>()!.Current;
            bool traced = Audio.TryGetAcoustics(play, out AudioAcoustics a);
            AudioStats stats = Audio.Stats;
            Debug.Log(FormattableString.Invariant($"[AudioRooms] stage {_stage}: traced {traced}, walls {a.Walls}, gain {a.DirectGain:0.###}, low-pass {a.LowPassHz:0} Hz, portal {a.Portal.Value == _portal.ID.Value} share {a.PortalShare:0.##} at ({a.PortalPoint.x:0.0}, {a.PortalPoint.y:0.0}, {a.PortalPoint.z:0.0}), rays {stats.Rays} of {stats.RaysPerFrame}, reverb {stats.ReverbWet:0.##} for {stats.ReverbDecay:0.0} s, audio thread {stats.BackendLoad * 100.0f:0.0}%"));
            switch (_stage++)
            {
                case 0: _door!.GetComponent<Transform>()!.LocalPosition = new Vector3(0.0f, 0.05f, 5.0f); break;
                case 1: _door!.GetComponent<Transform>()!.LocalPosition = new Vector3(50.0f, 0.05f, 5.0f); break;
                case 2: _listener!.GetComponent<Transform>()!.LocalPosition = new Vector3(0.0f, 0.0f, -40.0f); break;
                case 3:
                    PlayMode.Stop();
                    Debug.Log("[AudioRooms] done");
                    break;
            }
        }
    }
}
