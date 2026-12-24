// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg
{
    // Marks a component of this kit that has to live with the project's scripts, because it uses their types. The editor
    // then adds it in the scripts' module.
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class ScriptHostedAttribute : Attribute
    {
    }

    // What a Choreo Driver sets for its graph: the actors of its slots, by slot id, and its own Blackboard values, by entry
    // id. Only what differs from the graph is kept.
    public sealed class ChoreoBindings : ISerializedValue
    {
        public Dictionary<string, List<ActorRef>> Slots { get; } = new();
        public JsonObject Values { get; private set; } = new();

        public JsonNode WriteJSON()
        {
            JsonObject slots = new();
            foreach ((string id, List<ActorRef> actors) in Slots.OrderBy(s => s.Key, StringComparer.Ordinal))
                slots[id] = new JsonArray(actors.Select(a => (JsonNode?)a.WriteJSON()).ToArray());
            return new JsonObject { ["slots"] = slots, ["values"] = Values.DeepClone() };
        }

        public void ReadJSON(JsonNode node)
        {
            Slots.Clear();
            Values = new JsonObject();
            if (node is not JsonObject json)
                return;
            foreach ((string id, JsonNode? saved) in json["slots"] as JsonObject ?? new JsonObject())
            {
                List<ActorRef> actors = new();
                foreach (JsonNode? entry in saved as JsonArray ?? new JsonArray())
                    if (entry is not null)
                    {
                        ActorRef actor = new();
                        actor.ReadJSON(entry);
                        actors.Add(actor);
                    }
                Slots[id] = actors;
            }
            Values = json["values"]?.DeepClone() as JsonObject ?? new JsonObject();
        }

        public override string ToString() => $"{Slots.Count} slot(s), {Values.Count} value(s)";
    }

    // Plays a Choreo Graph on its actor.
    [ScriptHosted]
    [ComponentDescription("Plays a Choreo Graph on this actor: which actors fill its slots, and which Blackboard values differ here.")]
    [ComponentIcon("Graph", Color = "#7ab8e8")]
    public sealed class ChoreoDriver : Component
    {
        [Tooltip("The Choreo Graph to play")]
        public ChoreoGraphRef Graph;
        [Tooltip("Plays when the game starts or the actor is spawned")]
        public bool PlayOnStart;
        [Tooltip("The actors of the graph's slots, and Blackboard values that differ here")]
        public ChoreoBindings Bindings = new();

        private readonly List<ChoreoPlay> _plays = new();
        private bool _started;

        public IReadOnlyList<ChoreoPlay> Plays => _plays;
        public bool IsPlaying => _plays.Count > 0;
        // The newest play, or null.
        public ChoreoPlay? Current => _plays.Count > 0 ? _plays[^1] : null;

        // Play On Start counts again, for the next time the editor plays.
        internal void ResetStart() => _started = false;

        // Raised when a play is over, with how it ended.
        public event Action<ChoreoPlay>? Finished;

        // Plays the graph. slots fill slots by name for this play only: an actor, a component of one, or a list of them.
        // The operation ends with the outcome. While it plays, the graph's Start decides what a second Play does.
        public Operation<StepEnd> Play(params (string Slot, object? Actor)[] slots) => Start(slots, false, null).Done;

        internal (Operation<StepEnd> Done, ChoreoPlay? Play) Start((string Slot, object? Actor)[] slots, bool preview, ulong? seed)
        {
            (Operation<StepEnd>, ChoreoPlay?) Refuse(string why)
            {
                Debug.LogError($"[Choreo] {(IsAttached ? Actor.Name : "A Choreo Driver")} can't play: {why}");
                return (Operation.FromResult(StepEnd.Failed), null);
            }
            ScriptThread.CheckMain("ChoreoDriver.Play");
            if (!IsAttached)
                return Refuse("it isn't on an actor");
            if (Graph.IsNone)
                return Refuse("it has no Choreo Graph");
            if (Graph.Load() is not { } graph)
                return Refuse("its Choreo Graph can't be loaded");
            if (graph.Problem is { } problem)
                return Refuse($"{graph.Name}: {problem}");
            if (_plays.Count > 0 && !preview)
            {
                if (graph.Data.WhilePlaying == ChoreoReentry.Ignore)
                    return (_plays[^1].Done, _plays[^1]);
                if (graph.Data.WhilePlaying == ChoreoReentry.Restart)
                    StopNow();
            }

            ChoreoPlay play = ChoreoSystem.Create(graph, Actor, this, preview, seed);
            foreach (ChoreoEntry entry in graph.Data.Blackboard)
                play.Blackboard.Add(entry, Bindings.Values[entry.Id]);
            for (int i = 0; i < graph.Slots.Length; i++)
            {
                ChoreoGraph.Slot slot = graph.Slots[i];
                if (slot.Data.IsSelf && slot.Type is { } own && Actor.ComponentAnywhere(own) is null)
                    return Refuse($"{graph.Name} is made for actors with a {own.Name}");
                if (slot.Data.FilledBy != ChoreoSlotSource.ChoreoDriver || !Bindings.Slots.TryGetValue(slot.Data.Id, out List<ActorRef>? set))
                    continue;
                foreach (ActorRef reference in set)
                    if (Actor.Known(reference.ID) is { } actor && !play.Fill(i, actor, false, false))
                        return Refuse($"{actor.Name}, set for the slot {slot.Data.Name}, has no {slot.Type!.Name}");
            }
            foreach ((string name, object? value) in slots)
            {
                ChoreoGraph.Slot? slot = Array.Find(graph.Slots, s => s.Data.Name == name);
                if (slot is null || slot.Data.IsSelf)
                    return Refuse(slot is null ? $"{graph.Name} has no slot named \"{name}\"" : "Self is always the actor with the Choreo Driver");
                play.SlotActors(slot.Index).Clear();
                foreach (Actor actor in ActorsOf(value))
                    if (!play.Fill(slot.Index, actor, false, false))
                        return Refuse($"{actor.Name}, passed for the slot {name}, has no {slot.Type!.Name}");
            }
            if (!preview)
                foreach (ChoreoGraph.Slot slot in graph.Slots)
                    if (slot.Data is { Required: true, IsSelf: false } && slot.Data.FilledBy != ChoreoSlotSource.Step && play.SlotActors(slot.Index).Count == 0)
                        return Refuse($"{graph.Name}: the slot {slot.Data.Name} is empty");
            _plays.Add(play);
            ChoreoSystem.Begin(play);
            return (play.Done, play);
        }

        private static IEnumerable<Actor> ActorsOf(object? value)
        {
            switch (value)
            {
                case Actor { IsValid: true } actor:
                    yield return actor;
                    break;
                case ActorRef reference when Actor.Known(reference.ID) is { } known:
                    yield return known;
                    break;
                case Transform transform when Actor.Known(transform.ActorID) is { } moved:
                    yield return moved;
                    break;
                case string:
                    break;
                case System.Collections.IEnumerable list:
                    foreach (object? item in list)
                        foreach (Actor inner in ActorsOf(item))
                            yield return inner;
                    break;
                case not null when ActorRegistry.GetOwner(value) is { IsValid: true } owner:
                    yield return owner;
                    break;
            }
        }

        public void Suspend() => Each(static play => play.Suspend());
        public void Resume() => Each(static play => play.Resume());
        public void Mute() => Each(static play => play.Mute());
        public void Unmute() => Each(static play => play.Unmute());
        // Starts no more Steps and lets the running ones wind down.
        public void Stop() => Each(static play => play.Stop());
        // Ends everything in this frame.
        public void StopNow() => Each(static play => play.StopNow());

        // Starts the Graph Signal nodes for the value in every play of this driver.
        public void SendGraphSignal<TSignal>(TSignal signal, IContextObject? about = null) where TSignal : struct, Enum
        {
            foreach (ChoreoPlay play in _plays.ToArray())
                play.SendGraphSignal(signal, about);
        }

        // Calls OnReceiveMessage on the running Steps of every play.
        public void SendMessage<T>(T payload)
        {
            foreach (ChoreoPlay play in _plays.ToArray())
                play.SendMessage(payload);
        }

        private void Each(Action<ChoreoPlay> call)
        {
            foreach (ChoreoPlay play in _plays.ToArray())
                call(play);
        }

        internal void AutoStart()
        {
            if (_started || Actor is not { ActiveInHierarchy: true })
                return;
            _started = true;
            if (PlayOnStart)
                Play();
        }

        internal void OnEnded(ChoreoPlay play)
        {
            _plays.Remove(play);
            try
            {
                Finished?.Invoke(play);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        protected override void OnAttached() => ChoreoSystem.Drivers.Add(this);

        protected override void OnDetached()
        {
            StopNow();
            ChoreoSystem.Drivers.Remove(this);
        }
    }
}
