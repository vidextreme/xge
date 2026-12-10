// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;

namespace xg.editor
{
    public readonly record struct TagCount(string Tag, int Count);

    public readonly record struct TagChip(string Tag, bool Or, bool ReadOnly = false)
    {
        public bool IsAttribute => Tag.StartsWith('@');
        public override string ToString() => Or ? "+" + Tag : Tag;
    }

    // A tag filter: plain chips must all match (AND); "+" chips match on their own (OR):
    // "enemy forest +boss" = (enemy and forest) or boss. "@group:value" chips are attribute tags (@type, @ext, @source
    // and import tags such as @texture:bc1) that the caller evaluates per entry.
    public sealed class TagQuery
    {
        public List<TagChip> Chips { get; } = new();

        public bool IsEmpty => Chips.Count == 0;

        public bool HasAttributes => Chips.Any(c => c.IsAttribute);

        public static string Normalize(string tag) => tag.Trim().ToLowerInvariant().Replace(' ', '_');

        public static TagQuery Parse(string text)
        {
            TagQuery query = new();
            foreach (string part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                bool or = part.StartsWith('+');
                string tag = Normalize(or ? part[1..] : part);
                if (tag.Length > 0)
                    query.Chips.Add(new TagChip(tag, or));
            }
            return query;
        }

        public override string ToString() => string.Join(' ', Chips);

        // Whether an entry with these tags matches: (all plain chips) or (any "+" chip). An empty query matches everything.
        public bool Matches(Func<string, bool> hasTag)
        {
            if (Chips.Count == 0)
                return true;
            bool anyAnd = false;
            bool allAnd = true;
            bool anyOr = false;
            foreach (TagChip chip in Chips)
            {
                bool has = hasTag(chip.Tag);
                if (chip.Or)
                    anyOr |= has;
                else
                {
                    anyAnd = true;
                    allAnd &= has;
                }
            }
            return (anyAnd && allAnd) || anyOr;
        }

        // The search reading (asset pickers): every plain chip is required, and when there are "+" chips at least one of
        // them must match too: "wet +road +terrain" = wet and (road or terrain).
        public bool MatchesAll(Func<string, bool> hasTag)
        {
            bool anyOr = false;
            bool hasOr = false;
            foreach (TagChip chip in Chips)
            {
                bool has = hasTag(chip.Tag);
                if (!chip.Or)
                {
                    if (!has)
                        return false;
                }
                else
                {
                    hasOr = true;
                    anyOr |= has;
                }
            }
            return !hasOr || anyOr;
        }

        // Paths matching a query of user tags only, from a tag index (pathsWithTag). Null when the query has attribute
        // chips, which need Matches per entry.
        public HashSet<string>? MatchingPaths(Func<string, IEnumerable<string>> pathsWithTag)
        {
            if (Chips.Count == 0 || HasAttributes)
                return null;
            HashSet<string>? all = null;
            HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
            foreach (TagChip chip in Chips)
            {
                if (chip.Or)
                    result.UnionWith(pathsWithTag(chip.Tag));
                else if (all is null)
                    all = new HashSet<string>(pathsWithTag(chip.Tag), StringComparer.OrdinalIgnoreCase);
                else
                    all.IntersectWith(pathsWithTag(chip.Tag));
            }
            if (all is not null)
                result.UnionWith(all);
            return result;
        }

        // "Match tree and @type:mesh" / "or acorncity" lines for the hover tooltip.
        public string Describe()
        {
            StringBuilder text = new();
            List<string> ands = Chips.Where(c => !c.Or).Select(c => c.Tag).ToList();
            List<string> ors = Chips.Where(c => c.Or).Select(c => c.Tag).ToList();
            if (ands.Count > 0)
                text.Append("Match ").Append(string.Join(" and ", ands));
            foreach (string tag in ors)
            {
                if (text.Length > 0)
                    text.Append('\n').Append("or ");
                else
                    text.Append("Match ");
                text.Append(tag);
            }
            return text.ToString();
        }

        // The MatchesAll reading as one line: "wet AND (road OR terrain) AND name has "pud"". Empty for no chips and no
        // text.
        public string Logic(string? text = null)
        {
            List<string> parts = Chips.Where(c => !c.Or).Select(c => c.Tag).ToList();
            List<string> ors = Chips.Where(c => c.Or).Select(c => c.Tag).ToList();
            if (ors.Count > 0)
                parts.Add(ors.Count == 1 ? ors[0] : "(" + string.Join(" OR ", ors) + ")");
            if (!string.IsNullOrWhiteSpace(text))
                parts.Add($"name has \"{text.Trim()}\"");
            return string.Join(" AND ", parts);
        }
    }
}
