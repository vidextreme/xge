// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // The Scene view's side of the Mood Map: while the panel is open, the zones the camera is in are drawn bright, with the
    // blend distance dashed and the weight beside the name. While Live Preview is off, a line at the bottom says so.
    internal static class MoodZoneOverlay
    {
        private const int Segments = 48;
        private static readonly int[,] _edges = { { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 }, { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };

        public static void Draw(Painter draw, SceneViewContext context)
        {
            if (!MoodMap.LivePreview)
            {
                Chip(draw, new Vector2(context.ViewRect.Center.x, context.ViewRect.max.y - 18.0f), "Live Preview is off: Mood Zones don't show here", GizmoPainter.Hot);
                return;
            }
            if (!MoodMapPanel.IsShown)
                return;
            ViewProjector view = context.Projector(context.ViewRect);
            GizmoPainter paint = new(draw, view);
            foreach (MoodStackEntry entry in Moods.StackAt(context.CameraPosition))
            {
                ActorID actor = new(entry.Actor);
                if (entry.Layer != MoodLayer.Zone || !(entry.Weight > 0.0f) || !ComponentData.TryGet(actor, out MoodZoneData zone))
                    continue;
                TransformData world = Transform.Exists(actor) ? Transform.Of(actor).World : TransformData.Identity;
                V3 center = GizmoMath.V(world.Position);
                float blend = MathF.Max(zone.BlendDistance, 0.0f);
                if (zone.Shape == MoodZoneShape.Box)
                {
                    System.Numerics.Quaternion turn = new(world.RotationX, world.RotationY, world.RotationZ, world.RotationW);
                    V3 half = new(MathF.Abs(zone.Size.x * 0.5f * world.ScaleX), MathF.Abs(zone.Size.y * 0.5f * world.ScaleY), MathF.Abs(zone.Size.z * 0.5f * world.ScaleZ));
                    Box(paint, center, turn, half, false);
                    if (blend > 0.0f)
                        Box(paint, center, turn, half + new V3(blend), true);
                }
                else if (zone.Shape == MoodZoneShape.Sphere)
                {
                    float radius = MathF.Abs(zone.Size.x) * 0.5f * MathF.Max(MathF.Abs(world.ScaleX), MathF.Max(MathF.Abs(world.ScaleY), MathF.Abs(world.ScaleZ)));
                    Sphere(paint, center, radius, false);
                    if (blend > 0.0f)
                        Sphere(paint, center, radius + blend, true);
                }
                if (view.Project(center, out Vector2 at))
                    Chip(draw, at, $"{ActorTree.GetName(actor)}  {entry.Weight * 100.0f:0}%", AssetIndex.MoodColor);
            }
        }

        private static void Chip(Painter draw, Vector2 center, string text, Color32 color)
        {
            Vector2 size = Gui.MeasureText(text);
            Rect chip = Rect.FromCenterSize(center, new Vector2(size.x + 14.0f, size.y + 6.0f));
            draw.RectFilled(chip, new Color32(16, 17, 20, 220), 2.0f);
            draw.Text(new Vector2(MathF.Round(chip.min.x + 7.0f), MathF.Round(chip.min.y + 3.0f)), color, text);
        }

        private static void Box(in GizmoPainter paint, V3 center, System.Numerics.Quaternion turn, V3 half, bool dashed)
        {
            Span<V3> corners = stackalloc V3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = center + V3.Transform(new V3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z), turn);
            for (int i = 0; i < _edges.GetLength(0); i++)
                Line(paint, corners[_edges[i, 0]], corners[_edges[i, 1]], dashed);
        }

        private static void Sphere(in GizmoPainter paint, V3 center, float radius, bool dashed)
        {
            foreach ((V3 a, V3 b) in new[] { (V3.UnitX, V3.UnitY), (V3.UnitX, V3.UnitZ), (V3.UnitY, V3.UnitZ) })
            {
                V3 last = center + a * radius;
                for (int i = 1; i <= Segments; i++)
                {
                    float angle = i * MathF.Tau / Segments;
                    V3 next = center + (a * MathF.Cos(angle) + b * MathF.Sin(angle)) * radius;
                    if (!dashed || i % 2 == 0)
                        paint.Line(last, next, Color(dashed), dashed ? 1.0f : 2.0f);
                    last = next;
                }
            }
        }

        private static void Line(in GizmoPainter paint, V3 a, V3 b, bool dashed)
        {
            if (!dashed)
            {
                paint.Line(a, b, Color(false), 2.0f);
                return;
            }
            const int Dashes = 16;
            for (int i = 0; i < Dashes; i++)
                paint.Line(V3.Lerp(a, b, i / (float)Dashes), V3.Lerp(a, b, (i + 0.55f) / Dashes), Color(true), 1.0f);
        }

        private static Color32 Color(bool dashed) => dashed ? GizmoPainter.Fade(AssetIndex.MoodColor, 0.6f) : AssetIndex.MoodColor;
    }
}
