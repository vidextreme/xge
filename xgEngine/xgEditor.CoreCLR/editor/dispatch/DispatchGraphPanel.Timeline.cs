// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The panel's Frame Timeline: the last measured frame, a row per thread and a bar per run of a function. A held frame
    // can be played slowly; the graph shows which groups run at that moment.
    public sealed partial class DispatchGraphPanel
    {
        private const float LaneHeight = 22.0f;
        private const float LaneLabel = 96.0f;
        private const float AxisHeight = 18.0f;
        private const float TimelineHeader = 30.0f;
        private const float TimelineChrome = 76.0f;
        private const long TimelineReadMilliseconds = 400;
        private const float PlaySeconds = 6.0f;
        private const string FirstStage = "Actor Updates";
        private const string LastStage = "Before Render";
        private static readonly Color32 EngineBar = new(70, 96, 127, 255);
        private static readonly Color32 StageBar = new(58, 62, 70, 255);
        private static readonly Color32 PlayheadColor = new(232, 190, 90, 255);

        // Node: the graph node it lights up. Group: null for the engine's own steps.
        private sealed record TimelineBar(string Name, uint Lane, double Start, double End, string? Node, string? Group, bool Stage, bool Inside);

        private readonly List<FrameTimeSpan> _spans = new();
        private readonly List<TimelineBar> _bars = new();
        private readonly SortedSet<uint> _lanes = new() { 0 };
        private bool _timelineOpen;
        private bool _timelineLive = true;
        private bool _timelineWhole;
        private bool _timelinePlaying;
        private long _timelineReadAt;
        private long _playedAt;
        private double _playhead;
        private double _rangeStart;
        private double _rangeEnd = 1.0;
        private double _frameMs;
        private double _oneAfterAnother;

        private float TimelineNeeds(float height) =>
            !_timelineOpen ? TimelineHeader : !InUse ? 110.0f : MathF.Min(TimelineChrome + (_lanes.Count + 1) * LaneHeight + AxisHeight + 4.0f, MathF.Max(height * 0.45f, 150.0f));

        private void DrawTimeline(float height)
        {
            using var card = Gui.Card("##dg_timeline", "Frame Timeline", Icon.Clock, null, AccentIcon, ref _timelineOpen);
            if (!card.IsOpen)
            {
                _timelinePlaying = false;
                return;
            }
            if (!InUse)
            {
                _timelinePlaying = false;
                DrawOpenInUse();
                return;
            }
            FrameTimesView.KeepOn(true);
            ReadTimeline();
            Advance();
            DrawTimelineTools();
            float needs = (_lanes.Count + 1) * LaneHeight + AxisHeight;
            using var area = Gui.ScrollArea("##dg_lanes", new Vector2(0.0f, MathF.Max(MathF.Min(height - TimelineChrome, needs + 4.0f), 60.0f)));
            if (area.IsOpen)
                DrawLanes(MathF.Max(Gui.AvailableSize.x, 160.0f), needs);
        }

        private void DrawTimelineTools()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
            using var canvas = Gui.Canvas("##dg_timeline_tools", new Vector2(width, ToolRow + 4.0f));
            Painter draw = canvas.Draw;
            bool any = _bars.Count > 0;
            if (ToggleButton.Draw(draw, "##live", Rect.FromXYWH(1.0f, 0.0f, 62.0f, ToolRow), Icon.None, null, "Live", null,
                "Show the last measured frame. Off holds the frame shown now", _timelineLive, true, ToggleDot.Check).Clicked())
                SetLive(!_timelineLive);
            if (ToggleButton.Draw(draw, "##play", Rect.FromXYWH(67.0f, 0.0f, 100.0f, ToolRow), _timelinePlaying ? Icon.Pause : Icon.Play, null, _timelinePlaying ? "Pause" : "Play Frame", null,
                "Hold this frame and play it slowly", false, any, ToggleDot.None).Clicked())
                TogglePlay();
            if (ToggleButton.Draw(draw, "##next", Rect.FromXYWH(169.0f, 0.0f, 92.0f, ToolRow), Icon.Step, null, "Next Step", null,
                "Hold this frame and go to the next function that starts", false, any, ToggleDot.None).Clicked())
                NextStep();
            if (ToggleButton.Draw(draw, "##back", Rect.FromXYWH(263.0f, 0.0f, 26.0f, ToolRow), Icon.Undo, null, null, null, "Back to the start", false, any && !_timelineLive, ToggleDot.None).Clicked())
                BackToStart();
            if (ToggleButton.Draw(draw, "##whole", Rect.FromXYWH(293.0f, 0.0f, 104.0f, ToolRow), Icon.None, null, "Whole Frame", null,
                "Also show input, module updates and rendering", _timelineWhole, true, ToggleDot.Check).Clicked())
            {
                _timelineWhole = !_timelineWhole;
                FindRange();
            }
            if (!any)
                return;
            string wall = $"This frame {Milliseconds(_rangeEnd - _rangeStart)}";
            string serial = $"One after another {Milliseconds(_oneAfterAnother)}";
            float y = MathF.Round((ToolRow - Gui.MeasureText("A").y) * 0.5f);
            float x = width - Gui.MeasureText(serial).x - 4.0f;
            float first = x - Gui.MeasureText(wall).x - 16.0f;
            if (first < 405.0f)
                return;
            draw.Text(new Vector2(first, y), Style.Color(StyleColor.Text), wall);
            draw.Text(new Vector2(x, y), Style.Color(StyleColor.TextDim), serial);
        }

        private void DrawLanes(float width, float height)
        {
            using var canvas = Gui.Canvas("##dg_lane_canvas", new Vector2(width, height));
            Painter draw = canvas.Draw;
            if (_bars.Count == 0)
            {
                draw.Text(new Vector2(6.0f, 6.0f), Style.Color(StyleColor.TextDim), "Measuring the first frames...");
                return;
            }
            uint[] lanes = _lanes.ToArray();
            float textY = MathF.Round((LaneHeight - Gui.MeasureText("A").y) * 0.5f);
            float span = MathF.Max(width - LaneLabel - 8.0f, 40.0f);
            double length = Math.Max(_rangeEnd - _rangeStart, 0.001);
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

            Result hit = Gui.HitArea("##dg_bars", Rect.FromXYWH(LaneLabel, 0.0f, MathF.Max(width - LaneLabel, 1.0f), bottom));
            Vector2 mouse = hit.Hovered() ? Gui.MousePosition : new Vector2(-1.0f, -1.0f);
            TimelineBar? under = null;
            string? picked = Selected?.Name;
            foreach (TimelineBar bar in _bars)
            {
                if (bar.End < _rangeStart || bar.Start > _rangeEnd)
                    continue;
                int row = bar.Stage ? 0 : Array.IndexOf(lanes, bar.Lane) + 1;
                float x0 = MathF.Max(At(bar.Start), LaneLabel);
                float x1 = MathF.Max(MathF.Min(At(bar.End), LaneLabel + span), x0 + 1.5f);
                float inset = bar.Inside ? 5.0f : 2.0f;
                Rect rect = Rect.FromXYWH(x0, row * LaneHeight + inset, x1 - x0, LaneHeight - inset * 2.0f);
                Color32 color = bar.Stage ? StageBar : bar.Group is { } name && Draft.Find(name) is { } group ? TileOf(group) : EngineBar;
                draw.RectFilled(rect, color, x1 - x0 > 4.0f ? 2.0f : 0.0f);
                if (x1 - x0 > 5.0f)
                    draw.Rect(rect, picked is not null && bar.Group == picked ? Style.Color(StyleColor.Text) : new Color32(0, 0, 0, 70), 2.0f);
                string text = NameHint.Fit(new[] { bar.Name }, x1 - x0 - 8.0f, s => Gui.MeasureText(s).x);
                if (text.Length > 0)
                    draw.Text(new Vector2(x0 + 4.0f, row * LaneHeight + textY), Style.Color(bar.Stage ? StyleColor.TextDim : StyleColor.Text), text);
                if (mouse.x >= x0 - 1.0f && mouse.x <= x1 + 1.0f && mouse.y >= rect.min.y && mouse.y <= rect.max.y)
                    under = bar;
            }
            if (!_timelineLive)
            {
                float x = At(_playhead);
                draw.Line(new Vector2(x, 0.0f), new Vector2(x, bottom), PlayheadColor, 1.5f);
            }
            if (under is null)
                return;
            int runs = _bars.Count(b => b.Name == under.Name && b.Stage == under.Stage);
            double total = _bars.Where(b => b.Name == under.Name && b.Stage == under.Stage).Sum(b => b.End - b.Start);
            Gui.Tooltip($"{under.Name}: {Milliseconds(under.End - under.Start)}"
                + (runs > 1 ? $"\n{Milliseconds(total)} in {runs} parts" : string.Empty)
                + (under.Group is not null ? $"\nGroup {under.Group}" : string.Empty));
            if (hit.Clicked() && under.Node is { } node)
                _graph.Select(new[] { node });
        }

        private static double Tick(double length, float width)
        {
            double wanted = length / Math.Max(width / 90.0f, 1.0f);
            double tick = 0.01;
            while (tick < wanted)
                tick *= tick * 2.0 >= wanted ? 2.0 : tick * 5.0 >= wanted ? 5.0 : 10.0;
            return tick;
        }

        // ------------------------------------------------------------
        // The frame
        // ------------------------------------------------------------
        private void ReadTimeline()
        {
            long now = Environment.TickCount64;
            if (!_timelineLive || now - _timelineReadAt < TimelineReadMilliseconds)
                return;
            _timelineReadAt = now;
            double frame = FrameTimings.ReadSpans(_spans);
            if (_spans.Count == 0)
                return;
            FrameTimings.Read(_times);
            _frameMs = frame;
            Dictionary<uint, FrameTime> steps = _times.ToDictionary(t => t.Id);
            Dictionary<string, DispatchFunction> functions = new(StringComparer.Ordinal);
            foreach (DispatchFunction function in _functions)
                functions.TryAdd(function.Name, function);
            _bars.Clear();
            Dictionary<uint, double> ends = new();
            foreach (FrameTimeSpan span in _spans)
            {
                if (!steps.TryGetValue(span.Id, out FrameTime step))
                    continue;
                bool stage = step.Kind == FrameTimeKind.Stage;
                string? group = !stage && functions.TryGetValue(step.Name, out DispatchFunction? function) ? function.Group : null;
                string? node = group is not null ? GroupPrefix + group : stage ? step.Name switch { "Frame Start" => StartNode, "Fixed Steps" => FixedNode, LastStage or "Render" => RenderNode, _ => null } : null;
                bool inside = !stage && ends.TryGetValue(span.Lane, out double end) && span.EndMs <= end;
                if (!stage && !inside)
                    ends[span.Lane] = span.EndMs;
                _bars.Add(new TimelineBar(step.Name, span.Lane, span.StartMs, span.EndMs, node, group, stage, inside));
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
            bool part = !_timelineWhole && first is not null && last is not null;
            _rangeStart = part ? first!.Start : 0.0;
            _rangeEnd = Math.Max(part ? last!.End : _frameMs, _rangeStart + 0.001);
            _playhead = Math.Clamp(_playhead, _rangeStart, _rangeEnd);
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

        private void SetLive(bool live)
        {
            _timelineLive = live;
            _timelinePlaying = false;
            _playhead = _rangeStart;
        }

        private void TogglePlay()
        {
            if (_timelineLive)
                SetLive(false);
            if (_playhead >= _rangeEnd)
                _playhead = _rangeStart;
            _timelinePlaying = !_timelinePlaying;
            _playedAt = Environment.TickCount64;
        }

        private void NextStep()
        {
            if (_timelineLive)
                SetLive(false);
            _timelinePlaying = false;
            _playhead = _bars.Where(b => !b.Stage && b.Start > _playhead + 0.001 && b.Start < _rangeEnd).Select(b => b.Start).DefaultIfEmpty(_rangeEnd).Min();
        }

        private void BackToStart()
        {
            _timelinePlaying = false;
            _playhead = _rangeStart;
        }

        private void Advance()
        {
            if (!_timelinePlaying)
                return;
            long now = Environment.TickCount64;
            _playhead += (now - _playedAt) / 1000.0 / PlaySeconds * (_rangeEnd - _rangeStart);
            _playedAt = now;
            if (_playhead < _rangeEnd)
                return;
            _playhead = _rangeEnd;
            _timelinePlaying = false;
        }

        // Which groups run or are done at the playhead of a held frame.
        private void ShowPlayhead()
        {
            if (!_timelineOpen || !InUse || _timelineLive || _playhead <= _rangeStart)
                return;
            foreach (GraphNode node in _graph.Nodes)
            {
                TimelineBar[] bars = _bars.Where(b => b.Node == node.Id && b.Start < _rangeEnd).ToArray();
                if (bars.Length == 0 || bars.Min(b => b.Start) > _playhead)
                    continue;
                double all = bars.Sum(b => b.End - b.Start);
                double done = bars.Sum(b => Math.Clamp(_playhead - b.Start, 0.0, b.End - b.Start));
                bool over = _playhead >= bars.Max(b => b.End);
                node.State = over ? GraphNodeState.Done : GraphNodeState.Running;
                node.Progress = over || all <= 0.0 ? -1.0f : (float)(done / all);
            }
        }

        // ------------------------------------------------------------
        // Race Check
        // ------------------------------------------------------------
        private readonly List<DispatchRace> _races = new();
        private long _racesAt;
        private int _raceChecked;

        private void DrawRaces()
        {
            if (!DispatchGraph.RaceCheck || !InUse)
                return;
            if (Environment.TickCount64 - _racesAt >= 200)
            {
                _racesAt = Environment.TickCount64;
                _raceChecked = DispatchGraph.ReadRaces(_races);
            }
            bool found = _races.Count > 0;
            using (Gui.Card("##dg_races", "Race Check", found ? Icon.Warning : Icon.Search, null, found ? Style.Color(StyleColor.IconWarning) : AccentIcon))
            {
                if (!found)
                    Wrapped(_raceChecked > 0 ? $"{(_raceChecked == 1 ? "1 function" : $"{_raceChecked} functions")} checked, nothing found."
                        : Draft.Groups.Any(g => g.Parallel && g.Enabled) ? "Checks one function of a Parallel group at a time while the game plays." : "No group is Parallel, so there is nothing to check.");
                foreach (DispatchRace race in _races)
                    Wrapped($"{race.Function} {race.Text}");
            }
            Gui.Space(2.0f);
        }
    }
}
