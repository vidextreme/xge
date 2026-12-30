// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.Loader;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One option of the Create Script dialog, read from a [ScriptBase] type or method of a loaded module.
    public sealed class ScriptBaseEntry
    {
        public required string Key { get; init; }
        public required Type Type { get; init; }
        public MethodInfo? Method { get; init; }
        public required ScriptBaseKind Kind { get; init; }
        public required string Label { get; init; }
        public required string Description { get; init; }
        public int Order { get; init; }
        public Type? Requires { get; init; }
        public bool Planned { get; init; }
        public bool Project { get; init; }
        public required string Source { get; init; }
        public required string Signature { get; init; }

        public string Tooltip => $"{Signature}\n\n{Description}\n\n{Source}{(Planned ? " (planned: not called yet)" : string.Empty)}";

        public bool DerivesFrom(Type baseType) => TypeBridge.Derives(Type, baseType);

        // Whether an interface or lifecycle method can go with this base (null = no base picked).
        public bool WorksWith(ScriptBaseEntry? baseEntry) =>
            Requires is null || (baseEntry is not null && baseEntry.DerivesFrom(Requires));
    }

    // The Create Script options of every loaded game-side assembly (xgSharedKit.Managed and the project's scripts, in
    // any load context, each type listed once), plus the IComponentData structs a data set can hold.
    public static class ScriptBases
    {
        public const string AttributeName = "xg.ScriptBaseAttribute";
        public const string SharedKit = "xgSharedKit.Managed";

        private static readonly HashSet<string> _editorAssemblies = new(StringComparer.Ordinal)
        {
            "xgEditorKit.Managed", "xgImUIKit.Managed", "xgEditor.CoreCLR", "xgMCP.CoreCLR", "xgHub.CoreCLR",
        };

        private static List<ScriptBaseEntry>? _entries;
        private static List<Type>? _dataStructs;

        public static IReadOnlyList<ScriptBaseEntry> Entries => _entries ??= Build();
        public static IReadOnlyList<Type> DataStructs => _dataStructs ??= BuildDataStructs();

        // Rebuilds both lists on next access (the dialog calls it when it opens, after a reload may have changed them).
        public static void Invalidate()
        {
            _entries = null;
            _dataStructs = null;
        }

        // Both lists built off the main thread (reflection only), then handed over with Install on the main thread.
        public static (List<ScriptBaseEntry> Entries, List<Type> DataStructs) Collect() => (Build(), BuildDataStructs());

        public static void Install(List<ScriptBaseEntry> entries, List<Type> dataStructs)
        {
            _entries = entries;
            _dataStructs = dataStructs;
        }

        public static IEnumerable<ScriptBaseEntry> OfKind(ScriptBaseKind kind) => Entries.Where(e => e.Kind == kind);

        public static ScriptBaseEntry? Find(string keyOrLabel) =>
            Entries.FirstOrDefault(e => string.Equals(e.Key, keyOrLabel, StringComparison.Ordinal))
            ?? Entries.FirstOrDefault(e => string.Equals(Plain(e.Label), Plain(keyOrLabel), StringComparison.OrdinalIgnoreCase)
                || (e.Method is null && string.Equals(Plain(e.Type.Name), Plain(keyOrLabel), StringComparison.OrdinalIgnoreCase)));

        private static string Plain(string name)
        {
            int cut = name.IndexOfAny(new[] { '<', '`' });
            return cut < 0 ? name : name[..cut];
        }

        // Game-side assemblies: this kit and anything built against it, minus editor assemblies and editor scripts.
        public static IEnumerable<Assembly> GameAssemblies()
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (AssemblyLoadContext context in AssemblyLoadContext.All)
            {
                foreach (Assembly assembly in context.Assemblies)
                {
                    if (assembly.IsDynamic || assembly.GetName().Name is not string name || _editorAssemblies.Contains(name))
                        continue;
                    AssemblyName[] references = assembly.GetReferencedAssemblies();
                    if (name != SharedKit && !references.Any(r => r.Name == SharedKit))
                        continue;
                    if (references.Any(r => r.Name is string reference && _editorAssemblies.Contains(reference)))
                        continue;
                    yield return assembly;
                }
            }
        }

        private static List<ScriptBaseEntry> Build()
        {
            Dictionary<string, ScriptBaseEntry> found = new(StringComparer.Ordinal);
            foreach (Assembly assembly in GameAssemblies())
            {
                bool project = assembly.GetName().Name != SharedKit;
                foreach (Type type in LoadableTypes(assembly))
                {
                    if (!type.IsPublic && !type.IsNestedPublic)
                        continue;
                    if (Read(type) is CustomAttributeData data && (!project || !type.IsGenericTypeDefinition) && !found.ContainsKey(type.FullName ?? type.Name))
                        Add(found, data, type, null, project);
                    foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (method.IsVirtual && !method.IsFinal && Read(method) is CustomAttributeData methodData)
                            Add(found, methodData, type, method, project);
                }
            }
            List<ScriptBaseEntry> list = found.Values.ToList();
            list.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind)
                : a.Project != b.Project ? a.Project.CompareTo(b.Project)
                : a.Order != b.Order ? a.Order.CompareTo(b.Order)
                : string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static CustomAttributeData? Read(MemberInfo member)
        {
            foreach (CustomAttributeData data in member.CustomAttributes)
                if (data.AttributeType.FullName == AttributeName)
                    return data;
            return null;
        }

        private static void Add(Dictionary<string, ScriptBaseEntry> found, CustomAttributeData data, Type type, MethodInfo? method, bool project)
        {
            string key = method is null ? type.FullName ?? type.Name : $"{type.FullName}.{method.Name}";
            if (found.ContainsKey(key))
                return;
            string description = data.ConstructorArguments.Count > 0 ? data.ConstructorArguments[0].Value as string ?? string.Empty : string.Empty;
            ScriptBaseKind kind = method is null ? ScriptBaseKind.Base : ScriptBaseKind.Lifecycle;
            string? label = null;
            int order = 0;
            Type? requires = method?.DeclaringType;
            bool planned = false;
            foreach (CustomAttributeNamedArgument argument in data.NamedArguments)
            {
                object? value = argument.TypedValue.Value;
                switch (argument.MemberName)
                {
                    case "Kind" when value is int k: kind = (ScriptBaseKind)k; break;
                    case "Label" when value is string l: label = l; break;
                    case "Order" when value is int o: order = o; break;
                    case "Requires" when value is Type r: requires = r; break;
                    case "Planned" when value is bool p: planned = p; break;
                }
            }
            string assembly = type.Assembly.GetName().Name ?? "?";
            found[key] = new ScriptBaseEntry
            {
                Key = key,
                Type = type,
                Method = method,
                Kind = kind,
                Label = label ?? (method?.Name ?? CSharpNames.Display(type)),
                Description = description,
                Order = order,
                Requires = requires,
                Planned = planned,
                Project = project,
                Source = $"[ScriptBase] in {assembly}",
                Signature = method is null ? SignatureOf(type) : CSharpNames.Signature(method),
            };
        }

        private static string SignatureOf(Type type)
        {
            if (type.FullName == "xg.GameInitAttribute")
                return "[GameInit] / [GameUpdate] / [GameShutdown] static methods";
            string kind = type.IsInterface ? "interface" : type.IsValueType ? "struct" : type.IsAbstract && type.IsSealed ? "static class"
                : type.IsAbstract ? "abstract class" : "class";
            string name = CSharpNames.Of(type);
            Type? parent = type.BaseType;
            return parent is null || parent == typeof(object) || type.IsValueType ? $"{kind} {name}" : $"{kind} {name} : {CSharpNames.Of(parent)}";
        }

        private static List<Type> BuildDataStructs()
        {
            Dictionary<string, Type> found = new(StringComparer.Ordinal);
            foreach (Assembly assembly in GameAssemblies())
                foreach (Type type in LoadableTypes(assembly))
                    if (type.IsValueType && !type.IsEnum && !type.IsGenericTypeDefinition && (type.IsPublic || type.IsNestedPublic)
                        && type.GetInterfaces().Any(i => i.FullName == "xg.IComponentData") && type.FullName is string name)
                        found.TryAdd(name, type);
            return found.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static IEnumerable<Type> LoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(t => t is not null)!;
            }
            catch (Exception)
            {
                return Array.Empty<Type>();
            }
        }
    }

    // C# spellings of reflected types and members, for generated code and tooltips.
    public static class CSharpNames
    {
        private static readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal)
        {
            ["System.Void"] = "void", ["System.Boolean"] = "bool", ["System.Byte"] = "byte", ["System.SByte"] = "sbyte",
            ["System.Int16"] = "short", ["System.UInt16"] = "ushort", ["System.Int32"] = "int", ["System.UInt32"] = "uint",
            ["System.Int64"] = "long", ["System.UInt64"] = "ulong", ["System.Single"] = "float", ["System.Double"] = "double",
            ["System.Decimal"] = "decimal", ["System.Char"] = "char", ["System.String"] = "string", ["System.Object"] = "object",
        };

        // "IComponentUpdate<T>", "float", "Dictionary<string, int>".
        public static string Of(Type type)
        {
            if (type.IsByRef || type.IsPointer)
                return Of(type.GetElementType()!) + (type.IsPointer ? "*" : string.Empty);
            if (type.IsArray)
                return Of(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
            if (type.IsGenericParameter)
                return type.Name;
            if (type.FullName is string full && _aliases.TryGetValue(full, out string? alias))
                return alias;
            if (Nullable.GetUnderlyingType(type) is Type inner)
                return Of(inner) + "?";
            string name = type.Name;
            int tick = name.IndexOf('`');
            if (tick >= 0)
                name = name[..tick];
            if (type.IsNested && type.DeclaringType is Type outer && !type.IsGenericParameter)
                name = Of(outer) + "." + name;
            if (!type.IsGenericType)
                return name;
            Type[] arguments = type.GetGenericArguments();
            if (type.IsNested && type.DeclaringType is Type parent)
                arguments = arguments.Skip(parent.GetGenericArguments().Length).ToArray();
            return arguments.Length == 0 ? name : $"{name}<{string.Join(", ", arguments.Select(Of))}>";
        }

        // The type's name without generic parameters, followed by "<…>" when it has some.
        public static string Display(Type type)
        {
            string name = type.Name;
            int tick = name.IndexOf('`');
            return tick < 0 ? name : name[..tick] + "<…>";
        }

        public static string Signature(MethodInfo method) =>
            $"{Access(method)} {(method.IsAbstract ? "abstract" : "virtual")} {Of(method.ReturnType)} {method.Name}({Parameters(method)})";

        public static string Access(MethodBase method) =>
            method.IsPublic ? "public" : method.IsFamilyOrAssembly ? "protected internal" : method.IsFamily ? "protected" : "internal";

        public static string Parameters(MethodBase method) => string.Join(", ", method.GetParameters().Select(p => $"{Modifier(p)}{Of(p.ParameterType)} {p.Name}"));

        public static string Modifier(ParameterInfo parameter)
        {
            if (!parameter.ParameterType.IsByRef)
                return string.Empty;
            if (parameter.IsOut)
                return "out ";
            return parameter.IsIn ? "in " : "ref ";
        }

        // Namespaces a type's spelling needs (its own and its generic arguments').
        public static IEnumerable<string> Namespaces(Type type)
        {
            while (type.IsByRef || type.IsPointer || type.IsArray)
                type = type.GetElementType()!;
            if (type.IsGenericParameter)
                yield break;
            if (type.Namespace is { Length: > 0 } ns && !(type.FullName is string full && _aliases.ContainsKey(full)))
                yield return ns;
            if (type.IsGenericType)
                foreach (Type argument in type.GetGenericArguments())
                    foreach (string inner in Namespaces(argument))
                        yield return inner;
        }
    }
}
