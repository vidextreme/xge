// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.math;

namespace xg
{
    public enum ChoreoRecordKind : byte
    {
        Play,
        StepStart,
        StepRelease,
        StepTryEnd,
        StepEnd,
        Ignored,
        Choice,
        CompositionStart,
        CompositionEnd,
        Signal,
        GraphSignal,
        Value,
        Suspend,
        Resume,
        Mute,
        Unmute,
        Stop,
        Paused,
        Warning,
        End,
    }

    // One decision of a play: what started, finished, was chosen, signalled or stopped. Every one goes through
    // ChoreoPlay.Decide, in order. Node is the node's id in the graph, Run tells runs of the same node apart.
    public readonly record struct ChoreoRecord(int Play, ChoreoRecordKind Kind, float Time, string Node, int Run, string Detail);

    // One Step object doing its work for one actor.
    internal sealed class ChoreoStepRun
    {
        public ChoreoNodeRun Owner = null!;
        public IStep? Step;
        public StepContext Context = null!;
        public SlotRef Slot;
        public float Elapsed;
        public float WaitedTo;
        public float ActedFor;
        public long Frame;
        public bool IsEnding;
        public bool IsOver;
        public bool Started;
        public bool EndAsked;
        public bool EndSuccess;
        public float EndLeftover;
        public float EndingFor;
        public Actor? Result;
        public ChoreoPump? Pump;
        public bool ActedOut => Step is null;
    }

    // One pass of a flow through a Step: one ChoreoStepRun, or one per actor of a slot that holds many.
    internal sealed class ChoreoNodeRun
    {
        public int Id;
        public ChoreoGraph.Node Node = null!;
        public ChoreoScope Scope = null!;
        public IContextObject? Signal;
        public readonly List<ChoreoStepRun> Parts = new();
        public int Open;
        public bool Released;
        public bool Failed;
        public bool Starting;
        public float Carry;
    }

    // The flows one branch of a composition (or the play itself) started. It is done when none of them is left.
    internal sealed class ChoreoScope
    {
        public ChoreoGroup? Owner;
        public int Branch;
        public int Active;
        public bool Failed;
        public bool Closed;
        // Called when nothing of it is left.
        public Action? Ended;
        public float Carry;
        public long CarryFrame = -1;
    }

    // A composition or subpage that plays.
    internal sealed class ChoreoGroup
    {
        public int Id;
        public ChoreoGraph.Node Node = null!;
        public ChoreoScope Outer = null!;
        public IContextObject? Signal;
        public readonly List<ChoreoScope> Scopes = new();
        public int Index;
        public int Open;
        public bool Failed;
        // What it lived with is over: it starts nothing more and the flow doesn't go on from it.
        public bool Ending;
        public float Started;
    }

    // Everything started by one Play() of a graph: its flows, running Steps, slots and Blackboard. All state lives here and in
    // the classes above, apart from the Step objects' own fields.
    public sealed class ChoreoPlay
    {
        // How many nodes flows may reach in one frame before the play counts as stuck in a loop.
        public const int MaxNodesPerFrame = 10000;
        // How long the outros of a stopped play may take, in seconds.
        public const float OutroLimit = 5.0f;
        // What an acted out Step takes when its time isn't known.
        public const float ActedOutSeconds = 1.0f;

        private enum ItemKind : byte
        {
            Flow,
            Drained,
        }

        private struct Item
        {
            public ItemKind Kind;
            public ChoreoGraph.Node Node;
            public ChoreoGraph.Wire? Wire;
            public ChoreoScope Scope;
            public IContextObject? Signal;
            public float Carry;
            public bool Released;
        }

        private struct PendingSignal
        {
            public ChoreoStepRun? From;
            public Type Type;
            public string Name;
            public IContextObject? About;
            public Action? Done;
        }

        private readonly List<Item> _queue = new();
        private int _head;
        private readonly List<ChoreoNodeRun> _runs = new();
        private readonly List<ChoreoGroup> _groups = new();
        private readonly List<PendingSignal> _signals = new();
        private readonly List<Actor>[] _slots;
        private readonly Dictionary<int, HashSet<int>> _joins = new();
        private readonly Dictionary<(int Join, int Wire), ChoreoScope> _joinScopes = new();
        private readonly int[] _lastPick;
        private readonly List<IStep>[] _pool;
        private readonly List<(IStep Step, StepContext Context)> _made = new();
        private readonly ChoreoScope _root = new();
        private int _nextRun = 1;
        private int _nodesThisFrame;
        private int _depth;
        private long _frame;
        private bool _processing;
        private bool _updating;
        private bool _failed;
        private bool _stopped;

        // The UI Document this play runs for, and where in it.
        internal object? Host;

        internal readonly ChoreoGraph Source;
        internal readonly Operation<StepEnd> Done = new();
        internal readonly ChoreoTrace? Trace;
        internal Pcg32 Random;

        internal ChoreoPlay(ChoreoGraph graph, Actor self, ChoreoDriver? driver, int id, ulong seed, bool preview, bool record)
        {
            Source = graph;
            Self = self;
            Driver = driver;
            Id = id;
            IsPreview = preview;
            Random = new Pcg32(seed, (ulong)id);
            KeepsPlaying = graph.Data.KeepPlaying && !preview;
            Trace = record ? new ChoreoTrace(graph) : null;
            _slots = new List<Actor>[graph.Slots.Length];
            for (int i = 0; i < _slots.Length; i++)
                _slots[i] = new List<Actor>();
            if (_slots.Length > 0)
                _slots[0].Add(self);
            _lastPick = new int[graph.Nodes.Length];
            Array.Fill(_lastPick, -1);
            _pool = new List<IStep>[graph.Nodes.Length];
        }

        public int Id { get; }
        public ChoreoGraph Graph => Source;
        public Actor Self { get; }
        public ChoreoDriver? Driver { get; }
        public Blackboard Blackboard { get; } = new();

        // Seconds it has played, without the time it was suspended.
        public float Time { get; private set; }
        public bool IsPreview { get; }
        public bool IsPlaying { get; private set; } = true;
        public bool IsSuspended { get; private set; }
        public bool IsMuted { get; private set; }
        // Stop was asked and the outros still play.
        public bool IsStopping { get; private set; }
        // It goes on without anything to do, until it is stopped.
        public bool KeepsPlaying { get; internal set; }
        public StepEnd Outcome { get; private set; }

        // Each decision as it is made. Used by tools, and later to keep other machines in step.
        public event Action<ChoreoRecord>? Decided;

        // One of its Steps is being called, so it can't be thrown away yet.
        internal bool IsBusy => _depth > 0 || _processing || _updating;

        internal IReadOnlyList<ChoreoNodeRun> Runs => _runs;
        internal IReadOnlyList<ChoreoGroup> Groups => _groups;
        internal List<Actor> SlotActors(int slot) => _slots[slot];
        internal HashSet<int>? JoinArrivals(int node) => _joins.GetValueOrDefault(node);
        internal ChoreoGraph.Node? HeldAt { get; private set; }

        private void Decide(ChoreoRecordKind kind, ChoreoGraph.Node? node = null, int run = 0, string detail = "")
        {
            if (Trace is null && Decided is null)
                return;
            ChoreoRecord record = new(Id, kind, Time, node?.Data.Id ?? string.Empty, run, detail);
            Trace?.Log.Add(record);
            Decided?.Invoke(record);
        }

        private string NameOf(ChoreoGraph.Node node) => $"{Source.Name}: {node.Title}";

        private void Warn(ChoreoGraph.Node? node, string message)
        {
            Debug.LogWarning($"[Choreo] {(node is null ? Source.Name : NameOf(node))} {message}");
            Decide(ChoreoRecordKind.Warning, node, 0, message);
        }

        // ------------------------------------------------------------
        // Slots
        // ------------------------------------------------------------

        // Puts an actor in a slot (a slot for many gets one more). Refused with a warning when it lacks the slot's type.
        internal bool Fill(int slot, Actor actor, bool replace, bool warn = true)
        {
            ChoreoGraph.Slot target = Source.Slots[slot];
            if (target.Type is { } type && actor.ComponentAnywhere(type) is null)
            {
                if (warn)
                    Warn(null, $"keeps the slot {target.Data.Name} as it is: {actor.Name} has no {type.Name}");
                return false;
            }
            List<Actor> actors = _slots[slot];
            if (replace || !target.Data.Many)
                actors.Clear();
            if (!actors.Contains(actor))
                actors.Add(actor);
            return true;
        }

        private List<Actor> Living(int slot)
        {
            List<Actor> actors = _slots[slot];
            for (int i = actors.Count - 1; i >= 0; i--)
                if (!actors[i].IsValid)
                    actors.RemoveAt(i);
            return actors;
        }

        internal SlotRef SlotByName(string name)
        {
            for (int i = 0; i < Source.Slots.Length; i++)
                if (Source.Slots[i].Data.Name == name)
                    return RefOf(i, null);
            Debug.LogError($"[Choreo] {Source.Name} has no slot named \"{name}\"");
            return default;
        }

        private SlotRef RefOf(int slot, Type? wanted)
        {
            ChoreoGraph.Slot source = Source.Slots[slot];
            List<Actor> actors = Living(slot);
            return Reference(actors.Count > 0 ? actors[0] : null, wanted ?? source.Type, source.Data.Name);
        }

        private static SlotRef Reference(Actor? actor, Type? type, string name) =>
            new(actor, type is null ? actor : actor?.ComponentAnywhere(type), type ?? typeof(Actor), name);

        // ------------------------------------------------------------
        // Starting, stopping, suspending
        // ------------------------------------------------------------

        internal void Begin()
        {
            Decide(ChoreoRecordKind.Play);
            foreach (ChoreoGraph.Node node in Source.Nodes)
                if (node.Step is { } step && !ActsOut(node))
                    (_pool[node.Index] = new List<IStep>()).Add(Make(node, step));
            if (Source.Start is { } start)
                Send(start.Next, _root, 0.0f, null);
            Process();
        }

        public void Suspend()
        {
            ScriptThread.CheckMain("ChoreoPlay.Suspend");
            if (!IsPlaying || IsSuspended)
                return;
            IsSuspended = true;
            Decide(ChoreoRecordKind.Suspend);
            ForEachRunning(static step => step.Suspend());
        }

        public void Resume()
        {
            ScriptThread.CheckMain("ChoreoPlay.Resume");
            if (!IsPlaying || !IsSuspended)
                return;
            IsSuspended = false;
            Decide(ChoreoRecordKind.Resume);
            ForEachRunning(static step => step.Resume());
            for (int i = 0; i < _signals.Count && IsPlaying; i++)
            {
                PendingSignal signal = _signals[i];
                Deliver(signal);
            }
            _signals.Clear();
            Settle();
            Process();
        }

        public void Mute()
        {
            ScriptThread.CheckMain("ChoreoPlay.Mute");
            if (!IsPlaying || IsMuted)
                return;
            IsMuted = true;
            Decide(ChoreoRecordKind.Mute);
            ForEachRunning(static step => step.Mute());
        }

        public void Unmute()
        {
            ScriptThread.CheckMain("ChoreoPlay.Unmute");
            if (!IsPlaying || !IsMuted)
                return;
            IsMuted = false;
            Decide(ChoreoRecordKind.Unmute);
            ForEachRunning(static step => step.Unmute());
        }

        // Starts no more Steps and asks the running ones to finish, so outros can play (OutroLimit at most).
        public void Stop()
        {
            ScriptThread.CheckMain("ChoreoPlay.Stop");
            if (!IsPlaying || IsStopping)
                return;
            Resume();
            if (!IsPlaying)
                return;
            Decide(ChoreoRecordKind.Stop, null, 0, "winding down");
            IsStopping = true;
            _stopped = true;
            DropFlows();
            for (int i = 0; i < _runs.Count; i++)
                foreach (ChoreoStepRun part in _runs[i].Parts)
                    TryEnd(part);
            Settle();
            FinishWhenEmpty();
        }

        // Ends the running Steps in this frame, without outros.
        public void StopNow()
        {
            ScriptThread.CheckMain("ChoreoPlay.StopNow");
            if (!IsPlaying)
                return;
            Decide(ChoreoRecordKind.Stop, null, 0, "at once");
            _stopped = true;
            Cut();
        }

        private void Cut()
        {
            IsStopping = true;
            DropFlows();
            for (int i = 0; i < _runs.Count; i++)
                foreach (ChoreoStepRun part in _runs[i].Parts)
                    EndPart(part, StepEnd.Stopped);
            Finish();
        }

        private void DropFlows()
        {
            _queue.Clear();
            _head = 0;
            _groups.Clear();
            _joins.Clear();
            _joinScopes.Clear();
            _signals.Clear();
            HeldAt = null;
        }

        private void FinishWhenEmpty()
        {
            if (!IsPlaying || _processing || _depth > 0 || _head < _queue.Count || _signals.Count > 0 || (KeepsPlaying && !IsStopping && !_failed))
                return;
            for (int i = 0; i < _runs.Count; i++)
                if (_runs[i].Open > 0)
                    return;
            Finish();
        }

        private void Finish()
        {
            if (!IsPlaying)
                return;
            foreach ((int join, HashSet<int> arrived) in _joins)
                if (arrived.Count > 0)
                    Warn(Source.Nodes[join], $"still waited for {Source.Nodes[join].WiresIn - arrived.Count} of {Source.Nodes[join].WiresIn} wires when the play ended");
            IsPlaying = false;
            Outcome = _stopped ? StepEnd.Stopped : _failed || _root.Failed ? StepEnd.Failed : StepEnd.Finished;
            Decide(ChoreoRecordKind.End, null, 0, Outcome.ToString());
            _runs.Clear();
            foreach ((IStep step, StepContext _) in _made)
                Guard(step, static s => s.Release());
            ChoreoSystem.Ended(this);
            Done.Succeed(Outcome);
        }

        // ------------------------------------------------------------
        // Frame updates
        // ------------------------------------------------------------

        internal void Update(float deltaTime)
        {
            if (!IsPlaying || IsSuspended)
                return;
            _frame++;
            _nodesThisFrame = 0;
            Time += deltaTime;
            int count = _runs.Count;
            _updating = true;
            for (int i = 0; i < count && i < _runs.Count && IsPlaying; i++)
            {
                ChoreoNodeRun run = _runs[i];
                for (int p = 0; p < run.Parts.Count && IsPlaying; p++)
                    if (run.Parts[p].Frame < _frame)
                        Advance(run.Parts[p], deltaTime);
            }
            _updating = false;
            if (!IsPlaying)
                return;
            Settle();
            Process();
            FinishWhenEmpty();
        }

        internal void LateUpdate(float deltaTime)
        {
            if (!IsPlaying || IsSuspended)
                return;
            int count = _runs.Count;
            _depth++;
            for (int i = 0; i < count && i < _runs.Count; i++)
                foreach (ChoreoStepRun part in _runs[i].Parts)
                    if (part is { IsOver: false, Started: true, Step: { } step } && !part.EndAsked)
                        try
                        {
                            step.LateUpdate(deltaTime);
                        }
                        catch (Exception e)
                        {
                            Failed(part, e);
                        }
            _depth--;
            Settle();
            Process();
            FinishWhenEmpty();
        }

        private void Advance(ChoreoStepRun part, float deltaTime)
        {
            part.Frame = _frame;
            if (part.IsOver || part.EndAsked || !part.Started)
                return;
            part.Elapsed += deltaTime;
            if (Trace is { } trace)
                trace.Nodes[part.Owner.Node.Index].Updates++;
            if (part.IsEnding && (part.EndingFor += deltaTime) > OutroLimit)
            {
                Warn(part.Owner.Node, $"took longer than {OutroLimit:0} seconds to stop and was cut");
                EndPart(part, StepEnd.Stopped);
                return;
            }
            if (part.ActedOut)
            {
                if (part.Elapsed >= part.ActedFor)
                    RequestEnd(part, true, part.Elapsed - part.ActedFor);
                return;
            }
            if (part.Slot.IsEmpty && part.Owner.Node.Step!.Info.UsesSlot)
            {
                Warn(part.Owner.Node, $"failed: the actor in {part.Slot.Name} was destroyed");
                RequestEnd(part, false, 0.0f);
                return;
            }
            _depth++;
            try
            {
                if (part.Step is FunctionStep function)
                {
                    part.Context.Leftover = 0.0f;
                    if (part.Pump is { } pump)
                    {
                        using (pump.Enter())
                            part.Context.PumpWaits();
                        part.WaitedTo = part.Elapsed;
                        pump.Drain();
                    }
                    if (!part.EndAsked)
                        function.Poll(part.Context);
                }
                else
                    part.Step!.Update(deltaTime);
            }
            catch (Exception e)
            {
                Failed(part, e);
            }
            _depth--;
            if (part.EndAsked)
                Settle(part);
        }

        // ------------------------------------------------------------
        // Flows
        // ------------------------------------------------------------

        private void Send(ChoreoGraph.Wire[] wires, ChoreoScope scope, float carry, IContextObject? signal)
        {
            if (IsStopping)
                return;
            foreach (ChoreoGraph.Wire wire in wires)
            {
                scope.Active++;
                _queue.Add(new Item { Node = wire.To, Wire = wire, Scope = scope, Carry = carry, Signal = signal });
                Trace?.Passed(wire.Index, Time, signal);
            }
        }

        // A flow or Step of the scope is over. The last one tells the composition.
        private void Leave(ChoreoScope scope, bool success, float carry)
        {
            if (!success)
                scope.Failed = true;
            scope.Carry = scope.CarryFrame == _frame ? Math.Min(scope.Carry, carry) : carry;
            scope.CarryFrame = _frame;
            scope.Active--;
            if (scope is { Active: 0, Ended: { } ended })
            {
                scope.Ended = null;
                ended();
            }
            if (scope is { Active: 0, Owner: not null, Closed: false })
                _queue.Add(new Item { Kind = ItemKind.Drained, Scope = scope, Node = scope.Owner.Node });
        }

        private void Process()
        {
            if (_processing || _depth > 0)
                return;
            _processing = true;
            while (IsPlaying && !IsSuspended && _head < _queue.Count && !ChoreoSystem.IsBroken)
            {
                Item item = _queue[_head];
                if (item.Kind == ItemKind.Drained)
                {
                    _head++;
                    if (item.Scope is { Active: 0, Closed: false })
                        BranchDone(item.Scope);
                    continue;
                }
                if (!item.Released && ChoreoSystem.ShouldHold(this, item.Node))
                {
                    item.Released = true;
                    _queue[_head] = item;
                    HeldAt = item.Node;
                    Decide(ChoreoRecordKind.Paused, item.Node);
                    break;
                }
                HeldAt = null;
                _head++;
                if (++_nodesThisFrame > MaxNodesPerFrame)
                {
                    Debug.LogError($"[Choreo] {NameOf(item.Node)} is in a loop where nothing takes time. The play was stopped");
                    Decide(ChoreoRecordKind.Warning, item.Node, 0, "a loop where nothing takes time");
                    _failed = true;
                    Cut();
                    break;
                }
                Reach(item);
            }
            if (_head >= _queue.Count)
            {
                _queue.Clear();
                _head = 0;
            }
            else if (_head > 256)
            {
                _queue.RemoveRange(0, _head);
                _head = 0;
            }
            _processing = false;
            if (!_updating)
                _runs.RemoveAll(static run => run.Open == 0 && !run.Starting);
            FinishWhenEmpty();
        }

        private void Reach(in Item item)
        {
            ChoreoGraph.Node node = item.Node;
            if (node.Owner is { } lives && !IsRunning(lives))
            {
                Decide(ChoreoRecordKind.Ignored, node, 0, Trace is null ? string.Empty : $"{lives.Title} isn't running");
                Leave(item.Scope, true, item.Carry);
                return;
            }
            switch (node.Data.Kind)
            {
                case ChoreoNodeKind.Step:
                    StartStep(item);
                    break;
                case ChoreoNodeKind.Join:
                    Arrive(item);
                    break;
                case ChoreoNodeKind.SetValue:
                    SetValue(item);
                    break;
                case ChoreoNodeKind.Sequence:
                case ChoreoNodeKind.Selector:
                case ChoreoNodeKind.Pick:
                case ChoreoNodeKind.Parallel:
                case ChoreoNodeKind.Repeat:
                case ChoreoNodeKind.Terminus:
                    StartGroup(item);
                    break;
                default:
                    Send(node.Next, item.Scope, item.Carry, item.Signal);
                    Leave(item.Scope, true, item.Carry);
                    break;
            }
        }

        private bool IsRunning(ChoreoGraph.Node node)
        {
            for (int i = 0; i < _runs.Count; i++)
                if (_runs[i].Node == node && (_runs[i].Open > 0 || _runs[i].Starting))
                    return true;
            for (int i = 0; i < _groups.Count; i++)
                if (_groups[i].Node == node)
                    return true;
            return false;
        }

        // What has no way in but its owner starts with it.
        private void StartLinked(ChoreoGraph.Node owner, in Item item)
        {
            foreach (ChoreoGraph.Node node in owner.Linked)
                if (node.WiresIn == 0 && !IsStopping)
                {
                    item.Scope.Active++;
                    _queue.Add(new Item { Node = node, Scope = item.Scope, Carry = item.Carry, Signal = item.Signal });
                }
        }

        // The owner is over: what lives with it is asked to finish, and no flow goes on from it.
        private void EndLinked(ChoreoGraph.Node owner)
        {
            if (owner.Linked.Length == 0 || IsStopping || !IsPlaying || IsRunning(owner))
                return;
            foreach (ChoreoGraph.Node node in owner.Linked)
            {
                foreach (ChoreoNodeRun run in _runs.ToArray())
                    if (run.Node == node && run.Open > 0)
                        WindDown(run);
                foreach (ChoreoGroup group in _groups.ToArray())
                    if (group.Node == node && !group.Ending)
                        WindDown(group);
            }
            Settle();
        }

        private void WindDown(ChoreoNodeRun run)
        {
            run.Released = true;
            foreach (ChoreoStepRun part in run.Parts)
                TryEnd(part);
        }

        private void WindDown(ChoreoGroup group)
        {
            foreach (ChoreoGroup inner in _groups)
                if (inner == group || IsInside(inner.Outer, group))
                    inner.Ending = true;
            for (int i = _queue.Count - 1; i >= _head; i--)
                if (_queue[i] is { Kind: ItemKind.Flow } waiting && IsInside(waiting.Scope, group))
                {
                    _queue.RemoveAt(i);
                    Leave(waiting.Scope, true, 0.0f);
                }
            foreach (ChoreoNodeRun run in _runs.ToArray())
                if (run.Open > 0 && IsInside(run.Scope, group))
                    WindDown(run);
        }

        // What to do when a flow reaches something that still runs. False: the flow ends here.
        private bool Reenter(in Item item, bool running, Action stopRunning)
        {
            if (!running || item.Node.Data.IfRunning == ChoreoReentry.PlayAgain)
                return true;
            if (item.Node.Data.IfRunning == ChoreoReentry.Restart)
            {
                stopRunning();
                return IsPlaying;
            }
            Decide(ChoreoRecordKind.Ignored, item.Node, 0, "still running");
            Leave(item.Scope, true, item.Carry);
            return false;
        }

        private void Arrive(in Item item)
        {
            ChoreoGraph.Node join = item.Node;
            if (!_joins.TryGetValue(join.Index, out HashSet<int>? arrived))
                _joins[join.Index] = arrived = new HashSet<int>();
            arrived.Add(item.Wire!.Index);
            _joinScopes[(join.Index, item.Wire.Index)] = item.Scope;
            if (arrived.Count >= join.WiresIn)
            {
                ForgetJoin(join.Index);
                Decide(ChoreoRecordKind.Choice, join, 0, $"all {join.WiresIn} arrived");
                Send(join.Next, item.Scope, item.Carry, item.Signal);
            }
            else
                Decide(ChoreoRecordKind.Choice, join, 0, $"{arrived.Count} of {join.WiresIn} arrived");
            Leave(item.Scope, true, item.Carry);
        }

        private void ForgetJoin(int join)
        {
            if (!_joins.TryGetValue(join, out HashSet<int>? arrived))
                return;
            foreach (int wire in arrived)
                _joinScopes.Remove((join, wire));
            arrived.Clear();
        }

        private void SetValue(in Item item)
        {
            ChoreoGraph.Node node = item.Node;
            Blackboard.Cell? cell = Blackboard.ById(node.Data.Entry);
            if (cell is null)
            {
                Warn(node, "has no Blackboard entry to write");
                Leave(item.Scope, false, item.Carry);
                return;
            }
            cell.Boxed = node.SetTo;
            if (Trace is { } trace)
            {
                ChoreoTrace.NodeTrace traced = trace.Nodes[node.Index];
                traced.Starts++;
                traced.Inputs.Clear();
                traced.Inputs.Add((cell.Name, ChoreoValues.Display(cell.Boxed)));
                traced.Result = "Finished";
                Decide(ChoreoRecordKind.Value, node, 0, $"{cell.Name} = {ChoreoValues.Display(cell.Boxed)}");
            }
            else
                Decide(ChoreoRecordKind.Value, node);
            Send(node.Next, item.Scope, item.Carry, item.Signal);
            Leave(item.Scope, true, item.Carry);
        }

        // ------------------------------------------------------------
        // Compositions and subpages
        // ------------------------------------------------------------

        private void StartGroup(in Item item)
        {
            ChoreoGraph.Node node = item.Node;
            if (node.Data.Kind != ChoreoNodeKind.Terminus)
            {
                ChoreoGroup? running = _groups.Find(g => g.Node == node);
                if (!Reenter(item, running is not null, () => CutGroups(node)))
                    return;
            }
            ChoreoGroup group = new() { Id = _nextRun++, Node = node, Outer = item.Scope, Signal = item.Signal, Started = Time };
            _groups.Add(group);
            Decide(ChoreoRecordKind.CompositionStart, node, group.Id);
            StartLinked(node, item);
            if (Trace is { } trace)
                trace.Nodes[node.Index].Starts++;
            switch (node.Data.Kind)
            {
                case ChoreoNodeKind.Terminus:
                    if (node.Entry is null)
                    {
                        Warn(node, $"failed: {node.Missing}");
                        EndGroup(group, false, item.Carry);
                        return;
                    }
                    StartBranch(group, 0, node.Entry.Next, item.Carry);
                    break;
                case ChoreoNodeKind.Parallel:
                    if (node.Branches.Length == 0)
                    {
                        EndGroup(group, true, item.Carry);
                        return;
                    }
                    group.Open = node.Branches.Length;
                    for (int i = 0; i < node.Branches.Length; i++)
                        StartBranch(group, i, node.Branches[i].Wires, item.Carry);
                    break;
                case ChoreoNodeKind.Pick:
                    int chosen = Choose(group);
                    if (chosen < 0)
                    {
                        Decide(ChoreoRecordKind.Choice, node, group.Id, "nothing fits");
                        EndGroup(group, false, item.Carry);
                        return;
                    }
                    Decide(ChoreoRecordKind.Choice, node, group.Id, BranchName(chosen));
                    _lastPick[node.Index] = chosen;
                    group.Index = chosen;
                    StartBranch(group, chosen, node.Branches[chosen].Wires, item.Carry);
                    break;
                default:
                    if (node.Branches.Length == 0)
                    {
                        EndGroup(group, node.Data.Kind != ChoreoNodeKind.Selector, item.Carry);
                        return;
                    }
                    StartBranch(group, 0, node.Branches[0].Wires, item.Carry);
                    break;
            }
        }

        private static string BranchName(int index) => index switch { 0 => "branch 1", 1 => "branch 2", 2 => "branch 3", 3 => "branch 4", _ => $"branch {index + 1}" };

        private void StartBranch(ChoreoGroup group, int branch, ChoreoGraph.Wire[] wires, float carry)
        {
            ChoreoScope scope = new() { Owner = group, Branch = branch };
            group.Scopes.Add(scope);
            scope.Active = 1;
            Send(wires, scope, carry, group.Signal);
            Leave(scope, true, carry);
        }

        private void BranchDone(ChoreoScope scope)
        {
            ChoreoGroup group = scope.Owner!;
            scope.Closed = true;
            bool success = !scope.Failed;
            ChoreoGraph.Node node = group.Node;
            if (group.Ending && node.Data.Kind != ChoreoNodeKind.Parallel)
            {
                EndGroup(group, true, scope.Carry);
                return;
            }
            switch (node.Data.Kind)
            {
                case ChoreoNodeKind.Sequence:
                    if (success && ++group.Index < node.Branches.Length)
                    {
                        Decide(ChoreoRecordKind.Choice, node, group.Id, BranchName(group.Index));
                        StartBranch(group, group.Index, node.Branches[group.Index].Wires, scope.Carry);
                    }
                    else
                        EndGroup(group, success, scope.Carry);
                    break;
                case ChoreoNodeKind.Selector:
                    if (!success && ++group.Index < node.Branches.Length)
                    {
                        Decide(ChoreoRecordKind.Choice, node, group.Id, BranchName(group.Index));
                        StartBranch(group, group.Index, node.Branches[group.Index].Wires, scope.Carry);
                    }
                    else
                        EndGroup(group, success, scope.Carry);
                    break;
                case ChoreoNodeKind.Parallel:
                    group.Failed |= !success;
                    if (--group.Open == 0)
                        EndGroup(group, !group.Failed, scope.Carry);
                    break;
                case ChoreoNodeKind.Repeat:
                    ForgetJoinsOf(group);
                    group.Scopes.Clear();
                    if (success && (++group.Index < node.Data.Count || node.Data.Count <= 0))
                    {
                        Decide(ChoreoRecordKind.Choice, node, group.Id, Trace is null && Decided is null ? string.Empty : $"round {group.Index + 1}");
                        if (++_nodesThisFrame <= MaxNodesPerFrame)
                            StartBranch(group, 0, node.Branches[0].Wires, scope.Carry);
                        else
                        {
                            Debug.LogError($"[Choreo] {NameOf(node)} repeats something that takes no time. The play was stopped");
                            _failed = true;
                            Cut();
                        }
                    }
                    else
                        EndGroup(group, success, scope.Carry);
                    break;
                default:
                    EndGroup(group, success, scope.Carry);
                    break;
            }
        }

        private void EndGroup(ChoreoGroup group, bool success, float carry)
        {
            ForgetJoinsOf(group);
            _groups.Remove(group);
            Decide(ChoreoRecordKind.CompositionEnd, group.Node, group.Id, success ? "Finished" : "Failed");
            if (Trace is { } trace)
                trace.Nodes[group.Node.Index].Result = success ? "Finished" : "Failed";
            if (success && !group.Ending)
                Send(group.Node.Next, group.Outer, carry, group.Signal);
            Leave(group.Outer, success || group.Ending, carry);
            EndLinked(group.Node);
        }

        // Wires that arrived at a Join from inside a composition don't count after it ended.
        private void ForgetJoinsOf(ChoreoGroup group)
        {
            if (_joinScopes.Count == 0)
                return;
            foreach (((int join, int wire), ChoreoScope scope) in _joinScopes.ToArray())
                if (IsInside(scope, group))
                {
                    _joinScopes.Remove((join, wire));
                    _joins[join].Remove(wire);
                    Warn(Source.Nodes[join], $"waited in vain: {NameOf(group.Node)} is over");
                }
        }

        private static bool IsInside(ChoreoScope? scope, ChoreoGroup group)
        {
            for (ChoreoScope? s = scope; s is not null; s = s.Owner?.Outer)
                if (s.Owner == group)
                    return true;
            return false;
        }

        // Ends every pass of a composition with all it started, as if it had not been reached.
        private void CutGroups(ChoreoGraph.Node node)
        {
            foreach (ChoreoGroup group in _groups.Where(g => g.Node == node).ToArray())
            {
                if (!_groups.Contains(group))
                    continue;
                for (int i = _queue.Count - 1; i >= _head; i--)
                    if (IsInside(_queue[i].Scope, group))
                        _queue.RemoveAt(i);
                foreach (((int join, int wire), ChoreoScope scope) in _joinScopes.ToArray())
                    if (IsInside(scope, group))
                    {
                        _joinScopes.Remove((join, wire));
                        _joins[join].Remove(wire);
                    }
                foreach (ChoreoNodeRun run in _runs.ToArray())
                    if (IsInside(run.Scope, group))
                    {
                        run.Released = true;
                        run.Scope.Closed = true;
                        foreach (ChoreoStepRun part in run.Parts)
                            EndPart(part, StepEnd.Stopped);
                    }
                _groups.RemoveAll(g => g == group || IsInside(g.Outer, group));
                Decide(ChoreoRecordKind.CompositionEnd, node, group.Id, "Stopped");
                Leave(group.Outer, true, 0.0f);
            }
            EndLinked(node);
        }

        private int Choose(ChoreoGroup group)
        {
            ChoreoGraph.Node node = group.Node;
            int count = node.Branches.Length;
            if (count == 0)
                return -1;
            ChoreoTrace.NodeTrace? traced = Trace?.Nodes[node.Index];
            traced?.Inputs.Clear();
            int last = node.Data.DontRepeatLast && count > 1 ? _lastPick[node.Index] : -1;
            switch (node.Data.ChooseBy)
            {
                case ChoreoPickBy.Condition:
                    int first = -1;
                    for (int i = 0; i < count; i++)
                    {
                        bool? answer = first >= 0 ? null : Ask(node, node.Branches[i], group);
                        traced?.Inputs.Add(($"Branch {i + 1}", answer is null ? "not asked" : answer.Value ? "Yes" : "No"));
                        if (first < 0 && answer == true)
                            first = i;
                    }
                    return first;
                case ChoreoPickBy.Weight:
                    float total = 0.0f;
                    for (int i = 0; i < count; i++)
                        if (i != last)
                            total += Math.Max(node.Branches[i].Data.Weight, 0.0f);
                    if (total <= 0.0f)
                        return last >= 0 && node.Branches[last].Data.Weight > 0.0f ? last : -1;
                    float at = Random.NextUInt() / 4294967296.0f * total;
                    int fallback = -1;
                    for (int i = 0; i < count; i++)
                    {
                        float weight = Math.Max(node.Branches[i].Data.Weight, 0.0f);
                        if (i == last || weight <= 0.0f)
                            continue;
                        fallback = i;
                        if ((at -= weight) < 0.0f)
                            return i;
                    }
                    return fallback;
                default:
                    if (last < 0)
                        return (int)Random.NextUInt((uint)count);
                    int pick = (int)Random.NextUInt((uint)(count - 1));
                    return pick >= last ? pick + 1 : pick;
            }
        }

        private bool Ask(ChoreoGraph.Node node, ChoreoGraph.Branch branch, ChoreoGroup group)
        {
            if (branch.Data.Condition is not { } data)
                return true;
            if (branch.Condition is not { } bound)
                return false;
            if (IsPreview && !bound.Info.Preview)
                return false;
            StepContext context = new(this) { Signal = group.Signal, Slot = RefOf(bound.Slot, bound.Info.SlotType) };
            if (bound.Info.UsesSlot && context.Slot.IsEmpty)
                return false;
            try
            {
                bool answer;
                if (bound.Info.Method is { } method)
                {
                    int count = method.GetParameters().Length;
                    object?[] values = new object?[count];
                    SlotRef[] slots = new SlotRef[count];
                    foreach ((StepParam param, object? value) in Resolved(bound))
                        values[param.Parameter!.Position] = value;
                    foreach ((StepParam param, int slot) in bound.Slots)
                        slots[param.Parameter!.Position] = RefOf(slot, param.SlotType);
                    answer = FunctionStep.Invoke(bound.Info, method.IsStatic ? null : context.Slot.Object, new object?[count], values, slots, context) is true;
                }
                else
                {
                    ICondition condition = (ICondition)Activator.CreateInstance(bound.Info.Class!)!;
                    Apply(bound, condition, true);
                    answer = condition.Check(context);
                }
                return answer != data.Invert;
            }
            catch (Exception e)
            {
                Debug.LogError($"[Choreo] {NameOf(node)}: the condition {bound.Info.Title} threw and counts as not true: {e}");
                return false;
            }
        }

        // ------------------------------------------------------------
        // Steps
        // ------------------------------------------------------------

        private bool ActsOut(ChoreoGraph.Node node) => IsPreview && node.Step?.Info.Preview != true;

        private IStep Make(ChoreoGraph.Node node, ChoreoGraph.Bound bound)
        {
            IStep step = bound.Info.IsFunction ? new FunctionStep(bound.Info) : (IStep)Activator.CreateInstance(bound.Info.Class!)!;
            StepContext context = new(this) { Slot = RefOf(bound.Slot, bound.Info.SlotType) };
            Apply(bound, step, true);
            _made.Add((step, context));
            try
            {
                step.Initialize(context);
            }
            catch (Exception e)
            {
                Debug.LogError($"[Choreo] {NameOf(node)} threw in OnInitialize: {e}");
            }
            return step;
        }

        private IEnumerable<(StepParam Param, object? Value)> Resolved(ChoreoGraph.Bound bound)
        {
            foreach ((StepParam param, object? value) in bound.Values)
            {
                object? set = value;
                foreach ((StepParam linked, string entry) in bound.Links)
                    if (linked == param && Blackboard.ById(entry) is { } cell)
                        set = cell.Boxed;
                yield return (param, set);
            }
        }

        private void Apply(ChoreoGraph.Bound bound, object target, bool all)
        {
            FunctionStep? function = target as FunctionStep;
            if (all || function is not null)
                foreach ((StepParam param, object? value) in Resolved(bound))
                {
                    if (function is not null)
                        function.Values[param.Parameter!.Position] = value;
                    else
                        param.Field!.SetValue(target, value is not null && SerializedValues.Is(value.GetType()) ? SerializedValues.Copy(value, param.Type) : value);
                }
            else
                foreach ((StepParam param, string entry) in bound.Links)
                    if (Blackboard.ById(entry) is { } cell)
                        param.Field!.SetValue(target, cell.Boxed);
            foreach ((StepParam param, int slot) in bound.Slots)
            {
                SlotRef reference = RefOf(slot, param.SlotType);
                if (function is not null)
                    function.Slots[param.Parameter!.Position] = reference;
                else
                    param.Field!.SetValue(target, param.Type == typeof(Actor) ? reference.Actor
                        : param.Type == typeof(SlotRef) ? reference : Activator.CreateInstance(param.Type, reference));
            }
        }

        private void StartStep(in Item item)
        {
            ChoreoGraph.Node node = item.Node;
            bool actsOut = ActsOut(node);
            if (node.Step is null && !actsOut)
            {
                Debug.LogError($"[Choreo] {NameOf(node)} failed: {node.Missing}");
                Decide(ChoreoRecordKind.Warning, node, 0, node.Missing ?? "missing");
                if (Trace is { } missing)
                    missing.Nodes[node.Index].Result = "Failed";
                Leave(item.Scope, false, item.Carry);
                return;
            }
            bool running = false;
            foreach (ChoreoNodeRun other in _runs)
                running |= other.Node == node && other.Open > 0;
            if (!Reenter(item, running, () => CutRuns(node)))
                return;

            StepInfo? info = node.Step?.Info;
            int slot = node.Step?.Slot ?? 0;
            ChoreoGraph.Slot source = Source.Slots[slot];
            Actor?[] actors = Living(slot).ToArray();
            bool usesSlot = info?.UsesSlot ?? false;
            if (!usesSlot)
                actors = new Actor?[] { actors.Length > 0 ? actors[0] : null };
            else if (actors.Length == 0)
            {
                if (IsPreview)
                {
                    actsOut = true;
                    actors = new Actor?[] { null };
                }
                else if (!source.Data.Required)
                {
                    Decide(ChoreoRecordKind.Ignored, node, 0, $"{source.Data.Name} is empty");
                    Send(node.Next, item.Scope, item.Carry, item.Signal);
                    Leave(item.Scope, true, item.Carry);
                    return;
                }
                else
                {
                    Debug.LogError($"[Choreo] {NameOf(node)} failed: the slot {source.Data.Name} is empty");
                    Decide(ChoreoRecordKind.Warning, node, 0, $"the slot {source.Data.Name} is empty");
                    Leave(item.Scope, false, item.Carry);
                    return;
                }
            }

            ChoreoNodeRun run = new() { Id = _nextRun++, Node = node, Scope = item.Scope, Signal = item.Signal, Open = actors.Length, Starting = true };
            _runs.Add(run);
            Decide(ChoreoRecordKind.StepStart, node, run.Id, actsOut ? "acted out" : string.Empty);
            Trace?.Started(this, node, slot, actors);
            StartLinked(node, item);
            foreach (Actor? actor in actors)
            {
                if (!IsPlaying)
                    return;
                ChoreoStepRun part = new() { Owner = run, Frame = _frame, Slot = Reference(actor, info?.SlotType ?? source.Type, source.Data.Name) };
                run.Parts.Add(part);
                if (actsOut)
                {
                    part.Started = true;
                    part.ActedFor = info?.Duration > 0.0f ? info.Duration : ActedOutSeconds;
                    if (item.Carry > 0.0f)
                        Advance(part, item.Carry);
                    continue;
                }
                if (usesSlot && part.Slot.IsEmpty)
                {
                    Debug.LogError($"[Choreo] {NameOf(node)} failed: {actor?.Name ?? source.Data.Name} has no {info!.SlotType?.Name ?? "actor"}");
                    Decide(ChoreoRecordKind.Warning, node, run.Id, $"{actor?.Name} has no {info!.SlotType?.Name}");
                    part.Started = true;
                    RequestEnd(part, false, 0.0f);
                    Settle(part);
                    continue;
                }
                Launch(part, item.Carry);
            }
            run.Starting = false;
            if (node.Data.Play == StepPlayMode.Concurrent)
                Release(run, 0.0f);
            if (run.Open == 0)
            {
                Complete(run);
                EndLinked(node);
            }
        }

        private void Launch(ChoreoStepRun part, float carry)
        {
            ChoreoGraph.Node node = part.Owner.Node;
            List<IStep> pool = _pool[node.Index] ??= new List<IStep>();
            IStep step;
            if (pool.Count > 0)
            {
                step = pool[^1];
                pool.RemoveAt(pool.Count - 1);
                Apply(node.Step!, step, false);
            }
            else
                step = Make(node, node.Step!);
            StepContext context = _made.Find(m => ReferenceEquals(m.Step, step)).Context;
            context.Reset();
            context.Run = part;
            context.Slot = part.Slot;
            context.Signal = part.Owner.Signal;
            part.Step = step;
            part.Context = context;
            _depth++;
            try
            {
                part.Started = true;
                step.Start(context);
                if (IsMuted && !part.IsOver)
                    step.Mute();
            }
            catch (Exception e)
            {
                Failed(part, e);
            }
            _depth--;
            if (part is { EndAsked: false, IsOver: false } && carry > 0.0f)
                Advance(part, carry);
            else if (part.EndAsked)
            {
                part.EndLeftover = Math.Max(part.EndLeftover, carry);
                Settle(part);
            }
        }

        private void Failed(ChoreoStepRun part, Exception e)
        {
            Debug.LogError($"[Choreo] {NameOf(part.Owner.Node)} threw and failed: {e}");
            part.EndAsked = true;
            part.EndSuccess = false;
            part.EndLeftover = 0.0f;
        }

        internal void RequestEnd(ChoreoStepRun part, bool success, float leftover)
        {
            if (part.IsOver || part.EndAsked)
                return;
            part.EndAsked = true;
            part.EndSuccess = success;
            part.EndLeftover = float.IsFinite(leftover) ? Math.Clamp(leftover, 0.0f, Math.Max(part.Elapsed, 0.0f)) : 0.0f;
            if (_depth > 0 || _processing || IsSuspended)
                return;
            Settle(part);
            Process();
        }

        // Ends the Steps that asked for it.
        private void Settle()
        {
            if (_depth > 0)
                return;
            for (int i = 0; i < _runs.Count; i++)
                for (int p = 0; p < _runs[i].Parts.Count; p++)
                    if (_runs[i].Parts[p] is { EndAsked: true, IsOver: false } part)
                        Settle(part);
        }

        private void Settle(ChoreoStepRun part)
        {
            if (part.IsOver || !part.EndAsked || IsSuspended)
                return;
            EndPart(part, part.IsEnding ? StepEnd.Stopped : part.EndSuccess ? StepEnd.Finished : StepEnd.Failed);
        }

        private void TryEnd(ChoreoStepRun part)
        {
            if (part.IsOver || part.IsEnding || part.EndAsked)
                return;
            part.IsEnding = true;
            Decide(ChoreoRecordKind.StepTryEnd, part.Owner.Node, part.Owner.Id);
            if (part.Step is null or FunctionStep)
            {
                EndPart(part, StepEnd.Stopped);
                return;
            }
            _depth++;
            try
            {
                part.Step.TryEnd();
            }
            catch (Exception e)
            {
                Failed(part, e);
            }
            _depth--;
        }

        private void EndPart(ChoreoStepRun part, StepEnd end)
        {
            if (part.IsOver)
                return;
            part.IsOver = true;
            ChoreoNodeRun run = part.Owner;
            if (part.Step is { } step)
            {
                part.Context.Cancel();
                if (step is FunctionStep function)
                    function.Abandon(part.Pump);
                else if (part.Started)
                {
                    _depth++;
                    try
                    {
                        step.End(end);
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"[Choreo] {NameOf(run.Node)} threw in OnEnd: {e}");
                    }
                    _depth--;
                }
                part.Context.Run = null;
                _pool[run.Node.Index].Add(step);
            }
            if (end == StepEnd.Finished && part.Result is { } actor && run.Node.PutResultIn >= 0 && actor.IsValid)
                Fill(run.Node.PutResultIn, actor, run.Open == run.Parts.Count);
            run.Failed |= end == StepEnd.Failed;
            run.Carry = run.Carry == 0.0f ? part.EndLeftover : Math.Min(run.Carry, part.EndLeftover);
            run.Open--;
            Trace?.Ended(run.Node, end, part);
            Decide(ChoreoRecordKind.StepEnd, run.Node, run.Id, end switch { StepEnd.Finished => "Finished", StepEnd.Failed => "Failed", _ => "Stopped" });
            if (run.Open == 0 && !run.Starting && !IsStopping)
            {
                Complete(run);
                EndLinked(run.Node);
            }
        }

        private void Complete(ChoreoNodeRun run)
        {
            if (run.Scope.Closed || !IsPlaying)
                return;
            if (!run.Failed)
                Release(run, run.Carry);
            Leave(run.Scope, !run.Failed, run.Carry);
        }

        // The flow goes on from a Step, once per run.
        private void Release(ChoreoNodeRun run, float carry)
        {
            if (run.Released)
                return;
            run.Released = true;
            Send(run.Node.Next, run.Scope, carry, run.Signal);
        }

        internal void Release(ChoreoStepRun part)
        {
            if (part.IsOver || part.Owner.Released || IsStopping)
                return;
            Decide(ChoreoRecordKind.StepRelease, part.Owner.Node, part.Owner.Id);
            Release(part.Owner, 0.0f);
            Process();
        }

        private void CutRuns(ChoreoGraph.Node node)
        {
            foreach (ChoreoNodeRun run in _runs.ToArray())
            {
                if (run.Node != node || run.Open == 0)
                    continue;
                run.Released = true;
                run.Starting = true;
                foreach (ChoreoStepRun part in run.Parts)
                    EndPart(part, StepEnd.Stopped);
                run.Starting = false;
                Leave(run.Scope, true, 0.0f);
            }
            EndLinked(node);
        }

        // ------------------------------------------------------------
        // Signals and messages
        // ------------------------------------------------------------

        internal void SendSignal(StepContext context, Type type, string name, IContextObject? about)
        {
            if (context.Run is not { IsOver: false } run)
            {
                if (IsPlaying && !IsStopping)
                    Warn(null, $"ignored the signal {name}: the Step that sent it has ended");
                return;
            }
            if (IsStopping || !IsPlaying)
                return;
            PendingSignal signal = new() { From = run, Type = type, Name = name, About = about };
            if (IsSuspended)
                _signals.Add(signal);
            else
                Deliver(signal);
        }

        // Starts the Graph Signal nodes that wait for the value.
        public void SendGraphSignal<TSignal>(TSignal signal, IContextObject? about = null) where TSignal : struct, Enum
        {
            ScriptThread.CheckMain("ChoreoPlay.SendGraphSignal");
            SendGraphSignal(typeof(TSignal), SignalName<TSignal>.Of(signal), about);
        }

        internal void SendGraphSignal(Type type, string name, IContextObject? about)
        {
            if (IsStopping || !IsPlaying)
                return;
            PendingSignal signal = new() { Type = type, Name = name, About = about };
            if (IsSuspended)
                _signals.Add(signal);
            else
                Deliver(signal);
        }

        // By name, for a signal from outside the scripts (a UI's button or control). done is called once every flow it
        // started is over; false when no node waits for it, and then done isn't called.
        internal bool SendGraphSignal(string name, IContextObject? about, Action? done = null)
        {
            if (IsStopping || !IsPlaying || !WaitsFor(name))
                return false;
            PendingSignal signal = new() { Type = Source.SignalType!, Name = name, About = about, Done = done };
            if (IsSuspended)
                _signals.Add(signal);
            else
                Deliver(signal);
            return true;
        }

        internal bool WaitsFor(string name)
        {
            if (Source.SignalType is { } type)
                foreach (ChoreoGraph.Node node in Source.Nodes)
                    if (node.Data.Kind == ChoreoNodeKind.GraphSignal && node.Data.Signal.Length > 0 && (StepCatalog.FindSignal(type, node.Data.Signal) ?? node.Data.Signal) == name)
                        return true;
            return false;
        }

        // Fires the pin a Step shows for a name, whatever enum it is of; false when it shows none.
        internal bool SendSignal(StepContext context, string name, IContextObject? about)
        {
            if (Source.SignalType is not { } type || context.Run is not { } run || !Array.Exists(run.Owner.Node.Pins, p => p.Signal == name))
                return false;
            SendSignal(context, type, name, about);
            return true;
        }

        private void Deliver(in PendingSignal signal)
        {
            if (Source.SignalType != signal.Type)
            {
                Warn(signal.From?.Owner.Node, $"ignored {signal.Type.Name}.{signal.Name}: the graph's signals are {Source.SignalType?.Name ?? "None"}");
                return;
            }
            bool used = false;
            if (signal.From is { } run)
            {
                foreach (ChoreoGraph.Pin pin in run.Owner.Node.Pins)
                {
                    if (pin.Signal != signal.Name)
                        continue;
                    used = true;
                    PutAbout(pin.PutIn, signal);
                    Trace?.Signalled(run.Owner.Node, signal.Name, signal.About);
                    Decide(ChoreoRecordKind.Signal, run.Owner.Node, run.Owner.Id, signal.Name);
                    Send(pin.Wires, run.Owner.Scope, 0.0f, signal.About);
                }
                if (!used)
                    Decide(ChoreoRecordKind.Signal, run.Owner.Node, run.Owner.Id, Trace is null ? signal.Name : $"{signal.Name}, which it doesn't show");
            }
            else
            {
                ChoreoScope scope = signal.Done is null ? _root : new ChoreoScope { Active = 1, Ended = signal.Done };
                foreach (ChoreoGraph.Node node in Source.Nodes)
                {
                    if (node.Data.Kind != ChoreoNodeKind.GraphSignal || node.Data.Signal.Length == 0
                        || (StepCatalog.FindSignal(Source.SignalType, node.Data.Signal) ?? node.Data.Signal) != signal.Name)
                        continue;
                    used = true;
                    PutAbout(node.PutContextIn, signal);
                    Trace?.Signalled(node, signal.Name, signal.About);
                    Decide(ChoreoRecordKind.GraphSignal, node, 0, signal.Name);
                    Send(node.Next, scope, 0.0f, signal.About);
                }
                if (scope != _root)
                    Leave(scope, true, 0.0f);
                if (!used)
                    Decide(ChoreoRecordKind.GraphSignal, null, 0, Trace is null ? signal.Name : $"{signal.Name}: no node waits for it");
            }
            Process();
        }

        private void PutAbout(int slot, in PendingSignal signal)
        {
            if (slot < 0 || signal.About is null)
                return;
            if (signal.About is Actor actor)
                Fill(slot, actor, false);
            else
                Warn(null, $"keeps the slot {Source.Slots[slot].Data.Name} as it is: {signal.Name} is about a {signal.About.GetType().Name}, not an actor");
        }

        // Calls OnReceiveMessage on every running Step.
        public void SendMessage<T>(T payload)
        {
            ScriptThread.CheckMain("ChoreoPlay.SendMessage");
            _depth++;
            int count = _runs.Count;
            for (int i = 0; i < count && i < _runs.Count; i++)
                for (int p = 0; p < _runs[i].Parts.Count; p++)
                    if (_runs[i].Parts[p] is { IsOver: false, Started: true, Step: { } step } part)
                        try
                        {
                            step.ReceiveMessage(payload);
                        }
                        catch (Exception e)
                        {
                            Failed(part, e);
                        }
            _depth--;
            Settle();
            Process();
        }

        private void ForEachRunning(Action<IStep> call)
        {
            _depth++;
            int count = _runs.Count;
            for (int i = 0; i < count && i < _runs.Count; i++)
                for (int p = 0; p < _runs[i].Parts.Count; p++)
                    if (_runs[i].Parts[p] is { IsOver: false, Started: true, Step: { } step } part)
                        try
                        {
                            call(step);
                        }
                        catch (Exception e)
                        {
                            Failed(part, e);
                        }
            _depth--;
            if (!IsSuspended)
                Settle();
        }

        private static void Guard(IStep step, Action<IStep> call)
        {
            try
            {
                call(step);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        // Goes on after a breakpoint.
        internal void ProcessHeld()
        {
            Process();
            FinishWhenEmpty();
        }
    }

    // What the editor shows of a play: its log, and per node and wire what it last did. Only kept while a tool records.
    internal sealed class ChoreoTrace
    {
        internal sealed class NodeTrace
        {
            public int Starts;
            public int Updates;
            public string Result = string.Empty;
            public readonly List<(string Name, string Value)> Inputs = new();
            public readonly List<(string Name, string About)> Signals = new();
        }

        internal struct WireTrace
        {
            public int Count;
            public float Last;
            public string About;
        }

        public readonly List<ChoreoRecord> Log = new();
        public readonly NodeTrace[] Nodes;
        public readonly WireTrace[] Wires;

        public ChoreoTrace(ChoreoGraph graph)
        {
            Nodes = new NodeTrace[graph.Nodes.Length];
            for (int i = 0; i < Nodes.Length; i++)
                Nodes[i] = new NodeTrace();
            Wires = new WireTrace[graph.Wires.Length];
        }

        private static string Describe(IContextObject? about) => about switch
        {
            null => string.Empty,
            Actor { IsValid: true } actor => actor.Name,
            Actor => "a destroyed actor",
            _ => about.ToString() ?? about.GetType().Name,
        };

        public void Passed(int wire, float time, IContextObject? about)
        {
            Wires[wire].Count++;
            Wires[wire].Last = time;
            Wires[wire].About = Describe(about);
        }

        public void Signalled(ChoreoGraph.Node node, string name, IContextObject? about)
        {
            NodeTrace trace = Nodes[node.Index];
            trace.Signals.RemoveAll(s => s.Name == name);
            trace.Signals.Add((name, Describe(about)));
        }

        public void Started(ChoreoPlay play, ChoreoGraph.Node node, int slot, Actor?[] actors)
        {
            NodeTrace trace = Nodes[node.Index];
            trace.Starts++;
            Fill(trace.Inputs, play, node, slot, actors);
        }

        // The slot and values a node would start with now.
        public static void Fill(List<(string Name, string Value)> into, ChoreoPlay play, ChoreoGraph.Node node, int slot, Actor?[] actors)
        {
            into.Clear();
            if (node.Step is not { } bound)
                return;
            if (bound.Info.UsesSlot)
                into.Add((play.Source.Slots[slot].Data.Name, actors.Length == 0 ? "empty" : string.Join(", ", actors.Select(a => a is { IsValid: true } ? a.Name : "none"))));
            foreach ((StepParam param, object? value) in bound.Values)
            {
                string text = ChoreoValues.Display(value);
                foreach ((StepParam linked, string entry) in bound.Links)
                    if (linked == param && play.Blackboard.ById(entry) is { } cell)
                        text = $"{cell.Name} = {ChoreoValues.Display(cell.Boxed)}";
                into.Add((param.Label, text));
            }
            foreach ((StepParam param, int index) in bound.Slots)
            {
                List<Actor> held = play.SlotActors(index);
                into.Add((param.Label, $"{play.Source.Slots[index].Data.Name} = {(held.Count == 0 ? "empty" : string.Join(", ", held.Where(a => a.IsValid).Select(a => a.Name)))}"));
            }
        }

        public void Ended(ChoreoGraph.Node node, StepEnd end, ChoreoStepRun part) =>
            Nodes[node.Index].Result = end + (part.Result is { IsValid: true } actor ? $", {actor.Name}" : string.Empty);
    }
}
