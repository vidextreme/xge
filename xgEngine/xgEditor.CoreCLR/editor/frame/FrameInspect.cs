// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using System.Text;

namespace xgEditor.CoreCLR
{
    public enum FrameInspectState : uint
    {
        None = 0,
        Showing = 1,
        NotFound = 2,
        Unsupported = 3,
    }

    // The Frame panel's resource viewer (XG_EditorSetFrameInspect / XG_EditorGetFrameInspect): the renderer draws one
    // texture of the main window's frame graph into an image with a channel mask and a value range, and reads texels
    // back for the probe and the min/max stats. It stops by itself when nobody asks for 120 frames.
    public static unsafe partial class FrameInspect
    {
        public const uint FlagProbe = 1;
        public const uint FlagStats = 2;
        public const uint ChannelR = 1;
        public const uint ChannelG = 2;
        public const uint ChannelB = 4;
        public const uint ChannelA = 8;

        [StructLayout(LayoutKind.Sequential)]
        private struct DescAbi
        {
            public uint Size;
            public uint Resource;
            public fixed byte Name[96];
            public uint Channels;
            public uint Flags;
            public float RangeMin;
            public float RangeMax;
            public int ProbeX;
            public int ProbeY;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Info
        {
            public uint Size;
            public FrameInspectState State;
            public ulong Texture;
            public uint Width;
            public uint Height;
            public uint Format;
            public uint ProbeValid;
            public int ProbeX;
            public int ProbeY;
            public fixed float Probe[4];
            public fixed float Min[4];
            public fixed float Max[4];
            public ulong StatsFrame;
        }

        public static void Set(int resource, string name, uint channels, uint flags, float rangeMin, float rangeMax, int probeX, int probeY)
        {
            var desc = new DescAbi
            {
                Size = (uint)sizeof(DescAbi),
                Resource = resource < 0 ? uint.MaxValue : (uint)resource,
                Channels = channels,
                Flags = flags,
                RangeMin = rangeMin,
                RangeMax = rangeMax,
                ProbeX = probeX,
                ProbeY = probeY,
            };
            byte[] bytes = Encoding.UTF8.GetBytes(name);
            int count = Math.Min(bytes.Length, 95);
            for (int i = 0; i < count; ++i)
                desc.Name[i] = bytes[i];
            Native.Set(&desc);
        }

        public static void Stop() => Set(-1, string.Empty, 0, 0, 0.0f, 1.0f, -1, -1);

        public static bool TryGet(out Info info)
        {
            info = default;
            info.Size = (uint)sizeof(Info);
            fixed (Info* p = &info)
                return Native.Get(p) != 0;
        }

        // rhi::Format names (xgRHI.h order).
        public static string FormatName(uint format) => format switch
        {
            1 => "RGBA8 UNORM",
            2 => "RGBA8 sRGB",
            3 => "BGRA8 UNORM",
            4 => "BGRA8 sRGB",
            5 => "BC1 UNORM",
            6 => "BC1 sRGB",
            7 => "BC3 UNORM",
            8 => "BC3 sRGB",
            9 => "BC4 UNORM",
            10 => "BC5 UNORM",
            11 => "D32 float",
            12 => "RG32 float",
            13 => "RGB32 float",
            14 => "RGBA32 float",
            15 => "RGBA16 float",
            _ => "unknown format",
        };

        private static partial class Native
        {
            [LibraryImport("xgEditorKernel", EntryPoint = "XG_EditorSetFrameInspect")]
            public static partial void Set(DescAbi* desc);

            [LibraryImport("xgEditorKernel", EntryPoint = "XG_EditorGetFrameInspect")]
            public static partial int Get(Info* info);
        }
    }
}
