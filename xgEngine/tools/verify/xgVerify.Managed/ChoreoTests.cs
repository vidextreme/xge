// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Choreo Graph runtime: flows, compositions, slots, signals, stopping, functions and layered values, without an engine.

using System.Text.Json.Nodes;
using xg;
using xg.math;

internal static partial class Program
{
    private static readonly List<string> _choreoLog = new();
    private static ulong _choreoActors = 9000;

    [Signal]
    internal enum ChoreoTestSignal
    {
        Hit,
        [FormerlyNamed("Missed")]
        Miss,
    }

    internal sealed class ChoreoHealth
    {
        public int Value = 10;
    }

    internal sealed class ChoreoTestComponent : Component
    {
        public int Calls;

        [Step("Call Me")]
        public void CallMe(int amount = 3) => Calls += amount;
    }

    // Ends after Seconds, or fails.
    internal sealed class LogStep : Step
    {
        public string Name = "step";
        public float Seconds = 0.0f;
        public bool Fails = false;
        public float Outro = -1.0f;
        public bool Leaves = false;
        private float _outro;
        private bool _ending;

        protected override void OnInitialize() => _choreoLog.Add($"init {Name}");
        protected override void OnStart(SlotRef slot)
        {
            _ending = false;
            _choreoLog.Add($"start {Name}");
            if (Leaves)
                Continue();
            if (Fails && Seconds <= 0.0f)
                Fail();
            else if (Seconds == 0.0f)
                End();
        }

        protected override void OnUpdate(float deltaTime)
        {
            if (_ending && (_outro -= deltaTime) <= 0.0f)
                End();
            else if (Seconds > 0.0f && ElapsedTime >= Seconds)
            {
                if (Fails)
                    Fail();
                else
                    End(ElapsedTime - Seconds);
            }
        }

        protected override void OnSuspend() => _choreoLog.Add($"suspend {Name}");
        protected override void OnResume() => _choreoLog.Add($"resume {Name}");
        protected override void OnMute() => _choreoLog.Add($"mute {Name}");
        protected override void OnUnmute() => _choreoLog.Add($"unmute {Name}");
        protected override void OnReceiveMessage<T>(T payload) => _choreoLog.Add($"message {payload}");
        protected override void OnTryEnd()
        {
            if (Outro < 0.0f)
            {
                End();
                return;
            }
            _ending = true;
            _outro = Outro;
        }

        protected override void OnEnd(StepEnd end) => _choreoLog.Add($"end {Name} {end}");
        protected override void OnRelease() => _choreoLog.Add($"release {Name}");
    }

    internal sealed class SignalStep : Step
    {
        public bool ToGraph = false;
        public Actor? About = null;

        protected override void OnStart(SlotRef slot)
        {
            if (ToGraph)
                Choreo.SendGraphSignal(ChoreoTestSignal.Hit, About);
            else
                Choreo.SendSignal(ChoreoTestSignal.Hit, About ?? Self);
        }

        protected override void OnUpdate(float deltaTime) => End();
    }

    internal sealed class HealthStep : Step<ChoreoHealth>
    {
        protected override void OnStart(SlotRef<ChoreoHealth> slot)
        {
            slot.Object.Value--;
            _choreoLog.Add($"health {slot.Object.Value}");
            End();
        }
    }

    internal static class ChoreoFunctions
    {
        [Step("Async Twice")]
        public static async Task AsyncTwice(StepContext context, float seconds = 0.25f, CancellationToken cancel = default)
        {
            _choreoLog.Add("async a");
            await context.Wait(seconds);
            _choreoLog.Add("async b");
            await context.Wait(seconds);
            _choreoLog.Add("async c");
        }

        [Step]
        public static void AddNumbers(int first, int second = 4) => _choreoLog.Add($"sum {first + second}");

        [Step]
        public static bool Refuses() => false;

        [Step]
        public static void Throws() => throw new InvalidOperationException("on purpose");

        [Step]
        public static Actor? GiveActor(SlotRef slot) => slot.Actor;

        [Step]
        public static void Hurts(SlotRef<ChoreoHealth> target, int amount = 2) => target.Object.Value -= amount;

        [Step]
        public static void BadParameter(List<int> values) { }

        [Step]
        public static async void BadAsync() => await Task.Yield();

        [Condition("Is Above")]
        public static bool IsAbove(StepContext context, float value, float limit = 0.5f) => value > limit;

        [Step]
        [FormerlyNamed("OldName")]
        public static void Renamed([FormerlyNamed("before")] int after = 1) => _choreoLog.Add($"renamed {after}");
    }

    private sealed class ChoreoBuilder
    {
        public readonly ChoreoGraphData Data = ChoreoGraphData.Create();
        public string Page;

        public ChoreoBuilder()
        {
            Page = Data.Pages[0].Id;
            Data.Signals = StepCatalog.KeyOf(typeof(ChoreoTestSignal));
        }

        public ChoreoNode Start => Data.Start!;

        public ChoreoNode Add(ChoreoNodeKind kind, int branches = 0)
        {
            ChoreoNode node = new() { Page = Page, Kind = kind };
            for (int i = 0; i < branches; i++)
                node.Branches.Add(new ChoreoBranch());
            Data.Nodes.Add(node);
            return node;
        }

        public ChoreoNode Step(string key, params (string Name, object Value)[] values)
        {
            ChoreoNode node = Add(ChoreoNodeKind.Step);
            node.Step = key;
            foreach ((string name, object value) in values)
                node.Values[name] = ChoreoValues.WriteField(value, value.GetType());
            return node;
        }

        public ChoreoNode Log(string name, float seconds = 0.0f, params (string Name, object Value)[] values)
        {
            ChoreoNode node = Step(StepCatalog.KeyOf(typeof(LogStep)), values);
            node.Values["Name"] = ChoreoValues.WriteField(name, typeof(string));
            node.Values["Seconds"] = ChoreoValues.WriteField(seconds, typeof(float));
            return node;
        }

        public ChoreoNode Function(string name, params (string Name, object Value)[] values) =>
            Step(StepCatalog.KeyOf(typeof(ChoreoFunctions).GetMethod(name)!), values);

        public ChoreoWire Wire(ChoreoNode from, ChoreoNode to, string pin = ChoreoWire.NextPin)
        {
            ChoreoWire wire = new() { From = from.Id, To = to.Id, Pin = pin };
            Data.Wires.Add(wire);
            return wire;
        }

        public void Branch(ChoreoNode from, int branch, ChoreoNode to) => Wire(from, to, ChoreoWire.BranchPin(branch));

        public ChoreoPlay Play(Actor? self = null, ulong seed = 1, bool preview = false, Action<ChoreoPlay>? prepare = null)
        {
            _choreoLog.Clear();
            ChoreoGraph graph = ChoreoGraph.Create(ChoreoGraphData.FromJSON(Data.ToJSON(true)), "Test");
            ChoreoPlay play = ChoreoSystem.Create(graph, self ?? NewActor(), null, preview, seed);
            foreach (ChoreoEntry entry in graph.Data.Blackboard)
                play.Blackboard.Add(entry, null);
            prepare?.Invoke(play);
            ChoreoSystem.Begin(play);
            return play;
        }
    }

    private static Actor NewActor(params object[] components)
    {
        Actor actor = new() { ID = new ActorID(++_choreoActors) };
        ActorRegistry.Register(actor);
        foreach (object component in components)
            actor.AddComponent(component);
        return actor;
    }

    private static string Took()
    {
        string text = string.Join(", ", _choreoLog.Where(l => !l.StartsWith("init") && !l.StartsWith("release")));
        _choreoLog.Clear();
        return text;
    }

    private static void Tick(float deltaTime = 0.1f, int times = 1)
    {
        for (int i = 0; i < times; i++)
        {
            ChoreoSystem.Update(deltaTime);
            ChoreoSystem.LateUpdate(deltaTime);
        }
    }

    private static void Says(string expected, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        string took = Took();
        Check(took == expected, $"\"{took}\", expected \"{expected}\"", line);
    }

    private static void TestChoreoFlows()
    {
        ChoreoSystem.Recording = true;
        ChoreoBuilder g = new();
        ChoreoNode a = g.Log("a", 0.5f), b = g.Log("b"), c = g.Log("c", 0.3f);
        g.Wire(g.Start, a);
        g.Wire(a, b);
        g.Wire(b, c);
        ChoreoPlay play = g.Play();
        Says("start a");
        Tick(0.4f);
        Says("");
        Tick(0.4f);
        Says("end a Finished, start b, end b Finished, start c, end c Finished");
        Check(!play.IsPlaying && play.Outcome == StepEnd.Finished, "ended, leftover time carried over");

        a.Play = StepPlayMode.Concurrent;
        play = g.Play();
        Says("start a, start b, end b Finished, start c");
        Tick(1.0f);
        Says("end a Finished, end c Finished");
        Check(!play.IsPlaying, "a concurrent Step keeps the play open");

        g = new();
        a = g.Log("a", 0.5f, ("Leaves", true));
        b = g.Log("b");
        g.Wire(g.Start, a);
        g.Wire(a, b);
        g.Play();
        Says("start a, start b, end b Finished");
        Tick(0.6f);
        Says("end a Finished");

        g = new();
        a = g.Log("a", 0.1f, ("Fails", true));
        b = g.Log("b");
        g.Wire(g.Start, a);
        g.Wire(a, b);
        play = g.Play();
        Tick(0.2f);
        Says("start a, end a Failed");
        Check(play.Outcome == StepEnd.Failed, "a failed flow fails the play");
        Check(_choreoLog.Count == 0 && play.Done.Result == StepEnd.Failed, "the operation has the outcome");

        g = new();
        a = g.Log("a");
        b = g.Log("b");
        g.Wire(g.Start, a);
        g.Wire(a, b);
        g.Wire(b, a);
        play = g.Play();
        Check(!play.IsPlaying && play.Outcome != StepEnd.Finished, "an instant loop is stopped");
        Took();

        ChoreoNode w = g.Step(StepCatalog.KeyOf(typeof(WaitStep)), ("Seconds", 0.1f));
        g.Data.Wires.Clear();
        g.Wire(g.Start, a);
        g.Wire(a, w);
        g.Wire(w, a);
        play = g.Play();
        Tick(0.05f, 21);
        Check(play.IsPlaying && _choreoLog.Count(l => l == "start a") is 11 or 10, "a loop with a Wait runs on");
        Check(_choreoLog.Count(l => l == "init a") == 1, "one Step object per node and play");
        play.StopNow();
        Check(_choreoLog.Contains("release a") && !play.IsPlaying, "released at the end");
    }

    private static void TestChoreoCompositions()
    {
        ChoreoBuilder g = new();
        ChoreoNode seq = g.Add(ChoreoNodeKind.Sequence, 3), done = g.Log("done");
        g.Wire(g.Start, seq);
        g.Wire(seq, done);
        g.Branch(seq, 0, g.Log("a", 0.1f));
        g.Branch(seq, 1, g.Log("b"));
        g.Branch(seq, 2, g.Log("c"));
        g.Play();
        Tick();
        Says("start a, end a Finished, start b, end b Finished, start c, end c Finished, start done, end done Finished");

        seq.Kind = ChoreoNodeKind.Selector;
        g.Data.Nodes.Find(n => n.Id == g.Data.Wires[2].To)!.Values["Fails"] = ChoreoValues.WriteField(true, typeof(bool));
        g.Play();
        Tick();
        Says("start a, end a Failed, start b, end b Finished, start done, end done Finished");

        seq.Kind = ChoreoNodeKind.Sequence;
        ChoreoPlay play = g.Play();
        Tick();
        Says("start a, end a Failed");
        Check(play.Outcome == StepEnd.Failed, "Sequence stops at the first failure");

        g = new();
        ChoreoNode par = g.Add(ChoreoNodeKind.Parallel, 2);
        done = g.Log("done");
        g.Wire(g.Start, par);
        g.Wire(par, done);
        g.Branch(par, 0, g.Log("a", 0.1f));
        g.Branch(par, 1, g.Log("b", 0.3f));
        g.Play();
        Tick(0.1f, 4);
        Says("start a, start b, end a Finished, end b Finished, start done, end done Finished");

        g = new();
        ChoreoNode rep = g.Add(ChoreoNodeKind.Repeat, 1);
        rep.Count = 3;
        done = g.Log("done");
        g.Wire(g.Start, rep);
        g.Wire(rep, done);
        g.Branch(rep, 0, g.Log("r"));
        g.Play();
        Says("start r, end r Finished, start r, end r Finished, start r, end r Finished, start done, end done Finished");
        rep.Count = 0;
        play = g.Play();
        Check(!play.IsPlaying, "an endless Repeat of nothing is stopped");
        Took();

        g = new();
        ChoreoNode pick = g.Add(ChoreoNodeKind.Pick, 3);
        g.Wire(g.Start, pick);
        for (int i = 0; i < 3; i++)
            g.Branch(pick, i, g.Log($"p{i}"));
        HashSet<string> seen = new();
        for (ulong seed = 1; seed < 40; seed++)
        {
            g.Play(null, seed);
            seen.Add(Took());
        }
        Check(seen.Count == 3, "Pick reaches every branch");
        pick.ChooseBy = ChoreoPickBy.Weight;
        pick.Branches[0].Weight = 0.0f;
        pick.Branches[2].Weight = 0.0f;
        seen.Clear();
        for (ulong seed = 1; seed < 20; seed++)
        {
            g.Play(null, seed);
            seen.Add(Took());
        }
        Check(seen.Count == 1 && seen.First().Contains("p1"), "weights of 0 are never picked");
        g.Data.Blackboard.Add(new ChoreoEntry { Id = "power", Name = "Power", Value = 0.8f });
        pick.ChooseBy = ChoreoPickBy.Condition;
        string above = StepCatalog.KeyOf(typeof(ChoreoFunctions).GetMethod("IsAbove")!);
        pick.Branches[0].Condition = new ChoreoCondition { Key = above, Values = new JsonObject { ["value"] = ChoreoValues.WriteField(0.1f, typeof(float)) } };
        pick.Branches[1].Condition = new ChoreoCondition { Key = above, Links = { ["value"] = "power" } };
        g.Play();
        Says("start p1, end p1 Finished");
        pick.Branches[0].Condition!.Invert = true;
        g.Play();
        Says("start p0, end p0 Finished");

        g = new();
        ChoreoNode join = g.Add(ChoreoNodeKind.Join), a = g.Log("a", 0.1f), b = g.Log("b", 0.3f);
        done = g.Log("done");
        g.Wire(g.Start, a);
        g.Wire(g.Start, b);
        g.Wire(a, join);
        g.Wire(b, join);
        g.Wire(join, done);
        g.Play();
        Tick(0.1f, 2);
        Says("start a, start b, end a Finished");
        Tick(0.1f, 2);
        Says("end b Finished, start done, end done Finished");

        g = new();
        ChoreoPage sub = new() { Name = "Sub", Parent = g.Page };
        g.Data.Pages.Add(sub);
        ChoreoNode terminus = g.Add(ChoreoNodeKind.Terminus);
        terminus.Subpage = sub.Id;
        done = g.Log("done");
        g.Wire(g.Start, terminus);
        g.Wire(terminus, done);
        g.Page = sub.Id;
        ChoreoNode entry = g.Add(ChoreoNodeKind.Entry);
        g.Wire(entry, g.Log("inside", 0.1f));
        g.Play();
        Tick(0.1f, 2);
        Says("start inside, end inside Finished, start done, end done Finished");
    }

    private static void TestChoreoReentry()
    {
        foreach ((ChoreoReentry mode, string expected) in new[]
        {
            (ChoreoReentry.Ignore, "start a, end a Finished"),
            (ChoreoReentry.Restart, "start a, end a Stopped, start a, end a Finished"),
            (ChoreoReentry.PlayAgain, "start a, start a, end a Finished, end a Finished"),
        })
        {
            ChoreoBuilder g = new();
            ChoreoNode a = g.Log("a", 0.5f), w = g.Step(StepCatalog.KeyOf(typeof(WaitStep)), ("Seconds", 0.2f));
            a.IfRunning = mode;
            g.Wire(g.Start, a);
            g.Wire(g.Start, w);
            g.Wire(w, a);
            ChoreoPlay play = g.Play();
            Tick(0.1f, 12);
            Says(expected);
            Check(!play.IsPlaying && play.Outcome == StepEnd.Finished, $"{mode} finishes");
        }

        ChoreoBuilder r = new();
        ChoreoNode group = r.Add(ChoreoNodeKind.Sequence, 1), wait = r.Step(StepCatalog.KeyOf(typeof(WaitStep)), ("Seconds", 0.2f));
        group.IfRunning = ChoreoReentry.Restart;
        r.Branch(group, 0, r.Log("in", 0.5f));
        r.Wire(r.Start, group);
        r.Wire(r.Start, wait);
        r.Wire(wait, group);
        r.Wire(group, r.Log("done"));
        ChoreoPlay restarted = r.Play();
        Tick(0.1f, 12);
        Says("start in, end in Stopped, start in, end in Finished, start done, end done Finished");
        Check(!restarted.IsPlaying, "a restarted composition finishes");
    }

    private static void TestChoreoControl()
    {
        ChoreoBuilder g = new();
        ChoreoNode a = g.Log("a", 1.0f);
        g.Wire(g.Start, a);
        ChoreoPlay play = g.Play();
        play.Suspend();
        Tick(1.0f, 3);
        play.Resume();
        play.Mute();
        play.Unmute();
        play.SendMessage(5);
        Says("start a, suspend a, resume a, mute a, unmute a, message 5");
        Check(play.IsPlaying && play.Time == 0.0f, "suspended time doesn't count");
        play.Stop();
        Says("end a Stopped");
        Check(!play.IsPlaying && play.Outcome == StepEnd.Stopped, "stopped at once without an outro");

        a.Values["Outro"] = ChoreoValues.WriteField(0.3f, typeof(float));
        a.Values["Seconds"] = ChoreoValues.WriteField(50.0f, typeof(float));
        play = g.Play();
        play.Stop();
        Check(play is { IsPlaying: true, IsStopping: true }, "winds down");
        Tick(0.1f, 5);
        Says("start a, end a Stopped");
        Check(!play.IsPlaying, "ended after the outro");

        a.Values["Outro"] = ChoreoValues.WriteField(100.0f, typeof(float));
        play = g.Play();
        play.Stop();
        Tick(1.0f, 7);
        Check(!play.IsPlaying, "an outro is cut after the limit");
        play = g.Play();
        play.StopNow();
        Says("start a, end a Stopped");

        List<string> held = new();
        ChoreoBuilder h = new();
        ChoreoNode first = h.Log("first"), second = h.Log("second");
        h.Wire(h.Start, first);
        h.Wire(first, second);
        ChoreoSystem.BeforeNode = (_, node) => node.Data.Id == second.Id && held.Count == 0 && Add(held);
        play = h.Play();
        Says("start first, end first Finished");
        Check(ChoreoSystem.IsBroken && play.HeldAt?.Data.Id == second.Id, "held before the node");
        Tick(1.0f, 2);
        Check(play.Time == 0.0f, "time stands still");
        ChoreoSystem.Continue();
        Says("start second, end second Finished");
        ChoreoSystem.BeforeNode = null;

        static bool Add(List<string> to)
        {
            to.Add("x");
            return true;
        }
    }

    private static void TestChoreoSignals()
    {
        ChoreoBuilder g = new();
        g.Data.Slots.Add(new ChoreoSlot { Id = "who", Name = "Who", FilledBy = ChoreoSlotSource.Step });
        ChoreoNode send = g.Step(StepCatalog.KeyOf(typeof(SignalStep)));
        send.Signals.Add(new ChoreoSignalPin { Name = "Hit", PutContextIn = "who" });
        g.Wire(g.Start, send);
        g.Wire(send, g.Log("hit"), ChoreoWire.SignalPin("Hit"));
        g.Wire(send, g.Log("next"));
        Actor self = NewActor();
        ChoreoPlay play = g.Play(self);
        Tick();
        Says("start hit, end hit Finished, start next, end next Finished");
        Check(play.SlotByName("Who").Actor == self, "the context object went into the slot");

        g = new();
        ChoreoNode wait = g.Log("wait", 1.0f), on = g.Add(ChoreoNodeKind.GraphSignal);
        on.Signal = "Missed";
        g.Wire(g.Start, wait);
        g.Wire(on, g.Log("missed"));
        play = g.Play();
        play.SendGraphSignal(ChoreoTestSignal.Hit);
        Says("start wait");
        play.Suspend();
        play.SendGraphSignal(ChoreoTestSignal.Miss);
        Says("suspend wait");
        play.Resume();
        Says("resume wait, start missed, end missed Finished");
        play.StopNow();
        Took();
    }

    private static void TestChoreoLivesWith()
    {
        ChoreoBuilder g = new();
        ChoreoNode owner = g.Log("owner", 0.5f), glow = g.Log("glow", -1.0f), after = g.Log("after");
        glow.LivesWith = owner.Id;
        ChoreoNode never = g.Log("never");
        g.Wire(g.Start, owner);
        g.Wire(owner, after);
        g.Wire(glow, never);
        ChoreoPlay play = g.Play();
        Says("start owner, start glow");
        Tick(0.1f, 6);
        Says("end owner Finished, end glow Stopped, start after, end after Finished");
        Check(!play.IsPlaying && play.Outcome == StepEnd.Finished, "ends with its owner, and the flow doesn't go on from it");

        g = new ChoreoBuilder();
        owner = g.Log("owner", 0.3f);
        glow = g.Log("glow", -1.0f, ("Outro", 0.25f));
        glow.LivesWith = owner.Id;
        g.Wire(g.Start, owner);
        play = g.Play();
        Tick(0.1f, 4);
        Says("start owner, start glow, end owner Finished");
        Check(play.IsPlaying, "an outro of it still plays");
        Tick(0.1f, 4);
        Says("end glow Stopped");
        Check(!play.IsPlaying, "then the play ends");

        g = new ChoreoBuilder();
        owner = g.Log("owner", 0.3f);
        ChoreoNode wait = g.Log("wait", 1.0f), late = g.Log("late", -1.0f);
        late.LivesWith = owner.Id;
        g.Wire(g.Start, owner);
        g.Wire(g.Start, wait);
        g.Wire(wait, late);
        g.Wire(late, after = g.Log("after"));
        play = g.Play();
        Tick(0.25f, 5);
        Says("start owner, start wait, end owner Finished, end wait Finished");
        Check(!play.IsPlaying, "a flow that reaches it while its owner isn't running ends there");

        g = new ChoreoBuilder();
        owner = g.Log("owner", 0.45f);
        ChoreoNode loop = g.Add(ChoreoNodeKind.Repeat, 1), beat = g.Log("beat", 0.2f);
        loop.Count = 0;
        loop.LivesWith = owner.Id;
        g.Branch(loop, 0, beat);
        g.Wire(loop, g.Log("no"));
        g.Wire(g.Start, owner);
        play = g.Play();
        Tick(0.1f, 6);
        Says("start owner, start beat, end beat Finished, start beat, end beat Finished, start beat, end owner Finished, end beat Stopped");
        Check(!play.IsPlaying, "a composition ends with all it holds");

        g = new ChoreoBuilder();
        ChoreoNode group = g.Add(ChoreoNodeKind.Sequence, 2);
        g.Branch(group, 0, g.Log("one", 0.2f));
        g.Branch(group, 1, g.Log("two", 0.2f));
        glow = g.Log("glow", -1.0f);
        glow.LivesWith = group.Id;
        g.Wire(g.Start, group);
        play = g.Play();
        Tick(0.1f, 5);
        Says("start glow, start one, end one Finished, start two, end two Finished, end glow Stopped");
        Check(!play.IsPlaying, "a composition can be the owner");

        ChoreoNode a = g.Log("a", 1.0f), b = g.Log("b", 1.0f);
        a.LivesWith = b.Id;
        b.LivesWith = a.Id;
        Check(g.Data.WouldCircle(a, b) && g.Data.WouldCircle(a, a) && !g.Data.WouldCircle(owner, group), "circles are found");
        ChoreoGraph circle = ChoreoGraph.Create(g.Data);
        Check(circle.Nodes.Count(n => n.Owner is not null) <= 2, "and don't hang the graph");
        ChoreoGraphData back = ChoreoGraphData.FromJSON(g.Data.ToJSON(true));
        Check(back.FindNode(a.Id)!.LivesWith == b.Id, "saved for the game");
    }

    private static void TestChoreoKeepsPlaying()
    {
        ChoreoBuilder g = new();
        g.Data.KeepPlaying = true;
        ChoreoNode hit = g.Add(ChoreoNodeKind.GraphSignal), miss = g.Add(ChoreoNodeKind.GraphSignal);
        hit.Signal = "Hit";
        miss.Signal = "Miss";
        g.Wire(hit, g.Log("hit"));
        ChoreoNode bye = g.Log("bye", 0.25f);
        g.Wire(miss, bye);
        ChoreoPlay play = g.Play();
        Tick(0.1f, 20);
        Check(play.IsPlaying, "plays on with nothing to do");
        bool done = false;
        Check(play.SendGraphSignal("Hit", null) && !play.SendGraphSignal("Nothing", null, () => done = true) && !done, "by name, and it says when nobody waits");
        Says("start hit, end hit Finished");
        Check(play.SendGraphSignal("Miss", null, () => done = true) && !done, "a flow that takes time");
        Tick(0.1f, 2);
        Check(!done, "still running");
        Tick(0.1f, 2);
        Check(done && play.IsPlaying, "told when the flow is over");
        play.Stop();
        Check(!play.IsPlaying, "until it is stopped");

        g = new ChoreoBuilder();
        g.Data.Time = ChoreoTime.Unscaled;
        g.Wire(g.Start, g.Log("real", 0.5f));
        play = g.Play();
        for (int i = 0; i < 6; i++)
            ChoreoSystem.Update(0.0f, unscaled: 0.1f);
        Check(!play.IsPlaying, "an Unscaled graph plays while the game's time stands still");
        g.Data.Time = ChoreoTime.Game;
        play = g.Play();
        for (int i = 0; i < 6; i++)
            ChoreoSystem.Update(0.0f, unscaled: 0.1f);
        Check(play is { IsPlaying: true, Time: 0.0f }, "a Game one stands still");
        play.StopNow();
        Check(ChoreoGraphData.FromJSON(new ChoreoGraphData { Time = ChoreoTime.Unscaled, KeepPlaying = true }.ToJSON()) is { Time: ChoreoTime.Unscaled, KeepPlaying: true }, "both are saved");
    }

    private static void TestChoreoSlots()
    {
        ChoreoHealth one = new(), two = new();
        Actor first = NewActor(one), second = NewActor(two), bare = NewActor();
        ChoreoBuilder g = new();
        g.Data.Slots.Add(new ChoreoSlot { Id = "t", Name = "Targets", Many = true, Type = StepCatalog.KeyOf(typeof(ChoreoHealth)) });
        ChoreoNode hurt = g.Step(StepCatalog.KeyOf(typeof(HealthStep)));
        hurt.Slot = "t";
        g.Wire(g.Start, hurt);
        g.Wire(hurt, g.Log("done"));
        g.Play(null, 1, false, play =>
        {
            Check(play.Fill(1, first, false) && play.Fill(1, second, false), "both fit");
            Check(!play.Fill(1, bare, false, false), "an actor without the component is refused");
        });
        Says("health 9, health 9, start done, end done Finished");

        ChoreoPlay empty = g.Play();
        Check(empty.Outcome == StepEnd.Failed, "an empty required slot fails");
        g.Data.Slots[1].Required = false;
        g.Play();
        Says("start done, end done Finished");

        g = new();
        g.Data.Slots.Add(new ChoreoSlot { Id = "r", Name = "Result", FilledBy = ChoreoSlotSource.Step });
        ChoreoNode give = g.Function("GiveActor");
        give.PutResultIn = "r";
        g.Wire(g.Start, give);
        Actor self = NewActor();
        Check(g.Play(self).SlotByName("Result").Actor == self, "Put Result In");

        g = new();
        ChoreoNode call = g.Step(StepCatalog.KeyOf(typeof(ChoreoTestComponent).GetMethod("CallMe")!));
        g.Wire(g.Start, call);
        ChoreoTestComponent component = new();
        g.Play(NewActor(component));
        Check(component.Calls == 3, "a component's method runs on the slot's component");
        Check(g.Play(NewActor()).Outcome == StepEnd.Failed, "and fails without it");
    }

    private static void TestChoreoFunctions()
    {
        StepCatalog.Refresh(true);
        Check(StepCatalog.Problems.Count(p => p.Contains("Bad")) == 2, "methods that can't work are listed");
        StepInfo sum = StepCatalog.FindStep(StepCatalog.KeyOf(typeof(ChoreoFunctions).GetMethod("AddNumbers")!))!;
        Check(sum.Title == "Add Numbers" && sum.Params.Count == 2 && sum.Params[1].Default is 4 && !sum.UsesSlot, "described from the signature");
        StepInfo hurts = StepCatalog.FindStep(StepCatalog.KeyOf(typeof(ChoreoFunctions).GetMethod("Hurts")!))!;
        Check(hurts.SlotType == typeof(ChoreoHealth) && hurts.UsesSlot && hurts.Params.Count == 1, "SlotRef<T> is the slot, not a value");
        Check(StepCatalog.FindStep(sum.Key.Replace("AddNumbers", "OldName"))?.Method?.Name == "Renamed", "found under its earlier name");

        ChoreoBuilder g = new();
        ChoreoNode add = g.Function("AddNumbers", ("first", 5)), slow = g.Function("AsyncTwice"), renamed = g.Function("Renamed", ("before", 7));
        g.Wire(g.Start, add);
        g.Wire(add, slow);
        g.Wire(slow, renamed);
        ChoreoPlay play = g.Play();
        Says("sum 9, async a");
        Tick(0.1f, 2);
        Says("");
        Tick(0.1f);
        Says("async b");
        Tick(0.1f, 2);
        Says("async c, renamed 7");
        Check(play.Outcome == StepEnd.Finished && !play.IsPlaying, "async function finished");

        play = g.Play();
        play.Suspend();
        Tick(1.0f, 3);
        play.Resume();
        Says("sum 9, async a");
        play.Stop();
        Tick(1.0f, 3);
        Says("");
        Check(play.Outcome == StepEnd.Stopped, "a stopped function doesn't go on");

        foreach (string name in new[] { "Refuses", "Throws" })
        {
            g = new();
            g.Wire(g.Start, g.Function(name));
            Check(g.Play().Outcome == StepEnd.Failed, $"{name} fails its flow");
        }

        g = new();
        g.Wire(g.Start, g.Step("Gone.Step, Nowhere"));
        Check(g.Play().Outcome == StepEnd.Failed, "a missing Step fails");
        Check(g.Play(null, 1, true).IsPlaying, "and is acted out in a preview");
        ChoreoSystem.Update(1.1f, true);
        Check(ChoreoSystem.Plays.Count == 0, "acted out for a second");

        int heard = 0;
        using (XFG.Core.EventX<string>.Subscribe("choreo.test", () => heard++))
        {
            g = new();
            g.Wire(g.Start, g.Step(StepCatalog.KeyOf(typeof(EventBroadcastStep)), ("Key", "choreo.test")));
            g.Play();
            Check(heard == 1, "Event Broadcast");
            g.Play(null, 1, true);
            Check(heard == 1, "not in a preview");
            ChoreoBridge.StopPreviews();
        }
        Took();
    }

    private static void TestChoreoValues()
    {
        ChoreoBuilder g = new();
        g.Data.Blackboard.Add(new ChoreoEntry { Id = "n", Name = "Name", Type = ChoreoValues.Text, Value = "from board" });
        ChoreoNode set = g.Add(ChoreoNodeKind.SetValue), log = g.Log("own");
        set.Entry = "n";
        set.Value = "written";
        log.Links["Name"] = "n";
        g.Wire(g.Start, set);
        g.Wire(set, log);
        ChoreoPlay play = g.Play();
        Says("start written, end written Finished");
        Check(play.Blackboard.Get<string>("Name") == "written" && play.Blackboard.Set("Name", "x") && !play.Blackboard.Set("Name", 3), "typed access");

        const string guid = "0123456789abcdef0123456789abcdef";
        ChoreoStepData asset = new() { Step = StepCatalog.KeyOf(typeof(LogStep)), Values = new JsonObject { ["Name"] = ChoreoValues.WriteField("asset", typeof(string)), ["Seconds"] = ChoreoValues.WriteField(0.2f, typeof(float)) } };
        string key = ResourceID.TryParse(guid, out ResourceID id) ? id.File.ToString() : guid;
        ChoreoBridge.SetEdited(key, asset.ToJSON().ToJsonString());
        g = new();
        ChoreoNode node = g.Add(ChoreoNodeKind.Step);
        node.Asset = guid;
        g.Wire(g.Start, node);
        g.Play();
        Tick(0.3f);
        Says("start asset, end asset Finished");
        node.Values["Name"] = ChoreoValues.WriteField("override", typeof(string));
        g.Play();
        Says("start override");
        Tick(0.3f);
        Took();
        ChoreoBridge.SetEdited(key, null);

        Check(ChoreoValues.Convert("2.5", ChoreoValues.Text, ChoreoValues.Number)!.GetValue<float>() == 2.5f, "Text to Number");
        Check(ChoreoValues.Convert(3, ChoreoValues.WholeNumber, ChoreoValues.YesNo)!.GetValue<bool>(), "Whole Number to Yes/No");
        Check(ChoreoValues.Convert("abc", ChoreoValues.Text, ChoreoValues.WholeNumber)!.ToJsonString() == "0", "what can't convert becomes the default");
        foreach (string type in ChoreoValues.TypeNames)
        {
            object? value = ChoreoValues.Default(ChoreoValues.TypeOf(type)!);
            Check(ChoreoValues.NameOf(ChoreoValues.TypeOf(type)!) == type && (value is null || Equals(ChoreoValues.Read(ChoreoValues.Write(value), value.GetType(), null), value)), $"{type} is saved and read back");
        }

        object shared = new Vector3(1.0f, 2.0f, 3.0f);
        object? moved = ChoreoValues.Read(new JsonObject { ["x"] = 9.0f }, typeof(Vector3), shared);
        Check(Equals(moved, new Vector3(9.0f, 2.0f, 3.0f)) && Equals(shared, new Vector3(1.0f, 2.0f, 3.0f)), "reading a struct leaves its default alone");

        JsonObject saved = g.Data.ToJSON();
        Check(JsonNode.DeepEquals(ChoreoGraphData.FromJSON(saved).ToJSON(), saved), "the graph is saved and read back");
        JsonNode catalog = JsonNode.Parse(ChoreoBridge.Catalog())!;
        Check(catalog["steps"]!.AsArray().Count > 5 && catalog["signals"]!.AsArray().Count > 0, "the catalog as text");
    }

    private static void TestChoreoAssets()
    {
        ChoreoBuilder g = new();
        ChoreoNode a = g.Log("a");
        ChoreoWire wire = g.Wire(g.Start, a);
        wire.Points.AddRange(new[] { 10.0f, 20.5f });
        a.X = 100.25f;
        a.Note = string.Empty;
        a.Bookmark = true;
        g.Data.Comments.Add(new ChoreoComment { Page = g.Page, Text = "Why", Color = "Amber" });
        xg.editor.ChoreoGraphAsset asset = new() { Meta = new JsonObject { ["guid"] = xg.editor.AssetMeta.NewGuid(), ["tags"] = new JsonArray() }, Data = g.Data };
        asset.Extra["later"] = 5;
        xg.editor.ChoreoGraphAsset back = xg.editor.ChoreoGraphAsset.Parse(asset.ToJSON());
        Check(back.ToJSON() == asset.ToJSON() && back.Extra.Count == 1, "a graph file reads back the same, unknown keys kept");
        Check(back.Data.Nodes[1].Note == string.Empty && back.Data.Wires[0].Points.Count == 2, "an emptied note and reroute points are kept");
        string runtime = xg.editor.ChoreoGraphAsset.RuntimeJSON(asset.Data, "G");
        Check(!runtime.Contains("bookmark") && !runtime.Contains("comments") && !runtime.Contains("guid"), "the game's form has no editor data");
        bool threw = false;
        try { xg.editor.ChoreoGraphAsset.Parse("{\"version\": 99}"); } catch (InvalidDataException) { threw = true; }
        Check(threw, "a newer version is refused");
        Check(xg.editor.AssetMetaStore.IsEmbedded("a.xcg") && xg.editor.AssetMetaStore.IsEmbedded("a.xct"), "the meta is embedded");

        string root = Path.Combine(Path.GetTempPath(), "xgverify_choreo_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string graphPath = Path.Combine(root, "Boss.xcg"), stepPath = Path.Combine(root, "Hit.xct");
            asset.Write(graphPath);
            new xg.editor.ChoreoStepAsset { Meta = new JsonObject { ["guid"] = xg.editor.AssetMeta.NewGuid(), ["tags"] = new JsonArray() }, Data = new ChoreoStepData { Step = "x" } }.Write(stepPath);
            xg.editor.AssetPipeline pipeline = new(Path.Combine(root, "data"));
            xg.editor.ControlProfileAssets.Register(pipeline);
            xg.editor.ChoreoAssets.Register(pipeline);
            foreach (string path in new[] { graphPath, stepPath })
            {
                xg.editor.AssetMeta meta = xg.editor.AssetMetaStore.Read(path);
                xg.editor.AssetBuildResult result = pipeline.Build(new xg.editor.AssetBuildRequest(meta.Guid, path, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
                {
                    xg.editor.AssetItemUpdate update = xg.editor.AssetItemTable.Update(meta.Items, items);
                    meta.Items = update.Items;
                    return update;
                }));
                string? built = pipeline.FindFile(meta.Guid, path == graphPath ? ".xdg" : ".xdj");
                Check(result.Status == xg.editor.AssetBuildStatus.Imported && built is not null && Resources.ValidateChunkFile(File.ReadAllBytes(built)) == ChunkFileStatus.Valid,
                    $"{Path.GetExtension(path)} builds ({result.Status} {result.Error})");
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestChoreoBridge()
    {
        ChoreoSystem.Recording = true;
        ChoreoBuilder g = new();
        ChoreoNode par = g.Add(ChoreoNodeKind.Parallel, 1), a = g.Log("a", 1.0f);
        g.Wire(g.Start, par);
        g.Branch(par, 0, a);
        ChoreoPlay play = g.Play();
        Tick(0.25f);
        JsonNode snapshot = JsonNode.Parse(ChoreoBridge.Snapshot(play.Id, 0)!)!;
        Near(snapshot["nodes"]![a.Id]!["elapsed"]!.GetValue<float>(), 0.25, 1e-5);
        Check(snapshot["flows"]!.AsArray().Count == 2 && snapshot["flows"]![1]![0]!.GetValue<int>() == 1, "active flows as a tree");
        Check(snapshot["wires"]!.AsObject().Count == 2, "travelled wires");
        Check(snapshot["log"]!.AsArray().Count == snapshot["logCount"]!.GetValue<int>(), "the log");
        Check(ChoreoBridge.Command(play.Id, "suspend") && play.IsSuspended && ChoreoBridge.Command(play.Id, "stopnow") && !play.IsPlaying, "commands");
        Check(ChoreoBridge.Snapshot(play.Id, 0) is not null, "still readable after it ended");
        ChoreoBridge.SetRecording(false);
        ChoreoSystem.Clear();
        Took();
    }

    private static xg.editor.ChoreoScope ScopeOf(ChoreoGraphData data, Dictionary<string, ChoreoStepData>? assets = null) =>
        new(data, xg.editor.ChoreoCatalog.Parse(ChoreoBridge.Catalog()), guid => assets?.GetValueOrDefault(guid), guid => "Asset " + guid);

    private static void TestChoreoEdit()
    {
        ChoreoGraphData data = ChoreoGraphData.Create();
        string page = data.Start!.Page;
        ChoreoNode Add(ChoreoNodeKind kind, float x = 0.0f, float y = 0.0f) => xg.editor.ChoreoEdit.Create(data, page, kind, x, y);
        ChoreoNode pick = Add(ChoreoNodeKind.Pick, 3.0f, 97.0f), a = Add(ChoreoNodeKind.Step), b = Add(ChoreoNodeKind.Step), c = Add(ChoreoNodeKind.Step);
        Check(pick.X == 0.0f && pick.Y == 100.0f && pick.Branches.Count == 2, "a new node snaps and has two branches");
        Check(xg.editor.ChoreoEdit.Link(data, data.Start.Id, "next", pick.Id) is not null && xg.editor.ChoreoEdit.Link(data, data.Start.Id, "next", pick.Id) is null, "a wire only once");
        Check(xg.editor.ChoreoEdit.CanLink(data, a.Id, "next", data.Start.Id) is not null, "Start has no input");
        ChoreoWire first = xg.editor.ChoreoEdit.Link(data, pick.Id, "branch:0", a.Id)!, second = xg.editor.ChoreoEdit.Link(data, pick.Id, "branch:1", b.Id)!;
        xg.editor.ChoreoEdit.MoveBranch(data, pick, 0, 1);
        Check(first.Pin == "branch:1" && second.Pin == "branch:0", "moving a branch takes its wires along");
        xg.editor.ChoreoEdit.RemoveBranch(data, pick, 0);
        Check(data.Wires.Count == 2 && first.Pin == "branch:0" && pick.Branches.Count == 1, "removing a branch moves the later ones up");

        xg.editor.ChoreoEdit.SetSignal(data, a, "Hit", true);
        ChoreoWire hit = xg.editor.ChoreoEdit.Link(data, a.Id, "signal:Hit", c.Id)!;
        xg.editor.ChoreoEdit.ReplaceSignal(data, a, "Hit", "Miss");
        Check(hit.Pin == "signal:Miss" && a.Signals[0].Name == "Miss", "a replaced signal keeps its wires");

        Check(xg.editor.ChoreoEdit.MoveToSubpageProblem(data, new[] { data.Start.Id, a.Id }, n => n.Kind.ToString()) is not null, "Start stays");
        Check(xg.editor.ChoreoEdit.MoveToSubpageProblem(data, new[] { pick.Id }, n => "x") is not null, "no wire may leave");
        ChoreoNode? terminus = xg.editor.ChoreoEdit.MoveToSubpage(data, new[] { a.Id, c.Id }, "Attack");
        Check(terminus is not null && first.To == terminus.Id && a.Page == terminus.Subpage && data.EntryOf(terminus.Subpage) is { } entry && data.Wires.Exists(w => w.From == entry.Id && w.To == a.Id), "Move to Subpage");
        Check(xg.editor.ChoreoEdit.Trail(data, terminus!.Subpage).Count == 2 && xg.editor.ChoreoEdit.PageNameProblem(data, "attack") is not null, "the trail and taken names");
        Check(xg.editor.ChoreoEdit.RemovePageProblem(data, page) is not null, "the page with Start stays");

        string clip = xg.editor.ChoreoEdit.Copy(data, new[] { a.Id, c.Id, data.EntryOf(terminus.Subpage)!.Id })!;
        List<string> pasted = xg.editor.ChoreoEdit.Paste(data, page, clip, null);
        Check(pasted.Count == 2 && data.Wires.Exists(w => w.From == pasted[0] && w.To == pasted[1] && w.Pin == "signal:Miss"), "paste keeps the wires between, Entry stays out");
        Check(xg.editor.ChoreoEdit.Paste(data, page, "{ nonsense", null).Count == 0 && xg.editor.ChoreoEdit.Copy(data, new[] { data.Start.Id }) is null, "other text pastes nothing");
        Check(xg.editor.ChoreoEdit.Paste(data, page, xg.editor.ChoreoEdit.Copy(data, new[] { terminus.Id })!, null).Count == 0, "a subpage has one Terminus");
        xg.editor.ChoreoEdit.RemovePage(data, terminus.Subpage);
        Check(data.FindNode(terminus.Id) is null && data.FindNode(a.Id) is null && !data.Wires.Exists(w => w.To == terminus.Id), "removing a subpage removes its Terminus");

        ChoreoEntry speed = new() { Name = "Speed", Type = ChoreoValues.Number, Value = 2.0f };
        data.Blackboard.Add(speed);
        ChoreoSlot target = new() { Name = "Target" };
        data.Slots.Add(target);
        b.Links["amount"] = speed.Id;
        b.Slot = target.Id;
        b.PutResultIn = target.Id;
        ChoreoNode set = Add(ChoreoNodeKind.SetValue);
        set.Entry = speed.Id;
        set.Value = 3.0f;
        xg.editor.ChoreoEdit.SetEntryType(data, speed, ChoreoValues.WholeNumber);
        Check(speed.Type == ChoreoValues.WholeNumber && ChoreoValues.Read(set.Value, typeof(int), 0) is 3, "a new entry type converts Set Value too");
        xg.editor.ChoreoEdit.RemoveEntry(data, speed.Id);
        xg.editor.ChoreoEdit.RemoveSlot(data, target.Id);
        Check(b.Links.Count == 0 && b.Slot == ChoreoSlot.SelfId && b.PutResultIn.Length == 0 && set.Entry.Length == 0, "removed slots and entries leave nothing behind");
        Check(xg.editor.ChoreoEdit.UniqueName("Slot", new[] { "slot", "Slot 2" }) == "Slot 3", "unique names");
        ChoreoGraphData again = ChoreoGraphData.FromJSON(data.ToJSON());
        Check(JsonNode.DeepEquals(again.ToJSON(), data.ToJSON()), "an edited graph survives saving");
    }

    private static void TestChoreoIssues()
    {
        xg.editor.ChoreoCatalog catalog = xg.editor.ChoreoCatalog.Parse(ChoreoBridge.Catalog());
        xg.editor.ChoreoStepDesc hurts = catalog.Steps.Find(s => s.Title == "Hurts")!, sum = catalog.Steps.Find(s => s.Title == "Add Numbers")!, renamed = catalog.Steps.Find(s => s.Title == "Renamed")!;
        Check(renamed.Former.Length > 0 && catalog.Step(renamed.Former[0]) == renamed, "a former key finds the Step");
        ChoreoGraphData data = ChoreoGraphData.Create();
        string page = data.Start!.Page;
        ChoreoNode node = xg.editor.ChoreoEdit.Create(data, page, ChoreoNodeKind.Step, 0, 0);
        node.Step = sum.Key;
        xg.editor.ChoreoScope scope = ScopeOf(data);
        Check(scope.IssuesOf(node).Count == 0, "a plain Step is fine: " + string.Join("; ", scope.IssuesOf(node)));
        node.Step = "Gone.Step, Game";
        Check(scope.IssuesOf(node).Count == 1 && scope.TitleOf(node) == "Step", "a missing Step");
        node.Step = hurts.Key;
        Check(hurts.UsesSlot && hurts.SlotType.Length > 0 && scope.IssuesOf(node).Count == 1, "a slot of the wrong type");
        ChoreoSlot typed = new() { Name = "Target", Type = hurts.SlotType };
        data.Slots.Add(typed);
        node.Slot = typed.Id;
        Check(scope.IssuesOf(node).Count == 0 && scope.SlotFor(hurts.SlotType) == typed.Id, "a slot of the right type");
        Check(scope.LostByType(typed, string.Empty).SequenceEqual(new[] { node }) && typed.Type == hurts.SlotType, "what a slot's new type would break");
        Check(scope.SlotUsers(typed.Id).Count == 1, "who uses a slot");

        xg.editor.ChoreoParamDesc amount = hurts.Param("amount")!;
        ChoreoEntry text = new() { Name = "Word", Type = ChoreoValues.Text, Value = "x" };
        data.Blackboard.Add(text);
        xg.editor.ChoreoEdit.SetLink(node, amount, text.Id);
        Check(scope.IssuesOf(node).Count == 1 && scope.EntryUsers(text.Id).Count == 1, "an entry of the wrong type");
        Check(xg.editor.ChoreoScope.IsOwn(node, amount), "a link is an own value");
        xg.editor.ChoreoEdit.Clear(node, amount);
        node.Values["gone"] = 1;
        Check(scope.Orphans(node).SequenceEqual(new[] { "gone" }) && scope.IssuesOf(node).Count == 1, "a value without its field");

        Dictionary<string, ChoreoStepData> assets = new() { ["g"] = new ChoreoStepData { Step = sum.Key, Values = new JsonObject { ["first"] = ChoreoValues.WriteField(7, typeof(int)) } } };
        scope = ScopeOf(data, assets);
        ChoreoNode shared = xg.editor.ChoreoEdit.Create(data, page, ChoreoNodeKind.Step, 0, 0);
        shared.Asset = "g";
        xg.editor.ChoreoParamDesc first = sum.Param("first")!, second = sum.Param("second")!;
        xg.editor.ChoreoEdit.SetValue(shared, second, ChoreoValues.WriteField(9, typeof(int)));
        Check(scope.Overrides(shared) == 1 && ChoreoValues.ReadField(scope.ValueOf(shared, first), typeof(int), 0) is 7 && ChoreoValues.ReadField(scope.BaseValue(shared, second), typeof(int), 0) is 4, "values in layers");
        xg.editor.ChoreoEdit.Unlink(scope, shared);
        Check(shared.Step == sum.Key && shared.Asset.Length == 0 && shared.Values.Count == 2 && shared.Title == "Asset g", "unlinked, it keeps its values");
        shared.Asset = "none";
        Check(scope.IssuesOf(shared).Count == 1, "a missing Step asset");

        xg.editor.ChoreoSignalsDesc signals = catalog.Signals.Find(s => s.Name.EndsWith("ChoreoTestSignal", StringComparison.Ordinal) || s.Key.Contains("ChoreoTestSignal"))!;
        data.Signals = signals.Key;
        ChoreoNode receiver = xg.editor.ChoreoEdit.Create(data, page, ChoreoNodeKind.GraphSignal, 0, 0);
        Check(scope.IssuesOf(receiver).Count == 1, "a Graph Signal without a signal");
        receiver.Signal = "Hit";
        Check(scope.IssuesOf(receiver).Count == 0 && scope.LostSignals(data.Signals).Count == 0 && scope.LostSignals(string.Empty).Count == 1, "what another signal enum would lose");
        ChoreoNode set = xg.editor.ChoreoEdit.Create(data, page, ChoreoNodeKind.SetValue, 0, 0);
        set.Entry = text.Id;
        data.Wires.Add(new ChoreoWire { From = set.Id, To = set.Id });
        Check(scope.IssuesOf(set).Count == 1, "a loop without time");
    }

    private static void TestChoreoArrange()
    {
        foreach (xg.editor.ChoreoArrangeStyle style in Enum.GetValues<xg.editor.ChoreoArrangeStyle>())
            for (int seed = 0; seed < 20; seed++)
            {
                Random random = new(seed);
                ChoreoGraphData data = ChoreoGraphData.Create();
                string page = data.Start!.Page;
                for (int i = 0; i < 25; i++)
                {
                    ChoreoNode node = xg.editor.ChoreoEdit.Create(data, page, i % 5 == 0 ? ChoreoNodeKind.Parallel : ChoreoNodeKind.Step, random.Next(1000), random.Next(1000));
                    ChoreoNode from = data.Nodes[random.Next(data.Nodes.Count - 1)];
                    xg.editor.ChoreoEdit.Link(data, from.Id, from.Branches.Count > 0 && random.Next(2) == 0 ? "branch:" + random.Next(2) : "next", node.Id);
                }
                Vector2 SizeOf(ChoreoNode node) => new(200.0f, node.Branches.Count > 0 ? 100.0f : 50.0f);
                xg.editor.ChoreoArrange.Run(data, page, Array.Empty<string>(), style, SizeOf);
                int overlaps = 0;
                for (int i = 0; i < data.Nodes.Count; i++)
                    for (int j = i + 1; j < data.Nodes.Count; j++)
                    {
                        ChoreoNode a = data.Nodes[i], b = data.Nodes[j];
                        if (a.X < b.X + 200.0f && b.X < a.X + 200.0f && a.Y < b.Y + SizeOf(b).y && b.Y < a.Y + SizeOf(a).y)
                            overlaps++;
                    }
                Check(overlaps == 0, $"{style} {seed}: {overlaps} overlap(s)");
                Check(data.Nodes.TrueForAll(n => n.X % 10.0f == 0.0f && n.Y % 10.0f == 0.0f), $"{style} {seed}: on the grid");
            }
    }
}
