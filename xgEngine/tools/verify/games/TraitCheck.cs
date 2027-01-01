// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Checks of actor traits and layers in the editor's play mode: put this file in the Assets folder of a project whose
// scene has an actor named Floor and press Play. Every line starts with [CHECK]; the last one has the totals. It leaves
// Floor changed: after Stop it has its own traits and layer back.

using System.Collections;
using xg;
using xg.math;

namespace TraitCheck
{
    public static class Check
    {
        private const NodeTraits Flammable = (NodeTraits)(1u << 8);
        private const NodeTraits Last = (NodeTraits)(1u << 31);
        private static IEnumerator? _run;
        private static int _count;
        private static int _failed;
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
                Debug.Log($"[CHECK] done: {_count} checks, {_failed} failures");
        }

        private static void True(string what, bool right)
        {
            _count++;
            if (right)
                return;
            _failed++;
            Debug.LogError($"[CHECK] FAIL {what}");
        }

        private static IEnumerable<ActorID> All()
        {
            List<ActorID> open = new();
            ActorTree.GetRoots(open);
            List<ActorID> children = new();
            while (open.Count > 0)
            {
                ActorID actor = open[^1];
                open.RemoveAt(open.Count - 1);
                yield return actor;
                children.Clear();
                ActorTree.GetChildren(actor, children);
                open.AddRange(children);
            }
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }

        private static IEnumerator Run()
        {
            Debug.Log("[CHECK] layers " + string.Join(", ", All().GroupBy(ActorTree.GetLayer).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}")));

            Vector3 far = new(0.0f, 3000.0f, 0.0f);
            Actor parent = Actor.Create("Trait Parent");
            parent.AddTransform().Position = far;
            Actor child = Actor.Create("Trait Child", parent);
            child.AddTransform();
            True("a new actor has no traits and is on Default", parent.Traits == NodeTraits.HasTransform && parent.Layer == 0);
            Actor bare = Actor.Create("Trait Bare");
            True("one mask asks for several", parent.MatchesTraits(NodeTraits.HasTransform, NodeTraits.InactiveInHierarchy) && !bare.MatchesTraits(NodeTraits.HasTransform)
                && Throws(() => bare.SetTrait(NodeTraits.HasTransform, true)));
            True("Prefab can't be set", Throws(() => bare.SetTrait(NodeTraits.Prefab, true)) && !bare.HasTrait(NodeTraits.Prefab));
            bare.Destroy();
            parent.SetTrait(Flammable | Last, true);
            parent.Layer = 9;
            True("traits and the layer are set", parent.HasTrait(Flammable) && parent.HasTrait(Last) && !parent.HasTrait(NodeTraits.IgnoreNavigation) && parent.Layer == 9);
            True("the child keeps its own", child.Traits == NodeTraits.HasTransform && child.Layer == 0);
            parent.SetTrait(Flammable, false);
            True("one trait comes off alone", parent.Traits == (Last | NodeTraits.HasTransform));
            True("Active isn't set as a trait", Throws(() => parent.SetTrait(NodeTraits.Inactive, true)) && Throws(() => parent.Layer = 32) && parent.ActiveSelf);
            parent.SetActive(false);
            True("Active shows in the traits", parent.HasTrait(NodeTraits.Inactive) && child.HasTrait(NodeTraits.InactiveInHierarchy) && !child.HasTrait(NodeTraits.Inactive) && !child.ActiveInHierarchy);
            parent.SetActive(true);

            ColliderShape shape = child.AddComponent<ColliderShape>();
            shape.Layer = 6;
            True("a collider's Layer is its actor's", child.Layer == 6 && shape.Layer == 6);
            child.SetTrait(NodeTraits.IgnoreNavigation, true);
            Actor copy = parent.Clone();
            List<ActorID> copies = new();
            ActorTree.GetChildren(copy.ID, copies);
            True("a clone has them, its children too", copy.Traits == (Last | NodeTraits.HasTransform) && copy.Layer == 9 && copies.Count == 1 && ActorTree.GetLayer(copies[0]) == 6
                && (ActorTree.GetTraits(copies[0]) & NodeTraits.IgnoreNavigation) != 0);
            copy.Destroy();
            Actor spawned = Prefab.FromJSON(Prefab.Capture(parent).ToJSON()).Spawn();
            True("so does a captured prefab", spawned.Traits == (Last | NodeTraits.HasTransform) && spawned.Layer == 9);
            spawned.Destroy();
            Operation<Actor> later = Prefab.Capture(parent).SpawnAsync(far, Quaternion.Identity);
            for (int i = 0; i < 100 && !later.IsDone; i++)
                yield return null;
            True("and one spawned over several frames", later.Result is { } made && made.Traits == (Last | NodeTraits.HasTransform) && made.Layer == 9 && made.ActiveSelf);
            later.Result?.Destroy();

            Vector3 above = far + new Vector3(0.0f, 5.0f, 0.0f);
            Vector3 down = new(0.0f, -1.0f, 0.0f);
            for (int i = 0; i < 10; i++)
                yield return null;
            True("a ray finds it on its layer", Physics.Raycast(above, down, out PhysicsHit hit, 20.0f, 1u << 6) && hit.Actor == child.ID && !Physics.Raycast(above, down, out _, 20.0f, ~(1u << 6)));
            child.Layer = 7;
            for (int i = 0; i < 10; i++)
                yield return null;
            True("and on the next one after a change", !Physics.Raycast(above, down, out _, 20.0f, 1u << 6) && Physics.Raycast(above, down, out hit, 20.0f, 1u << 7) && hit.Actor == child.ID);
            parent.Destroy();

            ActorID floor = All().FirstOrDefault(a => ActorTree.GetName(a) == "Floor");
            True("the scene has a Floor", floor.Value != 0);
            ActorTree.SetTraits(floor, Flammable, Flammable);
            ActorTree.SetLayer(floor, 12);
            Debug.Log($"[CHECK] Floor in play: traits {(uint)ActorTree.GetTraits(floor)}, layer {ActorTree.GetLayer(floor)}");
        }
    }
}
