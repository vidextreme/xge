// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // One tab of a SideTabs strip. DrawIcon replaces the built-in Icon (textures, component icons). Label, Heading and Badge
    // are used by the labelled mode (DrawLabelled); the icon-only strip shows the label as the tooltip and the dot on the icon.
    public sealed class SideTab
    {
        public string Tooltip = string.Empty;
        public string? Label;
        // A dim group heading drawn above this tab in the labelled mode.
        public string? Heading;
        // Dim text at the right end of a labelled row (a count).
        public string? Badge;
        // A small dot after the label (unsaved changes, errors).
        public Color32? Dot;
        public Icon Icon = Icon.Cards;
        public Color32? Color;
        public Action<Painter, Vector2>? DrawIcon;
        public bool Enabled = true;
        public bool DividerBefore;
        // The icon strip lets this tab be dragged (SideTabsResult.DragStarted); it then selects on release, not on press.
        public bool Draggable;

        public SideTab(string tooltip, Icon icon, Color32? color = null)
        {
            Tooltip = tooltip;
            Icon = icon;
            Color = color;
        }

        // The All tab: always first, with a divider after it (set DividerBefore on the next tab).
        public static SideTab All(string tooltip) => new(tooltip, Icon.Cards);
    }

    public struct SideTabsResult
    {
        // Index of the tab right-clicked this frame, or -1.
        public int RightClicked;
        // The trailing action tab was clicked.
        public bool TrailingClicked;
        // The trailing tab's rect in screen space (anchor for its flyout).
        public Rect TrailingRect;
        // Index of the draggable tab whose drag started this frame, or -1.
        public int DragStarted;
        // The insertion index (0..tabs.Count) nearest the mouse's height, for a drop line.
        public int HoverSlot;
        // The mouse is over the strip.
        public bool Hovered;
    }

    // The vertical icon tab strip of the Inspector, the Archetype Editor and the Model Editor: tabs rounded on the side
    // away from the content (TabStrip.DrawShape), the selected one joined to the content with an accent band, tooltips,
    // optional dividers and an optional trailing action tab (Add Component) that never stays selected. Resting on a tab with a
    // dragged item (ImUI.SetItemDrag) selects it.
    public static class SideTabs
    {
        public const float StripSize = 30.0f;
        public const float TabSize = 28.0f;
        public const float TabGap = 2.0f;
        public const float IconSize = 15.0f;
        public const float RowHeight = 30.0f;
        public const float HeadingHeight = 24.0f;
        // Below this width DrawLabelled falls back to the icon-only strip.
        public const float MinLabelledWidth = 110.0f;
        private const float DragThreshold = 4.0f;
        private const float CompactTabSize = 22.0f;

        private static string? _pressId;
        private static int _pressTab = -1;
        private static Vector2 _pressPosition;
        private static bool _dragged;

        // Draws the strip in a canvas StripSize wide (height 0 = fill). The content sits on the side opposite edge.
        // dropLine >= 0 draws an accent insertion line before that tab (tabs.Count = after the last). At a side edge of a
        // panel folded by Auto Hide the tabs are drawn in its strip instead and take no room in the panel.
        public static SideTabsResult Draw(string id, float height, TabEdge edge, IReadOnlyList<SideTab> tabs, ref int selected, SideTab? trailing = null, int dropLine = -1)
        {
            float icons = LengthOf(tabs, trailing, TabSize, TabGap);
            using (StripTabsScope strip = Gui.StripTabs(icons, icons, LengthOf(tabs, trailing, CompactTabSize, 0.0f)))
            {
                if (strip.Place == StripTabsPlace.Hidden)
                    return new SideTabsResult { RightClicked = -1, DragStarted = -1, HoverSlot = -1 };
                if (strip.Place == StripTabsPlace.Strip)
                {
                    bool compact = strip.Level == StripTabsLevel.Compact;
                    int before = selected;
                    SideTabsResult folded = DrawTabs(id, strip.Draw, strip.Bounds, strip.OnRight ? TabEdge.Left : TabEdge.Right, tabs, ref selected, trailing, dropLine,
                        compact ? CompactTabSize : TabSize, compact ? 0.0f : TabGap, true, out bool clicked, out bool dragOpened);
                    if (clicked || dragOpened || folded.RightClicked >= 0 || folded.TrailingClicked)
                        strip.Clicked(clicked && selected == before);
                    return folded;
                }
            }
            using var canvas = Gui.Canvas(id, new Vector2(StripSize, height));
            return DrawTabs(id, canvas.Draw, canvas.Bounds, edge, tabs, ref selected, trailing, dropLine, TabSize, TabGap, false, out _, out _);
        }

        private static float LengthOf(IReadOnlyList<SideTab> tabs, SideTab? trailing, float tabSize, float gap)
        {
            float length = gap + 2.0f + tabs.Count * (tabSize + gap) + (trailing is null ? 0.0f : 4.0f + tabSize + gap);
            for (int i = 1; i < tabs.Count; i++)
                if (tabs[i].DividerBefore)
                    length += 5.0f;
            return length;
        }

        private static SideTabsResult DrawTabs(string id, Painter draw, Rect bounds, TabEdge edge, IReadOnlyList<SideTab> tabs, ref int selected, SideTab? trailing,
            int dropLine, float tabSize, float gap, bool folded, out bool clicked, out bool dragOpened)
        {
            clicked = false;
            dragOpened = false;
            float width = bounds.Width;
            SideTabsResult result = new() { RightClicked = -1, DragStarted = -1, HoverSlot = -1 };
            Vector2 mouse = Gui.MousePosition;
            result.Hovered = mouse.x >= 0.0f && mouse.x < width && mouse.y >= 0.0f && mouse.y < bounds.Height;
            float bestDistance = float.MaxValue;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), bounds.Size), Style.Color(StyleColor.TopBarBg));
            float iconX = edge == TabEdge.Left
                ? TabStrip.AccentWidth + (width - TabStrip.AccentWidth) * 0.5f
                : (width - TabStrip.AccentWidth) * 0.5f;

            float y = gap + 2.0f;
            for (int i = 0; i < tabs.Count; i++)
            {
                SideTab tab = tabs[i];
                if (tab.DividerBefore && i > 0)
                {
                    y += 2.0f;
                    draw.Line(new Vector2(6.0f, y), new Vector2(width - 6.0f, y), Style.Color(StyleColor.Border));
                    y += 3.0f;
                }
                Rect rect = Rect.FromXYWH(0.0f, y, width, tabSize);
                float edgeDistance = MathF.Abs(mouse.y - (y - gap * 0.5f));
                if (edgeDistance < bestDistance)
                {
                    bestDistance = edgeDistance;
                    result.HoverSlot = i;
                }
                if (dropLine == i)
                    DrawDropLine(draw, width, y - gap * 0.5f - 1.0f);
                Result hit;
                DragHover drag;
                using (Gui.Id(i))
                {
                    hit = Gui.HitArea("##tab", rect);
                    Gui.Tooltip(tab.Tooltip);
                    drag = tab.Enabled && (folded || i != selected) ? Gui.DragOverTab("##tab_drag", rect) : DragHover.None;
                }
                if (drag == DragHover.Opens)
                {
                    selected = i;
                    dragOpened = true;
                }
                if (tab.Enabled && tab.Draggable)
                {
                    if (hit.Clicked())
                    {
                        _pressId = id;
                        _pressTab = i;
                        _pressPosition = mouse;
                        _dragged = false;
                    }
                    else if (_pressId == id && _pressTab == i && !_dragged && MathF.Abs(mouse.x - _pressPosition.x) + MathF.Abs(mouse.y - _pressPosition.y) > DragThreshold)
                    {
                        _dragged = true;
                        result.DragStarted = i;
                    }
                    if (_pressId == id && _pressTab == i && !_dragged && hit.Hovered() && (hit & Result.Active) == 0)
                    {
                        selected = i;
                        clicked = true;
                        _pressId = null;
                        _pressTab = -1;
                    }
                }
                else if (tab.Enabled && hit.Clicked())
                {
                    selected = i;
                    clicked = true;
                }
                if ((hit & Result.RightClicked) != 0)
                    result.RightClicked = i;
                TabStrip.DrawShape(draw, rect, edge, i == selected, tab.Enabled && (hit.Hovered() || drag != DragHover.None));
                Vector2 center = new(iconX, y + tabSize * 0.5f);
                if (tab.DrawIcon is not null)
                    tab.DrawIcon(draw, center);
                else
                    draw.Icon(tab.Icon, center, IconSize, tab.Enabled ? tab.Color ?? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.TextDim));
                if (tab.Dot is Color32 dot)
                    draw.CircleFilled(new Vector2(center.x + IconSize * 0.5f, center.y - IconSize * 0.5f), 3.5f, dot);
                y += tabSize + gap;
            }
            if (_pressId == id && !Gui.MouseDown(0))
            {
                _pressId = null;
                _pressTab = -1;
            }
            if (Math.Abs(mouse.y - (y - gap * 0.5f)) < bestDistance)
                result.HoverSlot = tabs.Count;
            if (dropLine == tabs.Count)
                DrawDropLine(draw, width, y - gap * 0.5f - 1.0f);

            if (trailing is not null)
            {
                y += 4.0f;
                result.TrailingRect = Rect.FromXYWH(bounds.min.x, bounds.min.y + y, width, tabSize);
                Rect rect = Rect.FromXYWH(0.0f, y, width, tabSize);
                Result hit;
                using (Gui.Id(-1))
                    hit = Gui.HitArea("##trailing", rect);
                Gui.Tooltip(trailing.Tooltip);
                TabStrip.DrawShape(draw, rect, edge, false, trailing.Enabled && hit.Hovered());
                Vector2 center = new(iconX, y + tabSize * 0.5f);
                if (trailing.DrawIcon is not null)
                    trailing.DrawIcon(draw, center);
                else
                    draw.Icon(trailing.Icon, center, 14.0f, Style.Color(trailing.Enabled ? StyleColor.Text : StyleColor.TextDim));
                result.TrailingClicked = trailing.Enabled && hit.Clicked();
            }
            return result;
        }

        private static void DrawDropLine(Painter draw, float width, float y)
        {
            Color32 accent = Style.Color(StyleColor.Accent);
            draw.RectFilled(Rect.FromXYWH(3.0f, y, width - 6.0f, 2.0f), accent, 1.0f);
            draw.CircleFilled(new Vector2(4.0f, y + 1.0f), 2.5f, accent);
        }

        // The labelled mode: rows RowHeight tall with the icon and the name, optional group headings, a badge and a dot.
        // Falls back to the icon-only strip (label as tooltip) when width is below MinLabelledWidth. Height 0 = fill.
        public static SideTabsResult DrawLabelled(string id, Vector2 size, TabEdge edge, IReadOnlyList<SideTab> tabs, ref int selected)
        {
            if (size.x < MinLabelledWidth)
            {
                List<SideTab> icons = new(tabs.Count);
                foreach (SideTab tab in tabs)
                    icons.Add(new SideTab(tab.Label is null ? tab.Tooltip : tab.Badge is null ? tab.Label : $"{tab.Label} ({tab.Badge})", tab.Icon, tab.Color)
                    {
                        DrawIcon = tab.DrawIcon,
                        Enabled = tab.Enabled,
                        DividerBefore = tab.DividerBefore || (tab.Heading is not null && icons.Count > 0),
                    });
                return Draw(id, size.y, edge, icons, ref selected);
            }
            SideTabsResult result = new() { RightClicked = -1 };
            using var canvas = Gui.Canvas(id, size);
            Painter draw = canvas.Draw;
            float width = canvas.Size.x;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), canvas.Size), Style.Color(StyleColor.TopBarBg));
            float lineHeight = Gui.MeasureText("A").y;
            float left = edge == TabEdge.Left ? TabStrip.AccentWidth : 0.0f;
            float right = edge == TabEdge.Left ? width : width - TabStrip.AccentWidth;
            float y = TabGap + 2.0f;
            for (int i = 0; i < tabs.Count; i++)
            {
                SideTab tab = tabs[i];
                if (tab.Heading is not null)
                {
                    if (i > 0)
                        y += 4.0f;
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(left + 10.0f, MathF.Round(y + (HeadingHeight - lineHeight) * 0.5f)), Style.Color(StyleColor.TextDim), tab.Heading);
                    y += HeadingHeight;
                }
                else if (tab.DividerBefore && i > 0)
                {
                    y += 2.0f;
                    draw.Line(new Vector2(8.0f, y), new Vector2(width - 8.0f, y), Style.Color(StyleColor.Border));
                    y += 3.0f;
                }
                Rect rect = Rect.FromXYWH(0.0f, y, width, RowHeight);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tab", rect);
                if (tab.Tooltip.Length > 0 && tab.Tooltip != tab.Label)
                    Gui.Tooltip(tab.Tooltip);
                if (tab.Enabled && hit.Clicked())
                    selected = i;
                if ((hit & Result.RightClicked) != 0)
                    result.RightClicked = i;
                bool on = i == selected;
                TabStrip.DrawShape(draw, rect, edge, on, tab.Enabled && hit.Hovered());
                float cy = y + RowHeight * 0.5f;
                Vector2 center = new(left + 16.0f, cy);
                if (tab.DrawIcon is not null)
                    tab.DrawIcon(draw, center);
                else
                    draw.Icon(tab.Icon, center, IconSize, tab.Enabled ? tab.Color ?? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.TextDim));
                float x = left + 32.0f;
                float limit = right - 8.0f;
                if (tab.Badge is not null)
                {
                    float badgeWidth = Gui.MeasureText(tab.Badge).x;
                    limit -= badgeWidth + 6.0f;
                    draw.Text(new Vector2(right - 8.0f - badgeWidth, MathF.Round(cy - lineHeight * 0.5f)), Style.Color(StyleColor.TextDim), tab.Badge);
                }
                if (tab.Dot is not null)
                    limit -= 10.0f;
                string label = Fit(tab.Label ?? tab.Tooltip, limit - x);
                Color32 text = !tab.Enabled ? Style.Color(StyleColor.TextDim) : on ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim);
                if (tab.Enabled && !on && hit.Hovered())
                    text = Style.Color(StyleColor.Text);
                draw.Text(new Vector2(x, MathF.Round(cy - lineHeight * 0.5f)), text, label);
                if (tab.Dot is Color32 color)
                    draw.CircleFilled(new Vector2(x + Gui.MeasureText(label).x + 7.0f, cy), 3.5f, color);
                y += RowHeight + TabGap;
            }
            return result;
        }

        private static string Fit(string text, float width)
        {
            if (width <= 0.0f || Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; --length)
            {
                string cut = text[..length] + "...";
                if (Gui.MeasureText(cut).x <= width)
                    return cut;
            }
            return "...";
        }
    }
}
