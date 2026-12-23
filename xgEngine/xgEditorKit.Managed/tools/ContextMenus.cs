// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // A tool that adds entries to context menus. Any concrete class can implement it: the tools Tools already holds
    // ([EditorTool], [InspectorTool], open panel tools) are asked directly, and Tools creates one instance of every other
    // concrete IContextMenuTool with a parameterless constructor. When a panel opens a menu (ContextMenuHost.Open), every
    // tool is asked whether it can add entries for that context, and the usable ones draw them, ordered by priority and
    // separated by group.
    public interface IContextMenuTool : ITool
    {
        // Usable: the entries show. Unusable: they show disabled. NotApplicable: nothing is added.
        ToolUsability OnContextMenu(ContextMenuContext context);

        // Adds this tool's entries for the context.
        void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context);

        // Entries of different groups are separated; lower priorities come first.
        string ContextMenuGroup => GetType().Name;
        int ContextMenuPriority => 0;
        // Stays usable for locked actor targets (ActorEditorState); otherwise its entries show disabled.
        bool AllowLocked => false;

        ToolUsability ITool.OnSelectItems(object[] selection) => ToolUsability.NotApplicable;
    }

    // What a context menu was opened on.
    public sealed class ContextMenuContext
    {
        public ContextMenuContext(string source, object[] targets, object? owner)
        {
            Source = source;
            Targets = targets;
            Owner = owner;
        }

        // Where the menu was opened, e.g. "navigator.item" or "navigator.background".
        public string Source { get; }
        // The right-clicked items (AssetRef, folder path, ActorID, ...).
        public object[] Targets { get; }
        // The panel that opened the menu.
        public object? Owner { get; }

        // Owner as T, else the first target of type T.
        public bool TryGet<T>([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T value)
        {
            if (Owner is T owner)
            {
                value = owner;
                return true;
            }
            foreach (object target in Targets)
            {
                if (target is T match)
                {
                    value = match;
                    return true;
                }
            }
            value = default;
            return false;
        }

        public T? Get<T>() where T : class => TryGet(out T? value) ? value : null;
    }

    // The entries of one context menu, written by context menu tools and drawn by ContextMenuHost.
    public sealed class ContextMenu
    {
        public const float Width = 180.0f;
        // The width of a menu with a List.
        public const float ListWidth = 240.0f;
        // The widest label a row of a ListWidth menu shows.
        public const float LabelWidth = ListWidth - Padding * 2.0f - LabelInset;
        // The room a row needs besides its label: icon, gaps and the right edge.
        internal const float LabelInset = 34.0f;
        public const float ListHeaderHeight = 22.0f;
        public const float RowHeight = 22.0f;
        public const float Padding = 4.0f;
        public const float Gap = 2.0f;
        public const float SeparatorHeight = 7.0f;

        public enum EntryType
        {
            Button,
            Separator,
            Group,
            List
        }

        // A row of a List. Text is cut to fit; Tooltip shows the rest (default: the text, when it was cut).
        public sealed record ListItem(string Text, Icon Icon, Action Clicked, bool Enabled = true, string? Tooltip = null, Color32? IconColor = null);

        internal sealed class Entry
        {
            public string? Label;
            public Icon Icon;
            public Action? Clicked;
            public bool Enabled;
            public string? Tooltip;
            public float Height;
            public Action<Painter, Rect>? Draw;
            public EntryType EntryType;
            public IReadOnlyList<ListItem> Items = Array.Empty<ListItem>();
        }

        internal readonly List<Entry> Entries = new();
        internal bool Disabled;

        public int Count => Entries.Count(e => e.EntryType != EntryType.Separator);

        public void Item(string label, Icon icon, Action clicked, EntryType entryType = EntryType.Button, bool enabled = true, string? tooltip = null) =>
            Entries.Add(new Entry { Label = label, Icon = icon, Clicked = clicked, Enabled = enabled && !Disabled, Tooltip = tooltip, Height = RowHeight, EntryType = entryType });

        public void Separator()
        {
            if (Entries.Count > 0 && Entries[^1].EntryType != EntryType.Separator)
                Entries.Add(new Entry { EntryType = EntryType.Separator, Height = SeparatorHeight });
        }

        // Many similar choices under one label ("Move to"): a scrollable list, at most maxRows tall, with alternating row
        // colours. Adds nothing without items.
        public void List(string header, IReadOnlyList<ListItem> items, int maxRows = 8)
        {
            if (items.Count == 0)
                return;
            bool disabled = Disabled;
            Entries.Add(new Entry
            {
                Label = header,
                Enabled = !disabled,
                Height = Math.Clamp(items.Count, 1, Math.Max(maxRows, 1)) * RowHeight,
                EntryType = EntryType.List,
                Items = items,
            });
        }

        // A row drawn by the tool in rect (menu canvas space).
        public void Custom(float height, Action<Painter, Rect> draw) =>
            Entries.Add(new Entry { Height = Math.Max(height, 1.0f), Draw = draw });

        // Wide enough for a List, or for labels that don't fit the normal width.
        internal bool IsWide => Entries.Any(e => e.EntryType == EntryType.List
            || (e.Label is not null && Gui.MeasureText(e.Label).x > Width - Padding * 2.0f - LabelInset));
    }

    // One context menu of a panel: Open it from the right-click, then call OnGUI every frame from the same ID scope (and
    // draw space) the position refers to.
    public sealed class ContextMenuHost
    {
        private readonly string _id;
        private ContextMenuContext? _context;
        private Vector2 _position;
        private bool _atMouse;
        private bool _open;

        public ContextMenuHost(string id) => _id = id;

        public ContextMenuContext? Context => _context;
        public bool IsOpen { get; private set; }

        // Opens the menu for context at the mouse cursor on the next OnGUI.
        public void Open(ContextMenuContext context)
        {
            _context = context;
            _atMouse = true;
            _open = true;
        }

        // Opens the menu for context at position (OnGUI's draw space) on the next OnGUI.
        public void Open(ContextMenuContext context, Vector2 position)
        {
            _context = context;
            _position = position;
            _atMouse = false;
            _open = true;
        }

        // Moves an open menu with the control it belongs to (OnGUI's draw space).
        public void MoveTo(Vector2 position) => _position = position;

        // Builds the entries the context menu tools add for context.
        public static ContextMenu Build(ContextMenuContext context)
        {
            ContextMenu menu = new();
            Tools? tools = Subsystem.Get<Tools>();
            if (tools is null)
                return menu;
            string? group = null;

            tools.DrawContextMenuEntries(menu, context);

            foreach (IContextMenuTool tool in tools.ContextMenuTools)
            {
                ToolUsability usability = tools.SafeMenuUsability(tool, context);
                if (usability == ToolUsability.NotApplicable)
                    continue;
                if (group is not null && group != tool.ContextMenuGroup)
                    menu.Separator();
                int before = menu.Entries.Count;
                menu.Disabled = usability == ToolUsability.Unusable;
                tools.SafeMenuGUI(tool, menu, context);
                menu.Disabled = false;
                if (menu.Entries.Count > before)
                    group = tool.ContextMenuGroup;
            }
            if (menu.Entries.Count > 0 && menu.Entries[^1].EntryType == ContextMenu.EntryType.Separator)
                menu.Entries.RemoveAt(menu.Entries.Count - 1);
            return menu;
        }

        public void OnGUI()
        {
            ContextMenu? menu = null;
            if (_open)
            {
                _open = false;
                if (_context is not null)
                {
                    if (_atMouse)
                        _position = Gui.MousePosition;
                    menu = Build(_context);
                    Debug.Log($"[Debug] Context menu {_context.Source}: {menu.Count} entries");
                    if (menu.Count > 0)
                        Gui.OpenPopup(_id);
                }
            }
            if (menu is null && IsOpen && _context is not null)
                menu = Build(_context);
            float width = menu is { IsWide: true } ? ContextMenu.ListWidth : ContextMenu.Width;
            using var popup = Gui.Popup(_id, _position, new Vector2(width, 0.0f));
            IsOpen = popup.IsOpen;
            if (!popup.IsOpen || _context is null)
                return;
            menu ??= Build(_context);
            Action? clicked = null;
            int index = 0;
            while (index < menu.Entries.Count)
            {
                if (menu.Entries[index].EntryType == ContextMenu.EntryType.List)
                {
                    using (Gui.Id(index))
                        clicked ??= DrawList(menu.Entries[index], width);
                    index++;
                    continue;
                }
                int end = index;
                while (end < menu.Entries.Count && menu.Entries[end].EntryType != ContextMenu.EntryType.List)
                    end++;
                clicked ??= DrawRows(menu, index, end, width);
                index = end;
            }
            if (clicked is null)
                return;
            Gui.ClosePopup();
            clicked();
        }

        // Ordinary entries from first up to end in one canvas; returns the clicked one's action.
        private Action? DrawRows(ContextMenu menu, int first, int end, float width)
        {
            float height = ContextMenu.Padding * 2.0f;
            for (int i = first; i < end; i++)
                height += menu.Entries[i].Height + (i > first ? ContextMenu.Gap : 0.0f);
            using var canvas = Gui.Canvas($"{_id}_rows_{first}", new Vector2(width, height));
            Painter draw = canvas.Draw;
            float inner = width - ContextMenu.Padding * 2.0f;
            float y = ContextMenu.Padding;
            Action? clicked = null;
            for (int i = first; i < end; i++)
            {
                ContextMenu.Entry entry = menu.Entries[i];
                Rect rect = Rect.FromXYWH(ContextMenu.Padding, y, inner, entry.Height);
                if (entry.EntryType == ContextMenu.EntryType.Separator)
                    draw.Line(new Vector2(rect.min.x + 2.0f, MathF.Round(rect.min.y + entry.Height * 0.5f) + 0.5f),
                        new Vector2(rect.max.x - 2.0f, MathF.Round(rect.min.y + entry.Height * 0.5f) + 0.5f), Style.Color(StyleColor.Border));
                else if (entry.Draw is not null)
                    entry.Draw(draw, rect);
                else
                {
                    using (Gui.Id(i))
                    {
                        if (ToggleButton.Draw(draw, "##entry", rect, entry.Icon, null, entry.Label, null, entry.Tooltip, false, entry.Enabled, ToggleDot.None).Clicked())
                            clicked = entry.Clicked;
                    }
                }
                y += entry.Height + ContextMenu.Gap;
            }
            return clicked;
        }

        // A List entry: a framed block with its label on a header strip, then the rows in a dark scrollable well; returns the clicked row's action.
        private static Action? DrawList(ContextMenu.Entry entry, float width)
        {
            const float header = ContextMenu.ListHeaderHeight;
            Rect block = Rect.FromXYWH(ContextMenu.Padding, 0.0f, width - ContextMenu.Padding * 2.0f, header + entry.Height + 2.0f);
            using var frame = Gui.Canvas("##list_block", new Vector2(width, block.max.y + ContextMenu.Padding));
            Painter back = frame.Draw;
            back.RectFilled(block, Style.Color(StyleColor.TopBarBg), 3.0f);
            back.RectFilled(Rect.FromXYWH(block.min.x, block.min.y, block.Width, header), Style.Color(StyleColor.PanelHeaderHover), 3.0f);
            back.RectFilled(Rect.FromXYWH(block.min.x, block.min.y + header - 3.0f, block.Width, 3.0f), Style.Color(StyleColor.PanelHeaderHover));
            using (Gui.Font(FontStyle.Bold))
                back.Text(new Vector2(block.min.x + 8.0f, MathF.Round(block.min.y + (header - Gui.MeasureText("A").y) * 0.5f)),
                    Style.Color(StyleColor.Text), entry.Label ?? string.Empty);
            back.Rect(block, Style.Color(StyleColor.Border), 3.0f);
            Vector2 listSize = new(block.Width - 2.0f, entry.Height);
            using var region = Gui.Region("##list_region", Rect.FromXYWH(block.min.x + 1.0f, block.min.y + header + 1.0f, listSize.x, listSize.y), out _);
            Action? clicked = null;
            using var area = Gui.ScrollArea("##list", listSize);
            if (!area.IsOpen)
                return null;
            float row = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##list_rows", new Vector2(row, entry.Items.Count * ContextMenu.RowHeight));
            Painter draw = canvas.Draw;
            for (int i = 0; i < entry.Items.Count; i++)
            {
                ContextMenu.ListItem item = entry.Items[i];
                Rect rect = Rect.FromXYWH(0.0f, i * ContextMenu.RowHeight, row, ContextMenu.RowHeight);
                if (!Gui.IsVisible(rect))
                    continue;
                bool enabled = item.Enabled && entry.Enabled;
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##list_row", rect);
                string shown = Fit(item.Text, row - ContextMenu.Padding - 32.0f);
                if ((item.Tooltip ?? (shown != item.Text ? item.Text : null)) is string tooltip)
                    Gui.Tooltip(tooltip);
                if (i % 2 == 1)
                    draw.RectFilled(rect, new Color32(255, 255, 255, 14));
                if (enabled && hit.Hovered())
                    draw.RectFilled(rect, Style.Color(StyleColor.ButtonHover));
                Color32 text = Style.Color(enabled ? StyleColor.Text : StyleColor.TextDim);
                float cy = rect.Center.y;
                draw.Icon(item.Icon, new Vector2(ContextMenu.Padding + 12.0f, cy), 12.0f, enabled ? item.IconColor ?? text : text);
                draw.Text(new Vector2(ContextMenu.Padding + 24.0f, MathF.Round(cy - Gui.MeasureText(shown).y * 0.5f)), text, shown);
                if (enabled && hit.Clicked())
                    clicked = item.Clicked;
            }
            return clicked;
        }

        private static string Fit(string text, float width)
        {
            if (Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
                if (Gui.MeasureText(text[..length] + "...").x <= width)
                    return text[..length] + "...";
            return string.Empty;
        }
    }
}
