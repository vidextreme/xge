// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // Open UI Documents and UI Themes, with their tags.
    internal sealed class UIUndoSource : IUndoSource
    {
        private static readonly ConditionalWeakTable<IAssetDriver, string> _keys = new();
        private static int _next;

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (driver is UIDocumentDriver { Error: null } document)
                    states.Add((ScopeOf(document), document.State()));
                else if (driver is UIThemeDriver { Error: null } theme)
                    states.Add((ScopeOf(theme), theme.State()));
        }

        public bool IsBusy(UndoScope scope) => false;

        public void Restore(UndoScope scope, string state)
        {
            switch (Find(scope))
            {
                case UIDocumentDriver document:
                    document.RestoreState(state);
                    break;
                case UIThemeDriver theme:
                    theme.RestoreState(state);
                    break;
            }
        }

        public static UndoScope ScopeOf(IAssetDriver driver)
        {
            string key = _keys.GetValue(driver, _ => $"ui#{++_next}");
            return new UndoScope(UndoScopeKind.Asset, key, $"Asset: {Path.GetFileNameWithoutExtension(driver.Path)}");
        }

        private static IAssetDriver? Find(UndoScope scope)
        {
            foreach (IAssetDriver driver in AssetDrafts.All)
                if (_keys.TryGetValue(driver, out string? key) && key == scope.Key)
                    return driver;
            return null;
        }

        public string Describe(UndoScope scope, string before, string after)
        {
            JsonObject was = JsonNode.Parse(before)!.AsObject(), now = JsonNode.Parse(after)!.AsObject();
            if (!JsonNode.DeepEquals(was["tags"], now["tags"]))
                return "Edit Tags";
            string old = was["content"]!.GetValue<string>(), content = now["content"]!.GetValue<string>();
            string? label = Find(scope) is UIThemeDriver ? Describe(UIThemeData.Parse(old), UIThemeData.Parse(content)) : Describe(UIDocumentData.Parse(old), UIDocumentData.Parse(content));
            return label ?? $"Edit {scope.Display.Replace("Asset: ", string.Empty)}";
        }

        private static string? Describe(UIDocumentData was, UIDocumentData now)
        {
            Dictionary<string, UIElementData> old = was.Elements.ToDictionary(e => e.Id), current = now.Elements.ToDictionary(e => e.Id);
            UIElementData[] added = now.Elements.Where(e => !old.ContainsKey(e.Id)).ToArray(), removed = was.Elements.Where(e => !current.ContainsKey(e.Id)).ToArray();
            if (added.Length > 0 && removed.Length == 0)
                return $"Add {added[0].Title}";
            if (removed.Length > 0 && added.Length == 0)
                return $"Remove {removed[0].Title}";
            if (now.Slots.Count != was.Slots.Count)
                return now.Slots.Count > was.Slots.Count ? $"Add Slot {now.Slots[^1].Name}" : "Remove Slot";
            foreach ((UISlotData a, UISlotData b) in was.Slots.Zip(now.Slots))
                if (a.Name != b.Name)
                    return $"Rename {a.Name} to {b.Name}";
            foreach (UIElementData element in now.Elements)
            {
                if (!old.TryGetValue(element.Id, out UIElementData? before))
                    continue;
                if (before.Name != element.Name)
                    return $"Rename {before.Title} to {element.Title}";
                if (was.ParentOf(before)?.Id != now.ParentOf(element)?.Id)
                    return $"Move {element.Title}";
                JsonObject a = before.Write(), b = element.Write();
                a.Remove("children");
                b.Remove("children");
                if (JsonNode.DeepEquals(a, b))
                    continue;
                string[] keys = element.Values.Select(v => v.Key).Union(before.Values.Select(v => v.Key)).Where(k => !JsonNode.DeepEquals(before.Values[k], element.Values[k])).ToArray();
                return keys.Length == 1 ? $"Set {element.Title} {UICatalog.Find(keys[0])?.Label ?? keys[0]}" : $"Edit {element.Title}";
            }
            return null;
        }

        private static string? Describe(UIThemeData was, UIThemeData now)
        {
            if (was.Tokens.Count != now.Tokens.Count)
                return now.Tokens.Count > was.Tokens.Count ? $"Add Token {now.Tokens[^1].Name}" : "Remove Token";
            if (was.Styles.Count != now.Styles.Count)
                return now.Styles.Count > was.Styles.Count ? $"Add Style {now.Styles[^1].Name}" : "Remove Style";
            foreach ((UITokenData a, UITokenData b) in was.Tokens.Zip(now.Tokens))
                if (a.Name != b.Name)
                    return $"Rename {a.Name} to {b.Name}";
                else if (!JsonNode.DeepEquals(a.Value, b.Value))
                    return $"Set {b.Name}";
            JsonArray before = was.Write(false)["styles"]!.AsArray(), after = now.Write(false)["styles"]!.AsArray();
            for (int i = 0; i < after.Count; i++)
                if (!JsonNode.DeepEquals(before[i], after[i]))
                    return $"Edit {now.Styles[i].Name}";
            return null;
        }
    }
}
