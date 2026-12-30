// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Text;

namespace xg
{
    public delegate void LogCallback(MessageType type, IntPtr message);

    public sealed partial class ScriptRuntime
    {
        public static uint ModuleID { get; private set; }
        // For calls that any thread may make at any time (log, jobs, messages). Everything else uses EnginePtr.
        internal static nint _enginePtr;

        // Throws inside a function that the Dispatch Graph runs on workers.
        internal static nint EnginePtr
        {
            get
            {
                if (ScriptThread.Current is { } step)
                    throw step.Error("This engine call");
                return _enginePtr;
            }
        }

        public static void Initialize(nint ptr, uint moduleID)
        {
            _enginePtr = ptr;
            ModuleID = moduleID;

            // Catch managed/native math struct size drift before it corrupts memory.
            // Not rethrown: Initialize runs inside an UnmanagedCallersOnly entry point.
            try
            {
                xg.math.MathLayout.Validate();
                RenderLayout.Validate();
            }
            catch (Exception e)
            {
                Debug.LogError($"[xgSharedKit] {e.Message}");
            }

            try
            {
                ActorRegistry.Attach(ptr, moduleID);
            }
            catch (Exception e)
            {
                Debug.LogError($"[xgSharedKit] Actor update registration failed: {e.Message}");
            }
        }

        public static void Shutdown()
        {
            try
            {
                RemoveAllLogCallbacks();
                ScriptModules.RemoveAllLogCallbacks();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                RenderFeatures.UnregisterAll();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                ControlSystem.Clear();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                Operation.DropAll();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                XFG.Core.EventX.ClearAllSystems();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                Subsystem.UnregisterAll();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            try
            {
                ActorRegistry.Detach(_enginePtr);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static readonly Queue<Action> _betweenFrames = new();

        // Runs action on the main thread after this frame's module and actor updates, outside every module update, so
        // it may load or unload script modules. Main thread only.
        public static unsafe void RunBetweenFrames(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            _betweenFrames.Enqueue(action);
            XG_RunBetweenFrames(EnginePtr, &BetweenFrames, 0);
        }

        // Pauses or resumes a script module and its subtree: their updates and their actors' component updates stop
        // while the rest of the engine runs. False for an unknown id.
        public static bool SetModulePaused(string id, bool paused) => XG_SetModulePaused(EnginePtr, id, paused);
        public static bool IsModulePaused(string id) => XG_IsModulePaused(EnginePtr, id);
        // Runs a paused module's subtree for one frame at a fixed delta time (1/60 s), on the next frame.
        public static bool StepModule(string id) => XG_StepModule(EnginePtr, id);

        // Pauses every module's actor (component) updates; the editor keeps them paused outside play mode.
        public static bool ActorUpdatesPaused
        {
            get => XG_AreActorUpdatesPaused(EnginePtr);
            set => XG_SetActorUpdatesPaused(EnginePtr, value);
        }

        // Runs the paused actor updates for one frame at 1/60 s, on the next frame.
        public static void StepActorUpdates() => XG_StepActorUpdates(EnginePtr);

        [UnmanagedCallersOnly]
        private static void BetweenFrames(nint user)
        {
            if (!_betweenFrames.TryDequeue(out Action? action))
                return;
            try
            {
                action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // ------------------------------------------------------------
        // Native interop
        // ------------------------------------------------------------

        private const string NativeLib = "xgScriptNative";

        [LibraryImport(NativeLib, EntryPoint = "XG_RunBetweenFrames")]
        private static unsafe partial void XG_RunBetweenFrames(nint enginePtr, delegate* unmanaged<nint, void> callback, nint user);

        [LibraryImport(NativeLib, EntryPoint = "XG_SetModulePaused", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_SetModulePaused(nint enginePtr, string id, [MarshalAs(UnmanagedType.U1)] bool paused);

        [LibraryImport(NativeLib, EntryPoint = "XG_IsModulePaused", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_IsModulePaused(nint enginePtr, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_StepModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_StepModule(nint enginePtr, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_SetActorUpdatesPaused")]
        private static partial void XG_SetActorUpdatesPaused(nint enginePtr, [MarshalAs(UnmanagedType.U1)] bool paused);

        [LibraryImport(NativeLib, EntryPoint = "XG_AreActorUpdatesPaused")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_AreActorUpdatesPaused(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_StepActorUpdates")]
        private static partial void XG_StepActorUpdates(nint enginePtr);

        // Mirrors xg::Route (xgBase/public/xgRoute.h).
        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct RouteAbi
        {
            public RouteType Type;
            public byte* Id;
            public int DepthLimit;
            public nint Predicate;
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_AddLogCallbackForEngine")]
        private static partial void XG_AddLogCallbackForEngine(nint enginePtr, nint callback);

        [LibraryImport(NativeLib, EntryPoint = "XG_RemoveLogCallbackForEngine")]
        private static partial void XG_RemoveLogCallbackForEngine(nint enginePtr, nint callback);

        [LibraryImport(NativeLib, EntryPoint = "XG_SendMessageToEngine", StringMarshalling = StringMarshalling.Utf8)]
        private static partial void XG_SendMessageToEngine(nint enginePtr, string typeName, byte[] payload, int payloadSize, uint sourceID);

        [LibraryImport(NativeLib, EntryPoint = "XG_SendMessageToEngine_Route", StringMarshalling = StringMarshalling.Utf8)]
        private static partial void XG_SendMessageToEngine_Route(nint enginePtr, string typeName, byte[] payload, int payloadSize, uint sourceID, RouteAbi route);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetPayloadMode")]
        private static partial PayloadMode XG_GetPayloadMode(nint enginePtr);

        public static PayloadMode PayloadMode => XG_GetPayloadMode(EnginePtr);

        public static string EngineVersion => Marshal.PtrToStringUTF8(XG_GetEngineVersion()) ?? string.Empty;

        // Absolute game project folder (xge.exe --project / gameconfig ProjectPath); empty when no project is open.
        public static string ProjectPath => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetProjectPath(EnginePtr)) ?? string.Empty;

        // The scene the game opens first, from the player's GameSettings.xgs; zero in the editor and without one.
        public static ResourceGUID StartScene
        {
            get
            {
                string text = EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetStartScene(EnginePtr)) ?? string.Empty;
                return ResourceID.TryParse(text, out ResourceID id) ? id.File : default;
            }
        }

        // Set when xge.exe was started with --new-project: the editor should create the project at ProjectPath.
        public static string NewProjectPath => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetNewProjectPath(EnginePtr)) ?? string.Empty;

        // The renderer module this process runs with (EngineConfig.RendererModule), empty without one.
        public static string RendererModule => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetRendererModule(EnginePtr)) ?? string.Empty;

        // What to call the renderer on screen, for example in a status bar. Says when it draws without a GPU.
        public static string RendererLabel => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetRendererLabel(EnginePtr)) ?? string.Empty;

        // Set when xge.exe was started with --build-game: the editor builds the project as a game, then quits.
        public static bool BuildGame => EnginePtr != 0 && XG_GetBuildGame(EnginePtr);

        // The build profile of xge.exe --build-profile, empty without one.
        public static string BuildProfile => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetBuildProfile(EnginePtr)) ?? string.Empty;

        // The folder of xge.exe --build-game, empty when it named none.
        public static string BuildGamePath => EnginePtr == 0 ? string.Empty : Marshal.PtrToStringUTF8(XG_GetBuildGamePath(EnginePtr)) ?? string.Empty;

        // False when xge.exe was started with --no-script-build (or gameconfig ProjectAutoBuild is false).
        public static bool ProjectAutoBuild => EnginePtr == 0 || XG_GetProjectAutoBuild(EnginePtr);

        // Loads a script module under parentId (null = this module's parent) with group (null = the parent's group).
        // Call it outside frame updates (for example during Init); returns false when loading fails.
        public static bool AddScriptModule(string id, string path, string? parentId = null, string? group = null) =>
            EnginePtr != 0 && XG_AddScriptModule(EnginePtr, ModuleID, id, path, parentId, group);

        public static bool RemoveScriptModule(string id) => EnginePtr != 0 && XG_RemoveScriptModule(EnginePtr, id);

        // Closes the main window at the end of the frame; the engine then shuts down normally and the process returns
        // exitCode.
        public static void RequestQuit(int exitCode = 0)
        {
            if (EnginePtr == 0)
                return;
            XG_SetExitCode(EnginePtr, exitCode);
            XG_RequestQuit(EnginePtr);
        }

        [LibraryImport(NativeLib, EntryPoint = "XG_RequestQuit")]
        private static partial void XG_RequestQuit(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_AddScriptModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_AddScriptModule(nint enginePtr, uint callerModuleId, string id, string path, string? parentId, string? group);

        [LibraryImport(NativeLib, EntryPoint = "XG_RemoveScriptModule", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_RemoveScriptModule(nint enginePtr, string id);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetProjectAutoBuild")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_GetProjectAutoBuild(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetEngineVersion")]
        private static partial nint XG_GetEngineVersion();

        [LibraryImport(NativeLib, EntryPoint = "XG_GetStartScene")]
        private static partial nint XG_GetStartScene(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetProjectPath")]
        private static partial nint XG_GetProjectPath(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetNewProjectPath")]
        private static partial nint XG_GetNewProjectPath(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetRendererModule")]
        private static partial nint XG_GetRendererModule(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetRendererLabel")]
        private static partial nint XG_GetRendererLabel(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetBuildGamePath")]
        private static partial nint XG_GetBuildGamePath(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetBuildGame")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static partial bool XG_GetBuildGame(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_GetBuildProfile")]
        private static partial nint XG_GetBuildProfile(nint enginePtr);

        [LibraryImport(NativeLib, EntryPoint = "XG_SetExitCode")]
        private static partial void XG_SetExitCode(nint enginePtr, int code);

        [LibraryImport(NativeLib, EntryPoint = "XG_RegisterSubsystemWithAlias", StringMarshalling = StringMarshalling.Utf8)]
        public static unsafe partial IntPtr RegisterSubsystemWithAlias(nint engine, uint moduleID, nint instancePtr,
                                        string subsystemName,
                                        delegate* unmanaged<nint, void> initFn,
                                        delegate* unmanaged<nint, void> shutdownFn,
                                        delegate* unmanaged<nint, float, void> updateFn);

        [LibraryImport(NativeLib, EntryPoint = "XG_UnregisterSubsystemWithAlias", StringMarshalling = StringMarshalling.Utf8)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static partial bool UnregisterSubsystemWithAlias(nint engine, uint moduleID, string subsystemName);

        // ------------------------------------------------------------
        // Logging
        // ------------------------------------------------------------

        private static readonly List<LogCallback> _logCallbacks = new();

        // Registered delegates stay referenced here until Shutdown, so the GC can't collect
        // a callback the engine still holds
        public static void AddLogCallback(LogCallback cb)
        {
            if (EnginePtr == 0)
                throw new InvalidOperationException("ScriptRuntime not initialized.");

            _logCallbacks.Add(cb);
            XG_AddLogCallbackForEngine(EnginePtr, Marshal.GetFunctionPointerForDelegate(cb));
        }

        public static void RemoveLogCallback(LogCallback cb)
        {
            if (EnginePtr == 0 || !_logCallbacks.Remove(cb))
                return;

            XG_RemoveLogCallbackForEngine(EnginePtr, Marshal.GetFunctionPointerForDelegate(cb));
        }

        private static void RemoveAllLogCallbacks()
        {
            if (EnginePtr != 0)
            {
                foreach (LogCallback cb in _logCallbacks)
                    XG_RemoveLogCallbackForEngine(EnginePtr, Marshal.GetFunctionPointerForDelegate(cb));
            }
            _logCallbacks.Clear();
        }

        // ------------------------------------------------------------
        // Managed → Native messaging
        // ------------------------------------------------------------

        public static void SendMessage(string typeName, object obj)
        {
            if (_enginePtr == 0)
                throw new InvalidOperationException("ScriptRuntime not initialized.");
            if (RaceCheck.InTrial)
                return;

            string json = System.Text.Json.JsonSerializer.Serialize(obj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            XG_SendMessageToEngine(_enginePtr, typeName, bytes, bytes.Length, ModuleID);
        }

        public static unsafe void SendMessage(string typeName, object obj, Route route)
        {
            if (_enginePtr == 0)
                throw new InvalidOperationException("ScriptRuntime not initialized.");
            if (RaceCheck.InTrial)
                return;

            string json = System.Text.Json.JsonSerializer.Serialize(obj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            byte[]? id = route.Id is null ? null : Encoding.UTF8.GetBytes(route.Id + "\0");
            fixed (byte* idPtr = id)
            {
                RouteAbi abi = new()
                {
                    Type = route.Type,
                    Id = idPtr,
                    DepthLimit = route.DepthLimit,
                    Predicate = route.Predicate,
                };
                XG_SendMessageToEngine_Route(_enginePtr, typeName, bytes, bytes.Length, ModuleID, abi);
            }
        }

        // ------------------------------------------------------------
        // Native → Managed dispatch
        // ------------------------------------------------------------

        public static void DispatchMessage(string typeName, object obj)
        {
            Console.WriteLine($"[Managed] Message received: {typeName}");
        }
    }
}
