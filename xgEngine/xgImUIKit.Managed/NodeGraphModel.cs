// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // What a node looks like: a filled card (Step), an outlined composition, a round Join tile, pills for Start and Entry,
    // a card with a round right end (Terminus) or a round left end (Signal).
    public enum GraphNodeShape
    {
        Card,
        Composition,
        Join,
        Start,
        Entry,
        Terminus,
        Signal,
        // One line, for long lists.
        Row,
    }

    public enum GraphNodeState
    {
        None,
        Running,
        WindingDown,
        Suspended,
        Waiting,
        Done,
        Failed,
        // Paused at a breakpoint, before it starts.
        Held,
    }

    public enum GraphMark
    {
        None,
        On,
        Off,
    }

    // A small coloured label on a node or a pin row.
    public readonly record struct GraphChip(string Text, Color32 Color);

    // A named output at the right side: a branch, or a signal (dashed wire).
    public sealed class GraphPin
    {
        public string Key = string.Empty;
        public string Label = string.Empty;
        public bool IsSignal;
        public bool IsBad;
        public bool IsHot;
        public string? Tooltip;
        public GraphChip? Chip;
    }

    // One node as the graph shows it. The host fills it from its own data.
    public sealed class GraphNode
    {
        public string Id = string.Empty;
        public Vector2 Position;
        public GraphNodeShape Shape;
        public string Title = string.Empty;
        public string Summary = string.Empty;
        public bool SummaryIsBad;
        public Icon Icon;
        // Drawn in place of Icon when set.
        public Texture? Image;
        // Null: light on the tile. A running node keeps its own colours.
        public Color32? IconColor;
        public Color32 Tile;
        public GraphChip? Chip;
        // The number of overridden values, shown after a diamond.
        public int Overrides;
        public readonly List<GraphPin> Pins = new();
        public bool HasInput = true;
        public bool HasNext = true;
        // Shows a square at the lower right, NodeGraph.LivesPin: what is linked to it ends with this node.
        public bool HasLives;
        // The next node starts as soon as this one started: a double line instead of a dot.
        public bool Concurrent;
        // Names the next output ("Done").
        public string? NextLabel;
        public string Note = string.Empty;
        public bool NoteIsDefault;
        // Everything wrong with it, one per line; empty without issues.
        public string Issues = string.Empty;
        public bool Bookmarked;
        public bool CanBreak = true;
        public GraphMark Breakpoint;

        public GraphNodeState State;
        // 0 to 1 while running; below 0 when the time isn't known.
        public float Progress = -1.0f;
        public bool Muted;
        // Shown as running without running.
        public bool ActedOut;
        // Small icons on a faint tile, in place of Icon.
        public (Icon Icon, Color32 Color)[] Parts = Array.Empty<(Icon, Color32)>();
        // At the right end of the title.
        public GraphChip? Badge;
        // At the right end of the second line (of the only one in a Row).
        public string Detail = string.Empty;
        // 0 to 1: a bar along the bottom; below 0 without one.
        public float Weight = -1.0f;
        public bool Highlighted;
        // A lock at the right end of the title.
        public bool Locked;

        public bool IsPill => Shape is GraphNodeShape.Start or GraphNodeShape.Entry;
        public float Width => IsPill ? NodeGraphLayout.PillWidth : NodeGraphLayout.NodeWidth;
        public float Height => IsPill ? NodeGraphLayout.PillHeight : Shape == GraphNodeShape.Row ? NodeGraphLayout.RowHeight : Pins.Count > 0 ? NodeGraphLayout.PinTop + 5.0f + Pins.Count * NodeGraphLayout.PinStep : NodeGraphLayout.NodeHeight;
        public Rect Bounds => Rect.FromXYWH(Position.x, Position.y, Width, Height);
    }

    public sealed class GraphWire
    {
        public string Id = string.Empty;
        public string From = string.Empty;
        // NodeGraph.NextPin or a GraphPin.Key.
        public string Pin = NodeGraph.NextPin;
        public string To = string.Empty;
        public bool IsSignal;
        // Reroute points as x, y pairs.
        public List<float> Points = new();
        // From LivesPin: dashed violet, not part of the flow.
        public bool IsLife => Pin == NodeGraph.LivesPin;
        // Its place among several wires of one pin, 0 when it is the only one.
        public int Order;
        public bool Lit;
        // In place of the colour of its kind.
        public Color32? Color;
        public bool Dashed;
        // Leaves at the right (true) or the bottom; null: whichever is closer.
        public bool? Side;
    }

    // A coloured area behind the nodes.
    public sealed class GraphArea
    {
        public string Id = string.Empty;
        public Rect Rect;
        public string Text = string.Empty;
        // Null for the neutral grey.
        public Color32? Color;
    }

    public enum GraphHit
    {
        Empty,
        Node,
        Wire,
        Area,
    }

    // What the graph's owner does. Everything that changes the graph goes through here, while the mouse is still down where
    // that makes sense (Move, Resize), so the owner's undo groups by mouse press.
    public interface INodeGraphHost
    {
        // Null when the wire is allowed, else the reason shown at the cursor.
        string? CanLink(string from, string pin, string to);
        void Link(string from, string pin, string to);
        void Relink(string wire, string to);
        // A wire was let go over empty space: from an output (pin set), or from an input (pin null).
        void DropLink(string node, string? pin, Vector2 at);
        void MoveNode(string node, Vector2 position);
        void SetArea(string area, Rect rect);
        void SetPoints(string wire, List<float> points);
        void SelectionChanged();
        void Open(string node);
        void OpenMenu(GraphHit hit, string id, Vector2 at);
        void ToggleBookmark(string node);
        void ToggleBreakpoint(string node);
    }

    // Sizes, pin places and wire routes, in graph units.
    public static class NodeGraphLayout
    {
        public const float NodeWidth = 200.0f;
        public const float NodeHeight = 50.0f;
        public const float RowHeight = 24.0f;
        public const float PillWidth = 110.0f;
        public const float PillHeight = 30.0f;
        public const float PinTop = 55.0f;
        public const float PinStep = 20.0f;
        public const float NoteLine = 12.0f;
        public const float NoteSize = 9.0f;
        public const int NoteLines = 3;
        public const float Corner = 9.0f;
        public const float Snap = 10.0f;
        // The spine: icons and vertical wires share it.
        public const float Spine = 25.0f;

        public static float NoteWidth(float nodeWidth) => MathF.Max(nodeWidth - 42.0f, 150.0f);

        public static Vector2 InputTop(Rect node) => new(node.min.x + Spine, node.min.y);
        public static Vector2 InputLeft(Rect node) => new(node.min.x, node.min.y + MathF.Min(Spine, node.Height * 0.5f));
        public static Vector2 NextBottom(Rect node) => new(node.min.x + Spine, node.max.y);
        public static Vector2 NextRight(Rect node) => new(node.max.x, node.min.y + MathF.Min(Spine, node.Height * 0.5f));
        public static Vector2 LivesBottom(Rect node) => new(node.max.x - 14.0f, node.max.y);
        public static Vector2 PinRight(Rect node, int index) => new(node.max.x, node.min.y + PinTop + 10.0f + index * PinStep);

        // Whether the next wire leaves at the right side instead of the bottom. The closer angle wins where the target has
        // room for both; was keeps the side near the halfway angle, so the wire doesn't flicker.
        public static bool LeavesRight(Rect from, Rect to, bool? was = null)
        {
            bool right = to.min.x >= from.max.x + 24.0f;
            bool down = to.min.y >= from.max.y + 12.0f;
            if (right != down)
                return right;
            if (!right)
                return false;
            float x = MathF.Abs(to.Center.x - from.Center.x), y = MathF.Abs(to.Center.y - from.Center.y);
            return was switch
            {
                true => x * 1.2f > y,
                false => x > y * 1.2f,
                _ => x > y,
            };
        }

        // The corner points from a to b. side: leaves at the right and arrives at the left, else from bottom to top.
        public static void Route(List<Vector2> path, Vector2 a, Vector2 b, bool side, int lane, IReadOnlyList<float> points)
        {
            path.Clear();
            path.Add(a);
            if (points.Count >= 2)
            {
                for (int i = 0; i + 1 < points.Count; i += 2)
                    path.Add(new Vector2(points[i], points[i + 1]));
            }
            else if (side)
            {
                if (b.x >= a.x + 24.0f)
                {
                    if (MathF.Abs(a.y - b.y) > 0.5f)
                    {
                        float middle = a.x + MathF.Max(12.0f, (b.x - a.x) * 0.5f - lane * 8.0f);
                        path.Add(new Vector2(middle, a.y));
                        path.Add(new Vector2(middle, b.y));
                    }
                }
                else
                {
                    float below = MathF.Max(a.y, b.y) + 60.0f;
                    path.Add(new Vector2(a.x + 20.0f, a.y));
                    path.Add(new Vector2(a.x + 20.0f, below));
                    path.Add(new Vector2(b.x - 20.0f, below));
                    path.Add(new Vector2(b.x - 20.0f, b.y));
                }
            }
            else if (b.y >= a.y + 12.0f)
            {
                if (MathF.Abs(a.x - b.x) > 0.5f)
                {
                    float middle = (a.y + b.y) * 0.5f;
                    path.Add(new Vector2(a.x, middle));
                    path.Add(new Vector2(b.x, middle));
                }
            }
            else
            {
                float beside = MathF.Min(a.x, b.x) - 55.0f;
                path.Add(new Vector2(a.x, a.y + 15.0f));
                path.Add(new Vector2(beside, a.y + 15.0f));
                path.Add(new Vector2(beside, b.y - 15.0f));
                path.Add(new Vector2(b.x, b.y - 15.0f));
            }
            path.Add(b);
        }

        // From the square of a node down to one below it: into its left side when there is room for that, else into its top.
        public static void RouteLife(List<Vector2> path, Rect from, Rect to)
        {
            Vector2 a = LivesBottom(from), left = InputLeft(to);
            if (left.x >= a.x + 16.0f && left.y >= a.y + 12.0f)
            {
                path.Clear();
                path.Add(a);
                path.Add(new Vector2(a.x, left.y));
                path.Add(left);
            }
            else
                Route(path, a, InputTop(to), false, 0, Array.Empty<float>());
        }

        // The path with its corners rounded.
        public static void Round(List<Vector2> path, List<Vector2> smooth, float radius = Corner)
        {
            smooth.Clear();
            if (path.Count == 0)
                return;
            smooth.Add(path[0]);
            for (int i = 1; i + 1 < path.Count; i++)
            {
                Vector2 before = path[i - 1], corner = path[i], after = path[i + 1];
                float into = Distance(before, corner), away = Distance(corner, after);
                float reach = MathF.Min(radius, MathF.Min(into, away) * 0.5f);
                if (reach < 0.5f)
                {
                    smooth.Add(corner);
                    continue;
                }
                Vector2 from = Toward(corner, before, reach / into), to = Toward(corner, after, reach / away);
                for (int step = 0; step <= 4; step++)
                {
                    float t = step / 4.0f, u = 1.0f - t;
                    smooth.Add(new Vector2(u * u * from.x + 2.0f * u * t * corner.x + t * t * to.x, u * u * from.y + 2.0f * u * t * corner.y + t * t * to.y));
                }
            }
            smooth.Add(path[^1]);
        }

        public static float Distance(Vector2 a, Vector2 b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

        public static Vector2 Toward(Vector2 a, Vector2 b, float t) => new(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);

        // The distance of p to the path, and the segment it is closest to.
        public static float DistanceTo(IReadOnlyList<Vector2> path, Vector2 p, out int segment)
        {
            float best = float.MaxValue;
            segment = -1;
            for (int i = 0; i + 1 < path.Count; i++)
            {
                Vector2 a = path[i], b = path[i + 1];
                float dx = b.x - a.x, dy = b.y - a.y, square = dx * dx + dy * dy;
                float t = square <= 0.0f ? 0.0f : Math.Clamp(((p.x - a.x) * dx + (p.y - a.y) * dy) / square, 0.0f, 1.0f);
                float distance = Distance(p, new Vector2(a.x + dx * t, a.y + dy * t));
                if (distance < best)
                {
                    best = distance;
                    segment = i;
                }
            }
            return best;
        }
    }
}
