// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // Shaded 3D shapes projected into a Scene view and painted over it: always on top, smooth edges.
    internal readonly struct GizmoPainter
    {
        public static readonly Color32[] AxisColors = [new(208, 72, 72, 255), new(111, 160, 74, 255), new(79, 135, 214, 255)];
        public static readonly Color32 Hot = new(255, 206, 84, 255);
        public static readonly Color32 Neutral = new(205, 205, 205, 255);
        public static readonly Color32 Locked = new(125, 128, 134, 255);
        public static readonly Color32 Outline = new(111, 160, 232, 220);

        private const int RoundSegments = 20;
        private const int RingSegments = 72;
        private static readonly V3 _light = V3.Normalize(new V3(0.4f, 0.9f, -0.3f));
        private static readonly int[,] _boxEdges = { { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 }, { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };

        private readonly Painter _draw;
        private readonly ViewProjector _view;

        public GizmoPainter(Painter draw, in ViewProjector view)
        {
            _draw = draw;
            _view = view;
        }

        public static Color32 Fade(Color32 color, float alpha) => new(color.r, color.g, color.b, (byte)Math.Clamp(color.a * alpha, 0.0f, 255.0f));

        private static Color32 Shade(Color32 color, float light) => new(
            (byte)MathF.Min(color.r * light, 255.0f), (byte)MathF.Min(color.g * light, 255.0f), (byte)MathF.Min(color.b * light, 255.0f), color.a);

        public void Line(V3 a, V3 b, Color32 color, float thickness)
        {
            if (_view.Clip(ref a, ref b) && _view.Project(a, out Vector2 pa) && _view.Project(b, out Vector2 pb))
                _draw.Line(pa, pb, color, thickness);
        }

        private void Triangle(Vector2 a, Vector2 b, Vector2 c, Color32 color)
        {
            if ((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x) < 0.0f)
                (b, c) = (c, b);
            _draw.TriangleFilled(a, b, c, color);
        }

        public void Quad(V3 a, V3 b, V3 c, V3 d, Color32 fill, Color32 line)
        {
            if (!_view.Project(a, out Vector2 pa) || !_view.Project(b, out Vector2 pb) || !_view.Project(c, out Vector2 pc) || !_view.Project(d, out Vector2 pd))
                return;
            Triangle(pa, pb, pc, fill);
            Triangle(pa, pc, pd, fill);
            if (fill.a == 255)
                _draw.Line(pa, pc, fill);
            _draw.Polyline([pa, pb, pc, pd], line, true, 1.5f);
        }

        public void Box(V3 center, V3[] axes, float half, Color32 color)
        {
            List<(float Depth, V3[] Corners, Color32 Color)> faces = new();
            for (int a = 0; a < 3; a++)
                for (int side = -1; side <= 1; side += 2)
                {
                    V3 normal = axes[a] * side;
                    V3 middle = center + normal * half;
                    if (V3.Dot(normal, _view.ToEye(middle)) <= 0.0f)
                        continue;
                    V3 u = axes[(a + 1) % 3] * half, v = axes[(a + 2) % 3] * half;
                    faces.Add((_view.Depth(middle), [middle + u + v, middle + u - v, middle - u - v, middle - u + v],
                        Shade(color, 0.7f + 0.45f * MathF.Max(0.0f, V3.Dot(normal, _light)))));
                }
            foreach ((_, V3[] c, Color32 shaded) in faces.OrderByDescending(f => f.Depth))
                Quad(c[0], c[1], c[2], c[3], shaded, shaded);
        }

        public void Cone(V3 start, V3 axis, float radius, float length, Color32 color)
        {
            V3 u = GizmoMath.Perpendicular(axis), v = V3.Cross(axis, u);
            V3 tip = start + axis * length;
            Span<V3> round = stackalloc V3[RoundSegments];
            Span<Vector2> points = stackalloc Vector2[RoundSegments];
            if (!_view.Project(tip, out Vector2 top) || !_view.Project(start, out Vector2 middle))
                return;
            for (int i = 0; i < RoundSegments; i++)
            {
                float t = i * MathF.Tau / RoundSegments;
                round[i] = u * MathF.Cos(t) + v * MathF.Sin(t);
                if (!_view.Project(start + round[i] * radius, out points[i]))
                    return;
            }
            for (int i = 0; i < RoundSegments; i++)
            {
                V3 normal = V3.Normalize(V3.Normalize(round[i] + round[(i + 1) % RoundSegments]) + axis * (radius / length));
                if (V3.Dot(normal, _view.ToEye(tip)) <= 0.0f)
                    continue;
                Color32 shaded = Shade(color, 0.72f + 0.45f * MathF.Max(0.0f, V3.Dot(normal, _light)));
                Triangle(points[i], points[(i + 1) % RoundSegments], top, shaded);
                _draw.Line(points[i], top, shaded);
            }
            if (V3.Dot(-axis, _view.ToEye(start)) <= 0.0f)
                return;
            Color32 dark = Shade(color, 0.6f);
            for (int i = 0; i < RoundSegments; i++)
                Triangle(points[i], points[(i + 1) % RoundSegments], middle, dark);
        }

        // The ring's points and whether each is on the side of the centre facing the camera.
        public static (V3 Point, bool Front)[] RingPoints(in ViewProjector view, V3 center, V3 normal, float radius)
        {
            V3 u = GizmoMath.Perpendicular(normal), v = V3.Cross(normal, u);
            (V3, bool)[] result = new (V3, bool)[RingSegments + 1];
            for (int i = 0; i <= RingSegments; i++)
            {
                float t = i * MathF.Tau / RingSegments;
                V3 d = u * MathF.Cos(t) + v * MathF.Sin(t);
                result[i] = (center + d * radius, V3.Dot(d, view.ToEye(center)) >= -0.02f);
            }
            return result;
        }

        public void Ring(V3 center, V3 normal, float radius, bool front, Color32 color, float thickness)
        {
            (V3 Point, bool Front)[] ring = RingPoints(_view, center, normal, radius);
            List<Vector2> run = new(RingSegments + 1);
            for (int i = 0; i <= RingSegments; i++)
            {
                bool draws = ring[i].Front == front;
                if ((draws || run.Count > 0) && _view.Project(ring[i].Point, out Vector2 p))
                    run.Add(p);
                if (draws && i < RingSegments)
                    continue;
                if (run.Count > 1)
                    _draw.Polyline(run.ToArray(), color, false, thickness);
                run.Clear();
            }
        }

        public void Circle(V3 center, float pixels, Color32 color, float thickness)
        {
            if (_view.Project(center, out Vector2 p))
                _draw.Circle(p, pixels, color, thickness);
        }

        public void Sector(V3 center, V3 normal, V3 from, float angle, float radius, Color32 color)
        {
            angle = Math.Clamp(angle, -MathF.Tau, MathF.Tau);
            int count = Math.Max(2, (int)(MathF.Abs(angle) / MathF.Tau * RingSegments));
            if (!_view.Project(center, out Vector2 middle))
                return;
            Vector2[] points = new Vector2[count + 1];
            for (int i = 0; i <= count; i++)
            {
                V3 d = V3.Transform(from, System.Numerics.Quaternion.CreateFromAxisAngle(normal, angle * i / count));
                if (!_view.Project(center + d * radius, out points[i]))
                    return;
            }
            for (int i = 0; i < count; i++)
                Triangle(middle, points[i], points[i + 1], Fade(color, 0.25f));
            _draw.Line(middle, points[0], color, 1.5f);
            _draw.Line(middle, points[count], color, 1.5f);
        }

        public void BoxOutline(WorldBox box, Color32 color)
        {
            Vector3[] corners = box.Corners();
            for (int i = 0; i < _boxEdges.GetLength(0); i++)
                Line(GizmoMath.V(corners[_boxEdges[i, 0]]), GizmoMath.V(corners[_boxEdges[i, 1]]), color, 1.5f);
        }

        // The world axes as seen by the camera, in the view's top right corner.
        // The axis widget in the view's top-right corner: a knob at both ends of each axis, drawn back to front. Clicking a
        // knob returns its end (axis * 2, + 1 for the negative end), where the view should look from; -1 otherwise.
        public int AxisWidget(Rect view, int forcedClick = -1)
        {
            const float length = 28.0f;
            const float knob = 8.0f;
            Vector2 origin = AxisWidgetOrigin(view);
            V3[] axes = [V3.UnitX, V3.UnitY, V3.UnitZ];
            string[] names = ["X", "Y", "Z"];
            string[] tips = ["Right view (look from +X)", "Left view (look from -X)", "Top view (look from +Y)", "Bottom view (look from -Y)",
                "Back view (look from +Z)", "Front view (look from -Z)"];
            ViewProjector projector = _view;
            _draw.CircleFilled(origin, length + knob + 2.0f, new Color32(16, 17, 20, 70));
            int clicked = forcedClick;
            foreach (int end in Enumerable.Range(0, 6).OrderByDescending(e => V3.Dot(axes[e / 2] * (e % 2 == 0 ? 1.0f : -1.0f), projector.Forward)))
            {
                int axis = end / 2;
                bool negative = end % 2 == 1;
                V3 direction = axes[axis] * (negative ? -1.0f : 1.0f);
                Vector2 tip = new(origin.x + V3.Dot(direction, _view.Right) * length, origin.y - V3.Dot(direction, _view.Up) * length);
                Result hit = Gui.HitArea($"##axis{end}", Rect.FromCenterSize(tip, new Vector2(knob * 2.0f, knob * 2.0f)));
                Gui.Tooltip(tips[end]);
                bool hot = hit.Hovered();
                Color32 color = negative ? Shade(AxisColors[axis], 0.55f) : AxisColors[axis];
                if (!negative)
                    _draw.Line(origin, tip, AxisColors[axis], 2.0f);
                _draw.CircleFilled(tip, negative ? knob - 2.0f : knob, hot ? Shade(color, 1.35f) : color);
                if (hot)
                    _draw.Circle(tip, knob + 1.0f, new Color32(255, 255, 255, 220), 1.5f);
                if (!negative || hot)
                {
                    Vector2 size = Gui.MeasureText(names[axis]);
                    _draw.Text(new Vector2(MathF.Round(tip.x - size.x * 0.5f), MathF.Round(tip.y - size.y * 0.5f)), new Color32(20, 20, 22, 255), names[axis]);
                }
                if (hit.Clicked())
                    clicked = end;
            }
            return clicked;
        }

        public static Vector2 AxisWidgetOrigin(Rect view) => new(view.max.x - 48.0f, view.min.y + 80.0f);

        // A dark chip with the drag's value, below and right of a point and inside the view.
        public void Readout(Rect view, V3 at, string text)
        {
            if (!_view.Project(at, out Vector2 p))
                return;
            using FontScope font = Gui.Font(FontStyle.Mono);
            Vector2 size = Gui.MeasureText(text);
            float x = Math.Clamp(p.x + 26.0f, view.min.x + 4.0f, MathF.Max(view.max.x - size.x - 20.0f, view.min.x + 4.0f));
            float y = Math.Clamp(p.y + 44.0f, view.min.y + 4.0f, MathF.Max(view.max.y - size.y - 12.0f, view.min.y + 4.0f));
            _draw.RectFilled(Rect.FromXYWH(x, y, size.x + 14.0f, size.y + 6.0f), new Color32(16, 17, 20, 230), 2.0f);
            _draw.Text(new Vector2(x + 7.0f, y + 3.0f), Hot, text);
        }
    }
}
