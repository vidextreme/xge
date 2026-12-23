// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;

namespace xg.editor
{
    // One key press with the modifiers held: "Ctrl+Shift+F".
    public readonly record struct KeyChord(Key Key, KeyModifiers Modifiers)
    {
        public bool IsEmpty => Key == Key.None;

        public override string ToString()
        {
            if (IsEmpty)
                return string.Empty;
            string text = string.Empty;
            if ((Modifiers & KeyModifiers.Ctrl) != 0)
                text += "Ctrl+";
            if ((Modifiers & KeyModifiers.Shift) != 0)
                text += "Shift+";
            if ((Modifiers & KeyModifiers.Alt) != 0)
                text += "Alt+";
            return text + KeyNames.Name(Key);
        }

        public static bool TryParse(string text, out KeyChord chord)
        {
            chord = default;
            string trimmed = text.Trim();
            if (trimmed.Length == 0)
                return false;
            KeyModifiers modifiers = KeyModifiers.None;
            string keyText = trimmed;
            int plus = trimmed.LastIndexOf('+', trimmed.Length - 2 < 0 ? 0 : trimmed.Length - 2);
            if (plus > 0)
            {
                keyText = trimmed[(plus + 1)..];
                foreach (string part in trimmed[..plus].Split('+'))
                {
                    switch (part.Trim().ToLowerInvariant())
                    {
                        case "ctrl":
                        case "control":
                            modifiers |= KeyModifiers.Ctrl;
                            break;
                        case "shift":
                            modifiers |= KeyModifiers.Shift;
                            break;
                        case "alt":
                            modifiers |= KeyModifiers.Alt;
                            break;
                        default:
                            return false;
                    }
                }
            }
            if (!KeyNames.TryParse(keyText.Trim(), out Key key))
                return false;
            chord = new KeyChord(key, modifiers);
            return true;
        }
    }

    // One chord, or two pressed one after the other ("Ctrl+K, Ctrl+S").
    public readonly record struct Shortcut(KeyChord First, KeyChord Second)
    {
        public Shortcut(KeyChord first) : this(first, default) { }

        public bool IsChord => !Second.IsEmpty;

        public override string ToString() => IsChord ? $"{First}, {Second}" : First.ToString();

        public static Shortcut? Parse(string? text) => TryParse(text, out Shortcut shortcut) ? shortcut : null;

        // "Ctrl+G", "Ctrl+K, Ctrl+S", "Ctrl+,": chords are separated by a comma that doesn't follow a '+'.
        public static bool TryParse(string? text, out Shortcut shortcut)
        {
            shortcut = default;
            if (string.IsNullOrWhiteSpace(text))
                return false;
            string trimmed = text.Trim();
            if (trimmed == ",")
            {
                shortcut = new Shortcut(new KeyChord(Key.Comma, KeyModifiers.None));
                return true;
            }
            List<string> parts = new();
            int start = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] != ',' || i == start || trimmed[i - 1] == '+')
                    continue;
                if (trimmed[start..i].Trim().Length == 0)
                    continue;
                parts.Add(trimmed[start..i]);
                start = i + 1;
            }
            parts.Add(trimmed[start..]);
            if (parts.Count > 2 || !KeyChord.TryParse(parts[0], out KeyChord first))
                return false;
            KeyChord second = default;
            if (parts.Count == 2 && !KeyChord.TryParse(parts[1], out second))
                return false;
            shortcut = new Shortcut(first, second);
            return true;
        }
    }

    // Display names of keys; parsing also takes the enum names and a few aliases.
    public static class KeyNames
    {
        public static string Name(Key key) => key switch
        {
            Key.Escape => "Esc",
            Key.Delete => "Del",
            Key.PageUp => "PgUp",
            Key.PageDown => "PgDn",
            Key.Minus => "-",
            Key.Equals => "=",
            Key.LeftBracket => "[",
            Key.RightBracket => "]",
            Key.Semicolon => ";",
            Key.Apostrophe => "'",
            Key.Comma => ",",
            Key.Period => ".",
            Key.Slash => "/",
            Key.Backslash => "\\",
            Key.Grave => "`",
            >= Key.Num0 and <= Key.Num9 => ((int)(key - Key.Num0)).ToString(),
            _ => key.ToString(),
        };

        public static bool TryParse(string text, out Key key)
        {
            key = Key.None;
            if (text.Length == 0)
                return false;
            if (text.Length == 1 && char.IsDigit(text[0]))
            {
                key = Key.Num0 + (text[0] - '0');
                return true;
            }
            foreach (Key candidate in Enum.GetValues<Key>())
            {
                if (candidate == Key.None)
                    continue;
                if (string.Equals(Name(candidate), text, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase))
                {
                    key = candidate;
                    return true;
                }
            }
            switch (text.ToLowerInvariant())
            {
                case "escape": key = Key.Escape; return true;
                case "delete": key = Key.Delete; return true;
                case "return": key = Key.Enter; return true;
                case "ins": key = Key.Insert; return true;
                case "pageup": key = Key.PageUp; return true;
                case "pagedown": key = Key.PageDown; return true;
                case "plus": key = Key.Equals; return true;
            }
            return false;
        }

        // Keys a shortcut can use, in the order the dispatcher checks them.
        public static IReadOnlyList<Key> All { get; } = Enum.GetValues<Key>().Where(k => k != Key.None).ToArray();
    }

    // A command's binding as the rules see it: Context is "Global", a panel tool name or several ("Hierarchy, Scene").
    public readonly record struct ShortcutBinding(string Id, string Label, string Context, Shortcut? Shortcut);

    public readonly record struct ShortcutConflict(ShortcutBinding A, ShortcutBinding B, string Message);

    // Conflicts and lookup over bindings, without any UI.
    public static class ShortcutRules
    {
        public const string GlobalContext = "Global";

        public static bool Overlap(string a, string b) =>
            a == GlobalContext || b == GlobalContext || Split(a).Any(context => Contains(b, context));

        // The panel names of a binding's context.
        public static string[] Split(string contexts) => contexts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        public static bool Contains(string contexts, string context) => Split(contexts).Contains(context, StringComparer.Ordinal);

        // Pairs that clash: the same shortcut, or a single chord that starts the other's chord, in overlapping contexts.
        public static List<ShortcutConflict> Conflicts(IReadOnlyList<ShortcutBinding> bindings)
        {
            List<ShortcutConflict> found = new();
            for (int i = 0; i < bindings.Count; i++)
            {
                if (bindings[i].Shortcut is not Shortcut a)
                    continue;
                for (int j = i + 1; j < bindings.Count; j++)
                {
                    if (bindings[j].Shortcut is not Shortcut b || !Overlap(bindings[i].Context, bindings[j].Context))
                        continue;
                    if (a == b)
                        found.Add(new ShortcutConflict(bindings[i], bindings[j], $"{bindings[i].Label} and {bindings[j].Label} both use {a}"));
                    else if (!a.IsChord && b.IsChord && b.First == a.First)
                        found.Add(new ShortcutConflict(bindings[i], bindings[j], $"{a} of {bindings[i].Label} starts {b} of {bindings[j].Label}"));
                    else if (a.IsChord && !b.IsChord && a.First == b.First)
                        found.Add(new ShortcutConflict(bindings[i], bindings[j], $"{b} of {bindings[j].Label} starts {a} of {bindings[i].Label}"));
                }
            }
            return found;
        }

        // The binding the shortcut runs: the focused context's first, then a Global one.
        public static ShortcutBinding? Lookup(IReadOnlyList<ShortcutBinding> bindings, Shortcut shortcut, string? context)
        {
            ShortcutBinding? global = null;
            foreach (ShortcutBinding binding in bindings)
            {
                if (binding.Shortcut != shortcut)
                    continue;
                if (context is not null && Contains(binding.Context, context))
                    return binding;
                if (binding.Context == GlobalContext && global is null)
                    global = binding;
            }
            return global;
        }

        // Whether chord starts a two-chord shortcut usable in the context.
        public static bool StartsChord(IReadOnlyList<ShortcutBinding> bindings, KeyChord chord, string? context)
        {
            foreach (ShortcutBinding binding in bindings)
                if (binding.Shortcut is Shortcut s && s.IsChord && s.First == chord
                    && (binding.Context == GlobalContext || (context is not null && Contains(binding.Context, context))))
                    return true;
            return false;
        }

        // The effective shortcut: an override ("" = unbound) wins over the default.
        public static Shortcut? Effective(Shortcut? fallback, IReadOnlyDictionary<string, string> overrides, string id) =>
            overrides.TryGetValue(id, out string? text) ? Shortcut.Parse(text) : fallback;
    }
}
