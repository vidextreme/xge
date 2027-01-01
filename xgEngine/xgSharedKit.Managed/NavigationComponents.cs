// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields, NavigationPlane, NavSurfaceBounds, NavAgentFlags, NavLinkDirection and NavObstacleShape are generated from
    // xgNavigation.h (Generated/xgNavigation.generated.cs).
    public partial struct NavSurfaceData
    {
        public static NavSurfaceData Default => new() { Size = new Vector3(20.0f, 10.0f, 20.0f) };
    }

    public partial struct NavAgentData
    {
        public static NavAgentData Default => new()
        {
            Speed = 3.5f,
            Acceleration = 12.0f,
            TurnSpeed = 360.0f,
            StoppingDistance = 0.2f,
            Flags = NavAgentFlags.Avoidance,
            Priority = 50,
        };
    }

    public partial struct NavLinkData
    {
        public static NavLinkData Default => new() { End = new Vector3(0.0f, 0.0f, 3.0f), Area = Navigation.Jump };
    }

    public partial struct NavObstacleData
    {
        public static NavObstacleData Default => new() { Radius = 0.5f, Height = 2.0f, Size = new Vector3(1.0f, 2.0f, 1.0f) };
    }

    public partial struct NavAreaData
    {
        public static NavAreaData Default => new() { Area = Navigation.NotWalkable, Size = new Vector3(4.0f, 2.0f, 4.0f) };
    }

    [Flags]
    public enum NavigationOverlays
    {
        None = 0,
        Navmesh = 1 << 0,
        Tiles = 1 << 1,
        Links = 1 << 2,
        Paths = 1 << 3,
        All = Navmesh | Tiles | Links | Paths,
        Default = Navmesh | Links | Paths,
    }

    // One setting for every script module: each has its own copy of this library, so it is kept with the process. The editor
    // sets the areas' colours from the project's settings.
    public static class NavigationGizmos
    {
        private const string ShownKey = "xge.NavigationOverlays";
        private const string BrokenKey = "xge.NavigationLinkBroken";
        private const string ColorsKey = "xge.NavigationAreaColors";
        private static readonly uint[] _defaults = { 0x4c9be8, 0x6a6a6a, 0xe8a24c };

        public static NavigationOverlays Shown
        {
            get => AppContext.GetData(ShownKey) is int shown ? (NavigationOverlays)shown : NavigationOverlays.Default;
            set => AppContext.SetData(ShownKey, (int)value);
        }

        public static bool Shows(NavigationOverlays overlay) => (Shown & overlay) != 0;

        // Whether a link has an end off the baked navmesh, answered by the editor. In the AppContext like Shown, because
        // gizmos also draw in the project's load context.
        public static Func<ulong, bool>? LinkBroken
        {
            get => AppContext.GetData(BrokenKey) as Func<ulong, bool>;
            set => AppContext.SetData(BrokenKey, value);
        }

        // 0xRRGGBB for each area.
        public static uint[]? AreaColors
        {
            get => AppContext.GetData(ColorsKey) as uint[];
            set => AppContext.SetData(ColorsKey, value);
        }

        public static Color AreaColor(uint area, float alpha = 1.0f)
        {
            uint[] colors = AreaColors ?? _defaults;
            uint rgb = area < colors.Length ? colors[area] : 0xb07a3c;
            return new Color(Linear(rgb >> 16), Linear(rgb >> 8), Linear(rgb), alpha);
        }

        private static float Linear(uint part)
        {
            float value = (part & 255) / 255.0f;
            return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }
    }

    // The ground agents of one type walk on. Bake it in the Inspector or with Tools > Navigation: it reads the static
    // colliders (Collider Shape and Collider Mesh without a moving Rigid Body) and saves a navmesh asset.
    [ComponentIcon("SceneGrid", Color = "#5AA9E6")]
    [RequireComponent(typeof(Transform))]
    public sealed class NavSurface : ComponentDataSet<NavSurfaceData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref NavSurfaceData data = ref Data1;
            if (data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f)
                data = NavSurfaceData.Default;
        }

        public NavigationPlane Plane
        {
            get => Data1.Plane;
            set => Data1.Plane = value;
        }

        public uint AgentType
        {
            get => Data1.AgentType;
            set => Data1.AgentType = value;
        }

        public NavSurfaceBounds Bounds
        {
            get => Data1.Bounds;
            set => Data1.Bounds = value;
        }

        // The box when Bounds is Box.
        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = new Vector3(MathF.Abs(value.x), MathF.Abs(value.y), MathF.Abs(value.z));
        }

        // The layers it reads, one bit each.
        public uint Layers
        {
            get => ~Data1.IgnoredLayers;
            set => Data1.IgnoredLayers = ~value;
        }

        // Actors with any of these traits are left out; those with IgnoreNavigation always are.
        public NodeTraits IgnoredTraits
        {
            get => Data1.IgnoredTraits;
            set => Data1.IgnoredTraits = value;
        }

        // 0 = a third of the agent's radius.
        public float CellSize
        {
            get => Data1.CellSize;
            set => Data1.CellSize = MathF.Max(value, 0.0f);
        }

        public AssetReference Navmesh
        {
            get => Data1.Navmesh;
            set => Data1.Navmesh = value;
        }

        public NavmeshInfo Info => Navigation.GetInfo(Navigation.SurfaceNavmesh(ActorID));

        // Bakes on worker threads, for levels the game makes itself. Paths use the result in a later frame, when Info.State is
        // Ready. It isn't saved.
        public bool Bake() => Navigation.BakeSurface(ActorID);

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.IsSelected || !context.HasTransform || Data1.Bounds != NavSurfaceBounds.Box)
                return;
            Vector3 scale = context.World.Scale;
            Gizmos.Color = new Color(0.1f, 0.4f, 0.79f, 0.8f);
            Gizmos.DrawWireCube(context.World.Position, new Vector3(Data1.Size.x * scale.x, Data1.Size.y * scale.y, Data1.Size.z * scale.z));
        }
    }

    // Walks its actor over the navmesh of its agent type: MoveTo and it finds the way, steers around other agents and turns to
    // where it goes. It moves while the game runs. With a Rigid Body, that must be Kinematic.
    [ComponentIcon("Actor", Color = "#7FD1A8")]
    [RequireComponent(typeof(Transform))]
    public sealed unsafe class NavAgent : ComponentDataSet<NavAgentData>, IDrawGizmos
    {
        private readonly NavPath _shown = new();

        protected override void OnAttached()
        {
            ref NavAgentData data = ref Data1;
            if (data.Speed == 0.0f && data.Acceleration == 0.0f && data.TurnSpeed == 0.0f)
                data = NavAgentData.Default;
        }

        public uint AgentType
        {
            get => Data1.AgentType;
            set => Data1.AgentType = value;
        }

        // Metres a second.
        public float Speed
        {
            get => Data1.Speed;
            set => Data1.Speed = MathF.Max(value, 0.0f);
        }

        public float Acceleration
        {
            get => Data1.Acceleration;
            set => Data1.Acceleration = MathF.Max(value, 0.0f);
        }

        // Degrees a second; 0 = the game turns it.
        public float TurnSpeed
        {
            get => Data1.TurnSpeed;
            set => Data1.TurnSpeed = MathF.Max(value, 0.0f);
        }

        // How close to the target counts as arrived.
        public float StoppingDistance
        {
            get => Data1.StoppingDistance;
            set => Data1.StoppingDistance = MathF.Max(value, 0.0f);
        }

        // Steers around other agents.
        public bool Avoidance
        {
            get => (Data1.Flags & NavAgentFlags.Avoidance) != 0;
            set => Data1.Flags = value ? Data1.Flags | NavAgentFlags.Avoidance : Data1.Flags & ~NavAgentFlags.Avoidance;
        }

        // Agents with a lower priority give way.
        public int Priority
        {
            get => Data1.Priority;
            set => Data1.Priority = Math.Clamp(value, 0, 100);
        }

        // One bit per area it may not enter.
        public uint IgnoredAreas
        {
            get => Data1.IgnoredAreas;
            set => Data1.IgnoredAreas = value;
        }

        public NavAgentStatus Status => Navigation.AgentOf(ActorID).Status;
        public bool IsMoving => Status == NavAgentStatus.Moving;
        public bool HasArrived => Status == NavAgentStatus.Arrived;
        // Crossing a Nav Link: play the jump.
        public bool IsOnLink => Navigation.AgentOf(ActorID).IsOnLink != 0;

        public Vector3 Velocity
        {
            get
            {
                Navigation.AgentAbi info = Navigation.AgentOf(ActorID);
                return Navigation.V(info.Velocity);
            }
        }

        public Vector3 Target
        {
            get
            {
                Navigation.AgentAbi info = Navigation.AgentOf(ActorID);
                return Navigation.V(info.Target);
            }
        }

        // Finds the way there and walks it. Call it again when the target moves. False when the agent isn't active.
        public bool MoveTo(Vector3 target) => Navigation.MoveAgent(ActorID, target);

        // Stays where it is.
        public void Stop() => Navigation.StopAgent(ActorID);

        // The path it would take from where it stands.
        public bool FindPath(Vector3 target, NavPath path) =>
            Navigation.FindPath(Transform!.Position, target, path, AgentType, ignoredAreas: IgnoredAreas);

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.IsSelected || !context.HasTransform)
                return;
            if (Status is not (NavAgentStatus.Moving or NavAgentStatus.Unreachable) || !NavigationGizmos.Shows(NavigationOverlays.Paths))
                return;
            FindPath(Target, _shown);
            Draw(_shown);
        }

        // A path as the Scene view shows it: green to the target, amber when it ends before it.
        public static void Draw(NavPath path)
        {
            Gizmos.Overlay = true;
            Gizmos.Color = path.ReachesTarget ? new Color(0.21f, 0.8f, 0.39f) : new Color(0.9f, 0.5f, 0.08f);
            ReadOnlySpan<Vector3> points = path.Points;
            for (int i = 1; i < points.Length; i++)
                Gizmos.DrawLine(points[i - 1], points[i]);
            foreach (Vector3 point in points)
                Gizmos.DrawCross(point, 0.2f);
            Gizmos.Overlay = false;
        }
    }

    // A way between two points that no ground joins: a jump, a drop, a ladder. Baked into the navmesh. Agents cross it on their
    // own, as long as they may enter its Area.
    [ComponentIcon("Link", Color = "#E8A24C")]
    [RequireComponent(typeof(Transform))]
    public sealed class NavLink : ComponentDataSet<NavLinkData>, IDrawGizmos
    {
        private const int Segments = 16;

        protected override void OnAttached()
        {
            ref NavLinkData data = ref Data1;
            if (IsZero(data.Start) && IsZero(data.End))
                data = NavLinkData.Default;
        }

        // Local to the actor.
        public Vector3 Start
        {
            get => Data1.Start;
            set => Data1.Start = value;
        }

        public Vector3 End
        {
            get => Data1.End;
            set => Data1.End = value;
        }

        public NavLinkDirection Direction
        {
            get => Data1.Direction;
            set => Data1.Direction = value;
        }

        public uint Area
        {
            get => Data1.Area;
            set => Data1.Area = value;
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected && !NavigationGizmos.Shows(NavigationOverlays.Links))
                return;
            Vector3 a, b;
            Quaternion q = context.World.Rotation;
            a = Place(Data1.Start, context.World, q);
            b = Place(Data1.End, context.World, q);
            bool broken = NavigationGizmos.LinkBroken?.Invoke(ActorID.Value) == true;
            Gizmos.Color = broken ? new Color(0.9f, 0.08f, 0.06f, context.IsSelected ? 1.0f : 0.8f) : NavigationGizmos.AreaColor(Data1.Area, context.IsSelected ? 1.0f : 0.7f);
            float x = b.x - a.x, y = b.y - a.y, z = b.z - a.z;
            float height = MathF.Sqrt(x * x + y * y + z * z) * 0.2f;
            Vector3 previous = a;
            for (int i = 1; i <= Segments; i++)
            {
                float t = i / (float)Segments;
                Vector3 point = new(a.x + x * t, a.y + y * t + 4.0f * height * t * (1.0f - t), a.z + z * t);
                if (!broken || i % 2 == 1)
                    Gizmos.DrawLine(previous, point);
                previous = point;
            }
            Vector3 up = new(0.0f, 1.0f, 0.0f);
            Gizmos.DrawWireCircle(a, up, 0.25f, 16);
            Gizmos.DrawWireCircle(b, up, 0.25f, 16);
            Arrow(a, b);
            if (Data1.Direction == NavLinkDirection.BothWays)
                Arrow(b, a);
        }

        private static void Arrow(Vector3 from, Vector3 to)
        {
            float x = to.x - from.x, z = to.z - from.z;
            float length = MathF.Sqrt(x * x + z * z);
            if (length < 1e-3f)
                return;
            x *= 0.35f / length;
            z *= 0.35f / length;
            Vector3 tip = new(to.x, to.y + 0.02f, to.z);
            Gizmos.DrawLine(tip, new Vector3(tip.x - x + z * 0.5f, tip.y, tip.z - z - x * 0.5f));
            Gizmos.DrawLine(tip, new Vector3(tip.x - x - z * 0.5f, tip.y, tip.z - z + x * 0.5f));
        }

        private static Vector3 Place(Vector3 local, in TransformData world, Quaternion q)
        {
            Vector3 p = new(local.x * world.Scale.x, local.y * world.Scale.y, local.z * world.Scale.z);
            float tx = 2.0f * (q.y * p.z - q.z * p.y), ty = 2.0f * (q.z * p.x - q.x * p.z), tz = 2.0f * (q.x * p.y - q.y * p.x);
            return new Vector3(
                world.Position.x + p.x + q.w * tx + q.y * tz - q.z * ty,
                world.Position.y + p.y + q.w * ty + q.z * tx - q.x * tz,
                world.Position.z + p.z + q.w * tz + q.x * ty - q.y * tx);
        }

        private static bool IsZero(Vector3 v) => v.x == 0.0f && v.y == 0.0f && v.z == 0.0f;
    }

    // Cuts a hole in the navmesh while the game runs, and closes it when it moves on or goes: crates, doors, vehicles. No bake
    // is needed.
    [ComponentIcon("Blocks", Color = "#E0705F")]
    [RequireComponent(typeof(Transform))]
    public sealed class NavObstacle : ComponentDataSet<NavObstacleData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref NavObstacleData data = ref Data1;
            if (data.Radius == 0.0f && data.Height == 0.0f)
                data = NavObstacleData.Default;
        }

        public NavObstacleShape Shape
        {
            get => Data1.Shape;
            set => Data1.Shape = value;
        }

        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = value;
        }

        public float Radius
        {
            get => Data1.Radius;
            set => Data1.Radius = MathF.Max(value, 0.0f);
        }

        public float Height
        {
            get => Data1.Height;
            set => Data1.Height = MathF.Max(value, 0.0f);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.IsSelected || !context.HasTransform)
                return;
            using (Gizmos.Local(context.World))
            {
                Gizmos.Color = new Color(0.74f, 0.16f, 0.11f);
                if (Data1.Shape == NavObstacleShape.Box)
                    Gizmos.DrawWireCube(default, Data1.Size);
                else
                    Gizmos.DrawWireCylinder(default, Data1.Radius, Data1.Height);
            }
        }
    }

    // Ground inside this box is of another area: mud that costs more, or a place agents never enter. Baked into the navmesh.
    [ComponentIcon("Rect", Color = "#C79A5B")]
    [RequireComponent(typeof(Transform))]
    public sealed class NavArea : ComponentDataSet<NavAreaData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref NavAreaData data = ref Data1;
            if (data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f)
                data = NavAreaData.Default;
        }

        public uint Area
        {
            get => Data1.Area;
            set => Data1.Area = value;
        }

        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = value;
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected && !NavigationGizmos.Shows(NavigationOverlays.Navmesh))
                return;
            using (Gizmos.Local(context.World))
            {
                Gizmos.Color = NavigationGizmos.AreaColor(Data1.Area, context.IsSelected ? 1.0f : 0.35f);
                Gizmos.DrawWireCube(default, Data1.Size);
            }
        }
    }

    public static class NavigationSteps
    {
        // Ends when the agent has arrived, and fails when it can't get there.
        [Step("Move To", Category = "Navigation", Icon = "Move", Tooltip = "A Nav Agent walks to an actor. Fails when there is no way")]
        public static async Task<bool> MoveTo(StepContext context, SlotRef<NavAgent> agent, SlotRef<Transform> target,
            [Tooltip("Keeps going after a target that moves")] bool follow = false)
        {
            NavAgent walker = agent.Object;
            Vector3 to = target.Object.Position;
            if (!walker.MoveTo(to))
                return false;
            try
            {
                while (true)
                {
                    await context.Wait(0.1f);
                    if (agent.IsEmpty)
                        return false;
                    if (walker.Status == NavAgentStatus.Arrived)
                        return true;
                    if (walker.Status == NavAgentStatus.Unreachable)
                        return false;
                    if (!follow || target.IsEmpty)
                        continue;
                    Vector3 now = target.Object.Position;
                    if (MathF.Abs(now.x - to.x) + MathF.Abs(now.y - to.y) + MathF.Abs(now.z - to.z) < 0.25f)
                        continue;
                    to = now;
                    walker.MoveTo(to);
                }
            }
            finally
            {
                if (context.CancellationToken.IsCancellationRequested && !agent.IsEmpty)
                    walker.Stop();
            }
        }
    }
}
