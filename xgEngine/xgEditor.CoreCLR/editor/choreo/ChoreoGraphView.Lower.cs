// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Row = xgEditor.CoreCLR.ChoreoRows.Row;

namespace xgEditor.CoreCLR
{
    // The tabs under the graph: Play Log, Active Flows and Watch.
    public sealed partial class ChoreoGraphView
    {
        private readonly ChoreoRows _logRows = new("##cg_log");
        private readonly ChoreoRows _flowRows = new("##cg_flows");
        private readonly ChoreoRows _watchRows = new("##cg_watch");
        private int _lowerTab;
        private int _rightTab;

        // A row of tabs. Returns the one picked.
        internal static int Tabs(string id, int selected, params string[] labels)
        {
            using CanvasScope canvas = Gui.Canvas(id, new Vector2(Gui.AvailableSize.x, 24.0f));
            Painter draw = canvas.Draw;
            float x = 4.0f;
            for (int i = 0; i < labels.Length; i++)
            {
                Vector2 text = Gui.MeasureText(labels[i]);
                Rect tab = Rect.FromXYWH(x, 2.0f, text.x + 20.0f, 22.0f);
                Result hit = Gui.HitArea($"##tab{i}", tab);
                if (hit.Clicked())
                    selected = i;
                TabStrip.DrawShape(draw, tab, TabEdge.Top, i == selected, hit.Hovered());
                draw.Text(new Vector2(x + 10.0f, MathF.Round(tab.Center.y - text.y * 0.5f)), Style.Color(i == selected ? StyleColor.Text : StyleColor.TextDim), labels[i]);
                x = tab.max.x + 2.0f;
            }
            return selected;
        }

        private static string Seconds(float time) => time.ToString("0.00", CultureInfo.InvariantCulture) + " s";

        private void DrawLower(float width)
        {
            List<(string Node, string Value)> watched = User.Watch.Where(w => Graph.FindNode(w.Node) is not null).ToList();
            int flows = _play.IsRunning ? _play.Flows.Count(f => Graph.FindNode(f.Node)?.Kind == ChoreoNodeKind.Step) : 0;
            int open = _lowerTab is >= 0 and < 3 || _lowerTab == 3 && _host?.LowerTab is not null ? _lowerTab : 0;
            int tab = Tabs("##cg_lower_tabs", open, new[] { "Play Log", flows > 0 ? $"Active Flows {flows}" : "Active Flows", watched.Count > 0 ? $"Watch {watched.Count}" : "Watch", _host?.LowerTab }.OfType<string>().ToArray());
            if (tab != open)
                _lowerTab = tab;
            float height = MathF.Max(Gui.AvailableSize.y - 2.0f, 30.0f);
            if (tab == 3)
            {
                _host!.DrawLowerTab(new Vector2(width, height));
                return;
            }
            if (tab == 2)
            {
                DrawWatch(watched, height);
                return;
            }
            if (_play.Shown is not { } shown)
            {
                Gui.Label("Preview the graph, or press the editor's Play, to see what it does.");
                return;
            }
            if (tab == 0)
                DrawLog(height);
            else
                DrawFlows(shown, height);
        }

        private static (string Text, StyleColor Color) LogText(ChoreoPlayView.LogRow row) => row.Kind switch
        {
            "Play" => ("play started", StyleColor.Text),
            "StepStart" => (row.Detail.Length > 0 ? $"started, {row.Detail}" : "started", StyleColor.Text),
            "StepRelease" => ("lets the next one start", StyleColor.TextDim),
            "StepTryEnd" => ("asked to wind down", StyleColor.TextDim),
            "StepEnd" => (row.Detail.Length > 0 ? row.Detail.ToLowerInvariant() : "finished", row.Detail.StartsWith("Fail", StringComparison.OrdinalIgnoreCase) ? StyleColor.IconWarning : StyleColor.TextDim),
            "Ignored" => (row.Detail.Length > 0 ? row.Detail : "flow ignored, still running", StyleColor.TextDim),
            "Choice" => (row.Detail, StyleColor.Text),
            "CompositionStart" => ("started", StyleColor.TextDim),
            "CompositionEnd" => (row.Detail.Length > 0 ? row.Detail.ToLowerInvariant() : "done", StyleColor.TextDim),
            "Signal" or "GraphSignal" => ($"signal {row.Detail}", StyleColor.Text),
            "Value" => (row.Detail, StyleColor.Text),
            "Warning" => (row.Detail, StyleColor.IconWarning),
            "End" => ($"play {(row.Detail.Length > 0 ? row.Detail.ToLowerInvariant() : "over")}", StyleColor.Text),
            "Paused" => ("paused before it starts", StyleColor.IconWarning),
            _ => ($"{row.Kind.ToLowerInvariant()} {row.Detail}".TrimEnd(), StyleColor.Text),
        };

        private void DrawLog(float height)
        {
            List<ChoreoPlayView.LogRow> log = _play.Log;
            _logRows.Draw(log.Select(row =>
            {
                (string text, StyleColor color) = LogText(row);
                ChoreoNode? node = row.Node.Length > 0 ? Graph.FindNode(row.Node) : null;
                return new Row($"{Seconds(row.Time)}   {(node is null ? _play.Label : TitleOf(node.Id))}", node is null ? Icon.Graph : IconOf(node), Style.Color(StyleColor.Icon), text,
                    row.Node.Length > 0 && _canvas.SelectedNodes.Contains(row.Node), DetailColor: Style.Color(color), Tooltip: node is null ? null : PageName(node.Page));
            }).ToList(), 0, height, true);
            int picked = Math.Max(_logRows.Clicked, _logRows.IconClicked);
            if (picked >= 0 && log[picked].Node.Length > 0)
                GoTo(log[picked].Node);
        }

        private void DrawFlows(ChoreoPlayView.Item shown, float height)
        {
            List<Row> rows = new() { new Row(shown.Label, Icon.Graph, shown.Preview ? PreviewColor : GameColor, $"{shown.State}   {Seconds(shown.Time)}") };
            if (!shown.IsOver)
                foreach (ChoreoPlayView.Flow flow in _play.Flows)
                    if (Graph.FindNode(flow.Node) is { } node)
                        rows.Add(new Row(flow.Branch.Length > 0 ? $"{TitleOf(node.Id)}   {flow.Branch}" : TitleOf(node.Id), IconOf(node), Style.Color(StyleColor.Icon),
                            $"{flow.State}   {PageName(node.Page)}   {Seconds(flow.Elapsed)}", _canvas.SelectedNodes.Contains(node.Id), Indent: 16.0f + flow.Depth * 16.0f));
            _flowRows.Draw(rows, 0, height);
            int picked = Math.Max(_flowRows.Clicked, _flowRows.IconClicked);
            if (picked > 0)
                GoTo(_play.Flows.Where(f => Graph.FindNode(f.Node) is not null).ElementAt(picked - 1).Node);
        }

        private void DrawWatch(List<(string Node, string Value)> watched, float height)
        {
            if (watched.Count == 0)
            {
                Gui.Label("The eye next to a value in the Inspector's Live Values keeps it here.");
                return;
            }
            _watchRows.Draw(watched.Select(w =>
            {
                string? value = _play.ValuesOf(w.Node).Where(v => v.Name == w.Value).Select(v => v.Value).FirstOrDefault();
                return new Row($"{TitleOf(w.Node)}: {w.Value}", Icon.Eye, Style.Color(StyleColor.Accent), $"{value ?? "not yet"}   {PageName(Graph.FindNode(w.Node)!.Page)}",
                    Tooltip: "Click to show the node, click the eye to stop watching", DetailColor: value is null ? null : Style.Color(StyleColor.Text));
            }).ToList(), 0, height);
            if (_watchRows.Clicked >= 0)
                GoTo(watched[_watchRows.Clicked].Node);
            if (_watchRows.IconClicked >= 0)
                ToggleWatch(watched[_watchRows.IconClicked].Node, watched[_watchRows.IconClicked].Value);
        }
    }
}
