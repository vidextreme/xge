// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;

namespace xg
{
    // A field of a Step class or a parameter of a function that the graph sets.
    public sealed class StepParam
    {
        public string Name = string.Empty;
        public string Label = string.Empty;
        public Type Type = typeof(object);
        public object? Default;
        // A further slot (SlotRef or Actor): picked, not typed in.
        public bool IsSlot;
        // The component type a slot parameter needs; null for any actor.
        public Type? SlotType;
        public string[] FormerNames = Array.Empty<string>();
        internal FieldInfo? Field;
        internal ParameterInfo? Parameter;

        public ICustomAttributeProvider Attributes => (ICustomAttributeProvider?)Field ?? Parameter!;
    }

    // A Step class, [Step] function, ICondition class or [Condition] function.
    public sealed class StepInfo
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
        public Type? Class;
        public MethodInfo? Method;
        // The component type it acts on; null for any actor.
        public Type? SlotType;
        // False for functions that act on no slot (nothing in the signature asks for one).
        public bool UsesSlot = true;
        public bool SendsSignals = true;
        public string[] FormerKeys = Array.Empty<string>();
        public readonly List<StepParam> Params = new();

        public bool IsFunction => Method is not null;
        public string SlotKey => SlotType is null ? string.Empty : StepCatalog.KeyOf(SlotType);

        public StepParam? Param(string name)
        {
            foreach (StepParam param in Params)
                if (param.Name == name)
                    return param;
            foreach (StepParam param in Params)
                if (Array.IndexOf(param.FormerNames, name) >= 0)
                    return param;
            return null;
        }
    }

    // Every Step, condition and signal enum of this module: the kit's own and the project scripts'. Methods whose signature
    // can't work are listed in Problems and in the Console.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    public static class StepCatalog
    {
        private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        private static readonly Dictionary<string, StepInfo> _steps = new();
        private static readonly Dictionary<string, StepInfo> _conditions = new();
        private static readonly List<Type> _signals = new();
        private static readonly List<string> _problems = new();
        private static int _assemblies = -1;

        // Changes when the scripts bring other Steps.
        public static int Version { get; private set; }

        public static IReadOnlyCollection<StepInfo> Steps { get { Refresh(); return _steps.Values; } }
        public static IReadOnlyCollection<StepInfo> Conditions { get { Refresh(); return _conditions.Values; } }
        public static IReadOnlyList<Type> Signals { get { Refresh(); return _signals; } }
        public static IReadOnlyList<string> Problems { get { Refresh(); return _problems; } }

        public static string KeyOf(Type type) => $"{type.FullName}, {type.Assembly.GetName().Name}";
        public static string KeyOf(MethodInfo method) => $"{method.DeclaringType!.FullName}.{method.Name}, {method.DeclaringType.Assembly.GetName().Name}";

        public static StepInfo? FindStep(string key) => Find(_steps, key);
        public static StepInfo? FindCondition(string key) => Find(_conditions, key);

        private static StepInfo? Find(Dictionary<string, StepInfo> from, string key)
        {
            if (key.Length == 0)
                return null;
            Refresh();
            if (from.TryGetValue(key, out StepInfo? info))
                return info;
            foreach (StepInfo candidate in from.Values)
                if (Array.IndexOf(candidate.FormerKeys, key) >= 0)
                    return candidate;
            return null;
        }

        public static Type? FindSignals(string key)
        {
            if (key.Length == 0)
                return null;
            Refresh();
            foreach (Type type in _signals)
                if (KeyOf(type) == key)
                    return type;
            int comma = key.LastIndexOf(',');
            string fullName = comma > 0 ? key[..comma].Trim() : key;
            foreach (Type type in _signals)
                if (type.GetCustomAttributes<FormerlyNamedAttribute>(false).Any(a => a.FullName == fullName))
                    return type;
            return null;
        }

        // The current name of a signal value saved under name, or null when the enum doesn't have it.
        public static string? FindSignal(Type signals, string name)
        {
            foreach (FieldInfo field in signals.GetFields(BindingFlags.Public | BindingFlags.Static))
                if (field.Name == name || field.GetCustomAttributes<FormerlyNamedAttribute>(false).Any(a => a.FullName == name))
                    return field.Name;
            return null;
        }

        // Looks again when this module loaded other assemblies since.
        public static void Refresh(bool force = false)
        {
            Assembly kit = typeof(StepCatalog).Assembly;
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(kit) ?? AssemblyLoadContext.Default;
            int count = context.Assemblies.Count();
            if (count == _assemblies && !force)
                return;
            _assemblies = count;
            _steps.Clear();
            _conditions.Clear();
            _signals.Clear();
            _problems.Clear();
            string kitName = kit.GetName().Name!;
            foreach (Assembly assembly in context.Assemblies.ToArray())
                if (!assembly.IsDynamic && (assembly == kit || CanHoldSteps(assembly, kitName)))
                    Scan(assembly);
            Version++;
        }

        // A NativeAOT build can't tell what an assembly references, so there only the .NET libraries are left out.
        private static bool CanHoldSteps(Assembly assembly, string kitName)
        {
            if (RuntimeFeature.IsDynamicCodeSupported)
                return assembly.GetReferencedAssemblies().Any(a => a.Name == kitName);
            string name = assembly.GetName().Name ?? string.Empty;
            return !name.StartsWith("System", StringComparison.Ordinal) && !name.StartsWith("Microsoft.", StringComparison.Ordinal) && name is not ("mscorlib" or "netstandard");
        }

        private static void Scan(Assembly assembly)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t is not null).ToArray()!;
            }
            foreach (Type type in types)
            {
                if (type.IsEnum)
                {
                    if (type.IsDefined(typeof(SignalAttribute), false))
                        _signals.Add(type);
                    continue;
                }
                if (type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false } && type.GetConstructor(Type.EmptyTypes) is not null)
                {
                    if (typeof(IStep).IsAssignableFrom(type) && type != typeof(FunctionStep))
                        Add(_steps, FromClass(type, type.GetCustomAttribute<StepAttribute>(false), null));
                    else if (typeof(ICondition).IsAssignableFrom(type))
                        Add(_conditions, FromClass(type, null, type.GetCustomAttribute<ConditionAttribute>(false)));
                }
                if (type.IsGenericTypeDefinition)
                    continue;
                foreach (MethodInfo method in type.GetMethods(Methods))
                {
                    if (method.GetCustomAttribute<StepAttribute>(false) is { } step)
                        AddMethod(_steps, method, step, null);
                    if (method.GetCustomAttribute<ConditionAttribute>(false) is { } condition)
                        AddMethod(_conditions, method, null, condition);
                }
            }
        }

        private static void Add(Dictionary<string, StepInfo> to, StepInfo info) => to[info.Key] = info;

        private static void AddMethod(Dictionary<string, StepInfo> to, MethodInfo method, StepAttribute? step, ConditionAttribute? condition)
        {
            string what = step is not null ? "[Step]" : "[Condition]";
            string name = $"{method.DeclaringType!.FullName}.{method.Name}";
            string? problem = FromMethod(method, step, condition, out StepInfo info);
            if (problem is null && to.ContainsKey(info.Key))
                problem = $"{method.DeclaringType.Name} has two {what} methods named {method.Name}";
            if (problem is null)
            {
                to[info.Key] = info;
                return;
            }
            _problems.Add($"{name}: {problem}");
            Debug.LogError($"[Choreo] {what} {name} can't be used: {problem}");
        }

        private static StepInfo FromClass(Type type, StepAttribute? step, ConditionAttribute? condition)
        {
            string trimmed = type.Name.Length > 4 && type.Name.EndsWith("Step", StringComparison.Ordinal) ? type.Name[..^4] : type.Name;
            StepInfo info = new()
            {
                Key = KeyOf(type),
                Class = type,
                Title = step?.Name ?? condition?.Name ?? Nicify(trimmed),
                Category = step?.Category ?? condition?.Category ?? (type.Assembly == typeof(StepCatalog).Assembly ? "General" : "Project"),
                Note = step?.Note ?? string.Empty,
                Tooltip = step?.Tooltip ?? condition?.Tooltip ?? string.Empty,
                Icon = step?.Icon ?? string.Empty,
                Preview = step?.Preview ?? condition?.Preview ?? false,
                Duration = step?.Duration ?? 0.0f,
                GivesActor = step?.GivesActor ?? false,
                SendsSignals = type.Assembly != typeof(StepCatalog).Assembly || step?.Signals == true,
                FormerKeys = type.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => $"{a.FullName}, {type.Assembly.GetName().Name}").ToArray(),
            };
            for (Type? t = type; t is not null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Step<>))
                    info.SlotType = t.GetGenericArguments()[0];
            if (info.SlotType == typeof(Actor))
                info.SlotType = null;
            if (type.Assembly == typeof(StepCatalog).Assembly)
                info.UsesSlot = info.SlotType is not null || step?.OnSlot == true;
            object? defaults = null;
            try
            {
                defaults = Activator.CreateInstance(type);
            }
            catch (Exception e)
            {
                Debug.LogError($"[Choreo] {type.FullName} can't be created: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}");
            }
            foreach (FieldInfo field in ReloadState.VisibleFields(type))
            {
                if (field.IsInitOnly || field.IsDefined(typeof(LiveValueAttribute), false))
                    continue;
                StepParam param = new()
                {
                    Name = field.Name,
                    Label = Nicify(field.Name),
                    Type = field.FieldType,
                    Field = field,
                    FormerNames = field.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => a.FullName).ToArray(),
                };
                if (!DescribeSlot(param) && !CanSet(field.FieldType))
                    continue;
                param.Default = param.IsSlot || defaults is null ? null : field.GetValue(defaults);
                info.Params.Add(param);
            }
            return info;
        }

        private static string? FromMethod(MethodInfo method, StepAttribute? step, ConditionAttribute? condition, out StepInfo info)
        {
            Type owner = method.DeclaringType!;
            string assembly = owner.Assembly.GetName().Name!;
            info = new StepInfo
            {
                Key = KeyOf(method),
                Method = method,
                Title = step?.Name ?? condition?.Name ?? Nicify(method.Name),
                Category = step?.Category ?? condition?.Category ?? Nicify(owner.Name),
                Note = step?.Note ?? string.Empty,
                Tooltip = step?.Tooltip ?? condition?.Tooltip ?? string.Empty,
                Icon = step?.Icon ?? string.Empty,
                Preview = step?.Preview ?? condition?.Preview ?? false,
                Duration = step?.Duration ?? 0.0f,
                UsesSlot = false,
                FormerKeys = method.GetCustomAttributes<FormerlyNamedAttribute>(false)
                    .Select(a => a.FullName.Contains('.') ? $"{a.FullName}, {assembly}" : $"{owner.FullName}.{a.FullName}, {assembly}")
                    .Concat(owner.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => $"{a.FullName}.{method.Name}, {assembly}")).ToArray(),
            };
            if (method.IsGenericMethodDefinition)
                return "it is generic";
            if (!method.IsStatic)
            {
                if (!typeof(IComponent).IsAssignableFrom(owner))
                    return $"it is an instance method, and {owner.Name} isn't a component. Make it static";
                info.SlotType = owner;
                info.UsesSlot = true;
            }
            bool slotSeen = !method.IsStatic;
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                Type type = parameter.ParameterType;
                if (type.IsByRef)
                    return $"the parameter {parameter.Name} is passed by ref";
                if (type == typeof(StepContext))
                    continue;
                if (type == typeof(CancellationToken))
                {
                    if (condition is not null)
                        return "a condition can't be cancelled, so it takes no CancellationToken";
                    continue;
                }
                StepParam param = new()
                {
                    Name = parameter.Name ?? $"arg{parameter.Position}",
                    Label = Nicify(parameter.Name ?? "Value"),
                    Type = type,
                    Parameter = parameter,
                    FormerNames = parameter.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => a.FullName).ToArray(),
                };
                if (DescribeSlot(param))
                {
                    if (!slotSeen && type != typeof(Actor))
                    {
                        slotSeen = true;
                        info.SlotType = param.SlotType;
                        info.UsesSlot = true;
                        continue;
                    }
                }
                else if (!CanSet(type))
                    return $"the parameter {parameter.Name} is a {type.Name}, which can't be edited";
                else
                    param.Default = parameter.HasDefaultValue && parameter.DefaultValue is { } value
                        ? (type.IsEnum ? Enum.ToObject(type, value) : value)
                        : ChoreoValues.Default(type);
                info.Params.Add(param);
            }
            Type result = method.ReturnType;
            if (condition is not null)
                return result == typeof(bool) ? null : $"it returns {result.Name}, and a condition must return bool";
            Type inner = result.IsGenericType && (result.GetGenericTypeDefinition() == typeof(Task<>) || result.GetGenericTypeDefinition() == typeof(ValueTask<>)
                || result.GetGenericTypeDefinition() == typeof(Operation<>)) ? result.GetGenericArguments()[0] : result;
            info.GivesActor = inner == typeof(Actor);
            bool supported = result == typeof(void) || inner == typeof(bool) || inner == typeof(Actor)
                || result == typeof(Task) || result == typeof(ValueTask) || result == typeof(Operation);
            if (result == typeof(void) && method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false))
                return "it is async void, so nobody can tell when it finishes. Return Task";
            return supported ? null : $"it returns {result.Name}. Use void, bool, Actor, Task, ValueTask or Operation";
        }

        private static bool DescribeSlot(StepParam param)
        {
            if (param.Type == typeof(SlotRef) || param.Type == typeof(Actor))
                param.IsSlot = true;
            else if (param.Type.IsGenericType && param.Type.GetGenericTypeDefinition() == typeof(SlotRef<>))
            {
                param.IsSlot = true;
                Type wanted = param.Type.GetGenericArguments()[0];
                param.SlotType = wanted == typeof(Actor) ? null : wanted;
            }
            return param.IsSlot;
        }

        private static bool CanSet(Type type) =>
            type.IsEnum || type == typeof(string) || Type.GetTypeCode(type) is not (TypeCode.Object or TypeCode.Empty or TypeCode.DateTime or TypeCode.DBNull)
            || (type.IsValueType && !type.IsGenericType) || SerializedValues.Is(type);

        // "OpenDoor" / "_openDoor" -> "Open Door".
        public static string Nicify(string name)
        {
            string trimmed = name.TrimStart('_');
            StringBuilder builder = new(trimmed.Length + 4);
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (i == 0)
                    builder.Append(char.ToUpperInvariant(trimmed[i]));
                else if (char.IsUpper(trimmed[i]) && !char.IsUpper(trimmed[i - 1]))
                    builder.Append(' ').Append(trimmed[i]);
                else
                    builder.Append(trimmed[i]);
            }
            return builder.ToString();
        }
    }

    // Runs one [Step] function: called on start, over when it returns or its work completes. Code after an await runs on
    // the main thread, inside the play's update.
    internal sealed class FunctionStep : IStep
    {
        private readonly StepInfo _info;
        private readonly object?[] _args;
        private Task? _task;
        private Operation? _operation;

        // The set values by parameter position.
        internal readonly object?[] Values;
        internal readonly SlotRef[] Slots;

        public FunctionStep(StepInfo info)
        {
            _info = info;
            int count = info.Method!.GetParameters().Length;
            _args = new object?[count];
            Values = new object?[count];
            Slots = new SlotRef[count];
        }

        public void Start(StepContext context)
        {
            object? target = null;
            if (!_info.Method!.IsStatic)
                target = context.Slot.Object;
            ChoreoStepRun run = context.Run!;
            run.Pump = new ChoreoPump();
            object? result;
            using (run.Pump.Enter())
                result = Invoke(_info, target, _args, Values, Slots, context);
            switch (result)
            {
                case null when _info.Method.ReturnType == typeof(void):
                    context.End(true, 0.0f);
                    return;
                case bool success:
                    context.End(success, 0.0f);
                    return;
                case Actor actor:
                    context.SetResult(actor);
                    context.End(true, 0.0f);
                    return;
                case Operation operation:
                    _operation = operation;
                    break;
                case Task task:
                    _task = task;
                    break;
                case ValueTask task:
                    _task = task.AsTask();
                    break;
                case ValueTask<bool> task:
                    _task = task.AsTask();
                    break;
                case ValueTask<Actor> task:
                    _task = task.AsTask();
                    break;
                default:
                    context.End(false, 0.0f);
                    return;
            }
            Poll(context);
        }

        // Fills the arguments and calls the function. A thrown exception comes through as it is.
        internal static object? Invoke(StepInfo info, object? target, object?[] args, object?[] values, SlotRef[] slots, StepContext context)
        {
            ParameterInfo[] parameters = info.Method!.GetParameters();
            bool slotSeen = !info.Method.IsStatic;
            for (int i = 0; i < parameters.Length; i++)
            {
                Type type = parameters[i].ParameterType;
                if (type == typeof(StepContext))
                    args[i] = context;
                else if (type == typeof(CancellationToken))
                    args[i] = context.CancellationToken;
                else if (type == typeof(Actor))
                    args[i] = slots[i].Actor;
                else if (type == typeof(SlotRef) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(SlotRef<>)))
                {
                    SlotRef slot = slotSeen ? slots[i] : context.Slot;
                    slotSeen = true;
                    args[i] = type == typeof(SlotRef) ? slot : Activator.CreateInstance(type, slot);
                }
                else
                    args[i] = values[i];
            }
            return info.Method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, args, null);
        }

        // Ends the run once the awaited work is done.
        internal void Poll(StepContext context)
        {
            if (_operation is { } operation && operation.IsDone)
            {
                _operation = null;
                if (operation.Status == OperationStatus.Failed)
                    Debug.LogError($"[Choreo] {_info.Title} failed: {operation.Error}");
                bool success = operation.Status == OperationStatus.Succeeded;
                if (operation is Operation<bool> flag)
                    success &= flag.Result;
                else if (operation is Operation<Actor> made)
                {
                    context.SetResult(made.Result);
                    success &= made.Result is not null;
                }
                context.End(success, 0.0f);
            }
            else if (_task is { IsCompleted: true } task)
            {
                _task = null;
                if (task.IsFaulted)
                    Debug.LogException(task.Exception!.InnerException ?? task.Exception);
                bool success = task.IsCompletedSuccessfully;
                if (task is Task<bool> flag)
                    success = success && flag.Result;
                else if (task is Task<Actor?> made)
                {
                    context.SetResult(success ? made.Result : null);
                    success = success && made.Result is not null;
                }
                context.End(success, context.Leftover);
            }
        }

        public void TryEnd()
        {
        }

        // Work that ignores its CancellationToken goes on alone; its errors are still reported.
        internal void Abandon(ChoreoPump? pump)
        {
            if (_task is { IsCompleted: false } task)
            {
                if (pump is not null)
                    ChoreoSystem.Adopt(pump, task);
                task.ContinueWith(static t => Debug.LogException(t.Exception!.InnerException ?? t.Exception), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
            _task = null;
            _operation = null;
        }
    }

    // Brings the code after an await back to the main thread, into the update of the play that runs it.
    internal sealed class ChoreoPump : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Call, object? State)> _posted = new();

        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue((d, state));
        public override void Send(SendOrPostCallback d, object? state) => d(state);
        public override SynchronizationContext CreateCopy() => this;

        internal Scope Enter()
        {
            Scope scope = new(Current);
            SetSynchronizationContext(this);
            return scope;
        }

        internal void Drain()
        {
            if (_posted.IsEmpty)
                return;
            using Scope scope = Enter();
            while (_posted.TryDequeue(out (SendOrPostCallback Call, object? State) next))
            {
                try
                {
                    next.Call(next.State);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        internal readonly struct Scope : IDisposable
        {
            private readonly SynchronizationContext? _before;
            public Scope(SynchronizationContext? before) => _before = before;
            public void Dispose() => SetSynchronizationContext(_before);
        }
    }
}
