// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Frame panel's Timeline: the last measured frame, a row per thread and a bar per run of a function or an engine
    // system. Functions have the colour of their group in the Dispatch Graph in use.
    internal sealed class FrameTimelineView
    {
        private const float LaneHeight = 22.0f;
        private const float LaneLabel = 96.0f;
        private const float AxisHeight = 18.0f;
        private const float ToolRow = 22.0f;
        private const long ReadMilliseconds = 400;
        private const int ReadsToShrink = 10;
        private const string FirstStage = "Actor Updates";
        private const string LastStage = "Before Render";
        private static readonly Color32 EngineBar = new(70, 96, 127, 255);
        private static readonly Color32 StageBar = new(58, 62, 70, 255);
        private static readonly double[] _niceLengths = { 1.0, 1.25, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0, 10.0 };
        private static readonly DispatchProjectSettings _noGroups = new();

        // Group: null for the engine's own steps.
        private sealed record TimelineBar(string Name, uint Lane, double Start, double End, string? Group, bool Stage, bool Inside);

        private readonly List<FrameTime> _times = new();
        private readonly List<FrameTimeSpan> _spans = new();
        private readonly List<TimelineBar> _bars = new();
        private readonly SortedSet<uint> _lanes = new() { 0 };
        private long _readAt;
        private double _rangeStart;
        private double _rangeEnd = 1.0;
        private double _frameMs;
        private double _oneAfterAnother;
        private double _shownLength;
        private double _shorterLength;
        private int _shorterReads;
        private string? _picked;

        // Also the parts of the frame before and after the project's functions.
        public bool Whole { get; private set; }

        public string Summary => $"{_bars.Count} bars, {_lanes.Count} threads, {Milliseconds(_rangeEnd - _rangeStart)} against {Milliseconds(_oneAfterAnother)}, axis {Milliseconds(_shownLength)}, whole {Whole}";

        private static DispatchProjectSettings Groups => DispatchGraphDriver.Of(DispatchGraphs.InUse)?.Draft ?? _noGroups;

        private static string Milliseconds(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture) + " ms";

        public void SetWhole(bool whole)
        {
            if (Whole == whole)
                return;
            Whole = whole;
            _shownLength = 0.0;
            FindRange();
        }

        public void Draw(bool live)
        {
            if (live)
            {
                FrameTimesView.KeepOn(true);
                Read();
            }
            DrawTools();
            float needs = (_lanes.Count + 1) * LaneHeight + AxisHeight;
            using var area = Gui.ScrollArea("##frame_lanes", default);
            if (area.IsOpen)
                DrawLanes(MathF.Max(Gui.AvailableSize.x, 160.0f), needs, live);
        }

        private void DrawTools()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
            using var canvas = Gui.Canvas("##frame_timeline_tools", new Vector2(width, ToolRow + 6.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, ToolRow + 6.0f), Style.Color(StyleColor.ToolbarBg));
            if (ToggleButton.Draw(draw, "##whole", Rect.FromXYWH(6.0f, 2.0f, 110.0f, ToolRow), Icon.None, null, "Whole Frame", null,
                "Also show input, module updates and rendering", Whole, true, ToggleDot.Check).Clicked())
                SetWhole(!Whole);
            if (_bars.Count == 0)
                return;
            string wall = $"This frame {Milliseconds(_rangeEnd - _rangeStart)}";
            string serial = $"One after another {Milliseconds(_oneAfterAnother)}";
            float y = MathF.Round((ToolRow + 4.0f - Gui.MeasureText("A").y) * 0.5f);
            float x = width - Gui.MeasureText(serial).x - 8.0f;
            float first = x - Gui.MeasureText(wall).x - 16.0f;
            if (first < 124.0f)
                return;
            draw.Text(new Vector2(first, y), Style.Color(StyleColor.Text), wall);
            draw.Text(new Vector2(x, y), Style.Color(StyleColor.TextDim), serial);
        }

        private void DrawLanes(float width, float height, bool live)
        {
            using var canvas = Gui.Canvas("##frame_lane_canvas", new Vector2(width, height));
            Painter draw = canvas.Draw;
            if (_bars.Count == 0)
            {
                draw.Text(new Vector2(6.0f, 6.0f), Style.Color(StyleColor.TextDim), live ? "Measuring the first frames..." : "Paused before the first measurement.");
                return;
            }
            uint[] lanes = _lanes.ToArray();
            float textY = MathF.Round((LaneHeight - Gui.MeasureText("A").y) * 0.5f);
            float span = MathF.Max(width - LaneLabel - 8.0f, 40.0f);
            double length = Math.Max(_shownLength, 0.001);
            float At(double ms) => LaneLabel + (float)((ms - _rangeStart) / length) * span;
            for (int i = 0; i <= lanes.Length; i++)
            {
                if (i % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, i * LaneHeight, width, LaneHeight), new Color32(255, 255, 255, 6));
                draw.Text(new Vector2(6.0f, i * LaneHeight + textY), Style.Color(StyleColor.TextDim), i == 0 ? "Frame" : lanes[i - 1] == 0 ? "Main Thread" : $"Worker {lanes[i - 1]}");
            }
            float bottom = (lanes.Length + 1) * LaneHeight;
            double tick = Tick(length, span);
            for (double t = 0.0; t <= length; t += tick)
            {
                float x = At(_rangeStart + t);
                draw.Line(new Vector2(x, 0.0f), new Vector2(x, bottom), new Color32(255, 255, 255, 16));
                string label = t.ToString(tick < 0.1 ? "0.00" : tick < 1.0 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";
                if (x + Gui.MeasureText(label).x < width)
                    draw.Text(new Vector2(x + 2.0f, bottom + 1.0f), Style.Color(StyleColor.TextDim), label);
            }

            Result hit = Gui.HitArea("##frame_bars", Rect.FromXYWH(LaneLabel, 0.0f, MathF.Max(width - LaneLabel, 1.0f), bottom));
            Vector2 mouse = hit.Hovered() ? Gui.MousePosition : new Vector2(-1.0f, -1.0f);
            TimelineBar? under = null;
            foreach (TimelineBar bar in _bars)
            {
                if (bar.End < _rangeStart || bar.Start > _rangeEnd)
                    continue;
                int row = bar.Stage ? 0 : Array.IndexOf(lanes, bar.Lane) + 1;
                float x0 = MathF.Max(At(bar.Start), LaneLabel);
                float x1 = MathF.Max(At(Math.Min(bar.End, _rangeEnd)), x0 + 1.5f);
                float inset = bar.Inside ? 5.0f : 2.0f;
                Rect rect = Rect.FromXYWH(x0, row * LaneHeight + inset, x1 - x0, LaneHeight - inset * 2.0f);
                Color32 color = bar.Stage ? StageBar : bar.Group is { } name && Groups.Find(name) is { } group ? DispatchGraphPanel.TileOf(group) : EngineBar;
                draw.RectFilled(rect, color, x1 - x0 > 4.0f ? 2.0f : 0.0f);
                if (x1 - x0 > 5.0f)
                    draw.Rect(rect, _picked is not null && bar.Name == _picked ? Style.Color(StyleColor.Text) : new Color32(0, 0, 0, 70), 2.0f);
                string text = NameHint.Fit(new[] { bar.Name }, x1 - x0 - 8.0f, s => Gui.MeasureText(s).x);
                if (text.Length > 0)
                    draw.Text(new Vector2(x0 + 4.0f, row * LaneHeight + textY), Style.Color(bar.Stage ? StyleColor.TextDim : StyleColor.Text), text);
                if (mouse.x >= x0 - 1.0f && mouse.x <= x1 + 1.0f && mouse.y >= rect.min.y && mouse.y <= rect.max.y)
                    under = bar;
            }
            if (hit.Clicked())
                _picked = under is null || under.Name == _picked ? null : under.Name;
            if (under is null)
                return;
            int runs = _bars.Count(b => b.Name == under.Name && b.Stage == under.Stage);
            double total = _bars.Where(b => b.Name == under.Name && b.Stage == under.Stage).Sum(b => b.End - b.Start);
            Gui.Tooltip($"{under.Name}: {Milliseconds(under.End - under.Start)}"
                + (runs > 1 ? $"\n{Milliseconds(total)} in {runs} parts" : string.Empty)
                + (under.Group is not null ? $"\nGroup {under.Group}" : string.Empty));
        }

        private static double Tick(double length, float width)
        {
            double wanted = length / Math.Max(width / 90.0f, 1.0f);
            double tick = 0.01;
            while (tick < wanted)
                tick *= tick * 2.0 >= wanted ? 2.0 : tick * 5.0 >= wanted ? 5.0 : 10.0;
            return tick;
        }

        private void Read()
        {
            long now = Environment.TickCount64;
            if (now - _readAt < ReadMilliseconds)
                return;
            _readAt = now;
            double frame = FrameTimings.ReadSpans(_spans);
            if (_spans.Count == 0)
                return;
            FrameTimings.Read(_times);
            _frameMs = frame;
            Dictionary<uint, FrameTime> steps = _times.ToDictionary(t => t.Id);
            Dictionary<string, DispatchFunction> functions = new(StringComparer.Ordinal);
            foreach (DispatchFunction function in DispatchFunctions.All(Groups))
                functions.TryAdd(function.Name, function);
            _bars.Clear();
            Dictionary<uint, double> ends = new();
            foreach (FrameTimeSpan span in _spans)
            {
                if (!steps.TryGetValue(span.Id, out FrameTime step))
                    continue;
                bool stage = step.Kind == FrameTimeKind.Stage;
                string? group = !stage && functions.TryGetValue(step.Name, out DispatchFunction? function) ? function.Group : null;
                bool inside = !stage && ends.TryGetValue(span.Lane, out double end) && span.EndMs <= end;
                if (!stage && !inside)
                    ends[span.Lane] = span.EndMs;
                _bars.Add(new TimelineBar(step.Name, span.Lane, span.StartMs, span.EndMs, group, stage, inside));
                _lanes.Add(span.Lane);
            }
            FindRange();
        }

        // The part of the frame that is shown, and how long it would take on one thread: the time when several threads work
        // counts once for each of them.
        private void FindRange()
        {
            TimelineBar? first = _bars.Find(b => b.Stage && b.Name == FirstStage);
            TimelineBar? last = _bars.Find(b => b.Stage && b.Name == LastStage);
            bool part = !Whole && first is not null && last is not null;
            _rangeStart = part ? first!.Start : 0.0;
            _rangeEnd = Math.Max(part ? last!.End : _frameMs, _rangeStart + 0.001);
            FindScale();
            double worked = 0.0;
            double covered = 0.0;
            double until = _rangeStart;
            foreach (TimelineBar bar in _bars.Where(b => !b.Stage && !b.Inside).OrderBy(b => b.Start))
            {
                double start = Math.Max(bar.Start, _rangeStart);
                double end = Math.Min(bar.End, _rangeEnd);
                if (end <= start)
                    continue;
                worked += end - start;
                covered += Math.Max(end - Math.Max(start, until), 0.0);
                until = Math.Max(until, end);
            }
            _oneAfterAnother = _rangeEnd - _rangeStart + worked - covered;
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
        }

        private static double RoundLength(double length)
        {
            double power = Math.Pow(10.0, Math.Floor(Math.Log10(length)));
            return _niceLengths.Select(n => n * power).First(n => n >= length || n >= power * 10.0);
        }
    }
}
