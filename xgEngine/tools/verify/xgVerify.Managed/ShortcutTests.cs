// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

internal static partial class Program
{
    private static void TestShortcuts()
    {
        Check(Shortcut.Parse("Ctrl+G") is { IsChord: false } g && g.First == new KeyChord(Key.G, KeyModifiers.Ctrl), "Ctrl+G parses");
        Check(Shortcut.Parse("shift+ctrl+f")?.ToString() == "Ctrl+Shift+F", "modifiers come out in canonical order");
        Check(Shortcut.Parse("Ctrl+K, Ctrl+S")?.ToString() == "Ctrl+K, Ctrl+S", "chord round trip");
        Check(Shortcut.Parse("Ctrl+,")?.First == new KeyChord(Key.Comma, KeyModifiers.Ctrl), "Ctrl+comma is one chord");
        Check(Shortcut.Parse(",")?.First.Key == Key.Comma, "a lone comma is the comma key");
        Check(Shortcut.Parse("Escape")?.ToString() == "Esc" && Shortcut.Parse("delete")?.ToString() == "Del", "aliases");
        Check(Shortcut.Parse("F12")?.First.Key == Key.F12 && Shortcut.Parse("Alt+1")?.ToString() == "Alt+1", "function and digit keys");
        Check(Shortcut.Parse("Ctrl+") is null && Shortcut.Parse("Hyper+A") is null && Shortcut.Parse("A, B, C") is null && Shortcut.Parse("") is null,
            "invalid text is rejected");
        foreach (Key key in KeyNames.All)
        {
            Shortcut s = new(new KeyChord(key, KeyModifiers.Ctrl | KeyModifiers.Alt));
            Check(Shortcut.Parse(s.ToString()) == s, $"round trip {s}");
        }

        ShortcutBinding Bind(string id, string context, string? text) => new(id, id, context, Shortcut.Parse(text));
        List<ShortcutBinding> bindings = new()
        {
            Bind("select", "Scene", "Q"),
            Bind("move", "Scene", "W"),
            Bind("hier", "Hierarchy", "W"),
            Bind("save", "Global", "Ctrl+S"),
            Bind("saveall", "Global", "Ctrl+K, Ctrl+S"),
            Bind("none", "Global", null),
        };
        Check(ShortcutRules.Conflicts(bindings).Count == 0, "different contexts and chords don't clash");
        bindings.Add(Bind("clash", "Scene", "Ctrl+S"));
        bindings.Add(Bind("prefix", "Hierarchy", "Ctrl+K"));
        List<ShortcutConflict> conflicts = ShortcutRules.Conflicts(bindings);
        Check(conflicts.Count == 2, $"a Global shortcut clashes in a panel, a chord prefix clashes ({conflicts.Count})");
        Check(conflicts.Any(c => c.Message == "save and clash both use Ctrl+S"), "same-key message");
        Check(conflicts.Any(c => c.Message == "Ctrl+K of prefix starts Ctrl+K, Ctrl+S of saveall"), "prefix message");

        bindings.RemoveAll(b => b.Id is "clash" or "prefix");
        bindings.Add(Bind("frame", "Global", "W"));
        Check(ShortcutRules.Lookup(bindings, Shortcut.Parse("W")!.Value, "Hierarchy")?.Id == "hier", "the focused context wins");
        Check(ShortcutRules.Lookup(bindings, Shortcut.Parse("W")!.Value, "Console")?.Id == "frame", "Global elsewhere");
        Check(ShortcutRules.Lookup(bindings, Shortcut.Parse("Q")!.Value, null) is null, "a panel shortcut needs its panel");
        Check(ShortcutRules.StartsChord(bindings, new KeyChord(Key.K, KeyModifiers.Ctrl), "Scene"), "Ctrl+K starts a Global chord");
        bindings.Add(Bind("copy", "Hierarchy, Scene", "Ctrl+C"));
        Shortcut copy = Shortcut.Parse("Ctrl+C")!.Value;
        Check(ShortcutRules.Lookup(bindings, copy, "Hierarchy")?.Id == "copy" && ShortcutRules.Lookup(bindings, copy, "Scene")?.Id == "copy", "a shortcut works in each of its contexts");
        Check(ShortcutRules.Lookup(bindings, copy, "Console") is null && ShortcutRules.Lookup(bindings, copy, null) is null, "and nowhere else");
        Check(ShortcutRules.Overlap("Hierarchy, Scene", "Scene") && !ShortcutRules.Overlap("Hierarchy, Scene", "Console"), "several contexts overlap by name");

        Dictionary<string, string> overrides = new() { ["move"] = "Shift+W", ["select"] = "" };
        Check(ShortcutRules.Effective(Shortcut.Parse("W"), overrides, "move")?.ToString() == "Shift+W", "an override wins");
        Check(ShortcutRules.Effective(Shortcut.Parse("Q"), overrides, "select") is null, "an empty override unbinds");
        Check(ShortcutRules.Effective(Shortcut.Parse("E"), overrides, "rotate")?.ToString() == "E", "no override keeps the default");
    }
}
