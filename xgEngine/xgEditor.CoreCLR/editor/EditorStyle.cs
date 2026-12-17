// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Small drawing helpers shared by the official editor panels, matching the Ribbon and Inspector style.
    internal static class EditorStyle
    {
        public const float SelectionBarWidth = 3.0f;
        // Panel bars and rows: 6 px from the panel edge, 4 px between bars and between items in a bar.
        public const float BarPadding = 6.0f;
        public const float BarGap = 4.0f;
        public const float BarEdge = BarPadding - BarGap;
        // The alternate row background of striped lists (xgImUIKit's RowAltBg).
        public static readonly Color32 RowAlt = new(33, 33, 33, 255);

        // Accent bar on the left edge of a selected list or tree row; x is the row's left edge in the row's draw space.
        public static void SelectionBar(Painter draw, float x, float height) =>
            draw.RectFilled(Rect.FromXYWH(x, 0.0f, SelectionBarWidth, height), Style.Color(StyleColor.Accent));

        // The inset well of a text or picker field (xgImUIKit's FieldBg and field edges), for fields drawn by hand.
        public static void FieldFrame(Painter draw, Rect rect, bool hovered, bool active = false)
        {
            draw.RectFilled(rect, new Color32(26, 26, 26, 255), 2.0f);
            if (active)
            {
                draw.Rect(rect, Style.Color(StyleColor.Accent), 2.0f);
                return;
            }
            draw.Rect(rect, hovered ? new Color32(52, 52, 52, 255) : new Color32(20, 20, 20, 255), 2.0f);
            draw.Line(new Vector2(rect.min.x + 2.0f, rect.min.y + 0.5f), new Vector2(rect.max.x - 2.0f, rect.min.y + 0.5f), hovered ? new Color32(52, 52, 52, 255) : new Color32(16, 16, 16, 255));
            draw.Line(new Vector2(rect.min.x + 1.0f, rect.min.y + 1.5f), new Vector2(rect.max.x - 1.0f, rect.min.y + 1.5f), new Color32(0, 0, 0, 55));
        }

        // A soft shadow falling down from y (a header's bottom edge) over width.
        public static void ShadowBelow(Painter draw, float x, float y, float width)
        {
            for (int i = 0; i < 6; i++)
                draw.RectFilled(Rect.FromXYWH(x, y + i, width, 1.0f), new Color32(0, 0, 0, (byte)(110 - i * 18)));
        }
    }

    // Hierarchy state colours: lock is amber, hidden is violet; muted variants when a parent overrides the row's own flag.
    internal static class HierarchyStyle
    {
        public static readonly Color32 Lock = new(240, 184, 74, 255);
        public static readonly Color32 LockLine = new(224, 168, 60, 255);
        public static readonly Color32 LockCell = new(224, 168, 60, 56);
        public static readonly Color32 LockMuted = new(138, 115, 72, 255);
        public static readonly Color32 LockMutedCell = new(224, 168, 60, 20);
        public static readonly Color32 Hidden = new(196, 162, 240, 255);
        public static readonly Color32 HiddenLine = new(160, 120, 220, 255);
        public static readonly Color32 HiddenCell = new(160, 120, 220, 56);
        public static readonly Color32 HiddenMuted = new(122, 104, 152, 255);
        public static readonly Color32 HiddenMutedCell = new(160, 120, 220, 20);
        public static readonly Color32 Unset = new(92, 96, 104, 255);
        public static readonly Color32 UnsetHover = new(150, 154, 162, 255);
        public static readonly Color32 Overridden = new(66, 69, 76, 255);
        public static readonly Color32 Composed = new(143, 209, 158, 255);
        public static readonly Color32 GroupIcon = new(201, 168, 106, 255);
        public static readonly Color32 GroupRow = new(110, 140, 200, 18);
        public static readonly Color32 DescendantSelected = new(61, 139, 253, 12);
        public static readonly Color32 DescendantBar = new(61, 139, 253, 50);
        // Selected rows: the active item (the last picked) gets a fill and a bar, grey-blue while the panel isn't
        // focused; the rest of the selection a faint tint. A collapsed row with a selected item below gets a dot.
        public static readonly Color32 SelectedActive = new(38, 62, 98, 255);
        public static readonly Color32 SelectedActiveBar = new(110, 154, 222, 255);
        public static readonly Color32 SelectedActiveUnfocused = new(50, 56, 66, 255);
        public static readonly Color32 SelectedActiveUnfocusedBar = new(96, 110, 134, 255);
        public static readonly Color32 SelectedOther = new(41, 50, 64, 255);
        public static readonly Color32 SelectedBelowDot = new(92, 140, 214, 255);
        public static readonly Color32 DescendantHover = new(255, 255, 255, 8);
        // The active scene (new actors go there): its chip, and the left edge of its rows.
        public static readonly Color32 ActiveChip = new(156, 196, 255, 255);
        public static readonly Color32 ActiveChipBorder = new(49, 82, 127, 255);
        public static readonly Color32 ActiveEdge = new(61, 139, 253, 70);
        public static readonly Color32 CellDivider = new(0, 0, 0, 64);
        // Hierarchy tree lines, and the selected row's path (brighter, neutral).
        public static readonly Color32 TreeLine = new(255, 255, 255, 40);
        public static readonly Color32 TreeLineBranch = new(255, 255, 255, 115);
        // Hierarchy drag and drop: the drop mark where the items can go, or can't.
        public static readonly Color32 DropValid = new(92, 200, 120, 255);
        public static readonly Color32 DropRefused = new(232, 92, 92, 255);
    }
}
