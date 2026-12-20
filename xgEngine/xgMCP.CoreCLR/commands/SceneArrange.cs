// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // The arranging operations of scene_edit: align, distribute, grid and scatter. Check throws when the arguments are
    // wrong and returns what the operation would do.
    internal static class SceneArrange
    {
        private const int MaxActors = 1000;

        public static bool Is(string op) => op is "align" or "distribute" or "grid" or "scatter";

        public static string Check(string op, JsonObject operation, string names)
        {
            switch (op)
            {
                case "align":
                    string to = operation["to"] is JsonNode target ? Text(SceneEditCommands.Finite(target, "to")) : "the first one";
                    return $"Align {names} on {Axis(operation)}, {Edge(operation)} to {to}";
                case "distribute":
                    return $"Distribute {names} along {Axis(operation)}{(operation["gap"] is JsonNode gap ? " with a gap of " + Text(SceneEditCommands.Finite(gap, "gap")) : " evenly")}";
                case "grid":
                    (double x, double z) = Spacing(operation);
                    return $"Place {names} in a grid of {Columns(operation)} column(s), {Text(x)} by {Text(z)} apart"
                        + (operation["origin"] is JsonNode origin ? " from " + SceneEditCommands.Show(SceneEditCommands.Vector(origin, "origin")) : string.Empty);
                default:
                    (Vector3 min, Vector3 max) = Box(operation);
                    return $"Scatter {names} between {SceneEditCommands.Show(min)} and {SceneEditCommands.Show(max)}, {Text(Apart(operation))} or more apart, seed {Seed(operation)}"
                        + (Flag(operation, "turn") ? ", turned randomly" : string.Empty) + (Flag(operation, "drop") ? ", dropped onto what is below" : string.Empty);
            }
        }

        public static void Apply(string op, JsonObject operation, List<ActorID> actors)
        {
            CheckActors(actors);
            switch (op)
            {
                case "align":
                case "distribute":
                    int axis = "xyz".IndexOf(Axis(operation), StringComparison.Ordinal);
                    SceneQuery query = new();
                    List<(double Min, double Max)> spans = actors.Select(a => Span(query, a, axis)).ToList();
                    double[] offsets;
                    if (op == "align")
                    {
                        double edge = Edge(operation) switch { "min" => 0.0, "max" => 1.0, _ => 0.5 };
                        double target = operation["to"] is JsonNode to ? SceneEditCommands.Finite(to, "to") : spans[0].Min + (spans[0].Max - spans[0].Min) * edge;
                        offsets = Arrange.Align(spans, edge, target);
                    }
                    else
                    {
                        offsets = Arrange.Distribute(spans, operation["gap"] is JsonNode gap ? SceneEditCommands.Finite(gap, "gap") : null);
                    }
                    for (int i = 0; i < actors.Count; i++)
                        Move(actors[i], axis, offsets[i]);
                    break;
                case "grid":
                    Vector3 origin = operation["origin"] is JsonNode first ? SceneEditCommands.Vector(first, "origin") : Transform.Of(actors[0]).Position;
                    (double stepX, double stepZ) = Spacing(operation);
                    (double X, double Z)[] cells = Arrange.Grid(actors.Count, Columns(operation), stepX, stepZ);
                    for (int i = 0; i < actors.Count; i++)
                        Transform.Of(actors[i]).Position = new Vector3(origin.x + (float)cells[i].X, origin.y, origin.z + (float)cells[i].Z);
                    break;
                default:
                    (Vector3 min, Vector3 max) = Box(operation);
                    double apart = Apart(operation);
                    bool turn = Flag(operation, "turn");
                    (double X, double Y, double Z, double Turn)[] points = Arrange.Scatter(actors.Count, [min.x, min.y, min.z], [max.x, max.y, max.z], apart, Seed(operation))
                        ?? throw new MCPException($"{actors.Count} actors don't fit {Text(apart)} apart in that box. Nothing was moved.");
                    for (int i = 0; i < actors.Count; i++)
                    {
                        Transform transform = Transform.Of(actors[i]);
                        transform.Position = new Vector3((float)points[i].X, (float)points[i].Y, (float)points[i].Z);
                        if (turn)
                            transform.Rotation = Transform.FromEuler(new Vector3(0.0f, (float)points[i].Turn, 0.0f));
                    }
                    if (Flag(operation, "drop"))
                        foreach (ActorID actor in actors)
                            SceneEditCommands.Drop(actor);
                    break;
            }
        }

        private static void CheckActors(List<ActorID> actors)
        {
            if (actors.Count > MaxActors)
                throw new MCPException($"up to {MaxActors} actors can be arranged at once.");
            HashSet<ulong> all = new();
            foreach (ActorID actor in actors)
            {
                if (!all.Add(actor.Value))
                    throw new MCPException($"{ActorTree.GetName(actor)} is listed twice.");
                if (!Transform.Exists(actor))
                    throw new MCPException($"{ActorTree.GetName(actor)} has no Transform.");
            }
            foreach (ActorID actor in actors)
                for (ActorID? parent = ActorTree.GetParent(actor); parent is { } p && p.Value != 0; parent = ActorTree.GetParent(p))
                    if (all.Contains(p.Value))
                        throw new MCPException($"{ActorTree.GetName(actor)} is under {ActorTree.GetName(p)}, which is also listed.");
        }

        private static (double Min, double Max) Span(SceneQuery query, ActorID actor, int axis)
        {
            if (query.TryGetBounds(actor, true, out WorldBounds bounds))
                return (Part(bounds.Min, axis), Part(bounds.Max, axis));
            double position = Part(Transform.Of(actor).Position, axis);
            return (position, position);
        }

        private static float Part(Vector3 v, int axis) => axis switch { 0 => v.x, 1 => v.y, _ => v.z };

        private static void Move(ActorID actor, int axis, double offset)
        {
            if (offset == 0.0)
                return;
            Transform transform = Transform.Of(actor);
            Vector3 position = transform.Position;
            float by = (float)offset;
            transform.Position = new Vector3(position.x + (axis == 0 ? by : 0.0f), position.y + (axis == 1 ? by : 0.0f), position.z + (axis == 2 ? by : 0.0f));
        }

        private static string Axis(JsonObject operation)
        {
            string axis = SceneEditCommands.Required(operation, "axis").ToLowerInvariant();
            return axis is "x" or "y" or "z" ? axis : throw SceneEditCommands.Wrong("axis", "x, y or z");
        }

        private static string Edge(JsonObject operation)
        {
            string edge = operation["edge"] is null ? "center" : SceneEditCommands.Required(operation, "edge");
            return edge is "min" or "center" or "max" ? edge : throw SceneEditCommands.Wrong("edge", "min, center or max");
        }

        private static int Columns(JsonObject operation) => SceneEditCommands.Whole(operation["columns"], "columns", 1, MaxActors);

        private static (double X, double Z) Spacing(JsonObject operation) =>
            operation["spacing"] is JsonArray { Count: 2 } spacing
                ? (SceneEditCommands.Finite(spacing[0], "spacing"), SceneEditCommands.Finite(spacing[1], "spacing"))
                : throw SceneEditCommands.Wrong("spacing", "[x,z]");

        private static (Vector3 Min, Vector3 Max) Box(JsonObject operation)
        {
            Vector3 min = SceneEditCommands.Vector(operation["min"] ?? throw new MCPException("min is missing."), "min");
            Vector3 max = SceneEditCommands.Vector(operation["max"] ?? throw new MCPException("max is missing."), "max");
            return min.x <= max.x && min.y <= max.y && min.z <= max.z ? (min, max) : throw new MCPException("min must not be larger than max.");
        }

        private static double Apart(JsonObject operation)
        {
            double spacing = operation["spacing"] is JsonNode node ? SceneEditCommands.Finite(node, "spacing") : 0.0;
            return spacing >= 0.0 ? spacing : throw SceneEditCommands.Wrong("spacing", "0 or more");
        }

        private static int Seed(JsonObject operation) => operation["seed"] is JsonNode seed ? SceneEditCommands.Whole(seed, "seed", 0, int.MaxValue) : 1;

        private static bool Flag(JsonObject operation, string key) => operation[key] switch
        {
            null => false,
            JsonValue value when value.TryGetValue(out bool flag) => flag,
            _ => throw SceneEditCommands.Wrong(key, "true or false"),
        };

        private static string Text(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
