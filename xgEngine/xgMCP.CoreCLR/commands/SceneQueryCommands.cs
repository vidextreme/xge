// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // scene_query.
    internal static class SceneQueryCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("scene_query",
                "Sizes and space in the open scene, in world units. Works with the boxes of models, not their triangles.",
                CommandKind.Read, MCPTool.Arguments(
                    ("action", "string",
                        "bounds: the box around an actor and its children, or around every actor of the scene. " +
                        "overlaps: what an actor (with its children) or the box min..max runs into; touching doesn't count. " +
                        "raycast: what a ray from origin along direction hits, nearest first. " +
                        "ground: the highest surface below origin. " +
                        "asset: the size of a model, before placing it."),
                    ("actor", "string", "bounds, overlaps: an actor id or sceneId."),
                    ("asset", "string", "asset: path or GUID of a model."),
                    ("min", "array", "overlaps: [x,y,z]."),
                    ("max", "array", "overlaps: [x,y,z]."),
                    ("origin", "array", "raycast, ground: [x,y,z]."),
                    ("direction", "array", "raycast: [x,y,z]."),
                    ("distance", "number", "raycast: the longest distance (default 10000)."),
                    ("offset", "integer", "bounds: where to start (default 0)."),
                    ("limit", "integer", "How many results at most (default 100, up to 500).")),
                Run));
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            int limit = arguments.Range("limit", 100, 1, 500);
            string action = arguments.Text("action") ?? string.Empty;
            if (action == "asset")
                return AssetSize(arguments);
            if (action is not ("bounds" or "overlaps" or "raycast" or "ground"))
                throw new MCPException("Unknown action. Expected: bounds, overlaps, raycast, ground or asset.");
            SceneQuery query = new();
            switch (action)
            {
                case "bounds" when arguments.Text("actor") is string one:
                    ActorID actor = SceneReadCommands.Resolve(one);
                    return Row(query, actor) ?? throw new MCPException(query.Unknown.Contains(actor.Value)
                        ? $"The model of {ActorTree.GetName(actor)} isn't available, so its size is unknown."
                        : $"{ActorTree.GetName(actor)} and its children draw nothing, so they have no bounds.");
                case "bounds":
                    List<JsonNode> rows = new();
                    WorldBounds? all = null;
                    foreach (ActorID member in SceneManager.Scenes.SelectMany(s => s.Members.Keys).Select(id => new ActorID(id)))
                    {
                        if (Row(query, member) is not { } row)
                            continue;
                        rows.Add(row);
                        if (query.TryGetBounds(member, true, out WorldBounds bounds))
                            all = all?.Union(bounds) ?? bounds;
                    }
                    JsonObject page = MCPPage.Of("actors", rows, arguments.Range("offset", 0, 0, int.MaxValue), limit);
                    if (all is { } total)
                        page["scene"] = Box(total);
                    AddUnknown(page, query);
                    return page;
                case "overlaps":
                    List<ActorID> found;
                    if (arguments.Text("actor") is string subject)
                    {
                        ActorID target = SceneReadCommands.Resolve(subject);
                        if (!query.TryGetBounds(target, true, out _))
                            throw new MCPException($"{ActorTree.GetName(target)} has no known bounds.");
                        found = query.Overlapping(target);
                    }
                    else
                    {
                        Vector3 min = Vector(arguments, "min");
                        Vector3 max = Vector(arguments, "max");
                        if (min.x > max.x || min.y > max.y || min.z > max.z)
                            throw new MCPException("min must not be larger than max.");
                        found = query.Overlapping([WorldBox.From(new WorldBounds(min, max))]);
                    }
                    JsonObject overlaps = MCPPage.Of("overlaps", found.Select(Reference).ToList(), 0, limit);
                    AddUnknown(overlaps, query);
                    return overlaps;
                default:
                    Vector3 origin = Vector(arguments, "origin");
                    Vector3 direction = action == "ground" ? new Vector3(0.0f, -1.0f, 0.0f) : Vector(arguments, "direction");
                    if (direction.x == 0.0f && direction.y == 0.0f && direction.z == 0.0f)
                        throw new MCPException("direction can't be zero.");
                    float distance = arguments.Node("distance") is JsonValue d && d.TryGetValue(out double value) && value > 0.0 ? (float)value : 10000.0f;
                    List<JsonNode> hits = query.Raycast(origin, direction, action == "ground" ? float.MaxValue : distance).Take(action == "ground" ? 1 : limit).Select(hit =>
                    {
                        JsonObject row = Reference(hit.Actor).AsObject();
                        row["point"] = Array(hit.Point);
                        row["normal"] = Array(hit.Normal);
                        row["distance"] = hit.Distance;
                        return (JsonNode)row;
                    }).ToList();
                    JsonObject result = MCPPage.Of("hits", hits, 0, limit);
                    AddUnknown(result, query);
                    return result;
            }
        }

        private static unsafe JsonNode AssetSize(MCPArguments arguments)
        {
            (string path, string guid) = SceneEditCommands.AssetGuid(arguments.Text("asset") ?? throw new MCPException("asset is missing."));
            if (AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) != AssetKind.Mesh)
                throw new MCPException($"{path} isn't a model.");
            uint type = Resources.FindType(Resources.ModelType);
            if (type != 0 && ResourceID.TryParse(guid, out ResourceID id))
            {
                using ResourceHandle handle = Resources.Acquire(type, id);
                if (handle.IsValid && Resources.Wait(handle) == ResourceState.Ready && Resources.GetModel(handle, out ModelInfo info))
                {
                    JsonObject result = Box(new WorldBounds(new Vector3(info.BoundsMin[0], info.BoundsMin[1], info.BoundsMin[2]),
                        new Vector3(info.BoundsMax[0], info.BoundsMax[1], info.BoundsMax[2])));
                    result["asset"] = path;
                    return result;
                }
            }
            throw new MCPException($"{path} isn't built or can't be loaded.");
        }

        private static JsonObject? Row(SceneQuery query, ActorID actor)
        {
            if (!query.TryGetBounds(actor, true, out WorldBounds bounds))
                return null;
            JsonObject row = Reference(actor).AsObject();
            foreach ((string key, JsonNode? value) in Box(bounds))
                row[key] = value?.DeepClone();
            return row;
        }

        internal static JsonObject Box(WorldBounds bounds) =>
            new() { ["min"] = Array(bounds.Min), ["max"] = Array(bounds.Max), ["size"] = Array(bounds.Size), ["center"] = Array(bounds.Center) };

        private static JsonNode Reference(ActorID actor) => new JsonObject { ["id"] = actor.Value.ToString(), ["name"] = ActorTree.GetName(actor) };

        private static JsonArray Array(Vector3 v) => new(v.x, v.y, v.z);

        private static void AddUnknown(JsonObject result, SceneQuery query)
        {
            if (query.Unknown.Count > 0)
                result["unknown"] = new JsonArray(query.Unknown.Take(50).Select(id => Reference(new ActorID(id))).ToArray());
        }

        private static Vector3 Vector(MCPArguments arguments, string name) =>
            SceneEditCommands.Vector(arguments.Node(name) ?? throw new MCPException($"{name} is missing."), name);
    }
}
