// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Plays an archetype's draft in the Archetype Editor: a temporary copy with its own physics world and actors, so neither
    // the asset nor the open scene changes. Exposed Objects get actors with their components, which run the same fixed
    // and frame updates as in play. Edits to the draft apply while it plays. One plays at a time.
    public sealed class ArchetypeSimulator
    {
        public const float DropHeight = 0.5f;
        private const string KitAssembly = "xgSharedKit.Managed";
        private const string DriverType = "xg.ArchetypeDriver, xgSharedKit.Managed";

        private readonly record struct Kit(Action<ulong, ulong[]> Begin, Action<float> Fixed, Action<float> Update, Action End);

        private readonly List<Kit> _kits = new();
        private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool _dropped;
        private ArchetypePhysics _nodes = new();
        private float[][] _worlds = System.Array.Empty<float[]>();
        private ArchetypeSimulation? _world;
        private Actor? _root;
        private Actor?[] _actors = System.Array.Empty<Actor?>();
        private bool[] _scripted = System.Array.Empty<bool>();
        private string[] _components = System.Array.Empty<string>();
        private string _logicShape = string.Empty;
        private int _version = -1;
        private bool _groundOn;
        private double _accumulator;

        private ArchetypeSimulator(ArchetypeToolDriver driver)
        {
            Driver = driver;
            _dropped = Drop;
        }

        public static ArchetypeSimulator? Current { get; private set; }

        // What Simulate runs, kept while the editor is open.
        public static bool Physics { get; set; } = true;
        public static bool Logic { get; set; } = true;
        public static bool Ground { get; set; } = true;
        // Starts above the ground, from the next Simulate.
        public static bool Drop { get; set; }

        public ArchetypeToolDriver Driver { get; }
        public bool Paused { get; set; }
        public double Time { get; private set; }
        public bool HasGround => _groundOn;
        public float GroundHeight { get; private set; }

        // Why Simulate can't start, or null.
        public static string? Blocked(ArchetypeToolDriver? driver)
        {
            if (driver is null || driver.Error is not null)
                return "Open an archetype first";
            if (PlayMode.IsActive)
                return "Stop play mode first";
            return !Physics && !Logic ? "Turn on Physics or Logic in the options" : null;
        }

        public static ArchetypeSimulator? Start(ArchetypeToolDriver driver)
        {
            if (Blocked(driver) is not null)
                return null;
            StopCurrent();
            ArchetypeSimulator simulator = new(driver);
            Current = simulator;
            simulator.FindKits();
            simulator._world = ArchetypeSimulation.Create();
            if (simulator._world is null && Physics)
                Debug.LogWarning("[Simulate] No physics module is loaded, so only the logic plays");
            if (!simulator.Refresh())
            {
                Debug.LogWarning($"[Simulate] {driver.Name} can't be simulated: {simulator.Problem}");
                simulator.Stop();
                return null;
            }
            Debug.Log($"[Simulate] Playing {driver.Name}: {simulator._nodes.Bodies.Count} bodies, {simulator._actors.Count(a => a is not null)} actors");
            return simulator;
        }

        public static void StopCurrent() => Current?.Stop();

        // Once a frame, before the panels draw.
        public static void Tick(float dt)
        {
            if (Current is not { } simulator)
                return;
            if (PlayMode.IsActive || simulator.Driver.Error is not null || !AssetDrafts.All.Contains(simulator.Driver))
            {
                simulator.Stop();
                return;
            }
            simulator.Refresh();
            if (!simulator.Paused)
                simulator.Advance(Math.Clamp(dt, 0.0f, 0.25f), xg.Physics.MaxFixedSteps);
        }

        public string Problem { get; private set; } = string.Empty;

        // One update while paused.
        public void Step()
        {
            Paused = true;
            _accumulator = 0.0;
            Advance(xg.Physics.FixedDeltaTime, 1);
        }

        // Takes the copy away; the editor shows the draft again.
        public void Stop()
        {
            ClearActors();
            _world?.Dispose();
            _world = null;
            _kits.Clear();
            if (ReferenceEquals(Current, this))
                Current = null;
        }

        // Where an Object is now, or null when it isn't simulated.
        public float[]? WorldOf(string id) => _index.TryGetValue(id, out int i) ? _worlds[i] : null;

        // Takes hold of what a ray from the camera hits; returns the Object and the point.
        public ArchetypeNodeAsset? Grab(Vector3 origin, Vector3 ray, out Vector3 point)
        {
            point = default;
            int index = _world is null || !Physics ? -1 : _world.Grab(origin, ray, out point);
            return index >= 0 && index < _nodes.Nodes.Count ? _nodes.Nodes[index] : null;
        }

        public void MoveGrab(Vector3 target) => _world?.MoveGrab(target);
        public void ReleaseGrab() => _world?.Release();

        private void FindKits()
        {
            foreach (AssemblyLoadContext context in AssemblyLoadContext.All)
                foreach (Assembly assembly in context.Assemblies)
                {
                    if (assembly.GetName().Name != KitAssembly || assembly.GetType("xg.ActorRegistry") is not { } registry)
                        continue;
                    T? Find<T>(string name) where T : Delegate => registry.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.CreateDelegate<T>();
                    if (Find<Action<ulong, ulong[]>>("SimulateBegin") is { } begin && Find<Action<float>>("SimulateFixed") is { } step
                        && Find<Action<float>>("SimulateUpdate") is { } update && Find<Action>("SimulateEnd") is { } end)
                        _kits.Add(new Kit(begin, step, update, end));
                }
        }

        // Brings the draft's latest state in. False when it can't be built; the last good one keeps playing.
        private bool Refresh()
        {
            if (_version != Driver.DraftVersion)
            {
                _version = Driver.DraftVersion;
                byte[] data;
                try
                {
                    ChunkFile file = new() { Kind = ArchetypeAssets.ProcessedKind, FileGuid = AssetMeta.NewGuid() };
                    file.Items.Add(new ChunkItem(AssetMeta.NewGuid(), ArchetypeAssets.Pack(Driver.Draft)));
                    data = file.ToBytes();
                }
                catch (InvalidDataException e)
                {
                    Problem = e.Message;
                    return false;
                }
                Problem = string.Empty;
                if (_world is not null && !_world.SetArchetype(data))
                {
                    Problem = "the physics module refused it";
                    return false;
                }
                _nodes = ArchetypePhysics.Of(Driver.Draft);
                _index.Clear();
                for (int i = 0; i < _nodes.Nodes.Count; i++)
                    _index[_nodes.Nodes[i].Id] = i;
                _worlds = _nodes.Nodes.Select(Driver.WorldOf).ToArray();
                ReadWorlds();
                GroundHeight = LowestPoint() - (_dropped ? DropHeight : 0.0f);
                _groundOn = !Ground;
            }
            if (_groundOn != Ground)
            {
                _groundOn = Ground;
                _world?.SetGround(Ground, GroundHeight);
            }
            SyncActors();
            return true;
        }

        // The lowest point of the colliders (or of the Objects without any) as authored.
        private float LowestPoint()
        {
            float lowest = float.MaxValue;
            List<DebugLine> lines = new();
            foreach (ArchetypeBodyGroup body in _nodes.Bodies)
                foreach (int index in body.Nodes)
                {
                    ArchetypeNodeAsset node = _nodes.Nodes[index];
                    TransformData pose = ArchetypeDriver.Decompose(Driver.WorldOf(node));
                    lines.Clear();
                    foreach (ArchetypeColliderAsset collider in node.Colliders)
                        if (collider.HasShape && !collider.Trigger)
                            ColliderGizmos.Capture(lines, pose, ArchetypePreview.WireOf(node, collider));
                    foreach (DebugLine line in lines)
                        lowest = MathF.Min(lowest, MathF.Min(line.FromY, line.ToY));
                }
            return lowest < float.MaxValue ? lowest : 0.0f;
        }

        private void Advance(float dt, int maxSteps)
        {
            float step = xg.Physics.FixedDeltaTime;
            _accumulator += dt;
            int steps = Math.Min((int)(_accumulator / step + 1e-4), Math.Max(maxSteps, 1));
            _accumulator = Math.Clamp(_accumulator - steps * (double)step, 0.0, step);
            for (int i = 0; i < steps; i++)
                FixedStep(step);
            if (Logic)
                foreach (Kit kit in _kits)
                    kit.Update(dt);
            Time += dt;
        }

        private void FixedStep(float step)
        {
            if (Logic)
                foreach (Kit kit in _kits)
                    kit.Fixed(step);
            if (_world is not null)
            {
                Span<float> matrix = stackalloc float[16];
                for (int i = 0; i < _actors.Length; i++)
                {
                    _scripted[i] = false;
                    if (_actors[i] is not { IsValid: true } actor || !Transform.Exists(actor.ID))
                        continue;
                    Matrix4x4 world = Transform.Of(actor.ID).LocalToWorld;
                    MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateSpan(ref world, 1))[..16].CopyTo(matrix);
                    _scripted[i] = _world.SetObject(i, matrix, Physics ? step : 0.0f);
                }
                if (Physics)
                    _world.Step(step);
            }
            ReadWorlds();
            PlaceActors();
        }

        private void ReadWorlds()
        {
            if (_world is null)
                return;
            for (int i = 0; i < _worlds.Length; i++)
            {
                float[] world = new float[16];
                if (_world.GetObject(i, world))
                    _worlds[i] = world;
            }
        }

        private void PlaceActors()
        {
            for (int i = 0; i < _actors.Length; i++)
                if (!_scripted[i] && _actors[i] is { IsValid: true } actor && Transform.Exists(actor.ID))
                    Transform.Of(actor.ID).World = ArchetypeDriver.Decompose(_worlds[i]);
        }

        private static string ComponentsOf(ArchetypeNodeAsset node) => node.Components?.ToJsonString() ?? "[]";

        private static IEnumerable<string> TypesOf(ArchetypeNodeAsset node) =>
            node.Components?.Select(c => (string?)c?["type"] ?? string.Empty) ?? Enumerable.Empty<string>();

        // Objects exposed, removed or given other components start their actors over; changed values are written to the live ones.
        private void SyncActors()
        {
            if (!Logic)
            {
                ClearActors();
                return;
            }
            string shape = string.Join('\n', _nodes.Nodes.Select(n => $"{n.Id}|{n.Name}|{n.Parent}|{n.Expose}|{string.Join(',', TypesOf(n))}"));
            if (shape != _logicShape)
            {
                ClearActors();
                _logicShape = shape;
                CreateActors();
                return;
            }
            for (int i = 0; i < _actors.Length; i++)
            {
                if (_actors[i] is not { IsValid: true } actor)
                    continue;
                string components = ComponentsOf(_nodes.Nodes[i]);
                if (components == _components[i])
                    continue;
                ApplyChanged(actor, JsonNode.Parse(_components[i]) as JsonArray, _nodes.Nodes[i].Components);
                _components[i] = components;
            }
        }

        private static void ApplyChanged(Actor actor, JsonArray? before, JsonArray? now)
        {
            List<object> live = new();
            ActorTree.GetComponents(actor.ID, live);
            for (int i = 0; now is not null && i < now.Count; i++)
            {
                if (now[i] is not JsonObject entry || JsonNode.DeepEquals(before?.ElementAtOrDefault(i), entry))
                    continue;
                string name = ((string?)entry["type"] ?? string.Empty).Split(',')[0].Trim();
                int nth = now.Take(i).Count(c => ((string?)c?["type"] ?? string.Empty).Split(',')[0].Trim() == name);
                if (live.Where(c => c.GetType().FullName == name).ElementAtOrDefault(nth) is { } component)
                    ReloadState.ApplyFields(component, entry["fields"] as JsonObject);
            }
        }

        private void CreateActors()
        {
            int count = _nodes.Nodes.Count;
            _actors = new Actor?[count];
            _scripted = new bool[count];
            _components = _nodes.Nodes.Select(ComponentsOf).ToArray();
            if (!_nodes.Nodes.Any(n => n.Expose == ArchetypeNodeExpose.Actor))
                return;
            _root = Actor.Create($"Simulate {Driver.Name}");
            ActorTree.SetHiddenRoot(_root.ID, true);
            _root.SetActive(false);
            _root.AddTransform();
            ActorTree.AddComponent(_root.ID, DriverType);
            ulong[] ids = new ulong[count];
            for (int i = 0; i < count; i++)
            {
                ArchetypeNodeAsset node = _nodes.Nodes[i];
                if (node.Expose != ArchetypeNodeExpose.Actor)
                    continue;
                Actor parent = _root;
                for (ArchetypeNodeAsset? above = Driver.Find(node.Parent); above is not null; above = Driver.Find(above.Parent))
                    if (_index.TryGetValue(above.Id, out int p) && _actors[p] is { } exposed)
                    {
                        parent = exposed;
                        break;
                    }
                Actor actor = Actor.Create(node.Name, parent);
                actor.AddTransform().World = ArchetypeDriver.Decompose(_worlds[i]);
                _actors[i] = actor;
                ids[i] = actor.ID.Value;
            }
            _world?.SetActors(_root.ID.Value, ids);
            for (int i = 0; i < count; i++)
                if (_actors[i] is { } actor && _nodes.Nodes[i].Components is { Count: > 0 })
                    CompositionComponents.Apply(actor.ID, _components[i]);
            ulong[] all = ids.Where(id => id != 0).Append(_root.ID.Value).ToArray();
            foreach (Kit kit in _kits)
                kit.Begin(_root.ID.Value, all);
        }

        private void ClearActors()
        {
            if (_root is null && _logicShape.Length == 0)
                return;
            if (_root is not null)
            {
                _world?.SetActors(0, System.Array.Empty<ulong>());
                ActorID root = _root.ID;
                if (_root.IsValid)
                    _root.Destroy();
                foreach (Kit kit in _kits)
                    kit.End();
                ActorTree.SetHiddenRoot(root, false);
            }
            _root = null;
            _actors = System.Array.Empty<Actor?>();
            _scripted = System.Array.Empty<bool>();
            _logicShape = string.Empty;
        }
    }
}
