// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

[assembly: ToolGroup("Scene", "Prefabs", Width = 170.0f, Priority = 7, Tooltip = "Make, place and edit prefabs (.xcf)")]

namespace xgEditor.CoreCLR
{
    // Writing .xcf files with their embedded meta (GUID, tags, names of the assets they refer to).
    public static class PrefabFiles
    {
        public static JsonObject NewMeta() => new() { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() };

        public static bool Write(PrefabAsset asset, string path)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            string full = assets.FullPath(path);
            JsonObject meta = asset.Meta?.DeepClone().AsObject() ?? NewMeta();
            if (File.Exists(full))
            {
                try
                {
                    if (PrefabAsset.Read(full).Meta is JsonObject current)
                    {
                        meta["guid"] = current["guid"]?.DeepClone() ?? meta["guid"]?.DeepClone();
                        meta["tags"] = current["tags"]?.DeepClone() ?? new JsonArray();
                    }
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
                {
                }
            }
            meta["tags"] ??= new JsonArray();
            JsonObject names = new();
            foreach (string guid in asset.ReferencedGuids().OrderBy(g => g, StringComparer.Ordinal))
                if (assets.PathOf(guid) is string referenced)
                    names[guid] = referenced;
            meta["names"] = names;
            asset.Meta = meta;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                asset.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Prefabs] Could not save {path}: {e.Message}");
                return false;
            }
            assets.Refresh();
            if (meta["guid"]?.GetValue<string>() is string written)
                PrefabCache.Put(written, path, asset);
            return true;
        }

        public static string? GuidOf(PrefabAsset asset) => asset.Meta?["guid"]?.GetValue<string>();
    }

    // Making prefabs: from a scene actor, empty, as a variant of a prefab, or as a variant from an instance's overrides.
    // Every one asks for the name first and creates on OK only: an empty prefab in the Navigator's folder (CreateDialog),
    // the others through the Save As dialog, where the folder can be changed.
    public static class PrefabCreate
    {
        public const string Extension = ".xcf";

        // The Save As dialog for a new prefab file: write gets the target path and returns the written one (null = failed);
        // done runs after the Navigator shows it.
        private static void PromptSave(string title, string context, string folder, string suggested, Func<string, string?> write, Action<string>? done = null)
        {
            if (ProjectService.Assets is not { } assets)
                return;
            folder = AssetIndex.Normalize(folder);
            bool Taken(string name) => File.Exists(assets.FullPath(folder + "/" + name + Extension));
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = title,
                Context = context,
                Name = CreateDialog.FreeName(suggested, Taken),
                Extension = Extension,
                Folder = folder,
                DrawPreview = (draw, rect) => draw.Icon(AssetIndex.IconOf(AssetKind.Prefab), rect.Center, 28.0f, AssetIndex.IconColorOf(AssetKind.Prefab)),
                Commit = path =>
                {
                    using IDisposable? entry = AssetUndo.Group($"{title} {AssetNames.DisplayName(path)}");
                    if (write(path) is not string written)
                        return "It couldn't be saved (see the Console)";
                    AssetUndo.Created(written);
                    ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.SelectPath(written);
                    done?.Invoke(written);
                    return null;
                },
            });
        }

        // Save As from the Prefab Editor: writes the draft to a new prefab, then the editor opens the copy (the original
        // keeps what was last saved).
        public static void SaveAs(PrefabEditorDriver driver) =>
            PromptSave("Save Prefab As", $"A copy of {driver.Path}", FolderOf(driver.Path), driver.Name,
                path => driver.SaveAs(path) ? path : null,
                written =>
                {
                    driver.Revert();
                    PrefabEditorPanel.Open(written);
                });

        private static string FolderOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash > 0 ? path[..slash] : AssetIndex.RootFolder;
        }

        private static string ListNames(IReadOnlyList<ActorID> actors) =>
            actors.Count <= 3 ? string.Join(", ", actors.Select(ActorTree.GetName)) : string.Join(", ", actors.Take(2).Select(ActorTree.GetName)) + $" +{actors.Count - 2}";

        // Why an actor can't become a prefab, or null.
        public static string? FromActorBlockedReason(ActorID actor)
        {
            if (actor.Value == 0 || SceneManager.SceneOf(actor) is null)
                return "Select a scene actor";
            if (ArchetypeDriver.IsCompositionActor(actor))
                return "Composition Actors belong to their archetype";
            if (PrefabInstances.IsRoot(actor))
                return "It's already a prefab instance (use Save as Variant...)";
            if (PrefabInstances.MemberOf(actor) is not null)
                return "It's part of a prefab instance; unpack the instance first";
            if (PlayMode.IsActive)
                return "Stop play mode first";
            return null;
        }

        public static void FromActor(ActorID actor, string folder)
        {
            if (FromActorBlockedReason(actor) is string why)
            {
                Debug.LogWarning($"[Prefabs] {why}");
                return;
            }
            PromptSave("Convert to Prefab", $"From {ActorTree.GetName(actor)} and its children", folder, ActorTree.GetName(actor),
                path => WriteFromActor(actor, path), _ => Selection.Set(actor));
        }

        // The actors Convert to Prefab takes from picked items (the selection): the scene actors of the pressed one's scene,
        // without those under another picked actor.
        public static List<ActorID> ConvertTargets(IEnumerable<object> picked, ActorID pressed) =>
            HierarchyPanel.Payload(picked, pressed).Items.OfType<ActorID>().ToList();

        // Why the actors can't become one prefab, or null. One actor becomes the prefab's root; several go under a new root.
        public static string? FromActorsBlockedReason(IReadOnlyList<ActorID> actors)
        {
            if (actors.Count == 0)
                return "Select scene actors";
            if (actors.Count == 1)
                return FromActorBlockedReason(actors[0]);
            if (PlayMode.IsActive)
                return "Stop play mode first";
            if (SceneManager.SceneOf(actors[^1]) is not { } scene)
                return "Select scene actors";
            foreach (ActorID actor in actors)
            {
                if (SceneManager.SceneOf(actor) != scene)
                    return "The actors need to be in one scene";
                if (ArchetypeDriver.IsCompositionActor(actor))
                    return "Composition Actors belong to their archetype";
                if (PrefabInstances.MemberOf(actor) is not null)
                    return $"{ActorTree.GetName(actor)} is part of a prefab instance; unpack the instance first";
                if (SceneManager.MoveBlockedReason(scene, actor) is string why)
                    return why;
            }
            return ActorPlace.Beside(actors[^1]).IsLocked ? "The parent or group of the new root is locked" : null;
        }

        // Asks for the name, then makes the prefab: from the actor itself, or from a new root holding the actors.
        public static void FromActors(IReadOnlyList<ActorID> actors, string folder)
        {
            if (actors.Count == 1)
            {
                FromActor(actors[0], folder);
                return;
            }
            if (FromActorsBlockedReason(actors) is string why)
            {
                Debug.LogWarning($"[Prefabs] {why}");
                return;
            }
            List<ActorID> taken = actors.ToList();
            PromptSave("Convert to Prefab", $"{taken.Count} actors under a new root: {ListNames(taken)}", folder, "New Prefab",
                path => WriteFromActors(taken, path));
        }

        // A new root actor (named after the file, beside the last actor, at the actors' centre) takes the actors with their
        // world poses, then becomes the prefab's root and its instance.
        public static string? WriteFromActors(IReadOnlyList<ActorID> actors, string path)
        {
            if (actors.Count == 1)
                return WriteFromActor(actors[0], path);
            if (FromActorsBlockedReason(actors) is string why)
            {
                Debug.LogWarning($"[Prefabs] {why}");
                return null;
            }
            EditorScene scene = SceneManager.SceneOf(actors[^1])!;
            Vector3 sum = default;
            int posed = 0;
            foreach (ActorID actor in actors)
                if (ActorRegistry.TryGet(actor, out Actor? owner) && owner.Transform is Transform transform && transform.IsValid)
                {
                    Vector3 position = transform.World.Position;
                    sum = new Vector3(sum.x + position.x, sum.y + position.y, sum.z + position.z);
                    posed++;
                }
            if (SceneManager.CreateActor(Path.GetFileNameWithoutExtension(path), ActorPlace.Beside(actors[^1])) is not { } root)
                return null;
            TransformData world = TransformData.Identity;
            if (posed > 0)
                world.Position = new Vector3(sum.x / posed, sum.y / posed, sum.z / posed);
            root.AddTransform().World = world;
            (int moved, string? refused) = SceneManager.MoveItems(scene, actors.Cast<object>().ToList(), root.ID.Value, string.Empty, null, false);
            if (moved == 0)
            {
                SceneManager.Destroy(root.ID);
                Debug.LogWarning($"[Prefabs] No actor could move under the new root: {refused}");
                return null;
            }
            if (refused is not null)
                Debug.LogWarning($"[Prefabs] {actors.Count - moved} actor(s) stayed out of the prefab: {refused}");
            string? written = WriteFromActor(root.ID, path);
            if (written is not null)
            {
                Selection.Set(root.ID);
                Debug.Log($"[Prefabs] Converted {moved} actor(s) into {path} under {ActorTree.GetName(root.ID)}");
            }
            return written;
        }

        // Writes the actor's tree as a prefab (actor ids = their scene ids) and turns the tree into an instance of it.
        internal static string? WriteFromActor(ActorID root, string path)
        {
            if (SceneManager.SceneOf(root) is not { } scene || scene.IdOf(root) is not string rootId)
                return null;
            PrefabAsset asset = new() { Meta = PrefabFiles.NewMeta(), Root = rootId };
            Dictionary<ulong, string> paths = new();
            void Walk(ActorID actor, string parentId)
            {
                string id = scene.IdOf(actor) ?? SceneAsset.NewActorId();
                if (actor.Value != root.Value && PrefabInstances.OfRoot(actor) is { } inner)
                {
                    PrefabInstanceAsset nested = new() { Id = id, Prefab = inner.Guid, Parent = parentId, Name = ActorTree.GetName(actor) };
                    nested.Overrides.AddRange(PrefabInstances.Capture(inner).Select(o => o.Clone()));
                    if (ActorRegistry.TryGet(actor, out Actor? owner) && owner.Transform is Transform transform && transform.IsValid)
                    {
                        TransformData local = transform.Local;
                        nested.HasTransform = true;
                        nested.Position = new[] { local.PositionX, local.PositionY, local.PositionZ };
                        nested.Rotation = new[] { local.RotationX, local.RotationY, local.RotationZ, local.RotationW };
                        nested.Scale = new[] { local.ScaleX, local.ScaleY, local.ScaleZ };
                    }
                    asset.Instances.Add(nested);
                    foreach ((ulong member, string memberPath) in inner.Paths)
                        paths[member] = id + "/" + memberPath;
                    return;
                }
                SceneActorAsset saved = SceneManager.CaptureActor(scene, actor, id, parentId);
                saved.Group = string.Empty;
                saved.Extra.Remove(PrefabLink.Key);
                if (actor.Value == root.Value)
                {
                    saved.Parent = string.Empty;
                    saved.Position = new[] { 0.0f, 0.0f, 0.0f };
                }
                asset.Actors.Add(saved);
                paths[actor.Value] = id;
                List<ActorID> children = new();
                ActorTree.GetChildren(actor, children);
                foreach (ActorID child in children)
                    Walk(child, id);
            }
            Walk(root, string.Empty);
            Dictionary<string, string> local = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong member, string memberPath) in paths)
                if (scene.IdOf(new ActorID(member)) is string sceneId)
                    local[sceneId] = memberPath;
            JsonNode? Map(JsonValue value) => value.TryGetValue(out string? sceneId) && local.TryGetValue(sceneId, out string? memberPath)
                ? JsonValue.Create(memberPath) : value.DeepClone();
            foreach (SceneComponentAsset component in asset.Actors.SelectMany(a => a.Components))
            {
                ActorRef.MapIds(component.Fields, Map);
                foreach (JsonObject data in component.Data)
                    ActorRef.MapIds(data, Map);
            }
            List<string> errors = asset.Validate();
            if (errors.Count > 0)
            {
                Debug.LogError($"[Prefabs] {ActorTree.GetName(root)} can't become a prefab: {string.Join("; ", errors)}");
                return null;
            }
            if (!PrefabFiles.Write(asset, path) || PrefabFiles.GuidOf(asset) is not string guid)
                return null;
            PrefabInstances.Adopt(scene, root, guid, paths);
            Debug.Log($"[Prefabs] Created {path} from {ActorTree.GetName(root)}: {asset.Actors.Count} actor(s), {asset.Instances.Count} nested prefab(s)");
            return path;
        }

        public static void Empty(string folder) =>
            AssetCreate.Prompt(AssetKind.Prefab, "Create Prefab", folder, "New Prefab", Extension, (target, file) =>
            {
                SceneActorAsset root = new() { Id = SceneAsset.NewActorId(), Name = Path.GetFileNameWithoutExtension(file), HasTransform = true };
                PrefabAsset asset = new() { Meta = PrefabFiles.NewMeta(), Root = root.Id };
                asset.Actors.Add(root);
                string path = target + "/" + file;
                return PrefabFiles.Write(asset, path) ? path : null;
            }, path => PrefabEditorPanel.Open(path));

        // A variant of a prefab, next to it, opened in the Prefab Editor.
        public static void Variant(string basePath)
        {
            if (ProjectService.Assets?.GuidOf(basePath) is not string baseGuid)
                return;
            PromptSave("Create Variant", $"Variant of {basePath}", FolderOf(basePath), AssetNames.DisplayName(basePath) + "_Variant",
                path =>
                {
                    PrefabAsset asset = new() { Meta = PrefabFiles.NewMeta(), Base = baseGuid };
                    if (!PrefabFiles.Write(asset, path))
                        return null;
                    Debug.Log($"[Prefabs] Created variant {path} of {basePath}");
                    return path;
                }, path =>
                {
                    Selection.Set(new AssetRef(path));
                    PrefabEditorPanel.Open(path);
                });
        }

        // A variant from an instance: the instance's overrides become the variant's, and the instance is relinked to it
        // with nothing left to override.
        public static void SaveAsVariant(PrefabInstance instance)
        {
            if (PrefabCache.PathOf(instance.Guid) is not string basePath)
                return;
            PromptSave("Save as Variant", $"{ActorTree.GetName(instance.Root)}'s overrides on {basePath}", FolderOf(basePath), instance.Name + "_Variant",
                path => WriteVariant(instance, path));
        }

        internal static string? WriteVariant(PrefabInstance instance, string path)
        {
            PrefabAsset asset = new() { Meta = PrefabFiles.NewMeta(), Base = instance.Guid };
            asset.Overrides.AddRange(PrefabInstances.Capture(instance).Select(o => o.Clone()));
            if (!PrefabFiles.Write(asset, path) || PrefabFiles.GuidOf(asset) is not string guid)
                return null;
            PrefabInstances.Relink(instance, guid, Array.Empty<PrefabOverride>());
            Debug.Log($"[Prefabs] Saved {ActorTree.GetName(instance.Root)} as variant {path} ({asset.Overrides.Count} override(s))");
            return path;
        }
    }

    // The Tools ribbon's Scene > Prefabs group and the Navigator entries for prefabs.
    public static class PrefabCommands
    {
        private static string NavigatorFolder => ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder;

        internal static string? SelectedPrefab() =>
            Selection.Objects.OfType<AssetRef>().Where(a => !string.IsNullOrEmpty(a.Path) && PrefabAsset.IsPrefab(a.Path)).Select(a => a.Path).LastOrDefault();

        private static List<ActorID> SelectedTargets() => PrefabCreate.ConvertTargets(Selection.Objects, Selection.ActiveActor);

        [ToolButton("Convert to Prefab", OpensUI = true, Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), Priority = 10,
            Validate = nameof(SelectionCanBecomePrefab), Tooltip = "Save the selection as a prefab (.xcf) in the Navigator's folder: one actor becomes its root, several go under a new root; the root becomes an instance of it")]
        public static void CreateFromSelection() => PrefabCreate.FromActors(SelectedTargets(), NavigatorFolder);

        [ToolValidator]
        public static ToolUsability SelectionCanBecomePrefab() =>
            PrefabCreate.FromActorsBlockedReason(SelectedTargets()) is null ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolButton("Add Selected Prefab", Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), Priority = 20,
            Validate = nameof(PrefabSelected), Tooltip = "Place an instance of the selected prefab next to the selected actor or group, else in the selected scene")]
        public static void AddSelected()
        {
            if (SelectedPrefab() is string path)
                SceneCommands.Select(PrefabInstances.Place(path, SceneManager.CurrentPlace()));
        }

        [ToolValidator]
        public static ToolUsability HasProject() => ProjectService.Assets is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolValidator]
        public static ToolUsability PrefabSelected() => SelectedPrefab() is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolButton("Create Empty Prefab", OpensUI = true, Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), Priority = 30,
            Validate = nameof(HasProject), Tooltip = "Create a prefab with one actor in the Navigator's folder and open it in the Prefab Editor")]
        [ContextMenuButton("Create Prefab", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Prefab), Priority = 31,
            Validate = nameof(HasProject), Tooltip = "Create a prefab with one actor in the Navigator's folder and open it in the Prefab Editor")]
        public static void CreateEmpty() => PrefabCreate.Empty(NavigatorFolder);

        [ToolButton("Edit Prefab", OpensUI = true, Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), Priority = 40,
            Validate = nameof(PrefabSelected), Tooltip = "Open the selected prefab in the Prefab Editor")]
        [ContextMenuButton("Edit Prefab", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Prefab), Priority = 32,
            Validate = nameof(PrefabSelected), Tooltip = "Open the selected prefab in the Prefab Editor")]
        public static void Edit()
        {
            if (SelectedPrefab() is string path)
                PrefabEditorPanel.Open(path);
        }

        [ToolButton("Create Variant", OpensUI = true, Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), IconColor = "#B48CF0", Priority = 50,
            Validate = nameof(PrefabSelected), Tooltip = "Create a variant of the selected prefab: it starts as the prefab and records only what it changes")]
        [ContextMenuButton("Create Variant", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.Prefab), IconColor = "#B48CF0", Priority = 33,
            Validate = nameof(PrefabSelected), Tooltip = "Create a variant of the selected prefab: it starts as the prefab and records only what it changes")]
        public static void CreateVariant()
        {
            if (SelectedPrefab() is string path)
                PrefabCreate.Variant(path);
        }

        [ToolButton("Unpack Prefab", Category = "Scene", Group = "Prefabs", Icon = nameof(Icon.Prefab), Priority = 60,
            Validate = nameof(InstanceSelected), Tooltip = "Turn the selected prefab instance into plain scene actors")]
        public static void Unpack()
        {
            if (PrefabInstances.OfRoot(Selection.ActiveActor) is { } instance)
                PrefabInstances.Unpack(instance);
        }

        [ToolValidator]
        public static ToolUsability InstanceSelected() =>
            PrefabInstances.OfRoot(Selection.ActiveActor) is not null && !PlayMode.IsActive ? ToolUsability.Usable : ToolUsability.Unusable;
    }
}
