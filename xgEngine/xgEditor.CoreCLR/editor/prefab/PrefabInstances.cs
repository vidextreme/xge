// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // One placed prefab: a scene member (the root) that carries the link, plus the live actors built from the resolved
    // prefab (members, also scene members with ids derived from the instance and the actor path). Overrides are found by
    // comparing the live actors with the prefab (Capture), never recorded as edits happen.
    public sealed class PrefabInstance
    {
        internal PrefabInstance(EditorScene scene, ActorID root, string guid)
        {
            Scene = scene;
            Root = root;
            Guid = guid;
        }

        public EditorScene Scene { get; }
        public ActorID Root { get; }
        public string Guid { get; internal set; }
        public List<PrefabOverride> Overrides { get; } = new();
        // The prefab with only the structural overrides (added nested instances): what Capture compares the actors with.
        public PrefabResolved Baseline { get; internal set; } = new();
        // The prefab with every override: layers and value chains for the Inspector and the Hierarchy.
        public PrefabResolved Current { get; internal set; } = new();
        // Every prefab GUID the instance is built from (its prefab, bases, nested prefabs).
        public HashSet<string> Uses { get; } = new(StringComparer.OrdinalIgnoreCase);
        // Changes whenever the overrides or the resolve change.
        public int Version { get; internal set; }

        internal readonly Dictionary<string, ActorID> Actors = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<ulong, string> Paths = new();
        internal JsonObject Members = new();
        internal string LastCapture = string.Empty;

        public string Name => PrefabCache.NameOf(Guid);
        public string SceneId => Scene.IdOf(Root) ?? string.Empty;
        public string RootPath => Current.Root;
        public bool IsBroken => Current.RootActor is not { Placeholder: PrefabPlaceholder.None };

        public string? PathOf(ActorID actor) => Paths.TryGetValue(actor.Value, out string? path) ? path : null;

        public ActorID ActorAt(string path) => Actors.TryGetValue(path, out ActorID id) ? id : default;

        public PrefabResolvedActor? Resolved(ActorID actor) => PathOf(actor) is string path ? Current.Find(path) : null;

        // The overrides that change an actor (its path, or under a nested instance: targets on that path).
        public IEnumerable<PrefabOverride> OverridesOf(string path) => Overrides.Where(o =>
            string.Equals(o.Target, path, StringComparison.OrdinalIgnoreCase)
            || (o.Op is PrefabOps.AddActor or PrefabOps.AddInstance && o.Actor?.Id is string id && string.Equals(id, path, StringComparison.OrdinalIgnoreCase)));
    }

    // The prefab instances of the open scenes: placing, loading and saving them, keeping them in step with their prefabs,
    // and revert, apply and unpack.
    public static class PrefabInstances
    {
        private const int CaptureFrames = 15;

        private static readonly Dictionary<ulong, PrefabInstance> _instances = new();
        private static int _frames;

        public static IEnumerable<PrefabInstance> All => _instances.Values;
        // Changes whenever an instance is added, removed or changes.
        public static int Version { get; private set; }

        public static PrefabInstance? OfRoot(ActorID actor) => _instances.TryGetValue(actor.Value, out PrefabInstance? instance) ? instance : null;

        public static bool IsRoot(ActorID actor) => _instances.ContainsKey(actor.Value);

        // The innermost instance an actor belongs to (as its root or below it), or null.
        public static PrefabInstance? Of(ActorID actor)
        {
            ActorID? current = actor;
            for (int guard = 0; guard < 4096 && current is { } a && a.Value != 0; guard++, current = ActorTree.GetParent(a))
                if (_instances.TryGetValue(a.Value, out PrefabInstance? instance))
                    return instance;
            return null;
        }

        // The instance an actor is a member of (not its root), or null.
        public static PrefabInstance? MemberOf(ActorID actor) => Of(actor) is { } instance && instance.Root.Value != actor.Value ? instance : null;

        public static void Update()
        {
            _frames++;
            PrefabCache.Update();
            if (_frames % 30 == 0)
                PrefabCache.CheckProject();
            foreach (PrefabInstance instance in _instances.Values.ToList())
                if (!ActorRegistry.TryGet(instance.Root, out _) || SceneManager.SceneOf(instance.Root) != instance.Scene)
                    Drop(instance);
            if (_frames % CaptureFrames == 0 && !PlayMode.IsActive && Of(Selection.ActiveActor) is { } selected)
                Capture(selected);
        }

        private static void Drop(PrefabInstance instance)
        {
            _instances.Remove(instance.Root.Value);
            Mark(instance.Root, false);
            Version++;
        }

        private static void Mark(ActorID root, bool on) => ActorTree.SetTraits(root, NodeTraits.Prefab, on ? NodeTraits.Prefab : NodeTraits.None);

        public static void Forget(EditorScene scene)
        {
            foreach (PrefabInstance instance in _instances.Values.Where(i => i.Scene == scene).ToList())
                Drop(instance);
        }

        // ------------------------------------------------------------
        // Place, load, save
        // ------------------------------------------------------------

        // Why a prefab can't go to place (a loop with the instance it would sit in), or null.
        public static string? PlaceBlockedReason(string guid, ActorPlace place)
        {
            if (PrefabCache.Get(guid) is null)
                return $"{PrefabCache.NameOf(guid)} can't be read";
            if (place.Parent is { } parent && Of(parent) is { } outer)
                return PrefabCache.Graph().CanContain(outer.Guid, guid, PrefabCache.NameOf);
            return null;
        }

        public static Actor? Place(string prefabPath, ActorPlace place)
        {
            if (ProjectService.Assets?.GuidOf(prefabPath) is not string guid)
            {
                Debug.LogWarning($"[Prefabs] {prefabPath} has no GUID yet");
                return null;
            }
            if (PlaceBlockedReason(guid, place) is string why)
            {
                Debug.LogWarning($"[Prefabs] Can't place {AssetNames.DisplayName(prefabPath)}: {why}");
                return null;
            }
            Actor? root = SceneManager.CreateActor(AssetNames.DisplayName(prefabPath), place);
            if (root is null || SceneManager.SceneOf(root.ID) is not { } scene)
                return null;
            PrefabInstance instance = Attach(scene, root.ID, guid, Array.Empty<PrefabOverride>(), new JsonObject());
            if (instance.Current.RootActor is { Actor.HasTransform: true } source)
            {
                Transform transform = root.AddTransform();
                TransformData local = TransformData.Identity;
                local.RotationX = source.Actor.Rotation[0];
                local.RotationY = source.Actor.Rotation[1];
                local.RotationZ = source.Actor.Rotation[2];
                local.RotationW = source.Actor.Rotation[3];
                local.ScaleX = source.Actor.Scale[0];
                local.ScaleY = source.Actor.Scale[1];
                local.ScaleZ = source.Actor.Scale[2];
                transform.Local = local;
            }
            SyncActors(instance, instance.Current, null);
            SyncComponents(instance, instance.Current);
            Capture(instance);
            SceneManager.Touch(scene);
            Debug.Log($"[Prefabs] Placed {instance.Name} in {place.Path}: {instance.Actors.Count} actor(s)");
            return root;
        }

        private static PrefabInstance Attach(EditorScene scene, ActorID root, string guid, IEnumerable<PrefabOverride> overrides, JsonObject members)
        {
            PrefabInstance instance = new(scene, root, guid) { Members = members.DeepClone().AsObject() };
            instance.Overrides.AddRange(overrides.Select(o => o.Clone()));
            _instances[root.Value] = instance;
            Mark(root, true);
            Resolve(instance);
            instance.Actors[instance.Current.Root] = root;
            instance.Paths[root.Value] = instance.Current.Root;
            Version++;
            return instance;
        }

        // Scene load, first pass: the instance's actors (no components yet), registered in created by scene id so the
        // scene's references can find them.
        internal static PrefabInstance LoadActors(EditorScene scene, ActorID root, string rootSceneId, PrefabLink link, Dictionary<string, ActorID> created)
        {
            PrefabInstance instance = Attach(scene, root, link.Guid, link.Overrides, link.Members);
            SyncActors(instance, instance.Current, created);
            if (instance.IsBroken)
                Debug.LogWarning($"[Prefabs] {ActorTree.GetName(root)}: {string.Join("; ", instance.Current.Errors)}");
            return instance;
        }

        // Scene load, second pass: components and values. Returns how many components were added.
        internal static int LoadComponents(PrefabInstance instance, Dictionary<string, ActorID> created)
        {
            int added = SyncComponents(instance, instance.Current, created);
            instance.LastCapture = OverridesText(instance.Overrides);
            return added;
        }

        // Writes the instance into its root's scene entry: the link with the current overrides and the members' editor
        // state; the root's own components belong to the prefab.
        internal static void WriteLink(PrefabInstance instance, SceneActorAsset saved)
        {
            List<PrefabOverride> overrides = Capture(instance);
            saved.Components.Clear();
            saved.Compositions.Clear();
            saved.Traits = NodeTraits.None;
            saved.Layer = 0;
            PrefabLink link = new() { Guid = instance.Guid, Members = MemberState(instance) };
            link.Overrides.AddRange(overrides);
            link.WriteTo(saved);
        }

        private static JsonObject MemberState(PrefabInstance instance)
        {
            JsonObject members = new();
            foreach ((string path, ActorID actor) in instance.Actors)
            {
                if (actor.Value == instance.Root.Value || !ActorRegistry.TryGet(actor, out _))
                    continue;
                JsonObject state = new();
                if (ActorEditorState.IsHidden(actor))
                    state["hidden"] = true;
                if (ActorEditorState.IsLocked(actor))
                    state["locked"] = true;
                if (ActorEditorState.GetIcon(actor) is { } icon)
                {
                    state["icon"] = icon.Name;
                    if (icon.Color is { Length: > 0 } color)
                        state["iconColor"] = color;
                }
                if (instance.Scene.Order.TryGetValue(actor.Value, out int order))
                    state["order"] = order;
                if (state.Count > 0)
                    members[path] = state;
            }
            return members;
        }

        // A live component's id (bound from the scene's component order when it has none yet).
        public static string? ComponentId(ActorID actor, object component)
        {
            if (ComponentIds.Get(component) is string id)
                return id;
            if (SceneManager.SceneOf(actor) is not { } scene)
                return null;
            List<object> live = SceneManager.ComponentsOf(actor);
            scene.ComponentOrder.TryGetValue(actor.Value, out List<(string Type, string Id)>? known);
            ComponentIds.Bind(live, known);
            return ComponentIds.Get(component);
        }

        // ------------------------------------------------------------
        // Resolve, capture
        // ------------------------------------------------------------
        private static void Resolve(PrefabInstance instance)
        {
            instance.Current = PrefabResolver.Resolve(instance.Guid, PrefabCache.Library, instance.Overrides);
            instance.Baseline = PrefabResolver.Resolve(instance.Guid, PrefabCache.Library, instance.Overrides.Where(o => o.Op == PrefabOps.AddInstance).ToList());
            Normalize(instance.Current);
            Normalize(instance.Baseline);
            instance.Uses.Clear();
            instance.Uses.Add(instance.Guid);
            foreach (PrefabResolvedActor actor in instance.Current.Actors)
            {
                if (actor.Prefab.Length > 0)
                    instance.Uses.Add(actor.Prefab);
                if (actor.PlaceholderPrefab.Length > 0)
                    instance.Uses.Add(actor.PlaceholderPrefab);
            }
            if (PrefabCache.Get(instance.Guid) is PrefabAsset asset)
                foreach (string dependency in asset.Dependencies())
                    instance.Uses.Add(dependency);
            instance.Version++;
            Version++;
        }

        // References inside a prefab hold prefab-local ids; make them full actor paths of the resolved tree.
        internal static void Normalize(PrefabResolved resolved) => PrefabFlatten.Normalize(resolved);

        // Finds the instance's overrides from its live actors and refreshes its resolve when they changed.
        public static List<PrefabOverride> Capture(PrefabInstance instance)
        {
            if (!ActorRegistry.TryGet(instance.Root, out _))
                return instance.Overrides;
            RegisterUnknown(instance);
            List<SceneActorAsset> live = new();
            List<PrefabOverride> nested = new();
            Dictionary<string, string> pathOfSceneId = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong actor, string path) in instance.Paths)
                if (instance.Scene.Members.TryGetValue(actor, out string? sceneId))
                    pathOfSceneId[sceneId] = path;
            Walk(instance, instance.Root, string.Empty, live, nested, pathOfSceneId);
            List<PrefabOverride> overrides = PrefabDiff.Compute(instance.Baseline, live,
                instance.Overrides.Where(o => o.Op == PrefabOps.AddInstance).Concat(Lost(instance).Select(l => l.Override)));
            overrides.AddRange(nested);
            string text = OverridesText(overrides);
            if (text != instance.LastCapture)
            {
                instance.LastCapture = text;
                instance.Overrides.Clear();
                instance.Overrides.AddRange(overrides);
                bool structural = overrides.Any(o => o.Op == PrefabOps.AddInstance) != instance.Baseline.Applied.Any(a => a.Override.Op == PrefabOps.AddInstance);
                Resolve(instance);
                if (structural)
                    RegisterUnknown(instance);
            }
            return instance.Overrides;
        }

        private static string OverridesText(IEnumerable<PrefabOverride> overrides) => PrefabOverride.ListJSON(overrides).ToJsonString();

        private static void Walk(PrefabInstance instance, ActorID actor, string parentPath, List<SceneActorAsset> live, List<PrefabOverride> nested, Dictionary<string, string> pathOfSceneId)
        {
            EditorScene scene = instance.Scene;
            if (actor.Value != instance.Root.Value && _instances.TryGetValue(actor.Value, out PrefabInstance? inner))
            {
                string id = scene.IdOf(actor) ?? SceneAsset.NewActorId();
                PrefabInstanceAsset entry = new() { Id = id, Prefab = inner.Guid, Name = ActorTree.GetName(actor), Active = ActorTree.IsActiveSelf(actor) };
                if (ActorRegistry.TryGet(actor, out Actor? owned) && owned.Transform is Transform transform && transform.IsValid)
                {
                    TransformData local = transform.Local;
                    entry.HasTransform = true;
                    entry.Position = new[] { local.PositionX, local.PositionY, local.PositionZ };
                    entry.Rotation = new[] { local.RotationX, local.RotationY, local.RotationZ, local.RotationW };
                    entry.Scale = new[] { local.ScaleX, local.ScaleY, local.ScaleZ };
                }
                nested.Add(new PrefabOverride { Op = PrefabOps.AddInstance, Parent = parentPath, Instance = entry });
                foreach (PrefabOverride inside in Capture(inner))
                {
                    PrefabOverride copy = inside.Clone();
                    if (copy.Target.Length > 0)
                        copy.Target = id + "/" + copy.Target;
                    if (copy.Parent.Length > 0)
                        copy.Parent = id + "/" + copy.Parent;
                    nested.Add(copy);
                }
                return;
            }
            if (instance.PathOf(actor) is not string path)
                return;
            SceneActorAsset saved = SceneManager.CaptureActor(scene, actor, scene.IdOf(actor) ?? path, parentPath);
            saved.Id = path;
            saved.Parent = parentPath;
            saved.Group = string.Empty;
            saved.Order = null;
            saved.Hidden = false;
            saved.Locked = false;
            saved.Icon = string.Empty;
            saved.IconColor = string.Empty;
            saved.Extra = new JsonObject();
            foreach (SceneComponentAsset component in saved.Components)
            {
                JsonNode? ToPath(JsonValue value) => value.TryGetValue(out string? sceneId) && pathOfSceneId.TryGetValue(sceneId, out string? target)
                    ? JsonValue.Create(target) : value.DeepClone();
                ActorRef.MapIds(component.Fields, ToPath);
                foreach (JsonObject data in component.Data)
                    ActorRef.MapIds(data, ToPath);
            }
            live.Add(saved);
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                Walk(instance, child, path, live, nested, pathOfSceneId);
        }

        // Gives actors added under the instance (and not part of a nested instance) a path: their scene id.
        private static void RegisterUnknown(PrefabInstance instance)
        {
            List<ActorID> open = new() { instance.Root };
            List<ActorID> children = new();
            while (open.Count > 0)
            {
                ActorID actor = open[^1];
                open.RemoveAt(open.Count - 1);
                children.Clear();
                ActorTree.GetChildren(actor, children);
                foreach (ActorID child in children)
                {
                    if (_instances.ContainsKey(child.Value))
                        continue;
                    if (!instance.Paths.ContainsKey(child.Value) && instance.Scene.IdOf(child) is string sceneId)
                    {
                        instance.Paths[child.Value] = sceneId;
                        instance.Actors[sceneId] = child;
                    }
                    open.Add(child);
                }
            }
            foreach ((string path, ActorID actor) in instance.Actors.ToList())
                if (actor.Value != instance.Root.Value && !ActorRegistry.TryGet(actor, out _))
                {
                    instance.Actors.Remove(path);
                    instance.Paths.Remove(actor.Value);
                }
        }

        // ------------------------------------------------------------
        // Sync: make the live actors match a resolved tree
        // ------------------------------------------------------------
        private static string MemberSceneId(PrefabInstance instance, PrefabResolvedActor actor) =>
            PrefabFlatten.SceneIdOf(instance.SceneId, instance.Current, actor);

        private static void SyncActors(PrefabInstance instance, PrefabResolved target, Dictionary<string, ActorID>? created)
        {
            RegisterUnknown(instance);
            HashSet<string> keep = new(target.Live.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
            foreach ((string path, ActorID actor) in instance.Actors.ToList())
            {
                if (actor.Value == instance.Root.Value || keep.Contains(path))
                    continue;
                if (ActorRegistry.TryGet(actor, out Actor? owned))
                    owned.Destroy();
                instance.Actors.Remove(path);
                instance.Paths.Remove(actor.Value);
            }
            RegisterUnknown(instance);
            foreach (PrefabResolvedActor source in target.Live)
            {
                bool root = string.Equals(source.Path, target.Root, StringComparison.OrdinalIgnoreCase);
                ActorID id;
                if (root)
                {
                    id = instance.Root;
                }
                else if (!instance.Actors.TryGetValue(source.Path, out id) || !ActorRegistry.TryGet(id, out _))
                {
                    Actor actor = Actor.Create(source.Name.Length > 0 ? source.Name : "Actor");
                    id = actor.ID;
                    string sceneId = MemberSceneId(instance, source);
                    instance.Scene.Members[id.Value] = sceneId;
                    if (created is not null)
                        created[sceneId] = id;
                    RestoreMember(instance, id, source);
                }
                instance.Actors[source.Path] = id;
                instance.Paths[id.Value] = source.Path;
                ActorTree.RestoreTraits(id, source.Actor.Traits, source.Actor.Layer);
                if (root || !ActorRegistry.TryGet(id, out Actor? owned))
                    continue;
                ActorID parent = source.Parent.Length > 0 && instance.Actors.TryGetValue(source.Parent, out ActorID found) ? found : instance.Root;
                if (ActorTree.GetParent(id) is not { } current || current.Value != parent.Value)
                    ActorTree.SetParent(id, parent, false);
                if (owned.Name != source.Name && source.Name.Length > 0)
                    owned.Name = source.Name;
                if (ActorTree.IsActiveSelf(id) != source.Actor.Active)
                    ActorTree.SetActive(id, source.Actor.Active);
                if (source.Actor.HasTransform)
                {
                    Transform transform = owned.Transform is Transform existing && existing.IsValid ? existing : owned.AddTransform();
                    TransformData local = transform.Local;
                    TransformData wanted = local;
                    wanted.Position = new Vector3(source.Actor.Position[0], source.Actor.Position[1], source.Actor.Position[2]);
                    wanted.RotationX = source.Actor.Rotation[0];
                    wanted.RotationY = source.Actor.Rotation[1];
                    wanted.RotationZ = source.Actor.Rotation[2];
                    wanted.RotationW = source.Actor.Rotation[3];
                    wanted.ScaleX = source.Actor.Scale[0];
                    wanted.ScaleY = source.Actor.Scale[1];
                    wanted.ScaleZ = source.Actor.Scale[2];
                    if (!SameTransform(local, wanted))
                        transform.Local = wanted;
                }
            }
            ActorEditorState.ContainersChanged();
        }

        private static bool SameTransform(TransformData a, TransformData b)
        {
            static bool Near(float x, float y) => MathF.Abs(x - y) <= 1e-5f;
            return Near(a.PositionX, b.PositionX) && Near(a.PositionY, b.PositionY) && Near(a.PositionZ, b.PositionZ)
                && Near(a.RotationX, b.RotationX) && Near(a.RotationY, b.RotationY) && Near(a.RotationZ, b.RotationZ) && Near(a.RotationW, b.RotationW)
                && Near(a.ScaleX, b.ScaleX) && Near(a.ScaleY, b.ScaleY) && Near(a.ScaleZ, b.ScaleZ);
        }

        // A new member's editor state: the instance's saved state for its path, else the prefab's own flags.
        private static void RestoreMember(PrefabInstance instance, ActorID actor, PrefabResolvedActor source)
        {
            if (instance.Members[source.Path] is JsonObject state)
            {
                ActorEditorState.Restore(actor, state["hidden"]?.GetValue<bool>() == true, state["locked"]?.GetValue<bool>() == true);
                ActorEditorState.RestoreIcon(actor, SceneManager.IconOf(state["icon"]?.GetValue<string>() ?? string.Empty, state["iconColor"]?.GetValue<string>() ?? string.Empty));
                if (state["order"] is JsonValue order && order.TryGetValue(out int value))
                    instance.Scene.Order[actor.Value] = value;
                return;
            }
            ActorEditorState.Restore(actor, source.Actor.Hidden, source.Actor.Locked);
            ActorEditorState.RestoreIcon(actor, SceneManager.IconOf(source.Actor.Icon, source.Actor.IconColor));
            if (source.Actor.Order is int prefabOrder)
                instance.Scene.Order[actor.Value] = prefabOrder;
        }

        // Adds, removes and updates components to match the resolved tree; only differing values are written.
        private static int SyncComponents(PrefabInstance instance, PrefabResolved target, Dictionary<string, ActorID>? created = null)
        {
            Dictionary<string, ulong> bySceneId = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong member, string sceneId) in instance.Scene.Members)
                bySceneId[sceneId] = member;
            if (created is not null)
                foreach ((string sceneId, ActorID actor) in created)
                    bySceneId[sceneId] = actor.Value;
            JsonNode? ToRuntime(JsonValue value)
            {
                if (!value.TryGetValue(out string? text))
                    return value.DeepClone();
                if (instance.Actors.TryGetValue(text, out ActorID member))
                    return JsonValue.Create((ulong)member);
                return bySceneId.TryGetValue(text, out ulong found) ? JsonValue.Create(found) : null;
            }
            int added = 0;
            foreach (PrefabResolvedActor source in target.Live)
            {
                if (source.Placeholder != PrefabPlaceholder.None || !instance.Actors.TryGetValue(source.Path, out ActorID actor) || !ActorRegistry.TryGet(actor, out _))
                    continue;
                List<object> live = SceneManager.ComponentsOf(actor);
                instance.Scene.ComponentOrder.TryGetValue(actor.Value, out List<(string Type, string Id)>? known);
                List<string> ids = ComponentIds.Bind(live, known);
                for (int i = 0; i < live.Count; i++)
                    if (source.Component(ids[i]) is null)
                        ComponentsDriver.Remove(live[i]);
                foreach (SceneComponentAsset wanted in source.Actor.Components)
                {
                    SceneComponentAsset mapped = wanted.Clone();
                    mapped.Type = ComponentTypeKeys.Current(mapped.Type);
                    ActorRef.MapIds(mapped.Fields, ToRuntime);
                    foreach (JsonObject data in mapped.Data)
                        ActorRef.MapIds(data, ToRuntime);
                    int index = ids.FindIndex(id => string.Equals(id, wanted.Id, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        if (SceneManager.AddComponent(actor, mapped) is not null)
                            added++;
                        continue;
                    }
                    object component = live[index];
                    SceneComponentAsset current = SceneManager.CaptureComponent(component, wanted.Id);
                    JsonObject changed = Changed(current.Fields, mapped.Fields);
                    if (changed.Count > 0)
                        foreach (string skipped in ReloadState.ApplyFields(component, changed))
                            Debug.LogWarning($"[Prefabs] {ActorTree.GetName(actor)}: not applied: {skipped}");
                    for (int i = 0; i < Math.Min(mapped.Data.Count, SceneManager.DataCount(component)); i++)
                    {
                        JsonObject data = Changed(i < current.Data.Count ? current.Data[i] : new JsonObject(), mapped.Data[i]);
                        if (data.Count == 0 || SceneManager.GetData(component, i) is not object element)
                            continue;
                        ReloadState.ApplyFields(element, data);
                        SceneManager.SetData(component, i, element);
                    }
                }
                instance.Scene.ComponentOrder[actor.Value] = source.Actor.Components.Select(c => (ComponentTypeKeys.Current(c.Type), c.Id)).ToList();
            }
            return added;
        }

        private static JsonObject Changed(JsonObject current, JsonObject wanted)
        {
            JsonObject changed = new();
            foreach ((string name, JsonNode? value) in wanted)
                if (!JsonNode.DeepEquals(current[name], value))
                    changed[name] = value?.DeepClone();
            return changed;
        }

        private static void Sync(PrefabInstance instance, PrefabResolved target)
        {
            SyncActors(instance, target, null);
            SyncComponents(instance, target);
            SceneManager.Touch(instance.Scene);
        }

        // ------------------------------------------------------------
        // Prefab changes
        // ------------------------------------------------------------

        // Called by PrefabCache when prefab files changed: captures each affected instance against the old prefab, lets
        // forget drop the old prefabs, then rebuilds the instances with their overrides on the new ones.
        internal static void Reload(IReadOnlyCollection<string> guids, Action forget)
        {
            List<PrefabInstance> affected = _instances.Values.Where(i => i.Uses.Overlaps(guids)).ToList();
            foreach (PrefabInstance instance in affected)
                if (!PlayMode.IsActive)
                    Capture(instance);
            forget();
            foreach (PrefabInstance instance in affected)
            {
                Resolve(instance);
                if (PlayMode.IsActive)
                    continue;
                Sync(instance, instance.Current);
                instance.LastCapture = string.Empty;
                Capture(instance);
            }
            Version++;
        }

        // ------------------------------------------------------------
        // Revert, apply, unpack
        // ------------------------------------------------------------
        private static bool Same(PrefabOverride a, PrefabOverride b) => a.ToJSON().ToJsonString() == b.ToJSON().ToJsonString();

        // Drops overrides (all that match) and rebuilds the instance without them.
        public static int Revert(PrefabInstance instance, Func<PrefabOverride, bool> match)
        {
            List<PrefabOverride> overrides = Capture(instance).ToList();
            int removed = overrides.RemoveAll(o => match(o));
            if (removed == 0)
                return 0;
            instance.Overrides.Clear();
            instance.Overrides.AddRange(overrides);
            Resolve(instance);
            Sync(instance, instance.Current);
            instance.LastCapture = string.Empty;
            Capture(instance);
            Debug.Log($"[Prefabs] Reverted {removed} override(s) on {ActorTree.GetName(instance.Root)}");
            return removed;
        }

        public static int Revert(PrefabInstance instance, PrefabOverride entry) => Revert(instance, o => Same(o, entry));

        // This instance's overrides that no longer apply (their target is gone, or the prefab locks it now). Capture
        // keeps them until they are discarded or remapped.
        public static List<PrefabAppliedOverride> Lost(PrefabInstance instance) =>
            instance.Current.Orphaned.Concat(instance.Current.Refused).Where(l => l.Layer == PrefabLayer.Instance && l.Prefix.Length == 0).ToList();

        public static bool IsLost(PrefabInstance instance, PrefabOverride entry) => Lost(instance).Any(l => Same(l.Override, entry));

        // Points a lost override at another target (Remap); returns whether it now applies.
        public static bool Replace(PrefabInstance instance, PrefabOverride entry, PrefabOverride replacement)
        {
            List<PrefabOverride> overrides = Capture(instance).ToList();
            int index = overrides.FindIndex(o => Same(o, entry));
            if (index < 0)
                return false;
            overrides.RemoveAll(o => Same(o, replacement));
            index = overrides.FindIndex(o => Same(o, entry));
            overrides[index] = replacement;
            instance.Overrides.Clear();
            instance.Overrides.AddRange(overrides);
            Resolve(instance);
            Sync(instance, instance.Current);
            instance.LastCapture = string.Empty;
            Capture(instance);
            bool applies = !IsLost(instance, replacement);
            Debug.Log($"[Prefabs] Remapped {PrefabApply.Describe(entry, p => p)} to {replacement.Target}/{replacement.Component}/{replacement.Field} on {ActorTree.GetName(instance.Root)}{(applies ? string.Empty : " (still doesn't apply)")}");
            return applies;
        }

        public static int RevertAll(PrefabInstance instance) => Revert(instance, _ => true);

        // The overrides of one field (a set of it or of a sub-field).
        public static Func<PrefabOverride, bool> FieldMatch(string path, string component, string field) => o =>
            o.Op == PrefabOps.Set && string.Equals(o.Target, path, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Component, component, StringComparison.OrdinalIgnoreCase)
            && (o.Field == field || o.Field.StartsWith(field + ".", StringComparison.Ordinal));

        // The prefabs an override can be applied to, nearest first: the instance's prefab, then its bases.
        public static List<string> ApplyTargets(PrefabInstance instance)
        {
            List<string> chain = new();
            for (string guid = instance.Guid; guid.Length > 0 && chain.Count <= PrefabAsset.MaxDepth && !chain.Contains(guid, StringComparer.OrdinalIgnoreCase);
                guid = PrefabCache.Get(guid)?.Base ?? string.Empty)
                chain.Add(guid);
            return chain;
        }

        // Why an override can't be applied to a prefab of the chain, or null.
        public static string? ApplyBlockedReason(PrefabInstance instance, PrefabOverride entry, string prefabGuid)
        {
            if (PrefabCache.Get(prefabGuid) is not PrefabAsset asset)
                return $"{PrefabCache.NameOf(prefabGuid)} can't be read";
            if (PrefabCache.PathOf(prefabGuid) is not string path || EngineAssets.IsEnginePath(path))
                return $"{PrefabCache.NameOf(prefabGuid)} can't be changed";
            if (entry.Op == PrefabOps.AddInstance && entry.Instance is not null && PrefabCache.Graph().CanContain(prefabGuid, entry.Instance.Prefab, PrefabCache.NameOf) is string loop)
                return loop;
            return PrefabApply.Apply(asset.Clone(), entry);
        }

        // Writes overrides into a prefab of the instance's chain and saves it; the instance (and every other one) picks
        // the change up, so the applied overrides disappear. Returns how many were applied.
        public static int Apply(PrefabInstance instance, IEnumerable<PrefabOverride> overrides, string prefabGuid)
        {
            if (ProjectService.Assets is not { } assets || PrefabCache.Get(prefabGuid) is not PrefabAsset cached || PrefabCache.PathOf(prefabGuid) is not string path)
                return 0;
            PrefabAsset asset = cached.Clone();
            int applied = 0;
            List<string> refused = new();
            foreach (PrefabOverride entry in overrides.ToList())
            {
                if (ApplyBlockedReason(instance, entry, prefabGuid) is string why)
                {
                    refused.Add(why);
                    continue;
                }
                PrefabApply.Apply(asset, entry);
                applied++;
            }
            if (applied == 0)
            {
                if (refused.Count > 0)
                    Debug.LogWarning($"[Prefabs] Nothing applied to {PrefabCache.NameOf(prefabGuid)}: {refused[0]}");
                return 0;
            }
            using IDisposable? entryGroup = AssetUndo.Group($"Apply to {PrefabCache.NameOf(prefabGuid)}");
            if (!AssetUndo.Overwrite("Apply Overrides", path, () => PrefabFiles.Write(asset, path)))
                return 0;
            PrefabCache.Invalidate(prefabGuid);
            Debug.Log($"[Prefabs] Applied {applied} override(s) to {PrefabCache.NameOf(prefabGuid)}{(refused.Count > 0 ? $" ({refused.Count} refused: {refused[0]})" : string.Empty)}");
            return applied;
        }

        // Turns the instance back into plain scene actors (they keep their ids and values).
        public static void Unpack(PrefabInstance instance)
        {
            if (PlayMode.IsActive)
                return;
            Capture(instance);
            Drop(instance);
            SceneManager.Touch(instance.Scene);
            Debug.Log($"[Prefabs] Unpacked {ActorTree.GetName(instance.Root)}");
        }

        // Points the instance at another prefab whose actors have the same paths (a variant made from it, or its base),
        // with the given overrides.
        internal static void Relink(PrefabInstance instance, string guid, IEnumerable<PrefabOverride> overrides)
        {
            instance.Guid = guid;
            instance.Overrides.Clear();
            instance.Overrides.AddRange(overrides.Select(o => o.Clone()));
            Resolve(instance);
            Sync(instance, instance.Current);
            instance.LastCapture = string.Empty;
            Capture(instance);
        }

        // Makes an existing scene actor and its tree an instance of a prefab written from them (Create Prefab): the
        // actors stay; paths are their old scene ids (the prefab's actor ids), nested instances merge in under theirs.
        internal static PrefabInstance Adopt(EditorScene scene, ActorID root, string guid, IReadOnlyDictionary<ulong, string> paths)
        {
            PrefabInstance instance = new(scene, root, guid);
            foreach ((ulong actor, string path) in paths)
            {
                instance.Paths[actor] = path;
                instance.Actors[path] = new ActorID(actor);
            }
            foreach (PrefabInstance inner in _instances.Values.Where(i => paths.ContainsKey(i.Root.Value)).ToList())
                Drop(inner);
            _instances[root.Value] = instance;
            Mark(root, true);
            Resolve(instance);
            foreach ((ulong actor, string path) in paths)
                if (actor != root.Value)
                    scene.Members[actor] = PrefabLink.MemberId(instance.SceneId, path);
            Sync(instance, instance.Current);
            Capture(instance);
            Version++;
            return instance;
        }
    }
}
