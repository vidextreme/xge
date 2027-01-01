// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields, PhysicsMotionType, RigidBodyFlags, ColliderPrimitive, ColliderMeshMode and ColliderFlags are generated from xgPhysics.h
    // (Generated/xgPhysics.generated.cs).
    public partial struct RigidBodyData
    {
        public static RigidBodyData Default => new()
        {
            MotionType = PhysicsMotionType.Dynamic,
            Mass = 1.0f,
            AngularDamping = 0.05f,
            GravityFactor = 1.0f,
        };
    }

    public partial struct ColliderShapeData
    {
        public static ColliderShapeData Default => new()
        {
            Shape = ColliderPrimitive.Box,
            Size = new Vector3(1.0f, 1.0f, 1.0f),
            Radius = 0.5f,
            Height = 2.0f,
        };
    }

    public enum PhysicsForceMode : uint
    {
        // Applied over the next fixed step (newtons, or newton-metres for torque).
        Force = 0,
        // Applied at once (newton-seconds).
        Impulse = 1,
        // Applied over the next fixed step regardless of mass (m/s^2, or rad/s^2 for torque).
        Acceleration = 2,
    }

    public enum PhysicsContactEvent : uint
    {
        Begin = 0,
        End = 1,
        TriggerEnter = 2,
        TriggerExit = 3,
        // A Jointer of an archetype broke: A and B are the placed actor, Element the Object it held.
        JointBreak = 4,
    }

    public struct PhysicsHit
    {
        public ActorID Actor;
        public Vector3 Point;
        public Vector3 Normal;
        public float Distance;
        // Which of the actor's colliders was hit.
        public PhysicsColliderKind Collider;

        // The Object of the actor's archetype that was hit; empty for one of the actor's own colliders.
        public readonly string Element => Physics.GetHitElement(this);
    }

    // A contact or trigger event of last frame's fixed steps. Normal points from A to B; Point and Normal are zero for
    // End and TriggerExit.
    public struct PhysicsContact
    {
        public ActorID A;
        public ActorID B;
        public PhysicsContactEvent Event;
        public Vector3 Point;
        public Vector3 Normal;
        // JointBreak only.
        public string Element;
    }

    // Components that want their actor's contact and trigger events: called once per frame (play mode) for the events of
    // the previous frame's fixed steps. other is the actor touched; contact.Normal points away from this actor.
    [ScriptBase("Receives the actor's physics contact and trigger events (OnContactBegin/End, OnTriggerEnter/Exit, OnJointBreak).",
        Kind = ScriptBaseKind.Interface, Label = "IPhysicsContacts", Requires = typeof(Component), Order = 3)]
    public interface IPhysicsContacts
    {
        void OnContactBegin(in PhysicsContact contact, ActorID other) { }
        void OnContactEnd(in PhysicsContact contact, ActorID other) { }
        void OnTriggerEnter(in PhysicsContact contact, ActorID other) { }
        void OnTriggerExit(in PhysicsContact contact, ActorID other) { }
        // A Jointer of this actor's archetype broke; element is the Object it held.
        void OnJointBreak(string element) { }
    }

    // Moved by the physics simulation (Dynamic), by its transform (Kinematic) or not at all (Static). The body's shape
    // comes from the actor's ColliderShape and ColliderMesh; without either the actor has no body. Simulated in play mode
    // at the fixed update rate.
    [ComponentIcon("Physics", Color = "#E0794A")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class RigidBody : ComponentDataSet<RigidBodyData>
    {
        protected override void OnAttached()
        {
            ref RigidBodyData data = ref Data1;
            if (data.Mass == 0.0f && data.GravityFactor == 0.0f && data.LinearDamping == 0.0f && data.AngularDamping == 0.0f)
                data = RigidBodyData.Default;
        }

        public PhysicsMotionType MotionType
        {
            get => Data1.MotionType;
            set => Data1.MotionType = value;
        }

        public bool IsKinematic
        {
            get => Data1.MotionType == PhysicsMotionType.Kinematic;
            set => Data1.MotionType = value ? PhysicsMotionType.Kinematic : PhysicsMotionType.Dynamic;
        }

        // 0 derives the mass from the collider's density and volume.
        public float Mass
        {
            get => Data1.Mass;
            set => Data1.Mass = MathF.Max(value, 0.0f);
        }

        public float GravityFactor
        {
            get => Data1.GravityFactor;
            set => Data1.GravityFactor = value;
        }

        public float LinearDamping
        {
            get => Data1.LinearDamping;
            set => Data1.LinearDamping = MathF.Max(value, 0.0f);
        }

        public float AngularDamping
        {
            get => Data1.AngularDamping;
            set => Data1.AngularDamping = MathF.Max(value, 0.0f);
        }

        public RigidBodyFlags Flags
        {
            get => Data1.Flags;
            set => Data1.Flags = value;
        }

        public Vector3 Velocity
        {
            get => Physics.GetLinearVelocity(Actor.ID);
            set => Physics.SetLinearVelocity(Actor.ID, value);
        }

        public Vector3 AngularVelocity
        {
            get => Physics.GetAngularVelocity(Actor.ID);
            set => Physics.SetAngularVelocity(Actor.ID, value);
        }

        public bool AddForce(Vector3 force, PhysicsForceMode mode = PhysicsForceMode.Force) => Physics.AddForce(Actor.ID, force, mode);

        public bool AddTorque(Vector3 torque, PhysicsForceMode mode = PhysicsForceMode.Force) => Physics.AddTorque(Actor.ID, torque, mode);

        // Moves the body to the actor's transform now, keeping its velocity.
        public bool Teleport() => Physics.Teleport(Actor.ID);
    }

    // A box, sphere, capsule or cylinder the actor collides with, at Center (local) and scaled by the actor's world scale.
    // Alone it makes a static body; with a RigidBody, a moving one. Its surface (friction, bounce, density) comes from
    // Material. With a ColliderMesh on the same actor, both make one body. A trigger reports overlaps without colliding.
    [ComponentIcon("Sphere", Color = "#7CC47F")]
    [RequireComponent(typeof(Transform))]
    [FormerlyNamed("xg.Collider")]
    public sealed partial class ColliderShape : ComponentDataSet<ColliderShapeData>, IDrawGizmos
    {
        // Selected: a green wireframe of the shape (amber for triggers), placed like the body is.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected)
                return;
            ColliderShapeData data = Data1;
            PhysicsShapeType shape = data.Shape switch
            {
                ColliderPrimitive.Sphere => PhysicsShapeType.Sphere,
                ColliderPrimitive.Capsule => PhysicsShapeType.Capsule,
                ColliderPrimitive.Cylinder => PhysicsShapeType.Cylinder,
                _ => PhysicsShapeType.Box,
            };
            Gizmos.Color = ColliderGizmos.ColorOf(data.Flags);
            ColliderGizmos.Draw(context.World, new ColliderWire
            {
                Shape = shape, Size = data.Size, Radius = data.Radius, Height = data.Height, Center = data.Center, Rotation = data.Rotation,
            });
        }

        protected override void OnAttached()
        {
            ref ColliderShapeData data = ref Data1;
            if (data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f && data.Radius == 0.0f && data.Height == 0.0f)
                data = ColliderShapeData.Default;
        }

        public ColliderPrimitive Shape
        {
            get => Data1.Shape;
            set => Data1.Shape = value;
        }

        // Box only: the full extent on each axis, in metres.
        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = new Vector3(MathF.Max(value.x, 0.0f), MathF.Max(value.y, 0.0f), MathF.Max(value.z, 0.0f));
        }

        public float Radius
        {
            get => Data1.Radius;
            set => Data1.Radius = MathF.Max(value, 0.0f);
        }

        // Capsule and cylinder: the full height along the actor's Y.
        public float Height
        {
            get => Data1.Height;
            set => Data1.Height = MathF.Max(value, 0.0f);
        }

        // A physics material (.xcy): friction, bounce and density. None uses the project's default material.
        public AssetReference Material
        {
            get => Data1.Material;
            set => Data1.Material = value;
        }

        public Vector3 Center
        {
            get => Data1.Center;
            set => Data1.Center = value;
        }

        // Euler degrees (x pitch, y yaw, z roll), local to the actor.
        public Vector3 Rotation
        {
            get => Data1.Rotation;
            set => Data1.Rotation = value;
        }

        public bool IsTrigger
        {
            get => (Data1.Flags & ColliderFlags.Trigger) != 0;
            set => Data1.Flags = value ? Data1.Flags | ColliderFlags.Trigger : Data1.Flags & ~ColliderFlags.Trigger;
        }

        // The actor's layer (Actor.Layer).
        public uint Layer
        {
            get => Actor.Layer;
            set => Actor.Layer = Math.Min(value, ActorTree.LayerCount - 1);
        }
    }

    // A collision shape cooked from a model (turn on Collision in its import settings): its convex hull, or its exact
    // triangles for static and kinematic bodies (a dynamic body falls back to the hull). Placed at Center and scaled by
    // the actor's world scale; MeshItem picks one submesh's collision (zero = the whole model).
    [ComponentIcon("Mesh", Color = "#7CC47F")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class ColliderMesh : ComponentDataSet<ColliderMeshData>, IDrawGizmos
    {
        // Selected: the hull's edges (or the mesh's, up to a few thousand triangles), green or amber for triggers.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected)
                return;
            ColliderMeshData data = Data1;
            Gizmos.Color = ColliderGizmos.ColorOf(data.Flags);
            ColliderGizmos.Draw(context.World, new ColliderWire
            {
                Shape = data.Mode == ColliderMeshMode.TriangleMesh ? PhysicsShapeType.Mesh : PhysicsShapeType.ConvexHull,
                Mesh = data.Mesh.Guid, MeshItem = data.MeshItem, Center = data.Center, Rotation = data.Rotation,
            });
        }

        public ColliderMeshMode Mode
        {
            get => Data1.Mode;
            set => Data1.Mode = value;
        }

        // A model with collision data.
        public AssetReference Mesh
        {
            get => Data1.Mesh;
            set => Data1.Mesh = value;
        }

        // One submesh's collision item of Mesh; zero = the whole model.
        public ResourceGUID MeshItem
        {
            get => Data1.MeshItem;
            set => Data1.MeshItem = value;
        }

        // A physics material (.xcy): friction, bounce and density. None uses the project's default material.
        public AssetReference Material
        {
            get => Data1.Material;
            set => Data1.Material = value;
        }

        public Vector3 Center
        {
            get => Data1.Center;
            set => Data1.Center = value;
        }

        // Euler degrees (x pitch, y yaw, z roll), local to the actor.
        public Vector3 Rotation
        {
            get => Data1.Rotation;
            set => Data1.Rotation = value;
        }

        public bool IsTrigger
        {
            get => (Data1.Flags & ColliderFlags.Trigger) != 0;
            set => Data1.Flags = value ? Data1.Flags | ColliderFlags.Trigger : Data1.Flags & ~ColliderFlags.Trigger;
        }

        // The actor's layer (Actor.Layer).
        public uint Layer
        {
            get => Actor.Layer;
            set => Actor.Layer = Math.Min(value, ActorTree.LayerCount - 1);
        }
    }

    // A collider's shape and place for drawing its outline.
    public struct ColliderWire
    {
        public PhysicsShapeType Shape;
        public Vector3 Size;
        public float Radius;
        public float Height;
        public Vector3 Center;
        public Vector3 Rotation;
        public ResourceGUID Mesh;
        public ResourceGUID MeshItem;
    }

    public static class ColliderGizmos
    {
        private static readonly Color[] _bodies =
        {
            new(0.21f, 0.55f, 0.22f, 1.0f), new(0.15f, 0.45f, 0.9f, 1.0f), new(0.5f, 0.27f, 0.86f, 1.0f), new(0.86f, 0.23f, 0.12f, 1.0f), new(0.1f, 0.63f, 0.55f, 1.0f),
        };

        // The colliders of an actor's archetype where they are now, one colour per body, amber for triggers.
        public static void DrawArchetype(ActorID actor)
        {
            foreach (Physics.ArchetypeCollider collider in Physics.GetArchetypeColliders(actor))
            {
                Gizmos.Color = collider.Trigger ? ColorOf(ColliderFlags.Trigger) : _bodies[collider.Body % _bodies.Length];
                Draw(collider.World, collider.Wire);
            }
        }

        // Draws a collider of something at world in the current gizmo colour, sized and placed like its body's shape.
        public static void Draw(in TransformData world, in ColliderWire wire)
        {
            Vector3 scale = ScaleOf(world);
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            float radius = wire.Radius > 0.0f ? wire.Radius : 0.5f;
            float height = wire.Height > 0.0f ? wire.Height : 2.0f;
            using (Gizmos.Local(Pose(world, wire.Center, wire.Rotation)))
            {
                switch (wire.Shape)
                {
                    case PhysicsShapeType.Sphere:
                        Gizmos.DrawWireSphere(zero, radius * MathF.Max(scale.x, MathF.Max(scale.y, scale.z)));
                        break;
                    case PhysicsShapeType.Capsule:
                        Gizmos.DrawWireCapsule(zero, radius * MathF.Max(scale.x, scale.z), height * scale.y);
                        break;
                    case PhysicsShapeType.Cylinder:
                        Gizmos.DrawWireCylinder(zero, radius * MathF.Max(scale.x, scale.z), height * scale.y);
                        break;
                    case PhysicsShapeType.ConvexHull:
                    case PhysicsShapeType.Mesh:
                        if (!CollisionGizmo.Draw(wire.Mesh, wire.MeshItem, wire.Shape == PhysicsShapeType.Mesh, scale))
                            Gizmos.DrawCross(zero, 0.25f);
                        break;
                    default:
                        Gizmos.DrawWireCube(zero, new Vector3(Positive(wire.Size.x) * scale.x, Positive(wire.Size.y) * scale.y, Positive(wire.Size.z) * scale.z));
                        break;
                }
            }
        }

        // The lines Draw makes, in world space.
        public static void Capture(List<DebugLine> lines, TransformData world, ColliderWire wire) => Gizmos.Capture(lines, () => Draw(world, wire));

        private static float Positive(float value) => value > 0.0f ? value : 1.0f;

        public static Vector3 ScaleOf(in TransformData world) => new(MathF.Abs(world.ScaleX), MathF.Abs(world.ScaleY), MathF.Abs(world.ScaleZ));

        public static Color ColorOf(ColliderFlags flags) =>
            (flags & ColliderFlags.Trigger) != 0 ? new Color(0.95f, 0.72f, 0.25f, 1.0f) : new Color(0.49f, 0.77f, 0.5f, 1.0f);

        // The unscaled pose of a collider: the actor's world pose moved by center (scaled) and turned by rotation (degrees).
        public static TransformData Pose(in TransformData world, Vector3 center, Vector3 rotation)
        {
            Quaternion worldRotation = new(world.RotationX, world.RotationY, world.RotationZ, world.RotationW);
            Vector3 offset = worldRotation * new Vector3(center.x * world.ScaleX, center.y * world.ScaleY, center.z * world.ScaleZ);
            Quaternion turned = worldRotation * Quaternion.Euler(rotation);
            TransformData pose = world;
            pose.PositionX += offset.x;
            pose.PositionY += offset.y;
            pose.PositionZ += offset.z;
            pose.RotationX = turned.x;
            pose.RotationY = turned.y;
            pose.RotationZ = turned.z;
            pose.RotationW = turned.w;
            pose.ScaleX = pose.ScaleY = pose.ScaleZ = 1.0f;
            return pose;
        }
    }

    public partial struct PhysicsZoneData
    {
        public static PhysicsZoneData Default => new()
        {
            Shape = PhysicsZoneShape.Box,
            Flags = PhysicsZoneFlags.OverrideGravity,
            Weight = 1.0f,
            BlendDistance = 1.0f,
            Size = new Vector3(10.0f, 10.0f, 10.0f),
            Gravity = new Vector3(0.0f, -4.905f, 0.0f),
        };
    }

    // A region that changes gravity, drag and wind for the dynamic bodies inside it (blended like render volumes, by
    // Priority, Weight and BlendDistance). PointGravity pulls toward the centre with the strength of Gravity's length.
    [ComponentIcon("Physics", Color = "#7CC47F")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class PhysicsZone : ComponentDataSet<PhysicsZoneData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref PhysicsZoneData data = ref Data1;
            if (data.Weight == 0.0f && data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f)
                data = PhysicsZoneData.Default;
        }

        public Vector3 Gravity
        {
            get => Data1.Gravity;
            set => Data1.Gravity = value;
        }

        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = new Vector3(MathF.Abs(value.x), MathF.Abs(value.y), MathF.Abs(value.z));
        }

        // An acceleration in m/s², whatever the body's mass.
        public Vector3 Wind
        {
            get => Data1.Wind;
            set => Data1.Wind = value;
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform)
                return;
            PhysicsZoneData data = Data1;
            if (data.Shape == PhysicsZoneShape.Global && !context.IsSelected)
                return;
            TransformData world = context.World;
            TransformData unscaled = world;
            unscaled.ScaleX = unscaled.ScaleY = unscaled.ScaleZ = 1.0f;
            Color color = new(0.49f, 0.77f, 0.5f, context.IsSelected ? 1.0f : 0.35f);
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            float blend = MathF.Max(data.BlendDistance, 0.0f);
            using (Gizmos.Local(unscaled))
            {
                Gizmos.Color = color;
                if (data.Shape == PhysicsZoneShape.Box)
                {
                    Vector3 size = new(MathF.Abs(data.Size.x * world.ScaleX), MathF.Abs(data.Size.y * world.ScaleY), MathF.Abs(data.Size.z * world.ScaleZ));
                    Gizmos.DrawWireCube(zero, size);
                    if (context.IsSelected && blend > 0.0f)
                    {
                        Gizmos.Color = new Color(color.r, color.g, color.b, 0.3f);
                        Gizmos.DrawWireCube(zero, new Vector3(size.x + blend * 2.0f, size.y + blend * 2.0f, size.z + blend * 2.0f));
                    }
                }
                else if (data.Shape == PhysicsZoneShape.Sphere)
                {
                    float radius = MathF.Abs(data.Size.x) * 0.5f * MathF.Max(MathF.Abs(world.ScaleX), MathF.Max(MathF.Abs(world.ScaleY), MathF.Abs(world.ScaleZ)));
                    Gizmos.DrawWireSphere(zero, radius);
                    if (context.IsSelected && blend > 0.0f)
                    {
                        Gizmos.Color = new Color(color.r, color.g, color.b, 0.3f);
                        Gizmos.DrawWireSphere(zero, radius + blend);
                    }
                }
                if (context.IsSelected && (data.Flags & PhysicsZoneFlags.PointGravity) == 0 && (data.Flags & PhysicsZoneFlags.OverrideGravity) != 0)
                {
                    Gizmos.Color = color;
                    Gizmos.Space = new TransformData { PositionX = world.PositionX, PositionY = world.PositionY, PositionZ = world.PositionZ, RotationW = 1.0f, ScaleX = 1.0f, ScaleY = 1.0f, ScaleZ = 1.0f };
                    Gizmos.DrawRay(zero, data.Gravity * 0.2f);
                }
            }
        }
    }

    // Collision cooked from a model (.xdc): a convex hull and, in mesh mode, a triangle mesh, in model space. The
    // pointers belong to the physics system and stay valid until its next fixed step.
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct CollisionInfo
    {
        public float* HullPoints;
        public uint* HullTriangles;
        public float* MeshVertices;
        public uint* MeshIndices;
        public uint HullPointCount;
        public uint HullTriangleCount;
        public uint MeshVertexCount;
        public uint MeshTriangleCount;
        public uint Mode;
        public uint Reserved;
        private float _minX, _minY, _minZ;
        private float _maxX, _maxY, _maxZ;

        public readonly Vector3 BoundsMin => new(_minX, _minY, _minZ);
        public readonly Vector3 BoundsMax => new(_maxX, _maxY, _maxZ);

        public bool HasMesh => MeshTriangleCount > 0;
    }

    // Draws cooked collision edges in the current gizmo space (each hull edge once; meshes up to MaxMeshTriangles).
    internal static unsafe class CollisionGizmo
    {
        const uint MaxMeshTriangles = 4096;

        public static bool Draw(ResourceGUID model, ResourceGUID item, bool preferMesh, Vector3 scale)
        {
            if (!Physics.TryGetCollision(model, item, out CollisionInfo info))
                return false;
            bool mesh = preferMesh && info.HasMesh && info.MeshTriangleCount <= MaxMeshTriangles;
            float* points = mesh ? info.MeshVertices : info.HullPoints;
            uint* triangles = mesh ? info.MeshIndices : info.HullTriangles;
            uint count = mesh ? info.MeshTriangleCount : info.HullTriangleCount;
            if (points == null || triangles == null || count == 0)
            {
                Vector3 min = info.BoundsMin, max = info.BoundsMax;
                Gizmos.DrawWireCube(new Vector3((min.x + max.x) * 0.5f * scale.x, (min.y + max.y) * 0.5f * scale.y, (min.z + max.z) * 0.5f * scale.z),
                    new Vector3((max.x - min.x) * scale.x, (max.y - min.y) * scale.y, (max.z - min.z) * scale.z));
                return true;
            }
            for (uint t = 0; t < count; t++)
                for (int e = 0; e < 3; e++)
                {
                    uint a = triangles[t * 3 + e], b = triangles[t * 3 + (e + 1) % 3];
                    if (!mesh && a > b)
                        continue;
                    Gizmos.DrawLine(new Vector3(points[a * 3] * scale.x, points[a * 3 + 1] * scale.y, points[a * 3 + 2] * scale.z),
                        new Vector3(points[b * 3] * scale.x, points[b * 3 + 1] * scale.y, points[b * 3 + 2] * scale.z));
                }
            return true;
        }
    }

    // The engine's physics world (EngineConfig.PhysicsModule). Without a backend IsAvailable is false, queries miss and
    // body calls return false.
    public static unsafe partial class Physics
    {
        public const uint AllLayers = ~0u;

        public static bool IsAvailable => Engine != 0 && Native.IsAvailable(Engine, ScriptRuntime.ModuleID) != 0;

        public static string BackendName => Engine != 0 ? Marshal.PtrToStringUTF8(Native.BackendName(Engine, ScriptRuntime.ModuleID)) ?? string.Empty : string.Empty;

        // The fixed step of OnFixedUpdate and the simulation (1 / EngineConfig.FixedUpdateHz).
        public static float FixedDeltaTime => Engine != 0 ? Native.FixedDeltaTime(Engine) : 1.0f / 60.0f;

        public static Vector3 Gravity
        {
            get
            {
                float* xyz = stackalloc float[3];
                if (Engine != 0)
                    Native.GetGravity(Engine, ScriptRuntime.ModuleID, xyz);
                return new Vector3(xyz[0], xyz[1], xyz[2]);
            }
            set
            {
                float* xyz = stackalloc float[3] { value.x, value.y, value.z };
                if (Engine != 0)
                    Native.SetGravity(Engine, ScriptRuntime.ModuleID, xyz);
            }
        }

        // The fixed step rate and the most fixed steps a frame may run (values <= 0 keep the current one).
        public static void SetFixedUpdate(int hz, int maxSteps)
        {
            if (Engine != 0)
                Native.SetFixedUpdate(Engine, hz, maxSteps);
        }

        public static int MaxFixedSteps => Engine != 0 ? Native.MaxFixedSteps(Engine) : 4;

        // Gravity, solver steps, sleeping, the default material and the layer matrix.
        public static void ApplySettings(in PhysicsSettings settings)
        {
            if (Engine == 0)
                return;
            fixed (PhysicsSettings* p = &settings)
                Native.ApplySettings(Engine, ScriptRuntime.ModuleID, p);
        }

        public static PhysicsSettings GetSettings()
        {
            PhysicsSettings settings = default;
            if (Engine != 0)
                Native.GetSettings(Engine, ScriptRuntime.ModuleID, &settings);
            return settings;
        }

        // The collision cooked from a model (Collision import setting); item zero = the whole model. False while it
        // isn't loaded (or the model has no collision).
        public static bool TryGetCollision(ResourceGUID model, ResourceGUID item, out CollisionInfo info)
        {
            info = default;
            if (Engine == 0 || model.IsZero)
                return false;
            fixed (CollisionInfo* p = &info)
                return Native.GetCollision(Engine, ScriptRuntime.ModuleID, &model, &item, p) != 0;
        }

        // The gravity a body on layer feels at position: the world's, blended with the physics zones.
        public static Vector3 GetGravityAt(Vector3 position, uint layer = 0)
        {
            Vector3 gravity = Gravity;
            if (Engine != 0)
                Native.GetGravityAt(Engine, ScriptRuntime.ModuleID, &position, layer, &gravity);
            return gravity;
        }

        public static void SetLayerCollision(uint a, uint b, bool collide)
        {
            if (Engine != 0)
                Native.SetLayerCollision(Engine, ScriptRuntime.ModuleID, a, b, collide ? 1 : 0);
        }

        public static bool GetLayerCollision(uint a, uint b) => Engine != 0 && Native.GetLayerCollision(Engine, ScriptRuntime.ModuleID, a, b) != 0;

        // The first non-trigger body along the ray within maxDistance.
        public static bool Raycast(Vector3 origin, Vector3 direction, out PhysicsHit hit, float maxDistance = 1000.0f, uint layerMask = AllLayers)
        {
            hit = default;
            if (Engine == 0)
                return false;
            float* o = stackalloc float[3] { origin.x, origin.y, origin.z };
            float* d = stackalloc float[3] { direction.x, direction.y, direction.z };
            HitAbi abi;
            if (Native.RayCast(Engine, ScriptRuntime.ModuleID, o, d, maxDistance, layerMask, &abi) == 0)
                return false;
            hit = FromAbi(abi);
            return true;
        }

        // Clears results and adds every non-trigger collider the ray enters within maxDistance, nearest first and once
        // per collider; returns how many.
        public static int RaycastAll(Vector3 origin, Vector3 direction, List<PhysicsHit> results, float maxDistance = 1000.0f, uint layerMask = AllLayers)
        {
            results.Clear();
            if (Engine == 0)
                return 0;
            const int Inline = 16;
            float* o = stackalloc float[3] { origin.x, origin.y, origin.z };
            float* d = stackalloc float[3] { direction.x, direction.y, direction.z };
            HitAbi* few = stackalloc HitAbi[Inline];
            int total = Native.RayCastAll(Engine, ScriptRuntime.ModuleID, o, d, maxDistance, layerMask, few, Inline);
            if (total <= Inline)
            {
                for (int i = 0; i < total; i++)
                    results.Add(FromAbi(few[i]));
                return total;
            }
            HitAbi[] many = new HitAbi[total];
            fixed (HitAbi* p = many)
                total = Math.Min(total, Native.RayCastAll(Engine, ScriptRuntime.ModuleID, o, d, maxDistance, layerMask, p, many.Length));
            for (int i = 0; i < total; i++)
                results.Add(FromAbi(many[i]));
            return total;
        }

        public static int RaycastAll(Ray ray, List<PhysicsHit> results, float maxDistance = 1000.0f, uint layerMask = AllLayers) =>
            RaycastAll(ray.origin, ray.direction, results, maxDistance, layerMask);

        private static PhysicsHit FromAbi(in HitAbi abi) => new()
        {
            Actor = new ActorID(abi.Actor),
            Point = new Vector3(abi.PointX, abi.PointY, abi.PointZ),
            Normal = new Vector3(abi.NormalX, abi.NormalY, abi.NormalZ),
            Distance = abi.Distance,
            Collider = (PhysicsColliderKind)abi.Collider,
        };

        public static bool Raycast(Ray ray, out PhysicsHit hit, float maxDistance = 1000.0f, uint layerMask = AllLayers) =>
            Raycast(ray.origin, ray.direction, out hit, maxDistance, layerMask);

        // Clears results and adds the actors whose bodies overlap the sphere; returns how many.
        public static int OverlapSphere(Vector3 center, float radius, List<ActorID> results, uint layerMask = AllLayers)
        {
            results.Clear();
            if (Engine == 0)
                return 0;
            float* c = stackalloc float[3] { center.x, center.y, center.z };
            int total = Native.OverlapSphere(Engine, ScriptRuntime.ModuleID, c, radius, layerMask, null, 0);
            if (total <= 0)
                return 0;
            ulong[] ids = new ulong[total];
            fixed (ulong* p = ids)
                total = Math.Min(total, Native.OverlapSphere(Engine, ScriptRuntime.ModuleID, c, radius, layerMask, p, ids.Length));
            for (int i = 0; i < total; i++)
                results.Add(new ActorID(ids[i]));
            return total;
        }

        public static bool AddForce(ActorID actor, Vector3 force, PhysicsForceMode mode = PhysicsForceMode.Force)
        {
            float* v = stackalloc float[3] { force.x, force.y, force.z };
            return Engine != 0 && Native.AddForce(Engine, ScriptRuntime.ModuleID, actor.Value, v, (uint)mode) != 0;
        }

        public static bool AddTorque(ActorID actor, Vector3 torque, PhysicsForceMode mode = PhysicsForceMode.Force)
        {
            float* v = stackalloc float[3] { torque.x, torque.y, torque.z };
            return Engine != 0 && Native.AddTorque(Engine, ScriptRuntime.ModuleID, actor.Value, v, (uint)mode) != 0;
        }

        public static bool SetLinearVelocity(ActorID actor, Vector3 velocity)
        {
            float* v = stackalloc float[3] { velocity.x, velocity.y, velocity.z };
            return Engine != 0 && Native.SetLinearVelocity(Engine, ScriptRuntime.ModuleID, actor.Value, v) != 0;
        }

        public static Vector3 GetLinearVelocity(ActorID actor)
        {
            float* v = stackalloc float[3];
            return Engine != 0 && Native.GetLinearVelocity(Engine, ScriptRuntime.ModuleID, actor.Value, v) != 0 ? new Vector3(v[0], v[1], v[2]) : default;
        }

        public static bool SetAngularVelocity(ActorID actor, Vector3 velocity)
        {
            float* v = stackalloc float[3] { velocity.x, velocity.y, velocity.z };
            return Engine != 0 && Native.SetAngularVelocity(Engine, ScriptRuntime.ModuleID, actor.Value, v) != 0;
        }

        public static Vector3 GetAngularVelocity(ActorID actor)
        {
            float* v = stackalloc float[3];
            return Engine != 0 && Native.GetAngularVelocity(Engine, ScriptRuntime.ModuleID, actor.Value, v) != 0 ? new Vector3(v[0], v[1], v[2]) : default;
        }

        public static bool Teleport(ActorID actor) => Engine != 0 && Native.Teleport(Engine, ScriptRuntime.ModuleID, actor.Value) != 0;

        // The Object of the hit actor's archetype the collider belongs to; empty for one of the actor's own colliders. Ask
        // before the next fixed step.
        public static string GetHitElement(in PhysicsHit hit) => Engine != 0 && hit.Collider >= PhysicsColliderKind.Element
            ? Marshal.PtrToStringUTF8(Native.GetHitElement(Engine, ScriptRuntime.ModuleID, hit.Actor.Value, (uint)hit.Collider)) ?? string.Empty
            : string.Empty;

        internal readonly record struct ArchetypeCollider(TransformData World, ColliderWire Wire, int Body, bool Trigger);

        internal static List<ArchetypeCollider> GetArchetypeColliders(ActorID actor)
        {
            List<ArchetypeCollider> result = new();
            int total = Engine != 0 ? Native.GetArchetypeColliders(Engine, ScriptRuntime.ModuleID, actor.Value, null, 0) : 0;
            if (total <= 0)
                return result;
            ArchetypeColliderAbi[] buffer = new ArchetypeColliderAbi[total];
            fixed (ArchetypeColliderAbi* p = buffer)
                total = Math.Min(total, Native.GetArchetypeColliders(Engine, ScriptRuntime.ModuleID, actor.Value, p, buffer.Length));
            for (int i = 0; i < total; i++)
            {
                ref ArchetypeColliderAbi c = ref buffer[i];
                TransformData world;
                fixed (float* matrix = c.World)
                    world = ArchetypeDriver.Decompose(new ReadOnlySpan<float>(matrix, 16));
                PhysicsShapeType shape = (PhysicsShapeType)c.Shape;
                result.Add(new ArchetypeCollider(world, new ColliderWire
                {
                    Shape = shape == PhysicsShapeType.Mesh && c.Dynamic != 0 ? PhysicsShapeType.ConvexHull : shape,
                    Size = new Vector3(c.Size[0], c.Size[1], c.Size[2]), Radius = c.Radius, Height = c.Height,
                    Center = new Vector3(c.Center[0], c.Center[1], c.Center[2]), Rotation = new Vector3(c.Rotation[0], c.Rotation[1], c.Rotation[2]),
                    Mesh = c.Mesh, MeshItem = c.MeshItem,
                }, c.Body, c.Trigger != 0));
            }
            return result;
        }

        // Drives the Hinge or Slider Jointer of an Object of the actor's archetype: degrees (or metres) a second for
        // Velocity, an angle (or a distance) for Position. False when it has no such joint.
        public static bool SetJointMotor(ActorID actor, string element, PhysicsMotorMode mode, float target) =>
            Engine != 0 && Native.SetJointMotor(Engine, ScriptRuntime.ModuleID, actor.Value, element, (uint)mode, target) != 0;

        // Destroys every body; they're made again from the components before the next step, at rest.
        public static void ResetWorld()
        {
            if (Engine != 0)
                Native.ResetWorld(Engine, ScriptRuntime.ModuleID);
        }

        // Clears results and adds last frame's contact and trigger events; returns how many.
        public static int ReadContacts(List<PhysicsContact> results)
        {
            results.Clear();
            if (Engine == 0)
                return 0;
            int total = Native.ReadContacts(Engine, ScriptRuntime.ModuleID, null, 0);
            if (total <= 0)
                return 0;
            ContactAbi[] buffer = new ContactAbi[total];
            fixed (ContactAbi* p = buffer)
                total = Math.Min(total, Native.ReadContacts(Engine, ScriptRuntime.ModuleID, p, buffer.Length));
            for (int i = 0; i < total; i++)
            {
                ref ContactAbi c = ref buffer[i];
                results.Add(new PhysicsContact
                {
                    A = new ActorID(c.A),
                    B = new ActorID(c.B),
                    Event = (PhysicsContactEvent)c.Event,
                    Point = new Vector3(c.PointX, c.PointY, c.PointZ),
                    Normal = new Vector3(c.NormalX, c.NormalY, c.NormalZ),
                    Element = (PhysicsContactEvent)c.Event == PhysicsContactEvent.JointBreak
                        ? Marshal.PtrToStringUTF8(Native.GetElementName(Engine, ScriptRuntime.ModuleID, c.A, c.Element)) ?? string.Empty
                        : string.Empty,
                });
            }
            return total;
        }

        // Bodies, awake bodies, fixed steps run last frame and their time in milliseconds.
        public static (int Bodies, int Active, int Steps, float StepMs) Stats
        {
            get
            {
                int bodies = 0, active = 0, steps = 0;
                float ms = 0.0f;
                if (Engine != 0)
                    Native.Stats(Engine, ScriptRuntime.ModuleID, &bodies, &active, &steps, &ms);
                return (bodies, active, steps, ms);
            }
        }

        private static readonly List<PhysicsContact> _dispatch = new();
        private static readonly List<object> _receivers = new();

        // Hands last frame's events to the IPhysicsContacts components of this module's actors.
        internal static void DispatchContacts()
        {
            if (Engine == 0 || Native.ReadContacts(Engine, ScriptRuntime.ModuleID, null, 0) <= 0)
                return;
            ReadContacts(_dispatch);
            foreach (PhysicsContact contact in _dispatch)
            {
                Deliver(contact, contact.A, contact.B);
                if (contact.Event == PhysicsContactEvent.JointBreak)
                    continue;
                PhysicsContact flipped = contact;
                flipped.A = contact.B;
                flipped.B = contact.A;
                flipped.Normal = new Vector3(-contact.Normal.x, -contact.Normal.y, -contact.Normal.z);
                Deliver(flipped, contact.B, contact.A);
            }
        }

        private static void Deliver(in PhysicsContact contact, ActorID self, ActorID other)
        {
            if (!ActorRegistry.TryGet(self, out Actor? actor))
                return;
            _receivers.Clear();
            foreach (object component in actor.Components)
                if (component is IPhysicsContacts)
                    _receivers.Add(component);
            foreach (object component in _receivers)
            {
                var receiver = (IPhysicsContacts)component;
                try
                {
                    switch (contact.Event)
                    {
                        case PhysicsContactEvent.Begin: receiver.OnContactBegin(contact, other); break;
                        case PhysicsContactEvent.End: receiver.OnContactEnd(contact, other); break;
                        case PhysicsContactEvent.TriggerEnter: receiver.OnTriggerEnter(contact, other); break;
                        case PhysicsContactEvent.TriggerExit: receiver.OnTriggerExit(contact, other); break;
                        case PhysicsContactEvent.JointBreak: receiver.OnJointBreak(contact.Element); break;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        private static nint Engine => ScriptRuntime.EnginePtr;

        [StructLayout(LayoutKind.Sequential)]
        private struct HitAbi
        {
            public ulong Actor;
            public float PointX, PointY, PointZ;
            public float NormalX, NormalY, NormalZ;
            public float Distance;
            public uint Collider;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ContactAbi
        {
            public ulong A;
            public ulong B;
            public uint Event;
            public float PointX, PointY, PointZ;
            public float NormalX, NormalY, NormalZ;
            public uint Element;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ArchetypeColliderAbi
        {
            public fixed float World[16];
            public uint Shape;
            public int Body;
            public int Object;
            public uint Trigger;
            public fixed float Size[3];
            public float Radius;
            public float Height;
            public fixed float Center[3];
            public fixed float Rotation[3];
            public uint Dynamic;
            public ResourceGUID Mesh;
            public ResourceGUID MeshItem;
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsIsAvailable")]
            public static partial int IsAvailable(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsBackendName")]
            public static partial nint BackendName(nint engine, uint moduleId);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_GetFixedDeltaTime")]
            public static partial float FixedDeltaTime(nint engine);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_SetFixedUpdate")]
            public static partial void SetFixedUpdate(nint engine, int hz, int maxSteps);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_GetMaxFixedSteps")]
            public static partial int MaxFixedSteps(nint engine);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsApplySettings")]
            public static partial void ApplySettings(nint engine, uint moduleId, PhysicsSettings* settings);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetSettings")]
            public static partial void GetSettings(nint engine, uint moduleId, PhysicsSettings* settings);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetCollision")]
            public static partial int GetCollision(nint engine, uint moduleId, ResourceGUID* model, ResourceGUID* item, CollisionInfo* info);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetGravityAt")]
            public static partial void GetGravityAt(nint engine, uint moduleId, Vector3* position, uint layer, Vector3* gravity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsSetGravity")]
            public static partial void SetGravity(nint engine, uint moduleId, float* xyz);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetGravity")]
            public static partial void GetGravity(nint engine, uint moduleId, float* xyz);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsSetLayerCollision")]
            public static partial void SetLayerCollision(nint engine, uint moduleId, uint a, uint b, int collide);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetLayerCollision")]
            public static partial int GetLayerCollision(nint engine, uint moduleId, uint a, uint b);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsRayCastAll")]
            public static partial int RayCastAll(nint engine, uint moduleId, float* origin, float* direction, float maxDistance, uint layerMask, HitAbi* hits, int capacity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsRayCast")]
            public static partial int RayCast(nint engine, uint moduleId, float* origin, float* direction, float maxDistance, uint layerMask, HitAbi* hit);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsOverlapSphere")]
            public static partial int OverlapSphere(nint engine, uint moduleId, float* center, float radius, uint layerMask, ulong* output, int capacity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsAddForce")]
            public static partial int AddForce(nint engine, uint moduleId, ulong actor, float* force, uint mode);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsAddTorque")]
            public static partial int AddTorque(nint engine, uint moduleId, ulong actor, float* torque, uint mode);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsSetLinearVelocity")]
            public static partial int SetLinearVelocity(nint engine, uint moduleId, ulong actor, float* velocity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetLinearVelocity")]
            public static partial int GetLinearVelocity(nint engine, uint moduleId, ulong actor, float* velocity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsSetAngularVelocity")]
            public static partial int SetAngularVelocity(nint engine, uint moduleId, ulong actor, float* velocity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetAngularVelocity")]
            public static partial int GetAngularVelocity(nint engine, uint moduleId, ulong actor, float* velocity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsTeleport")]
            public static partial int Teleport(nint engine, uint moduleId, ulong actor);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsReadContacts")]
            public static partial int ReadContacts(nint engine, uint moduleId, ContactAbi* output, int capacity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetHitElement")]
            public static partial nint GetHitElement(nint engine, uint moduleId, ulong actor, uint collider);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetArchetypeColliders")]
            public static partial int GetArchetypeColliders(nint engine, uint moduleId, ulong actor, ArchetypeColliderAbi* colliders, int capacity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsGetElementName")]
            public static partial nint GetElementName(nint engine, uint moduleId, ulong actor, uint element);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsSetJointMotor", StringMarshalling = StringMarshalling.Utf8)]
            public static partial int SetJointMotor(nint engine, uint moduleId, ulong actor, string element, uint mode, float target);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsResetWorld")]
            public static partial void ResetWorld(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_PhysicsStats")]
            public static partial void Stats(nint engine, uint moduleId, int* bodies, int* active, int* steps, float* stepMs);
        }
    }
}
