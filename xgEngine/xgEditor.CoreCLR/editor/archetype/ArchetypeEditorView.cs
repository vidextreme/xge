// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Archetype Editor as a mountable control (no panel base class, like MaterialEditorView): a host owns
    // one, sets Driver and calls OnGUI from a panel with NoPadding | NoScrollbar. Header on top; then the left column
    // (Tools card, Objects tree), the preview and the Inspector-style properties (a tab strip with All, Naming, Jointer,
    // Mesh and Material, Physics, Components); the Timeline strip (a future feature) spans the bottom. OnCompactGUI is the
    // one-column Inspector layout.
    public sealed partial class ArchetypeEditorView : IDisposable
    {
        private const float LeftWidth = 220.0f;
        private const float RightWidth = 350.0f;
        private const float RowHeight = 22.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float TimelineHeight = 30.0f;

        private static readonly string[] _tabNames = { "All", "Naming", "Jointer", "Mesh and Material", "Physics", "Components" };
        private static readonly Icon[] _tabIcons = { Icon.Cards, Icon.Info, Icon.Link, Icon.Mesh, Icon.Physics, Icon.Component };

        private readonly ArchetypePreview _preview;
        private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(ArchetypeNodeAsset Node, int Depth, bool HasChildren)> _rows = new();
        private readonly TextBuffer _name = new(128);
        private readonly SubmeshMaterialTable _meshTable = new("object");
        private readonly TagField _tags = new("##object_tags", TagFieldMode.Asset);

        // The Material Editor view mounted by Edit Here.
        public MaterialEditorView MaterialView => _meshTable.MaterialView;
        private static readonly HashSet<ArchetypeEditorView> _views = new();
        private readonly Dictionary<string, AuthoredPrototype> _prototypes = new(StringComparer.Ordinal);
        private readonly TextBuffer _componentSearch = new(64);
        private ListState _list;
        private string? _selected;
        private string? _nameSeen;
        private string? _nameFor;
        private string? _eulerFor;
        private float[] _eulerQuaternion = new float[4];
        private Vector3 _euler;
        private bool _previewOpen = true;
        private bool _timelineOpen;
        private bool _compact;
        private bool _simulating => ArchetypeSimulator.Current is { } current && ReferenceEquals(current.Driver, Driver);
        private float _treeWidth = LeftWidth;
        private ArchetypeToolDriver? _shown;

        public ArchetypeEditorView(string id)
        {
            _views.Add(this);
            _preview = new ArchetypePreview("##" + id + "_preview");
            _preview.MaterialOverride = DraftMaterialFor;
        }

        // Auto Apply: the material being edited here draws its unsaved draft in the object preview.
        private ulong DraftMaterialFor(string guid) => _meshTable.DraftMaterialFor(guid);

        public ArchetypeToolDriver? Driver { get; set; }
        public ArchetypePreview Preview => _preview;
        public int Tab { get; set; }
        // The material mounted under the Mesh and Material card (asset GUID, empty for none).
        public string EditMaterial
        {
            get => _meshTable.EditMaterial;
            set => _meshTable.EditMaterial = value;
        }
        public string? Selected
        {
            get => _selected;
            set => _selected = value;
        }

        // Raised after Save as, with the new path (hosts follow it).
        public event Action<string>? SavedAs;

        // Selects the first Object with this name (test hooks and tools).
        public bool SelectByName(string name)
        {
            ArchetypeNodeAsset? node = Driver?.Draft.Objects.FirstOrDefault(o => o.Name == name);
            _selected = node?.Id;
            return node is not null;
        }

        public void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            ArchetypeToolDriver? driver = Driver;
            if (driver is not null && _selected is not null && driver.Find(_selected) is null)
                _selected = null;
            if (driver is not null && _selected is null && driver.Draft.Objects.Count > 0)
                _selected = driver.Draft.Objects[0].Id;

            using (var top = Gui.ScrollArea("##object_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
            {
                if (top.IsOpen)
                {
                    FillBackground();
                    DrawHeader(driver);
                }
            }
            float bodyHeight = MathF.Max(Gui.AvailableSize.y - TimelineHeight - (_timelineOpen ? 70.0f : 0.0f) - 4.0f, 120.0f);
            using (Gui.Horizontal(0.0f))
            {
                using (var left = Gui.ScrollArea("##object_left", new Vector2(LeftWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (left.IsOpen)
                    {
                        FillBackground();
                        DrawTools(driver);
                        DrawTree(driver);
                        DrawBodies(driver);
                        DrawTags(driver);
                    }
                }
                using (var center = Gui.ScrollArea("##object_center", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (center.IsOpen)
                    {
                        FillBackground();
                        DrawPreview(driver, bodyHeight);
                    }
                }
                DrawTabs(TabEdge.Left, bodyHeight);
                using (var right = Gui.ScrollArea("##object_right", new Vector2(RightWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (right.IsOpen)
                    {
                        FillBackground();
                        DrawProperties(driver);
                    }
                }
            }
            using (var bottom = Gui.ScrollArea("##object_timeline", default, ScrollAreaFlags.Padded))
            {
                if (bottom.IsOpen)
                {
                    FillBackground();
                    DrawTimeline();
                }
            }
        }

        // The Inspector layout: one column (title with the host's lock, Tools, preview, Objects tree, the selected
        // Object's cards, Tags) with the property tabs beside it. A different driver starts with a fresh tree selection.
        public void OnCompactGUI(ArchetypeToolDriver? driver, Action? drawLock)
        {
            if (!ReferenceEquals(driver, _shown))
            {
                _shown = driver;
                _selected = null;
                _collapsed.Clear();
                _prototypes.Clear();
                _meshTable.EditMaterial = string.Empty;
            }
            Driver = driver;
            _compact = true;
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            if (driver is not null && _selected is not null && driver.Find(_selected) is null)
                _selected = null;
            if (driver is not null && _selected is null && driver.Draft.Objects.Count > 0)
                _selected = driver.Draft.Objects[0].Id;
            bool tabs = driver is not null && driver.Error is null;
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (tabs && !stripRight)
                    DrawTabs(TabEdge.Left, size.y);
                using (var area = Gui.ScrollArea("##object_compact", new Vector2(0.0f, size.y), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        DrawCompactTitle(driver, drawLock);
                        if (driver is null)
                            Gui.Label("Select an archetype (.xco) to edit it.");
                        else if (driver.Error is not null)
                            Gui.Label(driver.Error);
                        else
                        {
                            DrawCompactTools(driver);
                            float width = MathF.Max(Gui.AvailableSize.x, 64.0f);
                            DrawPreview(driver, new Vector2(width, Math.Clamp(MathF.Round(width * 0.75f), 120.0f, 280.0f)));
                            DrawTree(driver);
                            DrawBodies(driver);
                            Gui.Space(EditorStyle.BarGap);
                            DrawProperties(driver);
                            DrawTags(driver);
                        }
                    }
                }
                if (tabs && stripRight)
                    DrawTabs(TabEdge.Right, size.y);
            }
        }

        private static void DrawCompactTitle(ArchetypeToolDriver? driver, Action? drawLock)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Blocks, new Vector2(8.0f, 9.0f), 14.0f, Style.Color(StyleColor.IconWarning));
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver?.Name ?? "Archetype");
                if (driver is { HasPendingChanges: true })
                {
                    using (var dot = Gui.Canvas("##unsaved", new Vector2(8.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes");
                }
                if (driver is not null)
                {
                    MaterialEditorView.DrawStatusChip(driver.Guid);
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

        private void DrawCompactTools(ArchetypeToolDriver driver)
        {
            using (Gui.Card("##object_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool dirty = driver.HasPendingChanges;
                bool hasSelection = driver.Find(_selected) is not null;
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                using var canvas = Gui.Canvas("##object_tool_buttons", new Vector2(width, step * 4.0f));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    dirty ? "Write the archetype and rebuild it" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
                y += step;
                bool addMesh = ToggleButton.Draw(draw, "##add_mesh", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Mesh, Style.Color(StyleColor.IconComponent),
                    "Add Mesh", null, "Add a Mesh Object under the selected Object", false, true, ToggleDot.None).Clicked();
                bool addProxy = ToggleButton.Draw(draw, "##add_proxy", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Gizmo, new Color32(230, 160, 208, 255),
                    "Add Proxy", null, "Add a proxy (a named point) under the selected Object", false, true, ToggleDot.None).Clicked();
                y += step;
                bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Trash, null, "Remove", null,
                    "Remove the selected Object and its children", false, hasSelection, ToggleDot.None).Clicked();
                bool saveAs = ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                    "Save a copy and edit it", false, true, ToggleDot.None).Clicked();
                y += step;
                bool open = ToggleButton.Draw(draw, "##open_editor", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Blocks, Style.Color(StyleColor.IconWarning),
                    "Open in Archetype Editor", null, "Edit the archetype in the Archetype Editor", false, true, ToggleDot.None).Clicked();
                if (open)
                    ArchetypeEditorPanel.Open(driver.Path);
                else
                    RunTool(driver, save, revert, saveAs, addMesh, addProxy, remove);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private void RunTool(ArchetypeToolDriver driver, bool save, bool revert, bool saveAs, bool addMesh, bool addProxy, bool remove)
        {
            bool dirty = driver.HasPendingChanges;
            if (save && dirty)
                driver.Apply();
            else if (revert && dirty)
                driver.Revert();
            else if (saveAs)
                OpenSaveAs(driver);
            else if (addMesh || addProxy)
            {
                ArchetypeNodeAsset node = driver.Add(addMesh ? ArchetypeNodeKind.Mesh : ArchetypeNodeKind.Proxy, _selected ?? string.Empty);
                if (_selected is not null)
                    _collapsed.Remove(_selected);
                _selected = node.Id;
            }
            else if (remove && _selected is not null)
            {
                string parent = driver.Find(_selected)?.Parent ?? string.Empty;
                driver.Remove(_selected);
                _selected = parent.Length > 0 ? parent : null;
            }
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
        private static void DrawHeader(ArchetypeToolDriver? driver)
        {
            if (driver is null)
            {
                Gui.Label("Open an archetype (.xco) to edit it.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Blocks, new Vector2(8.0f, 9.0f), 14.0f, Style.Color(StyleColor.IconWarning));
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver.Name);
                if (driver.HasPendingChanges)
                {
                    using (var dot = Gui.Canvas("##unsaved", new Vector2(8.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes");
                }
                MaterialEditorView.DrawStatusChip(driver.Guid);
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
            }
        }

        // ------------------------------------------------------------
        // Tools
        // ------------------------------------------------------------
        private void DrawTools(ArchetypeToolDriver? driver)
        {
            using (Gui.Card("##object_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool dirty = driver?.HasPendingChanges == true;
                bool hasSelection = driver?.Find(_selected) is not null;
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                using var canvas = Gui.Canvas("##object_tool_buttons", new Vector2(width, step * 5.0f + 6.0f));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    dirty ? "Write the object and rebuild it" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
                y += step;
                bool saveAs = ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                    "Save a copy and edit it", false, driver is not null, ToggleDot.None).Clicked();
                y += step + 3.0f;

                Rect segment = Rect.FromXYWH(0.0f, y - 1.0f, width, RowHeight + 2.0f);
                draw.RectFilled(segment, Style.Color(StyleColor.SegmentBg), 3.0f);
                float cell = (width - 2.0f) / 4.0f;
                (Icon Icon, string Tip, bool Enabled)[] tools =
                {
                    (Icon.Cursor, "Select", true),
                    (Icon.Move, "Move (gizmos come later; edit the Jointer pose)", false),
                    (Icon.Rotate, "Rotate (gizmos come later; edit the Jointer pose)", false),
                    (Icon.Scale, "Scale (gizmos come later; edit the Jointer pose)", false),
                };
                for (int i = 0; i < tools.Length; i++)
                    ToggleButton.Draw(draw, "##tool" + i, Rect.FromXYWH(1.0f + i * cell, y, cell - 2.0f, RowHeight), tools[i].Icon, null, null, null,
                        tools[i].Tip, i == 0, tools[i].Enabled, ToggleDot.None);
                y += step + 3.0f;

                bool addMesh = ToggleButton.Draw(draw, "##add_mesh", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Mesh, Style.Color(StyleColor.IconComponent),
                    "Add Mesh", null, "Add a Mesh Object under the selected Object", false, driver is not null, ToggleDot.None).Clicked();
                bool addProxy = ToggleButton.Draw(draw, "##add_proxy", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Gizmo, new Color32(230, 160, 208, 255),
                    "Add Proxy", null, "Add a proxy (a named point) under the selected Object", false, driver is not null, ToggleDot.None).Clicked();
                y += step;
                bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Trash, null, "Remove", null,
                    "Remove the selected Object and its children", false, hasSelection, ToggleDot.None).Clicked();

                if (driver is not null)
                    RunTool(driver, save, revert, saveAs, addMesh, addProxy, remove);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Objects tree
        // ------------------------------------------------------------
        private void Flatten(ArchetypeToolDriver driver, string parent, int depth, HashSet<string> seen)
        {
            foreach (ArchetypeNodeAsset node in driver.Children(parent))
            {
                if (!seen.Add(node.Id))
                    continue;
                bool hasChildren = driver.Children(node.Id).Any();
                _rows.Add((node, depth, hasChildren));
                if (hasChildren && !_collapsed.Contains(node.Id))
                    Flatten(driver, node.Id, depth + 1, seen);
            }
        }

        private void DrawTree(ArchetypeToolDriver? driver)
        {
            using var card = Gui.Card("##object_tree", "Objects", Icon.Hierarchy, null, Style.Color(StyleColor.Icon));
            if (driver is null)
                return;
            _treeWidth = Gui.AvailableSize.x + 10.0f;
            _rows.Clear();
            Flatten(driver, string.Empty, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##object_rows", ref _list, new Vector2(0.0f, MathF.Max(_rows.Count, 1) * RowHeight + 6.0f));
            if (!list.IsOpen)
                return;
            Color32 text = Style.Color(StyleColor.Text);
            Color32 textSelected = Style.Color(StyleColor.TextSelected);
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            ArchetypePhysics physics = PhysicsOf(driver);
            for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
            {
                (ArchetypeNodeAsset node, int depth, bool hasChildren) = _rows[i];
                bool selected = string.Equals(node.Id, _selected, StringComparison.OrdinalIgnoreCase);
                bool expanded = !_collapsed.Contains(node.Id);
                TreeRowFlags flags = (hasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope scope = Gui.TreeRow(i, depth, flags);
                if (scope.Toggled || (scope.DoubleClicked && hasChildren))
                {
                    if (!_collapsed.Remove(node.Id))
                        _collapsed.Add(node.Id);
                }
                else if (scope.Clicked)
                {
                    _selected = node.Id;
                }
                Painter draw = scope.Draw;
                if (selected)
                    EditorStyle.SelectionBar(draw, -(TreeArrowOffset + depth * TreeIndent), RowHeight);
                bool mesh = node.Kind == ArchetypeNodeKind.Mesh;
                draw.Icon(mesh ? Icon.Mesh : Icon.Gizmo, new Vector2(7.0f, RowHeight * 0.5f), 13.0f,
                    mesh ? Style.Color(StyleColor.IconComponent) : new Color32(230, 160, 208, 255));
                draw.Text(new Vector2(18.0f, textY), selected ? textSelected : text, node.Name.Length > 0 ? node.Name : "(unnamed)");
                float right = _treeWidth - 30.0f - (TreeArrowOffset + depth * TreeIndent);
                int body = BodyIndexOf(physics, node);
                if (body >= 0)
                    draw.RectFilled(Rect.FromXYWH(right - (node.Expose != ArchetypeNodeExpose.None ? 18.0f : 4.0f), RowHeight * 0.5f - 4.0f, 8.0f, 8.0f), ArchetypeTones.Body(body), 2.0f);
                if (node.Expose != ArchetypeNodeExpose.None)
                {
                    bool actor = node.Expose == ArchetypeNodeExpose.Actor;
                    draw.Icon(actor ? Icon.Actor : Icon.Gizmo, new Vector2(right, RowHeight * 0.5f), 12.0f,
                        actor ? new Color32(143, 209, 158, 255) : new Color32(230, 160, 208, 255));
                }
            }
        }

        // ------------------------------------------------------------
        // Preview
        // ------------------------------------------------------------
        // The object's own tags (kept in its embedded meta), edited like any asset's.
        private void DrawTags(ArchetypeToolDriver? driver)
        {
            if (driver is null || ProjectService.Assets is not { } assets)
                return;
            Gui.Space(EditorStyle.BarGap);
            using (Gui.Card("##object_tags", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                _tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
        }

        private void DrawPreview(ArchetypeToolDriver? driver, float height) =>
            DrawPreview(driver, new Vector2(MathF.Max(Gui.AvailableSize.x, 64.0f), MathF.Max(height - 52.0f, 80.0f)));

        private void DrawPreview(ArchetypeToolDriver? driver, Vector2 size)
        {
            SyncPreviewPhysics(driver);
            _preview.CanSimulate = !_compact;
            _preview.Pulled ??= id => _selected = id;
            using (var card = Gui.Card("##object_preview", "Preview", Icon.Sphere, null, Style.Color(StyleColor.Icon), ref _previewOpen))
            {
                if (card.IsOpen)
                    _preview.OnGUI(driver, _selected, new Vector2(MathF.Max(MathF.Min(size.x, Gui.AvailableSize.x), 64.0f), size.y));
            }
            if (_compact)
                Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Properties (tab strip + cards)
        // ------------------------------------------------------------
        private void DrawTabs(TabEdge edge, float height)
        {
            List<SideTab> tabs = new(_tabNames.Length);
            for (int i = 0; i < _tabNames.Length; i++)
                tabs.Add(new SideTab(_tabNames[i], _tabIcons[i], i == 3 ? Style.Color(StyleColor.IconComponent) : null) { DividerBefore = i == 1 });
            int selected = Tab;
            SideTabs.Draw("##object_tabs", height, edge, tabs, ref selected);
            Tab = selected;
        }

        private void DrawProperties(ArchetypeToolDriver? driver)
        {
            if (driver is null)
                return;
            using AssetPicker.ReferrerScope referrer = AssetPicker.Referrer(driver.Path);
            if (driver.Error is not null)
            {
                Gui.Label(driver.Error);
                return;
            }
            if (driver.Find(_selected) is not ArchetypeNodeAsset node)
            {
                Gui.Label("Select an Object in the tree.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##kind", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(node.Kind == ArchetypeNodeKind.Mesh ? Icon.Mesh : Icon.Gizmo, new Vector2(8.0f, 9.0f), 14.0f,
                        node.Kind == ArchetypeNodeKind.Mesh ? Style.Color(StyleColor.IconComponent) : new Color32(230, 160, 208, 255));
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(node.Name);
                Gui.FlexibleSpace();
                Gui.Label(node.Kind == ArchetypeNodeKind.Mesh ? "Mesh object" : "Proxy");
            }
            Gui.Space(EditorStyle.BarGap);
            if (Tab == 0 || Tab == 1)
                DrawNaming(driver, node);
            if (Tab == 0 || Tab == 2)
                DrawJointer(driver, node);
            if (Tab == 0 || Tab == 3)
                DrawMesh(driver, node);
            if (Tab == 0 || Tab == PhysicsTab)
                DrawPhysics(driver, node);
            if (Tab == 0 || Tab == 5)
                DrawComponents(driver, node);
        }

        private void DrawNaming(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            using var card = Gui.Card("##object_naming", "Naming", Icon.Info, null, Style.Color(StyleColor.Icon));
            if (_nameFor != node.Id || _nameSeen != node.Name)
            {
                _nameFor = node.Id;
                _nameSeen = node.Name;
                _name.Text = node.Name;
            }
            if (Gui.Field("Name", _name) && _name.Text != node.Name)
            {
                node.Name = _name.Text;
                _nameSeen = node.Name;
                driver.Changed();
            }
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float labelWidth = MathF.Round(width * 0.4f);
            using var canvas = Gui.Canvas("##expose", new Vector2(width, RowHeight + 2.0f));
            Painter draw = canvas.Draw;
            draw.Text(new Vector2(0.0f, MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f) + 1.0f), Style.Color(StyleColor.Text), "Expose");
            Rect segment = Rect.FromXYWH(labelWidth, 0.0f, width - labelWidth, RowHeight + 2.0f);
            draw.RectFilled(segment, Style.Color(StyleColor.SegmentBg), 3.0f);
            string[] labels = { "None", "Actor", "Proxy" };
            string[] tips =
            {
                "Internal: drawn, not visible outside the composition",
                "A Composition Actor: shown in the Hierarchy, can take components",
                "A Composition Proxy: a named point scripts can query",
            };
            float cell = (segment.Width - 2.0f) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                bool on = (int)node.Expose == i;
                if (ToggleButton.Draw(draw, "##expose" + i, Rect.FromXYWH(segment.min.x + 1.0f + i * cell, 1.0f, cell - 2.0f, RowHeight), Icon.None, null,
                        labels[i], null, tips[i], on, true, ToggleDot.None).Clicked() && !on)
                {
                    node.Expose = (ArchetypeNodeExpose)i;
                    driver.Changed();
                }
            }
        }

        private void DrawJointer(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            using var card = Gui.Card("##object_jointer", "Jointer", Icon.Link, null, Style.Color(StyleColor.Icon));
            List<ArchetypeNodeAsset> parents = driver.Draft.Objects
                .Where(o => !string.Equals(o.Id, node.Id, StringComparison.OrdinalIgnoreCase) && !driver.IsDescendant(o.Id, node.Id)).ToList();
            List<string> names = new() { "None (root)" };
            names.AddRange(parents.Select(p => p.Name));
            int index = parents.FindIndex(p => string.Equals(p.Id, node.Parent, StringComparison.OrdinalIgnoreCase)) + 1;
            if (Gui.Combo("Parent", ref index, names))
                driver.SetParent(node.Id, index <= 0 ? string.Empty : parents[index - 1].Id);
            Gui.Tooltip("Reparenting keeps the Object's place in the composition");
            if (node.Parent.Length > 0)
                DrawJointType(driver, node, "Type");
            else
                Gui.PropertyLabel("Type", "None (root)");

            NumberFieldStyle xyz = new() { NotchTags = "x,y,z" };
            Span<float> position = stackalloc float[3] { node.Position[0], node.Position[1], node.Position[2] };
            if (Gui.Field("Position", position, xyz, 0.01f))
            {
                node.Position = position.ToArray();
                driver.Changed();
            }
            if (_eulerFor != node.Id || !node.Rotation.AsSpan().SequenceEqual(_eulerQuaternion))
            {
                _eulerFor = node.Id;
                _eulerQuaternion = (float[])node.Rotation.Clone();
                _euler = Transform.ToEuler(new Quaternion(node.Rotation[0], node.Rotation[1], node.Rotation[2], node.Rotation[3]));
            }
            NumberFieldStyle angles = new() { NotchTags = "x,y,z", Flags = NumberFieldFlags.Range, Min = -180.0f, Max = 180.0f };
            Span<float> rotation = stackalloc float[3] { _euler.x, _euler.y, _euler.z };
            if (Gui.Field("Rotation", rotation, angles, 0.0f))
            {
                _euler = new Vector3(rotation[0], rotation[1], rotation[2]);
                Quaternion q = Transform.FromEuler(_euler);
                node.Rotation = new[] { q.x, q.y, q.z, q.w };
                _eulerQuaternion = (float[])node.Rotation.Clone();
                driver.Changed();
            }
            Span<float> scale = stackalloc float[3] { node.Scale[0], node.Scale[1], node.Scale[2] };
            if (Gui.Field("Scale", scale, xyz, 0.01f))
            {
                node.Scale = scale.ToArray();
                driver.Changed();
            }
            Gui.PropertyLabel("Bone", node.Bone.Length > 0 ? node.Bone : "None (later)");
            DrawJointSettings(driver, node);
        }

        private void DrawMesh(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            using var card = Gui.Card("##object_mesh", "Mesh and Material", Icon.Mesh, null, Style.Color(StyleColor.IconComponent));
            if (node.Kind != ArchetypeNodeKind.Mesh)
            {
                Gui.Label("A proxy draws nothing.");
                return;
            }
            _meshTable.OnGUI(new ArchetypeParts(driver, node));
        }

        // An Object's parts as table rows: a part per drawn submesh, with its material.
        private readonly struct ArchetypeParts : ISubmeshMaterials
        {
            private readonly ArchetypeToolDriver _driver;
            private readonly ArchetypeNodeAsset _node;

            public ArchetypeParts(ArchetypeToolDriver driver, ArchetypeNodeAsset node) => (_driver, _node) = (driver, node);

            public string Model => _node.Model;
            public void SetModel(string modelGuid) => _driver.SetModel(_node, modelGuid);
            public bool IsDrawn(string submesh) => Part(submesh) is { Hidden: false };
            public void SetDrawn(string submesh, bool drawn) => _driver.SetPartIncluded(_node, submesh, drawn);
            public string MaterialOf(string submesh) => Part(submesh)?.Material ?? string.Empty;
            public void SetMaterial(string submesh, string material) => _driver.SetPartMaterial(_node, submesh, material);

            private ArchetypePartAsset? Part(string submesh) =>
                _node.Parts.FirstOrDefault(p => string.Equals(p.Submesh, submesh, StringComparison.OrdinalIgnoreCase));
        }

        // Authored defaults: one card per component, its fields drawn on a prototype instance (made from the stored
        // values) and written back in the capture form whenever they change.
        private void DrawComponents(ArchetypeToolDriver driver, ArchetypeNodeAsset node)
        {
            using var card = Gui.Card("##object_components", "Components", Icon.Component, null, Style.Color(StyleColor.Icon));
            if (node.Expose != ArchetypeNodeExpose.Actor)
            {
                Gui.Label("Expose this Object as an Actor to give it components.");
                return;
            }
            JsonArray entries = node.Components ?? new JsonArray();
            int remove = -1;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] is not JsonObject entry)
                    continue;
                string key = entry["type"]?.GetValue<string>() ?? string.Empty;
                ComponentType? type = ComponentCatalog.Types.FirstOrDefault(t => t.Key == key);
                using (Gui.Id(i))
                {
                    Icon icon = Icon.Script;
                    using (var row = Gui.Card("##authored", type?.Name ?? key, icon, null, Style.Color(StyleColor.IconData)))
                    {
                        if (type is null)
                        {
                            Gui.Label("This type isn't loaded (kept as authored).");
                        }
                        else if (Prototype(node.Id, i, type.Type, entry) is { } prototype)
                        {
                            EditorGUI.ObjectFields(prototype.Serialized);
                            string captured = ReloadState.CaptureFields(prototype.Serialized.Target).ToJsonString();
                            if (captured != prototype.Fields)
                            {
                                entry["fields"] = JsonNode.Parse(captured);
                                prototype.Fields = captured;
                                prototype.Stored = captured;
                                driver.Changed();
                            }
                        }
                        if (Gui.Button("Remove"))
                            remove = i;
                    }
                }
            }
            if (remove >= 0)
            {
                entries.RemoveAt(remove);
                _prototypes.Clear();
                driver.Changed();
            }
            if (Gui.Button("Add component"))
            {
                ComponentCatalog.Invalidate();
                _componentSearch.Text = string.Empty;
                Gui.OpenPopup("object_add_component");
            }
            Rect button = Gui.ItemRect;
            DrawAddComponent(driver, node, new Vector2(button.min.x, button.max.y + 2.0f));
        }

        private sealed class AuthoredPrototype
        {
            public required SerializedObject Serialized { get; init; }
            // Fields: the prototype's values as last captured; Stored: the entry's JSON it was made from.
            public required string Fields { get; set; }
            public required string Stored { get; set; }
        }

        private AuthoredPrototype? Prototype(string node, int index, Type type, JsonObject entry)
        {
            string key = $"{node}#{index}#{type.FullName}";
            string stored = entry["fields"]?.ToJsonString() ?? "{}";
            if (_prototypes.TryGetValue(key, out AuthoredPrototype? cached) && cached.Stored == stored)
                return cached;
            object instance;
            try
            {
                instance = Activator.CreateInstance(type)!;
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                return null;
            }
            ReloadState.ApplyFields(instance, entry["fields"] as JsonObject);
            AuthoredPrototype prototype = new() { Serialized = new SerializedObject(instance), Fields = ReloadState.CaptureFields(instance).ToJsonString(), Stored = stored };
            _prototypes[key] = prototype;
            return prototype;
        }

        private void DrawAddComponent(ArchetypeToolDriver driver, ArchetypeNodeAsset node, Vector2 position)
        {
            using var popup = Gui.Popup("object_add_component", position, new Vector2(240.0f, 0.0f));
            if (!popup.IsOpen)
                return;
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                Gui.SearchField("##component_search", _componentSearch, 0.0f);
                Gui.Space(2.0f);
            }
            string filter = _componentSearch.Text.Trim();
            List<ComponentType> types = ComponentCatalog.Types
                .Where(t => t.Type != typeof(Transform) && (filter.Length == 0 || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
            float height = types.Count * 25.0f + 6.0f;
            using var list = Gui.ScrollArea("##component_list", new Vector2(240.0f, MathF.Min(height, 220.0f)));
            if (!list.IsOpen)
                return;
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            using var canvas = Gui.Canvas("##component_items", new Vector2(width, height));
            Painter draw = canvas.Draw;
            for (int i = 0; i < types.Count; i++)
            {
                Rect row = Rect.FromXYWH(4.0f, 3.0f + i * 25.0f, width - 8.0f, 22.0f);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##component_item", row);
                Gui.Tooltip(types[i].Key);
                draw.RectFilled(row, Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button), 3.0f);
                float cy = row.min.y + row.Height * 0.5f;
                ComponentIcons.Get(types[i].Type).Draw(draw, new Vector2(row.min.x + 15.0f, cy), 14.0f);
                draw.Text(new Vector2(row.min.x + 30.0f, MathF.Round(cy - Gui.MeasureText(types[i].Name).y * 0.5f)), Style.Color(StyleColor.Text), types[i].Name);
                if (hit.Clicked())
                {
                    AddAuthored(driver, node, types[i]);
                    Gui.ClosePopup();
                }
            }
        }

        // Adds a component type to an actor Object's authored defaults (its default field values).
        public bool AddAuthored(ArchetypeToolDriver driver, ArchetypeNodeAsset node, ComponentType type)
        {
            JsonObject fields;
            try
            {
                fields = ReloadState.CaptureFields(Activator.CreateInstance(type.Type)!);
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                fields = new JsonObject();
            }
            (node.Components ??= new JsonArray()).Add(new JsonObject { ["id"] = SceneAsset.NewComponentId(), ["type"] = type.Key, ["fields"] = fields });
            driver.Changed();
            return true;
        }

        // ------------------------------------------------------------
        // Timeline (a future feature)
        // ------------------------------------------------------------
        private void DrawTimeline()
        {
            using var card = Gui.Card("##object_timeline_card", "Timeline (future)", Icon.Clock, null, Style.Color(StyleColor.TextDim), ref _timelineOpen);
            if (card.IsOpen)
                Gui.Label("Animation and VFX tracks per Object will play here.");
        }

        // ------------------------------------------------------------
        // Save as
        // ------------------------------------------------------------
        // Save as through the shared SaveAsDialog: the copy goes next to the object unless another folder is chosen.
        // Opens Save as for the edited asset (also the Tools card's Save as... button).
        public void SaveAs()
        {
            if (Driver is { } driver)
                OpenSaveAs(driver);
        }

        private void OpenSaveAs(ArchetypeToolDriver driver)
        {
            string folder = driver.Path.Contains('/') ? driver.Path[..driver.Path.LastIndexOf('/')] : AssetIndex.RootFolder;
            AssetEntry? entry = ProjectService.Assets?.Index.Find(driver.Path);
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save Object As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = ArchetypeAsset.Extension,
                Folder = folder,
                DrawPreview = (draw, rect) =>
                {
                    if (entry is not null)
                        AssetThumbnails.Draw(draw, rect, entry, 28.0f);
                },
                Commit = path =>
                {
                    if (!driver.SaveAs(path))
                        return "The object couldn't be saved (see the Console)";
                    SavedAs?.Invoke(path);
                    return null;
                },
            });
        }

        // The project's scripts are about to unload: lets go of the components made from them.
        public static void DropScripts()
        {
            foreach (ArchetypeEditorView view in _views)
                view._prototypes.Clear();
        }

        public void Dispose()
        {
            _views.Remove(this);
            if (!_compact && _simulating)
                ArchetypeSimulator.StopCurrent();
            _preview.Dispose();
            _meshTable.Dispose();
        }
    }
}
