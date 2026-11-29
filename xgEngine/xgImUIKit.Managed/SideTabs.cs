// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // One icon tab of a SideTabs strip. DrawIcon replaces the built-in Icon (textures, component icons).
    public sealed class SideTab
    {
        public string Tooltip = string.Empty;
        public Icon Icon = Icon.Cards;
        public Color32? Color;
        public Action<Painter, Vector2>? DrawIcon;
        public bool Enabled = true;
        public bool DividerBefore;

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
    }

    // The vertical icon tab strip of the Inspector, the Archetype Editor and the Model Editor: tabs rounded on the side
    // away from the content (TabStrip.DrawShape), the selected one joined to the content with an accent band, tooltips,
    // optional dividers and an optional trailing action tab (Add Component) that never stays selected.
    public static class SideTabs
    {
        public const float StripSize = 30.0f;
        public const float TabSize = 28.0f;
        public const float TabGap = 2.0f;
        public const float IconSize = 15.0f;

        // Draws the strip in a canvas StripSize wide (height 0 = fill). The content sits on the side opposite edge.
        public static SideTabsResult Draw(string id, float height, TabEdge edge, IReadOnlyList<SideTab> tabs, ref int selected, SideTab? trailing = null)
        {
            SideTabsResult result = new() { RightClicked = -1 };
            using var canvas = Gui.Canvas(id, new Vector2(StripSize, height));
            Painter draw = canvas.Draw;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), canvas.Size), Style.Color(StyleColor.TopBarBg));
            float iconX = edge == TabEdge.Left
                ? TabStrip.AccentWidth + (StripSize - TabStrip.AccentWidth) * 0.5f
                : (StripSize - TabStrip.AccentWidth) * 0.5f;

            float y = TabGap + 2.0f;
            for (int i = 0; i < tabs.Count; i++)
            {
                SideTab tab = tabs[i];
                if (tab.DividerBefore && i > 0)
                {
                    y += 2.0f;
                    draw.Line(new Vector2(6.0f, y), new Vector2(StripSize - 6.0f, y), Style.Color(StyleColor.Border));
                    y += 3.0f;
                }
                Rect rect = Rect.FromXYWH(0.0f, y, StripSize, TabSize);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tab", rect);
                Gui.Tooltip(tab.Tooltip);
                if (tab.Enabled && hit.Clicked())
                    selected = i;
                if ((hit & Result.RightClicked) != 0)
                    result.RightClicked = i;
                TabStrip.DrawShape(draw, rect, edge, i == selected, tab.Enabled && hit.Hovered());
                Vector2 center = new(iconX, y + TabSize * 0.5f);
                if (tab.DrawIcon is not null)
                    tab.DrawIcon(draw, center);
                else
                    draw.Icon(tab.Icon, center, IconSize, tab.Enabled ? tab.Color ?? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.TextDim));
                y += TabSize + TabGap;
            }

            if (trailing is not null)
            {
                y += 4.0f;
                result.TrailingRect = Rect.FromXYWH(canvas.Bounds.min.x, canvas.Bounds.min.y + y, StripSize, TabSize);
                Rect rect = Rect.FromXYWH(0.0f, y, StripSize, TabSize);
                Result hit;
                using (Gui.Id(-1))
                    hit = Gui.HitArea("##trailing", rect);
                Gui.Tooltip(trailing.Tooltip);
                TabStrip.DrawShape(draw, rect, edge, false, trailing.Enabled && hit.Hovered());
                Vector2 center = new(iconX, y + TabSize * 0.5f);
                if (trailing.DrawIcon is not null)
                    trailing.DrawIcon(draw, center);
                else
                    draw.Icon(trailing.Icon, center, 14.0f, Style.Color(trailing.Enabled ? StyleColor.Text : StyleColor.TextDim));
                result.TrailingClicked = trailing.Enabled && hit.Clicked();
            }
            return result;
        }
    }
}
