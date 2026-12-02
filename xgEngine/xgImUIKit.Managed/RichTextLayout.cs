// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;

namespace xg.imui
{
    public enum RichTextStyle
    {
        Normal,
        Bold,
        Code,
    }

    public enum RichTextBlockKind
    {
        Paragraph,
        Heading,
        Item,
        Code,
    }

    // A stretch of text in one style; Link is what a link points to.
    public readonly record struct RichTextSpan(string Text, RichTextStyle Style, string? Link);

    // Marker is an item's bullet or number, Depth its nesting. A code block has one span with its lines.
    public sealed record RichTextBlock(RichTextBlockKind Kind, IReadOnlyList<RichTextSpan> Spans, string Marker = "", int Depth = 0, bool SpaceBefore = false);

    // A small subset of Markdown: **bold**, `code`, [label](target), # headings, - and 1. items and ``` code blocks. Every
    // line break is kept. Anything unfinished or unknown stays as it was typed, except an unclosed code block, which runs
    // to the end (the text may still be arriving).
    public static class RichTextParser
    {
        private const int MaxDepth = 4;

        public static List<RichTextBlock> Parse(string text)
        {
            List<RichTextBlock> blocks = new();
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool space = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart(' ', '\t');
                if (trimmed.StartsWith("```", StringComparison.Ordinal) && trimmed.IndexOf('`', 3) < 0)
                {
                    int indent = line.Length - trimmed.Length;
                    List<string> code = new();
                    for (i++; i < lines.Length && lines[i].Trim() != "```"; i++)
                        code.Add(Unindent(lines[i], indent));
                    blocks.Add(new RichTextBlock(RichTextBlockKind.Code, [new RichTextSpan(string.Join('\n', code).TrimEnd('\n'), RichTextStyle.Code, null)],
                        SpaceBefore: blocks.Count > 0));
                    space = true;
                    continue;
                }
                if (trimmed.Length == 0)
                {
                    space = blocks.Count > 0;
                    continue;
                }
                blocks.Add(Line(line, trimmed, space));
                space = false;
            }
            return blocks;
        }

        private static string Unindent(string line, int indent)
        {
            int skip = 0;
            while (skip < indent && skip < line.Length && (line[skip] is ' ' or '\t'))
                skip++;
            return line[skip..].Replace("\t", "    ");
        }

        private static RichTextBlock Line(string line, string trimmed, bool space)
        {
            int hashes = trimmed.TakeWhile(c => c == '#').Count();
            if (hashes is >= 1 and <= 6 && trimmed.Length > hashes + 1 && trimmed[hashes] == ' ')
                return new RichTextBlock(RichTextBlockKind.Heading, Inline(trimmed[(hashes + 1)..].Trim(), true), SpaceBefore: space);
            int depth = Math.Min(line[..^trimmed.Length].Sum(c => c == '\t' ? 4 : 1) / 2, MaxDepth);
            if (trimmed.Length > 2 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
                return new RichTextBlock(RichTextBlockKind.Item, Inline(trimmed[2..].Trim(), false), "•", depth, space);
            int digits = trimmed.TakeWhile(char.IsAsciiDigit).Count();
            if (digits is >= 1 and <= 3 && trimmed.Length > digits + 2 && trimmed[digits] == '.' && trimmed[digits + 1] == ' ')
                return new RichTextBlock(RichTextBlockKind.Item, Inline(trimmed[(digits + 2)..].Trim(), false), trimmed[..(digits + 1)], depth, space);
            return new RichTextBlock(RichTextBlockKind.Paragraph, Inline(line.TrimEnd().Replace("\t", "    "), false), SpaceBefore: space);
        }

        private static List<RichTextSpan> Inline(string text, bool allBold)
        {
            List<RichTextSpan> spans = new();
            StringBuilder pending = new();
            bool bold = false;
            void Flush()
            {
                if (pending.Length > 0)
                    spans.Add(new RichTextSpan(pending.ToString(), bold || allBold ? RichTextStyle.Bold : RichTextStyle.Normal, null));
                pending.Clear();
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && (text[i + 1] is '*' or '`' or '[' or ']' or '\\'))
                {
                    pending.Append(text[++i]);
                    continue;
                }
                if (c == '`' && text.IndexOf('`', i + 1) is var close && close > i + 1)
                {
                    Flush();
                    spans.Add(new RichTextSpan(text[(i + 1)..close], RichTextStyle.Code, null));
                    i = close;
                    continue;
                }
                if (c == '*' && i + 1 < text.Length && text[i + 1] == '*' && (bold || text.IndexOf("**", i + 2, StringComparison.Ordinal) > i + 2))
                {
                    Flush();
                    bold = !bold;
                    i++;
                    continue;
                }
                if (c == '[' && TryLink(text, i, out string label, out string target, out int end))
                {
                    Flush();
                    spans.Add(new RichTextSpan(label, bold || allBold ? RichTextStyle.Bold : RichTextStyle.Normal, target));
                    i = end;
                    continue;
                }
                pending.Append(c);
            }
            Flush();
            return spans;
        }

        private static bool TryLink(string text, int start, out string label, out string target, out int end)
        {
            label = target = string.Empty;
            end = start;
            int middle = text.IndexOf("](", start, StringComparison.Ordinal);
            if (middle <= start + 1 || text.IndexOf('[', start + 1) is var inner && inner >= 0 && inner < middle)
                return false;
            end = text.IndexOf(')', middle + 2);
            if (end <= middle + 2)
                return false;
            label = text[(start + 1)..middle];
            target = text[(middle + 2)..end].Trim();
            return target.Length > 0;
        }
    }

    // Text placed at a point; Link and Block index into the layout (-1 = none).
    public readonly record struct RichTextRun(float X, float Y, float Width, string Text, RichTextStyle Style, int Link, int Code);

    public readonly record struct RichTextCode(float Y, float Height, string Text);

    // Wraps parsed text to a width. It measures through a callback, so it needs no UI.
    public sealed class RichTextLayout
    {
        public const float BlockSpacing = 6.0f;
        public const float ItemIndent = 16.0f;
        public const float CodePadding = 6.0f;

        private readonly List<RichTextRun> _runs = new();
        private readonly List<string> _links = new();
        private readonly List<RichTextCode> _codes = new();
        private readonly Func<string, RichTextStyle, float> _measure;
        private readonly float _line;
        private readonly float _width;

        private RichTextLayout(float width, float lineHeight, Func<string, RichTextStyle, float> measure)
        {
            _width = MathF.Max(width, 1.0f);
            _line = lineHeight;
            _measure = measure;
        }

        public IReadOnlyList<RichTextRun> Runs => _runs;
        public IReadOnlyList<string> Links => _links;
        public IReadOnlyList<RichTextCode> Codes => _codes;
        public float Height { get; private set; }

        public static RichTextLayout Build(IReadOnlyList<RichTextBlock> blocks, float width, float lineHeight, Func<string, RichTextStyle, float> measure)
        {
            RichTextLayout layout = new(width, lineHeight, measure);
            float y = 0.0f;
            foreach (RichTextBlock block in blocks)
            {
                if (block.SpaceBefore && y > 0.0f)
                    y += BlockSpacing;
                y = block.Kind == RichTextBlockKind.Code ? layout.Code(block, y) : layout.Text(block, y);
            }
            layout.Height = y;
            return layout;
        }

        private float Code(RichTextBlock block, float y)
        {
            string text = block.Spans[0].Text;
            float top = y;
            int index = _codes.Count;
            y += CodePadding;
            float room = MathF.Max(_width - CodePadding * 2.0f, 1.0f);
            foreach (string line in text.Split('\n'))
            {
                string rest = line;
                do
                {
                    int fits = Fitting(rest, RichTextStyle.Code, room);
                    Add(CodePadding, y, rest[..fits], RichTextStyle.Code, -1, index);
                    rest = rest[fits..];
                    y += _line;
                }
                while (rest.Length > 0);
            }
            y += CodePadding;
            _codes.Add(new RichTextCode(top, y - top, text));
            return y;
        }

        private float Text(RichTextBlock block, float y)
        {
            float left = 0.0f;
            if (block.Kind == RichTextBlockKind.Item)
            {
                float marker = block.Depth * ItemIndent;
                float markerWidth = _measure(block.Marker, RichTextStyle.Normal);
                left = MathF.Min(MathF.Max(marker + ItemIndent, marker + markerWidth + 6.0f), _width * 0.5f);
                Add(MathF.Min(marker, _width * 0.5f), y, block.Marker, RichTextStyle.Normal, -1, -1);
            }
            float x = left;
            foreach (RichTextSpan span in block.Spans)
            {
                int link = -1;
                if (span.Link is { } target)
                {
                    link = _links.Count;
                    _links.Add(target);
                }
                foreach (string word in Words(span.Text))
                {
                    bool blank = word[0] == ' ';
                    float width = _measure(word, span.Style);
                    if (x + width <= _width)
                    {
                        Add(x, y, word, span.Style, link, -1);
                        x += width;
                        continue;
                    }
                    if (x > left)
                    {
                        y += _line;
                        x = left;
                    }
                    if (blank)
                        continue;
                    string rest = word;
                    while (x + _measure(rest, span.Style) > _width)
                    {
                        int fits = Fitting(rest, span.Style, _width - x);
                        if (fits >= rest.Length)
                            break;
                        Add(x, y, rest[..fits], span.Style, link, -1);
                        rest = rest[fits..];
                        y += _line;
                        x = left;
                    }
                    Add(x, y, rest, span.Style, link, -1);
                    x += _measure(rest, span.Style);
                }
            }
            return y + _line;
        }

        // Neighbours on a line with the same look become one run.
        private void Add(float x, float y, string text, RichTextStyle style, int link, int code)
        {
            if (text.Length == 0)
                return;
            float width = _measure(text, style);
            if (_runs.Count > 0 && _runs[^1] is var last && last.Y == y && last.Style == style && last.Link == link && last.Code == code
                && MathF.Abs(last.X + last.Width - x) < 0.01f)
                _runs[^1] = last with { Text = last.Text + text, Width = last.Width + width };
            else
                _runs.Add(new RichTextRun(x, y, width, text, style, link, code));
        }

        // How many characters fit, at least one (a surrogate pair stays together).
        private int Fitting(string text, RichTextStyle style, float room)
        {
            if (text.Length == 0 || _measure(text, style) <= room)
                return text.Length;
            int low = 0;
            int high = text.Length - 1;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (_measure(text[..middle], style) <= room)
                    low = middle;
                else
                    high = middle - 1;
            }
            if (low > 0 && char.IsHighSurrogate(text[low - 1]))
                low--;
            return low > 0 ? low : char.IsHighSurrogate(text[0]) && text.Length > 1 ? 2 : 1;
        }

        private static IEnumerable<string> Words(string text)
        {
            int start = 0;
            for (int i = 1; i <= text.Length; i++)
            {
                if (i < text.Length && (text[i] == ' ') == (text[i - 1] == ' '))
                    continue;
                yield return text[start..i];
                start = i;
            }
        }
    }
}
