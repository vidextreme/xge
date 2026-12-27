// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // scene_get.
    internal static class SceneReadCommands
    {
        private const int MaxDepth = 4;

        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("scene_get",
                "Lists the actors of the open scenes in tree order, or describes one actor with its components and field values.",
                CommandKind.Read, MCPTool.Arguments(
                    ("actor", "string", "Describe this actor: its id or its sceneId."),
                    ("name", "string", "Only actors whose name contains this text."),
                    ("component", "string", "Only actors with a component whose type name contains this text."),
                    ("group", "string", "Only actors in the Hierarchy group with this name."),
                    ("runtime", "boolean", "Also list actors that don't belong to a scene (default false)."),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many at most (default 200, up to 1000).")),
                Get));
        }

        private static JsonNode Get(MCPArguments arguments)
        {
            if (arguments.Text("actor") is string wanted)
                return Describe(Resolve(wanted));

            string? name = arguments.Text("name");
            string? component = arguments.Text("component");
            string? group = arguments.Text("group");
            bool runtime = arguments.Flag("runtime");
            if (group is not null && !SceneManager.Scenes.Any(s => s.Groups.Any(f => Same(f.Name, group))))
                throw new MCPException($"There is no group named {group}.");

            List<JsonNode> found = new();
            List<object> components = new();
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            foreach (ActorID root in roots)
                Walk(root, 0);
            return MCPPage.Of("actors", found, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 200, 1, 1000));

            void Walk(ActorID actor, int depth)
            {
                EditorScene? scene = SceneManager.SceneOfTree(actor);
                if (scene is null && !runtime)
                    return;
                string actorName = ActorTree.GetName(actor);
                components.Clear();
                ActorTree.GetComponents(actor, components);
                bool matches = (name is null || actorName.Contains(name, StringComparison.OrdinalIgnoreCase))
                    && (component is null || components.Any(c => c.GetType().Name.Contains(component, StringComparison.OrdinalIgnoreCase)))
                    && (group is null || InGroup(scene, actor, group));
                if (matches)
                {
                    JsonObject row = Identity(actor, scene, actorName);
                    row["depth"] = depth;
                    if (components.Count > 0)
                        row["components"] = new JsonArray(components.Select(c => (JsonNode)c.GetType().Name).ToArray());
                    found.Add(row);
                }
                List<ActorID> children = new();
                ActorTree.GetChildren(actor, children);
                foreach (ActorID child in children)
                    Walk(child, depth + 1);
            }
        }

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static ActorID Root(ActorID actor)
        {
            for (int guard = 0; guard < 4096 && ActorTree.GetParent(actor) is { } parent && parent.Value != 0; guard++)
                actor = parent;
            return actor;
        }

        private static bool InGroup(EditorScene? scene, ActorID actor, string group)
        {
            SceneGroup? current = scene?.FindGroup(scene.GroupIdOf(Root(actor)));
            for (int guard = 0; current is not null && guard < 256; guard++)
            {
                if (Same(current.Name, group))
                    return true;
                current = scene!.FindGroup(current.Parent);
            }
            return false;
        }

        internal static ActorID Resolve(string text)
        {
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach ((ulong member, string sceneId) in scene.Members)
                    if (Same(sceneId, text))
                        return new ActorID(member);
            if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value) && value != 0)
            {
                ActorID actor = value;
                if (ActorTree.GetName(actor).Length > 0)
                    return actor;
            }
            throw new MCPException($"There is no actor {text}. Ids change when a scene is reopened; use scene_get to list them.");
        }

        private static JsonObject Identity(ActorID actor, EditorScene? scene, string name)
        {
            JsonObject result = new() { ["id"] = actor.Value.ToString(), ["name"] = name };
            if (scene?.IdOf(actor) is string sceneId)
                result["sceneId"] = sceneId;
            if (ActorTree.GetParent(actor) is { } parent && parent.Value != 0)
                result["parent"] = parent.Value.ToString();
            if (scene?.FindGroup(scene.GroupIdOf(actor)) is { } current)
                result["group"] = current.Name;
            if (ArchetypeDriver.IsCompositionActor(actor))
                result["compositionActor"] = true;
            if (PrefabInstances.OfRoot(actor) is { } instance)
                result["prefab"] = new JsonObject { ["path"] = ProjectService.Assets?.PathOf(instance.Guid) ?? instance.Guid, ["overrides"] = instance.Overrides.Count };
            else if (PrefabInstances.MemberOf(actor) is { } owner)
                result["prefabMemberOf"] = owner.Root.Value.ToString();
            if (ActorEditorState.IsLockedInHierarchy(actor))
                result["locked"] = true;
            if (ActorEditorState.IsHiddenInHierarchy(actor))
                result["hidden"] = true;
            return result;
        }

        private static JsonNode Describe(ActorID actor)
        {
            EditorScene? scene = SceneManager.SceneOfTree(actor);
            JsonObject result = Identity(actor, scene, ActorTree.GetName(actor));
            result["scene"] = scene?.Name;
            if (new SceneQuery().TryGetBounds(actor, true, out WorldBounds bounds))
                result["bounds"] = SceneQueryCommands.Box(bounds);
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            if (children.Count > 0)
                result["children"] = new JsonArray(children.Select(c => (JsonNode)new JsonObject { ["id"] = c.Value.ToString(), ["name"] = ActorTree.GetName(c) }).ToArray());

            using ComponentsDriverScope scope = new(actor);
            JsonArray list = new();
            foreach (object component in scope.Driver.Components)
                list.Add(component is Transform transform ? TransformOf(transform) : ComponentOf(scope.Driver, component));
            result["components"] = list;
            return result;
        }

        private readonly struct ComponentsDriverScope : IDisposable
        {
            public ComponentsDriverScope(ActorID actor)
            {
                Driver = new ComponentsDriver(actor);
                Driver.Refresh();
            }

            public ComponentsDriver Driver { get; }

            public void Dispose() => Driver.Dispose();
        }

        private static JsonObject TransformOf(Transform transform)
        {
            transform.GetLocal(out Vector3 position, out _, out Vector3 scale);
            return new JsonObject
            {
                ["type"] = TypeBridge.KeyOf(typeof(Transform)),
                ["position"] = Vector(position),
                ["rotation"] = Vector(transform.LocalEulerAngles),
                ["scale"] = Vector(scale),
                ["worldPosition"] = Vector(transform.Position),
            };
        }

        private static JsonObject ComponentOf(ComponentsDriver driver, object component)
        {
            JsonObject result = new() { ["type"] = TypeBridge.KeyOf(component.GetType()) };
            JsonObject fields = new();
            foreach (SerializedProperty property in driver.Serialized(component).Properties)
                fields[property.Name] = Value(property.Value, MaxDepth);
            if (fields.Count > 0)
                result["fields"] = fields;

            Type type = component.GetType();
            if (TypeBridge.Derives(type, typeof(ComponentDataSet)) && type.GetProperty("DataCount")?.GetValue(component) is int count)
            {
                MethodInfo? read = type.GetMethod("GetData", [typeof(int)]);
                JsonObject data = new();
                for (int i = 0; i < count; i++)
                    if (read?.Invoke(component, [i]) is { } value)
                        data[value.GetType().Name] = Value(value, MaxDepth);
                if (data.Count > 0)
                    result["data"] = data;
            }
            return result;
        }

        private static JsonNode? Value(object? value, int depth)
        {
            switch (value)
            {
                case null:
                    return null;
                case string text:
                    return text.Length > 4000 ? text[..4000] + "..." : text;
                case bool flag:
                    return flag;
                case float number:
                    return Number(number);
                case double number:
                    return Number(number);
                case ulong number:
                    return number <= 9007199254740991 ? number : number.ToString();
                case long number:
                    return Math.Abs((double)number) <= 9007199254740991 ? number : number.ToString();
                case Enum or char or Guid:
                    return value.ToString();
                case AssetReference asset:
                    return asset.ToString() is { } guid && ProjectService.Assets?.PathOf(guid) is string path ? path : asset.ToString();
            }
            Type type = value.GetType();
            if (value is xg.ui.UIDocumentRef or xg.ui.UIThemeRef)
                return value.ToString() is { Length: > 0 } file ? ProjectService.Assets?.PathOf(file) ?? file : null;
            if (type.FullName == typeof(xg.ui.UISlotBindings).FullName && SerializedValues.Write(value) is JsonObject slots)
                return new JsonObject(slots.Select(s => KeyValuePair.Create(s.Key, s.Value?[ActorRef.Key]?.DeepClone())));
            if (type.IsPrimitive)
                return JsonValue.Create(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            if (depth <= 0)
                return type.Name;
            if (value is System.Collections.IList list)
                return new JsonArray(list.Cast<object?>().Take(64).Select(i => Value(i, depth - 1)).ToArray());
            if (!type.IsValueType)
                return value.ToString();
            JsonObject result = new();
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
                if (!field.FieldType.IsPointer)
                    result[field.Name] = Value(field.GetValue(value), depth - 1);
            return result;
        }

        private static JsonArray Vector(Vector3 v) => new(Number(v.x), Number(v.y), Number(v.z));

        private static JsonNode? Number(float value) =>
            float.IsFinite(value) ? JsonValue.Create(value) : value.ToString(CultureInfo.InvariantCulture);

        private static JsonNode? Number(double value) =>
            double.IsFinite(value) ? JsonValue.Create(value) : value.ToString(CultureInfo.InvariantCulture);
    }
}
