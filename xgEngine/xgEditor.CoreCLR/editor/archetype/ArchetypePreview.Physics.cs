// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The preview's physics overlay: each body's colliders in its own colour (triggers dashed), the selected Object's
    // Jointer (anchor, axis and limits), and the pose of a Jointer moved by its Preview slider.
    public sealed unsafe partial class ArchetypePreview
    {
        private readonly record struct Outline(List<DebugLine> Lines, Color32 Color, bool Selected, bool Dashed);

        private readonly List<Outline> _outlines = new();
        private ArchetypeNodeAsset? _jointNode;
        private float[] _jointWorld = ArchetypeMath.Identity();
        private float[] _jointRest = ArchetypeMath.Identity();

        // The bodies of the archetype shown.
        public ArchetypePhysics? Physics { get; set; }
        public bool ShowCollision { get; set; } = true;
        // Colliders left out of the overlay.
        public HashSet<(string Node, int Index)> HiddenColliders { get; } = new();
        // An Object's Jointer moved this far (degrees, or metres for a Slider), with everything under it.
        public (string Node, float Value)? JointPreview { get; set; }

        private bool Moved(ArchetypeToolDriver driver) => JointPreview is not null || SimulationOf(driver) is not null;

        // Where an Object is drawn.
        private float[] PoseOf(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            float[] world = driver.WorldOf(node);
            if (SimulationOf(driver) is { } simulator)
                return simulator.WorldOf(node.Id) ?? world;
            if (JointPreview is not { } preview || driver.Find(preview.Node) is not { } moved || (moved.Id != node.Id && !driver.IsDescendant(node.Id, moved.Id)))
                return world;
            return ArchetypeAssets.Multiply(world, JointMotion(driver.WorldOf(moved), moved, preview.Value));
        }

        private static Vector3 AxisOf(float[] world, int axis) =>
            Normalize(new Vector3(world[axis * 4], world[axis * 4 + 1], world[axis * 4 + 2]));

        private static Vector3 AnchorOf(float[] world, ArchetypeNodeAsset node)
        {
            var p = ArchetypeMath.Transform(world, node.Joint.Anchor[0], node.Joint.Anchor[1], node.Joint.Anchor[2]);
            return new Vector3(p.X, p.Y, p.Z);
        }

        // The world-space motion of a Jointer moved from its authored pose.
        private static float[] JointMotion(float[] world, ArchetypeNodeAsset node, float value)
        {
            float[] motion = ArchetypeMath.Identity();
            Vector3 axis = AxisOf(world, node.JointType == PhysicsJointType.Ball ? (node.Joint.Axis + 1) % 3 : node.Joint.Axis);
            if (node.JointType == PhysicsJointType.Slider)
            {
                (motion[12], motion[13], motion[14]) = (axis.x * value, axis.y * value, axis.z * value);
                return motion;
            }
            Vector3 anchor = AnchorOf(world, node);
            float angle = value * MathF.PI / 180.0f;
            for (int row = 0; row < 3; row++)
            {
                Vector3 turned = Turn(new Vector3(row == 0 ? 1.0f : 0.0f, row == 1 ? 1.0f : 0.0f, row == 2 ? 1.0f : 0.0f), axis, angle);
                (motion[row * 4], motion[row * 4 + 1], motion[row * 4 + 2]) = (turned.x, turned.y, turned.z);
            }
            Vector3 back = Turn(anchor, axis, angle);
            (motion[12], motion[13], motion[14]) = (anchor.x - back.x, anchor.y - back.y, anchor.z - back.z);
            return motion;
        }

        private static Vector3 Turn(Vector3 v, Vector3 axis, float angle)
        {
            float c = MathF.Cos(angle), s = MathF.Sin(angle);
            return v * c + Cross(axis, v) * s + axis * (Dot(axis, v) * (1.0f - c));
        }

        private static Vector3 ToVector(float[] v) => new(v[0], v[1], v[2]);

        internal static ColliderWire WireOf(ArchetypeNodeAsset node, ArchetypeColliderAsset collider) => new()
        {
            Shape = collider.Shape == PhysicsShapeType.Mesh && node.Body == ArchetypeBody.Dynamic ? PhysicsShapeType.ConvexHull : collider.Shape,
            Size = ToVector(collider.Size), Radius = collider.Radius, Height = collider.Height, Center = ToVector(collider.Center),
            Rotation = ToVector(collider.Rotation), Mesh = CollisionMeshDrawer.ParseGuid(collider.Mesh), MeshItem = CollisionMeshDrawer.ParseGuid(collider.MeshItem),
        };

        private void BuildColliders(ArchetypeToolDriver driver, string? selected)
        {
            _outlines.Clear();
            _jointNode = null;
            if (Physics is not { } physics)
                return;
            for (int i = 0; i < physics.Nodes.Count; i++)
            {
                ArchetypeNodeAsset node = physics.Nodes[i];
                bool isSelected = string.Equals(node.Id, selected, StringComparison.OrdinalIgnoreCase);
                float[] matrix = PoseOf(driver, node);
                if (isSelected && node.Parent.Length > 0 && node.JointType != PhysicsJointType.Fixed)
                {
                    _jointNode = node;
                    _jointWorld = matrix;
                    _jointRest = driver.WorldOf(node);
                    if (SimulationOf(driver) is not null && driver.Find(node.Parent) is { } parent)
                        _jointRest = ArchetypeAssets.Multiply(ArchetypeAssets.Multiply(_jointRest, ArchetypeAssets.Invert(driver.WorldOf(parent))), PoseOf(driver, parent));
                }
                if (!ShowCollision || physics.BodyOf[i] < 0)
                    continue;
                TransformData pose = ArchetypeDriver.Decompose(matrix);
                for (int c = 0; c < node.Colliders.Count; c++)
                {
                    ArchetypeColliderAsset collider = node.Colliders[c];
                    if (!collider.HasShape || HiddenColliders.Contains((node.Id, c)))
                        continue;
                    List<DebugLine> lines = new();
                    ColliderGizmos.Capture(lines, pose, WireOf(node, collider));
                    _outlines.Add(new Outline(lines, collider.Trigger ? ArchetypeTones.Trigger : ArchetypeTones.Body(physics.BodyOf[i]), isSelected, collider.Trigger));
                }
            }
        }

        // How far the outlines reach from a point, so colliders bigger than the meshes stay in view.
        private float ColliderReach(Vector3 center)
        {
            float reach = 0.0f;
            foreach (Outline outline in _outlines)
                foreach (DebugLine line in outline.Lines)
                {
                    Vector3 d = new(line.FromX - center.x, line.FromY - center.y, line.FromZ - center.z);
                    reach = MathF.Max(reach, Dot(d, d));
                }
            return MathF.Sqrt(reach);
        }

        private void DrawColliders(Painter draw, Vector2 size)
        {
            foreach (Outline outline in _outlines.OrderBy(o => o.Selected))
            {
                Color32 color = outline.Color;
                color.a = (byte)(outline.Selected ? 255 : 120);
                float thickness = outline.Selected ? 2.0f : 1.0f;
                foreach (DebugLine line in outline.Lines)
                    if (Project(size, line.FromX, line.FromY, line.FromZ, out Vector2 a) && Project(size, line.ToX, line.ToY, line.ToZ, out Vector2 b))
                    {
                        if (outline.Dashed)
                            Dashes(draw, a, b, color, thickness);
                        else
                            draw.Line(a, b, color, thickness);
                    }
            }
            if (_jointNode is { } node)
                DrawJoint(draw, size, node);
            if (ShowCollision && Physics is { Bodies.Count: > 0 } physics)
                DrawLegend(draw, size, physics);
        }

        private static void Dashes(Painter draw, Vector2 a, Vector2 b, Color32 color, float thickness)
        {
            float dx = b.x - a.x, dy = b.y - a.y;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (length <= 6.0f)
            {
                if (((int)((a.x + a.y) / 5.0f) & 1) == 0)
                    draw.Line(a, b, color, thickness);
                return;
            }
            int steps = Math.Min((int)(length / 5.0f), 200);
            for (int i = 0; i < steps; i += 2)
                draw.Line(new Vector2(a.x + dx * i / steps, a.y + dy * i / steps), new Vector2(a.x + dx * (i + 1) / steps, a.y + dy * (i + 1) / steps), color, thickness);
        }

        private void DrawLegend(Painter draw, Vector2 size, ArchetypePhysics physics)
        {
            float line = MathF.Ceiling(Gui.MeasureText("A").y) + 2.0f;
            int shown = Math.Min(physics.Bodies.Count, 6);
            bool trigger = physics.Nodes.Where((_, i) => physics.BodyOf[i] >= 0).Any(n => n.Colliders.Any(c => c.Trigger));
            float y = size.y - 6.0f - line * (shown + (trigger ? 2 : 1));
            void Row(Color32 color, string text)
            {
                draw.RectFilled(Rect.FromXYWH(8.0f, y + line * 0.5f - 4.0f, 8.0f, 8.0f), color, 2.0f);
                draw.Text(new Vector2(20.0f, y), Style.Color(StyleColor.TextDim), text);
                y += line;
            }
            for (int i = 0; i < shown; i++)
                Row(ArchetypeTones.Body(i), $"Body {i + 1}");
            if (trigger)
                Row(ArchetypeTones.Trigger, "Trigger");
        }

        private void Segment(Painter draw, Vector2 size, Vector3 from, Vector3 to, Color32 color, float thickness)
        {
            if (Project(size, from.x, from.y, from.z, out Vector2 a) && Project(size, to.x, to.y, to.z, out Vector2 b))
                draw.Line(a, b, color, thickness);
        }

        // The anchor and axis of the selected Object's Jointer, with its limits: an arc for a Hinge, a track for a Slider, a
        // cone for a Ball and the two reaches of a Distance.
        private void DrawJoint(Painter draw, Vector2 size, ArchetypeNodeAsset node)
        {
            Color32 color = ArchetypeTones.Joint;
            Color32 faint = new(color.r, color.g, color.b, 130);
            ArchetypeJointAsset joint = node.Joint;
            Vector3 anchor = AnchorOf(_jointRest, node);
            Vector3 axis = AxisOf(_jointRest, joint.Axis);
            Vector3 side = AxisOf(_jointRest, (joint.Axis + 1) % 3);
            float reach = _radius * 0.45f;
            switch (node.JointType)
            {
                case PhysicsJointType.Hinge:
                {
                    Segment(draw, size, anchor - axis * reach, anchor + axis * reach, color, 2.0f);
                    Vector3 toward = new(_jointRest[12] - anchor.x, _jointRest[13] - anchor.y, _jointRest[14] - anchor.z);
                    toward = toward - axis * Dot(toward, axis);
                    Vector3 arm = MathF.Sqrt(Dot(toward, toward)) > _radius * 0.02f ? Normalize(toward) : side;
                    float min = joint.Limits ? joint.Min : -180.0f, max = joint.Limits ? joint.Max : 180.0f;
                    const int steps = 32;
                    Vector3 previous = default;
                    for (int i = 0; i <= steps; i++)
                    {
                        Vector3 point = anchor + Turn(arm, axis, (min + (max - min) * i / steps) * MathF.PI / 180.0f) * reach;
                        if (i > 0)
                            Segment(draw, size, previous, point, color, 1.5f);
                        if (joint.Limits && (i == 0 || i == steps))
                            Segment(draw, size, anchor, point, faint, 1.5f);
                        previous = point;
                    }
                    if (JointPreview is { } preview)
                        Segment(draw, size, anchor, anchor + Turn(arm, axis, preview.Value * MathF.PI / 180.0f) * reach, color, 2.5f);
                    break;
                }
                case PhysicsJointType.Slider:
                {
                    float min = joint.Limits ? joint.Min : -reach, max = joint.Limits ? joint.Max : reach;
                    Segment(draw, size, anchor + axis * min, anchor + axis * max, color, 2.0f);
                    if (joint.Limits)
                        foreach (float end in new[] { min, max })
                            Segment(draw, size, anchor + axis * end - side * (reach * 0.15f), anchor + axis * end + side * (reach * 0.15f), color, 2.0f);
                    break;
                }
                case PhysicsJointType.Ball:
                {
                    Segment(draw, size, anchor, anchor + axis * reach, color, 2.0f);
                    Vector3 tilted = Turn(axis, side, joint.Swing * MathF.PI / 180.0f);
                    const int steps = 32;
                    Vector3 previous = anchor + tilted * reach;
                    for (int i = 1; i <= steps; i++)
                    {
                        Vector3 point = anchor + Turn(tilted, axis, MathF.Tau * i / steps) * reach;
                        Segment(draw, size, previous, point, color, 1.5f);
                        if (i % 8 == 0)
                            Segment(draw, size, anchor, point, faint, 1.0f);
                        previous = point;
                    }
                    break;
                }
                case PhysicsJointType.Distance:
                    foreach (float radius in new[] { joint.Min, joint.Max })
                        if (radius > 0.0f)
                            for (int i = 0; i < 32; i++)
                                Segment(draw, size, anchor + Turn(side, axis, MathF.Tau * i / 32.0f) * radius, anchor + Turn(side, axis, MathF.Tau * (i + 1) / 32.0f) * radius,
                                    radius == joint.Max ? color : faint, 1.5f);
                    break;
                default:
                    for (int i = 0; i < 3; i++)
                    {
                        bool free = joint.Axes[i].Mode != PhysicsAxisMode.Locked || joint.Axes[i + 3].Mode != PhysicsAxisMode.Locked;
                        Vector3 direction = AxisOf(_jointRest, i);
                        Segment(draw, size, anchor - direction * (reach * 0.5f), anchor + direction * (reach * 0.5f), free ? color : faint, free ? 2.0f : 1.0f);
                    }
                    break;
            }
            Vector3 held = AnchorOf(_jointWorld, node);
            if (Project(size, held.x, held.y, held.z, out Vector2 center))
            {
                draw.CircleFilled(center, 4.0f, color);
                draw.Circle(center, 6.0f, new Color32(20, 20, 24, 200), 1.5f);
            }
        }
    }
}
