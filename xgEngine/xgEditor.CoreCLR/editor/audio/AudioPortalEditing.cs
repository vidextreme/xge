// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using V3 = System.Numerics.Vector3;

namespace xgEditor.CoreCLR
{
    // Sizes an AudioPortal to the opening it stands in: rays from its centre along its own X and Y to the colliders.
    internal static class AudioPortalFit
    {
        private const float Reach = 50.0f;
        private const float Inside = 1e-3f;

        // What it did, or why it couldn't.
        public static bool Fit(ActorID actor, out string message)
        {
            message = "Another tool or play mode owns this actor";
            if (!ComponentData.Has<AudioPortalData>(actor) || !Transform.Exists(actor) || !AudioPortalHandles.CanEdit(actor))
                return false;
            Transform transform = Transform.Of(actor);
            V3[] axes = GizmoMath.Axes(System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, System.Numerics.Matrix4x4>(transform.LocalToWorld));
            V3 center = GizmoMath.V(transform.Position);
            string[] sides = { "right", "left", "above", "below" };
            float[] reach = new float[4];
            for (int i = 0; i < 4; i++)
            {
                V3 way = axes[i / 2] * ((i & 1) == 0 ? 1.0f : -1.0f);
                if (Nearest(actor, center, way) is not { } distance)
                {
                    message = $"No collider {(i < 2 ? "to the " : string.Empty)}{sides[i]} within {Reach:0} m. Put the portal inside the opening.";
                    return false;
                }
                reach[i] = distance;
            }
            float width = reach[0] + reach[1], height = reach[2] + reach[3];
            V3 middle = center + axes[0] * ((reach[0] - reach[1]) * 0.5f) + axes[1] * ((reach[2] - reach[3]) * 0.5f);
            using (Subsystem.Get<Tools>()?.Undo.Group("Fit Portal to Opening"))
                AudioPortalHandles.Place(actor, middle, width, height);
            message = FormattableString.Invariant($"Fitted to the surrounding colliders: {width:0.0#} × {height:0.0#} m");
            return true;
        }

        private static readonly List<PhysicsHit> _hits = new();

        private static float? Nearest(ActorID portal, V3 from, V3 way)
        {
            Physics.RaycastAll(GizmoMath.V(from), GizmoMath.V(way), _hits, Reach);
            foreach (PhysicsHit hit in _hits)
                if (hit.Distance > Inside && !IsUnder(hit.Actor, portal))
                    return hit.Distance;
            return null;
        }

        private static bool IsUnder(ActorID actor, ActorID root)
        {
            for (ActorID? at = actor; at is { } id; at = ActorTree.GetParent(id))
                if (id.Value == root.Value)
                    return true;
            return false;
        }
    }

    // The card under an Audio Portal: Fit to Opening.
    public sealed class AudioPortalPreview : IComponentPreview
    {
        private ActorID _actor;
        private string _message = string.Empty;

        public string ComponentType => typeof(AudioPortal).FullName!;
        public string Title => "Opening";
        public Icon Icon => Icon.Rect;

        public void OnGUI(ActorID actor, object component)
        {
            if (_actor.Value != actor.Value)
                (_actor, _message) = (actor, string.Empty);
            using (Gui.Disabled(!AudioPortalHandles.CanEdit(actor)))
                if (Gui.Button("Fit to Opening"))
                    AudioPortalFit.Fit(actor, out _message);
            Gui.Tooltip("Size and centre the portal between the colliders around it");
            Gui.Label(_message.Length > 0 ? _message : "Or drag its edges in the Scene view.");
        }

        public void Release() => _message = string.Empty;
    }

    // Handles on the edges of the selected portal in the Scene view: dragging one moves that edge, the opposite one stays.
    // They work with any tool.
    internal static class AudioPortalHandles
    {
        private const float GrabDistance = 8.0f;
        private const float Smallest = 0.05f;
        private static readonly Color32 _color = new(79, 208, 224, 255);

        private static int _held = -1;
        private static int _hover = -1;
        private static bool _wasDown;
        private static ActorID _actor;
        private static V3 _center;
        private static V3 _axis;
        private static float _half;
        private static float _other;
        private static float _from;
        private static Vector2 _startSize;
        private static TransformData _startPose;

        public static bool CanEdit(ActorID actor) =>
            !ActorEditorState.IsLockedInHierarchy(actor) && !ArchetypeDriver.IsCompositionActor(actor);

        // Puts the portal's middle there with that size in world metres.
        public static void Place(ActorID actor, V3 center, float width, float height)
        {
            Transform transform = Transform.Of(actor);
            transform.Position = GizmoMath.V(center);
            (float x, float y) = ScaleOf(transform);
            ComponentData.Get<AudioPortalData>(actor).Size = new Vector2(width / x, height / y);
        }

        // Before the active tool: true while the pointer is a handle's.
        public static bool Update(SceneViewContext context, Vector2 position, bool down, bool hovered)
        {
            bool pressed = down && !_wasDown;
            _wasDown = down;
            ViewProjector view = context.Projector(Rect.FromXYWH(0.0f, 0.0f, context.ViewRect.Width, context.ViewRect.Height));
            if (_held >= 0)
            {
                if (!down || !ComponentData.Has<AudioPortalData>(_actor) || !Transform.Exists(_actor))
                    _held = -1;
                else
                    Drag(view.RayAt(position));
                return true;
            }
            _hover = !down && hovered || pressed ? Pick(view, position) : -1;
            if (!pressed || _hover < 0 || !TryGetPortal(out _actor, out _center, out V3[] axes, out float[] half))
                return false;
            _axis = axes[_hover / 2] * ((_hover & 1) == 0 ? 1.0f : -1.0f);
            _half = half[_hover / 2];
            _other = half[1 - _hover / 2];
            ViewRay ray = view.RayAt(position);
            if (!GizmoMath.AxisPoint(ray.Origin, ray.Direction, _center, _axis, out _from))
                return false;
            _startSize = ComponentData.Get<AudioPortalData>(_actor).Size;
            _startPose = Transform.Of(_actor).Local;
            _held = _hover;
            return true;
        }

        private static void Drag(ViewRay ray)
        {
            if (!GizmoMath.AxisPoint(ray.Origin, ray.Direction, _center, _axis, out float at))
                return;
            float length = MathF.Max(_half * 2.0f + at - _from, Smallest);
            V3 center = _center + _axis * (length * 0.5f - _half);
            if (_held / 2 == 0)
                Place(_actor, center, length, _other * 2.0f);
            else
                Place(_actor, center, _other * 2.0f, length);
        }

        public static void Draw(SceneViewContext context)
        {
            if (_held >= 0 && Gui.KeyPressed(Key.Escape, false))
            {
                _held = -1;
                if (ComponentData.Has<AudioPortalData>(_actor) && Transform.Exists(_actor))
                {
                    ComponentData.Get<AudioPortalData>(_actor).Size = _startSize;
                    Transform.Of(_actor).Local = _startPose;
                }
            }
            if (!TryGetPortal(out _, out V3 center, out V3[] axes, out float[] half))
                return;
            ViewProjector view = context.Projector(context.ViewRect);
            for (int i = 0; i < 4; i++)
            {
                if (!view.Project(PointOf(i, center, axes, half), out Vector2 at))
                    continue;
                bool hot = _held == i || _held < 0 && _hover == i;
                Rect box = Rect.FromXYWH(at.x - 5.0f, at.y - 5.0f, 10.0f, 10.0f);
                context.Draw.RectFilled(box, hot ? GizmoPainter.Hot : _color, 2.0f);
                context.Draw.Rect(box, new Color32(20, 20, 20, 255), 2.0f);
            }
            if (_held >= 0)
                new GizmoPainter(context.Draw, view).Readout(context.ViewRect, center, FormattableString.Invariant($"{half[0] * 2.0f:0.00} × {half[1] * 2.0f:0.00} m"));
        }

        // The handle (right, left, top, bottom) in pixels from the view's top left.
        internal static bool TryGetPoint(SceneViewContext context, int handle, out Vector2 point)
        {
            point = default;
            ViewProjector view = context.Projector(Rect.FromXYWH(0.0f, 0.0f, context.ViewRect.Width, context.ViewRect.Height));
            return TryGetPortal(out _, out V3 center, out V3[] axes, out float[] half) && view.Project(PointOf(handle, center, axes, half), out point);
        }

        private static int Pick(in ViewProjector view, Vector2 position)
        {
            if (!TryGetPortal(out _, out V3 center, out V3[] axes, out float[] half))
                return -1;
            int best = -1;
            float nearest = GrabDistance * GrabDistance;
            for (int i = 0; i < 4; i++)
            {
                if (!view.Project(PointOf(i, center, axes, half), out Vector2 at))
                    continue;
                float x = position.x - at.x, y = position.y - at.y;
                if (x * x + y * y < nearest)
                    (nearest, best) = (x * x + y * y, i);
            }
            return best;
        }

        private static V3 PointOf(int handle, V3 center, V3[] axes, float[] half) =>
            center + axes[handle / 2] * ((handle & 1) == 0 ? half[handle / 2] : -half[handle / 2]);

        private static bool TryGetPortal(out ActorID actor, out V3 center, out V3[] axes, out float[] half)
        {
            actor = default;
            center = default;
            axes = [];
            half = [];
            if (!AudioGizmos.Shows(AudioOverlays.Portals) || Selection.Count != 1 || Selection.ActiveActor is var selected && !Transform.Exists(selected)
                || !CanEdit(selected) || !ComponentData.TryGet(selected, out AudioPortalData data))
                return false;
            Transform transform = Transform.Of(selected);
            actor = selected;
            center = GizmoMath.V(transform.Position);
            axes = GizmoMath.Axes(System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, System.Numerics.Matrix4x4>(transform.LocalToWorld));
            (float x, float y) = ScaleOf(transform);
            half = [data.Size.x * x * 0.5f, data.Size.y * y * 0.5f];
            return true;
        }

        private static (float X, float Y) ScaleOf(Transform transform)
        {
            System.Numerics.Matrix4x4 world = System.Runtime.CompilerServices.Unsafe.BitCast<Matrix4x4, System.Numerics.Matrix4x4>(transform.LocalToWorld);
            float x = new V3(world.M11, world.M12, world.M13).Length();
            float y = new V3(world.M21, world.M22, world.M23).Length();
            return (MathF.Max(x, 1e-4f), MathF.Max(y, 1e-4f));
        }
    }
}
