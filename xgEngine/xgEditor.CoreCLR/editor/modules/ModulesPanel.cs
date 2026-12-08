// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The script module tree (HSM): a vertical ribbon of commands on the left; on the right the Game and Editor tabs over
    // the tree (Game: the game's modules; Editor: the editor's own branch and the nodes added there), a filter, the tree
    // drawn like the Hierarchy (host icon, id, host chip, status dot), the selected node's details, and a Console control
    // below scoped to the selected node (or its subtree). root is always the first row. The editor's original modules
    // (editor up to root) are locked: they can't be shut down, restarted, paused or removed, but nodes can be added under
    // them. In the Game tab they are hidden and their game children move up to the nearest shown ancestor with a "via"
    // note. Row right-click opens every command as a context menu. The snapshot refreshes 4 times a second and the
    // selection follows the node id. Tree changes go through ScriptRuntime.RunBetweenFrames.
    [PanelTool("Modules", Icon = "Stack", Unique = true, Priority = 40, Tooltip = "Script module tree of the engine")]
    public sealed class ModulesPanel : Panel, IPanelTool, IPersistentPanel, IContextMenuTool
    {
        public const string ItemSource = "modules.item";
        private const float RowHeight = 20.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float RibbonWidth = 200.0f;
        private const float TabsHeight = 26.0f;
        private const float MinConsole = 150.0f;
        private const float MinTop = 120.0f;
        private const float MinDetails = 90.0f;
        private const float WideLayout = 560.0f;
        private const float MinTree = 180.0f;
        private const float MinDetailsWidth = 220.0f;
        private const int FirstLineDepth = 1;
        private const int MaxLineDepth = 63;
        private const long RefreshMs = 250;

        internal static readonly Color32 RunningColor = new(110, 200, 120, 255);
        internal static readonly Color32 PausedColor = new(240, 184, 74, 255);
        internal static readonly Color32 StoppedColor = new(130, 134, 142, 255);
        internal static readonly Color32 FailedColor = new(235, 100, 90, 255);
        private static readonly Color32 SystemColor = new(150, 154, 162, 255);
        private static readonly Color32 ChipBg = new(255, 255, 255, 18);
        private static readonly Color32 NullColor = new(170, 160, 200, 255);

        private struct Row
        {
            public ScriptModuleInfo Info;
            public int Depth;
            public bool HasChildren;
            public bool LastSibling;
            public ulong Guides;
            public string? Via;
        }

        private sealed class ActionEntry
        {
            public required RibbonItem Item;
            public required Func<string?> Reason;
            public required string Tooltip;
        }

        private static ModulesPanel? _instance;

        private readonly Ribbon _ribbon = new() { Side = RibbonSide.Left, ShowTabs = false };
        private readonly ConsoleView _console = new();
        private readonly HashSet<string> _editorOwned = new(StringComparer.Ordinal);
        private readonly List<ActionEntry> _actions = new();
        private readonly List<Row> _rows = new();
        private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _system = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ScriptModuleInfo> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<ScriptModuleInfo>> _children = new(StringComparer.Ordinal);
        private readonly ContextMenuHost _menu = new("modules_context");
        private readonly TextBuffer _filter = new(128);
        private readonly int[] _chain = new int[MaxLineDepth + 2];
        private readonly RunModuleDialog _runDialog = new();
        private readonly NullNodeDialog _nullDialog = new();
        private readonly SaveConfigDialog _saveDialog = new();
        private List<ScriptModuleInfo> _snapshot = new();
        private ListState _list;
        private long _lastRefresh = long.MinValue;
        private string? _selected;
        private string _lastFilter = string.Empty;
        private bool _liveStats = true;
        private bool _showNull = true;
        private bool _editorTab;
        private bool _logChildren;
        private bool _propertiesOpen = true;
        private bool _liveOpen = true;
        private float _detailsHeight = 170.0f;
        private float _treeWidth = 320.0f;
        private float _consoleHeight = 200.0f;
        private float _listWidth;

        public ModulesPanel()
        {
            _instance = this;
            _console.ToolbarExtra = DrawConsoleExtra;
            _console.DetailHeight = 64.0f;
            BuildRibbon();
        }

        public override string Title => "Modules";
        public int InstanceIndex { get; set; }
        public override string? MenuPath => "General/Modules";
        public override DockSlot Slot => Standalone ? DockSlot.Floating : DockSlot.Center;
        public override Icon PanelIcon => Icon.Stack;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar | (Standalone ? PanelFlags.FillViewport : PanelFlags.None);

        // gameconfig EngineConfig.StandalonePanel = "Modules": the panel fills the main window on its own.
        internal static bool Standalone { get; } = string.Equals(ScriptModules.StandalonePanel, "Modules", StringComparison.OrdinalIgnoreCase);
        private bool EditorView => _editorTab;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        internal static ModulesPanel? Instance => _instance;
        internal IReadOnlyList<ScriptModuleInfo> Snapshot => _snapshot;
        internal ScriptModuleInfo? SelectedNode => _selected is not null && _byId.TryGetValue(_selected, out ScriptModuleInfo? info) ? info : null;
        internal bool IsSystem(string id) => _system.Contains(id);

        public JsonObject? SaveState() => new()
        {
            ["collapsed"] = LayoutState.Array(_collapsed),
            ["liveStats"] = _liveStats,
            ["showNull"] = _showNull,
            ["tab"] = EditorView ? "editor" : "game",
            ["logChildren"] = _logChildren,
            ["details"] = _detailsHeight,
            ["treeWidth"] = _treeWidth,
            ["consoleHeight"] = _consoleHeight,
            ["console"] = _console.SaveState(),
        };

        public void LoadState(JsonObject state)
        {
            foreach (string id in LayoutState.Texts(state, "collapsed"))
                _collapsed.Add(id);
            _liveStats = state["liveStats"]?.GetValue<bool>() ?? _liveStats;
            _showNull = state["showNull"]?.GetValue<bool>() ?? _showNull;
            if (state["tab"]?.GetValue<string>() is string tab)
                _editorTab = tab == "editor";
            _consoleHeight = state["consoleHeight"]?.GetValue<float>() ?? _consoleHeight;
            if (state["console"] is JsonObject console)
                _console.LoadState(console);
            _logChildren = state["logChildren"]?.GetValue<bool>() ?? _logChildren;
            _detailsHeight = state["details"]?.GetValue<float>() ?? _detailsHeight;
            _treeWidth = state["treeWidth"]?.GetValue<float>() ?? _treeWidth;
            _lastRefresh = long.MinValue;
        }

        public void Select(string? id) => _selected = id;

        public void SetTab(bool editor)
        {
            if (_editorTab == editor)
                return;
            _editorTab = editor;
            _lastRefresh = long.MinValue;
        }

        // Called when a node is added: one added in the Editor tab, or under a node that belongs to it, belongs to it too.
        internal static void NoteAdded(string id, string parent)
        {
            if (_instance is ModulesPanel panel && (panel._editorTab || panel._editorOwned.Contains(parent) || ModuleTabs.IsEditor(parent)))
                ModuleTabs.TagEditor(id);
        }

        protected override void OnGUI()
        {
            if (Standalone)
                Subsystem.Get<Tools>()?.Tick();
            Refresh(false);
            UpdateActions();
            float height = Gui.AvailableSize.y;
            using (Gui.Horizontal(0.0f))
            {
                using (Gui.ScrollArea("##modules_ribbon", new Vector2(RibbonWidth, height)))
                    _ribbon.OnGUI();
                using (Gui.Vertical())
                    DrawContent();
            }
            _menu.OnGUI();
            _runDialog.OnGUI(this);
            _nullDialog.OnGUI(this);
            _saveDialog.OnGUI(this);
            if (Standalone)
                ConfirmDialog.OnGUI();
        }

        private void DrawContent()
        {
            DrawTabs();
            DrawFilterBar();
            Vector2 full = Gui.AvailableSize;
            float maxConsole = MathF.Max(MinConsole, full.y - MinTop);
            _consoleHeight = Math.Clamp(_consoleHeight, MinConsole, maxConsole);
            using (Gui.Vertical())
            {
                using (Gui.ScrollArea("##modules_top", new Vector2(0.0f, MathF.Max(RowHeight, full.y - _consoleHeight - 6.0f)), ScrollAreaFlags.NoScrollbars))
                    DrawTop();
                Gui.Splitter("##modules_console_split", ref _consoleHeight, MinConsole, maxConsole);
                UpdateConsoleScope();
                using (Gui.ScrollArea("##modules_console", new Vector2(0.0f, 0.0f), ScrollAreaFlags.NoScrollbars))
                    _console.OnGUI();
            }
        }

        private void DrawTop()
        {
            Vector2 avail = Gui.AvailableSize;
            if (avail.x >= WideLayout)
            {
                float maxTree = MathF.Max(MinTree, avail.x - MinDetailsWidth);
                _treeWidth = Math.Clamp(_treeWidth, MinTree, maxTree);
                using (Gui.Horizontal(0.0f))
                {
                    using (Gui.Vertical())
                        DrawTree(new Vector2(_treeWidth, avail.y));
                    Gui.SplitterVertical("##modules_vsplit", ref _treeWidth, MinTree, maxTree);
                    using (Gui.ScrollArea("##modules_details", new Vector2(0.0f, avail.y), ScrollAreaFlags.Padded))
                        DrawDetails();
                }
            }
            else
            {
                float maxDetails = MathF.Max(MinDetails, avail.y - RowHeight * 3.0f);
                _detailsHeight = Math.Clamp(_detailsHeight, MinDetails, maxDetails);
                DrawTree(new Vector2(0.0f, MathF.Max(RowHeight, avail.y - _detailsHeight - 6.0f)));
                Gui.Splitter("##modules_split", ref _detailsHeight, MinDetails, maxDetails);
                using (Gui.ScrollArea("##modules_details", new Vector2(0.0f, 0.0f), ScrollAreaFlags.Padded))
                    DrawDetails();
            }
        }

        private void DrawTabs()
        {
            using var canvas = Gui.Canvas("##modules_tabs", new Vector2(0.0f, TabsHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, TabsHeight), Style.Color(StyleColor.TopBarBg));
            float x = 0.0f;
            x = Tab(draw, x, "##tab_game", "Game", Icon.Stack, !_editorTab, "The game's modules: everything outside the editor's own branch", false);
            Tab(draw, x, "##tab_editor", "Editor", Icon.Lock, _editorTab, "The editor's own modules and the nodes added under them; the original ones are locked", true);
        }

        private float Tab(Painter draw, float x, string id, string label, Icon icon, bool on, string tooltip, bool editor)
        {
            float width = Gui.MeasureText(label).x + 40.0f;
            Rect rect = Rect.FromXYWH(x, 0.0f, width, TabsHeight);
            Result hit = Gui.HitArea(id, rect);
            Gui.Tooltip(tooltip);
            if (on)
            {
                draw.RectFilled(rect, Style.Color(StyleColor.HeaderBg));
                draw.RectFilled(Rect.FromXYWH(x, 0.0f, width, 2.0f), Style.Color(StyleColor.Accent));
            }
            else if (hit.Hovered())
            {
                draw.RectFilled(rect, Style.Color(StyleColor.ButtonHover));
            }
            Color32 color = Style.Color(on ? StyleColor.Text : StyleColor.TextDim);
            draw.Icon(icon, new Vector2(x + 16.0f, TabsHeight * 0.5f), 13.0f, color);
            draw.Text(new Vector2(x + 28.0f, (TabsHeight - Gui.MeasureText(label).y) * 0.5f), color, label);
            if (hit.Clicked())
                SetTab(editor);
            return x + width + 1.0f;
        }

        private void UpdateConsoleScope()
        {
            if (SelectedNode is not ScriptModuleInfo info)
            {
                _console.SetScope(Array.Empty<string>(), "none");
                return;
            }
            HashSet<string> ids = new(StringComparer.Ordinal);
            if (_logChildren)
                CollectSubtree(info.Id, ids);
            else
                ids.Add(info.Id);
            _console.SetScope(ids, _logChildren && ids.Count > 1 ? $"{info.Id} +{ids.Count - 1}" : info.Id);
        }

        private void DrawConsoleExtra()
        {
            using var canvas = Gui.Canvas("##modules_children", new Vector2(132.0f, 22.0f));
            if (ToggleButton.Draw(canvas.Draw, "##include_children", Rect.FromXYWH(0.0f, 0.0f, 132.0f, 22.0f), Icon.None, null, "Include Children",
                null, null, _logChildren, true, ToggleDot.Check).Clicked())
                _logChildren = !_logChildren;
            Gui.Tooltip("Also shows the lines of the nodes under the selected one");
        }

        // Re-reads the engine's tree (every RefreshMs, or now) and rebuilds the rows.
        internal void Refresh(bool now)
        {
            long tick = Environment.TickCount64;
            string filter = _filter.Text.Trim();
            if (!now && _lastRefresh != long.MinValue && tick - _lastRefresh < RefreshMs && filter == _lastFilter)
                return;
            _lastRefresh = tick;
            _lastFilter = filter;
            _snapshot = ScriptModules.Snapshot();
            _byId.Clear();
            _children.Clear();
            foreach (ScriptModuleInfo info in _snapshot)
            {
                _byId.TryAdd(info.Id, info);
                if (!_children.TryGetValue(info.ParentId, out List<ScriptModuleInfo>? list))
                    _children[info.ParentId] = list = new List<ScriptModuleInfo>();
                list.Add(info);
            }
            _system.Clear();
            for (string id = ScriptModules.Self; id.Length > 0 && _system.Add(id);)
                id = _byId.TryGetValue(id, out ScriptModuleInfo? node) ? node.ParentId : string.Empty;
            if (_snapshot.Count > 0)
                _system.Add(_snapshot[0].Id);
            _editorOwned.Clear();
            foreach (ScriptModuleInfo info in _snapshot)
                if (!_system.Contains(info.Id) && (ModuleTabs.IsEditor(info.Id) || _editorOwned.Contains(info.ParentId)))
                    _editorOwned.Add(info.Id);
            if (_selected is not null && (!_byId.TryGetValue(_selected, out ScriptModuleInfo? kept) || !InView(kept)))
                _selected = null;
            _selected ??= _snapshot.Count > 0 ? _snapshot[0].Id : null;
            BuildRows(filter);
        }

        // Editor tab: the system branch and the nodes that belong to it. Game tab: root and every other node.
        private bool InView(ScriptModuleInfo info) =>
            info.Kind == ScriptModuleKind.Root || (EditorView ? _system.Contains(info.Id) || _editorOwned.Contains(info.Id)
                : !_system.Contains(info.Id) && !_editorOwned.Contains(info.Id));

        // A node not in view whose subtree can still show (system nodes in the Game tab promote their game children).
        private bool PassesThrough(ScriptModuleInfo info) => !EditorView && _system.Contains(info.Id);

        private bool IsShown(ScriptModuleInfo info, int depth)
        {
            if (depth == 0 && info.Kind == ScriptModuleKind.Root)
                return true;
            if (!InView(info))
                return false;
            return _showNull || info.Kind != ScriptModuleKind.Null;
        }

        private void BuildRows(string filter)
        {
            _rows.Clear();
            if (filter.Length > 0)
            {
                foreach (ScriptModuleInfo info in _snapshot)
                    if (InView(info) && Matches(info, filter))
                        _rows.Add(new Row { Info = info, Depth = 0, LastSibling = true });
                return;
            }
            if (_snapshot.Count == 0)
                return;
            ScriptModuleInfo root = _snapshot[0];
            bool open = !_collapsed.Contains(root.Id);
            int index = AddRow(root, 0, null);
            if (open)
                Visit(root.Id, 1, null);
            SetHasChildren(index);
            ComputeTreeLines();
        }

        private static bool Matches(ScriptModuleInfo info, string filter) =>
            info.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || HostLabel(info).Contains(filter, StringComparison.OrdinalIgnoreCase)
            || info.Path.Contains(filter, StringComparison.OrdinalIgnoreCase);

        private void Visit(string parentId, int depth, string? via)
        {
            if (!_children.TryGetValue(parentId, out List<ScriptModuleInfo>? children))
                return;
            foreach (ScriptModuleInfo child in children)
            {
                if (!InView(child) && !PassesThrough(child))
                    continue;
                if (!IsShown(child, depth))
                {
                    Visit(child.Id, depth, child.Id);
                    continue;
                }
                int index = AddRow(child, depth, via);
                if (!_collapsed.Contains(child.Id))
                    Visit(child.Id, depth + 1, null);
                SetHasChildren(index);
            }
        }

        private int AddRow(ScriptModuleInfo info, int depth, string? via)
        {
            _rows.Add(new Row { Info = info, Depth = Math.Min(depth, MaxLineDepth), Via = via });
            return _rows.Count - 1;
        }

        private void SetHasChildren(int index)
        {
            Row row = _rows[index];
            row.HasChildren = HasShownChildren(row.Info.Id, row.Depth + 1);
            _rows[index] = row;
        }

        private bool HasShownChildren(string id, int depth)
        {
            if (!_children.TryGetValue(id, out List<ScriptModuleInfo>? children))
                return false;
            foreach (ScriptModuleInfo child in children)
                if (IsShown(child, depth) || ((InView(child) || PassesThrough(child)) && HasShownChildren(child.Id, depth)))
                    return true;
            return false;
        }

        private void ComputeTreeLines()
        {
            Span<bool> laterSibling = stackalloc bool[MaxLineDepth + 2];
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                Row row = _rows[i];
                for (int d = row.Depth + 1; d < laterSibling.Length; d++)
                    laterSibling[d] = false;
                row.LastSibling = !laterSibling[row.Depth];
                laterSibling[row.Depth] = true;
                _rows[i] = row;
            }
            ulong mask = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                mask &= (1UL << row.Depth) - 1;
                row.Guides = mask;
                if (row.LastSibling)
                    mask &= ~(1UL << row.Depth);
                else
                    mask |= 1UL << row.Depth;
                _rows[i] = row;
            }
        }

        private void DrawFilterBar()
        {
            using (Gui.Toolbar())
            {
                Gui.SearchField("##modules_filter", _filter, 0.0f);
                int failed = _snapshot.Count(s => s.Status == ScriptModuleStatus.Failed);
                Gui.Label(failed > 0 ? $"{_snapshot.Count} nodes, {failed} failed" : $"{_snapshot.Count} nodes");
            }
        }

        private void DrawTree(Vector2 size)
        {
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.None;
            using ListScope list = Gui.List("##modules_list", ref _list, size);
            if (!list.IsOpen)
                return;
            _listWidth = Gui.AvailableSize.x;
            float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
            bool flat = _filter.Text.Trim().Length > 0;
            int selectedRow = _selected is null ? -1 : _rows.FindIndex(r => r.Info.Id == _selected);
            FillChain(selectedRow, flat);
            for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
            {
                Row row = _rows[i];
                bool selected = i == selectedRow;
                bool expanded = !_collapsed.Contains(row.Info.Id);
                TreeRowFlags flags = (row.HasChildren && !flat ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope scope = Gui.TreeRow(i, row.Depth, flags);
                bool hovered = scope.Interaction.Hovered();
                if (scope.Toggled || (scope.DoubleClicked && row.HasChildren))
                {
                    if (!_collapsed.Remove(row.Info.Id))
                        _collapsed.Add(row.Info.Id);
                    _lastRefresh = long.MinValue;
                }
                else if (scope.Clicked)
                {
                    Select(row.Info.Id);
                }
                if ((scope.Interaction & Result.RightClicked) != 0)
                {
                    Select(row.Info.Id);
                    _menu.Open(new ContextMenuContext(ItemSource, new object[] { row.Info }, this));
                }
                Painter draw = scope.Draw;
                float left = -(TreeArrowOffset + row.Depth * TreeIndent);
                if (selected)
                    EditorStyle.SelectionBar(draw, left, RowHeight);
                if (!flat)
                    DrawTreeLines(draw, row, i, expanded);
                DrawRow(draw, row, left, textY);
                if (hovered)
                    Gui.Tooltip(RowTooltip(row));
            }
        }

        private void FillChain(int selectedRow, bool flat)
        {
            Array.Fill(_chain, -1);
            if (selectedRow < 0 || flat)
                return;
            int depth = _rows[selectedRow].Depth;
            _chain[depth] = selectedRow;
            for (int i = selectedRow - 1; i >= 0 && depth > 0; i--)
                if (_rows[i].Depth < depth)
                {
                    depth = _rows[i].Depth;
                    _chain[depth] = i;
                }
        }

        private void DrawTreeLines(Painter draw, Row row, int index, bool expanded)
        {
            int depth = row.Depth;
            float cy = MathF.Floor(RowHeight * 0.5f) + 0.5f;
            bool OnPath(int level, int i) => level >= 1 && _chain[level] >= 0 && _chain[level - 1] >= 0 && i > _chain[level - 1] && i <= _chain[level];
            float LevelX(int level) => -(depth - level + 1) * TreeIndent - 8.0f + 0.5f;

            if (row.HasChildren && expanded && depth + 1 >= FirstLineDepth && index + 1 < _rows.Count && _rows[index + 1].Depth == depth + 1)
            {
                bool path = _chain[depth] == index && _chain[depth + 1] >= 0;
                draw.Line(new Vector2(-7.5f, cy + 4.0f), new Vector2(-7.5f, RowHeight), path ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine);
            }
            if (depth < FirstLineDepth)
                return;
            for (int level = FirstLineDepth; level < depth; level++)
                if ((row.Guides & (1UL << level)) != 0)
                    draw.Line(new Vector2(LevelX(level), 0.0f), new Vector2(LevelX(level), RowHeight), OnPath(level, index) ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine);
            Color32 own = OnPath(depth, index) ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine;
            float x = LevelX(depth);
            draw.Line(new Vector2(x, 0.0f), new Vector2(x, row.LastSibling ? cy + 0.5f : RowHeight), own);
            float end = row.HasChildren ? (expanded ? -13.0f : -12.0f) : 2.0f;
            draw.Line(new Vector2(x, cy), new Vector2(end, cy), own);
        }

        private void DrawRow(Painter draw, Row row, float left, float textY)
        {
            ScriptModuleInfo info = row.Info;
            bool system = _system.Contains(info.Id);
            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);

            float right = left + _listWidth - 6.0f;
            DrawStatusDot(draw, new Vector2(right - 5.0f, RowHeight * 0.5f), info);
            right -= 16.0f;
            string chip = system && info.Kind != ScriptModuleKind.Root ? "System" : HostLabel(info);
            float chipWidth = Gui.MeasureText(chip).x + 10.0f;
            if (right - chipWidth > 60.0f)
            {
                draw.RectFilled(Rect.FromXYWH(right - chipWidth, 3.0f, chipWidth, RowHeight - 6.0f), ChipBg, 3.0f);
                draw.Text(new Vector2(right - chipWidth + 5.0f, textY), dim, chip);
                right -= chipWidth + 6.0f;
            }

            float x = 22.0f;
            float nameWidth;
            using (Gui.Font(system ? FontStyle.Bold : FontStyle.Default))
                nameWidth = Gui.MeasureText(info.Id).x;
            float extent = x + nameWidth + 6.0f + (system && info.Kind != ScriptModuleKind.Root ? 14.0f : 0.0f)
                + (row.Via is not null ? Gui.MeasureText($"via {row.Via}").x : 0.0f);
            if (_liveStats && info.IsRunning && info.UpdateCount > 0)
            {
                string ms = $"{info.AverageUpdateMs:0.00} ms";
                float msWidth = Gui.MeasureText(ms).x;
                if (right - msWidth > extent + 4.0f)
                {
                    draw.Text(new Vector2(right - msWidth, textY), dim, ms);
                    right -= msWidth + 6.0f;
                }
            }

            draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(right, 0.0f), RowHeight));
            DrawHostIcon(draw, info, new Vector2(10.0f, RowHeight * 0.5f), 14.0f);
            Color32 nameColor = info.Status switch
            {
                ScriptModuleStatus.Failed => FailedColor,
                ScriptModuleStatus.Stopped => dim,
                _ => info.Kind == ScriptModuleKind.Null ? NullColor : text,
            };
            using (Gui.Font(system ? FontStyle.Bold : FontStyle.Default))
                draw.Text(new Vector2(x, textY), nameColor, info.Id);
            x += nameWidth + 6.0f;
            if (system && info.Kind != ScriptModuleKind.Root)
            {
                draw.Icon(Icon.Lock, new Vector2(x + 5.0f, RowHeight * 0.5f), 10.0f, SystemColor);
                x += 14.0f;
            }
            if (row.Via is not null)
                draw.Text(new Vector2(x, textY), dim, $"via {row.Via}");
            draw.PopClip();
        }

        internal static void DrawHostIcon(Painter draw, ScriptModuleInfo info, Vector2 center, float size)
        {
            Color32 color = Style.Color(StyleColor.Icon);
            switch (info.Kind)
            {
                case ScriptModuleKind.Root:
                    draw.Icon(Icon.Globe, center, size, Style.Color(StyleColor.Accent));
                    return;
                case ScriptModuleKind.Null:
                    for (int i = 0; i < 8; i += 2)
                    {
                        float a0 = i * MathF.PI / 4.0f;
                        float a1 = (i + 1) * MathF.PI / 4.0f;
                        float r = size * 0.36f;
                        draw.Line(new Vector2(center.x + MathF.Cos(a0) * r, center.y + MathF.Sin(a0) * r), new Vector2(center.x + MathF.Cos(a1) * r, center.y + MathF.Sin(a1) * r), NullColor, 1.5f);
                    }
                    return;
                case ScriptModuleKind.External:
                    draw.Icon(Icon.Script, center, size, Style.Color(StyleColor.IconData));
                    return;
            }
            if (info.Backend == ScriptBackendType.CoreCLR)
                draw.Icon(Icon.CSharpFile, center, size, Style.Color(StyleColor.IconData));
            else
                draw.Icon(Icon.Code, center, size, color);
        }

        internal static void DrawStatusDot(Painter draw, Vector2 center, ScriptModuleInfo info)
        {
            Color32 color = StatusColor(info.Status);
            if (info.Kind == ScriptModuleKind.Null || info.Status == ScriptModuleStatus.Stopped)
                draw.Circle(center, 3.5f, color, 1.5f);
            else
                draw.CircleFilled(center, 4.0f, color);
        }

        internal static Color32 StatusColor(ScriptModuleStatus status) => status switch
        {
            ScriptModuleStatus.Running => RunningColor,
            ScriptModuleStatus.Paused => PausedColor,
            ScriptModuleStatus.Failed => FailedColor,
            _ => StoppedColor,
        };

        internal static string HostLabel(ScriptModuleInfo info) => info.Kind switch
        {
            ScriptModuleKind.Root => "Root",
            ScriptModuleKind.Null => "Null",
            ScriptModuleKind.External => "Function",
            _ => info.Backend == ScriptBackendType.CoreCLR ? "CoreCLR" : "Native",
        };

        private string RowTooltip(Row row)
        {
            ScriptModuleInfo info = row.Info;
            string text = $"{info.Id}: {info.Status}, {HostLabel(info)}";
            if (info.Path.Length > 0)
                text += $"\n{info.Path}";
            if (info.Error.Length > 0)
                text += $"\n{info.Error}";
            if (row.Via is not null)
                text += $"\nUnder {row.Via}, which is hidden here (an editor module, or a null node while Show Null Nodes is off)";
            return text;
        }

        private void DrawDetails()
        {
            if (SelectedNode is not ScriptModuleInfo info)
            {
                Gui.Label("Select a node to see its details.");
                return;
            }
            using (var header = Gui.Canvas("##modules_header", new Vector2(0.0f, 22.0f)))
            {
                DrawHostIcon(header.Draw, info, new Vector2(10.0f, 11.0f), 16.0f);
                using (Gui.Font(FontStyle.Bold))
                    header.Draw.Text(new Vector2(24.0f, 3.0f), Style.Color(StyleColor.Text), info.Id);
                DrawStatusDot(header.Draw, new Vector2(header.Size.x - 8.0f, 11.0f), info);
            }
            if (Gui.Foldout("Properties", ref _propertiesOpen))
            {
                Gui.PropertyLabel("Status", info.Status.ToString());
                Gui.PropertyLabel("Host", _system.Contains(info.Id) ? $"{HostLabel(info)} (system)" : HostLabel(info));
                if (info.Path.Length > 0)
                    Gui.PropertyLabel("Path", info.Path);
                Gui.PropertyLabel("Group", info.Group);
                Gui.PropertyLabel("Parent", info.ParentId.Length > 0 ? info.ParentId : "-");
                int children = _children.TryGetValue(info.Id, out List<ScriptModuleInfo>? list) ? list.Count : 0;
                Gui.PropertyLabel("Children", children.ToString());
                if (info.ModuleId != 0)
                    Gui.PropertyLabel("Module id", info.ModuleId.ToString());
                if (info.Error.Length > 0)
                    Gui.PropertyLabel("Error", info.Error);
            }
            if (Gui.Foldout("Live", ref _liveOpen))
            {
                Gui.PropertyLabel("Updates", info.UpdateCount.ToString("N0"));
                Gui.PropertyLabel("Last update", $"{info.LastUpdateMs:0.000} ms");
                Gui.PropertyLabel("Average update", $"{info.AverageUpdateMs:0.000} ms");
                Gui.PropertyLabel("Subtree average", $"{SubtreeAverage(info):0.000} ms");
                Gui.PropertyLabel("Subsystems", info.SubsystemCount.ToString());
                if (info.LoadMs > 0.0)
                    Gui.PropertyLabel("Load time", $"{info.LoadMs:0.0} ms");
                if (info.LoadedAt is DateTimeOffset at)
                    Gui.PropertyLabel("Loaded", at.ToLocalTime().ToString("HH:mm:ss"));
            }
        }

        private double SubtreeAverage(ScriptModuleInfo info)
        {
            double total = info.AverageUpdateMs;
            if (_children.TryGetValue(info.Id, out List<ScriptModuleInfo>? children))
                foreach (ScriptModuleInfo child in children)
                    total += SubtreeAverage(child);
            return total;
        }

        private void CollectSubtree(string id, HashSet<string> ids)
        {
            if (!ids.Add(id) || !_children.TryGetValue(id, out List<ScriptModuleInfo>? children))
                return;
            foreach (ScriptModuleInfo child in children)
                CollectSubtree(child.Id, ids);
        }

        // Ribbon

        private void BuildRibbon()
        {
            RibbonCategory category = new() { Name = "Modules", Icon = Icon.Stack };
            RibbonGroup lifecycle = new() { Name = "Lifecycle", Tooltip = "Load, unload and reload the selected node" };
            lifecycle.Items.Add(Add("Start", Icon.Play, StartTip, StartReason, () => StartNode(SelectedNode!)));
            lifecycle.Items.Add(Add("Shutdown", Icon.WinClose, ShutdownTip, ShutdownReason, () => ShutdownNode(SelectedNode!)));
            lifecycle.Items.Add(Add("Restart", Icon.Rotate, RestartTip, RestartReason, () => RestartNode(SelectedNode!)));
            RibbonGroup update = new() { Name = "Update", Tooltip = "Pause or step the selected node's subtree" };
            update.Items.Add(Add("Pause", Icon.Pause, PauseTip, PauseReason, () => TogglePause(SelectedNode!)));
            update.Items.Add(Add("Step", Icon.Step, StepTip, StepReason, () => ScriptRuntime.StepModule(SelectedNode!.Id)));
            RibbonGroup tree = new() { Name = "Tree", Tooltip = "Add or remove nodes" };
            tree.Items.Add(Add("Run Module...", Icon.Plus, RunTip, AttachReason, () => _runDialog.Open(AttachTarget())));
            tree.Items.Add(Add("Null Node...", Icon.Group, NullTip, AttachReason, () => _nullDialog.Open(AttachTarget())));
            tree.Items.Add(Add("Remove...", Icon.Trash, RemoveTip, RemoveReason, () => ConfirmRemove(SelectedNode!)));
            RibbonGroup config = new() { Name = "Config", Tooltip = "Write the tree to a gameconfig file" };
            config.Items.Add(Add("Save Config...", Icon.Save, SaveTip, () => null, () => _saveDialog.Open()));
            RibbonGroup view = new() { Name = "View", Tooltip = "What the tree shows" };
            view.Items.Add(Toggle("Live Stats", Icon.Stats, "Shows each node's average update time", () => _liveStats, v => _liveStats = v));
            view.Items.Add(Toggle("Show Null Nodes", Icon.Group, "Shows nodes without code (their children move up when hidden)", () => _showNull, v => _showNull = v));
            category.Groups.Add(lifecycle);
            category.Groups.Add(update);
            category.Groups.Add(tree);
            category.Groups.Add(config);
            category.Groups.Add(view);
            _ribbon.Categories.Add(category);
        }

        private const string StartTip = "Loads the node and the children that ran before it was shut down";
        private const string ShutdownTip = "Shuts the node and its subtree down; they stay in the tree";
        private const string RestartTip = "Shuts the node down and starts it again";
        private const string PauseTip = "Pauses the node's subtree (updates and actor updates)";
        private const string ResumeTip = "Resumes the node's subtree";
        private const string StepTip = "Runs the paused subtree for one frame";
        private const string RunTip = "Loads a module file under the selected node";
        private const string NullTip = "Adds a node without code under the selected node";
        private const string RemoveTip = "Removes the node and its subtree from the tree";
        private const string SaveTip = "Saves the tree as a gameconfig file outside the project";

        private RibbonItem Add(string label, Icon icon, string tooltip, Func<string?> reason, Action clicked)
        {
            RibbonItem item = new() { Label = label, Icon = icon, Style = RibbonItemStyle.Wide, Tooltip = tooltip };
            item.IsEnabled = () => reason() is null;
            item.Clicked = () =>
            {
                if (reason() is null)
                    clicked();
            };
            _actions.Add(new ActionEntry { Item = item, Reason = reason, Tooltip = tooltip });
            return item;
        }

        private RibbonItem Toggle(string label, Icon icon, string tooltip, Func<bool> get, Action<bool> set) => new()
        {
            Label = label,
            Icon = icon,
            Tooltip = tooltip,
            Style = RibbonItemStyle.Wide,
            Dot = ToggleDot.Check,
            IsToggled = get,
            Clicked = () =>
            {
                set(!get());
                _lastRefresh = long.MinValue;
            },
        };

        private void UpdateActions()
        {
            foreach (ActionEntry action in _actions)
                action.Item.Tooltip = action.Reason() is string reason ? $"{action.Tooltip}. {reason}" : action.Tooltip;
            bool paused = SelectedNode?.Status == ScriptModuleStatus.Paused;
            foreach (ActionEntry action in _actions)
            {
                if (action.Item.Label is not ("Pause" or "Resume"))
                    continue;
                action.Item.Label = paused ? "Resume" : "Pause";
                action.Item.Icon = paused ? Icon.Play : Icon.Pause;
            }
        }

        private static bool IsProject(ScriptModuleInfo info) => info.Id == ProjectService.ProjectModuleId;

        private string? Protected(ScriptModuleInfo? info)
        {
            if (info is null)
                return "Select a node";
            if (info.Kind == ScriptModuleKind.Root)
                return "The root node is permanent";
            if (_system.Contains(info.Id))
                return $"{info.Id} is one of the editor's original modules, which are locked";
            return null;
        }

        private string? StartReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (Protected(info) is string reason)
                return reason;
            if (info!.Kind == ScriptModuleKind.External)
                return IsProject(info) ? "The project loads its scripts itself" : "Its owner loads this function module";
            if (info.IsRunning)
                return "It is running";
            if (_byId.TryGetValue(info.ParentId, out ScriptModuleInfo? parent) && !parent.IsRunning)
                return "Start its parent first";
            return null;
        }

        private string? ShutdownReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (Protected(info) is string reason)
                return reason;
            if (info!.Kind == ScriptModuleKind.External)
                return IsProject(info) ? "Close the project to unload its scripts" : "Its owner unloads this function module";
            return info.IsRunning ? null : "It isn't running";
        }

        private string? RestartReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (Protected(info) is string reason)
                return reason;
            if (IsProject(info!))
                return PlayMode.IsActive ? "Stop play mode first" : null;
            if (info!.Kind == ScriptModuleKind.External)
                return "Its owner reloads this function module";
            return info.IsRunning ? null : "It isn't running: use Start";
        }

        private string? PauseReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (Protected(info) is string reason)
                return reason;
            if (IsProject(info!))
                return "Play mode pauses the project's scripts";
            return info!.IsRunning ? null : "It isn't running";
        }

        private string? StepReason()
        {
            if (PauseReason() is string reason)
                return reason;
            return SelectedNode!.Status == ScriptModuleStatus.Paused ? null : "Pause it first";
        }

        private string? AttachReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (info is null)
                return null;
            return info.IsRunning ? null : "Nodes attach under a running node";
        }

        private string? RemoveReason()
        {
            ScriptModuleInfo? info = SelectedNode;
            if (Protected(info) is string reason)
                return reason;
            return IsProject(info!) ? "Close the project to remove its scripts" : null;
        }

        private string AttachTarget() => SelectedNode is { IsRunning: true } info ? info.Id : _snapshot.Count > 0 ? _snapshot[0].Id : "root";

        private static void StartNode(ScriptModuleInfo info)
        {
            string id = info.Id;
            ScriptRuntime.RunBetweenFrames(() =>
            {
                if (!ScriptModules.Start(id))
                    Debug.LogWarning($"[Modules] Couldn't start {id}");
            });
        }

        private static void ShutdownNode(ScriptModuleInfo info)
        {
            string id = info.Id;
            ScriptRuntime.RunBetweenFrames(() =>
            {
                if (!ScriptModules.Shutdown(id))
                    Debug.LogWarning($"[Modules] Couldn't shut {id} down");
            });
        }

        private static void RestartNode(ScriptModuleInfo info)
        {
            if (IsProject(info))
            {
                Debug.Log("[Modules] Restarting the project's scripts");
                ProjectService.RequestReload();
                return;
            }
            string id = info.Id;
            ScriptRuntime.RunBetweenFrames(() =>
            {
                if (!ScriptModules.Restart(id))
                    Debug.LogWarning($"[Modules] Couldn't restart {id}");
            });
        }

        private void TogglePause(ScriptModuleInfo info)
        {
            bool paused = info.Status != ScriptModuleStatus.Paused;
            ScriptRuntime.SetModulePaused(info.Id, paused);
            Debug.Log($"[Modules] {info.Id} {(paused ? "paused" : "resumed")}");
            _lastRefresh = long.MinValue;
        }

        private void ConfirmRemove(ScriptModuleInfo info)
        {
            HashSet<string> ids = new(StringComparer.Ordinal);
            CollectSubtree(info.Id, ids);
            string id = info.Id;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Module",
                Message = ids.Count > 1 ? $"Remove {id} and {ids.Count - 1} node(s) under it?" : $"Remove {id}?",
                Detail = "They shut down and leave the tree.",
                YesLabel = "Remove",
                Confirm = () => RemoveNode(id, ids),
            });
        }

        private void RemoveNode(string id, HashSet<string> ids) => ScriptRuntime.RunBetweenFrames(() =>
        {
            bool removed = ScriptRuntime.RemoveScriptModule(id);
            if (removed)
                ModuleTabs.Untag(ids);
            _lastRefresh = long.MinValue;
            Debug.Log(removed ? $"[Modules] Removed {id}" : $"[Modules] Couldn't remove {id}");
        });

        // Context menu

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == ItemSource && ReferenceEquals(context.Owner, this) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Targets.Length == 0 || context.Targets[0] is not ScriptModuleInfo target)
                return;
            if (_selected != target.Id)
                Select(target.Id);
            ScriptModuleInfo info = SelectedNode ?? target;
            void Entry(string label, Icon icon, string tooltip, Func<string?> reason, Action run)
            {
                string? why = reason();
                menu.Item(label, icon, run, enabled: why is null, tooltip: why is null ? tooltip : $"{tooltip}. {why}");
            }
            Entry("Start", Icon.Play, StartTip, StartReason, () => StartNode(info));
            Entry("Shutdown", Icon.WinClose, ShutdownTip, ShutdownReason, () => ShutdownNode(info));
            Entry("Restart", Icon.Rotate, RestartTip, RestartReason, () => RestartNode(info));
            menu.Separator();
            bool paused = info.Status == ScriptModuleStatus.Paused;
            Entry(paused ? "Resume" : "Pause", paused ? Icon.Play : Icon.Pause, paused ? ResumeTip : PauseTip, PauseReason, () => TogglePause(info));
            Entry("Step", Icon.Step, StepTip, StepReason, () => ScriptRuntime.StepModule(info.Id));
            menu.Separator();
            Entry("Run Module Here...", Icon.Plus, RunTip, AttachReason, () => _runDialog.Open(info.Id));
            Entry("Add Null Node Here...", Icon.Group, NullTip, AttachReason, () => _nullDialog.Open(info.Id));
            Entry("Remove...", Icon.Trash, RemoveTip, RemoveReason, () => ConfirmRemove(info));
            menu.Separator();
            menu.Item("Save Config...", Icon.Save, () => _saveDialog.Open(), tooltip: SaveTip);
            menu.Item("Copy Id", Icon.File, () => Gui.SetClipboard(info.Id), tooltip: "Copies the node id");
        }

        // Startup focus (gameconfig EngineConfig.FocusPanel, XG_UI_TEST_FOCUS=modules) and test hooks.

        public static void ApplyStartupFocus()
        {
            string focus = ScriptModules.FocusPanel;
            if (string.Equals(Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS"), "modules", StringComparison.OrdinalIgnoreCase))
                focus = "Modules";
            if (focus.Length == 0)
                return;
            Type? type = typeof(ModulesPanel).Assembly.GetTypes().FirstOrDefault(t =>
                t.GetCustomAttributes(typeof(PanelToolAttribute), false).FirstOrDefault() is PanelToolAttribute attribute
                && string.Equals(attribute.Name, focus, StringComparison.OrdinalIgnoreCase));
            if (type is null || Subsystem.Get<Tools>()?.OpenPanel(type) is not Panel panel)
            {
                Debug.LogWarning($"[Modules] FocusPanel \"{focus}\" isn't a panel tool");
                return;
            }
            panel.Focus();
            Debug.Log($"[Debug] Focused panel {focus}");
        }

        private static long _hookFrames;
        private static string[]? _lifecycleSteps;
        private static string _lifecycleId = string.Empty;

        public static void UpdateHooks()
        {
            long frame = ++_hookFrames;
            if (frame == 40 && Environment.GetEnvironmentVariable("XG_UI_TEST_MODULES_VIEW") is { Length: > 0 } view && Instance is ModulesPanel panel)
                panel.ApplyViewHook(view);
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_RUN_MODULE") is { Length: > 0 } run)
                RunModuleHook(run);
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_NULL_NODE") is { Length: > 0 } nullNode)
            {
                int colon = nullNode.IndexOf(':');
                string parent = colon > 0 ? nullNode[..colon] : "root";
                string id = colon > 0 ? nullNode[(colon + 1)..] : nullNode;
                NullNodeDialog.Commit(id, parent, null);
            }
            if (frame == 120 && Environment.GetEnvironmentVariable("XG_UI_TEST_SAVE_CONFIG") is { Length: > 0 } save)
            {
                bool open = save.EndsWith(":open", StringComparison.OrdinalIgnoreCase);
                string path = open ? save[..^5] : save;
                if (open)
                    (Instance ?? Panel.Open<ModulesPanel>())._saveDialog.Open(path);
                else
                    SaveConfigDialog.SaveHook(path);
            }
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_MODULE_LIFECYCLE") is { Length: > 0 } lifecycle)
            {
                int colon = lifecycle.LastIndexOf(':');
                _lifecycleId = colon > 0 ? lifecycle[..colon] : lifecycle;
                _lifecycleSteps = colon > 0 ? lifecycle[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
            }
            if (_lifecycleSteps is not null && frame > 60)
                LifecycleHook(frame - 60);
        }

        // editor / game (tabs), null / nonull, stats / nostats, select=<id>, menu (opens the selected row's context menu),
        // run / nullnode / save (open those dialogs).
        private void ApplyViewHook(string value)
        {
            foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                switch (part)
                {
                    case "editor": SetTab(true); break;
                    case "game" or "noeditor": SetTab(false); break;
                    case "null": _showNull = true; break;
                    case "nonull": _showNull = false; break;
                    case "stats": _liveStats = true; break;
                    case "nostats": _liveStats = false; break;
                    case "menu" when SelectedNode is ScriptModuleInfo info:
                        _menu.Open(new ContextMenuContext(ItemSource, new object[] { info }, this), new Vector2(120.0f, 300.0f));
                        break;
                    case "run": _runDialog.Open(AttachTarget()); break;
                    case "nullnode": _nullDialog.Open(AttachTarget()); break;
                    case "save": _saveDialog.Open(); break;
                    case "confirmremove" when SelectedNode is ScriptModuleInfo confirm:
                        ConfirmRemove(confirm);
                        break;
                    case "remove" when SelectedNode is ScriptModuleInfo target && RemoveReason() is null:
                        HashSet<string> ids = new(StringComparer.Ordinal);
                        CollectSubtree(target.Id, ids);
                        RemoveNode(target.Id, ids);
                        break;
                    default:
                        if (part.StartsWith("select=", StringComparison.Ordinal))
                            Select(part[7..]);
                        break;
                }
            }
            Refresh(true);
            Debug.Log($"[Modules] View hook {value}: {_rows.Count} row(s), selected {_selected ?? "none"}");
        }

        private static void RunModuleHook(string value)
        {
            int colon = value.IndexOf(':');
            if (colon <= 0)
            {
                Debug.LogWarning("[Modules] XG_UI_TEST_RUN_MODULE needs <parent>:<path>[:<id>]");
                return;
            }
            string parent = value[..colon];
            string rest = value[(colon + 1)..];
            string? id = null;
            int last = rest.LastIndexOf(':');
            if (last > 1)
            {
                string tail = rest[(last + 1)..];
                if (tail.IndexOfAny(new[] { '\\', '/' }) < 0 && !tail.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    id = tail;
                    rest = rest[..last];
                }
            }
            string path = RunModuleDialog.ResolvePath(rest);
            RunModuleDialog.Commit(id ?? RunModuleDialog.DefaultId(path), path, parent, null);
        }

        private static void LifecycleHook(long frame)
        {
            int step = (int)(frame / 60) - 1;
            long phase = frame % 60;
            if (step < 0)
                return;
            if (step >= _lifecycleSteps!.Length)
            {
                _lifecycleSteps = null;
                return;
            }
            if (phase == 0)
            {
                string id = _lifecycleId;
                string verb = _lifecycleSteps[step].ToLowerInvariant();
                Debug.Log($"[Modules] Hook {verb} {id}");
                ScriptRuntime.RunBetweenFrames(() =>
                {
                    bool ok = verb switch
                    {
                        "shutdown" => ScriptModules.Shutdown(id),
                        "start" => ScriptModules.Start(id),
                        "restart" when id == ProjectService.ProjectModuleId => RequestProjectReload(),
                        "restart" => ScriptModules.Restart(id),
                        _ => false,
                    };
                    if (!ok)
                        Debug.LogWarning($"[Modules] Hook {verb} {id} failed");
                });
            }
            if (phase == 30)
            {
                ScriptModuleInfo? info = ScriptModules.Snapshot().FirstOrDefault(s => s.Id == _lifecycleId);
                Debug.Log(info is null ? $"[Modules] {_lifecycleId} is not in the tree" : $"[Modules] {_lifecycleId} status {info.Status}, updates {info.UpdateCount}, module {info.ModuleId}");
            }
        }

        private static bool RequestProjectReload()
        {
            ProjectService.RequestReload();
            return true;
        }
    }
}
