// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // input_get, and the bindings of control profiles in the terms asset_edit and asset_find use.
    internal static class InputCommands
    {
        private static readonly string[] _bindingKeys = ["path", "parts", "name", "scheme", "interaction", "threshold", "processors"];

        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("input_get",
                "What control profiles (.xcc) are made of. A script declares an enum marked [Controls]; a profile binds its members to keys, buttons and sticks. asset_edit creates and changes profiles, asset_find shows one.",
                CommandKind.Read, MCPTool.Arguments(
                    ("action", "string",
                        "enums: the project's control enums with their members, default bindings and profiles. " +
                        "paths: the device paths a binding can use. " +
                        "options: schemes, interactions, processors, composite parts and shortcuts."),
                    ("filter", "string", "enums, paths: only those containing this text, like Gamepad or Stick."),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many results at most (default 100, up to 500).")),
                Get));
        }

        private static JsonNode Get(MCPArguments arguments)
        {
            string filter = arguments.Text("filter") ?? string.Empty;
            int offset = arguments.Range("offset", 0, 0, int.MaxValue), limit = arguments.Range("limit", 100, 1, 500);
            switch (arguments.Text("action"))
            {
                case "enums":
                    Dictionary<string, List<string>> profiles = Profiles();
                    return MCPPage.Of("enums", ControlEnums.Marked.Where(e => e.FullName.Contains(filter, StringComparison.OrdinalIgnoreCase)).Select(e => (JsonNode)new JsonObject
                    {
                        ["enum"] = e.FullName,
                        ["controls"] = new JsonArray(e.Members.Select(m => (JsonNode)new JsonObject { ["name"] = m.Name, ["defaults"] = Strings(m.Defaults) }).ToArray()),
                        ["profiles"] = Strings(profiles.GetValueOrDefault(e.FullName) ?? new()),
                    }).ToList(), offset, limit);
                case "paths":
                    return MCPPage.Of("paths", ControlPath.All().Distinct().Where(p => p.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        .Select(p => (JsonNode)new JsonObject { ["path"] = p, ["type"] = ControlPath.InferType(p).ToString() }).ToList(), offset, limit);
                case "options":
                    return new JsonObject
                    {
                        ["schemes"] = Strings(Enum.GetNames<ControlScheme>()),
                        ["interactions"] = Strings(Enum.GetNames<ControlInteraction>()),
                        ["processors"] = Strings(ControlBindingRuntime.ProcessorNames),
                        ["processorExample"] = "Deadzone(0.2),Scale(2),InvertY",
                        ["parts"] = new JsonObject { ["2D"] = Strings(ControlPath.Composite2DParts), ["1D"] = Strings(ControlPath.Composite1DParts) },
                        ["shortcuts"] = Strings(["Composite/WASD", "Composite/Arrows", "Composite/Dpad"]),
                    };
                default:
                    throw new MCPException("Unknown action. Expected: enums, paths or options.");
            }
        }

        // The project's profiles by enum name; unreadable ones are left out.
        private static Dictionary<string, List<string>> Profiles()
        {
            Dictionary<string, List<string>> profiles = new(StringComparer.Ordinal);
            AssetDatabase assets = ProjectService.Assets ?? throw new MCPException("No project is open.");
            foreach (AssetEntry entry in assets.Index.Entries.Where(e => !e.IsFolder && ControlProfileAsset.IsControlProfile(e.RelPath)))
            {
                try
                {
                    string name = ControlProfileAsset.Read(assets.FullPath(entry.RelPath)).Data.EnumName;
                    if (!profiles.TryGetValue(name, out List<string>? paths))
                        profiles[name] = paths = new();
                    paths.Add(entry.RelPath);
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                }
            }
            return profiles;
        }

        public static ControlEnumInfo EnumOf(JsonObject operation)
        {
            string name = SceneEditCommands.Required(operation, "enum");
            List<ControlEnumInfo> matches = ControlEnums.Marked.Where(e => e.FullName == name).ToList();
            if (matches.Count == 0)
                matches = ControlEnums.Marked.Where(e => e.Name == name).ToList();
            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new MCPException($"there is no enum {SceneEditCommands.Plain(name, "enum")} marked [Controls]. Enums: {string.Join(", ", ControlEnums.Marked.Select(e => e.FullName))}. A new one needs scripts_build first."),
                _ => throw new MCPException($"several enums are named {name}: {string.Join(", ", matches.Select(m => m.FullName))}."),
            };
        }

        // One controls operation on a profile's draft; returns what it changes.
        public static List<string> Edit(ControlProfileDriver driver, JsonObject operation)
        {
            List<string> changes = new();
            if (operation["enum"] is not null && EnumOf(operation) is { } controls && controls.FullName != driver.EnumName)
            {
                changes.Add($"enum = {controls.FullName} (was {driver.EnumName})");
                driver.ChangeEnum(controls);
            }
            if (driver.Enum is null && (operation["bindings"] is not null || operation["reset"] is not null))
                throw new MCPException($"the enum {driver.EnumName} isn't in the loaded scripts. Build them first, or pass enum.");
            foreach (string control in Names(operation, "reset"))
            {
                RequireKnown(driver, control);
                if (driver.DefaultsOf(control).Count == 0)
                    throw new MCPException($"{control} has no default bindings.");
                driver.ResetToDefaults(control);
                changes.Add($"{control} = its defaults ({Describe(driver.Entry(control))})");
            }
            if (operation["bindings"] is JsonNode bindings)
            {
                if (bindings is not JsonObject map)
                    throw SceneEditCommands.Wrong("bindings", "an object of control: [bindings]");
                foreach ((string control, JsonNode? list) in map)
                {
                    RequireKnown(driver, control);
                    if (list is not JsonArray items)
                        throw SceneEditCommands.Wrong(control, "a list of bindings");
                    List<ControlBinding> parsed = items.Select(i => Parse(i, control)).ToList();
                    string old = Describe(driver.Entry(control));
                    while (driver.Entry(control) is { Bindings.Count: > 0 })
                        driver.RemoveBinding(control, 0);
                    foreach (ControlBinding binding in parsed)
                        driver.AddBinding(control, binding);
                    changes.Add($"{control} = {Describe(driver.Entry(control))} (was {old})");
                }
            }
            foreach (string control in Names(operation, "remove"))
            {
                if (driver.Enum is null || !driver.IsOrphan(control) || driver.Entry(control) is null)
                    throw new MCPException($"{SceneEditCommands.Plain(control, "a control")} can't be removed. Only controls the enum no longer has can.");
                driver.RemoveControl(control);
                changes.Add($"remove {control}");
            }
            return changes;
        }

        public static void AddDetails(JsonObject result, ControlProfileDriver driver)
        {
            JsonArray controls = new();
            foreach (string name in driver.ControlNames())
            {
                JsonObject row = new() { ["name"] = name, ["bindings"] = new JsonArray((driver.Entry(name)?.Bindings ?? new()).Select(b => (JsonNode)ToJSON(b)).ToArray()) };
                if (driver.IsOrphan(name))
                    row["notInEnum"] = true;
                controls.Add((JsonNode)row);
            }
            result["enum"] = driver.EnumName;
            result["enumLoaded"] = driver.Enum is not null;
            result["controls"] = controls;
            if (driver.Problems() is { Count: > 0 } problems)
                result["problems"] = Strings(problems);
        }

        private static ControlBinding Parse(JsonNode? node, string control)
        {
            if (JSONRPC.Text(node) is string shortcut)
                return Valid(ControlBinding.FromPath(shortcut.Trim()), control);
            if (node is not JsonObject json)
                throw SceneEditCommands.Wrong($"a binding of {control}", "a path or an object");
            foreach ((string key, JsonNode? _) in json)
                if (!_bindingKeys.Contains(key))
                    throw new MCPException($"a binding has no {SceneEditCommands.Plain(key, "key")}. Expected: {string.Join(", ", _bindingKeys)}.");
            if (json["path"] is null == json["parts"] is null)
                throw new MCPException($"a binding of {control} needs either path or parts.");
            ControlBinding binding = json["parts"] is JsonNode parts ? Composite(parts) : ControlBinding.FromPath(SceneEditCommands.Required(json, "path"));
            if (json["name"] is not null)
                binding.Name = SceneEditCommands.Plain(SceneEditCommands.Required(json, "name"), "name");
            if (json["scheme"] is not null)
                binding.Scheme = Choice<ControlScheme>(json, "scheme");
            if (json["interaction"] is not null)
                binding.Interaction = Choice<ControlInteraction>(json, "interaction");
            if (json["threshold"] is JsonNode threshold)
            {
                double value = SceneEditCommands.Finite(threshold, "threshold");
                binding.Threshold = value is >= 0.0 and <= 1.0 ? (float)value : throw SceneEditCommands.Wrong("threshold", "between 0 and 1");
            }
            if (json["processors"] is JsonNode processors)
                binding.Processors = SceneEditCommands.Plain(JSONRPC.Text(processors) ?? throw SceneEditCommands.Wrong("processors", "text"), "processors").Trim();
            return Valid(binding, control);
        }

        private static ControlBinding Composite(JsonNode node)
        {
            if (node is not JsonObject { Count: > 0 } parts)
                throw SceneEditCommands.Wrong("parts", "an object like {up, down, left, right} or {negative, positive}");
            bool twoD = !parts.Any(p => ControlPath.Composite1DParts.Contains(p.Key, StringComparer.OrdinalIgnoreCase));
            string[] names = twoD ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
            foreach ((string key, JsonNode? _) in parts)
                if (!names.Contains(key, StringComparer.OrdinalIgnoreCase))
                    throw new MCPException($"there is no part {SceneEditCommands.Plain(key, "a part")}. Expected: {string.Join(", ", names).ToLowerInvariant()}.");
            ControlBinding binding = new()
            {
                Type = twoD ? ControlBindingType.Composite2D : ControlBindingType.Composite1D,
                Parts = names.Select(n => parts.Where(p => p.Key.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(p => JSONRPC.Text(p.Value)?.Trim()).FirstOrDefault() ?? string.Empty).ToArray(),
            };
            List<ControlScheme> schemes = binding.Parts.Where(p => p.Length > 0).Select(ControlBinding.SchemeOf).Distinct().ToList();
            if (schemes.Count == 1)
                binding.Scheme = schemes[0];
            return binding;
        }

        private static ControlBinding Valid(ControlBinding binding, string control)
        {
            string[] paths = binding.IsComposite ? binding.Parts.Where(p => p.Length > 0).ToArray() : [binding.Path];
            if (paths.Length == 0)
                throw new MCPException($"a binding of {control} has no paths.");
            foreach (string path in paths)
                if (!ControlPath.TryParse(path, out _))
                    throw new MCPException($"{SceneEditCommands.Quote(SceneEditCommands.Plain(path, "a path"))} isn't a control path. input_get with paths lists them.");
            return ControlBindingRuntime.ValidateProcessors(binding.Processors) is string error ? throw new MCPException(error + ".") : binding;
        }

        private static T Choice<T>(JsonObject json, string key) where T : struct, Enum
        {
            string text = SceneEditCommands.Required(json, key);
            string? name = Enum.GetNames<T>().FirstOrDefault(n => n.Equals(text, StringComparison.OrdinalIgnoreCase));
            return name is not null ? Enum.Parse<T>(name) : throw SceneEditCommands.Wrong(key, string.Join(", ", Enum.GetNames<T>()));
        }

        private static void RequireKnown(ControlProfileDriver driver, string control)
        {
            if (driver.Enum!.Members.All(m => m.Name != control))
                throw new MCPException($"{driver.Enum.Name} has no control {SceneEditCommands.Plain(control, "a control")}. Controls: {string.Join(", ", driver.Enum.Members.Select(m => m.Name))}.");
        }

        private static List<string> Names(JsonObject operation, string key) => operation[key] switch
        {
            null => new(),
            JsonArray list => list.Select(n => JSONRPC.Text(n) ?? throw SceneEditCommands.Wrong(key, "a list of control names")).ToList(),
            _ => throw SceneEditCommands.Wrong(key, "a list of control names"),
        };

        private static string Describe(ControlEntry? entry) =>
            entry is not { Bindings.Count: > 0 } ? "nothing" : string.Join(" + ", entry.Bindings.Select(b => (b.IsComposite ? string.Join("/", b.Parts.Select(p => p[(p.IndexOf('/') + 1)..])) : b.Path)
                + (b.Interaction != ControlInteraction.Default ? $" ({b.Interaction})" : string.Empty) + (b.Processors.Length > 0 ? $" [{b.Processors}]" : string.Empty)));

        private static JsonObject ToJSON(ControlBinding binding)
        {
            JsonObject json = new();
            if (binding.IsComposite)
            {
                string[] names = binding.Type == ControlBindingType.Composite2D ? ControlPath.Composite2DParts : ControlPath.Composite1DParts;
                JsonObject parts = new();
                for (int i = 0; i < names.Length && i < binding.Parts.Length; i++)
                    parts[names[i].ToLowerInvariant()] = binding.Parts[i];
                json["parts"] = parts;
                if (binding.Name.Length > 0)
                    json["name"] = binding.Name;
            }
            else
            {
                json["path"] = binding.Path;
            }
            json["scheme"] = binding.Scheme.ToString();
            if (binding.Interaction != ControlInteraction.Default)
                json["interaction"] = binding.Interaction.ToString();
            if (binding.Threshold > 0.0f)
                json["threshold"] = JSONNumber.Write(binding.Threshold);
            if (binding.Processors.Length > 0)
                json["processors"] = binding.Processors;
            return json;
        }

        private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)v).ToArray());
    }
}
