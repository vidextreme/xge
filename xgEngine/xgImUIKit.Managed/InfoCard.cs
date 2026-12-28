// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg.imui
{
    // A line at the bottom of an Info Card: a name and its text, which is a link when Link is set.
    public readonly record struct InfoCardFact(string Name, string Text, string? Link = null);

    // Hover info that explains one thing: a title, the full name of an acronym (its **letters** in blue), text (RichText's
    // Markdown), a picture with a zoom that follows the mouse, and facts. Only the title is needed. Make one instance per
    // thing and keep it. Show it with Gui.InfoCard after an item, or per option with Gui.Combo's cards.
    public sealed unsafe class InfoCard
    {
        private const float TextWidth = 320.0f;
        private const float PictureWidth = 440.0f;
        private const float Padding = 10.0f;
        private const float Gap = 6.0f;
        private const float FactColumn = 78.0f;

        private static readonly Color32 _letterColor = new(134, 168, 221, 255);
        private static bool _reported;

        private readonly RichText _title;
        private RichText? _subtitle;
        private RichText? _body;
        private RichText[] _facts = [];
        private IReadOnlyList<InfoCardFact> _factList = [];

        public InfoCard(string title)
        {
            Title = title;
            _title = new RichText($"**{title}**") { BoldColor = Style.Color(StyleColor.TextSelected) };
        }

        // Opens a clicked link; the editor sets it.
        public static Action<string>? LinkOpener { get; set; }

        public string Title { get; }

        public string Subtitle
        {
            init => _subtitle = new RichText(value) { TextColor = Style.Color(StyleColor.TextDim), BoldColor = _letterColor };
        }

        public string Body
        {
            init => _body = new RichText(value);
        }

        public IReadOnlyList<InfoCardFact> Facts
        {
            get => _factList;
            init
            {
                _factList = value;
                _facts = value.Select(fact => new RichText(fact.Link is { } link ? $"[{fact.Text}]({link})" : fact.Text)).ToArray();
            }
        }

        // Asked for every frame the card shows; null leaves the picture out.
        public Func<Texture?>? Picture { get; init; }

        public string PictureCaption { get; init; } = string.Empty;

        // How much the box beside the picture enlarges it; 0 = no zoom.
        public float Zoom { get; init; }

        // The middle of what the zoom shows until the mouse is on the picture, 0..1 from the top left.
        public Vector2 ZoomStart { get; init; } = new(0.5f, 0.5f);

        internal Vector2 Measure()
        {
            float width = Picture?.Invoke() is null ? TextWidth : PictureWidth;
            float inner = width - Padding * 2.0f;
            float y = Padding + _title.Measure(inner);
            if (_subtitle is not null)
                y += _subtitle.Measure(inner);
            if (_body is not null)
                y += Gap + _body.Measure(inner);
            if (Picture?.Invoke() is { } picture)
                y += Gap + PictureSize(picture, inner).y + LineHeight();
            if (_facts.Length > 0)
                y += Gap * 2.0f + 1.0f;
            foreach (RichText fact in _facts)
                y += fact.Measure(inner - FactColumn);
            return new Vector2(width, MathF.Ceiling(y + Padding));
        }

        internal void Draw(Vector2 position, Vector2 size)
        {
            using OverlayScope overlay = Gui.Overlay("##info_card", position, size);
            if (!overlay.IsOpen)
                return;
            using CanvasScope canvas = Gui.Canvas("##info_card_body", size);
            Painter draw = canvas.Draw;
            float inner = size.x - Padding * 2.0f;
            float y = Padding;
            y += Block(_title, "##title", y, inner);
            if (_subtitle is not null)
                y += Block(_subtitle, "##subtitle", y, inner);
            if (_body is not null)
                y += Gap + Block(_body, "##body", y + Gap, inner);
            if (Picture?.Invoke() is { } picture)
                y += Gap + DrawPicture(draw, picture, y + Gap, inner);
            if (_facts.Length == 0)
                return;
            y += Gap;
            draw.Line(new Vector2(Padding, y + 0.5f), new Vector2(Padding + inner, y + 0.5f), Style.Color(StyleColor.SegmentBg));
            y += Gap + 1.0f;
            for (int i = 0; i < _facts.Length; i++)
            {
                draw.Text(new Vector2(Padding, y), Style.Color(StyleColor.TextDim), _factList[i].Name);
                using (Gui.Id(i))
                    y += Block(_facts[i], "##fact", y, inner - FactColumn, FactColumn);
            }
        }

        [UnmanagedCallersOnly]
        internal static void ComboTrampoline(nint ctx, nint user, int item, Rect* list)
        {
            nint previous = Gui.Enter(ctx);
            try
            {
                if (GCHandle.FromIntPtr(user).Target is Func<int, InfoCard?> cards && cards(item) is { } card)
                {
                    Vector2 size = card.Measure();
                    card.Draw(Gui.PlaceBeside(*list, size), size);
                }
            }
            catch (Exception e)
            {
                if (!_reported)
                    Debug.LogException(e);
                _reported = true;
            }
            finally
            {
                Gui.Leave(previous);
            }
        }

        private static float Block(RichText text, string id, float y, float width, float indent = 0.0f)
        {
            float height = text.Measure(width);
            using (Gui.Region(id, Rect.FromXYWH(Padding + indent, y, width, height), out _))
                text.OnGUI(id, out string? link, width);
            return height;
        }

        private float DrawPicture(Painter draw, Texture picture, float y, float inner)
        {
            Vector2 size = PictureSize(picture, inner);
            Rect whole = Rect.FromXYWH(Padding, y, size.x, size.y);
            draw.Image(picture, whole);
            draw.Rect(whole, Style.Color(StyleColor.Outline));
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Text(new Vector2(Padding, y + size.y + 2.0f), dim, PictureCaption);
            if (Zoom > 1.0f)
            {
                Vector2 mouse = Gui.MousePosition;
                bool over = whole.Contains(mouse);
                if (over)
                    Gui.SetMouseCursor(MouseCursor.Hand);
                float half = 0.5f / Zoom;
                Vector2 at = over ? new Vector2((mouse.x - whole.min.x) / size.x, (mouse.y - whole.min.y) / size.y) : ZoomStart;
                at = new Vector2(Math.Clamp(at.x, half, 1.0f - half), Math.Clamp(at.y, half, 1.0f - half));
                draw.Rect(Rect.FromXYWH(whole.min.x + (at.x - half) * size.x, whole.min.y + (at.y - half) * size.y, size.x / Zoom, size.y / Zoom), Style.Color(StyleColor.Accent));
                Rect zoom = Rect.FromXYWH(Padding + size.x + Gap, y, size.x, size.y);
                draw.Image(picture, zoom, new Vector2(at.x - half, at.y - half), new Vector2(at.x + half, at.y + half), new Color32(255, 255, 255, 255));
                draw.Rect(zoom, Style.Color(StyleColor.Outline));
                draw.Text(new Vector2(zoom.min.x, y + size.y + 2.0f), dim, "Zoom: point at the picture");
            }
            return size.y + LineHeight();
        }

        private Vector2 PictureSize(Texture picture, float inner)
        {
            float width = Zoom > 1.0f ? MathF.Floor((inner - Gap) * 0.5f) : inner;
            return new Vector2(width, MathF.Round(width * picture.Height / picture.Width));
        }

        private static float LineHeight() => MathF.Round(Gui.MeasureText("Ag").y + 4.0f);
    }
}
