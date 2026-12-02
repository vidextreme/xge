// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    public enum ContextKind
    {
        Actor,
        Asset,
        Scene,
        Console,
    }

    // Something the user attached to a message: a chip in the input. Key identifies it (actor id, asset path, scene path,
    // log sequence), Label is what the chip shows, and Detail is what the agent is told about it.
    public sealed record ContextItem(ContextKind Kind, string Key, string Label, string Detail);

    // How attached context and @ mentions become part of a message.
    public static class PromptContext
    {
        public const int MaxItems = 12;
        public const int MaxDetail = 1500;
        public const int MaxSuggestions = 12;

        // The text the agent gets: the user's text, then one line (or block) per attached item.
        public static string Compose(string text, IReadOnlyList<ContextItem>? items)
        {
            if (items is null || items.Count == 0)
                return text;
            StringBuilder result = new(text);
            result.Append("\n\nAttached context:");
            foreach (ContextItem item in items)
            {
                result.Append("\n- ");
                result.Append(Cut(item.Detail.Length > 0 ? item.Detail : item.Label, MaxDetail).Replace("\n", "\n  ", StringComparison.Ordinal));
            }
            return result.ToString();
        }

        // Adds an item unless one with the same kind and key is there, or the list is full. False when nothing was added.
        public static bool Add(List<ContextItem> items, ContextItem item)
        {
            if (items.Count >= MaxItems || items.Any(i => i.Kind == item.Kind && i.Key == item.Key))
                return false;
            items.Add(item);
            return true;
        }

        // An @ mention being typed at the end of the text: the @ starts the text or follows white space, and no white space
        // follows it. Query is what was typed after the @ (may be empty).
        public static bool MentionAtEnd(string text, out int start, out string query)
        {
            start = -1;
            query = string.Empty;
            int at = text.LastIndexOf('@');
            if (at < 0 || (at > 0 && !char.IsWhiteSpace(text[at - 1])))
                return false;
            for (int i = at + 1; i < text.Length; i++)
                if (char.IsWhiteSpace(text[i]))
                    return false;
            start = at;
            query = text[(at + 1)..];
            return true;
        }

        // The text with the mention at start replaced by the picked name and a space.
        public static string ReplaceMention(string text, int start, string name) =>
            start < 0 || start > text.Length ? text : string.Concat(text.AsSpan(0, start), name, " ");

        // The candidates that match the query, best first: names that start with it, then words that start with it, then
        // names that contain it; shorter names first within each. An empty query keeps the order given.
        public static List<T> Rank<T>(string query, IEnumerable<T> candidates, Func<T, string> name, int max = MaxSuggestions)
        {
            if (query.Length == 0)
                return candidates.Take(max).ToList();
            List<(T Item, int Score, int Length)> scored = new();
            foreach (T candidate in candidates)
            {
                string text = name(candidate);
                int index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                    continue;
                int score = index == 0 ? 0 : !char.IsLetterOrDigit(text[index - 1]) ? 1 : 2;
                scored.Add((candidate, score, text.Length));
            }
            return scored.OrderBy(s => s.Score).ThenBy(s => s.Length).Take(max).Select(s => s.Item).ToList();
        }

        public static JsonArray ToJSON(IReadOnlyList<ContextItem> items)
        {
            JsonArray result = new();
            foreach (ContextItem item in items)
                result.Add(new JsonObject { ["kind"] = item.Kind.ToString().ToLowerInvariant(), ["key"] = item.Key, ["label"] = item.Label });
            return result;
        }

        // Saved items keep kind, key and label; the detail was only for the agent.
        public static List<ContextItem> FromJSON(JsonNode? node)
        {
            List<ContextItem> result = new();
            if (node is not JsonArray items)
                return result;
            foreach (JsonObject item in items.OfType<JsonObject>())
                if (Enum.TryParse(JSONRPC.Text(item["kind"]), true, out ContextKind kind) && JSONRPC.Text(item["label"]) is { Length: > 0 } label)
                    result.Add(new ContextItem(kind, JSONRPC.Text(item["key"]) ?? string.Empty, label, string.Empty));
            return result;
        }

        private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
    }
}
