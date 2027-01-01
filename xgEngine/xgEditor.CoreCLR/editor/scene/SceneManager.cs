// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The editor's scenes (.xcs). Scenes is a list and an actor belongs to exactly one scene, so several can be loaded
    // side by side (LoadAdditive, Unload); New and Open replace every loaded scene. Only
    // members are saved: actors created into a scene in the editor (Hierarchy create, Create from object) or loaded from
    // its file. Script, test and Composition Actors are never members. Members are created by the editor module; their
    // components are added through the component factories, so the module that defines a type adopts the actor.
    public static partial class SceneManager
    {
        public const string StateFile = "EditorState.json";
        private const long DirtyCheckMilliseconds = 1000;
        private const int OpenDelayFrames = 10;
        private const int SettleLimitFrames = 600;

        private static readonly List<EditorScene> _scenes = new();
        private static readonly Dictionary<(ulong Driver, string Node), SceneCompositionAsset> _pendingOverrides = new();
        private static readonly List<object> _components = new();
        private static readonly List<ActorID> _children = new();
        private static readonly List<ulong> _hidden = new();
        private static readonly List<ulong> _pushedHidden = new();
        private static (ulong Tree, int Flags, int Scenes) _hiddenVersions;
        private static string? _openAfter;
        private static int _frames;
        private static bool _hooked;
        private static long _prunedAt;

        public static IReadOnlyList<EditorScene> Scenes => _scenes;
        public static EditorScene? Active { get; private set; }
        // Raised after a scene was opened, created or saved (path may be null for Untitled).
        public static event Action<EditorScene>? Changed;

        // Called once after the project opened: reopens the last scene (after the scripts load), else an Untitled one.
        public static void Initialize()
        {
            if (!_hooked)
            {
                _hooked = true;
                CompositionComponents.Spawned += OnCompositionSpawned;
                ActorEditorState.Containers = ContainerState;
                ActorBrowser.Current = new EditorActorBrowser();
                Selection.GroupExists = group => Resolve(group) is not null;
                Selection.SceneExists = scene => Resolve(scene) is not null;
                ActorEditorState.Changed += OnEditorStateChanged;
            }
            New();
            if (ProjectService.Assets is not { } assets)
                return;
            string? last = ReadState()?["lastScene"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(last) && File.Exists(assets.FullPath(last)))
                _openAfter = last;
        }

        // Opens a scene a few frames later (after the project's scripts load), replacing the loaded scenes.
        public static void OpenLater(string path) => _openAfter = path;

        public static void Update()
        {
            _frames++;
            UpdateClipboard();
            SyncSelection();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_HIERARCHY_STATE") is { Length: > 0 } stateHook)
            {
                string[] stages = stateHook.Split('|');
                if (_frames % 120 == 0 && _frames / 120 - 1 < stages.Length)
                    HierarchyPanel.StateHook(stages[_frames / 120 - 1]);
                else if (_frames == 140)
                    Debug.Log($"[Debug] Editor hidden: {HiddenCount} actor(s)");
            }
            if (_frames >= OpenDelayFrames)
            if (_openAfter is not null && _frames >= OpenDelayFrames)
            {
                string path = _openAfter;
                _openAfter = null;
                Open(path);
            }
            long now = Environment.TickCount64;
            if (now - _prunedAt >= DirtyCheckMilliseconds)
            {
                _prunedAt = now;
                ActorEditorState.Prune();
            }
            PushHidden();
            PushSettings();
            foreach (EditorScene scene in _scenes)
            {
                if (scene.SettleFrames > 0)
                {
                    scene.SettleFrames++;
                    if (!_pendingOverrides.Keys.Any(k => scene.Contains(new ActorID(k.Driver))) || scene.SettleFrames > SettleLimitFrames)
                    {
                        scene.SettleFrames = 0;
                        scene.Snapshot = scene.Content.Refresh();
                        scene.IsDirty = false;
                    }
                    continue;
                }
                if (PlayMode.IsActive || HoldDirtyCheck)
                    continue;
                scene.Content.Scan();
                if (now - scene.CheckedAt < DirtyCheckMilliseconds)
                    continue;
                scene.CheckedAt = now;
                CheckDirty(scene);
            }
        }

        // The open scene whose pipeline and mood are in use, as the engine picked it (null without one, or while a scene
        // loaded by a game script is).
        public static EditorScene? SettingsInUse => Moods.SceneInUse is uint id and not 0 ? _scenes.FirstOrDefault(s => s.Id == id) : null;

        // Why a scene's settings aren't in use; null when they are.
        public static string? WaitingReason(EditorScene scene)
        {
            if (!scene.Settings.IsUsed)
                return scene.Settings.DispatchGraph.Length > 0 ? null : "This scene sets no pipeline, mood or Dispatch Graph, so it changes nothing.";
            if (SettingsInUse is not { } used)
                return Moods.SceneInUse != 0 ? "Waiting: a scene loaded by a game script is in use." : null;
            if (used == scene)
                return null;
            if (scene.Settings.Behavior == SceneBehavior.RetainCurrent)
                return $"Waiting: {used.Name} is in use.";
            return used.Settings.Priority > scene.Settings.Priority ? $"Waiting: {used.Name} has a higher Priority." : $"Waiting: {used.Name} was loaded later.";
        }

        // Changes a scene's settings (undoable, marks the scene unsaved).
        public static void EditSettings(EditorScene scene, Action<SceneSettingsAsset> edit)
        {
            if (Blocked("change the Scene Settings"))
                return;
            edit(scene.Settings);
            Touch(scene);
        }

        private static void PushSettings()
        {
            SceneRenderSettings[] settings = _scenes.Select(s =>
            {
                SceneRenderSettings runtime = s.Settings.ToRuntime();
                runtime.Id = s.Id;
                return runtime;
            }).ToArray();
            ReadOnlySpan<byte> bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(settings.AsSpan());
            if (!bytes.SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_sentSettings.AsSpan())))
            {
                _sentSettings = settings;
                Moods.SetScenes(settings);
            }
            DispatchGraphs.SendScenes(_scenes);
            PipelineRuntime.OpenScenePipeline = SettingsInUse?.Settings.Pipeline ?? string.Empty;
        }

        // While a drag or a text edit is in progress any change counts as unsaved; the content is compared once it ends.
        private static void CheckDirty(EditorScene scene)
        {
            if (SceneUndo.System?.IsHeld == true)
            {
                scene.IsDirty |= scene.Content.HasChanges();
                return;
            }
            string content = scene.Content.Latest();
            scene.IsDirty = content != scene.Snapshot;
            if (!scene.IsDirty)
                scene.Snapshot = content;
        }

        public static EditorScene? SceneOf(ActorID actor)
        {
            foreach (EditorScene scene in _scenes)
                if (scene.Contains(actor))
                    return scene;
            return null;
        }

        public static bool IsMember(ActorID actor) => SceneOf(actor) is not null;

        private static SceneRenderSettings[] _sentSettings = Array.Empty<SceneRenderSettings>();

        public static bool AnyDirty => _scenes.Any(s => s.IsDirty);

        // Set while a drag previews an edit (a placed asset, a material on hover), so the dirty check waits for the
        // drop or the cancel instead of flagging the scene for a moment.
        public static bool HoldDirtyCheck { get; set; }

        // Forces a dirty check now (after an edit made through the editor).
        public static void Touch(EditorScene? scene)
        {
            if (scene is null)
                return;
            scene.CheckedAt = 0;
            scene.Revision++;
        }

        private static bool Blocked(string action)
        {
            if (!PlayMode.IsActive)
                return false;
            Debug.LogWarning($"[Scenes] Stop play mode to {action}");
            return true;
        }

        // ------------------------------------------------------------
        // Open, new, save
        // ------------------------------------------------------------
        public static void New()
        {
            if (Blocked("create a scene"))
                return;
            UnloadAll();
            EditorScene scene = new(null, AssetMeta.NewGuid());
            _scenes.Add(scene);
            Active = scene;
            scene.Snapshot = scene.Content.Refresh();
            Changed?.Invoke(scene);
        }

        public static bool Open(string path) => Load(path, false);

        // Loads a scene next to the open ones. New actors keep going to the active scene.
        public static bool LoadAdditive(string path) => Load(path, true);

        // Takes one of several open scenes away with its actors; unsaved changes are lost (SceneDialogs.ConfirmUnload asks).
        public static bool Unload(EditorScene scene)
        {
            if (Blocked("unload a scene") || _scenes.Count < 2 || !_scenes.Contains(scene))
                return false;
            foreach ((ulong Driver, string Node) key in _pendingOverrides.Keys.Where(k => scene.Contains(new ActorID(k.Driver))).ToArray())
                _pendingOverrides.Remove(key);
            object[] selected = Selection.Objects.Where(o => !Belongs(o, scene)).ToArray();
            if (selected.Length != Selection.Count)
                Selection.Set(selected);
            DestroyMembers(scene);
            _scenes.Remove(scene);
            if (Active == scene)
                Active = _scenes[0];
            Debug.Log($"[Scenes] Unloaded {scene.Name}");
            Changed?.Invoke(Active!);
            return true;
        }

        private static bool Belongs(object item, EditorScene scene) => item switch
        {
            ActorID actor => SceneOf(actor) == scene,
            GroupRef group => Resolve(group)?.Scene == scene,
            SceneRef reference => Resolve(reference) == scene,
            _ => false,
        };

        private static bool Load(string path, bool additive)
        {
            if (Blocked("open a scene") || ProjectService.Assets is not { } assets)
                return false;
            SceneAsset asset;
            try
            {
                asset = SceneAsset.Read(assets.FullPath(path));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Scenes] Could not read {path}: {e.Message}");
                return false;
            }
            List<string> errors = new();
            List<SceneActorAsset> ordered = asset.Ordered(errors);
            if (errors.Count > 0)
            {
                Debug.LogError($"[Scenes] {path} can't be loaded: {string.Join("; ", errors)}");
                return false;
            }
            string guid = (asset.Meta?["guid"] is JsonValue metaGuid && metaGuid.TryGetValue(out string? guidText) ? guidText : null) ?? assets.GuidOf(path) ?? AssetMeta.NewGuid();
            if (_scenes.Any(s => s.Guid == guid))
            {
                Debug.LogWarning($"[Scenes] {path} is already loaded");
                return false;
            }
            if (!additive)
                UnloadAll();
            EditorScene scene = new(path, guid) { Meta = asset.Meta };
            _scenes.Add(scene);
            if (!additive || Active is null)
                Active = scene;
            int components = Populate(scene, asset, ordered, path);
            scene.Snapshot = asset.ContentJSON();
            scene.SettleFrames = 1;
            if (!additive)
                WriteState(path);
            Debug.Log($"[Scenes] Opened {path}: {ordered.Count} actor(s), {components} component(s)");
            Changed?.Invoke(scene);
            return true;
        }

        // Creates a scene's groups, actors and components from its asset (ordered = asset.Ordered, parents first).
        private static int Populate(EditorScene scene, SceneAsset asset, List<SceneActorAsset> ordered, string path)
        {
            scene.Extra = asset.Extra.DeepClone().AsObject();
            scene.Settings = asset.Settings.Clone();
            scene.Hidden = asset.Hidden;
            scene.Locked = asset.Locked;
            Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroupAsset saved in asset.Groups)
            {
                if (!AssetMeta.IsValidGuid(saved.Id) || scene.FindGroup(saved.Id) is not null)
                {
                    Debug.LogWarning($"[Scenes] {path}: group \"{saved.Name}\" has no valid id; dropped");
                    continue;
                }
                scene.Groups.Add(new SceneGroup { Id = saved.Id, Name = saved.Name, Parent = saved.Parent, Order = saved.Order, Note = saved.Note, Hidden = saved.Hidden, Locked = saved.Locked, Icon = IconOf(saved.Icon, saved.IconColor) });
                if (saved.Owner.Length > 0)
                    owners[saved.Id] = saved.Owner;
            }
            foreach (SceneGroup group in scene.Groups)
                if (group.Parent.Length > 0 && (scene.FindGroup(group.Parent) is null || scene.IsInGroup(group.Parent, group.Id)))
                {
                    Debug.LogWarning($"[Scenes] {path}: group \"{group.Name}\" names a missing or looping parent; moved to the scene root");
                    group.Parent = string.Empty;
                }
            Dictionary<string, ActorID> created = new(StringComparer.OrdinalIgnoreCase);
            int components = CreateActors(scene, ordered, created);
            RestoreGroups(scene, path, ordered, created, owners);
            return components;
        }

        // Creates actors with their components, parents first. created maps scene ids to actors: it gets the new ones, and
        // the ones already in it can be parents and reference targets. Returns how many components were added.
        private static int CreateActors(EditorScene scene, List<SceneActorAsset> ordered, Dictionary<string, ActorID> created)
        {
            Dictionary<string, Actor> made = new(StringComparer.OrdinalIgnoreCase);
            List<PrefabInstance> instances = new();
            int components = 0;
            foreach (SceneActorAsset saved in ordered)
            {
                Actor actor = Actor.Create(saved.Name.Length > 0 ? saved.Name : "Actor");
                created[saved.Id] = actor.ID;
                made[saved.Id] = actor;
                scene.Members[actor.ID.Value] = saved.Id;
                if (saved.Order is int order)
                    scene.Order[actor.ID.Value] = order;
                ActorEditorState.Restore(actor.ID, saved.Hidden, saved.Locked);
                ActorEditorState.RestoreIcon(actor.ID, IconOf(saved.Icon, saved.IconColor));
                if (saved.Extra.Count > 0)
                    scene.ActorExtra[actor.ID.Value] = saved.Extra.DeepClone().AsObject();
                if (saved.Parent.Length > 0 && created.TryGetValue(saved.Parent, out ActorID parent))
                    ActorTree.SetParent(actor.ID, parent, false);
                if (!saved.Active)
                    actor.SetActive(false);
                ActorTree.RestoreTraits(actor.ID, saved.Traits, saved.Layer);
                if (PrefabLink.Of(saved) is { } link)
                {
                    if (scene.ActorExtra.TryGetValue(actor.ID.Value, out JsonObject? extra))
                        extra.Remove(PrefabLink.Key);
                    instances.Add(PrefabInstances.LoadActors(scene, actor.ID, saved.Id, link, created));
                }
            }
            foreach (SceneActorAsset saved in ordered)
            {
                Actor actor = made[saved.Id];
                if (saved.HasTransform)
                {
                    Transform transform = actor.AddTransform();
                    TransformData local = TransformData.Identity;
                    local.Position = new xg.math.Vector3(saved.Position[0], saved.Position[1], saved.Position[2]);
                    local.RotationX = saved.Rotation[0];
                    local.RotationY = saved.Rotation[1];
                    local.RotationZ = saved.Rotation[2];
                    local.RotationW = saved.Rotation[3];
                    local.ScaleX = saved.Scale[0];
                    local.ScaleY = saved.Scale[1];
                    local.ScaleZ = saved.Scale[2];
                    transform.Local = local;
                }
                foreach (SceneComponentAsset component in saved.Components)
                {
                    component.Type = ComponentTypeKeys.Current(component.Type);
                    ActorRef.MapIds(component.Fields, value => value.TryGetValue(out string? local) && created.TryGetValue(local, out ActorID target)
                        ? JsonValue.Create((ulong)target) : null);
                }
                foreach (SceneComponentAsset component in saved.Components)
                    if (AddComponent(actor.ID, component) is not null)
                        components++;
                scene.ComponentOrder[actor.ID.Value] = saved.Components.Select(c => (c.Type, c.Id)).ToList();
                foreach (SceneCompositionAsset composition in saved.Compositions)
                    _pendingOverrides[(actor.ID.Value, composition.Name)] = composition;
            }
            foreach (PrefabInstance instance in instances)
                components += PrefabInstances.LoadComponents(instance, created);
            return components;
        }

        // Attaches groups to their owner actors, then puts each member in its group when the group's owner is its parent.
        private static void RestoreGroups(EditorScene scene, string path, List<SceneActorAsset> ordered, Dictionary<string, ActorID> created, Dictionary<string, string> owners)
        {
            foreach (SceneGroup group in scene.Groups)
                if (group.Parent.Length == 0 && owners.TryGetValue(group.Id, out string? ownerId))
                {
                    if (created.TryGetValue(ownerId, out ActorID owner))
                        group.Owner = owner.Value;
                    else
                        Debug.LogWarning($"[Scenes] {path}: group \"{group.Name}\" is attached to a missing actor; moved to the scene root");
                }
            foreach (SceneActorAsset saved in ordered)
            {
                if (saved.Group.Length == 0 || !created.TryGetValue(saved.Id, out ActorID actor))
                    continue;
                SceneGroup? group = scene.FindGroup(saved.Group);
                ulong parent = saved.Parent.Length > 0 && created.TryGetValue(saved.Parent, out ActorID p) ? p.Value : 0;
                if (group is not null && scene.OwnerOf(group) == parent)
                    scene.GroupOf[actor.Value] = group.Id;
                else
                    Debug.LogWarning($"[Scenes] {path}: {saved.Name} names a missing group or one attached elsewhere; kept out of groups");
            }
        }

        public static bool Save(EditorScene? scene = null)
        {
            scene ??= Active;
            if (scene is null)
                return false;
            if (scene.Path is null)
            {
                SceneDialogs.OpenSaveAs(scene);
                return false;
            }
            return SaveTo(scene, scene.Path, false);
        }

        public static bool SaveAs(EditorScene scene, string path) => SaveTo(scene, path, true);

        private static bool SaveTo(EditorScene scene, string path, bool copy)
        {
            if (Blocked("save the scene") || ProjectService.Assets is not { } assets)
                return false;
            SceneAsset asset = Capture(scene);
            string full = assets.FullPath(path);
            JsonObject meta = CurrentMeta(full) ?? scene.Meta?.DeepClone().AsObject() ?? new JsonObject();
            if (copy && scene.Path is not null && !string.Equals(scene.Path, path, StringComparison.OrdinalIgnoreCase))
                meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = meta["tags"]?.DeepClone() ?? new JsonArray() };
            if (meta["guid"] is null)
                meta["guid"] = scene.Guid;
            meta["tags"] ??= new JsonArray();
            JsonObject names = new();
            foreach (string guid in asset.ReferencedGuids().OrderBy(g => g, StringComparer.Ordinal))
                if (assets.PathOf(guid) is string referenced)
                    names[guid] = referenced;
            meta["names"] = names;
            asset.Meta = meta;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                asset.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Scenes] Could not save {path}: {e.Message}");
                return false;
            }
            scene.Path = path;
            scene.Meta = meta;
            bool selected = Selection.Contains(RefOf(scene));
            scene.Guid = meta["guid"]!.GetValue<string>();
            if (selected)
                Selection.Set(RefOf(scene));
            scene.Snapshot = asset.ContentJSON();
            scene.IsDirty = false;
            assets.Refresh();
            WriteState(path);
            Debug.Log($"[Scenes] Saved {path}: {asset.Actors.Count} actor(s)");
            Changed?.Invoke(scene);
            return true;
        }

        private static JsonObject? CurrentMeta(string full)
        {
            if (!File.Exists(full))
                return null;
            try
            {
                return SceneAsset.Read(full).Meta;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return null;
            }
        }

        public static void Close(EditorScene scene)
        {
            DestroyMembers(scene);
            _scenes.Remove(scene);
            if (Active == scene)
                Active = _scenes.FirstOrDefault();
        }

        private static void UnloadAll()
        {
            foreach (EditorScene scene in _scenes.ToArray())
                DestroyMembers(scene);
            _scenes.Clear();
            _pendingOverrides.Clear();
            Active = null;
        }

        private static void DestroyMembers(EditorScene scene)
        {
            foreach (ulong id in scene.Members.Keys.ToArray())
            {
                ActorID actor = new(id);
                if (ActorTree.GetParent(actor) is { } parent && scene.Contains(parent))
                    continue;
                DestroyActor(actor);
            }
            PrefabInstances.Forget(scene);
            scene.Members.Clear();
            scene.ComponentOrder.Clear();
            scene.ActorExtra.Clear();
            scene.GroupOf.Clear();
            ActorEditorState.ContainersChanged();
        }

        private static void DestroyActor(ActorID actor)
        {
            if (ActorRegistry.TryGet(actor, out Actor? owned))
                owned.Destroy();
        }

        // ------------------------------------------------------------
        // Authoring
        // ------------------------------------------------------------
        // The active selected group: the last selected item, when it's a group of an open scene.
        public static (EditorScene Scene, SceneGroup Group)? SelectedGroup =>
            Selection.ActiveObject is GroupRef group ? Resolve(group) : null;

        public static (EditorScene Scene, SceneGroup Group)? Resolve(GroupRef group) =>
            _scenes.FirstOrDefault(s => s.Guid == group.Scene) is { } scene && scene.FindGroup(group.Group) is { } found ? (scene, found) : null;

        public static EditorScene? Resolve(SceneRef scene) => _scenes.FirstOrDefault(s => s.Guid == scene.Scene);

        public static SceneRef RefOf(EditorScene scene) => new(scene.Guid);

        public static GroupRef RefOf(EditorScene scene, SceneGroup group) => new(scene.Guid, group.Id);

        // The selected groups of open scenes, in selection order.
        public static List<(EditorScene Scene, SceneGroup Group)> SelectedGroups() =>
            Selection.Groups.Select(Resolve).OfType<(EditorScene, SceneGroup)>().ToList();

        // Makes an open scene the one new actors go to when nothing more specific is selected.
        public static void SetActive(EditorScene scene)
        {
            if (Active == scene || !_scenes.Contains(scene))
                return;
            Active = scene;
            Subsystem.Get<Tools>()?.Invalidate();
        }

        // The active selected actor or group makes its scene the active one, also while the Hierarchy is closed or behind
        // another tab.
        public static void SyncSelection()
        {
            if (Selection.ActiveObject is GroupRef group)
            {
                if (Resolve(group) is { } resolved)
                    SetActive(resolved.Scene);
                return;
            }
            ActorID selected = Selection.ActiveActor;
            if (selected.Value == 0)
                return;
            if (SceneOf(selected) is { } scene)
                SetActive(scene);
        }

        // Where new actors go for the current selection: next to the selected scene actor, next to the selected group,
        // else the root of the active scene.
        public static ActorPlace CurrentPlace()
        {
            if (OpenSelectedGroup() is { } group)
                return ActorPlace.Beside(group.Scene, group.Group);
            return Selection.ActiveActor.Value != 0 ? ActorPlace.Beside(Selection.ActiveActor) : ActorPlace.Root(Active);
        }

        // Inside the selection: under the selected scene actor, or in the selected group; null for anything else.
        public static ActorPlace? CurrentInside()
        {
            if (OpenSelectedGroup() is { } group)
                return ActorPlace.In(group.Scene, group.Group);
            ActorID selected = Selection.ActiveActor;
            return selected.Value != 0 && IsMember(selected) ? ActorPlace.Under(selected) : null;
        }

        private static (EditorScene Scene, SceneGroup Group)? OpenSelectedGroup() => SelectedGroup;

        // Under parent, else at the root of the active scene.
        public static Actor? CreateActor(string name, ActorID? parent = null) =>
            CreateActor(name, parent is { } p && p.Value != 0 ? ActorPlace.Under(p) : ActorPlace.Root(Active));

        public static Actor? CreateActor(string name, ActorPlace place)
        {
            if (Blocked("add scene actors"))
                return null;
            EditorScene scene = place.Scene ?? Active ?? NewUntitled();
            if (!_scenes.Contains(scene) || (place.Group is { } group && scene.FindGroup(group.Id) is null))
            {
                Debug.LogWarning("[Scenes] The scene or the group no longer exists; no actor was added");
                return null;
            }
            if (place.IsLocked)
            {
                Debug.LogWarning($"[Scenes] {scene.Name}, the group or the parent is locked; unlock it to add actors");
                return null;
            }
            Actor actor = Actor.Create(name);
            if (place.Parent is { } parent)
                ActorTree.SetParent(actor.ID, parent, false);
            scene.Members[actor.ID.Value] = SceneAsset.NewActorId();
            if (place.Group is { } into)
            {
                scene.GroupOf[actor.ID.Value] = into.Id;
                ContainerEdited(scene);
            }
            Touch(scene);
            Debug.Log($"[Scenes] Created {name} in {place.Path}");
            return actor;
        }

        // An actor drawing an archetype: Transform + ArchetypeDriver, named after the object.
        public static Actor? CreateFromArchetype(string objectPath, ActorID? parent = null) =>
            CreateFromArchetype(objectPath, parent is { } p && p.Value != 0 ? ActorPlace.Under(p) : ActorPlace.Root(Active));

        public static Actor? CreateFromArchetype(string objectPath, ActorPlace place)
        {
            if (ProjectService.Assets?.GuidOf(objectPath) is not string guid)
                return null;
            Actor? actor = CreateActor(AssetNames.DisplayName(objectPath), place);
            if (actor is null)
                return null;
            actor.AddTransform();
            ArchetypeDriver driver = actor.AddComponent<ArchetypeDriver>();
            driver.Archetype = AssetReference.FromText(guid);
            Touch(SceneOf(actor.ID));
            return actor;
        }

        // An actor drawing a model: Transform + MeshRenderer, named after the model, with the starting submesh materials
        // that the model's import settings map (as a new renderer's Model picker gives them).
        public static Actor? CreateFromModel(string modelPath, ActorPlace place)
        {
            if ((ProjectService.Assets?.GuidOf(modelPath) ?? EngineAssets.GuidOf(modelPath)) is not string model)
                return null;
            Actor? actor = CreateActor(AssetNames.DisplayName(modelPath), place);
            if (actor is null)
                return null;
            actor.AddTransform();
            MeshRenderer renderer = actor.AddComponent<MeshRenderer>();
            renderer.Model = AssetReference.FromText(model);
            foreach (AssetItem item in ModelSubmeshes.Of(model))
                if (ModelSubmeshes.MappedMaterial(model, item) is { Length: > 0 } mapped && ResourceID.TryParse(item.Guid, out ResourceID id))
                    renderer.SetSubmeshMaterial(id.File, AssetReference.FromText(mapped));
            Touch(SceneOf(actor.ID));
            return actor;
        }

        // A camera actor: Transform + Camera (main, perspective), named "Camera".
        public static Actor? CreateCamera(ActorID? parent = null) =>
            CreateCamera(parent is { } p && p.Value != 0 ? ActorPlace.Under(p) : ActorPlace.Root(Active));

        public static Actor? CreateCamera(ActorPlace place)
        {
            Actor? actor = CreateActor("Camera", place);
            if (actor is null)
                return null;
            actor.AddTransform();
            actor.AddComponent<Camera>();
            Touch(SceneOf(actor.ID));
            return actor;
        }

        // A light actor: Transform + Light, named after its type. A spot light points down and a directional one shines at a
        // slant; a point or spot light starts LightHeight up, or at its parent's position under an actor.
        public static Actor? CreateLight(LightType type, ActorPlace place)
        {
            Actor? actor = CreateActor(SerializedProperty.Nicify(type.ToString()) + " Light", place);
            if (actor is null)
                return null;
            Transform transform = actor.AddTransform();
            if (type == LightType.Spot)
                transform.LocalRotation = Transform.FromEuler(new Vector3(90.0f, 0.0f, 0.0f));
            else if (type == LightType.Directional)
                transform.LocalRotation = Transform.FromEuler(new Vector3(50.0f, -30.0f, 0.0f));
            if (type is LightType.Point or LightType.Spot && place.Parent is null)
                transform.LocalPosition = new Vector3(0.0f, LightHeight, 0.0f);
            actor.AddComponent<Light>().Type = type;
            Touch(SceneOf(actor.ID));
            return actor;
        }

        private const float LightHeight = 3.0f;

        public static bool Destroy(ActorID actor)
        {
            if (Blocked("delete scene actors"))
                return false;
            EditorScene? scene = SceneOf(actor);
            if (scene is null || ArchetypeDriver.IsCompositionActor(actor))
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)} isn't a scene actor, so it can't be deleted here");
                return false;
            }
            if (ActorEditorState.IsLockedInSubtree(actor))
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)} is locked or has a locked child; unlock it to delete it");
                return false;
            }
            DestroyActor(actor);
            Prune(scene);
            Touch(scene);
            return true;
        }

        // Moves a scene actor under another actor of the same scene, or to the scene root (null). A root actor that gets a
        // parent leaves its group. Refused for locked actors or parents, Composition Actors, and during play.
        public static bool Reparent(ActorID actor, ActorID? parent, bool keepWorld = true)
        {
            if (Blocked("move actors") || SceneOf(actor) is not { } scene || ArchetypeDriver.IsCompositionActor(actor))
                return false;
            if (scene.Locked || ActorEditorState.IsLockedInHierarchy(actor))
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)} is locked; unlock it to move it");
                return false;
            }
            bool hasParent = parent is { } p && p.Value != 0;
            if (hasParent)
            {
                ActorID target = parent!.Value;
                if (SceneOf(target) != scene || ArchetypeDriver.IsCompositionActor(target) || ActorEditorState.IsLockedInHierarchy(target))
                    return false;
                ActorID? current = target;
                for (int guard = 0; guard < 4096 && current is { } ancestor && ancestor.Value != 0; guard++)
                {
                    if (ancestor.Value == actor.Value)
                        return false;
                    current = ActorTree.GetParent(ancestor);
                }
            }
            if (!ActorTree.SetParent(actor, hasParent ? parent : null, keepWorld))
                return false;
            if (scene.GroupIdOf(actor) is string groupId && scene.OwnerOf(groupId) != (hasParent ? parent!.Value.Value : 0))
                scene.GroupOf.Remove(actor.Value);
            ContainerEdited(scene);
            return true;
        }

        public static bool Rename(ActorID actor, string name)
        {
            if (Blocked("rename scene actors") || SceneOf(actor) is not { } scene || name.Trim().Length == 0 || ActorEditorState.IsLockedInHierarchy(actor))
                return false;
            if (!ActorRegistry.TryGet(actor, out Actor? owned))
                return false;
            owned.Name = name.Trim();
            Touch(scene);
            return true;
        }

        private static EditorScene NewUntitled()
        {
            EditorScene scene = new(null, AssetMeta.NewGuid());
            _scenes.Add(scene);
            Active = scene;
            return scene;
        }

        internal static void Prune(EditorScene scene)
        {
            foreach (ulong id in scene.Members.Keys.ToArray())
                if (!ActorRegistry.TryGet(new ActorID(id), out _))
                {
                    scene.Members.Remove(id);
                    scene.ComponentOrder.Remove(id);
                    scene.ActorExtra.Remove(id);
                    scene.GroupOf.Remove(id);
                    scene.Order.Remove(id);
                }
            bool edited = false;
            foreach (SceneGroup group in scene.Groups.ToArray())
                if (group.Parent.Length == 0 && group.Owner != 0 && !scene.Members.ContainsKey(group.Owner))
                {
                    RemoveGroupTree(scene, group);
                    edited = true;
                }
            foreach ((ulong id, string groupId) in scene.GroupOf.ToArray())
            {
                ulong parent = ActorTree.GetParent(new ActorID(id)) is { } p ? p.Value : 0;
                if (scene.FindGroup(groupId) is null || scene.OwnerOf(groupId) != parent)
                {
                    scene.GroupOf.Remove(id);
                    edited = true;
                }
            }
            if (edited)
                ActorEditorState.ContainersChanged();
        }

        // Drops a group with its nested groups and their memberships (the actors stay).
        private static void RemoveGroupTree(EditorScene scene, SceneGroup group)
        {
            foreach (SceneGroup nested in scene.Groups.Where(g => scene.IsInGroup(g.Id, group.Id)).ToArray())
            {
                foreach ((ulong actor, string id) in scene.GroupOf.ToArray())
                    if (string.Equals(id, nested.Id, StringComparison.OrdinalIgnoreCase))
                        scene.GroupOf.Remove(actor);
                scene.Groups.Remove(nested);
            }
        }

        // ------------------------------------------------------------
        // Editor flags and groups
        // ------------------------------------------------------------
        // The scene an actor's tree belongs to (Composition Actors through their driver).
        public static EditorScene? SceneOfTree(ActorID actor)
        {
            ActorID current = actor;
            for (int guard = 0; guard < 256; guard++)
            {
                if (SceneOf(current) is { } scene)
                    return scene;
                if (ActorTree.GetParent(current) is not { } parent || parent.Value == 0)
                    return null;
                current = parent;
            }
            return null;
        }

        private static (bool Hidden, bool Locked) ContainerState(ActorID actor)
        {
            if (SceneOf(actor) is not { } scene)
                return (false, false);
            if (scene.GroupIdOf(actor) is string groupId)
                return scene.GroupState(groupId);
            bool root = ActorTree.GetParent(actor) is not { } parent || parent.Value == 0;
            return root ? (scene.Hidden, scene.Locked) : (false, false);
        }

        private static void OnEditorStateChanged(IReadOnlyList<ActorID> actors)
        {
            foreach (ActorID actor in actors)
                Touch(SceneOfTree(actor));
        }

        private static void ContainerEdited(EditorScene scene)
        {
            ActorEditorState.ContainersChanged();
            Touch(scene);
        }

        // Sends the effectively hidden actors to the render systems when the set changes.
        private static void PushHidden()
        {
            bool any = ActorEditorState.AnyHidden || _scenes.Any(s => s.Hidden || s.Groups.Any(f => f.Hidden));
            if (!any && _pushedHidden.Count == 0)
                return;
            (ulong, int, int) versions = (ActorTree.Version, ActorEditorState.Version, _scenes.Sum(s => s.Revision));
            if (_hiddenVersions == versions)
                return;
            _hiddenVersions = versions;
            _hidden.Clear();
            if (any)
            {
                List<ActorID> roots = new();
                ActorTree.GetRoots(roots);
                ActorEditorState.CollectHidden(roots, _hidden);
            }
            if (_hidden.SequenceEqual(_pushedHidden))
                return;
            _pushedHidden.Clear();
            _pushedHidden.AddRange(_hidden);
            MeshRenderer.SetEditorHidden(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_hidden));
        }

        public static int HiddenCount => _pushedHidden.Count;

        public static void SetSceneHidden(EditorScene scene, bool hidden)
        {
            if (scene.Hidden == hidden)
                return;
            scene.Hidden = hidden;
            ContainerEdited(scene);
        }

        public static void SetSceneLocked(EditorScene scene, bool locked)
        {
            if (scene.Locked == locked)
                return;
            scene.Locked = locked;
            ContainerEdited(scene);
        }

        public static void SetGroupHidden(EditorScene scene, SceneGroup group, bool hidden)
        {
            if (group.Hidden == hidden)
                return;
            group.Hidden = hidden;
            ContainerEdited(scene);
        }

        public static void SetGroupLocked(EditorScene scene, SceneGroup group, bool locked)
        {
            if (group.Locked == locked)
                return;
            group.Locked = locked;
            ContainerEdited(scene);
        }

        public static void SetGroupIcon(EditorScene scene, SceneGroup group, EditorIcon? icon)
        {
            if (group.Icon == icon)
                return;
            group.Icon = icon;
            Touch(scene);
        }

        internal static EditorIcon? IconOf(string name, string color) =>
            name.Length > 0 ? new EditorIcon(name, color.Length > 0 ? color : null) : null;

        // Locked by itself, a parent group, the scene or the actor it's attached to: no rename, delete or moves in or out.
        public static bool IsGroupLocked(EditorScene scene, string? groupId)
        {
            if (scene.GroupState(groupId).Locked)
                return true;
            ulong owner = scene.OwnerOf(groupId);
            return owner != 0 && ActorEditorState.IsLockedInHierarchy(new ActorID(owner));
        }

        // Whether an actor can have groups attached: a member of the scene that isn't a Composition Actor.
        public static bool CanOwnGroups(EditorScene scene, ActorID actor) =>
            actor.Value != 0 && scene.Contains(actor) && !ArchetypeDriver.IsCompositionActor(actor);

        // A group inside parentId, else a top group attached to owner (null = the scene root).
        public static SceneGroup? CreateGroup(EditorScene scene, string? parentId, string name = "New Group", ActorID? owner = null)
        {
            if (Blocked("add groups"))
                return null;
            SceneGroup? parent = scene.FindGroup(parentId);
            ulong attached = parent is null && owner is { } o ? o.Value : 0;
            if (attached != 0 && !CanOwnGroups(scene, new ActorID(attached)))
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(new ActorID(attached))} can't hold groups");
                return null;
            }
            if (IsGroupLocked(scene, parentId) || (attached != 0 && ActorEditorState.IsLockedInHierarchy(new ActorID(attached))))
            {
                Debug.LogWarning($"[Scenes] {scene.Name}, the group or the actor is locked; unlock it to add groups");
                return null;
            }
            SceneGroup group = new() { Id = AssetMeta.NewGuid(), Name = name, Parent = parent?.Id ?? string.Empty, Owner = attached };
            scene.Groups.Add(group);
            ContainerEdited(scene);
            Debug.Log($"[Scenes] Created group {name} in {(attached != 0 ? ActorTree.GetName(new ActorID(attached)) : scene.Name)}");
            return group;
        }

        public static bool SetGroupNote(EditorScene scene, SceneGroup group, string note)
        {
            if (Blocked("edit group notes") || IsGroupLocked(scene, group.Id))
                return false;
            if (group.Note == note)
                return true;
            group.Note = note;
            Touch(scene);
            return true;
        }

        public static bool RenameGroup(EditorScene scene, SceneGroup group, string name)
        {
            if (Blocked("rename groups") || name.Trim().Length == 0 || IsGroupLocked(scene, group.Id))
                return false;
            group.Name = name.Trim();
            Touch(scene);
            return true;
        }

        // Removes the group; its groups and actors move to its parent.
        public static bool DeleteGroup(EditorScene scene, SceneGroup group)
        {
            if (Blocked("delete groups") || IsGroupLocked(scene, group.Id))
                return false;
            ulong owner = scene.OwnerOf(group);
            foreach (SceneGroup child in scene.Groups.Where(f => string.Equals(f.Parent, group.Id, StringComparison.OrdinalIgnoreCase)))
            {
                child.Parent = group.Parent;
                child.Owner = group.Parent.Length == 0 ? owner : 0;
            }
            foreach ((ulong actor, string id) in scene.GroupOf.ToArray())
                if (string.Equals(id, group.Id, StringComparison.OrdinalIgnoreCase))
                {
                    if (group.Parent.Length > 0)
                        scene.GroupOf[actor] = group.Parent;
                    else
                        scene.GroupOf.Remove(actor);
                }
            scene.Groups.Remove(group);
            ContainerEdited(scene);
            return true;
        }

        // Moves a member into a group of its scene (null or empty = out of groups, under the same parent). An actor whose
        // parent isn't the group's owner is reparented to the owner first, keeping its world pose.
        public static bool MoveToGroup(ActorID actor, string? groupId)
        {
            if (Blocked("move actors") || SceneOf(actor) is not { } scene)
                return false;
            string? from = scene.GroupIdOf(actor);
            SceneGroup? target = scene.FindGroup(groupId);
            if (string.Equals(from, target?.Id, StringComparison.OrdinalIgnoreCase))
                return false;
            if (ActorEditorState.IsLockedInHierarchy(actor) || (target is not null && IsGroupLocked(scene, target.Id)) || scene.Locked)
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)}: a locked actor, group or scene can't move");
                return false;
            }
            if (target is null)
                scene.GroupOf.Remove(actor.Value);
            else
            {
                ulong owner = scene.OwnerOf(target);
                ulong parent = ActorTree.GetParent(actor) is { } p ? p.Value : 0;
                if (parent != owner && !Reparent(actor, owner != 0 ? new ActorID(owner) : null))
                    return false;
                scene.GroupOf[actor.Value] = target.Id;
            }
            ContainerEdited(scene);
            return true;
        }

        // Moves a group into another group of the same scene, else to the top of owner (null = the scene root). Its actors
        // follow: when the owner changes they're reparented to the new owner, keeping their world poses.
        public static bool MoveGroup(EditorScene scene, SceneGroup group, string? parentId, ActorID? owner = null)
        {
            SceneGroup? target = scene.FindGroup(parentId);
            if (Blocked("move groups") || IsGroupLocked(scene, group.Id) || (target is not null && (IsGroupLocked(scene, target.Id) || scene.IsInGroup(target.Id, group.Id))))
                return false;
            ulong newOwner = target is not null ? scene.OwnerOf(target) : owner is { } o ? o.Value : 0;
            ulong oldOwner = scene.OwnerOf(group);
            List<ActorID> members = scene.MembersOf(group.Id, true);
            if (newOwner != oldOwner)
            {
                ActorID attach = new(newOwner);
                if (newOwner != 0 && (!CanOwnGroups(scene, attach) || ActorEditorState.IsLockedInHierarchy(attach)))
                    return false;
                for (ActorID? ancestor = newOwner != 0 ? attach : null; ancestor is { } a && a.Value != 0; ancestor = ActorTree.GetParent(a))
                    if (members.Any(m => m.Value == a.Value))
                        return false;
                if (members.Any(m => ActorEditorState.IsLockedInHierarchy(m) || ArchetypeDriver.IsCompositionActor(m)))
                    return false;
                foreach (ActorID member in members)
                    ActorTree.SetParent(member, newOwner != 0 ? attach : null, true);
            }
            group.Parent = target?.Id ?? string.Empty;
            group.Owner = target is null ? newOwner : 0;
            ContainerEdited(scene);
            return true;
        }

        // ------------------------------------------------------------
        // Hierarchy order and moves
        // ------------------------------------------------------------

        // The container an item (ActorID or SceneGroup) sits in: its owner actor (0 = the scene root) and its group ("" = none).
        public static (ulong Owner, string Group) ContainerOf(EditorScene scene, object item) => item switch
        {
            ActorID actor => (ActorTree.GetParent(actor) is { } p ? p.Value : 0, scene.GroupIdOf(actor) ?? string.Empty),
            SceneGroup group => (scene.OwnerOf(group), group.Parent),
            _ => (0, string.Empty),
        };

        // A container's items (SceneGroup or ActorID) in Hierarchy order.
        public static List<object> Siblings(EditorScene scene, ulong owner, string group)
        {
            List<ActorID> actors = new();
            if (owner == 0)
                ActorTree.GetRoots(actors);
            else
                ActorTree.GetChildren(new ActorID(owner), actors);
            return scene.Sorted(scene.GroupsIn(group, owner),
                actors.Where(a => scene.Contains(a) && string.Equals(scene.GroupIdOf(a) ?? string.Empty, group, StringComparison.OrdinalIgnoreCase)));
        }

        // Numbers a container's items in the given order.
        private static void Renumber(EditorScene scene, List<object> items)
        {
            for (int i = 0; i < items.Count; i++)
                if (items[i] is SceneGroup group)
                    group.Order = i;
                else if (items[i] is ActorID actor)
                    scene.Order[actor.Value] = i;
        }

        private static string NameOf(object item) => item switch
        {
            ActorID actor => ActorTree.GetName(actor),
            SceneGroup group => group.Name,
            _ => "?",
        };

        // Why an item can't move (null = it can): play mode, a locked scene, actor or group, or a Composition Actor.
        public static string? MoveBlockedReason(EditorScene scene, object item)
        {
            if (PlayMode.IsActive)
                return "Stop play mode first";
            if (scene.Locked)
                return "The scene is locked";
            return item switch
            {
                ActorID actor when ArchetypeDriver.IsCompositionActor(actor) => "Composition Actors are driven by their object",
                ActorID actor when ActorEditorState.IsLockedInHierarchy(actor) => $"{ActorTree.GetName(actor)} is locked",
                SceneGroup group when IsGroupLocked(scene, group.Id) => $"{group.Name} is locked",
                _ => null,
            };
        }

        // Shifts an item among its siblings (delta -1 = up, +1 = down).
        public static bool MoveOrder(EditorScene scene, object item, int delta)
        {
            if (MoveBlockedReason(scene, item) is not null)
                return false;
            (ulong owner, string group) = ContainerOf(scene, item);
            List<object> items = Siblings(scene, owner, group);
            int index = items.IndexOf(item);
            int to = index + delta;
            if (index < 0 || to < 0 || to >= items.Count)
                return false;
            items.RemoveAt(index);
            items.Insert(to, item);
            Renumber(scene, items);
            ContainerEdited(scene);
            return true;
        }

        // Moves items (ActorIDs and SceneGroups of one scene) into a container: an actor (owner, group ""), a group, or the
        // scene root; then places them before index in that container (-1 = at the end). Actors are reparented with their
        // world poses kept. Returns how many moved, with the first refusal.
        public static (int Moved, string? Refused) MoveItems(EditorScene scene, IReadOnlyList<object> items, ulong owner, string group, object? before, bool after)
        {
            if (PlayMode.IsActive)
                return (0, "Stop play mode first");
            SceneGroup? target = scene.FindGroup(group);
            if (target is not null)
                owner = scene.OwnerOf(target);
            if (target is not null && IsGroupLocked(scene, target.Id))
                return (0, $"{target.Name} is locked");
            if (owner != 0 && (!CanOwnGroups(scene, new ActorID(owner)) || ActorEditorState.IsLockedInHierarchy(new ActorID(owner))))
                return (0, $"{ActorTree.GetName(new ActorID(owner))} can't take children");
            string? refused = null;
            List<object> moved = new();
            foreach (object item in items)
            {
                string? why = MoveBlockedReason(scene, item) ?? item switch
                {
                    ActorID actor when owner != 0 && IsSelfOrAncestor(actor, new ActorID(owner)) => $"{ActorTree.GetName(actor)} can't go inside itself",
                    SceneGroup g when target is not null && scene.IsInGroup(target.Id, g.Id) => $"{g.Name} can't go inside itself",
                    _ => null,
                };
                if (why is null && !MoveInto(scene, item, owner, target))
                    why = $"{NameOf(item)} can't move there";
                if (why is not null)
                    refused ??= why;
                else
                    moved.Add(item);
            }
            if (moved.Count > 0)
            {
                List<object> siblings = Siblings(scene, owner, target?.Id ?? string.Empty);
                siblings.RemoveAll(moved.Contains);
                int index = before is not null ? siblings.IndexOf(before) : -1;
                if (index >= 0 && after)
                    index++;
                siblings.InsertRange(index < 0 ? siblings.Count : index, moved);
                Renumber(scene, siblings);
                ContainerEdited(scene);
            }
            return (moved.Count, refused);
        }

        private static bool IsSelfOrAncestor(ActorID actor, ActorID of)
        {
            for (ActorID? current = of; current is { } a && a.Value != 0; current = ActorTree.GetParent(a))
                if (a.Value == actor.Value)
                    return true;
            return false;
        }

        private static bool MoveInto(EditorScene scene, object item, ulong owner, SceneGroup? target)
        {
            switch (item)
            {
                case ActorID actor:
                {
                    ulong parent = ActorTree.GetParent(actor) is { } p ? p.Value : 0;
                    if (parent != owner && !Reparent(actor, owner != 0 ? new ActorID(owner) : null))
                        return false;
                    if (target is null)
                        scene.GroupOf.Remove(actor.Value);
                    else
                        scene.GroupOf[actor.Value] = target.Id;
                    return true;
                }
                case SceneGroup group:
                    if (target is not null && string.Equals(group.Parent, target.Id, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (target is null && group.Parent.Length == 0 && scene.OwnerOf(group) == owner)
                        return true;
                    return MoveGroup(scene, group, target?.Id, owner != 0 ? new ActorID(owner) : null);
                default:
                    return false;
            }
        }

        // What Move, Rotate and Scale (and the outline and Frame Selected) drive: the selected actors plus the actors of the
        // selected groups (with their nested groups), in selection order. The active item comes last.
        public static List<ActorID> SelectedActorsAndGroupMembers()
        {
            List<ActorID> result = new();
            HashSet<ulong> seen = new();
            foreach (object item in Selection.Objects)
            {
                if (item is ActorID actor && seen.Add(actor.Value))
                    result.Add(actor);
                else if (item is GroupRef group && Resolve(group) is { } resolved)
                    foreach (ActorID member in resolved.Scene.MembersOf(resolved.Group.Id, true))
                        if (seen.Add(member.Value))
                            result.Add(member);
            }
            return result;
        }

        // The version of what SelectedActorsAndGroupMembers returns: changes with the selection and with group edits.
        public static int TargetsVersion => Selection.Version * 397 ^ ActorEditorState.Version;

        // ------------------------------------------------------------
        // Capture
        // ------------------------------------------------------------
        public static SceneAsset Capture(EditorScene scene)
        {
            Prune(scene);
            SceneAsset asset = CaptureShell(scene);
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            foreach (ActorID root in roots)
                CaptureTree(scene, asset, root, string.Empty);
            return asset;
        }

        // The scene without its actors.
        internal static SceneAsset CaptureShell(EditorScene scene)
        {
            SceneAsset asset = new() { Meta = scene.Meta, Settings = scene.Settings.Clone(), Extra = scene.Extra.DeepClone().AsObject(), Hidden = scene.Hidden, Locked = scene.Locked };
            foreach (SceneGroup group in scene.Groups)
                asset.Groups.Add(CaptureGroup(scene, group));
            return asset;
        }

        private static SceneGroupAsset CaptureGroup(EditorScene scene, SceneGroup group) => new()
        {
            Id = group.Id, Name = group.Name, Parent = group.Parent, Order = group.Order, Note = group.Note, Hidden = group.Hidden, Locked = group.Locked,
            Owner = group.Parent.Length == 0 && group.Owner != 0 ? scene.IdOf(new ActorID(group.Owner)) ?? string.Empty : string.Empty,
            Icon = group.Icon?.Name ?? string.Empty, IconColor = group.Icon?.Color ?? string.Empty,
        };

        private static void CaptureTree(EditorScene scene, SceneAsset asset, ActorID actor, string parentId)
        {
            string childParent = parentId;
            if (scene.IdOf(actor) is string id && !ArchetypeDriver.IsCompositionActor(actor))
            {
                SceneActorAsset saved = CaptureActor(scene, actor, id, parentId);
                asset.Actors.Add(saved);
                if (PrefabInstances.OfRoot(actor) is { } instance && instance.Scene == scene)
                {
                    PrefabInstances.WriteLink(instance, saved);
                    return;
                }
                childParent = id;
            }
            List<ActorID> children = new();
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                CaptureTree(scene, asset, child, childParent);
        }

        // references gets the runtime ids of the actors its component fields refer to.
        internal static SceneActorAsset CaptureActor(EditorScene scene, ActorID actor, string id, string parentId, List<ulong>? references = null)
        {
            SceneActorAsset saved = new()
            {
                Id = id, Name = ActorTree.GetName(actor), Parent = parentId,
                Group = scene.GroupIdOf(actor) ?? string.Empty, Active = ActorTree.IsActiveSelf(actor),
                Traits = ActorTree.GetTraits(actor) & ActorTree.Settable, Layer = ActorTree.GetLayer(actor),
                Order = scene.Order.TryGetValue(actor.Value, out int order) ? order : null,
                Hidden = ActorEditorState.IsHidden(actor), Locked = ActorEditorState.IsLocked(actor),
                Icon = ActorEditorState.GetIcon(actor)?.Name ?? string.Empty, IconColor = ActorEditorState.GetIcon(actor)?.Color ?? string.Empty,
            };
            if (scene.ActorExtra.TryGetValue(actor.Value, out JsonObject? extra))
                saved.Extra = extra.DeepClone().AsObject();
            if (ActorRegistry.TryGet(actor, out Actor? owned) && owned.Transform is Transform transform && transform.IsValid)
            {
                TransformData local = transform.Local;
                saved.HasTransform = true;
                saved.Position = new[] { local.PositionX, local.PositionY, local.PositionZ };
                saved.Rotation = new[] { local.RotationX, local.RotationY, local.RotationZ, local.RotationW };
                saved.Scale = new[] { local.ScaleX, local.ScaleY, local.ScaleZ };
            }
            List<object> components = ComponentsOf(actor);
            scene.ComponentOrder.TryGetValue(actor.Value, out List<(string Type, string Id)>? known);
            List<string> ids = ComponentIds.Bind(components, known);
            for (int i = 0; i < components.Count; i++)
            {
                saved.Components.Add(CaptureComponent(components[i], ids[i]));
                ActorRef.MapIds(saved.Components[^1].Fields, value =>
                {
                    if (!value.TryGetValue(out ulong runtime) || runtime == 0)
                        return null;
                    references?.Add(runtime);
                    return scene.IdOf(new ActorID(runtime)) is string local ? JsonValue.Create(local) : null;
                });
                if (components[i].GetType().FullName == "xg.ArchetypeDriver")
                    CaptureCompositions(actor, components[i], saved);
            }
            scene.ComponentOrder[actor.Value] = saved.Components.Select(c => (c.Type, c.Id)).ToList();
            return saved;
        }

        internal static List<object> ComponentsOf(ActorID actor)
        {
            _components.Clear();
            ActorTree.GetComponents(actor, _components);
            ComponentOrder.Sort(actor, _components);
            return _components.Where(c => c.GetType().FullName != typeof(Transform).FullName).ToList();
        }

        internal static SceneComponentAsset CaptureComponent(object component, string id)
        {
            SceneComponentAsset saved = new() { Id = id, Type = TypeBridge.KeyOf(component.GetType()), Fields = ReloadState.CaptureFields(component) };
            int count = DataCount(component);
            for (int i = 0; i < count; i++)
                if (GetData(component, i) is object data)
                    saved.Data.Add(ReloadState.CaptureFields(data));
            return saved;
        }

        // A driver's Composition Actors: components that differ from the .xco's authored defaults (by component id).
        private static void CaptureCompositions(ActorID driver, object component, SceneActorAsset saved)
        {
            if (component.GetType().GetProperty("Archetype")?.GetValue(component)?.ToString() is not { Length: > 0 } guid
                || ProjectService.Assets is not { } assets || assets.PathOf(guid) is not string path)
                return;
            ArchetypeAsset objectAsset;
            try
            {
                objectAsset = ArchetypeAsset.Read(assets.FullPath(path));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return;
            }
            foreach (ArchetypeNodeAsset node in objectAsset.Objects.Where(o => o.Expose == ArchetypeNodeExpose.Actor))
            {
                ActorID composed = ArchetypeDriver.GetCompositionActor(driver, node.Name);
                if (composed.Value == 0)
                {
                    if (_pendingOverrides.TryGetValue((driver.Value, node.Name), out SceneCompositionAsset? waiting))
                        saved.Compositions.Add(waiting.Clone());
                    continue;
                }
                List<(string Type, string Id, JsonObject Fields)> authored = (node.Components?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                    .Select(e => (e["type"]?.GetValue<string>() ?? string.Empty, e["id"]?.GetValue<string>() ?? string.Empty, e["fields"] as JsonObject ?? new JsonObject()))
                    .ToList();
                List<object> components = ComponentsOf(composed);
                List<string> ids = ComponentIds.Bind(components, authored.Select(a => (a.Type, a.Id)).ToList());
                SceneCompositionAsset entry = new() { Node = node.Id, Name = node.Name, Hidden = ActorEditorState.IsHidden(composed) };
                for (int i = 0; i < components.Count; i++)
                {
                    SceneComponentAsset current = CaptureComponent(components[i], ids[i]);
                    var match = authored.FirstOrDefault(a => string.Equals(a.Id, ids[i], StringComparison.OrdinalIgnoreCase));
                    if (match.Id is { Length: > 0 })
                    {
                        current.Fields = ChangedFields(current.Fields, Baseline(components[i].GetType(), match.Fields));
                        if (current.Fields.Count == 0 && current.Data.Count == 0)
                            continue;
                    }
                    entry.Components.Add(current);
                }
                if (entry.Components.Count > 0 || entry.Hidden)
                    saved.Compositions.Add(entry);
            }
        }

        // The values an authored component starts with: a fresh instance with the authored fields applied.
        private static JsonObject Baseline(Type type, JsonObject authored)
        {
            try
            {
                object instance = Activator.CreateInstance(type)!;
                ReloadState.ApplyFields(instance, authored);
                return ReloadState.CaptureFields(instance);
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                return authored;
            }
        }

        // Only the fields whose value differs from the baseline (an override keeps authored defaults flowing).
        private static JsonObject ChangedFields(JsonObject current, JsonObject baseline)
        {
            JsonObject changed = new();
            foreach ((string name, JsonNode? value) in current)
                if (baseline[name]?.ToJsonString() != value?.ToJsonString())
                    changed[name] = value?.DeepClone();
            return changed;
        }

        // ------------------------------------------------------------
        // Load helpers
        // ------------------------------------------------------------
        internal static object? AddComponent(ActorID actor, SceneComponentAsset saved)
        {
            if (!ActorTree.AddComponent(actor, saved.Type))
            {
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)}: no module could add {saved.Type}");
                return null;
            }
            string fullName = saved.Type.Split(',')[0].Trim();
            object? component = ComponentsOf(actor).LastOrDefault(c => c.GetType().FullName == fullName && ComponentIds.Get(c) is null)
                ?? ComponentsOf(actor).LastOrDefault(c => c.GetType().FullName == fullName);
            if (component is null)
                return null;
            ApplyComponent(actor, component, saved);
            return component;
        }

        private static void ApplyComponent(ActorID actor, object component, SceneComponentAsset saved)
        {
            ComponentIds.Set(component, saved.Id);
            foreach (string skipped in ReloadState.ApplyFields(component, saved.Fields))
                Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)}: not applied: {skipped}");
            for (int i = 0; i < saved.Data.Count && i < DataCount(component); i++)
            {
                if (GetData(component, i) is not object data)
                    continue;
                foreach (string skipped in ReloadState.ApplyFields(data, saved.Data[i]))
                    Debug.LogWarning($"[Scenes] {ActorTree.GetName(actor)}: not applied: {skipped}");
                SetData(component, i, data);
            }
        }

        private static void OnCompositionSpawned(ActorID actor)
        {
            ActorID owner = ArchetypeDriver.CompositionOwner(actor);
            if (!_pendingOverrides.Remove((owner.Value, ActorTree.GetName(actor)), out SceneCompositionAsset? overrides))
                return;
            if (overrides.Hidden)
                ActorEditorState.Restore(actor, true, false);
            int applied = 0;
            foreach (SceneComponentAsset saved in overrides.Components)
            {
                object? existing = ComponentsOf(actor).FirstOrDefault(c => string.Equals(ComponentIds.Get(c), saved.Id, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                    ApplyComponent(actor, existing, saved);
                else if (AddComponent(actor, saved) is null)
                    continue;
                applied++;
            }
            Debug.Log($"[Scenes] Applied {applied} instance override(s) to {ActorTree.GetName(actor)}");
        }

        internal static int DataCount(object component) =>
            component is ComponentDataSet set ? set.DataCount
            : IsDataSet(component.GetType()) && component.GetType().GetProperty("DataCount")?.GetValue(component) is int count ? count : 0;

        internal static object? GetData(object component, int index) =>
            component is ComponentDataSet set ? set.GetData(index)
            : component.GetType().GetMethod("GetData", new[] { typeof(int) })?.Invoke(component, new object[] { index });

        internal static void SetData(object component, int index, object value) =>
            component.GetType().GetMethod("SetData", new[] { typeof(int), typeof(object) })?.Invoke(component, new[] { index, value });

        private static bool IsDataSet(Type? type)
        {
            for (; type is not null; type = type.BaseType)
                if (type.FullName == "xg.ComponentDataSet")
                    return true;
            return false;
        }

        // ------------------------------------------------------------
        // Editor state (UserSettings/EditorState.json, per user; read from Library/EditorState.json until it's rewritten)
        // ------------------------------------------------------------
        private static string? StatePath() =>
            ProjectService.Current is { } project ? System.IO.Path.Combine(project.Root, "UserSettings", StateFile) : null;

        private static string? LegacyStatePath() =>
            ProjectService.Current is { } project ? System.IO.Path.Combine(project.Root, "Library", StateFile) : null;

        private static JsonObject? ReadState()
        {
            string? path = StatePath();
            if (path is not null && !File.Exists(path))
                path = LegacyStatePath();
            if (path is null || !File.Exists(path))
                return null;
            try
            {
                return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                return null;
            }
        }

        private static void WriteState(string lastScene)
        {
            if (StatePath() is not string path)
                return;
            JsonObject state = ReadState() ?? new JsonObject();
            state["lastScene"] = lastScene;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                JSONFile.WriteText(path, state.ToJsonString(JSONFile.Options) + "\r\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Scenes] Could not write {path}: {e.Message}");
            }
        }
    }
}
