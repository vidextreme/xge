// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using System.Text;

namespace xgEditor.CoreCLR
{
    // One pass of the main window's frame graph, in execution order.
    public sealed class FramePass
    {
        public const uint FlagCompute = 1;
        public const uint FlagCopy = 2;
        public const uint FlagTimed = 4;
        public const uint FlagSideEffect = 8;

        public string Name = string.Empty;
        // The pipeline feature that declared it (a base pipeline feature or a render feature instance's name).
        public string Feature = string.Empty;
        public string Group = string.Empty;
        // The render feature instance; 0 for the base pipeline's own features.
        public ulong FeatureId;
        public uint Owner;
        public uint Flags;
        public uint Barriers;
        public float GpuMs;
        public int FirstAccess;
        public int AccessCount;

        public bool Timed => (Flags & FlagTimed) != 0;
        public bool IsFeature => FeatureId != 0;
        public string Kind => (Flags & FlagCompute) != 0 ? "Compute" : (Flags & FlagCopy) != 0 ? "Copy" : "Raster";
        // The pass name without its feature key prefix ("sample.Vignette.Pass" -> "Pass").
        public string ShortName => IsFeature && Name.LastIndexOf('.') is int dot and > 0 ? Name[(dot + 1)..] : Name;
    }

    public sealed class FrameResource
    {
        public const uint FlagImported = 1;
        public const uint FlagPlaced = 2;
        public const uint FlagBuffer = 4;

        public string Name = string.Empty;
        public ulong Bytes;
        public uint Width;
        public uint Height;
        public uint Format;
        public uint Flags;
        public int FirstPass = -1;
        public int LastPass = -1;

        public bool Imported => (Flags & FlagImported) != 0;
        public bool Placed => (Flags & FlagPlaced) != 0;
        public bool IsBuffer => (Flags & FlagBuffer) != 0;
    }

    public readonly record struct FrameAccess(int Resource, uint Access, bool Write);

    // The renderer's last frame graph of the main window (XG_EditorGetFrameSnapshot), a few frames late because GPU
    // timestamps arrive late. The renderer captures only while someone reads it, so the first reads return false.
    public sealed unsafe partial class FrameSnapshot
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct InfoAbi
        {
            public uint Size;
            public uint PassCount;
            public uint ResourceCount;
            public uint AccessCount;
            public uint CulledPasses;
            public uint Width;
            public uint Height;
            public float GpuMs;
            public ulong Frame;
            public ulong TransientBytes;
            public ulong PlacedBytes;
            public ulong HeapBytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PassAbi
        {
            public fixed byte Name[96];
            public fixed byte Feature[64];
            public fixed byte Group[64];
            public ulong FeatureId;
            public uint Owner;
            public uint Flags;
            public uint Barriers;
            public float GpuMs;
            public uint FirstAccess;
            public uint AccessCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ResourceAbi
        {
            public fixed byte Name[96];
            public ulong Bytes;
            public uint Width;
            public uint Height;
            public uint Format;
            public uint Flags;
            public uint FirstPass;
            public uint LastPass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccessAbi
        {
            public uint Resource;
            public uint Access;
            public uint Write;
            public uint Reserved;
        }

        private PassAbi[] _rawPasses = Array.Empty<PassAbi>();
        private PassAbi[] _previousPasses = Array.Empty<PassAbi>();
        private ResourceAbi[] _rawResources = Array.Empty<ResourceAbi>();
        private AccessAbi[] _rawAccesses = Array.Empty<AccessAbi>();

        public readonly List<FramePass> Passes = new();
        public readonly List<FrameResource> Resources = new();
        public readonly List<FrameAccess> Accesses = new();
        public uint CulledPasses { get; private set; }
        public uint Width { get; private set; }
        public uint Height { get; private set; }
        public float GpuMs { get; private set; }
        // The RenderStats frame it was recorded in (0: nothing read yet).
        public ulong Frame { get; private set; }
        public ulong TransientBytes { get; private set; }
        public ulong PlacedBytes { get; private set; }
        public ulong HeapBytes { get; private set; }
        public bool Timed => Passes.Any(p => p.Timed);

        static FrameSnapshot()
        {
            if (sizeof(InfoAbi) != 64 || sizeof(PassAbi) != 256 || sizeof(ResourceAbi) != 128 || sizeof(AccessAbi) != 16)
                throw new InvalidOperationException("FrameSnapshot ABI mirrors don't match the native layout");
        }

        // Reads the latest snapshot; false when the renderer has none yet (or no renderer). Unchanged strings are kept.
        public bool Refresh()
        {
            InfoAbi info = default;
            info.Size = (uint)sizeof(InfoAbi);
            if (Native.Get(&info, null, 0, null, 0, null, 0) == 0)
                return false;
            if (info.Frame == Frame)
                return true;
            Ensure(ref _rawPasses, (int)info.PassCount);
            Ensure(ref _rawResources, (int)info.ResourceCount);
            Ensure(ref _rawAccesses, (int)info.AccessCount);
            fixed (PassAbi* passes = _rawPasses)
            fixed (ResourceAbi* resources = _rawResources)
            fixed (AccessAbi* accesses = _rawAccesses)
            {
                if (Native.Get(&info, passes, (uint)_rawPasses.Length, resources, (uint)_rawResources.Length, accesses, (uint)_rawAccesses.Length) == 0)
                    return false;
            }
            int passCount = (int)Math.Min(info.PassCount, (uint)_rawPasses.Length);
            int resourceCount = (int)Math.Min(info.ResourceCount, (uint)_rawResources.Length);
            int accessCount = (int)Math.Min(info.AccessCount, (uint)_rawAccesses.Length);

            while (Passes.Count < passCount)
                Passes.Add(new FramePass());
            Passes.RemoveRange(passCount, Passes.Count - passCount);
            for (int i = 0; i < passCount; ++i)
            {
                ref PassAbi raw = ref _rawPasses[i];
                FramePass pass = Passes[i];
                if (i >= _previousPasses.Length || !SameText(ref raw, ref _previousPasses[i]))
                {
                    fixed (byte* name = raw.Name)
                        pass.Name = Decode(name, 96);
                    fixed (byte* feature = raw.Feature)
                        pass.Feature = Decode(feature, 64);
                    fixed (byte* group = raw.Group)
                        pass.Group = Decode(group, 64);
                }
                pass.FeatureId = raw.FeatureId;
                pass.Owner = raw.Owner;
                pass.Flags = raw.Flags;
                pass.Barriers = raw.Barriers;
                pass.GpuMs = raw.GpuMs;
                pass.FirstAccess = (int)raw.FirstAccess;
                pass.AccessCount = (int)raw.AccessCount;
            }
            Ensure(ref _previousPasses, passCount);
            Array.Copy(_rawPasses, _previousPasses, passCount);

            while (Resources.Count < resourceCount)
                Resources.Add(new FrameResource());
            Resources.RemoveRange(resourceCount, Resources.Count - resourceCount);
            for (int i = 0; i < resourceCount; ++i)
            {
                ref ResourceAbi raw = ref _rawResources[i];
                FrameResource resource = Resources[i];
                fixed (byte* name = raw.Name)
                    if (!Same(resource.Name, name, 96))
                        resource.Name = Decode(name, 96);
                resource.Bytes = raw.Bytes;
                resource.Width = raw.Width;
                resource.Height = raw.Height;
                resource.Format = raw.Format;
                resource.Flags = raw.Flags;
                resource.FirstPass = raw.FirstPass == uint.MaxValue ? -1 : (int)raw.FirstPass;
                resource.LastPass = raw.LastPass == uint.MaxValue ? -1 : (int)raw.LastPass;
            }

            Accesses.Clear();
            for (int i = 0; i < accessCount; ++i)
                Accesses.Add(new FrameAccess((int)_rawAccesses[i].Resource, _rawAccesses[i].Access, _rawAccesses[i].Write != 0));

            CulledPasses = info.CulledPasses;
            Width = info.Width;
            Height = info.Height;
            GpuMs = info.GpuMs;
            Frame = info.Frame;
            TransientBytes = info.TransientBytes;
            PlacedBytes = info.PlacedBytes;
            HeapBytes = info.HeapBytes;
            return true;
        }

        public IEnumerable<FrameAccess> AccessesOf(FramePass pass)
        {
            for (int i = pass.FirstAccess; i < pass.FirstAccess + pass.AccessCount && i < Accesses.Count; ++i)
                yield return Accesses[i];
        }

        public static string AccessName(FrameResource resource, uint access) => resource.IsBuffer
            ? access switch { 0 => "vertex", 1 => "index", 2 => "uniform", 3 => "indirect", 4 => "copy source", 5 => "copy destination", 6 => "host read", 7 => "shader read", 8 => "storage", _ => "buffer" }
            : access switch { 0 => "shader read", 1 => "colour", 2 => "depth", 3 => "depth read", 4 => "copy source", 5 => "copy destination", 6 => "storage", _ => "texture" };

        private static void Ensure<T>(ref T[] array, int count)
        {
            if (array.Length < count)
                array = new T[Math.Max(count, array.Length * 2)];
        }

        private static bool SameText(ref PassAbi a, ref PassAbi b)
        {
            fixed (byte* an = a.Name, bn = b.Name, af = a.Feature, bf = b.Feature, ag = a.Group, bg = b.Group)
                return new ReadOnlySpan<byte>(an, 96).SequenceEqual(new ReadOnlySpan<byte>(bn, 96))
                    && new ReadOnlySpan<byte>(af, 64).SequenceEqual(new ReadOnlySpan<byte>(bf, 64))
                    && new ReadOnlySpan<byte>(ag, 64).SequenceEqual(new ReadOnlySpan<byte>(bg, 64));
        }

        private static string Decode(byte* text, int capacity)
        {
            ReadOnlySpan<byte> span = new(text, capacity);
            int end = span.IndexOf((byte)0);
            return Encoding.UTF8.GetString(end < 0 ? span : span[..end]);
        }

        private static bool Same(string current, byte* text, int capacity)
        {
            ReadOnlySpan<byte> span = new(text, capacity);
            int end = span.IndexOf((byte)0);
            span = end < 0 ? span : span[..end];
            if (span.Length != Encoding.UTF8.GetByteCount(current))
                return false;
            Span<byte> encoded = stackalloc byte[span.Length];
            Encoding.UTF8.GetBytes(current, encoded);
            return span.SequenceEqual(encoded);
        }

        private static partial class Native
        {
            [LibraryImport("xgEditorKernel", EntryPoint = "XG_EditorGetFrameSnapshot")]
            public static partial int Get(InfoAbi* info, PassAbi* passes, uint passCapacity, ResourceAbi* resources, uint resourceCapacity,
                AccessAbi* accesses, uint accessCapacity);
        }
    }
}
