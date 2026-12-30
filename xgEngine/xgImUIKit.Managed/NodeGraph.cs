// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // A node graph on a canvas in the Cue Line look: flat cards, straight wires with rounded corners, the order running down
    // through the icons or to the side where the target is closer that way. The host owns the graph: it fills Nodes, Wires
    // and Areas, calls OnGUI, and gets every change through INodeGraphHost. View and selection live here.
    // Wheel zooms at the cursor, middle or right drag pans, a short right click opens the menu.
    public sealed class NodeGraph
    {
        public const string NextPin = "next";
        public const string LivesPin = "lives";

        private static readonly float[] _zooms = { 0.25f, 0.33f, 0.5f, 0.67f, 0.75f, 0.9f, 1.0f, 1.25f, 1.5f, 2.0f };

        private static readonly Color32 Background = new(29, 29, 29);
        private static readonly Color32 GridThin = new(255, 255, 255, 7);
        private static readonly Color32 GridThick = new(255, 255, 255, 16);
        private static readonly Color32 Text = new(230, 234, 241);
        private static readonly Color32 Dim = new(140, 140, 140);
        private static readonly Color32 PinIdle = new(107, 115, 128);
        private static readonly Color32 PinUsed = new(207, 214, 224);
        private static readonly Color32 WireNext = new(154, 163, 176);
        private static readonly Color32 WireBranch = new(109, 143, 189);
        private static readonly Color32 WireSignal = new(95, 179, 163);
        private static readonly Color32 Life = new(168, 132, 232);
        private static readonly Color32 WireSelected = new(242, 245, 251);
        private static readonly Color32 SelectedRing = new(110, 154, 222);
        private static readonly Color32 SignalText = new(127, 208, 192);
        private static readonly Color32 Issue = new(222, 92, 80);
        private static readonly Color32 Lit = new(255, 211, 125);
        private static readonly Color32 WeightColor = new(127, 209, 145);
        private static readonly Color32 DetailColor = new(134, 168, 221);
        private static readonly Color32 HeldColor = new(255, 226, 122);
        private static readonly Color32 BookmarkColor = new(255, 138, 61);

        private enum Drag
        {
            None,
            Pan,
            RightPan,
            Nodes,
            Area,
            AreaSize,
            Point,
            Box,
            Link,
            LinkBack,
            Relink,
            Minimap,
        }

        private readonly INodeGraphHost _host;
        private readonly Dictionary<string, GraphNode> _byId = new();
        private readonly Dictionary<string, bool> _sides = new();
        private readonly HashSet<(string Node, string Pin)> _used = new();
        private readonly List<Vector2> _path = new();
        private readonly List<Vector2> _smooth = new();
        private readonly Dictionary<string, Vector2> _dragFrom = new();
        private readonly HashSet<string> _boxKept = new();
        private readonly Dictionary<(string, int), string[]> _notes = new();
        private readonly Dictionary<(string, float, float), string> _fits = new();

        private Drag _drag;
        private Vector2 _dragStart;
        private Vector2 _mouse;
        private Vector2 _rightStart;
        private bool _moved;
        private string _dragId = string.Empty;
        private string? _dragPin;
        private int _dragIndex;
        private int _sizeEdges;
        private Rect _areaFrom;
        private string? _pendingSelect;
        private bool _frame;
        private bool _frameSelected;
        private Rect _minimap;
        private float _miniScale = 1.0f;
        private Vector2 _miniOrigin;

        public NodeGraph(INodeGraphHost host) => _host = host;

        public List<GraphNode> Nodes { get; } = new();
        public List<GraphWire> Wires { get; } = new();
        public List<GraphArea> Areas { get; } = new();

        public HashSet<string> SelectedNodes { get; } = new();
        public string? SelectedWire { get; private set; }
        public string? SelectedArea { get; private set; }

        // The canvas position of the graph's origin.
        public Vector2 Pan { get; set; } = new(300.0f, 120.0f);
        public float Zoom { get; set; } = 1.0f;
        public Vector2 Size { get; private set; }
        public bool ShowMinimap { get; set; } = true;
        // Notes show from this zoom on; above the largest zoom = never.
        public float NotesFrom { get; set; } = 0.5f;
        // Editing is off (a deleted graph, a locked host): selecting, moving the view and menus still work.
        public bool ReadOnly { get; set; }

        public string? HoveredNode { get; private set; }
        public string? HoveredWire { get; private set; }
        public string? HoveredPin { get; private set; }
        public bool IsDragging => _drag != Drag.None;
        public bool IsBoxSelecting => _drag == Drag.Box;
        // The minimap's place, for the button that hides it.
        public Rect Minimap => _minimap;
        public Vector2 MouseInGraph => ToGraph(_mouse);

        public Vector2 ToGraph(Vector2 canvas) => new((canvas.x - Pan.x) / Zoom, (canvas.y - Pan.y) / Zoom);
        public Vector2 ToCanvas(Vector2 graph) => new(graph.x * Zoom + Pan.x, graph.y * Zoom + Pan.y);
        private Rect ToCanvas(Rect graph) => new(ToCanvas(graph.min), ToCanvas(graph.max));

        // ------------------------------------------------------------
        // Selection and view
        // ------------------------------------------------------------

        public void Select(IEnumerable<string> nodes, string? wire = null, string? area = null)
        {
            string[] picked = nodes.ToArray();
            if (SelectedNodes.SetEquals(picked) && SelectedWire == wire && SelectedArea == area)
                return;
            SelectedNodes.Clear();
            SelectedNodes.UnionWith(picked);
            SelectedWire = wire;
            SelectedArea = area;
            _host.SelectionChanged();
        }

        public void ClearSelection() => Select(Array.Empty<string>());

        // Shows the nodes (all, or the selected ones) on the next OnGUI.
        public void Frame(bool selected)
        {
            _frame = true;
            _frameSelected = selected;
        }

        public void CenterOn(Vector2 graph) => Pan = new Vector2(Size.x * 0.5f - graph.x * Zoom, Size.y * 0.5f - graph.y * Zoom);

        public void SetZoom(float zoom, Vector2 around)
        {
            Vector2 kept = ToGraph(around);
            Zoom = Math.Clamp(zoom, _zooms[0], _zooms[^1]);
            Pan = new Vector2(around.x - kept.x * Zoom, around.y - kept.y * Zoom);
        }

        private void ZoomStep(int steps, Vector2 around)
        {
            int at = 0;
            for (int i = 1; i < _zooms.Length; i++)
                if (MathF.Abs(_zooms[i] - Zoom) < MathF.Abs(_zooms[at] - Zoom))
                    at = i;
            SetZoom(_zooms[Math.Clamp(at + steps, 0, _zooms.Length - 1)], around);
        }

        private void ApplyFrame()
        {
            if (!_frame || Size.x < 40.0f || Size.y < 40.0f)
                return;
            _frame = false;
            List<Rect> rects = Nodes.Where(n => !_frameSelected || SelectedNodes.Contains(n.Id)).Select(n => n.Bounds).ToList();
            if (_frameSelected && rects.Count == 0)
                rects = Areas.Where(a => a.Id == SelectedArea).Select(a => a.Rect).ToList();
            if (rects.Count == 0)
            {
                if (_frameSelected)
                    return;
                Zoom = 1.0f;
                Pan = new Vector2(300.0f, 120.0f);
                return;
            }
            Rect all = rects[0];
            foreach (Rect rect in rects)
                all.Encapsulate(rect);
            all = all.Expanded(50.0f);
            float fit = MathF.Min(1.25f, MathF.Min(Size.x / all.Width, Size.y / all.Height));
            Zoom = _zooms[0];
            foreach (float zoom in _zooms)
                if (zoom <= fit)
                    Zoom = zoom;
            CenterOn(all.Center);
        }

        // The height a node takes with its note under it.
        public float HeightWithNote(GraphNode node)
        {
            if (node.Note.Length == 0)
                return node.Height;
            return node.Height + NoteGap(node) + NoteOf(node).Length * NodeGraphLayout.NoteLine;
        }

        private static float NoteGap(GraphNode node) => node.NextLabel is null ? 5.0f : 18.0f;

        // ------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------

        // Draws the graph and handles the mouse in canvas, which was just begun.
        public void OnGUI(CanvasScope canvas)
        {
            CanvasInput input = canvas.ReadInput();
            Size = canvas.Size;
            _mouse = input.MousePosition;
            _byId.Clear();
            foreach (GraphNode node in Nodes)
                _byId[node.Id] = node;
            ApplyFrame();
            Painter draw = canvas.Draw;
            Hover(input);
            Handle(input);

            _used.Clear();
            foreach (GraphWire wire in Wires)
            {
                if (wire.IsLife)
                {
                    _used.Add((wire.From, LivesPin));
                    continue;
                }
                _used.Add((wire.To, SideOf(wire) ? "in:left" : "in:top"));
                _used.Add((wire.From, wire.Pin != NextPin ? wire.Pin : SideOf(wire) ? "next:right" : "next:bottom"));
            }
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, Size.x, Size.y), Background);
            DrawGrid(draw);
            foreach (GraphArea area in Areas)
                DrawArea(draw, area);
            foreach (GraphWire wire in Wires)
                DrawWire(draw, wire);
            Rect view = Rect.FromXYWH(0.0f, 0.0f, Size.x, Size.y);
            foreach (GraphNode node in Nodes)
                if (ToCanvas(node.Bounds).Expanded(12.0f + 60.0f * Zoom).Overlaps(view))
                    DrawNode(draw, node);
            DrawDrag(draw);
            DrawMinimap(draw);
        }

        private bool SideOf(GraphWire wire)
        {
            if (wire.Pin != NextPin)
                return true;
            if (wire.Side is { } fixedSide)
                return fixedSide;
            if (!_byId.TryGetValue(wire.From, out GraphNode? from) || !_byId.TryGetValue(wire.To, out GraphNode? to))
                return false;
            bool side = NodeGraphLayout.LeavesRight(from.Bounds, to.Bounds, _sides.TryGetValue(wire.Id, out bool was) ? was : null);
            _sides[wire.Id] = side;
            return side;
        }

        private bool PathOf(GraphWire wire)
        {
            _path.Clear();
            if (!_byId.TryGetValue(wire.From, out GraphNode? from) || !_byId.TryGetValue(wire.To, out GraphNode? to))
                return false;
            if (wire.IsLife)
            {
                NodeGraphLayout.RouteLife(_path, from.Bounds, to.Bounds);
                return true;
            }
            bool side = SideOf(wire);
            int row = wire.Pin == NextPin ? -1 : from.Pins.FindIndex(p => p.Key == wire.Pin);
            if (wire.Pin != NextPin && row < 0)
                return false;
            Rect a = from.Bounds, b = to.Bounds;
            Vector2 start = row >= 0 ? NodeGraphLayout.PinRight(a, row) : side ? NodeGraphLayout.NextRight(a) : NodeGraphLayout.NextBottom(a);
            NodeGraphLayout.Route(_path, start, side ? NodeGraphLayout.InputLeft(b) : NodeGraphLayout.InputTop(b), side, Math.Max(row, 0), wire.Points);
            return true;
        }

        // ------------------------------------------------------------
        // Mouse
        // ------------------------------------------------------------

        private void Hover(CanvasInput input)
        {
            if (_drag is not (Drag.None or Drag.Link or Drag.LinkBack or Drag.Relink))
                return;
            HoveredNode = null;
            HoveredWire = null;
            HoveredPin = null;
            if (!input.Hovered && _drag == Drag.None || ShowMinimap && _minimap.Contains(_mouse) && _drag == Drag.None)
                return;
            Vector2 p = ToGraph(_mouse);
            float reach = 10.0f;
            for (int i = Nodes.Count - 1; i >= 0 && HoveredNode is null; i--)
            {
                GraphNode node = Nodes[i];
                if (!node.Bounds.Expanded(reach).Contains(p))
                    continue;
                string? pin = PinAt(node, p, reach);
                if (pin is null && !node.Bounds.Contains(p) && !BreakpointAt(node, p) && !BookmarkAt(node, p))
                    continue;
                HoveredNode = node.Id;
                HoveredPin = pin;
            }
            if (HoveredNode is not null)
                return;
            float best = 7.0f / Zoom;
            foreach (GraphWire wire in Wires)
                if (PathOf(wire) && NodeGraphLayout.DistanceTo(_path, p, out _) is float distance && distance < best)
                {
                    best = distance;
                    HoveredWire = wire.Id;
                }
        }

        private static string? PinAt(GraphNode node, Vector2 p, float reach)
        {
            Rect bounds = node.Bounds;
            bool At(Vector2 pin) => NodeGraphLayout.Distance(pin, p) <= reach;
            for (int i = 0; i < node.Pins.Count; i++)
                if (At(NodeGraphLayout.PinRight(bounds, i)))
                    return node.Pins[i].Key;
            if (node.HasLives && At(NodeGraphLayout.LivesBottom(bounds)))
                return LivesPin;
            if (node.HasNext && (At(NodeGraphLayout.NextBottom(bounds)) || At(NodeGraphLayout.NextRight(bounds))))
                return NextPin;
            if (node.HasInput && (At(NodeGraphLayout.InputTop(bounds)) || At(NodeGraphLayout.InputLeft(bounds))))
                return "in";
            return null;
        }

        private static Vector2 BreakpointPlace(GraphNode node) => new(node.Position.x + 1.5f, node.Position.y + 1.5f);
        private static bool BreakpointAt(GraphNode node, Vector2 p) => node.CanBreak && NodeGraphLayout.Distance(BreakpointPlace(node), p) <= 9.0f;
        private static bool BookmarkAt(GraphNode node, Vector2 p) => Rect.FromXYWH(node.Bounds.max.x - 24.0f, node.Position.y - 6.0f, 13.0f, 15.0f).Contains(p);

        private void Handle(CanvasInput input)
        {
            if (input.Wheel != 0.0f && _drag != Drag.Minimap)
                ZoomStep(input.Wheel > 0.0f ? 1 : -1, _mouse);
            if (input.WheelX != 0.0f)
                Pan = new Vector2(Pan.x + input.WheelX * 40.0f, Pan.y);

            if (input.Has(CanvasInputFlags.MiddlePressed) && _drag == Drag.None)
                _drag = Drag.Pan;
            if (input.Has(CanvasInputFlags.RightPressed) && _drag == Drag.None)
            {
                _drag = Drag.RightPan;
                _rightStart = _mouse;
                _moved = false;
            }
            if (input.Has(CanvasInputFlags.LeftPressed) && _drag == Drag.None)
                Press(input);

            switch (_drag)
            {
                case Drag.Pan:
                    Pan = new Vector2(Pan.x + input.MouseDelta.x, Pan.y + input.MouseDelta.y);
                    if (input.Has(CanvasInputFlags.MiddleReleased) || !input.Has(CanvasInputFlags.MiddleDown))
                        _drag = Drag.None;
                    break;
                case Drag.RightPan:
                    _moved |= NodeGraphLayout.Distance(_mouse, _rightStart) > 4.0f;
                    if (_moved)
                        Pan = new Vector2(Pan.x + input.MouseDelta.x, Pan.y + input.MouseDelta.y);
                    if (input.Has(CanvasInputFlags.RightReleased))
                    {
                        _drag = Drag.None;
                        if (!_moved)
                            Menu();
                    }
                    else if (!input.Has(CanvasInputFlags.RightDown) && !input.Has(CanvasInputFlags.RightPressed))
                        _drag = Drag.None;
                    break;
                case Drag.None:
                    break;
                default:
                    DragLeft(input);
                    break;
            }
        }

        private void Menu()
        {
            Vector2 at = ToGraph(_mouse);
            if (HoveredNode is { } node)
            {
                if (!SelectedNodes.Contains(node))
                    Select(new[] { node });
                _host.OpenMenu(GraphHit.Node, node, at);
            }
            else if (HoveredWire is { } wire)
            {
                Select(Array.Empty<string>(), wire);
                _host.OpenMenu(GraphHit.Wire, wire, at);
            }
            else if (AreaAt(at, out _) is { } area)
            {
                Select(Array.Empty<string>(), null, area.Id);
                _host.OpenMenu(GraphHit.Area, area.Id, at);
            }
            else
                _host.OpenMenu(GraphHit.Empty, string.Empty, at);
        }

        // An area is held at its label row or its border. edges: 1 left, 2 top, 4 right, 8 bottom.
        private GraphArea? AreaAt(Vector2 p, out int edges)
        {
            edges = 0;
            float border = 6.0f / Zoom;
            for (int i = Areas.Count - 1; i >= 0; i--)
            {
                Rect rect = Areas[i].Rect;
                if (!rect.Expanded(border).Contains(p))
                    continue;
                if (MathF.Abs(p.x - rect.min.x) <= border)
                    edges |= 1;
                if (MathF.Abs(p.y - rect.min.y) <= border)
                    edges |= 2;
                if (MathF.Abs(p.x - rect.max.x) <= border)
                    edges |= 4;
                if (MathF.Abs(p.y - rect.max.y) <= border)
                    edges |= 8;
                if (edges != 0 || p.y <= rect.min.y + 32.0f)
                    return Areas[i];
            }
            return null;
        }

        private void Press(CanvasInput input)
        {
            Vector2 p = ToGraph(_mouse);
            _dragStart = _mouse;
            _moved = false;
            _pendingSelect = null;
            bool add = (Gui.KeyModifiers & (KeyModifiers.Ctrl | KeyModifiers.Shift)) != 0;
            if (ShowMinimap && _minimap.Contains(_mouse))
            {
                _drag = Drag.Minimap;
                return;
            }
            if (HoveredNode is { } id && _byId.TryGetValue(id, out GraphNode? node))
            {
                if (BreakpointAt(node, p) && HoveredPin is null)
                {
                    _host.ToggleBreakpoint(id);
                    return;
                }
                if (BookmarkAt(node, p) && !ReadOnly)
                {
                    _host.ToggleBookmark(id);
                    return;
                }
                if (HoveredPin is { } pin && !ReadOnly)
                {
                    _dragId = id;
                    _dragPin = pin;
                    if (pin != "in")
                        _drag = Drag.Link;
                    else if (Wires.Find(w => w.Id == SelectedWire && w.To == id) is { } held)
                    {
                        _dragId = held.Id;
                        _drag = Drag.Relink;
                    }
                    else
                        _drag = Drag.LinkBack;
                    return;
                }
                if (input.Has(CanvasInputFlags.LeftDoubleClicked))
                {
                    _host.Open(id);
                    return;
                }
                if (add)
                    Select(SelectedNodes.Contains(id) ? SelectedNodes.Where(s => s != id) : SelectedNodes.Append(id));
                else if (SelectedNodes.Contains(id))
                    _pendingSelect = id;
                else
                    Select(new[] { id });
                BeginMove(Drag.Nodes, id);
                return;
            }
            if (HoveredWire is { } wireId && Wires.Find(w => w.Id == wireId) is { } wire)
            {
                Select(Array.Empty<string>(), wireId);
                if (ReadOnly)
                    return;
                if (wire.IsLife)
                    return;
                _dragId = wireId;
                _dragIndex = PointAt(wire, p);
                if (_dragIndex < 0 && input.Has(CanvasInputFlags.LeftDoubleClicked))
                {
                    _dragIndex = 0;
                    if (PathOf(wire))
                    {
                        NodeGraphLayout.DistanceTo(_path, p, out int segment);
                        _dragIndex = wire.Points.Count >= 2 ? Math.Clamp(segment, 0, wire.Points.Count / 2) : 0;
                    }
                    List<float> points = new(wire.Points);
                    points.InsertRange(_dragIndex * 2, new[] { Snapped(p.x), Snapped(p.y) });
                    _host.SetPoints(wireId, points);
                }
                else if (_dragIndex >= 0 && input.Has(CanvasInputFlags.LeftDoubleClicked))
                {
                    List<float> points = new(wire.Points);
                    points.RemoveRange(_dragIndex * 2, 2);
                    _host.SetPoints(wireId, points);
                    return;
                }
                if (_dragIndex >= 0)
                    _drag = Drag.Point;
                return;
            }
            if (AreaAt(p, out int edges) is { } area)
            {
                Select(Array.Empty<string>(), null, area.Id);
                _areaFrom = area.Rect;
                _sizeEdges = edges;
                BeginMove(edges != 0 ? Drag.AreaSize : Drag.Area, area.Id);
                foreach (GraphNode inside in Nodes)
                    if (edges == 0 && area.Rect.Contains(inside.Bounds))
                        _dragFrom[inside.Id] = inside.Position;
                return;
            }
            _boxKept.Clear();
            if (add)
                _boxKept.UnionWith(SelectedNodes);
            _drag = Drag.Box;
            if (!add)
                ClearSelection();
        }

        private void BeginMove(Drag drag, string id)
        {
            _dragId = id;
            _dragFrom.Clear();
            if (ReadOnly)
                return;
            _drag = drag;
            if (drag == Drag.Nodes)
                foreach (string selected in SelectedNodes)
                    if (_byId.TryGetValue(selected, out GraphNode? node))
                        _dragFrom[selected] = node.Position;
        }

        private int PointAt(GraphWire wire, Vector2 p)
        {
            for (int i = 0; i + 1 < wire.Points.Count; i += 2)
                if (NodeGraphLayout.Distance(new Vector2(wire.Points[i], wire.Points[i + 1]), p) <= 8.0f / Zoom)
                    return i / 2;
            return -1;
        }

        private static float Snapped(float value) => MathF.Round(value / NodeGraphLayout.Snap) * NodeGraphLayout.Snap;

        private void DragLeft(CanvasInput input)
        {
            bool released = input.Has(CanvasInputFlags.LeftReleased) || !input.Has(CanvasInputFlags.LeftDown) && !input.Has(CanvasInputFlags.LeftPressed);
            _moved |= NodeGraphLayout.Distance(_mouse, _dragStart) > 4.0f;
            Vector2 p = ToGraph(_mouse);
            Vector2 delta = new((_mouse.x - _dragStart.x) / Zoom, (_mouse.y - _dragStart.y) / Zoom);
            switch (_drag)
            {
                case Drag.Nodes when _moved:
                {
                    Vector2 lead = _dragFrom.TryGetValue(_dragId, out Vector2 first) ? first : default;
                    Vector2 step = new(Snapped(lead.x + delta.x) - lead.x, Snapped(lead.y + delta.y) - lead.y);
                    foreach ((string id, Vector2 from) in _dragFrom)
                        _host.MoveNode(id, new Vector2(from.x + step.x, from.y + step.y));
                    break;
                }
                case Drag.Area when _moved:
                {
                    Vector2 step = new(Snapped(delta.x), Snapped(delta.y));
                    _host.SetArea(_dragId, Rect.FromXYWH(_areaFrom.min.x + step.x, _areaFrom.min.y + step.y, _areaFrom.Width, _areaFrom.Height));
                    foreach ((string id, Vector2 from) in _dragFrom)
                        _host.MoveNode(id, new Vector2(from.x + step.x, from.y + step.y));
                    break;
                }
                case Drag.AreaSize when _moved:
                {
                    Rect rect = _areaFrom;
                    if ((_sizeEdges & 1) != 0)
                        rect.min.x = MathF.Min(Snapped(rect.min.x + delta.x), rect.max.x - 60.0f);
                    if ((_sizeEdges & 2) != 0)
                        rect.min.y = MathF.Min(Snapped(rect.min.y + delta.y), rect.max.y - 40.0f);
                    if ((_sizeEdges & 4) != 0)
                        rect.max.x = MathF.Max(Snapped(rect.max.x + delta.x), rect.min.x + 60.0f);
                    if ((_sizeEdges & 8) != 0)
                        rect.max.y = MathF.Max(Snapped(rect.max.y + delta.y), rect.min.y + 40.0f);
                    _host.SetArea(_dragId, rect);
                    break;
                }
                case Drag.Point when _moved && Wires.Find(w => w.Id == _dragId) is { } wire && _dragIndex * 2 + 1 < wire.Points.Count:
                {
                    List<float> points = new(wire.Points) { [_dragIndex * 2] = Snapped(p.x), [_dragIndex * 2 + 1] = Snapped(p.y) };
                    _host.SetPoints(_dragId, points);
                    break;
                }
                case Drag.Box when _moved:
                {
                    Rect box = Rect.FromPoints(ToGraph(_dragStart), p);
                    Select(_boxKept.Union(Nodes.Where(n => n.Bounds.Overlaps(box)).Select(n => n.Id)));
                    break;
                }
                case Drag.Minimap:
                    CenterOn(new Vector2((_mouse.x - _miniOrigin.x) / _miniScale, (_mouse.y - _miniOrigin.y) / _miniScale));
                    break;
            }
            if (!released)
                return;
            Drag ended = _drag;
            _drag = Drag.None;
            switch (ended)
            {
                case Drag.Nodes when !_moved && _pendingSelect is { } only:
                    Select(new[] { only });
                    break;
                case Drag.Link:
                    if (HoveredNode is { } to && to != _dragId)
                    {
                        if (_host.CanLink(_dragId, _dragPin!, to) is null)
                            _host.Link(_dragId, _dragPin!, to);
                    }
                    else if (_moved && HoveredNode is null)
                        _host.DropLink(_dragId, _dragPin, p);
                    break;
                case Drag.LinkBack:
                    if (HoveredNode is { } from && from != _dragId)
                    {
                        string pin = HoveredPin is { } at && at != "in" ? at : NextPin;
                        if (_host.CanLink(from, pin, _dragId) is null)
                            _host.Link(from, pin, _dragId);
                    }
                    else if (_moved && HoveredNode is null)
                        _host.DropLink(_dragId, null, p);
                    break;
                case Drag.Relink:
                    if (HoveredNode is { } target && Wires.Find(w => w.Id == _dragId) is { } held && target != held.To && _host.CanLink(held.From, held.Pin, target) is null)
                        _host.Relink(_dragId, target);
                    break;
            }
        }

        // ------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------

        private void DrawGrid(Painter draw)
        {
            const float cell = 20.0f;
            Vector2 first = ToGraph(default), last = ToGraph(Size);
            bool thin = Zoom >= 0.5f;
            for (int i = (int)MathF.Floor(first.x / cell); i * cell <= last.x; i++)
            {
                bool thick = i % 10 == 0;
                if (!thick && !thin)
                    continue;
                float x = MathF.Round(i * cell * Zoom + Pan.x) + 0.5f;
                draw.Line(new Vector2(x, 0.0f), new Vector2(x, Size.y), thick ? GridThick : GridThin);
            }
            for (int i = (int)MathF.Floor(first.y / cell); i * cell <= last.y; i++)
            {
                bool thick = i % 10 == 0;
                if (!thick && !thin)
                    continue;
                float y = MathF.Round(i * cell * Zoom + Pan.y) + 0.5f;
                draw.Line(new Vector2(0.0f, y), new Vector2(Size.x, y), thick ? GridThick : GridThin);
            }
        }

        private static Color32 Mix(Color32 a, Color32 b, float t) =>
            new((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), a.a);

        private static Color32 Fade(Color32 color, float alpha) => new(color.r, color.g, color.b, (byte)(color.a * alpha));

        private void DrawArea(Painter draw, GraphArea area)
        {
            Rect rect = ToCanvas(area.Rect);
            if (!rect.Overlaps(Rect.FromXYWH(0.0f, 0.0f, Size.x, Size.y)))
                return;
            Color32 color = area.Color ?? new Color32(138, 147, 161);
            float rounding = 10.0f * Zoom;
            draw.RectFilled(rect, Fade(Mix(Background, color, area.Color is null ? 0.07f : 0.17f), 0.9f), rounding);
            draw.Rect(rect, area.Id == SelectedArea ? SelectedRing : Fade(color, area.Color is null ? 0.2f : 0.4f), rounding);
            using (Gui.Font(FontStyle.Default, 13.0f * Zoom))
            {
                string text = Fit(area.Text, area.Rect.Width - 28.0f, 13.0f);
                float width = Gui.MeasureText(text).x;
                draw.Text(new Vector2(rect.max.x - 14.0f * Zoom - width, rect.min.y + 8.0f * Zoom), area.Color is null ? color : Mix(new Color32(215, 215, 215), color, 0.55f), text);
            }
        }

        private void DrawWire(Painter draw, GraphWire wire)
        {
            if (!PathOf(wire))
                return;
            bool selected = wire.Id == SelectedWire;
            Color32 color = selected ? WireSelected : wire.Color is { } own ? own : wire.Lit ? Lit : wire.IsLife ? Life : wire.IsSignal ? WireSignal : wire.Pin == NextPin ? WireNext : WireBranch;
            float width = (selected ? 3.5f : wire.Lit || wire.Id == HoveredWire ? 4.0f : 2.0f) * MathF.Max(Zoom, 0.5f);
            Vector2 end = _path[^1];
            bool side = SideOf(wire);
            Stroke(draw, color, width, wire.IsSignal || wire.IsLife || wire.Dashed);
            foreach (int i in Enumerable.Range(0, wire.Points.Count / 2))
            {
                Vector2 point = ToCanvas(new Vector2(wire.Points[i * 2], wire.Points[i * 2 + 1]));
                draw.CircleFilled(point, (selected || wire.Id == HoveredWire ? 5.0f : 3.5f) * MathF.Max(Zoom, 0.5f), color);
            }
            if (wire.Order > 0 && Zoom >= 0.5f)
                using (Gui.Font(FontStyle.Default, 11.0f * Zoom))
                    draw.Text(ToCanvas(new Vector2(end.x + (side ? -17.0f : 7.0f), end.y - 18.0f)), new Color32(220, 227, 238), wire.Order.ToString());
        }

        // Draws _path, rounded, on the canvas.
        private void Stroke(Painter draw, Color32 color, float width, bool dashed)
        {
            NodeGraphLayout.Round(_path, _smooth);
            for (int i = 0; i < _smooth.Count; i++)
                _smooth[i] = ToCanvas(_smooth[i]);
            if (dashed)
                Dashes(draw, _smooth, color, width, 4.0f * MathF.Max(Zoom, 0.5f), 4.0f * MathF.Max(Zoom, 0.5f));
            else
                draw.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_smooth), color, false, width);
        }

        private void Dashes(Painter draw, List<Vector2> path, Color32 color, float width, float dash, float gap)
        {
            Rect view = Rect.FromXYWH(-20.0f, -20.0f, Size.x + 40.0f, Size.y + 40.0f);
            float left = dash;
            bool on = true;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                Vector2 a = path[i], b = path[i + 1];
                float length = NodeGraphLayout.Distance(a, b);
                if (!Rect.FromPoints(a, b).Overlaps(view))
                    continue;
                for (float at = 0.0f; at < length;)
                {
                    float step = MathF.Min(left, length - at);
                    if (on)
                        draw.Line(NodeGraphLayout.Toward(a, b, at / length), NodeGraphLayout.Toward(a, b, (at + step) / length), color, width);
                    at += step;
                    left -= step;
                    if (left <= 0.01f)
                    {
                        on = !on;
                        left = on ? dash : gap;
                    }
                }
            }
        }

        // The outline of a card whose left and right ends have their own corner radius.
        private void Outline(Rect rect, float left, float right)
        {
            _smooth.Clear();
            void Corner(float x, float y, float radius, float from)
            {
                for (int i = 0; i <= 6; i++)
                {
                    float angle = (from + i / 6.0f * 0.5f) * MathF.PI;
                    _smooth.Add(new Vector2(x + MathF.Cos(angle) * radius, y + MathF.Sin(angle) * radius));
                }
            }
            Corner(rect.min.x + left, rect.min.y + left, left, 1.0f);
            Corner(rect.max.x - right, rect.min.y + right, right, 1.5f);
            Corner(rect.max.x - right, rect.max.y - right, right, 0.0f);
            Corner(rect.min.x + left, rect.max.y - left, left, 0.5f);
        }

        private void Border(Painter draw, Rect rect, float left, float right, Color32 color, float width, bool dashed, float dash = 5.0f)
        {
            Outline(rect, left, right);
            if (dashed)
            {
                _smooth.Add(_smooth[0]);
                Dashes(draw, _smooth, color, width, dash, dash * 0.8f);
            }
            else
                draw.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_smooth), color, true, width);
        }

        private static (Color32 Fill, Color32 Line) ColorsOf(GraphNodeShape shape) => shape switch
        {
            GraphNodeShape.Composition or GraphNodeShape.Join => (new Color32(31, 36, 43), new Color32(70, 96, 127)),
            GraphNodeShape.Start => (new Color32(36, 48, 42), new Color32(76, 122, 86)),
            GraphNodeShape.Entry or GraphNodeShape.Terminus => (new Color32(37, 36, 58), new Color32(125, 116, 184)),
            GraphNodeShape.Signal => (new Color32(31, 43, 42), new Color32(79, 154, 140)),
            _ => (new Color32(44, 46, 49), new Color32(59, 62, 67)),
        };

        private static Color32? StateColor(GraphNode node) => node.State switch
        {
            GraphNodeState.Held => HeldColor,
            GraphNodeState.Running or GraphNodeState.Waiting => Lit,
            GraphNodeState.WindingDown => new Color32(197, 139, 224),
            GraphNodeState.Suspended => new Color32(127, 166, 220),
            GraphNodeState.Failed => Issue,
            _ => null,
        };

        private void DrawNode(Painter draw, GraphNode node)
        {
            Rect rect = ToCanvas(node.Bounds);
            float z = Zoom;
            bool hovered = HoveredNode == node.Id;
            bool selected = SelectedNodes.Contains(node.Id);
            float card = 8.0f * z, end = MathF.Min(25.0f * z, rect.Height * 0.5f);
            float left = node.IsPill || node.Shape == GraphNodeShape.Signal ? end : card, right = node.IsPill || node.Shape == GraphNodeShape.Terminus ? end : card;
            (Color32 fill, Color32 line) = ColorsOf(node.Shape);
            Color32? state = StateColor(node);
            float strength = node.Muted && node.State != GraphNodeState.None ? 0.5f : 1.0f;

            Fill(draw, rect, left, right, fill);
            if (node.State is GraphNodeState.Running or GraphNodeState.WindingDown && node.Progress > 0.0f)
            {
                draw.PushClip(new Rect(rect.min, new Vector2(rect.min.x + rect.Width * Math.Clamp(node.Progress, 0.0f, 1.0f), rect.max.y)));
                Fill(draw, rect, left, right, Mix(fill, Lit, 0.16f));
                draw.PopClip();
            }

            bool issue = node.Issues.Length > 0;
            if (issue)
                Border(draw, rect.Expanded(1.0f), left + 1.0f, right + 1.0f, Issue, 2.0f, true, 6.0f);
            else
                Border(draw, rect, left, right, selected ? SelectedRing : node.Highlighted ? Lit : state ?? line, 1.0f, node.Shape == GraphNodeShape.Signal || node.ActedOut, 3.0f);
            if (selected)
                Border(draw, rect.Expanded(issue ? 4.0f : 1.0f), left + 2.0f, right + 2.0f, SelectedRing, issue ? 2.0f : 1.5f, false);
            if (node.Weight >= 0.0f)
            {
                float from = rect.min.x + 48.0f * z, room = rect.Width - 62.0f * z;
                draw.RectFilled(Rect.FromXYWH(from, rect.max.y - 6.0f * z, room, 3.0f * z), new Color32(26, 26, 26), 1.5f * z);
                if (node.Weight > 0.0f)
                    draw.RectFilled(Rect.FromXYWH(from, rect.max.y - 6.0f * z, room * MathF.Min(node.Weight, 1.0f), 3.0f * z), node.Highlighted ? Lit : WeightColor, 1.5f * z);
            }
            if (node.State == GraphNodeState.Held)
                Border(draw, rect.Expanded(issue && selected ? 8.0f : 4.0f), left + 4.0f, right + 4.0f, HeldColor, 2.0f, false);

            if (z >= 0.33f)
            {
                DrawTile(draw, node, rect, state, strength);
                DrawText(draw, node, rect, strength);
                DrawPins(draw, node, hovered);
            }
            else
                draw.RectFilled(Rect.FromXYWH(rect.min.x + 9.0f * z, rect.min.y + MathF.Min(9.0f * z, rect.Height * 0.2f), 30.0f * z, MathF.Min(30.0f * z, rect.Height * 0.6f)), state ?? node.Tile, 3.0f * z);
            DrawMarks(draw, node, rect, hovered);
            if (node.Note.Length > 0 && z >= NotesFrom)
                DrawNote(draw, node, rect);
        }

        private static void Fill(Painter draw, Rect rect, float left, float right, Color32 color)
        {
            if (left == right)
            {
                draw.RectFilled(rect, color, left);
                return;
            }
            float middle = MathF.Round(rect.Center.x);
            draw.PushClip(new Rect(rect.min, new Vector2(middle, rect.max.y)));
            draw.RectFilled(rect, color, left);
            draw.PopClip();
            draw.PushClip(new Rect(new Vector2(middle, rect.min.y), rect.max));
            draw.RectFilled(rect, color, right);
            draw.PopClip();
        }

        private void DrawTile(Painter draw, GraphNode node, Rect rect, Color32? state, float strength)
        {
            float z = Zoom;
            Color32 icon = state is null || node.State == GraphNodeState.Failed ? new Color32(238, 242, 248) : new Color32(42, 33, 16);
            if (node.IsPill)
            {
                Vector2 at = new(rect.min.x + NodeGraphLayout.Spine * z, rect.Center.y);
                if (state is { } lit)
                    draw.CircleFilled(at, 10.0f * z, lit);
                else if (node.State == GraphNodeState.Done)
                    draw.Circle(at, 10.5f * z, new Color32(92, 154, 101), 1.5f * z);
                draw.Icon(node.Icon, at, 13.0f * z, icon);
                return;
            }
            if (node.Shape == GraphNodeShape.Row)
            {
                draw.RectFilled(Rect.FromXYWH(rect.min.x + 8.0f * z, rect.Center.y - 5.0f * z, 10.0f * z, 10.0f * z), Fade(node.Tile, 0.7f * strength), 2.0f * z);
                return;
            }
            Rect tile = Rect.FromXYWH(rect.min.x + 10.0f * z, rect.min.y + 10.0f * z, 30.0f * z, 30.0f * z);
            if (node.Parts.Length > 0)
            {
                draw.RectFilled(tile, Fade(node.Tile, 0.25f * strength), 7.0f * z);
                float step = tile.Width / node.Parts.Length;
                for (int i = 0; i < node.Parts.Length; i++)
                    draw.Icon(node.Parts[i].Icon, new Vector2(tile.min.x + step * (i + 0.5f), tile.Center.y), 13.0f * z, Fade(node.Parts[i].Color, strength));
                return;
            }
            float rounding = node.Shape is GraphNodeShape.Join or GraphNodeShape.Signal ? 15.0f * z : 7.0f * z;
            draw.RectFilled(tile, Fade(node.ActedOut ? new Color32(77, 64, 86) : state ?? node.Tile, strength), rounding);
            if (node.ActedOut)
            {
                draw.PushClip(tile.Expanded(-2.0f * z));
                for (float x = tile.min.x - tile.Height; x < tile.max.x; x += 8.0f * z)
                    draw.Line(new Vector2(x, tile.max.y), new Vector2(x + tile.Height, tile.min.y), new Color32(52, 48, 58), 3.0f * z);
                draw.PopClip();
                icon = new Color32(231, 194, 236);
            }
            else if (state is null && node.IconColor is { } tint)
                icon = tint;
            if (node.State == GraphNodeState.Done)
                draw.Rect(tile.Expanded(2.5f * z), new Color32(92, 154, 101), rounding + 2.5f * z, 1.5f * z);
            if (node.Image is { IsValid: true } image)
                draw.Image(image, Rect.FromCenterSize(tile.Center, new Vector2(18.0f * z, 18.0f * z)));
            else
                draw.Icon(node.Icon, tile.Center, 17.0f * z, Fade(icon, strength));
        }

        private void DrawText(Painter draw, GraphNode node, Rect rect, float strength)
        {
            float z = Zoom;
            if (node.Shape == GraphNodeShape.Row)
            {
                using (Gui.Font(FontStyle.Default, 11.0f * z))
                {
                    float detail = DrawDetail(draw, node, new Vector2(rect.max.x - 9.0f * z, rect.Center.y), strength);
                    string line = Fit(node.Title, node.Width - 40.0f - detail, 11.0f);
                    draw.Text(new Vector2(rect.min.x + 25.0f * z, rect.Center.y - Gui.MeasureText(line).y * 0.5f), Fade(Text, 0.8f * strength), line);
                }
                return;
            }
            float x = rect.min.x + (node.IsPill ? 40.0f : 48.0f) * z;
            float room = node.Width - (node.IsPill ? 40.0f : 48.0f) - 10.0f;
            float side = 0.0f;
            if (node.Issues.Length > 0)
                side += 16.0f;
            if (node.Locked)
            {
                draw.Icon(Icon.Lock, new Vector2(rect.max.x - 15.0f * z, rect.min.y + 16.0f * z), 12.0f * z, Fade(Dim, strength));
                side += 18.0f;
            }
            if (node.Badge is { } badge)
            {
                float width;
                using (Gui.Font(FontStyle.Bold, 10.0f * z))
                    width = Gui.MeasureText(badge.Text).x + 14.0f * z;
                DrawChip(draw, new Vector2(rect.max.x - 9.0f * z - width, rect.min.y + 16.0f * z), badge, 90.0f, strength);
                side += width / z + 6.0f;
            }
            string overrides = node.Overrides > 0 ? node.Overrides.ToString() : string.Empty;
            if (overrides.Length > 0)
                side += 20.0f;
            using (Gui.Font(FontStyle.Bold, 12.0f * z))
            {
                string title = Fit(node.Title, room - side, 12.0f);
                Vector2 size = Gui.MeasureText(title);
                float y = node.IsPill ? rect.Center.y - size.y * 0.5f : rect.min.y + 16.0f * z - size.y * 0.5f;
                draw.Text(new Vector2(x, y), Fade(Text, strength), title);
                float after = x + size.x + 5.0f * z;
                if (node.Issues.Length > 0)
                {
                    draw.Icon(Icon.Warning, new Vector2(after + 6.0f * z, y + size.y * 0.5f), 12.0f * z, Issue);
                    after += 16.0f * z;
                }
                if (overrides.Length > 0)
                {
                    Vector2 c = new(after + 4.0f * z, y + size.y * 0.5f);
                    float r = 3.6f * z;
                    Color32 amber = new(240, 184, 74);
                    draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), amber);
                    draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), amber);
                    draw.Text(new Vector2(after + 9.0f * z, y), amber, overrides);
                }
            }
            if (node.IsPill)
                return;
            using (Gui.Font(FontStyle.Default, 11.0f * z))
            {
                float line = rect.min.y + 34.0f * z;
                if (node.Chip is { } chip)
                {
                    float width = DrawChip(draw, new Vector2(x, line), chip, 90.0f, strength);
                    x += width + 6.0f * z;
                    room -= width / z + 6.0f;
                }
                if (node.Detail.Length > 0)
                    room -= DrawDetail(draw, node, new Vector2(rect.max.x - 9.0f * z, line), strength) + 6.0f;
                string summary = Fit(node.Summary, room, 11.0f);
                Vector2 size = Gui.MeasureText(summary);
                Color32 color = node.SummaryIsBad ? Issue : node.Shape == GraphNodeShape.Signal ? SignalText : Dim;
                draw.Text(new Vector2(x, line - size.y * 0.5f), Fade(color, strength), summary);
            }
        }

        // The Detail with its right middle at place; returns its width in graph units.
        private float DrawDetail(Painter draw, GraphNode node, Vector2 place, float strength)
        {
            string text = Fit(node.Detail, 80.0f, 11.0f);
            Vector2 size = Gui.MeasureText(text);
            draw.Text(new Vector2(place.x - size.x, place.y - size.y * 0.5f), Fade(DetailColor, strength), text);
            return size.x / Zoom;
        }

        // A filled label with its left middle at place; returns its width on the canvas.
        private float DrawChip(Painter draw, Vector2 place, GraphChip chip, float most, float strength = 1.0f)
        {
            using (Gui.Font(FontStyle.Bold, 10.0f * Zoom))
            {
                string text = Fit(chip.Text, most, 10.0f);
                Vector2 size = Gui.MeasureText(text);
                float width = size.x + 14.0f * Zoom;
                draw.RectFilled(Rect.FromXYWH(place.x, place.y - 7.5f * Zoom, width, 15.0f * Zoom), Fade(chip.Color, strength), 7.5f * Zoom);
                draw.Text(new Vector2(place.x + 7.0f * Zoom, place.y - size.y * 0.5f), new Color32(16, 21, 29), text);
                return width;
            }
        }

        private bool IsUsed(GraphNode node, string pin) => _used.Contains((node.Id, pin));

        private void DrawPins(Painter draw, GraphNode node, bool hovered)
        {
            float z = Zoom;
            Rect bounds = node.Bounds;
            bool linking = _drag is Drag.Link or Drag.LinkBack or Drag.Relink;
            bool show = hovered && !ReadOnly || linking;
            bool inputs = _drag is not Drag.LinkBack, outputs = _drag is not (Drag.Link or Drag.Relink);
            using (Gui.Font(FontStyle.Default, 11.0f * z))
            {
                for (int i = 0; i < node.Pins.Count; i++)
                {
                    GraphPin pin = node.Pins[i];
                    Vector2 at = ToCanvas(NodeGraphLayout.PinRight(bounds, i));
                    Color32 color = pin.IsBad ? Issue : pin.IsSignal ? SignalText : new Color32(159, 180, 211);
                    float x = at.x - 14.0f * z;
                    string label = Fit(pin.Label, pin.Chip is null ? node.Width - 50.0f : node.Width - 110.0f, 11.0f);
                    Vector2 size = Gui.MeasureText(label);
                    if (pin.Chip is { } chip)
                    {
                        float width;
                        using (Gui.Font(FontStyle.Bold, 10.0f * z))
                            width = Gui.MeasureText(Fit(chip.Text, 50.0f, 10.0f)).x + 14.0f * z;
                        DrawChip(draw, new Vector2(x - width, at.y), chip, 50.0f);
                        x -= width + 5.0f * z;
                    }
                    if (pin.IsHot)
                        draw.RectFilled(Rect.FromXYWH(x - size.x - 22.0f * z, at.y - 10.0f * z, size.x + 34.0f * z, 20.0f * z), new Color32(36, 69, 63), 4.0f * z);
                    draw.Text(new Vector2(x - size.x, at.y - size.y * 0.5f), color, label);
                    if (pin.IsSignal)
                        draw.Icon(Icon.Signal, new Vector2(x - size.x - 9.0f * z, at.y), 11.0f * z, color);
                    bool used = IsUsed(node, pin.Key);
                    Dot(draw, at, used ? pin.IsBad ? Issue : pin.IsSignal ? SignalText : new Color32(127, 166, 220) : PinIdle, outputs ? 1.0f : 0.25f,
                        hovered && HoveredPin == pin.Key);
                }
                bool nextRight = IsUsed(node, "next:right"), nextBottom = IsUsed(node, "next:bottom");
                if (node.HasNext)
                {
                    bool pointed = hovered && HoveredPin == NextPin;
                    if (nextBottom || !nextRight || show)
                        Next(draw, ToCanvas(NodeGraphLayout.NextBottom(bounds)), node.Concurrent, false, nextBottom, outputs, pointed);
                    if (nextRight || show)
                        Next(draw, ToCanvas(NodeGraphLayout.NextRight(bounds)), node.Concurrent, true, nextRight, outputs, pointed);
                    if (node.NextLabel is { } label)
                        using (Gui.Font(FontStyle.Default, 10.0f * z))
                        {
                            Vector2 size = Gui.MeasureText(label);
                            draw.Text(nextRight && !nextBottom ? ToCanvas(new Vector2(bounds.max.x + 8.0f, bounds.min.y + 6.0f)) : ToCanvas(new Vector2(bounds.min.x + 36.0f, bounds.max.y + 1.0f)), Dim, label);
                        }
                }
            }
            bool lives = IsUsed(node, LivesPin);
            if (node.HasLives && (lives || hovered || linking && _dragPin == LivesPin))
            {
                float size = 8.0f * z * (hovered && HoveredPin == LivesPin ? 1.35f : 1.0f);
                Vector2 at = ToCanvas(NodeGraphLayout.LivesBottom(bounds));
                draw.RectFilled(Rect.FromCenterSize(at, new Vector2(size + 4.0f * z, size + 4.0f * z)), Background);
                draw.RectFilled(Rect.FromCenterSize(at, new Vector2(size, size)), Fade(lives || hovered && HoveredPin == LivesPin ? Life : PinIdle, outputs ? 1.0f : 0.25f), 1.0f * z);
            }
            if (!node.HasInput)
                return;
            bool top = IsUsed(node, "in:top"), side = IsUsed(node, "in:left");
            float alpha = inputs ? 1.0f : 0.25f;
            float grow = hovered && HoveredPin == "in" ? 1.35f : 1.0f;
            if (top || show)
                draw.RectFilled(Rect.FromCenterSize(ToCanvas(NodeGraphLayout.InputTop(bounds)), new Vector2(14.0f * z * grow, 4.0f * z * grow)), Fade(top ? PinUsed : PinIdle, alpha), 2.0f * z);
            if (side || show)
                draw.RectFilled(Rect.FromCenterSize(ToCanvas(NodeGraphLayout.InputLeft(bounds)), new Vector2(4.0f * z * grow, 14.0f * z * grow)), Fade(side ? PinUsed : PinIdle, alpha), 2.0f * z);
        }

        private void Dot(Painter draw, Vector2 at, Color32 color, float alpha, bool hovered)
        {
            float radius = 4.5f * Zoom * (hovered ? 1.35f : 1.0f);
            draw.CircleFilled(at, radius + 2.0f * Zoom, Background);
            draw.CircleFilled(at, radius, Fade(color, alpha));
        }

        private void Next(Painter draw, Vector2 at, bool concurrent, bool side, bool used, bool enabled, bool hovered)
        {
            Color32 color = used ? PinUsed : PinIdle;
            float alpha = enabled ? 1.0f : 0.25f, z = Zoom;
            if (!concurrent)
            {
                Dot(draw, at, color, alpha, hovered);
                return;
            }
            Vector2 size = side ? new Vector2(7.0f * z, 16.0f * z) : new Vector2(16.0f * z, 7.0f * z);
            Rect box = Rect.FromCenterSize(at, size);
            draw.RectFilled(box.Expanded(1.5f * z), Background);
            if (side)
            {
                draw.RectFilled(Rect.FromXYWH(box.min.x, box.min.y, 2.0f * z, box.Height), Fade(color, alpha));
                draw.RectFilled(Rect.FromXYWH(box.max.x - 2.0f * z, box.min.y, 2.0f * z, box.Height), Fade(color, alpha));
            }
            else
            {
                draw.RectFilled(Rect.FromXYWH(box.min.x, box.min.y, box.Width, 2.0f * z), Fade(color, alpha));
                draw.RectFilled(Rect.FromXYWH(box.min.x, box.max.y - 2.0f * z, box.Width, 2.0f * z), Fade(color, alpha));
            }
        }

        private void DrawMarks(Painter draw, GraphNode node, Rect rect, bool hovered)
        {
            float z = Zoom;
            Vector2 mouse = ToGraph(_mouse);
            if (node.CanBreak && (node.Breakpoint != GraphMark.None || hovered || node.State == GraphNodeState.Held))
            {
                Vector2 at = ToCanvas(BreakpointPlace(node));
                bool over = hovered && BreakpointAt(node, mouse);
                if (node.State == GraphNodeState.Held)
                {
                    draw.RectFilled(Rect.FromXYWH(at.x - 9.0f * z, at.y - 4.0f * z, 9.0f * z, 8.0f * z), HeldColor);
                    draw.TriangleFilled(new Vector2(at.x, at.y - 9.0f * z), new Vector2(at.x + 9.0f * z, at.y), new Vector2(at.x, at.y + 9.0f * z), HeldColor);
                }
                else
                {
                    draw.CircleFilled(at, 8.5f * z, Background);
                    if (node.Breakpoint == GraphMark.Off)
                        draw.Circle(at, 6.5f * z, new Color32(168, 82, 76), 2.0f * z);
                    else
                        draw.CircleFilled(at, 6.5f * z, node.Breakpoint == GraphMark.On ? new Color32(229, 83, 75) : new Color32(138, 61, 56, (byte)(over ? 255 : 150)));
                }
            }
            if (!node.Bookmarked && (!hovered || ReadOnly))
                return;
            bool pointed = hovered && BookmarkAt(node, mouse);
            Color32 color = node.Bookmarked ? BookmarkColor : new Color32(168, 98, 47, (byte)(pointed ? 255 : 178));
            float x = rect.max.x - 23.0f * z, y = rect.min.y - 5.0f * z, w = 11.0f * z, h = 14.0f * z, cut = h * 0.72f;
            draw.RectFilled(Rect.FromXYWH(x, y, w, cut), color);
            draw.TriangleFilled(new Vector2(x, y + cut), new Vector2(x + w * 0.5f, y + cut), new Vector2(x, y + h), color);
            draw.TriangleFilled(new Vector2(x + w * 0.5f, y + cut), new Vector2(x + w, y + cut), new Vector2(x + w, y + h), color);
        }

        private string[] NoteOf(GraphNode node)
        {
            float width = NodeGraphLayout.NoteWidth(node.Width);
            if (_notes.TryGetValue((node.Note, (int)width), out string[]? cached))
                return cached;
            if (_notes.Count > 2000)
                _notes.Clear();
            List<string> lines = new();
            using (Gui.Font(FontStyle.Default, NodeGraphLayout.NoteSize))
            {
                foreach (string paragraph in node.Note.Replace("\r", string.Empty).Split('\n'))
                {
                    string line = string.Empty;
                    foreach (string word in paragraph.Split(' '))
                    {
                        string longer = line.Length == 0 ? word : line + " " + word;
                        if (line.Length > 0 && Gui.MeasureText(longer).x > width)
                        {
                            lines.Add(line);
                            line = word;
                        }
                        else
                            line = longer;
                    }
                    lines.Add(line);
                }
            }
            if (lines.Count > NodeGraphLayout.NoteLines)
            {
                lines.RemoveRange(NodeGraphLayout.NoteLines, lines.Count - NodeGraphLayout.NoteLines);
                lines[^1] += "...";
            }
            return _notes[(node.Note, (int)width)] = lines.ToArray();
        }

        private void DrawNote(Painter draw, GraphNode node, Rect rect)
        {
            string[] lines = NoteOf(node);
            using (Gui.Font(FontStyle.Default, NodeGraphLayout.NoteSize * Zoom))
                for (int i = 0; i < lines.Length; i++)
                    draw.Text(new Vector2(rect.min.x + 37.0f * Zoom, rect.max.y + (NoteGap(node) + i * NodeGraphLayout.NoteLine) * Zoom),
                        node.NoteIsDefault ? new Color32(131, 140, 151) : new Color32(170, 179, 191), lines[i]);
        }

        private void DrawDrag(Painter draw)
        {
            if (_drag == Drag.Box && _moved)
            {
                Rect box = Rect.FromPoints(_dragStart, _mouse);
                draw.RectFilled(box, new Color32(71, 114, 179, 40));
                draw.Rect(box, SelectedRing);
                return;
            }
            if (_drag is not (Drag.Link or Drag.LinkBack or Drag.Relink))
                return;
            string from = _dragId, pin = _dragPin ?? NextPin;
            string? to = HoveredNode;
            string? refused = null;
            Vector2 end = ToGraph(_mouse);
            if (_drag == Drag.Relink)
            {
                if (Wires.Find(w => w.Id == _dragId) is not { } wire)
                    return;
                from = wire.From;
                pin = wire.Pin;
            }
            if (!_byId.TryGetValue(from, out GraphNode? node))
                return;
            if (_drag == Drag.LinkBack)
            {
                if (to is not null && to != from)
                    refused = _host.CanLink(to, HoveredPin is { } at && at != "in" ? at : NextPin, from);
                _path.Clear();
                _path.Add(end);
                _path.Add(NodeGraphLayout.InputTop(node.Bounds));
            }
            else
            {
                if (to is not null && to != from)
                    refused = _host.CanLink(from, pin, to);
                Rect target = to is not null && to != from && refused is null && _byId.TryGetValue(to, out GraphNode? over) ? over.Bounds : Rect.FromXYWH(end.x, end.y, 1.0f, 1.0f);
                int row = node.Pins.FindIndex(p => p.Key == pin);
                bool side = row >= 0 || NodeGraphLayout.LeavesRight(node.Bounds, target);
                bool onNode = target.Width > 1.0f;
                Vector2 start = row >= 0 ? NodeGraphLayout.PinRight(node.Bounds, row) : side ? NodeGraphLayout.NextRight(node.Bounds) : NodeGraphLayout.NextBottom(node.Bounds);
                if (pin == LivesPin)
                    NodeGraphLayout.RouteLife(_path, node.Bounds, target);
                else
                    NodeGraphLayout.Route(_path, start, !onNode ? end : side ? NodeGraphLayout.InputLeft(target) : NodeGraphLayout.InputTop(target), side, Math.Max(row, 0), Array.Empty<float>());
            }
            Stroke(draw, refused is not null ? Issue : pin == LivesPin && _drag != Drag.LinkBack ? Life : new Color32(238, 242, 248), 2.0f, pin == LivesPin && _drag != Drag.LinkBack);
            if (refused is null)
                return;
            Vector2 size = Gui.MeasureText(refused);
            Rect tip = Rect.FromXYWH(_mouse.x + 14.0f, _mouse.y + 14.0f, size.x + 16.0f, size.y + 6.0f);
            draw.RectFilled(tip, new Color32(27, 27, 27), 3.0f);
            draw.Rect(tip, new Color32(50, 50, 50), 3.0f);
            draw.Text(new Vector2(tip.min.x + 8.0f, tip.min.y + 3.0f), Issue, refused);
        }

        private void DrawMinimap(Painter draw)
        {
            const float width = 190.0f, height = 126.0f;
            _minimap = Rect.FromXYWH(Size.x - width - 8.0f, Size.y - height - 8.0f, width, height);
            if (!ShowMinimap || Size.x < width * 2.0f || Size.y < height * 1.6f)
            {
                _minimap = default;
                return;
            }
            Rect visible = new(ToGraph(default), ToGraph(Size));
            if (_drag != Drag.Minimap)
            {
                Rect all = visible;
                foreach (GraphNode node in Nodes)
                    all.Encapsulate(node.Bounds);
                foreach (GraphArea area in Areas)
                    all.Encapsulate(area.Rect);
                _miniScale = MathF.Min((width - 10.0f) / all.Width, (height - 10.0f) / all.Height);
                _miniOrigin = new Vector2(_minimap.Center.x - all.Center.x * _miniScale, _minimap.Center.y - all.Center.y * _miniScale);
            }
            Rect Place(Rect rect)
            {
                Rect at = Rect.FromXYWH(rect.min.x * _miniScale + _miniOrigin.x, rect.min.y * _miniScale + _miniOrigin.y, MathF.Max(rect.Width * _miniScale, 2.0f), MathF.Max(rect.Height * _miniScale, 2.0f));
                return at;
            }
            draw.RectFilled(_minimap, new Color32(22, 22, 22, 235), 4.0f);
            draw.PushClip(_minimap);
            foreach (GraphArea area in Areas)
                draw.RectFilled(Place(area.Rect), Fade(area.Color ?? new Color32(90, 95, 102), 0.3f));
            foreach (GraphNode node in Nodes)
            {
                Rect at = Place(node.Bounds);
                draw.RectFilled(at, StateColor(node) ?? (node.Shape == GraphNodeShape.Card ? new Color32(106, 113, 123) : ColorsOf(node.Shape).Line));
                if (SelectedNodes.Contains(node.Id))
                    draw.Rect(at, new Color32(143, 184, 240));
                else if (node.Issues.Length > 0)
                    draw.Rect(at, Issue);
            }
            Rect frame = Place(visible);
            draw.RectFilled(frame, new Color32(255, 255, 255, 12));
            draw.Rect(frame, new Color32(169, 180, 196));
            draw.PopClip();
            draw.Rect(_minimap, new Color32(58, 58, 58), 4.0f);
        }

        // Text cut to width graph units in the current font, which is size graph units high.
        private string Fit(string text, float width, float size)
        {
            if (text.Length == 0)
                return text;
            (string, float, float) key = (text, width * 1000.0f + size, Zoom);
            if (_fits.TryGetValue(key, out string? cached))
                return cached;
            if (_fits.Count > 4000)
                _fits.Clear();
            float room = width * Zoom;
            string fitted = text;
            if (Gui.MeasureText(text).x > room)
            {
                int low = 0, high = text.Length;
                while (low < high)
                {
                    int middle = (low + high + 1) / 2;
                    if (Gui.MeasureText(text[..middle] + "...").x <= room)
                        low = middle;
                    else
                        high = middle - 1;
                }
                fitted = text[..low].TrimEnd() + "...";
            }
            return _fits[key] = fitted;
        }
    }
}
