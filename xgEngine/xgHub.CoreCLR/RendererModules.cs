// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xgHub.CoreCLR
{
    // The renderer modules next to xge, found by name: any xgRenderer<Label> module file.
    internal static class RendererModules
    {
        private const string Prefix = "xgRenderer";

        // Module names, as EngineConfig.RendererModule takes them.
        public static IReadOnlyList<string> Installed()
        {
            string? folder = Path.GetDirectoryName(Environment.ProcessPath);
            if (!Directory.Exists(folder))
                return Array.Empty<string>();
            return Directory.EnumerateFiles(folder, Prefix + "*").Where(f => Path.GetExtension(f) is ".dll" or ".so" or ".dylib")
                .Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal).ToList();
        }

        public static string Label(string module) => module[Prefix.Length..];
    }
}
