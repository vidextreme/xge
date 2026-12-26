// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace xg.editor
{
    public enum ArchetypeBody
    {
        None = 0,
        Static = 1,
        Kinematic = 2,
        Dynamic = 3,
    }

    // One collider of an Object: a primitive placed at Center and turned by Rotation (Euler degrees, both local to the
    // Object), or a convex hull or triangle mesh cooked from a model (MeshItem empty = the whole model).
    public sealed class ArchetypeColliderAsset
    {
        public PhysicsShapeType Shape { get; set; } = PhysicsShapeType.Box;
        public float[] Size { get; set; } = { 1.0f, 1.0f, 1.0f };
        public float Radius { get; set; } = 0.5f;
        public float Height { get; set; } = 2.0f;
        public float[] Center { get; set; } = { 0.0f, 0.0f, 0.0f };
        public float[] Rotation { get; set; } = { 0.0f, 0.0f, 0.0f };
        public string Mesh { get; set; } = string.Empty;
        public string MeshItem { get; set; } = string.Empty;
        public string Material { get; set; } = string.Empty;
        public bool Trigger { get; set; }

        public bool IsMesh => Shape is PhysicsShapeType.ConvexHull or PhysicsShapeType.Mesh;

        // A mesh collider without a model has no shape.
        public bool HasShape => !IsMesh || AssetMeta.IsValidGuid(Mesh);

        public ArchetypeColliderAsset Clone() => new()
        {
            Shape = Shape, Size = (float[])Size.Clone(), Radius = Radius, Height = Height, Center = (float[])Center.Clone(),
            Rotation = (float[])Rotation.Clone(), Mesh = Mesh, MeshItem = MeshItem, Material = Material, Trigger = Trigger,
        };

        private static readonly (PhysicsShapeType Shape, string Name)[] _names =
        {
            (PhysicsShapeType.Box, "box"), (PhysicsShapeType.Sphere, "sphere"), (PhysicsShapeType.Capsule, "capsule"),
            (PhysicsShapeType.Cylinder, "cylinder"), (PhysicsShapeType.ConvexHull, "hull"), (PhysicsShapeType.Mesh, "mesh"),
        };

        public static ArchetypeColliderAsset Parse(JsonObject json)
        {
            ArchetypeColliderAsset collider = new();
            string shape = ArchetypeJSON.Text(json["shape"]);
            foreach ((PhysicsShapeType type, string name) in _names)
                if (name == shape)
                    collider.Shape = type;
            collider.Size = ArchetypeJSON.Floats(json["size"], collider.Size);
            collider.Radius = ArchetypeJSON.Float(json["radius"], collider.Radius);
            collider.Height = ArchetypeJSON.Float(json["height"], collider.Height);
            collider.Center = ArchetypeJSON.Floats(json["center"], collider.Center);
            collider.Rotation = ArchetypeJSON.Floats(json["rotation"], collider.Rotation);
            collider.Mesh = ArchetypeJSON.Text(json["mesh"]);
            collider.MeshItem = ArchetypeJSON.Text(json["item"]);
            collider.Material = ArchetypeJSON.Text(json["material"]);
            collider.Trigger = ArchetypeJSON.Flag(json["trigger"]);
            return collider;
        }

        public JsonObject ToJSON()
        {
            JsonObject json = new() { ["shape"] = _names.First(n => n.Shape == Shape).Name };
            if (IsMesh)
            {
                json["mesh"] = Mesh;
                if (MeshItem.Length > 0)
                    json["item"] = MeshItem;
            }
            else if (Shape == PhysicsShapeType.Box)
            {
                json["size"] = ArchetypeJSON.Array(Size);
            }
            else
            {
                json["radius"] = ArchetypeJSON.Number(Radius);
                if (Shape != PhysicsShapeType.Sphere)
                    json["height"] = ArchetypeJSON.Number(Height);
            }
            json["center"] = ArchetypeJSON.Array(Center);
            json["rotation"] = ArchetypeJSON.Array(Rotation);
            if (Material.Length > 0)
                json["material"] = Material;
            if (Trigger)
                json["trigger"] = true;
            return json;
        }
    }

    // One axis of a Custom Jointer: metres for the moves, degrees for the turns.
    public sealed class ArchetypeJointAxis
    {
        public PhysicsAxisMode Mode { get; set; } = PhysicsAxisMode.Locked;
        public float Min { get; set; }
        public float Max { get; set; }

        public ArchetypeJointAxis Clone() => new() { Mode = Mode, Min = Min, Max = Max };
    }

    // The settings of a Jointer that isn't Fixed. Anchor and the axes are in the Object's own space; limits are measured
    // from the authored pose, in degrees (metres for a Slider). Only the settings its type uses are saved.
    public sealed class ArchetypeJointAsset
    {
        public float[] Anchor { get; set; } = { 0.0f, 0.0f, 0.0f };
        // 0 = X, 1 = Y, 2 = Z.
        public int Axis { get; set; }
        public bool Limits { get; set; } = true;
        public float Min { get; set; } = -45.0f;
        public float Max { get; set; } = 45.0f;
        public PhysicsMotorMode Motor { get; set; } = PhysicsMotorMode.Off;
        public float Target { get; set; }
        public float MaxForce { get; set; } = 100.0f;
        public float Friction { get; set; }
        public float Swing { get; set; } = 45.0f;
        public bool Spring { get; set; }
        public float Frequency { get; set; } = 2.0f;
        public float Damping { get; set; } = 0.5f;
        // Move X, Y, Z, then Turn X, Y, Z.
        public ArchetypeJointAxis[] Axes { get; private set; } = Enumerable.Range(0, 6).Select(_ => new ArchetypeJointAxis()).ToArray();
        public bool CollideWithParent { get; set; }
        // Newtons; 0 never breaks.
        public float BreakForce { get; set; }

        // The settings a Jointer of this type starts with.
        public static ArchetypeJointAsset For(PhysicsJointType type)
        {
            ArchetypeJointAsset joint = new();
            switch (type)
            {
                case PhysicsJointType.Slider:
                    joint.Min = -0.3f;
                    joint.Max = 0.3f;
                    break;
                case PhysicsJointType.Ball:
                    joint.Min = -30.0f;
                    joint.Max = 30.0f;
                    break;
                case PhysicsJointType.Distance:
                    joint.Min = 0.0f;
                    joint.Max = 0.5f;
                    break;
                case PhysicsJointType.Custom:
                    joint.Axes[3] = new ArchetypeJointAxis { Mode = PhysicsAxisMode.Limited, Min = -30.0f, Max = 30.0f };
                    break;
            }
            return joint;
        }

        public ArchetypeJointAsset Clone() => new()
        {
            Anchor = (float[])Anchor.Clone(), Axis = Axis, Limits = Limits, Min = Min, Max = Max, Motor = Motor, Target = Target, MaxForce = MaxForce,
            Friction = Friction, Swing = Swing, Spring = Spring, Frequency = Frequency, Damping = Damping, Axes = Axes.Select(a => a.Clone()).ToArray(),
            CollideWithParent = CollideWithParent, BreakForce = BreakForce,
        };

        public static ArchetypeJointAsset Parse(JsonObject json, PhysicsJointType type)
        {
            ArchetypeJointAsset joint = For(type);
            joint.Anchor = ArchetypeJSON.Floats(json["anchor"], joint.Anchor);
            joint.Axis = ArchetypeJSON.Text(json["axis"]) switch { "y" => 1, "z" => 2, _ => 0 };
            joint.Limits = json["limits"] is null || ArchetypeJSON.Flag(json["limits"]);
            float[] range = ArchetypeJSON.Floats(json["range"], new[] { joint.Min, joint.Max });
            joint.Min = range[0];
            joint.Max = range[1];
            if (json["motor"] is JsonObject motor)
            {
                joint.Motor = Named(motor["mode"], PhysicsMotorMode.Off);
                joint.Target = ArchetypeJSON.Float(motor["target"], joint.Target);
                joint.MaxForce = ArchetypeJSON.Float(motor["maxForce"], joint.MaxForce);
            }
            joint.Friction = ArchetypeJSON.Float(json["friction"], joint.Friction);
            joint.Swing = ArchetypeJSON.Float(json["swing"], joint.Swing);
            if (json["spring"] is JsonObject spring)
            {
                joint.Spring = true;
                joint.Frequency = ArchetypeJSON.Float(spring["frequency"], joint.Frequency);
                joint.Damping = ArchetypeJSON.Float(spring["damping"], joint.Damping);
            }
            if (json["axes"] is JsonArray axes)
                for (int i = 0; i < Math.Min(axes.Count, 6); i++)
                    if (axes[i] is JsonObject axis)
                        joint.Axes[i] = new ArchetypeJointAxis
                        {
                            Mode = Named(axis["mode"], PhysicsAxisMode.Locked), Min = ArchetypeJSON.Float(axis["min"], 0.0f), Max = ArchetypeJSON.Float(axis["max"], 0.0f),
                        };
            joint.CollideWithParent = ArchetypeJSON.Flag(json["collideWithParent"]);
            joint.BreakForce = ArchetypeJSON.Float(json["breakForce"], joint.BreakForce);
            return joint;
        }

        public void Write(JsonObject json, PhysicsJointType type)
        {
            json["anchor"] = ArchetypeJSON.Array(Anchor);
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball)
                json["axis"] = Axis switch { 1 => "y", 2 => "z", _ => "x" };
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider)
            {
                json["limits"] = Limits;
                if (Motor != PhysicsMotorMode.Off)
                    json["motor"] = new JsonObject
                    {
                        ["mode"] = Motor.ToString().ToLowerInvariant(), ["target"] = ArchetypeJSON.Number(Target), ["maxForce"] = ArchetypeJSON.Number(MaxForce),
                    };
            }
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball or PhysicsJointType.Distance)
                json["range"] = ArchetypeJSON.Array(new[] { Min, Max });
            if (type == PhysicsJointType.Ball)
                json["swing"] = ArchetypeJSON.Number(Swing);
            if (type is PhysicsJointType.Hinge or PhysicsJointType.Slider or PhysicsJointType.Ball && Friction != 0.0f)
                json["friction"] = ArchetypeJSON.Number(Friction);
            if (type == PhysicsJointType.Distance && Spring)
                json["spring"] = new JsonObject { ["frequency"] = ArchetypeJSON.Number(Frequency), ["damping"] = ArchetypeJSON.Number(Damping) };
            if (type == PhysicsJointType.Custom)
            {
                JsonArray axes = new();
                foreach (ArchetypeJointAxis axis in Axes)
                {
                    JsonObject entry = new() { ["mode"] = axis.Mode.ToString().ToLowerInvariant() };
                    if (axis.Mode == PhysicsAxisMode.Limited)
                    {
                        entry["min"] = ArchetypeJSON.Number(axis.Min);
                        entry["max"] = ArchetypeJSON.Number(axis.Max);
                    }
                    axes.Add(entry);
                }
                json["axes"] = axes;
            }
            if (CollideWithParent)
                json["collideWithParent"] = true;
            if (BreakForce > 0.0f)
                json["breakForce"] = ArchetypeJSON.Number(BreakForce);
        }

        private static T Named<T>(JsonNode? node, T fallback) where T : struct, Enum =>
            Enum.TryParse(ArchetypeJSON.Text(node), true, out T value) && Enum.IsDefined(value) ? value : fallback;
    }

    internal static class ArchetypeJSON
    {
        public static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

        public static bool Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool on) && on;

        public static float Float(JsonNode? node, float fallback) => node is JsonValue ? JSONNumber.ReadSingle(node) : fallback;

        public static float[] Floats(JsonNode? node, float[] fallback)
        {
            float[] result = (float[])fallback.Clone();
            if (node is JsonArray array)
                for (int i = 0; i < Math.Min(array.Count, result.Length); i++)
                    result[i] = array[i] is { } number ? JSONNumber.ReadSingle(number) : result[i];
            return result;
        }

        public static JsonNode Number(float value) => JSONNumber.Write(MathF.Round(value, 6));

        public static JsonArray Array(float[] values) => new(values.Select(Number).ToArray());
    }

    // One physics body of an archetype: the Objects with the same Motion and Layer that Fixed Jointers hold together.
    // Nodes index the Objects in build order (parents first).
    public sealed class ArchetypeBodyGroup
    {
        public required ArchetypeBody Motion { get; init; }
        public required int Layer { get; init; }
        // The Object at the top of its Fixed Jointers (-1 = the archetype itself).
        public required int RigidRoot { get; init; }
        public List<int> Nodes { get; } = new();
        // The placed actor follows this body.
        public bool MovesActor { get; internal set; }
    }

    // A joint between two bodies: BodyA is the parent's side (-1 = where the actor is placed), Node the Object whose
    // Jointer it is. Held = a fixed joint that keeps different bodies on Fixed Jointers together.
    public readonly record struct ArchetypeJointLink(PhysicsJointType Type, int BodyA, int BodyB, int Node, bool Held);

    // The bodies and joints an archetype's Objects make, worked out from each Object's Body and Jointer.
    public sealed class ArchetypePhysics
    {
        public List<ArchetypeNodeAsset> Nodes { get; private init; } = new();
        public List<ArchetypeBodyGroup> Bodies { get; } = new();
        public List<ArchetypeJointLink> Joints { get; } = new();
        // Per Object: the body it's part of (-1 = none).
        public int[] BodyOf { get; private set; } = System.Array.Empty<int>();
        // Per Object: the body it moves with, its own or the nearest above it (-1 = the actor).
        public int[] Follows { get; private set; } = System.Array.Empty<int>();

        public static bool HasBody(ArchetypeNodeAsset node) => node.Body != ArchetypeBody.None && node.Colliders.Any(c => c.HasShape);

        // A movable Jointer without a body with a collider acts as Fixed.
        public static PhysicsJointType JointOf(ArchetypeNodeAsset node) =>
            node.Parent.Length > 0 && HasBody(node) ? node.JointType : PhysicsJointType.Fixed;

        // Empty when the tree can't be built.
        public static ArchetypePhysics Of(ArchetypeAsset asset) => Of(asset.Ordered(new List<string>()));

        public static ArchetypePhysics Of(List<ArchetypeNodeAsset> ordered)
        {
            ArchetypePhysics physics = new() { Nodes = ordered };
            Dictionary<string, int> index = new(StringComparer.OrdinalIgnoreCase);
            int[] rigid = new int[ordered.Count];
            int[] parents = new int[ordered.Count];
            physics.BodyOf = new int[ordered.Count];
            physics.Follows = new int[ordered.Count];
            for (int i = 0; i < ordered.Count; i++)
            {
                ArchetypeNodeAsset node = ordered[i];
                index[node.Id] = i;
                parents[i] = node.Parent.Length > 0 ? index[node.Parent] : -1;
                rigid[i] = JointOf(node) != PhysicsJointType.Fixed ? i : parents[i] >= 0 ? rigid[parents[i]] : -1;
                physics.BodyOf[i] = -1;
                if (HasBody(node))
                {
                    int body = physics.Bodies.FindIndex(b => b.RigidRoot == rigid[i] && b.Motion == node.Body && b.Layer == node.Layer);
                    if (body < 0)
                    {
                        body = physics.Bodies.Count;
                        physics.Bodies.Add(new ArchetypeBodyGroup { Motion = node.Body, Layer = node.Layer, RigidRoot = rigid[i] });
                    }
                    physics.Bodies[body].Nodes.Add(i);
                    physics.BodyOf[i] = body;
                }
                physics.Follows[i] = physics.BodyOf[i] >= 0 ? physics.BodyOf[i] : parents[i] >= 0 ? physics.Follows[parents[i]] : -1;
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                PhysicsJointType type = JointOf(ordered[i]);
                if (type == PhysicsJointType.Fixed)
                    continue;
                int above = physics.Follows[parents[i]];
                if (above < 0)
                    above = physics.Bodies.FindIndex(b => b.RigidRoot == rigid[parents[i]]);
                physics.Joints.Add(new ArchetypeJointLink(type, above, physics.BodyOf[i], i, false));
            }
            foreach (IGrouping<int, ArchetypeBodyGroup> held in physics.Bodies.GroupBy(b => b.RigidRoot).ToList())
            {
                ArchetypeBodyGroup anchor = held.FirstOrDefault(b => b.Motion != ArchetypeBody.Dynamic) ?? held.First();
                foreach (ArchetypeBodyGroup body in held)
                    if (body != anchor && body.Motion == ArchetypeBody.Dynamic)
                        physics.Joints.Add(new ArchetypeJointLink(PhysicsJointType.Fixed, physics.Bodies.IndexOf(anchor), physics.Bodies.IndexOf(body), body.Nodes[0], true));
            }

            if (physics.Bodies.All(b => b.Motion == ArchetypeBody.Dynamic))
            {
                int Depth(int node) => node < 0 ? 0 : 1 + Depth(parents[node]);
                ArchetypeBodyGroup? nearest = physics.Bodies.Where(b => b.RigidRoot < 0).MinBy(b => b.Nodes.Min(Depth));
                if (nearest is not null)
                    nearest.MovesActor = true;
            }
            return physics;
        }

        // What's wrong with an Object's physics settings, for the editor (none of it stops a build).
        public static IEnumerable<string> Problems(ArchetypeNodeAsset node)
        {
            if (node.Body != ArchetypeBody.None && node.Colliders.Count == 0)
                yield return "Add a collider: a body needs a shape";
            if (node.Colliders.Any(c => !c.HasShape))
                yield return "A mesh collider has no model";
            if (node.Body == ArchetypeBody.Dynamic && node.Colliders.Any(c => c.Shape == PhysicsShapeType.Mesh))
                yield return "A dynamic body uses the hull instead of the triangles";
            if (node.Parent.Length == 0 || node.JointType == PhysicsJointType.Fixed)
                yield break;
            if (!HasBody(node))
                yield return $"{node.Name} needs a body with a collider, or this Jointer acts as Fixed";
            else if (node.Body != ArchetypeBody.Dynamic)
                yield return $"Only a Dynamic body swings freely; {node.Name} is {node.Body}";
            if (node.Joint.Min > node.Joint.Max && node.JointType != PhysicsJointType.Custom && (node.Joint.Limits || node.JointType is PhysicsJointType.Ball or PhysicsJointType.Distance))
                yield return "Min is above Max";
        }
    }

    // The physics chunk of a .xdo (OBPH, only when the archetype has a body). 32-bit values: layout version, body count,
    // collider count, joint count; then
    //   per body (16 bytes): motion (PhysicsMotionType), layer, the Object whose pose is the body's origin, flags
    //     (1 = the placed actor follows it)
    //   per collider (112 bytes, by body, in Object order): body, Object, shape (PhysicsShapeType), flags (1 = trigger), size xyz, radius,
    //     height, center xyz, rotation xyz (Euler degrees), the Object's mass (0 = from the density), model, item and
    //     physics material GUIDs
    //   per joint (152 bytes): type, body A (-1 = where the actor is placed), body B, Object, flags (1 = limits,
    //     2 = collide with parent, 4 = spring), axis, motor mode, anchor xyz, min, max, motor target, motor maximum
    //     force, friction, break force, spring frequency, spring damping, swing, then six axis modes, six minimums and
    //     six maximums, reserved
    //   per Object: the body it moves with (-1 = the actor)
    public static class ArchetypePhysicsData
    {
        public const int LayoutVersion = 1;
        public const int HeaderSize = 16;
        public const int BodyRecordSize = 16;
        public const int ColliderRecordSize = 112;
        public const int JointRecordSize = 152;

        public static readonly uint Chunk = ChunkTag.Make("OBPH");

        public readonly record struct PackedBody(PhysicsMotionType Motion, int Layer, int Node, bool MovesActor);
        public readonly record struct PackedCollider(int Body, int Node, PhysicsShapeType Shape, bool Trigger, float Mass, string Mesh, string MeshItem, string Material);
        public readonly record struct PackedJoint(PhysicsJointType Type, int BodyA, int BodyB, int Node, uint Flags);

        // Null when no Object has a body.
        public static byte[]? Pack(ArchetypePhysics physics)
        {
            if (physics.Bodies.Count == 0)
                return null;
            MemoryStream stream = new();
            using BinaryWriter writer = new(stream);
            List<(int Body, int Node, ArchetypeColliderAsset Collider)> colliders = new();
            for (int b = 0; b < physics.Bodies.Count; b++)
                foreach (int node in physics.Bodies[b].Nodes)
                    foreach (ArchetypeColliderAsset collider in physics.Nodes[node].Colliders.Where(c => c.HasShape))
                        colliders.Add((b, node, collider));

            writer.Write(LayoutVersion);
            writer.Write(physics.Bodies.Count);
            writer.Write(colliders.Count);
            writer.Write(physics.Joints.Count);
            foreach (ArchetypeBodyGroup body in physics.Bodies)
            {
                writer.Write((uint)MotionOf(body.Motion));
                writer.Write(body.Layer);
                writer.Write(body.Nodes[0]);
                writer.Write(body.MovesActor ? 1u : 0u);
            }
            byte[] guid = new byte[16];
            void WriteGuid(string text)
            {
                System.Array.Clear(guid);
                MaterialAssets.WriteGuid(text, guid);
                writer.Write(guid);
            }
            void WriteFloats(float[] values)
            {
                foreach (float value in values)
                    writer.Write(value);
            }
            foreach ((int body, int node, ArchetypeColliderAsset collider) in colliders)
            {
                bool hull = collider.Shape == PhysicsShapeType.Mesh && physics.Bodies[body].Motion == ArchetypeBody.Dynamic;
                writer.Write(body);
                writer.Write(node);
                writer.Write((uint)(hull ? PhysicsShapeType.ConvexHull : collider.Shape));
                writer.Write(collider.Trigger ? 1u : 0u);
                WriteFloats(collider.Size);
                writer.Write(collider.Radius);
                writer.Write(collider.Height);
                WriteFloats(collider.Center);
                WriteFloats(collider.Rotation);
                writer.Write(physics.Bodies[body].Motion == ArchetypeBody.Dynamic ? MathF.Max(physics.Nodes[node].Mass, 0.0f) : 0.0f);
                WriteGuid(collider.IsMesh ? collider.Mesh : string.Empty);
                WriteGuid(collider.IsMesh ? collider.MeshItem : string.Empty);
                WriteGuid(collider.Material);
            }
            foreach (ArchetypeJointLink link in physics.Joints)
            {
                ArchetypeJointAsset joint = link.Held ? new ArchetypeJointAsset() : physics.Nodes[link.Node].Joint;
                writer.Write((uint)link.Type);
                writer.Write(link.BodyA);
                writer.Write(link.BodyB);
                writer.Write(link.Node);
                writer.Write((joint.Limits ? 1u : 0u) | (joint.CollideWithParent ? 2u : 0u) | (joint.Spring ? 4u : 0u));
                writer.Write(joint.Axis);
                writer.Write((uint)joint.Motor);
                WriteFloats(joint.Anchor);
                writer.Write(MathF.Min(joint.Min, joint.Max));
                writer.Write(MathF.Max(joint.Min, joint.Max));
                WriteFloats(new[] { joint.Target, joint.MaxForce, joint.Friction, joint.BreakForce, joint.Frequency, joint.Damping, joint.Swing });
                foreach (ArchetypeJointAxis axis in joint.Axes)
                    writer.Write((uint)axis.Mode);
                WriteFloats(joint.Axes.Select(a => MathF.Min(a.Min, a.Max)).ToArray());
                WriteFloats(joint.Axes.Select(a => MathF.Max(a.Min, a.Max)).ToArray());
                writer.Write(0u);
            }
            foreach (int body in physics.Follows)
                writer.Write(body);
            writer.Flush();
            return stream.ToArray();
        }

        public static PhysicsMotionType MotionOf(ArchetypeBody body) => body switch
        {
            ArchetypeBody.Dynamic => PhysicsMotionType.Dynamic,
            ArchetypeBody.Kinematic => PhysicsMotionType.Kinematic,
            _ => PhysicsMotionType.Static,
        };

        // Reads a packed chunk back (tests and tools).
        public static (List<PackedBody> Bodies, List<PackedCollider> Colliders, List<PackedJoint> Joints, List<int> Follows) Unpack(byte[] data)
        {
            int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
            List<PackedBody> bodies = new();
            List<PackedCollider> colliders = new();
            List<PackedJoint> joints = new();
            List<int> follows = new();
            int cursor = HeaderSize;
            for (int i = 0; i < Int(4); i++, cursor += BodyRecordSize)
                bodies.Add(new PackedBody((PhysicsMotionType)Int(cursor), Int(cursor + 4), Int(cursor + 8), (Int(cursor + 12) & 1) != 0));
            for (int i = 0; i < Int(8); i++, cursor += ColliderRecordSize)
                colliders.Add(new PackedCollider(Int(cursor), Int(cursor + 4), (PhysicsShapeType)Int(cursor + 8), (Int(cursor + 12) & 1) != 0,
                    BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(cursor + 60)), MaterialAssets.ReadGuid(data.AsSpan(cursor + 64, 16)),
                    MaterialAssets.ReadGuid(data.AsSpan(cursor + 80, 16)), MaterialAssets.ReadGuid(data.AsSpan(cursor + 96, 16))));
            for (int i = 0; i < Int(12); i++, cursor += JointRecordSize)
                joints.Add(new PackedJoint((PhysicsJointType)Int(cursor), Int(cursor + 4), Int(cursor + 8), Int(cursor + 12), (uint)Int(cursor + 16)));
            for (; cursor < data.Length; cursor += 4)
                follows.Add(Int(cursor));
            return (bodies, colliders, joints, follows);
        }
    }
}
