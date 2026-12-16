// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    public enum DrillRowKind
    {
        Header,
        Back,
        Choice,
    }

    public enum DrillAction
    {
        None,
        // The row was clicked to pick it.
        Pick,
        // The row's drill arrow (or the whole row when it can't be picked) was clicked.
        Drill,
        Back,
        // The row's star was clicked (favourite on or off).
        Star,
    }

    // One row of a drill-down list. Pick: clicking the row picks it; Drill: an arrow at its right end opens a level
    // (split from the row when it can also be picked). Large: a thumbnail row (Thumbnail = the asset GUID, or the icon)
    // with Sub (the folder) and Tags under the name. Chip: dim text at the right; EditorOnly adds the amber E chip.
    // TwoLine: a 34 px row with Sub dim under the name and Tags at the right of the name line. Star: a favourite cell at
    // the right end (null = none). DrawIcon replaces Icon (centre, size).
    public readonly record struct DrillRow(DrillRowKind Kind, string Label, Icon Icon = Icon.None, Color32 IconColor = default, string? Chip = null,
        string? Tooltip = null, bool Pick = true, bool Drill = false, string? DrillTooltip = null, bool Large = false, string? Sub = null,
        string? Thumbnail = null, bool Current = false, bool InPath = false, bool EditorOnly = false, IReadOnlyList<string>? Tags = null,
        bool TwoLine = false, bool? Star = null, Action<Painter, Vector2, float>? DrawIcon = null);

    public readonly record struct DrillResult(DrillAction Action, int Row);

    // The drill-down list shared by the asset pickers: Header, Back and Choice rows, 22 px rows and 56 px thumbnail
    // rows, a split drill arrow, an accent edge on rows in the current value's path and scroll-to-current, plus the
    // breadcrumb and the search logic line above it.
    public static class AssetDrillPopup
    {
        public const float RowHeight = 22.0f;
        public const float LargeRowHeight = 56.0f;
        public const float TwoLineRowHeight = 34.0f;
        public const float StarWidth = 22.0f;
        public static readonly Color32 StarColor = new(240, 196, 80, 255);
        public const float Thumbnail = 48.0f;
        public const float DrillWidth = 26.0f;
        public const float RowGap = 2.0f;
        public static readonly Color32 EditorColor = new(222, 164, 72, 255);

        public static float HeightOf(in DrillRow row) => row.Large ? LargeRowHeight : row.TwoLine ? TwoLineRowHeight : RowHeight;

        // The rows in a scroll area at most maxHeight tall. scrollToCurrent scrolls the first Current or InPath row into
        // view (and is cleared).
        public static DrillResult DrawList(string id, IReadOnlyList<DrillRow> rows, float width, float maxHeight, ref bool scrollToCurrent)
        {
            float listHeight = 4.0f;
            for (int i = 0; i < rows.Count; i++)
                listHeight += HeightOf(rows[i]) + RowGap;
            using var list = Gui.ScrollArea(id, new Vector2(width, MathF.Min(listHeight, maxHeight)));
            if (!list.IsOpen)
                return default;
            if (scrollToCurrent)
            {
                scrollToCurrent = false;
                float top = 2.0f;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Kind == DrillRowKind.Choice && (rows[i].Current || rows[i].InPath))
                    {
                        Gui.Scroll = new Vector2(0.0f, MathF.Max(top - maxHeight * 0.35f, 0.0f));
                        break;
                    }
                    top += HeightOf(rows[i]) + RowGap;
                }
            }
            IAssetBrowser? browser = AssetBrowser.Current;
            float inner = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas(id + "_rows", new Vector2(inner, listHeight));
            Painter draw = canvas.Draw;
            DrillResult result = default;
            float y = 2.0f;
            int stripe = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                DrillRow row = rows[i];
                Rect rect = Rect.FromXYWH(4.0f, y, inner - 8.0f, HeightOf(row));
                y += rect.Height + RowGap;
                stripe = row.Kind == DrillRowKind.Header ? 0 : stripe + 1;
                if (!Gui.IsVisible(rect))
                    continue;
                if (row.Kind == DrillRowKind.Header)
                {
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(rect.min.x + 4.0f, MathF.Round(rect.max.y - Gui.MeasureText(row.Label).y - 2.0f)), Style.Color(StyleColor.TextDim), Fit(row.Label, rect.Width - 8.0f));
                    continue;
                }
                DrillAction action = DrawRow(draw, i, row, rect, stripe % 2 == 0, browser);
                if (action != DrillAction.None)
                    result = new DrillResult(action, i);
            }
            return result;
        }

        private static DrillAction DrawRow(Painter draw, int index, in DrillRow row, Rect rect, bool stripe, IAssetBrowser? browser)
        {
            float cy = rect.Center.y;
            bool split = row.Drill && row.Pick;
            Rect drillRect = Rect.FromXYWH(rect.max.x - DrillWidth, rect.min.y, DrillWidth, rect.Height);
            float starRight = split ? drillRect.min.x : row.Drill ? rect.max.x - 14.0f : rect.max.x;
            Rect starRect = Rect.FromXYWH(starRight - StarWidth, rect.min.y, StarWidth, rect.Height);
            float hitRight = row.Star.HasValue ? starRect.min.x : split ? drillRect.min.x : rect.max.x;
            Result hit, drillHit = default, starHit = default;
            using (Gui.Id(index))
            {
                hit = Gui.HitArea("##drill_row", Rect.FromXYWH(rect.min.x, rect.min.y, hitRight - rect.min.x, rect.Height));
                if (row.Tooltip is not null)
                    Gui.Tooltip(row.Tooltip);
                if (row.Star.HasValue)
                {
                    starHit = Gui.HitArea("##drill_star", starRect);
                    Gui.Tooltip(row.Star.Value ? "Remove from Favorites" : "Add to Favorites");
                }
                if (split)
                {
                    drillHit = Gui.HitArea("##drill_arrow", drillRect);
                    if (row.DrillTooltip is not null)
                        Gui.Tooltip(row.DrillTooltip);
                }
            }
            bool current = row.Current;
            Color32 fill = Style.Color(current ? StyleColor.Accent : hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button);
            draw.RectFilled(rect, row.Kind == DrillRowKind.Back && !hit.Hovered() ? new Color32(0, 0, 0, 0) : fill, 3.0f);
            if (row.Large && stripe && !current && !hit.Hovered())
                draw.RectFilled(rect, new Color32(255, 255, 255, 10), 3.0f);
            if (split)
            {
                draw.RectFilled(drillRect, drillHit.Hovered() ? new Color32(255, 255, 255, 30) : new Color32(0, 0, 0, 40), 3.0f);
                draw.Line(new Vector2(drillRect.min.x, drillRect.min.y + 4.0f), new Vector2(drillRect.min.x, drillRect.max.y - 4.0f), new Color32(0, 0, 0, 90), 1.0f);
            }
            if (row.InPath && !current)
                draw.RectFilled(Rect.FromXYWH(rect.min.x, rect.min.y, 3.0f, rect.Height), Style.Color(StyleColor.Accent), 1.0f);
            Color32 text = Style.Color(current ? StyleColor.TextOnAccent : row.Kind == DrillRowKind.Back ? StyleColor.TextDim : StyleColor.Text);
            Color32 iconColor = current || row.IconColor.a == 0 ? text : row.IconColor;
            float x = rect.min.x + 8.0f;
            if (row.Kind == DrillRowKind.Back)
            {
                draw.TriangleFilled(new Vector2(x + 6.0f, cy - 4.0f), new Vector2(x + 6.0f, cy + 4.0f), new Vector2(x + 1.0f, cy), text);
                x += 14.0f;
            }
            else if (row.Large)
            {
                Rect box = Rect.FromXYWH(rect.min.x + 4.0f, rect.min.y + (rect.Height - Thumbnail) * 0.5f, Thumbnail, Thumbnail);
                draw.RectFilled(box, new Color32(0, 0, 0, 70), 2.0f);
                if (row.Thumbnail is { } guid && browser?.ThumbnailOf(guid) is { } thumbnail)
                {
                    float scale = Thumbnail / Math.Max(Math.Max(thumbnail.Width, thumbnail.Height), 1);
                    draw.Image(thumbnail, Rect.FromCenterSize(box.Center, new Vector2(thumbnail.Width * scale, thumbnail.Height * scale)));
                }
                else if (row.Icon != Icon.None)
                    draw.Icon(row.Icon, box.Center, 30.0f, iconColor);
                x = box.max.x + 10.0f;
            }
            else if (row.DrawIcon is not null)
            {
                float size = row.TwoLine ? 16.0f : 12.0f;
                row.DrawIcon(draw, new Vector2(x + size * 0.5f - 2.0f, cy), size);
                x += size + 6.0f;
            }
            else if (row.Icon != Icon.None)
            {
                float size = row.TwoLine ? 16.0f : 12.0f;
                draw.Icon(row.Icon, new Vector2(x + size * 0.5f - 2.0f, cy), size, iconColor);
                x += size + 6.0f;
            }
            float right = rect.max.x - 6.0f;
            if (row.Drill)
            {
                float ax = split ? drillRect.Center.x + 2.5f : right - 1.0f;
                Color32 arrow = Style.Color(current && !split ? StyleColor.TextOnAccent : drillHit.Hovered() || (!split && hit.Hovered()) ? StyleColor.Text : StyleColor.TextDim);
                draw.TriangleFilled(new Vector2(ax - 5.0f, cy - 4.0f), new Vector2(ax - 5.0f, cy + 4.0f), new Vector2(ax, cy), arrow);
                right = split ? drillRect.min.x - 6.0f : right - 14.0f;
            }
            if (row.Star is bool starred)
            {
                Color32 star = starred ? StarColor : starHit.Hovered() ? Style.Color(StyleColor.Text) : new Color32(255, 255, 255, hit.Hovered() ? (byte)70 : (byte)35);
                draw.Icon(Icon.Star, starRect.Center, 13.0f, current && !starred ? text : star);
                right = starRect.min.x - 2.0f;
            }
            float chipY = row.Large && row.Tags is { Count: > 0 } ? rect.min.y + 6.0f : cy;
            if (row.Chip is { } chip)
                right = DrawChip(draw, chip, right, chipY, Style.Color(current ? StyleColor.TextOnAccent : StyleColor.TextDim), new Color32(0, 0, 0, 60)) - 4.0f;
            if (row.EditorOnly)
                right = DrawChip(draw, "E", right, chipY, new Color32(30, 22, 8, 255), EditorColor) - 4.0f;
            float line = Gui.MeasureText("A").y;
            if (row.TwoLine)
            {
                float tagsLeft = right;
                if (row.Tags is { Count: > 0 } tags)
                {
                    float tagRight = right;
                    for (int t = tags.Count - 1; t >= 0; t--)
                    {
                        float w = Gui.MeasureText(tags[t]).x + 10.0f;
                        if (tagRight - w < x + 80.0f)
                            break;
                        tagRight -= w;
                        TagField.DrawTag(draw, new Vector2(tagRight, MathF.Round(rect.min.y + 4.0f)), tags[t], current ? Style.Color(StyleColor.TextOnAccent) : null);
                        tagRight -= 3.0f;
                    }
                    tagsLeft = tagRight;
                }
                float top = MathF.Round(rect.min.y + (rect.Height - line * 2.0f - 1.0f) * 0.5f);
                draw.Text(new Vector2(x, top), text, Fit(row.Label, tagsLeft - x - 4.0f));
                if (!string.IsNullOrEmpty(row.Sub))
                    draw.Text(new Vector2(x, top + line + 1.0f), current ? text : Style.Color(StyleColor.TextDim), Fit(row.Sub, right - x));
            }
            bool hasTags = row.Large && row.Tags is { Count: > 0 };
            if (row.Large && (!string.IsNullOrEmpty(row.Sub) || hasTags))
            {
                float top = hasTags ? rect.min.y + 4.0f : MathF.Round(cy - line - 1.0f);
                draw.Text(new Vector2(x, MathF.Round(top)), text, Fit(row.Label, right - x));
                float subY = MathF.Round(top + line + 2.0f);
                if (!string.IsNullOrEmpty(row.Sub))
                {
                    float subRight = hasTags ? rect.max.x - (row.Drill ? DrillWidth + 6.0f : 6.0f) : right;
                    draw.Text(new Vector2(x, subY), current ? text : Style.Color(StyleColor.TextDim), Fit(row.Sub, subRight - x));
                }
                if (hasTags)
                {
                    float tagX = x;
                    float tagY = MathF.Round(subY + line + 3.0f);
                    float limit = rect.max.x - (row.Drill ? DrillWidth + 6.0f : 6.0f);
                    foreach (string tag in row.Tags!)
                    {
                        float w = Gui.MeasureText(tag).x + 10.0f;
                        if (tagX + w > limit)
                            break;
                        tagX += TagField.DrawTag(draw, new Vector2(tagX, tagY), tag, current ? Style.Color(StyleColor.TextOnAccent) : null) + 3.0f;
                    }
                }
            }
            else if (!row.TwoLine)
                draw.Text(new Vector2(x, MathF.Round(cy - line * 0.5f)), text, Fit(row.Label, right - x));
            if (starHit.Clicked())
                return DrillAction.Star;
            bool drillClicked = drillHit.Clicked() || (hit.Clicked() && row.Drill && !row.Pick);
            if (!hit.Clicked() && !drillClicked)
                return DrillAction.None;
            if (row.Kind == DrillRowKind.Back)
                return DrillAction.Back;
            if (drillClicked)
                return DrillAction.Drill;
            return row.Pick ? DrillAction.Pick : DrillAction.None;
        }

        // A dim chip ending at right, centred on cy. Returns its left edge.
        public static float DrawChip(Painter draw, string chip, float right, float cy, Color32 text, Color32 fill)
        {
            Vector2 size = Gui.MeasureText(chip);
            Rect chipRect = Rect.FromXYWH(right - size.x - 8.0f, MathF.Round(cy - size.y * 0.5f) - 1.0f, size.x + 8.0f, size.y + 2.0f);
            draw.RectFilled(chipRect, fill, 2.0f);
            draw.Text(new Vector2(chipRect.min.x + 4.0f, chipRect.min.y + 1.0f), text, chip);
            return chipRect.min.x;
        }

        // "Sources > Project > Materials": every crumb but the last jumps back. Returns the clicked crumb's index or -1.
        public static int DrawBreadcrumb(string id, float width, IReadOnlyList<string> crumbs, Func<int, string>? tooltip = null)
        {
            using var canvas = Gui.Canvas(id, new Vector2(width, RowHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg), 3.0f);
            float x = 6.0f;
            float cy = RowHeight * 0.5f;
            int jump = -1;
            for (int i = 0; i < crumbs.Count; i++)
            {
                bool last = i == crumbs.Count - 1;
                string text = Fit(crumbs[i], MathF.Max(width - x - 8.0f, 20.0f));
                Vector2 size = Gui.MeasureText(text);
                Rect rect = Rect.FromXYWH(x - 2.0f, 2.0f, size.x + 4.0f, RowHeight - 4.0f);
                if (!last)
                {
                    Result hit;
                    using (Gui.Id(i))
                        hit = Gui.HitArea("##crumb", rect);
                    Gui.Tooltip(tooltip?.Invoke(i) ?? $"Back to {crumbs[i]}");
                    if (hit.Hovered())
                        draw.RectFilled(rect, new Color32(255, 255, 255, 18), 2.0f);
                    if (hit.Clicked())
                        jump = i;
                }
                Color32 color = last ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.Accent);
                if (last)
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(x, MathF.Round(cy - size.y * 0.5f)), color, text);
                else
                    draw.Text(new Vector2(x, MathF.Round(cy - size.y * 0.5f)), color, text);
                x += size.x + 6.0f;
                if (last)
                    break;
                Color32 sep = Style.Color(StyleColor.TextDim);
                draw.Line(new Vector2(x, cy - 4.0f), new Vector2(x + 3.5f, cy), sep, 1.2f);
                draw.Line(new Vector2(x + 3.5f, cy), new Vector2(x, cy + 4.0f), sep, 1.2f);
                x += 10.0f;
            }
            return jump;
        }

        // The search's logic line in place of the breadcrumb: "Results (12)  wet AND (road OR terrain)".
        public static void DrawLogicLine(string id, float width, string label, string logic)
        {
            using var canvas = Gui.Canvas(id, new Vector2(width, RowHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.PanelHeaderBg), 3.0f);
            float cy = RowHeight * 0.5f;
            Vector2 size;
            using (Gui.Font(FontStyle.Bold))
            {
                size = Gui.MeasureText(label);
                draw.Text(new Vector2(6.0f, MathF.Round(cy - size.y * 0.5f)), Style.Color(StyleColor.Text), label);
            }
            float x = 6.0f + size.x + 10.0f;
            if (logic.Length > 0)
            {
                string text = Fit(logic, width - x - 6.0f);
                draw.Text(new Vector2(x, MathF.Round(cy - Gui.MeasureText(text).y * 0.5f)), Style.Color(StyleColor.TextDim), text);
                Gui.HitArea("##logic", Rect.FromXYWH(0.0f, 0.0f, width, RowHeight));
                Gui.Tooltip(logic);
            }
        }

        public static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
                if (Gui.MeasureText(text[..length] + "...").x <= width)
                    return text[..length] + "...";
            return string.Empty;
        }
    }
}
