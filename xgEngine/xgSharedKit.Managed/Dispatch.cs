// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;

namespace xg
{
    // The group of the Dispatch Graph a function runs in: on an update function (OnUpdate, OnFixedUpdate, OnDataUpdate,
    // [Tick], [GameUpdate]), on a function called with Dispatch.Call, or on a class for all of its functions. A
    // function's own group wins over its class's. Without it a function runs in Default.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class DispatchGroupAttribute : Attribute
    {
        public string Name { get; }
        public DispatchGroupAttribute(string name) => Name = name;
    }

    // An extra update function of a component, called on every instance each frame of play: (float deltaTime) on the
    // instance, or static with (T component, float deltaTime). It may be private, and its group may differ from OnUpdate's.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TickAttribute : Attribute
    {
    }

    // Calls functions in the group they belong to (docs/xge-dispatch-graph.md).
    public static class Dispatch
    {
        public const string DefaultGroup = "Default";

        // Calls function on the main thread when its group starts: later in this frame when the group is still to come,
        // else in the next one. Calls run in the order they were made; one whose component was destroyed meanwhile is
        // dropped. A static function costs no garbage. Not for data updates, which have context.Commands. When the graph
        // doesn't have the group, the function is called at once, or, from a function on workers, right after that one has
        // finished for every instance.
        public static void Call(Action function) => Add<Action, int, Invoker>(function, 0);
        public static void Call<T1>(Action<T1> function, T1 arg1) => Add<Action<T1>, T1, Invoker<T1>>(function, arg1);
        public static void Call<T1, T2>(Action<T1, T2> function, T1 arg1, T2 arg2) => Add<Action<T1, T2>, (T1, T2), Invoker<T1, T2>>(function, (arg1, arg2));
        public static void Call<T1, T2, T3>(Action<T1, T2, T3> function, T1 arg1, T2 arg2, T3 arg3) => Add<Action<T1, T2, T3>, (T1, T2, T3), Invoker<T1, T2, T3>>(function, (arg1, arg2, arg3));
        public static void Call<T1, T2, T3, T4>(Action<T1, T2, T3, T4> function, T1 arg1, T2 arg2, T3 arg3, T4 arg4) => Add<Action<T1, T2, T3, T4>, (T1, T2, T3, T4), Invoker<T1, T2, T3, T4>>(function, (arg1, arg2, arg3, arg4));

        internal interface IInvoker<TFunction, TArgs> where TFunction : Delegate
        {
            static abstract void Invoke(TFunction function, in TArgs args);
            static abstract object? Receiver(in TArgs args);
        }

        private readonly struct Invoker : IInvoker<Action, int>
        {
            public static void Invoke(Action function, in int args) => function();
            public static object? Receiver(in int args) => null;
        }

        private readonly struct Invoker<T1> : IInvoker<Action<T1>, T1>
        {
            public static void Invoke(Action<T1> function, in T1 args) => function(args);
            public static object? Receiver(in T1 args) => typeof(T1).IsValueType ? null : args;
        }

        private readonly struct Invoker<T1, T2> : IInvoker<Action<T1, T2>, (T1, T2)>
        {
            public static void Invoke(Action<T1, T2> function, in (T1, T2) args) => function(args.Item1, args.Item2);
            public static object? Receiver(in (T1, T2) args) => typeof(T1).IsValueType ? null : args.Item1;
        }

        private readonly struct Invoker<T1, T2, T3> : IInvoker<Action<T1, T2, T3>, (T1, T2, T3)>
        {
            public static void Invoke(Action<T1, T2, T3> function, in (T1, T2, T3) args) => function(args.Item1, args.Item2, args.Item3);
            public static object? Receiver(in (T1, T2, T3) args) => typeof(T1).IsValueType ? null : args.Item1;
        }

        private readonly struct Invoker<T1, T2, T3, T4> : IInvoker<Action<T1, T2, T3, T4>, (T1, T2, T3, T4)>
        {
            public static void Invoke(Action<T1, T2, T3, T4> function, in (T1, T2, T3, T4) args) => function(args.Item1, args.Item2, args.Item3, args.Item4);
            public static object? Receiver(in (T1, T2, T3, T4) args) => typeof(T1).IsValueType ? null : args.Item1;
        }

        private abstract class CallQueue
        {
            public abstract void Run(int index, string group);
            public abstract void MoveTo(CallBuffer? target, int index);
            public abstract void RunDirect(int index);
            public abstract void Clear();
        }

        private sealed class CallQueue<TFunction, TArgs, TInvoker> : CallQueue
            where TFunction : Delegate
            where TInvoker : IInvoker<TFunction, TArgs>
        {
            private readonly List<(TFunction Function, TArgs Args)> _calls = new();

            public int Add(TFunction function, in TArgs args)
            {
                _calls.Add((function, args));
                return _calls.Count - 1;
            }

            public override void Run(int index, string group)
            {
                (TFunction function, TArgs args) = _calls[index];
                Invoke<TFunction, TArgs, TInvoker>(function, args, group);
            }

            public override void RunDirect(int index)
            {
                (TFunction function, TArgs args) = _calls[index];
                CallDirect<TFunction, TArgs, TInvoker>(function, args);
            }

            public override void MoveTo(CallBuffer? target, int index)
            {
                (TFunction function, TArgs args) = _calls[index];
                if (target is not null)
                    target.Add<TFunction, TArgs, TInvoker>(function, args);
                else
                    AddOnMain<TFunction, TArgs, TInvoker>(function, args);
            }

            public override void Clear() => _calls.Clear();
        }

        // Calls in the order they were made, each kind in a list of its own type.
        internal sealed class CallBuffer
        {
            private readonly Dictionary<Type, CallQueue> _queues = new();
            private readonly List<(CallQueue Queue, int Index)> _order = new();

            public int Count => _order.Count;

            public void Add<TFunction, TArgs, TInvoker>(TFunction function, in TArgs args)
                where TFunction : Delegate
                where TInvoker : IInvoker<TFunction, TArgs>
            {
                CallQueue<TFunction, TArgs, TInvoker> queue;
                if (_queues.TryGetValue(typeof(CallQueue<TFunction, TArgs, TInvoker>), out CallQueue? known))
                    queue = (CallQueue<TFunction, TArgs, TInvoker>)known;
                else
                    _queues[typeof(CallQueue<TFunction, TArgs, TInvoker>)] = queue = new();
                _order.Add((queue, queue.Add(function, args)));
            }

            public void Run(string group)
            {
                for (int i = 0; i < _order.Count; i++)
                    _order[i].Queue.Run(_order[i].Index, group);
                Clear();
            }

            public void RunDirect()
            {
                for (int i = 0; i < _order.Count; i++)
                    _order[i].Queue.RunDirect(_order[i].Index);
                Clear();
            }

            // To target, or each to the group of its function.
            public void MoveTo(CallBuffer? target)
            {
                if (_order.Count == 0)
                    return;
                foreach ((CallQueue queue, int index) in _order)
                    queue.MoveTo(target, index);
                Clear();
            }

            public void Clear()
            {
                if (_order.Count == 0)
                    return;
                _order.Clear();
                foreach (CallQueue queue in _queues.Values)
                    queue.Clear();
            }
        }

        private sealed class GroupCalls
        {
            private readonly string _name;
            private uint _checked;
            private bool _exists = true;

            public GroupCalls(string name) => _name = name;

            public CallBuffer Waiting { get; } = new();
            public CallBuffer Running { get; } = new();

            // Whether the graph has the group; true without a graph.
            public bool Exists
            {
                get
                {
                    uint revision = DispatchGraph.Revision;
                    if (_checked != revision)
                        (_checked, _exists) = (revision, revision == 0 || DispatchGraph.HasGroup(_name));
                    return _exists;
                }
            }
        }

        private static readonly Dictionary<string, GroupCalls> _groups = new();
        private static readonly Dictionary<Delegate, GroupCalls> _targets = new(ReferenceEqualityComparer.Instance);
        private static readonly Dictionary<MethodInfo, string> _groupNames = new();
        private static readonly HashSet<object> _failed = new();
        // Functions that run now because of a direct call, and the calls to them that wait for the next frame.
        private static readonly HashSet<MethodInfo> _direct = new();
        private static CallBuffer _postponed = new();
        private static CallBuffer _resumed = new();
        private static FrameTimings.Step _callsStep;

        private static void Add<TFunction, TArgs, TInvoker>(TFunction function, in TArgs args)
            where TFunction : Delegate
            where TInvoker : IInvoker<TFunction, TArgs>
        {
            ArgumentNullException.ThrowIfNull(function);
            if (ScriptThread.Current is { } step)
            {
                if (step.IsData)
                    throw step.Error("Dispatch.Call");
                ScriptThread.Calls!.Add<TFunction, TArgs, TInvoker>(function, args);
                return;
            }
            ScriptThread.CheckMain("Dispatch.Call");
            AddOnMain<TFunction, TArgs, TInvoker>(function, args);
        }

        private static void AddOnMain<TFunction, TArgs, TInvoker>(TFunction function, in TArgs args)
            where TFunction : Delegate
            where TInvoker : IInvoker<TFunction, TArgs>
        {
            GroupCalls calls = CallsOf(function);
            if (calls.Exists)
                calls.Waiting.Add<TFunction, TArgs, TInvoker>(function, args);
            else
                CallDirect<TFunction, TArgs, TInvoker>(function, args);
        }

        private static void CallDirect<TFunction, TArgs, TInvoker>(TFunction function, in TArgs args)
            where TFunction : Delegate
            where TInvoker : IInvoker<TFunction, TArgs>
        {
            MethodInfo method = function.Method;
            string graph = DispatchGraph.Label;
            if (_failed.Add((method, "missing", graph)))
                Debug.LogWarning($"[Dispatch] {NameOf(method)} asks for the group {_groupNames[method]}, which {graph} doesn't have: it is called directly");
            if (!_direct.Add(method))
            {
                if (_failed.Add((method, "again", graph)))
                    Debug.LogWarning($"[Dispatch] {NameOf(method)} is called again while it runs, and its group {_groupNames[method]} isn't in {graph}: such calls wait for the next frame");
                _postponed.Add<TFunction, TArgs, TInvoker>(function, args);
                return;
            }
            try
            {
                Invoke<TFunction, TArgs, TInvoker>(function, args, _groupNames[method]);
            }
            finally
            {
                _direct.Remove(method);
            }
        }

        private static void Invoke<TFunction, TArgs, TInvoker>(TFunction function, in TArgs args, string group)
            where TFunction : Delegate
            where TInvoker : IInvoker<TFunction, TArgs>
        {
            if (IsGone(function.Target) || IsGone(TInvoker.Receiver(args)))
                return;
            try
            {
                TInvoker.Invoke(function, args);
            }
            catch (Exception e)
            {
                if (_failed.Add(function.Method))
                    Debug.LogError($"[Dispatch] {NameOf(function.Method)} threw in the group {group}, called with Dispatch.Call (reported once): {e}");
            }
        }

        private static GroupCalls CallsOf(Delegate function)
        {
            if (function.Target is null && _targets.TryGetValue(function, out GroupCalls? known))
                return known;
            MethodInfo method = function.Method;
            if (!_groupNames.TryGetValue(method, out string? name))
                _groupNames[method] = name = GroupOf(method) ?? DefaultGroup;
            GroupCalls calls = CallsOf(name);
            if (function.Target is null)
                _targets[function] = calls;
            return calls;
        }

        private static GroupCalls CallsOf(string group)
        {
            if (!_groups.TryGetValue(group, out GroupCalls? calls))
                _groups[group] = calls = new GroupCalls(group);
            return calls;
        }

        // Runs what waits for the group; calls made meanwhile wait for the next frame. A group that is off drops them.
        internal static void RunCalls(string group, bool runs)
        {
            if (!_groups.TryGetValue(group, out GroupCalls? calls) || calls.Waiting.Count == 0)
                return;
            if (!runs)
            {
                calls.Waiting.Clear();
                if (_failed.Add(group))
                    Debug.LogWarning($"[Dispatch] The group {group} is turned off: calls to its functions are dropped (reported once).");
                return;
            }
            long start = FrameTimings.Start();
            int count = calls.Waiting.Count;
            calls.Waiting.MoveTo(calls.Running);
            calls.Running.Run(group);
            _callsStep.Add(FrameTimeKind.System, "Dispatch.Call", start, count);
        }

        // Runs the calls that waited for this frame outside a group: put off by CallDirect, or their group is gone.
        internal static void BeginFrame()
        {
            if (_postponed.Count > 0)
            {
                (_postponed, _resumed) = (_resumed, _postponed);
                _resumed.RunDirect();
            }
            List<GroupCalls>? gone = null;
            foreach (GroupCalls calls in _groups.Values)
                if (calls.Waiting.Count > 0 && !calls.Exists)
                    (gone ??= new()).Add(calls);
            if (gone is null)
                return;
            foreach (GroupCalls calls in gone)
            {
                calls.Waiting.MoveTo(calls.Running);
                calls.Running.RunDirect();
            }
        }

        internal static void Clear()
        {
            _groups.Clear();
            _targets.Clear();
            _groupNames.Clear();
            _failed.Clear();
            _direct.Clear();
            _postponed.Clear();
            _resumed.Clear();
        }

        internal static string NameOf(MethodInfo method) => method.DeclaringType is { } type ? $"{type.Name}.{method.Name}" : method.Name;

        // The group the function or its class asks for, or null.
        internal static string? GroupOf(MethodInfo? method) =>
            method is null ? null : method.GetCustomAttribute<DispatchGroupAttribute>()?.Name ?? GroupOf(method.DeclaringType);

        internal static string? GroupOf(Type? type)
        {
            for (; type is not null; type = type.DeclaringType)
                if (type.GetCustomAttribute<DispatchGroupAttribute>(true) is { } group)
                    return group.Name;
            return null;
        }

        private static bool IsGone(object? target) => target switch
        {
            null => false,
            Actor actor => !actor.IsValid,
            IComponent and not Transform => ActorRegistry.GetOwner(target) is null,
            _ => false,
        };
    }
}
