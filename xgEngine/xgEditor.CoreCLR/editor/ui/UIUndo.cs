// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // What the History panel calls an edit of a UI Document or UI Theme.
    internal static class UIUndo
    {
        public static string Describe(IAssetDriver driver, string name, string before, string after)
        {
            JsonObject was = JsonNode.Parse(before)!.AsObject(), now = JsonNode.Parse(after)!.AsObject();
            if (!JsonNode.DeepEquals(was["tags"], now["tags"]))
                return "Edit Tags";
            string old = was["content"]!.GetValue<string>(), content = now["content"]!.GetValue<string>();
            string? label = driver is UIThemeDriver ? Describe(UIThemeData.Parse(old), UIThemeData.Parse(content)) : Describe(UIDocumentData.Parse(old), UIDocumentData.Parse(content));
            return label ?? $"Edit {name}";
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
