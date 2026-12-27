// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // type_find and console_read.
    internal static class CodeCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("type_find",
                "Finds public types of the project's scripts, the editor and the SDK, or describes one with its members.",
                CommandKind.Read, MCPTool.Arguments(
                    ("type", "string", "Describe this type: full name, optionally with its assembly (\"Game.Health, MyGame.CoreCLR\")."),
                    ("text", "string", "Only full names containing this text."),
                    ("source", "string", "component (types Add Component lists), project, sdk (xgSharedKit, xgEditorKit, xgImUIKit), editor or all (default component). choreo lists the Steps, conditions and signal enums of Choreo Graphs with their fields. ui lists the element types of UI Documents with their properties and events; with text (a type's name) also what each property takes. With source ui, type names a component (or an item type): the values a binding can read and the methods an event can call."),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many at most (default 100, up to 500).")),
                FindTypes));
            host.Add(new MCPTool("console_read",
                "Reads the editor's Console, newest last. Pass the last sequence as after to read only what's new.",
                CommandKind.Read, MCPTool.Arguments(
                    ("after", "integer", "Only entries after this sequence number."),
                    ("level", "string", "Only this level: Info, Success, Warning, Critical or Error."),
                    ("source", "string", "Only entries from this source, for example Scenes or an actor."),
                    ("text", "string", "Only entries containing this text."),
                    ("stacks", "boolean", "Include stack traces (default false)."),
                    ("limit", "integer", "How many at most (default 50, up to 500).")),
                ReadConsole));
        }

        private static JsonNode FindTypes(MCPArguments arguments)
        {
            string source = arguments.Text("source")?.ToLowerInvariant() ?? "component";
            if (arguments.Text("type") is string wanted)
                return source == "ui" ? UIEdits.Bindable(wanted) : Describe(wanted);
            if (source == "choreo")
                return MCPPage.Of("types", ChoreoGraphEdits.Catalog(arguments.Text("text")), arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 100, 1, 500));
            if (source == "ui")
                return MCPPage.Of("types", UIEdits.Catalog(arguments.Text("text")), arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 100, 1, 500));
            if (source is not ("component" or "project" or "sdk" or "editor" or "all"))
                throw new MCPException($"Unknown source {source}. Expected: component, project, sdk, editor, choreo, ui or all.");
            string? text = arguments.Text("text");
            IEnumerable<Type> types = source == "component" ? ComponentCatalog.Types.Select(t => t.Type) : PublicTypes(source);
            List<JsonNode> found = types
                .Where(t => text is null || t.FullName!.Contains(text, StringComparison.OrdinalIgnoreCase))
                .Select(TypeBridge.KeyOf)
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(k => (JsonNode)k)
                .ToList();
            return MCPPage.Of("types", found, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 100, 1, 500));
        }

        private static IEnumerable<Type> PublicTypes(string source)
        {
            string project = ProjectService.Current?.Name ?? string.Empty;
            foreach (Assembly assembly in AssemblyLoadContext.All.SelectMany(c => c.Assemblies).ToArray())
            {
                string name = assembly.GetName().Name ?? string.Empty;
                string? kind = name is "xgSharedKit.Managed" or "xgEditorKit.Managed" or "xgImUIKit.Managed" ? "sdk"
                    : name == "xgEditor.CoreCLR" ? "editor"
                    : project.Length > 0 && (name == project + ".CoreCLR" || name == project + ".Editor") ? "project"
                    : null;
                if (kind is null || assembly.IsDynamic || (source != "all" && source != kind))
                    continue;
                Type[] types;
                try
                {
                    types = assembly.GetExportedTypes();
                }
                catch (Exception e) when (e is ReflectionTypeLoadException or FileNotFoundException or TypeLoadException)
                {
                    continue;
                }
                foreach (Type type in types)
                    if (type.FullName is not null)
                        yield return type;
            }
        }

        private static JsonNode Describe(string wanted)
        {
            string name = wanted.Split(',')[0].Trim();
            string? assembly = wanted.Contains(',') ? wanted[(wanted.IndexOf(',') + 1)..].Trim() : null;
            List<Type> matches = ComponentCatalog.Types.Select(t => t.Type).Concat(PublicTypes("all"))
                .Where(t => t.FullName == name && (assembly is null || t.Assembly.GetName().Name == assembly))
                .GroupBy(TypeBridge.KeyOf).Select(g => g.Last()).ToList();
            if (matches.Count == 0)
                throw new MCPException($"There is no public type {wanted}. Use type_find with text to search.");
            if (matches.Count > 1)
                throw new MCPException($"Several types are named {name}: {string.Join("; ", matches.Select(TypeBridge.KeyOf))}. Add the assembly.");

            Type type = matches[0];
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            JsonObject result = new()
            {
                ["type"] = TypeBridge.KeyOf(type),
                ["kind"] = type.IsEnum ? "enum" : type.IsInterface ? "interface" : type.IsValueType ? "struct" : "class",
            };
            if (type.IsEnum)
            {
                result["values"] = new JsonArray(Enum.GetNames(type).Select(n => (JsonNode)n).ToArray());
                return result;
            }
            if (type.BaseType is { } parent && parent != typeof(object) && parent != typeof(ValueType))
                result["base"] = NameOf(parent);
            Add(result, "interfaces", type.GetInterfaces().Select(NameOf));
            Add(result, "attributes", AttributesOf(type));
            Add(result, "fields", type.GetFields(flags).Select(f => $"{(f.IsStatic ? "static " : "")}{NameOf(f.FieldType)} {f.Name}{Suffix(f)}"));
            Add(result, "properties", type.GetProperties(flags).Select(p => $"{NameOf(p.PropertyType)} {p.Name} {{{(p.CanRead ? " get;" : "")}{(p.SetMethod?.IsPublic == true ? " set;" : "")} }}"));
            Add(result, "methods", type.GetMethods(flags).Where(m => !m.IsSpecialName)
                .Select(m => $"{(m.IsStatic ? "static " : "")}{NameOf(m.ReturnType)} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{NameOf(p.ParameterType)} {p.Name}"))}){Suffix(m)}"));
            return result;
        }

        private static string Suffix(MemberInfo member)
        {
            List<string> attributes = AttributesOf(member).ToList();
            return attributes.Count == 0 ? string.Empty : $" [{string.Join(", ", attributes)}]";
        }

        private static IEnumerable<string> AttributesOf(MemberInfo member) => member.CustomAttributes
            .Where(a => a.AttributeType.Namespace?.StartsWith("System", StringComparison.Ordinal) != true)
            .Select(a => a.AttributeType.Name.Replace("Attribute", string.Empty)
                + (a.ConstructorArguments.Count + a.NamedArguments.Count == 0 ? string.Empty
                    : $"({string.Join(", ", a.ConstructorArguments.Select(v => v.ToString()).Concat(a.NamedArguments.Select(v => v.ToString())))})"));

        private static void Add(JsonObject result, string key, IEnumerable<string> values)
        {
            JsonArray list = new(values.Distinct().Take(150).Select(v => (JsonNode)v).ToArray());
            if (list.Count > 0)
                result[key] = list;
        }

        private static string NameOf(Type type)
        {
            if (type.IsByRef)
                return "ref " + NameOf(type.GetElementType()!);
            if (type.IsArray)
                return NameOf(type.GetElementType()!) + "[]";
            if (type.IsGenericType)
                return $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(NameOf))}>";
            return type.Name;
        }

        private static JsonNode ReadConsole(MCPArguments arguments)
        {
            EditorLog.Drain();
            MessageType? level = null;
            if (arguments.Text("level") is string levelText)
                level = !levelText.All(char.IsDigit) && Enum.TryParse(levelText, true, out MessageType parsed)
                    ? parsed
                    : throw new MCPException($"Unknown level {levelText}. Expected: {string.Join(", ", Enum.GetNames<MessageType>())}.");
            long after = arguments.Integer("after", 0);
            string? source = arguments.Text("source");
            string? text = arguments.Text("text");
            bool stacks = arguments.Flag("stacks");
            int limit = arguments.Range("limit", 50, 1, 500);

            List<JsonNode> page = new();
            int size = 0;
            int matching = 0;
            for (int i = EditorLog.Entries.Count - 1; i >= 0; i--)
            {
                LogEntry entry = EditorLog.Entries[i];
                if (entry.Sequence <= after || (level is not null && entry.Type != level)
                    || (source is not null && !SourceOf(entry).Contains(source, StringComparison.OrdinalIgnoreCase))
                    || (text is not null && !entry.Message.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    continue;
                matching++;
                if (page.Count >= limit || size > MCPPage.MaxCharacters)
                    continue;
                JsonObject row = new()
                {
                    ["sequence"] = entry.Sequence,
                    ["level"] = entry.Type.ToString(),
                    ["time"] = entry.Time,
                    ["message"] = Cut(entry.Message),
                };
                if (entry.Context.Length > 0)
                    row["context"] = entry.Context;
                if (stacks && entry.HasStackTrace)
                    row["stack"] = Cut(entry.StackTrace);
                int length = row.ToJsonString(JSONRPC.Compact).Length;
                if (page.Count > 0 && size + length > MCPPage.MaxCharacters)
                {
                    size = int.MaxValue;
                    continue;
                }
                size += length;
                page.Add(row);
            }
            page.Reverse();
            return new JsonObject
            {
                ["matching"] = matching,
                ["last"] = EditorLog.Entries.Count > 0 ? EditorLog.Entries[^1].Sequence : 0,
                ["entries"] = new JsonArray(page.ToArray()),
            };
        }

        private static string Cut(string text) => text.Length > 4000 ? text[..4000] + "..." : text;

        private static string SourceOf(LogEntry entry)
        {
            if (entry.Context.Length > 0)
                return entry.Context;
            int close = entry.Message.StartsWith('[') ? entry.Message.IndexOf(']') : -1;
            return close > 1 ? entry.Message[1..close] : string.Empty;
        }
    }
}
