// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // scene_edit: a list of operations on the open scenes, run in order until one fails.
    internal static class SceneEditCommands
    {
        private const int MaxOperations = 200;

        private static readonly Dictionary<string, string[]> _operations = new(StringComparer.Ordinal)
        {
            ["create"] = ["as", "name", "kind", "asset", "material", "parent", "group", "position", "rotation", "scale", "space"],
            ["destroy"] = ["actor"],
            ["rename"] = ["actor", "name"],
            ["transform"] = ["actor", "position", "rotation", "scale", "space"],
            ["drop"] = ["actor"],
            ["parent"] = ["actor", "parent", "keepWorld"],
            ["group"] = ["actor", "group"],
            ["component_add"] = ["actor", "component", "fields"],
            ["component_remove"] = ["actor", "component", "index"],
            ["set"] = ["actor", "component", "fields", "index"],
            ["select"] = ["actors"],
            ["prefab_create"] = ["actors", "path", "as"],
            ["prefab_place"] = ["prefab", "name", "parent", "group", "replace", "position", "rotation", "scale", "space", "as"],
        };

        private const string Help =
            "The operations, in order. Each is an object with op and its arguments. An actor is an id, a sceneId, or $label for one created earlier in this call. Vectors are [x,y,z]; rotation is in degrees.\n" +
            "create {name, kind: empty|model|archetype|camera (default empty), asset: path of the model or archetype, material?, parent?, group?, position?, rotation?, scale?, space?: local|world (default local), as?: label}. Built-in models: engine/meshes/cube.xcp, sphere.xcp, plane.xcp, quad.xcp.\n" +
            "destroy {actor} also destroys its children.\n" +
            "rename {actor, name}\n" +
            "transform {actor, position?, rotation?, scale?, space?: local|world} adds a Transform when the actor has none; scale is always local.\n" +
            "drop {actor} moves it straight up or down until it rests on what is below it.\n" +
            "parent {actor, parent: actor or \"\" for the scene root, keepWorld?: true}\n" +
            "group {actor, group: name, created when missing, or \"\" for none}: groups sit under the actor's parent (or the scene root).\n" +
            "component_add {actor, component: type name, fields?}\n" +
            "component_remove {actor, component, index?}: index (from 0) picks one of several components of that type.\n" +
            "set {actor, component, fields: {name: value}, index?} where a name can be a path (Recoil.Kick) and asset references take a path, a GUID or null; index (from 0) picks one of several components of that type.\n" +
            "select {actors: [...]}\n" +
            "prefab_create {actors: [...], path: Assets/...xcf, as?}: Convert to Prefab. One actor becomes the prefab's root (with its children) and an instance of it; several go under a new root named after the file. The file must not exist yet.\n" +
            "prefab_place {prefab: path or GUID of a .xcf, name?, parent?, group?, replace?: actor, position?, rotation?, scale?, space?, as?} places an instance. With replace, the instance takes that actor's parent, group, name and local pose (position, rotation and scale given here still win), and the actor and its children are destroyed. Fields changed afterwards with set on the instance's actors are saved as overrides.";

        public static void Register(CommandHost host)
        {
            JsonObject schema = new()
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["operations"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = Help,
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["op"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(_operations.Keys.Select(k => (JsonNode)k).ToArray()) },
                            },
                            ["required"] = new JsonArray("op"),
                        },
                    },
                },
                ["required"] = new JsonArray("operations"),
                ["additionalProperties"] = false,
            };
            host.Add(new MCPTool("scene_edit",
                "Edits the open scene: create, move, parent, group and destroy actors, and change their components. It stops at the first operation that fails and reports what was done. Nothing is saved until scene_file saves it. Each call first takes a checkpoint that scene_file can restore.",
                CommandKind.SceneEdit, schema, Run) { Preview = Preview });
        }

        private sealed class Batch
        {
            public readonly Dictionary<string, ActorID> Labels = new(StringComparer.Ordinal);
            // Labels of this call and the names their actors get.
            public readonly Dictionary<string, string> Planned = new(StringComparer.Ordinal);
            // Prefab files prefab_create wrote in this call.
            public readonly HashSet<string> Prefabs = new(StringComparer.OrdinalIgnoreCase);
        }

        private static List<JsonObject> Operations(MCPArguments arguments)
        {
            if (arguments.Node("operations") is not JsonArray { Count: > 0 } list)
                throw new MCPException("operations must be a list with at least one operation.");
            if (list.Count > MaxOperations)
                throw new MCPException($"A call can have up to {MaxOperations} operations.");
            List<JsonObject> operations = new();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject operation || JSONRPC.Text(operation["op"]) is not string op || !_operations.TryGetValue(op, out string[]? known))
                    throw new MCPException($"Operation {i + 1}: op must be one of {string.Join(", ", _operations.Keys)}.");
                foreach ((string key, JsonNode? _) in operation)
                    if (key != "op" && !known.Contains(key))
                        throw new MCPException($"Operation {i + 1} ({op}): unknown argument {key}. Expected: {string.Join(", ", known)}.");
                operations.Add(operation);
            }
            return operations;
        }

        // What the user approves: one line per operation, with the actors' names and the values they have now.
        private static string Preview(MCPArguments arguments)
        {
            SceneFileCommands.RequireEditing();
            StringBuilder text = new();
            Batch batch = new();
            List<JsonObject> operations = Operations(arguments);
            text.Append(SceneManager.Active?.Name ?? "New scene").Append(", ").Append(operations.Count).AppendLine(operations.Count == 1 ? " change:" : " changes:");
            for (int i = 0; i < operations.Count; i++)
            {
                try
                {
                    text.AppendLine(Describe(operations[i], batch));
                }
                catch (MCPException e)
                {
                    throw new MCPException($"Operation {i + 1} ({JSONRPC.Text(operations[i]["op"])}): {e.Message}");
                }
            }
            return text.ToString();
        }

        private static string Describe(JsonObject operation, Batch batch)
        {
            string op = JSONRPC.Text(operation["op"])!;
            if (op == "create")
            {
                string kind = Kind(operation);
                string asset = kind is "model" or "archetype" ? " from " + Asset(operation, kind).Path : string.Empty;
                string parent = IsEmpty(operation["parent"]) ? string.Empty : " under " + Named(operation, "parent", batch);
                string group = IsEmpty(operation["group"]) ? string.Empty : " in group " + Quote(Plain(Required(operation, "group"), "group"));
                string material = operation["material"] is null ? string.Empty : " with " + Material(operation, kind).Path;
                string line = $"Create {kind} {Quote(Name(operation))}{asset}{material}{parent}{group}{Pose(operation, null)}";
                if (JSONRPC.Text(operation["as"]) is string label && !batch.Planned.TryAdd(Plain(label, "as"), Name(operation)))
                    throw new MCPException($"the label {label} is used twice.");
                return line;
            }
            if (op == "select")
            {
                if (operation["actors"] is not JsonArray actors)
                    throw new MCPException("actors must be a list.");
                return "Select " + string.Join(", ", actors.Select(a => NameOf(JSONRPC.Text(a) ?? string.Empty, batch)));
            }
            if (op == "prefab_create")
            {
                if (operation["actors"] is not JsonArray { Count: > 0 } sources)
                    throw new MCPException("actors must be a list with at least one actor.");
                string path = PrefabPath(operation);
                batch.Prefabs.Add(path);
                string line = $"Convert {string.Join(", ", sources.Select(a => NameOf(JSONRPC.Text(a) ?? string.Empty, batch)))} to the prefab {path}";
                if (JSONRPC.Text(operation["as"]) is string label && !batch.Planned.TryAdd(Plain(label, "as"), Path.GetFileNameWithoutExtension(path)))
                    throw new MCPException($"the label {label} is used twice.");
                return line;
            }
            if (op == "prefab_place")
            {
                string prefab = PrefabOf(operation, batch);
                string replace = IsEmpty(operation["replace"]) ? string.Empty : " replacing " + Named(operation, "replace", batch);
                string parent = IsEmpty(operation["parent"]) ? string.Empty : " under " + Named(operation, "parent", batch);
                string group = IsEmpty(operation["group"]) ? string.Empty : " in group " + Quote(Plain(Required(operation, "group"), "group"));
                string name = operation["name"] is null ? AssetNames.DisplayName(prefab) : Name(operation);
                if (JSONRPC.Text(operation["as"]) is string label && !batch.Planned.TryAdd(Plain(label, "as"), name))
                    throw new MCPException($"the label {label} is used twice.");
                return $"Place {prefab} as {Quote(name)}{replace}{parent}{group}{Pose(operation, null)}";
            }
            string actor = Named(operation, "actor", batch);
            ActorID? live = IsPlanned(operation, batch) ? null : Editable(SceneReadCommands.Resolve(JSONRPC.Text(operation["actor"])!));
            switch (op)
            {
                case "destroy":
                    List<ActorID> children = new();
                    if (live is { } root)
                        Descendants(root, children);
                    return $"Destroy {actor}{(children.Count > 0 ? $" and the {children.Count} actor(s) under it" : string.Empty)}";
                case "rename":
                    return $"Rename {actor} to {Quote(Name(operation))}";
                case "transform":
                    if (operation["position"] is null && operation["rotation"] is null && operation["scale"] is null)
                        throw new MCPException("position, rotation or scale is missing.");
                    return $"Move {actor}{Pose(operation, live)}";
                case "drop":
                    return $"Drop {actor} onto what is below it";
                case "parent":
                    return IsEmpty(operation["parent"]) ? $"Move {actor} to the scene root" : $"Move {actor} under {Named(operation, "parent", batch)}";
                case "group":
                    return IsEmpty(operation["group"]) ? $"Take {actor} out of its group" : $"Move {actor} to group {Quote(Plain(Required(operation, "group"), "group"))}";
                case "component_add":
                    ComponentType type = TypeOf(operation);
                    return $"Add {type.Name} to {actor}{Fields(operation)}";
                case "component_remove":
                    if (live is { } owner)
                        ComponentOf(owner, operation);
                    return $"Remove {Required(operation, "component")} from {actor}";
                default:
                    if (operation["fields"] is not JsonObject)
                        throw new MCPException("fields is missing.");
                    if (live is { } target)
                        ComponentOf(target, operation);
                    return $"Set {Required(operation, "component")} of {actor}{Fields(operation)}";
            }
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            SceneFileCommands.RequireEditing();
            Preview(arguments);
            List<JsonObject> operations = Operations(arguments);
            JsonObject result = new();
            if (SceneManager.Active is { } scene)
                result["checkpoint"] = SceneFileCommands.Checkpoint(scene);

            Batch batch = new();
            JsonArray done = new();
            try
            {
                for (int i = 0; i < operations.Count; i++)
                {
                    try
                    {
                        done.Add(Apply(operations[i], batch));
                    }
                    catch (Exception e)
                    {
                        Exception cause = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                        result["failed"] = new JsonObject { ["operation"] = i + 1, ["op"] = JSONRPC.Text(operations[i]["op"]), ["error"] = cause.Message };
                        if (cause is not MCPException)
                            Commands.Warn($"scene_edit, operation {i + 1}: {cause}");
                        break;
                    }
                }
            }
            finally
            {
                foreach (EditorScene open in SceneManager.Scenes)
                    SceneManager.Touch(open);
            }
            result["done"] = done.Count;
            result["of"] = operations.Count;
            result["results"] = done;
            return result;
        }

        private static JsonNode? Apply(JsonObject operation, Batch batch)
        {
            string op = JSONRPC.Text(operation["op"])!;
            if (op == "create")
                return Create(operation, batch);
            if (op == "prefab_create")
                return PrefabCreateOp(operation, batch);
            if (op == "prefab_place")
                return PrefabPlaceOp(operation, batch);
            if (op == "select")
            {
                object[] items = operation["actors"]!.AsArray().Select(a => (object)Find(JSONRPC.Text(a) ?? string.Empty, batch)).ToArray();
                Selection.Set(items);
                return items.Length;
            }

            ActorID actor = Editable(Find(Required(operation, "actor"), batch));
            switch (op)
            {
                case "destroy":
                    Require(SceneManager.Destroy(actor), "it can't be destroyed. It may contain a locked actor.");
                    Selection.Validate();
                    break;
                case "rename":
                    Require(SceneManager.Rename(actor, Name(operation)), "it can't be renamed.");
                    break;
                case "transform":
                    Place(actor, operation);
                    break;
                case "drop":
                    Drop(actor);
                    break;
                case "parent":
                    ActorID? parent = IsEmpty(operation["parent"]) ? null : Editable(Find(Required(operation, "parent"), batch));
                    bool keep = operation["keepWorld"] is not JsonValue flag || !flag.TryGetValue(out bool value) || value;
                    Require(SceneManager.Reparent(actor, parent, keep), "it can't be moved there. The parent must be another actor of the same scene that isn't under it.");
                    break;
                case "group":
                    Group(actor, IsEmpty(operation["group"]) ? null : Required(operation, "group"));
                    break;
                case "component_add":
                    Add(actor, operation);
                    break;
                case "component_remove":
                    Require(ComponentsDriver.Remove(ComponentOf(actor, operation)), "the component can't be removed.");
                    break;
                default:
                    SetFields(ComponentOf(actor, operation), operation["fields"]!.AsObject());
                    break;
            }
            return actor.Value.ToString();
        }

        private static JsonNode Create(JsonObject operation, Batch batch)
        {
            string kind = Kind(operation);
            string name = Name(operation);
            ActorID? parent = IsEmpty(operation["parent"]) ? null : Editable(Find(Required(operation, "parent"), batch));
            (string Path, string Guid)? asset = kind is "model" or "archetype" ? Asset(operation, kind) : null;
            (string Path, string Guid)? material = operation["material"] is null ? null : Material(operation, kind);

            Actor actor = SceneManager.CreateActor(name, parent) ?? throw new MCPException("the actor can't be created. The scene may be locked.");
            try
            {
                if (kind != "empty")
                    actor.AddTransform();
                if (kind == "camera")
                    actor.AddComponent<Camera>();
                if (kind == "archetype")
                    actor.AddComponent<ArchetypeDriver>().Archetype = AssetReference.FromText(asset!.Value.Guid);
                if (kind == "model")
                {
                    MeshRenderer renderer = actor.AddComponent<MeshRenderer>();
                    renderer.Model = AssetReference.FromText(asset!.Value.Guid);
                    if (material is { } m)
                        renderer.Material = AssetReference.FromText(m.Guid);
                }
                if (operation["position"] is not null || operation["rotation"] is not null || operation["scale"] is not null)
                    Place(actor.ID, operation);
                if (!IsEmpty(operation["group"]))
                    Group(actor.ID, Required(operation, "group"));
            }
            catch
            {
                SceneManager.Destroy(actor.ID);
                throw;
            }
            if (JSONRPC.Text(operation["as"]) is string label)
                batch.Labels[label] = actor.ID;
            return new JsonObject { ["id"] = actor.ID.Value.ToString(), ["sceneId"] = SceneManager.SceneOf(actor.ID)?.IdOf(actor.ID), ["name"] = name };
        }

        // ------------------------------------------------------------
        // Prefabs
        // ------------------------------------------------------------
        private static string PrefabPath(JsonObject operation)
        {
            string path = AssetIndex.Normalize(Required(operation, "path"));
            if (!path.StartsWith(AssetIndex.RootFolder + "/", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(PrefabCreate.Extension, StringComparison.OrdinalIgnoreCase))
                throw new MCPException($"path must be an Assets/... file ending in {PrefabCreate.Extension}.");
            return path;
        }

        // The prefab's path: an existing .xcf, or one a prefab_create earlier in this call makes.
        private static string PrefabOf(JsonObject operation, Batch batch)
        {
            string text = Required(operation, "prefab");
            AssetDatabase assets = ProjectService.Assets ?? throw new MCPException("No project is open.");
            string path = AssetIndex.Normalize(text);
            if (!path.Contains('/') && assets.PathOf(text) is string byGuid)
                path = byGuid;
            if (batch.Prefabs.Contains(path))
                return path;
            if (!path.EndsWith(PrefabCreate.Extension, StringComparison.OrdinalIgnoreCase) || !File.Exists(assets.FullPath(path)))
                throw new MCPException($"there is no prefab {text}.");
            return path;
        }

        private static JsonNode PrefabCreateOp(JsonObject operation, Batch batch)
        {
            string path = PrefabPath(operation);
            AssetDatabase assets = ProjectService.Assets ?? throw new MCPException("No project is open.");
            if (File.Exists(assets.FullPath(path)))
                throw new MCPException($"{path} exists already.");
            List<ActorID> actors = operation["actors"]!.AsArray().Select(a => Editable(Find(JSONRPC.Text(a) ?? string.Empty, batch))).ToList();
            if (PrefabCreate.FromActorsBlockedReason(actors) is string why)
                throw new MCPException(why);
            if (PrefabCreate.WriteFromActors(actors, path) is not string written)
                throw new MCPException("the prefab couldn't be written. See console_read.");
            batch.Prefabs.Add(written);
            ActorID root = actors.Count == 1 ? actors[0] : Selection.ActiveActor;
            if (root.Value == 0)
                throw new MCPException("the new root wasn't found.");
            if (JSONRPC.Text(operation["as"]) is string label)
                batch.Labels[label] = root;
            return new JsonObject { ["path"] = written, ["guid"] = assets.GuidOf(written), ["root"] = root.Value.ToString(), ["sceneId"] = SceneManager.SceneOf(root)?.IdOf(root) };
        }

        private static JsonNode PrefabPlaceOp(JsonObject operation, Batch batch)
        {
            string prefab = PrefabOf(operation, batch);
            ActorID? replaced = IsEmpty(operation["replace"]) ? null : Editable(Find(Required(operation, "replace"), batch));
            if (replaced is not null && !IsEmpty(operation["parent"]))
                throw new MCPException("give replace or parent, not both.");
            ActorID? parent = IsEmpty(operation["parent"]) ? null : Editable(Find(Required(operation, "parent"), batch));
            ActorPlace place = replaced is { } beside ? ActorPlace.Beside(beside)
                : parent is { } under ? ActorPlace.Under(under)
                : SceneManager.Active is { } scene ? ActorPlace.Root(scene) : throw new MCPException("no scene is open.");
            if (place.IsLocked)
                throw new MCPException("the place is locked.");
            Actor actor = PrefabInstances.Place(prefab, place) ?? throw new MCPException("the prefab can't be placed there. See console_read.");
            try
            {
                if (replaced is { } source)
                {
                    if (Transform.Exists(source))
                    {
                        TransformData local = Transform.Of(source).Local;
                        actor.AddTransform().Local = local;
                    }
                    if (operation["name"] is null)
                        Require(SceneManager.Rename(actor.ID, ActorTree.GetName(source)), "the instance can't be renamed.");
                }
                if (operation["name"] is not null)
                    Require(SceneManager.Rename(actor.ID, Name(operation)), "the instance can't be renamed.");
                if (operation["position"] is not null || operation["rotation"] is not null || operation["scale"] is not null)
                    Place(actor.ID, operation);
                if (!IsEmpty(operation["group"]))
                    Group(actor.ID, Required(operation, "group"));
            }
            catch
            {
                SceneManager.Destroy(actor.ID);
                throw;
            }
            if (replaced is { } gone)
            {
                Require(SceneManager.Destroy(gone), "the replaced actor can't be destroyed. It may contain a locked actor.");
                Selection.Validate();
            }
            if (JSONRPC.Text(operation["as"]) is string label)
                batch.Labels[label] = actor.ID;
            return new JsonObject { ["id"] = actor.ID.Value.ToString(), ["sceneId"] = SceneManager.SceneOf(actor.ID)?.IdOf(actor.ID), ["name"] = ActorTree.GetName(actor.ID) };
        }

        // ------------------------------------------------------------
        // Actors
        // ------------------------------------------------------------
        private static ActorID Find(string text, Batch batch)
        {
            if (!text.StartsWith('$'))
                return SceneReadCommands.Resolve(text);
            return batch.Labels.TryGetValue(text[1..], out ActorID actor) ? actor : throw new MCPException($"no actor was created as {text[1..]}.");
        }

        private static bool IsPlanned(JsonObject operation, Batch batch) =>
            JSONRPC.Text(operation["actor"]) is string text && text.StartsWith('$') && batch.Planned.ContainsKey(text[1..]);

        private static string Named(JsonObject operation, string key, Batch batch) => NameOf(Required(operation, key), batch);

        private static string NameOf(string text, Batch batch)
        {
            if (!text.StartsWith('$'))
                return Quote(ActorTree.GetName(SceneReadCommands.Resolve(text)));
            return batch.Planned.TryGetValue(text[1..], out string? name) ? "the new " + Quote(name) : throw new MCPException($"no actor is created as {text[1..]} before this.");
        }

        private static ActorID Editable(ActorID actor)
        {
            string name = ActorTree.GetName(actor);
            if (ArchetypeDriver.IsCompositionActor(actor))
                throw new MCPException($"{name} belongs to an archetype and can't be edited here.");
            if (!SceneManager.IsMember(actor))
                throw new MCPException($"{name} isn't part of an open scene.");
            if (ActorEditorState.IsLockedInHierarchy(actor))
                throw new MCPException($"{name} is locked.");
            return actor;
        }

        private static void Descendants(ActorID actor, List<ActorID> result)
        {
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
            {
                result.Add(child);
                Descendants(child, result);
            }
        }

        private static void Place(ActorID actor, JsonObject operation)
        {
            if (!Transform.Exists(actor) && !ActorTree.AddComponent(actor, typeof(Transform)))
                throw new MCPException("the actor can't get a Transform.");
            Transform transform = Transform.Of(actor);
            bool world = Space(operation) == "world";
            if (operation["scale"] is JsonNode scale)
                transform.LocalScale = Vector(scale, "scale");
            if (operation["rotation"] is JsonNode rotation)
            {
                Quaternion value = Transform.FromEuler(Vector(rotation, "rotation"));
                if (world)
                    transform.Rotation = value;
                else
                    transform.LocalRotation = value;
            }
            if (operation["position"] is JsonNode position)
            {
                if (world)
                    transform.Position = Vector(position, "position");
                else
                    transform.LocalPosition = Vector(position, "position");
            }
        }

        private static void Drop(ActorID actor)
        {
            if (!Transform.Exists(actor))
                throw new MCPException("the actor has no Transform.");
            SceneQuery query = new();
            if (!query.TryGetBounds(actor, true, out _))
                throw new MCPException("the actor and its children draw nothing with a known size.");
            if (!query.TryDrop(actor, out float offset, out _))
                throw new MCPException("there is nothing below it.");
            Transform transform = Transform.Of(actor);
            Vector3 position = transform.Position;
            transform.Position = new Vector3(position.x, position.y + offset, position.z);
        }

        private static void Group(ActorID actor, string? name)
        {
            EditorScene scene = SceneManager.SceneOf(actor)!;
            ulong owner = ActorTree.GetParent(actor) is { } parent ? parent.Value : 0;
            SceneGroup? group = null;
            if (name is not null)
            {
                SceneGroup[] matches = scene.Groups.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) && scene.OwnerOf(f) == owner).ToArray();
                if (matches.Length > 1)
                    throw new MCPException($"several groups under the actor's parent are named {name}.");
                group = matches.FirstOrDefault() ?? SceneManager.CreateGroup(scene, null, name, owner != 0 ? new ActorID(owner) : null)
                    ?? throw new MCPException($"the group {name} can't be created.");
            }
            if (string.Equals(scene.FindGroup(scene.GroupIdOf(actor))?.Id, group?.Id, StringComparison.OrdinalIgnoreCase))
                return;
            Require(SceneManager.MoveToGroup(actor, group?.Id), "it can't be moved to that group. The group may be locked.");
        }

        // ------------------------------------------------------------
        // Components
        // ------------------------------------------------------------
        internal static ComponentType TypeOf(JsonObject operation)
        {
            string name = Required(operation, "component");
            List<ComponentType> matches = ComponentCatalog.Types.Where(t => t.Key == name || t.Type.FullName == name).ToList();
            if (matches.Count == 0)
                matches = ComponentCatalog.Types.Where(t => string.Equals(t.Type.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new MCPException($"there is no component type {name}. Use type_find to list them."),
                _ => throw new MCPException($"several component types are named {name}: {string.Join("; ", matches.Select(m => m.Key))}."),
            };
        }

        private static object ComponentOf(ActorID actor, JsonObject operation)
        {
            string name = Required(operation, "component");
            List<object> components = new();
            ActorTree.GetComponents(actor, components);
            List<object> matches = components.Where(c => TypeBridge.KeyOf(c.GetType()) == name || c.GetType().FullName == name
                || string.Equals(c.GetType().Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (operation["index"] is JsonValue picked)
            {
                if (!picked.TryGetValue(out int index) || index < 0)
                    throw new MCPException("index must be a whole number from 0.");
                if (index >= matches.Count)
                    throw new MCPException($"{ActorTree.GetName(actor)} has {matches.Count} {name} component(s); index {index} is out of range.");
                return matches[index];
            }
            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new MCPException($"{ActorTree.GetName(actor)} has no {name}."),
                _ => throw new MCPException($"{ActorTree.GetName(actor)} has {matches.Count} components named {name}. Pass index (0 to {matches.Count - 1}) to pick one."),
            };
        }

        private static void Add(ActorID actor, JsonObject operation)
        {
            ComponentType type = TypeOf(operation);
            List<object> before = new();
            ActorTree.GetComponents(actor, before);
            if (type.Type == typeof(Transform) && Transform.Exists(actor))
                throw new MCPException("the actor already has a Transform.");
            Require(ActorTree.AddComponent(actor, type.Type), $"{type.Name} can't be added.");
            if (operation["fields"] is not JsonObject fields)
                return;
            List<object> after = new();
            ActorTree.GetComponents(actor, after);
            object added = after.LastOrDefault(c => !before.Any(b => ReferenceEquals(b, c)) && TypeBridge.KeyOf(c.GetType()) == type.Key)
                ?? throw new MCPException($"{type.Name} was added but can't be found.");
            SetFields(added, fields);
        }

        // A field of the component, or of its component data.
        internal static void SetFields(object component, JsonObject fields)
        {
            if (component is Transform)
                throw new MCPException("use the transform operation for a Transform.");
            Type type = component.GetType();
            SerializedObject own = new(component);
            List<(int Index, object Value, SerializedObject Object, bool Changed)> data = new();
            if (TypeBridge.Derives(type, typeof(ComponentDataSet)) && type.GetProperty("DataCount")?.GetValue(component) is int count)
                for (int i = 0; i < count; i++)
                    if (type.GetMethod("GetData", [typeof(int)])?.Invoke(component, [i]) is { } value)
                        data.Add((i, value, new SerializedObject(value), false));

            foreach ((string path, JsonNode? value) in fields)
            {
                string[] parts = path.Split('.');
                if (Property(own, parts) is { } property)
                {
                    Assign(property, value, path);
                    continue;
                }
                bool found = false;
                for (int i = 0; i < data.Count && !found; i++)
                {
                    string[] inner = parts.Length > 1 && parts[0] == data[i].Value.GetType().Name ? parts[1..] : parts;
                    if (Property(data[i].Object, inner) is not { } element)
                        continue;
                    Assign(element, value, path);
                    data[i] = data[i] with { Changed = true };
                    found = true;
                }
                if (!found)
                    throw new MCPException($"{type.Name} has no field {path}. Fields: {string.Join(", ", own.Properties.Concat(data.SelectMany(d => d.Object.Properties)).Select(p => p.Name))}.");
            }
            foreach ((int index, object value, _, bool changed) in data)
                if (changed)
                    type.GetMethod("SetData", [typeof(int), typeof(object)])!.Invoke(component, [index, value]);
        }

        private static SerializedProperty? Property(SerializedObject target, string[] path)
        {
            SerializedProperty? property = target.FindProperty(path[0]);
            for (int i = 1; i < path.Length && property is not null; i++)
                property = property.Children.FirstOrDefault(c => c.Name == path[i]);
            return property;
        }

        private static void Assign(SerializedProperty property, JsonNode? value, string path)
        {
            Type type = property.FieldType;
            if (type == typeof(AssetReference))
            {
                property.Value = AssetReference.FromText(IsEmpty(value) ? null : AssetGuid(JSONRPC.Text(value) ?? throw Wrong(path, "an asset path or GUID")).Guid);
                return;
            }
            if (value is null && type != typeof(string))
                throw Wrong(path, type.Name);
            if (type.IsEnum)
            {
                string text = JSONRPC.Text(value) ?? throw Wrong(path, string.Join(", ", Enum.GetNames(type)));
                if (text.Any(char.IsDigit) && !Enum.GetNames(type).Contains(text) || !Enum.TryParse(type, text, true, out object? parsed))
                    throw Wrong(path, string.Join(", ", Enum.GetNames(type)));
                property.Value = parsed;
                return;
            }
            switch (Type.GetTypeCode(type))
            {
                case TypeCode.Boolean:
                    property.Value = value is JsonValue b && b.TryGetValue(out bool flag) ? flag : throw Wrong(path, "true or false");
                    return;
                case TypeCode.String:
                    property.Value = value is null ? null : JSONRPC.Text(value) ?? throw Wrong(path, "text");
                    return;
                case TypeCode.Single:
                    property.Value = (float)Finite(value, path);
                    return;
                case TypeCode.Double:
                    property.Value = Finite(value, path);
                    return;
                case TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64:
                    string number = value!.GetValueKind() == JsonValueKind.String ? JSONRPC.Text(value)! : value.ToJsonString();
                    try
                    {
                        property.Value = Convert.ChangeType(decimal.Parse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), type, CultureInfo.InvariantCulture);
                    }
                    catch (Exception e) when (e is FormatException or OverflowException)
                    {
                        throw Wrong(path, $"a whole number that fits {type.Name}");
                    }
                    return;
            }
            IReadOnlyList<SerializedProperty> children = property.Children;
            if (children.Count > 0 && value is JsonArray list)
            {
                if (list.Count != children.Count)
                    throw Wrong(path, $"{children.Count} values");
                for (int i = 0; i < list.Count; i++)
                    Assign(children[i], list[i], path + "." + children[i].Name);
                return;
            }
            if (children.Count > 0 && value is JsonObject members)
            {
                foreach ((string name, JsonNode? member) in members)
                    Assign(children.FirstOrDefault(c => c.Name == name) ?? throw new MCPException($"{path} has no field {name}."), member, path + "." + name);
                return;
            }
            throw new MCPException($"{path} ({type.Name}) can't be set here.");
        }

        // ------------------------------------------------------------
        // Values
        // ------------------------------------------------------------
        internal static MCPException Wrong(string path, string expected) => new($"{path} must be {expected}.");

        internal static double Finite(JsonNode? value, string path) =>
            value is JsonValue number && number.GetValueKind() == JsonValueKind.Number && number.TryGetValue(out double result) && float.IsFinite((float)result)
                ? result
                : throw Wrong(path, "a finite number");

        internal static Vector3 Vector(JsonNode node, string name)
        {
            if (node is not JsonArray { Count: 3 } list)
                throw Wrong(name, "[x,y,z]");
            return new Vector3((float)Finite(list[0], name), (float)Finite(list[1], name), (float)Finite(list[2], name));
        }

        internal static bool IsEmpty(JsonNode? node) => node is null || JSONRPC.Text(node) is { } text && text.Trim().Length == 0;

        internal static string Required(JsonObject operation, string key) =>
            JSONRPC.Text(operation[key])?.Trim() is { Length: > 0 } text ? text : throw new MCPException($"{key} is missing or isn't text.");

        internal static string Name(JsonObject operation)
        {
            return Plain(Required(operation, "name"), "name");
        }

        // One printable line: these texts are shown to the user for approval, so they can't look like other lines of it.
        internal static string Plain(string text, string key) =>
            text.Length <= 200 && !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                ? text : throw new MCPException($"{key} is too long or has control characters.");

        private static string Kind(JsonObject operation)
        {
            string kind = operation["kind"] is null ? "empty" : Required(operation, "kind");
            return kind is "empty" or "model" or "archetype" or "camera" ? kind : throw new MCPException("kind must be empty, model, archetype or camera.");
        }

        private static string Space(JsonObject operation)
        {
            string space = operation["space"] is null ? "local" : Required(operation, "space");
            return space is "local" or "world" ? space : throw new MCPException("space must be local or world.");
        }

        internal static (string Path, string Guid) AssetGuid(string text)
        {
            AssetDatabase assets = ProjectService.Assets!;
            if (assets.PathOf(text) is string known)
                return !EngineAssets.IsInternal(text) ? (known, text) : throw new MCPException($"{known} can't be assigned.");
            string path = ProjectCommands.Checked(text);
            string guid = assets.GuidOf(path) ?? EngineAssets.GuidOf(path) ?? throw new MCPException($"there is no asset {text}.");
            return !EngineAssets.IsInternal(guid) ? (path, guid) : throw new MCPException($"{path} can't be assigned.");
        }

        private static (string Path, string Guid) Asset(JsonObject operation, string kind)
        {
            (string path, string guid) = AssetGuid(Required(operation, "asset"));
            AssetKind expected = kind == "model" ? AssetKind.Mesh : AssetKind.Archetype;
            return AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) == expected ? (path, guid) : throw new MCPException($"{path} isn't {(kind == "model" ? "a model" : "an archetype")}.");
        }

        private static (string Path, string Guid) Material(JsonObject operation, string kind)
        {
            if (kind != "model")
                throw new MCPException("material only applies to kind model.");
            (string path, string guid) = AssetGuid(Required(operation, "material"));
            return AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) == AssetKind.Material ? (path, guid) : throw new MCPException($"{path} isn't a material.");
        }

        internal static string Quote(string text) => "\"" + text + "\"";

        private static string Pose(JsonObject operation, ActorID? actor)
        {
            Transform? now = actor is { } id && Transform.Exists(id) ? Transform.Of(id) : null;
            bool world = Space(operation) == "world";
            StringBuilder text = new();
            Part("position", now is null ? null : world ? now.Position : now.LocalPosition);
            Part("rotation", now is null ? null : world ? Transform.ToEuler(now.Rotation) : now.LocalEulerAngles);
            Part("scale", now?.LocalScale);
            return text.ToString();

            void Part(string name, Vector3? old)
            {
                if (operation[name] is not JsonNode node)
                    return;
                text.Append(", ").Append(name).Append(' ');
                if (old is { } value)
                    text.Append(Show(value)).Append(" to ");
                text.Append(Show(Vector(node, name)));
            }
        }

        internal static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.x:0.###}, {v.y:0.###}, {v.z:0.###})");

        private static string Fields(JsonObject operation)
        {
            if (operation["fields"] is null)
                return string.Empty;
            if (operation["fields"] is not JsonObject fields)
                throw new MCPException("fields must be an object.");
            return ": " + string.Join(", ", fields.Select(f => $"{Plain(f.Key, "a field name")} = {f.Value?.ToJsonString(JSONRPC.Compact) ?? "null"}"));
        }

        private static void Require(bool done, string message)
        {
            if (!done)
                throw new MCPException(message);
        }
    }
}
