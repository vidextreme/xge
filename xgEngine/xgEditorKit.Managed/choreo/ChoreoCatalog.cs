// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // A value or slot of a Step or condition, from ChoreoBridge.Catalog.
    public sealed class ChoreoParamDesc
    {
        public string Name = string.Empty;
        public string Label = string.Empty;
        // The full type name, and the Blackboard type that can feed it.
        public string Type = string.Empty;
        public string ValueType = string.Empty;
        public bool IsSlot;
        public string SlotType = string.Empty;
        // It names an element of a UI Document.
        public bool IsElement => Type.StartsWith("xg.ui.UIElementRef", StringComparison.Ordinal);
        // {type, value}
        public JsonNode? Default;
        public string[] Former = Array.Empty<string>();
    }

    // A Step class, a [Step] function or a condition.
    public sealed class ChoreoStepDesc
    {
        public string Key = string.Empty;
        public string Title = string.Empty;
        public string Category = string.Empty;
        public string Note = string.Empty;
        public string Tooltip = string.Empty;
        public string Icon = string.Empty;
        public bool Preview;
        public float Duration;
        public bool GivesActor;
        public bool IsFunction;
        public bool UsesSlot;
        public bool SendsSignals;
        // The component type its slot must have; empty for any actor.
        public string SlotType = string.Empty;
        public string[] Former = Array.Empty<string>();
        public List<ChoreoParamDesc> Params = new();

        public ChoreoParamDesc? Param(string name) => Params.Find(p => p.Name == name) ?? Params.Find(p => p.Former.Contains(name));
    }

    public sealed class ChoreoSignalsDesc
    {
        public string Key = string.Empty;
        public string Name = string.Empty;
        public string[] Former = Array.Empty<string>();
        public List<(string Name, string[] Former)> Values = new();

        public string? Current(string value) =>
            Values.Any(v => v.Name == value) ? value : Values.Where(v => v.Former.Contains(value)).Select(v => v.Name).FirstOrDefault();
    }

    // The Steps, conditions and signal enums of the scripts that are loaded.
    public sealed class ChoreoCatalog
    {
        private readonly Dictionary<string, ChoreoStepDesc> _steps = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ChoreoStepDesc> _conditions = new(StringComparer.Ordinal);

        public List<ChoreoStepDesc> Steps { get; } = new();
        public List<ChoreoStepDesc> Conditions { get; } = new();
        public List<ChoreoSignalsDesc> Signals { get; } = new();
        public List<string> Problems { get; } = new();

        public ChoreoStepDesc? Step(string key) => _steps.GetValueOrDefault(key);
        public ChoreoStepDesc? Condition(string key) => _conditions.GetValueOrDefault(key);
        public ChoreoSignalsDesc? SignalEnum(string key) => key.Length == 0 ? null : Signals.Find(s => s.Key == key) ?? Signals.Find(s => s.Former.Any(f => SameName(f, key)));

        // "Full.Name, Assembly" -> "Name".
        public static string ShortName(string key)
        {
            string name = key.Split(',')[0];
            return name[(name.LastIndexOfAny(['.', '+']) + 1)..];
        }

        private static bool SameName(string former, string key) => former == key || former == key.Split(',')[0];

        public static ChoreoCatalog Parse(string json)
        {
            ChoreoCatalog catalog = new();
            if (JsonNode.Parse(json) is not JsonObject root)
                return catalog;
            Read(root["steps"], catalog.Steps, catalog._steps);
            Read(root["conditions"], catalog.Conditions, catalog._conditions);
            foreach (JsonObject signals in Objects(root["signals"]))
            {
                ChoreoSignalsDesc desc = new() { Key = Text(signals, "key"), Name = Text(signals, "name"), Former = Texts(signals["former"]) };
                foreach (JsonObject value in Objects(signals["values"]))
                    desc.Values.Add((Text(value, "name"), Texts(value["former"])));
                catalog.Signals.Add(desc);
            }
            catalog.Problems.AddRange(Texts(root["problems"]));
            return catalog;
        }

        private static void Read(JsonNode? list, List<ChoreoStepDesc> into, Dictionary<string, ChoreoStepDesc> byKey)
        {
            foreach (JsonObject step in Objects(list))
            {
                ChoreoStepDesc desc = new()
                {
                    Key = Text(step, "key"),
                    Title = Text(step, "title"),
                    Category = Text(step, "category"),
                    Note = Text(step, "note"),
                    Tooltip = Text(step, "tooltip"),
                    Icon = Text(step, "icon"),
                    Preview = Flag(step, "preview"),
                    Duration = step["duration"] is JsonValue duration ? JSONNumber.ReadSingle(duration) : 0.0f,
                    GivesActor = Flag(step, "givesActor"),
                    IsFunction = Flag(step, "function"),
                    UsesSlot = Flag(step, "usesSlot"),
                    SendsSignals = Flag(step, "sendsSignals"),
                    SlotType = Text(step, "slotType"),
                    Former = Texts(step["former"]),
                };
                foreach (JsonObject param in Objects(step["params"]))
                    desc.Params.Add(new ChoreoParamDesc
                    {
                        Name = Text(param, "name"),
                        Label = Text(param, "label"),
                        Type = Text(param, "type"),
                        ValueType = Text(param, "valueType"),
                        IsSlot = Flag(param, "slot"),
                        SlotType = Text(param, "slotType"),
                        Default = param["default"]?.DeepClone(),
                        Former = Texts(param["former"]),
                    });
                into.Add(desc);
                byKey[desc.Key] = desc;
            }
            foreach (ChoreoStepDesc desc in into)
                foreach (string former in desc.Former)
                    byKey.TryAdd(former, desc);
        }

        private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
        private static string Text(JsonObject json, string key) => json[key] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
        private static bool Flag(JsonObject json, string key) => json[key] is JsonValue value && value.TryGetValue(out bool flag) && flag;
        private static string[] Texts(JsonNode? node) => (node as JsonArray)?.Select(n => n?.GetValue<string>() ?? string.Empty).ToArray() ?? Array.Empty<string>();
    }
}
