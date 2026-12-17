// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Read-only monospace text with optional C# colouring (keywords, types, members, strings, numbers, comments,
    // attributes) and mouse selection: drag selects, double-click selects a word, Ctrl+A selects all and Ctrl+C copies
    // (while no field is being edited). Draw it scrolling (code) or as one sized line (a path). Line-based colouring:
    // block comments and multi-line strings are not tracked. One instance per view (it keeps the selection).
    public sealed class CodePreview
    {
        private enum Kind { Plain, Keyword, Type, Member, String, Number, Comment, Punctuation }

        private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "class", "const", "continue", "decimal",
            "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed",
            "float", "for", "foreach", "get", "goto", "if", "implicit", "in", "init", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "partial", "private",
            "protected", "public", "readonly", "record", "ref", "return", "sbyte", "sealed", "set", "short", "sizeof", "static",
            "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe",
            "ushort", "using", "var", "virtual", "void", "volatile", "where", "while", "nameof", "not"
        };

        private static readonly Color32 _keyword = new(86, 156, 214, 255);
        private static readonly Color32 _type = new(78, 201, 176, 255);
        private static readonly Color32 _member = new(220, 220, 170, 255);
        private static readonly Color32 _string = new(206, 145, 120, 255);
        private static readonly Color32 _number = new(181, 206, 168, 255);
        private static readonly Color32 _comment = new(106, 153, 85, 255);
        private static readonly Color32 _punctuation = new(160, 160, 160, 255);

        private const float PadX = 8.0f;
        private const float PadY = 6.0f;

        private readonly bool _colorize;
        private string _text = string.Empty;
        private string[] _lines = { string.Empty };
        private int _longest;
        private List<List<(string Text, Kind Kind)>> _tokens = new();
        private (int Line, int Col) _anchor;
        private (int Line, int Col) _caret;
        private bool _dragging;
        private bool _focused;

        public CodePreview(bool colorize) => _colorize = colorize;

        public bool HasSelection => _anchor != _caret;

        // Draws a shadow along the top of the scrolling view, as if a header above casts it.
        public bool TopShadow { get; init; }

        // Draws a gutter of dim line numbers on the left of Draw's view.
        public bool LineNumbers { get; init; }

        public int LineCount => _lines.Length;

        // Raised after Ctrl+C copied the selection.
        public event Action? Copied;

        public string SelectedText
        {
            get
            {
                ((int Line, int Col) a, (int Line, int Col) b) = Ordered();
                if (a == b)
                    return string.Empty;
                if (a.Line == b.Line)
                    return _lines[a.Line][a.Col..b.Col];
                List<string> parts = new() { _lines[a.Line][a.Col..] };
                for (int i = a.Line + 1; i < b.Line; i++)
                    parts.Add(_lines[i]);
                parts.Add(_lines[b.Line][..b.Col]);
                return string.Join("\r\n", parts);
            }
        }

        private void SetText(string text)
        {
            if (text == _text)
                return;
            _text = text;
            _lines = text.Replace("\r\n", "\n").Replace("\t", "    ").Split('\n');
            _longest = _lines.Max(l => l.Length);
            _tokens = _lines.Select(l => _colorize ? Tokenize(l) : new List<(string, Kind)> { (l, Kind.Plain) }).ToList();
            _anchor = _caret = (0, 0);
        }

        // Scrolling view of size (0 = fill), with an inset background.
        public void Draw(string id, string text, Vector2 size)
        {
            SetText(text);
            using var font = Gui.Font(FontStyle.Mono);
            float lineHeight = LineHeight();
            float charWidth = Gui.MeasureText("M").x;
            using var area = Gui.ScrollArea(id, size, ScrollAreaFlags.Horizontal);
            if (!area.IsOpen)
                return;
            Vector2 scroll = Gui.Scroll;
            Vector2 available = Gui.AvailableSize;
            float gutter = LineNumbers ? (_lines.Length.ToString().Length + 2) * charWidth : 0.0f;
            float width = MathF.Max(available.x, _longest * charWidth + PadX * 2.0f + gutter);
            float height = MathF.Max(available.y, _lines.Length * lineHeight + PadY * 2.0f);
            using var canvas = Gui.Canvas("##code", new Vector2(width, height));
            canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), Style.Color(StyleColor.AreaBg));
            DrawContent(canvas.Draw, Rect.FromXYWH(0.0f, 0.0f, width, height), lineHeight, charWidth, PadX + gutter, PadY);
            if (LineNumbers)
                DrawGutter(canvas.Draw, scroll.x, gutter, height, lineHeight, charWidth);
            if (TopShadow)
                EditorStyle.ShadowBelow(canvas.Draw, scroll.x, scroll.y, available.x);
        }

        // The line numbers, pinned to the left edge while the code scrolls sideways.
        private void DrawGutter(Painter draw, float x, float gutter, float height, float lineHeight, float charWidth)
        {
            draw.RectFilled(Rect.FromXYWH(x, 0.0f, gutter, height), Style.Color(StyleColor.ToolbarBg));
            Color32 number = Style.Color(StyleColor.TextDim);
            for (int line = 0; line < _lines.Length; line++)
            {
                float y = PadY + line * lineHeight;
                if (!Gui.IsVisible(Rect.FromXYWH(x, y, gutter, lineHeight)))
                    continue;
                string label = (line + 1).ToString();
                draw.Text(new Vector2(x + gutter - charWidth - label.Length * charWidth, y), number, label);
            }
        }

        // One line sized to its text (no background), for paths and labels.
        public void DrawLine(string id, string text, float maxWidth)
        {
            SetText(text);
            using var font = Gui.Font(FontStyle.Mono);
            float lineHeight = LineHeight();
            float charWidth = Gui.MeasureText("M").x;
            float width = MathF.Min(text.Length * charWidth + 2.0f, MathF.Max(maxWidth, 20.0f));
            using var canvas = Gui.Canvas(id, new Vector2(width, lineHeight));
            canvas.Draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, width, lineHeight));
            DrawContent(canvas.Draw, Rect.FromXYWH(0.0f, 0.0f, width, lineHeight), lineHeight, charWidth, 0.0f, 0.0f);
            canvas.Draw.PopClip();
            if (width < text.Length * charWidth)
                Gui.Tooltip(text);
        }

        private static float LineHeight() => MathF.Ceiling(Gui.MeasureText("Ag").y);

        private void DrawContent(Painter draw, Rect rect, float lineHeight, float charWidth, float padX, float padY)
        {
            Result hit = Gui.HitArea("##select", rect);
            bool active = (hit & Result.Active) != 0;
            Vector2 mouse = Gui.MousePosition;
            (int Line, int Col) at = (Math.Clamp((int)MathF.Floor((mouse.y - padY) / lineHeight), 0, _lines.Length - 1), 0);
            at.Col = Math.Clamp((int)MathF.Round((mouse.x - padX) / charWidth), 0, _lines[at.Line].Length);
            if (hit.Hovered() || active)
                _focused = active || _focused;
            if ((hit & Result.DoubleClicked) != 0)
            {
                SelectWord(at);
                _dragging = false;
            }
            else if (active && !_dragging)
            {
                _dragging = true;
                _focused = true;
                _anchor = _caret = at;
            }
            else if (active)
                _caret = at;
            else
                _dragging = false;
            if (!hit.Hovered() && !active && Gui.AnyItemActive)
                _focused = false;
            if (_focused && !Gui.AnyItemActive && (Gui.KeyModifiers & KeyModifiers.Ctrl) != 0)
            {
                if (Gui.KeyPressed(Key.A, false))
                {
                    _anchor = (0, 0);
                    _caret = (_lines.Length - 1, _lines[^1].Length);
                }
                if (Gui.KeyPressed(Key.C, false) && HasSelection)
                {
                    Gui.SetClipboard(SelectedText);
                    Copied?.Invoke();
                }
            }

            ((int Line, int Col) a, (int Line, int Col) b) = Ordered();
            Color32 selection = Style.Color(StyleColor.Selection);
            for (int line = 0; line < _lines.Length; line++)
            {
                float y = padY + line * lineHeight;
                if (!Gui.IsVisible(Rect.FromXYWH(0.0f, y, rect.Width, lineHeight)))
                    continue;
                if (a != b && line >= a.Line && line <= b.Line)
                {
                    int from = line == a.Line ? a.Col : 0;
                    int to = line == b.Line ? b.Col : _lines[line].Length;
                    float extra = line < b.Line ? charWidth * 0.5f : 0.0f;
                    draw.RectFilled(Rect.FromXYWH(padX + from * charWidth, y, (to - from) * charWidth + extra, lineHeight), selection);
                }
                float x = padX;
                foreach ((string text, Kind kind) in _tokens[line])
                {
                    if (kind != Kind.Plain || text.Trim().Length > 0)
                        draw.Text(new Vector2(x, y), ColorOf(kind), text);
                    x += text.Length * charWidth;
                }
            }
        }

        private ((int Line, int Col), (int Line, int Col)) Ordered() =>
            _anchor.Line < _caret.Line || (_anchor.Line == _caret.Line && _anchor.Col <= _caret.Col) ? (_anchor, _caret) : (_caret, _anchor);

        private void SelectWord((int Line, int Col) at)
        {
            string line = _lines[at.Line];
            int start = Math.Min(at.Col, line.Length);
            int end = start;
            while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_'))
                start--;
            while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] == '_'))
                end++;
            _anchor = (at.Line, start);
            _caret = (at.Line, end);
        }

        private static Color32 ColorOf(Kind kind) => kind switch
        {
            Kind.Keyword => _keyword,
            Kind.Type => _type,
            Kind.Member => _member,
            Kind.String => _string,
            Kind.Number => _number,
            Kind.Comment => _comment,
            Kind.Punctuation => _punctuation,
            _ => Style.Color(StyleColor.Text),
        };

        private static List<(string, Kind)> Tokenize(string line)
        {
            List<(string, Kind)> tokens = new();
            int i = 0;
            bool afterTypeKeyword = false;
            bool afterBracket = false;
            while (i < line.Length)
            {
                char c = line[i];
                int start = i;
                if (c == '/' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    tokens.Add((line[i..], Kind.Comment));
                    break;
                }
                if (c == '"' || c == '\'')
                {
                    for (i++; i < line.Length && line[i] != c; i++)
                        if (line[i] == '\\')
                            i++;
                    i = Math.Min(i + 1, line.Length);
                    tokens.Add((line[start..i], Kind.String));
                    continue;
                }
                if (char.IsDigit(c))
                {
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.'))
                        i++;
                    tokens.Add((line[start..i], Kind.Number));
                    continue;
                }
                if (char.IsLetter(c) || c == '_' || c == '@')
                {
                    for (i++; i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'); i++)
                    {
                    }
                    string word = line[start..i];
                    int next = i;
                    while (next < line.Length && line[next] == ' ')
                        next++;
                    Kind kind;
                    if (_keywords.Contains(word))
                        kind = Kind.Keyword;
                    else if (afterBracket)
                        kind = Kind.Type;
                    else if (afterTypeKeyword || char.IsUpper(word[0]) && (next >= line.Length || line[next] != '('))
                        kind = Kind.Type;
                    else if (next < line.Length && line[next] == '(')
                        kind = Kind.Member;
                    else
                        kind = Kind.Plain;
                    afterTypeKeyword = word is "class" or "struct" or "interface" or "enum" or "record";
                    afterBracket = false;
                    tokens.Add((word, kind));
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    while (i < line.Length && char.IsWhiteSpace(line[i]))
                        i++;
                    tokens.Add((line[start..i], Kind.Plain));
                    continue;
                }
                i++;
                afterBracket = c == '[';
                tokens.Add((line[start..i], Kind.Punctuation));
            }
            return tokens;
        }
    }
}
