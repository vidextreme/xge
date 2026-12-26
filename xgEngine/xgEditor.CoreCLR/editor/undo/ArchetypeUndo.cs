// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Unsaved archetype edits (Archetype Editor and the archetype inspector tool): each open ArchetypeToolDriver is a scope
    // whose state is its draft's content, as for materials. Edits made while it simulates are kept and undone the same way.
    internal sealed class ArchetypeUndoSource : IUndoSource
    {
        private readonly ConditionalWeakTable<ArchetypeToolDriver, string> _keys = new();
        private readonly ConditionalWeakTable<ArchetypeToolDriver, Written> _written = new();
        private int _next;

        private sealed record Written(int Version, string State);

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is ArchetypeToolDriver archetype && archetype.Error is null)
                    states.Add((ScopeOf(archetype), StateOf(archetype)));
        }

        public bool IsBusy(UndoScope scope) => false;

        public void Restore(UndoScope scope, string state)
        {
            if (Find(scope) is { } driver)
                driver.RestoreDraft(ArchetypeAsset.Parse(state));
        }

        public string Describe(UndoScope scope, string before, string after)
        {
            Dictionary<string, ArchetypeNodeAsset> was = ArchetypeAsset.Parse(before).Objects.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ArchetypeNodeAsset> now = ArchetypeAsset.Parse(after).Objects.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
            string name = Find(scope)?.Name ?? "Archetype";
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

        private string StateOf(ArchetypeToolDriver driver)
        {
            if (_written.TryGetValue(driver, out Written? written) && written.Version == driver.DraftVersion)
                return written.State;
            written = new Written(driver.DraftVersion, driver.Draft.ContentJSON());
            _written.AddOrUpdate(driver, written);
            return written.State;
        }

        private UndoScope ScopeOf(ArchetypeToolDriver driver)
        {
            string key = _keys.GetValue(driver, _ => $"archetype#{++_next}");
            return new UndoScope(UndoScopeKind.Asset, key, $"Asset: {driver.Name}");
        }

        private ArchetypeToolDriver? Find(UndoScope scope)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is ArchetypeToolDriver archetype && _keys.TryGetValue(archetype, out string? key) && key == scope.Key)
                    return archetype;
            return null;
        }
    }
}
