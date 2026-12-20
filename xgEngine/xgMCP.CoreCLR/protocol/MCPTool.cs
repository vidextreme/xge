// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    // What a command does, for permissions. The order matches MCPPermissions.
    public enum CommandKind
    {
        Read,
        SceneEdit,
        AssetEdit,
        RunTool,
        ScriptBuild,
        ModuleChange,
    }

    public sealed class MCPTool
    {
        public MCPTool(string name, string description, CommandKind kind, JsonObject schema, Func<MCPArguments, JsonNode> run)
        {
            Name = name;
            Description = description;
            Kind = kind;
            Schema = schema;
            Run = run;
        }

        public MCPTool(string name, string description, CommandKind kind, JsonObject schema, Func<MCPArguments, MCPWork> begin)
            : this(name, description, kind, schema, JsonNode (_) => throw new InvalidOperationException($"{name} takes several updates.")) => Begin = begin;

        public string Name { get; }
        public string Description { get; }
        public CommandKind Kind { get; }
        public JsonObject Schema { get; }
        public Func<MCPArguments, JsonNode> Run { get; }
        // Set for a command that takes several updates or returns an image; Run isn't used then.
        public Func<MCPArguments, MCPWork>? Begin { get; }
        // What the call would do, shown to the user when it needs approval. Throws MCPException when it can't work.
        public Func<MCPArguments, string>? Preview { get; init; }

        public JsonObject Describe() => new()
        {
            ["name"] = Name,
            ["description"] = Description,
            ["inputSchema"] = Schema.DeepClone(),
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = Kind == CommandKind.Read,
                ["destructiveHint"] = Kind != CommandKind.Read,
                ["openWorldHint"] = false,
            },
        };

        // An object schema from (name, type, description) entries; every argument is optional and no others are allowed.
        public static JsonObject Arguments(params (string Name, string Type, string Description)[] arguments)
        {
            JsonObject properties = new();
            foreach ((string name, string type, string description) in arguments)
                properties[name] = new JsonObject { ["type"] = type, ["description"] = description };
            return new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        }
    }

    // The arguments of one call, checked against the tool's schema.
    public sealed class MCPArguments
    {
        private readonly JsonObject _values;

        public MCPArguments(JsonObject? values, JsonObject schema)
        {
            _values = values ?? new JsonObject();
            JsonObject? properties = schema["properties"] as JsonObject;
            foreach ((string name, JsonNode? value) in _values)
            {
                if (properties is null || properties[name] is not JsonObject property)
                    throw new MCPException($"Unknown argument \"{name}\". Expected: {string.Join(", ", properties?.Select(p => p.Key) ?? [])}.");
                string type = JSONRPC.Text(property["type"]) ?? "string";
                if (value is not null && !Matches(value, type))
                    throw new MCPException($"Argument \"{name}\" must be of type {type}.");
            }
        }

        // Who makes the call; null outside a host.
        public MCPCaller? Caller { get; init; }

        // What the user approved (the tool's Preview then), or null when the call didn't ask.
        public string? Approved { get; init; }

        public JsonNode? Node(string name) => _values[name];

        public string? Text(string name)
        {
            string? text = JSONRPC.Text(_values[name]);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        public long Integer(string name, long fallback) =>
            _values[name] is JsonValue value && value.TryGetValue(out double number) ? (long)number : fallback;

        public int Range(string name, int fallback, int min, int max) => (int)Math.Clamp(Integer(name, fallback), min, max);

        public bool Flag(string name, bool fallback = false) =>
            _values[name] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;

        private static bool Matches(JsonNode value, string type) => value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => type == "string",
            System.Text.Json.JsonValueKind.Number => type == "number" || (type == "integer" && IsInteger(value)),
            System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => type == "boolean",
            System.Text.Json.JsonValueKind.Object => type == "object",
            System.Text.Json.JsonValueKind.Array => type == "array",
            _ => false,
        };

        private static bool IsInteger(JsonNode value) =>
            double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            && Math.Floor(number) == number && Math.Abs(number) < 9007199254740992.0;
    }

    // Long lists come in pages: as many items as fit the limit and the character budget, plus where to continue.
    public static class MCPPage
    {
        public const int MaxCharacters = 36000;

        public static JsonObject Of(string key, IReadOnlyList<JsonNode> items, int offset, int limit)
        {
            JsonArray page = new();
            int size = 0;
            int index = Math.Min(offset, items.Count);
            while (index < items.Count && page.Count < limit)
            {
                int length = items[index].ToJsonString(JSONRPC.Compact).Length + 1;
                if (page.Count > 0 && size + length > MaxCharacters)
                    break;
                size += length;
                page.Add(items[index].DeepClone());
                index++;
            }
            JsonObject result = new() { ["total"] = items.Count, [key] = page };
            if (index < items.Count)
                result["nextOffset"] = index;
            return result;
        }
    }
}
