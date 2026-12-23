// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // Item style in the ribbon. Default = Icon for tools, Wide for buttons and toggles.
    public enum ToolItemStyle
    {
        Default = 0,
        Wide,
        Icon,
    }

    // Ribbon placement shared by tools, buttons and toggles. Category and Group are plain names: entries with the same
    // names share a tab and a card. Priority orders entries in a card (lower first; ties keep declaration order).
    // Icon is a built-in Icon name or a PNG/BMP/TGA path (absolute, project-relative, then relative to gameroot/editor).
    public abstract class ToolLayoutAttribute : Attribute
    {
        public string? Category { get; set; }
        public string? Group { get; set; }
        public int Priority { get; set; }
        public string? Tooltip { get; set; }
        public string? Icon { get; set; }
        public string? IconColor { get; set; }
        public ToolItemStyle Style { get; set; }
        // Stays usable while the selection holds a locked actor (ActorEditorState); otherwise it turns Unusable.
        public bool AllowLocked { get; set; }
        // What it does, needs and changes, where the tooltip isn't enough (null = the tooltip).
        public string? Description { get; set; }
        // It opens a window or a dialog, so it only makes sense with a user in front of the editor.
        public bool OpensUI { get; set; }
        // Default keyboard shortcut: "Ctrl+G", "Shift+F2" or a chord "Ctrl+K, Ctrl+S" (users rebind it in Project Settings).
        public string? Shortcut { get; set; }
        // Where the shortcut works: "Global" or panel tool names ("Scene", "Hierarchy, Scene"), whose focus makes it win over
        // a Global one.
        public string ShortcutContext { get; set; } = ShortcutRules.GlobalContext;
        // The shortcut also runs while play mode has the Game view focused, when other editor shortcuts leave the keys to
        // the game (Play/Pause).
        public bool ShortcutInPlay { get; set; }
    }

    // Registers a tool class (ITool with a parameterless constructor).
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class EditorToolAttribute : ToolLayoutAttribute
    {
        public EditorToolAttribute(string name) => Name = name;
        public string Name { get; }
        public bool ActiveByDefault { get; set; }
    }
    public sealed class MenuSeparatorAttribute : Attribute { }
    public sealed class ContextMenuButtonAttribute : ToolLayoutAttribute
    {
        public ContextMenuButtonAttribute(string label) => Label = label;
        public string Label { get; }
        // Name of a [ToolValidator] method on the same type.
        public string? Validate { get; set; }
        public bool HasSeparator = false;
        // Comma-separated context menu sources (or source prefixes, "navigator" = "navigator.*") it shows in; null = every menu.
        public string? Sources { get; set; }
    }

    // A ribbon button running the method: static void M(), or an instance method of a tool class. Category and Group
    // default to the tool's on a tool class and are required otherwise.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class ToolButtonAttribute : ToolLayoutAttribute
    {
        public ToolButtonAttribute(string label) => Label = label;
        public string Label { get; }
        // Name of a [ToolValidator] method on the same type.
        public string? Validate { get; set; }
        // Name of a static or same-target NameHint? M() naming what the button acts on, shown after its label. Re-read when
        // the validators run.
        public string? Hint { get; set; }
    }

    // A ribbon toggle: bool M(bool requested) returns the accepted state, which the Tools subsystem's ToggleStore keeps.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class ToolToggleAttribute : ToolLayoutAttribute
    {
        public ToolToggleAttribute(string label) => Label = label;
        public string Label { get; }
        public string? Validate { get; set; }
        public bool Default { get; set; }
        // Name of a static or same-target bool M() giving the on state (re-read on every refresh) instead of the stored
        // value, for toggles that reflect the selection.
        public string? State { get; set; }
    }

    // Marks ToolUsability M() as a validator a button or toggle can name. Re-run on selection changes and clicks.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class ToolValidatorAttribute : Attribute
    {
    }

    // Placement of a tool's IEditorGUIDraw GUI in the ribbon. Defaults: the tool's category and group, priority + 1000.
    // Icon is the GUI's cell in a compact palette (default: the tool's icon).
    // On a static void M() it is a ribbon item of its own that M draws every frame (Category and Group required; Label
    // names it in compact palettes and errors).
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
    public sealed class ToolGUIAttribute : Attribute
    {
        public string? Label { get; set; }
        public string? Category { get; set; }
        public string? Group { get; set; }
        public int Priority { get; set; } = int.MinValue;
        public string? Icon { get; set; }
        public string? IconColor { get; set; }
    }

    // In a compact tool palette the control (a [ToolButton]/[ToolToggle] method or an [EditorTool] class) stays an icon
    // cell that shows the full control in a flyout on hover instead of running it. A tool's [ToolGUI] always does.
    // icon is the cell's icon (a built-in Icon name or an image path, like ToolLayoutAttribute.Icon); null = the
    // control's own icon.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
    public sealed class NonCompactAttribute : Attribute
    {
        public NonCompactAttribute(string? icon = null) => Icon = icon;
        public string? Icon { get; }
        public string? IconColor { get; set; }
    }

    // Optional look of a ribbon tab. Tabs sort by Priority; on a tie declared ones come first, then by first use.
    // Categories that are only used get defaults (priority 0).
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class ToolCategoryAttribute : Attribute
    {
        public ToolCategoryAttribute(string name) => Name = name;
        public string Name { get; }
        public string? Icon { get; set; }
        public string? IconColor { get; set; }
        public int Priority { get; set; }
        public string? Tooltip { get; set; }
    }

    // Optional look of a ribbon group card in a category.
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class ToolGroupAttribute : Attribute
    {
        public ToolGroupAttribute(string category, string name)
        {
            Category = category;
            Name = name;
        }

        public string Category { get; }
        public string Name { get; }
        public int IconColumns { get; set; } = 4;
        public float Width { get; set; } = 150.0f;
        public bool Collapsed { get; set; }
        public int Priority { get; set; }
        public string? Tooltip { get; set; }
    }
}
