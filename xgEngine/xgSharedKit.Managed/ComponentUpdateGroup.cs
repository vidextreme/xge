// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.CompilerServices;

namespace xg
{
    // One function of this module in the Dispatch Graph.
    internal abstract class DispatchStep
    {
        private int _failed;
        private WorkerStep? _worker;

        protected DispatchStep(string name, string? group, DispatchStepKind kind, uint phase)
        {
            Name = name;
            Group = group;
            Kind = kind;
            Phase = phase;
        }

        // Where it runs inside its module's part of a group.
        public const uint ObjectPhase = 0;
        public const uint ChoreoPhase = 1;
        public const uint DataPhase = 2;

        public int Index { get; set; } = -1;
        public string Name { get; }
        // As written in code; null = Default.
        public string? Group { get; }
        public DispatchStepKind Kind { get; }
        public uint Phase { get; }
        public DispatchStepFlags Flags { get; protected init; }
        // Steps with the same owner never run at the same time (0 = none).
        public ulong Owner { get; protected set; }
        // Always on workers, whatever its group's setting.
        public virtual bool OnWorkers => false;
        public uint[] Reads { get; protected set; } = Array.Empty<uint>();
        public uint[] Writes { get; protected set; } = Array.Empty<uint>();

        protected WorkerStep Worker => _worker ??= new WorkerStep(Name, Group, OnWorkers, Reads.Concat(Writes).ToArray());

        public virtual int PrepareMain(out int instances)
        {
            instances = 0;
            return 1;
        }

        public abstract void RunMain(float deltaTime);
        // Only the components or elements of these actors, on the main thread (Simulate).
        public abstract void RunFor(float deltaTime, HashSet<ActorID> owners);

        // While its group is parallel: the number of batches, which doesn't depend on the number of workers.
        public virtual int PrepareBatches(float deltaTime, out int instances)
        {
            instances = 0;
            return 0;
        }

        public virtual void RunWorker(int batch, float deltaTime) { }
        public virtual void FinishBatches() { }
        public virtual void EndFrame() { }

        public virtual void Reset()
        {
            Index = -1;
            _failed = 0;
            _worker = null;
        }

        public void Report(Exception e)
        {
            if (Interlocked.Exchange(ref _failed, 1) == 0)
                Debug.LogError($"[Dispatch] {Name} threw in the group {Group ?? Dispatch.DefaultGroup} (reported once): {e}");
        }
    }

    // A function without a component, once a frame. It can't be split, so it stays on the main thread in every group.
    internal sealed class StaticStep : DispatchStep
    {
        private readonly Action<float> _function;
        private readonly Action<float, HashSet<ActorID>>? _runFor;

        public StaticStep(string name, string? group, DispatchStepKind kind, uint phase, Action<float> function, Action<float, HashSet<ActorID>>? runFor = null)
            : base(name, group, kind, phase)
        {
            _function = function;
            _runFor = runFor;
            Flags = kind == DispatchStepKind.FixedUpdate ? DispatchStepFlags.Fixed : DispatchStepFlags.None;
        }

        public override void RunMain(float deltaTime) => _function(deltaTime);
        public override void RunFor(float deltaTime, HashSet<ActorID> owners) => _runFor?.Invoke(deltaTime, owners);
    }

    // One update function of a component type, with the active components it is called on.
    internal abstract class ComponentStep<T> : DispatchStep
    {
        // Instances per batch in a parallel group.
        internal const int BatchSize = 64;

        private readonly Dictionary<object, int> _index = new(ReferenceEqualityComparer.Instance);
        private T?[] _components = new T?[16];
        private Dispatch.CallBuffer[] _calls = Array.Empty<Dispatch.CallBuffer>();
        private int _count;
        private int _removed;
        private int _batches;

        protected ComponentStep(string name, string? group, DispatchStepKind kind) : base(name, group, kind, ObjectPhase)
        {
            Flags = kind == DispatchStepKind.FixedUpdate ? DispatchStepFlags.Fixed : DispatchStepFlags.Splits;
        }

        public int Count => _count - _removed;

        protected T? At(int index) => _components[index];
        protected abstract void Run(int start, int end, float deltaTime);

        public void Add(T component)
        {
            if (Index < 0)
            {
                Owner = OwnerKeys.Of(component!.GetType());
                if (component is ComponentDataSet data)
                    Writes = data.DataTypes.Select(d => d.Type).Where(t => t != 0).ToArray();
                DispatchGraph.Add(this);
            }
            DispatchGraph.Sync();
            if (_count == _components.Length)
                Array.Resize(ref _components, _count * 2);
            _index[component!] = _count;
            _components[_count++] = component;
        }

        public void Remove(T component)
        {
            if (!_index.Remove(component!, out int i))
                return;
            DispatchGraph.Sync();
            _components[i] = default;
            _removed++;
        }

        public override int PrepareMain(out int instances)
        {
            instances = Count;
            return 1;
        }

        public override void RunMain(float deltaTime) => Run(0, _count, deltaTime);

        public override void RunFor(float deltaTime, HashSet<ActorID> owners)
        {
            int count = _count;
            for (int i = 0; i < count; i++)
                if (_components[i] is { } component && ActorRegistry.GetOwner(component) is { } owner && owners.Contains(owner.ID))
                    Run(i, i + 1, deltaTime);
        }

        public override int PrepareBatches(float deltaTime, out int instances)
        {
            Compact();
            instances = _count;
            _batches = (_count + BatchSize - 1) / BatchSize;
            int known = _calls.Length;
            if (known < _batches)
            {
                Array.Resize(ref _calls, _batches);
                for (int i = known; i < _batches; i++)
                    _calls[i] = new Dispatch.CallBuffer();
            }
            if (RaceCheck.IsTurnOf(this))
                RaceCheck.Run(this, Worker, _count, i => At(i), i => Run(i, i + 1, deltaTime));
            return _batches;
        }

        public override void RunWorker(int batch, float deltaTime)
        {
            int start = batch * BatchSize;
            using ScriptThread.Scope scope = new(Worker, _calls[batch]);
            try
            {
                Run(start, Math.Min(start + BatchSize, _count), deltaTime);
            }
            catch (Exception e)
            {
                Report(e);
            }
        }

        public override void FinishBatches()
        {
            for (int i = 0; i < _batches; i++)
                _calls[i].MoveTo(null);
        }

        public override void EndFrame() => Compact();

        private void Compact()
        {
            if (_removed == 0)
                return;
            int kept = 0;
            _index.Clear();
            for (int i = 0; i < _count; i++)
            {
                if (_components[i] is not { } component)
                    continue;
                _components[kept] = component;
                _index[component] = kept++;
            }
            Array.Clear(_components, kept, _count - kept);
            _count = kept;
            _removed = 0;
        }

        public override void Reset()
        {
            base.Reset();
            Array.Clear(_components, 0, _count);
            _index.Clear();
            _count = 0;
            _removed = 0;
            Writes = Array.Empty<uint>();
        }
    }

    // One key per component class, shared by the classes derived from it: their functions change the same fields.
    internal static class OwnerKeys
    {
        private static readonly Dictionary<Type, ulong> _keys = new();

        public static ulong Of(Type type)
        {
            while (type.BaseType is { } parent && parent != typeof(object) && parent != typeof(Component) && parent.Assembly != typeof(Component).Assembly)
                type = parent;
            if (!_keys.TryGetValue(type, out ulong key))
                _keys[type] = key = (ulong)_keys.Count + 1;
            return key;
        }
    }

    internal sealed unsafe class ComponentUpdateGroup<T> : ComponentStep<T>
        where T : IComponentUpdate<T>
    {
        public static readonly ComponentUpdateGroup<T> Instance = new();

        private static readonly delegate* managed<T, float, void> _update = &T.OnUpdate;

        private ComponentUpdateGroup()
            : base($"{typeof(T).Name}.OnUpdate", UpdateFunctions.GroupOf(typeof(T), "OnUpdate", typeof(T), typeof(float)), DispatchStepKind.Update) { }

        protected override void Run(int start, int end, float deltaTime)
        {
            for (int i = start; i < end; i++)
                if (At(i) is { } component)
                    _update(component, deltaTime);
        }
    }

    internal sealed unsafe class ComponentFixedUpdateGroup<T> : ComponentStep<T>
        where T : IComponentFixedUpdate<T>
    {
        public static readonly ComponentFixedUpdateGroup<T> Instance = new();

        private static readonly delegate* managed<T, float, void> _update = &T.OnFixedUpdate;

        private ComponentFixedUpdateGroup()
            : base($"{typeof(T).Name}.OnFixedUpdate", UpdateFunctions.GroupOf(typeof(T), "OnFixedUpdate", typeof(T), typeof(float)), DispatchStepKind.FixedUpdate) { }

        protected override void Run(int start, int end, float deltaTime)
        {
            for (int i = start; i < end; i++)
                if (At(i) is { } component)
                    _update(component, deltaTime);
        }
    }

    // An [Update] function.
    internal sealed class ExtraUpdateStep : ComponentStep<object>
    {
        private readonly UpdateFunctions.Caller _caller;

        public ExtraUpdateStep(MethodInfo method, UpdateFunctions.Caller caller)
            : base(Dispatch.NameOf(method), Dispatch.GroupOf(method), DispatchStepKind.Update)
        {
            _caller = caller;
        }

        protected override void Run(int start, int end, float deltaTime)
        {
            for (int i = start; i < end; i++)
                if (At(i) is { } component)
                    _caller.Run(component, deltaTime);
        }
    }

    // The [Update] functions of component classes, found once per class.
    internal static class UpdateFunctions
    {
        internal abstract class Caller
        {
            public abstract void Bind(MethodInfo method);
            public abstract void Run(object component, float deltaTime);
        }

        internal sealed class Caller<T> : Caller where T : class
        {
            private Action<T, float> _function = null!;

            public override void Bind(MethodInfo method) => _function = method.CreateDelegate<Action<T, float>>();

            public override void Run(object component, float deltaTime) => _function(Unsafe.As<T>(component), deltaTime);
        }

        private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        private static readonly Dictionary<Type, ExtraUpdateStep[]> _ofType = new();
        private static readonly Dictionary<MethodInfo, ExtraUpdateStep?> _steps = new();
        // Keeps the shared code of Caller<T> for class types in NativeAOT builds, where MakeGenericType can't create it.
        private static readonly Caller _shared = new Caller<object>();

        public static void Attach(object component)
        {
            foreach (ExtraUpdateStep step in Of(component.GetType()))
                step.Add(component);
        }

        public static void Detach(object component)
        {
            foreach (ExtraUpdateStep step in Of(component.GetType()))
                step.Remove(component);
        }

        public static void Clear()
        {
            _ofType.Clear();
            _steps.Clear();
        }

        // Base classes first, then as written.
        private static ExtraUpdateStep[] Of(Type type)
        {
            if (_ofType.TryGetValue(type, out ExtraUpdateStep[]? known))
                return known;
            List<ExtraUpdateStep> steps = new();
            for (Type? owner = type; owner is not null && owner != typeof(object); owner = owner.BaseType)
            {
                List<ExtraUpdateStep> own = new();
                foreach (MethodInfo method in owner.GetMethods(Own).Where(m => m.IsDefined(typeof(UpdateAttribute), false)).InDeclarationOrder())
                    if (StepOf(method) is { } step)
                        own.Add(step);
                steps.InsertRange(0, own);
            }
            return _ofType[type] = steps.ToArray();
        }

        private static ExtraUpdateStep? StepOf(MethodInfo method)
        {
            if (_steps.TryGetValue(method, out ExtraUpdateStep? known))
                return known;
            ExtraUpdateStep? step = null;
            if (Problem(method) is { } problem)
            {
                Debug.LogError($"[Dispatch] [Update] {Dispatch.NameOf(method)} isn't called: {problem}");
            }
            else
            {
                Caller caller = (Caller)Activator.CreateInstance(typeof(Caller<>).MakeGenericType(method.DeclaringType!))!;
                caller.Bind(method);
                step = new ExtraUpdateStep(method, caller);
            }
            return _steps[method] = step;
        }

        // Why an [Update] function can't be called, or null.
        internal static string? Problem(MethodInfo method)
        {
            Type[] types = method.GetParameters().Select(p => p.ParameterType).ToArray();
            bool right = method.IsStatic ? types.Length == 2 && types[0] == method.DeclaringType && types[1] == typeof(float) : types.Length == 1 && types[0] == typeof(float);
            if (!right || method.ReturnType != typeof(void) || method.IsGenericMethodDefinition || method.IsAbstract)
                return $"it must be void {method.Name}(float deltaTime), or static void {method.Name}({method.DeclaringType?.Name} component, float deltaTime).";
            return null;
        }

        // The group of a static function that an interface asks for, also when it is implemented explicitly.
        internal static string? GroupOf(Type type, string name, params Type[] parameters)
        {
            for (Type? owner = type; owner is not null && owner != typeof(object); owner = owner.BaseType)
                foreach (MethodInfo method in owner.GetMethods(Own))
                    if (method.IsStatic && (method.Name == name || method.Name.EndsWith("." + name, StringComparison.Ordinal))
                        && method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
                        return Dispatch.GroupOf(method);
            return Dispatch.GroupOf(type);
        }
    }
}
