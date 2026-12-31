// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The groups next to the threads: how many threads were busy over the last seconds, and a row per group.
    internal sealed partial class FrameThreadsView
    {
        private const float SideBySideWidth = 760.0f;
        private const float GroupsWidth = 366.0f;
        private const float GroupsMargin = 8.0f;
        private const float HistoryHeight = 64.0f;
        private const float NumberColumn = 58.0f;
        private const float SpreadColumn = 88.0f;
        private const int HistorySeconds = 10;
        private const int SampleMilliseconds = 125;
        private const int SampleCount = HistorySeconds * 1000 / SampleMilliseconds;

        // What a group took in the shown frame. Lanes: the milliseconds each thread worked for it.
        private sealed class GroupUse
        {
            public required string Group;
            public double Took;
            public double Worked;
            public readonly Dictionary<uint, double> Lanes = new();
        }

        private readonly List<GroupUse> _uses = new();
        private readonly Dictionary<uint, double> _laneBusy = new();
        private readonly List<Dictionary<string, double>> _samples = new();
        private readonly Dictionary<string, double> _sampleWork = new(StringComparer.Ordinal);
        private readonly Dictionary<uint, string> _stepGroups = new();
        private readonly Dictionary<uint, string> _stages = new();
        private uint _firstStage;
        private uint _lastStage;
        private double _sampleLength;
        private long _sampledAt;
        private double _mainOnly;

        private static string Percent(double part) => Math.Round(part * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%";

        private void FindSteps(Func<FrameTime, string> groupOf)
        {
            _stepGroups.Clear();
            _firstStage = _lastStage = 0;
            _stages.Clear();
            foreach (FrameTime step in _times)
            {
                if (step.Kind == FrameTimeKind.Stage)
                    _stages[step.Id] = step.Name;
                if (step.Kind != FrameTimeKind.Stage)
                    _stepGroups[step.Id] = groupOf(step);
                else if (step.Name == FirstStage)
                    _firstStage = step.Id;
                else if (step.Name == LastStage)
                    _lastStage = step.Id;
            }
        }

        // Every frame while live: the time each group's threads worked, joined into a sample every SampleMilliseconds.
        private void AddToHistory(double frameMs)
        {
            if (_stepGroups.Count == 0)
                return;
            double from = 0.0;
            double to = frameMs;
            if (!Whole)
                foreach (FrameTimeSpan span in _spans)
                {
                    if (span.Id == _firstStage)
                        from = span.StartMs;
                    else if (span.Id == _lastStage)
                        to = span.EndMs;
                }
            if (to <= from)
                return;
            uint lane = 0;
            double until = -1.0;
            foreach (FrameTimeSpan span in _spans)
            {
                if (!_stepGroups.TryGetValue(span.Id, out string? group))
                    continue;
                if (span.Lane != lane)
                    (lane, until) = (span.Lane, -1.0);
                if (span.EndMs <= until)
                    continue;
                until = span.EndMs;
                double worked = Math.Min(span.EndMs, to) - Math.Max(span.StartMs, from);
                if (worked > 0.0)
                    _sampleWork[group] = _sampleWork.GetValueOrDefault(group) + worked;
            }
            foreach (FrameTimeSpan rest in _rest)
                if (Math.Min(rest.EndMs, to) - Math.Max(rest.StartMs, from) is > 0.0 and var worked)
                    _sampleWork[OtherGroup] = _sampleWork.GetValueOrDefault(OtherGroup) + worked;
            _sampleLength += to - from;
            long now = Environment.TickCount64;
            if (now - _sampledAt < SampleMilliseconds)
                return;
            _sampledAt = now;
            _samples.Add(_sampleWork.ToDictionary(w => w.Key, w => w.Value / _sampleLength, StringComparer.Ordinal));
            if (_samples.Count > SampleCount)
                _samples.RemoveAt(0);
            _sampleWork.Clear();
            _sampleLength = 0.0;
        }

        private void FindUse(List<ThreadBar> inOrder)
        {
            _uses.Clear();
            _laneBusy.Clear();
            GroupUse UseOf(string group)
            {
                GroupUse? use = _uses.Find(u => u.Group == group);
                if (use is null)
                    _uses.Add(use = new GroupUse { Group = group });
                return use;
            }
            foreach (GroupStretch stretch in _stretches)
                UseOf(stretch.Group).Took += stretch.End - stretch.Start;
            List<(double Start, double End)> workers = new();
            foreach (ThreadBar bar in inOrder)
            {
                (double start, double end) = Cut(bar);
                GroupUse use = UseOf(bar.Group);
                use.Worked += end - start;
                use.Lanes[bar.Lane] = use.Lanes.GetValueOrDefault(bar.Lane) + end - start;
                _laneBusy[bar.Lane] = _laneBusy.GetValueOrDefault(bar.Lane) + end - start;
                if (bar.Lane == 0)
                    continue;
                if (workers.Count > 0 && start <= workers[^1].End)
                    workers[^1] = (workers[^1].Start, Math.Max(workers[^1].End, end));
                else
                    workers.Add((start, end));
            }
            _mainOnly = 0.0;
            foreach (ThreadBar bar in inOrder.Where(b => b.Lane == 0))
            {
                (double start, double end) = Cut(bar);
                _mainOnly += end - start - workers.Sum(w => Math.Max(Math.Min(w.End, end) - Math.Max(w.Start, start), 0.0));
            }
        }

        private void DrawGroups(float width)
        {
            float line = LaneHeight;
            float textY = MathF.Round((line - Gui.MeasureText("A").y) * 0.5f);
            float inner = width - GroupsMargin * 2.0f;
            int workers = _lanes.Count(l => l != 0);
            string hint = $"{Milliseconds(_mainOnly)} ({Percent(_mainOnly / (_rangeEnd - _rangeStart))}) run on the main thread while "
                + (workers == 1 ? "the worker waits." : "every worker waits.");
            List<string> lines = workers == 0 ? new() : FramePanel.Wrap(hint, inner - 12.0f);
            float textHeight = Gui.MeasureText("A").y;
            float tableTop = line + HistoryHeight + 8.0f;
            float hintTop = tableTop + (_uses.Count + 1) * line + 8.0f;
            using var canvas = Gui.Canvas("##frame_groups_canvas", new Vector2(width, hintTop + lines.Count * textHeight + 16.0f));
            Painter draw = canvas.Draw;
            Color32 dim = Style.Color(StyleColor.TextDim);
            Color32 text = Style.Color(StyleColor.Text);
            DrawHistory(draw, inner, textY, dim, text);

            float right = GroupsMargin + inner - 4.0f;
            float threadsX = right - SpreadColumn;
            float workedX = threadsX - NumberColumn;
            float tookX = workedX - NumberColumn;
            Right(draw, "Took", tookX, tableTop + textY, dim);
            Right(draw, "CPU Time", workedX, tableTop + textY, dim);
            Right(draw, "Threads", threadsX, tableTop + textY, dim);
            Right(draw, "Spread", right, tableTop + textY, dim);
            draw.Text(new Vector2(GroupsMargin + 4.0f, tableTop + textY), dim, "Group");
            string? clicked = null;
            for (int i = 0; i < _uses.Count; i++)
            {
                GroupUse use = _uses[i];
                float y = tableTop + (i + 1) * line;
                Rect row = Rect.FromXYWH(GroupsMargin, y, inner, line);
                Result hit = Gui.HitArea("##use_" + use.Group, row);
                if (hit.Clicked())
                    clicked = use.Group;
                bool parallel = IsParallel(use.Group);
                bool spread = use.Lanes.Count > 1;
                double least = spread ? _lanes.Min(l => use.Lanes.GetValueOrDefault(l)) / use.Took : 0.0;
                double most = spread ? use.Lanes.Values.Max() / use.Took : 0.0;
                Gui.Tooltip($"{NameOf(use.Group)}: {Milliseconds(use.Took)} of the frame, {Milliseconds(use.Worked)} of work on {(use.Lanes.Count == 1 ? "1 thread" : $"{use.Lanes.Count} threads")}"
                    + (spread ? $"\nThe least busy thread worked {Percent(least)} of that time, the busiest {Percent(most)}" : string.Empty)
                    + "\nClick to highlight it");
                if (_pickedGroup == use.Group)
                    draw.RectFilled(row, Style.Color(StyleColor.Selection), 2.0f);
                else if (hit.Hovered())
                    draw.RectFilled(row, new Color32(255, 255, 255, 12), 2.0f);
                draw.RectFilled(Rect.FromXYWH(GroupsMargin + 4.0f, y + line * 0.5f - 4.5f, 9.0f, 9.0f), ColorOf(use.Group), 2.0f);
                float nameX = GroupsMargin + 18.0f;
                float nameWidth = tookX - NumberColumn - nameX + 8.0f;
                string name = FramePanel.Fit(NameOf(use.Group), nameWidth - (parallel ? MarkWidth + 6.0f : 0.0f));
                draw.Text(new Vector2(nameX, y + textY), text, name);
                if (parallel)
                {
                    float markX = nameX + Gui.MeasureText(name).x + 6.0f;
                    draw.RectFilled(Rect.FromXYWH(markX, y + 4.0f, MarkWidth, line - 8.0f), MarkBg, 2.0f);
                    draw.Text(new Vector2(markX + (MarkWidth - Gui.MeasureText("P").x) * 0.5f, y + textY), ParallelColor, "P");
                }
                Right(draw, Number(use.Took), tookX, y + textY, text);
                Right(draw, Number(use.Worked), workedX, y + textY, text);
                Right(draw, (use.Worked / Math.Max(use.Took, 0.0001)).ToString("0.0", CultureInfo.InvariantCulture), threadsX, y + textY, text);
                Right(draw, spread ? $"{Percent(least)} - {Percent(most)}" : "-", right, y + textY, dim);
            }
            if (clicked is not null)
                PickGroup(clicked);
            if (lines.Count == 0)
                return;
            draw.RectFilled(Rect.FromXYWH(GroupsMargin, hintTop, inner, lines.Count * textHeight + 8.0f), new Color32(0, 0, 0, 60), 3.0f);
            for (int i = 0; i < lines.Count; i++)
                draw.Text(new Vector2(GroupsMargin + 6.0f, hintTop + 4.0f + i * textHeight), dim, lines[i]);
        }

        private void DrawHistory(Painter draw, float inner, float textY, Color32 dim, Color32 text)
        {
            int threads = Math.Max(_lanes.Count, 1);
            draw.Text(new Vector2(GroupsMargin, textY), dim, $"Threads busy, last {HistorySeconds} seconds");
            if (_samples.Count > 0)
                Right(draw, $"{_samples[^1].Values.Sum().ToString("0.0", CultureInfo.InvariantCulture)} of {threads}", GroupsMargin + inner, textY, text);
            float bottom = LaneHeight + HistoryHeight;
            draw.RectFilled(Rect.FromXYWH(GroupsMargin, LaneHeight, inner, HistoryHeight), new Color32(0, 0, 0, 70), 2.0f);
            float step = inner / SampleCount;
            for (int i = 0; i < _samples.Count; i++)
            {
                float x = GroupsMargin + inner - (_samples.Count - i) * step;
                float y = bottom;
                foreach ((string group, double busy) in _samples[i].OrderBy(s => s.Key, StringComparer.Ordinal))
                {
                    float height = MathF.Min((float)(busy / threads) * HistoryHeight, y - LaneHeight);
                    y -= height;
                    draw.RectFilled(Rect.FromXYWH(x, y, step + 0.5f, height), Shown(ColorOf(group), group));
                }
            }
        }

        private static string Number(double ms) => ms.ToString(ms < 100.0 ? "0.00" : "0.0", CultureInfo.InvariantCulture);

        private static void Right(Painter draw, string text, float x, float y, Color32 color) =>
            draw.Text(new Vector2(x - Gui.MeasureText(text).x, y), color, text);
    }
}
