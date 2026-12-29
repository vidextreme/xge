// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Mood Map panel (Bottom slot): the stack of moods the view used last is drawn with, top to bottom: the project's,
    // the scene in use, its zones, what scripts pushed, and the result. Selecting a node shows its Inspector; a double click
    // previews its transition. The Values tab lists every value per entry.
    [PanelTool("Mood Map", Icon = "Lighting", Unique = true, Priority = 6, Tooltip = "Where the look and the reverb come from: project, scene, zones and scripts")]
    public sealed partial class MoodMapPanel : Panel, IPanelTool, IPersistentPanel
    {
        internal const string MenuSource = "mood.map";
        private const float BarHeight = 28.0f;
        private const float RowStep = 60.0f;
        private const float BranchX = 270.0f;
        private static readonly Color32 _projectTile = new(111, 183, 217, 255);
        private static readonly Color32 _sceneTile = new(96, 146, 220, 255);
        private static readonly Color32 _zoneTile = new(127, 209, 168, 255);
        private static readonly Color32 _scriptTile = new(167, 139, 250, 255);
        private static readonly Color32 _resultTile = new(230, 184, 92, 255);
        private static readonly Color32 _emptyTile = new(85, 85, 85, 255);
        private static readonly Color32 _activeWire = new(127, 209, 145, 255);
        private static readonly Color32 _idleWire = new(90, 91, 96, 255);
        private static readonly Color32 _previewWire = new(232, 199, 102, 255);
        private static readonly Color32 _spineWire = new(184, 184, 184, 255);
        private static readonly Color32 _activeBadge = new(127, 209, 145, 255);
        private static readonly Color32 _idleBadge = new(140, 140, 140, 255);

        private readonly NodeGraph _graph;
        private readonly ContextMenuHost _menu = new("##mood_map_menu");
        private readonly TextBuffer _find = new(64);
        private MoodStackEntry[] _entries = Array.Empty<MoodStackEntry>();
        private SceneRenderSettings[] _scenes = Array.Empty<SceneRenderSettings>();
        private Vector3 _eye;
        private bool _quiet;
        private bool _framed;
        private bool _values;

        public MoodMapPanel()
        {
            _graph = new NodeGraph(new Host(this)) { ReadOnly = true, ShowMinimap = false };
        }

        public static bool IsShown => ImUI.RegisteredPanels.OfType<MoodMapPanel>().Any(p => p.IsOpen);

        public override string Title => "Mood Map";
        public override string? MenuPath => "General/Mood Map";
        public override DockSlot Slot => DockSlot.Bottom;
        public override Icon PanelIcon => Icon.Lighting;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static MoodMapPanel Show()
        {
            bool wasOpen = IsShown;
            MoodMapPanel panel = Open<MoodMapPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Focus();
            return panel;
        }

        internal bool ValuesOpen
        {
            get => _values;
            set => _values = value;
        }

        internal string Search
        {
            get => _find.Text;
            set => _find.Text = value;
        }

        public System.Text.Json.Nodes.JsonObject? SaveState() => new() { ["values"] = _values, ["livePreview"] = MoodMap.LivePreview };

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            _values = LayoutState.Flag(state, "values", _values);
            MoodMap.LivePreview = LayoutState.Flag(state, "livePreview", MoodMap.LivePreview);
        }

        protected override void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= BarHeight + 1.0f)
                return;
            _eye = MoodMap.Eye;
            _entries = MoodMap.Stack();
            _scenes = Moods.GetScenes();
            Build();
            DrawToolbar(size.x);
            Vector2 rest = new(size.x, size.y - BarHeight);
            if (_values)
                DrawValues(rest);
            else
            {
                if (!_framed)
                {
                    _framed = true;
                    _graph.Pan = new Vector2(20.0f, 14.0f);
                }
                using CanvasScope canvas = Gui.Canvas("##mood_graph", rest);
                _graph.OnGUI(canvas);
            }
            _menu.OnGUI();
        }

        private void DrawToolbar(float width)
        {
            float search = _values ? 0.0f : 150.0f;
            using (Gui.Horizontal(0.0f))
            {
                using (var canvas = Gui.Canvas("##mood_bar", new Vector2(MathF.Max(width - search, 60.0f), BarHeight)))
                {
                    Painter draw = canvas.Draw;
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, BarHeight), Style.Color(StyleColor.ToolbarBg));
                    float x = 4.0f;
                    if (ChoreoGraphView.ToolbarButton(draw, ref x, "##map", Icon.Graph, "Map", "The stack as nodes", !_values, true, null, ToggleDot.Radio))
                        _values = false;
                    if (ChoreoGraphView.ToolbarButton(draw, ref x, "##values", Icon.Data, "Values", "Every value and where it comes from", _values, true, null, ToggleDot.Radio))
                        _values = true;
                    ChoreoGraphView.ToolbarGap(draw, ref x);
                    string? node = _graph.SelectedNodes.Count == 1 ? _graph.SelectedNodes.First() : null;
                    string? blocked = node is null ? "Select a node to preview its transition" : PreviewBlocked(node);
                    if (ChoreoGraphView.ToolbarButton(draw, ref x, "##preview", Icon.Play, "Preview", blocked ?? "Shows the selected node's transition in the views. It changes no scene, zone or file", false, blocked is null))
                        Preview(node!);
                    if (ChoreoGraphView.ToolbarButton(draw, ref x, "##stop", Icon.None, "Stop", "Ends the preview", false, MoodPreviewer.IsActive))
                        MoodPreviewer.Stop();
                    DrawScrubber(draw, ref x);
                    ChoreoGraphView.ToolbarGap(draw, ref x);
                    if (ChoreoGraphView.ToolbarButton(draw, ref x, "##live", Icon.View, "Live Preview", "The Scene view's camera triggers Mood Zones like the game's. Off: only the project's and the scene's look show there",
                            MoodMap.LivePreview, true, null, ToggleDot.Check))
                        SetLivePreview(!MoodMap.LivePreview);
                    string follows = MoodPreviewer.IsActive ? $"{MoodPreviewer.Name} {MoodPreviewer.Time * 100.0f:0}%" : MoodMap.IsGame ? PlayMode.IsActive ? "Game camera and listener" : "Game camera" : MoodMap.LivePreview ? "Scene camera" : "No zones";
                    Vector2 text = Gui.MeasureText(follows);
                    if (x + 8.0f + text.x < canvas.Size.x)
                        draw.Text(new Vector2(x + 6.0f, MathF.Round(14.0f - text.y * 0.5f)), Style.Color(StyleColor.TextDim), follows);
                }
                if (search > 0.0f)
                    Gui.SearchField("##find_zone", _find, search - 6.0f);
            }
        }

        internal static void SetLivePreview(bool on)
        {
            MoodMap.LivePreview = on;
            if (on)
                ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault()?.Focus();
        }

        private static void DrawScrubber(Painter draw, ref float x)
        {
            const float width = 110.0f;
            Rect area = Rect.FromXYWH(x + 6.0f, 4.0f, width, 20.0f);
            x += width + 14.0f;
            bool on = MoodPreviewer.IsActive;
            Result hit = Gui.HitArea("##scrub", area);
            Gui.Tooltip(on ? "Drag to move through the preview" : "Moves through a preview while one runs");
            if (on && (hit & Result.Active) != 0)
                MoodPreviewer.Scrub((Gui.MousePosition.x - area.min.x) / width);
            float at = area.min.x + width * (on ? MoodPreviewer.Time : 0.0f), y = area.Center.y;
            draw.RectFilled(Rect.FromXYWH(area.min.x, y - 2.0f, width, 4.0f), new Color32(22, 22, 22, 255), 2.0f);
            if (on)
                draw.RectFilled(Rect.FromXYWH(area.min.x, y - 2.0f, at - area.min.x, 4.0f), _previewWire, 2.0f);
            draw.CircleFilled(new Vector2(at, y), 6.0f, on ? new Color32(220, 220, 220, 255) : _idleWire);
        }

        // ------------------------------------------------------------
        // Map
        // ------------------------------------------------------------

        private uint InUse => Moods.SceneInUse;

        // How much of the scene in use shows: less while it fades in, or while another look is previewed over it.
        private float SceneWeight(uint scene)
        {
            float left = 1.0f;
            for (int i = _entries.Length - 1; i >= 0; i--)
            {
                MoodStackEntry entry = _entries[i];
                if (entry.Layer != MoodLayer.Scene)
                    continue;
                if (entry.Id == scene)
                    return entry.Weight * left;
                left *= 1.0f - entry.Weight;
            }
            return MoodPreviewer.IsActive && MoodPreviewer.Node.StartsWith("scene:", StringComparison.Ordinal) ? 1.0f - MoodPreviewer.Time : 1.0f;
        }

        private void Build()
        {
            _graph.Nodes.Clear();
            _graph.Wires.Clear();
            uint inUse = InUse;
            string previewed = MoodPreviewer.Node;
            float y = 0.0f;
            string? above = null;

            GraphNode Add(string id, float x, float at, string title, string summary, Color32 tile, Icon icon, (bool Visuals, bool Audio)? parts)
            {
                GraphNode node = new()
                {
                    Id = id, Position = new Vector2(x, at), Title = title, Summary = summary, Tile = tile, Icon = icon,
                    CanBreak = false, HasInput = true, HasNext = x == 0.0f, Highlighted = id == previewed,
                };
                if (parts is { } p)
                    node.Parts = new[]
                    {
                        (Icon.Lighting, p.Visuals ? AssetIndex.MoodColor : Style.Color(StyleColor.TextDim)),
                        (Icon.Wave, p.Audio ? AssetIndex.AudioColor : Style.Color(StyleColor.TextDim)),
                    };
                _graph.Nodes.Add(node);
                return node;
            }
            GraphNode Spine(string id, string title, string summary, Color32 tile, Icon icon, (bool, bool)? parts)
            {
                GraphNode node = Add(id, 0.0f, y, title, summary, tile, icon, parts);
                if (above is not null)
                    _graph.Wires.Add(new GraphWire { Id = "spine:" + id, From = above, To = id, Side = false, Color = _spineWire });
                above = id;
                return node;
            }
            void Branch(string from, string to, bool active) =>
                _graph.Wires.Add(new GraphWire { Id = "wire:" + to, From = from, To = to, Side = true, Dashed = !active && to != previewed, Color = to == previewed ? _previewWire : active ? _activeWire : _idleWire });

            string pipeline = AssetName(MoodMap.IsGame ? PipelineRuntime.ProjectGamePipeline : PipelineRuntime.DefaultPipeline, "Engine Pipeline");
            ResourceGUID projectMood = ResourceID.TryParse(PipelineRuntime.ProjectMood, out ResourceID project) ? project.File : default;
            Spine("project", "Project", $"{MoodMap.NameOf(projectMood)}, {pipeline}", _projectTile, Icon.Folder, projectMood.IsZero ? null : MoodMap.PartsOf(projectMood));
            y += RowStep + 10.0f;

            SceneRenderSettings current = _scenes.FirstOrDefault(s => s.Id == inUse);
            string sceneNode = inUse != 0 ? $"scene:{inUse}" : "noscene";
            GraphNode shown = Spine(sceneNode, inUse != 0 ? MoodMap.SceneName(inUse) : "No Scene Mood", inUse != 0 ? SceneSummary(current) : "The project is used", inUse != 0 ? _sceneTile : _emptyTile, Icon.Scene,
                inUse != 0 && !current.Mood.IsZero ? MoodMap.PartsOf(current.Mood) : null);
            if (inUse != 0)
            {
                shown.Badge = new GraphChip("In Use", _activeBadge);
                shown.Weight = previewed == "project" ? 1.0f - MoodPreviewer.Time : SceneWeight(inUse);
            }
            SceneRenderSettings[] waiting = _scenes.Where(s => s.Id != inUse).ToArray();
            for (int i = 0; i < waiting.Length; i++)
            {
                SceneRenderSettings scene = waiting[i];
                string id = $"scene:{scene.Id}";
                GraphNode node = Add(id, BranchX, y + i * RowStep, MoodMap.SceneName(scene.Id), SceneSummary(scene), _sceneTile, Icon.Scene, scene.Mood.IsZero ? null : MoodMap.PartsOf(scene.Mood));
                node.Muted = id != previewed;
                if (!scene.IsEmpty)
                    node.Badge = id == previewed ? new GraphChip(Percent(MoodPreviewer.Time), _previewWire) : new GraphChip("Waiting", _idleBadge);
                if (id == previewed)
                    node.Weight = MoodPreviewer.Time;
                Branch(sceneNode, id, false);
            }
            y += Math.Max(1, waiting.Length) * RowStep + 10.0f;

            BuildZones(ref y, Add, Spine, Branch);

            MoodStackEntry[] pushed = _entries.Where(e => e.Layer == MoodLayer.Script).ToArray();
            Spine("scripts", "Scripts", pushed.Length > 0 ? $"{pushed.Length} pushed" : "None pushed", _scriptTile, Icon.Script, null);
            for (int i = 0; i < pushed.Length; i++)
            {
                MoodStackEntry entry = pushed[i];
                string id = $"script:{entry.Id}";
                GraphNode node = Add(id, BranchX, y + i * RowStep, ScriptName(entry), entry.Script != 0 ? "Made by a script" : "Pushed by a script", _scriptTile, Icon.Script, MoodMap.PartsOf(entry));
                node.Badge = new GraphChip(Percent(entry.Weight), entry.Weight > 0.0f ? _activeBadge : _idleBadge);
                node.Weight = entry.Weight;
                Branch("scripts", id, entry.Weight > 0.0f);
            }
            y += Math.Max(1, pushed.Length) * RowStep + 10.0f;
            Spine("result", "Result", "What is seen and heard", _resultTile, Icon.View, null).HasNext = false;
            SelectShown();
        }

        private void BuildZones(ref float y, Func<string, float, float, string, string, Color32, Icon, (bool, bool)?, GraphNode> add, Func<string, string, string, Color32, Icon, (bool, bool)?, GraphNode> spine, Action<string, string, bool> branch)
        {
            bool off = !MoodMap.IsGame && !MoodMap.LivePreview;
            var zones = _entries.Where(e => e.Layer == MoodLayer.Zone).Select(e => (Entry: e, Name: ActorTree.GetName(new ActorID(e.Actor)), Scene: SceneManager.SceneOf(new ActorID(e.Actor))))
                .OrderBy(z => z.Entry.Priority).ThenBy(z => SceneIndex(z.Scene)).ThenBy(z => z.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var active = zones.Where(z => z.Entry.Weight > 0.0f).ToList();
            string search = _find.Text.Trim();
            bool Found(string name, ResourceGUID mood) => search.Length == 0 || name.Contains(search, StringComparison.OrdinalIgnoreCase) || MoodMap.NameOf(mood).Contains(search, StringComparison.OrdinalIgnoreCase);
            spine("zones", "Zones", zones.Count == 0 ? "None loaded" : off ? "Live Preview is off" : $"{zones.Count} loaded, {active.Count} active", _zoneTile, Icon.Lighting, null);
            float row = y;
            foreach (var zone in active)
            {
                string id = $"zone:{zone.Entry.Actor}";
                GraphNode node = add(id, BranchX, row, zone.Name, MoodMap.NameOf(zone.Entry.Mood) + (zone.Entry.Priority != 0 ? $", priority {zone.Entry.Priority}" : string.Empty), _zoneTile, Icon.Lighting,
                    zone.Entry.Mood.IsZero ? null : MoodMap.PartsOf(zone.Entry.Mood));
                node.Badge = new GraphChip(Percent(zone.Entry.Weight), _activeBadge);
                node.Detail = zone.Scene?.Name ?? string.Empty;
                node.Weight = zone.Entry.Weight;
                node.Muted = !Found(zone.Name, zone.Entry.Mood);
                branch("zones", id, true);
                row += RowStep;
            }
            foreach (var zone in zones)
            {
                if (zone.Entry.Weight > 0.0f || !Found(zone.Name, zone.Entry.Mood))
                    continue;
                string id = $"zone:{zone.Entry.Actor}";
                GraphNode node = add(id, BranchX, row, zone.Name, string.Empty, _zoneTile, Icon.Lighting, null);
                node.Shape = GraphNodeShape.Row;
                node.Detail = zone.Scene?.Name ?? string.Empty;
                branch("zones", id, false);
                row += NodeGraphLayout.RowHeight + 6.0f;
            }
            y = MathF.Max(y + RowStep + 10.0f, row + 12.0f);
        }

        private static int SceneIndex(EditorScene? scene)
        {
            for (int i = 0; i < SceneManager.Scenes.Count; i++)
                if (SceneManager.Scenes[i] == scene)
                    return i;
            return int.MaxValue;
        }

        private static string Percent(float weight) => $"{weight * 100.0f:0}%";

        private static string AssetName(string guid, string none) => guid.Length > 0 && ProjectService.Assets?.PathOf(guid) is string path ? AssetNames.DisplayName(path) : none;

        private static string SceneSummary(in SceneRenderSettings scene) =>
            MoodMap.NameOf(scene.Mood) + (scene.Pipeline.IsZero ? string.Empty : ", " + AssetName(scene.Pipeline.ToString(), "Missing Pipeline")) + (scene.Behavior == SceneBehavior.RetainCurrent ? ", Retain Current" : string.Empty);

        private static string ScriptName(in MoodStackEntry entry) => entry.Script != 0 ? "Script Mood" : MoodMap.NameOf(entry.Mood);

        // ------------------------------------------------------------
        // Selection and previews
        // ------------------------------------------------------------

        // Follows the editor's selection.
        private void SelectShown()
        {
            string? id = Selection.Objects.Length != 1 ? null : Selection.ActiveObject switch
            {
                ProjectMoodRef => "project",
                SceneRef scene when SceneManager.Resolve(scene) is { } open => $"scene:{open.Id}",
                ActorID actor => $"zone:{actor.Value}",
                AssetRef asset => _entries.Where(e => e.Layer == MoodLayer.Script && !e.Mood.IsZero && ProjectService.Assets?.PathOf(e.Mood.ToString()) == asset.Path).Select(e => $"script:{e.Id}").FirstOrDefault(),
                _ => null,
            };
            if (id is null || _graph.Nodes.All(n => n.Id != id))
                id = _graph.SelectedNodes.FirstOrDefault(n => !IsSelectable(n) && _graph.Nodes.Any(g => g.Id == n));
            _quiet = true;
            _graph.Select(id is null ? Array.Empty<string>() : new[] { id });
            _quiet = false;
        }

        // Whether a node has something the Inspector can show.
        private bool IsSelectable(string node)
        {
            (string kind, ulong id) = Parse(node);
            return kind switch
            {
                "project" or "zone" => true,
                "scene" => MoodMap.SceneOf((uint)id) is not null,
                "script" => _entries.Any(e => e.Layer == MoodLayer.Script && e.Id == id && e.Script == 0),
                _ => false,
            };
        }

        private static (string Kind, ulong Id) Parse(string node)
        {
            int colon = node.IndexOf(':');
            return colon < 0 ? (node, 0) : (node[..colon], ulong.Parse(node[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture));
        }

        internal void Pick(string node)
        {
            (string kind, ulong id) = Parse(node);
            switch (kind)
            {
                case "project": Selection.Set(new ProjectMoodRef()); break;
                case "scene" when MoodMap.SceneOf((uint)id) is { } scene: Selection.Set(SceneManager.RefOf(scene)); break;
                case "zone": Selection.Set(new ActorID(id)); break;
                case "script" when _entries.FirstOrDefault(e => e.Layer == MoodLayer.Script && e.Id == id) is { Script: 0 } entry && ProjectService.Assets?.PathOf(entry.Mood.ToString()) is string path:
                    Selection.Set(new AssetRef(path));
                    break;
                case "result": _values = true; break;
            }
        }

        // Why a node can't be previewed now, or null.
        private string? PreviewBlocked(string node)
        {
            (string kind, ulong id) = Parse(node);
            return kind switch
            {
                "project" => null,
                "scene" => _scenes.Any(s => s.Id == id && !s.IsEmpty) ? null : "This scene sets no mood",
                "zone" => _entries.FirstOrDefault(e => e.Layer == MoodLayer.Zone && e.Actor == id).Mood.IsZero ? "This zone has no mood"
                    : !MoodMap.IsGame && !MoodMap.LivePreview ? "Turn on Live Preview to see zones in the Scene view" : null,
                "script" => null,
                _ => "This node has no transition",
            };
        }

        internal void Preview(string node)
        {
            if (PreviewBlocked(node) is not null)
                return;
            (string kind, ulong id) = Parse(node);
            switch (kind)
            {
                case "project": MoodPreviewer.Project(); break;
                case "scene": MoodPreviewer.Scene((uint)id); break;
                case "zone": MoodPreviewer.Zone(id, ActorTree.GetName(new ActorID(id))); break;
                case "script": MoodPreviewer.Script(id, ScriptName(_entries.FirstOrDefault(e => e.Layer == MoodLayer.Script && e.Id == id))); break;
            }
        }

        internal sealed record MenuTarget(MoodMapPanel Panel, string Node, string Title, string? Blocked);

        private sealed class Host : INodeGraphHost
        {
            private readonly MoodMapPanel _panel;

            public Host(MoodMapPanel panel) => _panel = panel;

            public string? CanLink(string from, string pin, string to) => "The order follows the rules of the stack";
            public void Link(string from, string pin, string to) { }
            public void Relink(string wire, string to) { }
            public void DropLink(string node, string? pin, Vector2 at) { }
            public void MoveNode(string node, Vector2 position) { }
            public void SetArea(string area, Rect rect) { }
            public void SetPoints(string wire, List<float> points) { }
            public void ToggleBookmark(string node) { }
            public void ToggleBreakpoint(string node) { }

            public void SelectionChanged()
            {
                if (!_panel._quiet && _panel._graph.SelectedNodes.Count == 1)
                    _panel.Pick(_panel._graph.SelectedNodes.First());
            }

            public void Open(string node) => _panel.Preview(node);

            public void OpenMenu(GraphHit hit, string id, Vector2 at)
            {
                if (hit == GraphHit.Node && _panel._graph.Nodes.Find(n => n.Id == id) is { } node)
                    _panel._menu.Open(new ContextMenuContext(MenuSource, new object[] { new MenuTarget(_panel, id, node.Title, _panel.PreviewBlocked(id)) }, null));
            }
        }
    }

    // Preview Transition on a node of the Mood Map.
    public sealed class MoodMapContextMenu : IContextMenuTool
    {
        public string ContextMenuGroup => "Mood Map";

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == MoodMapPanel.MenuSource && context.TryGet<MoodMapPanel.MenuTarget>(out _) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context) =>
            context.Source == MoodMapPanel.MenuSource && context.Get<MoodMapPanel.MenuTarget>() is { } target ? new ContextMenuTarget(Icon.Lighting, target.Title, null, AssetIndex.MoodColor) : null;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            if (context.Get<MoodMapPanel.MenuTarget>() is not { } target)
                return;
            menu.Item("Preview Transition", Icon.Play, () => target.Panel.Preview(target.Node), enabled: target.Blocked is null, tooltip: target.Blocked ?? "Shows it in the views without changing anything");
            menu.Item("Stop Preview", Icon.None, MoodPreviewer.Stop, enabled: MoodPreviewer.IsActive, tooltip: "Goes back to what is in use");
        }
    }

    // Hook XG_UI_TEST_MOOD_MAP=<step>,...: opens the Mood Map and runs one step every 40 frames from frame 300. Steps:
    // values, map, live:on|off, find:<text>, pick:<node title>, preview:<node title>, scrub:<0..1>, stop, eye:<x;y;z>, log.
    internal static class MoodMapTest
    {
        private static readonly string[]? _steps = Environment.GetEnvironmentVariable("XG_UI_TEST_MOOD_MAP") is { Length: > 0 } hook ? hook.Split(',') : null;
        private static int _frame;

        public static void Update()
        {
            if (_steps is null || ++_frame < 260)
                return;
            if (_frame == 260)
                MoodMapPanel.Show();
            if (_frame < 300 || (_frame - 300) % 40 != 0 || (_frame - 300) / 40 >= _steps.Length || ImUI.RegisteredPanels.OfType<MoodMapPanel>().FirstOrDefault() is not { } panel)
                return;
            string step = _steps[(_frame - 300) / 40], verb = step.Split(':')[0], rest = step.Length > verb.Length ? step[(verb.Length + 1)..] : string.Empty;
            switch (verb)
            {
                case "values": panel.ValuesOpen = true; break;
                case "map": panel.ValuesOpen = false; break;
                case "live": MoodMapPanel.SetLivePreview(rest == "on"); break;
                case "find": panel.Search = rest; break;
                case "pick" when panel.NodeNamed(rest) is string node: panel.Pick(node); break;
                case "preview" when panel.NodeNamed(rest) is string node: panel.Preview(node); break;
                case "scrub": MoodPreviewer.Scrub(float.Parse(rest, System.Globalization.CultureInfo.InvariantCulture)); break;
                case "stop": MoodPreviewer.Stop(); break;
                case "eye" when ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault() is { } scene:
                    float[] at = rest.Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    scene.LookAround(new Vector3(at[0], at[1], at[2]));
                    break;
            }
            Debug.Log($"[Moods] Map {step}: {panel.Describe()}");
        }
    }
}
