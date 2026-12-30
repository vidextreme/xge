// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace xg
{
    // One timed step of the main thread's frame (FrameTimings.Read).
    public readonly record struct FrameTime(uint Id, uint Stage, FrameTimeKind Kind, string Name, uint ModuleId, int Count,
        double LastMs, double AverageMs, double MaxMs, double TotalMs);

    // One run of a step, or of a batch of it. Lane: 0 = the main thread, then the workers from 1. Times count from the frame's start.
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct FrameTimeSpan(uint Id, uint Lane, double StartMs, double EndMs);

    // How long each engine system, component update and data update takes (xgBase/public/xgFrameTimings.h). Off by default;
    // while it is off nothing is measured. Main thread only.
    public static unsafe partial class FrameTimings
    {
        private const string NativeLib = "xgScriptNative";

        // One step of this module's own code. Id is asked for once.
        internal struct Step
        {
            private uint _id;

            public void Add(FrameTimeKind kind, string name, long start, int count = 0)
            {
                if (start == 0)
                    return;
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (_id == 0)
                    _id = Native.Register(ScriptRuntime._enginePtr, (uint)kind, name, ScriptRuntime.ModuleID);
                Native.Add(ScriptRuntime._enginePtr, _id, ms, (uint)count);
            }
        }

        private static bool _measuring;

        // Applies from the next frame on.
        public static bool On
        {
            get => ScriptRuntime._enginePtr != 0 && Native.IsOn(ScriptRuntime._enginePtr);
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    Native.SetOn(ScriptRuntime._enginePtr, value);
            }
        }

        // Also keeps when and on which thread each step ran (ReadSpans), while On.
        public static void SetSpansOn(bool on)
        {
            if (ScriptRuntime._enginePtr != 0)
                Native.SetSpansOn(ScriptRuntime._enginePtr, on);
        }

        // The runs of the last whole frame by lane and start. Returns that frame's length in milliseconds.
        public static double ReadSpans(List<FrameTimeSpan> output)
        {
            output.Clear();
            nint engine = ScriptRuntime._enginePtr;
            double frameMs = 0.0;
            uint count = engine == 0 ? 0 : Native.GetSpans(engine, null, 0, &frameMs);
            if (count == 0)
                return frameMs;
            CollectionsMarshal.SetCount(output, (int)count);
            fixed (FrameTimeSpan* spans = CollectionsMarshal.AsSpan(output))
                Native.GetSpans(engine, spans, count, &frameMs);
            return frameMs;
        }

        // Frames measured since the last Reset.
        public static long Frames => ScriptRuntime._enginePtr == 0 ? 0 : (long)Native.GetFrames(ScriptRuntime._enginePtr);

        // Starts the totals and maximums again.
        public static void Reset()
        {
            if (ScriptRuntime._enginePtr != 0)
                Native.Reset(ScriptRuntime._enginePtr);
        }

        // Every step in the order it first ran, stages included.
        public static void Read(List<FrameTime> output)
        {
            output.Clear();
            nint engine = ScriptRuntime._enginePtr;
            uint count = engine == 0 ? 0 : Native.GetCount(engine);
            for (uint i = 0; i < count; i++)
            {
                InfoAbi info;
                if (Native.Get(engine, i, &info))
                    output.Add(new FrameTime(info.Id, info.Stage, info.Kind, Marshal.PtrToStringUTF8(info.Name) ?? string.Empty, info.ModuleId, (int)info.Count,
                        info.LastMs, info.AverageMs, info.MaxMs, info.TotalMs));
            }
        }

        internal static void Begin() => _measuring = On;

        // 0 while the timings are off; Step.Add then does nothing.
        internal static long Start() => _measuring ? Stopwatch.GetTimestamp() : 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct InfoAbi
        {
            public nint Name;
            public uint Id;
            public uint Stage;
            public FrameTimeKind Kind;
            public uint ModuleId;
            public uint Count;
            public uint Reserved;
            public double LastMs;
            public double AverageMs;
            public double MaxMs;
            public double TotalMs;
        }

        private static partial class Native
        {
            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsSetOn")]
            public static partial void SetOn(nint engine, [MarshalAs(UnmanagedType.U1)] bool on);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsIsOn")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool IsOn(nint engine);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsRegister", StringMarshalling = StringMarshalling.Utf8)]
            public static partial uint Register(nint engine, uint kind, string name, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsAdd")]
            public static partial void Add(nint engine, uint id, double ms, uint count);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsSetSpansOn")]
            public static partial void SetSpansOn(nint engine, [MarshalAs(UnmanagedType.U1)] bool on);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsGetSpans")]
            public static partial uint GetSpans(nint engine, FrameTimeSpan* spans, uint capacity, double* frameMs);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsReset")]
            public static partial void Reset(nint engine);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsGetFrames")]
            public static partial ulong GetFrames(nint engine);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsGetCount")]
            public static partial uint GetCount(nint engine);

            [LibraryImport(NativeLib, EntryPoint = "XG_FrameTimingsGet")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool Get(nint engine, uint index, InfoAbi* info);
        }
    }
}
