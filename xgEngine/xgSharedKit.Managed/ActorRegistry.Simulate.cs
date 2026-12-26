// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;

namespace xg
{
    // Updates of a chosen set of actors while the game isn't playing (the Archetype Editor's Simulate). The editor calls these
    // in every module's copy of this library. The actors sit under an inactive root, so the engine leaves them out of
    // the scene, but their components here count as active. Actors they create join them.
    public static unsafe partial class ActorRegistry
    {
        private static readonly HashSet<ActorID> _simulated = new();
        private static readonly List<Actor> _simulatedSpawns = new();
        private static readonly HashSet<object> _simulatedFailures = new(ReferenceEqualityComparer.Instance);
        private static ActorID _simulatedRoot;
        private static bool _inSimulatedUpdate;

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SimulateBegin(ulong root, ulong[] actors)
        {
            _simulated.Clear();
            _simulatedFailures.Clear();
            _simulatedRoot = new ActorID(root);
            foreach (ulong id in actors)
                _simulated.Add(new ActorID(id));
            RunSimulated(() =>
            {
                foreach (ulong id in actors)
                    if (_actors.TryGetValue(new ActorID(id), out Actor? actor))
                        Activate(actor);
            });
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SimulateFixed(float fixedDeltaTime)
        {
            if (_simulated.Count > 0)
                RunSimulated(() => UpdateSimulated(_fixedGroups, "OnFixedUpdate", fixedDeltaTime));
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SimulateUpdate(float deltaTime)
        {
            if (_simulated.Count == 0)
                return;
            RunSimulated(() =>
            {
                UpdateSimulated(_groups, "OnUpdate", deltaTime);
                ChoreoSystem.Update(deltaTime, false, _simulated);
                DataUpdateGroup.UpdateAll(deltaTime, _simulated);
                ChoreoSystem.LateUpdate(deltaTime, false, _simulated);
                DestroyPending(deltaTime, _simulated);
            });
        }

        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SimulateEnd()
        {
            _simulated.Clear();
            _simulatedSpawns.Clear();
            _simulatedFailures.Clear();
            _simulatedRoot = ActorID.InvalidID;
            _pendingDestroys.RemoveAll(p => !p.Actor.IsValid);
        }

        internal static void NotifyCreated(Actor actor)
        {
            if (_inSimulatedUpdate)
                _simulatedSpawns.Add(actor);
        }

        private static void RunSimulated(Action run)
        {
            _inSimulatedUpdate = true;
            try
            {
                run();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                _inSimulatedUpdate = false;
            }
            for (int i = 0; i < _simulatedSpawns.Count; i++)
                if (_simulatedSpawns[i].IsValid)
                    _simulated.Add(_simulatedSpawns[i].ID);
            for (int i = 0; i < _simulatedSpawns.Count; i++)
            {
                Actor spawned = _simulatedSpawns[i];
                if (!spawned.IsValid)
                    continue;
                if (ActorTree.GetParent(spawned.ID) is not { } parent || (parent != _simulatedRoot && !_simulated.Contains(parent)))
                    ActorTree.SetParent(spawned.ID, _simulatedRoot);
            }
            foreach (Actor spawned in _simulatedSpawns.ToArray())
                Activate(spawned);
            _simulatedSpawns.Clear();
        }

        private static void Activate(Actor actor)
        {
            try
            {
                actor.OnActiveChanged(true);
            }
            catch (Exception e)
            {
                Debug.LogException(e, actor);
            }
        }

        private static void UpdateSimulated(List<IComponentUpdateGroup> groups, string method, float deltaTime)
        {
            int count = groups.Count;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    groups[i].Update(deltaTime, _simulated);
                }
                catch (Exception e)
                {
                    if (_simulatedFailures.Add(groups[i]))
                        Debug.LogError($"[Simulate] {groups[i].GetType().GenericTypeArguments[0].Name}.{method} threw (reported once): {e}");
                }
            }
            for (int i = 0; i < groups.Count; i++)
                groups[i].FlushRemovals();
        }
    }
}
