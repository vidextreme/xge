// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Pipeline Editor's UI for one .xgp, laid out like the Archetype Editor: a header (name, unsaved dot, active
    // chip, path, problems), a left column (Tools, the Features tree with the base pipeline's locked rows and its gaps,
    // Tags), the preview (hidden with Preview off) and the properties, split by resizable splitters. A feature selection
    // adds the property tabs (All, General, Slots, Settings, Tiers). Each tree row's eye says whether it runs in the
    // preview's view kind at the current tier; skipped rows are grayed. OnCompactGUI is the Inspector's one-column form.
    // Instances other modules add from code show in their gaps as "Added by Code" rows; their settings can be stored in
    // the pipeline (PipelineAsset.Code), which writes them over the code's values while it's active, and so can an
    // Enabled state (PipelineAsset.CodeEnabled), which holds the instance on or off over its code while it's active.
    public sealed unsafe class PipelineEditorView : IDisposable
    {
        private const float RowHeight = 22.0f;
        private const float SplitterWidth = 4.0f;
        private const float MinLeftWidth = 180.0f;
        private const float MinCenterWidth = 160.0f;
        private const float MinRightWidth = 240.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;

        public const string FeatureSource = "pipeline.feature";
        public const string GapSource = "pipeline.gap";
        public const string AddSource = "pipeline.add";
        public const string CodeSource = "pipeline.code";

        private static readonly string[] _tabNames = { "All", "General", "Slots", "Settings", "Tiers" };
        private static readonly Icon[] _tabIcons = { Icon.Cards, Icon.Info, Icon.Link, Icon.Settings, Icon.Stats };
        private static readonly string[] _tierNames = { "Low", "Medium", "High" };
        private static readonly string[] _gapNames = { "After Opaque", "Before Post", "After Post", "Overlay", "Before Lighting" };
        private static readonly RenderViewKinds[] _kinds = { RenderViewKinds.Scene, RenderViewKinds.Game, RenderViewKinds.Preview, RenderViewKinds.Thumbnail };
        private static readonly Color32 _running = new(120, 200, 130, 255);
        private static readonly Color32 _failed = new(230, 96, 90, 255);
        private static readonly Color32 _waiting = new(220, 170, 80, 255);
        private static readonly Color32 _rowStripe = new(255, 255, 255, 3);
        private static readonly RowStyle[] _rowStyles =
        {
            new(new(92, 178, 110, 255), new(92, 178, 110, 26), new(92, 178, 110, 51), new(159, 216, 170, 255)),
            new(new(119, 119, 128, 255), new(150, 150, 160, 26), new(150, 150, 160, 46), new(160, 160, 168, 255)),
            new(new(52, 170, 140, 255), new(52, 170, 140, 41), new(52, 170, 140, 66), new(134, 220, 196, 255)),
            new(new(170, 90, 80, 255), new(170, 90, 80, 31), new(170, 90, 80, 61), new(217, 164, 155, 255)),
        };
        private static readonly Dictionary<string, List<RenderPipelineEntry>> _layouts = new(StringComparer.Ordinal);

        private static readonly Vector3 _defaultPivot = new(0.0f, 0.5f, 0.0f);

        private enum RowKind { Section, Core, Gap, Feature, Code }

        private enum Pass { Runs, Skipped, Failed }

        private sealed record Row(RowKind Kind, int Depth, string Key, string Label, RenderPipelineEntry? Entry = null, RenderGap Gap = RenderGap.AfterOpaque,
            PipelineFeatureAsset? Feature = null, RenderFeatureInstanceInfo? Code = null, bool HasChildren = false);

        private readonly string _id;
        private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
        private readonly List<Row> _rows = new();
        private readonly TagField _tags;
        private readonly TextBuffer _name = new(128);
        private readonly Dictionary<string, AssetPicker> _assetPickers = new(StringComparer.Ordinal);
        private readonly ContextMenuHost _menu;
        private List<RenderFeatureInstanceInfo> _code = new();
        private long _codeRead = -1_000_000;
        private int _codeVersion = -1;
        private ListState _list;
        private string? _nameFor;
        private string? _nameSeen;
        private string? _dragging;
        private float _dragAnchor;
        private bool _dragSeen;
        private int _pendingStep;
        private bool _compact;
        private PipelineToolDriver? _shown;
        private SceneViewState _viewState;
        private ulong _view;
        private int _viewWidth;
        private int _viewHeight;
        private uint _viewFlags = uint.MaxValue;
        private readonly HashSet<ulong> _stageSkipped = new();
        private ulong _stageFeature;
        private uint _stageMode;
        private bool _follow = true;
        private float _yaw;
        private float _pitch;
        private float _distance = 6.0f;
        private Vector3 _pivot = _defaultPivot;

        public PipelineEditorView(string id)
        {
            _id = id;
            _tags = new TagField("##" + id + "_tags", TagFieldMode.Asset);
            _menu = new ContextMenuHost("##" + id + "_menu");
        }

        public PipelineToolDriver? Driver { get; set; }
        // The preview's render view (0 while the preview isn't shown).
        public ulong PreviewViewId => _view;
        public int Tab { get; set; }
        // "f:<feature id>", "g:<gap>", "c:<base feature>" or "x:<instance handle>".
        public string? Selected { get; set; }
        public bool PreviewOpen { get; set; } = true;
        public float LeftWidth { get; set; } = 240.0f;
        public float RightWidth { get; set; } = 350.0f;
        // The preview follows the Scene panel's camera until it is dragged or zoomed.
        public bool FollowScene { get => _follow; set => _follow = value; }
        // The preview's view kind: Scene or Game.
        public RenderViewKinds PreviewKind { get; set; } = RenderViewKinds.Scene;
        // Stage preview (not saved): the preview runs the render features only up to the selected feature, code or gap
        // row, without it (Before) or with it (StageAfter).
        public bool StagePreview { get; set; }
        public bool StageAfter { get; set; }
        // Logs every change of the stage preview's cut (XG_UI_TEST_PIPELINE_EDIT stage=).
        public static bool LogStage { get; set; }
        // The tier the Settings card edits (null = the feature's own values).
        public RenderQualityTier? EditTier { get; set; }
        public ContextMenuHost Menu => _menu;

        // Raised after Save As, with the new path (hosts follow it).
        public event Action<string>? SavedAs;

        public PipelineFeatureAsset? SelectedFeature => Selected is { } key && key.StartsWith("f:", StringComparison.Ordinal) ? Driver?.Find(key[2..]) : null;

        public RenderGap? SelectedGap => Selected switch
        {
            { } key when key.StartsWith("g:", StringComparison.Ordinal) && int.TryParse(key[2..], out int gap) => (RenderGap)gap,
            _ => SelectedFeature?.Gap,
        };

        public void Select(PipelineFeatureAsset feature) => Selected = "f:" + feature.Id;

        public void SelectGap(RenderGap gap) => Selected = "g:" + (int)gap;

        public bool SelectByType(string type)
        {
            PipelineFeatureAsset? feature = Driver?.Draft.Features.FirstOrDefault(f => f.Type == type || f.Key == type);
            RenderFeatureInstanceInfo? code = feature is null ? CodeInstances().FirstOrDefault(c => c.Key == type) : null;
            Selected = feature is not null ? "f:" + feature.Id : code is not null ? "x:" + code.Handle : null;
            return Selected is not null;
        }

        // Selects a locked pass of the base pipeline by name.
        public bool SelectCore(string name)
        {
            bool found = Driver is { } driver && Layout(driver.Draft.Base).Any(e => e.Name == name);
            if (found)
                Selected = "c:" + name;
            return found;
        }

        public bool SelectCode(string key)
        {
            RenderFeatureInstanceInfo? code = CodeInstances().FirstOrDefault(c => c.Key == key);
            if (code is not null)
                Selected = "x:" + code.Handle;
            return code is not null;
        }

        public void OnGUI()
        {
            _compact = false;
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            PipelineToolDriver? driver = Driver;
            using (var top = Gui.ScrollArea("##pipeline_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
            {
                if (top.IsOpen)
                {
                    FillBackground();
                    DrawHeader(driver, !PreviewOpen);
                }
            }
            float bodyHeight = MathF.Max(Gui.AvailableSize.y, 120.0f);
            float total = Gui.AvailableSize.x;
            bool tabs = driver is { Error: null };
            float tabWidth = tabs ? SideTabs.StripSize : 0.0f;
            float rightMin = MinRightWidth + tabWidth;
            float centerMin = PreviewOpen ? MinCenterWidth + SplitterWidth : 0.0f;
            using (Gui.Horizontal(0.0f))
            {
                float maxLeft = MathF.Max(MinLeftWidth, total - SplitterWidth - centerMin - rightMin);
                float leftWidth = Math.Clamp(LeftWidth, MinLeftWidth, maxLeft);
                using (var left = Gui.ScrollArea("##pipeline_left", new Vector2(leftWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (left.IsOpen)
                    {
                        FillBackground();
                        DrawTools(driver, null);
                        DrawTree(driver, leftWidth);
                        DrawTags(driver);
                    }
                }
                if (Gui.SplitterVertical("##pipeline_split_left", ref leftWidth, MinLeftWidth, maxLeft))
                    LeftWidth = leftWidth;
                Gui.Tooltip("Drag to resize the Features column");
                if (PreviewOpen)
                {
                    float rest = total - leftWidth - SplitterWidth - SplitterWidth - tabWidth;
                    float maxCenter = MathF.Max(MinCenterWidth, rest - MinRightWidth);
                    float centerWidth = Math.Clamp(rest - RightWidth, MinCenterWidth, maxCenter);
                    using (var center = Gui.ScrollArea("##pipeline_center", new Vector2(centerWidth, bodyHeight), ScrollAreaFlags.Padded))
                    {
                        if (center.IsOpen)
                        {
                            FillBackground();
                            DrawPreview(new Vector2(MathF.Max(Gui.AvailableSize.x, 64.0f), MathF.Max(bodyHeight - 96.0f, 80.0f)));
                        }
                    }
                    if (Gui.SplitterVertical("##pipeline_split_right", ref centerWidth, MinCenterWidth, maxCenter))
                        RightWidth = MathF.Max(rest - centerWidth, MinRightWidth);
                    Gui.Tooltip("Drag to resize the preview");
                }
                if (tabs)
                    DrawTabs(TabEdge.Left, bodyHeight);
                using (var right = Gui.ScrollArea("##pipeline_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (right.IsOpen)
                    {
                        FillBackground();
                        DrawProperties(driver);
                    }
                }
            }
            if (!PreviewOpen)
                ReleaseView();
            FinishFrame(driver);
        }

        // The Inspector layout: one column (title with the host's lock, Tools, the Features tree, the selected feature's
        // cards, Tags) with the property tabs beside it. No preview: the Scene and Game panels show the pipeline.
        public void OnCompactGUI(PipelineToolDriver? driver, Action? drawLock)
        {
            if (!ReferenceEquals(driver, _shown))
            {
                _shown = driver;
                Selected = null;
                _collapsed.Clear();
            }
            Driver = driver;
            _compact = true;
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            bool tabs = driver is { Error: null };
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (tabs && !stripRight)
                    DrawTabs(TabEdge.Left, size.y);
                using (var area = Gui.ScrollArea("##pipeline_compact", new Vector2(0.0f, size.y), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawCompactTitle(driver, drawLock);
                        if (driver is null)
                            Gui.Label("Select a pipeline (.xgp) to edit it.");
                        else if (driver.Error is not null)
                            Gui.Label(driver.Error);
                        else
                        {
                            DrawTools(driver, () => PipelineEditorPanel.Open(driver.Path));
                            DrawTree(driver, Gui.AvailableSize.x + 10.0f);
                            Gui.Space(EditorStyle.BarGap);
                            DrawProperties(driver);
                            DrawTags(driver);
                        }
                    }
                }
                if (tabs && stripRight)
                    DrawTabs(TabEdge.Right, size.y);
            }
            ReleaseView();
            FinishFrame(driver);
        }

        private void FinishFrame(PipelineToolDriver? driver)
        {
            if (_dragging is not null && !_dragSeen)
                _dragging = null;
            _dragSeen = false;
            if (driver is not null && _pendingStep != 0 && SelectedFeature is { } feature)
                driver.StepAcross(feature.Id, _pendingStep);
            _pendingStep = 0;
            _menu.OnGUI();
        }

        private void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)),
                Style.Color(_compact ? StyleColor.HeaderBg : StyleColor.ToolbarBg));
        }

        // ------------------------------------------------------------
        // Header
        // ------------------------------------------------------------
        private static void DrawHeader(PipelineToolDriver? driver, bool tiers)
        {
            if (driver is null)
            {
                Gui.Label("Open a render pipeline (.xgp) to edit it.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                DrawTitleIcon();
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver.Name);
                DrawUnsavedDot(driver);
                DrawActiveChip(driver);
                using (Gui.Font(FontStyle.Mono))
                {
                    Vector2 size = Gui.MeasureText(driver.Path);
                    using var path = Gui.Canvas("##path", new Vector2(size.x + 4.0f, 18.0f));
                    path.Draw.Text(new Vector2(0.0f, MathF.Round(9.0f - size.y * 0.5f)), Style.Color(StyleColor.TextDim), driver.Path);
                }
                Gui.FlexibleSpace();
                List<string> problems = driver.Problems();
                if (problems.Count > 0)
                {
                    Gui.Label($"{problems.Count} problem(s)");
                    Gui.Tooltip(string.Join("\n", problems));
                }
                if (tiers)
                    DrawTierRow(184.0f);
            }
        }

        private static void DrawCompactTitle(PipelineToolDriver? driver, Action? drawLock)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                DrawTitleIcon();
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver?.Name ?? "Pipeline");
                if (driver is not null)
                {
                    DrawUnsavedDot(driver);
                    DrawActiveChip(driver);
                    List<string> problems = driver.Problems();
                    if (problems.Count > 0)
                    {
                        using (var warn = Gui.Canvas("##problems", new Vector2(16.0f, 18.0f)))
                            warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                        Gui.Tooltip(string.Join("\n", problems));
                    }
                }
                Gui.FlexibleSpace();
                drawLock?.Invoke();
            }
            if (driver is null)
                return;
            using (Gui.Font(FontStyle.Mono))
            {
                Vector2 size = Gui.MeasureText(driver.Path);
                using var path = Gui.Canvas("##path", new Vector2(0.0f, size.y + 2.0f));
                path.Draw.Text(new Vector2(0.0f, 1.0f), Style.Color(StyleColor.TextDim), driver.Path);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static void DrawTitleIcon()
        {
            using var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f));
            icon.Draw.Icon(Icon.Effects, new Vector2(8.0f, 9.0f), 14.0f, AssetIndex.PipelineColor);
        }

        private static void DrawUnsavedDot(PipelineToolDriver driver)
        {
            if (!driver.HasPendingChanges)
                return;
            using (var dot = Gui.Canvas("##unsaved", new Vector2(8.0f, 18.0f)))
                dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
            Gui.Tooltip(driver.AutoApply ? "Unsaved changes (the views run them: Auto Apply)" : "Unsaved changes (the views run the saved file)");
        }

        private static void DrawActiveChip(PipelineToolDriver driver)
        {
            RenderViewKinds kinds = PipelineRuntime.KindsOf(driver.Guid);
            string shown = KindsText(kinds & (RenderViewKinds.Scene | RenderViewKinds.Game));
            string text = kinds == 0 ? "Not active" : (kinds & RenderViewKinds.All) == RenderViewKinds.All ? "Active" : shown;
            Color32 color = kinds == 0 ? Style.Color(StyleColor.TextDim) : _running;
            Vector2 measure = Gui.MeasureText(text);
            using (var chip = Gui.Canvas("##active", new Vector2(measure.x + 14.0f, 18.0f)))
            {
                chip.Draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, measure.x + 14.0f, 16.0f), new Color32(color.r, color.g, color.b, 40), 8.0f);
                chip.Draw.Text(new Vector2(7.0f, MathF.Round(9.0f - measure.y * 0.5f)), color, text);
            }
            Gui.Tooltip(kinds == 0 ? "No view runs this pipeline: assign it in Project Settings > Rendering"
                : $"Runs in: {KindsText(kinds)}");
        }

        // ------------------------------------------------------------
        // Tools
        // ------------------------------------------------------------
        private void DrawTools(PipelineToolDriver? driver, Action? openEditor)
        {
            using (Gui.Card("##pipeline_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool dirty = driver?.HasPendingChanges == true;
                bool has = driver is { Error: null };
                PipelineFeatureAsset? feature = SelectedFeature;
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                int rows = openEditor is null ? 6 : 7;
                using var canvas = Gui.Canvas("##pipeline_tool_buttons", new Vector2(width, step * rows + 3.0f));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool autoOn = driver?.AutoApply == true;
                bool autoApply = ToggleButton.Draw(draw, "##auto_apply", Rect.FromXYWH(1.0f, y, openEditor is null ? half - 2.0f : width - 2.0f, RowHeight), Icon.Play, null,
                    "Auto Apply", null, "Run unsaved edits in the views right away (nothing is written until Save)", autoOn, has, ToggleDot.Check).Clicked();
                bool preview = openEditor is null && ToggleButton.Draw(draw, "##preview", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Eye, null,
                    "Preview", null, "Show the preview; turn it off and watch the Scene and Game panels instead", PreviewOpen, true, ToggleDot.Check).Clicked();
                y += step;
                bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    dirty ? "Write the pipeline" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
                y += step;
                bool saveAs = ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                    "Save a copy and edit it", false, has, ToggleDot.None).Clicked();
                y += step;
                Rect addRect = Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight);
                bool add = ToggleButton.Draw(draw, "##add_feature", addRect, Icon.Plus, AssetIndex.PipelineColor, "Add Feature...", null,
                    "Add an instance of a registered feature type", false, has, ToggleDot.None).Clicked();
                bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Trash, null, "Remove", null,
                    "Remove the selected feature", false, feature is not null, ToggleDot.None).Clicked();
                y += step;
                bool up = ToggleButton.Draw(draw, "##move_up", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Move Up", null,
                    "Run the selected feature earlier (into the previous gap from the top)", false, feature is not null, ToggleDot.None).Clicked();
                bool down = ToggleButton.Draw(draw, "##move_down", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Move Down", null,
                    "Run the selected feature later (into the next gap from the bottom)", false, feature is not null, ToggleDot.None).Clicked();
                y += step;
                bool graph = ToggleButton.Draw(draw, "##frame_graph", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Branch, null, "Frame Graph", null,
                    "Show this frame's pipeline graph (one node per feature) in the Frame panel", false, true, ToggleDot.None).Clicked();
                bool open = false;
                if (openEditor is not null)
                {
                    y += step;
                    open = ToggleButton.Draw(draw, "##open_editor", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Effects, AssetIndex.PipelineColor,
                        "Open in Pipeline Editor", null, "Edit the pipeline in the Pipeline Editor", false, has, ToggleDot.None).Clicked();
                }
                if (driver is null)
                    return;
                if (graph)
                    FramePanel.ShowPipelineGraph(PreviewKind == RenderViewKinds.Game ? FramePanel.ViewFilter.Game : FramePanel.ViewFilter.Scene);
                else if (open)
                    openEditor!();
                else if (autoApply)
                    driver.AutoApply = !driver.AutoApply;
                else if (preview)
                    PreviewOpen = !PreviewOpen;
                else if (save && dirty)
                    driver.Apply();
                else if (revert && dirty)
                    driver.Revert();
                else if (saveAs)
                    OpenSaveAs(driver);
                else if (add)
                    OpenAddMenu(driver, new Vector2(addRect.min.x, addRect.max.y));
                else if (remove && feature is not null)
                    RemoveFeature(driver, feature);
                else if ((up || down) && feature is not null)
                    driver.StepAcross(feature.Id, up ? -1 : 1);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        public void OpenAddMenu(PipelineToolDriver driver, Vector2? position = null)
        {
            ContextMenuContext context = new(AddSource, new object[] { this, driver }, this);
            if (position is Vector2 at)
                _menu.Open(context, at);
            else
                _menu.Open(context);
        }

        public void OpenCodeMenu(PipelineToolDriver driver, RenderFeatureInstanceInfo code, Vector2? position = null)
        {
            Selected = "x:" + code.Handle;
            ContextMenuContext context = new(CodeSource, new object[] { this, driver, code }, this);
            if (position is Vector2 at)
                _menu.Open(context, at);
            else
                _menu.Open(context);
        }

        public void OpenFeatureMenu(PipelineToolDriver driver, PipelineFeatureAsset feature, Vector2? position = null)
        {
            Selected = "f:" + feature.Id;
            ContextMenuContext context = new(FeatureSource, new object[] { this, driver, feature }, this);
            if (position is Vector2 at)
                _menu.Open(context, at);
            else
                _menu.Open(context);
        }

        public void RemoveFeature(PipelineToolDriver driver, PipelineFeatureAsset feature)
        {
            List<PipelineFeatureAsset> gap = driver.Draft.InGap(feature.Gap).ToList();
            int index = gap.IndexOf(feature);
            driver.Remove(feature.Id);
            PipelineFeatureAsset? next = gap.Count > 1 ? gap[index + 1 < gap.Count ? index + 1 : index - 1] : null;
            Selected = next is not null ? "f:" + next.Id : "g:" + (int)feature.Gap;
        }

        private void OpenSaveAs(PipelineToolDriver driver)
        {
            string folder = driver.Path.Contains('/') ? driver.Path[..driver.Path.LastIndexOf('/')] : AssetIndex.RootFolder;
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save Pipeline As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = PipelineAsset.Extension,
                Folder = folder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.Effects, rect.Center, 28.0f, AssetIndex.PipelineColor),
                Commit = path =>
                {
                    if (!driver.SaveAs(path))
                        return "The pipeline couldn't be saved (see the Console)";
                    SavedAs?.Invoke(path);
                    return null;
                },
            });
        }

        // ------------------------------------------------------------
        // Features tree
        // ------------------------------------------------------------
        private static List<RenderPipelineEntry> Layout(string basePipeline)
        {
            if (!_layouts.TryGetValue(basePipeline, out List<RenderPipelineEntry>? layout) || layout.Count == 0)
                _layouts[basePipeline] = layout = RenderFeatures.GetPipelineLayout(basePipeline);
            if (layout.Count > 0)
                return layout;
            return RenderGapOrder.Gaps.Select(g => new RenderPipelineEntry("Gap." + g, RenderPipelineEntryKind.Gap, g, RenderPipelineScope.View,
                RenderViewKinds.All, RenderQualityTier.Low, true)).ToList();
        }

        private List<RenderFeatureInstanceInfo> CodeInstances()
        {
            long now = Environment.TickCount64;
            if (now - _codeRead > 250 || _codeVersion != PipelineRuntime.Version)
            {
                _code = RenderFeatures.GetInstances().Where(i => !PipelineRuntime.IsApplied(i.Handle)).ToList();
                _codeRead = now;
                _codeVersion = PipelineRuntime.Version;
            }
            return _code;
        }

        private void BuildRows(PipelineToolDriver driver)
        {
            _rows.Clear();
            List<RenderFeatureInstanceInfo> code = CodeInstances();
            RenderPipelineScope? section = null;
            bool sectionOpen = true;
            foreach (RenderPipelineEntry entry in Layout(driver.Draft.Base))
            {
                if (section != entry.Scope)
                {
                    section = entry.Scope;
                    string key = "s:" + (int)entry.Scope;
                    sectionOpen = !_collapsed.Contains(key);
                    string label = entry.Scope switch { RenderPipelineScope.BeforeViews => "Frame", RenderPipelineScope.View => "Each View", _ => "After Views" };
                    _rows.Add(new Row(RowKind.Section, 0, key, label, HasChildren: true));
                }
                if (!sectionOpen)
                    continue;
                if (entry.Kind == RenderPipelineEntryKind.Gap && entry.Gap is RenderGap gap)
                {
                    string key = "g:" + (int)gap;
                    List<PipelineFeatureAsset> features = driver.Draft.InGap(gap).ToList();
                    List<RenderFeatureInstanceInfo> fromCode = code.Where(c => c.Gap == gap).ToList();
                    _rows.Add(new Row(RowKind.Gap, 1, key, _gapNames[(int)gap], entry, gap, HasChildren: features.Count + fromCode.Count > 0));
                    if (_collapsed.Contains(key))
                        continue;
                    foreach (PipelineFeatureAsset feature in features)
                        _rows.Add(new Row(RowKind.Feature, 2, "f:" + feature.Id, FeatureLabel(feature), entry, gap, feature));
                    foreach (RenderFeatureInstanceInfo instance in fromCode)
                        _rows.Add(new Row(RowKind.Code, 2, "x:" + instance.Handle, CodeLabel(instance), entry, gap, Code: instance));
                }
                else
                {
                    _rows.Add(new Row(RowKind.Core, 1, "c:" + entry.Name, entry.Name, entry));
                }
            }
        }

        public static string FeatureLabel(PipelineFeatureAsset feature)
        {
            string type = PipelineTypes.Find(feature.Type)?.DisplayName ?? feature.Type;
            return feature.Name.Length > 0 && feature.Name != type ? $"{type} ({feature.Name})" : type;
        }

        private static string CodeLabel(RenderFeatureInstanceInfo instance)
        {
            string type = PipelineTypes.All.FirstOrDefault(t => t.Handle == instance.Type)?.DisplayName ?? instance.Key;
            return instance.Name.Length > 0 ? $"{type} ({instance.Name})" : type;
        }

        // The base pipeline the features fill: changing it swaps the locked rows (xg.Forward, xg.Deferred).
        private static void DrawBasePicker(PipelineToolDriver driver)   
        {
            List<string> bases = RenderFeatures.GetBasePipelines();
            if (bases.Count == 0)
            {
                foreach (var basePipeline in Enums.GetValues<PipelineBase>())
                    bases.Add(basePipeline.GetDescription());
            }
            if (!bases.Contains(driver.Draft.Base))
                bases.Add(driver.Draft.Base);
            int index = bases.IndexOf(driver.Draft.Base);
            if (Gui.Combo("Base", ref index, bases, i => i < bases.Count ? InfoCards.Pipeline(bases[i]) : null) && bases[index] != driver.Draft.Base)
            {
                driver.SetBase(bases[index]);
                Debug.Log($"[Debug] Pipeline base {bases[index]}");
            }
            Gui.Tooltip("The engine pipeline the features fill");
        }

        private void DrawTree(PipelineToolDriver? driver, float treeWidth)
        {
            using var card = Gui.Card("##pipeline_tree", "Features", Icon.Hierarchy, null, Style.Color(StyleColor.Icon));
            if (driver is null || driver.Error is not null)
                return;
            DrawBasePicker(driver);
            BuildRows(driver);
            UpdateStageSkipped(StageHandle(driver));
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##pipeline_rows", ref _list, new Vector2(0.0f, MathF.Max(_rows.Count, 1) * RowHeight + 6.0f));
            if (!list.IsOpen)
                return;
            Color32 text = Style.Color(StyleColor.Text);
            Color32 dim = Style.Color(StyleColor.TextDim);
            Color32 textSelected = Style.Color(StyleColor.TextSelected);
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            RenderQualityTier tier = PipelineRuntime.Tier;
            for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
            {
                Row row = _rows[i];
                bool selected = row.Key == Selected;
                bool expanded = !_collapsed.Contains(row.Key);
                TreeRowFlags flags = (row.HasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope scope = Gui.TreeRow(i, row.Depth, flags);
                Result interaction = scope.Interaction;
                if (row.Kind is RowKind.Core or RowKind.Feature or RowKind.Code && (interaction & Result.Hovered) != 0)
                    Gui.Tooltip(TooltipOf(driver, row, tier, PreviewKind));
                if (scope.Toggled || (scope.DoubleClicked && row.HasChildren))
                {
                    if (!_collapsed.Remove(row.Key))
                        _collapsed.Add(row.Key);
                }
                else if (scope.Clicked && row.Kind != RowKind.Section)
                {
                    Selected = row.Key;
                }
                if ((interaction & Result.RightClicked) != 0)
                {
                    if (row.Kind == RowKind.Feature)
                        OpenFeatureMenu(driver, row.Feature!);
                    else if (row.Kind == RowKind.Code)
                        OpenCodeMenu(driver, row.Code!);
                    else if (row.Kind == RowKind.Gap)
                    {
                        Selected = row.Key;
                        _menu.Open(new ContextMenuContext(GapSource, new object[] { this, driver, row.Gap }, this));
                    }
                }
                if (row.Kind == RowKind.Feature && (interaction & Result.Active) != 0)
                    TrackDrag(row.Feature!);
                Painter draw = scope.Draw;
                Rect rowRect = Rect.FromXYWH(-(TreeArrowOffset + row.Depth * TreeIndent), 0.0f, treeWidth, RowHeight);
                if (i % 2 == 1 && !selected)
                    draw.RectFilled(rowRect, _rowStripe, 0.0f);
                RowState? state = row.Kind switch
                {
                    RowKind.Feature => row.Feature!.Enabled ? RowState.On : RowState.Off,
                    RowKind.Code => driver.Draft.CodeEnabledState(row.Code!.Key) switch
                    {
                        true => RowState.HeldOn,
                        false => RowState.HeldOff,
                        null => row.Code.State == RenderFeatureState.Enabled ? RowState.On : RowState.Off,
                    },
                    _ => null,
                };
                if (state is RowState tinted)
                {
                    Color32 wash = _rowStyles[(int)tinted].Wash;
                    draw.RectFilled(rowRect, selected ? new Color32(wash.r, wash.g, wash.b, (byte)Math.Min(255, wash.a + 20)) : wash, 0.0f);
                }
                if (selected)
                    EditorStyle.SelectionBar(draw, -(TreeArrowOffset + row.Depth * TreeIndent), RowHeight);
                float right = treeWidth - 46.0f - (TreeArrowOffset + row.Depth * TreeIndent);
                Pass pass = row.Kind is RowKind.Core or RowKind.Feature or RowKind.Code ? PassOf(driver, row, tier, PreviewKind).Pass : Pass.Runs;
                if (row.Kind is RowKind.Core or RowKind.Feature or RowKind.Code)
                    DrawEye(draw, right, pass);
                switch (row.Kind)
                {
                    case RowKind.Section:
                        using (Gui.Font(FontStyle.Bold))
                            draw.Text(new Vector2(2.0f, textY), dim, row.Label);
                        break;
                    case RowKind.Core:
                        draw.Icon(Icon.Lock, new Vector2(7.0f, RowHeight * 0.5f), 11.0f, dim);
                        draw.Text(new Vector2(18.0f, textY), selected ? textSelected : pass == Pass.Skipped ? Faded(dim) : dim, row.Label);
                        if (row.Entry is { } core && core.MinimumTier > RenderQualityTier.Low)
                            DrawBadge(draw, right - 18.0f, _tierNames[(int)core.MinimumTier] + "+", core.MinimumTier > tier ? _waiting : dim);
                        break;
                    case RowKind.Gap:
                        draw.Icon(Icon.Stack, new Vector2(7.0f, RowHeight * 0.5f), 12.0f, AssetIndex.PipelineColor);
                        draw.Text(new Vector2(18.0f, textY), selected ? textSelected : text, row.Label);
                        int count = driver.Draft.InGap(row.Gap).Count();
                        if (count > 0)
                            DrawBadge(draw, right, count.ToString(), dim);
                        break;
                    case RowKind.Feature:
                        DrawFeatureRow(draw, driver, row.Feature!, i, selected, textY, right, tier, pass);
                        break;
                    case RowKind.Code:
                    {
                        DrawCodeEnabled(draw, driver, row.Code!, i);
                        ComponentIcon icon = TypeIcon(PipelineTypes.All.FirstOrDefault(t => t.Handle == row.Code!.Type));
                        TintIf(icon, pass == Pass.Skipped, dim).Draw(draw, new Vector2(22.0f, RowHeight * 0.5f), 12.0f);
                        draw.Text(new Vector2(32.0f, textY), selected ? textSelected : pass == Pass.Skipped ? dim : text, row.Label);
                        RowStyle codeStyle = _rowStyles[(int)state!.Value];
                        DrawBadge(draw, right - 18.0f, state switch { RowState.HeldOn => "Held On", RowState.HeldOff => "Held Off", RowState.On => "Code: On", _ => "Code: Off" },
                            codeStyle.Text, codeStyle.Badge);
                        break;
                    }
                }
            }
        }

        private static void DrawFeatureRow(Painter draw, PipelineToolDriver driver, PipelineFeatureAsset feature, int index, bool selected, float textY, float right,
            RenderQualityTier tier, Pass pass)
        {
            RowStyle style = _rowStyles[(int)(feature.Enabled ? RowState.On : RowState.Off)];
            Rect box = Rect.FromXYWH(1.0f, RowHeight * 0.5f - 6.0f, 12.0f, 12.0f);
            draw.Rect(box, style.Mark, 2.0f);
            if (feature.Enabled)
                draw.RectFilled(Rect.FromXYWH(box.min.x + 2.0f, box.min.y + 2.0f, 8.0f, 8.0f), style.Mark, 1.0f);
            if ((Gui.HitArea("##enabled" + index, Rect.FromXYWH(box.min.x - 1.0f, box.min.y - 4.0f, 15.0f, 20.0f)) & Result.Clicked) != 0)
                driver.Edit(feature.Id, f => f.Enabled = !f.Enabled);
            Color32 color = StatusOf(driver, feature, tier).Color;
            Color32 dim = Style.Color(StyleColor.TextDim);
            TintIf(TypeIcon(PipelineTypes.Find(feature.Type)), pass == Pass.Skipped, dim).Draw(draw, new Vector2(22.0f, RowHeight * 0.5f), 12.0f);
            Color32 text = selected ? Style.Color(StyleColor.TextSelected) : pass == Pass.Skipped ? dim : Style.Color(StyleColor.Text);
            draw.Text(new Vector2(32.0f, textY), text, FeatureLabel(feature));
            DrawBadge(draw, right - 26.0f, feature.Enabled ? "On" : "Off", style.Text, style.Badge);
            draw.CircleFilled(new Vector2(right - 8.0f, RowHeight * 0.5f), 3.5f, color);
        }

        // The state colours of a feature or code row: its tint, the Enabled box, and the badge.
        private enum RowState { On, Off, HeldOn, HeldOff }

        private readonly record struct RowStyle(Color32 Mark, Color32 Wash, Color32 Badge, Color32 Text);

        // A code row's Enabled box, in its row state's colour (green or grey for the code's own state, teal-green or brick
        // when this pipeline holds it). Clicking stores the opposite of what it shows.
        private static void DrawCodeEnabled(Painter draw, PipelineToolDriver driver, RenderFeatureInstanceInfo code, int index)
        {
            bool? stored = driver.Draft.CodeEnabledState(code.Key);
            bool shown = stored ?? code.State == RenderFeatureState.Enabled;
            Color32 mark = _rowStyles[(int)(stored switch { true => RowState.HeldOn, false => RowState.HeldOff, null => shown ? RowState.On : RowState.Off })].Mark;
            Rect box = Rect.FromXYWH(1.0f, RowHeight * 0.5f - 6.0f, 12.0f, 12.0f);
            draw.Rect(box, mark, 2.0f);
            if (shown)
                draw.RectFilled(Rect.FromXYWH(box.min.x + 2.0f, box.min.y + 2.0f, 8.0f, 8.0f), mark, 1.0f);
            Result hit = Gui.HitArea("##codeenabled" + index, Rect.FromXYWH(box.min.x - 1.0f, box.min.y - 4.0f, 15.0f, 20.0f));
            if ((hit & Result.Hovered) != 0)
                Gui.Tooltip(stored is null ? $"Its code has it {(shown ? "on" : "off")}; click to hold it {(shown ? "off" : "on")} in this pipeline"
                    : $"Held {(shown ? "on" : "off")} by this pipeline while it's active; right-click the row for Use Code's State");
            if ((hit & Result.Clicked) != 0)
                driver.SetCodeEnabled(code.Key, !shown);
        }

        // The eye at the right of a row: open when it runs in the preview's view kind at the current tier, crossed when
        // it's skipped (or fails, in red).
        private static void DrawEye(Painter draw, float right, Pass pass)
        {
            Color32 color = pass switch
            {
                Pass.Runs => Style.Color(StyleColor.Icon),
                Pass.Failed => _failed,
                _ => Faded(Style.Color(StyleColor.TextDim)),
            };
            draw.Icon(pass == Pass.Runs ? Icon.Eye : Icon.EyeOff, new Vector2(right + 8.0f, RowHeight * 0.5f), 12.0f, color);
        }

        private static Color32 Faded(Color32 color) => new(color.r, color.g, color.b, (byte)(color.a * 0.75f));

        private static ComponentIcon TintIf(ComponentIcon icon, bool tint, Color32 color) => tint ? new ComponentIcon(icon.Icon, icon.Texture, color) : icon;

        // A feature type's icon from [RenderFeature(Icon, IconColor)] (or TypeInfo.Icon): a built-in icon name or a
        // project image, in the pipeline colour unless the type sets one.
        public static ComponentIcon TypeIcon(RenderFeatureTypeInfo? type)
        {
            string? name = type is { Icon.Length: > 0 } ? type.Icon : null;
            string? color = type is { IconColor.Length: > 0 } ? type.IconColor : null;
            ComponentIcon icon = ComponentIcons.Resolve(name, color, Icon.Effects);
            return icon.Texture is null && color is null ? new ComponentIcon(icon.Icon, null, AssetIndex.PipelineColor) : icon;
        }

        // Whether a core, feature or code row runs in a view of this kind at this tier, and why not.
        private (Pass Pass, string Why) PassOf(PipelineToolDriver driver, Row row, RenderQualityTier tier, RenderViewKinds kind)
        {
            switch (row.Kind)
            {
                case RowKind.Core when row.Entry is { } entry:
                    if (!entry.Enabled)
                        return (Pass.Skipped, "turned off in the base pipeline");
                    if ((entry.Views & kind) == 0)
                        return (Pass.Skipped, $"it doesn't run in {kind} views");
                    if (entry.MinimumTier > tier)
                        return (Pass.Skipped, $"it needs the {entry.MinimumTier} tier");
                    return (Pass.Runs, string.Empty);
                case RowKind.Feature when row.Feature is { } feature:
                {
                    RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
                    if (type is null || !type.Creatable || !PipelineTypes.Allows(type, feature.Gap))
                        return (Pass.Failed, StatusOf(driver, feature, tier).Text);
                    if (!feature.Enabled)
                        return (Pass.Skipped, "disabled");
                    RenderViewKinds views = (feature.Views == 0 ? type.Views : feature.Views) & type.Views;
                    if ((views & kind) == 0)
                        return (Pass.Skipped, $"it doesn't run in {kind} views");
                    if (!feature.RunsAt(tier))
                        return (Pass.Skipped, tier < feature.MinTier ? $"it needs the {feature.MinTier} tier" : $"it's off at the {tier} tier");
                    ulong handle = PipelineRuntime.HandleOf(driver.Guid, feature.Id);
                    if (handle != 0 && RenderFeatures.GetState(handle) == RenderFeatureState.Failed)
                        return (Pass.Failed, "it failed: see the Console");
                    if (handle != 0 && _stageSkipped.Contains(handle))
                        return (Pass.Skipped, "the stage preview stops before it");
                    return (Pass.Runs, string.Empty);
                }
                case RowKind.Code when row.Code is { } code:
                    if (code.State == RenderFeatureState.Failed)
                        return (Pass.Failed, "it failed: see the Console");
                    if (code.State != RenderFeatureState.Enabled)
                        return (Pass.Skipped, driver.IsActive && driver.Draft.CodeEnabledState(code.Key) == false ? "this pipeline holds it off" : "its code turned it off");
                    if ((code.Views & kind) == 0)
                        return (Pass.Skipped, $"it doesn't run in {kind} views");
                    if (_stageSkipped.Contains(code.Handle))
                        return (Pass.Skipped, "the stage preview stops before it");
                    return (Pass.Runs, string.Empty);
            }
            return (Pass.Runs, string.Empty);
        }

        private static void DrawBadge(Painter draw, float right, string text, Color32 color) =>
            DrawBadge(draw, right, text, color, Style.Color(StyleColor.SegmentBg));

        private static void DrawBadge(Painter draw, float right, string text, Color32 color, Color32 background)
        {
            Vector2 measure = Gui.MeasureText(text);
            float x = right + 14.0f - measure.x - 8.0f;
            draw.RectFilled(Rect.FromXYWH(x - 4.0f, RowHeight * 0.5f - 8.0f, measure.x + 8.0f, 16.0f), background, 8.0f);
            draw.Text(new Vector2(x, MathF.Round((RowHeight - measure.y) * 0.5f)), color, text);
        }

        private void TrackDrag(PipelineFeatureAsset feature)
        {
            _dragSeen = true;
            float y = Gui.MousePosition.y;
            if (_dragging != feature.Id)
            {
                _dragging = feature.Id;
                _dragAnchor = y;
                return;
            }
            Selected = "f:" + feature.Id;
            if (y - _dragAnchor > RowHeight)
            {
                _pendingStep = 1;
                _dragAnchor += RowHeight;
            }
            else if (y - _dragAnchor < -RowHeight)
            {
                _pendingStep = -1;
                _dragAnchor -= RowHeight;
            }
        }

        // Whether a feature runs right now, and why not.
        public static (string Text, Color32 Color) StatusOf(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderQualityTier tier)
        {
            RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
            if (type is null)
                return ("Not running: no feature type with this id is registered (are the scripts built?)", _failed);
            if (!type.Creatable)
                return ("Not running: the type can only be added from code", _failed);
            if (!PipelineTypes.Allows(type, feature.Gap))
                return ($"Not running: the type isn't allowed at {_gapNames[(int)feature.Gap]}", _failed);
            if (!feature.Enabled)
                return ("Disabled", Style.Color(StyleColor.TextDim));
            if (!feature.RunsAt(tier))
                return (tier < feature.MinTier ? $"Off at the {tier} tier (it needs {feature.MinTier})" : $"Off at the {tier} tier", _waiting);
            if (!driver.IsActive)
                return ("Not running: no view runs this pipeline (Project Settings > Rendering)", Style.Color(StyleColor.TextDim));
            ulong handle = PipelineRuntime.HandleOf(driver.Guid, feature.Id);
            if (handle == 0)
                return (driver.HasPendingChanges && !driver.AutoApply ? "Not running until Save (Auto Apply is off)" : "Not running", _waiting);
            return RenderFeatures.GetState(handle) switch
            {
                RenderFeatureState.Failed => ("Failed: see the Console; edit it to retry", _failed),
                RenderFeatureState.Enabled => ("Running", _running),
                _ => ("Not running", _waiting),
            };
        }

        private string TooltipOf(PipelineToolDriver driver, Row row, RenderQualityTier tier, RenderViewKinds kind)
        {
            (Pass pass, string why) = PassOf(driver, row, tier, kind);
            string preview = pass switch
            {
                Pass.Runs => $"\nRuns in {kind} views at the {tier} tier",
                Pass.Failed => $"\nNot running: {why}",
                _ => $"\nSkipped in {kind} views at the {tier} tier: {why}",
            };
            if (!driver.IsActive && row.Kind != RowKind.Code)
                preview += "\nThe pipeline isn't active, so no view runs it yet";
            return TooltipText(driver, row, tier) + preview;
        }

        private static string TooltipText(PipelineToolDriver driver, Row row, RenderQualityTier tier)
        {
            switch (row.Kind)
            {
                case RowKind.Core when row.Entry is { } entry:
                    return $"{entry.Name}\nPart of the base pipeline: it can't be moved or removed.\nRuns for {KindsText(entry.Views)}"
                        + (entry.MinimumTier > RenderQualityTier.Low ? $"\nNeeds the {entry.MinimumTier} tier" : string.Empty);
                case RowKind.Feature when row.Feature is { } feature:
                {
                    RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
                    RenderViewKinds views = feature.Views == 0 ? type?.Views ?? RenderViewKinds.All : feature.Views;
                    string name = feature.Name.Length > 0 ? $" \"{feature.Name}\"" : string.Empty;
                    return $"{type?.DisplayName ?? feature.Type}{name}\n{feature.Type}\nRuns at {_gapNames[(int)feature.Gap]} for {KindsText(views)}"
                        + (feature.MinTier > RenderQualityTier.Low ? $", from the {feature.MinTier} tier" : string.Empty)
                        + $"\n{StatusOf(driver, feature, tier).Text}\nDrag to reorder; right-click for more.";
                }
                case RowKind.Code when row.Code is { } code:
                    return $"{code.Key}\nAdded by Code (module {code.Owner}): its code sets its gap and views; settings and an Enabled state stored here replace the code's.\n"
                        + $"Runs at {_gapNames[(int)code.Gap]} for {KindsText(code.Views)} ({code.State})";
            }
            return string.Empty;
        }

        public static string KindsText(RenderViewKinds kinds)
        {
            if ((kinds & RenderViewKinds.All) == RenderViewKinds.All)
                return "every view";
            return string.Join(", ", _kinds.Where(k => (kinds & k) != 0).Select(k => k.ToString()));
        }

        public static string GapName(RenderGap gap) => _gapNames[(int)gap];

        // ------------------------------------------------------------
        // Tags and preview
        // ------------------------------------------------------------
        private void DrawTags(PipelineToolDriver? driver)
        {
            if (driver is null || ProjectService.Assets is not { } assets)
                return;
            Gui.Space(EditorStyle.BarGap);
            using (Gui.Card("##pipeline_tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                _tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
        }

        private void DrawPreview(Vector2 size)
        {
            using (Gui.Card("##pipeline_preview", "Preview", Icon.Eye, null, Style.Color(StyleColor.Icon)))
            {
                DrawPreviewOptions();
                Vector2 viewSize = new(MathF.Max(Gui.AvailableSize.x, 64.0f), size.y);
                using var canvas = Gui.Canvas("##" + _id + "_preview", viewSize);
                using var region = Gui.Region("##preview_region", Rect.FromXYWH(0.0f, 0.0f, viewSize.x, viewSize.y), out _);
                if (!region.IsOpen)
                    return;
                _viewState.TextureId = _view;
                Gui.SceneView("##" + _id + "_view", ref _viewState, "No 3D renderer", viewSize);
                Navigate();
                RenderPreview();
                DrawPreviewOverlay(viewSize);
            }
        }

        // Right- or left-drag orbits, middle-drag pans and the wheel zooms, like the Scene panel. The first one takes
        // over from the Scene panel's camera.
        private void Navigate()
        {
            Vector2 orbit = new(_viewState.DragRight.x + _viewState.DragLeft.x, _viewState.DragRight.y + _viewState.DragLeft.y);
            Vector2 pan = _viewState.DragMiddle;
            float wheel = _viewState.Hovered ? _viewState.Wheel : 0.0f;
            if (orbit.x == 0.0f && orbit.y == 0.0f && pan.x == 0.0f && pan.y == 0.0f && wheel == 0.0f)
                return;
            if (_follow)
            {
                SceneCamera(out Vector3 eye, out Vector3 target, out _, out _);
                LookFrom(eye, target);
            }
            _yaw += orbit.x * 0.01f;
            _pitch = Math.Clamp(_pitch + orbit.y * 0.01f, -1.5f, 1.5f);
            if (pan.x != 0.0f || pan.y != 0.0f)
            {
                (float sinYaw, float cosYaw) = (MathF.Sin(_yaw), MathF.Cos(_yaw));
                (float sinPitch, float cosPitch) = (MathF.Sin(_pitch), MathF.Cos(_pitch));
                float scale = _distance * 0.002f;
                float dx = -pan.x * scale;
                float dy = pan.y * scale;
                _pivot = new Vector3(
                    _pivot.x + cosYaw * dx - sinPitch * sinYaw * dy,
                    _pivot.y + cosPitch * dy,
                    _pivot.z + sinYaw * dx + sinPitch * cosYaw * dy);
            }
            if (wheel != 0.0f)
                _distance = Math.Clamp(_distance * MathF.Pow(0.9f, wheel), 0.5f, 200.0f);
        }

        private void LookFrom(Vector3 eye, Vector3 target)
        {
            _follow = false;
            float dx = eye.x - target.x;
            float dy = eye.y - target.y;
            float dz = eye.z - target.z;
            float distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (distance < 1e-4f)
                return;
            _pivot = target;
            _distance = Math.Clamp(distance, 0.5f, 200.0f);
            _yaw = MathF.Atan2(dx, -dz);
            _pitch = Math.Clamp(MathF.Asin(Math.Clamp(dy / distance, -1.0f, 1.0f)), -1.5f, 1.5f);
        }

        // Frames the selected actors' bounds, or the origin when nothing is selected.
        public void FrameSelection()
        {
            if (_follow)
            {
                SceneCamera(out Vector3 eye, out Vector3 target, out _, out _);
                LookFrom(eye, target);
            }
            WorldBounds? bounds = null;
            foreach (WorldBox box in SelectionBoxes.Current)
                bounds = bounds is { } b ? b.Union(box.Bounds) : box.Bounds;
            if (bounds is { } found)
            {
                Vector3 size = found.Size;
                float radius = MathF.Max(0.25f, 0.5f * MathF.Sqrt(size.x * size.x + size.y * size.y + size.z * size.z));
                _pivot = found.Center;
                _distance = Math.Clamp(radius * 2.5f, 0.5f, 200.0f);
            }
            else
            {
                _pivot = _defaultPivot;
                _distance = 8.0f;
            }
        }

        public void ResetView()
        {
            LookFrom(new Vector3(-4.0f, 2.0f, -3.0f), _defaultPivot);
        }

        private void DrawPreviewOverlay(Vector2 size)
        {
            Painter draw = Gui.Draw;
            float tiersWidth = MathF.Min(184.0f, size.x - 8.0f);
            DrawTierCells(draw, tiersWidth, 4.0f, 4.0f);
            float buttonsWidth = Gui.MeasureText("Reset").x + Gui.MeasureText("Frame").x + Gui.MeasureText("Follow").x + 16.0f + 64.0f + 4.0f;
            float y = tiersWidth + buttonsWidth + 12.0f > size.x ? RowHeight + 10.0f : 4.0f;
            bool labels = buttonsWidth + 8.0f <= size.x;
            float x = size.x - 4.0f;
            if (OverlayButton("##preview_reset", ref x, y, labels ? Icon.None : Icon.Camera, labels ? "Reset" : null, false, "Reset: go back to the default view"))
                ResetView();
            if (OverlayButton("##preview_frame", ref x, y, Icon.SceneGrid, labels ? "Frame" : null, false, "Frame the selected actors (or the origin)"))
                FrameSelection();
            if (OverlayButton("##preview_follow", ref x, y, Icon.Link, labels ? "Follow" : null, _follow,
                _follow ? "Following the Scene panel's camera: drag in the preview to take over" : "Follow the Scene panel's camera again"))
                _follow = !_follow;
            string hint = _follow ? "Following the Scene camera: drag to take over" : "Right-drag orbit, middle-drag pan, wheel zoom";
            Vector2 measure = Gui.MeasureText(hint);
            if (StagePreview)
                DrawStageRow(draw, size, measure.y + 10.0f);
            if (measure.x + 16.0f > size.x)
                return;
            Rect back = Rect.FromXYWH(4.0f, size.y - measure.y - 10.0f, measure.x + 10.0f, measure.y + 6.0f);
            draw.RectFilled(back, new Color32(20, 22, 26, 170), 3.0f);
            draw.Text(new Vector2(back.min.x + 5.0f, back.min.y + 3.0f), Style.Color(StyleColor.TextDim), hint);
        }

        // The stage preview's row above the hint: the cut's label on the left, Before / After on the right.
        private void DrawStageRow(Painter draw, Vector2 size, float hintHeight)
        {
            float top = size.y - hintHeight - RowHeight - 6.0f;
            float right = size.x - 4.0f;
            if (OverlayButton("##stage_after", ref right, top, Icon.None, "After", StageAfter, "Show the frame right after the selected feature runs"))
                StageAfter = true;
            if (OverlayButton("##stage_before", ref right, top, Icon.None, "Before", !StageAfter, "Show the frame before the selected feature runs"))
                StageAfter = false;
            string stage = StageLabel();
            Vector2 stageSize = Gui.MeasureText(stage);
            if (stageSize.x + 14.0f > right)
                return;
            Rect label = Rect.FromXYWH(4.0f, top + MathF.Round((RowHeight - stageSize.y - 6.0f) * 0.5f), stageSize.x + 10.0f, stageSize.y + 6.0f);
            draw.RectFilled(label, new Color32(20, 22, 26, 200), 3.0f);
            draw.Text(new Vector2(label.min.x + 5.0f, label.min.y + 3.0f), _stageFeature != 0 ? Style.Color(StyleColor.Text) : Style.Color(StyleColor.TextDim), stage);
        }

        private static bool OverlayButton(string id, ref float right, float top, Icon icon, string? label, bool on, string tooltip)
        {
            float width = label is null ? RowHeight + 4.0f : Gui.MeasureText(label).x + (icon == Icon.None ? 16.0f : 32.0f);
            right -= width;
            bool clicked = ToggleButton.Draw(Gui.Draw, id, Rect.FromXYWH(right, top, width, RowHeight), icon, null, label, null, tooltip, on, true,
                ToggleDot.None).Clicked();
            right -= 2.0f;
            return clicked;
        }

        internal static void SceneCamera(out Vector3 eye, out Vector3 target, out Vector3 up, out float fov)
        {
            if (ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault() is { } scene)
            {
                scene.GetCamera(out eye, out target, out up, out fov);
                return;
            }
            eye = new Vector3(-4.0f, 2.0f, -3.0f);
            target = _defaultPivot;
            up = new Vector3(0.0f, 1.0f, 0.0f);
            fov = 0.9f;
        }

        private void DrawPreviewOptions()
        {
            float width = MathF.Max(Gui.AvailableSize.x, 96.0f);
            float stageWidth = Gui.MeasureText("Stage Preview").x + 32.0f;
            float iconWidth = RowHeight + 4.0f;
            bool stageLabel = 70.0f * 2.0f + 8.0f + stageWidth <= width;
            bool kindLabels = stageLabel || 70.0f * 2.0f + 8.0f + iconWidth <= width;
            float cell = kindLabels ? 70.0f : RowHeight + 10.0f;
            if (!stageLabel)
                stageWidth = iconWidth;
            using var canvas = Gui.Canvas("##preview_options", new Vector2(width, RowHeight + 4.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 1.0f, cell * 2.0f + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            if (ToggleButton.Draw(draw, "##kind_scene", Rect.FromXYWH(1.0f, 2.0f, cell, RowHeight), Icon.SceneGrid, null, kindLabels ? "Scene" : null, null,
                "Preview a Scene view (through the Scene panel's camera)", PreviewKind == RenderViewKinds.Scene, true, ToggleDot.None).Clicked())
                PreviewKind = RenderViewKinds.Scene;
            if (ToggleButton.Draw(draw, "##kind_game", Rect.FromXYWH(1.0f + cell, 2.0f, cell, RowHeight), Icon.Game, null, kindLabels ? "Game" : null, null,
                "Preview a Game view (through the main camera)", PreviewKind == RenderViewKinds.Game, true, ToggleDot.None).Clicked())
                PreviewKind = RenderViewKinds.Game;
            if (ToggleButton.Draw(draw, "##stage_preview", Rect.FromXYWH(width - stageWidth - 1.0f, 2.0f, stageWidth, RowHeight), Icon.Stack, null,
                stageLabel ? "Stage Preview" : null, null, StagePreview ? "Stage preview is on: the preview stops at the selected feature; click to show the full frame"
                    : "Stage preview: show the frame before or after the selected feature", StagePreview, true, ToggleDot.None).Clicked())
                StagePreview = !StagePreview;
        }

        // The instance the stage preview stops at (0 = none): the selected feature or code row's, or for a gap row the
        // gap's first instance (Before) or its last (After).
        private ulong StageHandle(PipelineToolDriver driver)
        {
            if (!StagePreview || Selected is not { } key)
                return 0;
            if (key.StartsWith("f:", StringComparison.Ordinal))
                return PipelineRuntime.HandleOf(driver.Guid, key[2..]);
            if (key.StartsWith("x:", StringComparison.Ordinal))
                return ulong.TryParse(key[2..], out ulong handle) ? handle : 0;
            if (key.StartsWith("g:", StringComparison.Ordinal) && int.TryParse(key[2..], out int gap))
            {
                List<RenderFeatureInstanceInfo> inGap = RenderFeatures.GetInstances().Where(i => (int)i.Gap == gap).ToList();
                return inGap.Count == 0 ? 0 : StageAfter ? inGap[^1].Handle : inGap[0].Handle;
            }
            return 0;
        }

        // The instances the stage preview skips: those after the cut in run order (the renderer's instance order).
        private void UpdateStageSkipped(ulong cut)
        {
            _stageSkipped.Clear();
            if (cut == 0)
                return;
            List<RenderFeatureInstanceInfo> instances = RenderFeatures.GetInstances();
            int index = instances.FindIndex(i => i.Handle == cut);
            if (index < 0)
                return;
            for (int i = StageAfter ? index + 1 : index; i < instances.Count; ++i)
                _stageSkipped.Add(instances[i].Handle);
        }

        private string StageLabel()
        {
            if (_stageFeature == 0)
                return Selected is { } key && key.StartsWith("c:", StringComparison.Ordinal) ? "Stage preview: base pipeline rows always run; select a feature"
                    : "Stage preview: select a feature";
            RenderFeatureInstanceInfo? instance = RenderFeatures.GetInstances().FirstOrDefault(i => i.Handle == _stageFeature);
            string name = instance is not null ? CodeLabel(instance) : _stageFeature.ToString();
            return (_stageMode == SceneViews.StageAfter ? "After " : "Before ") + name;
        }

        private static void DrawTierRow(float width)
        {
            using var canvas = Gui.Canvas("##tier_row", new Vector2(width, RowHeight));
            DrawTierCells(canvas.Draw, width, -2.0f);
        }

        // Low / Medium / High: the tier the renderer runs while editing (every view; not saved). Clicking the chosen one
        // again goes back to the project's tier.
        private static void DrawTierCells(Painter draw, float width, float top, float? left = null)
        {
            float cell = MathF.Min(56.0f, (width - 12.0f) / 3.0f);
            float x = left ?? width - cell * 3.0f - 3.0f;
            draw.RectFilled(Rect.FromXYWH(x - 1.0f, top + 1.0f, cell * 3.0f + 2.0f, RowHeight + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            for (int i = 0; i < 3; i++)
            {
                RenderQualityTier tier = (RenderQualityTier)i;
                bool on = PipelineRuntime.Tier == tier;
                string tip = PipelineRuntime.EditorTier == tier ? $"Previewing the {tier} tier; click to go back to the project's tier ({PipelineRuntime.ProjectTier})"
                    : $"Run every view at the {tier} tier while editing (not saved; the project runs {PipelineRuntime.ProjectTier})";
                if (ToggleButton.Draw(draw, "##tier" + i, Rect.FromXYWH(x + i * cell, top + 2.0f, cell, RowHeight), Icon.None, null, _tierNames[i], null, tip, on, true,
                    PipelineRuntime.EditorTier == tier ? ToggleDot.Accent : ToggleDot.None).Clicked())
                    PipelineRuntime.EditorTier = PipelineRuntime.EditorTier == tier ? null : tier;
            }
        }

        private void RenderPreview()
        {
            int width = _viewState.PixelWidth;
            int height = _viewState.PixelHeight;
            if (SceneViews.HasRenderer() == 0 || width <= 0 || height <= 0)
                return;
            if (_view == 0)
            {
                _view = SceneViews.Create(width, height);
                (_viewWidth, _viewHeight) = (width, height);
                _viewFlags = uint.MaxValue;
                (_stageFeature, _stageMode) = (0, SceneViews.StageNone);
            }
            else if (width != _viewWidth || height != _viewHeight)
            {
                SceneViews.Resize(_view, width, height);
                (_viewWidth, _viewHeight) = (width, height);
            }
            if (_view == 0)
                return;
            uint flags = PreviewKind == RenderViewKinds.Game ? SceneViews.FlagUseMainCamera : ActorEditorState.ShowHidden ? 0u : SceneViews.FlagHideEditorHidden;
            if (flags != _viewFlags)
            {
                SceneViews.SetFlags(_view, flags);
                _viewFlags = flags;
            }
            ulong stage = Driver is { } driver ? StageHandle(driver) : 0;
            uint mode = stage == 0 ? SceneViews.StageNone : StageAfter ? SceneViews.StageAfter : SceneViews.StageBefore;
            if (stage != _stageFeature || mode != _stageMode)
            {
                SceneViews.SetStage(_view, stage, mode);
                (_stageFeature, _stageMode) = (stage, mode);
                if (LogStage)
                    Debug.Log($"[Debug] Pipeline stage preview: {(stage == 0 ? "full frame" : StageLabel())} (instance {stage}, {_stageSkipped.Count} skipped)");
            }
            SceneViews.Camera camera = default;
            SceneCamera(out Vector3 eye, out Vector3 target, out Vector3 up, out float fov);
            if (!_follow)
            {
                float cosPitch = MathF.Cos(_pitch);
                target = _pivot;
                eye = new Vector3(
                    _pivot.x + _distance * cosPitch * MathF.Sin(_yaw),
                    _pivot.y + _distance * MathF.Sin(_pitch),
                    _pivot.z - _distance * cosPitch * MathF.Cos(_yaw));
                up = new Vector3(0.0f, 1.0f, 0.0f);
            }
            camera.Eye = eye;
            camera.Target = target;
            camera.Up = up;
            camera.FovY = fov;
            camera.NearZ = 0.1f;
            camera.FarZ = 500.0f;
            camera.ClearColor = new Color(0.16f, 0.18f, 0.22f, 1.0f);
            SceneViews.SetCamera(_view, &camera);
        }

        private void ReleaseView()
        {
            if (_view == 0)
                return;
            SceneViews.Destroy(_view);
            _view = 0;
            (_stageFeature, _stageMode) = (0, SceneViews.StageNone);
            _viewState = default;
        }

        // ------------------------------------------------------------
        // Properties
        // ------------------------------------------------------------
        // The strip stays while a pipeline is open, so the properties don't move between selections; it lists only the
        // tabs the selection has content for (All always).
        private void DrawTabs(TabEdge edge, float height)
        {
            bool[] visible = VisibleTabs();
            List<SideTab> tabs = new(_tabNames.Length);
            List<int> indices = new(_tabNames.Length);
            for (int i = 0; i < _tabNames.Length; i++)
            {
                if (!visible[i])
                    continue;
                tabs.Add(new SideTab(_tabNames[i], _tabIcons[i], i == 3 ? AssetIndex.PipelineColor : null) { DividerBefore = indices.Count == 1 });
                indices.Add(i);
            }
            int shown = indices.IndexOf(ShownTab);
            int selected = shown;
            SideTabs.Draw("##pipeline_tabs", height, edge, tabs, ref selected);
            if (selected != shown && selected >= 0 && selected < indices.Count)
                Tab = indices[selected];
        }

        // Which property tabs the selection has: a feature General, Tiers and, when its type has any, Slots and Settings
        // (every tab for an unregistered type); a code instance General and Settings; anything else only All.
        private bool[] VisibleTabs()
        {
            bool[] visible = new bool[_tabNames.Length];
            visible[0] = true;
            if (SelectedFeature is { } feature)
            {
                RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
                visible[1] = true;
                visible[2] = type is null || type.Slots.Count > 0;
                visible[3] = type is null || type.Settings.Count > 0;
                visible[4] = true;
            }
            else if (SelectedCode is { } code)
            {
                RenderFeatureTypeInfo? type = PipelineTypes.All.FirstOrDefault(t => t.Handle == code.Type);
                visible[1] = true;
                visible[3] = type is null || type.Settings.Count > 0;
            }
            return visible;
        }

        // The tab the properties show: Tab when the selection has it, else All (Tab is kept for the next selection that has it).
        private int ShownTab => Tab >= 0 && Tab < _tabNames.Length && VisibleTabs()[Tab] ? Tab : 0;

        private RenderFeatureInstanceInfo? SelectedCode =>
            Selected is { } key && key.StartsWith("x:", StringComparison.Ordinal) ? CodeInstances().FirstOrDefault(c => "x:" + c.Handle == key) : null;

        private void DrawProperties(PipelineToolDriver? driver)
        {
            if (driver is null)
                return;
            using AssetPicker.ReferrerScope referrer = AssetPicker.Referrer(driver.Path);
            if (driver.Error is not null)
            {
                Gui.Label(driver.Error);
                return;
            }
            string key = Selected ?? string.Empty;
            if (key.StartsWith("f:", StringComparison.Ordinal) && driver.Find(key[2..]) is { } feature)
                DrawFeature(driver, feature);
            else if (key.StartsWith("g:", StringComparison.Ordinal) && SelectedGap is RenderGap gap)
                DrawGap(driver, gap);
            else if (key.StartsWith("c:", StringComparison.Ordinal) && Layout(driver.Draft.Base).FirstOrDefault(e => e.Name == key[2..]) is { } entry)
                DrawCore(driver, entry);
            else if (SelectedCode is { } code)
                DrawCode(driver, code, ShownTab);
            else
                Gui.Label(driver.Draft.Features.Count == 0 ? "No features yet: Add Feature... adds one." : "Select a feature in the tree.");
        }

        private static void DrawTitle(Icon icon, Color32 color, string title, string detail) =>
            DrawTitle(new ComponentIcon(icon, null, color), title, detail);

        private static void DrawTitle(ComponentIcon icon, string title, string detail)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var canvas = Gui.Canvas("##kind", new Vector2(16.0f, 18.0f)))
                    icon.Draw(canvas.Draw, new Vector2(8.0f, 9.0f), 14.0f);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(title);
                Gui.FlexibleSpace();
                Gui.Label(detail);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private void DrawGap(PipelineToolDriver driver, RenderGap gap)
        {
            DrawTitle(Icon.Stack, AssetIndex.PipelineColor, _gapNames[(int)gap], "Gap");
            using (Gui.Card("##pipeline_gap", "Gap", Icon.Info, null, Style.Color(StyleColor.Icon)))
            {
                Gui.Label(gap switch
                {
                    RenderGap.AfterOpaque => "After the opaque scene, before the post stack.",
                    RenderGap.BeforePost => "Right before the post stack.",
                    RenderGap.AfterPost => "After the post stack, before the editor grid.",
                    RenderGap.BeforeLighting => "Before the scene is lit. Its colour isn't finished here.",
                    _ => "Over everything the view draws (after the grid and debug lines).",
                });
                Gui.PropertyLabel("Features", driver.Draft.InGap(gap).Count().ToString());
                if (Gui.Button("Add Feature..."))
                    OpenAddMenu(driver);
            }
        }

        private void DrawCore(PipelineToolDriver driver, RenderPipelineEntry entry)
        {
            DrawTitle(Icon.Lock, Style.Color(StyleColor.TextDim), entry.Name, "Base pipeline");
            using (Gui.Card("##pipeline_core", "Base Feature", Icon.Info, null, Style.Color(StyleColor.Icon)))
            {
                Gui.Label($"Part of the base pipeline ({driver.Draft.Base}): it can't be moved, removed or turned off here.");
                Gui.PropertyLabel("Runs", entry.Scope switch
                {
                    RenderPipelineScope.BeforeViews => "Once a frame, before the views",
                    RenderPipelineScope.View => "For each view",
                    _ => "Once a frame, after the views",
                });
                Gui.PropertyLabel("Views", KindsText(entry.Views));
                Gui.PropertyLabel("Minimum Tier", entry.MinimumTier.ToString());
            }
            if (entry.Name == PipelineAsset.OutputTransformKey)
                DrawOutputTransform(driver);
        }

        private void DrawEditTier()
        {
            int scope = EditTier is RenderQualityTier editing ? (int)editing + 1 : 0;
            if (Gui.Combo("Editing", ref scope, new[] { "Feature Values", "Low Tier", "Medium Tier", "High Tier" }))
                EditTier = scope == 0 ? null : (RenderQualityTier)(scope - 1);
            Gui.Tooltip("Feature values apply at every tier; a tier's values replace them at that tier only");
        }

        private void DrawOutputTransform(PipelineToolDriver driver)
        {
            RenderFeatureTypeInfo? section = PipelineTypes.Section(Moods.OutputSection);
            if (section?.Settings.FirstOrDefault(s => s.Name == PipelineAsset.TonemapSetting) is not { } setting)
                return;
            using var card = Gui.Card("##pipeline_settings", "Settings", Icon.Settings, null, AssetIndex.PipelineColor);
            DrawEditTier();
            const string key = PipelineAsset.OutputTransformKey;
            float[]? own = driver.Draft.CodeSetting(key, setting.Name, EditTier);
            Span<float> value = stackalloc float[1];
            value[0] = (own ?? driver.Draft.CodeSetting(key, setting.Name) ?? SettingFields.Default(section, setting))[0];
            string label = own is not null ? setting.DisplayName + " *" : setting.DisplayName;
            MoodBadge badge = MoodBadge.Begin();
            bool changed = SettingFields.Draw(setting, label, value);
            badge.Draw(section.Id, setting, label);
            if (Gui.TakeRowRightClick() && own is not null)
                driver.ResetCodeSetting(key, setting.Name, EditTier);
            Gui.Tooltip(own is not null ? "Set here (*); right-click the row to reset it" : EditTier is null
                ? "The engine's default" : "Shows the feature value");
            if (changed)
                driver.SetCodeSetting(key, setting.Name, value.ToArray(), EditTier);
        }

        private static void DrawCode(PipelineToolDriver driver, RenderFeatureInstanceInfo code, int tab)
        {
            RenderFeatureTypeInfo? type = PipelineTypes.All.FirstOrDefault(t => t.Handle == code.Type);
            DrawTitle(TypeIcon(type), CodeLabel(code), "Added by Code");
            if (tab is 0 or 1)
            {
                using (Gui.Card("##pipeline_code", "Added by Code", Icon.Info, null, Style.Color(StyleColor.Icon)))
                {
                    Gui.Label("Added from code: its code sets the gap and views.");
                    Gui.Tooltip("Settings stored in this pipeline (*) replace the code's values each time the instance is added");
                    Gui.PropertyLabel("Key", code.Key);
                    Gui.PropertyLabel("Module", code.Owner.ToString());
                    Gui.PropertyLabel("Gap", _gapNames[(int)code.Gap]);
                    Gui.PropertyLabel("Views", KindsText(code.Views));
                    Gui.PropertyLabel("State", code.State.ToString());
                    bool? stored = driver.Draft.CodeEnabledState(code.Key);
                    int mode = stored switch { true => 1, false => 2, _ => 0 };
                    if (Gui.Combo(stored is null ? "Enabled" : "Enabled *", ref mode, _codeEnabledModes))
                        driver.SetCodeEnabled(code.Key, mode switch { 1 => true, 2 => false, _ => null });
                    Gui.Tooltip("Code's: its code turns it on and off. On or Off: this pipeline holds it there while it's active, whatever its code asks");
                }
            }
            if (tab is 0 or 3)
                DrawCodeSettings(driver, code, type);
        }

        private static readonly string[] _codeEnabledModes = { "Code's", "On", "Off" };

        private static void DrawCodeSettings(PipelineToolDriver driver, RenderFeatureInstanceInfo code, RenderFeatureTypeInfo? type)
        {
            using var card = Gui.Card("##pipeline_code_settings", "Settings", Icon.Settings, null, AssetIndex.PipelineColor);
            if (type is null || type.Settings.Count == 0)
            {
                Gui.Label(type is null ? "The type isn't registered." : "This type has no settings.");
                return;
            }
            if (!driver.IsActive)
            {
                Gui.Label("Not active: stored values don't run yet.");
                Gui.Tooltip("Assign the pipeline in Project Settings > Rendering");
            }
            Span<float> values = stackalloc float[4];
            foreach (RenderFeatureSettingInfo setting in type.Settings)
            {
                float[]? stored = driver.Draft.CodeSetting(code.Key, setting.Name);
                float[] shown = stored ?? RenderFeatures.GetSetting(code.Handle, setting.Name) ?? SettingFields.Default(type, setting);
                int count = Math.Clamp((int)(setting.Size / 4), 1, 4);
                for (int i = 0; i < count; i++)
                    values[i] = i < shown.Length ? shown[i] : 0.0f;
                Span<float> slice = values[..count];
                string label = stored is not null ? setting.DisplayName + " *" : setting.DisplayName;
                MoodBadge badge = MoodBadge.Begin();
                bool changed = SettingFields.Draw(setting, label, slice);
                badge.Draw(type.Id, setting, label);
                if (Gui.TakeRowRightClick() && stored is not null)
                    driver.ResetCodeSetting(code.Key, setting.Name);
                SettingFields.Hint(type.Id, setting, stored is not null ? $"{setting.Name} is stored in this pipeline (*); right-click the row to go back to the code's value"
                    : $"{setting.Name} shows the instance's value from its code; changing it stores it in this pipeline");
                if (changed)
                    driver.SetCodeSetting(code.Key, setting.Name, slice.ToArray());
            }
        }

        private void DrawFeature(PipelineToolDriver driver, PipelineFeatureAsset feature)
        {
            RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
            DrawTitle(TypeIcon(type), FeatureLabel(feature), feature.Type);
            int tab = ShownTab;
            if (tab is 0 or 1)
                DrawGeneral(driver, feature, type);
            if (tab is 0 or 2)
                DrawSlots(driver, feature, type);
            if (tab is 0 or 3)
                DrawSettings(driver, feature, type);
            if (tab is 0 or 4)
                DrawTiers(driver, feature, type);
        }

        private void DrawGeneral(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureTypeInfo? type)
        {
            using var card = Gui.Card("##pipeline_general", "General", Icon.Info, null, Style.Color(StyleColor.Icon));
            Gui.PropertyLabel("Type", type is null ? feature.Type + " (not registered)" : $"{type.DisplayName} ({type.Id})");
            Gui.PropertyLabel("State", StatusOf(driver, feature, PipelineRuntime.Tier).Text);
            if (_nameFor != feature.Id || _nameSeen != feature.Name)
            {
                _nameFor = feature.Id;
                _nameSeen = feature.Name;
                _name.Text = feature.Name;
            }
            if (Gui.Field("Name", _name) && _name.Text.Trim() != feature.Name)
            {
                string name = _name.Text.Trim();
                driver.Edit(feature.Id, f => f.Name = name);
                _nameSeen = name;
            }
            Gui.Tooltip("Tells two instances of one type apart (optional)");
            bool enabled = feature.Enabled;
            if (Gui.Checkbox("Enabled", ref enabled))
                driver.Edit(feature.Id, f => f.Enabled = enabled);
            List<RenderGap> allowed = RenderGapOrder.Gaps.Where(g => PipelineTypes.Allows(type, g)).ToList();
            int gapIndex = Math.Max(allowed.IndexOf(feature.Gap), 0);
            if (Gui.Combo("Gap", ref gapIndex, allowed.Select(g => _gapNames[(int)g]).ToList()) && allowed[gapIndex] != feature.Gap)
                driver.MoveTo(feature.Id, allowed[gapIndex]);
            Gui.Tooltip("Where in the base pipeline it runs (only the gaps its type allows)");
            int tier = (int)feature.MinTier;
            if (Gui.Combo("Minimum Tier", ref tier, _tierNames))
                driver.Edit(feature.Id, f => f.MinTier = (RenderQualityTier)tier);
            Gui.Tooltip("It doesn't run below this quality tier");
            RenderViewKinds typeViews = type?.Views ?? RenderViewKinds.All;
            bool every = feature.Views == 0;
            if (Gui.Checkbox("Every View Kind", ref every))
                driver.Edit(feature.Id, f => f.Views = every ? 0 : typeViews);
            Gui.Tooltip("Runs for every view kind its type supports");
            if (every)
                return;
            foreach (RenderViewKinds kind in _kinds)
            {
                using (Gui.Disabled((typeViews & kind) == 0))
                {
                    bool on = (feature.Views & kind) != 0;
                    if (Gui.Checkbox(kind + " Views", ref on))
                        driver.Edit(feature.Id, f => f.Views = on ? f.Views | kind : f.Views & ~kind);
                }
            }
        }

        private void DrawSlots(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureTypeInfo? type)
        {
            using var card = Gui.Card("##pipeline_slots", "Slots", Icon.Link, null, Style.Color(StyleColor.Icon));
            if (type is null || type.Slots.Count == 0)
            {
                Gui.Label(type is null ? "The type isn't registered." : "This type has no slots.");
                return;
            }
            IReadOnlyList<RenderFeatureTypeInfo> types = PipelineTypes.All;
            foreach (RenderFeatureSlotInfo slot in type.Slots)
            {
                List<string> values = new() { string.Empty };
                List<string> labels = new() { $"Default ({slot.Default})" };
                foreach (string entry in driver.Draft.EntriesFor(feature, slot, types))
                {
                    if (entry == slot.Default)
                        continue;
                    values.Add(entry);
                    labels.Add(entry);
                }
                string stored = feature.Bindings.GetValueOrDefault(slot.Name, string.Empty);
                int index = values.IndexOf(stored);
                if (index < 0)
                {
                    values.Add(stored);
                    labels.Add(stored + " (not available here)");
                    index = values.Count - 1;
                }
                if (Gui.Combo(slot.Name, ref index, labels.ToArray()) && values[index] != stored)
                {
                    string entry = values[index];
                    driver.Edit(feature.Id, f =>
                    {
                        if (entry.Length == 0)
                            f.Bindings.Remove(slot.Name);
                        else
                            f.Bindings[slot.Name] = entry;
                    });
                }
                Gui.Tooltip($"{AccessLabel(slot.Access)} {FormatLabel(slot.Format)} slot{(slot.Optional ? ", optional" : string.Empty)}; lists the entries available at this position");
                if (driver.Draft.SlotProblem(feature, slot, types) is string problem)
                {
                    using (Gui.Horizontal(EditorStyle.BarGap))
                    {
                        using (var warn = Gui.Canvas("##slot_problem_" + slot.Name, new Vector2(16.0f, 18.0f)))
                            warn.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                        Gui.Label(problem);
                    }
                    Gui.Tooltip(problem);
                }
            }
        }

        private static string AccessLabel(RenderSlotAccess access) => access switch
        {
            RenderSlotAccess.Read => "Read",
            RenderSlotAccess.Write => "Write",
            _ => "Read-write",
        };

        private static string FormatLabel(RenderFormatClass format) => format switch
        {
            RenderFormatClass.Color => "colour",
            RenderFormatClass.Depth => "depth",
            RenderFormatClass.HDR => "HDR colour",
            RenderFormatClass.LDR => "sRGB colour",
            _ => "any texture",
        };

        private void DrawSettings(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureTypeInfo? type)
        {
            using var card = Gui.Card("##pipeline_settings", "Settings", Icon.Settings, null, AssetIndex.PipelineColor);
            if (type is null || type.Settings.Count == 0)
            {
                Gui.Label(type is null ? "The type isn't registered." : "This type has no settings.");
                return;
            }
            DrawEditTier();
            if (type.Id == ColorGradingFields.TypeId)
                DrawGradingButtons(driver, feature, type);
            Span<float> values = stackalloc float[4];
            foreach (RenderFeatureSettingInfo setting in type.Settings)
            {
                if (!ColorGradingFields.DrawGroup(type.Id, setting.Name))
                    continue;
                if (setting.Type == RenderSettingType.Asset)
                {
                    DrawAssetSetting(driver, feature, setting);
                    continue;
                }
                bool set;
                float[] shown;
                if (EditTier is RenderQualityTier tier)
                {
                    set = feature.Tiers.TryGetValue(tier, out PipelineTierAsset? overrides) && overrides.Settings.ContainsKey(setting.Name);
                    shown = feature.SettingAt(setting.Name, tier) ?? SettingFields.Default(type, setting);
                }
                else
                {
                    set = feature.Settings.TryGetValue(setting.Name, out float[]? own);
                    shown = own ?? SettingFields.Default(type, setting);
                }
                string label = set ? setting.DisplayName + " *" : setting.DisplayName;
                int count = Math.Clamp((int)(setting.Size / 4), 1, 4);
                for (int i = 0; i < count; i++)
                    values[i] = i < shown.Length ? shown[i] : 0.0f;
                Span<float> slice = values[..count];
                MoodBadge badge = MoodBadge.Begin();
                bool changed = SettingFields.Draw(setting, label, slice);
                badge.Draw(type.Id, setting, label);
                if (Gui.TakeRowRightClick() && set)
                    driver.ResetSetting(feature.Id, setting.Name, EditTier);
                SettingFields.Hint(type.Id, setting, set ? $"{setting.Name} is set here (*); right-click the row to reset it"
                    : $"{setting.Name} shows the {(EditTier is null ? "type's default" : "feature value")}");
                if (changed)
                    driver.SetSetting(feature.Id, setting.Name, slice.ToArray(), EditTier);
            }
        }

        private void DrawGradingButtons(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureTypeInfo type)
        {
            RenderQualityTier? tier = EditTier;
            string id = feature.Id;
            ColorGradingFields.DrawButtons(name => driver.Setting(id, name, tier), values => driver.SetSettings(id, values, tier),
                () => driver.ResetSettings(id, type.Settings.Select(s => s.Name).ToList(), tier));
        }

        // An asset setting: a picker of its asset kind. Tiers don't override assets, so it's read-only while editing one.
        private void DrawAssetSetting(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureSettingInfo setting)
        {
            string key = feature.Id + "/" + setting.Name;
            if (!_assetPickers.TryGetValue(key, out AssetPicker? picker))
                _assetPickers[key] = picker = new AssetPicker { Filter = AssetFilter(setting.AssetKind) };
            bool set = feature.Assets.TryGetValue(setting.Name, out string? stored);
            string guid = stored ?? string.Empty;
            using (Gui.Disabled(EditTier is not null))
            {
                if (picker.Field(key, set ? setting.DisplayName + " *" : setting.DisplayName, AssetPickerKind(setting.AssetKind), ref guid))
                    driver.SetAsset(feature.Id, setting.Name, guid);
            }
            if (Gui.TakeRowRightClick() && set)
                driver.SetAsset(feature.Id, setting.Name, null);
            Gui.Tooltip(EditTier is not null ? $"{setting.Name} is the same at every tier" : set ? $"{setting.Name} is set here (*); right-click the row to clear it"
                : $"{setting.Name}: none");
        }

        private static string AssetPickerKind(RenderAssetKind kind) => kind == RenderAssetKind.Material ? "material" : "shader";

        private static Func<AssetChoice, bool>? AssetFilter(RenderAssetKind kind) => kind switch
        {
            RenderAssetKind.PassShader => choice => ShaderKindOf(choice) == SurfaceShaderKind.Fullscreen,
            RenderAssetKind.ComputeShader => choice => ShaderKindOf(choice) == SurfaceShaderKind.Compute,
            _ => null,
        };

        private static SurfaceShaderKind ShaderKindOf(AssetChoice choice)
        {
            string? full = ProjectService.Assets?.FullPath(choice.Path) ?? EngineAssets.FullPathOf(choice.Path);
            return full is null ? SurfaceShaderKind.Surface : ShaderAnnotations.KindOf(full);
        }

        private void DrawTiers(PipelineToolDriver driver, PipelineFeatureAsset feature, RenderFeatureTypeInfo? type)
        {
            using var card = Gui.Card("##pipeline_tiers", "Tiers", Icon.Stats, null, Style.Color(StyleColor.Icon));
            string[] modes = { "Feature's", "On", "Off" };
            for (int i = 0; i < 3; i++)
            {
                RenderQualityTier tier = (RenderQualityTier)i;
                feature.Tiers.TryGetValue(tier, out PipelineTierAsset? overrides);
                int mode = overrides?.Enabled switch { true => 1, false => 2, _ => 0 };
                string label = $"{_tierNames[i]} ({(feature.RunsAt(tier) ? "runs" : "off")}{(PipelineRuntime.Tier == tier ? ", current" : string.Empty)})";
                using (Gui.Disabled(tier < feature.MinTier))
                {
                    if (Gui.Combo(label, ref mode, modes))
                        driver.SetTierEnabled(feature.Id, tier, mode switch { 1 => true, 2 => false, _ => null });
                }
                Gui.Tooltip(tier < feature.MinTier ? $"Below the minimum tier ({feature.MinTier}), so it doesn't run" : "Whether the feature runs at this tier");
                int count = overrides?.Settings.Count ?? 0;
                if (count == 0)
                    continue;
                using (Gui.Horizontal(EditorStyle.BarGap))
                {
                    Gui.Label($"{count} setting override(s)");
                    Gui.FlexibleSpace();
                    if (Gui.Button("Edit##tier" + i))
                    {
                        EditTier = tier;
                        Tab = 3;
                    }
                    if (Gui.Button("Clear##tier" + i))
                        driver.Edit(feature.Id, f =>
                        {
                            if (f.Tiers.TryGetValue(tier, out PipelineTierAsset? o))
                            {
                                o.Settings.Clear();
                                if (o.IsEmpty)
                                    f.Tiers.Remove(tier);
                            }
                        });
                }
            }
            if (type is not null && type.Settings.Count > 0 && Gui.Button("Edit Tier Settings"))
            {
                EditTier = PipelineRuntime.Tier;
                Tab = 3;
            }
        }

        public void Dispose() => ReleaseView();
    }
}
