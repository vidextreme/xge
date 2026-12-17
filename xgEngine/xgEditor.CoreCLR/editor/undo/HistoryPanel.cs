// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The undo history: oldest action at the top, the last applied one marked (accent bar and arrow), undone actions
    // below it dimmed. Double-click a row to undo or redo up to it; the first row is the initial state.
    [PanelTool("History", Icon = "Clock", Unique = true, Priority = 25, Tooltip = "Every editor action, with undo and redo")]
    public sealed class HistoryPanel : Panel, IPanelTool
    {
        private const float RowHeight = 22.0f;
        private const float HeaderHeight = 22.0f;
        private const float FooterHeight = 22.0f;
        private const float WideWidth = 520.0f;
        private const float NarrowWidth = 380.0f;
        private const float ScopePopupWidth = 200.0f;
        private const string ScopePopupId = "##history_scope";

        private static readonly string[] _scopeNames = { "All", "Selection", "Scenes", "Assets", "Editor" };
        private static readonly Color32 _selectionChip = new(124, 108, 220, 70);
        private static readonly Color32 _sceneChip = new(29, 158, 117, 70);
        private static readonly Color32 _assetChip = new(239, 159, 39, 70);
        private static readonly Color32 _editorChip = new(255, 255, 255, 24);
        private static readonly Color32 _undoneShade = new(0, 0, 0, 70);
        private const byte UndoneAlpha = 105;
        private const byte AppliedTimeAlpha = 175;

        private readonly TextBuffer _search = new(128);
        private readonly List<int> _rows = new();
        private ListState _list;
        private int _scope;
        private bool _openScope;
        private Rect _scopeButton;
        private int _seenVersion = -1;
        private string _seenSearch = string.Empty;
        private int _seenScope = -1;

        public override string Title => "History";
        public int InstanceIndex { get; set; }
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;
        public override string? MenuPath => "General/History";
        public override DockSlot Slot => DockSlot.Right;
        public override Icon PanelIcon => Icon.Clock;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        protected override void OnGUI()
        {
            if (SceneUndo.System is not { } undo)
            {
                Gui.Label("The undo system isn't running.");
                return;
            }
            DrawToolbar(undo);
            DrawHeader();
            bool scroll = Rebuild(undo);
            DrawList(undo, scroll);
            DrawFooter(undo);
            DrawScopePopup();
        }

        private void DrawToolbar(UndoSystem undo)
        {
            using (Gui.Toolbar())
            {
                Color32 icon = Style.Color(StyleColor.Icon);
                using (Gui.Disabled(!undo.CanUndo))
                    if (Gui.IconFrameButton("##history_undo", Icon.Undo, icon))
                        undo.Undo();
                Gui.Tooltip((undo.CanUndo ? $"Undo {undo.Entries[undo.Cursor - 1].Label}" : "Nothing to undo") + $" ({ShortcutText("Undo", "Ctrl+Z")})");
                using (Gui.Disabled(!undo.CanRedo))
                    if (Gui.IconFrameButton("##history_redo", Icon.Redo, icon))
                        undo.Redo();
                Gui.Tooltip((undo.CanRedo ? $"Redo {undo.Entries[undo.Cursor].Label}" : "Nothing to redo") + $" ({ShortcutText("Redo", "Ctrl+Shift+Z")})");
                if (Gui.Button($"Scope: {_scopeNames[_scope]}"))
                    _openScope = true;
                _scopeButton = Gui.ItemRect;
                Gui.Tooltip("Show the actions of one scope only");
                Gui.SearchField("##history_search", _search, 0.0f);
                using (Gui.Disabled(undo.Entries.Count == 0))
                    if (Gui.IconButton("##history_clear", Icon.Trash, 16.0f, Style.Color(StyleColor.Icon)))
                        ConfirmClear(undo);
                Gui.Tooltip("Clear the history (the scenes keep their current state)");
            }
        }

        private static string ShortcutText(string method, string fallback) =>
            Subsystem.Get<Tools>()?.Shortcuts.TextOf($"{typeof(UndoCommands).FullName}.{method}") is { Length: > 0 } text ? text : fallback;

        private static void ConfirmClear(UndoSystem undo) => ConfirmDialog.Open(new ConfirmRequest
        {
            Title = "Clear History",
            Message = $"Clear all {undo.Entries.Count} actions from the history?",
            Detail = "They can't be undone or redone afterwards. The scenes keep their current state.",
            YesLabel = "Clear",
            NoLabel = "Cancel",
            Confirm = undo.Clear,
        });

        private void DrawHeader()
        {
            float width = Math.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##history_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            Color32 dim = Style.Color(StyleColor.TextDim);
            float textY = (HeaderHeight - Gui.MeasureText("A").y) * 0.5f;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.PanelHeaderBg));
            draw.Line(new Vector2(0.0f, HeaderHeight - 0.5f), new Vector2(width, HeaderHeight - 0.5f), Style.Color(StyleColor.Border));
            Layout layout = Columns(width);
            draw.Text(new Vector2(layout.Time, textY), dim, "Time");
            draw.Text(new Vector2(layout.Action, textY), dim, "Action");
            draw.Text(new Vector2(layout.Scope, textY), dim, "Scope");
        }

        // Column positions for the panel width: the date and the scope name drop out when it gets narrow (both stay in
        // the row tooltip).
        private readonly record struct Layout(float Time, float Action, float Scope, string TimeFormat, bool ScopeName);

        private static Layout Columns(float width)
        {
            float left = EditorStyle.SelectionBarWidth + 6.0f;
            if (width >= WideWidth)
                return new Layout(left, left + 150.0f, width - 170.0f, "yyyy-MM-dd HH:mm:ss", true);
            if (width >= NarrowWidth)
                return new Layout(left, left + 70.0f, width - 130.0f, "HH:mm:ss", true);
            return new Layout(left, left + 70.0f, width - 44.0f, "HH:mm:ss", false);
        }

        // Rows: -1 is the initial state, i >= 0 entry i. Returns true when the current row should be scrolled into view.
        private bool Rebuild(UndoSystem undo)
        {
            string search = _search.ToString();
            if (_seenVersion == undo.Version && _seenSearch == search && _seenScope == _scope)
                return false;
            bool moved = _seenVersion != undo.Version;
            _seenVersion = undo.Version;
            _seenSearch = search;
            _seenScope = _scope;
            _rows.Clear();
            _rows.Add(-1);
            for (int i = 0; i < undo.Entries.Count; i++)
            {
                UndoEntry entry = undo.Entries[i];
                if (_scope != 0 && KindIndex(entry.Scope.Kind) != _scope)
                    continue;
                if (search.Length > 0 && !entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase)
                    && !entry.Scope.Display.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;
                _rows.Add(i);
            }
            return moved;
        }

        private static int KindIndex(UndoScopeKind kind) => kind switch
        {
            UndoScopeKind.Selection => 1,
            UndoScopeKind.Scene => 2,
            UndoScopeKind.Asset => 3,
            _ => 4,
        };

        private void DrawList(UndoSystem undo, bool scroll)
        {
            int currentRow = _rows.IndexOf(undo.Cursor - 1);
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.None;
            if (scroll && currentRow >= 0)
            {
                _list.First = currentRow;
                _list.Flags |= ListFlags.ScrollToFirst;
            }
            float height = Math.Max(Gui.AvailableSize.y - FooterHeight, RowHeight);
            using ListScope list = Gui.List("##history_list", ref _list, new Vector2(0.0f, height));
            if (!list.IsOpen)
                return;

            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            Color32 faded = WithAlpha(dim, UndoneAlpha);
            Color32 appliedTime = WithAlpha(text, AppliedTimeAlpha);
            Color32 accent = Style.Color(StyleColor.Accent);
            Color32 selection = Style.Color(StyleColor.Selection);
            float width = Math.Max(Gui.AvailableSize.x, 1.0f);
            Layout layout = Columns(width);
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            int? jump = null;

            for (int r = _list.First; r < _list.Last && r < _rows.Count; ++r)
            {
                int index = _rows[r];
                UndoEntry? entry = index >= 0 ? undo.Entries[index] : null;
                bool current = index == undo.Cursor - 1;
                bool undone = index >= undo.Cursor;
                using ListRowScope row = Gui.ListRow(r, false);
                if (row.DoubleClicked)
                    jump = index + 1;
                if (entry is not null)
                    Gui.Tooltip(RowTooltip(entry, undone));

                Painter draw = row.Draw;
                Color32 color = undone ? faded : text;
                if (undone)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), _undoneShade);
                if (index == undo.Cursor && index >= 0)
                    draw.Line(new Vector2(0.0f, 0.5f), new Vector2(width, 0.5f), WithAlpha(accent, 150));
                if (current)
                {
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), new Color32(selection.r, selection.g, selection.b, 150));
                    EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                }
                if (entry is not null)
                {
                    using (Gui.Font(FontStyle.Mono))
                        draw.Text(new Vector2(layout.Time, textY), undone ? faded : appliedTime, entry.Time.ToString(layout.TimeFormat));
                }
                float x = layout.Action;
                if (current)
                {
                    float cy = RowHeight * 0.5f;
                    draw.TriangleFilled(new Vector2(x, cy - 4.0f), new Vector2(x, cy + 4.0f), new Vector2(x + 6.0f, cy), accent);
                }
                x += 12.0f;
                string label = entry?.Label ?? "Initial State";
                draw.Text(new Vector2(x, textY), entry is null && !current ? dim : color, Fit(label, layout.Scope - x - 8.0f));
                if (entry is not null)
                    DrawScope(draw, layout.Scope, entry.Scope, color, undone, textY, layout.ScopeName ? width - layout.Scope - 6.0f : 0.0f);
            }
            if (jump is int target)
                undo.JumpTo(target);
        }

        private static string RowTooltip(UndoEntry entry, bool undone)
        {
            string text = $"{entry.Label}\n{entry.Time:yyyy-MM-dd HH:mm:ss} · {entry.Scope.Display}";
            if (entry.Steps.Count > 1)
                text += $"\n{entry.Steps.Count} steps: " + string.Join(", ", entry.Steps.Select(s => s.Scope.Display).Distinct());
            return text + (undone ? "\nUndone. Double-click to redo up to here." : "\nDouble-click to undo everything after it.");
        }

        private static void DrawScope(Painter draw, float x, UndoScope scope, Color32 color, bool undone, float textY, float maxWidth)
        {
            (string tag, Color32 fill) = scope.Kind switch
            {
                UndoScopeKind.Selection => ("SEL", _selectionChip),
                UndoScopeKind.Scene => ("SCN", _sceneChip),
                UndoScopeKind.Asset => ("AST", _assetChip),
                _ => ("EDT", _editorChip),
            };
            float tagWidth = Gui.MeasureText(tag).x + 10.0f;
            Rect chip = Rect.FromXYWH(x, 4.0f, tagWidth, RowHeight - 8.0f);
            if (undone)
                draw.Rect(chip, color, 3.0f);
            else
                draw.RectFilled(chip, fill, 3.0f);
            draw.Text(new Vector2(x + 5.0f, textY), color, tag);
            if (maxWidth > tagWidth + 6.0f)
                draw.Text(new Vector2(x + tagWidth + 6.0f, textY), color, Fit(scope.Display, maxWidth - tagWidth - 6.0f));
        }

        private void DrawFooter(UndoSystem undo)
        {
            float width = Math.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##history_footer", new Vector2(width, FooterHeight));
            Painter draw = canvas.Draw;
            Color32 dim = Style.Color(StyleColor.TextDim);
            float textY = (FooterHeight - Gui.MeasureText("A").y) * 0.5f;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, FooterHeight), Style.Color(StyleColor.PanelHeaderBg));
            int undone = undo.Entries.Count - undo.Cursor;
            string left = $"{undo.Entries.Count} actions · {undone} undone";
            draw.Text(new Vector2(8.0f, textY), dim, left);
            string right = $"{ShortcutText("Undo", "Ctrl+Z")} undo · {ShortcutText("Redo", "Ctrl+Shift+Z")} redo · double-click to jump";
            float rightWidth = Gui.MeasureText(right).x;
            if (8.0f + Gui.MeasureText(left).x + 24.0f + rightWidth < width)
                draw.Text(new Vector2(width - rightWidth - 8.0f, textY), dim, right);
        }

        private void DrawScopePopup()
        {
            if (_openScope)
            {
                _openScope = false;
                Gui.OpenPopup(ScopePopupId);
            }
            Vector2 position = new(_scopeButton.min.x, _scopeButton.max.y + 2.0f);
            using var popup = Gui.Popup(ScopePopupId, position, new Vector2(ScopePopupWidth, 0.0f));
            if (!popup.IsOpen)
                return;
            float width = ScopePopupWidth - 8.0f;
            using var canvas = Gui.Canvas("##history_scope_rows", new Vector2(width, _scopeNames.Length * (RowHeight + 2.0f) + 4.0f));
            Painter draw = canvas.Draw;
            float y = 2.0f;
            for (int i = 0; i < _scopeNames.Length; i++)
            {
                if (ToggleButton.Draw(draw, "##history_scope" + i, Rect.FromXYWH(4.0f, y, width - 8.0f, RowHeight), Icon.None, null, _scopeNames[i],
                    null, null, _scope == i, true, ToggleDot.Radio).Clicked())
                {
                    _scope = i;
                    Gui.ClosePopup();
                }
                y += RowHeight + 2.0f;
            }
        }

        private static Color32 WithAlpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        private static string Fit(string text, float maxWidth)
        {
            if (maxWidth <= 0.0f)
                return string.Empty;
            if (Gui.MeasureText(text).x <= maxWidth)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
            {
                string cut = text[..length] + "...";
                if (Gui.MeasureText(cut).x <= maxWidth)
                    return cut;
            }
            return "...";
        }
    }
}
