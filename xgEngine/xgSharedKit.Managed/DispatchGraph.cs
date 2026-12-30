// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace xg
{
    // One group as a project defines it. After: groups of the same flow that finish before it starts.
    public sealed record DispatchGroupSetting(string Name, DispatchFlow Flow, IReadOnlyList<string> After, DispatchGroupFlags Flags = DispatchGroupFlags.None);

    // One group in the order they run.
    public readonly record struct DispatchGroupInfo(string Name, DispatchFlow Flow, DispatchGroupFlags Flags, int StepCount);

    // One function in the graph. WantedGroup differs from Group when the group it asks for doesn't exist.
    public readonly record struct DispatchStepInfo(string Name, string Group, string WantedGroup, uint Id, uint ModuleId, DispatchStepKind Kind,
        DispatchStepFlags Flags, bool OnWorkers, int Count, double LastMs, double AverageMs);

    // Something Race Check found in a function of a parallel group.
    public readonly record struct DispatchRace(string Function, string Text);

    // The order of a frame's functions (xgBase/public/xgDispatch.h). A project's groups are set by the editor's Dispatch
    // Graph panel; code names them with [DispatchGroup]. Main thread only.
    public static unsafe partial class DispatchGraph
    {
        private const string NativeLib = "xgScriptNative";

        private static DispatchStep?[] _steps = Array.Empty<DispatchStep?>();
        private static readonly Dictionary<nint, string> _names = new();
        private static int* _inFlight;
        private static bool _attached;

        // Replaces every group. On false nothing changed and error says why.
        public static bool SetGroups(IReadOnlyList<DispatchGroupSetting> groups, out string error)
        {
            nint engine = ScriptRuntime.EnginePtr;
            error = string.Empty;
            if (engine == 0)
                return false;
            List<nint> memory = new();
            nint Text(string text)
            {
                nint p = Marshal.StringToCoTaskMemUTF8(text);
                memory.Add(p);
                return p;
            }
            try
            {
                GroupAbi[] native = new GroupAbi[groups.Count];
                for (int i = 0; i < native.Length; i++)
                {
                    IReadOnlyList<string> after = groups[i].After;
                    nint* names = (nint*)Marshal.AllocCoTaskMem(sizeof(nint) * Math.Max(after.Count, 1));
                    memory.Add((nint)names);
                    for (int a = 0; a < after.Count; a++)
                        names[a] = Text(after[a]);
                    native[i] = new GroupAbi { Name = Text(groups[i].Name), After = names, AfterCount = (uint)after.Count, Flow = groups[i].Flow, Flags = groups[i].Flags };
                }
                byte* buffer = stackalloc byte[512];
                buffer[0] = 0;
                bool ok;
                fixed (GroupAbi* p = native)
                    ok = Native.SetGroups(engine, ScriptRuntime.ModuleID, p, (uint)native.Length, buffer, 512);
                error = ok ? string.Empty : Marshal.PtrToStringUTF8((nint)buffer) ?? string.Empty;
                return ok;
            }
            finally
            {
                foreach (nint p in memory)
                    Marshal.FreeCoTaskMem(p);
            }
        }

        public static List<DispatchGroupInfo> GetGroups()
        {
            List<DispatchGroupInfo> groups = new();
            nint engine = ScriptRuntime.EnginePtr;
            uint count = engine == 0 ? 0 : Native.GetGroupCount(engine, ScriptRuntime.ModuleID);
            for (uint i = 0; i < count; i++)
            {
                GroupInfoAbi info;
                if (Native.GetGroup(engine, ScriptRuntime.ModuleID, i, &info))
                    groups.Add(new DispatchGroupInfo(NameAt(info.Name), info.Flow, info.Flags, (int)info.StepCount));
            }
            return groups;
        }

        // Every module's functions that are in the graph now, in the order they were added.
        public static void ReadSteps(List<DispatchStepInfo> output)
        {
            output.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            uint count = engine == 0 ? 0 : Native.GetStepCount(engine, ScriptRuntime.ModuleID);
            for (uint i = 0; i < count; i++)
            {
                StepInfoAbi info;
                if (Native.GetStep(engine, ScriptRuntime.ModuleID, i, &info))
                    output.Add(new DispatchStepInfo(Marshal.PtrToStringUTF8(info.Name) ?? string.Empty, NameAt(info.Group), NameAt(info.WantedGroup), info.Id, info.ModuleId, info.Kind,
                        info.Flags, info.OnWorkers != 0, (int)info.Count, info.LastMs, info.AverageMs));
            }
        }

        // A debug option for the editor: before a parallel function runs, runs its instances in other orders and reports what
        // depends on it, one function at a time. Slow. Turning it on forgets what was found.
        public static bool RaceCheck
        {
            get => ScriptRuntime._enginePtr != 0 && Native.IsRaceCheckOn(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
            set
            {
                if (ScriptRuntime._enginePtr != 0)
                    Native.SetRaceCheck(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, value);
            }
        }

        // What Race Check found, in every module. Returns how many functions it has looked at.
        public static int ReadRaces(List<DispatchRace> output)
        {
            output.Clear();
            nint engine = ScriptRuntime._enginePtr;
            uint checkedFunctions = 0;
            uint count = engine == 0 ? 0 : Native.GetRaceCount(engine, ScriptRuntime.ModuleID, &checkedFunctions);
            for (uint i = 0; i < count; i++)
                if (Native.GetRace(engine, ScriptRuntime.ModuleID, i, out nint function, out nint text))
                    output.Add(new DispatchRace(Marshal.PtrToStringUTF8(function) ?? string.Empty, Marshal.PtrToStringUTF8(text) ?? string.Empty));
            return (int)checkedFunctions;
        }

        // text null: function was checked.
        internal static void AddRace(string function, string? text) => Native.AddRace(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, function, text);

        internal static bool HasGroup(string name)
        {
            foreach (DispatchGroupInfo group in GetGroups())
                if (group.Name == name)
                    return true;
            return false;
        }

        // While steps run on workers, waits for them before the main thread changes what they may read. No-op on a worker.
        internal static void Sync()
        {
            if (_inFlight != null && *_inFlight != 0 && ScriptThread.IsMain && !ScriptThread.InWorkerStep)
                Native.Sync(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
        }

        // Sync for the steps that use one data type.
        internal static void SyncData(uint type)
        {
            if (_inFlight != null && *_inFlight != 0 && ScriptThread.IsMain && !ScriptThread.InWorkerStep)
                Native.SyncData(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type);
        }

        internal static void Attach(nint engine, uint moduleId)
        {
            CheckLayout();
            ModuleAbi module = new() { Begin = &ModuleBegin, End = &ModuleEnd, GroupBegin = &GroupBegin };
            _attached = Native.SetModule(engine, moduleId, &module);
            if (!_attached)
            {
                Debug.LogWarning("[Dispatch] There is no dispatch graph here (is this module inside game.kernel?): component updates don't run.");
                return;
            }
            _inFlight = (int*)Native.GetInFlight(engine, moduleId);
            foreach (DispatchStep? step in _steps)
                if (step is not null)
                    AddNative(step);
        }

        internal static void Detach(nint engine, uint moduleId)
        {
            if (_attached && engine != 0)
            {
                Sync();
                Native.RemoveSteps(engine, moduleId);
            }
            _attached = false;
            _inFlight = null;
            foreach (DispatchStep? step in _steps)
                step?.Reset();
            _steps = Array.Empty<DispatchStep?>();
            _names.Clear();
            Dispatch.Clear();
            xg.RaceCheck.Clear();
        }

        internal static void Add(DispatchStep step)
        {
            if (step.Index >= 0)
                return;
            Sync();
            step.Index = _steps.Length;
            DispatchStep?[] steps = new DispatchStep?[_steps.Length + 1];
            _steps.CopyTo(steps, 0);
            steps[step.Index] = step;
            Volatile.Write(ref _steps, steps);
            if (_attached)
                AddNative(step);
        }

        private static void AddNative(DispatchStep step)
        {
            StepAbi desc = new()
            {
                Thread = step.OnWorkers ? DispatchThread.Worker : DispatchThread.Main,
                ReadCount = (uint)step.Reads.Length,
                WriteCount = (uint)step.Writes.Length,
                Function = &RunStep,
                User = step.Index,
                Flags = step.Flags,
                Kind = step.Kind,
                Phase = step.Phase,
                Owner = step.Owner,
                Prepare = &PrepareStep,
                Finish = &FinishStep,
            };
            fixed (uint* reads = step.Reads)
            fixed (uint* writes = step.Writes)
            {
                desc.Reads = reads;
                desc.Writes = writes;
                if (Native.AddStep(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, step.Name, step.Group, &desc) == 0)
                    Debug.LogError($"[Dispatch] {step.Name} could not be added to the dispatch graph.");
            }
        }

        // This module's steps in the order of the graph, for updates outside the frame (Simulate). Groups that are off
        // are left out.
        internal static List<(string Group, DispatchStep Step)> InOrder(bool fixedSteps)
        {
            List<DispatchGroupInfo> groups = GetGroups();
            List<(int Group, DispatchStep Step)> found = new();
            foreach (DispatchStep? step in _steps)
            {
                if (step is null || (step.Flags & DispatchStepFlags.Fixed) != 0 != fixedSteps)
                    continue;
                int group = groups.FindIndex(g => g.Name == step.Group);
                if (group < 0)
                    group = groups.FindIndex(g => g.Name == Dispatch.DefaultGroup);
                if (group < 0 || (groups[group].Flags & DispatchGroupFlags.Off) == 0)
                    found.Add((group, step));
            }
            return found.OrderBy(f => f.Group).ThenBy(f => f.Step.Phase).ThenBy(f => f.Step.Index)
                .Select(f => (f.Group < 0 ? Dispatch.DefaultGroup : groups[f.Group].Name, f.Step)).ToList();
        }

        private static string NameAt(nint name)
        {
            if (!_names.TryGetValue(name, out string? text))
                _names[name] = text = Marshal.PtrToStringUTF8(name) ?? string.Empty;
            return text;
        }

        // ------------------------------------------------------------
        // Called by the graph
        // ------------------------------------------------------------
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static uint PrepareStep(nint user, ContextAbi* context, uint* count)
        {
            DispatchStep step = _steps[user]!;
            try
            {
                int instances = 0;
                int batches = context->Split != 0 ? step.PrepareBatches(context->Dt, out instances) : step.PrepareMain(out instances);
                *count = (uint)instances;
                return (uint)batches;
            }
            catch (Exception e)
            {
                step.Report(e);
                return 0;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void RunStep(nint user, ContextAbi* context)
        {
            DispatchStep step = Volatile.Read(ref _steps)[user]!;
            if (context->Split != 0)
            {
                step.RunWorker((int)context->Begin, context->Dt);
                return;
            }
            try
            {
                step.RunMain(context->Dt);
            }
            catch (Exception e)
            {
                step.Report(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void FinishStep(nint user, ContextAbi* context)
        {
            DispatchStep step = _steps[user]!;
            try
            {
                step.FinishBatches();
            }
            catch (Exception e)
            {
                step.Report(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void ModuleBegin(nint user, float deltaTime)
        {
            try
            {
                xg.RaceCheck.BeginFrame();
                ActorRegistry.BeginFrame();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void ModuleEnd(nint user, float deltaTime)
        {
            try
            {
                foreach (DispatchStep? step in _steps)
                    step?.EndFrame();
                Dispatch.EndFrame();
                ActorRegistry.EndFrame(deltaTime);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void GroupBegin(nint user, nint group, uint runs)
        {
            try
            {
                Dispatch.RunCalls(NameAt(group), runs != 0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // ------------------------------------------------------------
        // Native interop
        // ------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct GroupAbi
        {
            public nint Name;
            public nint* After;
            public uint AfterCount;
            public DispatchFlow Flow;
            public DispatchGroupFlags Flags;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ContextAbi
        {
            public float Dt;
            public uint Begin;
            public uint End;
            public uint Split;
            public void* Reads;
            public void* Writes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StepAbi
        {
            public nint Name;
            public nint Group;
            public DispatchThread Thread;
            public uint BatchSize;
            public uint* Reads;
            public uint ReadCount;
            public uint WriteCount;
            public uint* Writes;
            public delegate* unmanaged[Cdecl]<nint, ContextAbi*, void> Function;
            public nint User;
            public DispatchStepFlags Flags;
            public DispatchStepKind Kind;
            public uint Phase;
            public uint Reserved;
            public ulong Owner;
            public delegate* unmanaged[Cdecl]<nint, ContextAbi*, uint*, uint> Prepare;
            public delegate* unmanaged[Cdecl]<nint, ContextAbi*, void> Finish;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ModuleAbi
        {
            public delegate* unmanaged[Cdecl]<nint, float, void> Begin;
            public delegate* unmanaged[Cdecl]<nint, float, void> End;
            public delegate* unmanaged[Cdecl]<nint, nint, uint, void> GroupBegin;
            public nint User;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GroupInfoAbi
        {
            public nint Name;
            public DispatchFlow Flow;
            public DispatchGroupFlags Flags;
            public uint StepCount;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StepInfoAbi
        {
            public nint Name;
            public nint Group;
            public nint WantedGroup;
            public uint Id;
            public uint ModuleId;
            public DispatchStepKind Kind;
            public DispatchStepFlags Flags;
            public uint OnWorkers;
            public uint Count;
            public double LastMs;
            public double AverageMs;
        }

        // Throws when a struct here differs from the engine's.
        private static void CheckLayout()
        {
            ReadOnlySpan<int> sizes = [sizeof(GroupAbi), sizeof(StepAbi), sizeof(ContextAbi), sizeof(ModuleAbi), sizeof(GroupInfoAbi), sizeof(StepInfoAbi)];
            for (int i = 0; i < sizes.Length; i++)
                if (Native.SizeOf((uint)i) != sizes[i])
                    throw new InvalidOperationException($"The dispatch graph's struct {i} has {sizes[i]} bytes here and {Native.SizeOf((uint)i)} in the engine.");
        }

        private static partial class Native
        {
            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSetRaceCheck")]
            public static partial void SetRaceCheck(nint engine, uint moduleId, [MarshalAs(UnmanagedType.U1)] bool on);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchIsRaceCheckOn")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool IsRaceCheckOn(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchAddRace", StringMarshalling = StringMarshalling.Utf8)]
            public static partial void AddRace(nint engine, uint moduleId, string function, string? text);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetRaceCount")]
            public static partial uint GetRaceCount(nint engine, uint moduleId, uint* checkedFunctions);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetRace")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool GetRace(nint engine, uint moduleId, uint index, out nint function, out nint text);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSetGroups")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool SetGroups(nint engine, uint moduleId, GroupAbi* groups, uint count, byte* error, uint errorSize);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetGroupCount")]
            public static partial uint GetGroupCount(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetGroup")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool GetGroup(nint engine, uint moduleId, uint index, GroupInfoAbi* info);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchAddStep", StringMarshalling = StringMarshalling.Utf8)]
            public static partial uint AddStep(nint engine, uint moduleId, string name, string? group, StepAbi* desc);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchRemoveSteps")]
            public static partial void RemoveSteps(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSetModule")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool SetModule(nint engine, uint moduleId, ModuleAbi* desc);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetStepCount")]
            public static partial uint GetStepCount(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetStep")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool GetStep(nint engine, uint moduleId, uint index, StepInfoAbi* info);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchGetInFlight")]
            public static partial nint GetInFlight(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSync")]
            public static partial void Sync(nint engine, uint moduleId);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSyncData")]
            public static partial void SyncData(nint engine, uint moduleId, uint type);

            [LibraryImport(NativeLib, EntryPoint = "XG_DispatchSizeOf")]
            public static partial uint SizeOf(uint which);
        }
    }
}
