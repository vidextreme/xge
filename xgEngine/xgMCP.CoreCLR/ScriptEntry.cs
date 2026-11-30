// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace xgMCP.CoreCLR
{
    // The module's entry points, in its own load context. Init loads this same DLL into the editor's load context and
    // forwards everything to Commands there, so commands share the editor's statics. Nothing here may touch an editor or
    // kit type: this context would load separate copies.
    public static unsafe class ScriptEntry
    {
        private const string EditorAssembly = "xgEditor.CoreCLR";

        private static Action<float>? _update;
        private static Action? _stop;
        private static Action<string, string>? _message;

        [UnmanagedCallersOnly]
        public static int Init(nint engine, uint moduleID)
        {
            try
            {
                Assembly self = typeof(ScriptEntry).Assembly;
                AssemblyLoadContext? editor = AssemblyLoadContext.All.FirstOrDefault(c => c.Assemblies.Any(a => a.GetName().Name == EditorAssembly));
                if (editor is null)
                {
                    Console.Error.WriteLine("[MCP] The editor isn't loaded. Load this module as a child of the editor module.");
                    return 0;
                }
                Type commands = editor.LoadFromAssemblyPath(self.Location).GetType("xgMCP.CoreCLR.Commands", true)!;
                if (!(bool)commands.GetMethod("Start")!.Invoke(null, [engine, moduleID])!)
                    return 0;
                _update = commands.GetMethod("Update")!.CreateDelegate<Action<float>>();
                _stop = commands.GetMethod("Stop")!.CreateDelegate<Action>();
                _message = commands.GetMethod("OnMessage")!.CreateDelegate<Action<string, string>>();
                return 1;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[MCP] The module can't start: {e.InnerException ?? e}");
                return 0;
            }
        }

        [UnmanagedCallersOnly]
        public static void Update(float dt)
        {
            try
            {
                _update?.Invoke(dt);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[MCP] Update failed: {e}");
            }
        }

        [UnmanagedCallersOnly]
        public static void Shutdown()
        {
            try
            {
                _stop?.Invoke();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[MCP] Stop failed: {e}");
            }
            _update = null;
            _stop = null;
            _message = null;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        public static void OnMessage(nint typeName, nint payload, int payloadSize)
        {
            try
            {
                _message?.Invoke(Marshal.PtrToStringUTF8(typeName) ?? string.Empty,
                    payload == 0 || payloadSize <= 0 ? string.Empty : Marshal.PtrToStringUTF8(payload, payloadSize));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[MCP] OnMessage failed: {e}");
            }
        }
    }
}
