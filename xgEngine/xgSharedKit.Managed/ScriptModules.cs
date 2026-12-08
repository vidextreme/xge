// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace xg
{
    public delegate void ModuleLogCallback(MessageType type, IntPtr moduleId, IntPtr message);

    // One node of the engine's script module tree (see ScriptEngine::VisitScriptModules).
    public sealed record ScriptModuleInfo(
        string Id,
        string ParentId,
        string Path,
        string Group,
        string Error,
        uint ModuleId,
        int Depth,
        ScriptBackendType Backend,
        ScriptModuleStatus Status,
        ScriptModuleKind Kind,
        int SubsystemCount,
        ulong UpdateCount,
        double LastUpdateMs,
        double AverageUpdateMs,
        double LoadMs,
        DateTimeOffset? LoadedAt)
    {
        public bool IsRunning => Status is ScriptModuleStatus.Running or ScriptModuleStatus.Paused;
    }

    // The script module tree: a snapshot of every node, lifecycle calls and module-tagged log callbacks. Changing the
    // tree (add, remove, start, shut down) must happen outside module updates: wrap the calls in
    // ScriptRuntime.RunBetweenFrames.
    public static partial class ScriptModules
    {
        private const string NativeLib = "xgScriptNative";

        [StructLayout(LayoutKind.Sequential)]
        private struct InfoAbi
        {
            public uint Size;
            public nint Id;
            public nint ParentId;
            public nint Path;
            public nint Group;
            public nint Error;
            public uint ModuleId;
            public uint Depth;
            public byte Backend;
            public byte Status;
            public byte Kind;
            public byte Reserved;
            public uint SubsystemCount;
            public ulong UpdateCount;
            public double LastUpdateMs;
            public double AverageUpdateMs;
            public double LoadMs;
            public long LoadedAtUnixMs;
        }

        public static unsafe List<ScriptModuleInfo> Snapshot()
        {
            var list = new List<ScriptModuleInfo>();
            if (ScriptRuntime._enginePtr == 0)
                return list;
            GCHandle handle = GCHandle.Alloc(list);
            try
            {
                XG_VisitScriptModules(ScriptRuntime._enginePtr, &OnVisit, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
            return list;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static unsafe void OnVisit(nint user, InfoAbi* info)
        {
            if (GCHandle.FromIntPtr(user).Target is not List<ScriptModuleInfo> list || info == null)
                return;
            list.Add(new ScriptModuleInfo(
                Text(info->Id), Text(info->ParentId), Text(info->Path), Text(info->Group), Text(info->Error),
                info->ModuleId, (int)info->Depth,
                (ScriptBackendType)info->Backend, (ScriptModuleStatus)info->Status, (ScriptModuleKind)info->Kind,
                (int)info->SubsystemCount, info->UpdateCount, info->LastUpdateMs, info->AverageUpdateMs, info->LoadMs,
                info->LoadedAtUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(info->LoadedAtUnixMs) : null));
        }

        private static string Text(nint p) => p == 0 ? string.Empty : Marshal.PtrToStringUTF8(p) ?? string.Empty;

        // Shuts a node and its subtree down, keeping them in the tree; refuses this module's own branch.
        public static bool Shutdown(string id) =>
            ScriptRuntime._enginePtr != 0 && XG_ShutdownScriptModule(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, id);

        public static bool Start(string id) => ScriptRuntime._enginePtr != 0 && XG_StartScriptModule(ScriptRuntime._enginePtr, id);

        public static bool Restart(string id) =>
            ScriptRuntime._enginePtr != 0 && XG_RestartScriptModule(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, id);

        // Adds a node without code under parentId (null = this module's parent).
        public static bool AddNullNode(string id, string? parentId = null, string? group = null) =>
            ScriptRuntime._enginePtr != 0 && XG_AddNullNode(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, id, parentId, group);

        // The id of the module with that numeric id ("" when unknown).
        public static string NameOf(uint moduleId) =>
            ScriptRuntime._enginePtr == 0 ? string.Empty : Text(XG_GetScriptModuleName(ScriptRuntime._enginePtr, moduleId));

        // This module's own id.
        public static string Self => NameOf(ScriptRuntime.ModuleID);

        // gameconfig EngineConfig.FocusPanel: the panel to focus after startup.
        public static string FocusPanel => ScriptRuntime._enginePtr == 0 ? string.Empty : Text(XG_GetFocusPanel(ScriptRuntime._enginePtr));

        // gameconfig EngineConfig.StandalonePanel: the panel shown alone in the main window, without the editor shell.
        public static string StandalonePanel => ScriptRuntime._enginePtr == 0 ? string.Empty : Text(XG_GetStandalonePanel(ScriptRuntime._enginePtr));

        // The absolute path of the config xge loaded ("" without one).
        public static string ConfigPath => ScriptRuntime._enginePtr == 0 ? string.Empty : Text(XG_GetConfigPath(ScriptRuntime._enginePtr));

        private static readonly List<ModuleLogCallback> _logCallbacks = new();

        // Like ScriptRuntime.AddLogCallback, with the writing module's id. Kept referenced until removed.
        public static void AddLogCallback(ModuleLogCallback cb)
        {
            if (ScriptRuntime._enginePtr == 0)
                throw new InvalidOperationException("ScriptRuntime not initialized.");
            _logCallbacks.Add(cb);
            XG_AddModuleLogCallbackForEngine(ScriptRuntime._enginePtr, Marshal.GetFunctionPointerForDelegate(cb));
        }

        public static void RemoveLogCallback(ModuleLogCallback cb)
        {
            if (ScriptRuntime._enginePtr == 0 || !_logCallbacks.Remove(cb))
                return;
            XG_RemoveModuleLogCallbackForEngine(ScriptRuntime._enginePtr, Marshal.GetFunctionPointerForDelegate(cb));
        }

        internal static void RemoveAllLogCallbacks()
        {
            if (ScriptRuntime._enginePtr != 0)
            {
                foreach (ModuleLogCallback cb in _logCallbacks)
                    XG_RemoveModuleLogCallbackForEngine(ScriptRuntime._enginePtr, Marshal.GetFunctionPointerForDelegate(cb));
            }
            _logCallbacks.Clear();
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_VisitScriptModules")]
        private static unsafe partial void XG_VisitScriptModules(nint engine, delegate* unmanaged[Cdecl]<nint, InfoAbi*, void> visitor, nint user);

        [LibraryImport(NativeLib, EntryPoint = "XG_ShutdownScriptModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_ShutdownScriptModule(nint engine, uint callerModuleId, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_StartScriptModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_StartScriptModule(nint engine, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_RestartScriptModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_RestartScriptModule(nint engine, uint callerModuleId, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_AddNullNode", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_AddNullNode(nint engine, uint callerModuleId, string id, string? parentId, string? group);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetScriptModuleName")]
        private static partial nint XG_GetScriptModuleName(nint engine, uint moduleId);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetFocusPanel")]
        private static partial nint XG_GetFocusPanel(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetStandalonePanel")]
        private static partial nint XG_GetStandalonePanel(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetConfigPath")]
        private static partial nint XG_GetConfigPath(nint engine);

        [LibraryImport(NativeLib, EntryPoint = "XG_AddModuleLogCallbackForEngine")]
        private static partial void XG_AddModuleLogCallbackForEngine(nint engine, nint callback);

        [LibraryImport(NativeLib, EntryPoint = "XG_RemoveModuleLogCallbackForEngine")]
        private static partial void XG_RemoveModuleLogCallbackForEngine(nint engine, nint callback);
    }
}
