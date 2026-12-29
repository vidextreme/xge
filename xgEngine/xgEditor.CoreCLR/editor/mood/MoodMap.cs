// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The mood stack as the view used last sees it: every scene, zone and pushed mood, with what the engine reports.
    internal static class MoodMap
    {
        // Whether the Scene view's camera counts for Mood Zones, like the game's.
        public static bool LivePreview { get; set; } = true;

        public static bool IsGame => RenderViewPanel.LastUsed is GamePanel;

        // The Scene view's camera, or a place outside every zone while Live Preview is off.
        public static Vector3 SceneEye
        {
            get
            {
                if (!LivePreview)
                    return Moods.OutsideZones;
                PipelineEditorView.SceneCamera(out Vector3 eye, out _, out _, out _);
                return eye;
            }
        }

        // Where the view used last looks from.
        public static Vector3 Eye
        {
            get
            {
                if (RenderViewPanel.LastUsed is not GamePanel game)
                    return SceneEye;
                if (game.CameraActor.Value != 0 && Transform.Exists(game.CameraActor))
                    return Transform.Of(game.CameraActor).World.Position;
                game.GetCamera(out Vector3 eye, out _, out _, out _);
                return eye;
            }
        }

        // Where the sound is heard from: the listener in play mode, else the Scene view's camera.
        public static Vector3 Ear => PlayMode.IsActive ? Audio.ListenerPosition : SceneEye;

        // The stack at the eye, but a zone the eye is out of that changes the audio counts as much as it is heard.
        public static MoodStackEntry[] Stack()
        {
            MoodStackEntry[] seen = Moods.StackAt(Eye);
            MoodStackEntry[] heard = Moods.StackAt(Ear);
            for (int i = 0; i < seen.Length && i < heard.Length; i++)
                if (seen[i].Layer == MoodLayer.Zone && PartsOf(seen[i]) is { Audio: true } parts && (!parts.Visuals || seen[i].Weight <= 0.0f))
                    seen[i].Weight = heard[i].Weight;
            return seen;
        }

        public static string NameOf(ResourceGUID mood)
        {
            if (mood.IsZero)
                return "No Mood";
            return ProjectService.Assets?.PathOf(mood.ToString()) is string path ? AssetNames.DisplayName(path) : "Missing Mood";
        }

        public static EditorScene? SceneOf(uint id) => SceneManager.Scenes.FirstOrDefault(s => s.Id == id);

        public static string SceneName(uint id) => SceneOf(id)?.Name ?? "Game Scene";

        // The scene that would be in use without the one that is.
        public static SceneRenderSettings? NextInLine(SceneRenderSettings[] scenes, uint inUse) =>
            scenes.Where(s => !s.IsEmpty && s.Id != inUse)
                .OrderBy(s => s.Behavior == SceneBehavior.RetainCurrent)
                .ThenByDescending(s => s.Priority)
                .ThenBy(s => s.Behavior == SceneBehavior.RetainCurrent ? (long)s.Id : -(long)s.Id)
                .Cast<SceneRenderSettings?>().FirstOrDefault();

        // Whether a mood changes the visuals and the audio, with unapplied edits.
        public static (bool Visuals, bool Audio) PartsOf(in MoodStackEntry entry) =>
            entry.Script != 0 ? (true, Moods.GetMadeValue(entry.Script, Moods.ReverbSection, "Wet") is not null || Moods.GetMadeValue(entry.Script, Moods.ReverbSection, "Decay") is not null)
                : PartsOf(entry.Mood);

        public static (bool Visuals, bool Audio) PartsOf(ResourceGUID mood) =>
            !mood.IsZero && MoodDraft.Of(mood.ToString()) is { } draft ? (draft.Draft.Visuals, draft.Draft.Audio) : (false, false);
    }

    // Plays one transition of the stack in the views without changing a scene, a zone or a file. It holds at the end.
    internal static class MoodPreviewer
    {
        private const float DefaultSeconds = 2.0f;
        private const float ScriptSeconds = 3.0f;

        private static MoodPreview _shown;
        private static float _seconds;
        private static bool _runs;
        private static long _last;
        private static bool _playing;

        public static bool IsActive { get; private set; }
        public static string Name { get; private set; } = string.Empty;
        // The node it belongs to on the Mood Map.
        public static string Node { get; private set; } = string.Empty;
        public static float Time { get; private set; }

        public static void Project() => Start("project", "Project", new MoodPreview { Layer = MoodLayer.Project }, DefaultSeconds);

        public static void Zone(ulong actor, string name) => Start($"zone:{actor}", name, new MoodPreview { Layer = MoodLayer.Zone, Id = actor }, DefaultSeconds);

        public static void Script(ulong handle, string name) => Start($"script:{handle}", name, new MoodPreview { Layer = MoodLayer.Script, Id = handle }, ScriptSeconds);

        // A waiting scene fades from the one in use; the one in use from the next in line.
        public static void Scene(uint id)
        {
            SceneRenderSettings[] scenes = Moods.GetScenes();
            if (scenes.FirstOrDefault(s => s.Id == id) is not { Id: not 0 } scene)
                return;
            uint inUse = Moods.SceneInUse;
            ResourceGUID from = (id == inUse ? MoodMap.NextInLine(scenes, inUse) : scenes.Cast<SceneRenderSettings?>().FirstOrDefault(s => s!.Value.Id == inUse))?.Mood ?? default;
            Start($"scene:{id}", MoodMap.SceneName(id), new MoodPreview { Layer = MoodLayer.Scene, Id = id, From = from, To = scene.Mood }, scene.BlendDuration);
        }

        public static void Scrub(float time)
        {
            _runs = false;
            Time = Math.Clamp(time, 0.0f, 1.0f);
        }

        public static void Stop()
        {
            if (!IsActive)
                return;
            IsActive = false;
            Node = string.Empty;
            Moods.SetPreview(null);
        }

        public static void Update()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            float dt = _last == 0 ? 0.0f : (float)((now - _last) / (double)System.Diagnostics.Stopwatch.Frequency);
            _last = now;
            if (!IsActive)
                return;
            bool gone = _shown.Layer switch
            {
                MoodLayer.Zone => ActorTree.GetName(new ActorID(_shown.Id)).Length == 0,
                MoodLayer.Scene => Moods.GetScenes().All(s => s.Id != _shown.Id),
                _ => false,
            };
            if (gone || _playing != PlayMode.IsActive)
            {
                Stop();
                return;
            }
            if (_runs)
                Time = _seconds > 0.0f ? MathF.Min(Time + MathF.Min(dt, 0.1f) / _seconds, 1.0f) : 1.0f;
            _runs &= Time < 1.0f;
            _shown.Weight = Time;
            Moods.SetPreview(_shown);
        }

        private static void Start(string node, string name, MoodPreview preview, float seconds)
        {
            (IsActive, Node, Name, _shown, _seconds, _runs, Time) = (true, node, name, preview, seconds, true, 0.0f);
            _playing = PlayMode.IsActive;
        }
    }
}
