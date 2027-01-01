// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text.Json.Nodes;
using xg.math;

namespace xg
{
    public sealed partial class Prefab
    {
        private static readonly List<(Spawner Spawner, Operation Operation, Action Finish)> _spawning = new();

        // Milliseconds of each frame that async spawns (SpawnAsync, SpawnAllAsync, SceneLoader.LoadAsync) may use, shared
        // by all of them in the order they started. At least one actor or component is made per frame.
        public static float SpawnBudgetMs { get; set; } = 2.0f;

        // Async spawns still running in this module.
        public static int SpawningCount => _spawning.Count;

        // Spawns over several frames, inside the game update (it waits while updates are paused, as in edit mode). The
        // roots stay inactive until every actor and component exists, then turn active in one frame: nothing updates,
        // draws or simulates half built, and the components get OnActivated then. configure runs just before that.
        // Cancel destroys what was made.
        public Operation<Actor> SpawnAsync(Actor? parent = null, Action<Actor>? configure = null) =>
            SpawnAsync(parent?.ID, null, configure);

        public Operation<Actor> SpawnAsync(Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            SpawnAsync(parent?.ID, (position, rotation), configure);

        public Operation<Actor> SpawnAsync(ActorID? parent, (Vector3 Position, Quaternion Rotation)? pose, Action<Actor>? configure = null)
        {
            ScriptThread.CheckMain("Prefab.SpawnAsync");
            if (_nodes.Length == 0)
                return Operation.FromError<Actor>($"Prefab {Name} has no actors.");
            Operation<Actor> operation = new();
            Spawner spawner = new(this, parent, pose, null, true);
            _spawning.Add((spawner, operation, () =>
            {
                Actor root = spawner.Actors[0];
                configure?.Invoke(root);
                spawner.Release();
                operation.Succeed(root);
            }));
            return operation;
        }

        // Every root over several frames (a scene's actors); the result is the roots.
        public Operation<List<Actor>> SpawnAllAsync(ActorID? parent = null) => SpawnAllAsync(parent, null);

        // made gets every actor, right before the roots turn active.
        internal Operation<List<Actor>> SpawnAllAsync(ActorID? parent, Action<Actor[]>? made)
        {
            ScriptThread.CheckMain("Prefab.SpawnAllAsync");
            Operation<List<Actor>> operation = new();
            Spawner spawner = new(this, parent, null, null, true);
            _spawning.Add((spawner, operation, () =>
            {
                made?.Invoke(spawner.Actors);
                spawner.Release();
                operation.Succeed(spawner.Actors.Where((_, i) => _nodes[i].Parent < 0).ToList());
            }));
            return operation;
        }

        // Loads (LoadAsync) and spawns (SpawnAsync) a prefab asset.
        public static Operation<Actor> SpawnAsync(PrefabRef prefab, Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            LoadThenSpawn(prefab, p => p.SpawnAsync(position, rotation, parent, configure));

        public static Operation<Actor> SpawnAsync(PrefabRef prefab, Actor? parent = null, Action<Actor>? configure = null) =>
            LoadThenSpawn(prefab, p => p.SpawnAsync(parent, configure));

        internal static Operation<T> Chain<TFirst, T>(Operation<TFirst> first, Func<TFirst, Operation<T>> next)
        {
            Operation<T> operation = new();
            first.Completed += done =>
            {
                if (operation.IsDone)
                    return;
                if (first.Status != OperationStatus.Succeeded)
                {
                    operation.Finish(first.Status, first.Error);
                    return;
                }
                Operation<T> second = next(first.Result!);
                operation.CancellationToken.Register(second.Cancel);
                second.Completed += _ =>
                {
                    if (second.Status == OperationStatus.Succeeded)
                        operation.Succeed(second.Result!);
                    else
                        operation.Finish(second.Status, second.Error);
                };
            };
            return operation;
        }

        private static Operation<Actor> LoadThenSpawn(PrefabRef prefab, Func<Prefab, Operation<Actor>> spawn) =>
            Chain(LoadAsync(prefab), spawn);

        // Runs the async spawns for this frame (ActorRegistry.Update, before the component updates).
        internal static void PumpSpawns()
        {
            if (_spawning.Count == 0)
                return;
            long deadline = Stopwatch.GetTimestamp() + (long)(Math.Max(0.0f, SpawnBudgetMs) * Stopwatch.Frequency / 1000.0);
            for (int i = 0; i < _spawning.Count;)
            {
                (Spawner spawner, Operation operation, Action finish) = _spawning[i];
                if (operation.IsDone)
                {
                    spawner.Abort();
                    _spawning.RemoveAt(i);
                    continue;
                }
                bool done;
                try
                {
                    done = spawner.Step(deadline);
                    operation.ReportProgress(spawner.Progress);
                    if (done)
                        finish();
                }
                catch (Exception e)
                {
                    spawner.Abort();
                    operation.Fail($"Prefab {spawner.Prefab.Name}: {e.Message}");
                    done = true;
                }
                if (done)
                {
                    _spawning.RemoveAt(i);
                    continue;
                }
                if (Stopwatch.GetTimestamp() >= deadline)
                    break;
                i++;
            }
        }

        // Builds a prefab's actors in steps: first every actor (parent, active flag, transform), then the components of each.
        // A holding spawner keeps the roots inactive until Release.
        private sealed class Spawner
        {
            public readonly Prefab Prefab;
            public readonly Actor[] Actors;
            private readonly ActorID? _parent;
            private readonly (Vector3 Position, Quaternion Rotation)? _pose;
            private readonly List<object?>? _made;
            private readonly bool _hold;
            private readonly Dictionary<string, int> _used = new(StringComparer.Ordinal);
            private readonly Func<JsonValue, JsonNode?> _map;
            private int _created;
            private int _filled;

            public Spawner(Prefab prefab, ActorID? parent, (Vector3 Position, Quaternion Rotation)? pose, List<object?>? made, bool hold)
            {
                Prefab = prefab;
                Actors = new Actor[prefab._nodes.Length];
                _parent = parent;
                _pose = pose;
                _made = made;
                _hold = hold;
                _map = Map;
            }

            public float Progress => Actors.Length == 0 ? 1.0f : (_created + _filled) / (2.0f * Actors.Length);

            // Works until done (true) or past deadline (a Stopwatch timestamp), making at least one actor or component set.
            public bool Step(long deadline)
            {
                Node[] nodes = Prefab._nodes;
                while (_created < nodes.Length)
                {
                    Create(_created++);
                    if (Stopwatch.GetTimestamp() >= deadline)
                        return false;
                }
                while (_filled < nodes.Length)
                {
                    _used.Clear();
                    int index = _filled++;
                    foreach (Part part in nodes[index].Parts)
                    {
                        object? component = Prefab.AddPart(Actors[index], nodes[index].Name, part, _used, _map);
                        _made?.Add(component);
                    }
                    if (_filled < nodes.Length && Stopwatch.GetTimestamp() >= deadline)
                        return false;
                }
                return true;
            }

            // Turns the held roots active (those saved active).
            public void Release()
            {
                if (!_hold)
                    return;
                for (int i = 0; i < Actors.Length; i++)
                    if (Prefab._nodes[i].Parent < 0 && Prefab._nodes[i].Active && Actors[i] is { IsValid: true } root)
                        root.SetActive(true);
            }

            // Destroys what was made (the roots take their subtrees).
            public void Abort()
            {
                for (int i = 0; i < _created && i < Actors.Length; i++)
                    if (Prefab._nodes[i].Parent < 0 && Actors[i] is { IsValid: true } root)
                        root.Destroy();
            }

            private void Create(int i)
            {
                Node node = Prefab._nodes[i];
                ActorID? to = node.Parent >= 0 ? Actors[node.Parent].ID : _parent;
                bool posed = i == 0 && _pose is not null;
                TransformData? local = node.HasTransform ? node.Local : posed ? TransformData.Identity : null;
                Actor actor = Actor.Create(node.Name, to, local, node.Active && !(_hold && node.Parent < 0));
                Actors[i] = actor;
                ActorTree.RestoreTraits(actor.ID, node.Traits, node.Layer);
                if (!posed)
                    return;
                Transform transform = actor.Transform!;
                TransformData world = transform.World;
                world.Position = _pose!.Value.Position;
                world.Rotation = _pose.Value.Rotation;
                transform.World = world;
            }

            private JsonNode? Map(JsonValue value)
            {
                if (value.TryGetValue(out string? text))
                    return text.StartsWith('#') && int.TryParse(text.AsSpan(1), out int at) && at >= 0 && at < Actors.Length && Actors[at] is Actor target
                        ? JsonValue.Create((ulong)target.ID) : null;
                return value.DeepClone();
            }
        }
    }
}
