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

    // Where a mood lies in the stack; a higher layer covers a lower one.
    public enum MoodLayer : uint
    {
        Project,
        Scene,
        Zone,
        Script,
    }

    // One entry of the stack as a camera sees it (xg::MoodStackEntry). Mood is zero without one and for a mood made by a
    // script, whose id is Script. Actor is the zone; Id the scene's (Moods.ReserveScene) or the push handle.
    [StructLayout(LayoutKind.Sequential)]
    public struct MoodStackEntry
    {
        public ResourceGUID Mood;
        public ulong Actor;
        public ulong Id;
        public ulong Script;
        public MoodLayer Layer;
        public int Priority;
        // How much it counts there, with the distance to a zone.
        public float Weight;
        private readonly uint _reserved;
    }

    // A transition an editor shows without changing any scene, zone or push (xg::MoodPreview). By Layer: Project fades
    // everything out down to the project's mood, Scene fades from the mood From to To, Zone fades in the zone of the actor
    // Id wherever the camera is, Script the pushed mood with the handle Id. Weight is how far it is, 0 to 1.
    [StructLayout(LayoutKind.Sequential)]
    public struct MoodPreview
    {
        public ResourceGUID From;
        public ResourceGUID To;
        public ulong Id;
        public MoodLayer Layer;
        public float Weight;
    }

    // The stack of moods (.xpp) the views are drawn with, lowest to highest: the project's default, the one of the scene in
    // use, the Mood Zones a camera is in, then the moods scripts pushed.
    public static unsafe partial class Moods
    {
        private const string NativeLib = "xgScriptNative";

        // The sections of a mood that belong to no render feature.
        public const string EnvironmentSection = "xg.Environment";
        public const string OutputSection = "xg.OutputTransform";
        // The echo at the audio listener: Wet (0 to 1) and Decay (seconds, 0.1 to 20), set together.
        public const string ReverbSection = "xg.Reverb";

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

        // A position no zone counts at, not even a Global one.
        public static Vector3 OutsideZones => new(float.NaN, 0.0f, 0.0f);

        // The stack as of the last frame, lowest first, with the weights at position. Zones that don't count there are
        // included, with weight 0.
        public static MoodStackEntry[] StackAt(Vector3 position)
        {
            if (ScriptRuntime._enginePtr == 0)
                return Array.Empty<MoodStackEntry>();
            float* at = stackalloc float[3] { position.x, position.y, position.z };
            MoodStackEntry[] entries = new MoodStackEntry[XG_RenderGetMoodStack(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, at, null, 0)];
            fixed (MoodStackEntry* data = entries)
                XG_RenderGetMoodStack(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, at, data, (uint)entries.Length);
            return entries;
        }

        // The settings of the loaded scenes of all modules.
        public static SceneRenderSettings[] GetScenes()
        {
            if (ScriptRuntime._enginePtr == 0)
                return Array.Empty<SceneRenderSettings>();
            SceneRenderSettings[] scenes = new SceneRenderSettings[XG_RenderGetSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, null, 0)];
            fixed (SceneRenderSettings* data = scenes)
                XG_RenderGetSceneSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, data, (uint)scenes.Length);
            return scenes;
        }

        // The 4 components of an override of a mood made by a script (MoodStackEntry.Script); null without one.
        public static float[]? GetMadeValue(ulong script, string type, string setting)
        {
            if (ScriptRuntime._enginePtr == 0)
                return null;
            float[] value = new float[4];
            fixed (float* data = value)
                return XG_RenderGetScriptMoodValue(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, script, type, setting, data) != 0 ? value : null;
        }

        // Shows a mood made in memory in place of an asset, for unsaved edits (null: the asset again).
        public static void SetDraft(ResourceGUID mood, Mood? draft)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetMoodDraft(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &mood, draft?.Id ?? 0);
        }

        // Null ends the preview.
        public static void SetPreview(MoodPreview? preview)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            MoodPreview shown = preview ?? default;
            XG_RenderSetMoodPreview(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, preview is null ? null : &shown);
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetMoodStack")]
        private static partial uint XG_RenderGetMoodStack(nint engine, uint moduleId, float* position, MoodStackEntry* entries, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetSceneSettings")]
        private static partial uint XG_RenderGetSceneSettings(nint engine, uint moduleId, SceneRenderSettings* scenes, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetScriptMoodValue", StringMarshalling = StringMarshalling.Utf8)]
        private static partial uint XG_RenderGetScriptMoodValue(nint engine, uint moduleId, ulong mood, string type, string setting, float* value);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetMoodDraft")]
        private static partial void XG_RenderSetMoodDraft(nint engine, uint moduleId, ResourceGUID* mood, ulong scriptMood);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetMoodPreview")]
        private static partial void XG_RenderSetMoodPreview(nint engine, uint moduleId, MoodPreview* preview);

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
