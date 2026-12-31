// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Dispatch Graph panel (Center slot): the groups of one Dispatch Graph asset and their order. It shows the active
    // scene's graph while Follow Active Scene is on, else the one the user opened. Left: Tools, the groups by flow and the
    // groups that code names but the graph doesn't have. Middle: the graph, its order running down between the engine's own
    // stages. Right: the selected group, its functions and links.
    [PanelTool("Dispatch Graph", Icon = "Graph", Unique = true, Priority = 9, Tooltip = "Set the order the project's functions run in, and which may use worker threads")]
    public sealed partial class DispatchGraphPanel : Panel, IPanelTool, IPersistentPanel
    {
        private static readonly DispatchProjectSettings _noGroups = new();
        private static readonly Color32 InUseColor = new(118, 196, 128, 255);
        private const float RowHeight = 20.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float SplitterWidth = 6.0f;
        private const float ToolRow = 22.0f;
        private const int MostRows = 24;
        private const float IconBox = 22.0f;
        private const float EngineX = 30.0f;
        private const string StartNode = "start";
        private const string FixedNode = "fixed";
        private const string RenderNode = "render";
        private const string GroupPrefix = "g:";
        private static readonly Color32 AccentIcon = new(143, 176, 220, 255);
        private static readonly Color32 ParallelColor = new(156, 200, 234, 255);
        private static readonly Color32 OffColor = new(140, 140, 140, 255);
        private static readonly Color32 EngineTile = new(66, 73, 84, 255);
        private static readonly Color32 ImpliedWire = new(98, 107, 121, 255);
        private static readonly Color32 DefaultTile = new(75, 83, 94, 255);
        private static readonly Color32[] _tiles =
        {
            new(63, 107, 78, 255), new(122, 84, 48, 255), new(69, 90, 138, 255), new(112, 72, 122, 255),
            new(48, 113, 118, 255), new(130, 70, 74, 255), new(104, 106, 52, 255), new(86, 78, 142, 255),
        };
        private static readonly string[] _rightTabs = { "All", "Group", "Functions", "Links", "Use in Code" };
        private static readonly DispatchFlow[] _flows = { DispatchFlow.BeforePhysics, DispatchFlow.AfterPhysics };

        private readonly AssetPicker _openPicker = new() { AllowNone = false };
        private DispatchGraphDriver? _driver;
        // The graph to show, by asset GUID.
        private string _opened = string.Empty;
        private bool _follow = true;
        private string _shown = string.Empty;
        private readonly NodeGraph _graph;
        private readonly ContextMenuHost _menu = new("##dg_menu");
        private readonly IconPicker _iconPicker = new("dispatch_icons");
        private readonly HashSet<DispatchFlow> _closed = new();
        private readonly List<FrameTime> _times = new();
        private readonly Dictionary<DispatchFlow, Rect> _areas = new();
        private IReadOnlyList<DispatchFunction> _functions = Array.Empty<DispatchFunction>();
        private ListState _groupList;
        private long _timesAt;
        private bool _framed;
        private bool _pickerTest;
        private bool _timings = true;
        private bool _cpp;
        private int _rightTab;
        private Action? _after;

        public DispatchGraphPanel()
        {
            _graph = new NodeGraph(new Host(this)) { ShowMinimap = false };
        }

        public override string Title => "Dispatch Graph";
        public override string? MenuPath => "General/Dispatch Graph";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Graph;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public float LeftWidth { get; set; } = 250.0f;
        public float RightWidth { get; set; } = 300.0f;

        private DispatchProjectSettings Draft => _driver?.Draft ?? _noGroups;
        private bool InUse => _driver is { InUse: true };
        private bool Timed => _timings && InUse;
        private DispatchProjectGroup? Selected => _graph.SelectedNodes.Count == 1 ? GroupOf(_graph.SelectedNodes.First()) : null;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static DispatchGraphPanel Open(string? group = null)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<DispatchGraphPanel>().Any(p => p.IsOpen);
            DispatchGraphPanel panel = Open<DispatchGraphPanel>();
            if (!wasOpen)
                panel.Dock();
            if (group is not null)
                panel.Pick(group);
            panel.Focus();
            return panel;
        }

        public static void OpenGraph(string path) => OpenGuid(ProjectService.Assets?.GuidOf(path) ?? string.Empty);

        // Turns Follow Active Scene off, unless keepFollowing says the graph is the active scene's anyway.
        public static void OpenGuid(string guid, bool keepFollowing = false)
        {
            DispatchGraphPanel panel = Open();
            panel.Leave(guid, () => panel._follow &= keepFollowing);
        }

        // Where a new graph for the scene goes: next to the one it has, else the Navigator's folder.
        public static string FolderFor(EditorScene scene)
        {
            string? path = DispatchGraphDriver.Of(scene.Settings.DispatchGraph)?.Path ?? DispatchGraphDriver.Of(DispatchGraphs.Default)?.Path;
            string folder = path is not null && path.LastIndexOf('/') is int slash and > 0 ? path[..slash] : ChoreoCommands.Folder;
            return ProjectService.Assets?.WriteBlocked(folder) is null ? folder : AssetIndex.RootFolder;
        }

        // Gives a graph that was just made to the scene and shows it.
        public static void UseNew(EditorScene scene, string path)
        {
            if (ProjectService.Assets?.GuidOf(path) is not { } guid)
                return;
            SceneManager.EditSettings(scene, s => s.DispatchGraph = guid);
            OpenGuid(guid, scene == SceneManager.Active);
        }

        // The project ("Project Default"), the open scenes as they are now, and the other scenes and prefabs as saved.
        public static IReadOnlyList<string> UsersOf(string guid)
        {
            if (guid.Length == 0)
                return Array.Empty<string>();
            List<string> users = AssetUsers.Of(guid).ToList();
            foreach (EditorScene scene in SceneManager.Scenes)
            {
                users.Remove(scene.Name);
                if (scene.Settings.DispatchGraph == guid)
                    users.Insert(0, scene.Name);
            }
            if (DispatchGraphs.Default == guid)
                users.Insert(0, "Project Default");
            return users;
        }

        private static string SceneGraph => DispatchGraphDriver.Of(SceneManager.Active?.Settings.DispatchGraph)?.Guid ?? string.Empty;

        // A scene without its own graph changes nothing.
        private void FollowScene()
        {
            string guid = SceneGraph;
            if (_follow && guid.Length > 0 && guid != _shown && ConfirmDialog.Current is null)
                Leave(guid, null, () => _follow = false);
        }

        private void ToggleFollow()
        {
            string guid = SceneGraph;
            if (_follow)
                _follow = false;
            else
                Leave(guid.Length > 0 ? guid : _shown, () => _follow = true);
        }

        // Shows another graph. Asks first when the one shown has unsaved changes.
        private void Leave(string guid, Action? left = null, Action? cancelled = null)
        {
            void Go()
            {
                left?.Invoke();
                _opened = guid;
                Follow();
            }

            if (guid == _shown || _driver is not { HasPendingChanges: true } driver)
            {
                Go();
                return;
            }
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved Changes",
                Message = $"Save the changes to {driver.Name}?",
                Detail = $"Before {AssetBrowser.NameOf(guid)} is shown.",
                YesLabel = "Save",
                AltLabel = "Discard",
                NoLabel = "Cancel",
                Confirm = () =>
                {
                    if (driver.Save() is { } error)
                    {
                        Debug.LogWarning($"[DispatchGraph] Not saved: {error}");
                        cancelled?.Invoke();
                        return;
                    }
                    Go();
                },
                Alt = () =>
                {
                    driver.Revert();
                    Go();
                },
                Refuse = cancelled,
            });
        }

        // The opened graph, else the one in use, else the project's; the panel then stays with it.
        private void Follow()
        {
            _driver = DispatchGraphDriver.Of(_opened) ?? DispatchGraphDriver.Of(DispatchGraphs.InUse) ?? DispatchGraphDriver.Of(DispatchGraphs.Default);
            string shown = _opened = _driver?.Guid ?? string.Empty;
            if (shown == _shown)
                return;
            _shown = shown;
            StopPreview();
            _graph.ClearSelection();
            _framed = false;
            DispatchFunctions.Refresh();
        }

        public JsonObject? SaveState() => new()
        {
            ["graph"] = _opened,
            ["leftWidth"] = LeftWidth,
            ["rightWidth"] = RightWidth,
            ["timings"] = _timings,
            ["cpp"] = _cpp,
            ["preview"] = _previewOpen,
            ["follow"] = _follow,
            ["selected"] = Selected?.Name ?? string.Empty,
        };

        public void LoadState(JsonObject state)
        {
            LeftWidth = LayoutState.Number(state, "leftWidth", LeftWidth);
            RightWidth = LayoutState.Number(state, "rightWidth", RightWidth);
            _timings = LayoutState.Flag(state, "timings", _timings);
            _cpp = LayoutState.Flag(state, "cpp", _cpp);
            _previewOpen = LayoutState.Flag(state, "preview", _previewOpen);
            _follow = LayoutState.Flag(state, "follow", _follow);
            _opened = LayoutState.Text(state, "graph") ?? string.Empty;
            Follow();
            if (LayoutState.Text(state, "selected") is { Length: > 0 } selected)
                Pick(selected);
        }

        protected override void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            FollowScene();
            Follow();
            _functions = DispatchFunctions.All(Draft);
            if (Timed)
                ReadTimes();
            Build();
            if (ImUI.FocusedPanel == this)
                Keys();
            using (var top = Gui.ScrollArea("##dg_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
                if (top.IsOpen)
                {
                    Fill();
                    DrawHeader();
                }
            if (_driver is null)
            {
                DrawNoGraph();
                After();
                return;
            }
            float preview = PreviewNeeds(Gui.AvailableSize.y);
            float bodyHeight = MathF.Max(Gui.AvailableSize.y - preview - 4.0f, 120.0f);
            using (var all = Gui.ScrollArea("##dg_body", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.NoScrollbars))
                if (all.IsOpen)
                    DrawBody(bodyHeight);
            using (var bottom = Gui.ScrollArea("##dg_bottom", default, ScrollAreaFlags.Padded))
                if (bottom.IsOpen)
                {
                    Fill();
                    DrawPreview(preview);
                }
            _menu.OnGUI();
            _iconPicker.OnGUI();
            After();
        }

        private void After()
        {
            Action? after = _after;
            _after = null;
            after?.Invoke();
        }

        private void DrawNoGraph()
        {
            using var area = Gui.ScrollArea("##dg_none", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Fill();
            using var card = Gui.Card("##dg_no_graph", "No Dispatch Graph", Icon.Graph, null, AccentIcon);
            Wrapped("This project has no Dispatch Graph in use, so every function runs in Default, one after another. Make one to put functions in groups, set their order and let them use worker threads. Then choose it in a scene's settings, or for the whole project in Project Settings > Dispatch.");
            using var canvas = Gui.Canvas("##dg_no_graph_buttons", new Vector2(MathF.Max(Gui.AvailableSize.x, 240.0f), ToolRow + 2.0f));
            DrawFileButtons(canvas.Draw, Rect.FromXYWH(1.0f, 0.0f, 110.0f, ToolRow), Rect.FromXYWH(113.0f, 0.0f, 110.0f, ToolRow));
        }

        private void DrawFileButtons(Painter draw, Rect create, Rect open)
        {
            if (ToggleButton.Draw(draw, "##new", create, Icon.File, null, "New...", null, "Make a Dispatch Graph; asks for its name", false, ProjectService.Assets is not null, ToggleDot.None).Clicked())
                AssetCreate.DispatchGraph(NewFolder());
            bool opening = ToggleButton.Draw(draw, "##open", open, Icon.Folder, null, "Open...", null, "Show another Dispatch Graph of the project", false, ProjectService.Assets is not null, ToggleDot.None).Clicked();
            opening |= _pickerTest;
            _pickerTest = false;
            if (_openPicker.Popup("dg_open", "dispatchgraph", new Vector2(Gui.MousePosition.x, Gui.MousePosition.y), opening) is { Length: > 0 } picked)
                _after = () => OpenGuid(picked);
        }

        private string NewFolder() => _driver?.Path is { } path && path.LastIndexOf('/') is int slash and > 0 && ProjectService.Assets?.WriteBlocked(path[..slash]) is null ? path[..slash] : ChoreoCommands.Folder;

        private void DrawBody(float bodyHeight)
        {
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(LeftWidth, 200.0f, MathF.Max(total * 0.4f, 200.0f));
            using (Gui.Horizontal(0.0f))
            {
                using (var area = Gui.ScrollArea("##dg_left", new Vector2(left, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawTools();
                        Gui.Space(2.0f);
                        DrawRaces();
                        DrawGroups();
                        DrawMissing();
                    }
                if (Gui.SplitterVertical("##dg_split_left", ref left, 200.0f, MathF.Max(total * 0.4f, 200.0f)))
                    LeftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - RightWidth - SplitterWidth, 240.0f);
                using (var area = Gui.ScrollArea("##dg_center", new Vector2(center, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawGraph(bodyHeight);
                    }
                if (Gui.SplitterVertical("##dg_split_right", ref center, 240.0f, MathF.Max(rest - SplitterWidth - 220.0f, 240.0f)))
                    RightWidth = MathF.Max(rest - center - SplitterWidth, 220.0f);
                List<SideTab> tabs = new()
                {
                    new SideTab(_rightTabs[0], Icon.Cards),
                    new SideTab(_rightTabs[1], Icon.Settings, AccentIcon) { DividerBefore = true },
                    new SideTab(_rightTabs[2], Icon.Script),
                    new SideTab(_rightTabs[3], Icon.Graph),
                    new SideTab(_rightTabs[4], Icon.Code),
                };
                SideTabs.Draw("##dg_side", bodyHeight, TabEdge.Left, tabs, ref _rightTab);
                using (var area = Gui.ScrollArea("##dg_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                    if (area.IsOpen)
                    {
                        Fill();
                        DrawProperties();
                    }
            }
        }

        private static void Fill()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        private void Keys()
        {
            InputState input = Gui.InputState;
            if (input.WantTextInput || input.PopupOpen || _menu.IsOpen || _iconPicker.IsOpen || _graph.IsDragging || Gui.KeyModifiers != KeyModifiers.None)
                return;
            if (Gui.KeyPressed(Key.Delete, false))
                RemoveSelected();
            else if (Gui.KeyPressed(Key.F2, false) && Selected is { IsDefault: false } group)
                PromptRename(group.Name);
            else if (Gui.KeyPressed(Key.F, false) || Gui.KeyPressed(Key.Home, false))
                _graph.Frame(false);
        }

        // ------------------------------------------------------------
        // Functions and times
        // ------------------------------------------------------------
        private void ReadTimes()
        {
            FrameTimesView.KeepOn();
            long now = Environment.TickCount64;
            if (now - _timesAt < 200)
                return;
            _timesAt = now;
            FrameTimings.Read(_times);
        }

        private IEnumerable<DispatchFunction> FunctionsOf(string group) => _functions.Where(f => f.Group == group);

        private double TimeOf(string group) => FunctionsOf(group).Sum(f => f.Ms);

        private double StageTime(params string[] names) => _times.Where(t => t.Kind == FrameTimeKind.Stage && names.Contains(t.Name)).Sum(t => t.AverageMs);

        private static string Milliseconds(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture) + " ms";

        private static string Functions(int count) => count == 0 ? "No functions yet" : count == 1 ? "1 function" : $"{count} functions";

        private static string PlaceOf(DispatchFunction function, bool parallel) => function.Kind switch
        {
            null => "Called, main",
            DispatchStepKind.FixedUpdate => "Main, fixed",
            DispatchStepKind.DataUpdate => "Workers",
            DispatchStepKind.Native => function.OnWorkers ? "Workers" : "Main",
            DispatchStepKind.Module => "Main",
            _ => parallel && !function.Static ? "Workers" : "Main",
        };

        internal static Color32 TileOf(DispatchProjectGroup group)
        {
            if (group.IsDefault)
                return DefaultTile;
            uint hash = 2166136261;
            foreach (char c in group.Name)
                hash = (hash ^ c) * 16777619;
            return _tiles[hash % (uint)_tiles.Length];
        }

        // ------------------------------------------------------------
        // Edits
        // ------------------------------------------------------------
        private DispatchProjectGroup? GroupOf(string node) => node.StartsWith(GroupPrefix, StringComparison.Ordinal) ? Draft.Find(node[GroupPrefix.Length..]) : null;

        private static string? NameOf(string node) => node.StartsWith(GroupPrefix, StringComparison.Ordinal) ? node[GroupPrefix.Length..] : null;

        private void Pick(string group) => _graph.Select(new[] { GroupPrefix + group });

        // Whether the graph can't be changed (unreadable, or a DLL kit's); says why.
        private bool Blocked()
        {
            if (_driver is { CanEdit: true })
                return false;
            Debug.LogWarning($"[DispatchGraph] {_driver?.ReadOnly ?? _driver?.Error ?? "No Dispatch Graph is open"}");
            return true;
        }

        private void Edit(Action change)
        {
            if (Blocked())
                return;
            change();
            _driver!.Changed();
            DispatchFunctions.Refresh();
        }

        // True when nothing is in the way; the edit's own error is a warning.
        private bool Try(string? error)
        {
            if (error is not null)
                Debug.LogWarning($"[DispatchGraph] {error}");
            _driver?.Changed();
            DispatchFunctions.Refresh();
            return error is null;
        }

        private void Save()
        {
            if (_driver?.Save() is { } error)
                Debug.LogWarning($"[DispatchGraph] Not saved: {error}");
        }

        private void Arrange()
        {
            Edit(Draft.Arrange);
            _graph.Frame(false);
        }

        private bool Create(string name, DispatchFlow flow, string? first, string? then, Vector2? at)
        {
            if (Blocked())
                return false;
            if (Draft.Create(name, flow, at?.x, at?.y) is { } problem)
                return Try(problem);
            if (first is not null)
                Draft.Link(first, name);
            if (then is not null)
                Draft.Link(name, then);
            Try(null);
            Pick(name);
            return true;
        }

        // first and then: the groups the new one is linked to. at: its place in the flow's area.
        private void PromptCreate(DispatchFlow flow, string? first = null, string? then = null, Vector2? at = null)
        {
            string where = first is not null ? $"Runs after {first}" : then is not null ? $"Runs before {then}" : "Link it in the graph to set when it runs";
            int chosen = (int)flow;
            bool linked = first is not null || then is not null;
            CreateDialog.Open(new CreateRequest
            {
                Title = "Add Group",
                Context = where,
                Name = CreateDialog.FreeName("New Group", n => Draft.NameProblem(n) is not null),
                CommitLabel = "Add Group",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Script, rect.Center, 28.0f, AccentIcon),
                Validate = n => Draft.NameProblem(n),
                DrawExtra = linked ? null : () => Gui.Combo("Flow", ref chosen, _flows.Select(DispatchProjectSettings.Label).ToArray()),
                Commit = n =>
                {
                    if (Draft.NameProblem(n) is { } problem)
                        return problem;
                    Create(n, (DispatchFlow)chosen, first, then, chosen == (int)flow ? at : null);
                    return null;
                },
            });
        }

        private void PromptRename(string group) => RenameDialog.Open(new RenameRequest
        {
            Title = "Rename Group",
            Context = _functions.Any(f => f.Wanted == group) ? $"Functions that name {group} in code need the new name too" : "A group of the Dispatch Graph",
            Name = group,
            DrawPreview = (draw, rect) => IconOf(Draft.Find(group)).Draw(draw, rect.Center, 28.0f),
            Validate = n => Draft.NameProblem(n, group),
            Commit = n =>
            {
                if (Draft.NameProblem(n, group) is { } problem)
                    return problem;
                Rename(group, n);
                return null;
            },
        });

        private void Rename(string group, string name)
        {
            if (!Blocked() && Try(Draft.Rename(group, name)))
                Pick(name);
        }

        private void ConfirmRemove(string group)
        {
            string[] names = _functions.Where(f => f.Wanted == group).Select(f => f.Name).ToArray();
            if (names.Length == 0)
            {
                Remove(group);
                return;
            }
            string listed = string.Join("\n", names.Take(8)) + (names.Length > 8 ? $"\nand {names.Length - 8} more" : string.Empty);
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Group",
                Message = $"Remove {group}?",
                Detail = $"{(names.Length == 1 ? "This function names it" : "These functions name it")}. Without the group, updates run in Default and calls run at once:\n{listed}",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Trash, rect.Center, 28.0f, Style.Color(StyleColor.Icon)),
                Confirm = () => Remove(group),
            });
        }

        private void Remove(string group)
        {
            if (!Blocked() && Try(Draft.Remove(group)))
                _graph.ClearSelection();
        }

        private void RemoveSelected()
        {
            if (LinkOf(_graph.SelectedWire) is { } link)
                Unlink(link.First, link.Then);
            else if (Selected is { IsDefault: false } group)
                ConfirmRemove(group.Name);
        }

        private void Unlink(string first, string then)
        {
            Edit(() => Draft.Unlink(first, then));
            if (_graph.SelectedWire is not null)
                _graph.ClearSelection();
        }

        // The chosen icon, else the default one in the panel's colour.
        private static ComponentIcon IconOf(DispatchProjectGroup? group) =>
            EditorIcons.Resolve(group?.Icon, group is { IsDefault: true } ? Icon.Stack : Icon.Script, AccentIcon);

        private void PickIcon(string group, Vector2? position = null)
        {
            if (Draft.Find(group) is { IsDefault: false } found)
                _iconPicker.Open(found.Icon, Icon.Script, icon => SetIcon(group, icon), position);
        }

        private void SetIcon(string group, EditorIcon? icon)
        {
            if (Draft.Find(group) is { IsDefault: false } found && found.Icon != icon)
                Edit(() => found.Icon = icon);
        }

        private void SetFlow(string group, DispatchFlow flow)
        {
            if (!Blocked())
                Try(Draft.SetFlow(group, flow));
        }

        // ------------------------------------------------------------
        // Header and tools
        // ------------------------------------------------------------
        private void DrawHeader()
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(18.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Graph, new Vector2(9.0f, 9.0f), 15.0f, AccentIcon);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(_driver?.Name ?? "Dispatch Graph");
                if (_driver is null)
                    return;
                if (_driver.HasPendingChanges)
                {
                    using (var dot = Gui.Canvas("##dirty", new Vector2(12.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(6.0f, 9.0f), 4.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes");
                }
                using (Gui.Font(FontStyle.Mono))
                    Gui.Label(_driver.Path);
                if (_driver.Error is { } error)
                {
                    using (var warn = Gui.Canvas("##broken", new Vector2(16.0f, 18.0f)))
                        warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip(error);
                    Gui.Label(_driver.Refused is null ? "Can't be read" : "Can't be used: every function runs in Default");
                    Gui.Tooltip(error);
                }
                Gui.FlexibleSpace();
                bool used = InUse;
                string mark = used ? $"In Use: {DispatchGraphs.InUseBy}" : "Not in Use";
                using (var chip = Gui.Canvas("##use", new Vector2(Gui.MeasureText(mark).x + 20.0f, 18.0f)))
                {
                    Color32 color = used ? InUseColor : OffColor;
                    chip.Draw.CircleFilled(new Vector2(6.0f, 9.0f), 4.0f, color);
                    chip.Draw.Text(new Vector2(16.0f, MathF.Round((18.0f - Gui.MeasureText("A").y) * 0.5f)), color, mark);
                }
                Gui.Tooltip(used ? "The game runs with this graph now" : OtherInUse());
            }
        }

        private static string OtherInUse() => DispatchGraphs.InUse is { Length: > 0 } guid ? $"{AssetBrowser.NameOf(guid)} is in use ({DispatchGraphs.InUseBy})" : "No graph is in use: every function runs in Default";

        private void DrawTools()
        {
            using var card = Gui.Card("##dg_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon));
            bool dirty = _driver is { HasPendingChanges: true };
            bool used = InUse;
            DispatchProjectGroup? group = Selected;
            bool own = group is { IsDefault: false };
            string locked = group is null ? "Select a group" : "Default always stays";
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            float half = width * 0.5f;
            float step = ToolRow + 2.0f;
            using var canvas = Gui.Canvas("##dg_tool_buttons", new Vector2(width, step * 7.0f));
            Painter draw = canvas.Draw;
            Rect Left(int row) => Rect.FromXYWH(1.0f, step * row, half - 2.0f, ToolRow);
            Rect Right(int row) => Rect.FromXYWH(half + 1.0f, step * row, half - 2.0f, ToolRow);
            if (ToggleButton.Draw(draw, "##save", Left(0), Icon.Save, null, "Save", null,
                dirty ? $"Write {_driver!.Path}" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked())
                _after = Save;
            if (ToggleButton.Draw(draw, "##revert", Right(0), Icon.Undo, null, "Revert", null, "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked())
                _after = _driver!.Revert;
            DrawFileButtons(draw, Left(1), Right(1));
            if (ToggleButton.Draw(draw, "##add", Left(2), Icon.Plus, null, "Add Group", null, "A new group; asks for its name and flow", false, true, ToggleDot.None).Clicked())
                PromptCreate(group?.Flow ?? DispatchFlow.BeforePhysics);
            if (ToggleButton.Draw(draw, "##arrange", Right(2), Icon.Hierarchy, null, "Arrange", null, "Lay the groups out by their links", false, true, ToggleDot.None).Clicked())
                _after = Arrange;
            if (ToggleButton.Draw(draw, "##rename", Left(3), Icon.Tag, null, "Rename", null, own ? "Give the group another name (F2)" : locked, false, own, ToggleDot.None).Clicked())
                PromptRename(group!.Name);
            if (ToggleButton.Draw(draw, "##remove", Right(3), Icon.Trash, null, "Remove", null, own ? "Remove the group from this graph (Delete)" : locked, false, own, ToggleDot.None).Clicked())
                ConfirmRemove(group!.Name);
            if (ToggleButton.Draw(draw, "##follow", Rect.FromXYWH(1.0f, step * 4.0f, width - 2.0f, ToolRow), Icon.Scene, null, "Follow Active Scene", null,
                "Show the graph of the active scene, and change with it. A scene without its own graph changes nothing. Opening a graph turns this off", _follow, true, ToggleDot.Check).Clicked())
                _after = ToggleFollow;
            if (ToggleButton.Draw(draw, "##timings", Rect.FromXYWH(1.0f, step * 5.0f, width - 2.0f, ToolRow), Icon.Clock, null, "Timings", null,
                used ? "Measure how long each group and function takes" : "Only for the graph in use", Timed, used, ToggleDot.Check).Clicked())
                _timings = !_timings;
            bool races = DispatchGraph.RaceCheck;
            if (ToggleButton.Draw(draw, "##races", Rect.FromXYWH(1.0f, step * 6.0f, width - 2.0f, ToolRow), Icon.Search, null, "Race Check", null,
                used ? "Debug option: while the game plays, run the functions of Parallel groups in other orders and report what depends on it. Slow. Not saved" : "Only for the graph in use", races && used, used, ToggleDot.Check).Clicked())
                DispatchGraph.RaceCheck = !races;
        }

        // ------------------------------------------------------------
        // Groups
        // ------------------------------------------------------------
        private void DrawGroups()
        {
            using var card = Gui.Card("##dg_groups", "Groups", Icon.Stack, null, AccentIcon);
            List<(DispatchFlow Flow, DispatchProjectGroup? Group)> rows = new();
            List<DispatchProjectGroup> order = Draft.InOrder();
            foreach (DispatchFlow flow in _flows)
            {
                rows.Add((flow, null));
                if (!_closed.Contains(flow))
                    rows.AddRange(order.Where(g => g.Flow == flow).Select(g => (flow, (DispatchProjectGroup?)g)));
            }
            _groupList.Count = rows.Count;
            _groupList.RowHeight = RowHeight;
            using ListScope list = Gui.List("##dg_rows", ref _groupList, new Vector2(0.0f, Math.Min(rows.Count, MostRows) * RowHeight + 4.0f));
            if (!list.IsOpen)
                return;
            for (int i = _groupList.First; i < _groupList.Last && i < rows.Count; i++)
            {
                if (rows[i].Group is { } group)
                    DrawGroupRow(i, group);
                else
                    DrawFlowRow(i, rows[i].Flow);
            }
        }

        private void DrawFlowRow(int index, DispatchFlow flow)
        {
            bool any = Draft.Groups.Any(g => g.Flow == flow);
            TreeRowFlags flags = (any ? TreeRowFlags.HasChildren : TreeRowFlags.None) | (_closed.Contains(flow) ? TreeRowFlags.None : TreeRowFlags.Expanded);
            using TreeRowScope scope = Gui.TreeRow(index, 0, flags);
            if ((scope.Toggled || scope.Clicked) && any && !_closed.Remove(flow))
                _closed.Add(flow);
            scope.Draw.Text(new Vector2(2.0f, TextY()), Style.Color(StyleColor.TextDim), DispatchProjectSettings.Label(flow) + (any ? string.Empty : "  (no groups)"));
        }

        private void DrawGroupRow(int index, DispatchProjectGroup group)
        {
            bool selected = Selected == group;
            using TreeRowScope scope = Gui.TreeRow(index, 1, selected ? TreeRowFlags.Selected : TreeRowFlags.None);
            float width = Gui.AvailableSize.x - TreeArrowOffset - TreeIndent;
            if (scope.Clicked)
                Pick(group.Name);
            if ((scope.Interaction & Result.RightClicked) != 0)
            {
                Pick(group.Name);
                GroupMenu(group.Name);
            }
            Painter draw = scope.Draw;
            if (selected)
                EditorStyle.SelectionBar(draw, -(TreeArrowOffset + TreeIndent), RowHeight);
            draw.RectFilled(Rect.FromXYWH(2.0f, RowHeight * 0.5f - 4.5f, 9.0f, 9.0f), TileOf(group), 2.0f);
            IconOf(group).Draw(draw, new Vector2(23.0f, RowHeight * 0.5f), 13.0f);
            draw.Text(new Vector2(34.0f, TextY()), Style.Color(group.Enabled ? StyleColor.Text : StyleColor.TextDim), group.Name);
            float right = width - 4.0f;
            if (Timed && group.Enabled)
            {
                string time = TimeOf(group.Name).ToString("0.00", CultureInfo.InvariantCulture);
                right -= Gui.MeasureText(time).x;
                draw.Text(new Vector2(right, TextY()), Style.Color(StyleColor.TextDim), time);
                right -= 8.0f;
            }
            string mark = !group.Enabled ? "Off" : group.Parallel ? "P" : string.Empty;
            if (mark.Length > 0)
                draw.Text(new Vector2(right - Gui.MeasureText(mark).x, TextY()), group.Enabled ? ParallelColor : OffColor, mark);
            if (scope.Interaction.Hovered() && mark.Length > 0)
                Gui.Tooltip(group.Enabled ? "Parallel: its functions may run on worker threads" : "Turned off: its functions don't run");
        }

        private static float TextY() => MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);

        private void DrawMissing()
        {
            List<IGrouping<string, DispatchFunction>> missing = _functions.Where(f => Draft.Find(f.Wanted) is null).GroupBy(f => f.Wanted).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            string[] elsewhere = missing.Where(g => !(InUse && g.Any(f => f.Count > 0)) && DispatchGraphs.InOtherGraph(g.Key, _driver?.Path)).Select(g => g.Key).ToArray();
            missing.RemoveAll(g => elsewhere.Contains(g.Key));
            if (missing.Count == 0 && elsewhere.Length == 0)
                return;
            Gui.Space(2.0f);
            using var card = Gui.Card("##dg_missing", "Missing Groups", missing.Count > 0 ? Icon.Warning : Icon.Info, null, Style.Color(missing.Count > 0 ? StyleColor.IconWarning : StyleColor.TextDim));
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            foreach (IGrouping<string, DispatchFunction> wanted in missing)
            {
                string[] names = wanted.Select(f => f.Name).ToArray();
                Wrapped($"{string.Join(", ", names.Take(3))}{(names.Length > 3 ? $" and {names.Length - 3} more" : string.Empty)} {(names.Length == 1 ? "names" : "name")} \"{wanted.Key}\", which this graph doesn't have. {Without(wanted.ToArray())}");
                string? problem = Draft.NameProblem(wanted.Key);
                using var canvas = Gui.Canvas("##create_" + wanted.Key, new Vector2(width, ToolRow + 4.0f));
                if (ToggleButton.Draw(canvas.Draw, "##make", Rect.FromXYWH(1.0f, 1.0f, width - 2.0f, ToolRow), Icon.Plus, null, $"Create {wanted.Key}", null,
                    problem ?? "Add the group the code names", false, problem is null, ToggleDot.None).Clicked())
                {
                    string name = wanted.Key;
                    _after = () => Create(name, DispatchFlow.BeforePhysics, null, null, null);
                }
            }
            if (elsewhere.Length > 0)
                Wrapped($"Only in other graphs: {string.Join(", ", elsewhere)}.");
        }

        private static string Without(DispatchFunction[] functions) =>
            functions.All(f => f.Kind is null) ? "Calls to it run at once, on the calling thread." : functions.All(f => f.Kind is not null)
                ? (functions.Length == 1 ? "It runs in Default." : "They run in Default.") : "Updates run in Default, and calls run at once.";

        // Dim text over as many lines as it needs.
        private static void Wrapped(string text, bool mono = false)
        {
            float width = MathF.Max(Gui.AvailableSize.x - 4.0f, 60.0f);
            List<string> lines = new();
            foreach (string paragraph in text.Split('\n'))
            {
                string line = string.Empty;
                if (mono)
                {
                    lines.Add(paragraph);
                    continue;
                }
                foreach (string word in paragraph.Split(' '))
                {
                    string longer = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && Gui.MeasureText(longer).x > width)
                    {
                        lines.Add(line);
                        line = word;
                    }
                    else
                        line = longer;
                }
                lines.Add(line);
            }
            float step = MathF.Ceiling(Gui.MeasureText("A").y) + 2.0f;
            using var canvas = Gui.Canvas("##text" + text.GetHashCode(), new Vector2(width, step * lines.Count + 4.0f));
            for (int i = 0; i < lines.Count; i++)
                canvas.Draw.Text(new Vector2(2.0f, 2.0f + step * i), Style.Color(mono ? StyleColor.Text : StyleColor.TextDim), lines[i]);
        }
    }
}
