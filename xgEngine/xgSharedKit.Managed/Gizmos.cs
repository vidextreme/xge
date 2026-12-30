// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using xg.math;

namespace xg
{
    // What a component gets in OnDrawGizmos: its actor, whether the editor has it selected, its world pose (identity when
    // the actor has no Transform) and the position of the Scene view's camera.
    public readonly struct GizmoContext
    {
        public GizmoContext(ActorID actor, bool isSelected, bool hasTransform, in TransformData world, Vector3 cameraPosition)
        {
            Actor = actor;
            IsSelected = isSelected;
            HasTransform = hasTransform;
            World = world;
            CameraPosition = cameraPosition;
        }

        public ActorID Actor { get; }
        public bool IsSelected { get; }
        public bool HasTransform { get; }
        public TransformData World { get; }
        public Vector3 CameraPosition { get; }
    }

    // A component that draws gizmos: the editor calls OnDrawGizmos every frame, in edit and play mode, for each such
    // component of an actor it shows (not hidden), from any module. Draw with Gizmos; the lines show in Scene views only.
    // A player build never calls it. Gizmos.Color, Overlay and the local space are reset before each call.
    [ScriptBase("Calls OnDrawGizmos(context) every frame in Scene views to draw editor-only shapes. The context says whether the actor is selected.",
        Kind = ScriptBaseKind.Interface, Requires = typeof(Component), Order = 20)]
    public interface IDrawGizmos
    {
        void OnDrawGizmos(in GizmoContext context);
    }

    // Editor gizmo drawing for IDrawGizmos components: world-space lines in Scene views only (DebugDraw lines show in Game
    // views too). Shapes are drawn in the current local space (Local), so a component can draw in its actor's space.
    // Colours are linear; alpha blends. Main thread only.
    public static class Gizmos
    {
        private static readonly List<DebugLine> _batch = new();
        private static readonly HashSet<Type> _failed = new();
        private static bool _collecting;
        private static List<DebugLine>? _captured;
        // This module's attached IDrawGizmos components, so a frame doesn't visit the actors without one.
        private static readonly Dictionary<IDrawGizmos, Actor> _drawers = new(ReferenceEqualityComparer.Instance);
        private static readonly List<KeyValuePair<IDrawGizmos, Actor>> _drawing = new();
        private static TransformData _space = TransformData.Identity;

        public static Color Color { get; set; } = Color.White();

        // Drawn over everything instead of being hidden by nearer geometry.
        public static bool Overlay { get; set; }

        // The space shapes are given in: points are scaled, rotated and moved by this pose.
        public static TransformData Space
        {
            get => _space;
            set => _space = value;
        }

        // Draws in pose's space until the scope is disposed (then the previous space comes back).
        public static SpaceScope Local(in TransformData pose)
        {
            SpaceScope scope = new(_space);
            _space = pose;
            return scope;
        }

        public readonly struct SpaceScope : IDisposable
        {
            private readonly TransformData _previous;

            internal SpaceScope(in TransformData previous) => _previous = previous;

            public void Dispose() => _space = _previous;
        }

        public static void DrawLine(Vector3 from, Vector3 to) => Add(ToWorld(from), ToWorld(to));

        // A line from origin along direction (its length is the direction's length).
        public static void DrawRay(Vector3 origin, Vector3 direction) =>
            DrawLine(origin, new Vector3(origin.x + direction.x, origin.y + direction.y, origin.z + direction.z));

        // Three lines through point, size long, along the space's axes.
        public static void DrawCross(Vector3 point, float size)
        {
            float h = size * 0.5f;
            DrawLine(new Vector3(point.x - h, point.y, point.z), new Vector3(point.x + h, point.y, point.z));
            DrawLine(new Vector3(point.x, point.y - h, point.z), new Vector3(point.x, point.y + h, point.z));
            DrawLine(new Vector3(point.x, point.y, point.z - h), new Vector3(point.x, point.y, point.z + h));
        }

        // The 12 edges of a box along the space's axes.
        public static void DrawWireCube(Vector3 center, Vector3 size)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = ToWorld(new Vector3(
                    center.x + ((i & 1) != 0 ? 0.5f : -0.5f) * size.x,
                    center.y + ((i & 2) != 0 ? 0.5f : -0.5f) * size.y,
                    center.z + ((i & 4) != 0 ? 0.5f : -0.5f) * size.z));
            for (int i = 0; i < 8; i++)
                for (int bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0)
                        Add(corners[i], corners[i | bit]);
        }

        // A circle of radius around center, facing normal (in the space).
        public static void DrawWireCircle(Vector3 center, Vector3 normal, float radius, int segments = 48)
        {
            float length = MathF.Sqrt(normal.x * normal.x + normal.y * normal.y + normal.z * normal.z);
            if (length <= 0.0f || radius <= 0.0f)
                return;
            Vector3 n = new(normal.x / length, normal.y / length, normal.z / length);
            Vector3 helper = MathF.Abs(n.y) < 0.9f ? new Vector3(0.0f, 1.0f, 0.0f) : new Vector3(1.0f, 0.0f, 0.0f);
            Vector3 u = Normalize(Cross(helper, n));
            Vector3 v = Cross(n, u);
            Circle(center, u, v, radius, segments);
        }

        // Three circles (the space's XY, XZ and YZ planes) of radius around center.
        public static void DrawWireSphere(Vector3 center, float radius, int segments = 48)
        {
            if (radius <= 0.0f)
                return;
            Vector3 x = new(1.0f, 0.0f, 0.0f), y = new(0.0f, 1.0f, 0.0f), z = new(0.0f, 0.0f, 1.0f);
            Circle(center, x, y, radius, segments);
            Circle(center, x, z, radius, segments);
            Circle(center, y, z, radius, segments);
        }

        // A cylinder along the space's Y: height tall, the two end circles joined by four lines.
        public static void DrawWireCylinder(Vector3 center, float radius, float height, int segments = 32)
        {
            if (radius <= 0.0f)
                return;
            float h = MathF.Max(height, 0.0f) * 0.5f;
            Vector3 x = new(1.0f, 0.0f, 0.0f), z = new(0.0f, 0.0f, 1.0f);
            Circle(new Vector3(center.x, center.y - h, center.z), x, z, radius, segments);
            Circle(new Vector3(center.x, center.y + h, center.z), x, z, radius, segments);
            for (int i = 0; i < 4; i++)
            {
                float angle = MathF.PI * 0.5f * i;
                float c = MathF.Cos(angle) * radius, s = MathF.Sin(angle) * radius;
                DrawLine(new Vector3(center.x + c, center.y - h, center.z + s), new Vector3(center.x + c, center.y + h, center.z + s));
            }
        }

        // A capsule along the space's Y: height is the full height, end caps included.
        public static void DrawWireCapsule(Vector3 center, float radius, float height, int segments = 32)
        {
            if (radius <= 0.0f)
                return;
            float h = MathF.Max(height * 0.5f - radius, 0.0f);
            Vector3 x = new(1.0f, 0.0f, 0.0f), y = new(0.0f, 1.0f, 0.0f), z = new(0.0f, 0.0f, 1.0f);
            Vector3 top = new(center.x, center.y + h, center.z), bottom = new(center.x, center.y - h, center.z);
            Circle(top, x, z, radius, segments);
            Circle(bottom, x, z, radius, segments);
            Arc(top, x, y, radius, 0.0f, MathF.PI, segments / 2);
            Arc(top, z, y, radius, 0.0f, MathF.PI, segments / 2);
            Arc(bottom, x, y, radius, MathF.PI, MathF.PI, segments / 2);
            Arc(bottom, z, y, radius, MathF.PI, MathF.PI, segments / 2);
            for (int i = 0; i < 4; i++)
            {
                float angle = MathF.PI * 0.5f * i;
                float c = MathF.Cos(angle) * radius, s = MathF.Sin(angle) * radius;
                DrawLine(new Vector3(bottom.x + c, bottom.y, bottom.z + s), new Vector3(top.x + c, top.y, top.z + s));
            }
        }

        // Adds the lines draw makes to lines instead of showing them.
        internal static void Capture(List<DebugLine> lines, Action draw)
        {
            List<DebugLine>? previous = _captured;
            TransformData space = _space;
            Color color = Color;
            _captured = lines;
            try
            {
                draw();
            }
            finally
            {
                _captured = previous;
                _space = space;
                Color = color;
            }
        }

        // The size of a marker that looks about the same at any distance from the Scene camera, up to a limit.
        internal static float MarkerSize(float distance) => MathF.Min(distance * MarkerScale, MarkerMax);

        private const float MarkerScale = 0.035f;
        private const float MarkerMax = 1.0f;

        internal static void Add(IDrawGizmos drawer, Actor actor) => _drawers[drawer] = actor;

        internal static void Remove(IDrawGizmos drawer) => _drawers.Remove(drawer);

        // Called by the editor once a frame in every module: runs OnDrawGizmos of this module's IDrawGizmos components.
        // actorState(id) returns bit 0 = selected, bit 1 = skip (hidden).
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void DrawModule(Func<ulong, int> actorState, float cameraX, float cameraY, float cameraZ)
        {
            if (ScriptRuntime.EnginePtr == 0 || _collecting)
                return;
            Vector3 camera = new(cameraX, cameraY, cameraZ);
            _collecting = true;
            try
            {
                _drawing.AddRange(_drawers);
                foreach ((IDrawGizmos drawer, Actor actor) in _drawing)
                {
                    if (!actor.IsValid)
                        continue;
                    int state = actorState(actor.ID.Value);
                    if ((state & 2) != 0)
                        continue;
                    bool hasTransform = Transform.Exists(actor.ID);
                    GizmoContext context = new(actor.ID, (state & 1) != 0, hasTransform,
                        hasTransform ? Transform.Of(actor.ID).World : TransformData.Identity, camera);
                    Reset();
                    try
                    {
                        drawer.OnDrawGizmos(context);
                    }
                    catch (Exception e)
                    {
                        if (_failed.Add(drawer.GetType()))
                            Debug.LogException(e, actor);
                    }
                }
            }
            finally
            {
                _drawing.Clear();
                _collecting = false;
                Reset();
                Flush();
            }
        }

        private static void Reset()
        {
            Color = Color.White();
            Overlay = false;
            _space = TransformData.Identity;
        }

        private static void Arc(Vector3 center, Vector3 u, Vector3 v, float radius, float start, float sweep, int segments)
        {
            segments = Math.Clamp(segments, 2, 256);
            Vector3 previous = default;
            for (int i = 0; i <= segments; i++)
            {
                float angle = start + sweep * i / segments;
                float c = MathF.Cos(angle) * radius, s = MathF.Sin(angle) * radius;
                Vector3 point = ToWorld(new Vector3(center.x + u.x * c + v.x * s, center.y + u.y * c + v.y * s, center.z + u.z * c + v.z * s));
                if (i > 0)
                    Add(previous, point);
                previous = point;
            }
        }

        private static void Circle(Vector3 center, Vector3 u, Vector3 v, float radius, int segments)
        {
            segments = Math.Clamp(segments, 4, 256);
            Vector3 previous = default;
            for (int i = 0; i <= segments; i++)
            {
                float angle = MathF.Tau * i / segments;
                float c = MathF.Cos(angle) * radius, s = MathF.Sin(angle) * radius;
                Vector3 point = ToWorld(new Vector3(center.x + u.x * c + v.x * s, center.y + u.y * c + v.y * s, center.z + u.z * c + v.z * s));
                if (i > 0)
                    Add(previous, point);
                previous = point;
            }
        }

        private static Vector3 ToWorld(Vector3 p)
        {
            float x = p.x * _space.ScaleX, y = p.y * _space.ScaleY, z = p.z * _space.ScaleZ;
            float qx = _space.RotationX, qy = _space.RotationY, qz = _space.RotationZ, qw = _space.RotationW;
            float tx = 2.0f * (qy * z - qz * y), ty = 2.0f * (qz * x - qx * z), tz = 2.0f * (qx * y - qy * x);
            return new Vector3(
                x + qw * tx + (qy * tz - qz * ty) + _space.PositionX,
                y + qw * ty + (qz * tx - qx * tz) + _space.PositionY,
                z + qw * tz + (qx * ty - qy * tx) + _space.PositionZ);
        }

        private static void Add(Vector3 from, Vector3 to)
        {
            ScriptThread.CheckMain("Gizmos");
            DebugLineFlags flags = DebugLineFlags.SceneOnly | (Overlay ? DebugLineFlags.NoDepthTest : DebugLineFlags.None);
            (_captured ?? _batch).Add(new DebugLine(from, to, Color.ToSRGB().ToColor32(), flags));
            if (!_collecting && _captured is null)
                Flush();
        }

        private static void Flush()
        {
            if (_batch.Count == 0)
                return;
            DebugDraw.Submit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batch));
            _batch.Clear();
        }

        private static Vector3 Cross(Vector3 a, Vector3 b) => new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        private static Vector3 Normalize(Vector3 v)
        {
            float length = MathF.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
            return length > 0.0f ? new Vector3(v.x / length, v.y / length, v.z / length) : v;
        }
    }
}
