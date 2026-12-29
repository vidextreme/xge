// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace xg
{
    // Play Standalone: loads the project's runtime kits next to its scripts before they start. The scripts' .deps.json
    // doesn't name the kits, so .NET wouldn't find them, and scenes only look for components in assemblies that are already
    // loaded. The editor writes the kits' assembly names, one per line, to a file in the run folder. Inside the editor
    // KitService loads them, and a built game has them compiled in.
    public static class RuntimeKits
    {
        public const string ListFile = "runtime-kits.txt";

        [UnconditionalSuppressMessage("SingleFile", "IL3000", Justification = "Only with dynamic code (CoreCLR); an empty location is skipped.")]
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only with dynamic code (CoreCLR).")]
        internal static void Load(Assembly scripts)
        {
            if (!RuntimeFeature.IsDynamicCodeSupported || Path.GetDirectoryName(scripts.Location) is not { Length: > 0 } folder)
                return;
            string list = Path.Combine(folder, ListFile);
            if (!File.Exists(list) || AssemblyLoadContext.GetLoadContext(scripts) is not { } context)
                return;
            foreach (string name in File.ReadAllLines(list).Where(line => line.Length > 0))
            {
                try
                {
                    context.LoadFromAssemblyPath(Path.Combine(folder, name + ".dll"));
                    Debug.Log($"[Kits] Loaded the runtime kit assembly {name}");
                }
                catch (Exception e) when (e is IOException or BadImageFormatException)
                {
                    Debug.LogError($"[Kits] Could not load the runtime kit assembly {name}: {e.Message}");
                }
            }
        }
    }
}
