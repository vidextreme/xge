// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using xg.editor;
using xg.math;
using xg.mcp;
using xg;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // The body, colliders and Jointer settings of an archetype object as asset_edit takes them: the names and units of the
    // .xco, with assets given by path or GUID.
    internal static class ArchetypePhysicsEdits
    {
        public static readonly string[] Keys = ["body", "mass", "layer", "colliders", "joint"];

        public const string Help =
            "body?: none|static|kinematic|dynamic, mass?: kg (0 = from the colliders), layer?: 0 to 31, colliders?: [{shape: box|sphere|capsule|cylinder|hull|mesh, size | radius, height | mesh: model, item?: collision item GUID, center?, rotation?, material?: physics material, trigger?}] replaces them all, " +
            "joint?: {type: fixed|hinge|slider|ball|distance|custom, anchor?, axis?: x|y|z, limits?: bool, range?: [min, max] in degrees (metres for slider and distance), motor?: {mode: off|velocity|position, target, maxForce}, friction?, swing?, spring?: {frequency, damping}, axes?: six of {mode: locked|limited|free, min, max} (move x y z, turn x y z), collideWithParent?, breakForce?} with anchor and axis in the object's own space. " +
            "Objects with the same body and layer on fixed joints become one compound; any other joint starts a new body";

        private static readonly string[] _shapes = ["box", "sphere", "capsule", "cylinder", "hull", "mesh"];
        private static readonly string[] _joints = ["fixed", "hinge", "slider", "ball", "distance", "custom"];
        private static readonly string[] _colliderKeys = ["shape", "size", "radius", "height", "mesh", "item", "center", "rotation", "material", "trigger"];
        private static readonly string[] _jointKeys = ["type", "anchor", "axis", "limits", "range", "motor", "friction", "swing", "spring", "axes", "collideWithParent", "breakForce"];

        public static List<string> Set(ArchetypeNodeAsset node, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            List<string> changes = new();
            if (operation["colliders"] is JsonNode list)
            {
                JsonArray colliders = list as JsonArray ?? throw SceneEditCommands.Wrong("colliders", "a list");
                node.Colliders.Clear();
                foreach (JsonNode? item in colliders)
                    node.Colliders.Add(Collider(item, reference));
                if (node.Colliders.Count > 0 && node.Body == ArchetypeBody.None)
                    node.Body = ArchetypeBody.Static;
                changes.Add($"{colliders.Count} collider(s) {string.Join(", ", node.Colliders.Select(c => c.Shape))}");
            }
            if (operation["body"] is JsonNode body)
            {
                node.Body = Enum.Parse<ArchetypeBody>(OneOf(body, "body", "none", "static", "kinematic", "dynamic"), true);
                changes.Add("body = " + node.Body.ToString().ToLowerInvariant());
            }
            if (operation["mass"] is JsonNode mass)
            {
                node.Mass = Number(mass, "mass", 0.0f, float.MaxValue);
                changes.Add($"mass = {node.Mass:0.###}");
            }
            if (operation["layer"] is JsonNode layer)
            {
                node.Layer = (int)Number(layer, "layer", 0.0f, 31.0f);
                changes.Add($"layer = {node.Layer}");
            }
            if (operation["joint"] is JsonNode joint)
                changes.Add("joint = " + Joint(node, joint as JsonObject ?? throw SceneEditCommands.Wrong("joint", "an object")));
            return changes;
        }

        public static void Describe(JsonObject row, ArchetypeNodeAsset node, Func<string, JsonNode?> name)
        {
            if (node.Body != ArchetypeBody.None || node.Colliders.Count > 0)
            {
                row["body"] = node.Body.ToString().ToLowerInvariant();
                row["mass"] = node.Mass;
                row["layer"] = node.Layer;
                JsonArray colliders = new();
                foreach (ArchetypeColliderAsset collider in node.Colliders)
                {
                    JsonObject json = collider.ToJSON();
                    foreach (string key in new[] { "mesh", "material" })
                        if (json[key] is JsonNode asset)
                            json[key] = name(asset.GetValue<string>());
                    colliders.Add((JsonNode)json);
                }
                row["colliders"] = colliders;
            }
            if (node.JointType != PhysicsJointType.Fixed)
                row["joint"] = JointJSON(node);
        }

        private static JsonObject JointJSON(ArchetypeNodeAsset node)
        {
            JsonObject json = new() { ["type"] = node.Jointer };
            node.Joint.Write(json, node.JointType);
            return json;
        }

        private static string Joint(ArchetypeNodeAsset node, JsonObject given)
        {
            Known(given, "joint", _jointKeys);
            string type = given["type"] is JsonNode named ? OneOf(named, "joint.type", _joints) : node.Jointer;
            JsonObject merged = type == node.Jointer && type != "fixed" ? JointJSON(node) : new JsonObject();
            foreach ((string key, JsonNode? value) in given)
            {
                switch (key)
                {
                    case "type": break;
                    case "anchor": Numbers(value, "joint.anchor", 3); break;
                    case "range": Numbers(value, "joint.range", 2); break;
                    case "axis": OneOf(value, "joint.axis", "x", "y", "z"); break;
                    case "limits":
                    case "collideWithParent": Flag(value, "joint." + key); break;
                    case "friction":
                    case "swing":
                    case "breakForce": Number(value, "joint." + key, 0.0f, float.MaxValue); break;
                    case "motor":
                        JsonObject motor = Fields(value, "joint.motor", "mode", "target", "maxForce");
                        OneOf(motor["mode"], "joint.motor.mode", "off", "velocity", "position");
                        break;
                    case "spring" when value is not null:
                        Fields(value, "joint.spring", "frequency", "damping");
                        break;
                    case "axes":
                        if (value is not JsonArray { Count: 6 } axes)
                            throw SceneEditCommands.Wrong("joint.axes", "six axes");
                        foreach (JsonNode? axis in axes)
                            OneOf(Fields(axis, "joint.axes", "mode", "min", "max")["mode"], "joint.axes.mode", "locked", "limited", "free");
                        break;
                }
                if (value is null)
                    merged.Remove(key);
                else
                    merged[key] = value.DeepClone();
            }
            merged["type"] = type;
            node.Jointer = type;
            node.Joint = ArchetypeJointAsset.Parse(merged, node.JointType);
            return given.ToJsonString(JSONRPC.Compact);
        }

        private static ArchetypeColliderAsset Collider(JsonNode? item, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            JsonObject json = (item as JsonObject ?? throw SceneEditCommands.Wrong("colliders", "a list of objects")).DeepClone().AsObject();
            Known(json, "collider", _colliderKeys);
            string shape = OneOf(json["shape"], "collider.shape", _shapes);
            foreach (string key in new[] { "size", "center", "rotation" })
                if (json.ContainsKey(key))
                    Numbers(json[key], "collider." + key, 3);
            foreach (string key in new[] { "radius", "height" })
                if (json.ContainsKey(key))
                    Number(json[key], "collider." + key, 0.0f, float.MaxValue);
            if (json.ContainsKey("trigger"))
                Flag(json["trigger"], "collider.trigger");
            if (json.ContainsKey("mesh"))
            {
                (string path, string guid) = reference(json["mesh"], "collider.mesh");
                if (guid.Length > 0 && AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) != AssetKind.Mesh)
                    throw new MCPException($"{path} isn't a model.");
                json["mesh"] = guid;
            }
            if (json.ContainsKey("material"))
            {
                (string path, string guid) = reference(json["material"], "collider.material");
                if (guid.Length > 0 && !path.EndsWith(".xpm", StringComparison.OrdinalIgnoreCase))
                    throw new MCPException($"{path} isn't a physics material.");
                json["material"] = guid;
            }
            ArchetypeColliderAsset collider = ArchetypeColliderAsset.Parse(json);
            return collider.HasShape ? collider : throw new MCPException($"a {shape} collider needs mesh, a model.");
        }

        private static JsonObject Fields(JsonNode? node, string name, params string[] keys)
        {
            JsonObject json = node as JsonObject ?? throw SceneEditCommands.Wrong(name, "an object");
            Known(json, name, keys);
            foreach ((string key, JsonNode? value) in json)
                if (key != "mode")
                    Number(value, $"{name}.{key}", float.MinValue, float.MaxValue);
            return json;
        }

        private static void Known(JsonObject json, string name, string[] keys)
        {
            foreach ((string key, JsonNode? _) in json)
                if (!keys.Contains(key))
                    throw new MCPException($"{name} has no {SceneEditCommands.Plain(key, "such key")}. It takes {string.Join(", ", keys)}.");
        }

        private static string OneOf(JsonNode? node, string name, params string[] choices) =>
            JSONRPC.Text(node) is { } text && choices.Contains(text) ? text : throw SceneEditCommands.Wrong(name, string.Join(", ", choices));

        private static void Flag(JsonNode? node, string name)
        {
            if (node?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                throw SceneEditCommands.Wrong(name, "true or false");
        }

        private static float Number(JsonNode? node, string name, float min, float max)
        {
            if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
            {
                float number = (float)value.GetValue<double>();
                if (float.IsFinite(number) && number >= min && number <= max)
                    return number;
            }
            throw SceneEditCommands.Wrong(name, max < float.MaxValue ? $"a number from {min} to {max}" : min >= 0.0f ? "a number, 0 or more" : "a number");
        }

        private static void Numbers(JsonNode? node, string name, int count)
        {
            if (node is not JsonArray array || array.Count != count)
                throw SceneEditCommands.Wrong(name, $"{count} numbers");
            foreach (JsonNode? item in array)
                Number(item, name, float.MinValue, float.MaxValue);
        }
    }
}
