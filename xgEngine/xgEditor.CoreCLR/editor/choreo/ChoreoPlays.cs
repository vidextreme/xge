// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The plays the editor starts and stops itself: the preview in edit mode, which puts the scene back when it ends, and
    // the breakpoints, which pause the whole game.
    public static class ChoreoPlays
    {
        private sealed record Preview(string Graph, int Play, string Editor, string? Scripts, Transform.Snapshot Transforms, ComponentData.Snapshot Data);

        private static Preview? _preview;
        private static int _generation = -1;
        private static bool _recording;
        private static bool _breakpointsChanged = true;
        private static readonly HashSet<string> _withBreakpoints = new();
        private static (int Play, string Node)? _broke;

        static ChoreoPlays() => ChoreoScripts.Broke += (play, node) =>
        {
            _broke = (play, node);
            if (PlayMode.State == PlayState.Playing)
                PlayMode.Pause();
        };

        public static bool IsPreviewing => _preview is not null;
        public static string PreviewGraph => _preview?.Graph ?? string.Empty;
        // Someone looks at plays: they then keep what they did.
        public static bool Watched { get; set; }

        public static void BreakpointsChanged() => _breakpointsChanged = true;

        // Once a frame.
        public static void Update(float deltaTime)
        {
            ChoreoUserState.Update();
            if (ProjectService.Current is null)
                return;
            bool fresh = _generation != ChoreoScripts.Generation;
            _generation = ChoreoScripts.Generation;
            if (fresh || _recording != Watched)
            {
                _recording = Watched;
                ChoreoScripts.SetRecording(Watched);
            }
            if (fresh || _breakpointsChanged)
                PushBreakpoints();
            if (_broke is { } broke)
            {
                _broke = null;
                ChoreoGraphEditorPanel.ShowBreak(broke.Play, broke.Node);
            }
            if (_preview is not { } preview)
                return;
            if (!ChoreoScripts.IsBroken)
                ChoreoScripts.UpdatePreviews(deltaTime);
            if (!IsRunning(preview))
                EndPreview();
        }

        private static bool IsRunning(Preview preview)
        {
            foreach (JsonNode? play in JsonNode.Parse(ChoreoScripts.Plays(preview.Graph)) as JsonArray ?? new JsonArray())
                if (play!["id"]!.GetValue<int>() == preview.Play)
                    return play["state"]!.GetValue<string>() is "playing" or "paused" or "winding down" or "suspended";
            return false;
        }

        private static void PushBreakpoints()
        {
            _breakpointsChanged = false;
            HashSet<string> now = new();
            foreach ((string guid, string[] nodes) in ChoreoUserState.Breakpoints())
            {
                ChoreoScripts.SetBreakpoints(guid, nodes);
                now.Add(guid);
            }
            foreach (string guid in _withBreakpoints)
                if (!now.Contains(guid))
                    ChoreoScripts.SetBreakpoints(guid, Array.Empty<string>());
            _withBreakpoints.Clear();
            _withBreakpoints.UnionWith(now);
        }

        // Plays on from a breakpoint. With next, it pauses again at the next node any flow reaches.
        public static void Continue(bool next)
        {
            if (!ChoreoScripts.IsBroken)
                return;
            ChoreoScripts.Continue(next);
            if (PlayMode.State == PlayState.Paused && !ChoreoScripts.IsBroken)
                PlayMode.Resume();
        }

        // The editor's Resume also goes on from a breakpoint.
        public static void OnResume()
        {
            if (ChoreoScripts.IsBroken)
                ChoreoScripts.Continue(false);
        }

        // Previews the graph on the actor with its Choreo Driver. started gets the play's id, 0 when it can't start.
        public static void StartPreview(ActorID actor, string graph, Action<int> started) =>
            StartPreview(graph, ActorTree.GetName(actor), () => ChoreoScripts.StartPreview((ulong)actor, graph), started);

        public static void StartPreview(string graph, string where, Func<int> start, Action<int> started) => ScriptRuntime.RunBetweenFrames(() =>
        {
            EndNow();
            if (PlayMode.IsActive)
                return;
            string editor = ReloadState.Capture();
            string? scripts = ProjectService.HasScripts ? ProjectService.CaptureScripts() : null;
            Transform.Snapshot transforms = Transform.Snapshot.Capture();
            ComponentData.Snapshot data = ComponentData.Snapshot.Capture();
            Watched = true;
            ChoreoScripts.SetRecording(true);
            int play = start();
            if (play != 0)
                _preview = new Preview(graph, play, editor, scripts, transforms, data);
            Debug.Log(play != 0 ? $"[Choreo] Preview started on {where}" : "[Choreo] The preview couldn't start");
            started(play);
        });

        public static void EndPreview()
        {
            if (_preview is not null)
                ScriptRuntime.RunBetweenFrames(EndNow);
        }

        // Between frames: ends the preview and puts the scene back.
        public static void EndNow()
        {
            if (_preview is not { } preview)
                return;
            _preview = null;
            ChoreoScripts.StopPreviews();
            ReloadState.DestroyActorsExcept(preview.Editor);
            ReloadState.Apply(preview.Editor);
            if (preview.Scripts is { } scripts)
                ProjectService.ApplyToScripts(scripts);
            preview.Transforms.Restore();
            preview.Data.Restore();
            Debug.Log("[Choreo] Preview ended, scene put back");
        }
    }
}
