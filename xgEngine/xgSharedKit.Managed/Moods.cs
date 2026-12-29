// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    // The render settings of a loaded scene (xg::SceneRenderSettings): asset GUIDs of its pipeline and mood (zero = none)
    // and how it competes with other loaded scenes. BlendDuration is in seconds; Id comes from Moods.ReserveScene.
    [StructLayout(LayoutKind.Sequential)]
    public struct SceneRenderSettings
    {
        public ResourceGUID Pipeline;
        public ResourceGUID Mood;
        public SceneBehavior Behavior;
        public int Priority;
        public float BlendDuration;
        public uint Id;

        public readonly bool IsEmpty => Pipeline.IsZero && Mood.IsZero;
    }

    // The stack of moods (.xpp) the views are drawn with, lowest to highest: the project's default, the one of the scene in
    // use, the Mood Zones a camera is in, then the moods scripts pushed.
    public static unsafe partial class Moods
    {
        private const string NativeLib = "xgScriptNative";

        // The sections of a mood that belong to no render feature.
        public const string EnvironmentSection = "xg.Environment";
        public const string OutputSection = "xg.OutputTransform";

        // The project's default mood by asset GUID; null = none.
        public static void SetProject(ResourceGUID? mood)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            ResourceGUID guid = mood ?? default;
            XG_RenderSetProjectMood(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, mood is null ? null : &guid);
        }

        // Lays a mood over all scenes and zones for every camera, fading in over fadeSeconds of real time (a mood that still
        // loads starts to fade once it is there). Later pushes cover earlier ones. Pop the handle to end it; what a module
        // pushed also ends when play mode stops or the module unloads.
        public static MoodHandle Push(AssetReference mood, float fadeSeconds = 0.0f) => Push(mood.Guid, 0, fadeSeconds);

        public static MoodHandle Push(Mood mood, float fadeSeconds = 0.0f) => Push(default, mood.Id, fadeSeconds);

        private static MoodHandle Push(ResourceGUID mood, ulong made, float fadeSeconds)
        {
            ScriptThread.CheckMain("Moods.Push");
            if (ScriptRuntime._enginePtr == 0)
                return default;
            ulong handle = XG_RenderPushMood(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &mood, made, fadeSeconds);
            if (handle == 0)
                Debug.LogWarning("[Moods] There is no mood to push (None, or already disposed)");
            return new MoodHandle(handle);
        }

        // The Id for a scene that is about to load. They grow, so of equal scenes the one requested last wins.
        public static uint ReserveScene() => ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderReserveSceneId(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);

        // The settings of the scenes this module loaded. Of all modules' scenes with a pipeline or a mood one is in use:
        // Override beats Retain Current, then the higher Priority, then the one requested last (Retain Current: first).
        public static void SetScenes(ReadOnlySpan<SceneRenderSettings> scenes)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            fixed (SceneRenderSettings* data = scenes)
                XG_RenderSetSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, data, (uint)scenes.Length);
        }

        // Adds the settings of one more scene this module loaded, also of one without a pipeline or a mood: the first scene
        // of all shows at once, later ones fade.
        public static void AddScene(in SceneRenderSettings scene)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            SceneRenderSettings settings = scene;
            XG_RenderAddSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &settings);
        }

        public static void RemoveScene(uint scene)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderRemoveSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, scene);
        }

        // The Id of the scene whose pipeline and mood are in use (0 = none).
        public static uint SceneInUse => ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderGetSceneInUse(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);

        // Drops the scene settings and the pushed moods of a module and ends every scene fade at once (when play mode stops
        // or the module unloads).
        public static void Clear(uint moduleId)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderClearMoods(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, moduleId);
        }

        // The mood on top of a setting (by feature type id or section, and setting name) for a camera at position: a zero
        // GUID for a mood made by a script, null when none overrides it there.
        public static ResourceGUID? At(string type, string setting, Vector3 position)
        {
            if (ScriptRuntime._enginePtr == 0)
                return null;
            float* at = stackalloc float[3] { position.x, position.y, position.z };
            ResourceGUID mood = default;
            return XG_RenderGetMoodAt(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type, setting, at, &mood) != 0 ? mood : null;
        }

        // A setting of the environment or the output transform as a camera at position sees it (null without a renderer).
        public static float[]? ValueAt(string section, string setting, Vector3 position) => RenderFeatures.GetSectionSettingAt(section, setting, position);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetProjectMood")]
        private static partial void XG_RenderSetProjectMood(nint engine, uint moduleId, ResourceGUID* mood);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetMoodAt", StringMarshalling = StringMarshalling.Utf8)]
        private static partial uint XG_RenderGetMoodAt(nint engine, uint moduleId, string type, string setting, float* position, ResourceGUID* mood);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetSceneSettings")]
        private static partial void XG_RenderSetSceneSettings(nint engine, uint moduleId, SceneRenderSettings* scenes, uint count);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderPushMood")]
        private static partial ulong XG_RenderPushMood(nint engine, uint moduleId, ResourceGUID* mood, ulong scriptMood, float fadeSeconds);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderReserveSceneId")]
        private static partial uint XG_RenderReserveSceneId(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderRemoveSceneSettings")]
        private static partial uint XG_RenderRemoveSceneSettings(nint engine, uint moduleId, uint scene);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetSceneInUse")]
        private static partial uint XG_RenderGetSceneInUse(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderClearMoods")]
        private static partial void XG_RenderClearMoods(nint engine, uint moduleId, uint target);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderAddSceneSettings")]
        private static partial void XG_RenderAddSceneSettings(nint engine, uint moduleId, SceneRenderSettings* scene);
    }
}
