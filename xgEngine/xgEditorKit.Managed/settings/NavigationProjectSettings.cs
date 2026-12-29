// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;

namespace xg.editor
{
    public sealed class NavAgentTypeSettings
    {
        // Kept by Nav Surfaces and Nav Agents, so a type can be renamed.
        public int Id;
        public string Name = string.Empty;
        public float Radius = 0.4f;
        public float Height = 1.8f;
        public float StepHeight = 0.35f;
        public float MaxSlope = 45.0f;
    }

    public sealed class NavAreaSettings
    {
        public int Id;
        public string Name = string.Empty;
        // "#rrggbb"
        public string Color = "#8f6fd8";
        public float Cost = 1.0f;
    }

    // The project's navigation settings (ProjectSettings/Navigation.json): the agent types navmeshes are baked for and the
    // areas with their costs. The editor applies them while a project is open; a player gets them from GameSettings.xgs, or
    // from a config's "NavigationSettings" table.
    public sealed class NavigationProjectSettings
    {
        public const string Id = "Navigation";
        public const string AgentTypesKey = "agentTypes";
        public const string AreasKey = "areas";
        public const int MaxAgentTypes = 32;
        public const int MaxAreas = 16;
        public const int NotWalkable = 1;
        // Walkable, Not Walkable and Jump are always there.
        public const int BuiltInAreas = 3;

        public readonly List<NavAgentTypeSettings> AgentTypes = new() { new NavAgentTypeSettings { Name = "Humanoid" } };
        public readonly List<NavAreaSettings> Areas = new()
        {
            new NavAreaSettings { Id = 0, Name = "Walkable", Color = "#4c9be8" },
            new NavAreaSettings { Id = NotWalkable, Name = "Not Walkable", Color = "#6a6a6a" },
            new NavAreaSettings { Id = 2, Name = "Jump", Color = "#e8a24c", Cost = 2.0f },
        };

        // The open project's settings (the editor's NavigationRuntime keeps it current).
        public static NavigationProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public NavAgentTypeSettings? AgentType(uint id) => AgentTypes.FirstOrDefault(t => t.Id == id);
        public NavAreaSettings? Area(uint id) => Areas.FirstOrDefault(a => a.Id == id);
        public string AgentTypeName(uint id) => AgentType(id)?.Name ?? $"Agent Type {id}";
        public string AreaName(uint id) => Area(id)?.Name ?? $"Area {id}";

        // The lowest ID that no type or area has, -1 when all are taken.
        public int FreeAgentTypeId() => Free(MaxAgentTypes, AgentTypes.Select(t => t.Id));
        public int FreeAreaId() => Free(MaxAreas, Areas.Select(a => a.Id));

        public static string? NameProblem(string name, IEnumerable<string> taken) =>
            name.Trim().Length == 0 ? "Enter a name." : taken.Any(t => t.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ? "This name is already used." : null;

        public static string? Problem(NavAgentTypeSettings type) =>
            type.Radius <= 0.0f ? $"{type.Name}: Radius must be above 0."
            : type.Height <= 0.0f ? $"{type.Name}: Height must be above 0."
            : type.StepHeight >= type.Height ? $"{type.Name}: Step must be lower than Height."
            : type.StepHeight < 0.0f ? $"{type.Name}: Step can't be below 0."
            : type.MaxSlope is < 0.0f or > 89.0f ? $"{type.Name}: Slope must be between 0 and 89." : null;

        public static string? Problem(NavAreaSettings area) =>
            area.Id != NotWalkable && area.Cost < 1.0f ? $"{area.Name}: Cost must be 1 or more." : null;

        public static NavigationProjectSettings FromJSON(JsonObject? root)
        {
            NavigationProjectSettings settings = new();
            if (root?[AgentTypesKey] is JsonArray types)
            {
                List<NavAgentTypeSettings> read = new();
                foreach (JsonObject type in types.OfType<JsonObject>())
                {
                    NavAgentTypeSettings standard = new();
                    int id = (int)Number(type["id"], -1.0f);
                    if (id is < 0 or >= MaxAgentTypes || read.Any(t => t.Id == id))
                        continue;
                    read.Add(new NavAgentTypeSettings
                    {
                        Id = id,
                        Name = Text(type["name"]) is { Length: > 0 } name ? name : $"Agent Type {id}",
                        Radius = Math.Max(Number(type["radius"], standard.Radius), 0.01f),
                        Height = Math.Max(Number(type["height"], standard.Height), 0.01f),
                        StepHeight = Math.Max(Number(type["stepHeight"], standard.StepHeight), 0.0f),
                        MaxSlope = Math.Clamp(Number(type["maxSlope"], standard.MaxSlope), 0.0f, 89.0f),
                    });
                }
                if (read.Count > 0)
                {
                    settings.AgentTypes.Clear();
                    settings.AgentTypes.AddRange(read);
                }
            }
            if (root?[AreasKey] is JsonArray areas)
                foreach (JsonObject area in areas.OfType<JsonObject>())
                {
                    int id = (int)Number(area["id"], -1.0f);
                    if (id is < 0 or >= MaxAreas)
                        continue;
                    NavAreaSettings? target = settings.Areas.FirstOrDefault(a => a.Id == id);
                    if (target is null)
                        settings.Areas.Add(target = new NavAreaSettings { Id = id, Name = $"Area {id}" });
                    if (id >= BuiltInAreas && Text(area["name"]) is { Length: > 0 } name)
                        target.Name = name;
                    if (Text(area["color"]) is { } color && TryColor(color, out _))
                        target.Color = color;
                    target.Cost = Math.Max(Number(area["cost"], target.Cost), 1.0f);
                }
            settings.Areas.Sort((a, b) => a.Id.CompareTo(b.Id));
            return settings;
        }

        // Writes both lists into root; keys it doesn't own stay.
        public void WriteTo(JsonObject root)
        {
            root[AgentTypesKey] = new JsonArray(AgentTypes.Select(t => (JsonNode?)new JsonObject
            {
                ["id"] = t.Id,
                ["name"] = t.Name,
                ["radius"] = Rounded(t.Radius),
                ["height"] = Rounded(t.Height),
                ["stepHeight"] = Rounded(t.StepHeight),
                ["maxSlope"] = Rounded(t.MaxSlope),
            }).ToArray());
            root[AreasKey] = new JsonArray(Areas.Select(a => (JsonNode?)new JsonObject
            {
                ["id"] = a.Id,
                ["name"] = a.Name,
                ["color"] = a.Color,
                ["cost"] = Rounded(a.Cost),
            }).ToArray());
        }

        public JsonObject ToConfigTable()
        {
            JsonObject table = new();
            WriteTo(table);
            return table;
        }

        public static bool TryColor(string text, out uint rgb)
        {
            rgb = 0;
            return text.Length == 7 && text[0] == '#' && uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
        }

        private static int Free(int count, IEnumerable<int> taken)
        {
            HashSet<int> ids = taken.ToHashSet();
            for (int i = 0; i < count; i++)
                if (!ids.Contains(i))
                    return i;
            return -1;
        }

        private static double Rounded(float value) => Math.Round((double)value, 4);

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        private static float Number(JsonNode? node, float fallback)
        {
            try
            {
                return node is JsonValue && double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
                    ? (float)Math.Clamp(number, -1.0e6, 1.0e6) : fallback;
            }
            catch (InvalidOperationException)
            {
                return fallback;
            }
        }
    }
}
