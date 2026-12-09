// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

[assembly: ToolCategory("Scene", Icon = "Scene", Priority = 0, Tooltip = "Scene editing tools")]
[assembly: ToolGroup("Scene", "Edit", IconColumns = 4, Width = 170.0f, Priority = 0, Tooltip = "Select, move, rotate and scale actors")]

namespace xg.editor
{
    // The first editor tool and the default one. It's usable with any selection and, while active, lists the editor
    // selection in its ribbon group. The Scene view picks actors on a click no tool used, whatever tool is active.
    // Like every tool it keeps no selection of its own: Items is the editor selection.
    [EditorTool("Select", Shortcut = "Q", ShortcutContext = "Scene", Category = "Scene", Group = "Edit", Icon = "Cursor", Style = ToolItemStyle.Icon, ActiveByDefault = true,
        AllowLocked = true, Tooltip = "Select actors and assets")]
    [ToolGUI(Group = "Edit", Icon = "Settings")]
    public sealed class SelectTool : EditorTool, IEditorGUIDraw
    {
        private const int ListedItems = 5;

        public IReadOnlyList<object> Items => Selection.Objects;

        public void OnGUI()
        {
            object[] items = Selection.Objects;
            int count = items.Length;
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(count == 0 ? "Nothing selected" : count == 1 ? "1 selected" : $"{count} selected");
            if (count == 0)
                return;
            object? active = Selection.ActiveObject;
            if (active is not null)
                Gui.PropertyLabel("Active", NameOf(active));
            for (int i = 0; i < Math.Min(count, ListedItems); i++)
                Gui.PropertyLabel(KindOf(items[i]), NameOf(items[i]));
            if (count > ListedItems)
                Gui.Label($"... and {count - ListedItems} more");
        }

        private static string KindOf(object item) => item switch
        {
            ActorID => "Actor",
            AssetRef => "Asset",
            _ => item.GetType().Name,
        };

        private static string NameOf(object item) => item switch
        {
            ActorID actor => ActorTree.GetName(actor),
            AssetRef asset => asset.Name,
            _ => item.ToString() ?? "",
        };
    }
}
