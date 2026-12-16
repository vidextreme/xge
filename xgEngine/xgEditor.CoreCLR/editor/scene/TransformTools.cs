// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Matrix = System.Numerics.Matrix4x4;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // What the pointer can grab on a gizmo. View is the ring around the rotate gizmo, Center the box in the middle.
    internal enum GizmoHandle
    {
        None,
        X,
        Y,
        Z,
        PlaneX,
        PlaneY,
        PlaneZ,
        Center,
        View,
    }

    // Base of the Move, Rotate and Scale tools: the gizmo at the selected actors' pivot and its drag. Every update is
    // computed from the poses at the press. Locked actors and Composition Actors are never changed.
    public abstract class TransformTool : EditorTool, IEditorSceneDraw, IEditorGUIDraw, IPointerDown, IPointerMove, IPointerUp, IPointerClick
    {
        private protected const float AxisLength = 90.0f;
        private protected const float ConeLength = 22.0f;
        private protected const float RingRadius = 86.0f;
        private protected const float ViewRadius = 104.0f;
        private const float PlaneInner = 26.0f;
        private const float PlaneOuter = 44.0f;
        private const float PickDistance = 9.0f;
        private const float ControlHeight = 22.0f;

        private protected sealed class Target
        {
            public required ActorID Actor;
            public required TransformData Start;
            public required Matrix Parent;
            public required V3 World;
        }

        private protected sealed class DragState
        {
            public required GizmoHandle Handle;
            public required List<Target> Targets;
            public required V3 Pivot;
            public required V3[] Axes;
            public required Vector2 Press;
            public required int Selection;
            public required PlayState Play;
            public V3 Normal;
            public V3 From;
            public float StartDistance;
            public float LastAngle;
            public float TotalAngle;
            public float Angle;
            public float Factor = 1.0f;
            public V3 Offset;
            public string Text = "";
            public bool Changed;

            public int Axis => Handle is >= GizmoHandle.X and <= GizmoHandle.Z ? Handle - GizmoHandle.X : Handle - GizmoHandle.PlaneX;
            public bool IsAxis => Handle is >= GizmoHandle.X and <= GizmoHandle.Z;
            public bool IsPlane => Handle is >= GizmoHandle.PlaneX and <= GizmoHandle.PlaneZ;
        }

        private static bool _local;
        private static bool _center;
        private DragState? _drag;
        private bool _pressedHandle;
        private GizmoHandle _hover;

        public static bool IsDragging { get; private set; }

        internal static void SetOptions(bool local, bool center) => (_local, _center) = (local, center);

        internal bool Snap { get; set; }
        internal GizmoHandle Hover => _hover;
        private protected float Step { get; set; }
        private protected abstract string Title { get; }
        private protected abstract string StepTags { get; }
        private protected abstract float MinStep { get; }
        private protected virtual bool AlwaysLocal => false;
        private protected virtual bool HasPlanes => false;
        private protected virtual bool HasRings => false;
        private protected abstract bool Begin(DragState drag, in ViewProjector view, ViewRay ray);
        private protected abstract void Update(DragState drag, in ViewProjector view, ViewRay ray, Vector2 position);

        public override void OnDeactivate()
        {
            Cancel();
            _hover = GizmoHandle.None;
            _pressedHandle = false;
            base.OnDeactivate();
        }

        // ------------------------------------------------------------
        // Targets
        // ------------------------------------------------------------
        private static bool CanEdit(ActorID actor) =>
            !ActorEditorState.IsLockedInHierarchy(actor) && !ArchetypeDriver.IsCompositionActor(actor);

        // The selected actors and the actors of the selected groups with a transform, without those below another target
        // (they follow it).
        private static List<ActorID> SelectedActors()
        {
            List<ActorID> candidates = SceneManager.SelectedActorsAndGroupMembers();
            HashSet<ulong> selected = candidates.Select(a => (ulong)a.Value).ToHashSet();
            List<ActorID> result = new();
            foreach (ActorID actor in candidates)
            {
                bool follows = false;
                for (ActorID? id = ActorTree.GetParent(actor); id is ActorID parent && !follows; id = ActorTree.GetParent(parent))
                    follows = selected.Contains(parent.Value) && CanEdit(parent) && Transform.Exists(parent);
                if (!follows && Transform.Exists(actor))
                    result.Add(actor);
            }
            return result;
        }

        private static Matrix WorldOf(Transform transform) =>
            System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, Matrix>(transform.LocalToWorld);

        // The gizmo's place; editable = the actors a drag changes (none: the gizmo is grey).
        private bool TryGetGizmo(out V3 pivot, out V3[] axes, out List<ActorID> editable)
        {
            List<ActorID> actors = SelectedActors();
            editable = actors.Where(CanEdit).ToList();
            pivot = default;
            axes = [V3.UnitX, V3.UnitY, V3.UnitZ];
            if (actors.Count == 0)
                return false;
            Matrix active = WorldOf(Transform.Of(editable.Count > 0 ? editable[^1] : actors[^1]));
            pivot = active.Translation;
            bool group = SceneManager.SelectedGroup is not null;
            if (group && GroupOwnerWorld() is { } owner)
                active = owner;
            else if (group)
                active = Matrix.Identity;
            if (_local || AlwaysLocal)
                axes = GizmoMath.Axes(active);
            if (_center || group)
            {
                if (SelectionBoxes.TryGetCenter(out Vector3 center))
                    pivot = GizmoMath.V(center);
                else
                    pivot = actors.Aggregate(V3.Zero, (sum, a) => sum + GizmoMath.V(Transform.Of(a).Position)) / actors.Count;
            }
            if (_drag is { } drag)
            {
                pivot = drag.Pivot + drag.Offset;
                axes = drag.Axes;
            }
            return float.IsFinite(pivot.X + pivot.Y + pivot.Z);
        }

        // The world matrix of the actor the active group is attached to (null for a group at the scene root).
        private static Matrix? GroupOwnerWorld()
        {
            if (SceneManager.SelectedGroup is not { } selected || selected.Scene.OwnerOf(selected.Group) is var owner && owner == 0)
                return null;
            ActorID actor = new(owner);
            return Transform.Exists(actor) ? WorldOf(Transform.Of(actor)) : null;
        }

        private static ViewProjector Projector(SceneViewContext view) => view.Projector(Rect.FromXYWH(0.0f, 0.0f, view.ViewRect.Width, view.ViewRect.Height));

        // ------------------------------------------------------------
        // Pointer
        // ------------------------------------------------------------
        public void OnPointerDown(PointerEventData data)
        {
            ViewProjector view = Projector(data.View);
            _hover = Pick(view, data.Position);
            _pressedHandle = _hover != GizmoHandle.None;
            if (!_pressedHandle || !TryGetGizmo(out V3 pivot, out V3[] axes, out List<ActorID> editable))
                return;
            data.Use();
            List<Target> targets = new();
            foreach (ActorID actor in editable)
            {
                Transform transform = Transform.Of(actor);
                Transform? parent = transform.Parent;
                targets.Add(new Target
                {
                    Actor = actor,
                    Start = transform.Local,
                    Parent = parent is null ? Matrix.Identity : WorldOf(parent),
                    World = WorldOf(transform).Translation,
                });
            }
            DragState drag = new()
            {
                Handle = _hover, Targets = targets, Pivot = pivot, Axes = axes, Press = data.Position, Selection = Selection.Version, Play = PlayMode.State,
            };
            if (!Begin(drag, view, view.RayAt(data.Position)))
                return;
            _drag = drag;
            IsDragging = true;
        }

        public void OnPointerMove(PointerEventData data)
        {
            ViewProjector view = Projector(data.View);
            EndIfInterrupted();
            if (_drag is null)
            {
                _hover = _pressedHandle ? GizmoHandle.None : Pick(view, data.Position);
                return;
            }
            data.Use();
            Update(_drag, view, view.RayAt(data.Position), data.Position);
        }

        public void OnPointerUp(PointerEventData data)
        {
            if (_drag is null)
                return;
            data.Use();
            Commit();
        }

        public void OnPointerClick(PointerEventData data)
        {
            if (_pressedHandle)
                data.Use();
            _pressedHandle = false;
        }

        internal void PointerReleased() => _pressedHandle = false;

        internal void PointerLeft()
        {
            if (_drag is null)
                _hover = GizmoHandle.None;
        }

        // Puts every actor back where the drag started.
        public void Cancel()
        {
            DragState? drag = _drag;
            End();
            if (drag is not { Changed: true })
                return;
            foreach (Target target in drag.Targets)
                if (Transform.Exists(target.Actor))
                    Transform.Of(target.Actor).Local = target.Start;
        }

        private void End()
        {
            _drag = null;
            IsDragging = false;
        }

        private void EndIfInterrupted()
        {
            if (_drag is not { } drag)
                return;
            if (drag.Play != PlayMode.State)
                End();
            else if (drag.Selection != Selection.Version || drag.Targets.Any(t => !Transform.Exists(t.Actor)))
                Commit();
        }

        private void Commit()
        {
            DragState? drag = _drag;
            End();
            if (drag is not { Changed: true } || Context is null)
                return;
            string label = Selection.Count == 1 && SceneManager.SelectedGroup is { } group
                ? $"{Title} {group.Group.Name} ({drag.Targets.Count} actor{(drag.Targets.Count == 1 ? "" : "s")})"
                : $"{Title} {(drag.Targets.Count == 1 ? ActorTree.GetName(drag.Targets[0].Actor) : $"{drag.Targets.Count} actors")}";
            using (Context.Undo.Group(label))
                foreach (Target target in drag.Targets)
                {
                    ActorID actor = target.Actor;
                    if (!Transform.Exists(actor))
                        continue;
                    TransformData before = target.Start;
                    TransformData after = Transform.Of(actor).Local;
                    Context.Undo.Record(label, () => Restore(actor, before), () => Restore(actor, after));
                }
        }

        private static void Restore(ActorID actor, TransformData pose)
        {
            if (Transform.Exists(actor))
                Transform.Of(actor).Local = pose;
        }

        private protected static void Place(DragState drag, Target target, V3 world, TransformData pose)
        {
            if (!Transform.Exists(target.Actor) || !CanEdit(target.Actor))
                return;
            if (world != target.World)
            {
                if (!GizmoMath.ToLocalPoint(target.Parent, world, out V3 local))
                    return;
                pose.Position = GizmoMath.V(local);
            }
            Transform.Of(target.Actor).Local = pose;
            drag.Changed = true;
        }

        // ------------------------------------------------------------
        // Picking
        // ------------------------------------------------------------
        private static float Facing(in ViewProjector view, V3 pivot, V3 axis) =>
            MathF.Abs(V3.Dot(axis, view.ToEye(pivot)));

        private GizmoHandle Pick(in ViewProjector view, Vector2 position)
        {
            if (!TryGetGizmo(out V3 pivot, out V3[] axes, out List<ActorID> editable) || editable.Count == 0 || !view.Project(pivot, out Vector2 center))
                return GizmoHandle.None;
            float pixel = view.WorldPerPixel(pivot);
            float fromCenter = MathF.Sqrt(MathF.Pow(position.x - center.x, 2.0f) + MathF.Pow(position.y - center.y, 2.0f));
            GizmoHandle best = GizmoHandle.None;
            float distance = PickDistance;
            if (HasRings)
            {
                for (int i = 0; i < 3; i++)
                {
                    (V3 Point, bool Front)[] ring = GizmoPainter.RingPoints(view, pivot, axes[i], RingRadius * pixel);
                    for (int j = 0; j + 1 < ring.Length; j++)
                    {
                        if (!ring[j].Front || !view.Project(ring[j].Point, out Vector2 a) || !view.Project(ring[j + 1].Point, out Vector2 b))
                            continue;
                        float d = GizmoMath.SegmentDistance(position, a, b);
                        if (d < distance)
                            (distance, best) = (d, GizmoHandle.X + i);
                    }
                }
                return best != GizmoHandle.None || MathF.Abs(fromCenter - ViewRadius) >= 7.0f ? best : GizmoHandle.View;
            }
            if (fromCenter < 11.0f)
                return GizmoHandle.Center;
            ViewRay ray = view.RayAt(position);
            for (int i = 0; HasPlanes && i < 3; i++)
            {
                if (Facing(view, pivot, axes[i]) < 0.15f || !GizmoMath.PlanePoint(ray.Origin, ray.Direction, pivot, axes[i], out V3 hit))
                    continue;
                float u = V3.Dot(hit - pivot, axes[(i + 1) % 3]) / pixel, v = V3.Dot(hit - pivot, axes[(i + 2) % 3]) / pixel;
                if (u > PlaneInner - 2.0f && u < PlaneOuter + 2.0f && v > PlaneInner - 2.0f && v < PlaneOuter + 2.0f)
                    return GizmoHandle.PlaneX + i;
            }
            for (int i = 0; i < 3; i++)
            {
                float reach = HasPlanes ? AxisLength + ConeLength : AxisLength + 7.0f;
                if (Facing(view, pivot, axes[i]) > 0.97f || !view.Project(pivot + axes[i] * (reach * pixel), out Vector2 end))
                    continue;
                float d = GizmoMath.SegmentDistance(position, center, end);
                if (d < distance)
                    (distance, best) = (d, GizmoHandle.X + i);
            }
            return best;
        }

        // Where to press to grab a handle, in pixels from the view's top left (the test hook).
        internal bool TryGetHandlePoint(SceneViewContext context, GizmoHandle handle, out Vector2 point)
        {
            point = default;
            ViewProjector view = Projector(context);
            if (!TryGetGizmo(out V3 pivot, out V3[] axes, out _))
                return false;
            float pixel = view.WorldPerPixel(pivot);
            V3 at = pivot;
            if (handle == GizmoHandle.View)
                at += view.Right * (ViewRadius * pixel);
            else if (handle is >= GizmoHandle.PlaneX and <= GizmoHandle.PlaneZ)
            {
                int i = handle - GizmoHandle.PlaneX;
                at += (axes[(i + 1) % 3] + axes[(i + 2) % 3]) * ((PlaneInner + PlaneOuter) * 0.5f * pixel);
            }
            else if (handle is >= GizmoHandle.X and <= GizmoHandle.Z)
            {
                int i = handle - GizmoHandle.X;
                if (!HasRings)
                    at += axes[i] * (AxisLength * 0.8f * pixel);
                else
                {
                    V3 front = view.ToEye(pivot);
                    front -= axes[i] * V3.Dot(front, axes[i]);
                    V3 side = V3.Normalize(V3.Cross(axes[i], GizmoMath.Normalize(front, GizmoMath.Perpendicular(axes[i]))));
                    at += GizmoMath.Normalize(V3.Normalize(front) + side * 0.5f, side) * (RingRadius * pixel);
                }
            }
            return view.Project(at, out point);
        }

        // ------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------
        public void OnSceneGUI(SceneViewContext context)
        {
            EndIfInterrupted();
            if (_drag is not null && Gui.KeyPressed(Key.Escape, false))
                Cancel();
            if (!TryGetGizmo(out V3 pivot, out V3[] axes, out List<ActorID> editable))
                return;
            ViewProjector view = context.Projector(context.ViewRect);
            if (!view.Project(pivot, out Vector2 center))
                return;
            bool locked = editable.Count == 0;
            GizmoPainter paint = new(context.Draw, view);
            float pixel = view.WorldPerPixel(pivot);
            if (HasRings)
                DrawRings(paint, view, pivot, axes, pixel, locked);
            else
                DrawAxes(paint, view, pivot, axes, pixel, locked);
            if (locked)
                context.Draw.Icon(Icon.Lock, new Vector2(center.x + 18.0f, center.y + 18.0f), 14.0f, HierarchyStyle.Lock);
            if (_drag is { Text.Length: > 0 } drag)
                paint.Readout(context.ViewRect, pivot, drag.Text);
        }

        private Color32 Color(GizmoHandle handle, Color32 normal, bool locked)
        {
            GizmoHandle hot = _drag?.Handle ?? _hover;
            if (locked)
                return GizmoPainter.Fade(GizmoPainter.Locked, 0.7f);
            if (hot == handle)
                return GizmoPainter.Hot;
            return _drag is null ? normal : GizmoPainter.Fade(normal, 0.25f);
        }

        private void DrawRings(GizmoPainter paint, in ViewProjector view, V3 pivot, V3[] axes, float pixel, bool locked)
        {
            paint.Circle(pivot, RingRadius, new Color32(255, 255, 255, 45), 1.0f);
            for (int i = 0; i < 3; i++)
                paint.Ring(pivot, axes[i], RingRadius * pixel, false, GizmoPainter.Fade(Color(GizmoHandle.X + i, GizmoPainter.AxisColors[i], locked), 0.2f), 1.5f);
            if (_drag is { } drag)
                paint.Sector(pivot, drag.Normal, drag.From, drag.Angle, RingRadius * pixel, GizmoPainter.Hot);
            for (int i = 0; i < 3; i++)
                paint.Ring(pivot, axes[i], RingRadius * pixel, true, Color(GizmoHandle.X + i, GizmoPainter.AxisColors[i], locked),
                    !locked && _hover == GizmoHandle.X + i ? 5.0f : 3.5f);
            paint.Circle(pivot, ViewRadius, Color(GizmoHandle.View, GizmoPainter.Neutral, locked), 1.5f);
        }

        private void DrawAxes(GizmoPainter paint, ViewProjector view, V3 pivot, V3[] axes, float pixel, bool locked)
        {
            for (int i = 0; HasPlanes && i < 3; i++)
            {
                if (Facing(view, pivot, axes[i]) < 0.15f)
                    continue;
                Color32 color = Color(GizmoHandle.PlaneX + i, GizmoPainter.AxisColors[i], locked);
                V3 u = axes[(i + 1) % 3] * pixel, v = axes[(i + 2) % 3] * pixel;
                paint.Quad(pivot + u * PlaneInner + v * PlaneInner, pivot + u * PlaneOuter + v * PlaneInner, pivot + u * PlaneOuter + v * PlaneOuter,
                    pivot + u * PlaneInner + v * PlaneOuter, GizmoPainter.Fade(color, 0.45f), color);
            }
            foreach (int i in Enumerable.Range(0, 3).OrderByDescending(a => view.Depth(pivot + axes[a])))
            {
                GizmoHandle handle = GizmoHandle.X + i;
                float fade = 1.0f - Math.Clamp((Facing(view, pivot, axes[i]) - 0.9f) / 0.07f, 0.0f, 1.0f);
                if (fade <= 0.0f)
                    continue;
                Color32 color = GizmoPainter.Fade(Color(handle, GizmoPainter.AxisColors[i], locked), fade);
                float length = AxisLength;
                if (!HasPlanes && _drag is { } drag && (drag.Handle == handle || drag.Handle == GizmoHandle.Center))
                    length *= Math.Clamp(drag.Factor, 0.1f, 1.8f);
                V3 end = pivot + axes[i] * (length * pixel);
                paint.Line(pivot + axes[i] * (8.0f * pixel), end, color, !locked && _hover == handle ? 5.0f : 3.5f);
                if (HasPlanes)
                    paint.Cone(end, axes[i], 8.5f * pixel, ConeLength * pixel, color);
                else
                    paint.Box(end, Orthonormal(axes), 6.5f * pixel, color);
            }
            paint.Box(pivot, HasPlanes ? [view.Right, view.Up, view.Forward] : Orthonormal(axes), 7.0f * pixel, Color(GizmoHandle.Center, GizmoPainter.Neutral, locked));
        }

        private static V3[] Orthonormal(V3[] axes)
        {
            V3 y = GizmoMath.Normalize(axes[1] - axes[0] * V3.Dot(axes[1], axes[0]), GizmoMath.Perpendicular(axes[0]));
            return [axes[0], y, V3.Cross(axes[0], y)];
        }

        // ------------------------------------------------------------
        // Ribbon
        // ------------------------------------------------------------
        public void OnGUI()
        {
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(Title);
            int space = _local || AlwaysLocal ? 1 : 0;
            if (Choice("Space", ["Global", "Local"], ["Along the world's axes", "Along the actor's own axes"], ref space, AlwaysLocal ? 1 : -1))
                _local = space == 1;
            int pivot = _center ? 1 : 0;
            if (Choice("Pivot", ["Origin", "Center"], ["At the active actor's origin", "At the middle of the selection"], ref pivot, -1))
                _center = pivot == 1;
            bool snap = Snap;
            DrawSnap(ref snap);
            Snap = snap;
            Span<float> step = [Step];
            if (Gui.Field("Step", step, NumberFieldStyle.Tagged(StepTags), MinStep))
                Step = MathF.Max(step[0], MinStep);
        }

        private static float LabelWidth(float width) => MathF.Round(width * 0.4f);

        private static void RowLabel(Painter draw, string label) =>
            draw.Text(new Vector2(0.0f, MathF.Round((ControlHeight - Gui.MeasureText(label).y) * 0.5f) + 1.0f), Style.Color(StyleColor.Text), label);

        private static bool Choice(string label, string[] names, string[] tips, ref int index, int only)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using CanvasScope canvas = Gui.Canvas("##choice_" + label, new Vector2(width, ControlHeight + 2.0f));
            Painter draw = canvas.Draw;
            RowLabel(draw, label);
            float left = LabelWidth(width);
            float cell = (width - left - 2.0f) / names.Length;
            draw.RectFilled(Rect.FromXYWH(left, 0.0f, width - left, ControlHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            bool changed = false;
            for (int i = 0; i < names.Length; i++)
            {
                Rect rect = Rect.FromXYWH(left + 1.0f + i * cell, 1.0f, cell - 1.0f, ControlHeight);
                bool enabled = only < 0 || only == i;
                Result hit = Gui.HitArea("##" + label + i, rect);
                Gui.Tooltip(enabled ? tips[i] : "Scale always works along the actor's own axes");
                ToggleButton.Background(draw, rect, index == i, enabled, enabled && hit.Hovered(), enabled && (hit & Result.Active) != 0);
                ToggleButton.Colors(index == i, enabled, null, out _, out Color32 text);
                Vector2 size = Gui.MeasureText(names[i]);
                draw.Text(new Vector2(MathF.Round(rect.Center.x - size.x * 0.5f), MathF.Round(rect.Center.y - size.y * 0.5f)), text, names[i]);
                if (hit.Clicked() && enabled && index != i)
                {
                    index = i;
                    changed = true;
                }
            }
            return changed;
        }

        private static void DrawSnap(ref bool snap)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using CanvasScope canvas = Gui.Canvas("##snap", new Vector2(width, ControlHeight + 2.0f));
            RowLabel(canvas.Draw, "Snap");
            Rect rect = Rect.FromXYWH(LabelWidth(width), 1.0f, 30.0f, ControlHeight);
            if (ToggleButton.Draw(canvas.Draw, "##snap_on", rect, Icon.Magnet, null, null, null, "Drag in steps", snap, true, ToggleDot.Check).Clicked())
                snap = !snap;
        }

        private protected static string Signed(float value) => value.ToString("+0.00;-0.00;+0.00", CultureInfo.InvariantCulture);
    }

    [EditorTool("Move", Shortcut = "W", ShortcutContext = "Scene", Category = "Scene", Group = "Edit", Priority = 1, Icon = "Move", Style = ToolItemStyle.Icon, AllowLocked = true,
        Tooltip = "Move the selected actors")]
    [ToolGUI(Group = "Edit", Icon = "Settings")]
    public sealed class MoveTool : TransformTool
    {
        public MoveTool() => Step = 0.5f;

        private protected override string Title => "Move";
        private protected override string StepTags => "m";
        private protected override float MinStep => 0.01f;
        private protected override bool HasPlanes => true;

        private protected override bool Begin(DragState drag, in ViewProjector view, ViewRay ray)
        {
            if (drag.IsAxis)
                return GizmoMath.AxisPoint(ray.Origin, ray.Direction, drag.Pivot, drag.Axes[drag.Axis], out drag.StartDistance);
            drag.Normal = drag.IsPlane ? drag.Axes[drag.Axis] : view.Forward;
            return GizmoMath.PlanePoint(ray.Origin, ray.Direction, drag.Pivot, drag.Normal, out drag.From);
        }

        private protected override void Update(DragState drag, in ViewProjector view, ViewRay ray, Vector2 position)
        {
            float step = Snap ? Step : 0.0f;
            if (drag.IsAxis)
            {
                if (!GizmoMath.AxisPoint(ray.Origin, ray.Direction, drag.Pivot, drag.Axes[drag.Axis], out float distance))
                    return;
                float moved = GizmoMath.Snap(distance - drag.StartDistance, step);
                drag.Offset = drag.Axes[drag.Axis] * moved;
                drag.Text = $"{"xyz"[drag.Axis]} {Signed(moved)} m";
            }
            else
            {
                if (!GizmoMath.PlanePoint(ray.Origin, ray.Direction, drag.Pivot, drag.Normal, out V3 hit))
                    return;
                V3 moved = hit - drag.From;
                if (step > 0.0f)
                {
                    V3 u = drag.IsPlane ? drag.Axes[(drag.Axis + 1) % 3] : view.Right;
                    V3 v = drag.IsPlane ? GizmoMath.Normalize(drag.Axes[(drag.Axis + 2) % 3] - u * V3.Dot(drag.Axes[(drag.Axis + 2) % 3], u), V3.UnitY) : view.Up;
                    moved = u * GizmoMath.Snap(V3.Dot(moved, u), step) + v * GizmoMath.Snap(V3.Dot(moved, v), step);
                }
                drag.Offset = moved;
                drag.Text = $"{Signed(moved.X)}  {Signed(moved.Y)}  {Signed(moved.Z)} m";
            }
            foreach (Target target in drag.Targets)
                Place(drag, target, target.World + drag.Offset, target.Start);
        }
    }

    [EditorTool("Rotate", Shortcut = "E", ShortcutContext = "Scene", Category = "Scene", Group = "Edit", Priority = 2, Icon = "Rotate", Style = ToolItemStyle.Icon, AllowLocked = true,
        Tooltip = "Rotate the selected actors")]
    [ToolGUI(Group = "Edit", Icon = "Settings")]
    public sealed class RotateTool : TransformTool
    {
        private const float DegreesToRadians = MathF.PI / 180.0f;
        private const float EdgeOn = 0.15f;

        public RotateTool() => Step = 15.0f;

        private protected override string Title => "Rotate";
        private protected override string StepTags => "deg";
        private protected override float MinStep => 1.0f;
        private protected override bool HasRings => true;

        // A ring seen edge-on has no plane to hit, so it turns with the pointer along its line instead.
        private static bool IsEdgeOn(DragState drag, in ViewProjector view) =>
            MathF.Abs(V3.Dot(drag.Normal, view.ToEye(drag.Pivot))) < EdgeOn;

        private static bool TryDirection(DragState drag, in ViewProjector view, ViewRay ray, out V3 direction)
        {
            direction = default;
            if (!GizmoMath.PlanePoint(ray.Origin, ray.Direction, drag.Pivot, drag.Normal, out V3 hit))
                return false;
            direction = GizmoMath.Normalize(hit - drag.Pivot, V3.Zero);
            return direction != V3.Zero;
        }

        private protected override bool Begin(DragState drag, in ViewProjector view, ViewRay ray)
        {
            drag.Normal = drag.Handle == GizmoHandle.View ? -view.Forward : drag.Axes[drag.Axis];
            if (!IsEdgeOn(drag, view))
                return TryDirection(drag, view, ray, out drag.From);
            V3 toEye = view.ToEye(drag.Pivot);
            drag.From = GizmoMath.Normalize(toEye - drag.Normal * V3.Dot(toEye, drag.Normal), GizmoMath.Perpendicular(drag.Normal));
            return true;
        }

        private protected override void Update(DragState drag, in ViewProjector view, ViewRay ray, Vector2 position)
        {
            if (IsEdgeOn(drag, view))
            {
                V3 along = V3.Cross(drag.Normal, drag.From);
                float pixels = (position.x - drag.Press.x) * V3.Dot(along, view.Right) - (position.y - drag.Press.y) * V3.Dot(along, view.Up);
                drag.TotalAngle = pixels / RingRadius;
            }
            else
            {
                if (!TryDirection(drag, view, ray, out V3 direction))
                    return;
                float angle = GizmoMath.Angle(drag.Normal, drag.From, direction);
                drag.TotalAngle = GizmoMath.Unwrap(drag.TotalAngle, drag.LastAngle, angle);
                drag.LastAngle = angle;
            }
            drag.Angle = Snap ? GizmoMath.Snap(drag.TotalAngle, Step * DegreesToRadians) : drag.TotalAngle;
            drag.Text = (drag.Angle / DegreesToRadians).ToString("+0.0;-0.0;+0.0", CultureInfo.InvariantCulture) + "°";
            System.Numerics.Quaternion turn = System.Numerics.Quaternion.CreateFromAxisAngle(drag.Normal, drag.Angle);
            foreach (Target target in drag.Targets)
            {
                TransformData pose = target.Start;
                System.Numerics.Quaternion rotation = GizmoMath.RotateLocal(target.Parent,
                    new System.Numerics.Quaternion(pose.RotationX, pose.RotationY, pose.RotationZ, pose.RotationW), drag.Normal, drag.Angle);
                pose.Rotation = new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W);
                V3 arm = target.World - drag.Pivot;
                Place(drag, target, arm.LengthSquared() < 1e-10f ? target.World : drag.Pivot + V3.Transform(arm, turn), pose);
            }
        }
    }

    [EditorTool("Scale", Shortcut = "R", ShortcutContext = "Scene", Category = "Scene", Group = "Edit", Priority = 3, Icon = "Scale", Style = ToolItemStyle.Icon, AllowLocked = true,
        Tooltip = "Scale the selected actors")]
    [ToolGUI(Group = "Edit", Icon = "Settings")]
    public sealed class ScaleTool : TransformTool
    {
        private const float MinFactor = 0.01f;
        private const float UniformPixels = 100.0f;

        public ScaleTool() => Step = 0.1f;

        private protected override string Title => "Scale";
        private protected override string StepTags => "x";
        private protected override float MinStep => 0.01f;
        private protected override bool AlwaysLocal => true;

        private protected override bool Begin(DragState drag, in ViewProjector view, ViewRay ray) =>
            !drag.IsAxis || GizmoMath.AxisPoint(ray.Origin, ray.Direction, drag.Pivot, drag.Axes[drag.Axis], out drag.StartDistance);

        private protected override void Update(DragState drag, in ViewProjector view, ViewRay ray, Vector2 position)
        {
            float factor = 1.0f + (position.x - drag.Press.x - position.y + drag.Press.y) / UniformPixels;
            if (drag.IsAxis)
            {
                if (!GizmoMath.AxisPoint(ray.Origin, ray.Direction, drag.Pivot, drag.Axes[drag.Axis], out float distance))
                    return;
                factor = 1.0f + (distance - drag.StartDistance) / (AxisLength * view.WorldPerPixel(drag.Pivot));
            }
            if (Snap)
                factor = 1.0f + GizmoMath.Snap(factor - 1.0f, Step);
            drag.Factor = MathF.Max(factor, MinFactor);
            drag.Text = "× " + drag.Factor.ToString("0.00", CultureInfo.InvariantCulture);
            foreach (Target target in drag.Targets)
            {
                TransformData pose = target.Start;
                if (!drag.IsAxis || drag.Axis == 0)
                    pose.ScaleX *= drag.Factor;
                if (!drag.IsAxis || drag.Axis == 1)
                    pose.ScaleY *= drag.Factor;
                if (!drag.IsAxis || drag.Axis == 2)
                    pose.ScaleZ *= drag.Factor;
                V3 arm = target.World - drag.Pivot;
                V3 stretched = drag.IsAxis ? arm + drag.Axes[drag.Axis] * (V3.Dot(arm, drag.Axes[drag.Axis]) * (drag.Factor - 1.0f)) : arm * drag.Factor;
                Place(drag, target, arm.LengthSquared() < 1e-10f ? target.World : drag.Pivot + stretched, pose);
            }
        }
    }
}
