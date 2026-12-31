// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Frame panel: the main window's last frame graph from the renderer (FrameSnapshot). A header with the view picker
    // (All, Scene, Game, Preview) and Live; a row of stats (GPU frame, passes, transient memory, graph cache, render
    // textures); the pass list in collapsible groups (frame passes before the views, one group per view, frame passes
    // after) with a GPU time bar per pass, and next to it, behind a vertical splitter, the selected pass's details; below a
    // horizontal splitter the resources (transients, imported and history) with their lifetimes over the frame's passes.
    // CPU mode shows the main thread's times instead (FrameTimesView), Threads what every thread did (FrameThreadsView).
    [PanelTool("Frame", Icon = "Stats", Unique = true, Priority = 40, Tooltip = "GPU pass times, transient memory and resource lifetimes of the last frame, the main thread's times and what every thread did")]
    public sealed unsafe class FramePanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 22.0f;
        private const float HeaderHeight = 30.0f;
        private const float StatsHeight = 48.0f;
        private const float SplitterSize = 4.0f;
        private const float MinListWidth = 220.0f;
        private const float MinDetailWidth = 200.0f;
        private const float MinTopHeight = 110.0f;
        private const float MinResourcesHeight = 60.0f;
        private const float DetailPadding = 6.0f;
        private const float DetailLine = 18.0f;
        private const int HistoryLength = 60;
        private const byte StripeAlpha = 5;

        public enum ViewFilter { All, Scene, Game, Preview }

        private enum RowKind { Header, Pass }

        private readonly record struct Row(RowKind Kind, string Key, int Pass);

        private sealed class Section
        {
            public string Key = string.Empty;
            public string Title = string.Empty;
            public readonly List<int> Passes = new();
            public float Ms;
        }

        private sealed class History
        {
            public readonly float[] Samples = new float[HistoryLength];
            public int Count;
            public int Next;

            public void Add(float ms)
            {
                Samples[Next] = ms;
                Next = (Next + 1) % HistoryLength;
                Count = Math.Min(Count + 1, HistoryLength);
            }

            public float Average => Count == 0 ? 0.0f : Samples.Take(Count).Average();
            public float Max => Count == 0 ? 0.0f : Samples.Take(Count).Max();
        }

        private static readonly (ViewFilter Filter, Icon Icon, string Label, string Tooltip)[] _filters =
        {
            (ViewFilter.All, Icon.Cards, "All", "Every view's passes"),
            (ViewFilter.Scene, Icon.SceneGrid, "Scene", "The frame passes and the Scene panel's view"),
            (ViewFilter.Game, Icon.Game, "Game", "The frame passes and the Game panel's view"),
            (ViewFilter.Preview, Icon.Effects, "Preview", "The frame passes and the Pipeline Editor's preview"),
        };

        private readonly FrameSnapshot _snapshot = new();
        private readonly FrameTimesView _times = new();
        private readonly FrameThreadsView _threads = new();
        private readonly CpuUse _cpuUse = new();
        private readonly Dictionary<string, History> _history = new(StringComparer.Ordinal);
        private readonly HashSet<string> _folded = new(StringComparer.Ordinal);
        private readonly List<Section> _sections = new();
        private readonly List<Row> _rows = new();
        private readonly List<Row> _resourceRows = new();
        private ListState _passList;
        private ListState _resourceList;
        private ulong _builtFrame = ulong.MaxValue;
        private ViewFilter _builtFilter;
        private int _builtFolds = -1;
        private int _foldVersion;
        private ulong _historyFrame;
        private float _detailWidth = 300.0f;
        private float _resourcesHeight = 170.0f;
        private float _maxPassMs;
        private string? _selected;
        private int _inspected = -1;
        private string _inspectedName = string.Empty;
        private uint _channels;
        private float _rangeMin;
        private float _rangeMax = 1.0f;
        private bool _autoRange;
        private ulong _autoRangeFrame;
        private int _probeX = -1;
        private int _probeY = -1;
        private FrameInspect.Info _inspect;
        private bool _inspectValid;
        private FrameGraph? _graph;
        private GraphGeometry? _graphGeometry;
        private string? _testHover;
        private (ulong Frame, ViewFilter Filter, bool Features, int Folds) _graphBuilt;
        private Vector2 _graphMouse;
        private bool _graphDragging;
        private int _graphFocus = -1;
        private bool _graphClicked;
        private ulong _rateFrame;
        private long _rateTicks;
        private float _framesPerSecond;
        private PlayState _playState;
        private long _playFrames;
        private int _stepSnapshots;

        // Frames the renderer's snapshot takes to show a single step, GPU times included.
        private const int StepSnapshots = 6;

        private static int _testFrame = -1;
        private static int _testLast = -1;

        public override string Title => "Frame";
        public override string? MenuPath => "General/Frame";
        public override DockSlot Slot => (Environment.GetEnvironmentVariable("XG_UI_TEST_FRAME") ?? string.Empty).Split(':').Contains("center")
            ? DockSlot.Center : DockSlot.Bottom;
        public override Icon PanelIcon => Icon.Stats;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // Off: the snapshot stays as it was (Paused).
        public bool Live { get; set; } = true;
        // Play and Resume turn Live on, Pause turns it off and keeps the last frame the game ran.
        public bool FollowPlay { get; private set; }
        public ViewFilter Filter { get; set; }
        // Graph: the passes as a graph (by pass, or by pipeline feature with GraphFeatures) instead of the list.
        public bool GraphMode { get; set; }
        public bool GraphFeatures { get; set; }
        // The main thread's times instead of the passes.
        public bool CpuMode { get; set; }
        // What every thread did instead of the passes.
        public bool ThreadsMode { get; set; }
        private bool PassMode => !CpuMode && !ThreadsMode;
        public FrameSnapshot Snapshot => _snapshot;
        public FramePass? SelectedPass => _selected is { } key ? _snapshot.Passes.FirstOrDefault(p => KeyOf(p) == key) : null;

        public System.Text.Json.Nodes.JsonObject? SaveState() => new()
        {
            ["filter"] = Filter.ToString(),
            ["graph"] = GraphMode,
            ["graphFeatures"] = GraphFeatures,
            ["cpu"] = CpuMode,
            ["threads"] = ThreadsMode,
            ["wholeFrame"] = _threads.Whole,
            ["busyTime"] = _threads.BusyTime,
            ["cpuFolded"] = LayoutState.Array(_times.Folded),
            ["followPlay"] = FollowPlay,
            ["detailWidth"] = MathF.Round(_detailWidth),
            ["resourcesHeight"] = MathF.Round(_resourcesHeight),
            ["folded"] = LayoutState.Array(_folded),
        };

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            Filter = Enum.TryParse(LayoutState.Text(state, "filter"), out ViewFilter filter) ? filter : ViewFilter.All;
            GraphMode = state["graph"]?.GetValue<bool>() ?? false;
            GraphFeatures = state["graphFeatures"]?.GetValue<bool>() ?? false;
            CpuMode = state["cpu"]?.GetValue<bool>() ?? false;
            ThreadsMode = LayoutState.Flag(state, "threads", false);
            _threads.SetWhole(LayoutState.Flag(state, "wholeFrame", false));
            _threads.BusyTime = LayoutState.Flag(state, "busyTime", false);
            SetFollowPlay(LayoutState.Flag(state, "followPlay", false));
            _times.Folded.Clear();
            foreach (string stage in LayoutState.Texts(state, "cpuFolded"))
                _times.Folded.Add(stage);
            _detailWidth = LayoutState.Number(state, "detailWidth", _detailWidth);
            _resourcesHeight = LayoutState.Number(state, "resourcesHeight", _resourcesHeight);
            _folded.Clear();
            foreach (string key in LayoutState.Texts(state, "folded"))
                _folded.Add(key);
            ++_foldVersion;
        }

        public void SetFollowPlay(bool follow)
        {
            FollowPlay = follow;
            (_playState, _playFrames) = (PlayMode.State, PlayMode.Frames);
            if (follow && PlayMode.IsActive)
                Live = PlayMode.State == PlayState.Playing;
        }

        private void UpdateFollowPlay()
        {
            PlayState before = _playState;
            bool stepped = PlayMode.State == PlayState.Paused && before == PlayState.Paused && PlayMode.Frames != _playFrames;
            (_playState, _playFrames) = (PlayMode.State, PlayMode.Frames);
            if (before == PlayState.Playing && _playState == PlayState.Paused && Live && ThreadsMode)
                _threads.Hold();
            if (FollowPlay && _playState != before && _playState != PlayState.Edit)
                Live = _playState == PlayState.Playing;
            if (_playState != PlayState.Paused || !FollowPlay && !Live)
                return;
            if (stepped)
            {
                _threads.ShowStep();
                _stepSnapshots = StepSnapshots;
            }
            if (ThreadsMode)
                _threads.WaitForStep();
            if (_stepSnapshots > 0)
            {
                --_stepSnapshots;
                _snapshot.Refresh();
            }
        }

        public void Select(FramePass? pass) => _selected = pass is null ? null : KeyOf(pass);

        // The resource the viewer shows (an index in Snapshot.Resources), -1 for none.
        public int InspectedResource => _inspected;

        public void Inspect(int resource)
        {
            if (resource < 0 || resource >= _snapshot.Resources.Count || _snapshot.Resources[resource].IsBuffer)
            {
                StopInspect();
                return;
            }
            if (_inspected != resource)
            {
                _rangeMin = 0.0f;
                _rangeMax = 1.0f;
                _probeX = _probeY = -1;
                _inspectValid = false;
            }
            _inspected = resource;
            _inspectedName = _snapshot.Resources[resource].Name;
        }

        public void StopInspect()
        {
            if (_inspected >= 0)
                FrameInspect.Stop();
            _inspected = -1;
            _inspectedName = string.Empty;
            _inspectValid = false;
            _autoRange = false;
        }

        public void SetInspectChannels(uint channels) => _channels = channels & 15u;

        public void AutoRange()
        {
            _autoRange = true;
            _autoRangeFrame = _inspectValid ? _inspect.StatsFrame : 0;
        }

        private void UpdateInspect()
        {
            if (_inspected < 0)
                return;
            if (_inspected >= _snapshot.Resources.Count || _snapshot.Resources[_inspected].Name != _inspectedName)
            {
                int found = _snapshot.Resources.FindIndex(r => r.Name == _inspectedName && !r.IsBuffer);
                if (found < 0)
                {
                    StopInspect();
                    return;
                }
                _inspected = found;
            }
            FrameInspect.Set(_inspected, _inspectedName, _channels, (_probeX >= 0 ? FrameInspect.FlagProbe : 0u) | (_autoRange ? FrameInspect.FlagStats : 0u),
                _rangeMin, _rangeMax, _probeX, _probeY);
            _inspectValid = FrameInspect.TryGet(out _inspect);
            if (_autoRange && _inspectValid && _inspect.StatsFrame != 0 && _inspect.StatsFrame != _autoRangeFrame)
            {
                _autoRange = false;
                float low = float.MaxValue;
                float high = float.MinValue;
                int count = ChannelCount(_inspect.Format);
                for (int c = 0; c < count; ++c)
                {
                    if (_channels != 0 && (_channels & (1u << c)) == 0)
                        continue;
                    if (_channels == 0 && c == 3)
                        continue;
                    low = MathF.Min(low, _inspect.Min[c]);
                    high = MathF.Max(high, _inspect.Max[c]);
                }
                if (low <= high)
                {
                    _rangeMin = low;
                    _rangeMax = high > low ? high : low + 1.0f;
                }
            }
        }

        private static int ChannelCount(uint format) => format switch
        {
            11 => 1,
            12 => 2,
            13 => 3,
            _ => 4,
        };

        protected override void OnGUI()
        {
            UpdateFollowPlay();
            if (Live && _snapshot.Refresh())
                RecordHistory();
            if (_snapshot.Frame != _builtFrame || Filter != _builtFilter || _foldVersion != _builtFolds)
                Rebuild();
            UpdateInspect();

            DrawHeader();
            DrawStats();
            if (CpuMode)
            {
                _times.Draw(Live);
                return;
            }
            if (ThreadsMode)
            {
                bool measure = Live && PlayMode.State == PlayState.Playing;
                if (!_threads.Draw(measure) && measure)
                    Live = false;
                return;
            }
            Vector2 avail = Gui.AvailableSize;
            if (_snapshot.Frame == 0)
            {
                Gui.Space(8.0f);
                Gui.Label(Live ? "   Waiting for the renderer's first frame snapshot..." : "   Paused before the first frame snapshot.");
                return;
            }
            float maxResources = MathF.Max(MinResourcesHeight, avail.y - MinTopHeight - SplitterSize);
            _resourcesHeight = Math.Clamp(_resourcesHeight, MinResourcesHeight, maxResources);
            float topHeight = MathF.Max(avail.y - _resourcesHeight - SplitterSize, 20.0f);

            using (var top = Gui.ScrollArea("##frame_top", new Vector2(0.0f, topHeight), ScrollAreaFlags.Horizontal))
            {
                if (top.IsOpen)
                {
                    float maxList = MathF.Max(MinListWidth, avail.x - SplitterSize - MinDetailWidth);
                    float listWidth = Math.Clamp(avail.x - SplitterSize - _detailWidth, MinListWidth, maxList);
                    if (GraphMode)
                        DrawGraph(new Vector2(listWidth, topHeight));
                    else
                        DrawPassList(new Vector2(listWidth, topHeight));
                    if (Gui.SplitterVertical("##frame_split_v", ref listWidth, MinListWidth, maxList))
                        _detailWidth = MathF.Max(avail.x - SplitterSize - listWidth, MinDetailWidth);
                    Gui.Tooltip("Drag to resize the pass list");
                    if (_inspected >= 0)
                        DrawInspector(new Vector2(0.0f, topHeight));
                    else
                        DrawDetail(new Vector2(0.0f, topHeight));
                }
            }
            Gui.Splitter("##frame_split_h", ref _resourcesHeight, MinResourcesHeight, maxResources);
            Gui.Tooltip("Drag to resize the resources");
            DrawResources(new Vector2(0.0f, _resourcesHeight));
        }

        // ------------------------------------------------------------
        // Header and stats
        // ------------------------------------------------------------
        private const float FollowWidth = 106.0f;

        private void DrawHeader()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas("##frame_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.ToolbarBg));
            float liveWidth = Gui.MeasureText("Paused").x + 44.0f;
            bool labels = 4.0f * 78.0f + 3.0f * 64.0f + 84.0f + liveWidth + FollowWidth + 46.0f <= width;
            float followWidth = labels ? FollowWidth : 30.0f;
            float liveX = width - liveWidth - 6.0f;
            float cell = labels ? 78.0f : 32.0f;
            float y = (HeaderHeight - RowHeight) * 0.5f;
            draw.RectFilled(Rect.FromXYWH(5.0f, y - 1.0f, cell * _filters.Length + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            for (int i = 0; i < _filters.Length; ++i)
            {
                var (filter, icon, label, tooltip) = _filters[i];
                bool on = Filter == filter;
                if (ToggleButton.Draw(draw, "##filter_" + label, Rect.FromXYWH(6.0f + i * cell, y, cell, RowHeight), icon, null, labels ? label : null, null,
                    labels ? tooltip : label + ": " + tooltip, on, PassMode, ToggleDot.Radio).Clicked() && !on)
                    Filter = filter;
            }
            float x = 6.0f + cell * _filters.Length + 10.0f;
            float modeCell = labels ? 64.0f : 30.0f;
            float threadsCell = labels ? 84.0f : 30.0f;
            draw.RectFilled(Rect.FromXYWH(x - 1.0f, y - 1.0f, modeCell * 3.0f + threadsCell + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            if (ToggleButton.Draw(draw, "##frame_list", Rect.FromXYWH(x, y, modeCell, RowHeight), Icon.Sort, null, labels ? "List" : null, null,
                "The passes as a list, in execution order", !GraphMode && PassMode, true, ToggleDot.Radio).Clicked())
                GraphMode = CpuMode = ThreadsMode = false;
            if (ToggleButton.Draw(draw, "##frame_graph", Rect.FromXYWH(x + modeCell, y, modeCell, RowHeight), Icon.Branch, null, labels ? "Graph" : null, null,
                "The passes as a graph: an edge from the pass that wrote a resource to each pass that reads it", GraphMode && PassMode, true, ToggleDot.Radio).Clicked())
                (GraphMode, CpuMode, ThreadsMode) = (true, false, false);
            if (ToggleButton.Draw(draw, "##frame_cpu", Rect.FromXYWH(x + modeCell * 2.0f, y, modeCell, RowHeight), Icon.Clock, null, labels ? "CPU" : null, null,
                "How long each engine system, component type and data update takes on the main thread", CpuMode, true, ToggleDot.Radio).Clicked())
                (CpuMode, ThreadsMode) = (true, false);
            if (ToggleButton.Draw(draw, "##frame_threads_mode", Rect.FromXYWH(x + modeCell * 3.0f, y, threadsCell, RowHeight), Icon.Stats, null, labels ? "Threads" : null, null,
                "What the main thread and every worker did in the last frame, and for which group. Measures while the game runs", ThreadsMode, true, ToggleDot.Radio).Clicked())
                (CpuMode, ThreadsMode) = (false, true);
            x += modeCell * 3.0f + threadsCell + 10.0f;
            if (GraphMode && PassMode)
            {
                float byWidth = labels ? 74.0f : 30.0f;
                draw.RectFilled(Rect.FromXYWH(x - 1.0f, y - 1.0f, byWidth * 2.0f + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
                if (ToggleButton.Draw(draw, "##graph_passes", Rect.FromXYWH(x, y, byWidth, RowHeight), Icon.Cards, null, labels ? "Passes" : null, null,
                    "One node per pass", !GraphFeatures, true, ToggleDot.None).Clicked())
                    GraphFeatures = false;
                if (ToggleButton.Draw(draw, "##graph_features", Rect.FromXYWH(x + byWidth, y, byWidth, RowHeight), Icon.Effects, null, labels ? "Features" : null, null,
                    "One node per pipeline feature: the pipeline graph of each view", GraphFeatures, true, ToggleDot.None).Clicked())
                    GraphFeatures = true;
                x += byWidth * 2.0f + 10.0f;
            }
            if (PassMode && x + RowHeight + 4.0f < liveX - followWidth - 10.0f && ToggleButton.Draw(draw, "##graph_export", Rect.FromXYWH(x, y, RowHeight + 4.0f, RowHeight), Icon.Save, null,
                null, null, "Export the graph shown (or the passes listed) as a Graphviz .dot file in the project's Library/Debug folder", false, _snapshot.Frame != 0,
                ToggleDot.None).Clicked())
                ExportGraphviz();
            if (ToggleButton.Draw(draw, "##frame_follow", Rect.FromXYWH(liveX - followWidth - 6.0f, y, followWidth, RowHeight), Icon.Game, null, labels ? "Follow Play" : null, null,
                "Play and Resume turn Live on. Pause holds the last frame the game ran, and Step shows the one it runs", FollowPlay, true, ToggleDot.Check).Clicked())
                SetFollowPlay(!FollowPlay);
            if (ToggleButton.Draw(draw, "##frame_live", Rect.FromXYWH(liveX, y, liveWidth, RowHeight), Live ? Icon.Play : Icon.Pause, null,
                Live ? "Live" : "Paused", null, Live ? "Updating every frame; click to keep this frame" : "Paused on this frame; click to follow the renderer again",
                Live, true, ToggleDot.Check).Clicked())
                Live = !Live;
        }

        private void DrawStats()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas("##frame_stats", new Vector2(width, StatsHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, StatsHeight), Style.Color(StyleColor.ToolbarBg));
            RenderStats.TryGet(out RenderStats stats);
            UpdateFrameRate(stats.Frame);
            _cpuUse.Update();
            const double MB = 1024.0 * 1024.0;
            ulong hits = stats.CacheHits;
            ulong total = stats.CacheHits + stats.CacheMisses;
            uint variants = stats.PipelineVariants;
            bool overBudget = stats.PipelineBudget != 0 && variants > stats.PipelineBudget;
            string pipelineDetail = stats.PipelinesCompiling > 0 ? $"{stats.PipelinesCompiling} compiling"
                : stats.PipelineBudget != 0 ? $"of {stats.PipelineBudget} budget" : "no budget";
            uint cacheTotal = stats.PipelineCacheHits + stats.PipelineCacheMisses;
            string pipelineTooltip = $"Live pipeline variants: {stats.SurfacePipelines} from material shaders, {stats.PassPipelines} from pass shaders, "
                + $"{stats.BuiltinPipelines} built-in. The driver's cache served {stats.PipelineCacheHits} of {cacheTotal} pipelines since start; "
                + $"workers spent {stats.PipelineCompileMs:F0} ms compiling material pipelines"
                + (stats.PipelineBudget != 0 ? $". Budget: {stats.PipelineBudget} (Project Settings > Rendering)" : string.Empty);
            (string Label, string Value, string Detail, string Tooltip, bool Warn)[] tiles =
            {
                ("Frame rate", _framesPerSecond > 0.0f ? $"{_framesPerSecond:F0} fps" : "-", _framesPerSecond > 0.0f ? Ms(1000.0f / _framesPerSecond) : string.Empty,
                    "Frames the renderer finished per second (averaged over half a second), and the time per frame; it keeps updating while paused", false),
                ("GPU frame", _snapshot.Timed ? Ms(_snapshot.GpuMs) : "n/a", _snapshot.Timed ? $"CPU {Ms(stats.CpuMs)}" : "no GPU timestamps",
                    "The main window's GPU time, first timestamp to last (a few frames late)", false),
                ("CPU use", _cpuUse.Known ? Percent(_cpuUse.All) : "-", _cpuUse.Known ? $"main {Percent(_cpuUse.Main)}" : string.Empty, CpuTooltip(), false),
                ("Passes", _snapshot.Passes.Count.ToString(CultureInfo.InvariantCulture), stats.RecordChunks > 1
                    ? $"{_snapshot.CulledPasses} culled, {stats.RecordChunks} chunks" : $"{_snapshot.CulledPasses} culled",
                    "Passes the main window ran; culled passes wrote nothing anyone read. "
                    + $"Recorded in {stats.RecordChunks} command list(s) on {stats.RecordThreads} thread(s), {stats.EncodedPasses} main-thread pass(es) encoded, "
                    + $"{stats.RecordMs:F2} ms", false),
                ("Draw calls", stats.Size == 0 ? "-" : stats.DrawCalls.ToString(CultureInfo.InvariantCulture), $"{stats.DrawInstances} meshes",
                    "Mesh draw calls of every view (scene, shadow, material and object draws) and the meshes they drew: draws that share "
                    + "pipeline, material and mesh become one instanced draw", false),
                ("Culled", stats.Size == 0 ? "-" : stats.Culled.ToString("N0", CultureInfo.InvariantCulture), stats.GpuCulledLists == 0 ? "CPU"
                    : string.Create(CultureInfo.InvariantCulture, $"GPU, {stats.Occluded:N0} hidden"),
                    "Meshes the scene and material draws of every view skipped because they are off screen or hidden behind others"
                    + (stats.GpuCulledLists == 0 ? ". " : $" ({stats.Culled - (long)stats.Occluded:N0} off screen, {stats.Occluded:N0} hidden). ")
                    + "Long draw lists are culled on the GPU "
                    + $"({stats.GpuCulledLists} this frame, {stats.GpuTested:N0} meshes tested) and their counts arrive a few frames late; short ones on the CPU", false),
                ("Triangles", stats.MeshletTriangles == 0 ? "-" : Count(stats.MeshletTrianglesDrawn), stats.MeshletTriangles == 0 ? "no meshlets"
                    : $"of {Count(stats.MeshletTriangles)} in view",
                    "Triangles drawn of the detailed meshes that are drawn by meshlet, in clusters that are culled one by one"
                    + (stats.MeshletTriangles == 0 ? ". None are now: a view needs millions of triangles of such meshes in sight for it to be faster"
                        : string.Create(CultureInfo.InvariantCulture, $". The meshes in view have {stats.MeshletTriangles:N0} triangles, {stats.MeshletTrianglesDrawn:N0} were drawn; the counts arrive a few frames late")), false),
                ("Light shadows", stats.LightShadowSize == 0 ? stats.Size == 0 ? "-" : "Off" : Plural(stats.LightShadowTiles, "tile"),
                    stats.LightShadowSize == 0 ? string.Empty : $"{stats.LightShadowTilesDrawn} drawn", LightShadowTooltip(stats) + SunShadowTooltip(stats), false),
                ("Pipelines", stats.Size == 0 ? "-" : variants.ToString(CultureInfo.InvariantCulture), pipelineDetail, pipelineTooltip, overBudget),
                ("Transient VRAM", $"{_snapshot.PlacedBytes / MB:F1} MB", $"of {_snapshot.TransientBytes / MB:F1} MB unaliased",
                    $"Transient textures placed in aliasing heaps ({_snapshot.HeapBytes / MB:F1} MB of heaps) against their size one by one", false),
                ("Graph cache", total == 0 ? "-" : $"{100.0 * hits / total:F0}%", $"{stats.CacheHits} hits, {stats.CachedGraphs} cached",
                    $"Compiles reused from the main window's graph cache ({stats.CacheMisses} misses)", false),
                ("Render textures", $"{stats.RenderTargetBytes / MB:F1} MB", $"{stats.RenderTargets} rendered, {stats.RenderTargetsSkipped} skipped",
                    "Colour targets of every render texture", false),
            };
            const int CpuTile = 2;
            const float CpuTileSize = 1.5f;
            float tileUnit = (width - 8.0f) / (tiles.Length - 1 + CpuTileSize);
            float nextX = 4.0f;
            for (int i = 0; i < tiles.Length; ++i)
            {
                float tileWidth = i == CpuTile ? tileUnit * CpuTileSize : tileUnit;
                float up = i == CpuTile ? 3.0f : 0.0f;
                Rect rect = Rect.FromXYWH(nextX + 2.0f, 4.0f, tileWidth - 4.0f, StatsHeight - 8.0f);
                nextX += tileWidth;
                Gui.HitArea("##stat" + i, rect);
                Gui.Tooltip(tiles[i].Tooltip);
                draw.RectFilled(rect, Style.Color(StyleColor.HeaderBg), 4.0f);
                draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 3.0f - up), Style.Color(StyleColor.TextDim), Fit(tiles[i].Label, rect.Width - 16.0f));
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 19.0f - up * 1.7f), Style.Color(tiles[i].Warn ? StyleColor.IconWarning : StyleColor.Text), tiles[i].Value);
                float valueWidth;
                using (Gui.Font(FontStyle.Bold))
                    valueWidth = Gui.MeasureText(tiles[i].Value).x;
                draw.Text(new Vector2(rect.min.x + 14.0f + valueWidth, rect.min.y + 19.0f - up * 1.7f), Style.Color(i == CpuTile && _cpuUse.MainIsLimit ? StyleColor.IconWarning : StyleColor.TextDim),
                    Fit(tiles[i].Detail, rect.Width - valueWidth - 22.0f));
                if (i == CpuTile)
                    DrawCpuBars(draw, rect);
            }
        }

        private static string Percent(double part) => Math.Round(part * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%";

        private string CpuTooltip()
        {
            const string About = "How much of the processor the whole editor uses, your game included, over the last second.\nWaiting doesn't count";
            return !_cpuUse.Known ? About : string.Create(CultureInfo.InvariantCulture,
                $"{About}.\n\nUpper bar, all {CpuUse.Threads} threads: {Percent(_cpuUse.All)}, as much as {_cpuUse.All * CpuUse.Threads:0.0} full threads. The mark is one full thread, {Percent(1.0 / CpuUse.Threads)}\nLower bar, the main thread: {Percent(_cpuUse.Main)}\n\n{_cpuUse.Meaning}");
        }

        // All threads above, with a mark where one full thread would be, and the main thread below.
        private void DrawCpuBars(Painter draw, Rect rect)
        {
            const float Height = 3.0f;
            float left = rect.min.x + 8.0f;
            float length = MathF.Max(rect.Width - 16.0f, 1.0f);
            float upper = rect.max.y - 9.0f;
            float lower = rect.max.y - 4.0f;
            Color32 empty = new(0, 0, 0, 90);
            draw.RectFilled(Rect.FromXYWH(left, upper, length, Height), empty);
            draw.RectFilled(Rect.FromXYWH(left, lower, length, Height), empty);
            draw.RectFilled(Rect.FromXYWH(left, upper, length * (float)_cpuUse.All, Height), Style.Color(StyleColor.Accent));
            draw.RectFilled(Rect.FromXYWH(left, lower, length * (float)_cpuUse.Main, Height), Style.Color(_cpuUse.MainIsLimit ? StyleColor.IconWarning : StyleColor.TextDim));
            draw.RectFilled(Rect.FromXYWH(left + length / CpuUse.Threads, upper - 1.0f, 1.0f, Height + 2.0f), Style.Color(StyleColor.Text));
        }

        private static string Plural(uint count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

        private static string SunShadowTooltip(in RenderStats stats)
        {
            if (stats.SunShadowCascades == 0)
                return string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"\n\nThe sun has {Plural(stats.SunShadowCascades, "cascade")} in the views drawn now, {stats.SunShadowCascadesDrawn} of them drawn this frame ({stats.SunShadowTexelsDrawn / 1000.0:N0} thousand texels), {stats.SunShadowBytes / (1024.0 * 1024.0):F0} MB");
        }

        private static string LightShadowTooltip(in RenderStats stats)
        {
            const string About = "Shadow maps of point and spot lights.\nA spot light takes one tile, a point light six, or two with Dual Paraboloid.\nA tile is only drawn again when something in it changes";
            if (stats.LightShadowSize == 0)
                return About + ".\nThey are turned off (Project Settings > Rendering > Light Shadow Atlas)";
            if (stats.LightShadowTiles == 0)
                return About + ".\nNo light casts now";
            double used = 100.0 * stats.LightShadowTexels / ((double)stats.LightShadowSize * stats.LightShadowSize);
            return string.Create(CultureInfo.InvariantCulture, $"{About}.\n{Plural(stats.LightShadowLights, "light")} cast now, {stats.LightShadowTilesDrawn} of {stats.LightShadowTiles} tiles drawn this frame.\n{used:F0}% of the {stats.LightShadowSize} x {stats.LightShadowSize} atlas in use, {stats.LightShadowBytes / (1024.0 * 1024.0):F0} MB");
        }

        private static string Count(ulong value) => value < 10_000 ? value.ToString("N0", CultureInfo.InvariantCulture)
            : value < 1_000_000 ? string.Create(CultureInfo.InvariantCulture, $"{value / 1e3:F0} K") : string.Create(CultureInfo.InvariantCulture, $"{value / 1e6:F2} M");

        private void UpdateFrameRate(ulong frame)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_rateTicks == 0 || frame < _rateFrame)
            {
                _rateTicks = now;
                _rateFrame = frame;
                return;
            }
            double seconds = (double)(now - _rateTicks) / System.Diagnostics.Stopwatch.Frequency;
            if (seconds < 0.5)
                return;
            _framesPerSecond = (float)((frame - _rateFrame) / seconds);
            _rateTicks = now;
            _rateFrame = frame;
        }

        // ------------------------------------------------------------
        // Pass list
        // ------------------------------------------------------------
        private void DrawPassList(Vector2 size)
        {
            _passList.Count = _rows.Count;
            _passList.RowHeight = RowHeight;
            _passList.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##frame_passes", ref _passList, size);
            if (!list.IsOpen)
                return;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            Color32 engine = EngineColor;
            Color32 feature = FeatureColor;
            for (int i = _passList.First; i < _passList.Last && i < _rows.Count; ++i)
            {
                Row row = _rows[i];
                using ListRowScope scope = Gui.ListRow(i, false);
                Painter draw = scope.Draw;
                if (row.Kind == RowKind.Header)
                {
                    Section section = _sections.First(s => s.Key == row.Key);
                    bool folded = _folded.Contains(row.Key);
                    if (scope.Clicked)
                        Toggle(row.Key);
                    DrawSectionHeader(draw, width, textY, section.Title, folded,
                        $"{section.Passes.Count} {(section.Passes.Count == 1 ? "pass" : "passes")}{(_snapshot.Timed ? " · " + Ms(section.Ms) : string.Empty)}");
                    continue;
                }

                FramePass pass = _snapshot.Passes[row.Pass];
                bool selected = _selected == KeyOf(pass);
                if (scope.Clicked)
                    _selected = KeyOf(pass);
                Rect full = Rect.FromXYWH(0.0f, 0.0f, width, RowHeight);
                if (selected)
                    draw.RectFilled(full, WithAlpha(Style.Color(StyleColor.Selection), 150));
                else if (i % 2 == 1)
                    draw.RectFilled(full, new Color32(255, 255, 255, StripeAlpha));
                if (selected)
                    EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                Color32 color = pass.IsFeature ? feature : engine;
                draw.CircleFilled(new Vector2(18.0f, RowHeight * 0.5f), 3.5f, color);

                float msWidth = 58.0f;
                float barRight = width - msWidth - 6.0f;
                float barLeft = MathF.Max(barRight - MathF.Max(width * 0.28f, 60.0f), 140.0f);
                float nameRight = barLeft - 8.0f;
                Color32 text = Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text);
                string name = pass.ShortName;
                draw.Text(new Vector2(28.0f, textY), text, Fit(name, nameRight - 28.0f));
                float nameWidth = Gui.MeasureText(name).x;
                if (28.0f + nameWidth + 16.0f < nameRight && pass.Feature.Length > 0 && pass.Feature != name)
                    draw.Text(new Vector2(28.0f + nameWidth + 10.0f, textY), Style.Color(StyleColor.TextDim), Fit(pass.Feature, nameRight - 38.0f - nameWidth));

                if (barRight > barLeft + 8.0f)
                {
                    draw.RectFilled(Rect.FromXYWH(barLeft, 7.0f, barRight - barLeft, RowHeight - 14.0f), new Color32(255, 255, 255, 10), 2.0f);
                    if (pass.Timed && _maxPassMs > 0.0f)
                        draw.RectFilled(Rect.FromXYWH(barLeft, 7.0f, MathF.Max((barRight - barLeft) * pass.GpuMs / _maxPassMs, 2.0f), RowHeight - 14.0f), color, 2.0f);
                }
                string ms = pass.Timed ? Ms(pass.GpuMs) : "-";
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(width - 6.0f - Gui.MeasureText(ms).x, textY), Style.Color(StyleColor.TextDim), ms);
            }
        }

        internal static void DrawSectionHeader(Painter draw, float width, float textY, string title, bool folded, string summary)
        {
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Style.Color(StyleColor.HeaderBg));
            Vector2 c = new(11.0f, RowHeight * 0.5f);
            Color32 arrow = Style.Color(StyleColor.Icon);
            if (folded)
                draw.TriangleFilled(new Vector2(c.x - 2.5f, c.y - 4.0f), new Vector2(c.x + 3.0f, c.y), new Vector2(c.x - 2.5f, c.y + 4.0f), arrow);
            else
                draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y - 2.5f), new Vector2(c.x + 4.0f, c.y - 2.5f), new Vector2(c.x, c.y + 3.0f), arrow);
            float summaryWidth = Gui.MeasureText(summary).x;
            draw.Text(new Vector2(width - 8.0f - summaryWidth, textY), Style.Color(StyleColor.TextDim), summary);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(22.0f, textY), Style.Color(StyleColor.Text), Fit(title, width - summaryWidth - 40.0f));
        }

        // ------------------------------------------------------------
        // Detail
        // ------------------------------------------------------------
        private void DrawDetail(Vector2 size)
        {
            using var area = Gui.ScrollArea("##frame_detail", size, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-DetailPadding, -DetailPadding), new Vector2(avail.x + DetailPadding, MathF.Max(avail.y, size.y) + DetailPadding)),
                Style.Color(StyleColor.ToolbarBg));
            FramePass? pass = SelectedPass;
            if (pass is null)
            {
                Gui.Label("Select a pass to see its details.");
                return;
            }

            var lines = new List<(string Label, string Value)>
            {
                ("Owner", pass.IsFeature ? $"{pass.Feature} (render feature{(pass.Owner != 0 ? $", module {pass.Owner}" : string.Empty)})" : pass.Feature.Length > 0 ? $"{pass.Feature} (base pipeline)" : "Renderer"),
                ("Type", $"{pass.Kind} on the direct queue"),
                ("Group", pass.Group.Length > 0 ? GroupTitle(pass.Group) : "Frame"),
                ("GPU", pass.Timed ? Ms(pass.GpuMs) : "no timestamps"),
            };
            if (_history.TryGetValue(KeyOf(pass), out History? history) && history.Count > 0)
                lines.Add(("Average", $"{Ms(history.Average)}, max {Ms(history.Max)} over {history.Count} frames"));
            lines.Add(("Barriers", pass.Barriers.ToString(CultureInfo.InvariantCulture)));
            List<FrameAccess> accesses = _snapshot.AccessesOf(pass).ToList();
            string reads = string.Join(", ", accesses.Where(a => !a.Write && a.Resource < _snapshot.Resources.Count)
                .Select(a => $"{_snapshot.Resources[a.Resource].Name} ({FrameSnapshot.AccessName(_snapshot.Resources[a.Resource], a.Access)})"));
            string writes = string.Join(", ", accesses.Where(a => a.Write && a.Resource < _snapshot.Resources.Count)
                .Select(a => $"{_snapshot.Resources[a.Resource].Name} ({FrameSnapshot.AccessName(_snapshot.Resources[a.Resource], a.Access)})"));
            lines.Add(("Reads", reads.Length > 0 ? reads : "nothing"));
            lines.Add(("Writes", writes.Length > 0 ? writes : "nothing"));

            float width = MathF.Max(avail.x, 80.0f);
            float labelWidth = 72.0f;
            var wrapped = new List<(string Label, string Value)>();
            foreach (var (label, value) in lines)
            {
                List<string> parts = Wrap(value, width - labelWidth - 4.0f);
                for (int i = 0; i < parts.Count; ++i)
                    wrapped.Add((i == 0 ? label : string.Empty, parts[i]));
            }
            using (var canvas = Gui.Canvas("##frame_detail_body", new Vector2(width, 28.0f + wrapped.Count * DetailLine)))
            {
                Painter draw = canvas.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 24.0f), Style.Color(StyleColor.PanelHeaderBg), 4.0f);
                draw.CircleFilled(new Vector2(12.0f, 12.0f), 4.0f, pass.IsFeature ? FeatureColor : EngineColor);
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(24.0f, (24.0f - Gui.MeasureText("A").y) * 0.5f), Style.Color(StyleColor.Text), Fit(pass.Name, width - 30.0f));
                float y = 28.0f;
                foreach (var (label, value) in wrapped)
                {
                    draw.Text(new Vector2(4.0f, y), Style.Color(StyleColor.TextDim), label);
                    draw.Text(new Vector2(labelWidth, y), Style.Color(StyleColor.Text), value);
                    y += DetailLine;
                }
            }
            Gui.Space(4.0f);
            using (Gui.Disabled(!pass.IsFeature))
            {
                using (Gui.Horizontal())
                {
                    if (Gui.Button("Show in Pipeline Editor"))
                        ShowInPipelineEditor(pass, false);
                    Gui.Tooltip(pass.IsFeature ? "Open the pipeline and select this render feature" : "Only render feature passes have a Pipeline Editor row");
                    if (Gui.Button("Stage Preview"))
                        ShowInPipelineEditor(pass, true);
                    Gui.Tooltip(pass.IsFeature ? "Open the pipeline with its preview stopped before this render feature" : "Only render feature passes have a stage preview");
                }
            }
        }

        private void ShowInPipelineEditor(FramePass pass, bool stage)
        {
            string guid = Filter == ViewFilter.Game ? PipelineRuntime.GamePipeline : PipelineRuntime.ScenePipeline;
            string? path = guid.Length > 0 ? ProjectService.Assets?.PathOf(guid) : null;
            if (path is null)
            {
                Debug.LogWarning("[Frame] no pipeline asset to show: the project assigns none in Project Settings > Rendering");
                return;
            }
            PipelineEditorPanel panel = PipelineEditorPanel.Open(path);
            PipelineEditorView view = panel.View;
            PipelineToolDriver? driver = panel.Driver;
            string? key = driver?.Draft.Features.FirstOrDefault(f => PipelineRuntime.HandleOf(driver.Guid, f.Id) == pass.FeatureId)?.Id;
            view.Selected = key is not null ? "f:" + key : "x:" + pass.FeatureId.ToString(CultureInfo.InvariantCulture);
            if (stage)
            {
                view.PreviewOpen = true;
                view.StagePreview = true;
                view.StageAfter = false;
            }
            Debug.Log($"[Debug] Frame panel: {(stage ? "stage preview before" : "showing")} {pass.Feature} in the Pipeline Editor ({path}, {view.Selected})");
        }

        // ------------------------------------------------------------
        // Graph
        // ------------------------------------------------------------
        private const float GraphNodeWidth = 150.0f;
        private const float GraphNodeHeight = 36.0f;
        private const float GraphGapX = 56.0f;
        private const float GraphGapY = 16.0f;
        private const float GraphCorner = 5.0f;
        private const float GraphPadding = 10.0f;
        private const float GraphLabelWidth = 130.0f;
        private const float GraphScrollbar = 10.0f;
        private const float GraphTrack = 10.0f;
        private const float GraphPortSpacing = 20.0f;
        private static readonly Color32 GraphOutColor = new(92, 200, 168, 255);
        private static readonly Color32[] GraphTints = { new(170, 176, 190, 255), new(201, 173, 134, 255), new(143, 191, 174, 255), new(185, 162, 207, 255) };

        public FrameGraph CurrentGraph()
        {
            var built = (_snapshot.Frame, Filter, GraphFeatures, _foldVersion);
            if (_graph is null || _graphBuilt != built)
            {
                _graph = FrameGraph.Build(_snapshot, _sections.SelectMany(s => s.Passes).ToList(), GraphFeatures);
                _graphGeometry = BuildGeometry(_graph);
                _graphBuilt = built;
            }
            return _graph;
        }

        private void DrawGraph(Vector2 size)
        {
            FrameGraph graph = CurrentGraph();
            GraphGeometry geometry = _graphGeometry!;
            Vector2 areaSize = new(MathF.Max(size.x, 60.0f), MathF.Max(size.y, 40.0f));
            float contentWidth = GraphLabelWidth + GraphPadding * 2.0f + graph.Layers * (GraphNodeWidth + GraphGapX) - GraphGapX + GraphPadding;
            float contentHeight = geometry.Height;
            bool barY = contentHeight > areaSize.y;
            bool barX = contentWidth > areaSize.x - (barY ? GraphScrollbar : 0.0f);
            barY = contentHeight > areaSize.y - (barX ? GraphScrollbar : 0.0f);
            Vector2 view = new(areaSize.x - (barY ? GraphScrollbar : 0.0f), areaSize.y - (barX ? GraphScrollbar : 0.0f));

            using var area = Gui.ScrollArea("##frame_graph_scroll", areaSize, ScrollAreaFlags.Horizontal);
            if (!area.IsOpen)
                return;
            Vector2 scroll = Gui.Scroll;
            using var canvas = Gui.Canvas("##frame_graph_canvas", new Vector2(MathF.Max(contentWidth, view.x), MathF.Max(contentHeight, view.y)));
            Painter draw = canvas.Draw;
            float left = scroll.x + GraphLabelWidth;
            bool Visible(Rect rect) => rect.max.x >= left && rect.min.x <= scroll.x + view.x && rect.max.y >= scroll.y && rect.min.y <= scroll.y + view.y;

            Vector2 mouse = Gui.MousePosition;
            bool mouseIn = mouse.x >= left && mouse.x <= scroll.x + view.x && mouse.y >= scroll.y && mouse.y <= scroll.y + view.y;
            int hoverNode = -1;
            int hoverEdge = -1;
            if (mouseIn && !_graphDragging)
            {
                hoverNode = graph.Nodes.FindIndex(n => geometry.NodeRect(n).Contains(mouse));
                if (hoverNode < 0 && (canvas.Interaction & Result.Hovered) != 0)
                    hoverEdge = geometry.EdgeAt(mouse, 5.0f);
            }
            if (hoverNode < 0 && hoverEdge < 0 && _testHover is { } test)
            {
                string[] ends = test.Split('>');
                int Find(string part) => graph.Nodes.FindIndex(n => n.Label.Contains(part, StringComparison.OrdinalIgnoreCase));
                if (ends.Length == 1)
                    hoverNode = Find(ends[0]);
                else
                    hoverEdge = graph.Edges.FindIndex(e => graph.Nodes[e.From].Label.Contains(ends[0], StringComparison.OrdinalIgnoreCase)
                        && graph.Nodes[e.To].Label.Contains(ends[1], StringComparison.OrdinalIgnoreCase));
            }
            if (hoverEdge >= 0)
            {
                FrameGraph.Edge edge = graph.Edges[hoverEdge];
                FrameGraph.Node from = graph.Nodes[edge.From];
                FrameGraph.Node to = graph.Nodes[edge.To];
                string Where(FrameGraph.Node node) => node.Group.Length > 0 ? $"{node.Label} ({GroupTitle(node.Group)})" : node.Label;
                Gui.Tooltip($"{Where(from)} -> {Where(to)}" + (edge.Resources.Length > 0 ? $": {edge.Resources}" : string.Empty));
            }
            else if (barX || barY)
            {
                Gui.Tooltip("Drag to pan the graph; the wheel scrolls it (Shift+wheel sideways)");
            }

            Vector2 steady = new(mouse.x - scroll.x, mouse.y - scroll.y);
            if ((canvas.Interaction & Result.Active) != 0)
            {
                if (_graphDragging)
                    Gui.Scroll = new Vector2(scroll.x - (steady.x - _graphMouse.x), scroll.y - (steady.y - _graphMouse.y));
                _graphDragging = true;
            }
            else
            {
                _graphDragging = false;
            }
            _graphMouse = steady;

            FramePass? selectedPass = SelectedPass;
            int selectedIndex = selectedPass is null ? -1 : _snapshot.Passes.IndexOf(selectedPass);
            int selected = graph.Nodes.FindIndex(n => n.Passes.Contains(selectedIndex));
            if (selectedIndex != _graphFocus)
            {
                _graphFocus = selectedIndex;
                if (selected >= 0 && !_graphClicked)
                {
                    Rect target = geometry.NodeRect(graph.Nodes[selected]);
                    Vector2 next = scroll;
                    if (target.min.x < scroll.x + GraphLabelWidth + GraphPadding || target.max.x > scroll.x + view.x - GraphPadding)
                        next.x = (target.min.x + target.max.x - GraphLabelWidth - view.x) * 0.5f;
                    if (target.min.y < scroll.y || target.max.y > scroll.y + view.y)
                        next.y = (target.min.y + target.max.y - view.y) * 0.5f;
                    Gui.Scroll = next;
                }
                _graphClicked = false;
            }

            for (int i = 0; i < graph.Nodes.Count; ++i)
            {
                FrameGraph.Node node = graph.Nodes[i];
                Rect rect = geometry.NodeRect(node);
                if (!Visible(rect))
                    continue;
                if (Gui.HitArea("##graph_node_" + node.Key, new Rect(new Vector2(MathF.Max(rect.min.x, left), rect.min.y), rect.max)).Clicked())
                {
                    _graphClicked = true;
                    Select(_snapshot.Passes[node.Passes[0]]);
                }
                Gui.Tooltip(node.Passes.Count > 1
                    ? $"{node.Label}: {node.Passes.Count} passes ({string.Join(", ", node.Passes.Select(p => _snapshot.Passes[p].ShortName))})"
                    : _snapshot.Passes[node.Passes[0]].Name);
            }

            draw.RectFilled(Rect.FromXYWH(scroll.x, scroll.y, view.x, view.y), new Color32(22, 23, 27, 255));
            var bands = graph.Nodes.GroupBy(n => n.Group).Select(g => (Group: g.Key, Nodes: g.ToList(),
                Top: geometry.RowTop[g.Min(n => n.Row)] - geometry.GapHeight[g.Min(n => n.Row)] * 0.5f,
                Bottom: geometry.RowTop[g.Max(n => n.Row)] + GraphNodeHeight + geometry.GapHeight[g.Max(n => n.Row) + 1] * 0.5f)).ToList();
            for (int b = 0; b < bands.Count; ++b)
            {
                if ((b & 1) == 1)
                    draw.RectFilled(Rect.FromXYWH(scroll.x, bands[b].Top, view.x, bands[b].Bottom - bands[b].Top), new Color32(255, 255, 255, 8));
                draw.Line(new Vector2(scroll.x, bands[b].Top), new Vector2(scroll.x + view.x, bands[b].Top), new Color32(255, 255, 255, 18), 1.0f);
            }

            var upstream = new HashSet<int>();
            var ancestors = new HashSet<int>();
            if (selected >= 0)
            {
                var pending = new Stack<int>();
                pending.Push(selected);
                while (pending.Count > 0)
                {
                    int node = pending.Pop();
                    for (int e = 0; e < graph.Edges.Count; ++e)
                    {
                        if (graph.Edges[e].To != node || !upstream.Add(e))
                            continue;
                        if (ancestors.Add(graph.Edges[e].From))
                            pending.Push(graph.Edges[e].From);
                    }
                }
            }
            var hotEdges = new HashSet<int>();
            var hotNodes = new HashSet<int>();
            for (int e = 0; e < graph.Edges.Count; ++e)
            {
                FrameGraph.Edge edge = graph.Edges[e];
                if (e == hoverEdge || edge.From == hoverNode || edge.To == hoverNode)
                {
                    hotEdges.Add(e);
                    hotNodes.Add(edge.From);
                    hotNodes.Add(edge.To);
                }
            }
            if (hoverNode >= 0)
                hotNodes.Add(hoverNode);
            int Emphasis(int e) => hotEdges.Contains(e) ? 4 : selected < 0 ? 1 : upstream.Contains(e) ? 2 : graph.Edges[e].From == selected ? 3 : 0;

            draw.PushClip(Rect.FromXYWH(left, scroll.y, view.x - GraphLabelWidth, view.y));
            Color32 accent = Style.Color(StyleColor.Accent);
            for (int level = 0; level <= 4; ++level)
            {
                for (int e = 0; e < graph.Edges.Count; ++e)
                {
                    if (Emphasis(e) != level)
                        continue;
                    bool merge = geometry.Merge[e];
                    Color32 tint = GraphTints[geometry.Tint[e] % GraphTints.Length];
                    Color32 color = level switch
                    {
                        4 when hoverNode < 0 => new Color32(255, 255, 255, 255),
                        4 => graph.Edges[e].From == hoverNode ? GraphOutColor : accent,
                        3 => GraphOutColor,
                        2 => accent,
                        1 => WithAlpha(tint, merge ? (byte)170 : (byte)200),
                        _ => WithAlpha(tint, 45),
                    };
                    float thickness = level == 4 ? 2.5f : level >= 2 ? 2.0f : merge ? 1.3f : 1.5f;
                    List<Vector2> points = geometry.Paths[e];
                    if (merge)
                        DashedPolyline(draw, points, color, thickness);
                    else
                        draw.Polyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(points), color, false, thickness);
                    Vector2 end = points[^1];
                    Vector2 before = points[^2];
                    float length = MathF.Max(MathF.Abs(end.x - before.x) + MathF.Abs(end.y - before.y), 0.001f);
                    Vector2 d = new((end.x - before.x) / length, (end.y - before.y) / length);
                    Vector2 tip = new(end.x + d.x, end.y + d.y);
                    draw.TriangleFilled(tip, new Vector2(tip.x - d.x * 7.0f - d.y * 4.0f, tip.y - d.y * 7.0f + d.x * 4.0f),
                        new Vector2(tip.x - d.x * 7.0f + d.y * 4.0f, tip.y - d.y * 7.0f - d.x * 4.0f), color);
                }
            }

            float lineHeight = Gui.MeasureText("A").y;
            for (int i = 0; i < graph.Nodes.Count; ++i)
            {
                FrameGraph.Node node = graph.Nodes[i];
                Rect rect = geometry.NodeRect(node);
                if (!Visible(rect))
                    continue;
                bool related = selected < 0 || i == selected || ancestors.Contains(i) || hotNodes.Contains(i) || graph.Edges.Any(e => e.From == selected && e.To == i);
                Color32 color = node.IsFeature ? FeatureColor : EngineColor;
                draw.RectFilled(rect, new Color32(28, 30, 35, 255), 4.0f);
                draw.RectFilled(rect, WithAlpha(color, i == hoverNode ? (byte)90 : related ? (byte)60 : (byte)30), 4.0f);
                draw.PushClip(Rect.FromXYWH(rect.min.x, rect.min.y, 3.0f, rect.Height));
                draw.RectFilled(rect, related ? color : WithAlpha(color, 110), 4.0f);
                draw.PopClip();
                if (i == hoverNode)
                    draw.Rect(rect, new Color32(255, 255, 255, 255), 4.0f, 2.0f);
                else if (hotNodes.Contains(i))
                    draw.Rect(rect, new Color32(214, 218, 226, 230), 4.0f, 1.5f);
                else if (i == selected)
                {
                    draw.Rect(rect, accent, 4.0f, 2.0f);
                }
                else if (ancestors.Contains(i))
                {
                    draw.Rect(rect, WithAlpha(accent, 170), 4.0f, 1.5f);
                }
                draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 3.0f), Style.Color(related ? StyleColor.Text : StyleColor.TextDim), Fit(node.Label, GraphNodeWidth - 12.0f));
                string kind = node.IsFeature ? "Feature" : "Base";
                if (GraphFeatures && node.Passes.Count > 1)
                    kind += $" · {node.Passes.Count} passes";
                string detail = kind + (node.Timed ? " · " + Ms(node.GpuMs) : string.Empty);
                draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 5.0f + lineHeight), Style.Color(StyleColor.TextDim), Fit(detail, GraphNodeWidth - 12.0f));
            }
            draw.PopClip();

            draw.RectFilled(Rect.FromXYWH(scroll.x, scroll.y, GraphLabelWidth - 4.0f, view.y), new Color32(22, 23, 27, 255));
            for (int b = 0; b < bands.Count; ++b)
            {
                if ((b & 1) == 1)
                    draw.RectFilled(Rect.FromXYWH(scroll.x, bands[b].Top, GraphLabelWidth - 4.0f, bands[b].Bottom - bands[b].Top), new Color32(255, 255, 255, 8));
                string title = bands[b].Group.Length > 0 ? GroupTitle(bands[b].Group) : "Frame";
                draw.Text(new Vector2(scroll.x + 8.0f, bands[b].Top + 8.0f), Style.Color(StyleColor.Text), Fit(title, GraphLabelWidth - 14.0f));
                float bandMs = bands[b].Nodes.Where(n => n.Timed).Sum(n => n.GpuMs);
                draw.Text(new Vector2(scroll.x + 8.0f, bands[b].Top + 10.0f + lineHeight), Style.Color(StyleColor.TextDim),
                    Fit($"{bands[b].Nodes.Count} {(GraphFeatures ? "features" : "passes")} · {Ms(bandMs)}", GraphLabelWidth - 14.0f));
            }
            draw.Line(new Vector2(scroll.x + GraphLabelWidth - 4.0f, scroll.y), new Vector2(scroll.x + GraphLabelWidth - 4.0f, scroll.y + view.y), new Color32(255, 255, 255, 24), 1.0f);
        }

        // The drawn shape of a FrameGraph: row positions (the gap above each row grows to fit the merge runs that use it),
        // edge routes and a tint per edge so that crossing edges differ.
        private sealed class GraphGeometry
        {
            public float[] RowTop = Array.Empty<float>();
            public float[] GapHeight = Array.Empty<float>();
            public float Height;
            public readonly List<List<Vector2>> Paths = new();
            public bool[] Merge = Array.Empty<bool>();
            public int[] Tint = Array.Empty<int>();

            public Rect NodeRect(FrameGraph.Node node) => Rect.FromXYWH(ColumnX(node.Layer), RowTop[node.Row], GraphNodeWidth, GraphNodeHeight);

            public float GapCenter(int gap) => (gap < RowTop.Length ? RowTop[gap] : Height) - GapHeight[gap] * 0.5f;

            public int EdgeAt(Vector2 point, float reach)
            {
                int best = -1;
                float bestDistance = reach;
                for (int e = 0; e < Paths.Count; ++e)
                {
                    List<Vector2> path = Paths[e];
                    for (int i = 1; i < path.Count; ++i)
                    {
                        float distance = SegmentDistance(point, path[i - 1], path[i]);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            best = e;
                        }
                    }
                }
                return best;
            }
        }

        private static float ColumnX(int layer) => GraphLabelWidth + GraphPadding + layer * (GraphNodeWidth + GraphGapX);

        private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            float dx = b.x - a.x;
            float dy = b.y - a.y;
            float lengthSq = dx * dx + dy * dy;
            float t = lengthSq <= 0.0001f ? 0.0f : Math.Clamp(((p.x - a.x) * dx + (p.y - a.y) * dy) / lengthSq, 0.0f, 1.0f);
            float x = a.x + dx * t - p.x;
            float y = a.y + dy * t - p.y;
            return MathF.Sqrt(x * x + y * y);
        }

        // Chain edges are straight lines through the node centres. Every other edge is a merge: it leaves its source from
        // the top or bottom, runs along the gap between rows (and down the channel left of the target's column when the
        // gaps differ) and enters the target from the top or bottom, so the chain keeps the sides; a merge along one row
        // goes over the nodes between. Runs sharing a gap or a channel get their own tracks, GraphTrack apart.
        private static GraphGeometry BuildGeometry(FrameGraph graph)
        {
            var geometry = new GraphGeometry();
            int count = graph.Edges.Count;
            FrameGraph.Node From(int e) => graph.Nodes[graph.Edges[e].From];
            FrameGraph.Node To(int e) => graph.Nodes[graph.Edges[e].To];
            geometry.Merge = Enumerable.Range(0, count).Select(e => !graph.IsChain(graph.Edges[e])).ToArray();
            List<int> merges = Enumerable.Range(0, count).Where(e => geometry.Merge[e]).ToList();

            var exitX = new float[count];
            var entryX = new float[count];
            for (int n = 0; n < graph.Nodes.Count; ++n)
            {
                float center = ColumnX(graph.Nodes[n].Layer) + GraphNodeWidth * 0.5f;
                foreach (bool bottom in new[] { false, true })
                {
                    var ports = merges.Where(e => graph.Edges[e].From == n && (To(e).Row > From(e).Row) == bottom)
                        .Select(e => (Edge: e, Exit: true, Other: To(e)))
                        .Concat(merges.Where(e => graph.Edges[e].To == n && (To(e).Row >= From(e).Row) != bottom)
                            .Select(e => (Edge: e, Exit: false, Other: From(e))))
                        .OrderBy(p => p.Other.Layer).ThenBy(p => p.Exit).ThenBy(p => p.Other.Row).ToList();
                    for (int k = 0; k < ports.Count; ++k)
                    {
                        float x = center + (k - (ports.Count - 1) * 0.5f) * GraphPortSpacing;
                        if (ports[k].Exit)
                            exitX[ports[k].Edge] = x;
                        else
                            entryX[ports[k].Edge] = x;
                    }
                }
            }

            var sourceGap = new int[count];
            var targetGap = new int[count];
            var laneBase = new float[count];
            var spans = new List<(int Gap, float Low, float High, int Edge, int Part)>();
            var verticals = new List<(int Channel, int Low, int High, int Edge)>();
            foreach (int e in merges)
            {
                bool down = To(e).Row > From(e).Row;
                bool over = To(e).Row == From(e).Row;
                sourceGap[e] = down ? From(e).Row + 1 : From(e).Row;
                targetGap[e] = down || over ? To(e).Row : To(e).Row + 1;
                if (sourceGap[e] == targetGap[e])
                {
                    spans.Add((sourceGap[e], MathF.Min(exitX[e], entryX[e]), MathF.Max(exitX[e], entryX[e]), e, 0));
                    continue;
                }
                laneBase[e] = ColumnX(To(e).Layer) - GraphGapX * 0.5f;
                spans.Add((sourceGap[e], MathF.Min(exitX[e], laneBase[e]), MathF.Max(exitX[e], laneBase[e]), e, 0));
                spans.Add((targetGap[e], MathF.Min(laneBase[e], entryX[e]), MathF.Max(laneBase[e], entryX[e]), e, 1));
                verticals.Add((To(e).Layer, Math.Min(sourceGap[e], targetGap[e]), Math.Max(sourceGap[e], targetGap[e]), e));
            }

            var spanTrack = new Dictionary<(int Edge, int Part), int>();
            var gapTracks = new int[graph.Rows + 1];
            foreach (var gap in spans.GroupBy(s => s.Gap))
            {
                var ends = new List<float>();
                foreach (var span in gap.OrderBy(s => s.Low).ThenBy(s => s.High))
                {
                    int track = ends.FindIndex(end => end < span.Low - GraphPortSpacing * 2.0f);
                    if (track < 0)
                    {
                        track = ends.Count;
                        ends.Add(0.0f);
                    }
                    ends[track] = span.High;
                    spanTrack[(span.Edge, span.Part)] = track;
                }
                gapTracks[gap.Key] = ends.Count;
            }
            var laneTrack = new int[count];
            var channelTracks = new Dictionary<int, int>();
            foreach (var channel in verticals.GroupBy(v => v.Channel))
            {
                var ends = new List<int>();
                foreach (var vertical in channel.OrderBy(v => v.Low).ThenBy(v => v.High))
                {
                    int track = ends.FindIndex(end => end < vertical.Low);
                    if (track < 0)
                    {
                        track = ends.Count;
                        ends.Add(0);
                    }
                    ends[track] = vertical.High;
                    laneTrack[vertical.Edge] = track;
                }
                channelTracks[channel.Key] = ends.Count;
            }

            geometry.GapHeight = new float[graph.Rows + 1];
            geometry.RowTop = new float[graph.Rows];
            float cursor = 0.0f;
            for (int gap = 0; gap <= graph.Rows; ++gap)
            {
                float minimum = gap == 0 || gap == graph.Rows ? GraphPadding : GraphGapY;
                geometry.GapHeight[gap] = MathF.Max(minimum, gapTracks[gap] > 0 ? gapTracks[gap] * GraphTrack + 12.0f : 0.0f);
                cursor += geometry.GapHeight[gap];
                if (gap < graph.Rows)
                {
                    geometry.RowTop[gap] = cursor;
                    cursor += GraphNodeHeight;
                }
            }
            geometry.Height = cursor;
            float TrackY(int gap, int track) => geometry.GapCenter(gap) + (track - (gapTracks[gap] - 1) * 0.5f) * GraphTrack;

            var corners = new List<List<Vector2>>(count);
            for (int e = 0; e < count; ++e)
            {
                Rect source = geometry.NodeRect(From(e));
                Rect target = geometry.NodeRect(To(e));
                if (!geometry.Merge[e])
                {
                    float y = (source.min.y + source.max.y) * 0.5f;
                    corners.Add(new List<Vector2> { new(source.max.x, y), new(target.min.x - 2.0f, y) });
                    continue;
                }
                bool down = To(e).Row > From(e).Row;
                bool over = To(e).Row == From(e).Row;
                float startY = down ? source.max.y : source.min.y;
                float endY = down || over ? target.min.y - 2.0f : target.max.y + 2.0f;
                float first = TrackY(sourceGap[e], spanTrack[(e, 0)]);
                var points = new List<Vector2> { new(exitX[e], startY), new(exitX[e], first) };
                if (sourceGap[e] != targetGap[e])
                {
                    float lane = laneBase[e] + (laneTrack[e] - (channelTracks[To(e).Layer] - 1) * 0.5f) * GraphTrack;
                    float second = TrackY(targetGap[e], spanTrack[(e, 1)]);
                    points.Add(new Vector2(lane, first));
                    points.Add(new Vector2(lane, second));
                    points.Add(new Vector2(entryX[e], second));
                }
                else
                {
                    points.Add(new Vector2(entryX[e], first));
                }
                points.Add(new Vector2(entryX[e], endY));
                corners.Add(points);
            }

            geometry.Tint = new int[count];
            var used = new HashSet<int>();
            for (int e = 0; e < count; ++e)
            {
                used.Clear();
                for (int other = 0; other < e; ++other)
                    if (Crosses(corners[e], corners[other]))
                        used.Add(geometry.Tint[other]);
                int tint = 0;
                while (used.Contains(tint) && tint < GraphTints.Length - 1)
                    ++tint;
                geometry.Tint[e] = tint;
                geometry.Paths.Add(geometry.Merge[e] ? RoundCorners(corners[e]) : corners[e]);
            }
            return geometry;
        }

        private static bool Crosses(List<Vector2> a, List<Vector2> b)
        {
            for (int i = 1; i < a.Count; ++i)
            {
                for (int j = 1; j < b.Count; ++j)
                {
                    Vector2 p0 = a[i - 1], p1 = a[i], q0 = b[j - 1], q1 = b[j];
                    bool aFlat = MathF.Abs(p0.y - p1.y) < 0.5f && MathF.Abs(p0.x - p1.x) >= 0.5f;
                    bool aUpright = MathF.Abs(p0.x - p1.x) < 0.5f && MathF.Abs(p0.y - p1.y) >= 0.5f;
                    bool bFlat = MathF.Abs(q0.y - q1.y) < 0.5f && MathF.Abs(q0.x - q1.x) >= 0.5f;
                    bool bUpright = MathF.Abs(q0.x - q1.x) < 0.5f && MathF.Abs(q0.y - q1.y) >= 0.5f;
                    if (!((aFlat && bUpright) || (aUpright && bFlat)))
                        continue;
                    (Vector2 h0, Vector2 h1, Vector2 v0, Vector2 v1) = aFlat ? (p0, p1, q0, q1) : (q0, q1, p0, p1);
                    float x = v0.x;
                    float y = h0.y;
                    if (x > MathF.Min(h0.x, h1.x) + 1.0f && x < MathF.Max(h0.x, h1.x) - 1.0f && y > MathF.Min(v0.y, v1.y) + 1.0f && y < MathF.Max(v0.y, v1.y) - 1.0f)
                        return true;
                }
            }
            return false;
        }

        private static void DashedPolyline(Painter draw, List<Vector2> points, Color32 color, float thickness)
        {
            const float Dash = 5.0f;
            const float Gap = 3.0f;
            bool on = true;
            float remaining = Dash;
            for (int i = 1; i < points.Count; ++i)
            {
                Vector2 a = points[i - 1];
                Vector2 b = points[i];
                float length = MathF.Sqrt((b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y));
                float position = 0.0f;
                while (position < length)
                {
                    float step = MathF.Min(remaining, length - position);
                    if (on)
                    {
                        float t0 = position / length;
                        float t1 = (position + step) / length;
                        draw.Line(new Vector2(a.x + (b.x - a.x) * t0, a.y + (b.y - a.y) * t0), new Vector2(a.x + (b.x - a.x) * t1, a.y + (b.y - a.y) * t1), color, thickness);
                    }
                    position += step;
                    remaining -= step;
                    if (remaining <= 0.0f)
                    {
                        on = !on;
                        remaining = on ? Dash : Gap;
                    }
                }
            }
        }

        private static List<Vector2> RoundCorners(List<Vector2> corners)
        {
            var points = new List<Vector2> { corners[0] };
            for (int i = 1; i < corners.Count - 1; ++i)
            {
                Vector2 previous = corners[i - 1];
                Vector2 corner = corners[i];
                Vector2 next = corners[i + 1];
                float inLength = MathF.Abs(corner.x - previous.x) + MathF.Abs(corner.y - previous.y);
                float outLength = MathF.Abs(next.x - corner.x) + MathF.Abs(next.y - corner.y);
                if (inLength < 0.5f || outLength < 0.5f)
                    continue;
                float radius = MathF.Min(GraphCorner, MathF.Min(inLength, outLength) * 0.5f);
                Vector2 inDirection = new((corner.x - previous.x) / inLength, (corner.y - previous.y) / inLength);
                Vector2 outDirection = new((next.x - corner.x) / outLength, (next.y - corner.y) / outLength);
                Vector2 a = new(corner.x - inDirection.x * radius, corner.y - inDirection.y * radius);
                Vector2 b = new(corner.x + outDirection.x * radius, corner.y + outDirection.y * radius);
                for (int s = 0; s <= 4; ++s)
                {
                    float t = s / 4.0f;
                    float u = 1.0f - t;
                    points.Add(new Vector2(u * u * a.x + 2.0f * u * t * corner.x + t * t * b.x, u * u * a.y + 2.0f * u * t * corner.y + t * t * b.y));
                }
            }
            points.Add(corners[^1]);
            return points;
        }

        // Writes the graph of the passes shown as Graphviz DOT into <project>/Library/Debug (the temp folder without a
        // project) and returns the path.
        public string? ExportGraphviz()
        {
            if (_snapshot.Frame == 0)
                return null;
            FrameGraph graph = CurrentGraph();
            string folder = Path.Combine(ProjectService.Current?.Root ?? Path.GetTempPath(), "Library", "Debug");
            string path = Path.Combine(folder, $"FrameGraph-{Filter}-{(GraphFeatures ? "features" : "passes")}-{_snapshot.Frame}.dot");
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(path, graph.ToDot($"Frame {_snapshot.Frame} ({Filter})"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Frame] couldn't write {path}: {exception.Message}");
                return null;
            }
            Debug.Log($"[Frame] wrote the frame graph ({graph.Nodes.Count} nodes, {graph.Edges.Count} edges) to {path}");
            return path;
        }

        // ------------------------------------------------------------
        // Resource viewer
        // ------------------------------------------------------------
        private static readonly string[] ChannelNames = { "R", "G", "B", "A" };

        private void DrawInspector(Vector2 size)
        {
            using var area = Gui.ScrollArea("##frame_inspect", size, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-DetailPadding, -DetailPadding), new Vector2(avail.x + DetailPadding, MathF.Max(avail.y, size.y) + DetailPadding)),
                Style.Color(StyleColor.ToolbarBg));
            FrameResource resource = _snapshot.Resources[_inspected];
            float width = MathF.Max(avail.x, 80.0f);
            FrameInspectState state = _inspectValid ? _inspect.State : FrameInspectState.None;
            string status = state switch
            {
                FrameInspectState.Showing => $"{FrameInspect.FormatName(_inspect.Format)} · as the frame left it",
                FrameInspectState.NotFound => "Not in the current frame graph",
                FrameInspectState.Unsupported => "This resource can't be shown (a buffer or the window itself)",
                _ => "Waiting for the renderer...",
            };
            using (var canvas = Gui.Canvas("##frame_inspect_header", new Vector2(width, 28.0f + DetailLine * 2.0f)))
            {
                Painter draw = canvas.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 24.0f), Style.Color(StyleColor.PanelHeaderBg), 4.0f);
                draw.Icon(Icon.Image, new Vector2(12.0f, 12.0f), 14.0f, resource.Imported ? EngineColor : FeatureColor);
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(24.0f, (24.0f - Gui.MeasureText("A").y) * 0.5f), Style.Color(StyleColor.Text), Fit(resource.Name, width - 30.0f));
                draw.Text(new Vector2(4.0f, 28.0f), Style.Color(StyleColor.TextDim),
                    Fit($"{resource.Width}x{resource.Height} · {(resource.Imported ? "imported" : resource.Placed ? "transient, aliased" : "transient")}", width - 8.0f));
                draw.Text(new Vector2(4.0f, 28.0f + DetailLine), Style.Color(state == FrameInspectState.Showing ? StyleColor.Text : StyleColor.TextDim), Fit(status, width - 8.0f));
            }

            float imageWidth = MathF.Max(Gui.AvailableSize.x, 32.0f);
            float aspect = resource.Width > 0 ? (float)resource.Height / resource.Width : 0.6f;
            float imageHeight = Math.Clamp(imageWidth * aspect, 64.0f, MathF.Max(size.y - 120.0f, 96.0f));
            using (var canvas = Gui.Canvas("##frame_inspect_image", new Vector2(imageWidth, imageHeight)))
            {
                Painter draw = canvas.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, imageWidth, imageHeight), new Color32(14, 15, 17, 255));
                if (state == FrameInspectState.Showing && _inspect.Texture != 0 && _inspect.Width != 0 && _inspect.Height != 0)
                    DrawInspectImage(canvas.Draw, canvas.Interaction, imageWidth, imageHeight);
            }
            string probe = _probeX < 0 ? "Hover the image to read a texel"
                : _inspectValid && _inspect.ProbeValid != 0 && _inspect.ProbeX == _probeX && _inspect.ProbeY == _probeY
                    ? $"({_probeX}, {_probeY}): {ProbeText(_inspect)}" : $"({_probeX}, {_probeY}): reading...";
            Gui.Label(probe);

            using (Gui.Horizontal())
            {
                for (int c = 0; c < 4; ++c)
                {
                    uint bit = 1u << c;
                    bool on = (_channels & bit) != 0;
                    if (Gui.Toggle(ChannelNames[c] + "##inspect_channel" + c, ref on))
                        _channels = on ? _channels | bit : _channels & ~bit;
                    Gui.Tooltip(c == 3 ? "Show alpha (alone: as grey)" : $"Show the {ChannelNames[c]} channel (alone: as grey)");
                }
                if (Gui.Button("RGB##inspect_rgb"))
                    _channels = 0;
                Gui.Tooltip("Show the colour channels");
            }
            Gui.Field("Black", ref _rangeMin, 0.01f);
            Gui.Tooltip("The source value shown as black");
            Gui.Field("White", ref _rangeMax, 0.01f);
            Gui.Tooltip("The source value shown as white");
            using (Gui.Horizontal())
            {
                using (Gui.Disabled(_autoRange))
                    if (Gui.Button(_autoRange ? "Reading..." : "Auto Range"))
                        AutoRange();
                Gui.Tooltip("Read the resource back once and map its min and max to black and white");
                if (Gui.Button("Reset"))
                {
                    _rangeMin = 0.0f;
                    _rangeMax = 1.0f;
                    _channels = 0;
                }
                Gui.Tooltip("Back to RGB over 0..1");
                if (Gui.Button("Close"))
                {
                    StopInspect();
                    return;
                }
                Gui.Tooltip("Back to the pass details");
            }
        }

        private void DrawInspectImage(Painter draw, Result interaction, float imageWidth, float imageHeight)
        {
            float scale = MathF.Min(imageWidth / _inspect.Width, imageHeight / _inspect.Height);
            float w = _inspect.Width * scale;
            float h = _inspect.Height * scale;
            Rect rect = Rect.FromXYWH((imageWidth - w) * 0.5f, (imageHeight - h) * 0.5f, w, h);
            draw.ExternalImage(_inspect.Texture, rect);
            draw.Rect(rect, Style.Color(StyleColor.Border), 0.0f, 1.0f);
            if ((interaction & Result.Hovered) != 0)
            {
                Vector2 mouse = Gui.MousePosition;
                if (mouse.x >= rect.min.x && mouse.y >= rect.min.y && mouse.x < rect.max.x && mouse.y < rect.max.y)
                {
                    _probeX = Math.Clamp((int)((mouse.x - rect.min.x) / scale), 0, (int)_inspect.Width - 1);
                    _probeY = Math.Clamp((int)((mouse.y - rect.min.y) / scale), 0, (int)_inspect.Height - 1);
                }
            }
            if (_probeX >= 0)
            {
                Vector2 at = new(rect.min.x + (_probeX + 0.5f) * scale, rect.min.y + (_probeY + 0.5f) * scale);
                draw.Circle(at, 5.0f, Style.Color(StyleColor.Accent), 1.5f);
            }
        }

        private static string ProbeText(in FrameInspect.Info info)
        {
            int count = ChannelCount(info.Format);
            var parts = new string[count];
            for (int c = 0; c < count; ++c)
                parts[c] = $"{ChannelNames[c]} {info.Probe[c].ToString("0.####", CultureInfo.InvariantCulture)}";
            return string.Join("  ", parts);
        }

        // ------------------------------------------------------------
        // Resources
        // ------------------------------------------------------------
        private void DrawResources(Vector2 size)
        {
            _resourceList.Count = _resourceRows.Count;
            _resourceList.RowHeight = RowHeight;
            _resourceList.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##frame_resources", ref _resourceList, size);
            if (!list.IsOpen)
                return;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            FramePass? selected = SelectedPass;
            int selectedIndex = selected is null ? -1 : _snapshot.Passes.IndexOf(selected);
            HashSet<int> used = selected is null ? new() : _snapshot.AccessesOf(selected).Select(a => a.Resource).ToHashSet();
            int passes = Math.Max(_snapshot.Passes.Count, 1);
            float trackLeft = MathF.Max(width * 0.5f, 220.0f);
            float trackRight = width - 8.0f;
            const double MB = 1024.0 * 1024.0;

            for (int i = _resourceList.First; i < _resourceList.Last && i < _resourceRows.Count; ++i)
            {
                Row row = _resourceRows[i];
                using ListRowScope scope = Gui.ListRow(i, false);
                Painter draw = scope.Draw;
                if (row.Kind == RowKind.Header)
                {
                    if (scope.Clicked)
                        Toggle(row.Key);
                    bool transient = row.Key == "r:transient";
                    int count = _snapshot.Resources.Count(r => r.Imported != transient);
                    string title = transient ? $"Transient (aliased heap, {_snapshot.HeapBytes / MB:F1} MB)" : "Imported and history";
                    DrawSectionHeader(draw, width, textY, title, _folded.Contains(row.Key), $"{count} {(count == 1 ? "resource" : "resources")}");
                    continue;
                }

                FrameResource resource = _snapshot.Resources[row.Pass];
                if (scope.Clicked)
                {
                    if (_inspected == row.Pass)
                        StopInspect();
                    else
                        Inspect(row.Pass);
                }
                bool highlight = used.Contains(row.Pass) || _inspected == row.Pass;
                if (_inspected == row.Pass)
                    EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                if (highlight)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), WithAlpha(Style.Color(StyleColor.Selection), 90));
                else if (i % 2 == 1)
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), new Color32(255, 255, 255, StripeAlpha));
                Color32 color = resource.Imported ? EngineColor : FeatureColor;
                string info = resource.IsBuffer ? $"buffer · {resource.Bytes / MB:F2} MB"
                    : resource.Bytes > 0 ? $"{resource.Width}x{resource.Height} · {resource.Bytes / MB:F1} MB" : $"{resource.Width}x{resource.Height}";
                float infoWidth = Gui.MeasureText(info).x;
                draw.Text(new Vector2(trackLeft - 10.0f - infoWidth, textY), Style.Color(StyleColor.TextDim), info);
                draw.Text(new Vector2(24.0f, textY), Style.Color(highlight ? StyleColor.TextSelected : StyleColor.Text),
                    Fit(resource.Name, trackLeft - 44.0f - infoWidth));
                if (resource.Placed)
                    draw.CircleFilled(new Vector2(14.0f, RowHeight * 0.5f), 3.0f, FeatureColor);

                float span = trackRight - trackLeft;
                draw.RectFilled(Rect.FromXYWH(trackLeft, 8.0f, span, RowHeight - 16.0f), new Color32(255, 255, 255, 10), 2.0f);
                if (resource.FirstPass >= 0)
                {
                    float from = trackLeft + span * resource.FirstPass / passes;
                    float to = trackLeft + span * (resource.LastPass + 1) / passes;
                    draw.RectFilled(new Rect(new Vector2(from, 7.0f), new Vector2(MathF.Max(to, from + 2.0f), RowHeight - 7.0f)), WithAlpha(color, highlight ? (byte)255 : (byte)190), 2.0f);
                }
                if (selectedIndex >= 0)
                {
                    float x = trackLeft + span * (selectedIndex + 0.5f) / passes;
                    draw.Line(new Vector2(x, 0.0f), new Vector2(x, RowHeight), Style.Color(StyleColor.Accent), 1.5f);
                }
            }
        }

        // ------------------------------------------------------------
        // Model
        // ------------------------------------------------------------
        private void RecordHistory()
        {
            if (_snapshot.Frame == _historyFrame || !_snapshot.Timed)
                return;
            _historyFrame = _snapshot.Frame;
            foreach (FramePass pass in _snapshot.Passes)
            {
                if (!pass.Timed)
                    continue;
                string key = KeyOf(pass);
                if (!_history.TryGetValue(key, out History? history))
                    _history[key] = history = new History();
                history.Add(pass.GpuMs);
            }
            if (_history.Count > 512)
                _history.Clear();
        }

        private void Rebuild()
        {
            _builtFrame = _snapshot.Frame;
            _builtFilter = Filter;
            _builtFolds = _foldVersion;
            _sections.Clear();
            _rows.Clear();
            _resourceRows.Clear();
            _maxPassMs = 0.0f;

            HashSet<ulong> views = ViewsOf(Filter);
            bool seenView = false;
            for (int i = 0; i < _snapshot.Passes.Count; ++i)
            {
                FramePass pass = _snapshot.Passes[i];
                string key;
                if (pass.Group.Length == 0)
                    key = seenView ? "g:after" : "g:before";
                else
                {
                    seenView = true;
                    if (Filter != ViewFilter.All && IsViewGroup(pass.Group) && !views.Contains(ViewIdOf(pass.Group)))
                        continue;
                    key = "g:" + pass.Group;
                }
                Section? section = _sections.FirstOrDefault(s => s.Key == key);
                if (section is null)
                {
                    section = new Section
                    {
                        Key = key,
                        Title = key == "g:before" ? "Frame (before views)" : key == "g:after" ? "Frame (after views)" : GroupTitle(pass.Group),
                    };
                    _sections.Add(section);
                }
                section.Passes.Add(i);
                if (pass.Timed)
                {
                    section.Ms += pass.GpuMs;
                    _maxPassMs = MathF.Max(_maxPassMs, pass.GpuMs);
                }
            }
            foreach (Section section in _sections)
            {
                _rows.Add(new Row(RowKind.Header, section.Key, -1));
                if (!_folded.Contains(section.Key))
                    foreach (int pass in section.Passes)
                        _rows.Add(new Row(RowKind.Pass, section.Key, pass));
            }

            foreach (bool transient in new[] { true, false })
            {
                string key = transient ? "r:transient" : "r:imported";
                if (!_snapshot.Resources.Any(r => r.Imported != transient))
                    continue;
                _resourceRows.Add(new Row(RowKind.Header, key, -1));
                if (_folded.Contains(key))
                    continue;
                foreach (int index in Enumerable.Range(0, _snapshot.Resources.Count).Where(r => _snapshot.Resources[r].Imported != transient)
                    .OrderBy(r => _snapshot.Resources[r].FirstPass))
                    _resourceRows.Add(new Row(RowKind.Pass, key, index));
            }
        }

        private void Toggle(string key)
        {
            if (!_folded.Remove(key))
                _folded.Add(key);
            ++_foldVersion;
        }

        private static HashSet<ulong> ViewsOf(ViewFilter filter)
        {
            var views = new HashSet<ulong>();
            foreach (Panel panel in ImUI.RegisteredPanels)
            {
                ulong id = (filter, panel) switch
                {
                    (ViewFilter.Scene, ScenePanel scene) => scene.ViewId,
                    (ViewFilter.Game, GamePanel game) => game.ViewId,
                    (ViewFilter.Preview, PipelineEditorPanel editor) => editor.View.PreviewViewId,
                    _ => 0,
                };
                if (id != 0)
                    views.Add(id);
            }
            return views;
        }

        private static bool IsViewGroup(string group) =>
            group.StartsWith("Render View", StringComparison.Ordinal) || group.StartsWith("Render Texture", StringComparison.Ordinal);

        // "Render View 3 (800x600)" -> 3.
        private static ulong ViewIdOf(string group)
        {
            string[] words = group.Split(' ');
            return words.Length >= 3 && ulong.TryParse(words[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong id) ? id : 0;
        }

        private static string GroupTitle(string group)
        {
            ulong id = ViewIdOf(group);
            string size = group.Contains('(') ? group[(group.IndexOf('(') + 1)..].TrimEnd(')') : string.Empty;
            if (group.StartsWith("Render Texture", StringComparison.Ordinal))
                return $"Render Texture {id} {size}";
            if (!group.StartsWith("Render View", StringComparison.Ordinal))
                return group;
            string name = $"View {id}";
            foreach (Panel panel in ImUI.RegisteredPanels)
            {
                if (panel is ScenePanel scene && scene.ViewId == id)
                    name = "View: Scene";
                else if (panel is GamePanel game && game.ViewId == id)
                    name = "View: Game";
                else if (panel is PipelineEditorPanel editor && editor.View.PreviewViewId == id)
                    name = "View: Pipeline Preview";
            }
            return $"{name} {size}";
        }

        private static string KeyOf(FramePass pass) => pass.Group + "|" + pass.Name;

        internal static Color32 EngineColor => new(86, 156, 235, 255);
        internal static Color32 FeatureColor => new(232, 150, 64, 255);

        internal static string Ms(float ms) => ms.ToString(ms < 10.0f ? "0.000" : "0.00", CultureInfo.InvariantCulture) + " ms";

        private static Color32 WithAlpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        internal static string Fit(string text, float maxWidth)
        {
            if (maxWidth <= 0.0f)
                return string.Empty;
            if (Gui.MeasureText(text).x <= maxWidth)
                return text;
            int low = 0;
            int high = text.Length;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (Gui.MeasureText(string.Concat(text.AsSpan(0, mid), "...")).x <= maxWidth)
                    low = mid;
                else
                    high = mid - 1;
            }
            return low == 0 ? string.Empty : string.Concat(text.AsSpan(0, low), "...");
        }

        internal static List<string> Wrap(string text, float maxWidth)
        {
            var lines = new List<string>();
            string line = string.Empty;
            foreach (string word in text.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && Gui.MeasureText(candidate).x > maxWidth)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                    line = candidate;
            }
            lines.Add(line);
            return lines;
        }

        // ------------------------------------------------------------
        // Test hook
        // ------------------------------------------------------------
        // XG_UI_TEST_FRAME=open[:center][:big][:view=all|scene|game|preview][:select=<pass name part>][:fold=<group title part>]
        // [:pause][:show|:stage][:graph[=features]][:hover=<node>|<from>><to>][:export]
        // [:inspect=<resource name part>[:channels=<rgba letters>][:autorange]]: opens the panel at frame 30 (big: resources
        // and details at their smallest), selects, inspects (probe at the centre) and shows the graph at 150 (hover: that
        // node or edge, by label parts, shows as hovered), logs (and exports) at 200, pauses at 210, opens the Pipeline
        // Editor for the selected pass at 220 and logs the resource viewer at 280. cpu opens the panel on the main thread's
        // times, threads[:whole][:busy][:follow] on the threads (follow: with Follow Play), which it logs every 200 frames up to 800; times=<from>-<to> measures those frames and logs each step's mean, with the panel or (without open) alone.
        // Opens the panel on the pipeline graph (one node per feature) of the views filter keeps.
        public static FramePanel ShowPipelineGraph(ViewFilter filter)
        {
            FramePanel panel = Open<FramePanel>();
            panel.Focus();
            panel.Filter = filter;
            panel.GraphMode = true;
            panel.CpuMode = panel.ThreadsMode = false;
            panel.GraphFeatures = true;
            panel.Live = true;
            return panel;
        }

        public static void Test(string spec, int frame)
        {
            if (frame == _testLast)
                return;
            _testLast = frame;
            string[] options = spec.Split(':');
            string? Option(string name) => options.FirstOrDefault(o => o.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            if (Option("times")?.Split('-') is [var from, var to] && int.TryParse(from, out int first) && int.TryParse(to, out int last))
                FrameTimesView.Record(frame, first, last);
            if (!options.Contains("open"))
                return;
            FramePanel? panel = ImUI.RegisteredPanels.OfType<FramePanel>().FirstOrDefault();
            if (frame == 30)
            {
                panel = Open<FramePanel>();
                panel.Focus();
                panel.CpuMode = options.Contains("cpu");
                panel.ThreadsMode = options.Contains("threads");
                panel._threads.SetWhole(options.Contains("whole"));
                panel._threads.BusyTime = options.Contains("busy");
                panel.SetFollowPlay(options.Contains("follow"));
                if (Option("view") is { } view && Enum.TryParse(view, true, out ViewFilter filter))
                    panel.Filter = filter;
                if (options.Contains("big"))
                {
                    panel._resourcesHeight = MinResourcesHeight;
                    panel._detailWidth = MinDetailWidth;
                }
                _testFrame = frame;
                return;
            }
            if (panel is null || _testFrame < 0)
                return;
            if (panel.ThreadsMode && frame is 200 or 400 or 600 or 800)
                Debug.Log($"[Debug] Frame threads: {panel._threads.Summary}, CPU use {Percent(panel._cpuUse.All)} main {Percent(panel._cpuUse.Main)}, {(panel.Live ? "live" : "held")}, play {PlayMode.State} frame {PlayMode.Frames}");
            if (frame == 150 && Option("select") is { } select)
                panel.Select(panel._sections.SelectMany(s => s.Passes).Select(i => panel._snapshot.Passes[i])
                    .FirstOrDefault(p => p.Name.Contains(select, StringComparison.OrdinalIgnoreCase)));
            if (frame == 150 && Option("inspect") is { } inspect)
            {
                int index = panel._snapshot.Resources.FindIndex(r => !r.IsBuffer && r.Name.Contains(inspect, StringComparison.OrdinalIgnoreCase));
                panel.Inspect(index);
                if (index >= 0)
                {
                    FrameResource resource = panel._snapshot.Resources[index];
                    panel._probeX = (int)resource.Width / 2;
                    panel._probeY = (int)resource.Height / 2;
                }
                uint channels = 0;
                foreach (char c in Option("channels") ?? string.Empty)
                    channels |= char.ToLowerInvariant(c) switch { 'r' => FrameInspect.ChannelR, 'g' => FrameInspect.ChannelG, 'b' => FrameInspect.ChannelB, 'a' => FrameInspect.ChannelA, _ => 0u };
                panel.SetInspectChannels(channels);
                if (options.Contains("autorange"))
                    panel.AutoRange();
                Debug.Log($"[Debug] Frame inspect requested '{inspect}': {(index >= 0 ? panel._inspectedName : "no such texture")}");
            }
            if (frame == 280 && options.Any(o => o.StartsWith("inspect=", StringComparison.Ordinal)))
            {
                FrameInspect.Info info = panel._inspect;
                string probe = panel._inspectValid && info.ProbeValid != 0 ? $"({info.ProbeX}, {info.ProbeY}) {ProbeText(info)}" : "none";
                string stats = panel._inspectValid && info.StatsFrame != 0
                    ? $"min {info.Min[0]:0.###},{info.Min[1]:0.###},{info.Min[2]:0.###},{info.Min[3]:0.###} max {info.Max[0]:0.###},{info.Max[1]:0.###},{info.Max[2]:0.###},{info.Max[3]:0.###} (frame {info.StatsFrame})"
                    : "none";
                Debug.Log($"[Debug] Frame inspect {panel._inspectedName}: {(panel._inspectValid ? info.State : FrameInspectState.None)}, "
                    + $"{info.Width}x{info.Height} {FrameInspect.FormatName(info.Format)}, texture {info.Texture}, channels {panel._channels}, "
                    + $"range {panel._rangeMin:0.###}..{panel._rangeMax:0.###}, probe {probe}, stats {stats}");
            }
            if (frame == 150 && options.FirstOrDefault(o => o == "graph" || o.StartsWith("graph=", StringComparison.Ordinal)) is { } graphOption)
            {
                panel.GraphMode = true;
                panel.GraphFeatures = graphOption == "graph=features";
                panel._testHover = Option("hover");
            }
            if (frame == 200 && panel.GraphMode)
            {
                FrameGraph graph = panel.CurrentGraph();
                Debug.Log($"[Debug] Frame graph ({(panel.GraphFeatures ? "features" : "passes")}, {panel.Filter}): {graph.Nodes.Count} nodes, "
                    + $"{graph.Edges.Count} edges, {graph.Layers} layers, {graph.Rows} rows; first nodes: {string.Join(", ", graph.Nodes.Take(6).Select(n => n.Label))}");
            }
            if (frame == 200 && options.Contains("export"))
                panel.ExportGraphviz();
            if (frame == 150 && Option("fold") is { } fold)
                foreach (Section section in panel._sections.Where(s => s.Title.Contains(fold, StringComparison.OrdinalIgnoreCase)))
                    panel.Toggle(section.Key);
            if (frame == 200)
            {
                FrameSnapshot snapshot = panel._snapshot;
                const double MB = 1024.0 * 1024.0;
                Debug.Log($"[Debug] Frame panel: {panel._framesPerSecond:F0} fps, frame {snapshot.Frame}, {snapshot.Passes.Count} passes ({snapshot.CulledPasses} culled), "
                    + $"{snapshot.Passes.Count(p => p.Timed)} timed, GPU {Ms(snapshot.GpuMs)}, {snapshot.Resources.Count} resources, "
                    + $"transient {snapshot.PlacedBytes / MB:F1} of {snapshot.TransientBytes / MB:F1} MB, view {panel.Filter}, "
                    + $"groups: {string.Join(", ", panel._sections.Select(s => $"{s.Title} ({s.Passes.Count})"))}");
                if (RenderStats.TryGet(out RenderStats stats))
                    Debug.Log($"[Debug] Frame panel pipelines: {stats.PipelineVariants} variants (surface {stats.SurfacePipelines}, pass {stats.PassPipelines}, "
                        + $"built-in {stats.BuiltinPipelines}), budget {stats.PipelineBudget}, {stats.PipelinesCompiling} compiling, "
                        + $"cache {stats.PipelineCacheHits} served {stats.PipelineCacheMisses} compiled, {stats.PipelineCompileMs:F0} ms on workers");
                if (panel.SelectedPass is { } pass)
                    Debug.Log($"[Debug] Frame panel selected {pass.Name} ({pass.Feature}, feature {pass.FeatureId}): {Ms(pass.GpuMs)}, "
                        + $"{snapshot.AccessesOf(pass).Count(a => !a.Write)} reads, {snapshot.AccessesOf(pass).Count(a => a.Write)} writes, {pass.Barriers} barriers");
            }
            if (frame == 210 && options.Contains("pause"))
                panel.Live = false;
            if (frame == 220 && panel.SelectedPass is { } shown && (options.Contains("show") || options.Contains("stage")))
                panel.ShowInPipelineEditor(shown, options.Contains("stage"));
        }
    }
}
