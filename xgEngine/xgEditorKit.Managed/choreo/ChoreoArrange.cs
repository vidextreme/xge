// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.editor
{
    public enum ChoreoArrangeStyle
    {
        CueLine,
        LeftToRight,
        Compact,
        Straighten,
    }

    // Lays out the nodes of a page. sizeOf gives a node's width and its height with the note under it.
    public sealed class ChoreoArrange
    {
        public static readonly (ChoreoArrangeStyle Style, string Name, string Tooltip)[] Styles =
        [
            (ChoreoArrangeStyle.CueLine, "Cue Line", "The order runs down, branches go to the right"),
            (ChoreoArrangeStyle.LeftToRight, "Left to Right", "The order runs to the right, branches hang below"),
            (ChoreoArrangeStyle.Compact, "Compact", "Like Cue Line, with less space between"),
            (ChoreoArrangeStyle.Straighten, "Straighten", "Keeps your layout, lines nodes up and fixes overlaps"),
        ];

        private readonly ChoreoGraphData _graph;
        private readonly Func<ChoreoNode, Vector2> _sizeOf;
        private readonly HashSet<string> _ids;
        private readonly HashSet<string> _placed = new();
        private readonly ChoreoArrangeStyle _style;
        private float _right;
        private float _bottom;

        private ChoreoArrange(ChoreoGraphData graph, HashSet<string> ids, ChoreoArrangeStyle style, Func<ChoreoNode, Vector2> sizeOf)
        {
            _graph = graph;
            _ids = ids;
            _style = style;
            _sizeOf = sizeOf;
        }

        // Arranges the nodes of only when there are several, else the whole page. Comment areas are fitted around what they
        // held.
        public static void Run(ChoreoGraphData graph, string page, IReadOnlyCollection<string> only, ChoreoArrangeStyle style, Func<ChoreoNode, Vector2> sizeOf)
        {
            bool part = only.Count > 1;
            List<ChoreoNode> all = graph.Nodes.Where(n => n.Page == page).ToList();
            List<ChoreoNode> nodes = all.Where(n => !part || only.Contains(n.Id)).ToList();
            if (nodes.Count == 0)
                return;
            List<(ChoreoComment Area, List<ChoreoNode> Nodes)> areas = graph.Comments.Where(c => c.Page == page)
                .Select(c => (c, all.Where(n => n.X >= c.X && n.Y >= c.Y && n.X + sizeOf(n).x <= c.X + c.Width && n.Y + 30.0f <= c.Y + c.Height).ToList())).ToList();
            ChoreoArrange arrange = new(graph, nodes.Select(n => n.Id).ToHashSet(), style, sizeOf);
            if (style == ChoreoArrangeStyle.Straighten)
                arrange.Straighten(nodes);
            else
                arrange.Flow(nodes, part ? nodes.Min(n => n.X) : 0.0f, part ? nodes.Min(n => n.Y) : 0.0f);
            foreach (ChoreoWire wire in graph.Wires)
                if (arrange._ids.Contains(wire.From) && arrange._ids.Contains(wire.To))
                    wire.Points.Clear();
            foreach ((ChoreoComment area, List<ChoreoNode> held) in areas)
            {
                if (!held.Exists(n => arrange._ids.Contains(n.Id)))
                    continue;
                area.X = held.Min(n => n.X) - 30.0f;
                area.Y = held.Min(n => n.Y) - 40.0f;
                area.Width = held.Max(n => n.X + sizeOf(n).x) + 30.0f - area.X;
                area.Height = MathF.Ceiling((held.Max(n => n.Y + sizeOf(n).y) + 30.0f - area.Y) / 10.0f) * 10.0f;
            }
        }

        private void Flow(List<ChoreoNode> nodes, float x, float y)
        {
            _right = x;
            _bottom = y;
            bool any = false;
            IEnumerable<ChoreoNode> first = nodes.Where(n => !_graph.Wires.Exists(w => w.To == n.Id && _ids.Contains(w.From)));
            foreach (ChoreoNode node in nodes.Where(ChoreoEdit.IsFixed).Concat(first).Concat(nodes))
            {
                if (_placed.Contains(node.Id))
                    continue;
                if (_style == ChoreoArrangeStyle.LeftToRight)
                    Across(node, x, any ? _bottom + 60.0f : y);
                else
                    Down(node, any ? _right + 70.0f : x, y);
                any = true;
            }
        }

        private void Place(ChoreoNode node, float x, float y)
        {
            _placed.Add(node.Id);
            node.X = ChoreoEdit.Snap(x);
            node.Y = MathF.Ceiling(y / 10.0f) * 10.0f;
            Vector2 size = _sizeOf(node);
            _right = MathF.Max(_right, node.X + size.x);
            _bottom = MathF.Max(_bottom, node.Y + size.y);
        }

        private List<ChoreoNode> Next(ChoreoNode node, string pin) =>
            _graph.Wires.Where(w => w.From == node.Id && w.Pin == pin && _ids.Contains(w.To) && !_placed.Contains(w.To)).Select(w => _graph.FindNode(w.To)!).ToList();

        private static IEnumerable<string> Pins(ChoreoNode node)
        {
            for (int i = 0; i < node.Branches.Count; i++)
                yield return ChoreoWire.BranchPin(i);
            foreach (ChoreoSignalPin signal in node.Signals)
                yield return ChoreoWire.SignalPin(signal.Name);
        }

        // Puts what follows under the node and its branches to the right. Returns the lowest point used.
        private float Down(ChoreoNode node, float x, float y)
        {
            float gap = _style == ChoreoArrangeStyle.Compact ? 20.0f : 30.0f, step = _style == ChoreoArrangeStyle.Compact ? 240.0f : 270.0f;
            Place(node, x, y);
            float low = node.Y + _sizeOf(node).y, at = node.Y;
            int row = 0;
            foreach (string pin in Pins(node))
            {
                foreach (ChoreoNode branch in Next(node, pin))
                {
                    if (_placed.Contains(branch.Id))
                        continue;
                    float end = Down(branch, node.X + step, MathF.Max(at, node.Y + 40.0f + row * 20.0f));
                    at = end + gap - 10.0f;
                    low = MathF.Max(low, end);
                }
                row++;
            }
            int followers = 0;
            foreach (ChoreoNode next in Next(node, ChoreoWire.NextPin))
                if (!_placed.Contains(next.Id))
                    low = Down(next, followers++ > 0 ? node.X + step : node.X, low + gap);
            return low;
        }

        // Puts what follows to the right of the node and its branches below. Returns the lowest and rightmost points used.
        private (float Low, float Right) Across(ChoreoNode node, float x, float y)
        {
            Place(node, x, y);
            Vector2 size = _sizeOf(node);
            float low = node.Y + size.y, right = node.X + size.x, at = node.Y + (Next(node, ChoreoWire.NextPin).Count > 0 ? 70.0f : 40.0f);
            foreach (string pin in Pins(node))
                foreach (ChoreoNode branch in Next(node, pin))
                {
                    if (_placed.Contains(branch.Id))
                        continue;
                    (float branchLow, float branchRight) = Across(branch, node.X + 270.0f, at);
                    at = branchLow + 30.0f;
                    low = MathF.Max(low, branchLow);
                    right = MathF.Max(right, branchRight);
                }
            float beside = right + 70.0f;
            int followers = 0;
            foreach (ChoreoNode next in Next(node, ChoreoWire.NextPin))
            {
                if (_placed.Contains(next.Id))
                    continue;
                (float nextLow, float nextRight) = Across(next, beside, followers++ > 0 ? low + 30.0f : node.Y);
                low = MathF.Max(low, nextLow);
                right = MathF.Max(right, nextRight);
            }
            return (low, right);
        }

        private void Straighten(List<ChoreoNode> nodes)
        {
            void Line(Func<ChoreoNode, float> get, Action<ChoreoNode, float> set, float reach)
            {
                float? at = null;
                foreach (ChoreoNode node in nodes.OrderBy(get).ToList())
                {
                    if (at is null || get(node) - at > reach)
                        at = ChoreoEdit.Snap(get(node));
                    set(node, at.Value);
                }
            }
            Line(n => n.X, (n, v) => n.X = v, 80.0f);
            Line(n => n.Y, (n, v) => n.Y = v, 25.0f);
            List<ChoreoNode> done = new();
            foreach (ChoreoNode node in nodes.OrderBy(n => n.Y).ThenBy(n => n.X).ToList())
            {
                Vector2 size = _sizeOf(node);
                bool hit = true;
                while (hit)
                {
                    hit = false;
                    foreach (ChoreoNode other in done)
                    {
                        Vector2 taken = _sizeOf(other);
                        if (node.X < other.X + taken.x + 10.0f && other.X < node.X + size.x + 10.0f && node.Y < other.Y + taken.y + 20.0f && other.Y < node.Y + size.y + 20.0f)
                        {
                            node.Y = MathF.Ceiling((other.Y + taken.y + 30.0f) / 10.0f) * 10.0f;
                            hit = true;
                        }
                    }
                }
                done.Add(node);
            }
        }
    }
}
