// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // Shows a method as a Step in the Choreo Graph's Create menu, or names a Step class there. Methods are static or belong
    // to a component, and return void, bool, an Actor, or a Task, ValueTask or Operation (of a bool or an Actor).
    [ScriptBase("A static async method marked [Step]: a Step of a Choreo Graph that ends when the method returns.", Label = "Step Function", Order = 51)]
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
    public sealed class StepAttribute : Attribute
    {
        public StepAttribute(string? name = null) => Name = name;

        public string? Name { get; }
        public string? Category { get; set; }
        // Shows under the node in the graph until one is written there.
        public string? Note { get; set; }
        public string? Tooltip { get; set; }
        public string? Icon { get; set; }
        // Safe to run in the editor's preview. Others are only acted out there.
        public bool Preview { get; set; }
        // How long the Step takes in seconds, when that is known.
        public float Duration { get; set; }
        // For a Step class that calls SetResult with an actor.
        public bool GivesActor { get; set; }
        // The engine's own Steps only: it acts on a slot though it asks for no component, or sends signals. A project's Steps
        // always do both.
        public bool OnSlot { get; set; }
        public bool Signals { get; set; }
    }

    // Shows a method that returns bool as a condition of a Pick. It should only look, not change anything.
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
    public sealed class ConditionAttribute : Attribute
    {
        public ConditionAttribute(string? name = null) => Name = name;

        public string? Name { get; }
        public string? Category { get; set; }
        public string? Tooltip { get; set; }
        public bool Preview { get; set; }
    }

    // Marks an enum whose values Steps send with SendSignal.
    [AttributeUsage(AttributeTargets.Enum)]
    public sealed class SignalAttribute : Attribute
    {
    }

    // A field or property of a Step class that the Choreo Graph Editor shows while the Step runs. A property must only
    // return a value.
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class LiveValueAttribute : Attribute
    {
    }

    // What a signal can be about. Actor implements it; project classes can too.
    public interface IContextObject
    {
    }

    public enum StepEnd : byte
    {
        Finished,
        Failed,
        Stopped,
    }

    // The reference in a slot: a component of the type the slot or Step asks for, or the actor of a plain slot. Object is
    // null once it is destroyed.
    public readonly struct SlotRef
    {
        private readonly object? _object;
        private readonly Actor? _actor;

        internal SlotRef(Actor? actor, object? target, Type type, string name)
        {
            _actor = actor;
            _object = target;
            Type = type;
            Name = name;
        }

        public Actor? Actor => _actor is { IsValid: true } ? _actor : null;

        public object? Object => _actor is { IsValid: true } && (ReferenceEquals(_object, _actor) || _object is Transform || _actor.Holds(_object)) ? _object : null;

        public Type Type { get; }
        public string Name { get; }
        public bool IsEmpty => Object is null;

        public T? Get<T>() where T : class => Actor is { } actor ? actor.ComponentAnywhere(typeof(T)) as T : null;

        public bool TryGet<T>([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? component) where T : class
        {
            component = Get<T>();
            return component is not null;
        }

        public override string ToString() => Actor is { } actor ? $"{Name} = {actor.Name}" : $"{Name} (empty)";
    }

    public readonly struct SlotRef<T> where T : class
    {
        private readonly SlotRef _slot;

        public SlotRef(SlotRef slot) => _slot = slot;

        public Actor? Actor => _slot.Actor;
        // Valid when the Step starts. Can become null when it is destroyed while the Step runs.
        public T Object => (_slot.Object as T)!;
        public Type Type => typeof(T);
        public string Name => _slot.Name;
        public bool IsEmpty => _slot.IsEmpty;

        public TOther? Get<TOther>() where TOther : class => _slot.Get<TOther>();
        public bool TryGet<TOther>([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TOther? component) where TOther : class => _slot.TryGet(out component);

        public static implicit operator SlotRef(SlotRef<T> slot) => slot._slot;
        public override string ToString() => _slot.ToString();
    }

    // Everything the driver calls on a running Step. Derive from Step or Step<T> instead of implementing this.
    public interface IStep
    {
        void Initialize(StepContext context) { }
        void Start(StepContext context);
        void Update(float deltaTime) { }
        void LateUpdate(float deltaTime) { }
        void ReceiveMessage<T>(T payload) { }
        void Suspend() { }
        void Resume() { }
        void Mute() { }
        void Unmute() { }
        // Asked to finish. End the Step through its context, at once or after an outro.
        void TryEnd();
        void End(StepEnd end) { }
        void Release() { }
    }

    // A condition of a Pick that needs more than a function. Its public fields show in the Inspector.
    public interface ICondition
    {
        bool Check(StepContext context);
    }

    // What Step and Step<T> share: the callbacks, all empty, and what a Step may ask of its driver. A Step never sets its own
    // state.
    public abstract class StepBase : IStep
    {
        private StepContext? _context;

        protected StepContext Context => _context ?? throw new InvalidOperationException("The Step isn't part of a play yet.");
        protected Actor Self => Context.Self;
        protected ChoreoSender Choreo => Context.Choreo;
        protected Blackboard Blackboard => Context.Blackboard;
        protected float ElapsedTime => Context.ElapsedTime;
        protected bool Muted => Context.Muted;

        // It has finished, and the flow goes on. leftover is time it didn't need, which the next Step gets.
        protected void End(float leftover = 0.0f) => Context.End(true, leftover);
        protected void Fail() => Context.End(false, 0.0f);
        // The next Step starts now, while this one keeps running.
        protected void Continue() => Context.Continue();
        protected void SetResult(Actor? actor) => Context.SetResult(actor);

        protected virtual void OnInitialize() { }
        protected virtual void OnUpdate(float deltaTime) { }
        protected virtual void OnLateUpdate(float deltaTime) { }
        protected virtual void OnReceiveMessage<T>(T payload) { }
        protected virtual void OnSuspend() { }
        protected virtual void OnResume() { }
        protected virtual void OnMute() { }
        protected virtual void OnUnmute() { }
        protected virtual void OnTryEnd() => End();
        protected virtual void OnEnd(StepEnd end) { }
        protected virtual void OnRelease() { }

        internal abstract void StartWith(StepContext context);

        void IStep.Initialize(StepContext context)
        {
            _context = context;
            OnInitialize();
        }

        void IStep.Start(StepContext context)
        {
            _context = context;
            StartWith(context);
        }

        void IStep.Update(float deltaTime) => OnUpdate(deltaTime);
        void IStep.LateUpdate(float deltaTime) => OnLateUpdate(deltaTime);
        void IStep.ReceiveMessage<T>(T payload) => OnReceiveMessage(payload);
        void IStep.Suspend() => OnSuspend();
        void IStep.Resume() => OnResume();
        void IStep.Mute() => OnMute();
        void IStep.Unmute() => OnUnmute();
        void IStep.TryEnd() => OnTryEnd();
        void IStep.End(StepEnd end) => OnEnd(end);
        void IStep.Release() => OnRelease();
    }

    // Base for a project's own Steps: override what it needs and call End() when it has finished. Public fields show in the
    // Choreo Graph Editor. It acts on any actor; derive from Step<T> when it needs a component.
    [ScriptBase("A Step of a Choreo Graph with its own lifecycle. Override OnStart and OnUpdate, and call End() when it has finished.", Label = "Step", Order = 50)]
    public abstract class Step : StepBase
    {
        protected SlotRef Slot => Context.Slot;

        internal override void StartWith(StepContext context) => OnStart(context.Slot);

        [ScriptBase("A flow reached the Step. Called again on every pass of a loop.", Kind = ScriptBaseKind.Lifecycle, Order = 0)]
        protected virtual void OnStart(SlotRef slot) { }
    }

    public abstract class Step<T> : StepBase where T : class
    {
        protected SlotRef<T> Slot => new(Context.Slot);

        internal override void StartWith(StepContext context) => OnStart(new SlotRef<T>(context.Slot));

        protected virtual void OnStart(SlotRef<T> slot) { }
    }

    // Lets a running Step send signals. It belongs to that one Step, so the driver knows who sent them.
    public sealed class ChoreoSender
    {
        private readonly StepContext _context;

        internal ChoreoSender(StepContext context) => _context = context;

        // Fires this Step's own pin for the value, when it shows one.
        public void SendSignal<TSignal>(TSignal signal, IContextObject? about = null) where TSignal : struct, Enum =>
            _context.Play.SendSignal(_context, typeof(TSignal), SignalName<TSignal>.Of(signal), about);

        // Starts the Graph Signal nodes of this play that wait for the value.
        public void SendGraphSignal<TSignal>(TSignal signal, IContextObject? about = null) where TSignal : struct, Enum =>
            _context.Play.SendGraphSignal(typeof(TSignal), SignalName<TSignal>.Of(signal), about);
    }

    internal static class SignalName<TSignal> where TSignal : struct, Enum
    {
        private static readonly Dictionary<TSignal, string> _names = new();

        public static string Of(TSignal value)
        {
            if (!_names.TryGetValue(value, out string? name))
                _names[value] = name = value.ToString();
            return name;
        }
    }

    // What a running Step knows: who it acts on, the Blackboard, its time and random numbers. Never use global clocks or
    // random calls in a Step.
    public sealed class StepContext
    {
        private readonly List<Waiter> _waiters = new();
        private CancellationTokenSource? _cancel;

        private readonly record struct Waiter(float Until, TaskCompletionSource Source);

        internal StepContext(ChoreoPlay play)
        {
            Play = play;
            Choreo = new ChoreoSender(this);
        }

        internal ChoreoStepRun? Run;
        internal IContextObject? Signal;
        internal float Leftover;

        internal ChoreoPlay Play { get; }

        public ChoreoSender Choreo { get; }
        public Actor Self => Play.Self;
        public Blackboard Blackboard => Play.Blackboard;
        public bool Muted => Play.IsMuted;
        public SlotRef Slot { get; internal set; }

        // Seconds since the Step started, without the time it was suspended.
        public float ElapsedTime => Run?.Elapsed ?? 0.0f;

        // Random numbers of this play.
        public ref Pcg32 Random => ref Play.Random;

        // Cancelled when the Step is stopped.
        public CancellationToken CancellationToken => (_cancel ??= new CancellationTokenSource()).Token;

        // The slot's actor, by the slot's name.
        public SlotRef GetSlot(string name) => Play.SlotByName(name);

        // What the signal that started this flow was about.
        public bool TryGetSignal([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IContextObject? about)
        {
            about = Signal;
            return about is not null;
        }

        // Waits in the play's own time: stands still while it is suspended, and is cancelled when it stops.
        public Task Wait(float seconds)
        {
            if (Run is null || Run.IsOver)
                return Task.FromCanceled(new CancellationToken(true));
            float until = Math.Max(Run.WaitedTo, 0.0f) + Math.Max(seconds, 0.0f);
            if (until <= Run.Elapsed)
            {
                Run.WaitedTo = until;
                Leftover = Run.Elapsed - until;
                return Task.CompletedTask;
            }
            TaskCompletionSource source = new();
            _waiters.Add(new Waiter(until, source));
            return source.Task;
        }

        public void SetResult(Actor? actor)
        {
            if (Run is not null)
                Run.Result = actor;
        }

        internal void End(bool success, float leftover)
        {
            if (Run is { } run)
                Play.RequestEnd(run, success, leftover);
        }

        internal void Continue()
        {
            if (Run is { } run)
                Play.Release(run);
        }

        // Completes the waits that are due, earliest first.
        internal void PumpWaits()
        {
            while (Run is { IsOver: false } run)
            {
                int next = -1;
                for (int i = 0; i < _waiters.Count; i++)
                    if (_waiters[i].Until <= run.Elapsed && (next < 0 || _waiters[i].Until < _waiters[next].Until))
                        next = i;
                if (next < 0)
                    return;
                Waiter due = _waiters[next];
                _waiters.RemoveAt(next);
                run.WaitedTo = due.Until;
                Leftover = run.Elapsed - due.Until;
                due.Source.TrySetResult();
                run.Pump?.Drain();
                if (!run.IsOver)
                    run.WaitedTo = run.Elapsed;
            }
        }

        internal void Cancel()
        {
            _cancel?.Cancel();
            foreach (Waiter waiter in _waiters.ToArray())
                waiter.Source.TrySetCanceled();
            _waiters.Clear();
        }

        internal void Reset()
        {
            _waiters.Clear();
            _cancel = null;
            Leftover = 0.0f;
        }
    }
}
