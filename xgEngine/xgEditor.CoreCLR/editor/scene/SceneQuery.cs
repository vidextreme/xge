// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    public readonly record struct SceneHit(ActorID Actor, Vector3 Point, Vector3 Normal, float Distance);

    // What's where in the open scenes, from the boxes of the models that actors draw (Mesh Renderer, Archetype Driver):
    // bounds, raycasts, overlaps and the surface below a point. Boxes, not triangles: the inside of an arch counts as
    // solid. A snapshot: make one, ask it, drop it. Needs a renderer; models still loading are waited for. Main thread only.
    public sealed unsafe class SceneQuery
    {
        private const int DropSamples = 7;

        private readonly bool _wait = true;
        private readonly Dictionary<ulong, List<WorldBox>> _boxes = new();
        private readonly Dictionary<string, (bool Known, Vector3 Min, Vector3 Max)> _models = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ArchetypeAsset?> _archetypes = new(StringComparer.OrdinalIgnoreCase);

        public SceneQuery()
        {
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            foreach (ActorID root in roots)
                Collect(root);
        }

        // Only these actors and their children, without waiting for models that are still loading.
        public SceneQuery(IEnumerable<ActorID> actors)
        {
            _wait = false;
            Refresh(actors);
        }

        // Collects again, keeping the models' bounds and the archetypes it already read.
        public void Refresh(IEnumerable<ActorID> actors)
        {
            _boxes.Clear();
            Unknown.Clear();
            HashSet<ulong> done = new();
            foreach (ActorID actor in actors)
                if (Tree(actor).All(id => !done.Contains(id)))
                {
                    done.UnionWith(Tree(actor));
                    Collect(actor);
                }
        }

        // Actors that draw something whose model isn't available (missing, failed or no renderer): they have no boxes.
        public HashSet<ulong> Unknown { get; } = new();

        public bool TryGetBounds(ActorID actor, bool children, out WorldBounds bounds)
        {
            WorldBounds? all = null;
            foreach (WorldBox box in Boxes(actor, children))
                all = all?.Union(box.Bounds) ?? box.Bounds;
            bounds = all ?? default;
            return all is not null;
        }

        // Every actor the ray enters, nearest first. direction needn't be a unit vector.
        public List<SceneHit> Raycast(Vector3 origin, Vector3 direction, float maxDistance, Func<ActorID, bool>? filter = null)
        {
            List<SceneHit> hits = new();
            float length = MathF.Sqrt(direction.x * direction.x + direction.y * direction.y + direction.z * direction.z);
            if (!(length > 0.0f) || !float.IsFinite(length))
                return hits;
            Vector3 d = new(direction.x / length, direction.y / length, direction.z / length);
            foreach ((ulong id, List<WorldBox> boxes) in _boxes)
            {
                ActorID actor = new(id);
                if (filter is not null && !filter(actor))
                    continue;
                SceneHit? nearest = null;
                foreach (WorldBox box in boxes)
                    if (box.Raycast(origin, d, out float distance, out Vector3 normal) && distance <= maxDistance && (nearest is null || distance < nearest.Value.Distance))
                        nearest = new SceneHit(actor, new Vector3(origin.x + d.x * distance, origin.y + d.y * distance, origin.z + d.z * distance), normal, distance);
                if (nearest is { } hit)
                    hits.Add(hit);
            }
            hits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            return hits;
        }

        public List<ActorID> Overlapping(IReadOnlyCollection<WorldBox> boxes, Func<ActorID, bool>? filter = null)
        {
            List<ActorID> result = new();
            foreach ((ulong id, List<WorldBox> others) in _boxes)
                if ((filter is null || filter(new ActorID(id))) && others.Any(o => boxes.Any(b => b.Overlaps(o))))
                    result.Add(new ActorID(id));
            return result;
        }

        // The actors that an actor (with its children) runs into, its own tree aside.
        public List<ActorID> Overlapping(ActorID actor)
        {
            HashSet<ulong> own = Tree(actor);
            return Overlapping(Boxes(actor, true).ToArray(), a => !own.Contains(a.Value));
        }

        // How far the actor (with its children) has to move in y to rest on what's below it; what it rests on. Surfaces
        // above its top don't count, so one it's sunk into lifts it up.
        public bool TryDrop(ActorID actor, out float offset, out ActorID support)
        {
            offset = 0.0f;
            support = ActorID.InvalidID;
            if (!TryGetBounds(actor, true, out WorldBounds bounds))
                return false;
            HashSet<ulong> own = Tree(actor);
            float? top = null;
            for (int ix = 0; ix < DropSamples; ix++)
                for (int iz = 0; iz < DropSamples; iz++)
                {
                    Vector3 from = new(
                        Sample(bounds.Min.x, bounds.Max.x, ix), bounds.Max.y, Sample(bounds.Min.z, bounds.Max.z, iz));
                    foreach (SceneHit hit in Raycast(from, new Vector3(0.0f, -1.0f, 0.0f), float.MaxValue, a => !own.Contains(a.Value)))
                    {
                        if (top is null || hit.Point.y > top)
                        {
                            top = hit.Point.y;
                            support = hit.Actor;
                        }
                        break;
                    }
                }
            if (top is not { } height)
                return false;
            offset = height - bounds.Min.y;
            return true;
        }

        // Slightly inside the edges, so something that only touches the side isn't below.
        private static float Sample(float min, float max, int index) =>
            min + (max - min) * (0.01f + 0.98f * index / (DropSamples - 1));

        private static HashSet<ulong> Tree(ActorID actor)
        {
            HashSet<ulong> result = new();
            Stack<ActorID> pending = new([actor]);
            List<ActorID> children = new();
            while (pending.TryPop(out ActorID current))
            {
                if (!result.Add(current.Value))
                    continue;
                children.Clear();
                ActorTree.GetChildren(current, children);
                foreach (ActorID child in children)
                    pending.Push(child);
            }
            return result;
        }

        public IEnumerable<WorldBox> Boxes(ActorID actor, bool children) =>
            (children ? Tree(actor) : [actor.Value]).SelectMany(id => _boxes.TryGetValue(id, out List<WorldBox>? boxes) ? boxes : new List<WorldBox>());

        // ------------------------------------------------------------
        // Collecting
        // ------------------------------------------------------------
        private void Collect(ActorID actor)
        {
            if (ComponentData.TryGet(actor, out MeshRendererData mesh) && (mesh.Flags & MeshRendererFlags.Hidden) == 0 && !mesh.Model.IsNone)
                Add(actor, mesh.Model.ToString(), World(actor));
            if (ComponentData.TryGet(actor, out ArchetypeDriverData driver) && (driver.Flags & ArchetypeDriverFlags.Hidden) == 0 && !driver.Archetype.IsNone)
            {
                ArchetypeAsset? asset = Archetype(driver.Archetype.ToString());
                if (asset is null)
                    Unknown.Add(actor.Value);
                else
                    foreach (ArchetypeNodeAsset node in asset.Objects)
                        if (node.Kind == ArchetypeNodeKind.Mesh && AssetMeta.IsValidGuid(node.Model) && node.Parts.Any(p => !p.Hidden))
                            Add(actor, node.Model, ArchetypeAssets.Multiply(ArchetypeDrawList.WorldOf(asset, node), World(actor)));
            }
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                Collect(child);
        }

        private void Add(ActorID actor, string model, float[] world)
        {
            (bool known, Vector3 min, Vector3 max) = Model(model);
            if (!known || !world.All(float.IsFinite))
            {
                Unknown.Add(actor.Value);
                return;
            }
            if (!_boxes.TryGetValue(actor.Value, out List<WorldBox>? boxes))
                _boxes[actor.Value] = boxes = new List<WorldBox>();
            boxes.Add(WorldBox.From(min, max, world));
        }

        private static float[] World(ActorID actor)
        {
            float[] world = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
            if (!Transform.Exists(actor))
                return world;
            Matrix4x4 matrix = Transform.Of(actor).LocalToWorld;
            for (int i = 0; i < 16; i++)
                world[i] = ((float*)&matrix)[i];
            return world;
        }

        private (bool Known, Vector3 Min, Vector3 Max) Model(string guid)
        {
            if (_models.TryGetValue(guid, out (bool, Vector3, Vector3) known))
                return known;
            (bool, Vector3, Vector3) result = default;
            uint type = Resources.FindType(Resources.ModelType);
            if (type != 0 && ResourceID.TryParse(guid, out ResourceID id))
            {
                using ResourceHandle handle = Resources.Acquire(type, id);
                if (!_wait && handle.IsValid && handle.State == ResourceState.Pending)
                    return result;
                if (handle.IsValid && Resources.Wait(handle) == ResourceState.Ready && Resources.GetModel(handle, out ModelInfo info) && info.PartCount > 0)
                    result = (true, new Vector3(info.BoundsMin[0], info.BoundsMin[1], info.BoundsMin[2]), new Vector3(info.BoundsMax[0], info.BoundsMax[1], info.BoundsMax[2]));
            }
            _models[guid] = result;
            return result;
        }

        private ArchetypeAsset? Archetype(string guid)
        {
            if (_archetypes.TryGetValue(guid, out ArchetypeAsset? known))
                return known;
            ArchetypeAsset? asset = null;
            if (ProjectService.Assets is { } assets && assets.PathOf(guid) is string path)
                try
                {
                    asset = ArchetypeAsset.Read(assets.FullPath(path));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Scenes] {path} can't be read: {e.Message}");
                }
            _archetypes[guid] = asset;
            return asset;
        }
    }
}
