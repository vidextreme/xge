// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The panel's Flow Preview: plays the order of the graph that is shown, one step per group, with the groups that can
    // run at the same time next to each other. It comes from the graph alone, so it needs no running game and knows no
    // times; the Frame panel's Timeline has the measured ones.
    public sealed partial class DispatchGraphPanel
    {
        private const float PreviewRow = 22.0f;
        private const float PreviewLabel = 96.0f;
        private const float PreviewHeader = 30.0f;
        private const float PreviewChrome = 84.0f;
        private const double StepSeconds = 0.8;
        private static readonly Color32 PlayheadColor = new(232, 190, 90, 255);
        private static readonly Color32 PassedWire = new(92, 154, 101, 255);

        // Row 0 is the main thread. Start and End count steps.
        private sealed record PreviewStep(string Node, string Name, int Row, int Start, int End, Color32 Color);

        private readonly List<PreviewStep> _steps = new();
        private bool _previewOpen = true;
        private bool _playing;
        private long _playedAt;
        private double _playhead;

        private int PreviewRows => _steps.Count == 0 ? 1 : _steps.Max(s => s.Row) + 1;
        private int PreviewLength => _steps.Count == 0 ? 0 : _steps.Max(s => s.End);

        private float PreviewNeeds(float height) =>
            !_previewOpen ? PreviewHeader : MathF.Min(PreviewChrome + PreviewRows * PreviewRow, MathF.Max(height * 0.45f, 120.0f));

        private void DrawPreview(float height)
        {
            using var card = Gui.Card("##dg_preview", "Flow Preview", Icon.Play, null, AccentIcon, ref _previewOpen);
            if (!card.IsOpen)
            {
                StopPreview();
                return;
            }
            DrawPreviewTools();
            using var area = Gui.ScrollArea("##dg_steps", new Vector2(0.0f, MathF.Max(MathF.Min(height - PreviewChrome, PreviewRows * PreviewRow), PreviewRow) + 4.0f));
            if (area.IsOpen)
                DrawSteps(MathF.Max(Gui.AvailableSize.x, 160.0f));
        }

        private void DrawPreviewTools()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 200.0f);
            using var canvas = Gui.Canvas("##dg_preview_tools", new Vector2(width, ToolRow + 4.0f));
            Painter draw = canvas.Draw;
            if (ToggleButton.Draw(draw, "##play", Rect.FromXYWH(1.0f, 0.0f, 76.0f, ToolRow), _playing ? Icon.Pause : Icon.Play, null, _playing ? "Pause" : "Play", null,
                "Walk through the order of this graph", false, true, ToggleDot.None).Clicked())
                TogglePlay();
            if (ToggleButton.Draw(draw, "##next", Rect.FromXYWH(79.0f, 0.0f, 92.0f, ToolRow), Icon.Step, null, "Next Step", null,
                "Go to what runs next", false, true, ToggleDot.None).Clicked())
                NextStep();
            if (ToggleButton.Draw(draw, "##back", Rect.FromXYWH(173.0f, 0.0f, 26.0f, ToolRow), Icon.Undo, null, null, null, "Back to the start", false, _playhead > 0.0, ToggleDot.None).Clicked())
                StopPreview();
            const string Note = "Shows the order, not real times";
            float x = width - Gui.MeasureText(Note).x - 4.0f;
            if (x > 210.0f)
                draw.Text(new Vector2(x, MathF.Round((ToolRow - Gui.MeasureText("A").y) * 0.5f)), Style.Color(StyleColor.TextDim), Note);
        }

        private void DrawSteps(float width)
        {
            int rows = PreviewRows;
            float bottom = rows * PreviewRow;
            using var canvas = Gui.Canvas("##dg_step_canvas", new Vector2(width, bottom));
            Painter draw = canvas.Draw;
            float textY = MathF.Round((PreviewRow - Gui.MeasureText("A").y) * 0.5f);
            float step = MathF.Max(width - PreviewLabel - 8.0f, 40.0f) / Math.Max(PreviewLength, 1);
            for (int i = 0; i < rows; i++)
            {
                if (i % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, i * PreviewRow, width, PreviewRow), new Color32(255, 255, 255, 6));
                if (i < 2)
                    draw.Text(new Vector2(6.0f, i * PreviewRow + textY), Style.Color(StyleColor.TextDim), i == 0 ? "Main Thread" : "Workers");
            }
            Result hit = Gui.HitArea("##dg_step_bars", Rect.FromXYWH(PreviewLabel, 0.0f, MathF.Max(width - PreviewLabel, 1.0f), bottom));
            Vector2 mouse = hit.Hovered() ? Gui.MousePosition : new Vector2(-1.0f, -1.0f);
            PreviewStep? under = null;
            foreach (PreviewStep shown in _steps)
            {
                Rect rect = Rect.FromXYWH(PreviewLabel + shown.Start * step + 1.0f, shown.Row * PreviewRow + 2.0f, (shown.End - shown.Start) * step - 2.0f, PreviewRow - 4.0f);
                draw.RectFilled(rect, shown.Color, 2.0f);
                draw.Rect(rect, _graph.SelectedNodes.Contains(shown.Node) ? Style.Color(StyleColor.Text) : new Color32(0, 0, 0, 70), 2.0f);
                string text = NameHint.Fit(new[] { shown.Name }, rect.Width - 8.0f, s => Gui.MeasureText(s).x);
                if (text.Length > 0)
                    draw.Text(new Vector2(rect.min.x + 4.0f, shown.Row * PreviewRow + textY), Style.Color(StyleColor.Text), text);
                if (mouse.x >= rect.min.x && mouse.x <= rect.max.x && mouse.y >= rect.min.y && mouse.y <= rect.max.y)
                    under = shown;
            }
            if (_playhead > 0.0)
            {
                float x = PreviewLabel + (float)_playhead * step;
                draw.Line(new Vector2(x, 0.0f), new Vector2(x, bottom), PlayheadColor, 1.5f);
            }
            if (under is null)
                return;
            Gui.Tooltip(under.Row == 0 ? $"{under.Name}: on the main thread" : $"{under.Name}: spread over the worker threads");
            if (hit.Clicked())
                _graph.Select(new[] { under.Node });
        }

        // The engine's rule: a Parallel group starts as soon as the groups before it are done, the others wait for the main
        // thread as well.
        private void FindSteps()
        {
            _steps.Clear();
            int at = 0;
            void Engine(string node, string name)
            {
                _steps.Add(new PreviewStep(node, name, 0, at, at + 1, EngineTile));
                at++;
            }

            Engine(StartNode, "Frame Start");
            List<DispatchProjectGroup> order = Draft.InOrder();
            foreach (DispatchFlow flow in _flows)
            {
                int from = at, free = at;
                Dictionary<string, int> ends = new(StringComparer.Ordinal);
                foreach (DispatchProjectGroup group in order.Where(g => g.Flow == flow))
                {
                    int start = group.After.Where(ends.ContainsKey).Select(a => ends[a]).Append(from).Max();
                    if (!group.Enabled)
                    {
                        ends[group.Name] = start;
                        continue;
                    }
                    int row = 0;
                    if (group.Parallel)
                    {
                        row = 1;
                        while (_steps.Exists(s => s.Row == row && s.End > start && s.Start <= start))
                            row++;
                    }
                    else
                    {
                        start = Math.Max(start, free);
                        free = start + 1;
                    }
                    ends[group.Name] = start + 1;
                    at = Math.Max(at, start + 1);
                    _steps.Add(new PreviewStep(GroupPrefix + group.Name, group.Name, row, start, start + 1, TileOf(group)));
                }
                if (flow == DispatchFlow.BeforePhysics)
                    Engine(FixedNode, "Fixed + Physics");
                else
                    Engine(RenderNode, "Render");
            }
            _playhead = Math.Min(_playhead, PreviewLength);
        }

        private void TogglePlay()
        {
            _playing = !_playing;
            _playedAt = Environment.TickCount64;
            if (_playing && _playhead >= PreviewLength)
                _playhead = 0.0;
        }

        // To the middle of the next step, so what runs then is lit.
        private void NextStep()
        {
            _playing = false;
            _playhead = _playhead >= PreviewLength ? 0.5 : Math.Min(_playhead <= 0.0 ? 0.5 : Math.Floor(_playhead) + 1.5, PreviewLength);
        }

        private void StopPreview()
        {
            _playing = false;
            _playhead = 0.0;
        }

        private void Advance()
        {
            if (!_playing)
                return;
            long now = Environment.TickCount64;
            _playhead = Math.Min(_playhead + (now - _playedAt) / 1000.0 / StepSeconds, PreviewLength);
            _playedAt = now;
            _playing = _playhead < PreviewLength;
        }

        // Which nodes run or are done at the playhead, and the links that led to them.
        private void ShowPlayhead()
        {
            FindSteps();
            Advance();
            if (!_previewOpen || _playhead <= 0.0)
                return;
            foreach (GraphNode node in _graph.Nodes)
            {
                if (_steps.Find(s => s.Node == node.Id && s.Start <= _playhead) is not { } step)
                    continue;
                bool over = _playhead >= step.End;
                node.State = over ? GraphNodeState.Done : GraphNodeState.Running;
                node.Progress = over ? -1.0f : (float)(_playhead - step.Start) / (step.End - step.Start);
            }
            foreach (GraphWire wire in _graph.Wires)
            {
                GraphNodeState to = _graph.Nodes.Find(n => n.Id == wire.To)?.State ?? GraphNodeState.None;
                wire.Lit = to == GraphNodeState.Running;
                if (to != GraphNodeState.None)
                    wire.Color = wire.Lit ? null : PassedWire;
            }
        }
    }
}
