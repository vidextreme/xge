// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // Wrapped text with bold, inline code, code blocks (with a copy button), lists, headings and links (RichTextParser).
    // One instance per text: it keeps the parsed text and its layout, and draws only what is in view. Links are only
    // reported; nothing is opened.
    public sealed class RichText
    {
        private static readonly Color32 _linkColor = new(111, 179, 232, 255);
        private static readonly Color32 _codeBack = new(255, 255, 255, 16);
        private static readonly Color32 _codeText = new(222, 196, 150, 255);

        private string _text = string.Empty;
        private List<RichTextBlock>? _blocks;
        private RichTextLayout? _layout;
        private float _layoutWidth;
        private Vector2 _layoutFont;

        // Colours of the plain and the bold text; the style's text colour when null.
        public Color32? TextColor { get; init; }
        public Color32? BoldColor { get; init; }

        public RichText(string text = "") => Text = text;

        public string Text
        {
            get => _text;
            set
            {
                if (_text == value)
                    return;
                _text = value;
                _blocks = null;
                _layout = null;
            }
        }

        // The height the text takes at width, with the current font.
        public float Measure(float width) => MathF.Max(LayoutFor(MathF.Max(width, 1.0f)).Height, 1.0f);

        // Draws the text at width (0 = what's available). link is the target of the link clicked this frame, else null.
        public Result OnGUI(string id, out string? link, float width = 0.0f)
        {
            link = null;
            RichTextLayout layout = LayoutFor(width > 0.0f ? width : MathF.Max(Gui.AvailableSize.x, 1.0f));
            float line = LineHeight();
            float height = MathF.Max(layout.Height, 1.0f);
            using CanvasScope canvas = Gui.Canvas(id, new Vector2(_layoutWidth, height));
            Result result = canvas.Interaction;
            if (!Gui.IsVisible(Rect.FromXYWH(0.0f, 0.0f, _layoutWidth, height)))
                return result;
            Painter draw = canvas.Draw;
            foreach (RichTextCode code in layout.Codes)
                draw.RectFilled(Rect.FromXYWH(0.0f, code.Y, _layoutWidth, code.Height), Style.Color(StyleColor.SegmentBg), 3.0f);
            int hovered = -1;
            for (int i = 0; i < layout.Runs.Count; i++)
            {
                RichTextRun run = layout.Runs[i];
                Rect rect = Rect.FromXYWH(run.X, run.Y, MathF.Max(run.Width, 1.0f), line);
                if (run.Link < 0 || !Gui.IsVisible(rect))
                    continue;
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##link", rect);
                if (hit.Hovered())
                    hovered = run.Link;
                if (hit.Clicked())
                    link = layout.Links[run.Link];
            }
            foreach (RichTextRun run in layout.Runs)
                if (Gui.IsVisible(Rect.FromXYWH(run.X, run.Y, MathF.Max(run.Width, 1.0f), line)))
                    DrawRun(draw, run, line, run.Link >= 0 && run.Link == hovered);
            DrawCopy(draw, layout, Gui.MousePosition);
            return result;
        }

        private void DrawRun(Painter draw, RichTextRun run, float line, bool hovered)
        {
            bool inline = run.Style == RichTextStyle.Code && run.Code < 0;
            Color32 color = run.Link >= 0 ? _linkColor : inline ? _codeText : (run.Style == RichTextStyle.Bold ? BoldColor ?? TextColor : TextColor) ?? Style.Color(StyleColor.Text);
            if (inline)
                draw.RectFilled(Rect.FromXYWH(run.X - 1.0f, run.Y, run.Width + 2.0f, line - 2.0f), _codeBack, 2.0f);
            using (Gui.Font(FontOf(run.Style)))
                draw.Text(new Vector2(run.X, run.Y), color, run.Text);
            if (hovered)
                draw.Line(new Vector2(run.X, run.Y + line - 2.5f), new Vector2(run.X + run.Width, run.Y + line - 2.5f), _linkColor);
        }

        // The copy button shows while the mouse is over its code block, so it never hides the code.
        private void DrawCopy(Painter draw, RichTextLayout layout, Vector2 mouse)
        {
            const float size = 18.0f;
            for (int i = 0; i < layout.Codes.Count; i++)
            {
                RichTextCode code = layout.Codes[i];
                Rect block = Rect.FromXYWH(0.0f, code.Y, _layoutWidth, code.Height);
                if (_layoutWidth < size * 3.0f || !block.Contains(mouse) || !Gui.IsVisible(block))
                    continue;
                Vector2 at = new(_layoutWidth - size - 3.0f, code.Y + 3.0f);
                draw.RectFilled(Rect.FromXYWH(at.x, at.y, size, size), Style.Color(StyleColor.SegmentBg), 2.0f);
                using (Gui.Id(i))
                    if (Gui.IconButton("##copy", Icon.File, at, size, Style.Color(StyleColor.TextDim)))
                        Gui.SetClipboard(code.Text);
                Gui.Tooltip("Copy the code");
            }
        }

        private RichTextLayout LayoutFor(float width)
        {
            Vector2 font = Gui.MeasureText("Ag");
            if (_layout is { } ready && _layoutWidth == width && _layoutFont.x == font.x && _layoutFont.y == font.y)
                return ready;
            _blocks ??= RichTextParser.Parse(_text);
            _layoutWidth = width;
            _layoutFont = font;
            _layout = RichTextLayout.Build(_blocks, width, LineHeight(), Measure);
            return _layout;
        }

        private static float LineHeight() => MathF.Round(Gui.MeasureText("Ag").y + 4.0f);

        private static float Measure(string text, RichTextStyle style)
        {
            using (Gui.Font(FontOf(style)))
                return Gui.MeasureText(text).x;
        }

        private static FontStyle FontOf(RichTextStyle style) => style switch
        {
            RichTextStyle.Bold => FontStyle.Bold,
            RichTextStyle.Code => FontStyle.Mono,
            _ => FontStyle.Default,
        };
    }
}
