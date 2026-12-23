// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.imui
{
    // Dim text after a button's or menu entry's label naming what it acts on ("Pedestal, Sun +1"). Tooltip replaces the
    // button's own and is read while it shows. A Status is one text that isn't a name ("Nothing copied"): never cut.
    public sealed record NameHint(IReadOnlyList<string> Names, Func<string>? Tooltip = null, bool Status = false)
    {
        private const int MaxShown = 8;
        private const int MaxNameLength = 48;

        public string Fit(float width, Func<string, float> measure) =>
            !Status ? Fit(Names, width, measure) : measure(Names[0]) <= width ? Names[0] : string.Empty;

        // As many names as fit in width, then how many more there are. When none fits, one name is cut with "..." and
        // several are counted ("3 Items"). Empty when not even that fits.
        public static string Fit(IReadOnlyList<string> names, float width, Func<string, float> measure)
        {
            for (int shown = Math.Min(names.Count, MaxShown); shown > 0; shown--)
            {
                string text = string.Join(", ", names.Take(shown)) + More(names.Count - shown);
                if (measure(text) <= width)
                    return text;
            }
            if (names.Count == 0)
                return string.Empty;
            if (names.Count > 1)
                return $"{names.Count} Items" is var count && measure(count) <= width ? count : string.Empty;
            for (int length = Math.Min(names[0].Length - 1, MaxNameLength); length > 0; length--)
                if (Cut(names[0], length) is var text && measure(text) <= width)
                    return text;
            return string.Empty;
        }

        // "A, B and 4 more", with at most max names.
        public static string Describe(IReadOnlyList<string> names, int max = MaxShown)
        {
            string text = string.Join(", ", names.Take(max).Select(n => n.Length > MaxNameLength ? Cut(n, MaxNameLength) : n));
            return names.Count > max ? $"{text} and {names.Count - max} more" : text;
        }

        private static string More(int count) => count > 0 ? $" +{count}" : string.Empty;

        private static string Cut(string name, int length) =>
            name[..(char.IsHighSurrogate(name[length - 1]) ? length - 1 : length)] + "...";
    }
}
