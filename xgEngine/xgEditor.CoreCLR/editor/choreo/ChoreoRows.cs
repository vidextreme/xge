// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The rows of a list in the Choreo Graph Editor: an icon, a name and dim text at the right, on alternating colours.
    internal sealed class ChoreoRows
    {
        internal sealed record Row(string Text, Icon Icon, Color32 IconColor, string Detail = "", bool Selected = false, bool Dim = false, Color32? DetailColor = null,
            string? Tooltip = null, int Depth = 0, bool HasChildren = false, bool Open = true, float Indent = 0.0f, Icon Tail = Icon.None, bool ShowTail = false, string? TailTooltip = null);

        private const float RowHeight = 22.0f;
        private const float TreeIndent = 14.0f;
        private const float TreeArrow = 20.0f;

        private readonly string _id;
        private readonly bool _tree;
        private ListState _state;
        private bool _followed = true;
        private int _shown;
        private int _pressed = -1;
        private Vector2 _pressedAt;

        public ChoreoRows(string id, bool tree = false)
        {
            _id = id;
            _tree = tree;
        }

        public int Clicked { get; private set; }
        public int DoubleClicked { get; private set; }
        public int RightClicked { get; private set; }
        public int Toggled { get; private set; }
        // The icon of a row was clicked.
        public int IconClicked { get; private set; }
        // A row was just dragged away from.
        public int Dragged { get; private set; }
        // The icon at the end of a row was clicked.
        public int TailClicked { get; private set; }
        // The row under the mouse, also while something is dragged, and how far down in it the mouse is (0 to 1).
        public int Over { get; private set; } = -1;
        public float OverAt { get; private set; }
        // Shows where a drop goes: before (-1), into (0) or after (1) a row.
        public (int Row, int Side) Marker { get; set; } = (-1, 0);

        // height: 0 fits the rows, up to maxRows. follow keeps showing the newest row while the end was in view.
        public void Draw(IReadOnlyList<Row> rows, int maxRows = 10, float height = 0.0f, bool follow = false, float detailRoom = 0.55f)
        {
            Clicked = DoubleClicked = RightClicked = Toggled = IconClicked = Dragged = TailClicked = Over = -1;
            _state.Count = rows.Count;
            _state.RowHeight = RowHeight;
            _state.Flags = ListFlags.None;
            if (follow && rows.Count != _shown && _followed)
                _state.Flags = ListFlags.ScrollToBottom;
            _shown = rows.Count;
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            using ListScope list = Gui.List(_id, ref _state, new Vector2(0.0f, height > 0.0f ? height : Math.Clamp(rows.Count, 1, maxRows) * RowHeight + 4.0f));
            if (!list.IsOpen)
                return;
            _followed = (_state.Flags & ListFlags.AtBottom) != 0 || rows.Count == 0;
            for (int i = _state.First; i < _state.Last && i < rows.Count; i++)
            {
                Row row = rows[i];
                if (_tree)
                {
                    TreeRowFlags flags = (row.HasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None) | (row.Open ? TreeRowFlags.Expanded : TreeRowFlags.None) | (row.Selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                    using TreeRowScope scope = Gui.TreeRow(i, row.Depth, flags);
                    if (scope.Toggled)
                        Toggled = i;
                    float before = TreeArrow + row.Depth * TreeIndent;
                    DrawRow(scope.Draw, i, row, scope.Toggled ? Result.None : scope.Interaction, width - before, before, detailRoom);
                }
                else
                {
                    using ListRowScope scope = Gui.ListRow(i, row.Selected);
                    DrawRow(scope.Draw, i, row, scope.Interaction, width, 0.0f, detailRoom);
                }
            }
        }

        private void DrawRow(Painter draw, int index, Row row, Result hit, float width, float before, float detailRoom)
        {
            Vector2 mouse = Gui.MousePosition;
            bool over = mouse.x >= -before && mouse.x < width && mouse.y >= 0.0f && mouse.y < RowHeight;
            if (over)
                (Over, OverAt) = (index, mouse.y / RowHeight);
            bool tail = row.Tail != Icon.None && (row.ShowTail || over), onTail = tail && over && mouse.x >= width - 34.0f && mouse.x < width - 12.0f;
            if ((hit & Result.Clicked) != 0)
            {
                if (onTail)
                    TailClicked = index;
                else if (row.Icon != Icon.None && mouse.x >= row.Indent && mouse.x < row.Indent + 16.0f)
                    IconClicked = index;
                else
                    Clicked = index;
            }
            if ((hit & Result.DoubleClicked) != 0)
                DoubleClicked = index;
            if ((hit & Result.RightClicked) != 0)
                RightClicked = index;
            if ((hit & Result.Active) != 0 && _pressed < 0)
            {
                _pressed = index;
                _pressedAt = mouse;
            }
            if (!Gui.MouseDown())
                _pressed = -1;
            else if (_pressed == index && MathF.Abs(mouse.x - _pressedAt.x) + MathF.Abs(mouse.y - _pressedAt.y) > 6.0f)
            {
                Dragged = index;
                _pressed = int.MaxValue;
            }

            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            if (row.Selected)
                EditorStyle.SelectionBar(draw, -before, RowHeight);
            float x = row.Indent + (_tree ? 0.0f : 4.0f);
            if (row.Icon != Icon.None)
            {
                draw.Icon(row.Icon, new Vector2(x + 7.0f, RowHeight * 0.5f), 13.0f, row.IconColor);
                x += 18.0f;
            }
            float right = width - 14.0f;
            if (row.Tail != Icon.None)
            {
                if (tail)
                    draw.Icon(row.Tail, new Vector2(width - 23.0f, RowHeight * 0.5f), 13.0f, Style.Color(onTail ? StyleColor.Text : StyleColor.TextDim));
                right -= 20.0f;
            }
            string detail = row.Detail.Length > 0 ? ChoreoGraphEditorPanel.Fit(row.Detail, (right - x) * detailRoom) : string.Empty;
            float detailWidth = detail.Length > 0 ? Gui.MeasureText(detail).x + 8.0f : 0.0f;
            string text = ChoreoGraphEditorPanel.Fit(row.Text, right - x - detailWidth);
            draw.Text(new Vector2(x, textY), Style.Color(row.Dim ? StyleColor.TextDim : row.Selected ? StyleColor.TextSelected : StyleColor.Text), text);
            if (detail.Length > 0)
                draw.Text(new Vector2(right - detailWidth + 8.0f, textY), row.DetailColor ?? Style.Color(StyleColor.TextDim), detail);
            if (Marker.Row == index)
            {
                Color32 accent = Style.Color(StyleColor.Accent);
                if (Marker.Side == 0)
                    draw.Rect(Rect.FromXYWH(-before + 1.0f, 1.0f, width + before - 14.0f, RowHeight - 2.0f), accent, 2.0f, 1.5f);
                else
                    draw.Line(new Vector2(0.0f, Marker.Side < 0 ? 1.0f : RowHeight - 1.0f), new Vector2(width - 14.0f, Marker.Side < 0 ? 1.0f : RowHeight - 1.0f), accent, 2.0f);
            }
            if (onTail && row.TailTooltip is not null)
                Gui.Tooltip(row.TailTooltip);
            else if ((hit & Result.Hovered) != 0 && (row.Tooltip ?? (text != row.Text ? row.Text : null)) is { Length: > 0 } tooltip)
                Gui.Tooltip(tooltip);
        }
    }
}
