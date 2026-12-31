// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A function of the graph as the panel lists it. Kind null: a function called with Dispatch.Call.
    public sealed record DispatchFunction(string Name, string Wanted, DispatchStepKind? Kind, bool Static)
    {
        // From the engine while the function is in the graph.
        public bool Live { get; init; }
        public bool OnWorkers { get; init; }
        public int Count { get; init; }
        public double Ms { get; init; }
        public string Group { get; init; } = Dispatch.DefaultGroup;
    }

    // The functions of the project's scripts, found by their attributes and interfaces, joined with the engine's steps.
    // Each script module has its own copy of the shared kit, so types and attributes are compared by name.
    public static class DispatchFunctions
    {
        // What was read last for one graph; the Dispatch Graph and Frame panels may show different ones.
        private sealed class Known
        {
            public List<DispatchFunction> All = new();
            public long ReadAt = -ReadMilliseconds;
            public int Version = -1;
        }

        private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        private const long ReadMilliseconds = 200;

        private static readonly List<DispatchStepInfo> _steps = new();
        private static List<DispatchFunction> _scripts = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DispatchProjectSettings, Known> _known = new();
        private static string _scanned = string.Empty;
        private static int _version;

        public static IReadOnlyList<DispatchFunction> All(DispatchProjectSettings groups)
        {
            long now = Environment.TickCount64;
            Known known = _known.GetOrCreateValue(groups);
            if (now - known.ReadAt < ReadMilliseconds && known.Version == _version)
                return known.All;
            (known.ReadAt, known.Version) = (now, _version);
            Scan();
            DispatchGraph.ReadSteps(_steps);
            Dictionary<string, DispatchStepInfo> live = new(StringComparer.Ordinal);
            List<DispatchFunction> all = new();
            foreach (DispatchStepInfo step in _steps)
                live.TryAdd(step.Name, step);
            foreach (DispatchFunction function in _scripts)
            {
                DispatchFunction shown = function with { Group = GroupOf(groups, function.Wanted, function.Kind is null) };
                if (live.Remove(function.Name, out DispatchStepInfo step))
                    shown = shown with { Live = true, OnWorkers = step.OnWorkers, Count = step.Count, Ms = step.AverageMs };
                all.Add(shown);
            }
            foreach (DispatchStepInfo step in _steps)
                if (live.Remove(step.Name))
                {
                    string wanted = step.WantedGroup.Length > 0 ? step.WantedGroup : Dispatch.DefaultGroup;
                    all.Add(new DispatchFunction(step.Name, wanted, step.Kind, false) { Live = true, OnWorkers = step.OnWorkers, Count = step.Count, Ms = step.AverageMs, Group = GroupOf(groups, wanted, false) });
                }
            return known.All = all;
        }

        public static void Refresh() => _version++;

        // Empty for a called function whose group is missing: it is called directly.
        private static string GroupOf(DispatchProjectSettings groups, string wanted, bool called) => groups.Find(wanted) is not null ? wanted : called ? string.Empty : Dispatch.DefaultGroup;

        // Only the project's own assemblies, again after each reload.
        private static void Scan()
        {
            Assembly[] assemblies = ScriptBases.GameAssemblies().Where(a => a.GetName().Name != ScriptBases.SharedKit).ToArray();
            string stamp = string.Join("|", assemblies.Select(a => a.ManifestModule.ModuleVersionId + ":" + a.GetHashCode()));
            if (stamp == _scanned)
                return;
            _scanned = stamp;
            Dictionary<string, DispatchFunction> found = new(StringComparer.Ordinal);
            foreach (Assembly assembly in assemblies)
                foreach (Type type in ScriptBases.LoadableTypes(assembly))
                    if (!type.IsInterface && !type.IsGenericTypeDefinition)
                        Read(type, found);
            _scripts = found.Values.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Read(Type type, Dictionary<string, DispatchFunction> found)
        {
            Type[] interfaces;
            try
            {
                interfaces = type.GetInterfaces();
            }
            catch (Exception)
            {
                return;
            }
            foreach (MethodInfo method in type.GetMethods(Own))
            {
                string name = method.Name[(method.Name.LastIndexOf('.') + 1)..];
                (string Name, DispatchStepKind? Kind)? function = null;
                if (Has(method, "xg.TickAttribute") || Has(method, "xg.GameUpdateAttribute"))
                    function = ($"{type.Name}.{method.Name}", DispatchStepKind.Update);
                else if (Has(method, "xg.GameFixedUpdateAttribute"))
                    function = ($"{type.Name}.{method.Name}", DispatchStepKind.FixedUpdate);
                else if (method.IsStatic && name == "OnUpdate" && Implements(interfaces, "xg.IComponentUpdate"))
                    function = ($"{type.Name}.OnUpdate", DispatchStepKind.Update);
                else if (method.IsStatic && name == "OnFixedUpdate" && Implements(interfaces, "xg.IComponentFixedUpdate"))
                    function = ($"{type.Name}.OnFixedUpdate", DispatchStepKind.FixedUpdate);
                else if (method.IsStatic && name == "OnDataUpdate" && method.GetParameters() is { Length: > 1 } data && data[0].ParameterType is { IsByRef: true } write)
                    function = ($"{type.Name}.OnDataUpdate({write.GetElementType()!.Name})", DispatchStepKind.DataUpdate);
                else if (GroupNamed(method) is not null)
                    function = ($"{type.Name}.{method.Name}", null);
                if (function is not { } f)
                    continue;
                string? group = GroupNamed(method) ?? GroupOf(type);
                if (Has(method, "xg.GameUpdateAttribute") && group is null)
                    continue;
                found[f.Name] = new DispatchFunction(f.Name, group ?? Dispatch.DefaultGroup, f.Kind, method.IsStatic && (Has(method, "xg.GameUpdateAttribute") || Has(method, "xg.GameFixedUpdateAttribute")));
            }
        }

        private static bool Implements(Type[] interfaces, string name) => interfaces.Any(i => i.FullName?.StartsWith(name, StringComparison.Ordinal) == true);

        private static bool Has(MemberInfo member, string attribute) => member.GetCustomAttributesData().Any(a => a.AttributeType.FullName == attribute);

        private static string? GroupNamed(MemberInfo member) =>
            member.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.FullName == "xg.DispatchGroupAttribute")?.ConstructorArguments.FirstOrDefault().Value as string;

        // The class's, one of its bases' or the class's around it.
        private static string? GroupOf(Type type)
        {
            for (Type? outer = type; outer is not null; outer = outer.DeclaringType)
                for (Type? at = outer; at is not null && at != typeof(object); at = at.BaseType)
                    if (GroupNamed(at) is { } group)
                        return group;
            return null;
        }
    }
}
