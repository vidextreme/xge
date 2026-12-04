// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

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
        // The base pipeline's features in run order (empty without a renderer).
        public static List<RenderPipelineEntry> GetPipelineLayout()
        {
            List<RenderPipelineEntry> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            uint count = XG_RenderGetPipelineLayout(ScriptRuntime._enginePtr, null, 0);
            if (count == 0)
                return result;
            PipelineEntryAbi[] entries = new PipelineEntryAbi[count];
            for (int i = 0; i < entries.Length; i++)
                entries[i].Size = (uint)sizeof(PipelineEntryAbi);
            fixed (PipelineEntryAbi* data = entries)
                count = Math.Min(count, XG_RenderGetPipelineLayout(ScriptRuntime._enginePtr, data, count));
            for (int i = 0; i < count; i++)
            {
                PipelineEntryAbi entry = entries[i];
                RenderPipelineEntryKind kind = (RenderPipelineEntryKind)entry.Kind;
                result.Add(new RenderPipelineEntry(Text(entry.Name), kind, kind == RenderPipelineEntryKind.Gap ? (RenderGap)entry.Gap : null,
                    (RenderPipelineScope)entry.Scope, (RenderViewKinds)entry.ViewKinds, (RenderQualityTier)entry.MinimumTier, entry.Enabled != 0));
            }
            return result;
        }

        // Every added instance of every module, in run order within each gap.
        public static List<RenderFeatureInstanceInfo> GetInstances()
        {
            List<RenderFeatureInstanceInfo> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            uint count = XG_RenderGetFeatures(ScriptRuntime._enginePtr, null, 0);
            if (count == 0)
                return result;
            FeatureInfoAbi[] infos = new FeatureInfoAbi[count];
            for (int i = 0; i < infos.Length; i++)
                infos[i].Size = (uint)sizeof(FeatureInfoAbi);
            fixed (FeatureInfoAbi* data = infos)
                count = Math.Min(count, XG_RenderGetFeatures(ScriptRuntime._enginePtr, data, count));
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
            get => ScriptRuntime._enginePtr == 0 ? RenderQualityTier.High : (RenderQualityTier)XG_RenderGetQualityTier(ScriptRuntime._enginePtr);
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    XG_RenderSetQualityTier(ScriptRuntime._enginePtr, (uint)value);
            }
        }

        // A type's default value of a setting as floats (Int and Bool as one value), or null for none.
        public static float[]? GetTypeDefault(ulong type, RenderFeatureSettingInfo setting)
        {
            if (type == 0 || ScriptRuntime._enginePtr == 0)
                return null;
            byte* buffer = stackalloc byte[RenderSettingsLayout.MaxSize];
            uint size = XG_RenderGetFeatureTypeDefaults(ScriptRuntime._enginePtr, type, buffer, RenderSettingsLayout.MaxSize);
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
        private static partial uint XG_RenderGetPipelineLayout(nint engine, PipelineEntryAbi* entries, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatures")]
        private static partial uint XG_RenderGetFeatures(nint engine, FeatureInfoAbi* infos, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureTypeDefaults")]
        private static partial uint XG_RenderGetFeatureTypeDefaults(nint engine, ulong type, void* data, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetQualityTier")]
        private static partial uint XG_RenderGetQualityTier(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetQualityTier")]
        private static partial void XG_RenderSetQualityTier(nint engine, uint tier);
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
    public static unsafe partial class RenderPipelines
    {
        private const string NativeLib = "xgScriptNative";

        // Assigns a pipeline by asset GUID; null unassigns the slot.
        public static bool Assign(RenderPipelineSlot slot, ResourceGUID? pipeline)
        {
            if (ScriptRuntime._enginePtr == 0)
                return false;
            if (pipeline is not ResourceGUID guid)
                return XG_RenderSetPipeline(ScriptRuntime._enginePtr, (uint)slot, null) != 0;
            return XG_RenderSetPipeline(ScriptRuntime._enginePtr, (uint)slot, &guid) != 0;
        }

        // Runs a whole generated pipeline file in place of the pipeline's data; empty drops the draft.
        public static bool SetDraft(ResourceGUID pipeline, ReadOnlySpan<byte> data)
        {
            if (ScriptRuntime._enginePtr == 0)
                return false;
            fixed (byte* bytes = data)
                return XG_RenderSetPipelineDraft(ScriptRuntime._enginePtr, &pipeline, data.IsEmpty ? null : bytes, (ulong)data.Length) != 0;
        }

        // The instance a pipeline feature (by id) runs as; 0 when it isn't running.
        public static ulong FeatureOf(ResourceGUID pipeline, string featureId) =>
            ScriptRuntime._enginePtr == 0 || string.IsNullOrEmpty(featureId) ? 0 : XG_RenderGetPipelineFeature(ScriptRuntime._enginePtr, &pipeline, featureId);

        // Whether an instance was added by a pipeline (otherwise it was added from code).
        public static bool IsApplied(ulong feature) => feature != 0 && ScriptRuntime._enginePtr != 0 && XG_RenderIsPipelineFeature(ScriptRuntime._enginePtr, feature) != 0;

        // Changes whenever the pipelines' instances are rebuilt.
        public static uint Version => ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderGetPipelineVersion(ScriptRuntime._enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetPipeline")]
        private static partial int XG_RenderSetPipeline(nint engine, uint slot, ResourceGUID* pipeline);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetPipelineDraft")]
        private static partial int XG_RenderSetPipelineDraft(nint engine, ResourceGUID* pipeline, byte* data, ulong size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetPipelineFeature", StringMarshalling = StringMarshalling.Utf8)]
        private static partial ulong XG_RenderGetPipelineFeature(nint engine, ResourceGUID* pipeline, string featureId);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderIsPipelineFeature")]
        private static partial int XG_RenderIsPipelineFeature(nint engine, ulong feature);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetPipelineVersion")]
        private static partial uint XG_RenderGetPipelineVersion(nint engine);
    }
}
