// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Runs the IDrawGizmos components of every script module once a frame while a Scene panel is open: each load context
    // has its own xgSharedKit.Managed (its own actors and Gizmos), so xg.Gizmos.DrawModule is called in each one. Actors
    // the editor hides are skipped unless hidden actors are shown; the camera is the first Scene panel's.
    public static class ComponentGizmos
    {
        private const string KitAssembly = "xgSharedKit.Managed";
        private static readonly ConditionalWeakTable<Assembly, MethodInfo> _entries = new();
        private static readonly Func<ulong, int> _actorState = ActorState;

        public static void Update()
        {
            ScenePanel? panel = ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault(p => p.IsOpen);
            if (panel is null)
                return;
            panel.GetCamera(out Vector3 eye, out _, out _, out _);
            object[] arguments = { _actorState, eye.x, eye.y, eye.z };
            foreach (AssemblyLoadContext context in AssemblyLoadContext.All)
            {
                foreach (Assembly assembly in context.Assemblies)
                {
                    if (assembly.GetName().Name != KitAssembly || EntryOf(assembly) is not { } entry)
                        continue;
                    try
                    {
                        entry.Invoke(null, arguments);
                    }
                    catch (TargetInvocationException e)
                    {
                        Debug.LogException(e.InnerException ?? e);
                    }
                }
            }
        }

        private static MethodInfo? EntryOf(Assembly assembly)
        {
            if (_entries.TryGetValue(assembly, out MethodInfo? cached))
                return cached;
            MethodInfo? entry = assembly.GetType("xg.Gizmos")?.GetMethod("DrawModule", BindingFlags.Public | BindingFlags.Static);
            if (entry is not null)
                _entries.AddOrUpdate(assembly, entry);
            return entry;
        }

        private static int ActorState(ulong id)
        {
            ActorID actor = new(id);
            if (!ActorEditorState.ShowHidden && ActorEditorState.IsHiddenInHierarchy(actor))
                return 2;
            return Selection.Contains(actor) ? 1 : 0;
        }
    }
}
