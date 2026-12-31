// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// What the script build warns about (tools/xgScriptAnalyzer). Copy it into a project with a Dispatch Graph that has the
// groups AI (Parallel) and Gameplay, and build the scripts: a warning is due on every line that ends with its ID, on no other.

using xg;

namespace DispatchWarnings
{
    public struct Spot
    {
        public float X;
    }

    public class Health : Component
    {
        public int Points;
        public Spot Place;
        public int Armor { get; set; }
    }

    [DispatchGroup("AI")]
    public class Brain : Component, IComponentUpdate<Brain>
    {
        public static int Thoughts;
        public static int Total { get; set; }
        private static readonly int[] _shared = new int[4];
        private static readonly object _gate = new();
        [ThreadStatic] private static int _scratch;
        public Health? Target;
        public float Mood;
        public Spot Place;
        private int _count;

        public static void OnUpdate(Brain self, float dt)
        {
            self.Mood += dt;
            self.Place.X = dt;
            self._count++;
            _scratch++;
            Interlocked.Increment(ref Thoughts);
            lock (_gate)
                Thoughts++;
            Brain me = self;
            me.Mood = 0.0f;
            Thoughts++; // XGD001
            Total = 5; // XGD001
            _shared[1] = 2; // XGD001
            self.Target!.Points -= 1; // XGD002
            self.Target.Place.X = 2.0f; // XGD002
            self.Target.Armor = 3; // XGD002
            int read = self.Target.Points + Thoughts;
            self._count = read;
            Fill(out self._count);
            Fill(out Thoughts); // XGD001
            Helper(self);
            Dispatch.Call(Hit, self.Target, 5);
        }

        private static void Fill(out int value) => value = 1;

        private static void Helper(Brain self)
        {
            self.Mood = 1.0f;
            Thoughts = 0; // XGD001
        }

        [DispatchGroup("Gameplay")]
        private static void Hit(Health health, int points) => health.Points -= points;

        [Tick]
        private void Feel(float dt)
        {
            Mood = dt;
            (Mood, Thoughts) = (dt, 1); // XGD001
            if (Target is { } other)
                other.Points = 1; // XGD002
            Health made = new() { Points = 3 };
            made.Points = 4;
        }

        [Tick, DispatchGroup("Gameplay")]
        private void Act(float dt)
        {
            Thoughts++;
            Target!.Points++;
        }

        private void NotAnUpdate() => Thoughts++;
    }

    public class Calm : Component, IComponentUpdate<Calm>
    {
        private static int _runs;
        public static void OnUpdate(Calm self, float dt) => _runs++;
    }
}
