// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    // A mood made by a script, in memory: set values by feature type id (or Moods.EnvironmentSection / OutputSection / ReverbSection) and
    // setting name, then Moods.Push it like a .xpp asset. Values may change while it is pushed. Dispose it when it isn't
    // needed anymore; a mood that is still pushed or fading out stays until it is gone.
    public sealed partial class Mood : IDisposable
    {
        private const string NativeLib = "xgScriptNative";
        private static readonly HashSet<(string Type, string Setting)> _checked = new();

        internal ulong Id { get; private set; }

        private Mood(ulong id) => Id = id;

        public static Mood Create()
        {
            ScriptThread.CheckMain("Mood.Create");
            return new Mood(ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderCreateScriptMood(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID));
        }

        public Mood Set(string type, string setting, float value) => Set(type, setting, new Vector4(value, 0.0f, 0.0f, 0.0f));
        public Mood Set(string type, string setting, int value) => Set(type, setting, new Vector4(value, 0.0f, 0.0f, 0.0f));
        public Mood Set(string type, string setting, bool value) => Set(type, setting, new Vector4(value ? 1.0f : 0.0f, 0.0f, 0.0f, 0.0f));
        public Mood Set(string type, string setting, Vector2 value) => Set(type, setting, new Vector4(value.x, value.y, 0.0f, 0.0f));
        public Mood Set(string type, string setting, Vector3 value) => Set(type, setting, new Vector4(value.x, value.y, value.z, 0.0f));
        public Mood Set(string type, string setting, Color value) => Set(type, setting, new Vector4(value.r, value.g, value.b, value.a));

        public unsafe Mood Set(string type, string setting, Vector4 value)
        {
            ScriptThread.CheckMain("Mood.Set");
            if (Id == 0)
                return this;
            CheckName(type, setting);
            float* data = stackalloc float[4] { value.x, value.y, value.z, value.w };
            if (XG_RenderSetScriptMoodValue(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, Id, type, setting, data) == 0)
                Debug.LogWarning($"[Moods] {type}.{setting} can't be set to ({value.x}, {value.y}, {value.z}, {value.w})");
            return this;
        }

        // Drops an override; false when the mood has none for this setting.
        public unsafe bool Remove(string type, string setting)
        {
            ScriptThread.CheckMain("Mood.Remove");
            return Id != 0 && XG_RenderSetScriptMoodValue(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, Id, type, setting, null) != 0;
        }

        public void Dispose()
        {
            if (Id != 0 && ScriptRuntime._enginePtr != 0)
                XG_RenderReleaseScriptMood(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, Id);
            Id = 0;
        }

        private static void CheckName(string type, string setting)
        {
            if (!_checked.Add((type, setting)))
                return;
            if (type == Moods.ReverbSection)
            {
                if (setting is not ("Wet" or "Decay"))
                    Debug.LogWarning($"[Moods] {type} has no setting \"{setting}\"");
                return;
            }
            RenderFeatureTypeInfo? info = RenderFeatures.GetSections().Concat(RenderFeatures.GetTypes()).FirstOrDefault(t => t.Id == type);
            if (info is null)
                Debug.LogWarning($"[Moods] There is no feature type \"{type}\" yet, so {setting} does nothing until one is registered");
            else if (info.Settings.All(s => s.Name != setting))
                Debug.LogWarning($"[Moods] {type} has no setting \"{setting}\"");
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderCreateScriptMood")]
        private static partial ulong XG_RenderCreateScriptMood(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetScriptMoodValue", StringMarshalling = StringMarshalling.Utf8)]
        private static unsafe partial uint XG_RenderSetScriptMoodValue(nint engine, uint moduleId, ulong mood, string type, string setting, float* value);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderReleaseScriptMood")]
        private static partial void XG_RenderReleaseScriptMood(nint engine, uint moduleId, ulong mood);
    }

    // A pushed mood (Moods.Push). The default handle is no mood.
    public readonly partial struct MoodHandle : IEquatable<MoodHandle>
    {
        private readonly ulong _id;

        internal MoodHandle(ulong id) => _id = id;

        // Still pushed or fading out.
        public bool IsActive => Read() >= 0.0f;

        // How much it counts now, 0 to 1.
        public float Weight => MathF.Max(Read(), 0.0f);

        // Fades it out from the weight it has, over fadeSeconds of real time. False when it is gone already.
        public bool Pop(float fadeSeconds = 0.0f)
        {
            ScriptThread.CheckMain("MoodHandle.Pop");
            return _id != 0 && ScriptRuntime._enginePtr != 0 && XG_RenderPopMood(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, fadeSeconds) != 0;
        }

        private float Read() => _id == 0 || ScriptRuntime._enginePtr == 0 ? -1.0f : XG_RenderGetPushedMoodWeight(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id);

        public bool Equals(MoodHandle other) => _id == other._id;
        public override bool Equals(object? obj) => obj is MoodHandle other && Equals(other);
        public override int GetHashCode() => _id.GetHashCode();

        [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderPopMood")]
        private static partial uint XG_RenderPopMood(nint engine, uint moduleId, ulong handle, float fadeSeconds);

        [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderGetPushedMoodWeight")]
        private static partial float XG_RenderGetPushedMoodWeight(nint engine, uint moduleId, ulong handle);
    }
}
