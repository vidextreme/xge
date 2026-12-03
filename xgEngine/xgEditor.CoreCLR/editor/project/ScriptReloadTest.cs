// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;

namespace xgEditor.CoreCLR
{
    // XG_SCRIPT_TEST_RELOAD hook: before each reload, sets Orbiter.Speed on "Planet" (SampleGame's Showcase scene) to a
    // new value and remembers it; after the reload, logs whether the actor id and the value came through.
    internal static class ScriptReloadTest
    {
        private static ActorID _actor = ActorID.InvalidID;
        private static float _expected;
        private static int _round;

        public static void BeforeReload()
        {
            _actor = FindActor("Planet");
            object? orbiter = FindComponent(_actor, "Orbiter");
            if (orbiter is null)
            {
                Debug.Log("[Debug] Reload test: no Planet with an Orbiter");
                _actor = ActorID.InvalidID;
                return;
            }
            _expected = 10.0f + ++_round;
            orbiter.GetType().GetField("Speed")?.SetValue(orbiter, _expected);
            Debug.Log($"[Debug] Reload test {_round}: actor {(ulong)_actor} Orbiter.Speed set to {_expected}");
        }

        public static void AfterReload()
        {
            if (_actor == ActorID.InvalidID)
                return;
            object? orbiter = FindComponent(_actor, "Orbiter");
            object? value = orbiter?.GetType().GetField("Speed")?.GetValue(orbiter);
            Debug.Log($"[Debug] Reload test {_round}: actor {(ulong)_actor} {(orbiter is null ? "lost its Orbiter" : $"Orbiter.Speed = {value} (expected {_expected})")}, " +
                $"{System.Runtime.Loader.AssemblyLoadContext.All.Count(c => c.Name == ProjectService.ProjectModuleId)} game.project context(s) alive");
        }

        private static ActorID FindActor(string name)
        {
            List<ActorID> pending = new();
            ActorTree.GetRoots(pending);
            List<ActorID> children = new();
            for (int i = 0; i < pending.Count; i++)
            {
                if (ActorTree.GetName(pending[i]) == name)
                    return pending[i];
                ActorTree.GetChildren(pending[i], children);
                pending.AddRange(children);
            }
            return ActorID.InvalidID;
        }

        private static object? FindComponent(ActorID actor, string typeName)
        {
            if (actor == ActorID.InvalidID)
                return null;
            List<object> components = new();
            ActorTree.GetComponents(actor, components);
            return components.FirstOrDefault(c => c.GetType().Name == typeName);
        }
    }
}
