// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

namespace xgEditor.CoreCLR
{
    // What the History panel calls an archetype edit.
    internal static class ArchetypeUndo
    {
        public static string Describe(string name, ArchetypeAsset before, ArchetypeAsset after)
        {
            Dictionary<string, ArchetypeNodeAsset> was = before.Objects.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ArchetypeNodeAsset> now = after.Objects.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
            List<ArchetypeNodeAsset> added = now.Values.Where(o => !was.ContainsKey(o.Id)).ToList();
            List<ArchetypeNodeAsset> removed = was.Values.Where(o => !now.ContainsKey(o.Id)).ToList();
            if (added.Count > 0)
                return added.Count == 1 ? $"Add {added[0].Name} to {name}" : $"Add {added.Count} Objects to {name}";
            if (removed.Count > 0)
                return $"Remove {removed.OrderBy(o => was.ContainsKey(o.Parent) && !now.ContainsKey(o.Parent)).First().Name} from {name}";
            List<ArchetypeNodeAsset> changed = now.Values.Where(o => !Same(o, was[o.Id])).ToList();
            return changed.Count == 1 ? $"Edit {changed[0].Name} of {name}" : $"Edit {name}";
        }

        private static bool Same(ArchetypeNodeAsset a, ArchetypeNodeAsset b)
        {
            ArchetypeAsset left = new(), right = new();
            left.Objects.Add(a);
            right.Objects.Add(b);
            return left.SameAs(right);
        }
    }
}
