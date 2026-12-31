// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Checks of the Dispatch Graph's C# side, played in a game project: put this file in the Assets folder of an empty project
// and press Play. Every line starts with [CHECK]; the last one has the totals.

using System.Collections;
using xg;
using xg.math;
using xg.ui;

namespace DispatchCheck
{
    public sealed class Note
    {
        public int Value { get; set; }
    }

    public static class Log
    {
        public static readonly List<string> Lines = new();
        public static void Add(string line) => Lines.Add(line);
        public static string Take()
        {
            string text = string.Join(" ", Lines);
            Lines.Clear();
            return text;
        }
    }

    public sealed class First : Component, IComponentUpdate<First>
    {
        public static void OnUpdate(First self, float dt) => Log.Add("First");

        [Tick, DispatchGroup("Late")]
        private void Extra(float dt) => Log.Add("First.Extra");

        [Tick]
        public static void Second(First self, float dt) => Log.Add("First.Second");

        [Tick]
        private void Wrong(int dt) => Log.Add("First.Wrong");
    }

    [DispatchGroup("Early")]
    public sealed class Classed : Component, IComponentUpdate<Classed>, IComponentFixedUpdate<Classed>
    {
        public static void OnUpdate(Classed self, float dt) => Log.Add("Classed");

        [DispatchGroup("Late")]
        public static void OnFixedUpdate(Classed self, float dt) => Log.Add("Classed.Fixed");
    }

    public sealed class Plain : Component, IComponentUpdate<Plain>, IComponentFixedUpdate<Plain>
    {
        static void IComponentUpdate<Plain>.OnUpdate(Plain self, float dt) => Log.Add("Plain");
        public static void OnFixedUpdate(Plain self, float dt) => Log.Add("Plain.Fixed");
    }

    [DispatchGroup("Camera")]
    public sealed class Follower : Component, IComponentUpdate<Follower>
    {
        public static void OnUpdate(Follower self, float dt) => Log.Add("Follower");
    }

    // Extra functions without OnUpdate, on a base class.
    public abstract class Base : Component
    {
        [Tick]
        private void FromBase(float dt) => Log.Add("Base");
    }

    public sealed class Derived : Base
    {
        [Tick]
        private void FromDerived(float dt) => Log.Add("Derived");
    }

    public static class Free
    {
        public static bool On;

        [GameUpdate, DispatchGroup("Early")]
        private static void Tick(float dt)
        {
            if (On)
                Log.Add("Free");
        }
    }

    public sealed class Caller : Component, IComponentUpdate<Caller>
    {
        public string Name = "";
        public bool Calls;

        public static void OnUpdate(Caller self, float dt)
        {
            if (!self.Calls)
                return;
            self.Calls = false;
            Dispatch.Call(Two, self, 2);
            Dispatch.Call(self.Three, new Vector3(3.0f, 0.0f, 0.0f));
            Dispatch.Call(None);
            Dispatch.Call(Gone, self);
            Dispatch.Call(Again, 1);
            Log.Add("called");
        }

        [DispatchGroup("Late")] private static void Two(Caller self, int value) => Log.Add($"Two{self.Name}{value}");
        [DispatchGroup("Late")] private void Three(Vector3 value) => Log.Add($"Three{Name}{value.x:0}");
        private static void None() => Log.Add("None");
        [DispatchGroup("Nowhere")] private static void Gone(Caller self) => Log.Add("Gone");

        [DispatchGroup("Late")]
        private static void Again(int times)
        {
            Log.Add($"Again{times}");
            if (times < 3)
                Dispatch.Call(Again, times + 1);
        }
    }

    public struct Heat : IComponentData
    {
        public float Value;
        public int Frames;
    }

    public struct Cold : IComponentData
    {
        public float Value;
    }

    // A component of a parallel group.
    public sealed class Thinker : ComponentDataSet<Heat>, IComponentUpdate<Thinker>
    {
        public static int Running;
        public static int MostRunning;
        public static bool Probe;
        public static readonly Dictionary<string, string> Problems = new();
        public static Actor? Other;
        public static int OffMain;

        public int Number;
        public ulong State = 1;
        public int Moves;

        [DispatchGroup("AI")]
        public static void OnUpdate(Thinker self, float dt)
        {
            int now = Interlocked.Increment(ref Running);
            if (now > MostRunning)
                MostRunning = now;
            if (!ScriptThread.IsMain)
                Interlocked.Increment(ref OffMain);
            self.State = self.State * 6364136223846793005ul + (ulong)self.Number;
            self.Data1.Value += self.State % 7;
            self.Data1.Frames++;
            Thread.SpinWait(200);
            if (self.State % 3 == 0)
                Dispatch.Call(Move, self, (int)(self.State % 100));
            if (Probe && self.Number == 5)
                self.TryAll();
            Interlocked.Decrement(ref Running);
        }

        // The same fields in a group without a link to AI.
        [Tick, DispatchGroup("Mood")]
        private void Feel(float dt)
        {
            if (Running != 0)
                Problems["overlap"] = "OnUpdate and Feel ran at the same time";
            State ^= State >> 7;
        }

        [DispatchGroup("Late")]
        private static void Move(Thinker self, int by)
        {
            self.Moves += by;
            Check.MoveOrder = Check.MoveOrder * 31 + self.Number;
            if (!ScriptThread.IsMain || ScriptThread.InWorkerStep)
                Problems["move"] = "a call ran on a worker";
        }

        private void TryAll()
        {
            Try("Transform.Position", () => _ = Actor!.Transform!.Position);
            Try("Transform set", () => Actor!.Transform!.LocalPosition = default);
            Try("Physics.Raycast", () => Physics.Raycast(new Ray(default, new Vector3(0.0f, -1.0f, 0.0f)), out _));
            Try("Navigation.Sample", () => Navigation.Sample(default, out _));
            Try("AddComponent", () => Actor!.AddComponent<First>());
            Try("RemoveComponent", () => Actor!.RemoveComponent<First>());
            Try("Actor.Create", () => Actor.Create("no"));
            Try("Destroy", () => Actor!.Destroy());
            Try("SetActive", () => Actor!.SetActive(false));
            Try("Name", () => _ = Actor!.Name);
            Try("DebugDraw", () => DebugDraw.Line(default, new Vector3(1.0f, 0.0f, 0.0f), Color.White()));
            Try("Gizmos", () => Gizmos.DrawLine(default, new Vector3(1.0f, 0.0f, 0.0f)));
            Try("Time.Scale", () => Time.Scale = 1.0f);
            Try("Input", () => _ = Input.KeyDown(InputKey.A));
            Try("other data", () => _ = ComponentData.Has<Cold>(Actor!.ID));
            Try("other data, all", () => ComponentData.All<Cold>(out _));
            Try("SceneLoader.Load", () => SceneLoader.Load(default));
            Try("Prefab.Load", () => Prefab.Load(default(ResourceGUID)));
            Try("UI", () => _ = UI.IsPointerOver);
            Allow("own data", () => Data1.Value += 0.0f);
            Allow("Debug.Log", () => Debug.Log("[CHECK] a log line from a worker"));
            Allow("Time.DeltaTime", () => _ = Time.DeltaTime);
            Allow("message", () => ScriptRuntime.SendMessage("DispatchCheck", new Note { Value = 1 }));
            Allow("GetComponent", () => _ = Actor!.GetComponent<Thinker>());
            Allow("math", () => _ = Quaternion.Identity * new Vector3(1.0f, 0.0f, 0.0f));
        }

        private static void Try(string what, Action action)
        {
            try
            {
                action();
                Problems[what] = "didn't throw";
            }
            catch (InvalidOperationException e) when (e.Message.Contains("Thinker.OnUpdate") && e.Message.Contains("AI"))
            {
            }
            catch (Exception e)
            {
                Problems[what] = $"threw {e.GetType().Name}: {e.Message}";
            }
        }

        private static void Allow(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Problems[what] = $"threw {e.Message}";
            }
        }
    }

    // Two data updates that don't share data, and one that reads what it doesn't declare.
    [DispatchGroup("AI")]
    public sealed class Warm : ComponentDataSet<Cold>, IComponentDataUpdate<Warm, Cold, Heat>
    {
        public static string Problem = "";

        public static void OnDataUpdate(ref Cold cold, in Heat heat, in DataUpdateContext context) => cold.Value += heat.Value * 0.5f;
    }

    public struct Sway : IComponentData
    {
        public float Angle;
    }

    [DispatchGroup("AI")]
    public sealed class Swayer : ComponentDataSet<Sway>, IComponentDataUpdate<Swayer, Sway>
    {
        public static string Error = "";

        public static void OnDataUpdate(ref Sway sway, in DataUpdateContext context)
        {
            sway.Angle += 1.0f;
            if (Error.Length > 0)
                return;
            try
            {
                ComponentData.TryGet(context.Actor, out Cold _);
                Error = "didn't throw";
            }
            catch (InvalidOperationException e)
            {
                Error = e.Message;
            }
        }
    }

    public sealed class Thrower : Component, IComponentUpdate<Thrower>
    {
        [DispatchGroup("AI")]
        public static void OnUpdate(Thrower self, float dt) => throw new InvalidOperationException("on purpose");
    }

    public static class Check
    {
        public static int MoveOrder;
        private static int _count;
        private static int _failed;
        private static IEnumerator? _run;
        private static bool _done;

        [GameUpdate]
        public static void Update(float dt)
        {
            if (_done || ScriptRuntime.ActorUpdatesPaused)
                return;
            try
            {
                _run ??= Run();
                _done = !_run.MoveNext();
            }
            catch (Exception e)
            {
                Debug.LogError($"[CHECK] stopped: {e}");
                _failed++;
                _done = true;
            }
            if (_done)
            {
                DispatchGraph.SetGroups(Array.Empty<DispatchGroupSetting>(), out _);
                Debug.Log($"[CHECK] done: {_count} checks, {_failed} failures, {Jobs.WorkerCount} workers");
#if !XGE_EDITOR
                ScriptRuntime.RequestQuit(_failed);
#endif
            }
        }

        private static void Same(string what, string got, string expected) => True(what, got == expected, $"got \"{got}\", expected \"{expected}\"");

        private static void True(string what, bool right, string detail = "")
        {
            _count++;
            if (right)
                return;
            _failed++;
            Debug.LogError($"[CHECK] FAIL {what}: {detail}");
        }

        private static DispatchGroupSetting Group(string name, string after, DispatchGroupFlags flags = DispatchGroupFlags.None, DispatchFlow flow = DispatchFlow.BeforePhysics) =>
            new(name, flow, after.Split(' ', StringSplitOptions.RemoveEmptyEntries), flags);

        private static void Groups(params DispatchGroupSetting[] groups) =>
            True("the groups are valid", DispatchGraph.SetGroups(groups, out string error), error);

        // Without the fixed updates, which run 0 to n times a frame.
        private static string Frame() => string.Join(" ", Log.Take().Split(' ').Where(l => !l.EndsWith(".Fixed")));

        [DispatchGroup("Nowhere")]
        private static void Echo(int times)
        {
            Log.Add($"Echo{times}");
            if (times < 3)
                Dispatch.Call(Echo, times + 1);
        }

        [DispatchGroup("Late")] private static void Later(int number) => Log.Add($"Later{number}");

        private static IEnumerator Run()
        {
            const DispatchGroupFlags parallel = DispatchGroupFlags.Parallel;
            Actor actor = Actor.Create("Order");
            actor.AddComponent<First>();
            actor.AddComponent<Classed>();
            actor.AddComponent<Plain>();
            actor.AddComponent<Follower>();
            actor.AddComponent<Derived>();
            Groups();
            Log.Take();
            yield return null;
            Same("without groups functions run in the order they were added", Frame(), "First First.Extra First.Second Classed Plain Follower Base Derived");

            DispatchGroupSetting[] order = [Group("Default", "Early"), Group("Early", ""), Group("Late", "Default"), Group("Camera", "", flow: DispatchFlow.AfterPhysics)];
            Groups(order);
            Free.On = true;
            Log.Take();
            for (int i = 0; i < 30 && !Log.Lines.Contains("Plain.Fixed"); i++)
            {
                Log.Take();
                yield return null;
            }
            string all = Log.Take();
            True("fixed updates follow their groups, and After Physics comes last",
                all.StartsWith("Free Classed First First.Second Plain Base Derived First.Extra Plain.Fixed Classed.Fixed") && all.EndsWith("Classed.Fixed Follower"), all);
            Free.On = false;

            Groups(Group("Default", ""), Group("Early", "Default", DispatchGroupFlags.Off), Group("Late", "Early"));
            Log.Take();
            yield return null;
            Same("a group that is off doesn't run, a missing one runs in Default", Frame(), "First First.Second Plain Follower Base Derived First.Extra");
            actor.Destroy();
            Log.Take();
            yield return null;
            Same("a destroyed actor's functions stop", Frame(), "");

            Groups(order);
            Actor one = Actor.Create("One"), two = Actor.Create("Two");
            Caller a = one.AddComponent<Caller>(), b = two.AddComponent<Caller>();
            (a.Name, b.Name) = ("A", "B");
            a.Calls = b.Calls = true;
            Log.Take();
            yield return null;
            Same("calls to a later group run in this frame, in order", Frame(), "Gone called Gone called TwoA2 ThreeA3 Again1 TwoB2 ThreeB3 Again1");
            yield return null;
            Same("calls to a group that already ran run in the next frame", Frame(), "None None Again2 Again2");
            yield return null;
            Same("a call from its own group waits a frame", Frame(), "Again3 Again3");
            Dispatch.Call(Say, a);
            Dispatch.Call(Say, b);
            one.Destroy();
            yield return null;
            Same("a call for a destroyed component is dropped", Frame(), "SayB");
            b.Calls = true;
            Groups(Group("Default", ""), Group("Late", "Default", DispatchGroupFlags.Off));
            Log.Take();
            yield return null;
            yield return null;
            Same("calls to a group that is off are dropped", Frame(), "Gone called None");

            Groups(order);
            Dispatch.Call(Echo, 1);
            Same("a call to a missing group runs at once", Frame(), "Echo1");
            yield return null;
            Same("a function that calls itself that way waits a frame", Frame(), "Echo2");
            yield return null;
            Same("and again", Frame(), "Echo3");
            yield return null;
            Same("until it stops", Frame(), "");
            Dispatch.Call(Later, 1);
            Dispatch.Call(Later, 2);
            Same("a call to a group that exists waits", Frame(), "");
            Groups(Group("Default", ""));
            yield return null;
            Same("calls whose group is gone run directly", Frame(), "Later1 Later2");
            yield return null;
            Same("once", Frame(), "");
            two.Destroy();

            DispatchGroupSetting[] split = [Group("Default", ""), Group("AI", "Default", parallel), Group("Mood", "Default", parallel), Group("Late", "AI Mood")];
            List<Thinker> thinkers = new();
            for (int i = 0; i < 1000; i++)
            {
                Actor crowd = Actor.Create("Crowd");
                crowd.AddTransform();
                Thinker thinker = crowd.AddComponent<Thinker>();
                crowd.AddComponent<Warm>();
                crowd.AddComponent<Swayer>();
                thinker.Number = i;
                thinkers.Add(thinker);
            }
            string Result()
            {
                ulong hash = 17;
                foreach (Thinker thinker in thinkers)
                    hash = hash * 31 + thinker.State + (ulong)thinker.Moves * 7 + (ulong)BitConverter.SingleToInt32Bits(thinker.Data1.Value)
                        + (ulong)BitConverter.SingleToInt32Bits(ComponentData.Get<Cold>(thinker.Actor!.ID).Value);
                return $"{hash:x16} {MoveOrder:x8}";
            }
            void Restart()
            {
                MoveOrder = 0;
                foreach (Thinker thinker in thinkers)
                {
                    (thinker.State, thinker.Moves, thinker.Data1) = (1, 0, default);
                    ComponentData.Get<Cold>(thinker.Actor!.ID) = default;
                }
            }
            string[] results = new string[3];
            for (int pass = 0; pass < 3; pass++)
            {
                Groups(split.Select(g => pass == 0 ? g with { Flags = DispatchGroupFlags.None } : g).ToArray());
                Restart();
                Thinker.OffMain = 0;
                for (int i = 0; i < 100; i++)
                    yield return null;
                results[pass] = Result();
                True($"pass {pass} updated every instance once a frame", thinkers.All(t => t.Data1.Frames == 100), $"{thinkers[0].Data1.Frames}");
                True($"pass {pass} ran {(pass == 0 ? "on the main thread" : "on workers")}", pass == 0 ? Thinker.OffMain == 0 : Thinker.OffMain > 0 || Jobs.WorkerCount <= 1, $"{Thinker.OffMain}");
            }
            Debug.Log($"[CHECK] result {results[1]}, at most {Thinker.MostRunning} at once");
            Same("workers give the main thread's result", results[1], results[0]);
            Same("again", results[2], results[1]);
            foreach (DispatchGroupFlags flags in new[] { DispatchGroupFlags.None, parallel })
            {
                Groups(split.Where(g => g.Name != "Late").Select(g => g with { Flags = g.Flags & flags }).ToArray());
                Restart();
                for (int i = 0; i < 100; i++)
                    yield return null;
                Same($"calls to a missing group ({flags}) run on the main thread in the same frame, in the order of the instances", Result(), results[0]);
            }
            True("a data update can't read data it doesn't declare", Swayer.Error.Contains("Swayer.OnDataUpdate") && Swayer.Error.Contains("Cold"), Swayer.Error);

            Thinker.Probe = true;
            yield return null;
            Thinker.Probe = false;
            foreach ((string what, string problem) in Thinker.Problems)
                True(what, false, problem);
            True("engine calls throw in a parallel function, and the safe ones don't", Thinker.Problems.Count == 0);
            Thinker.Problems.Clear();

            Actor thrower = Actor.Create("Thrower");
            thrower.AddComponent<Thrower>();
            yield return null;
            yield return null;
            True("an exception on a worker doesn't stop the frame", thinkers[0].Data1.Frames > 100);
            thrower.Destroy();

            Actor late = thinkers[500].Actor!;
            for (int i = 0; i < 20; i++)
            {
                Actor added = Actor.Create("Added");
                Thinker extra = added.AddComponent<Thinker>();
                yield return null;
                True("an instance added between frames is updated", extra.Data1.Frames >= 1);
                added.Destroy();
            }
            late.Destroy();
            int before = thinkers[999].Data1.Frames;
            yield return null;
            True("removing one keeps the others", thinkers[999].Data1.Frames == before + 1 && thinkers[501].Data1.Frames == thinkers[999].Data1.Frames);
            True("no function of one type overlapped another", Thinker.Problems.Count == 0, string.Join(", ", Thinker.Problems.Values));

            List<DispatchStepInfo> steps = new();
            DispatchGraph.ReadSteps(steps);
            DispatchStepInfo think = steps.Find(s => s.Name == "Thinker.OnUpdate");
            True("the graph lists the functions", think.OnWorkers && think.Group == "AI" && think.Count == 999, think.ToString());
            foreach (Thinker thinker in thinkers)
                if (thinker.Actor is { IsValid: true } crowd)
                    crowd.Destroy();
        }

        private static void Say(Caller caller) => Log.Add($"Say{caller.Name}");
    }
}
