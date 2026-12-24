// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Choreo Graph Editor (Center slot): one .xcg at a time, everything in one panel. Top row with the toolbar; left
    // column with Tools, Pages, Slots, Blackboard, Signals, Step Assets, Breakpoints and Tags; the graph with its
    // breadcrumb, search, bookmarks and minimap, and Play Log, Active Flows and Watch below it; right column with the
    // Inspector of what is selected here and the Choreo Driver. Opening another graph with unsaved changes asks first.
    [PanelTool("Choreo Graph Editor", Icon = "Graph", Unique = true, Priority = 7, Tooltip = "Edit .xcg Choreo Graphs")]
    public sealed partial class ChoreoGraphEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 22.0f;
        private const float BarHeight = 28.0f;
        private const float StatusHeight = 24.0f;
        private const float SplitterWidth = 5.0f;
        private const float DefaultLeft = 230.0f;
        private const float DefaultRight = 320.0f;
        private const float DefaultLower = 170.0f;

        internal static readonly Color32 BookmarkColor = new(255, 138, 61, 255);
        internal static readonly Color32 PreviewColor = new(208, 138, 216, 255);
        internal static readonly Color32 GameColor = new(95, 174, 107, 255);
        internal static readonly Color32 IssueColor = new(222, 92, 80, 255);
        internal static readonly Color32 OverrideColor = new(224, 168, 60, 255);
        private static readonly Color32[] _slotColors = [new(216, 123, 155, 255), new(127, 185, 138, 255), new(216, 194, 127, 255), new(143, 159, 224, 255), new(208, 138, 90, 255)];

        private readonly NodeGraph _canvas;
        private readonly TextBuffer _search = new(128);
        private float _leftWidth = DefaultLeft;
        private float _rightWidth = DefaultRight;
        private float _lowerHeight = DefaultLower;
        private string _page = string.Empty;
        private string? _pendingPath;
        private bool _focusSearch;
        private bool _searching;
        private int _searchRow;
        private Rect _searchRect;
        private ChoreoScope? _scope;
        private (int Version, int Catalog) _scopeKey = (-1, -1);

        public ChoreoGraphEditorPanel()
        {
            _canvas = new NodeGraph(new Host(this));
            UndoCommands.Override = () => PlayMode.IsActive && ImUI.FocusedPanel is ChoreoGraphEditorPanel ? ChoreoUndoSource.Current : null;
        }

        public override string Title => "Choreo Graph Editor";
        public override string? MenuPath => "General/Choreo Graph Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Graph;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ChoreoGraphDriver? Driver { get; private set; }
        private ChoreoGraphData Graph => Driver!.Graph;
        private string Guid => Driver?.Guid ?? string.Empty;
        private ChoreoUserGraph User => ChoreoUserState.Of(Guid);

        private ChoreoScope Scope
        {
            get
            {
                ChoreoCatalog catalog = ChoreoScripts.Catalog;
                (int, int) key = (Driver!.Version, ChoreoScripts.CatalogChanges);
                if (_scope is null || _scopeKey != key || !ReferenceEquals(_scope.Graph, Graph))
                {
                    ChoreoGraphDriver driver = Driver;
                    _scope = new ChoreoScope(Graph, catalog, driver.StepAsset, ChoreoGraphDriver.StepName);
                    _scopeKey = key;
                }
                return _scope;
            }
        }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // ------------------------------------------------------------
        // Opening
        // ------------------------------------------------------------

        public static ChoreoGraphEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().Any(p => p.IsOpen);
            ChoreoGraphEditorPanel panel = Open<ChoreoGraphEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        // A play stopped at a breakpoint: shows it, in its graph.
        public static void ShowBreak(int play, string node)
        {
            ChoreoGraphEditorPanel? panel = ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().FirstOrDefault();
            string? guid = ChoreoUserState.Breakpoints().Select(b => b.Guid).Append(panel?.Guid ?? string.Empty)
                .FirstOrDefault(g => g.Length > 0 && ChoreoPlayView.List(g).Exists(p => p.Id == play));
            if (guid is null || ProjectService.Assets?.PathOf(guid) is not { } path)
                return;
            if (panel?.Driver is { HasPendingChanges: true } other && other.Guid != guid)
            {
                Debug.Log($"[Choreo] Paused at a breakpoint in {path}");
                return;
            }
            panel = Open(path);
            panel._play.Show(play, false);
            panel.GoTo(node, false);
            Debug.Log($"[Choreo] Paused before {panel.TitleOf(node)}");
        }

        public JsonObject? SaveState()
        {
            JsonObject state = new() { ["leftWidth"] = _leftWidth, ["rightWidth"] = _rightWidth, ["lowerHeight"] = _lowerHeight, ["lowerTab"] = _lowerTab, ["rightTab"] = _rightTab };
            if (Driver is { } driver)
            {
                state["asset"] = driver.Path;
                state["page"] = _page;
            }
            return state;
        }

        public void LoadState(JsonObject state)
        {
            _leftWidth = LayoutState.Number(state, "leftWidth", DefaultLeft);
            _rightWidth = LayoutState.Number(state, "rightWidth", DefaultRight);
            _lowerHeight = LayoutState.Number(state, "lowerHeight", DefaultLower);
            _lowerTab = LayoutState.Integer(state, "lowerTab", 0);
            _rightTab = LayoutState.Integer(state, "rightTab", 0);
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            string page = LayoutState.Text(state, "page");
            if (Driver?.Graph.FindPage(page) is not null)
                ShowPage(page);
        }

        public void Edit(string path)
        {
            if (Driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (Driver is not { HasPendingChanges: true } unsaved)
            {
                Switch(path);
                return;
            }
            _pendingPath = path;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved Choreo Graph",
                Message = $"{unsaved.Name} has unsaved changes.",
                Detail = "Save them before opening the other graph?",
                YesLabel = "Save",
                AltLabel = "Discard",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Graph, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Confirm = () =>
                {
                    Driver?.Apply();
                    Switch(_pendingPath);
                },
                Alt = () => Switch(_pendingPath),
            });
        }

        private void Switch(string? path)
        {
            if (path is null)
                return;
            Close(Driver);
            Driver = new ChoreoGraphDriver(path);
            Driver.Restored += OnRestored;
            _scope = null;
            _page = string.Empty;
            _item = default;
            _play.Clear();
            SilentSelect(Array.Empty<string>());
            string page = User.Page;
            ShowPage(Graph.FindPage(page) is not null ? page : Graph.Start?.Page ?? Graph.Pages.FirstOrDefault()?.Id ?? string.Empty);
            Debug.Log($"[Choreo] Editing {path}");
        }

        private void Close(ChoreoGraphDriver? driver)
        {
            if (driver is null)
                return;
            KeepView();
            if (ChoreoPlays.PreviewGraph == driver.Guid)
                ChoreoPlays.EndPreview();
            driver.Restored -= OnRestored;
            driver.Dispose();
        }

        // Undo, redo and Revert change the graph under a play, so the play stops, and show the page where it happened.
        private void OnRestored()
        {
            ChoreoScripts.StopGraph(Guid);
            _scope = null;
            if (Graph.FindPage(_page) is null)
                ShowPage(Graph.Start?.Page ?? Graph.Pages.FirstOrDefault()?.Id ?? string.Empty);
            string? changed = Graph.Nodes.FirstOrDefault(n => n.Page != _page && _canvas.SelectedNodes.Contains(n.Id))?.Page;
            if (changed is not null)
                ShowPage(changed);
            Prune();
        }

        protected override void OnDestroy()
        {
            Close(Driver);
            Driver = null;
            ChoreoPlays.Watched = false;
            ChoreoUserState.Update(true);
        }

        protected override void OnDisable() => ChoreoPlays.Watched = false;

        // ------------------------------------------------------------
        // Pages
        // ------------------------------------------------------------

        private void KeepView()
        {
            if (_page.Length == 0 || Guid.Length == 0)
                return;
            if (!User.Views.TryGetValue(_page, out (Vector2 Pan, float Zoom) kept) || kept.Pan.x != _canvas.Pan.x || kept.Pan.y != _canvas.Pan.y || kept.Zoom != _canvas.Zoom)
            {
                User.Views[_page] = (_canvas.Pan, _canvas.Zoom);
                ChoreoUserState.Changed();
            }
        }

        private void ShowPage(string page)
        {
            if (_page == page)
                return;
            KeepView();
            _page = page;
            User.Page = page;
            if (User.Views.TryGetValue(page, out (Vector2 Pan, float Zoom) view))
            {
                _canvas.Pan = view.Pan;
                _canvas.Zoom = view.Zoom;
            }
            else
                _canvas.Frame(false);
        }

        // Opens the page of a node, selects it and brings it to the middle.
        private void GoTo(string id, bool record = true)
        {
            if (Driver is null || Graph.FindNode(id) is not { } node)
                return;
            ShowPage(node.Page);
            if (record)
                _canvas.Select(new[] { id });
            else
                SilentSelect(new[] { id });
            _center = id;
        }

        private string? _center;

        private void GoUp()
        {
            if (Graph.FindPage(_page) is not { IsSubpage: true } page)
                return;
            string? terminus = Graph.TerminusOf(page.Id)?.Id;
            ShowPage(page.Parent);
            if (terminus is not null)
                _canvas.Select(new[] { terminus });
        }

        private string TitleOf(string node) => Driver is not null && Graph.FindNode(node) is { } found ? Scope.TitleOf(found) : "a removed node";
        private string PageName(string page) => Graph.FindPage(page)?.Name ?? string.Empty;

        // ------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------

        // Everything that changes the graph goes through here.
        private void Edit(Action<ChoreoGraphData> change)
        {
            if (Driver is not { Error: null } driver)
                return;
            change(Graph);
            driver.Changed();
            _scope = null;
            Prune();
        }

        // Drops what no longer exists from the selection.
        private void Prune()
        {
            if (_canvas.SelectedNodes.Any(id => Graph.FindNode(id) is null) || _canvas.SelectedWire is { } wire && !Graph.Wires.Exists(w => w.Id == wire)
                || _canvas.SelectedArea is { } area && !Graph.Comments.Exists(c => c.Id == area))
                SilentSelect(_canvas.SelectedNodes.Where(id => Graph.FindNode(id) is not null).ToArray());
            if (_item.Kind switch
                {
                    ItemKind.Slot => Graph.FindSlot(_item.Id) is null,
                    ItemKind.Entry => Graph.FindEntry(_item.Id) is null,
                    ItemKind.Page => Graph.FindPage(_item.Id) is null,
                    _ => false,
                })
                _item = default;
        }

        protected override void OnGUI()
        {
            ChoreoPlays.Watched = Driver is not null;
            if (Driver is { } gone && ProjectService.Assets is { } assets && assets.GuidOf(gone.Path) is null && !File.Exists(assets.FullPath(gone.Path)))
            {
                Close(gone);
                Driver = null;
            }
            if (Gui.AvailableSize.x <= 1.0f || Gui.AvailableSize.y <= 1.0f)
                return;
            ChoreoUndoSource.SampleInput();
            if (Driver is { Error: null })
            {
                if (Graph.FindPage(_page) is null)
                    ShowPage(Graph.Start?.Page ?? Graph.Pages.FirstOrDefault()?.Id ?? string.Empty);
                Driver.Push();
                _play.Update(Guid);
            }
            DrawToolbar();
            float bodyHeight = MathF.Max(Gui.AvailableSize.y - StatusHeight - 4.0f, 160.0f);
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(_leftWidth, 170.0f, MathF.Max(total * 0.35f, 170.0f));
            using (var body = Gui.ScrollArea("##cg_body", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##cg_left", new Vector2(left, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawLeft();
                    }
                }
                if (Gui.SplitterVertical("##cg_split_left", ref left, 170.0f, MathF.Max(total * 0.35f, 170.0f)))
                    _leftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - _rightWidth - SplitterWidth, 260.0f);
                using (var area = Gui.ScrollArea("##cg_center", new Vector2(center, bodyHeight)))
                {
                    if (area.IsOpen)
                        DrawCenter(bodyHeight);
                }
                if (Gui.SplitterVertical("##cg_split_right", ref center, 260.0f, MathF.Max(rest - SplitterWidth - 240.0f, 260.0f)))
                    _rightWidth = MathF.Max(rest - center - SplitterWidth, 240.0f);
                using (var area = Gui.ScrollArea("##cg_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawRight();
                    }
                }
            }
            DrawStatus();
            _menu.OnGUI();
            DrawSearchResults();
            if (Driver is { Error: null } && ImUI.FocusedPanel == this)
                Keys();
            KeepView();
        }

        private static void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        private void DrawCenter(float height)
        {
            if (Driver is null || Driver.Error is not null)
            {
                Gui.Label(Driver?.Error ?? "Open a Choreo Graph (.xcg) to edit it: double-click one in the Navigator, or use Tools > Scene > Assets > Create Choreo Graph.");
                return;
            }
            float width = Gui.AvailableSize.x;
            DrawBreadcrumb(width);
            float lower = Math.Clamp(_lowerHeight, 70.0f, MathF.Max(height * 0.6f, 70.0f));
            DrawCanvas(new Vector2(width, MathF.Max(height - BarHeight - lower - SplitterWidth - 14.0f, 60.0f)));
            if (Gui.Splitter("##cg_split_lower", ref lower, 70.0f, MathF.Max(height * 0.6f, 70.0f)))
                _lowerHeight = lower;
            DrawLower(width);
        }

        // ------------------------------------------------------------
        // Toolbar
        // ------------------------------------------------------------

        private static bool ToolbarButton(Painter draw, ref float x, string id, Icon icon, string? label, string tooltip, bool on = false, bool enabled = true,
            Color32? color = null, ToggleDot dot = ToggleDot.None)
        {
            float width = label is null ? 26.0f : MathF.Ceiling(Gui.MeasureText(label).x) + (icon == Icon.None ? 16.0f : 32.0f);
            Rect rect = Rect.FromXYWH(x, 3.0f, width, RowHeight);
            x += width + 2.0f;
            return ToggleButton.Draw(draw, id, rect, icon, color, label, null, tooltip, on, enabled, dot).Clicked() && enabled;
        }

        private static void ToolbarGap(Painter draw, ref float x)
        {
            draw.Line(new Vector2(x + 4.5f, 5.0f), new Vector2(x + 4.5f, 23.0f), Style.Color(StyleColor.Border));
            x += 10.0f;
        }

        private void DrawToolbar()
        {
            using var canvas = Gui.Canvas("##cg_toolbar", new Vector2(Gui.AvailableSize.x, BarHeight));
            Painter draw = canvas.Draw;
            float width = canvas.Size.x;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, BarHeight), Style.Color(StyleColor.ToolbarBg));
            draw.Icon(Icon.Graph, new Vector2(16.0f, 14.0f), 15.0f, AssetIndex.ChoreoGraphColor);
            float x = 28.0f;
            string name = Driver?.Name ?? "Choreo Graph";
            using (Gui.Font(FontStyle.Bold))
            {
                Vector2 size = Gui.MeasureText(name);
                draw.Text(new Vector2(x, MathF.Round(14.0f - size.y * 0.5f)), Style.Color(StyleColor.Text), name);
                if (Driver is not null && Gui.HitArea("##name", Rect.FromXYWH(4.0f, 2.0f, x + size.x, 24.0f)).Hovered())
                    Gui.Tooltip(Driver.HasPendingChanges ? $"{Driver.Path}\nUnsaved changes" : Driver.Path);
                x += size.x + 6.0f;
            }
            if (Driver is { HasPendingChanges: true })
                draw.CircleFilled(new Vector2(x + 3.0f, 14.0f), 3.5f, Style.Color(StyleColor.IconWarning));
            x += 14.0f;
            if (Driver is not { Error: null })
                return;

            bool playing = PlayMode.IsActive, previewing = ChoreoPlays.IsPreviewing, broken = ChoreoScripts.IsBroken, live = _play.IsRunning;
            ToolbarGap(draw, ref x);
            ActorID actor = PreviewActor();
            string? noPreview = playing ? "The game is playing. Preview is for edit mode"
                : previewing ? null : actor.Value == 0 ? "No actor of the open scenes has a Choreo Driver with this graph" : null;
            if (ToolbarButton(draw, ref x, "##preview", Icon.Play, previewing ? "End Preview" : "Preview",
                    noPreview ?? (previewing ? "Ends the preview and puts the scene back" : $"Previews the graph on {ActorTree.GetName(actor)}. Steps marked for preview run, the others are acted out"),
                    previewing, noPreview is null, PreviewColor))
                TogglePreview(actor);
            if (ToolbarButton(draw, ref x, "##suspend", Icon.None, _play.IsSuspended ? "Resume" : "Suspend", "The play stands still. Its Steps get OnSuspend, and OnResume when it goes on", _play.IsSuspended, live && !broken))
                _play.Command(_play.IsSuspended ? "resume" : "suspend");
            if (ToolbarButton(draw, ref x, "##mute", Icon.None, _play.IsMuted ? "Unmute" : "Mute", "The play goes on, but its Steps hide their output", _play.IsMuted, live && !broken))
                _play.Command(_play.IsMuted ? "unmute" : "mute");
            if (ToolbarButton(draw, ref x, "##stop", Icon.None, "Stop", "Starts no new Step and lets the running ones wind down", false, live && !broken))
                _play.Command("stop");
            if (ToolbarButton(draw, ref x, "##stopnow", Icon.None, "Stop Now", "Ends every Step at once", false, live))
                StopNow();
            string shown = _play.Label;
            if (ToolbarButton(draw, ref x, "##plays", Icon.Stack, shown, "Which play is shown", false, _play.Plays.Count > 0))
                OpenMenu("choreo.plays", new ContextMenuTarget(Icon.Stack, "Plays"), PlaysMenu);
            ToolbarGap(draw, ref x);

            UndoSystem? undo = ChoreoUndoSource.Current;
            string NextUndo() => undo is { Cursor: > 0 } ? $"Undo {undo.Entries[undo.Cursor - 1].Label} (Ctrl+Z)" : "Nothing to undo";
            string NextRedo() => undo is { CanRedo: true } && undo.Cursor < undo.Entries.Count ? $"Redo {undo.Entries[undo.Cursor].Label} (Ctrl+Shift+Z)" : "Nothing to redo";
            if (ToolbarButton(draw, ref x, "##undo", Icon.Undo, null, NextUndo(), false, undo?.CanUndo == true))
                undo!.Undo();
            if (ToolbarButton(draw, ref x, "##redo", Icon.Redo, null, NextRedo(), false, undo?.CanRedo == true))
                undo!.Redo();
            ToolbarGap(draw, ref x);

            if (ToolbarButton(draw, ref x, "##continue", Icon.Play, null, "Continue to the next breakpoint (F11)", false, broken))
                ChoreoPlays.Continue(false);
            if (ToolbarButton(draw, ref x, "##next", Icon.Step, null, "Next Step: starts this node and pauses at the next one (F10)", false, broken))
                ChoreoPlays.Continue(true);
            bool canBreak = _canvas.SelectedNodes.Any(CanBreak);
            float dot = x + 13.0f;
            if (ToolbarButton(draw, ref x, "##breakpoint", Icon.None, null, "Breakpoint on the selected nodes (F9)", canBreak && _canvas.SelectedNodes.Where(CanBreak).All(HasBreakpoint), canBreak))
                ToggleBreakpoints(_canvas.SelectedNodes.Where(CanBreak).ToArray());
            draw.CircleFilled(new Vector2(dot, 14.0f), 5.0f, canBreak ? IssueColor : Style.Color(StyleColor.TextDim));
            ToolbarGap(draw, ref x);

            if (ToolbarButton(draw, ref x, "##create", Icon.Plus, "Create", "Add a Step, a composition, a signal or a comment"))
            {
                Vector2 at = _canvas.ToGraph(new Vector2(_canvas.Size.x * 0.5f, _canvas.Size.y * 0.4f));
                OpenMenu("choreo.create", PageTarget(), menu => CreateEntries(menu, at, null));
            }
            if (ToolbarButton(draw, ref x, "##arrange", Icon.Hierarchy, "Arrange", "Lay out the open page, or the selected nodes"))
                OpenMenu("choreo.arrange", PageTarget(), ArrangeEntries);
        }

        // ------------------------------------------------------------
        // Breadcrumb and search
        // ------------------------------------------------------------

        private void DrawBreadcrumb(float width)
        {
            using var canvas = Gui.Canvas("##cg_breadcrumb", new Vector2(width, BarHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, BarHeight), Style.Color(StyleColor.HeaderBg));
            float searchWidth = Math.Clamp(width * 0.3f, 120.0f, 220.0f);
            float right = width - searchWidth - 12.0f;
            List<ChoreoPage> trail = ChoreoEdit.Trail(Graph, _page);
            bool sub = trail.Count > 1;
            if (ToggleButton.Draw(draw, "##up", Rect.FromXYWH(4.0f, 3.0f, 24.0f, RowHeight), Icon.None, null, null, null, sub ? $"Up to {trail[^2].Name} (Alt+Up)" : "This is a page", false, sub, ToggleDot.None).Clicked() && sub)
                GoUp();
            Color32 arrow = Style.Color(sub ? StyleColor.Text : StyleColor.TextDim);
            draw.Line(new Vector2(16.0f, 9.0f), new Vector2(16.0f, 19.0f), arrow, 1.5f);
            draw.Line(new Vector2(16.0f, 9.0f), new Vector2(12.0f, 13.5f), arrow, 1.5f);
            draw.Line(new Vector2(16.0f, 9.0f), new Vector2(20.0f, 13.5f), arrow, 1.5f);
            float x = 36.0f;
            float textY = MathF.Round(14.0f - Gui.MeasureText("A").y * 0.5f);
            foreach (ChoreoPage page in trail)
            {
                bool last = page == trail[^1];
                float w = Gui.MeasureText(page.Name).x;
                if (x + w > right)
                    break;
                bool hovered = false;
                using (Gui.Id(page.Id))
                {
                    Result hit = Gui.HitArea("##crumb", Rect.FromXYWH(x - 3.0f, 3.0f, w + 6.0f, RowHeight));
                    hovered = hit.Hovered();
                    if (hit.Clicked())
                        ShowPage(page.Id);
                }
                draw.Text(new Vector2(x, textY), Style.Color(last || hovered ? StyleColor.Text : StyleColor.TextDim), page.Name);
                x += w + 8.0f;
                if (last)
                    continue;
                draw.Text(new Vector2(x, textY), Style.Color(StyleColor.TextDim), ">");
                x += 14.0f;
            }
            if (_play.HeldAt is { } held)
            {
                string text = Fit($"Paused before {TitleOf(held)}", right - x - 12.0f);
                draw.Text(new Vector2(x + 6.0f, textY), Style.Color(StyleColor.IconWarning), text);
            }
            _searchRect = Rect.FromXYWH(width - searchWidth - 4.0f, 3.0f, searchWidth, RowHeight);
            using (Gui.Region("##search", _searchRect, out _))
            {
                if (_focusSearch)
                {
                    _focusSearch = false;
                    Gui.FocusNext();
                }
                Result result = Gui.TextField("##query", _search, "Search pages and nodes", searchWidth, TextFieldFlags.CaptureNavKeys | TextFieldFlags.SearchIcon);
                if ((result & Result.Changed) != 0)
                    _searchRow = 0;
                _searching = !_search.IsEmpty;
                if (_searching && Gui.KeyPressed(Key.Escape, false))
                    _search.Text = string.Empty;
                Rect field = Gui.ItemRect;
                _searchAt = new Vector2(field.min.x, field.max.y + 2.0f);
            }
            _searchOverlay = Gui.CursorPosition;
        }

        private Vector2 _searchAt;
        private Vector2 _searchOverlay;

        private sealed record Found(string Text, string Detail, Icon Icon, Color32 Color, Action Go);

        private List<Found> Search(string query)
        {
            List<Found> found = new();
            string[] words = MenuSearch.Words(query);
            bool Matches(string text) => words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
            foreach (ChoreoPage page in Graph.Pages)
                if (Matches(page.Name))
                    found.Add(new Found(page.Name, page.IsSubpage ? "Subpage" : "Page", page.IsSubpage ? Icon.Subpage : Icon.Graph, AssetIndex.ChoreoGraphColor, () => ShowPage(page.Id)));
            foreach (ChoreoNode node in Graph.Nodes)
            {
                string title = Scope.TitleOf(node);
                if (Matches($"{title} {Scope.DescOf(node)?.Title} {Scope.KeyOf(node).Split(',')[0]} {ChoreoScope.KindName(node.Kind)} {NoteOf(node)} {node.Signal}"))
                    found.Add(new Found(title, PageName(node.Page), IconOf(node), Style.Color(StyleColor.Icon), () => GoTo(node.Id)));
            }
            return found;
        }

        private void DrawSearchResults()
        {
            if (!_searching || Driver is not { Error: null })
                return;
            List<Found> found = Search(_search.Text);
            if (Gui.KeyPressed(Key.Down))
                _searchRow++;
            if (Gui.KeyPressed(Key.Up))
                _searchRow--;
            _searchRow = found.Count == 0 ? 0 : (_searchRow + found.Count) % found.Count;
            Action? go = found.Count > 0 && Gui.KeyPressed(Key.Enter, false) ? found[_searchRow].Go : null;
            int rows = Math.Clamp(found.Count, 1, 12);
            float width = MathF.Max(_searchRect.Width, 260.0f);
            Vector2 size = new(width, rows * RowHeight + 2.0f);
            using (var overlay = Gui.Overlay("cg_search_results", new Vector2(_leftWidth + SplitterWidth + _searchRect.max.x - width, BarHeight * 2.0f + 6.0f), size))
            {
                if (overlay.IsOpen)
                {
                    using var canvas = Gui.Canvas("##results", size);
                    Painter draw = canvas.Draw;
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.HeaderBg));
                    draw.Rect(Rect.FromXYWH(0.0f, 0.0f, size.x, size.y), Style.Color(StyleColor.Border));
                    float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
                    if (found.Count == 0)
                        draw.Text(new Vector2(10.0f, textY + 1.0f), Style.Color(StyleColor.TextDim), "Nothing found");
                    int first = Math.Clamp(_searchRow - rows + 1, 0, Math.Max(found.Count - rows, 0));
                    for (int i = 0; i < rows && first + i < found.Count; i++)
                    {
                        Found item = found[first + i];
                        Rect rect = Rect.FromXYWH(1.0f, 1.0f + i * RowHeight, size.x - 2.0f, RowHeight);
                        Result hit;
                        using (Gui.Id(i))
                            hit = Gui.HitArea("##result", rect);
                        if (first + i == _searchRow || hit.Hovered())
                            draw.RectFilled(rect, Style.Color(StyleColor.Selection));
                        else if (i % 2 == 1)
                            draw.RectFilled(rect, new Color32(255, 255, 255, 10));
                        draw.Icon(item.Icon, new Vector2(rect.min.x + 13.0f, rect.Center.y), 13.0f, item.Color);
                        float detail = Gui.MeasureText(item.Detail).x;
                        string text = Fit(item.Text, size.x - detail - 44.0f);
                        draw.Text(new Vector2(rect.min.x + 26.0f, rect.min.y + textY), Style.Color(StyleColor.Text), text);
                        (int start, int length) = MenuSearch.Highlight(text, MenuSearch.Words(_search.Text));
                        if (length > 0)
                            draw.Text(new Vector2(rect.min.x + 26.0f + Gui.MeasureText(text[..start]).x, rect.min.y + textY), Style.Color(StyleColor.ActiveObject), text.Substring(start, length));
                        draw.Text(new Vector2(rect.max.x - detail - 8.0f, rect.min.y + textY), Style.Color(StyleColor.TextDim), item.Detail);
                        if (hit.Clicked())
                            go = item.Go;
                    }
                }
            }
            if (go is null)
                return;
            _search.Text = string.Empty;
            _searching = false;
            go();
        }

        // ------------------------------------------------------------
        // Status row and keys
        // ------------------------------------------------------------

        private void DrawStatus()
        {
            using var canvas = Gui.Canvas("##cg_status", new Vector2(Gui.AvailableSize.x, StatusHeight - 2.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, canvas.Size.y), Style.Color(StyleColor.HeaderBg));
            if (Driver is not { Error: null })
                return;
            float y = MathF.Round((canvas.Size.y - Gui.MeasureText("A").y) * 0.5f);
            string selected = _canvas.SelectedNodes.Count > 0 ? $"{_canvas.SelectedNodes.Count} selected"
                : _canvas.SelectedWire is not null ? "Wire selected" : _canvas.SelectedArea is not null ? "Comment selected"
                : $"{Graph.Nodes.Count(n => n.Page == _page)} nodes on {PageName(_page)}";
            draw.Text(new Vector2(10.0f, y), Style.Color(StyleColor.TextDim), selected);
            const string keys = "Right or middle drag pans, wheel zooms, drag from a dot makes a wire, right click for the menu";
            float w = Gui.MeasureText(keys).x;
            if (w + 200.0f < canvas.Size.x)
                draw.Text(new Vector2(canvas.Size.x - w - 10.0f, y), Style.Color(StyleColor.TextDim), keys);
        }

        private void Keys()
        {
            if (Gui.KeyPressed(Key.F9, false))
                ToggleBreakpoints(_canvas.SelectedNodes.Where(CanBreak).ToArray());
            if (Gui.KeyPressed(Key.F10))
                ChoreoPlays.Continue(true);
            if (Gui.KeyPressed(Key.F11, false))
                ChoreoPlays.Continue(false);
            InputState input = Gui.InputState;
            KeyModifiers mods = Gui.KeyModifiers;
            if (mods == KeyModifiers.Ctrl && Gui.KeyPressed(Key.F, false))
                _focusSearch = true;
            if (input.WantTextInput || input.PopupOpen || _menu.IsOpen || _canvas.IsDragging)
                return;
            if (mods == KeyModifiers.Alt && Gui.KeyPressed(Key.Up, false))
                GoUp();
            if (mods == KeyModifiers.Ctrl)
            {
                if (Gui.KeyPressed(Key.C, false))
                    Copy();
                else if (Gui.KeyPressed(Key.V, false))
                    Paste(_canvas.MouseInGraph);
                else if (Gui.KeyPressed(Key.D, false))
                    Duplicate();
                else if (Gui.KeyPressed(Key.A, false))
                    _canvas.Select(Graph.Nodes.Where(n => n.Page == _page).Select(n => n.Id).ToArray());
            }
            if (mods != KeyModifiers.None)
                return;
            if (Gui.KeyPressed(Key.Delete, false))
                RemoveSelected();
            else if (Gui.KeyPressed(Key.Home, false))
                _canvas.Frame(false);
            else if (Gui.KeyPressed(Key.F, false))
                _canvas.Frame(_canvas.SelectedNodes.Count > 0 || _canvas.SelectedArea is not null);
            else if (Gui.KeyPressed(Key.M, false))
                ChoreoUserState.SetMinimap(!ChoreoUserState.Minimap);
            else if (Gui.KeyPressed(Key.B, false))
                ToggleBookmarks(_canvas.SelectedNodes.ToArray());
            for (int i = 0; i < 9; i++)
                if (Gui.KeyPressed(Key.Num1 + i, false) && Bookmarks().ElementAtOrDefault(i) is { } marked)
                    GoTo(marked.Id);
        }

        internal static string Fit(string text, float width)
        {
            if (text.Length == 0 || Gui.MeasureText(text).x <= width)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
                if (Gui.MeasureText(text[..length] + "...").x <= width)
                    return text[..length] + "...";
            return string.Empty;
        }
    }
}
