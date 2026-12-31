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

        // What the menu acts on, shown on a line at its top; null = this tool doesn't know. The first answer counts.
        ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context) => null;

        // Entries of different groups are separated; lower priorities come first.
        string ContextMenuGroup => GetType().Name;
        int ContextMenuPriority => 0;
        // Stays usable for locked actor targets (ActorEditorState); otherwise its entries show disabled.
        bool AllowLocked => false;

        ToolUsability ITool.OnSelectItems(object[] selection) => ToolUsability.NotApplicable;
    }

    // What a context menu was opened on.
    // The line at the top of a menu: "Pedestal" and, dimmed, where it is.
    public readonly record struct ContextMenuTarget(ComponentIcon Icon, string Name, string? Detail = null)
    {
        public ContextMenuTarget(Icon icon, string name, string? detail = null, Color32? color = null)
            : this(new ComponentIcon(icon, null, color ?? Style.Color(StyleColor.Icon)), name, detail) { }
    }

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
        // Every "Remove ..." entry is found by these too.
        private const string RemoveKeywords = "delete erase";
        // The widest a menu grows for its labels and shortcuts.
        internal const float MaxWidth = 360.0f;
        // The room of a toggle's switch and the gap before a switch or a shortcut.
        internal const float SwitchWidth = 22.0f;
        internal const float SideGap = 14.0f;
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
            List,
            Toggle,
            Choice
        }

        // A row of a List. Text is cut to fit; Tooltip shows the rest (default: the text, when it was cut). Hint is dim text
        // after it, Dim greys a row that still works, and Keywords are extra words the search finds.
        public sealed record ListItem(string Text, Icon Icon, Action Clicked, bool Enabled = true, string? Tooltip = null, Color32? IconColor = null,
            string? Hint = null, bool Dim = false, string? Keywords = null);

        internal sealed class Entry
        {
            public string? Label;
            public Icon Icon;
            public Action? Clicked;
            public bool Enabled;
            public string? Tooltip;
            public string? Shortcut;
            public string? Keywords;
            public NameHint? Hint;
            public bool On;
            public float Height;
            public Action<Painter, Rect>? Draw;
            public EntryType EntryType;
            public IReadOnlyList<ListItem> Items = Array.Empty<ListItem>();
            public bool IsRow => EntryType is EntryType.Button or EntryType.Toggle or EntryType.Choice or EntryType.Group && Label is not null && Draw is null;
        }

        internal readonly List<Entry> Entries = new();
        internal ContextMenuTarget? Target;
        internal bool Disabled;

        public int Count => Entries.Count(e => e.EntryType != EntryType.Separator);

        // shortcut is the text shown at the right end (ShortcutOf for a command); keywords are extra words the search finds;
        // hint names what it acts on, dim after the label.
        public void Item(string label, Icon icon, Action clicked, EntryType entryType = EntryType.Button, bool enabled = true, string? tooltip = null,
            string? shortcut = null, string? keywords = null, NameHint? hint = null) =>
            Entries.Add(new Entry { Label = label, Icon = icon, Clicked = clicked, Enabled = enabled && !Disabled, Tooltip = tooltip, Height = RowHeight,
                EntryType = entryType, Shortcut = shortcut, Hint = hint, Keywords = keywords ?? (label.StartsWith("Remove") ? RemoveKeywords : null) });

        // An on/off entry with a switch at the right end; set gets the new state, then the menu closes.
        public void Toggle(string label, Icon icon, bool on, Action<bool> set, bool enabled = true, string? tooltip = null, string? keywords = null) =>
            Entries.Add(new Entry { Label = label, Icon = icon, Clicked = () => set(!on), Enabled = enabled && !Disabled, Tooltip = tooltip, Height = RowHeight,
                EntryType = EntryType.Toggle, On = on, Keywords = keywords });

        // One of several entries of which one is on, with a radio dot in its corner.
        public void Choice(string label, Icon icon, bool on, Action clicked, bool enabled = true, string? tooltip = null, string? keywords = null) =>
            Entries.Add(new Entry { Label = label, Icon = icon, Clicked = clicked, Enabled = enabled && !Disabled, Tooltip = tooltip, Height = RowHeight,
                EntryType = EntryType.Choice, On = on, Keywords = keywords });

        // The keys bound to a command id (Shortcuts), or null without any.
        public static string? ShortcutOf(string commandId) => Subsystem.Get<Tools>()?.Shortcuts.TextOf(commandId);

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

        // A row the keyboard and the search can pick: an item, a toggle or a row of a List (List = its header).
        internal readonly record struct Row(string Label, string? List, Icon Icon, Color32? IconColor, Action? Clicked, bool Enabled, string? Tooltip,
            bool? On, string? Shortcut, string? Keywords, NameHint? Hint = null,
            string? Note = null, bool Dim = false, bool? Chosen = null);

        internal List<Row> Rows()
        {
            List<Row> rows = new();
            foreach (Entry entry in Entries)
            {
                if (entry.EntryType == EntryType.List)
                    foreach (ListItem item in entry.Items)
                        rows.Add(new Row(item.Text, entry.Label, item.Icon, item.IconColor, item.Clicked, item.Enabled && entry.Enabled, item.Tooltip, null, null, item.Keywords,
                            null, item.Hint, item.Dim));
                else if (entry.IsRow)
                    rows.Add(new Row(entry.Label!, null, entry.Icon, null, entry.Clicked, entry.Enabled, entry.Tooltip,
                        entry.EntryType == EntryType.Toggle ? entry.On : null, entry.Shortcut, entry.Keywords, entry.Hint,
                        Chosen: entry.EntryType == EntryType.Choice ? entry.On : null));
            }
            return rows;
        }

        // The height of every block with the space between them.
        internal float MeasureHeight()
        {
            float height = Padding;
            foreach (Entry entry in Entries)
                height += entry.EntryType == EntryType.List ? ListHeaderHeight + entry.Height + Padding * 5.0f : entry.Height + Gap;
            return height + Padding;
        }

        // Width, or ListWidth with a search field, a List or labels that don't fit, and more for long labels with shortcuts.
        internal float MeasureWidth(bool search)
        {
            float needed = 0.0f;
            foreach (Entry entry in Entries)
            {
                if (!entry.IsRow)
                    continue;
                float side = entry.EntryType == EntryType.Toggle ? SwitchWidth + SideGap
                    : string.IsNullOrEmpty(entry.Shortcut) ? 0.0f : Gui.MeasureText(entry.Shortcut).x + SideGap;
                needed = MathF.Max(needed, Gui.MeasureText(entry.Label!).x + side + Padding * 2.0f + LabelInset);
            }
            float least = search || needed > Width || Entries.Any(e => e.EntryType == EntryType.List) ? ListWidth : Width;
            return Math.Clamp(MathF.Ceiling(needed), least, MaxWidth);
        }
    }

    // One context menu of a panel: Open it from the right-click, then call OnGUI every frame from the same ID scope (and
    // draw space) the position refers to. Up and Down select a row, Enter runs it, Escape closes the menu. A menu with more
    // than MenuSearch.MaxWithoutSearch rows has a search field: typing filters the rows and Escape clears it first.
    public sealed class ContextMenuHost
    {
        private const float TargetHeight = 24.0f;
        private const float SearchHeight = 27.0f;
        private const float FooterHeight = 20.0f;
        private const int MaxResults = 16;

        private readonly string _id;
        private readonly TextBuffer _query = new(128);
        private ContextMenuContext? _context;
        private Vector2 _position;
        private bool _atMouse;
        private bool _open;
        private bool _search;
        private bool _fieldActive;
        private bool _queryChanged;
        // Index in the rows shown now (all rows, or the search's results), -1 = none.
        private int _selected = -1;
        // The keyboard moved the selection: scroll to it.
        private bool _reveal;
        private Vector2? _mouse;
        // Frames in which a hovered row takes the selection: hovering is known a frame after the mouse moved.
        private int _mouseMoved;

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
            foreach (IContextMenuTool tool in tools.ContextMenuTools)
                if ((menu.Target ??= tools.SafeMenuTarget(tool, context)) is not null)
                    break;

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
                    if (menu.Entries.Count > 0)
                    {
                        Gui.OpenPopup(_id);
                        _query.Text = string.Empty;
                        _search = MenuSearch.HasSearch(menu.Rows().Count);
                        _fieldActive = false;
                        _selected = -1;
                        _mouse = null;
                        _mouseMoved = 0;
                    }
                }
            }
            if (menu is null && IsOpen && _context is not null)
                menu = Build(_context);
            float width = menu?.MeasureWidth(_search) ?? ContextMenu.Width;
            Gui.KeepPopupOnEscape(_search && !_query.IsEmpty);
            using var popup = Gui.Popup(_id, _position, new Vector2(width, 0.0f));
            IsOpen = popup.IsOpen;
            if (!popup.IsOpen || _context is null)
                return;
            menu ??= Build(_context);

            Vector2 mouse = Gui.MousePosition;
            _mouseMoved = _mouse is { } last && (last.x != mouse.x || last.y != mouse.y) ? 2 : Math.Max(_mouseMoved - 1, 0);
            _mouse = mouse;

            if (menu.Target is { } target)
                DrawTarget(target, width);
            if (_search)
                DrawSearch(width);
            string[] words = _search ? MenuSearch.Words(_query.Text) : Array.Empty<string>();
            List<ContextMenu.Row> all = menu.Rows();
            List<ContextMenu.Row> rows = all;
            if (words.Length > 0)
                rows = MenuSearch.Filter(all.Select(r => new MenuSearch.Row(r.Label, r.Enabled, r.List, r.Keywords)).ToList(), _query.Text)
                    .Select(i => all[i]).ToList();
            if (_queryChanged)
            {
                _queryChanged = false;
                _selected = words.Length > 0 ? rows.FindIndex(r => r.Enabled) : -1;
                _reveal = true;
            }
            if (_selected >= rows.Count)
                _selected = -1;

            Action? clicked = Keys(rows);
            clicked ??= words.Length > 0 ? DrawResults(rows, words, width) : DrawBody(menu, rows, width);
            if (_search)
                DrawFooter(width, words.Length > 0 ? $"{rows.Count} of {all.Count}" : null);
            _reveal = false;
            if (clicked is null)
                return;
            Gui.ClosePopup();
            clicked();
        }

        private static void DrawTarget(ContextMenuTarget target, float width)
        {
            using var canvas = Gui.Canvas("##target", new Vector2(width, TargetHeight));
            Painter draw = canvas.Draw;
            Rect rect = Rect.FromXYWH(0.0f, 0.0f, width, TargetHeight);
            draw.RectFilled(rect, Style.Color(StyleColor.TopBarBg), 3.0f);
            draw.Line(new Vector2(0.0f, TargetHeight - 0.5f), new Vector2(width, TargetHeight - 0.5f), Style.Color(StyleColor.Border));
            target.Icon.Draw(draw, new Vector2(ContextMenu.Padding + 13.0f, rect.Center.y), ToggleButton.IconSize);
            float x = ContextMenu.Padding + 26.0f;
            float right = width - 8.0f;
            string name;
            using (Gui.Font(FontStyle.Bold))
            {
                name = Fit(target.Name, right - x);
                Vector2 size = Gui.MeasureText(name);
                draw.Text(new Vector2(x, MathF.Round(rect.Center.y - size.y * 0.5f)), Style.Color(StyleColor.Text), name);
                x += size.x + 8.0f;
            }
            string detail = target.Detail ?? string.Empty;
            string shown = detail.Length > 0 && right - x > 24.0f ? Fit(detail, right - x) : string.Empty;
            if (shown.Length > 0)
                draw.Text(new Vector2(x, MathF.Round(rect.Center.y - Gui.MeasureText(shown).y * 0.5f)), Style.Color(StyleColor.TextDim), shown);
            if (Gui.HitArea("##target_hit", rect).Hovered() && (name != target.Name || shown != detail))
                Gui.Tooltip(detail.Length > 0 ? $"{target.Name}\n{detail}" : target.Name);
        }

        private void DrawSearch(float width)
        {
            using var canvas = Gui.Canvas($"{_id}_search", new Vector2(width, SearchHeight));
            using var region = Gui.Region("##search_region", Rect.FromXYWH(ContextMenu.Padding, ContextMenu.Padding, width - ContextMenu.Padding * 2.0f,
                SearchHeight - ContextMenu.Padding), out _);
            bool hadText = !_query.IsEmpty;
            if (!_fieldActive && !Gui.AnyItemActive)
                Gui.FocusNext();
            Result result = Gui.TextField("##query", _query, "Search", width - ContextMenu.Padding * 2.0f, TextFieldFlags.CaptureNavKeys | TextFieldFlags.SearchIcon);
            _fieldActive = (result & Result.Active) != 0;
            if ((result & Result.Changed) != 0)
                _queryChanged = true;
            if (hadText && Gui.KeyPressed(Key.Escape, false))
            {
                _query.Text = string.Empty;
                _queryChanged = true;
            }
        }

        // Up and Down move the selection, Enter returns the selected row's action.
        private Action? Keys(List<ContextMenu.Row> rows)
        {
            int direction = Gui.KeyPressed(Key.Down) ? 1 : Gui.KeyPressed(Key.Up) ? -1 : 0;
            if (direction != 0)
            {
                _selected = MenuSearch.Step(rows.Select(r => r.Enabled).ToArray(), _selected, direction);
                _reveal = true;
            }
            return Gui.KeyPressed(Key.Enter, false) && _selected >= 0 && rows[_selected].Enabled ? rows[_selected].Clicked : null;
        }

        private static void DrawFooter(float width, string? count)
        {
            using var canvas = Gui.Canvas("##footer", new Vector2(width, FooterHeight));
            Painter draw = canvas.Draw;
            draw.Line(new Vector2(ContextMenu.Padding, 0.5f), new Vector2(width - ContextMenu.Padding, 0.5f), Style.Color(StyleColor.Border));
            using (Gui.Font(FontStyle.Default, 11.0f))
            {
                const string keys = "Up/Down   Enter   Esc";
                Vector2 size = Gui.MeasureText(keys);
                float y = MathF.Round((FooterHeight - size.y) * 0.5f);
                draw.Text(new Vector2(width - size.x - 8.0f, y), Style.Color(StyleColor.TextDim), keys);
                if (count is not null)
                    draw.Text(new Vector2(8.0f, y), Style.Color(StyleColor.TextDim), count);
            }
        }

        // The whole menu, scrolling between the search field and the footer when it's taller than the screen.
        private Action? DrawBody(ContextMenu menu, List<ContextMenu.Row> rows, float width)
        {
            float room = Gui.PopupMaxHeight - (_search ? SearchHeight + FooterHeight : 0.0f) - (menu.Target is null ? 0.0f : TargetHeight) - ContextMenu.Padding * 5.0f;
            if (menu.MeasureHeight() <= room)
                return DrawEntries(menu, rows, width);
            using var area = Gui.ScrollArea($"{_id}_body", new Vector2(width, room));
            return area.IsOpen ? DrawEntries(menu, rows, MathF.Max(Gui.AvailableSize.x, 1.0f)) : null;
        }

        // rows are menu.Rows(), in order.
        private Action? DrawEntries(ContextMenu menu, List<ContextMenu.Row> rows, float width)
        {
            Action? clicked = null;
            int index = 0;
            int row = 0;
            while (index < menu.Entries.Count)
            {
                if (menu.Entries[index].EntryType == ContextMenu.EntryType.List)
                {
                    using (Gui.Id(index))
                        clicked ??= DrawList(menu.Entries[index], rows, ref row, width);
                    index++;
                    continue;
                }
                int end = index;
                while (end < menu.Entries.Count && menu.Entries[end].EntryType != ContextMenu.EntryType.List)
                    end++;
                clicked ??= DrawRows(menu, rows, ref row, index, end, width);
                index = end;
            }
            return clicked;
        }

        // Ordinary entries from first up to end in one canvas; returns the clicked one's action.
        private Action? DrawRows(ContextMenu menu, List<ContextMenu.Row> rows, ref int row, int first, int end, float width)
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
                else if (entry.IsRow)
                {
                    Reveal(rect, row);
                    using (Gui.Id(i))
                        clicked ??= DrawRow(draw, rect, rows[row], row, Array.Empty<string>());
                    row++;
                }
                y += entry.Height + ContextMenu.Gap;
            }
            return clicked;
        }

        // The search's results as one list, scrolling when there are many.
        private Action? DrawResults(List<ContextMenu.Row> rows, string[] words, float width)
        {
            const float step = ContextMenu.RowHeight + ContextMenu.Gap;
            if (rows.Count == 0)
            {
                using var empty = Gui.Canvas($"{_id}_none", new Vector2(width, ContextMenu.RowHeight + ContextMenu.Padding * 2.0f));
                const string none = "No entry matches";
                empty.Draw.Text(new Vector2(12.0f, MathF.Round((ContextMenu.RowHeight + ContextMenu.Padding * 2.0f - Gui.MeasureText(none).y) * 0.5f)),
                    Style.Color(StyleColor.TextDim), none);
                return null;
            }
            float height = Math.Min(rows.Count, MaxResults) * step - ContextMenu.Gap + ContextMenu.Padding * 2.0f;
            using var area = Gui.ScrollArea($"{_id}_results", new Vector2(width, height));
            if (!area.IsOpen)
                return null;
            float inner = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##results", new Vector2(inner, rows.Count * step - ContextMenu.Gap + ContextMenu.Padding * 2.0f));
            Action? clicked = null;
            for (int i = 0; i < rows.Count; i++)
            {
                Rect rect = Rect.FromXYWH(ContextMenu.Padding, ContextMenu.Padding + i * step, inner - ContextMenu.Padding * 2.0f, ContextMenu.RowHeight);
                Reveal(rect, i);
                if (!Gui.IsVisible(rect))
                    continue;
                using (Gui.Id(i))
                    clicked ??= DrawRow(canvas.Draw, rect, rows[i], i, words);
            }
            return clicked;
        }

        // Scrolls to the row when the keyboard just selected it.
        private void Reveal(Rect rect, int index)
        {
            if (_reveal && index == _selected)
                Gui.ScrollTo(rect);
        }

        // Moving the mouse over an enabled row selects it, so the mouse and the keyboard share one highlight.
        private Result Hit(string id, Rect rect, int index, bool enabled)
        {
            Result hit = Gui.HitArea(id, rect);
            if (enabled && _mouseMoved > 0 && hit.Hovered())
                _selected = index;
            return hit;
        }

        private Action? DrawRow(Painter draw, Rect rect, ContextMenu.Row row, int index, string[] words)
        {
            Result hit = Hit("##entry", rect, index, row.Enabled);
            bool picked = row.Enabled && index == _selected;
            bool on = row.Chosen ?? picked;
            ToggleButton.Background(draw, rect, on, row.Enabled, row.Chosen is not null && picked, row.Enabled && (hit & Result.Active) != 0);
            if (row.Chosen is { } chosen)
                ToggleButton.Dot(draw, rect, ToggleDot.Radio, chosen, row.Enabled);
            ToggleButton.Colors(on, row.Enabled, row.IconColor, out Color32 icon, out Color32 text);
            Color32 dim = on ? text : Style.Color(StyleColor.TextDim);
            float cy = rect.Center.y;
            float textY = MathF.Round(cy - Gui.MeasureText("A").y * 0.5f);
            float right = rect.max.x - 8.0f;
            if (row.On is { } state)
            {
                DrawSwitch(draw, new Vector2(right - ContextMenu.SwitchWidth, cy), state, row.Enabled);
                right -= ContextMenu.SwitchWidth + ContextMenu.SideGap;
            }
            else if (!string.IsNullOrEmpty(row.Shortcut))
            {
                float keys = Gui.MeasureText(row.Shortcut).x;
                draw.Text(new Vector2(right - keys, textY), dim, row.Shortcut);
                right -= keys + ContextMenu.SideGap;
            }
            if (row.Icon != Icon.None)
                draw.Icon(row.Icon, new Vector2(rect.min.x + 13.0f, cy), ToggleButton.IconSize, icon);
            float x = rect.min.x + 26.0f;
            if (row.List is not null)
            {
                string list = $"{row.List} > ";
                draw.Text(new Vector2(x, textY), dim, list);
                x += Gui.MeasureText(list).x;
            }
            string shown = Fit(row.Label, right - x);
            draw.Text(new Vector2(x, textY), text, shown);
            if (row.Hint is not null && shown == row.Label)
            {
                float from = x + Gui.MeasureText(shown).x + 8.0f;
                Color32 color = dim;
                color.a = (byte)(row.Enabled ? dim.a : 120);
                draw.Text(new Vector2(from, textY), color, row.Hint.Fit(right - from, s => Gui.MeasureText(s).x));
            }
            else if (row.Note is { Length: > 0 } note && shown == row.Label && x + Gui.MeasureText(shown).x + 8.0f + Gui.MeasureText(note).x <= right)
                draw.Text(new Vector2(x + Gui.MeasureText(shown).x + 8.0f, textY), dim, note);
            (int start, int length) = MenuSearch.Highlight(shown, words);
            if (length > 0)
            {
                float from = x + Gui.MeasureText(shown[..start]).x;
                float to = x + Gui.MeasureText(shown[..(start + length)]).x;
                draw.Line(new Vector2(from, rect.max.y - 4.5f), new Vector2(to, rect.max.y - 4.5f), on ? text : Style.Color(StyleColor.ActiveObject));
                if (!on)
                    draw.Text(new Vector2(from, textY), Style.Color(StyleColor.ActiveObject), shown.Substring(start, length));
            }
            if ((row.Tooltip ?? (shown != row.Label ? row.Label : null)) is { Length: > 0 } tooltip && hit.Hovered())
                Gui.Tooltip(tooltip);
            return row.Enabled && hit.Clicked() ? row.Clicked : null;
        }

        private static void DrawSwitch(Painter draw, Vector2 left, bool on, bool enabled)
        {
            Rect track = Rect.FromXYWH(left.x, MathF.Round(left.y - 6.0f), ContextMenu.SwitchWidth, 12.0f);
            draw.RectFilled(track, Style.Color(on && enabled ? StyleColor.AccentHover : StyleColor.SegmentBg), 6.0f);
            draw.Rect(track, Style.Color(StyleColor.Border), 6.0f);
            draw.CircleFilled(new Vector2(on ? track.max.x - 6.0f : track.min.x + 6.0f, track.Center.y), 4.0f,
                Style.Color(on && enabled ? StyleColor.TextOnAccent : StyleColor.TextDim));
        }

        // A List entry: a framed block with its label on a header strip, then the rows in a dark scrollable well; returns the clicked row's action.
        private Action? DrawList(ContextMenu.Entry entry, List<ContextMenu.Row> rows, ref int row, float width)
        {
            const float header = ContextMenu.ListHeaderHeight;
            int first = row;
            row += entry.Items.Count;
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
            float inner = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##list_rows", new Vector2(inner, entry.Items.Count * ContextMenu.RowHeight));
            Painter draw = canvas.Draw;
            for (int i = 0; i < entry.Items.Count; i++)
            {
                ContextMenu.Row item = rows[first + i];
                Rect rect = Rect.FromXYWH(0.0f, i * ContextMenu.RowHeight, inner, ContextMenu.RowHeight);
                Reveal(rect, first + i);
                if (!Gui.IsVisible(rect))
                    continue;
                Result hit;
                using (Gui.Id(i))
                    hit = Hit("##list_row", rect, first + i, item.Enabled);
                float room = inner - ContextMenu.Padding - 32.0f;
                float noteWidth = string.IsNullOrEmpty(item.Note) ? 0.0f : Gui.MeasureText(item.Note).x + 10.0f;
                string shown = Fit(item.Label, room - MathF.Min(noteWidth, room * 0.5f));
                if ((item.Tooltip ?? (shown != item.Label ? item.Label : null)) is string tooltip)
                    Gui.Tooltip(tooltip);
                bool on = item.Enabled && first + i == _selected;
                if (on)
                    draw.RectFilled(rect, Style.Color(StyleColor.Accent));
                else if (i % 2 == 1)
                    draw.RectFilled(rect, new Color32(255, 255, 255, 14));
                Color32 text = Style.Color(on ? StyleColor.TextOnAccent : item.Enabled && !item.Dim ? StyleColor.Text : StyleColor.TextDim);
                float cy = rect.Center.y;
                draw.Icon(item.Icon, new Vector2(ContextMenu.Padding + 12.0f, cy), 12.0f, item.Enabled ? item.IconColor ?? text : text);
                draw.Text(new Vector2(ContextMenu.Padding + 24.0f, MathF.Round(cy - Gui.MeasureText(shown).y * 0.5f)), text, shown);
                if (noteWidth > 0.0f)
                {
                    string note = Fit(item.Note!, room * 0.5f);
                    draw.Text(new Vector2(inner - 8.0f - Gui.MeasureText(note).x, MathF.Round(cy - Gui.MeasureText(note).y * 0.5f)),
                        on ? text : Style.Color(StyleColor.TextDim), note);
                }
                if (item.Enabled && hit.Clicked())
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
