// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;

internal static partial class Program
{
    private sealed class RaceHealth : Component
    {
        public float Value = 100.0f;
    }

    private sealed class RaceState
    {
        public int Steps;
        public Dictionary<string, int> Seen = new();
    }

    private enum RaceMood { Calm, Angry }

    private sealed class RaceAgent : Component
    {
        public int Index;
        public float Own;
        public float Copied;
        public float Pushed;
        public float Noise;
        public RaceMood Mood;
        public float[] Weights = new float[4];
        public List<int> History = new();
        public RaceState State = new();
        public RaceAgent? Neighbour;
        public RaceHealth? Health;
        public Random Own2 = new(3);
        public int Calls;

        public static int Total;
        public static readonly List<int> Shared = new();
        public static readonly Random Dice = new(5);
        [ThreadStatic] public static int Scratch;
    }

    private static List<string> CheckRaces(RaceAgent[] agents, Action<RaceAgent> update, IEnumerable<object>? more = null)
    {
        WorkerStep worker = new("RaceAgent.OnUpdate", "AI", false, Array.Empty<uint>());
        HashSet<object> instances = new(agents, ReferenceEqualityComparer.Instance);
        return RaceCheck.Examine(worker, Enumerable.Range(0, agents.Length).ToArray(), i => agents[i], i => update(agents[i]), instances, agents.Concat(more ?? Array.Empty<object>()), Array.Empty<uint>());
    }

    private static void TestRaceCheck()
    {
        RaceAgent[] agents = Enumerable.Range(0, 40).Select(i => new RaceAgent { Index = i, Own = i, Health = new RaceHealth() }).ToArray();
        for (int i = 0; i < agents.Length; i++)
            agents[i].Neighbour = agents[(i + 1) % agents.Length];
        object[] health = agents.Select(a => (object)a.Health!).ToArray();

        List<string> found = CheckRaces(agents, a =>
        {
            a.Own += 0.1f;
            a.Mood = RaceMood.Angry;
            a.Weights[1] += a.Own;
            a.Weights = new float[4];
            a.History.Add(a.Index);
            a.State.Steps++;
            a.State.Seen["x" + a.State.Steps] = a.Index;
            a.State = new RaceState();
            a.Own2.Next();
            RaceAgent.Scratch++;
            Dispatch.Call(static (RaceAgent b) => b.Calls++, a);
        });
        Check(found.Count == 0, $"a function that only changes its own component is fine ({string.Join(" | ", found)})");
        Check(agents.All(a => a.Own == a.Index && a.Mood == RaceMood.Calm && a.History.Count == 0 && a.State.Steps == 0 && a.State.Seen.Count == 0 && a.Weights[1] == 0.0f && a.Calls == 0), "everything is as before");
        Check(agents[0].Own2.Next() == new Random(3).Next(), "also a random generator");

        found = CheckRaces(agents, a =>
        {
            a.Copied = a.Neighbour!.Own;
            a.Own += 1.0f;
        });
        Check(found.Count == 1 && found[0].Contains("RaceAgent.Copied") && found[0].Contains("another order"), "a value read from another instance");
        found = CheckRaces(agents, a => a.Neighbour!.Pushed += 1.0f);
        Check(found.Count == 1 && found[0].Contains("RaceAgent.Pushed of another instance"), "a sum in another instance, whatever the order");
        found = CheckRaces(agents, a => a.Neighbour!.History.Add(1));
        Check(found.Count == 1 && found[0].Contains("RaceAgent.History of another instance") && agents.All(a => a.History.Count == 0), "a list of another instance");
        found = CheckRaces(agents, a => a.Health!.Value -= 1.0f, health);
        Check(found.Count == 1 && found[0].Contains("RaceHealth.Value") && agents.All(a => a.Health!.Value == 100.0f), "a field of another component");
        found = CheckRaces(agents, _ => RaceAgent.Total++);
        Check(found.Count == 1 && found[0].Contains("RaceAgent.Total") && RaceAgent.Total == 0, "a static field");
        found = CheckRaces(agents, a => RaceAgent.Shared.Add(a.Index));
        Check(found.Count == 1 && found[0].Contains("RaceAgent.Shared") && RaceAgent.Shared.Count == 0, "a static list");
        found = CheckRaces(agents, a => a.Noise = RaceAgent.Dice.NextSingle());
        Check(found.Any(f => f.Contains("RaceAgent.Dice")) && RaceAgent.Dice.Next() == new Random(5).Next(), "a shared random generator");
        found = CheckRaces(agents, a => a.Noise = Random.Shared.NextSingle());
        Check(found.Count == 0, "values that are never the same aren't about the order");
        found = CheckRaces(agents, a =>
        {
            a.Neighbour!.Pushed = 5.0f;
            throw new InvalidOperationException();
        });
        Check(found.Count == 0 && agents.All(a => a.Pushed == 0.0f), "a function that throws is left to the real run");
        Check(!RaceCheck.InTrial, "no trial is left open");
    }
}
