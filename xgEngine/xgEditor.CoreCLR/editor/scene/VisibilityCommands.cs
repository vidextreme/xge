// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Visibility", Width = 170.0f, Priority = 6, Tooltip = "Editor visibility and locks (the Scene view only; the game is unaffected)")]

namespace xgEditor.CoreCLR
{
    // Tools ribbon Scene > Visibility: the Show Hidden Actors override, the lights' ranges and the selection's hide and lock
    // toggles.
    public static class VisibilityCommands
    {
        [ToolToggle("Show Hidden Actors", Category = "Scene", Group = "Visibility", Icon = nameof(Icon.Eye), Priority = 10, AllowLocked = true,
            State = nameof(ShowingHidden), Tooltip = "The Scene view draws hidden actors too; every actor keeps its own visibility")]
        public static bool ShowHidden(bool requested)
        {
            ActorEditorState.ShowHidden = requested;
            return requested;
        }

        [ToolToggle("Show Light Ranges", Shortcut = "L", ShortcutContext = "Scene", Category = "Scene", Group = "Visibility", Icon = nameof(Icon.Light), Priority = 15,
            AllowLocked = true, State = nameof(ShowingLightRanges), Tooltip = "Every light shows its range, cone or direction in the Scene view, not only the selected ones")]
        public static bool ShowLightRanges(bool requested)
        {
            LightGizmos.ShowRanges = requested;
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

        public static bool ShowingLightRanges() => LightGizmos.ShowRanges;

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

        private const string LockKeywords = "unlock protect";
        private const string HideKeywords = "show visible visibility";

        // Lock and visibility apply to the selection when the clicked actor is part of it.
        private static IReadOnlyList<ActorID> Targets(ActorID actor) => Selection.Contains(actor) ? Selection.Actors : new[] { actor };

        private static void ActorEntries(ContextMenu menu, ActorID actor, HierarchyPanel? hierarchy)
        {
            IReadOnlyList<ActorID> targets = Targets(actor);
            bool locked = ActorEditorState.IsLocked(actor);
            bool hidden = ActorEditorState.IsHidden(actor);
            bool composed = ArchetypeDriver.IsCompositionActor(actor);
            menu.Toggle("Lock", Icon.Lock, locked, on => ActorEditorState.SetLocked(targets, on),
                enabled: !composed, tooltip: composed ? "Composition Actors are driven by their object" : null, keywords: LockKeywords);
            menu.Toggle("Hide", Icon.EyeOff, hidden, on => ActorEditorState.SetHidden(targets, on), keywords: HideKeywords);
            if (hierarchy is not null)
                menu.Item("Change Icon...", Icon.Image, () => hierarchy.OpenIconPicker(actor), enabled: EditorIcons.CanEdit(actor),
                    tooltip: composed ? "Composition Actors keep their archetype icon" : ActorEditorState.IsLockedInHierarchy(actor) ? "The actor is locked" : null);

            if (SceneManager.SceneOf(actor) is not { } scene)
                return;
            string? why = SceneManager.MoveBlockedReason(scene, actor);
            bool movable = why is null;
            menu.Separator();
            (_, List<object> items) = HierarchyPanel.Payload(Selection.Contains(actor) ? Selection.Objects : new object[] { actor }, actor);
            object[] actors = items.Where(i => i is ActorID).ToArray();
            ulong parent = ActorTree.GetParent(actor) is { } p ? p.Value : 0;
            string? current = scene.GroupIdOf(actor);
            bool shared = actors.Cast<ActorID>().All(a => (ActorTree.GetParent(a) is { } ap ? ap.Value : 0) == parent
                && string.Equals(scene.GroupIdOf(a), current, StringComparison.OrdinalIgnoreCase));
            menu.Item("New Group Inside", Icon.Group, () => PromptGroup(scene, null, owner: actor),
                enabled: SceneManager.CanOwnGroups(scene, actor) && movable, tooltip: why ?? (SceneManager.CanOwnGroups(scene, actor) ? $"Adds a group attached to {ActorTree.GetName(actor)}" : "Composition Actors can't hold groups"));
            menu.Item("Group Selected", Icon.Group, () => PromptGroup(scene, scene.FindGroup(current), created => SceneManager.MoveItems(scene, actors, 0, created.Id, null, false),
                owner: parent != 0 ? new ActorID(parent) : null), enabled: movable && shared, tooltip: why ?? (shared ? null : "The selected actors need the same parent and group"));
            OrderEntries(menu, scene, actor, items, why);
            List<ContextMenu.ListItem> groups = new();
            if (actors.Cast<ActorID>().Any(a => scene.GroupIdOf(a) is not null || (ActorTree.GetParent(a) is { } ap && ap.Value != 0)))
                groups.Add(new ContextMenu.ListItem($"{scene.Name} (scene root)", Icon.Globe, () => SceneManager.MoveItems(scene, actors, 0, string.Empty, null, false), movable, why));
            foreach (SceneGroup group in scene.Groups)
            {
                bool inside = actors.Cast<ActorID>().All(a => string.Equals(scene.GroupIdOf(a), group.Id, StringComparison.OrdinalIgnoreCase));
                string? refused = why ?? (inside ? "Already in this group" : HierarchyPanel.CheckDrop(scene, actors, group, HierarchyDropPlace.Into));
                ulong owner = scene.OwnerOf(group);
                string label = owner != 0 ? $"{ActorTree.GetName(new ActorID(owner))} / {GroupPath(scene, group)}" : GroupPath(scene, group);
                groups.Add(new ContextMenu.ListItem(label, Icon.Group, () => SceneManager.MoveItems(scene, actors, 0, group.Id, null, false), refused is null, refused, HierarchyStyle.GroupIcon));
            }
            menu.List("Move to", groups);
        }

        // Move Up / Move Down among the siblings, and the ways out of a group or a parent actor (placed right after it).
        private static void OrderEntries(ContextMenu menu, EditorScene scene, object item, List<object> items, string? why)
        {
            (ulong owner, string groupId) = SceneManager.ContainerOf(scene, item);
            List<object> siblings = SceneManager.Siblings(scene, owner, groupId);
            int index = siblings.IndexOf(item);
            bool single = items.Count <= 1;
            string? orderWhy = why ?? (single ? null : "Select one item to reorder; drag to move several");
            menu.Item("Move Up", Icon.Sort, () => SceneManager.MoveOrder(scene, item, -1), enabled: orderWhy is null && index > 0, tooltip: orderWhy ?? (index > 0 ? null : "Already first"));
            menu.Item("Move Down", Icon.Sort, () => SceneManager.MoveOrder(scene, item, 1), enabled: orderWhy is null && index >= 0 && index < siblings.Count - 1,
                tooltip: orderWhy ?? (index < siblings.Count - 1 ? null : "Already last"));
            if (scene.FindGroup(groupId) is { } group)
            {
                (ulong outOwner, string outGroup) = SceneManager.ContainerOf(scene, group);
                string? refused = why ?? HierarchyPanel.CheckDrop(scene, items, group, HierarchyDropPlace.After);
                menu.Item($"Move out of {group.Name}", Icon.Group, () => SceneManager.MoveItems(scene, items, outOwner, outGroup, group, true),
                    enabled: refused is null, tooltip: refused ?? $"Places it after {group.Name}, in its container");
            }
            else if (owner != 0)
            {
                ActorID parent = new(owner);
                (ulong outOwner, string outGroup) = SceneManager.ContainerOf(scene, parent);
                string? refused = why ?? HierarchyPanel.CheckDrop(scene, items, parent, HierarchyDropPlace.After);
                menu.Item($"Move out of {ActorTree.GetName(parent)}", Icon.Hierarchy, () => SceneManager.MoveItems(scene, items, outOwner, outGroup, parent, true),
                    enabled: refused is null, tooltip: refused ?? "Unparents it (keeps its world pose) and places it after its parent");
            }
        }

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
            GroupRef self = SceneManager.RefOf(scene, group);
            (_, List<object> items) = HierarchyPanel.Payload(Selection.Contains(self) ? Selection.Objects : new object[] { self }, self);
            OrderEntries(menu, scene, group, items, SceneManager.MoveBlockedReason(scene, group));
            menu.Separator();
            menu.Toggle("Lock", Icon.Lock, group.Locked, on => SceneManager.SetGroupLocked(scene, group, on), keywords: LockKeywords);
            menu.Toggle("Hide", Icon.EyeOff, group.Hidden, on => SceneManager.SetGroupHidden(scene, group, on), keywords: HideKeywords);
        }

        private static void SceneEntries(ContextMenu menu, EditorScene? scene, SceneGroup? parent)
        {
            if (scene is null)
                return;
            menu.Item("New Group", Icon.Group, () => PromptGroup(scene, parent), enabled: !SceneManager.IsGroupLocked(scene, parent?.Id),
                tooltip: SceneManager.IsGroupLocked(scene, parent?.Id) ? "The scene or the group is locked" : parent is not null ? $"Adds a group inside {parent.Name}" : null);
            menu.Toggle("Lock Scene", Icon.Lock, scene.Locked, on => SceneManager.SetSceneLocked(scene, on), keywords: LockKeywords);
            menu.Toggle("Hide Scene", Icon.EyeOff, scene.Hidden, on => SceneManager.SetSceneHidden(scene, on), keywords: HideKeywords);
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
        public static void PromptGroup(EditorScene scene, SceneGroup? parent, Action<SceneGroup>? created = null, ActorID? owner = null)
        {
            ulong attached = parent is null && owner is { } o ? o.Value : 0;
            bool Taken(string name) => scene.GroupsIn(parent?.Id ?? string.Empty, attached).Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            string ownerPath = attached != 0 ? " / " + ActorTree.GetName(new ActorID(attached)) : string.Empty;
            CreateDialog.Open(new CreateRequest
            {
                Title = "Create Group",
                Context = parent is null ? scene.Name + ownerPath : scene.Name + " / " + GroupPath(scene, parent),
                Name = CreateDialog.FreeName("New Group", Taken),
                DrawPreview = (draw, rect) => draw.Icon(Icon.Group, rect.Center, 28.0f, HierarchyStyle.GroupIcon),
                Validate = name => Taken(name) ? $"A group named {name} is already here" : null,
                Commit = name =>
                {
                    if (!SceneManager.Scenes.Contains(scene) || (parent is not null && scene.FindGroup(parent.Id) is null))
                        return "The scene or the parent group no longer exists";
                    if (attached != 0 && !scene.Contains(new ActorID(attached)))
                        return "The actor no longer exists";
                    if (SceneManager.CreateGroup(scene, parent?.Id, name, attached != 0 ? new ActorID(attached) : null) is not { } group)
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
