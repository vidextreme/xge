// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace xg
{
    // Finds functions of parallel groups whose result depends on the order of their instances (DispatchGraph.RaceCheck).
    // Trial runs on the main thread, each undone before the next: in reverse twice (what differs between those isn't about
    // the order), forward, and each half of the instances alone, which shows writes to another instance.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Runs in the editor only (CoreCLR).")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Runs in the editor only (CoreCLR).")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Runs in the editor only (CoreCLR).")]
    internal static class RaceCheck
    {
        // Instances per trial; the next check of the function takes the following ones.
        private const int MostInstances = 256;
        private const int FramesBetween = 4;
        private const int MostObjects = 300000;

        private static readonly List<DispatchStep> _seen = new();
        private static readonly Dictionary<DispatchStep, int> _starts = new();
        private static readonly HashSet<(string, string)> _told = new();
        private static readonly Dictionary<Type, FieldInfo[]> _fields = new();
        private static readonly Dictionary<Type, bool> _references = new();
        private static readonly Dictionary<Assembly, List<FieldInfo>> _statics = new();
        private static readonly Random _random = new(1);
        private static DispatchStep? _turn;
        private static int _next;
        private static int _frame;
        private static uint _switches;
        private static bool _on;
        private static bool _trial;

        // While trial runs: nothing they log or send goes out.
        internal static bool InTrial => _trial && ScriptThread.IsMain;

        internal static void BeginFrame()
        {
            bool on = RuntimeFeature.IsDynamicCodeSupported && DispatchGraph.RaceCheck;
            uint switches = on ? DispatchGraph.InUse.Switches : _switches;
            if (on && (!_on || switches != _switches))
                _told.Clear();
            (_on, _switches) = (on, switches);
            _turn = null;
            if (!on)
            {
                _seen.Clear();
                return;
            }
            if (++_frame % FramesBetween != 0 || _seen.Count == 0)
                return;
            _turn = _seen[_next++ % _seen.Count];
            _seen.Clear();
        }

        internal static bool IsTurnOf(DispatchStep step)
        {
            if (!_on)
                return false;
            if (!_seen.Contains(step))
                _seen.Add(step);
            return _turn == step;
        }

        internal static void Clear()
        {
            _seen.Clear();
            _starts.Clear();
            _told.Clear();
            _fields.Clear();
            _references.Clear();
            _statics.Clear();
            _turn = null;
            _on = false;
        }

        internal static void Run(DispatchStep step, WorkerStep worker, int count, Func<int, object?> at, Action<int> run)
        {
            if (count == 0)
                return;
            int start = _starts.GetValueOrDefault(step) % count;
            int length = Math.Min(count, MostInstances);
            _starts[step] = start + length;
            int[] window = new int[length];
            for (int i = 0; i < length; i++)
                window[i] = (start + i) % count;
            Array.Sort(window);
            HashSet<object> instances = new(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < count; i++)
                if (at(i) is { } instance)
                    instances.Add(instance);
            List<object> components = new();
            foreach (Actor actor in ActorRegistry.Actors)
                components.AddRange(actor.Components);
            foreach (string found in Examine(worker, window, at, run, instances, components, step.Writes))
                if (_told.Add((step.Name, found)))
                {
                    DispatchGraph.AddRace(step.Name, found);
                    Debug.LogWarning($"[Race Check] {step.Name} (group {worker.Group}) {found}");
                }
            DispatchGraph.AddRace(step.Name, null);
        }

        // What depends on the order. Everything is as before afterwards.
        internal static List<string> Examine(WorkerStep worker, int[] window, Func<int, object?> at, Action<int> run, HashSet<object> instances, IEnumerable<object> components, uint[] data)
        {
            List<string> found = new();
            Memory? memory = Memory.Capture(components, data);
            if (memory is null)
            {
                found.Add($"can't be checked: its components refer to more than {MostObjects} objects.");
                return found;
            }
            Dispatch.CallBuffer calls = new();
            bool failed = false;
            Changes Trial(IEnumerable<int> order)
            {
                _trial = true;
                try
                {
                    using ScriptThread.Scope scope = new(worker, calls);
                    foreach (int i in order)
                        run(i);
                }
                catch (Exception)
                {
                    failed = true;
                }
                finally
                {
                    _trial = false;
                    calls.Clear();
                }
                Changes changes = memory.Read();
                memory.Restore();
                return changes;
            }

            HashSet<int> half = new(window.Where(_ => _random.Next(2) == 0));
            Changes reverse = Trial(window.Reverse());
            Changes again = Trial(window.Reverse());
            Changes forward = Trial(window);
            Changes first = Trial(window.Where(half.Contains));
            Changes second = Trial(window.Where(i => !half.Contains(i)));
            if (failed)
                return found;

            HashSet<string> shared = new();
            void Shared(string label, string text)
            {
                if (shared.Add(label))
                    found.Add(text);
            }
            foreach ((int node, int field) in forward.Values.Keys.Concat(reverse.Values.Keys))
            {
                object? owner = memory.OwnerOf(node);
                string label = memory.LabelOf(node, field);
                if (owner is null)
                    Shared(label, $"changes {label}, a static field every instance shares. Keep it in the component, or change it in a function called with Dispatch.Call.");
                else if (!instances.Contains(owner))
                    Shared(label, $"changes {label}, a field of another component. Change it in a function called with Dispatch.Call.");
            }
            HashSet<object> inHalf = new(half.Select(at).OfType<object>(), ReferenceEqualityComparer.Instance);
            foreach ((Changes changes, bool isFirst) in new[] { (first, true), (second, false) })
                foreach ((int node, int field) in changes.Values.Keys)
                    if (memory.OwnerOf(node) is { } owner && instances.Contains(owner) && (!window.Any(i => ReferenceEquals(at(i), owner)) || inHalf.Contains(owner) != isFirst))
                    {
                        string label = memory.LabelOf(node, field);
                        Shared(label, $"changes {label} of another instance. Change it in a function called with Dispatch.Call.");
                    }
            foreach ((int Node, int Field) key in forward.Values.Keys.Concat(reverse.Values.Keys))
                if (memory.Same(reverse, again, key) && !memory.Same(reverse, forward, key))
                {
                    string label = memory.LabelOf(key.Node, key.Field);
                    Shared(label, $"gives {label} another value when its instances run in another order: it reads something that another instance changes.");
                }
            for (int i = 0; i < data.Length; i++)
                if (reverse.Data[i].AsSpan().SequenceEqual(again.Data[i]) && !reverse.Data[i].AsSpan().SequenceEqual(forward.Data[i]))
                    found.Add($"gives {ComponentData.NameOf(data[i])} other values when its instances run in another order: it reads something that another instance changes.");
            return found;
        }

        // What a run changed, by object and field (-1: an array's elements), and the native data after it.
        private sealed class Changes
        {
            public readonly Dictionary<(int Node, int Field), object?> Values = new();
            public byte[][] Data = Array.Empty<byte[]>();
        }

        // The fields of components, of the script objects and collections they refer to, and of the scripts' static fields.
        private sealed class Memory
        {
            private sealed class Node
            {
                public object? Target;
                public object? Owner;
                public string? Label;
                public FieldInfo[] Fields = Array.Empty<FieldInfo>();
                public object?[] Values = Array.Empty<object?>();
                public Array? Copy;
            }

            private readonly List<Node> _nodes = new();
            private readonly Dictionary<object, int> _index = new(ReferenceEqualityComparer.Instance);
            private uint[] _types = Array.Empty<uint>();
            private byte[][] _data = Array.Empty<byte[]>();

            public object? OwnerOf(int node) => _nodes[node].Owner;

            public string LabelOf(int node, int field)
            {
                Node at = _nodes[node];
                return at.Label ?? LabelOf(at.Fields[field], at.Target);
            }

            private static string LabelOf(FieldInfo field, object? target)
            {
                string name = field.Name;
                int end = name.IndexOf('>');
                if (name.StartsWith('<') && end > 1)
                    name = name[1..end];
                return $"{(target?.GetType() ?? field.DeclaringType!).Name}.{name}";
            }

            public static Memory? Capture(IEnumerable<object> components, uint[] data)
            {
                Memory memory = new();
                HashSet<Assembly> assemblies = new();
                foreach (object component in components)
                {
                    if (!IsScript(component.GetType()) || memory._index.ContainsKey(component))
                        continue;
                    assemblies.Add(component.GetType().Assembly);
                    memory.Add(component, component, null);
                }
                foreach (Assembly assembly in assemblies)
                    foreach (FieldInfo field in StaticsOf(assembly))
                        memory._nodes.Add(new Node { Fields = new[] { field } });
                for (int i = 0; i < memory._nodes.Count; i++)
                {
                    if (memory._nodes.Count > MostObjects)
                        return null;
                    memory.Fill(memory._nodes[i]);
                }
                memory._types = data;
                memory._data = memory.ReadData();
                return memory;
            }

            private void Add(object target, object? owner, string? label)
            {
                _index[target] = _nodes.Count;
                _nodes.Add(new Node { Target = target, Owner = owner, Label = label });
            }

            private void Fill(Node node)
            {
                if (node.Target is Array array)
                {
                    node.Copy = (Array)array.Clone();
                    if (HoldsReferences(array.GetType().GetElementType()!))
                        foreach (object? item in array)
                            Follow(item, node, null);
                    return;
                }
                if (node.Target is { } target)
                    node.Fields = FieldsOf(target.GetType());
                node.Values = new object?[node.Fields.Length];
                for (int i = 0; i < node.Fields.Length; i++)
                {
                    try
                    {
                        node.Values[i] = node.Fields[i].GetValue(node.Target);
                    }
                    catch (Exception)
                    {
                        node.Fields = Array.Empty<FieldInfo>();
                        node.Values = Array.Empty<object?>();
                        return;
                    }
                    Follow(node.Values[i], node, node.Fields[i]);
                }
            }

            private void Follow(object? value, Node from, FieldInfo? field)
            {
                if (value is ValueType)
                {
                    if (HoldsReferences(value.GetType()))
                        foreach (FieldInfo inner in FieldsOf(value.GetType()))
                            Follow(inner.GetValue(value), from, field);
                    return;
                }
                if (value is null || !IsFollowed(value) || _index.ContainsKey(value))
                    return;
                Add(value, from.Owner, from.Label ?? LabelOf(field!, from.Target));
            }

            public Changes Read()
            {
                Changes changes = new() { Data = ReadData() };
                for (int n = 0; n < _nodes.Count; n++)
                {
                    Node node = _nodes[n];
                    if (node.Copy is not null)
                    {
                        if (!SameItems(node.Copy, (Array)node.Target!))
                            changes.Values[(n, -1)] = ((Array)node.Target!).Clone();
                        continue;
                    }
                    for (int i = 0; i < node.Fields.Length; i++)
                    {
                        object? value = node.Fields[i].GetValue(node.Target);
                        if (!Equal(node.Values[i], value) && node.Fields[i].Name != "_version")
                            changes.Values[(n, i)] = value;
                    }
                }
                return changes;
            }

            public void Restore()
            {
                foreach (Node node in _nodes)
                {
                    if (node.Copy is not null)
                    {
                        Array.Copy(node.Copy, (Array)node.Target!, node.Copy.Length);
                        continue;
                    }
                    for (int i = 0; i < node.Fields.Length; i++)
                    {
                        FieldInfo field = node.Fields[i];
                        if (!(field.IsStatic && field.IsInitOnly) && !Equal(node.Values[i], field.GetValue(node.Target)))
                            field.SetValue(node.Target, node.Values[i]);
                    }
                }
                for (int i = 0; i < _types.Length; i++)
                {
                    Span<byte> now = ComponentData.BytesOf(_types[i]);
                    if (now.Length == _data[i].Length)
                        _data[i].CopyTo(now);
                }
            }

            private byte[][] ReadData()
            {
                byte[][] data = new byte[_types.Length][];
                for (int i = 0; i < data.Length; i++)
                    data[i] = ComponentData.BytesOf(_types[i]).ToArray();
                return data;
            }

            // Whether two runs left the same there; what a run didn't change is as captured.
            public bool Same(Changes a, Changes b, (int Node, int Field) key)
            {
                Node node = _nodes[key.Node];
                object? before = key.Field < 0 ? node.Copy : node.Values[key.Field];
                object? x = a.Values.TryGetValue(key, out object? first) ? first : before;
                object? y = b.Values.TryGetValue(key, out object? other) ? other : before;
                if (key.Field >= 0)
                    return Alike(x, y);
                Array p = (Array)x!;
                Array q = (Array)y!;
                for (int i = 0; i < p.Length; i++)
                    if (!Alike(ItemAt(p, i), ItemAt(q, i)))
                        return false;
                return true;
            }

            // Two new objects of a type count as the same: each run makes its own.
            private bool Alike(object? x, object? y) =>
                Equal(x, y) || (x is not null && y is not null && !x.GetType().IsValueType && x.GetType() == y.GetType() && !_index.ContainsKey(x) && !_index.ContainsKey(y)
                    && x is not string && x is not Actor && x is not IComponent);

            private static object? ItemAt(Array array, int index) => array.Rank == 1 ? array.GetValue(index) : ((IEnumerable)array).Cast<object?>().ElementAt(index);

            private static bool Equal(object? a, object? b) =>
                ReferenceEquals(a, b) || (a is not null && b is not null && (a is string || a.GetType().IsValueType) && a.Equals(b));

            private static bool SameItems(Array a, Array b)
            {
                Type item = a.GetType().GetElementType()!;
                if (item.IsPrimitive)
                {
                    int bytes = Buffer.ByteLength(a);
                    return MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(a), bytes)
                        .SequenceEqual(MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(b), bytes));
                }
                IEnumerator x = a.GetEnumerator();
                IEnumerator y = b.GetEnumerator();
                while (x.MoveNext() && y.MoveNext())
                    if (!Equal(x.Current, y.Current))
                        return false;
                return true;
            }
        }

        // ------------------------------------------------------------
        // Types
        // ------------------------------------------------------------
        private static bool IsScript(Type type)
        {
            Assembly assembly = type.Assembly;
            if (assembly == typeof(RaceCheck).Assembly || assembly == typeof(object).Assembly)
                return false;
            string name = assembly.GetName().Name ?? string.Empty;
            return !name.StartsWith("System", StringComparison.Ordinal) && !name.StartsWith("Microsoft", StringComparison.Ordinal);
        }

        // Objects whose fields are part of what a component holds: not other components, actors or the engine's own.
        private static bool IsFollowed(object value)
        {
            Type type = value.GetType();
            if (type.IsValueType || value is string or Delegate or MemberInfo or Actor or IComponent)
                return false;
            if (type.IsArray)
                return !type.GetElementType()!.IsPointer;
            return type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true || value is Random || type.DeclaringType == typeof(Random) || IsScript(type);
        }

        private static bool HoldsReferences(Type type)
        {
            if (!type.IsValueType)
                return true;
            if (type.IsPrimitive || type.IsEnum || type.IsPointer)
                return false;
            if (!_references.TryGetValue(type, out bool known))
            {
                _references[type] = false;
                _references[type] = known = FieldsOf(type).Any(f => HoldsReferences(f.FieldType));
            }
            return known;
        }

        private static FieldInfo[] FieldsOf(Type type)
        {
            if (_fields.TryGetValue(type, out FieldInfo[]? known))
                return known;
            List<FieldInfo> fields = new();
            bool script = IsScript(type) && !type.IsValueType;
            for (Type? at = type; at is not null && at != typeof(object); at = at.BaseType)
                if (!script || IsScript(at))
                    fields.AddRange(at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.FieldType.IsPointer && !f.FieldType.IsFunctionPointer));
            return _fields[type] = fields.ToArray();
        }

        private static List<FieldInfo> StaticsOf(Assembly assembly)
        {
            if (_statics.TryGetValue(assembly, out List<FieldInfo>? known))
                return known;
            List<FieldInfo> fields = new();
            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types;
            }
            foreach (Type? type in types)
                if (type is not null && !type.ContainsGenericParameters && !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                    fields.AddRange(type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(f => !f.IsLiteral && !f.FieldType.IsPointer && !f.FieldType.IsFunctionPointer && !f.IsDefined(typeof(ThreadStaticAttribute), false)
                            && !(f.IsInitOnly && (f.FieldType.IsValueType || f.FieldType == typeof(string)))));
            return _statics[assembly] = fields;
        }
    }
}
