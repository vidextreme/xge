// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The chip that follows the mouse while an asset is dragged: the thumbnail (or kind icon) and name, then what a
    // release would do over the target under the mouse, outlined green when it's valid and red with the reason when
    // it's refused. The OS cursor turns into "not allowed" while a release would do nothing.
    internal static class DragGhost
    {
        private const float Height = 40.0f;
        private const float Thumb = 32.0f;
        private const string Idle = "Drop on the Scene, the Hierarchy or a field";
        private const string IdleActor = "Drop on a row or a reference field";
        private const string OverTab = "Hold to open";

        public static void OnGUI()
        {
            if (!DragPayload.IsDragging || !DragPayload.ShowGhost || (DragPayload.Source == "hierarchy" && DragPayload.HoverOwner is HierarchyPanel))
                return;
            string? action = DragPayload.HoverText;
            bool valid = action is not null && DragPayload.HoverValid;
            bool overTab = action is null && ImUI.IsItemDragOverTab;
            Gui.SetMouseCursor(valid || overTab ? MouseCursor.Arrow : MouseCursor.NotAllowed);
            string line = action ?? (overTab ? OverTab : DragPayload.Source == "hierarchy" ? IdleActor : Idle);
            float textWidth = MathF.Max(Gui.MeasureText(DragPayload.Label).x, Gui.MeasureText(line).x);
            Vector2 size = new(MathF.Ceiling(textWidth) + Thumb + 22.0f, Height);
            using var overlay = Gui.Overlay("asset_drag_ghost", (AssetDropTest.GhostPoint ?? Gui.MousePosition) + new Vector2(14.0f, 10.0f), size);
            if (!overlay.IsOpen)
                return;
            using var canvas = Gui.Canvas("##ghost", size);
            Painter draw = canvas.Draw;
            Color32 edge = action is null ? Style.Color(StyleColor.Border) : valid ? HierarchyStyle.DropValid : HierarchyStyle.DropRefused;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), new Color32(43, 43, 43, 235), 4.0f);
            draw.Rect(Rect.FromXYWH(0.5f, 0.5f, size.x - 1.0f, size.y - 1.0f), edge, 4.0f);
            Rect thumb = Rect.FromXYWH(4.0f, (Height - Thumb) * 0.5f, Thumb, Thumb);
            if (DragPayload.Thumbnail is Texture texture && texture.Width > 0 && texture.Height > 0)
            {
                float scale = MathF.Min(Thumb / texture.Width, Thumb / texture.Height);
                draw.Image(texture, Rect.FromCenterSize(thumb.Center, new Vector2(texture.Width * scale, texture.Height * scale)));
            }
            else
                draw.Icon(DragPayload.Icon, thumb.Center, 20.0f, DragPayload.IconColor ?? Style.Color(StyleColor.Icon));
            float x = Thumb + 12.0f;
            draw.Text(new Vector2(x, 4.0f), Style.Color(StyleColor.Text), DragPayload.Label);
            draw.Text(new Vector2(x, 21.0f), action is null ? Style.Color(StyleColor.TextDim) : valid ? Style.Color(StyleColor.Text) : HierarchyStyle.DropRefused, line);
        }
    }
}
