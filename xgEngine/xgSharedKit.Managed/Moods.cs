// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    // The render settings of a loaded scene (xg::SceneRenderSettings): asset GUIDs of its pipeline and mood (zero = none)
    // and how it competes with other loaded scenes. BlendDuration is in seconds.
    [StructLayout(LayoutKind.Sequential)]
    public struct SceneRenderSettings
    {
        public ResourceGUID Pipeline;
        public ResourceGUID Mood;
        public SceneBehavior Behavior;
        public int Priority;
        public float BlendDuration;
        internal uint Reserved;

        public readonly bool IsEmpty => Pipeline.IsZero && Mood.IsZero;
    }

    // The stack of moods (.xpp) the views are drawn with, lowest to highest: the project's default, the scene's, then the
    // Mood Zones a camera is in.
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

        // The settings of the scenes this module loaded, in the order they were loaded. Of all modules' scenes the first one
        // with a pipeline or a mood is in use.
        public static void SetScenes(ReadOnlySpan<SceneRenderSettings> scenes)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            fixed (SceneRenderSettings* data = scenes)
                XG_RenderSetSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, data, (uint)scenes.Length);
        }

        // Adds the settings of one more scene this module loaded.
        public static void AddScene(in SceneRenderSettings scene)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            SceneRenderSettings settings = scene;
            XG_RenderAddSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &settings);
        }

        // Drops the settings of the scenes another module loaded (the editor, when play mode stops).
        public static void ClearScenes(uint moduleId)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetSceneSettings(ScriptRuntime._enginePtr, moduleId, null, 0);
        }

        // The mood on top of a setting (by feature type id or section, and setting name) for a camera at position; null when
        // none overrides it there.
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

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderAddSceneSettings")]
        private static partial void XG_RenderAddSceneSettings(nint engine, uint moduleId, SceneRenderSettings* scene);
    }
}
