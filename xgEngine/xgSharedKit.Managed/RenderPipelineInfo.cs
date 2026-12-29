// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;

namespace xg
{
    // The renderer's quality tier (XG_RenderQualityTier): base features with a higher minimum tier are skipped.
    public enum RenderQualityTier : uint
    {
        Low = 0,
        Medium = 1,
        High = 2,
    }

    public enum RenderPipelineEntryKind : uint
    {
        // One of the base pipeline's own features (fixed).
        Core = 0,
        // A gap where feature instances run.
        Gap = 1,
    }

    public enum RenderPipelineScope : uint
    {
        BeforeViews = 0,
        View = 1,
        AfterViews = 2,
    }

    // A feature of the base pipeline, in run order (RenderFeatures.GetPipelineLayout). Gap is set for gaps only.
    public sealed record RenderPipelineEntry(string Name, RenderPipelineEntryKind Kind, RenderGap? Gap, RenderPipelineScope Scope, RenderViewKinds Views,
        RenderQualityTier MinimumTier, bool Enabled);

    // An added instance of any module (RenderFeatures.GetInstances), in run order within its gap.
    public sealed record RenderFeatureInstanceInfo(ulong Handle, uint Owner, ulong Type, RenderGap Gap, RenderViewKinds Views, int Order,
        RenderFeatureState State, string Name, string Key);

    public static unsafe partial class RenderFeatures
    {
        // The forward base pipeline's features in run order (empty without a renderer).
        public static List<RenderPipelineEntry> GetPipelineLayout() => GetPipelineLayout(null);

        // A base pipeline's features in run order ("xg.Forward", "xg.Deferred"; null = xg.Forward; empty for an unknown
        // base or without a renderer).
        public static List<RenderPipelineEntry> GetPipelineLayout(string? basePipeline)
        {
            List<RenderPipelineEntry> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            uint count = ReadLayout(basePipeline, null, 0);
            if (count == 0)
                return result;
            PipelineEntryAbi[] entries = new PipelineEntryAbi[count];
            for (int i = 0; i < entries.Length; i++)
                entries[i].Size = (uint)sizeof(PipelineEntryAbi);
            fixed (PipelineEntryAbi* data = entries)
                count = Math.Min(count, ReadLayout(basePipeline, data, count));
            for (int i = 0; i < count; i++)
            {
                PipelineEntryAbi entry = entries[i];
                RenderPipelineEntryKind kind = (RenderPipelineEntryKind)entry.Kind;
                result.Add(new RenderPipelineEntry(Text(entry.Name), kind, kind == RenderPipelineEntryKind.Gap ? (RenderGap)entry.Gap : null,
                    (RenderPipelineScope)entry.Scope, (RenderViewKinds)entry.ViewKinds, (RenderQualityTier)entry.MinimumTier, entry.Enabled != 0));
            }
            return result;
        }

        private static uint ReadLayout(string? basePipeline, PipelineEntryAbi* entries, uint capacity) => basePipeline == null
            ? XG_RenderGetPipelineLayout(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, entries, capacity)
            : XG_RenderGetBasePipelineLayout(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, basePipeline, entries, capacity);

        // The base pipelines the renderer has, in order (empty without a renderer).
        public static List<string> GetBasePipelines()
        {
            List<string> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            for (uint i = 0; ; i++)
            {
                byte* name = XG_RenderGetBasePipeline(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, i);
                if (name is null)
                    return result;
                result.Add(Text(name));
            }
        }

        // The base pipeline one view kind runs (null without a renderer).
        public static string? BasePipelineOf(RenderViewKinds kind)
        {
            if (ScriptRuntime._enginePtr == 0)
                return null;
            byte* name = XG_RenderGetBasePipelineOf(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)kind);
            return name is null ? null : Text(name);
        }

        // Every added instance of every module, in run order within each gap.
        public static List<RenderFeatureInstanceInfo> GetInstances()
        {
            List<RenderFeatureInstanceInfo> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            uint count = XG_RenderGetFeatures(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, null, 0);
            if (count == 0)
                return result;
            FeatureInfoAbi[] infos = new FeatureInfoAbi[count];
            for (int i = 0; i < infos.Length; i++)
                infos[i].Size = (uint)sizeof(FeatureInfoAbi);
            fixed (FeatureInfoAbi* data = infos)
                count = Math.Min(count, XG_RenderGetFeatures(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, data, count));
            for (int i = 0; i < count; i++)
            {
                FeatureInfoAbi info = infos[i];
                result.Add(new RenderFeatureInstanceInfo(info.Feature, info.Owner, info.Type, (RenderGap)info.Gap, (RenderViewKinds)info.ViewKinds, info.Order,
                    (RenderFeatureState)info.State, Text(info.Name), Text(info.Key)));
            }
            return result;
        }

        // The renderer's quality tier (High without a renderer).
        public static RenderQualityTier QualityTier
        {
            get => ScriptRuntime._enginePtr == 0 ? RenderQualityTier.High : (RenderQualityTier)XG_RenderGetQualityTier(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    XG_RenderSetQualityTier(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)value);
            }
        }

        // The resolution 3D views draw at, relative to their size (0.25 to 1); they're shown at full size and the UI stays
        // sharp. Set 0 to leave it to the renderer: half without a GPU, full with one. Get gives what it comes to.
        public static float RenderScale
        {
            get => ScriptRuntime._enginePtr == 0 ? 1.0f : XG_RenderGetScale(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    XG_RenderSetScale(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, value);
            }
        }

        // Sets the project's pipeline variant budget (0 = none): the renderer warns each time its live pipelines go over
        // it. RenderStats has the counts.
        public static void SetPipelineBudget(uint budget)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetPipelineBudget(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, budget);
        }

        // The texture that holds the shadow maps of point and spot lights, by its edge in texels: 2048 (16 MB) or 4096
        // (64 MB). 0 turns their shadows off.
        public static void SetLightShadowAtlas(uint size)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetLightShadowAtlas(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, size);
        }

        // The width in texels of the texture the sun's cascades share, one per view: 1024 (4 MB), 2048 (16 MB) or 4096 (64 MB).
        public static void SetShadowResolution(uint size)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetShadowResolution(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, size);
        }

        // How the shadows of lights with a size (Light.SourceAngle, Light.SourceRadius) are smoothed.
        public static void SetSoftShadows(SoftShadows way)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetSoftShadows(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)way);
        }

        // How the edges in the 3D views are smoothed. The UI and what is drawn over a view stay as they are.
        public static void SetAntiAliasing(AntiAliasing way)
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderSetAntiAliasing(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)way);
        }

        // A type's default value of a setting as floats (Int and Bool as one value), or null for none.
        public static float[]? GetTypeDefault(ulong type, RenderFeatureSettingInfo setting)
        {
            if (type == 0 || ScriptRuntime._enginePtr == 0)
                return null;
            byte* buffer = stackalloc byte[RenderSettingsLayout.MaxSize];
            uint size = XG_RenderGetFeatureTypeDefaults(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type, buffer, RenderSettingsLayout.MaxSize);
            if (size < setting.Offset + setting.Size || size > RenderSettingsLayout.MaxSize)
                return null;
            ReadOnlySpan<byte> value = new(buffer + setting.Offset, (int)setting.Size);
            if (setting.Type is RenderSettingType.Int or RenderSettingType.Bool)
                return new[] { (float)System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(value) };
            float[] result = new float[setting.Size / 4];
            for (int i = 0; i < result.Length; i++)
                result[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(value.Slice(i * 4));
            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PipelineEntryAbi
        {
            public uint Size;
            public uint Kind;
            public uint Gap;
            public uint Scope;
            public uint ViewKinds;
            public uint MinimumTier;
            public uint Enabled;
            public uint Reserved;
            public byte* Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FeatureInfoAbi
        {
            public uint Size;
            public uint Owner;
            public ulong Feature;
            public ulong Type;
            public uint Gap;
            public uint ViewKinds;
            public int Order;
            public int State;
            public byte* Name;
            public byte* Key;
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetPipelineLayout")]
        private static partial uint XG_RenderGetPipelineLayout(nint engine, uint moduleId, PipelineEntryAbi* entries, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetBasePipelineLayout", StringMarshalling = StringMarshalling.Utf8)]
        private static partial uint XG_RenderGetBasePipelineLayout(nint engine, uint moduleId, string? basePipeline, PipelineEntryAbi* entries, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetBasePipeline")]
        private static partial byte* XG_RenderGetBasePipeline(nint engine, uint moduleId, uint index);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetBasePipelineOf")]
        private static partial byte* XG_RenderGetBasePipelineOf(nint engine, uint moduleId, uint viewKind);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatures")]
        private static partial uint XG_RenderGetFeatures(nint engine, uint moduleId, FeatureInfoAbi* infos, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureTypeDefaults")]
        private static partial uint XG_RenderGetFeatureTypeDefaults(nint engine, uint moduleId, ulong type, void* data, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetQualityTier")]
        private static partial uint XG_RenderGetQualityTier(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetQualityTier")]
        private static partial void XG_RenderSetQualityTier(nint engine, uint moduleId, uint tier);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetScale")]
        private static partial float XG_RenderGetScale(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetScale")]
        private static partial void XG_RenderSetScale(nint engine, uint moduleId, float scale);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetPipelineBudget")]
        private static partial void XG_RenderSetPipelineBudget(nint engine, uint moduleId, uint budget);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetLightShadowAtlas")]
        private static partial void XG_RenderSetLightShadowAtlas(nint engine, uint moduleId, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetShadowResolution")]
        private static partial void XG_RenderSetShadowResolution(nint engine, uint moduleId, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetSoftShadows")]
        private static partial void XG_RenderSetSoftShadows(nint engine, uint moduleId, uint way);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetAntiAliasing")]
        private static partial void XG_RenderSetAntiAliasing(nint engine, uint moduleId, uint way);
    }

    // Which views an assigned pipeline runs for (xg::RenderPipelineSlot): Default covers every view kind without its own
    // pipeline, Preview and Thumbnail always.
    public enum RenderPipelineSlot : uint
    {
        Default = 0,
        Scene = 1,
        Game = 2,
    }

    // The render pipelines (.xrp) the engine runs: it adds each assigned pipeline's features as its own instances and
    // keeps them in step with the pipeline's built data (.xdl) and the quality tier. An unassigned Default runs the
    // engine's forward.xrp. Stored settings of instances added from code are applied by the engine too.
    // The features running now, from the assigned pipelines and from code, to change their settings or Enabled at run
    // time without touching the pipeline asset: RenderPipeline.Active.Get<Bloom>()!.Settings = ... . A pipeline's
    // instance comes back as an object of the feature class bound to the running instance (Settings, Enabled and State
    // go to the renderer; it isn't the object whose Setup runs); an instance this module added from code comes back
    // as itself. Instances are made again when the pipeline's structure changes (RenderPipelines.Version), so get them
    // again instead of keeping them. The editor undoes run-time changes when play stops (RenderPipelines.Restore).
    public sealed class RenderPipeline
    {
        private readonly Dictionary<ulong, RenderFeature> _bound = new();

        private RenderPipeline() { }

        public static RenderPipeline Active { get; } = new();

        // The first running instance of the feature class (in run order), or the one with that instance name; null
        // when none runs.
        public T? Get<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(string? name = null)
            where T : RenderFeature, new()
        {
            foreach (T feature in GetAll<T>())
                if (name is null || feature.Name == name)
                    return feature;
            return null;
        }

        public bool TryGet<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(out T feature, string? name = null)
            where T : RenderFeature, new()
        {
            feature = Get<T>(name)!;
            return feature is not null;
        }

        // Every running instance of the feature class, in run order within each gap.
        public List<T> GetAll<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>()
            where T : RenderFeature, new()
        {
            List<T> result = new();
            string? id = typeof(T).GetCustomAttribute<RenderFeatureAttribute>(false)?.Id;
            if (string.IsNullOrEmpty(id))
                return result;
            List<RenderFeatureInstanceInfo> instances = RenderFeatures.GetInstances();
            Prune(instances);
            ulong type = RenderFeatures.FindType(id);
            if (type == 0)
                return result;
            foreach (RenderFeatureInstanceInfo info in instances)
            {
                if (info.Type != type)
                    continue;
                if (RenderFeatures.Added.FirstOrDefault(f => f.Handle == info.Handle) is T own)
                {
                    result.Add(own);
                    continue;
                }
                if (!_bound.TryGetValue(info.Handle, out RenderFeature? bound) || bound is not T)
                {
                    bound = new T { Handle = info.Handle, Name = info.Name.Length > 0 ? info.Name : null };
                    _bound[info.Handle] = bound;
                }
                result.Add((T)bound);
            }
            return result;
        }

        // The first running instance of a type by id ("xg.FullscreenPass"), or the one with that instance name; 0 when
        // none runs. Use it with RenderFeatures.SetSetting/GetSetting/SetEnabled for types without a class here.
        public ulong Find(string typeId, string? name = null)
        {
            ulong type = RenderFeatures.FindType(typeId);
            if (type == 0)
                return 0;
            foreach (RenderFeatureInstanceInfo info in RenderFeatures.GetInstances())
                if (info.Type == type && (name is null || info.Name == name))
                    return info.Handle;
            return 0;
        }

        private void Prune(List<RenderFeatureInstanceInfo> instances)
        {
            if (_bound.Count == 0)
                return;
            HashSet<ulong> running = new(instances.Select(i => i.Handle));
            foreach (ulong handle in _bound.Keys.Where(h => !running.Contains(h)).ToList())
                _bound.Remove(handle);
        }
    }

    public static unsafe partial class RenderPipelines
    {
        private const string NativeLib = "xgScriptNative";

        // Assigns a pipeline by asset GUID; null unassigns the slot.
        public static bool Assign(RenderPipelineSlot slot, ResourceGUID? pipeline)
        {
            if (ScriptRuntime._enginePtr == 0)
                return false;
            if (pipeline is not ResourceGUID guid)
                return XG_RenderSetPipeline(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)slot, null) != 0;
            return XG_RenderSetPipeline(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, (uint)slot, &guid) != 0;
        }

        // Runs a whole generated pipeline file in place of the pipeline's data; empty drops the draft.
        public static bool SetDraft(ResourceGUID pipeline, ReadOnlySpan<byte> data)
        {
            if (ScriptRuntime._enginePtr == 0)
                return false;
            fixed (byte* bytes = data)
                return XG_RenderSetPipelineDraft(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &pipeline, data.IsEmpty ? null : bytes, (ulong)data.Length) != 0;
        }

        // The instance a pipeline feature (by id) runs as; 0 when it isn't running.
        public static ulong FeatureOf(ResourceGUID pipeline, string featureId) =>
            ScriptRuntime._enginePtr == 0 || string.IsNullOrEmpty(featureId) ? 0 : XG_RenderGetPipelineFeature(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &pipeline, featureId);

        // Whether an instance was added by a pipeline (otherwise it was added from code).
        public static bool IsApplied(ulong feature) => feature != 0 && ScriptRuntime._enginePtr != 0 && XG_RenderIsPipelineFeature(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature) != 0;

        // Changes whenever the pipelines' instances are rebuilt.
        public static uint Version => ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderGetPipelineVersion(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);

        // Undoes what code changed on the pipelines' instances at run time (values and Enabled) on the next frame.
        public static void Restore()
        {
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderRestorePipelines(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderRestorePipelines")]
        private static partial void XG_RenderRestorePipelines(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetPipeline")]
        private static partial int XG_RenderSetPipeline(nint engine, uint moduleId, uint slot, ResourceGUID* pipeline);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetPipelineDraft")]
        private static partial int XG_RenderSetPipelineDraft(nint engine, uint moduleId, ResourceGUID* pipeline, byte* data, ulong size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetPipelineFeature", StringMarshalling = StringMarshalling.Utf8)]
        private static partial ulong XG_RenderGetPipelineFeature(nint engine, uint moduleId, ResourceGUID* pipeline, string featureId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderIsPipelineFeature")]
        private static partial int XG_RenderIsPipelineFeature(nint engine, uint moduleId, ulong feature);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetPipelineVersion")]
        private static partial uint XG_RenderGetPipelineVersion(nint engine, uint moduleId);
    }
}
