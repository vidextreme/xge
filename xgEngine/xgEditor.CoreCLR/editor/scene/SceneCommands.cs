// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Actors", Width = 170.0f, Priority = 5, Tooltip = "Add actors to the scene")]

namespace xgEditor.CoreCLR
{
    // File menu scene entries, the Tools ribbon's Scene > Actors group, and the Hierarchy's context menu.
    public static class SceneCommands
    {
        private static bool _registered;

        // Command ids of the shortcuts the context menus show.
        public const string CreateId = "xgEditor.CoreCLR.SceneCommands.CreateEmpty";
        public const string CopyId = "xgEditor.CoreCLR.SceneCommands.CopySelected";
        public const string PasteId = "xgEditor.CoreCLR.SceneCommands.PasteCopied";
        public const string DuplicateId = "xgEditor.CoreCLR.SceneCommands.DuplicateSelected";
        public const string RemoveId = "xgEditor.CoreCLR.SceneCommands.RemoveSelectedActors";

        public static void RegisterMenus()
        {
            if (_registered)
                return;
            _registered = true;
            Menu.Add("File/New Scene", () => SceneDialogs.Guard(SceneManager.New));
            Menu.Add("File/Open Scene...", SceneDialogs.OpenPicker);
            Menu.Add("File/Load Scene Additive...", () => SceneDialogs.OpenPicker(true));
            Menu.Add("File/Save Scene", () => SceneManager.Save());
            Menu.Add("File/Save Scene As...", () =>
            {
                if (SceneManager.Active is { } scene)
                    SceneDialogs.OpenSaveAs(scene);
            });
        }

        [ToolButton("Create Actor", Shortcut = "Ctrl+Shift+N", Category = "Scene", Group = "Actors", Icon = nameof(Icon.Actor), Priority = 10,
            Tooltip = "Add an empty actor next to the selected actor or group, else to the selected scene")]
        public static void CreateEmpty() => Select(SceneManager.CreateActor("Actor", SceneManager.CurrentPlace()));

        [ToolButton("Create Child Actor", Category = "Scene", Group = "Actors", Icon = nameof(Icon.Actor), Priority = 12,
            Validate = nameof(HasInside), Tooltip = "Add an empty actor under the selected actor, or in the selected group")]
        public static void CreateChild()
        {
            if (SceneManager.CurrentInside() is { } place)
                Select(SceneManager.CreateActor("Actor", place));
        }

        [ToolButton("Create Camera", Category = "Scene", Group = "Actors", Icon = nameof(Icon.Camera), Priority = 15,
            Tooltip = "Add a camera actor next to the selected actor or group, else to the selected scene")]
        public static void CreateCamera() => Select(SceneManager.CreateCamera(SceneManager.CurrentPlace()));

        [ToolButton("Create Point Light", Category = "Scene", Group = "Actors", Icon = nameof(Icon.PointLight), Priority = 16,
            Tooltip = "Add a light that shines in every direction, next to the selected actor or group, else to the selected scene")]
        public static void CreatePointLight() => Select(SceneManager.CreateLight(LightType.Point, SceneManager.CurrentPlace()));

        [ToolButton("Create Spot Light", Category = "Scene", Group = "Actors", Icon = nameof(Icon.SpotLight), Priority = 17,
            Tooltip = "Add a light that shines in a cone, pointing down, next to the selected actor or group, else to the selected scene")]
        public static void CreateSpotLight() => Select(SceneManager.CreateLight(LightType.Spot, SceneManager.CurrentPlace()));

        [ToolButton("Create Directional Light", Category = "Scene", Group = "Actors", Icon = nameof(Icon.DirectionalLight), Priority = 18,
            Tooltip = "Add a sun: it lights everything from one direction, next to the selected actor or group, else to the selected scene")]
        public static void CreateDirectionalLight() => Select(SceneManager.CreateLight(LightType.Directional, SceneManager.CurrentPlace()));

        [ToolButton("Add Selected Archetype", Category = "Scene", Group = "Actors", Icon = nameof(Icon.Blocks), Priority = 20,
            Validate = nameof(ArchetypeSelected), Tooltip = "Add an actor that draws the selected archetype (.xco)")]
        public static void AddSelectedObject()
        {
            if (SelectedArchetype() is string path)
                Select(SceneManager.CreateFromArchetype(path, SceneManager.CurrentPlace()));
        }

        [ToolValidator]
        public static ToolUsability HasInside() => SceneManager.CurrentInside() is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        internal static void Select(Actor? created)
        {
            if (created is not null)
                Selection.Set(created.ID);
        }

        [ToolButton("Copy", Shortcut = "Ctrl+C", ShortcutContext = CopyContext, Category = "Scene", Group = "Actors", Icon = nameof(Icon.Copy), Priority = 22,
            AllowLocked = true, Validate = nameof(CanCopy), Tooltip = "Copy the selected actors and groups with everything in them, as JSON text")]
        public static void CopySelected() => SceneManager.Copy(Selection.Objects);

        [ToolButton("Paste", Shortcut = "Ctrl+V", ShortcutContext = CopyContext, Category = "Scene", Group = "Actors", Icon = nameof(Icon.Paste), Priority = 23,
            AllowLocked = true, Validate = nameof(CanPaste), Hint = nameof(PasteHint), Tooltip = "Paste the copied actors and groups next to the selected actor or group, else in the selected scene")]
        public static void PasteCopied() => Paste(SceneManager.CurrentPlace(), Selection.ActiveObject);

        [ToolButton("Duplicate", Shortcut = "Ctrl+D", ShortcutContext = CopyContext, Category = "Scene", Group = "Actors", Icon = nameof(Icon.Duplicate), Priority = 25,
            Validate = nameof(CanDuplicate), Tooltip = "Copy the selected actors and groups with everything in them, next to them")]
        public static void DuplicateSelected() => Duplicate(Selection.Objects);

        // Copy, Paste and Duplicate work in these panels.
        private const string CopyContext = "Hierarchy, Scene";

        [ToolValidator]
        public static ToolUsability CanCopy() => Usable(Selection.Objects.Any(i => SceneManager.CopyBlockedReason(i) is null));

        [ToolValidator]
        public static ToolUsability CanPaste() => Usable(SceneManager.PasteBlockedReason(SceneManager.CurrentPlace()) is null);

        [ToolValidator]
        public static ToolUsability CanDuplicate() => Usable(Selection.Objects.Any(i => SceneManager.DuplicateBlockedReason(i) is null));

        private static NameHint PasteHint() => SceneManager.PasteHint(SceneManager.CurrentPlace());

        private static ToolUsability Usable(bool usable) => usable ? ToolUsability.Usable : ToolUsability.Unusable;

        // Pastes the clipboard as one undo step and selects the new items.
        public static void Paste(ActorPlace place, object? after = null)
        {
            if (!SceneManager.ReadClipboard())
            {
                Debug.LogWarning($"[Scenes] {SceneManager.PasteBlockedReason(place)}");
                return;
            }
            using IDisposable? step = Subsystem.Get<Tools>()?.Undo.Group($"Paste {SceneManager.ClipboardLabel}");
            SelectItems(SceneManager.Paste(place, after));
        }

        // Copies actors and groups (ActorID, GroupRef) next to themselves as one undo step and selects the copies.
        public static void Duplicate(IEnumerable<object> items)
        {
            List<object> sources = items.Where(i => SceneManager.DuplicateBlockedReason(i) is null).ToList();
            string label = sources.Count != 1 ? $"{sources.Count} Items"
                : sources[0] is GroupRef group ? SceneManager.Resolve(group)!.Value.Group.Name : ActorTree.GetName((ActorID)sources[0]);
            using IDisposable? step = Subsystem.Get<Tools>()?.Undo.Group($"Duplicate {label}");
            SelectItems(SceneManager.Duplicate(sources));
        }

        private static void SelectItems(List<object> items)
        {
            if (items.Count > 0)
                Selection.Set(items.ToArray());
        }

        [ToolButton("Remove Actor", Shortcut = "Del", ShortcutContext = "Hierarchy", OpensUI = true, Category = "Scene", Group = "Actors", Icon = nameof(Icon.Trash), Priority = 30,
            Validate = nameof(ActorsRemovable), Tooltip = "Remove the selected scene actors and their children (asks first)")]
        public static void RemoveSelectedActors() => ConfirmRemoveActors(RemovableActors(Selection.Actors));

        [ToolButton("Remove Group", OpensUI = true, Category = "Scene", Group = "Actors", Icon = nameof(Icon.Trash), Priority = 40,
            Validate = nameof(GroupRemovable), Tooltip = "Remove the group selected in the Hierarchy; its actors and groups move up (asks first)")]
        public static void RemoveSelectedGroup()
        {
            if (SceneManager.SelectedGroup is { } target)
                ConfirmRemoveGroup(target.Scene, target.Group);
        }

        [ToolValidator]
        public static ToolUsability ActorsRemovable() => RemovableActors(Selection.Actors).Count > 0 ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolValidator]
        public static ToolUsability GroupRemovable() =>
            SceneManager.SelectedGroup is { } target && !SceneManager.IsGroupLocked(target.Scene, target.Group.Id) ? ToolUsability.Usable : ToolUsability.Unusable;

        // Scene members that can be removed (no Composition Actors, nothing locked), without those under another one.
        public static List<ActorID> RemovableActors(IEnumerable<ActorID> actors)
        {
            HashSet<ulong> candidates = actors.Where(a => a.Value != 0 && SceneManager.IsMember(a) && !ArchetypeDriver.IsCompositionActor(a)
                && !ActorEditorState.IsLockedInSubtree(a)).Select(a => (ulong)a.Value).ToHashSet();
            List<ActorID> result = new();
            foreach (ulong id in candidates)
            {
                bool nested = false;
                for (ActorID? parent = ActorTree.GetParent(new ActorID(id)); parent is { } p && p.Value != 0 && !nested; parent = ActorTree.GetParent(p))
                    nested = candidates.Contains(p.Value);
                if (!nested)
                    result.Add(new ActorID(id));
            }
            return result;
        }

        public static void ConfirmRemoveActors(IReadOnlyList<ActorID> actors)
        {
            if (actors.Count == 0)
                return;
            string first = ActorTree.GetName(actors[0]);
            bool children = actors.Any(a => ActorTree.ChildCount(a) > 0);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = actors.Count == 1 ? "Remove Actor" : "Remove Actors",
                Message = actors.Count == 1 ? $"Remove {first}?" : $"Remove {actors.Count} actors?",
                Detail = children ? "Their children are removed too." : "Its components and values are lost.",
                DrawPreview = (draw, rect) => (actors.Count == 1 ? EditorIcons.OfActor(actors[0]) : new ComponentIcon(Icon.Actor, null, Style.Color(StyleColor.IconObject))).Draw(draw, rect.Center, 28.0f),
                Confirm = () =>
                {
                    int removed = 0;
                    foreach (ActorID actor in actors.ToArray())
                        if (SceneManager.Destroy(actor))
                            ++removed;
                    if (removed > 0)
                        Selection.Clear();
                    Debug.Log($"[Debug] Removed {removed} actor(s)");
                },
            });
        }

        public static void ConfirmRemoveGroup(EditorScene scene, SceneGroup group)
        {
            SceneGroup? parent = scene.FindGroup(group.Parent);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Group",
                Message = $"Remove the group {group.Name}?",
                Detail = $"Its actors and groups move up to {parent?.Name ?? (scene.OwnerOf(group) is var owner && owner != 0 ? ActorTree.GetName(new ActorID(owner)) : scene.Name)}.",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Group, rect.Center, 28.0f, HierarchyStyle.GroupIcon),
                Confirm = () =>
                {
                    if (SceneManager.DeleteGroup(scene, group))
                    {
                        Selection.Remove(SceneManager.RefOf(scene, group));
                        Debug.Log($"[Debug] Removed group {group.Name}");
                    }
                },
            });
        }

        [ToolValidator]
        public static ToolUsability ArchetypeSelected() => SelectedArchetype() is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        internal static string? SelectedArchetype() =>
            Selection.Objects.OfType<AssetRef>().Where(a => !string.IsNullOrEmpty(a.Path) && ArchetypeAsset.IsArchetype(a.Path)).Select(a => a.Path).LastOrDefault();
    }

    // The Hierarchy's right-click menu: create actors in the scene (next to a clicked scene actor, or under it), add the
    // selected .xco, rename and delete scene actors.
    public sealed class SceneContextMenu : IContextMenuTool
    {
        // The shared Rename dialog for a scene actor: its parent path as context, the object icon as preview.
        public static void RenameActor(ActorID actor)
        {
            List<string> path = new();
            for (ActorID? parent = ActorTree.GetParent(actor); parent is { } p && path.Count < 64; parent = ActorTree.GetParent(p))
                path.Insert(0, ActorTree.GetName(p));
            string scene = SceneManager.SceneOf(actor)?.Name ?? "Scene";
            RenameDialog.Open(new RenameRequest
            {
                Title = "Rename Actor",
                Context = string.Join(" / ", path.Prepend(scene)),
                Name = ActorTree.GetName(actor),
                DrawPreview = (draw, rect) => EditorIcons.OfActor(actor).Draw(draw, rect.Center, 28.0f),
                Commit = name => SceneManager.Rename(actor, name) ? null : "Only scene actors can be renamed",
            });
        }

        private static readonly LightType[] _lights = { LightType.Point, LightType.Spot, LightType.Directional };

        public const string ItemSource = "hierarchy.item";
        public const string BackgroundSource = "hierarchy.background";

        public string ContextMenuGroup => "Scene";

        // The name cut with "..." so the whole label fits a wide menu row and its end stays visible.
        private static string Label(string prefix, string name, string suffix)
        {
            string label = prefix + name + suffix;
            for (int length = name.Length - 1; length > 0 && Gui.MeasureText(label).x > ContextMenu.LabelWidth; length--)
                label = prefix + name[..length].TrimEnd() + "..." + suffix;
            return label;
        }

        private static void SceneItems(ContextMenu menu, EditorScene scene)
        {
            bool editing = !PlayMode.IsActive;
            menu.Separator();
            menu.Item("Save Scene", Icon.Save, () => SceneManager.Save(scene), enabled: editing, tooltip: editing ? scene.Path ?? "Asks for a file" : "Stop play mode first");
            menu.Item("Load Scene Additive...", Icon.Scene, () => SceneDialogs.OpenPicker(true), enabled: editing,
                tooltip: editing ? "Loads another scene next to the open ones" : "Stop play mode first", keywords: "open add");
            bool several = SceneManager.Scenes.Count > 1;
            menu.Item("Unload Scene", Icon.Trash, () => SceneDialogs.ConfirmUnload(scene), enabled: editing && several,
                tooltip: !editing ? "Stop play mode first" : several ? "Takes the scene and its actors away; the file stays" : "The only open scene can't be unloaded", keywords: "close remove");
        }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source is ItemSource or BackgroundSource or VisibilityContextMenu.GroupSource ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            ActorID? target = context.Source == ItemSource && context.Targets.FirstOrDefault() is ActorID actor ? actor : null;
            bool member = target is { } t && SceneManager.IsMember(t);
            ActorPlace place;
            ActorPlace? inside = null;
            string insideLabel = string.Empty;
            if (target is { } row)
            {
                place = ActorPlace.Beside(row);
                if (member)
                    inside = ActorPlace.Under(row);
            }
            else if (context.Source == VisibilityContextMenu.GroupSource && context.TryGet(out SceneGroup? group) && context.TryGet(out EditorScene? owner)
                && group is not null && owner is not null)
            {
                place = ActorPlace.Beside(owner, group);
                inside = ActorPlace.In(owner, group);
            }
            else if (context.TryGet(out EditorScene? scene))
            {
                place = ActorPlace.Root(scene);
            }
            else
            {
                place = SceneManager.CurrentPlace();
                inside = SceneManager.CurrentInside();
            }
            if (inside is { Group: { } insideGroup })
                insideLabel = Label("Create Actor in ", insideGroup.Name, " (Group)");
            else if (inside is { Parent: { } parent })
                insideLabel = Label("Create Child Actor of ", ActorTree.GetName(parent), " (Actor)");

            bool open = !place.IsLocked;
            string where = open ? $"Adds to {place.Path}" : $"{place.Path} is locked";
            menu.Item("Create Actor", Icon.Actor, () => SceneCommands.Select(SceneManager.CreateActor("Actor", place)), enabled: open, tooltip: where,
                shortcut: ContextMenu.ShortcutOf(SceneCommands.CreateId), keywords: "new add");
            if (inside is { } inner)
            {
                bool innerOpen = !inner.IsLocked;
                menu.Item(insideLabel, Icon.Actor, () => SceneCommands.Select(SceneManager.CreateActor("Actor", inner)), enabled: innerOpen,
                    tooltip: innerOpen ? $"Adds to {inner.Path}" : $"{inner.Path} is locked", keywords: "new add");
            }
            menu.Item("Create Camera", Icon.Camera, () => SceneCommands.Select(SceneManager.CreateCamera(place)), enabled: open, tooltip: where, keywords: "new add");
            foreach (LightType type in _lights)
                menu.Item($"Create {type} Light", EditorIcons.OfLight(type), () => SceneCommands.Select(SceneManager.CreateLight(type, place)), enabled: open, tooltip: where, keywords: "new add lamp sun");
            string? objectPath = SceneCommands.SelectedArchetype();
            menu.Item(objectPath is null ? "Add Selected Archetype" : $"Add {AssetNames.DisplayName(objectPath)}", Icon.Blocks, () =>
            {
                if (objectPath is not null)
                    SceneCommands.Select(SceneManager.CreateFromArchetype(objectPath, place));
            }, enabled: open && objectPath is not null, tooltip: objectPath is null ? "Select an archetype (.xco) in the Navigator first" : where);
            if (context.Source == BackgroundSource && context.TryGet(out EditorScene? clicked) && clicked is not null)
                SceneItems(menu, clicked);
            if (target is not { } chosen)
                return;
            bool composed = ArchetypeDriver.IsCompositionActor(chosen);
            string why = composed ? "Composition Actors belong to their object" : "Only scene actors can be changed here";
            menu.Separator();
            menu.Item("Rename...", Icon.File, () => RenameActor(chosen), enabled: member && !composed, tooltip: member && !composed ? null : why);
            List<ActorID> removable = SceneCommands.RemovableActors(Selection.Contains(chosen) ? Selection.Actors.Append(chosen) : new[] { chosen });
            menu.Item(removable.Count > 1 ? $"Remove {removable.Count} Actors" : "Remove Actor", Icon.Trash, () => SceneCommands.ConfirmRemoveActors(removable),
                enabled: member && !composed && removable.Count > 0, tooltip: member && !composed ? removable.Count > 0 ? null : "The actor or one under it is locked" : why,
                shortcut: ContextMenu.ShortcutOf(SceneCommands.RemoveId));
        }
    }
}
