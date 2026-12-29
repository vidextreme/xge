// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

namespace xgEditor.CoreCLR
{
    // What the History panel calls a material edit.
    internal static class MaterialUndo
    {
        public static string Describe(string name, MaterialAsset was, MaterialAsset now)
        {
            List<string> changes = new();
            if (!string.Equals(was.Shader, now.Shader, StringComparison.OrdinalIgnoreCase))
                return $"Change Shader of {name}";
            foreach (string param in was.Params.Keys.Union(now.Params.Keys))
                if (!was.Params.TryGetValue(param, out float[]? a) || !now.Params.TryGetValue(param, out float[]? b) || !a.SequenceEqual(b))
                    changes.Add(param);
            foreach (string texture in was.Textures.Keys.Union(now.Textures.Keys))
                if (!was.Textures.TryGetValue(texture, out string? a) || !now.Textures.TryGetValue(texture, out string? b) || a != b)
                    changes.Add(texture);
            return changes.Count switch
            {
                0 => $"Edit {name}",
                1 => $"Set {name}.{changes[0]}",
                _ => $"Edit {changes.Count} Properties of {name}",
            };
        }
    }
}
