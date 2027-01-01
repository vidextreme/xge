// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // physics_get and physics_edit. Physics components are edited with scene_edit, physics materials with asset_edit.
    internal static class PhysicsCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("physics_get",
                "Physics settings and the running simulation. Scene actors have bodies only in play mode; in edit mode use scene_query, which works with model boxes.",
                CommandKind.Read, MCPTool.Arguments(
                    ("action", "string",
                        "settings: gravity, clock, solver, default material, layers and the pairs that don't collide. " +
                        "status: backend, bodies (those that project code made count in edit mode too) and step time. " +
                        "raycast (play mode): the first collider a ray from origin along direction hits; triggers don't count. " +
                        "overlap (play mode): the actors whose colliders touch a sphere. " +
                        "body (play mode): position and velocities of one actor. " +
                        "contacts (play mode): what touched or let go in the last frame."),
                    ("actor", "string", "body: an actor id or sceneId."),
                    ("origin", "array", "raycast: [x,y,z]."),
                    ("direction", "array", "raycast: [x,y,z]."),
                    ("distance", "number", "raycast: the longest distance (default 1000)."),
                    ("center", "array", "overlap: [x,y,z]."),
                    ("radius", "number", "overlap: in metres."),
                    ("layers", "array", "raycast, overlap: only these layers, by number or name (default all)."),
                    ("limit", "integer", "overlap, contacts: how many results at most (default 100, up to 500).")),
                Get));
            host.Add(new MCPTool("physics_edit",
                "Changes the project's physics settings (ProjectSettings/Physics.json; layer names in Layers.json; shared with the team). The editor applies them within a second. Only what is given changes.",
                CommandKind.AssetEdit, MCPTool.Arguments(
                    ("gravity", "array", "[x,y,z] in m/s^2."),
                    ("fixedUpdateHz", "integer", "Fixed steps per second, 1 to 1000."),
                    ("maxFixedSteps", "integer", "The most fixed steps in one frame, 1 to 64."),
                    ("velocitySteps", "integer", "Solver steps, 1 to 64."),
                    ("positionSteps", "integer", "Solver steps, 1 to 64."),
                    ("allowSleep", "boolean", "Whether resting bodies may sleep."),
                    ("defaultMaterial", "string", "The .xcy for colliders without one; empty for none."),
                    ("layers", "object", "Layer names by number: {\"8\": \"Player\"}. An empty name clears it."),
                    ("collisions", "array", "Pairs: [{a, b, collide: true|false}], layers by number or name (as they are after this call).")),
                Edit) { Preview = arguments => Change(arguments).Text });
        }

        private static SettingsFile Open()
        {
            SettingsFile file = new(PhysicsProjectSettings.PathIn(ProjectService.Current?.Root ?? throw new MCPException("No project is open.")));
            return file.Error is null ? file : throw new MCPException($"ProjectSettings/Physics.json can't be read: {file.Error}");
        }

        private static (SettingsFile File, LayerProjectSettings Layers) OpenLayers(SettingsFile physics)
        {
            SettingsFile file = new(LayerProjectSettings.PathIn(ProjectService.Current?.Root ?? throw new MCPException("No project is open.")));
            return file.Error is null ? (file, LayerProjectSettings.FromJSON(file.Draft, physics.Draft))
                : throw new MCPException($"ProjectSettings/Layers.json can't be read: {file.Error}");
        }

        private static JsonObject Settings()
        {
            SettingsFile file = Open();
            return Settings(PhysicsProjectSettings.FromJSON(file.Draft), OpenLayers(file).Layers);
        }

        // ------------------------------------------------------------
        // Reading
        // ------------------------------------------------------------
        private static JsonNode Get(MCPArguments arguments)
        {
            string action = arguments.Text("action") ?? string.Empty;
            switch (action)
            {
                case "settings":
                    return Settings();
                case "status":
                    (int bodies, int active, int steps, float ms) = Physics.Stats;
                    return new JsonObject
                    {
                        ["available"] = Physics.IsAvailable,
                        ["backend"] = Physics.BackendName,
                        ["playing"] = PlayMode.IsActive,
                        ["bodies"] = bodies,
                        ["awake"] = active,
                        ["stepsLastFrame"] = steps,
                        ["stepMilliseconds"] = ms,
                        ["fixedStep"] = Physics.FixedDeltaTime,
                        ["gravity"] = Array(Physics.Gravity),
                    };
                case "raycast" or "overlap" or "body" or "contacts":
                    break;
                default:
                    throw new MCPException("Unknown action. Expected: settings, status, raycast, overlap, body or contacts.");
            }
            if (!Physics.IsAvailable)
                throw new MCPException("No physics module is loaded.");
            if (!PlayMode.IsActive)
                throw new MCPException($"{action} needs play mode, because bodies exist only while the game runs. scene_query works in edit mode.");
            int limit = arguments.Range("limit", 100, 1, 500);
            switch (action)
            {
                case "raycast":
                    Vector3 origin = Vector(arguments, "origin"), direction = Vector(arguments, "direction");
                    float length = MathF.Sqrt(direction.x * direction.x + direction.y * direction.y + direction.z * direction.z);
                    if (!(length > 0.0f) || !float.IsFinite(length))
                        throw new MCPException("direction can't be zero.");
                    direction = new Vector3(direction.x / length, direction.y / length, direction.z / length);
                    float distance = arguments.Node("distance") is { } far ? Positive(far, "distance") : 1000.0f;
                    if (!Physics.Raycast(origin, direction, out PhysicsHit hit, distance, Mask(arguments)))
                        return new JsonObject { ["hit"] = false };
                    JsonObject row = Reference(hit.Actor);
                    row["hit"] = true;
                    row["point"] = Array(hit.Point);
                    row["normal"] = Array(hit.Normal);
                    row["distance"] = hit.Distance;
                    return row;
                case "overlap":
                    List<ActorID> found = new();
                    Physics.OverlapSphere(Vector(arguments, "center"), Positive(arguments.Node("radius") ?? throw new MCPException("radius is missing."), "radius"), found, Mask(arguments));
                    return MCPPage.Of("overlaps", found.Select(a => (JsonNode)Reference(a)).ToList(), 0, limit);
                case "body":
                    ActorID actor = SceneReadCommands.Resolve(arguments.Text("actor") ?? throw new MCPException("actor is missing."));
                    JsonObject body = Reference(actor);
                    if (Transform.Exists(actor))
                        body["position"] = Array(Transform.Of(actor).Position);
                    body["velocity"] = Array(Physics.GetLinearVelocity(actor));
                    body["angularVelocity"] = Array(Physics.GetAngularVelocity(actor));
                    return body;
                default:
                    List<PhysicsContact> contacts = new();
                    Physics.ReadContacts(contacts);
                    return MCPPage.Of("contacts", contacts.Select(c => (JsonNode)new JsonObject
                    {
                        ["event"] = c.Event.ToString(),
                        ["a"] = Reference(c.A),
                        ["b"] = Reference(c.B),
                        ["point"] = Array(c.Point),
                    }).ToList(), 0, limit);
            }
        }

        private static JsonObject Settings(PhysicsProjectSettings settings, LayerProjectSettings names)
        {
            JsonObject layers = new();
            JsonArray apart = new();
            for (int a = 0; a < PhysicsProjectSettings.LayerCount; a++)
            {
                if (names.IsListed(a))
                    layers[a.ToString(CultureInfo.InvariantCulture)] = names.Name(a);
                for (int b = a; b < PhysicsProjectSettings.LayerCount; b++)
                    if (!settings.Collides(a, b))
                        apart.Add((JsonNode)new JsonArray(names.Name(a), names.Name(b)));
            }
            return new JsonObject
            {
                ["gravity"] = new JsonArray(settings.Gravity.Select(g => JSONNumber.Write(g)).ToArray()),
                ["fixedUpdateHz"] = settings.FixedUpdateHz,
                ["maxFixedSteps"] = settings.MaxFixedSteps,
                ["velocitySteps"] = settings.VelocitySteps,
                ["positionSteps"] = settings.PositionSteps,
                ["allowSleep"] = settings.AllowSleep,
                ["defaultMaterial"] = MaterialName(settings.DefaultMaterial),
                ["layers"] = layers,
                ["notColliding"] = apart,
            };
        }

        // ------------------------------------------------------------
        // Changing
        // ------------------------------------------------------------
        private static (SettingsFile[] Files, string Text, List<string> Changes) Change(MCPArguments arguments)
        {
            if (PlayMode.IsActive)
                throw new MCPException("The editor is in play mode. Settings can only be changed after it stops.");
            SettingsFile file = Open();
            PhysicsProjectSettings settings = PhysicsProjectSettings.FromJSON(file.Draft);
            (SettingsFile layerFile, LayerProjectSettings names) = OpenLayers(file);
            List<string> changes = new();
            int renamed = 0;
            void Changed(string name, string old, string now)
            {
                if (old != now)
                    changes.Add($"{name}: {old} to {now}");
            }
            void Number(string key, int max, ref int value)
            {
                if (arguments.Node(key) is not JsonNode node)
                    return;
                int now = SceneEditCommands.Whole(node, key, 1, max);
                Changed(key, value.ToString(CultureInfo.InvariantCulture), now.ToString(CultureInfo.InvariantCulture));
                value = now;
            }

            if (arguments.Node("gravity") is JsonNode gravity)
            {
                Vector3 value = SceneEditCommands.Vector(gravity, "gravity");
                Vector3 old = new(settings.Gravity[0], settings.Gravity[1], settings.Gravity[2]);
                (settings.Gravity[0], settings.Gravity[1], settings.Gravity[2]) = (value.x, value.y, value.z);
                Changed("gravity", SceneEditCommands.Show(old), SceneEditCommands.Show(value));
            }
            Number("fixedUpdateHz", 1000, ref settings.FixedUpdateHz);
            Number("maxFixedSteps", 64, ref settings.MaxFixedSteps);
            Number("velocitySteps", 64, ref settings.VelocitySteps);
            Number("positionSteps", 64, ref settings.PositionSteps);
            if (arguments.Node("allowSleep") is not null)
            {
                bool allow = arguments.Flag("allowSleep");
                Changed("allowSleep", Text(settings.AllowSleep), Text(allow));
                settings.AllowSleep = allow;
            }
            if (arguments.Node("defaultMaterial") is JsonNode material)
            {
                string guid = string.Empty;
                if (!SceneEditCommands.IsEmpty(material))
                {
                    (string path, guid) = SceneEditCommands.AssetGuid(JSONRPC.Text(material)!);
                    if (!PhysicsMaterialAsset.IsPhysicsMaterial(path))
                        throw new MCPException($"{path} isn't a physics material (.xcy).");
                }
                Changed("defaultMaterial", MaterialName(settings.DefaultMaterial) ?? "none", MaterialName(guid) ?? "none");
                settings.DefaultMaterial = guid;
            }
            foreach ((string key, JsonNode? name) in arguments.Node("layers") as JsonObject ?? new JsonObject())
            {
                if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int layer) || layer >= PhysicsProjectSettings.LayerCount)
                    throw SceneEditCommands.Wrong("layers", "{\"0\" to \"31\": name}");
                string text = name is null ? string.Empty : SceneEditCommands.Plain(JSONRPC.Text(name) ?? throw SceneEditCommands.Wrong("layers", "names by number"), "a layer name").Trim();
                int used = names.Find(text);
                if (text.Length > 0 && used >= 0 && used != layer)
                    throw new MCPException($"layer {used} is already named {text}.");
                int before = changes.Count;
                Changed($"layer {layer}", SceneEditCommands.Quote(names.Labels[layer].Name), SceneEditCommands.Quote(text));
                renamed += changes.Count - before;
                names.Labels[layer].Name = text;
            }
            foreach (JsonNode? item in arguments.Node("collisions") as JsonArray ?? new JsonArray())
            {
                if (item is not JsonObject pair || pair["collide"] is not JsonValue flag || !flag.TryGetValue(out bool collide) || pair.Any(p => p.Key is not ("a" or "b" or "collide")))
                    throw SceneEditCommands.Wrong("collisions", "a list of {a, b, collide}");
                int a = Layer(pair["a"], names), b = Layer(pair["b"], names);
                Changed($"{names.Name(a)} and {names.Name(b)} collide", Text(settings.Collides(a, b)), Text(collide));
                settings.SetCollides(a, b, collide);
            }
            if (changes.Count == 0)
                throw new MCPException("nothing to change. physics_get with settings shows the values.");
            if (changes.Count > renamed)
                settings.WriteTo(file.Draft);
            if (renamed > 0)
                names.WriteTo(layerFile.Draft);
            StringBuilder lines = new();
            lines.AppendLine("Physics settings of the project:");
            foreach (string change in changes)
                lines.AppendLine(change);
            return ([file, layerFile], lines.ToString(), changes);
        }

        private static JsonNode Edit(MCPArguments arguments)
        {
            (SettingsFile[] files, _, List<string> changes) = Change(arguments);
            try
            {
                using IDisposable? group = AssetUndo.Group("Edit Physics Settings");
                foreach (SettingsFile file in files)
                    AssetUndo.File("Edit Physics Settings", file.Path, () => file.Apply());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new MCPException($"The project's settings couldn't be written: {e.Message}");
            }
            JsonObject result = Settings();
            result["changed"] = new JsonArray(changes.Select(c => (JsonNode)c).ToArray());
            return result;
        }

        // ------------------------------------------------------------
        // Values
        // ------------------------------------------------------------
        private static int Layer(JsonNode? node, LayerProjectSettings names)
        {
            string text = (JSONRPC.Text(node) ?? node?.ToJsonString() ?? string.Empty).Trim();
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int layer))
                return layer < PhysicsProjectSettings.LayerCount ? layer : throw new MCPException("a layer must be a number from 0 to 31 or a name.");
            int found = names.Find(text);
            return found >= 0 ? found
                : throw new MCPException($"there is no layer {SceneEditCommands.Quote(SceneEditCommands.Plain(text, "a layer"))}. Named layers: {string.Join(", ", names.Labels.Where(l => l.IsNamed).Select(l => l.Name))}.");
        }

        private static uint Mask(MCPArguments arguments) => arguments.Node("layers") is JsonArray layers
            ? layers.Aggregate(0u, (mask, layer) => mask | 1u << Layer(layer, LayerProjectSettings.Active))
            : Physics.AllLayers;

        private static float Positive(JsonNode node, string name)
        {
            double value = SceneEditCommands.Finite(node, name);
            return value > 0.0 ? (float)value : throw SceneEditCommands.Wrong(name, "more than 0");
        }

        private static Vector3 Vector(MCPArguments arguments, string name) =>
            SceneEditCommands.Vector(arguments.Node(name) ?? throw new MCPException($"{name} is missing."), name);

        private static string? MaterialName(string guid) => guid.Length == 0 ? null : ProjectService.Assets?.PathOf(guid) ?? guid + " (missing)";

        private static string Text(bool value) => value ? "true" : "false";

        private static JsonObject Reference(ActorID actor) => new() { ["id"] = actor.Value.ToString(), ["name"] = ActorTree.GetName(actor) };

        private static JsonArray Array(Vector3 v) => new(v.x, v.y, v.z);
    }
}
