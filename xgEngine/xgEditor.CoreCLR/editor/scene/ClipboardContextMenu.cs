// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Hierarchy's Copy, Paste and Duplicate entries, on actors, groups and scene headers. Copy and Duplicate take the
    // selection when the clicked row is part of it; Paste goes next to the clicked row.
    public sealed class ClipboardContextMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Clipboard";
        public int ContextMenuPriority => 5;
        public bool AllowLocked => true;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.NotApplicable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source is SceneContextMenu.ItemSource or SceneContextMenu.BackgroundSource or VisibilityContextMenu.GroupSource
                ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            EditorScene? scene = context.Targets.OfType<EditorScene>().FirstOrDefault();
            SceneGroup? group = context.Targets.OfType<SceneGroup>().FirstOrDefault();
            object? row = group is not null && scene is not null ? SceneManager.RefOf(scene, group) : context.Targets.OfType<ActorID>().Cast<object>().FirstOrDefault();
            if (row is null)
            {
                PasteItem(menu, "Paste", scene is not null ? ActorPlace.Root(scene) : SceneManager.CurrentPlace(), scene is null ? Selection.ActiveObject : null);
                return;
            }

            object[] items = Selection.Contains(row) ? Selection.Objects : new[] { row };
            string many = items.Length > 1 ? $" {items.Length} Items" : string.Empty;
            string? copyWhy = SceneManager.CopyBlockedReason(row);
            menu.Item("Copy" + many, Icon.Copy, () => SceneManager.Copy(items), enabled: copyWhy is null, tooltip: copyWhy ?? "Copy with everything in it, as JSON text",
                shortcut: ContextMenu.ShortcutOf(SceneCommands.CopyId));
            PasteItem(menu, "Paste", SceneManager.PlaceBeside(row), row);
            if (row is GroupRef)
                PasteItem(menu, "Paste in Group", ActorPlace.In(scene!, group!), null);
            else if (copyWhy is null)
                PasteItem(menu, "Paste as Child", ActorPlace.Under((ActorID)row), null);
            string? duplicateWhy = SceneManager.DuplicateBlockedReason(row)
                ?? (group is not null && SceneManager.IsGroupLocked(scene!, group.Id) || row is ActorID actor && ActorEditorState.IsLockedInHierarchy(actor) ? "It is locked" : null);
            menu.Item("Duplicate" + many, Icon.Duplicate, () => SceneCommands.Duplicate(items), enabled: duplicateWhy is null,
                tooltip: duplicateWhy ?? "Copy with everything in it, next to it",
                shortcut: ContextMenu.ShortcutOf(SceneCommands.DuplicateId), keywords: "clone");
        }

        private static void PasteItem(ContextMenu menu, string label, ActorPlace place, object? after)
        {
            NameHint hint = SceneManager.PasteHint(place);
            menu.Item(label, Icon.Paste, () => SceneCommands.Paste(place, after), enabled: SceneManager.PasteBlockedReason(place) is null,
                tooltip: hint.Tooltip!(), shortcut: label == "Paste" ? ContextMenu.ShortcutOf(SceneCommands.PasteId) : null,
                hint: label == "Paste" ? hint : null);
        }
    }
}
