// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A component card (or its side tab) being dragged to a new place in the Inspector. The drop index is found against
    // the card heights measured when the drag started, laid out without the dragged card, so the opening slot never
    // moves the targets under the mouse. Indices are into the displayed list; To is the final index of the card.
    public sealed class ComponentDrag
    {
        private const float DefaultHeight = 48.0f;
        private const float GhostMaxHeight = 180.0f;
        private const float HeaderHeight = 22.0f;

        public required object Component { get; init; }
        public required int From { get; init; }
        public required string Title { get; init; }
        public required ComponentIcon Icon { get; init; }
        public bool FromTab { get; init; }
        public int To;
        public float Height;
        public float Width;
        public float Left;
        public float GrabY;
        public float Top;
        public float Gap;
        public bool Pinned;
        public float[] Heights = Array.Empty<float>();
        // Test hook: a fixed drop index kept for this many more frames (no mouse).
        public int HoldFrames = -1;

        public static ComponentDrag Start(IReadOnlyList<object> components, IReadOnlyList<Rect> units, int from, bool fromTab, Vector2 mouse)
        {
            Type type = TypeBridge.ToEditor(components[from].GetType());
            Rect unit = from < units.Count && units[from].Height > 0.0f ? units[from] : Rect.FromXYWH(0.0f, mouse.y - 11.0f, 200.0f, DefaultHeight);
            ComponentDrag drag = new()
            {
                Component = components[from],
                From = from,
                To = from,
                Title = SerializedProperty.Nicify(type.Name),
                Icon = ComponentIcons.Get(type),
                FromTab = fromTab,
                Height = unit.Height,
                Width = unit.Width,
                Left = unit.min.x,
                GrabY = fromTab ? HeaderHeight * 0.5f : Math.Clamp(mouse.y - unit.min.y, 0.0f, unit.Height),
                Pinned = components.Count > 0 && ComponentOrder.IsTransform(components[0]),
                Heights = new float[components.Count],
            };
            drag.Top = units.Count > 0 && units[0].Height > 0.0f ? units[0].min.y : unit.min.y;
            drag.Gap = units.Count > 1 && units[0].Height > 0.0f && units[1].Height > 0.0f ? MathF.Max(units[1].min.y - units[0].max.y, 0.0f) : 6.0f;
            for (int i = 0; i < components.Count; i++)
                drag.Heights[i] = i < units.Count && units[i].Height > 0.0f ? units[i].Height : DefaultHeight;
            return drag;
        }

        public int First => ComponentOrderModel.First(Pinned);

        // Where the slot starts in the drag-start layout (the hook draws the ghost from it).
        public float SlotTop
        {
            get
            {
                float y = Top;
                int placed = 0;
                for (int i = 0; i < Heights.Length && placed < To; i++)
                {
                    if (i == From)
                        continue;
                    y += Heights[i] + Gap;
                    placed++;
                }
                return y;
            }
        }

        // The drop index for the mouse over the card list (content draw space).
        public void TrackCards(Vector2 mouse)
        {
            float ghostCenter = mouse.y - GrabY + Height * 0.5f;
            float y = Top;
            int to = 0;
            for (int i = 0; i < Heights.Length; i++)
            {
                if (i == From)
                    continue;
                if (ghostCenter > y + Heights[i] * 0.5f)
                    to++;
                y += Heights[i] + Gap;
            }
            To = Math.Clamp(to, First, Math.Max(Heights.Length - 1, First));
        }

        // The drop index for a side-tab insertion slot (tab 0 is All, so tab slot s sits before component s - 1).
        public void TrackTabs(int tabSlot)
        {
            int before = tabSlot - 1;
            int to = before > From ? before - 1 : before;
            To = Math.Clamp(to, First, Math.Max(Heights.Length - 1, First));
        }

        // The side-tab slot of the drop index, or -1 while it is still the card's own place.
        public int TabSlot => To == From ? -1 : (To < From ? To : To + 1) + 1;

        public static void DrawSlot(float height)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##drop_slot", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Color32 accent = Style.Color(StyleColor.Accent);
            Rect rect = new(new Vector2(0.5f, 0.5f), new Vector2(canvas.Size.x - 0.5f, canvas.Size.y - 0.5f));
            draw.RectFilled(rect, new Color32(accent.r, accent.g, accent.b, 26), 4.0f);
            DrawDashed(draw, rect, new Color32(accent.r, accent.g, accent.b, 200));
        }

        private static void DrawDashed(Painter draw, Rect rect, Color32 color)
        {
            const float dash = 6.0f;
            const float space = 4.0f;
            for (float x = rect.min.x + 4.0f; x < rect.max.x - 4.0f; x += dash + space)
            {
                float end = MathF.Min(x + dash, rect.max.x - 4.0f);
                draw.Line(new Vector2(x, rect.min.y), new Vector2(end, rect.min.y), color);
                draw.Line(new Vector2(x, rect.max.y), new Vector2(end, rect.max.y), color);
            }
            for (float y = rect.min.y + 4.0f; y < rect.max.y - 4.0f; y += dash + space)
            {
                float end = MathF.Min(y + dash, rect.max.y - 4.0f);
                draw.Line(new Vector2(rect.min.x, y), new Vector2(rect.min.x, end), color);
                draw.Line(new Vector2(rect.max.x, y), new Vector2(rect.max.x, end), color);
            }
        }

        // The lifted card under the mouse: the card's header over a translucent body of its height.
        public void DrawGhost(Vector2 mouse)
        {
            float height = Math.Clamp(Height, HeaderHeight, GhostMaxHeight);
            float width = MathF.Max(Width, 120.0f);
            Vector2 position = new(Left + 6.0f, mouse.y - GrabY);
            using var overlay = Gui.Overlay("inspector_component_drag", position, new Vector2(width, height));
            if (!overlay.IsOpen)
                return;
            using var canvas = Gui.Canvas("##ghost", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Color32 accent = Style.Color(StyleColor.Accent);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), new Color32(43, 43, 43, 235), 4.0f);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), new Color32(59, 59, 59, 255), 4.0f);
            float cy = HeaderHeight * 0.5f;
            Color32 dot = Style.Color(StyleColor.Text);
            for (int row = -1; row <= 1; row++)
                for (int col = 0; col < 2; col++)
                    draw.RectFilled(Rect.FromXYWH(5.0f + col * 3.0f, cy + row * 3.0f - 0.5f, 1.5f, 1.5f), dot);
            Icon.Draw(draw, new Vector2(20.0f, cy), 14.0f);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(33.0f, MathF.Round(cy - Gui.MeasureText(Title).y * 0.5f)), Style.Color(StyleColor.Text), Title);
            draw.Rect(Rect.FromXYWH(0.5f, 0.5f, width - 1.0f, height - 1.0f), accent, 4.0f);
        }
    }
}
