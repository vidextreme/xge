// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // What Create Script writes: the class name, its namespace (null = global), the picked base and interfaces, the
    // lifecycle overrides, the data set slots (null = a new struct named after the script) with the data update's
    // write slot and read types, and the component attributes and modifiers.
    public sealed class ScriptSpec
    {
        public string Name { get; set; } = "NewScript";
        public string? Namespace { get; set; }
        public ScriptBaseEntry? Base { get; set; }
        public List<ScriptBaseEntry> Interfaces { get; } = new();
        public List<ScriptBaseEntry> Lifecycle { get; } = new();
        public List<Type?> Slots { get; } = new() { null };
        public int WriteSlot { get; set; }
        public List<Type> Reads { get; } = new();
        public bool UseIcon { get; set; } = true;
        public EditorIcon? Icon { get; set; }
        public string Description { get; set; } = string.Empty;
        public List<Type> Requires { get; } = new();
        public bool Sealed { get; set; } = true;
        public bool Partial { get; set; }
        // The component a Step gets with its slot: a type key ("Full.Name, Assembly"), empty for any actor.
        public string StepSlot { get; set; } = string.Empty;
    }

    public enum ScriptShape
    {
        Component,
        DataSet,
        Struct,
        Value,
        Static,
        Class,
        Interface,
        Step,
        StepFunction,
    }

    // Builds the C# text of a new script from a ScriptSpec, in the SampleGame style: usings, a block namespace, CRLF.
    public static class ScriptTemplate
    {
        public const int MaxSlots = 4;
        public const int MaxReads = 3;
        private const string Indent = "    ";

        private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
            "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
            "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
            "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
            "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
            "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
            "using", "virtual", "void", "volatile", "while",
        };

        public static ScriptShape ShapeOf(ScriptBaseEntry? entry) => entry?.Key switch
        {
            null => ScriptShape.Component,
            "xg.ComponentDataSet" => ScriptShape.DataSet,
            "xg.IComponentData" => ScriptShape.Struct,
            "xg.ISerializedValue" => ScriptShape.Value,
            "xg.GameInitAttribute" => ScriptShape.Static,
            "xg.Step" => ScriptShape.Step,
            "xg.StepAttribute" => ScriptShape.StepFunction,
            _ when entry.DerivesFrom(typeof(Component)) => ScriptShape.Component,
            _ when entry.Type.IsInterface => ScriptShape.Interface,
            _ => ScriptShape.Class,
        };

        public static bool IsComponent(ScriptShape shape) => shape is ScriptShape.Component or ScriptShape.DataSet;

        public static bool IsIdentifier(string name) =>
            name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') && name.All(c => char.IsLetterOrDigit(c) || c == '_') && !_keywords.Contains(name);

        // The data struct name a new slot gets: NameData, NameData2...
        public static string NewStructName(string name, int slot) => slot == 0 ? name + "Data" : $"{name}Data{slot + 1}";

        public static string SlotName(ScriptSpec spec, int slot) => spec.Slots[slot] is Type type ? CSharpNames.Of(type) : NewStructName(spec.Name, slot);

        // Problems that stop Create (null = none); folder checks are the dialog's.
        public static string? Validate(ScriptSpec spec)
        {
            if (spec.Name.Length == 0)
                return "Enter a name";
            if (!IsIdentifier(spec.Name))
                return "The name isn't a valid C# identifier";
            if (spec.Namespace is string ns)
            {
                if (ns.Length == 0)
                    return "Enter a namespace, or tick No Namespace";
                string[] parts = ns.Split('.');
                if (!parts.All(IsIdentifier))
                    return "The namespace must be dot-separated identifiers, like SampleGame.Enemies";
                if (parts.Contains(spec.Name, StringComparer.Ordinal))
                    return "The class can't share a name with a part of its namespace";
            }
            if (spec.Base is null)
                return "Choose a base";
            ScriptShape shape = ShapeOf(spec.Base);
            if (IsComponent(shape) && spec.Requires.Any(r => r.Name == spec.Name))
                return "A component can't require itself";
            if (shape == ScriptShape.DataSet && spec.Slots.Count == 0)
                return "A data set needs at least one data struct";
            return null;
        }

        public static string Generate(ScriptSpec spec)
        {
            ScriptShape shape = ShapeOf(spec.Base);
            bool component = IsComponent(shape);
            HashSet<string> namespaces = new(StringComparer.Ordinal) { "xg" };
            List<string> lines = new();
            string pad = spec.Namespace is null ? string.Empty : Indent;

            if (shape == ScriptShape.DataSet)
            {
                for (int i = 0; i < spec.Slots.Count; i++)
                {
                    if (spec.Slots[i] is Type existing)
                    {
                        Use(namespaces, existing);
                        continue;
                    }
                    lines.Add($"{pad}public struct {NewStructName(spec.Name, i)} : IComponentData");
                    lines.Add($"{pad}{{");
                    lines.Add($"{pad}{Indent}public float Value;");
                    lines.Add($"{pad}}}");
                    lines.Add(string.Empty);
                }
            }

            string modifiers = (spec.Partial ? "partial " : string.Empty);
            switch (shape)
            {
                case ScriptShape.Struct:
                    lines.Add($"{pad}public {modifiers}struct {spec.Name} : IComponentData");
                    lines.Add($"{pad}{{");
                    lines.Add($"{pad}{Indent}public float Value;");
                    lines.Add($"{pad}}}");
                    break;
                case ScriptShape.Static:
                    lines.Add($"{pad}public static {modifiers}class {spec.Name}");
                    lines.Add($"{pad}{{");
                    AddMembers(lines, pad, new List<List<string>>
                    {
                        new() { "[GameInit]", "public static void Init()", "{", "}" },
                        new() { "[GameUpdate]", "public static void Update(float deltaTime)", "{", "}" },
                        new() { "[GameShutdown]", "public static void Shutdown()", "{", "}" },
                    });
                    lines.Add($"{pad}}}");
                    break;
                case ScriptShape.StepFunction:
                    lines.Add($"{pad}public static {modifiers}class {spec.Name}Steps");
                    lines.Add($"{pad}{{");
                    namespaces.Add("System.Threading.Tasks");
                    AddMembers(lines, pad, new List<List<string>>
                    {
                        new()
                        {
                            $"[Step(Category = \"{Escape(StepCategory(spec))}\")]",
                            $"public static async Task {spec.Name}({SlotType(spec, namespaces)} slot, StepContext context, float seconds = 1.0f)",
                            "{",
                            Indent + "await context.Wait(seconds);",
                            "}",
                        },
                    });
                    lines.Add($"{pad}}}");
                    break;
                default:
                    AddClass(spec, shape, component, namespaces, lines, pad);
                    break;
            }

            StringBuilder text = new();
            foreach (string ns in SortUsings(namespaces, spec.Namespace))
                text.Append("using ").Append(ns).Append(";\r\n");
            text.Append("\r\n");
            if (spec.Namespace is string space)
                text.Append("namespace ").Append(space).Append("\r\n{\r\n");
            foreach (string line in lines)
                text.Append(line).Append("\r\n");
            if (spec.Namespace is not null)
                text.Append("}\r\n");
            return text.ToString();
        }

        private static string StepCategory(ScriptSpec spec) => spec.StepSlot.Length > 0 ? StepSlotName(spec) : "General";

        public static string StepSlotName(ScriptSpec spec) => spec.StepSlot.Split(',')[0].Split('.', '+')[^1];

        // SlotRef<Door>, or SlotRef for any actor.
        private static string SlotType(ScriptSpec spec, HashSet<string> namespaces)
        {
            if (spec.StepSlot.Length == 0)
                return "SlotRef";
            string full = spec.StepSlot.Split(',')[0];
            if (full.LastIndexOf('.') is > 0 and int dot)
                namespaces.Add(full[..dot]);
            return $"SlotRef<{StepSlotName(spec)}>";
        }

        private static void AddClass(ScriptSpec spec, ScriptShape shape, bool component, HashSet<string> namespaces, List<string> lines, string pad)
        {
            if (component)
            {
                if (spec.UseIcon)
                {
                    EditorIcon icon = spec.Icon ?? new EditorIcon(nameof(xg.imui.Icon.Script), null);
                    lines.Add($"{pad}[ComponentIcon(\"{Escape(icon.Name)}\"{(icon.Color is string color ? $", Color = \"{color}\"" : string.Empty)})]");
                }
                if (spec.Description.Trim().Length > 0)
                    lines.Add($"{pad}[ComponentDescription(\"{Escape(spec.Description.Trim())}\")]");
                foreach (Type required in spec.Requires)
                {
                    Use(namespaces, required);
                    lines.Add($"{pad}[RequireComponent(typeof({CSharpNames.Of(required)}))]");
                }
            }

            List<string> inherits = new();
            List<List<string>> members = new();
            ScriptBaseEntry baseEntry = spec.Base!;
            switch (shape)
            {
                case ScriptShape.DataSet:
                    inherits.Add($"ComponentDataSet<{string.Join(", ", Enumerable.Range(0, spec.Slots.Count).Select(i => SlotName(spec, i)))}>");
                    break;
                case ScriptShape.Value:
                    namespaces.Add("System.Text.Json.Nodes");
                    inherits.Add("ISerializedValue");
                    members.Add(new() { "public JsonNode WriteJSON()", "{", Indent + "return new JsonObject();", "}" });
                    members.Add(new() { "public void ReadJSON(JsonNode node)", "{", "}" });
                    break;
                case ScriptShape.Step:
                    lines.Add($"{pad}[Step(Category = \"{Escape(StepCategory(spec))}\")]");
                    string slot = SlotType(spec, namespaces);
                    inherits.Add(spec.StepSlot.Length > 0 ? $"Step<{StepSlotName(spec)}>" : "Step");
                    members.Add(new() { "public float Duration = 1.0f;" });
                    members.Add(new() { $"protected override void OnStart({slot} slot)", "{", "}" });
                    members.Add(new() { "protected override void OnUpdate(float deltaTime)", "{", Indent + "if (ElapsedTime >= Duration)", Indent + Indent + "End();", "}" });
                    break;
                case ScriptShape.Interface:
                    Use(namespaces, baseEntry.Type);
                    inherits.Add(CSharpNames.Of(baseEntry.Type));
                    members.AddRange(InterfaceStubs(baseEntry.Type, namespaces));
                    break;
                default:
                    Use(namespaces, baseEntry.Type);
                    inherits.Add(CSharpNames.Of(baseEntry.Type));
                    members.AddRange(AbstractStubs(baseEntry.Type, namespaces));
                    break;
            }

            foreach (ScriptBaseEntry lifecycle in spec.Lifecycle)
                if (lifecycle.Method is MethodInfo method && !method.IsAbstract && !(shape == ScriptShape.Step && method.Name is "OnStart" or "OnUpdate"))
                    members.Add(Override(method, namespaces));

            foreach (ScriptBaseEntry contract in spec.Interfaces)
            {
                switch (contract.Key)
                {
                    case "xg.IComponentUpdate`1":
                        inherits.Add($"IComponentUpdate<{spec.Name}>");
                        members.Add(new() { $"public static void OnUpdate({spec.Name} component, float deltaTime)", "{", "}" });
                        break;
                    case "xg.IComponentDataUpdate`2" when shape == ScriptShape.DataSet:
                    {
                        string write = SlotName(spec, Math.Clamp(spec.WriteSlot, 0, spec.Slots.Count - 1));
                        List<string> reads = spec.Reads.Take(MaxReads).Select(r =>
                        {
                            Use(namespaces, r);
                            return CSharpNames.Of(r);
                        }).ToList();
                        inherits.Add($"IComponentDataUpdate<{string.Join(", ", new[] { spec.Name, write }.Concat(reads))}>");
                        string parameters = string.Concat(reads.Select((r, i) => $"in {r} read{i + 1}, "));
                        members.Add(new() { $"public static void OnDataUpdate(ref {write} data, {parameters}in DataUpdateContext context)", "{", "}" });
                        break;
                    }
                    default:
                        if (contract.Type.IsGenericTypeDefinition)
                            break;
                        Use(namespaces, contract.Type);
                        inherits.Add(CSharpNames.Of(contract.Type));
                        members.AddRange(InterfaceStubs(contract.Type, namespaces));
                        break;
                }
            }

            string sealedText = spec.Sealed ? "sealed " : string.Empty;
            string partialText = spec.Partial ? "partial " : string.Empty;
            string head = $"{pad}public {sealedText}{partialText}class {spec.Name}";
            if (inherits.Count <= 1)
                lines.Add(inherits.Count == 0 ? head : $"{head} : {inherits[0]}");
            else
            {
                lines.Add($"{head} : {inherits[0]},");
                for (int i = 1; i < inherits.Count; i++)
                    lines.Add($"{pad}{Indent}{inherits[i]}{(i < inherits.Count - 1 ? "," : string.Empty)}");
            }
            lines.Add($"{pad}{{");
            AddMembers(lines, pad, members);
            lines.Add($"{pad}}}");
        }

        private static void AddMembers(List<string> lines, string pad, List<List<string>> members)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (i > 0)
                    lines.Add(string.Empty);
                foreach (string line in members[i])
                    lines.Add($"{pad}{Indent}{line}");
            }
        }

        private static IEnumerable<List<string>> InterfaceStubs(Type contract, HashSet<string> namespaces)
        {
            foreach (MethodInfo method in contract.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                if (method.IsAbstract && !method.IsSpecialName && !method.IsGenericMethodDefinition)
                    yield return Method("public", method, namespaces);
            foreach (PropertyInfo property in contract.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                if (property.GetMethod?.IsAbstract == true || property.SetMethod?.IsAbstract == true)
                    yield return Property("public", property, namespaces);
        }

        private static IEnumerable<List<string>> AbstractStubs(Type baseType, HashSet<string> namespaces)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (MethodInfo method in baseType.GetMethods(flags))
                if (method.IsAbstract && !method.IsSpecialName && !method.IsGenericMethodDefinition && !method.IsAssembly)
                    yield return Method(OverrideAccess(method) + " override", method, namespaces);
            foreach (PropertyInfo property in baseType.GetProperties(flags))
                if ((property.GetMethod ?? property.SetMethod) is MethodInfo accessor && accessor.IsAbstract && !accessor.IsAssembly)
                    yield return Property(OverrideAccess(accessor) + " override", property, namespaces);
        }

        private static List<string> Override(MethodInfo method, HashSet<string> namespaces) => Method(OverrideAccess(method) + " override", method, namespaces);

        private static string OverrideAccess(MethodInfo method) => method.IsPublic ? "public" : "protected";

        private static List<string> Method(string prefix, MethodInfo method, HashSet<string> namespaces)
        {
            Use(namespaces, method.ReturnType);
            foreach (ParameterInfo parameter in method.GetParameters())
                Use(namespaces, parameter.ParameterType);
            List<string> body = new() { $"{prefix} {CSharpNames.Of(method.ReturnType)} {method.Name}({CSharpNames.Parameters(method)})", "{" };
            foreach (ParameterInfo parameter in method.GetParameters())
                if (parameter.IsOut)
                    body.Add($"{Indent}{parameter.Name} = default!;");
            if (method.ReturnType != typeof(void) && method.ReturnType.FullName != "System.Void")
                body.Add($"{Indent}return default!;");
            body.Add("}");
            return body;
        }

        private static List<string> Property(string prefix, PropertyInfo property, HashSet<string> namespaces)
        {
            Use(namespaces, property.PropertyType);
            string accessors = (property.CanRead ? "get; " : string.Empty) + (property.CanWrite ? "set; " : string.Empty);
            return new() { $"{prefix} {CSharpNames.Of(property.PropertyType)} {property.Name} {{ {accessors}}}" };
        }

        private static void Use(HashSet<string> namespaces, Type type)
        {
            foreach (string ns in CSharpNames.Namespaces(type))
                namespaces.Add(ns);
        }

        // System namespaces first, then the rest; namespaces the file is already inside are left out.
        private static IEnumerable<string> SortUsings(HashSet<string> namespaces, string? inside) =>
            namespaces.Where(ns => inside is null || !(inside == ns || inside.StartsWith(ns + ".", StringComparison.Ordinal)))
                .OrderBy(ns => ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(ns => ns, StringComparer.Ordinal);

        private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
