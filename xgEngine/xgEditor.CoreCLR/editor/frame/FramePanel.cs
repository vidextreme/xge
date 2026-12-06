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
    [PanelTool("Frame", Icon = "Stats", Unique = true, Priority = 40, Tooltip = "GPU pass times, transient memory and resource lifetimes of the last frame")]
    public sealed class FramePanel : Panel, IPanelTool, IPersistentPanel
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
        private ulong _rateFrame;
        private long _rateTicks;
        private float _framesPerSecond;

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
        public ViewFilter Filter { get; set; }
        public FrameSnapshot Snapshot => _snapshot;
        public FramePass? SelectedPass => _selected is { } key ? _snapshot.Passes.FirstOrDefault(p => KeyOf(p) == key) : null;

        public System.Text.Json.Nodes.JsonObject? SaveState() => new()
        {
            ["filter"] = Filter.ToString(),
            ["detailWidth"] = MathF.Round(_detailWidth),
            ["resourcesHeight"] = MathF.Round(_resourcesHeight),
            ["folded"] = LayoutState.Array(_folded),
        };

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            Filter = Enum.TryParse(LayoutState.Text(state, "filter"), out ViewFilter filter) ? filter : ViewFilter.All;
            _detailWidth = LayoutState.Number(state, "detailWidth", _detailWidth);
            _resourcesHeight = LayoutState.Number(state, "resourcesHeight", _resourcesHeight);
            _folded.Clear();
            foreach (string key in LayoutState.Texts(state, "folded"))
                _folded.Add(key);
            ++_foldVersion;
        }

        public void Select(FramePass? pass) => _selected = pass is null ? null : KeyOf(pass);

        protected override void OnGUI()
        {
            if (Live && _snapshot.Refresh())
                RecordHistory();
            if (_snapshot.Frame != _builtFrame || Filter != _builtFilter || _foldVersion != _builtFolds)
                Rebuild();

            DrawHeader();
            DrawStats();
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
                    DrawPassList(new Vector2(listWidth, topHeight));
                    if (Gui.SplitterVertical("##frame_split_v", ref listWidth, MinListWidth, maxList))
                        _detailWidth = MathF.Max(avail.x - SplitterSize - listWidth, MinDetailWidth);
                    Gui.Tooltip("Drag to resize the pass list");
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
        private void DrawHeader()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas("##frame_header", new Vector2(width, HeaderHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.ToolbarBg));
            float liveWidth = Gui.MeasureText("Paused").x + 44.0f;
            bool labels = 4.0f * 78.0f + liveWidth + 20.0f <= width;
            float cell = labels ? 78.0f : 32.0f;
            float y = (HeaderHeight - RowHeight) * 0.5f;
            draw.RectFilled(Rect.FromXYWH(5.0f, y - 1.0f, cell * _filters.Length + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            for (int i = 0; i < _filters.Length; ++i)
            {
                var (filter, icon, label, tooltip) = _filters[i];
                bool on = Filter == filter;
                if (ToggleButton.Draw(draw, "##filter_" + label, Rect.FromXYWH(6.0f + i * cell, y, cell, RowHeight), icon, null, labels ? label : null, null,
                    labels ? tooltip : label + ": " + tooltip, on, true, ToggleDot.Radio).Clicked() && !on)
                    Filter = filter;
            }
            if (ToggleButton.Draw(draw, "##frame_live", Rect.FromXYWH(width - liveWidth - 6.0f, y, liveWidth, RowHeight), Live ? Icon.Play : Icon.Pause, null,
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
                ("Passes", _snapshot.Passes.Count.ToString(CultureInfo.InvariantCulture), stats.RecordChunks > 1
                    ? $"{_snapshot.CulledPasses} culled, {stats.RecordChunks} chunks" : $"{_snapshot.CulledPasses} culled",
                    "Passes the main window ran; culled passes wrote nothing anyone read. "
                    + $"Recorded in {stats.RecordChunks} command list(s) on {stats.RecordThreads} thread(s), {stats.EncodedPasses} main-thread pass(es) encoded, "
                    + $"{stats.RecordMs:F2} ms", false),
                ("Pipelines", stats.Size == 0 ? "-" : variants.ToString(CultureInfo.InvariantCulture), pipelineDetail, pipelineTooltip, overBudget),
                ("Transient VRAM", $"{_snapshot.PlacedBytes / MB:F1} MB", $"of {_snapshot.TransientBytes / MB:F1} MB unaliased",
                    $"Transient textures placed in aliasing heaps ({_snapshot.HeapBytes / MB:F1} MB of heaps) against their size one by one", false),
                ("Graph cache", total == 0 ? "-" : $"{100.0 * hits / total:F0}%", $"{stats.CacheHits} hits, {stats.CachedGraphs} cached",
                    $"Compiles reused from the main window's graph cache ({stats.CacheMisses} misses)", false),
                ("Render textures", $"{stats.RenderTargetBytes / MB:F1} MB", $"{stats.RenderTargets} rendered, {stats.RenderTargetsSkipped} skipped",
                    "Colour targets of every render texture", false),
            };
            float tileWidth = (width - 8.0f) / tiles.Length;
            for (int i = 0; i < tiles.Length; ++i)
            {
                Rect rect = Rect.FromXYWH(4.0f + i * tileWidth + 2.0f, 4.0f, tileWidth - 4.0f, StatsHeight - 8.0f);
                Gui.HitArea("##stat" + i, rect);
                Gui.Tooltip(tiles[i].Tooltip);
                draw.RectFilled(rect, Style.Color(StyleColor.HeaderBg), 4.0f);
                draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 3.0f), Style.Color(StyleColor.TextDim), Fit(tiles[i].Label, rect.Width - 16.0f));
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(rect.min.x + 8.0f, rect.min.y + 19.0f), Style.Color(tiles[i].Warn ? StyleColor.IconWarning : StyleColor.Text), tiles[i].Value);
                float valueWidth;
                using (Gui.Font(FontStyle.Bold))
                    valueWidth = Gui.MeasureText(tiles[i].Value).x;
                draw.Text(new Vector2(rect.min.x + 14.0f + valueWidth, rect.min.y + 19.0f), Style.Color(StyleColor.TextDim),
                    Fit(tiles[i].Detail, rect.Width - valueWidth - 22.0f));
            }
        }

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

        private static void DrawSectionHeader(Painter draw, float width, float textY, string title, bool folded, string summary)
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
                bool highlight = used.Contains(row.Pass);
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

        private static Color32 EngineColor => new(86, 156, 235, 255);
        private static Color32 FeatureColor => new(232, 150, 64, 255);

        private static string Ms(float ms) => ms.ToString(ms < 10.0f ? "0.000" : "0.00", CultureInfo.InvariantCulture) + " ms";

        private static Color32 WithAlpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, alpha);

        private static string Fit(string text, float maxWidth)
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

        private static List<string> Wrap(string text, float maxWidth)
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
        // XG_UI_TEST_FRAME=open[:center][:view=all|scene|game|preview][:select=<pass name part>][:fold=<group title part>]
        // [:pause][:show|:stage]: opens the panel at frame 30, selects at 150, logs at 200, pauses at 210 and opens the
        // Pipeline Editor for the selected pass at 220.
        public static void Test(string spec, int frame)
        {
            if (frame == _testLast)
                return;
            _testLast = frame;
            string[] options = spec.Split(':');
            string? Option(string name) => options.FirstOrDefault(o => o.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            FramePanel? panel = ImUI.RegisteredPanels.OfType<FramePanel>().FirstOrDefault();
            if (frame == 30)
            {
                panel = Open<FramePanel>();
                panel.Focus();
                if (Option("view") is { } view && Enum.TryParse(view, true, out ViewFilter filter))
                    panel.Filter = filter;
                _testFrame = frame;
                return;
            }
            if (panel is null || _testFrame < 0)
                return;
            if (frame == 150 && Option("select") is { } select)
                panel.Select(panel._sections.SelectMany(s => s.Passes).Select(i => panel._snapshot.Passes[i])
                    .FirstOrDefault(p => p.Name.Contains(select, StringComparison.OrdinalIgnoreCase)));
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
