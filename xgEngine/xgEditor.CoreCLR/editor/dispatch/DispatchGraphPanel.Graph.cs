// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The panel's graph and its menus.
    public sealed partial class DispatchGraphPanel
    {
        private const string ImpliedPrefix = "auto:";
        private const string LinkPrefix = "link:";
        private const char LinkSeparator = '>';

        private void DrawGraph(float bodyHeight)
        {
            using var card = Gui.Card("##dg_graph", $"Graph  ({Draft.Groups.Count} {(Draft.Groups.Count == 1 ? "group" : "groups")})", Icon.Graph, null, AccentIcon);
            Vector2 size = new(MathF.Max(Gui.AvailableSize.x, 80.0f), MathF.Max(bodyHeight - 50.0f, 120.0f));
            if (!_framed)
            {
                _framed = true;
                _graph.Frame(false);
            }
            using CanvasScope canvas = Gui.Canvas("##dg_canvas", size);
            _graph.OnGUI(canvas);
            using (Gui.Region("##dg_fit", Rect.FromXYWH(6.0f, size.y - 30.0f, 110.0f, 24.0f), out _))
            using (CanvasScope corner = Gui.Canvas("##dg_fit_canvas", new Vector2(110.0f, 24.0f)))
            {
                if (ToggleButton.Draw(corner.Draw, "##fit", Rect.FromXYWH(0.0f, 1.0f, 50.0f, RowHeight), Icon.Expand, null, "Fit", null, "Show the whole graph (F)", false, true, ToggleDot.None).Clicked())
                    _graph.Frame(false);
                if (ToggleButton.Draw(corner.Draw, "##zoom", Rect.FromXYWH(52.0f, 1.0f, 48.0f, RowHeight), Icon.None, null, $"{_graph.Zoom * 100.0f:0}%", null, "Back to 100%", false, true, ToggleDot.None).Clicked())
                    _graph.SetZoom(1.0f, new Vector2(size.x * 0.5f, size.y * 0.5f));
            }
            const string keys = "Drag from a dot to link, right-drag to pan, wheel to zoom";
            float width = Gui.MeasureText(keys).x;
            if (width + 140.0f < size.x)
                canvas.Draw.Text(new Vector2(size.x - width - 8.0f, size.y - 22.0f), Style.Color(StyleColor.TextDim), keys);
            if (_graph.IsDragging || _menu.IsOpen)
                return;
            if (_graph.HoveredNode is { } id && GroupOf(id) is { } group && (group.Parallel || !group.Enabled))
                Gui.Tooltip(group.Enabled ? "Parallel: its functions may run on worker threads" : "Turned off: its functions don't run");
            else if (LinkOf(_graph.HoveredWire) is { } link)
                Gui.Tooltip($"{link.First} finishes before {link.Then} starts");
        }

        private static (string First, string Then)? LinkOf(string? wire)
        {
            if (wire?.StartsWith(LinkPrefix, StringComparison.Ordinal) != true)
                return null;
            string[] ends = wire[LinkPrefix.Length..].Split(LinkSeparator);
            return (ends[0], ends[1]);
        }

        private void Build()
        {
            _graph.Nodes.Clear();
            _graph.Wires.Clear();
            _graph.Areas.Clear();
            double most = Timed ? Draft.Groups.Where(g => g.Enabled).Select(g => TimeOf(g.Name)).DefaultIfEmpty(0.0).Max() : 0.0;
            _graph.Nodes.Add(new GraphNode { Id = StartNode, Position = new Vector2(EngineX, 0.0f), Shape = GraphNodeShape.Start, Title = "Frame Start", Icon = Icon.Play, Tile = EngineTile, HasInput = false, CanBreak = false });
            float y = 56.0f;
            foreach (DispatchFlow flow in _flows)
            {
                DispatchProjectGroup[] groups = Draft.Groups.Where(g => g.Flow == flow).ToArray();
                float left = MathF.Min(EngineX, groups.Select(g => g.X).DefaultIfEmpty(EngineX).Min()) - 30.0f;
                float right = MathF.Max(EngineX, groups.Select(g => g.X).DefaultIfEmpty(EngineX).Max()) + NodeGraphLayout.NodeWidth + 30.0f;
                float height = groups.Length == 0 ? 90.0f : groups.Max(g => g.Y) + NodeGraphLayout.NodeHeight + 26.0f;
                _areas[flow] = Rect.FromXYWH(left, y, right - left, height);
                _graph.Areas.Add(new GraphArea { Id = flow.ToString(), Rect = _areas[flow], Text = DispatchProjectSettings.Label(flow) + (groups.Length == 0 ? " (no groups)" : string.Empty) });
                foreach (DispatchProjectGroup group in groups)
                    _graph.Nodes.Add(Look(group, y, most));
                y += height + 24.0f;
                _graph.Nodes.Add(flow == DispatchFlow.BeforePhysics
                    ? Engine(FixedNode, y, GraphNodeShape.Card, "Fixed + Physics", "OnFixedUpdate, physics", Icon.Physics, "Fixed Steps")
                    : Engine(RenderNode, y, GraphNodeShape.Terminus, "Render", "Transforms, draws", Icon.Image, "Render"));
                y += NodeGraphLayout.NodeHeight + 24.0f;
            }
            BuildWires();
            ShowPlayhead();
            if (_graph.SelectedNodes.Any(id => !_graph.Nodes.Exists(n => n.Id == id)) || _graph.SelectedWire is { } wire && !_graph.Wires.Exists(w => w.Id == wire))
                _graph.ClearSelection();
        }

        private GraphNode Engine(string id, float y, GraphNodeShape shape, string title, string summary, Icon icon, string stage) => new()
        {
            Id = id,
            Position = new Vector2(EngineX, y),
            Shape = shape,
            Title = title,
            Summary = summary,
            Icon = icon,
            Tile = EngineTile,
            Locked = true,
            CanBreak = false,
            HasNext = id != RenderNode,
            Detail = Timed ? Milliseconds(StageTime(stage)) : string.Empty,
        };

        private GraphNode Look(DispatchProjectGroup group, float top, double most)
        {
            int count = FunctionsOf(group.Name).Count();
            double ms = TimeOf(group.Name);
            bool timed = Timed && group.Enabled && count > 0;
            ComponentIcon icon = IconOf(group);
            return new GraphNode
            {
                Id = GroupPrefix + group.Name,
                Position = new Vector2(group.X, top + group.Y),
                Shape = GraphNodeShape.Card,
                Title = group.Name,
                Summary = Functions(count),
                Icon = icon.Icon,
                Image = icon.Texture,
                IconColor = EditorIcons.ParseColor(group.Icon?.Color),
                Tile = group.Enabled ? TileOf(group) : EngineTile,
                Badge = !group.Enabled ? new GraphChip("Off", OffColor) : group.Parallel ? new GraphChip("Parallel", ParallelColor) : null,
                Detail = timed ? Milliseconds(ms) : string.Empty,
                Weight = timed && most > 0.0 ? (float)(ms / most) : -1.0f,
                CanBreak = false,
            };
        }

        // The user's links, and dashed what follows from the flow by itself.
        private void BuildWires()
        {
            List<DispatchProjectGroup> order = Draft.InOrder();
            foreach (DispatchFlow flow in _flows)
            {
                string before = flow == DispatchFlow.BeforePhysics ? StartNode : FixedNode, behind = flow == DispatchFlow.BeforePhysics ? FixedNode : RenderNode;
                List<DispatchProjectGroup> groups = order.Where(g => g.Flow == flow).ToList();
                if (groups.Count == 0)
                    _graph.Wires.Add(Implied(before, behind));
                foreach (DispatchProjectGroup group in groups)
                {
                    string id = GroupPrefix + group.Name;
                    if (group.After.Count == 0)
                        _graph.Wires.Add(Implied(before, id));
                    List<DispatchProjectGroup> next = groups.Where(g => g.After.Contains(group.Name)).ToList();
                    for (int i = 0; i < next.Count; i++)
                        _graph.Wires.Add(new GraphWire { Id = LinkPrefix + group.Name + LinkSeparator + next[i].Name, From = id, To = GroupPrefix + next[i].Name, Order = next.Count > 1 ? i + 1 : 0 });
                    if (next.Count == 0)
                        _graph.Wires.Add(Implied(id, behind));
                }
            }
        }

        private static GraphWire Implied(string from, string to) => new() { Id = ImpliedPrefix + from + LinkSeparator + to, From = from, To = to, Dashed = true, Color = ImpliedWire };

        // ------------------------------------------------------------
        // Menus
        // ------------------------------------------------------------
        private void OpenMenu(ContextMenuTarget target, Action<ContextMenu> fill) =>
            _menu.Open(new ContextMenuContext("dispatch.graph", Array.Empty<object>(), new ChoreoMenu(target, fill)));

        private void GroupMenu(string name)
        {
            if (Draft.Find(name) is not { } group)
                return;
            bool own = !group.IsDefault;
            OpenMenu(new ContextMenuTarget(IconOf(group).Texture is null ? IconOf(group).Icon : Icon.Script, name, DispatchProjectSettings.Label(group.Flow), IconOf(group).Color), menu =>
            {
                menu.Item("Rename", Icon.Tag, () => PromptRename(name), enabled: own);
                menu.Item("Change Icon...", Icon.Image, () => PickIcon(name), enabled: own, tooltip: own ? null : "Default keeps its icon");
                menu.Item("Remove", Icon.Trash, () => ConfirmRemove(name), enabled: own);
                menu.Separator();
                menu.Toggle("Enabled", Icon.Eye, group.Enabled, on => Edit(() => group.Enabled = on), own);
                menu.Toggle("Parallel", Icon.Parallel, group.Parallel, on => Edit(() => group.Parallel = on), own);
                DispatchFlow other = group.Flow == DispatchFlow.BeforePhysics ? DispatchFlow.AfterPhysics : DispatchFlow.BeforePhysics;
                menu.Item($"Move to {DispatchProjectSettings.Label(other)}", Icon.Move, () => SetFlow(name, other), enabled: own, tooltip: "Its links are removed");
            });
        }

        private void EmptyMenu(Vector2 at)
        {
            DispatchFlow flow = FlowAt(at);
            OpenMenu(new ContextMenuTarget(Icon.Graph, "Dispatch Graph", null, AccentIcon), menu =>
            {
                menu.Item("Add Group", Icon.Plus, () => PromptCreate(flow, at: PlaceIn(flow, at)));
                menu.Separator();
                menu.Item("Arrange", Icon.Hierarchy, Arrange);
                menu.Item("Fit", Icon.Expand, () => _graph.Frame(false));
            });
        }

        private DispatchFlow FlowAt(Vector2 at) => _areas.TryGetValue(DispatchFlow.AfterPhysics, out Rect area) && at.y >= area.min.y ? DispatchFlow.AfterPhysics : DispatchFlow.BeforePhysics;

        // A place in the graph from the corner of the flow's area, under its title.
        private Vector2 PlaceIn(DispatchFlow flow, Vector2 at) => new(at.x, MathF.Max(at.y - _areas[flow].min.y, 36.0f));

        // ------------------------------------------------------------
        // Host
        // ------------------------------------------------------------
        private sealed class Host(DispatchGraphPanel panel) : INodeGraphHost
        {
            public string? CanLink(string from, string pin, string to) =>
                panel._driver is not { CanEdit: true } ? "This graph can't be changed" : NameOf(from) is { } first && NameOf(to) is { } then ? panel.Draft.LinkProblem(first, then) : "Engine stages can't be linked";

            public void Link(string from, string pin, string to)
            {
                if (NameOf(from) is { } first && NameOf(to) is { } then && !panel.Blocked())
                    panel.Try(panel.Draft.Link(first, then));
            }

            public void Relink(string wire, string to)
            {
                if (LinkOf(wire) is not { } link)
                {
                    if (panel._graph.Wires.Find(w => w.Id == wire) is { } implied)
                        Link(implied.From, implied.Pin, to);
                    return;
                }
                if (NameOf(to) is not { } then || panel.Draft.LinkProblem(link.First, then) is not null || panel.Blocked())
                    return;
                panel.Draft.Unlink(link.First, link.Then);
                panel.Try(panel.Draft.Link(link.First, then));
            }

            public void DropLink(string node, string? pin, Vector2 at)
            {
                string? group = NameOf(node);
                bool after = pin is not null;
                DispatchFlow flow = group is not null && panel.Draft.Find(group) is { } from ? from.Flow
                    : node == StartNode || node == FixedNode && !after ? DispatchFlow.BeforePhysics : DispatchFlow.AfterPhysics;
                panel._after = () => panel.PromptCreate(flow, after ? group : null, after ? null : group, panel.PlaceIn(flow, at));
            }

            public void MoveNode(string node, Vector2 position)
            {
                if (panel.GroupOf(node) is not { } group || panel._driver is not { CanEdit: true } driver)
                    return;
                (group.X, group.Y) = (position.x, MathF.Max(position.y - panel._areas[group.Flow].min.y, 40.0f));
                driver.Changed();
                if (panel._graph.Nodes.Find(n => n.Id == node) is { } look)
                    look.Position = new Vector2(group.X, panel._areas[group.Flow].min.y + group.Y);
            }

            public void SetArea(string area, Rect rect) { }
            public void SetPoints(string wire, List<float> points) { }

            public void SelectionChanged() { }

            public void Open(string node)
            {
                if (panel.GroupOf(node) is { IsDefault: false } group)
                    panel.PromptRename(group.Name);
            }

            public void OpenMenu(GraphHit hit, string id, Vector2 at)
            {
                if (hit == GraphHit.Node && NameOf(id) is { } group)
                    panel.GroupMenu(group);
                else if (hit == GraphHit.Wire && LinkOf(id) is { } link)
                    panel.OpenMenu(new ContextMenuTarget(Icon.Link, "Link", $"{link.First} > {link.Then}", AccentIcon), menu =>
                        menu.Item("Remove Link", Icon.Trash, () => panel.Unlink(link.First, link.Then)));
                else if (hit is GraphHit.Empty or GraphHit.Area)
                    panel.EmptyMenu(at);
            }

            public void ToggleBookmark(string node) { }
            public void ToggleBreakpoint(string node) { }
        }
    }
}
