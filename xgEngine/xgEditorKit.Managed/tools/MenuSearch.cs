// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // Search and selection of a context menu's rows, without any UI.
    public static class MenuSearch
    {
        // Menus with more rows than this show the search field.
        public const int MaxWithoutSearch = 3;

        // What the search looks at: the label, the list the row belongs to and extra words ("delete" for Remove).
        public readonly record struct Row(string Label, bool Enabled = true, string? List = null, string? Keywords = null);

        public static bool HasSearch(int rows) => rows > MaxWithoutSearch;

        public static string[] Words(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        // How well row matches, 0 = best, or -1 when a word isn't found: the start of the label, the start of one of its
        // words, of its list's name, anywhere inside the label ("move" in Remove), its initials ("cc" = Create Camera), then
        // the keywords.
        public static int Score(Row row, string[] words)
        {
            int score = 0;
            foreach (string word in words)
            {
                int one = Score(row, word);
                if (one < 0)
                    return -1;
                score += one;
            }
            return score;
        }

        // The rows matching query, best first, disabled ones last; ties keep the menu's order. An empty query keeps every row.
        public static List<int> Filter(IReadOnlyList<Row> rows, string query)
        {
            string[] words = Words(query);
            return Enumerable.Range(0, rows.Count)
                .Select(i => (Index: i, Score: Score(rows[i], words)))
                .Where(m => m.Score >= 0)
                .OrderBy(m => words.Length > 0 && !rows[m.Index].Enabled)
                .ThenBy(m => m.Score)
                .Select(m => m.Index)
                .ToList();
        }

        // The next enabled row from selected (-1 = none) in direction (1 or -1), around the ends; -1 when none is enabled.
        public static int Step(IReadOnlyList<bool> enabled, int selected, int direction)
        {
            int count = enabled.Count;
            int index = selected >= 0 && selected < count ? selected : direction > 0 ? -1 : count;
            for (int i = 0; i < count; i++)
            {
                index = (index + direction + count) % count;
                if (enabled[index])
                    return index;
            }
            return -1;
        }

        // The part of label to mark: the first word found in it, or a length of 0.
        public static (int Start, int Length) Highlight(string label, string[] words)
        {
            foreach (string word in words)
            {
                int start = WordStart(label, word);
                if (start < 0)
                    start = label.IndexOf(word, StringComparison.OrdinalIgnoreCase);
                if (start >= 0)
                    return (start, word.Length);
            }
            return (0, 0);
        }

        private static int Score(Row row, string word)
        {
            if (row.Label.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                return 0;
            if (WordStart(row.Label, word) >= 0)
                return 1;
            if (WordStart(row.List, word) >= 0)
                return 2;
            if (row.Label.Contains(word, StringComparison.OrdinalIgnoreCase))
                return 3;
            if (word.Length > 1 && Initials(row.Label).StartsWith(word, StringComparison.OrdinalIgnoreCase))
                return 4;
            return WordStart(row.Keywords, word) >= 0 ? 5 : -1;
        }

        private static int WordStart(string? text, string word)
        {
            if (text is null)
                return -1;
            for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
                if (at == 0 || !char.IsLetterOrDigit(text[at - 1]))
                    return at;
            return -1;
        }

        private static string Initials(string text) =>
            string.Concat(text.Where((c, i) => char.IsLetterOrDigit(c) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))));
    }
}
