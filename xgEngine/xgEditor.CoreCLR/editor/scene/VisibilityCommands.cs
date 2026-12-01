// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Visibility", Width = 170.0f, Priority = 6, Tooltip = "Editor visibility and locks (the Scene view only; the game is unaffected)")]

namespace xgEditor.CoreCLR
{
    // Tools ribbon Scene > Visibility: the Show Hidden Actors override and the selection's hide and lock toggles.
    public static class VisibilityCommands
    {
        [ToolToggle("Show Hidden Actors", Category = "Scene", Group = "Visibility", Icon = nameof(Icon.Eye), Priority = 10, AllowLocked = true,
            State = nameof(ShowingHidden), Tooltip = "The Scene view draws hidden actors too; every actor keeps its own visibility")]
        public static bool ShowHidden(bool requested)
        {
            ActorEditorState.ShowHidden = requested;
            return requested;
        }

        [ToolToggle("Hide Selected", Category = "Scene", Group = "Visibility", Icon = nameof(Icon.EyeOff), Priority = 20, AllowLocked = true,
            Validate = nameof(HasActors), State = nameof(SelectionHidden), Tooltip = "Hide the selected actors in the Scene view (the game still draws them)")]
        public static bool HideSelected(bool requested)
        {
            ActorEditorState.SetHidden(Selection.Actors, requested);
            return requested;
        }

        [ToolToggle("Lock Selected", Category = "Scene", Group = "Visibility", Icon = nameof(Icon.Lock), Priority = 30, AllowLocked = true,
            Validate = nameof(HasActors), State = nameof(SelectionLocked), Tooltip = "Lock the selected actors: they stay selectable, but nothing edits them")]
        public static bool LockSelected(bool requested)
        {
            ActorEditorState.SetLocked(Selection.Actors, requested);
            return requested;
        }

        public static bool ShowingHidden() => ActorEditorState.ShowHidden;

        public static bool SelectionHidden() => Selection.Actors.Count > 0 && Selection.Actors.All(ActorEditorState.IsHidden);

        public static bool SelectionLocked() => Selection.Actors.Count > 0 && Selection.Actors.All(ActorEditorState.IsLocked);

        [ToolValidator]
        public static ToolUsability HasActors() => Selection.Actors.Count > 0 ? ToolUsability.Usable : ToolUsability.Unusable;
    }

    // The Hierarchy's lock, visibility and group entries: on actors (hierarchy.item), groups (hierarchy.group: targets
    // the SceneGroup and its EditorScene) and scene headers (hierarchy.background with the EditorScene as target).
    public sealed class VisibilityContextMenu : IContextMenuTool
    {
        public const string GroupSource = "hierarchy.group";

        public string ContextMenuGroup => "Visibility";
        public int ContextMenuPriority => 10;
        public bool AllowLocked => true;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source is SceneContextMenu.ItemSource or SceneContextMenu.BackgroundSource or GroupSource ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            EditorScene? scene = context.Targets.OfType<EditorScene>().FirstOrDefault();
            if (context.Source == GroupSource && context.Targets.OfType<SceneGroup>().FirstOrDefault() is { } group && scene is not null)
                GroupEntries(menu, scene, group, context.Owner as HierarchyPanel);
            else if (context.Source == SceneContextMenu.ItemSource && context.Targets.FirstOrDefault() is ActorID actor)
                ActorEntries(menu, actor, context.Owner as HierarchyPanel);
            else if (context.Source == SceneContextMenu.BackgroundSource)
                SceneEntries(menu, scene ?? SceneManager.SelectedGroup?.Scene ?? SceneManager.Active, scene is null ? SceneManager.SelectedGroup?.Group : null);
        }

        // Lock and visibility apply to the selection when the clicked actor is part of it.
        private static IReadOnlyList<ActorID> Targets(ActorID actor) => Selection.Contains(actor) ? Selection.Actors : new[] { actor };

        private static void ActorEntries(ContextMenu menu, ActorID actor, HierarchyPanel? hierarchy)
        {
            IReadOnlyList<ActorID> targets = Targets(actor);
            bool locked = ActorEditorState.IsLocked(actor);
            bool hidden = ActorEditorState.IsHidden(actor);
            bool composed = ArchetypeDriver.IsCompositionActor(actor);
            menu.Item(locked ? "Unlock" : "Lock", locked ? Icon.Unlock : Icon.Lock, () => ActorEditorState.SetLocked(targets, !locked),
                enabled: !composed, tooltip: composed ? "Composition Actors are driven by their object" : null);
            menu.Item(hidden ? "Show" : "Hide", hidden ? Icon.Eye : Icon.EyeOff, () => ActorEditorState.SetHidden(targets, !hidden));
            if (hierarchy is not null)
                menu.Item("Change Icon...", Icon.Image, () => hierarchy.OpenIconPicker(actor), enabled: EditorIcons.CanEdit(actor),
                    tooltip: composed ? "Composition Actors keep their archetype icon" : ActorEditorState.IsLockedInHierarchy(actor) ? "The actor is locked" : null);

            if (SceneManager.SceneOf(actor) is not { } scene || !IsRoot(actor))
                return;
            bool movable = !ActorEditorState.IsLockedInHierarchy(actor) && !scene.Locked;
            string? why = movable ? null : "Unlock the actor, its group and the scene first";
            menu.Separator();
            ActorID[] roots = targets.Where(a => SceneManager.SceneOf(a) == scene && IsRoot(a)).ToArray();
            menu.Item("Group Selected", Icon.Group, () => PromptGroup(scene, scene.FindGroup(scene.GroupIdOf(actor)), created =>
            {
                foreach (ActorID root in roots)
                    SceneManager.MoveToGroup(root, created.Id);
            }), enabled: movable, tooltip: why);
            string? current = scene.GroupIdOf(actor);
            if (current is not null)
                menu.Item("Remove from Group", Icon.Group, () =>
                {
                    foreach (ActorID root in roots)
                        SceneManager.MoveToGroup(root, null);
                }, enabled: movable, tooltip: why);
            List<ContextMenu.ListItem> groups = new();
            if (roots.Any(root => scene.GroupIdOf(root) is not null))
                groups.Add(new ContextMenu.ListItem($"{scene.Name} (scene root)", Icon.Globe, () =>
                {
                    foreach (ActorID root in roots)
                        SceneManager.MoveToGroup(root, null);
                }, movable, why));
            foreach (SceneGroup group in scene.Groups)
            {
                bool inside = roots.All(root => string.Equals(scene.GroupIdOf(root), group.Id, StringComparison.OrdinalIgnoreCase));
                bool open = movable && !inside && !SceneManager.IsGroupLocked(scene, group.Id);
                groups.Add(new ContextMenu.ListItem(GroupPath(scene, group), Icon.Group, () =>
                {
                    foreach (ActorID root in roots)
                        SceneManager.MoveToGroup(root, group.Id);
                }, open, open ? null : why ?? (inside ? "Already in this group" : "The group is locked"), HierarchyStyle.GroupIcon));
            }
            menu.List("Move to", groups);
        }

        private static bool IsRoot(ActorID actor) => ActorTree.GetParent(actor) is not { } parent || parent.Value == 0;

        private static void GroupEntries(ContextMenu menu, EditorScene scene, SceneGroup group, HierarchyPanel? hierarchy)
        {
            bool locked = SceneManager.IsGroupLocked(scene, group.Id);
            string? why = locked ? "The group, a parent group or the scene is locked" : null;
            menu.Item("New Group Inside", Icon.Group, () => PromptGroup(scene, group), enabled: !locked, tooltip: why);
            menu.Item("Rename...", Icon.File, () => RenameGroup(scene, group), enabled: !locked, tooltip: why);
            if (hierarchy is not null)
                menu.Item("Change Icon...", Icon.Image, () => hierarchy.OpenIconPicker(scene, group), enabled: !locked, tooltip: why);
            menu.Item("Remove Group", Icon.Trash, () => SceneCommands.ConfirmRemoveGroup(scene, group), enabled: !locked, tooltip: why ?? "Its actors and groups move up");
            menu.Separator();
            menu.Item(group.Locked ? "Unlock" : "Lock", group.Locked ? Icon.Unlock : Icon.Lock, () => SceneManager.SetGroupLocked(scene, group, !group.Locked));
            menu.Item(group.Hidden ? "Show" : "Hide", group.Hidden ? Icon.Eye : Icon.EyeOff, () => SceneManager.SetGroupHidden(scene, group, !group.Hidden));
        }

        private static void SceneEntries(ContextMenu menu, EditorScene? scene, SceneGroup? parent)
        {
            if (scene is null)
                return;
            menu.Item("New Group", Icon.Group, () => PromptGroup(scene, parent), enabled: !SceneManager.IsGroupLocked(scene, parent?.Id),
                tooltip: SceneManager.IsGroupLocked(scene, parent?.Id) ? "The scene or the group is locked" : parent is not null ? $"Adds a group inside {parent.Name}" : null);
            menu.Item(scene.Locked ? "Unlock Scene" : "Lock Scene", scene.Locked ? Icon.Unlock : Icon.Lock, () => SceneManager.SetSceneLocked(scene, !scene.Locked));
            menu.Item(scene.Hidden ? "Show Scene" : "Hide Scene", scene.Hidden ? Icon.Eye : Icon.EyeOff, () => SceneManager.SetSceneHidden(scene, !scene.Hidden));
        }

        public static string GroupPath(EditorScene scene, SceneGroup group)
        {
            List<string> names = new() { group.Name };
            for (SceneGroup? parent = scene.FindGroup(group.Parent); parent is not null && names.Count < 16; parent = scene.FindGroup(parent.Parent))
                names.Insert(0, parent.Name);
            return string.Join(" / ", names);
        }

        // Asks for a new group's name, then creates it under parent (null = the scene root); created runs on the new
        // group. Cancelling creates nothing.
        public static void PromptGroup(EditorScene scene, SceneGroup? parent, Action<SceneGroup>? created = null)
        {
            bool Taken(string name) => scene.Groups.Any(f => string.Equals(f.Parent, parent?.Id ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            CreateDialog.Open(new CreateRequest
            {
                Title = "Create Group",
                Context = parent is null ? scene.Name : scene.Name + " / " + GroupPath(scene, parent),
                Name = CreateDialog.FreeName("New Group", Taken),
                DrawPreview = (draw, rect) => draw.Icon(Icon.Group, rect.Center, 28.0f, HierarchyStyle.GroupIcon),
                Validate = name => Taken(name) ? $"A group named {name} is already here" : null,
                Commit = name =>
                {
                    if (!SceneManager.Scenes.Contains(scene) || (parent is not null && scene.FindGroup(parent.Id) is null))
                        return "The scene or the parent group no longer exists";
                    if (SceneManager.CreateGroup(scene, parent?.Id, name) is not { } group)
                        return "Groups can't be added now (locked, or playing)";
                    created?.Invoke(group);
                    return null;
                },
            });
        }

        // The shared Rename dialog for a group (opened a couple of frames later, after the menu closes).
        public static void RenameGroup(EditorScene scene, SceneGroup group)
        {
            SceneGroup? parent = scene.FindGroup(group.Parent);
            RenameDialog.Open(new RenameRequest
            {
                Title = "Rename Group",
                Context = parent is null ? scene.Name : scene.Name + " / " + GroupPath(scene, parent),
                Name = group.Name,
                DrawPreview = (draw, rect) => draw.Icon(Icon.Group, rect.Center, 28.0f, HierarchyStyle.GroupIcon),
                Commit = name => SceneManager.RenameGroup(scene, group, name) ? null : "The group is locked",
            });
        }
    }
}
