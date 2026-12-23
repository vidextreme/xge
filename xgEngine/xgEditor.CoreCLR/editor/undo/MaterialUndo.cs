// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Unsaved material edits (Material Editor, the material inspector tool, "Edit here" in other editors): each open
    // MaterialDriver is a scope whose state is its draft's content. The scope lives as long as the driver, so closing the
    // editor drops its entries; Apply writes the file without changing the draft, so it records nothing.
    internal sealed class MaterialUndoSource : IUndoSource
    {
        private readonly ConditionalWeakTable<MaterialDriver, string> _keys = new();
        private int _next;

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is MaterialDriver material && material.Error is null)
                    states.Add((ScopeOf(material), material.Draft.ContentJSON()));
        }

        public bool IsBusy(UndoScope scope) => false;

        public void Restore(UndoScope scope, string state)
        {
            if (Find(scope) is { } driver)
                driver.RestoreDraft(MaterialAsset.Parse(state));
        }

        public string Describe(UndoScope scope, string before, string after)
        {
            MaterialAsset was = MaterialAsset.Parse(before);
            MaterialAsset now = MaterialAsset.Parse(after);
            string name = Find(scope)?.Name ?? "Material";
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

        private UndoScope ScopeOf(MaterialDriver driver)
        {
            string key = _keys.GetValue(driver, _ => $"material#{++_next}");
            return new UndoScope(UndoScopeKind.Asset, key, $"Asset: {driver.Name}");
        }

        private MaterialDriver? Find(UndoScope scope)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is MaterialDriver material && _keys.TryGetValue(material, out string? key) && key == scope.Key)
                    return material;
            return null;
        }
    }
}
