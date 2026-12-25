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
                Type commands = LoadInto(editor, self).GetType("xgMCP.CoreCLR.Commands", true)!;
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

        // The editor's copy of this DLL, from memory so the file isn't locked. A context holds one copy for good, so a
        // later start gets the same one.
        private static Assembly LoadInto(AssemblyLoadContext editor, Assembly self)
        {
            if (editor.Assemblies.FirstOrDefault(a => a.GetName().Name == self.GetName().Name) is { } loaded)
                return loaded;
            string file = FileOf(self);
            string symbols = Path.ChangeExtension(file, ".pdb");
            using MemoryStream image = new(File.ReadAllBytes(file));
            using MemoryStream? pdb = File.Exists(symbols) ? new MemoryStream(File.ReadAllBytes(symbols)) : null;
            return editor.LoadFromStream(image, pdb);
        }

        // This DLL's file. A module loaded from bytes has no location; its load context then names the folder.
        private static string FileOf(Assembly self)
        {
            if (self.Location.Length > 0)
                return self.Location;
            AssemblyLoadContext? context = AssemblyLoadContext.GetLoadContext(self);
            string folder = context?.GetType().GetProperty("Folder")?.GetValue(context) as string ?? AppContext.BaseDirectory;
            return Path.GetFullPath(Path.Combine(folder, self.GetName().Name + ".dll"));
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
