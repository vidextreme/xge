// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using xg;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // The server inside the editor's load context: settings, transport and the command host. Everything here runs on the
    // main thread.
    public static class Commands
    {
        private const double FrameBudget = 4.0;

        private static CommandHost? _host;
        private static MCPServer? _server;
        private static MCPConnections? _connections;
        private static HTTPTransport? _transport;
        private static int _port;
        private static long _nextCheck;

        public static CommandHost? Host => _host;
        public static MCPConnections? Connections => _connections;
        // The port the server listens on, or 0.
        public static int ListeningPort => _transport is null ? 0 : _port;
        // Why the port in the settings couldn't be opened, or null.
        public static string? ListenError { get; private set; }
        public static nint Engine { get; private set; }
        public static uint ModuleID { get; private set; }
        // Smoothed seconds per frame.
        public static float FrameTime { get; private set; }
        public static long Frames { get; private set; }

        public static bool Start(nint engine, uint moduleID)
        {
            if (_host is not null)
            {
                Warn("The server already runs in this editor. It is loaded twice, by the config and as a kit; only the first one is used.");
                return false;
            }
            PromptPanel.Remove();
            if (ProjectService.Current is not { } project)
            {
                Warn("No project is open, so the server doesn't start.");
                return false;
            }
            if (!MCPConnections.IsIgnored(project.Root))
            {
                Warn($"The project's .gitignore doesn't list UserSettings/, where access tokens are kept. Add that line, then start again ({project.Root}).");
                return false;
            }
            if (MissingMember() is string missing)
            {
                Warn($"This build doesn't match the editor ({missing}). Rebuild xgMCP.CoreCLR.");
                return false;
            }

            Engine = engine;
            ModuleID = moduleID;
            _host = new CommandHost { Log = Warn };
            ProjectCommands.Register(_host);
            SceneReadCommands.Register(_host);
            CodeCommands.Register(_host);
            EngineCommands.Register(_host);
            SceneEditCommands.Register(_host);
            HistoryCommands.Register(_host);
            SceneQueryCommands.Register(_host);
            PhysicsCommands.Register(_host);
            AudioCommands.Register(_host);
            InputCommands.Register(_host);
            ViewCaptureCommands.Register(_host);
            SceneFileCommands.Register(_host);
            ScriptCommands.Register(_host);
            ToolCommands.Register(_host);
            PlayCommands.Register(_host);
            UIRunCommands.Register(_host);
            ModuleCommands.Register(_host);
            AssetEditCommands.Register(_host);
            JobCommands.Register(_host);
            PlanCommands.Register(_host);
            ApprovalPanel.Start(_host);
            PromptPanel.Start(_host);
            _host.Finished += (call, result) =>
            {
                if (call.Tool.Kind != CommandKind.Read)
                    Debug.Log($"[MCP] {call.Caller.Name}: {call.Tool.Name}{call.Refusal switch { CallRefusal.User => " denied", CallRefusal.Timeout => " timed out", _ => result.IsError ? " failed" : string.Empty }}");
            };
            _server = new MCPServer(_host, ScriptRuntime.EngineVersion, Instructions);
            _connections = new MCPConnections(Path.Combine(project.Root, "UserSettings"), Warn);
            _connections.Refused += caller => _host.Cancel(caller, "This connection was disconnected.");
            _connections.Reload();
            Listen();
            return true;
        }

        public static void Update(float dt)
        {
            if (_host is null)
                return;
            Frames++;
            FrameTime = FrameTime <= 0.0f ? dt : FrameTime + (dt - FrameTime) * 0.1f;
            long now = Environment.TickCount64;
            if (now >= _nextCheck)
            {
                _nextCheck = now + 1000;
                if (_connections!.Reload())
                    Listen();
                _connections.SaveState(false);
            }
            ApprovalPanel.Update();
            PromptPanel.Update();
            ScriptCommands.Update();
            PlayCommands.Update();
            _host.Update(FrameBudget);
        }

        public static void Stop()
        {
            if (_host is null)
                return;
            ApprovalPanel.Stop();
            _host.Stop();
            PromptPanel.Stop();
            _transport?.Stop(TimeSpan.FromSeconds(1));
            _connections?.SaveState(true);
            _transport = null;
            _host = null;
            ScriptRuntime.RunBetweenFrames(RemoveWhenStopped);
            Debug.Log("[MCP] Stopped");
        }

        // Runs only when the editor goes on without the module. While it closes there is no next frame, so its layout is
        // still saved with the panel.
        private static void RemoveWhenStopped()
        {
            if (_host is null)
                PromptPanel.Remove();
        }

        // Reads UserSettings/MCP.json now (after the settings pages wrote it) and moves the listener if the port changed.
        public static void ReloadSettings()
        {
            if (_connections is null)
                return;
            if (_connections.Reload())
                Listen();
        }

        public static void OnMessage(string type, string payload) => ModuleCommands.Received(type, payload);

        internal static void Warn(string message) => Debug.LogWarning("[MCP] " + message);

        // Starts the listener, or moves it when the port in the settings changed. A port that can't be opened keeps the
        // old listener.
        private static void Listen()
        {
            int port = _connections!.Port;
            if (port == _port && (_transport is not null || port == 0))
                return;
            if (port == 0)
            {
                Debug.Log("[MCP] No connections are set up yet (UserSettings/MCP.json has no port)");
                return;
            }
            HTTPTransport next = new(_server!, _connections, port, Warn);
            try
            {
                next.Start();
            }
            catch (HttpListenerException e)
            {
                next.Dispose();
                ListenError = $"Port {port} can't be opened: {e.Message}";
                Debug.LogError("[MCP] " + ListenError);
                return;
            }
            ListenError = null;
            _transport?.Dispose();
            _transport = next;
            _port = port;
            Debug.Log($"[MCP] Listening on http://127.0.0.1:{port}/mcp, {_connections.Callers.Count} connection(s)");
        }

        // Compiles every method of this assembly, so a member the editor no longer has is found now and not in a call.
        private static string? MissingMember()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            try
            {
                foreach (Type type in typeof(Commands).Assembly.GetTypes())
                {
                    if (type.ContainsGenericParameters || type == typeof(ScriptEntry))
                        continue;
                    foreach (MethodBase method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
                        if (!method.IsAbstract && !method.ContainsGenericParameters)
                            RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                return null;
            }
            catch (Exception e) when (e is MissingMemberException or TypeLoadException or ReflectionTypeLoadException or FileNotFoundException)
            {
                return e is ReflectionTypeLoadException load ? load.LoaderExceptions.FirstOrDefault()?.Message : e.Message;
            }
        }

        private static string Instructions() =>
            $"The xge editor with the project \"{ProjectService.Current?.Name}\" open at {ProjectService.Current?.Root}. " +
            "Read project_info first. Asset paths are project-relative and start with Assets/. Scripts are the .cs files under Assets; " +
            "those in a folder named Editor are editor-only. Space is left-handed, Y up, in meters; rotations are degrees (x pitch, y yaw, z roll). " +
            "After changing scripts, call scripts_build and wait for the job before using them. [ToolButton] and [ToolToggle] methods in editor scripts appear in tool_list. Actor ids last for the session; sceneId is stable across saving and loading. " +
            "For work with several steps, report your plan with plan_update and update it as steps start and finish.";
    }
}
