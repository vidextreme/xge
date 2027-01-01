// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    public enum PrefabPlaceholder
    {
        None,
        Cycle,
        Missing,
        TooDeep,
    }

    // One actor of a resolved prefab. Path is the actor path ('/'-joined prefab-local ids through nested instances),
    // Actor a copy whose Id is the path and Parent the parent's path. Removed actors stay as ghosts.
    public sealed class PrefabResolvedActor
    {
        public string Path { get; init; } = string.Empty;
        public SceneActorAsset Actor { get; init; } = new();
        // The layer and prefab GUID ("" = the placed instance) that added the actor.
        public PrefabLayer Layer { get; init; }
        public string Prefab { get; init; } = string.Empty;
        // The path of the nearest nested instance holding the actor ("" = the prefab's own content).
        public string Instance { get; init; } = string.Empty;
        public bool Removed { get; set; }
        public PrefabLayer RemovedBy { get; set; }
        public PrefabPlaceholder Placeholder { get; init; }
        public string PlaceholderPrefab { get; init; } = string.Empty;
        public List<SceneComponentAsset> RemovedComponents { get; } = new();
        public Dictionary<string, (PrefabLayer Layer, string Prefab)> ComponentOrigins { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string Name => Actor.Name;
        public string Parent => Actor.Parent;

        public SceneComponentAsset? Component(string id) =>
            Actor.Components.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    // One step of a field's value chain: the layer, the prefab GUID that set it ("" = the placed instance) and the value.
    public sealed record PrefabFieldValue(PrefabLayer Layer, string Prefab, JsonNode? Value);

    // An override as the resolver met it: where it came from, the path prefix it was applied under and, when it wasn't
    // applied, why.
    public sealed record PrefabAppliedOverride(PrefabOverride Override, PrefabLayer Layer, string Prefab, string Prefix, string Reason = "")
    {
        public string Target => Prefix + Override.Target;
    }

    public sealed class PrefabResolved
    {
        public string Guid { get; init; } = string.Empty;
        public string Root { get; internal set; } = string.Empty;
        public List<PrefabResolvedActor> Actors { get; internal set; } = new();
        public Dictionary<string, List<PrefabFieldValue>> Chains { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<PrefabAppliedOverride> Applied { get; } = new();
        // Targets, components or fields that no longer exist: kept in the file, never applied.
        public List<PrefabAppliedOverride> Orphaned { get; } = new();
        // Changes a lower layer doesn't allow (locked fields, removing or moving the root).
        public List<PrefabAppliedOverride> Refused { get; } = new();
        public List<string> Errors { get; } = new();
        public List<PrefabFieldRef> Parameters { get; } = new();
        public List<PrefabFieldRef> Locked { get; } = new();

        private Dictionary<string, PrefabResolvedActor> _byPath = new(StringComparer.OrdinalIgnoreCase);

        // The component id a transform override names (fields position, rotation, scale; values are float arrays).
        public const string TransformComponent = "transform";

        public static string FieldKey(string path, string component, string field) => $"{path}|{component}|{field}";

        // "data[2].Material" -> 2 and "Material".
        public static bool SplitData(string field, out int index, out string rest)
        {
            index = -1;
            rest = string.Empty;
            if (!field.StartsWith("data[", StringComparison.Ordinal))
                return false;
            int close = field.IndexOf(']');
            if (close < 0 || !int.TryParse(field.AsSpan(5, close - 5), out index))
                return false;
            rest = close + 2 <= field.Length ? field[(close + 2)..] : string.Empty;
            return true;
        }

        public PrefabResolvedActor? Find(string path) => _byPath.TryGetValue(path, out PrefabResolvedActor? actor) ? actor : null;

        public PrefabResolvedActor? RootActor => Find(Root);

        public IEnumerable<PrefabResolvedActor> Live => Actors.Where(a => !a.Removed);

        public IEnumerable<PrefabResolvedActor> ChildrenOf(string path) =>
            Actors.Where(a => string.Equals(a.Parent, path, StringComparison.OrdinalIgnoreCase));

        public IReadOnlyList<PrefabFieldValue> Chain(string path, string component, string field) =>
            Chains.TryGetValue(FieldKey(path, component, field), out List<PrefabFieldValue>? chain) ? chain : Array.Empty<PrefabFieldValue>();

        // The layer that set the field's current value, or null when nothing above its component's origin changed it.
        public PrefabLayer? LayerOf(string path, string component, string field)
        {
            IReadOnlyList<PrefabFieldValue> chain = Chain(path, component, field);
            return chain.Count > 1 ? chain[^1].Layer : null;
        }

        public bool IsLocked(string path, string component, string field) =>
            Locked.Any(l => string.Equals(l.Key, FieldKey(path, component, field), StringComparison.OrdinalIgnoreCase));

        public bool IsParameter(string path, string component, string field) =>
            Parameters.Any(p => string.Equals(p.Key, FieldKey(path, component, field), StringComparison.OrdinalIgnoreCase));

        internal void Index(PrefabResolvedActor actor)
        {
            Actors.Add(actor);
            _byPath[actor.Path] = actor;
        }

        internal void SortParentsFirst()
        {
            List<PrefabResolvedActor> ordered = new(Actors.Count);
            HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase);
            bool progress = true;
            while (progress && ordered.Count < Actors.Count)
            {
                progress = false;
                foreach (PrefabResolvedActor actor in Actors)
                {
                    if (placed.Contains(actor.Path) || (actor.Parent.Length > 0 && !placed.Contains(actor.Parent)))
                        continue;
                    ordered.Add(actor);
                    placed.Add(actor.Path);
                    progress = true;
                }
            }
            Actors = ordered;
        }
    }

    // The prefabs a resolve can reach, by GUID: added directly (tests, drafts) or read through Loader.
    public sealed class PrefabLibrary
    {
        private readonly Dictionary<string, (string Name, PrefabAsset? Asset)> _entries = new(StringComparer.OrdinalIgnoreCase);

        public Func<string, (string Name, PrefabAsset? Asset)?>? Loader { get; set; }

        public void Add(string guid, string name, PrefabAsset asset) => _entries[guid] = (name, asset);

        public void Forget(string guid) => _entries.Remove(guid);

        public PrefabAsset? Get(string guid) => Entry(guid)?.Asset;

        public string NameOf(string guid) => Entry(guid)?.Name is { Length: > 0 } name ? name : guid;

        private (string Name, PrefabAsset? Asset)? Entry(string guid)
        {
            if (guid.Length == 0)
                return null;
            if (_entries.TryGetValue(guid, out (string Name, PrefabAsset? Asset) entry))
                return entry;
            if (Loader?.Invoke(guid) is { } loaded)
            {
                _entries[guid] = loaded;
                return loaded;
            }
            return null;
        }
    }

    // Builds a prefab's actor tree with every layer applied: the base chain of a variant, nested instances and their
    // Nested overrides, then the placed instance's overrides. Cycles, missing prefabs and chains deeper than
    // PrefabAsset.MaxDepth become placeholder actors, so a resolve always finishes.
    public static class PrefabResolver
    {
        // A field's value by field path ("Health", "Offset.y", "data[0].Material"), or null when it doesn't exist.
        public static JsonNode? GetField(SceneComponentAsset component, string field) => Context.FieldValue(component, field, out _, out _);

        public static bool HasField(SceneComponentAsset component, string field)
        {
            Context.FieldValue(component, field, out JsonObject? owner, out _);
            return owner is not null;
        }

        public static bool SetField(SceneComponentAsset component, string field, JsonNode? value)
        {
            Context.FieldValue(component, field, out JsonObject? owner, out string? leaf);
            if (owner is null || leaf is null)
                return false;
            owner[leaf] = value?.DeepClone();
            return true;
        }

        public static PrefabResolved Resolve(string guid, PrefabLibrary library, IReadOnlyList<PrefabOverride>? instanceOverrides = null)
        {
            PrefabAsset? asset = library.Get(guid);
            if (asset is null)
            {
                PrefabResolved missing = new() { Guid = guid };
                Context context = new(missing, library);
                missing.Root = context.AddPlaceholder(string.Empty, "!" + guid, string.Empty, PrefabPlaceholder.Missing, guid, PrefabLayer.Base, string.Empty);
                return missing;
            }
            return Resolve(asset, guid, library, instanceOverrides);
        }

        public static PrefabResolved Resolve(PrefabAsset asset, string guid, PrefabLibrary library, IReadOnlyList<PrefabOverride>? instanceOverrides = null)
        {
            PrefabResolved result = new() { Guid = guid };
            Context context = new(result, library);
            context.Stack.Add(guid);
            result.Root = context.Expand(asset, guid, string.Empty, 0);
            if (instanceOverrides is not null)
                context.Apply(instanceOverrides, string.Empty, PrefabLayer.Instance, string.Empty, result.Root, 0);
            result.SortParentsFirst();
            return result;
        }

        private sealed class Context
        {
            public readonly PrefabResolved Result;
            public readonly PrefabLibrary Library;
            public readonly List<string> Stack = new();
            private readonly List<string> _placeholderPrefixes = new();

            public Context(PrefabResolved result, PrefabLibrary library)
            {
                Result = result;
                Library = library;
            }

            public string Expand(PrefabAsset asset, string guid, string prefix, int depth)
            {
                string instance = prefix.TrimEnd('/');
                string root;
                if (asset.IsVariant)
                {
                    root = Enter(asset.Base, prefix, depth, string.Empty, PrefabLayer.Base, guid, out PrefabAsset? baseAsset);
                    if (baseAsset is not null)
                    {
                        root = Expand(baseAsset, asset.Base, prefix, depth + 1);
                        Stack.RemoveAt(Stack.Count - 1);
                    }
                    foreach (SceneActorAsset actor in Ordered(asset.Actors))
                        AddContentActor(actor, prefix, instance, PrefabLayer.Variant, guid, requireParent: true);
                    foreach (PrefabInstanceAsset nested in asset.Instances)
                        AddInstance(nested, nested.Parent, prefix, PrefabLayer.Variant, guid, depth);
                    Apply(asset.Overrides, prefix, PrefabLayer.Variant, guid, root, depth);
                }
                else
                {
                    foreach (SceneActorAsset actor in Ordered(asset.Actors))
                        AddContentActor(actor, prefix, instance, PrefabLayer.Base, guid, requireParent: false);
                    root = prefix + asset.Root;
                    if (Result.Find(root) is null)
                    {
                        Result.Errors.Add($"{Library.NameOf(guid)} has no root actor");
                        root = AddPlaceholder(prefix, prefix + "!" + guid, string.Empty, PrefabPlaceholder.Missing, guid, PrefabLayer.Base, guid);
                    }
                    foreach (PrefabInstanceAsset nested in asset.Instances)
                        AddInstance(nested, nested.Parent, prefix, PrefabLayer.Base, guid, depth);
                }
                Result.Parameters.AddRange(asset.Parameters.Select(p => p.Prefixed(prefix)));
                Result.Locked.AddRange(asset.Locked.Select(p => p.Prefixed(prefix)));
                return root;
            }

            // Pushes a referenced prefab when it can be expanded, else adds a placeholder actor and returns its path.
            private string Enter(string guid, string prefix, int depth, string parent, PrefabLayer layer, string owner, out PrefabAsset? asset)
            {
                asset = null;
                string path = prefix.Length > 0 ? prefix.TrimEnd('/') : "!" + guid;
                string name = Library.NameOf(guid);
                if (Stack.Contains(guid, StringComparer.OrdinalIgnoreCase))
                {
                    List<string> loop = Stack.SkipWhile(g => !string.Equals(g, guid, StringComparison.OrdinalIgnoreCase)).Append(guid).ToList();
                    Result.Errors.Add("Cycle: " + string.Join(" -> ", loop.Select(Library.NameOf)));
                    return AddPlaceholder(prefix, path, parent, PrefabPlaceholder.Cycle, guid, layer, owner);
                }
                if (depth + 1 > PrefabAsset.MaxDepth)
                {
                    Result.Errors.Add($"Too deep: {name} is more than {PrefabAsset.MaxDepth} levels down");
                    return AddPlaceholder(prefix, path, parent, PrefabPlaceholder.TooDeep, guid, layer, owner);
                }
                asset = Library.Get(guid);
                if (asset is null)
                {
                    Result.Errors.Add($"Missing prefab: {name}");
                    return AddPlaceholder(prefix, path, parent, PrefabPlaceholder.Missing, guid, layer, owner);
                }
                Stack.Add(guid);
                return path;
            }

            public string AddPlaceholder(string prefix, string path, string parent, PrefabPlaceholder kind, string guid, PrefabLayer layer, string owner)
            {
                string label = kind switch
                {
                    PrefabPlaceholder.Cycle => "Cycle: ",
                    PrefabPlaceholder.TooDeep => "Too deep: ",
                    _ => "Missing prefab: ",
                };
                PrefabResolvedActor actor = new()
                {
                    Path = path,
                    Actor = new SceneActorAsset { Id = path, Name = label + Library.NameOf(guid), Parent = parent },
                    Layer = layer,
                    Prefab = owner,
                    Instance = PrefixOf(path),
                    Placeholder = kind,
                    PlaceholderPrefab = guid,
                };
                Result.Index(actor);
                if (prefix.Length > 0)
                    _placeholderPrefixes.Add(prefix);
                return path;
            }

            private static string PrefixOf(string path)
            {
                int slash = path.LastIndexOf('/');
                return slash < 0 ? string.Empty : path[..slash];
            }

            private static IEnumerable<SceneActorAsset> Ordered(List<SceneActorAsset> actors)
            {
                HashSet<string> local = new(actors.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
                HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase);
                List<SceneActorAsset> ordered = new();
                bool progress = true;
                while (progress && ordered.Count < actors.Count)
                {
                    progress = false;
                    foreach (SceneActorAsset actor in actors)
                    {
                        if (placed.Contains(actor.Id) || (local.Contains(actor.Parent) && !placed.Contains(actor.Parent)))
                            continue;
                        ordered.Add(actor);
                        placed.Add(actor.Id);
                        progress = true;
                    }
                }
                return ordered;
            }

            private void AddContentActor(SceneActorAsset source, string prefix, string instance, PrefabLayer layer, string guid, bool requireParent)
            {
                string path = prefix + source.Id;
                string parent = source.Parent.Length > 0 ? prefix + source.Parent : string.Empty;
                if (Result.Find(path) is not null)
                {
                    Result.Errors.Add($"Actor path {path} is used twice");
                    return;
                }
                if ((requireParent || parent.Length > 0) && Live(parent) is null)
                {
                    Result.Errors.Add($"Actor \"{source.Name}\" of {Library.NameOf(guid)} names a missing parent");
                    return;
                }
                AddActor(source, path, parent, instance, layer, guid);
            }

            private PrefabResolvedActor AddActor(SceneActorAsset source, string path, string parent, string instance, PrefabLayer layer, string guid)
            {
                SceneActorAsset copy = source.Clone();
                copy.Id = path;
                copy.Parent = parent;
                copy.Extra.Remove(PrefabLink.Key);
                PrefabResolvedActor actor = new() { Path = path, Actor = copy, Layer = layer, Prefab = guid, Instance = instance };
                foreach (SceneComponentAsset component in copy.Components)
                    actor.ComponentOrigins[component.Id] = (layer, guid);
                Result.Index(actor);
                return actor;
            }

            private void AddInstance(PrefabInstanceAsset nested, string parentId, string prefix, PrefabLayer layer, string owner, int depth)
            {
                string parent = prefix + parentId;
                if (Live(parent) is null)
                {
                    Result.Errors.Add($"Nested instance \"{NestedName(nested)}\" of {Library.NameOf(owner)} names a missing parent");
                    return;
                }
                string nestedPrefix = prefix + nested.Id + "/";
                string root = Enter(nested.Prefab, nestedPrefix, depth, parent, layer, owner, out PrefabAsset? asset);
                if (asset is null)
                    return;
                root = Expand(asset, nested.Prefab, nestedPrefix, depth + 1);
                Stack.RemoveAt(Stack.Count - 1);
                if (Result.Find(root) is PrefabResolvedActor rootActor)
                {
                    rootActor.Actor.Parent = parent;
                    if (nested.Name.Length > 0)
                        rootActor.Actor.Name = nested.Name;
                    if (!nested.Active)
                        rootActor.Actor.Active = false;
                    if (nested.HasTransform)
                    {
                        rootActor.Actor.HasTransform = true;
                        rootActor.Actor.Position = (float[])nested.Position.Clone();
                        rootActor.Actor.Rotation = (float[])nested.Rotation.Clone();
                        rootActor.Actor.Scale = (float[])nested.Scale.Clone();
                    }
                }
                Apply(nested.Overrides, nestedPrefix, PrefabLayer.Nested, owner, root, depth);
            }

            private string NestedName(PrefabInstanceAsset nested) => nested.Name.Length > 0 ? nested.Name : Library.NameOf(nested.Prefab);

            private PrefabResolvedActor? Live(string path) => Result.Find(path) is PrefabResolvedActor actor && !actor.Removed ? actor : null;

            private bool UnderPlaceholder(string path) =>
                _placeholderPrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));

            private bool IsUnder(string path, string ancestor)
            {
                for (PrefabResolvedActor? actor = Result.Find(path); actor is not null; actor = Result.Find(actor.Parent))
                {
                    if (string.Equals(actor.Path, ancestor, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (actor.Parent.Length == 0)
                        break;
                }
                return false;
            }

            public void Apply(IEnumerable<PrefabOverride> overrides, string prefix, PrefabLayer layer, string prefab, string root, int depth)
            {
                foreach (PrefabOverride entry in overrides)
                {
                    PrefabAppliedOverride applied = new(entry, layer, prefab, prefix);
                    string target = prefix + entry.Target;
                    string parent = prefix + entry.Parent;
                    if ((entry.Target.Length > 0 && UnderPlaceholder(target)) || (entry.Parent.Length > 0 && UnderPlaceholder(parent)))
                        continue;
                    if (entry.Target.Length > 0 && Result.Find(target) is { Removed: true })
                        continue;
                    string reason = entry.Op switch
                    {
                        PrefabOps.Set => ApplySet(entry, target, layer, prefab),
                        PrefabOps.Add => ApplyAdd(entry, target, layer, prefab),
                        PrefabOps.Remove => ApplyRemove(entry, target),
                        PrefabOps.AddActor => ApplyAddActor(entry, prefix, parent, layer, prefab),
                        PrefabOps.RemoveActor => ApplyRemoveActor(target, root, layer),
                        PrefabOps.AddInstance => ApplyAddInstance(entry, prefix, parent, layer, prefab, depth),
                        PrefabOps.Rename => Live(target) is PrefabResolvedActor renamed ? Done(() => renamed.Actor.Name = entry.Name) : "missing actor",
                        PrefabOps.Active or PrefabOps.Trait or PrefabOps.Layer =>
                            Live(target) is not PrefabResolvedActor toggled ? "missing actor" : PrefabOverride.ApplyState(toggled.Actor, entry) ? string.Empty : "unknown trait or layer",
                        PrefabOps.Reparent => ApplyReparent(entry, target, parent, root),
                        PrefabOps.Order => ApplyOrder(entry, target),
                        _ => $"unknown op \"{entry.Op}\"",
                    };
                    if (reason.Length == 0)
                        Result.Applied.Add(applied);
                    else if (reason.StartsWith('!'))
                        Result.Refused.Add(applied with { Reason = reason[1..] });
                    else
                        Result.Orphaned.Add(applied with { Reason = reason });
                }
            }

            private static string Done(Action action)
            {
                action();
                return string.Empty;
            }

            private string ApplySet(PrefabOverride entry, string target, PrefabLayer layer, string prefab)
            {
                if (Live(target) is not PrefabResolvedActor actor)
                    return "missing actor";
                if (string.Equals(entry.Component, PrefabResolved.TransformComponent, StringComparison.OrdinalIgnoreCase))
                    return ApplyTransform(entry, actor, target, layer, prefab);
                if (actor.Component(entry.Component) is not SceneComponentAsset component)
                    return actor.RemovedComponents.Any(c => string.Equals(c.Id, entry.Component, StringComparison.OrdinalIgnoreCase)) ? string.Empty : "missing component";
                if (entry.Field == $"data[0].{SceneAsset.ColliderLayerField}" && ActorTree.IsCollider(component.Type, out _))
                {
                    if (ActorTree.SavedLayer(entry.Value) is uint former && SceneAsset.DecidesLayer(actor.Actor, component))
                        actor.Actor.Layer = former;
                    return string.Empty;
                }
                string head = PrefabResolved.SplitData(entry.Field, out int element, out string inner) ? $"data[{element}].{inner.Split('.')[0]}" : entry.Field.Split('.')[0];
                string key = PrefabResolved.FieldKey(target, component.Id, entry.Field);
                if (Result.IsLocked(target, component.Id, head) || Result.IsLocked(target, component.Id, entry.Field))
                    return "!locked";
                JsonNode? current = FieldValue(component, entry.Field, out JsonObject? owner, out string? leaf);
                if (owner is null || leaf is null)
                    return "missing field";
                if (!Result.Chains.TryGetValue(key, out List<PrefabFieldValue>? chain))
                {
                    (PrefabLayer origin, string originPrefab) = actor.ComponentOrigins.TryGetValue(component.Id, out var found) ? found : (actor.Layer, actor.Prefab);
                    chain = new List<PrefabFieldValue> { new(origin, originPrefab, current?.DeepClone()) };
                    Result.Chains[key] = chain;
                }
                owner[leaf] = entry.Value?.DeepClone();
                chain.Add(new PrefabFieldValue(layer, prefab, entry.Value?.DeepClone()));
                return string.Empty;
            }

            private string ApplyTransform(PrefabOverride entry, PrefabResolvedActor actor, string target, PrefabLayer layer, string prefab)
            {
                if (Result.IsLocked(target, PrefabResolved.TransformComponent, entry.Field))
                    return "!locked";
                float[]? current = entry.Field switch
                {
                    "position" => actor.Actor.Position,
                    "rotation" => actor.Actor.Rotation,
                    "scale" => actor.Actor.Scale,
                    _ => null,
                };
                if (current is null || entry.Value is not JsonArray)
                    return "missing field";
                string key = PrefabResolved.FieldKey(target, PrefabResolved.TransformComponent, entry.Field);
                if (!Result.Chains.TryGetValue(key, out List<PrefabFieldValue>? chain))
                {
                    JsonNode? before = actor.Actor.HasTransform ? new JsonArray(current.Select(v => JSONNumber.Write(v)).ToArray()) : null;
                    chain = new List<PrefabFieldValue> { new(actor.Layer, actor.Prefab, before) };
                    Result.Chains[key] = chain;
                }
                float[] value = PrefabJSON.Floats(entry.Value, current);
                switch (entry.Field)
                {
                    case "position": actor.Actor.Position = value; break;
                    case "rotation": actor.Actor.Rotation = value; break;
                    default: actor.Actor.Scale = value; break;
                }
                actor.Actor.HasTransform = true;
                chain.Add(new PrefabFieldValue(layer, prefab, entry.Value.DeepClone()));
                return string.Empty;
            }

            // The value at a field path: "Health" is the capture entry itself, "Offset.y" walks into the entry's value,
            // and "data[2].Material" starts at the component's third data element.
            internal static JsonNode? FieldValue(SceneComponentAsset component, string path, out JsonObject? owner, out string? leaf)
            {
                JsonObject fields = component.Fields;
                owner = null;
                leaf = null;
                if (PrefabResolved.SplitData(path, out int index, out string rest))
                {
                    if (index < 0 || index >= component.Data.Count || rest.Length == 0)
                        return null;
                    fields = component.Data[index];
                    path = rest;
                }
                string[] parts = path.Split('.');
                if (!fields.ContainsKey(parts[0]) && parts.Length > 1)
                    return null;
                owner = fields;
                leaf = parts[0];
                if (parts.Length == 1)
                    return fields[leaf];
                JsonNode? node = fields[parts[0]]?["value"];
                for (int i = 1; i < parts.Length; i++)
                {
                    if (node is not JsonObject json || !json.ContainsKey(parts[i]))
                    {
                        owner = null;
                        leaf = null;
                        return null;
                    }
                    owner = json;
                    leaf = parts[i];
                    node = json[parts[i]];
                }
                return node;
            }

            private string ApplyAdd(PrefabOverride entry, string target, PrefabLayer layer, string prefab)
            {
                if (Live(target) is not PrefabResolvedActor actor)
                    return "missing actor";
                if (entry.NewComponent is null)
                    return "no component";
                if (actor.Component(entry.NewComponent.Id) is not null)
                    return "the component is already there";
                SceneComponentAsset added = entry.NewComponent.Clone();
                if (SceneAsset.TakeColliderLayer(added) is uint former && SceneAsset.DecidesLayer(actor.Actor, added))
                    actor.Actor.Layer = former;
                actor.Actor.Components.Add(added);
                actor.ComponentOrigins[entry.NewComponent.Id] = (layer, prefab);
                return string.Empty;
            }

            private string ApplyRemove(PrefabOverride entry, string target)
            {
                if (Live(target) is not PrefabResolvedActor actor)
                    return "missing actor";
                if (actor.Component(entry.Component) is not SceneComponentAsset component)
                    return "missing component";
                actor.Actor.Components.Remove(component);
                actor.RemovedComponents.Add(component);
                return string.Empty;
            }

            private string ApplyAddActor(PrefabOverride entry, string prefix, string parent, PrefabLayer layer, string prefab)
            {
                if (entry.Actor is null || !AssetMeta.IsValidGuid(entry.Actor.Id))
                    return "no actor";
                if (Live(parent) is null)
                    return "missing parent";
                string path = prefix + entry.Actor.Id;
                if (Result.Find(path) is not null)
                    return "the actor is already there";
                AddActor(entry.Actor, path, parent, prefix.TrimEnd('/'), layer, prefab);
                return string.Empty;
            }

            private string ApplyRemoveActor(string target, string root, PrefabLayer layer)
            {
                if (Live(target) is null)
                    return "missing actor";
                if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
                    return "!the root can't be removed";
                foreach (PrefabResolvedActor actor in Result.Actors)
                    if (!actor.Removed && IsUnder(actor.Path, target))
                    {
                        actor.Removed = true;
                        actor.RemovedBy = layer;
                    }
                return string.Empty;
            }

            private string ApplyAddInstance(PrefabOverride entry, string prefix, string parent, PrefabLayer layer, string prefab, int depth)
            {
                if (entry.Instance is null || !AssetMeta.IsValidGuid(entry.Instance.Id))
                    return "no instance";
                if (Live(parent) is null)
                    return "missing parent";
                if (Result.Find(prefix + entry.Instance.Id) is not null || Result.Actors.Any(a => a.Path.StartsWith(prefix + entry.Instance.Id + "/", StringComparison.OrdinalIgnoreCase)))
                    return "the instance is already there";
                AddInstance(entry.Instance, entry.Parent, prefix, layer, prefab, depth);
                return string.Empty;
            }

            private string ApplyReparent(PrefabOverride entry, string target, string parent, string root)
            {
                if (Live(target) is not PrefabResolvedActor actor)
                    return "missing actor";
                if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase))
                    return "!the root can't be moved";
                if (Live(parent) is null)
                    return "missing parent";
                if (IsUnder(parent, target))
                    return "!an actor can't move under itself";
                actor.Actor.Parent = parent;
                if (entry.Order is int order)
                    actor.Actor.Order = order;
                return string.Empty;
            }

            private string ApplyOrder(PrefabOverride entry, string target)
            {
                if (Live(target) is not PrefabResolvedActor actor)
                    return "missing actor";
                List<SceneComponentAsset> components = actor.Actor.Components;
                List<SceneComponentAsset> sorted = entry.Components
                    .Select(id => components.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
                    .OfType<SceneComponentAsset>()
                    .Distinct()
                    .ToList();
                sorted.AddRange(components.Where(c => !sorted.Contains(c)));
                components.Clear();
                components.AddRange(sorted);
                return string.Empty;
            }
        }
    }

    // The prefab dependency graph: an edge from a prefab to its base and to every prefab it nests. Used to refuse a
    // change that would close a loop (CanContain) and to fail every prefab in a loop on build (Cycles, Tarjan's SCC).
    public sealed class PrefabGraph
    {
        private readonly Dictionary<string, HashSet<string>> _edges = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<string> Prefabs => _edges.Keys;

        public void Set(string guid, IEnumerable<string> dependencies) =>
            _edges[guid] = new HashSet<string>(dependencies.Where(d => d.Length > 0), StringComparer.OrdinalIgnoreCase);

        public void Set(string guid, PrefabAsset asset) => Set(guid, asset.Dependencies());

        public void Remove(string guid) => _edges.Remove(guid);

        public void Clear() => _edges.Clear();

        public IReadOnlyCollection<string> DependenciesOf(string guid) =>
            _edges.TryGetValue(guid, out HashSet<string>? edges) ? edges : (IReadOnlyCollection<string>)Array.Empty<string>();

        // True when from is to or contains it through any chain.
        public bool Reaches(string from, string to)
        {
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                return true;
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { from };
            Queue<string> open = new();
            open.Enqueue(from);
            while (open.Count > 0)
                foreach (string next in DependenciesOf(open.Dequeue()))
                {
                    if (string.Equals(next, to, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (seen.Add(next))
                        open.Enqueue(next);
                }
            return false;
        }

        // The longest chain of edges below a prefab; int.MaxValue when it reaches a loop.
        public int Depth(string guid) => Longest(guid, g => DependenciesOf(g), new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

        // The longest chain of edges above a prefab (prefabs containing it); int.MaxValue when it reaches a loop.
        public int Height(string guid)
        {
            Dictionary<string, List<string>> reverse = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string from, HashSet<string> edges) in _edges)
                foreach (string to in edges)
                {
                    if (!reverse.TryGetValue(to, out List<string>? list))
                        reverse[to] = list = new List<string>();
                    list.Add(from);
                }
            return Longest(guid, g => reverse.TryGetValue(g, out List<string>? list) ? list : (IEnumerable<string>)Array.Empty<string>(), new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        }

        private static int Longest(string guid, Func<string, IEnumerable<string>> next, Dictionary<string, int> memo)
        {
            if (memo.TryGetValue(guid, out int known))
                return known;
            memo[guid] = int.MaxValue;
            int longest = 0;
            foreach (string child in next(guid))
            {
                int below = Longest(child, next, memo);
                longest = below == int.MaxValue ? int.MaxValue : Math.Max(longest, below + 1);
                if (longest == int.MaxValue)
                    break;
            }
            memo[guid] = longest;
            return longest;
        }

        // Null when owner may contain added (as a nested instance or as its base), else why not.
        public string? CanContain(string owner, string added, Func<string, string>? nameOf = null)
        {
            nameOf ??= g => g;
            if (string.Equals(owner, added, StringComparison.OrdinalIgnoreCase))
                return $"{nameOf(owner)} can't contain itself";
            if (Reaches(added, owner))
                return $"{nameOf(added)} already contains {nameOf(owner)}";
            int above = Height(owner);
            int below = Depth(added);
            if (above == int.MaxValue || below == int.MaxValue)
                return $"{nameOf(owner)} or {nameOf(added)} is part of a loop";
            if (above + 1 + below > PrefabAsset.MaxDepth)
                return $"The chain would be {above + 1 + below} levels deep (at most {PrefabAsset.MaxDepth})";
            return null;
        }

        // Every loop: the strongly connected components with more than one prefab, or one prefab that contains itself.
        public List<List<string>> Cycles()
        {
            List<List<string>> cycles = new();
            Dictionary<string, int> index = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, int> low = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> onStack = new(StringComparer.OrdinalIgnoreCase);
            Stack<string> stack = new();
            int counter = 0;

            void Connect(string node)
            {
                index[node] = low[node] = counter++;
                stack.Push(node);
                onStack.Add(node);
                foreach (string next in DependenciesOf(node))
                {
                    if (!index.ContainsKey(next))
                    {
                        Connect(next);
                        low[node] = Math.Min(low[node], low[next]);
                    }
                    else if (onStack.Contains(next))
                    {
                        low[node] = Math.Min(low[node], index[next]);
                    }
                }
                if (low[node] != index[node])
                    return;
                List<string> component = new();
                string member;
                do
                {
                    member = stack.Pop();
                    onStack.Remove(member);
                    component.Add(member);
                }
                while (!string.Equals(member, node, StringComparison.OrdinalIgnoreCase));
                if (component.Count > 1 || DependenciesOf(node).Contains(node, StringComparer.OrdinalIgnoreCase))
                {
                    component.Reverse();
                    cycles.Add(component);
                }
            }

            foreach (string node in _edges.Keys.ToList())
                if (!index.ContainsKey(node))
                    Connect(node);
            return cycles;
        }

        // Every prefab in a loop.
        public HashSet<string> InCycles() => new(Cycles().SelectMany(c => c), StringComparer.OrdinalIgnoreCase);

        // One loop through guid, starting and ending with it (shortest first), or null.
        public List<string>? LoopThrough(string guid)
        {
            Dictionary<string, string> from = new(StringComparer.OrdinalIgnoreCase);
            Queue<string> open = new();
            foreach (string next in DependenciesOf(guid))
            {
                if (string.Equals(next, guid, StringComparison.OrdinalIgnoreCase))
                    return new List<string> { guid, guid };
                if (from.TryAdd(next, guid))
                    open.Enqueue(next);
            }
            while (open.Count > 0)
            {
                string node = open.Dequeue();
                foreach (string next in DependenciesOf(node))
                {
                    if (string.Equals(next, guid, StringComparison.OrdinalIgnoreCase))
                    {
                        List<string> loop = new() { guid, node };
                        for (string step = node; !string.Equals(from[step], guid, StringComparison.OrdinalIgnoreCase); step = from[step])
                            loop.Add(from[step]);
                        loop.Add(guid);
                        loop.Reverse(1, loop.Count - 2);
                        return loop;
                    }
                    if (!string.Equals(next, guid, StringComparison.OrdinalIgnoreCase) && from.TryAdd(next, node))
                        open.Enqueue(next);
                }
            }
            return null;
        }

        public static string LoopText(IEnumerable<string> loop, Func<string, string>? nameOf = null) =>
            string.Join(" -> ", loop.Select(nameOf ?? (g => g)));
    }
}
