// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Frame panel's Threads: the last measured frame, a row per thread and a bar per run of a function or an engine
    // system, with the group each thread works for. Zooms at the cursor. Busy Time shows each thread's share of the frame
    // instead. Functions have the colour of their group in the Dispatch Graph in use. FrameThreadsView.Groups.cs draws the
    // history and the table of groups next to it.
    internal sealed partial class FrameThreadsView
    {
        private const float LaneHeight = 22.0f;
        private const float LaneLabel = 96.0f;
        private const float ShareWidth = 44.0f;
        private const float AxisHeight = 18.0f;
        private const float OverviewHeight = 14.0f;
        private const float ToolRow = 22.0f;
        private const float MarkWidth = 13.0f;
        private const float DragStart = 3.0f;
        private const double ZoomStep = 1.25;
        private const double ShortestView = 0.02;
        private const double WheelPan = 0.1;
        private const long ReadMilliseconds = 400;
        private const int ReadsToShrink = 10;
        private const string FirstStage = "Actor Updates";
        private const string LastStage = "Before Render";
        private const string EngineName = "Engine";
        // The group of the main thread's time that no step measures. Not a name a group can have.
        private const string OtherGroup = "*";
        private const string OtherName = "Other";
        private const string RenderStage = "Render";
        private const double ShortestRest = 0.01;
        private static readonly Color32 EngineBar = new(70, 96, 127, 255);
        private static readonly Color32 OtherBar = new(92, 92, 96, 255);
        private static readonly Color32 StageBar = new(58, 62, 70, 255);
        private static readonly Color32 ParallelColor = new(156, 200, 234, 255);
        private static readonly Color32 ParallelTint = new(156, 200, 234, 22);
        private static readonly Color32 MarkBg = new(29, 43, 56, 255);
        private static readonly double[] _niceLengths = { 1.0, 1.25, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0, 10.0 };
        private static readonly DispatchProjectSettings _noGroups = new();

        // Group: empty for the engine's own steps. Inside: part of the bar before it on the same thread.
        private sealed record ThreadBar(string Name, uint Lane, double Start, double End, string Group, bool Stage, bool Inside)
        {
            public GroupStretch? Stretch { get; set; }
        }

        // One stay of a group in the frame, over all its threads. Track: its row in the Groups band, more than one while
        // groups overlap.
        private sealed class GroupStretch
        {
            public required string Group;
            public double Start;
            public double End;
            public int Track;
            // The threads that worked for it, each with when it started and stopped.
            public readonly SortedDictionary<uint, (double Start, double End)> Lanes = new();
        }

        private readonly List<FrameTime> _times = new();
        private readonly List<FrameTimeSpan> _spans = new();
        private readonly List<ThreadBar> _bars = new();
        private readonly List<GroupStretch> _stretches = new();
        private readonly SortedSet<uint> _lanes = new() { 0 };
        private readonly Dictionary<(GroupStretch, uint), float> _tagEnds = new();
        private int _tracks = 1;
        private long _readAt;
        private double _rangeStart;
        private double _rangeEnd = 1.0;
        private double _frameMs;
        private double _spansMs;
        private readonly List<FrameTimeSpan> _rest = new();
        private int _stepReads;
        private int _stepSpans;
        private double _oneAfterAnother;
        private double _shownLength;
        private double _shorterLength;
        private int _shorterReads;
        private string? _picked;
        private string? _pickedGroup;
        // The zoomed part: where it starts after the range's start, and its length. Length 0 shows everything.
        private double _viewStart;
        private double _viewLength;
        private bool _pressed;
        private bool _dragged;
        private float _pressX;

        // Also the parts of the frame before and after the project's functions.
        public bool Whole { get; private set; }

        // Each thread's share of the frame per group instead of when it worked.
        public bool BusyTime { get; set; }

        public string Summary => $"{_bars.Count} bars, {_stretches.Count} group stretches, {_lanes.Count} threads, {Milliseconds(_rangeEnd - _rangeStart)} against {Milliseconds(_oneAfterAnother)}, axis {Milliseconds(_shownLength)}, whole {Whole}, view {ViewText}, picked {_picked ?? "nothing"}, group {(_pickedGroup is null ? "any" : NameOf(_pickedGroup))}";

        private string ViewText => string.Create(CultureInfo.InvariantCulture, $"{(Zoomed ? _viewStart : 0.0):0.000} + {ViewLength:0.000} ms");
        private bool Zoomed => _viewLength > 0.0;
        private double ViewLength => Math.Max(Zoomed ? _viewLength : _shownLength, 0.001);

        private static DispatchProjectSettings Groups => DispatchGraphDriver.Of(DispatchGraphs.InUse)?.Draft ?? _noGroups;

        private static string Milliseconds(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture) + " ms";

        private static string NameOf(string group) => group.Length == 0 ? EngineName : group == OtherGroup ? OtherName : group;

        private static bool IsParallel(string group) => Groups.Find(group) is { Parallel: true };

        private static Color32 ColorOf(string group) => Groups.Find(group) is { } found ? DispatchGraphPanel.TileOf(found) : group == OtherGroup ? OtherBar : EngineBar;

        private Color32 Shown(Color32 color, string group) => _pickedGroup is null || _pickedGroup == group ? color : new Color32(color.r, color.g, color.b, (byte)(color.a / 4));

        public void SetWhole(bool whole)
        {
            if (Whole == whole)
                return;
            Whole = whole;
            _shownLength = 0.0;
            ShowAll();
            _samples.Clear();
            FindRange();
        }

        public void ShowAll() => (_viewStart, _viewLength) = (0.0, 0.0);

        // live: the game runs and is measured; otherwise the last frame stays. Returns whether to stay live: zooming in
        // holds the frame.
        public bool Draw(bool live)
        {
            if (live)
            {
                FrameTimesView.KeepOn(true);
                Read();
            }
            DrawTools(live);
            Vector2 avail = Gui.AvailableSize;
            float rows = LanesHeight;
            bool stay = live;
            if (avail.x < SideBySideWidth)
            {
                using var column = Gui.ScrollArea("##frame_lanes", default);
                if (column.IsOpen)
                {
                    stay = DrawLanes(MathF.Max(Gui.AvailableSize.x, 160.0f), rows, live);
                    if (_bars.Count > 0)
                        DrawGroups(MathF.Max(Gui.AvailableSize.x, 160.0f));
                }
                return stay;
            }
            using var row = Gui.ScrollArea("##frame_threads_row", avail, ScrollAreaFlags.Horizontal | ScrollAreaFlags.NoScrollbars);
            if (!row.IsOpen)
                return stay;
            float lanesWidth = avail.x - GroupsWidth - GroupsMargin;
            using (var area = Gui.ScrollArea("##frame_lanes", new Vector2(lanesWidth, avail.y)))
                if (area.IsOpen)
                    stay = DrawLanes(MathF.Max(Gui.AvailableSize.x, 160.0f), rows, live);
            using (var side = Gui.ScrollArea("##frame_groups", new Vector2(GroupsWidth, avail.y)))
                if (side.IsOpen && _bars.Count > 0)
                    DrawGroups(MathF.Max(Gui.AvailableSize.x, 160.0f));
            return stay;
        }

        private float LanesHeight => (BusyTime ? 0.0f : OverviewHeight + (_tracks + 1) * LaneHeight) + _lanes.Count * LaneHeight + AxisHeight;

        private void DrawTools(bool live)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
            using var canvas = Gui.Canvas("##frame_threads_tools", new Vector2(width, ToolRow + 6.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, ToolRow + 6.0f), Style.Color(StyleColor.ToolbarBg));
            float x = 6.0f;
            bool Button(string id, string label, float buttonWidth, string tooltip, bool on, bool enabled, ToggleDot dot)
            {
                bool clicked = ToggleButton.Draw(draw, id, Rect.FromXYWH(x, 2.0f, buttonWidth, ToolRow), Icon.None, null, label, null, tooltip, on, enabled, dot).Clicked();
                x += buttonWidth;
                return clicked && enabled;
            }
            draw.RectFilled(Rect.FromXYWH(x - 1.0f, 1.0f, 188.0f, ToolRow + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            if (Button("##order", "Frame Order", 98.0f, "When each thread worked, and for which group", !BusyTime, true, ToggleDot.Radio))
                BusyTime = false;
            if (Button("##busy", "Busy Time", 88.0f, "How much of the frame each thread worked, by group", BusyTime, true, ToggleDot.Radio))
                BusyTime = true;
            x += 10.0f;
            if (Button("##whole", "Whole Frame", 106.0f, "Also show input, module updates and rendering", Whole, true, ToggleDot.Check))
                SetWhole(!Whole);
            x += 6.0f;
            if (Button("##fit", "Fit Frame", 76.0f, "Show the whole width again (double-click the bars). The wheel zooms at the cursor, dragging or Shift + wheel moves sideways", false, Zoomed && !BusyTime, ToggleDot.None))
                ShowAll();
            if (_bars.Count == 0)
                return;
            float y = MathF.Round((ToolRow + 4.0f - Gui.MeasureText("A").y) * 0.5f);
            if (Zoomed && !BusyTime)
                draw.Text(new Vector2(x + 6.0f, y), Style.Color(StyleColor.TextDim), string.Create(CultureInfo.InvariantCulture, $"{_shownLength / ViewLength:0.0}x"));
            x += 52.0f;
            string wall = $"{(live ? "This frame" : "Last game frame")} {Milliseconds(_rangeEnd - _rangeStart)}";
            string serial = $"One after another {Milliseconds(_oneAfterAnother)}";
            float right = width - Gui.MeasureText(serial).x - 8.0f;
            float first = right - Gui.MeasureText(wall).x - 16.0f;
            if (first < x)
                return;
            draw.Text(new Vector2(first, y), Style.Color(StyleColor.Text), wall);
            draw.Text(new Vector2(right, y), Style.Color(StyleColor.TextDim), serial);
        }

        private bool DrawLanes(float width, float height, bool live)
        {
            using var canvas = Gui.Canvas("##frame_lane_canvas", new Vector2(width, height));
            Painter draw = canvas.Draw;
            if (_bars.Count == 0)
            {
                draw.Text(new Vector2(6.0f, 6.0f), Style.Color(StyleColor.TextDim), live ? "Measuring the first frames..." : PlayMode.State == PlayState.Playing ? "Turn Live on to measure your game." : "Press Play to see what each thread does while your game runs.");
                return live;
            }
            uint[] lanes = _lanes.ToArray();
            float span = MathF.Max(width - LaneLabel - ShareWidth, 40.0f);
            float lanesTop = height - AxisHeight - lanes.Length * LaneHeight;
            float mouseX = -1.0f;
            float mouseY = -1.0f;
            Vector2 at = Gui.MousePosition;
            if (!BusyTime && (_pressed || at.x >= LaneLabel && at.x <= LaneLabel + span))
            {
                CanvasInput input = canvas.ReadInput();
                if (Zoom(input, span))
                    live = false;
                if (input.Hovered)
                    (mouseX, mouseY) = (input.MousePosition.x, input.MousePosition.y);
                Drag(input, span, lanes, lanesTop);
            }
            else
                _pressed = false;
            DrawRows(draw, lanes, width, lanesTop);
            if (BusyTime)
                DrawShares(draw, lanes, lanesTop, span);
            else
                DrawOrder(draw, lanes, lanesTop, span, mouseX, mouseY);
            return live;
        }

        // Whether it zoomed in from the whole frame.
        private bool Zoom(CanvasInput input, float span)
        {
            bool sideways = (Gui.KeyModifiers & KeyModifiers.Shift) != 0;
            float pan = input.WheelX + (sideways ? input.Wheel : 0.0f);
            if (pan != 0.0f && Zoomed)
                Pan(-pan * WheelPan * _viewLength);
            if (sideways || input.Wheel == 0.0f)
                return false;
            bool before = Zoomed;
            ZoomAt(Math.Clamp((input.MousePosition.x - LaneLabel) / span, 0.0f, 1.0f), input.Wheel);
            return Zoomed && !before;
        }

        // The time at the given part of the width stays where it is.
        private void ZoomAt(double part, double steps)
        {
            double length = ViewLength;
            double fixedAt = (Zoomed ? _viewStart : 0.0) + part * length;
            double wanted = Math.Max(length * Math.Pow(ZoomStep, -steps), Math.Min(ShortestView, _shownLength));
            if (wanted >= _shownLength * 0.999)
            {
                ShowAll();
                return;
            }
            (_viewStart, _viewLength) = (fixedAt - part * wanted, wanted);
            Pan(0.0);
        }

        private void Pan(double ms) => _viewStart = Math.Clamp(_viewStart + ms, 0.0, Math.Max(_shownLength - _viewLength, 0.0));

        private void Drag(CanvasInput input, float span, uint[] lanes, float lanesTop)
        {
            if (input.Has(CanvasInputFlags.LeftPressed))
                (_pressed, _dragged, _pressX) = (true, false, input.MousePosition.x);
            if (!_pressed)
                return;
            if (input.Has(CanvasInputFlags.LeftDoubleClicked))
                ShowAll();
            float moved = input.MousePosition.x - _pressX;
            if (_dragged || MathF.Abs(moved) > DragStart)
            {
                _dragged = true;
                _pressX = input.MousePosition.x;
                if (Zoomed)
                    Pan(-moved / span * _viewLength);
            }
            if (!input.Has(CanvasInputFlags.LeftReleased) && (input.Has(CanvasInputFlags.LeftDown) || input.Has(CanvasInputFlags.LeftPressed)))
                return;
            _pressed = false;
            if (_dragged)
                return;
            float x = input.MousePosition.x;
            float y = input.MousePosition.y;
            if (StretchAt(x, y, span) is { } stretch)
            {
                PickGroup(stretch.Group);
                return;
            }
            ThreadBar? bar = BarAt(x, y, span, lanes, lanesTop);
            _picked = bar is null || bar.Name == _picked ? null : bar.Name;
        }

        private void PickGroup(string group) => _pickedGroup = _pickedGroup == group ? null : group;

        private float At(double ms, float span) => LaneLabel + (float)((ms - _rangeStart - (Zoomed ? _viewStart : 0.0)) / ViewLength * span);

        // Where a time range shows, cut to the view. False when it doesn't.
        private bool Place(double start, double end, float span, out float x0, out float x1)
        {
            x0 = MathF.Max(At(Math.Max(start, _rangeStart), span), LaneLabel);
            x1 = MathF.Min(MathF.Max(At(Math.Min(end, _rangeEnd), span), x0 + 1.5f), LaneLabel + span);
            return end >= _rangeStart && start <= _rangeEnd && At(end, span) >= LaneLabel && x0 < LaneLabel + span;
        }

        private static float TrackTop(int track) => OverviewHeight + (1 + track) * LaneHeight;

        private Rect RectOf(ThreadBar bar, uint[] lanes, float lanesTop, float x0, float x1)
        {
            float inset = bar.Inside ? 5.0f : 2.0f;
            float top = bar.Stage ? OverviewHeight : lanesTop + Array.IndexOf(lanes, bar.Lane) * LaneHeight;
            return Rect.FromXYWH(x0, top + inset, x1 - x0, LaneHeight - inset * 2.0f);
        }

        private ThreadBar? BarAt(float x, float y, float span, uint[] lanes, float lanesTop)
        {
            ThreadBar? under = null;
            foreach (ThreadBar bar in _bars)
                if (Place(bar.Start, bar.End, span, out float x0, out float x1) && x >= x0 - 1.0f && x <= x1 + 1.0f
                    && RectOf(bar, lanes, lanesTop, x0, x1) is var rect && y >= rect.min.y && y <= rect.max.y)
                    under = bar;
            return under;
        }

        private GroupStretch? StretchAt(float x, float y, float span) => _stretches.Find(s => y >= TrackTop(s.Track) && y < TrackTop(s.Track) + LaneHeight
            && Place(s.Start, s.End, span, out float x0, out float x1) && x >= x0 && x <= x1);

        private void DrawRows(Painter draw, uint[] lanes, float width, float lanesTop)
        {
            float textY = MathF.Round((LaneHeight - Gui.MeasureText("A").y) * 0.5f);
            Color32 dim = Style.Color(StyleColor.TextDim);
            if (!BusyTime)
            {
                draw.Text(new Vector2(6.0f, OverviewHeight + textY), dim, "Frame");
                draw.Text(new Vector2(6.0f, TrackTop(0) + textY), dim, "Groups");
            }
            for (int i = 0; i < lanes.Length; i++)
            {
                float y = lanesTop + i * LaneHeight;
                if (i % 2 == 0)
                    draw.RectFilled(Rect.FromXYWH(0.0f, y, width, LaneHeight), new Color32(255, 255, 255, 6));
                draw.Text(new Vector2(6.0f, y + textY), dim, lanes[i] == 0 ? "Main Thread" : $"Worker {lanes[i]}");
                string share = Percent(_laneBusy.GetValueOrDefault(lanes[i]) / (_rangeEnd - _rangeStart));
                draw.Text(new Vector2(width - 6.0f - Gui.MeasureText(share).x, y + textY), dim, share);
            }
        }

        private void DrawShares(Painter draw, uint[] lanes, float lanesTop, float span)
        {
            float textY = MathF.Round((LaneHeight - Gui.MeasureText("A").y) * 0.5f);
            float bottom = lanesTop + lanes.Length * LaneHeight;
            for (int i = 0; i <= 4; i++)
            {
                float x = LaneLabel + span * i / 4.0f;
                draw.Line(new Vector2(x, lanesTop), new Vector2(x, bottom), new Color32(255, 255, 255, 16));
                draw.Text(new Vector2(x + 2.0f, bottom + 1.0f), Style.Color(StyleColor.TextDim), Percent(i / 4.0));
            }
            for (int i = 0; i < lanes.Length; i++)
            {
                float x = LaneLabel;
                foreach (GroupUse use in _uses)
                {
                    float length = (float)(use.Lanes.GetValueOrDefault(lanes[i]) / (_rangeEnd - _rangeStart)) * span;
                    if (length < 0.5f)
                        continue;
                    float y = lanesTop + i * LaneHeight;
                    draw.RectFilled(Rect.FromXYWH(x, y + 2.0f, length, LaneHeight - 4.0f), Shown(ColorOf(use.Group), use.Group), length > 4.0f ? 2.0f : 0.0f);
                    DrawTag(draw, use.Group, x, x + length, y, textY);
                    x += length;
                }
            }
        }

        // A group's name at the left of its bars, with a P in front while it is Parallel. Returns where the text ends.
        private float DrawTag(Painter draw, string group, float x0, float x1, float y, float textY)
        {
            float x = x0 + 4.0f;
            if (IsParallel(group) && x1 - x0 > MarkWidth + 4.0f)
            {
                draw.RectFilled(Rect.FromXYWH(x0 + 2.0f, y + 3.0f, MarkWidth, LaneHeight - 6.0f), MarkBg, 2.0f);
                draw.Text(new Vector2(x0 + 2.0f + (MarkWidth - Gui.MeasureText("P").x) * 0.5f, y + textY), Shown(ParallelColor, group), "P");
                x += MarkWidth + 1.0f;
            }
            string name = NameOf(group);
            float width = Gui.MeasureText(name).x;
            if (x + width + 3.0f > x1)
                return x;
            draw.Text(new Vector2(x, y + textY), Shown(Style.Color(StyleColor.Text), group), name);
            return x + width + 8.0f;
        }

        private void DrawOrder(Painter draw, uint[] lanes, float lanesTop, float span, float mouseX, float mouseY)
        {
            float textY = MathF.Round((LaneHeight - Gui.MeasureText("A").y) * 0.5f);
            float bottom = lanesTop + lanes.Length * LaneHeight;
            Color32 dim = Style.Color(StyleColor.TextDim);
            DrawOverview(draw, span);
            DrawAxis(draw, span, bottom);

            draw.PushClip(new Rect(new Vector2(LaneLabel, OverviewHeight), new Vector2(LaneLabel + span, bottom)));
            _tagEnds.Clear();
            foreach (GroupStretch stretch in _stretches)
            {
                if (!Place(stretch.Start, stretch.End, span, out float x0, out float x1))
                    continue;
                float y = TrackTop(stretch.Track);
                draw.RectFilled(Rect.FromXYWH(x0, y + 2.0f, x1 - x0, LaneHeight - 4.0f), Shown(ColorOf(stretch.Group), stretch.Group), x1 - x0 > 4.0f ? 2.0f : 0.0f);
                float end = DrawTag(draw, stretch.Group, x0, x1, y, textY);
                string threads = stretch.Lanes.Count > 1 ? $"{stretch.Lanes.Count} threads" : stretch.Lanes.ContainsKey(0) ? "main thread" : "1 worker";
                if (end + Gui.MeasureText(threads).x + 4.0f < x1)
                    draw.Text(new Vector2(end, y + textY), Shown(dim, stretch.Group), threads);
                if (IsParallel(stretch.Group))
                    draw.RectFilled(Rect.FromXYWH(x0, lanesTop, x1 - x0, bottom - lanesTop), Shown(ParallelTint, stretch.Group));
            }
            foreach (ThreadBar bar in _bars)
            {
                if (!Place(bar.Start, bar.End, span, out float x0, out float x1))
                    continue;
                Rect rect = RectOf(bar, lanes, lanesTop, x0, x1);
                draw.RectFilled(rect, bar.Stage ? StageBar : Shown(ColorOf(bar.Group), bar.Group), x1 - x0 > 4.0f ? 2.0f : 0.0f);
                if (x1 - x0 > 5.0f)
                    draw.Rect(rect, _picked is not null && bar.Name == _picked ? Style.Color(StyleColor.Text) : new Color32(0, 0, 0, 70), 2.0f);
            }
            foreach (GroupStretch stretch in _stretches)
                foreach ((uint lane, (double start, double end)) in stretch.Lanes)
                    if (stretch.Group.Length > 0 && Place(start, end, span, out float x0, out float x1))
                        _tagEnds[(stretch, lane)] = DrawTag(draw, stretch.Group, x0, x1, lanesTop + Array.IndexOf(lanes, lane) * LaneHeight, textY);
            for (int i = 0; i < _bars.Count; i++)
                DrawName(draw, i, lanes, lanesTop, span, textY);
            foreach (GroupStretch stretch in _stretches)
                if (IsParallel(stretch.Group) && Place(stretch.Start, stretch.End, span, out float x0, out float x1))
                    draw.Rect(Rect.FromXYWH(x0, TrackTop(stretch.Track) + 1.0f, x1 - x0, bottom - TrackTop(stretch.Track) - 2.0f), Shown(ParallelColor, stretch.Group), 2.0f);
            draw.PopClip();
            if (mouseX >= LaneLabel && mouseX <= LaneLabel + span && !_dragged)
                DrawCursor(draw, lanes, lanesTop, span, bottom, mouseX, mouseY);
        }

        private void DrawName(Painter draw, int index, uint[] lanes, float lanesTop, float span, float textY)
        {
            ThreadBar bar = _bars[index];
            if (!Place(bar.Start, bar.End, span, out float x0, out float x1) || x1 - x0 < 14.0f)
                return;
            float from = x0 + 4.0f;
            if (bar.Stretch is { } stretch && _tagEnds.TryGetValue((stretch, bar.Lane), out float tagEnd) && tagEnd > x0)
                from = MathF.Max(from, tagEnd);
            float to = x1 - 4.0f;
            for (int i = index + 1; !bar.Inside && i < _bars.Count && _bars[i].Inside && _bars[i].Lane == bar.Lane; i++)
                if (Place(_bars[i].Start, _bars[i].End, span, out float inner0, out float inner1) && inner1 > from)
                {
                    to = MathF.Min(to, inner0 - 3.0f);
                    break;
                }
            string text = FramePanel.Fit(bar.Name, to - from);
            if (text.Length > 0)
                draw.Text(new Vector2(from, (bar.Stage ? OverviewHeight : lanesTop + Array.IndexOf(lanes, bar.Lane) * LaneHeight) + textY),
                    bar.Stage ? Style.Color(StyleColor.TextDim) : Shown(new Color32(226, 226, 226, 215), bar.Group), text);
        }

        // The whole frame in a thin strip, with the zoomed part framed.
        private void DrawOverview(Painter draw, float span)
        {
            const float Height = OverviewHeight - 6.0f;
            float Overall(double ms) => LaneLabel + (float)(ms / Math.Max(_shownLength, 0.001)) * span;
            draw.RectFilled(Rect.FromXYWH(LaneLabel, 2.0f, span, Height), new Color32(0, 0, 0, 60));
            foreach (GroupStretch stretch in _stretches)
                draw.RectFilled(new Rect(new Vector2(Overall(stretch.Start - _rangeStart), 2.0f), new Vector2(MathF.Max(Overall(stretch.End - _rangeStart), Overall(stretch.Start - _rangeStart) + 1.0f), 2.0f + Height)),
                    Shown(ColorOf(stretch.Group), stretch.Group));
            if (!Zoomed)
                return;
            float from = Overall(_viewStart);
            float to = MathF.Max(Overall(_viewStart + _viewLength), from + 3.0f);
            Color32 shade = new(20, 20, 20, 170);
            draw.RectFilled(Rect.FromXYWH(LaneLabel, 2.0f, from - LaneLabel, Height), shade);
            draw.RectFilled(Rect.FromXYWH(to, 2.0f, MathF.Max(LaneLabel + span - to, 0.0f), Height), shade);
            draw.Rect(Rect.FromXYWH(from, 1.0f, to - from, Height + 2.0f), Style.Color(StyleColor.Text));
        }

        private void DrawAxis(Painter draw, float span, float bottom)
        {
            double tick = Tick(ViewLength, span);
            double start = Zoomed ? _viewStart : 0.0;
            string format = tick < 0.01 ? "0.000" : tick < 0.1 ? "0.00" : tick < 1.0 ? "0.0" : "0";
            for (long i = (long)Math.Ceiling(start / tick - 1e-6); i * tick <= start + ViewLength; i++)
            {
                float x = At(_rangeStart + i * tick, span);
                draw.Line(new Vector2(x, OverviewHeight), new Vector2(x, bottom), new Color32(255, 255, 255, 16));
                string label = (i * tick).ToString(format, CultureInfo.InvariantCulture) + " ms";
                if (x + Gui.MeasureText(label).x < LaneLabel + span + ShareWidth)
                    draw.Text(new Vector2(x + 2.0f, bottom + 1.0f), Style.Color(StyleColor.TextDim), label);
            }
        }

        private void DrawCursor(Painter draw, uint[] lanes, float lanesTop, float span, float bottom, float x, float y)
        {
            draw.Line(new Vector2(x, OverviewHeight), new Vector2(x, bottom), new Color32(232, 238, 250, 150));
            string time = ((Zoomed ? _viewStart : 0.0) + (x - LaneLabel) / span * ViewLength).ToString("0.000", CultureInfo.InvariantCulture) + " ms";
            float width = Gui.MeasureText(time).x + 8.0f;
            float left = MathF.Min(x, LaneLabel + span + ShareWidth - width);
            draw.RectFilled(Rect.FromXYWH(left, bottom + 1.0f, width, AxisHeight - 2.0f), new Color32(20, 20, 20, 255), 2.0f);
            draw.Text(new Vector2(left + 4.0f, bottom + 1.0f), Style.Color(StyleColor.Text), time);
            if (StretchAt(x, y, span) is { } stretch)
                Gui.Tooltip($"{NameOf(stretch.Group)}: {Milliseconds(stretch.End - stretch.Start)} on {(stretch.Lanes.Count == 1 ? "1 thread" : $"{stretch.Lanes.Count} threads")}"
                    + (IsParallel(stretch.Group) ? "\nParallel" : string.Empty) + "\nClick to highlight the group");
            else if (BarAt(x, y, span, lanes, lanesTop) is { } under)
            {
                ThreadBar[] same = _bars.Where(b => b.Name == under.Name && b.Stage == under.Stage).ToArray();
                Gui.Tooltip($"{under.Name}: {(under.End - under.Start).ToString("0.000", CultureInfo.InvariantCulture)} ms"
                    + (same.Length > 1 ? $"\n{Milliseconds(same.Sum(b => b.End - b.Start))} in {same.Length} parts" : string.Empty)
                    + (under.Group == OtherGroup ? "\nTime on the main thread that isn't measured step by step" : under.Group.Length > 0 ? $"\nGroup {under.Group}{(IsParallel(under.Group) ? ", Parallel" : string.Empty)}" : string.Empty));
            }
        }

        private static double Tick(double length, float width)
        {
            double wanted = length / Math.Max(width / 90.0f, 1.0f);
            double tick = 0.001;
            while (tick < wanted)
                tick *= tick * 2.0 >= wanted ? 2.0 : tick * 5.0 >= wanted ? 5.0 : 10.0;
            return tick;
        }

        private void Read()
        {
            _spansMs = FrameTimings.ReadSpans(_spans);
            if (_spans.Count == 0)
                return;
            FindRest();
            AddToHistory(_spansMs);
            long now = Environment.TickCount64;
            if (now - _readAt < ReadMilliseconds)
                return;
            _readAt = now;
            Build();
        }

        // Shows the frame read last: when play is paused the next one no longer ran the game.
        public void Hold()
        {
            if (_spans.Count > 0)
                Build();
            _stepReads = 0;
        }

        // Shows the frame a single step ran. It is one of the next two that are read, the one with more work.
        public void ShowStep() => (_stepReads, _stepSpans) = (2, 0);

        // Every frame while play is paused, so a single step is measured.
        public void WaitForStep()
        {
            FrameTimesView.KeepOn(true);
            if (_stepReads == 0)
                return;
            --_stepReads;
            _spansMs = FrameTimings.ReadSpans(_spans);
            if (_spans.Count <= _stepSpans)
                return;
            FindRest();
            _stepSpans = _spans.Count;
            Build();
        }

        // The main thread's time in the stages around the game's that no step covers: the editor's interface, rendering.
        // The wait for the GPU ends the Render stage and doesn't count.
        private void FindRest()
        {
            _rest.Clear();
            double wait = RenderStats.TryGet(out RenderStats stats) ? stats.FrameWaitMs : 0.0;
            FrameTimeSpan stage = default;
            double from = 0.0;
            void Add(double to)
            {
                if (stage.Id != 0 && to - from >= ShortestRest)
                    _rest.Add(new FrameTimeSpan(stage.Id, 0, from, to));
            }
            foreach (FrameTimeSpan span in _spans)
            {
                if (span.Lane != 0)
                    break;
                if (_stages.TryGetValue(span.Id, out string? name))
                {
                    Add(stage.EndMs);
                    bool around = name is not (FirstStage or LastStage or "Fixed Steps" or "After Physics");
                    double end = name == RenderStage ? Math.Max(span.EndMs - wait, span.StartMs) : span.EndMs;
                    (stage, from) = (around ? new FrameTimeSpan(span.Id, 0, span.StartMs, end) : default, span.StartMs);
                }
                else if (stage.Id != 0 && span.StartMs < stage.EndMs)
                {
                    Add(span.StartMs);
                    from = Math.Max(from, span.EndMs);
                }
            }
            Add(stage.EndMs);
        }

        private void Build()
        {
            FrameTimings.Read(_times);
            _frameMs = _spansMs;
            Dictionary<uint, FrameTime> steps = _times.ToDictionary(t => t.Id);
            Dictionary<string, DispatchFunction> functions = new(StringComparer.Ordinal);
            foreach (DispatchFunction function in DispatchFunctions.All(Groups))
                functions.TryAdd(function.Name, function);
            string GroupOf(FrameTime step) => functions.TryGetValue(step.Name, out DispatchFunction? function) ? function.Group : string.Empty;
            FindSteps(GroupOf);
            _bars.Clear();
            uint lane = 0;
            double until = -1.0;
            foreach (FrameTimeSpan span in _spans)
            {
                if (!steps.TryGetValue(span.Id, out FrameTime step))
                    continue;
                if (span.Lane != lane)
                    (lane, until) = (span.Lane, -1.0);
                bool stage = step.Kind == FrameTimeKind.Stage;
                bool inside = !stage && span.EndMs <= until;
                if (!stage && !inside)
                    until = span.EndMs;
                _bars.Add(new ThreadBar(step.Name, span.Lane, span.StartMs, span.EndMs, stage ? string.Empty : GroupOf(step), stage, inside));
                _lanes.Add(span.Lane);
            }
            foreach (FrameTimeSpan rest in _rest)
                _bars.Add(new ThreadBar(steps.TryGetValue(rest.Id, out FrameTime stage) ? stage.Name : OtherName, 0, rest.StartMs, rest.EndMs, OtherGroup, false, false));
            List<ThreadBar> sorted = _bars.OrderBy(b => b.Lane).ThenBy(b => b.Start).ThenByDescending(b => b.End).ToList();
            _bars.Clear();
            _bars.AddRange(sorted);
            FindRange();
        }

        // The part of the frame that is shown, and how long it would take on one thread: the time when several threads work
        // counts once for each of them.
        private void FindRange()
        {
            ThreadBar? first = _bars.Find(b => b.Stage && b.Name == FirstStage);
            ThreadBar? last = _bars.Find(b => b.Stage && b.Name == LastStage);
            bool part = !Whole && first is not null && last is not null;
            _rangeStart = part ? first!.Start : 0.0;
            _rangeEnd = Math.Max(part ? last!.End : _frameMs, _rangeStart + 0.001);
            FindScale();
            double worked = 0.0;
            double covered = 0.0;
            double until = _rangeStart;
            List<ThreadBar> inOrder = _bars.Where(b => !b.Stage && !b.Inside && b.End > _rangeStart && b.Start < _rangeEnd).OrderBy(b => b.Start).ToList();
            foreach (ThreadBar bar in inOrder)
            {
                (double start, double end) = Cut(bar);
                worked += end - start;
                covered += Math.Max(end - Math.Max(start, until), 0.0);
                until = Math.Max(until, end);
            }
            _oneAfterAnother = _rangeEnd - _rangeStart + worked - covered;
            FindStretches(inOrder);
            FindUse(inOrder);
        }

        private (double Start, double End) Cut(ThreadBar bar) => (Math.Max(bar.Start, _rangeStart), Math.Min(bar.End, _rangeEnd));

        // A group's stretch goes on until another group starts, or longer while its own bars overlap.
        private void FindStretches(List<ThreadBar> inOrder)
        {
            _stretches.Clear();
            foreach (ThreadBar bar in _bars)
                bar.Stretch = null;
            GroupStretch? latest = null;
            foreach (ThreadBar bar in inOrder)
            {
                (double start, double end) = Cut(bar);
                GroupStretch? stretch = latest?.Group == bar.Group ? latest : _stretches.FindLast(s => s.Group == bar.Group && s.End > start);
                if (stretch is null)
                    _stretches.Add(stretch = new GroupStretch { Group = bar.Group, Start = start, End = end });
                stretch.End = Math.Max(stretch.End, end);
                stretch.Lanes[bar.Lane] = stretch.Lanes.TryGetValue(bar.Lane, out var lane) ? (lane.Start, Math.Max(lane.End, end)) : (start, end);
                bar.Stretch = latest = stretch;
            }
            const double Touching = 0.002;
            List<double> ends = new();
            foreach (GroupStretch stretch in _stretches)
            {
                stretch.Track = ends.FindIndex(e => e <= stretch.Start + Touching);
                if (stretch.Track < 0)
                {
                    stretch.Track = ends.Count;
                    ends.Add(0.0);
                }
                ends[stretch.Track] = stretch.End;
            }
            _tracks = Math.Max(ends.Count, 1);
        }

        // A round length for the axis. It grows at once, and shrinks to the longest of several shorter frames.
        private void FindScale()
        {
            double wanted = RoundLength(_rangeEnd - _rangeStart);
            if (wanted == _shownLength)
                (_shorterReads, _shorterLength) = (0, 0.0);
            else if (wanted > _shownLength || ++_shorterReads >= ReadsToShrink)
                (_shownLength, _shorterReads, _shorterLength) = (Math.Max(wanted, _shorterLength), 0, 0.0);
            else
                _shorterLength = Math.Max(_shorterLength, wanted);
            if (_viewLength >= _shownLength)
                ShowAll();
            else
                Pan(0.0);
        }

        private static double RoundLength(double length)
        {
            double power = Math.Pow(10.0, Math.Floor(Math.Log10(length)));
            return _niceLengths.Select(n => n * power).First(n => n >= length || n >= power * 10.0);
        }
    }
}
