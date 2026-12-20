// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The data types a model file can hold, one side tab each (only the ones the file has).
    public enum ModelDataTab
    {
        All = 0,
        Meshes,
        Hierarchy,
        Animations,
        Materials,
        Settings,
        Collision,
    }

    // Per-view state of the Model Import view (tab, selection, pickers, preview).
    public sealed class ModelImportViewState : IDisposable
    {
        public int Tab;
        public string? SelectedMesh;
        public string? SelectedSlot;
        public string? SelectedMaterial;
        public string? SelectedCollisionMesh;
        // The submesh of SelectedCollisionMesh the collision tree has selected, or null for the mesh itself.
        public string? SelectedCollisionSubmesh;
        // The SelectedMesh / SelectedSlot the collision tree last followed.
        public (string? Mesh, string? Slot) CollisionSynced;
        public readonly HashSet<string> CollisionFolded = new(StringComparer.Ordinal);
        public float CollisionTreeWidth;
        // The AssetRef.Item last applied to the selection (Navigator item clicks).
        public string? ShownItem;
        public readonly TagField Tags = new("##model_tags", TagFieldMode.Asset);
        public readonly TagField ItemTags = new("##model_item_tags", TagFieldMode.Asset);
        public readonly SubmeshMaterialTable Table = new("model");
        public readonly FolderField MaterialFolder = new();
        public readonly FolderField TextureFolder = new();
        public readonly Dictionary<string, FolderField> RowFolders = new(StringComparer.Ordinal);

        public FolderField RowFolder(string key)
        {
            if (!RowFolders.TryGetValue(key, out FolderField? field))
                RowFolders[key] = field = new FolderField();
            return field;
        }
        public readonly ModelPreview Preview;
        public bool PreviewOpen = true;
        public bool TimelineOpen;
        // The full layout's sizes (the splitters).
        public float LeftWidth = 230.0f;
        public float RightWidth = 360.0f;
        public float TimelineHeight = 60.0f;

        public ModelImportViewState() : this("##model_preview") { }

        public ModelImportViewState(string previewId)
        {
            Preview = new ModelPreview(previewId);
            Preview.MaterialOverride = Table.DraftMaterialFor;
            Tags.ShowImportTags = true;
        }

        public void Dispose()
        {
            Preview.Dispose();
            Table.Dispose();
        }
    }

    // The Model Import view, mounted by the Model Import Inspector tool (Compact: one column, side tabs next to the
    // cards, the summary pinned at the bottom) and the Model Editor panel (full: header; left column with Tools,
    // Contents and Tags; the large preview; side tabs and cards on the right; a Timeline strip; the summary at the bottom).
    public static partial class ModelImportView
    {
        private const float RowHeight = 22.0f;
        private const float MinLeftWidth = 180.0f;
        private const float MinRightWidth = 280.0f;
        private const float MinPreviewWidth = 200.0f;
        private const float SplitterWidth = 4.0f;
        private const float SummaryHeight = 66.0f;
        private const float TimelineHeight = 30.0f;
        private static readonly Color32 _meshColor = new(110, 190, 230, 255);
        private static readonly Color32 _laterColor = new(200, 170, 90, 255);

        public static IReadOnlyList<ModelDataTab> TabsOf(ModelImportDriver driver)
        {
            List<ModelDataTab> tabs = new() { ModelDataTab.All, ModelDataTab.Meshes };
            if (driver.HasHierarchy || driver.HasSkeleton)
                tabs.Add(ModelDataTab.Hierarchy);
            if (driver.Contents.Clips.Count > 0)
                tabs.Add(ModelDataTab.Animations);
            if (driver.Contents.Materials.Count > 0 || driver.Contents.TextureFiles.Count > 0)
                tabs.Add(ModelDataTab.Materials);
            if (driver.MeshNames.Any())
                tabs.Add(ModelDataTab.Collision);
            tabs.Add(ModelDataTab.Settings);
            return tabs;
        }

        private static (string Name, Icon Icon) TabInfo(ModelDataTab tab) => tab switch
        {
            ModelDataTab.All => ("All", Icon.Cards),
            ModelDataTab.Meshes => ("Meshes", Icon.Mesh),
            ModelDataTab.Hierarchy => ("Hierarchy and Skeleton", Icon.Hierarchy),
            ModelDataTab.Animations => ("Animations", Icon.Play),
            ModelDataTab.Materials => ("Materials and Textures", Icon.Material),
            ModelDataTab.Collision => ("Collision", Icon.Physics),
            _ => ("Import Settings", Icon.Settings),
        };

        private static void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        // ------------------------------------------------------------
        // Layouts
        // ------------------------------------------------------------
        public static void OnCompactGUI(ModelImportDriver? driver, ModelImportViewState view, Action? drawLock)
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            driver?.RefreshBuildInfo();
            Test.Apply(driver, view, false);
            float bodyHeight = MathF.Max(size.y - (driver is null ? 0.0f : SummaryHeight), 80.0f);
            bool stripRight = TabStrip.Detect(Gui.PanelPlacement) == PanelSide.Left;
            using (Gui.Horizontal(0.0f))
            {
                if (driver is not null && !stripRight)
                    DrawTabs(driver, view, TabEdge.Left, bodyHeight);
                using (var area = Gui.ScrollArea("##model_compact", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (area.IsOpen)
                    {
                        FillBackground();
                        using (Gui.Horizontal())
                        {
                            DrawTitle(driver);
                            Gui.FlexibleSpace();
                            drawLock?.Invoke();
                        }
                        if (driver is not null)
                        {
                            if (driver.Error is not null)
                                Gui.Label(driver.Error);
                            DrawTools(driver, view, true);
                            DrawPreviewCard(driver, view, MathF.Min(MathF.Max(Gui.AvailableSize.x, 64.0f) * 0.7f, 260.0f));
                            DrawCards(driver, view);
                            DrawTagsCard(driver, view);
                        }
                    }
                }
                if (driver is not null && stripRight)
                    DrawTabs(driver, view, TabEdge.Right, bodyHeight);
            }
            if (driver is not null)
                DrawSummary(driver);
        }

        public static void OnFullGUI(ModelImportDriver? driver, ModelImportViewState view)
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            driver?.RefreshBuildInfo();
            Test.Apply(driver, view, true);
            using (var top = Gui.ScrollArea("##model_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
            {
                if (top.IsOpen)
                {
                    FillBackground();
                    DrawHeader(driver);
                }
            }
            if (driver is null)
                return;
            float available = Gui.AvailableSize.y - SummaryHeight - 8.0f;
            if (view.TimelineOpen)
                view.TimelineHeight = Math.Clamp(view.TimelineHeight, 40.0f, MathF.Max(40.0f, MathF.Min(300.0f, available - TimelineHeight - 120.0f)));
            float timeline = TimelineHeight + (view.TimelineOpen ? view.TimelineHeight : 0.0f);
            float bodyHeight = MathF.Max(available - timeline - (view.TimelineOpen ? SplitterWidth : 0.0f), 120.0f);
            float total = MathF.Max(Gui.AvailableSize.x, 1.0f);
            float fixedWidth = SideTabs.StripSize + SplitterWidth * 2.0f;
            view.LeftWidth = Math.Clamp(view.LeftWidth, MinLeftWidth, MathF.Max(MinLeftWidth, total - fixedWidth - MinPreviewWidth - MinRightWidth));
            view.RightWidth = Math.Clamp(view.RightWidth, MinRightWidth, MathF.Max(MinRightWidth, total - fixedWidth - MinPreviewWidth - view.LeftWidth));
            using (var body = Gui.ScrollArea("##model_body", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                if (!body.IsOpen)
                    return;
                using (var left = Gui.ScrollArea("##model_left", new Vector2(view.LeftWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (left.IsOpen)
                    {
                        FillBackground();
                        DrawTools(driver, view, false);
                        DrawContentsCard(driver, view);
                        DrawTagsCard(driver, view);
                    }
                }
                float leftWidth = view.LeftWidth;
                if (Gui.SplitterVertical("##model_split_left", ref leftWidth, MinLeftWidth, MathF.Max(MinLeftWidth, total - fixedWidth - MinPreviewWidth - view.RightWidth)))
                    view.LeftWidth = leftWidth;
                Gui.Tooltip("Drag to resize the left column");
                float centerWidth = MathF.Max(total - view.LeftWidth - fixedWidth - view.RightWidth, MinPreviewWidth);
                using (var center = Gui.ScrollArea("##model_center", new Vector2(centerWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (center.IsOpen)
                    {
                        FillBackground();
                        if (driver.Error is not null)
                            Gui.Label(driver.Error);
                        float width = MathF.Max(Gui.AvailableSize.x, 64.0f);
                        view.Preview.OnGUI(driver, view.SelectedMesh, view.SelectedSlot, new Vector2(width, MathF.Max(bodyHeight - 16.0f, 80.0f)));
                    }
                }
                float previewWidth = centerWidth;
                float rest = total - view.LeftWidth - fixedWidth;
                if (Gui.SplitterVertical("##model_split_right", ref previewWidth, MinPreviewWidth, MathF.Max(MinPreviewWidth, rest - MinRightWidth)))
                    view.RightWidth = MathF.Max(rest - previewWidth, MinRightWidth);
                Gui.Tooltip("Drag to resize the preview and the cards");
                DrawTabs(driver, view, TabEdge.Left, bodyHeight);
                using (var right = Gui.ScrollArea("##model_right", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (right.IsOpen)
                    {
                        FillBackground();
                        DrawCards(driver, view);
                    }
                }
            }
            if (view.TimelineOpen)
            {
                float below = view.TimelineHeight;
                if (Gui.Splitter("##model_split_timeline", ref below, 40.0f, 300.0f))
                    view.TimelineHeight = below;
                Gui.Tooltip("Drag to resize the timeline");
            }
            using (var strip = Gui.ScrollArea("##model_timeline", new Vector2(0.0f, timeline), ScrollAreaFlags.Padded))
            {
                if (strip.IsOpen)
                {
                    FillBackground();
                    DrawTimeline(driver, view);
                }
            }
            DrawSummary(driver);
        }

        // ------------------------------------------------------------
        // Header, title, tools
        // ------------------------------------------------------------
        private static void DrawTitle(ModelImportDriver? driver)
        {
            using (var icon = Gui.Canvas("##model_icon", new Vector2(16.0f, 18.0f)))
                icon.Draw.Icon(Icon.Mesh, new Vector2(8.0f, 9.0f), 14.0f, _meshColor);
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(driver?.Name ?? "Model");
            if (driver is null)
                return;
            if (driver.HasPendingChanges)
            {
                using (var dot = Gui.Canvas("##model_unsaved", new Vector2(8.0f, 18.0f)))
                    dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
                Gui.Tooltip("Unapplied import settings");
            }
            MaterialEditorView.DrawStatusChip(driver.Guid);
        }

        private static void DrawHeader(ModelImportDriver? driver)
        {
            if (driver is null)
            {
                Gui.Label("Open a model (.fbx) to edit its import settings.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                DrawTitle(driver);
                using (Gui.Font(FontStyle.Mono))
                {
                    Vector2 size = Gui.MeasureText(driver.Path);
                    using var path = Gui.Canvas("##model_path", new Vector2(size.x + 4.0f, 18.0f));
                    path.Draw.Text(new Vector2(0.0f, MathF.Round(9.0f - size.y * 0.5f)), Style.Color(StyleColor.TextDim), driver.Path);
                }
                Gui.FlexibleSpace();
                if (driver.BuildError is string error)
                {
                    Gui.Label("Build failed");
                    Gui.Tooltip(error);
                }
            }
        }

        private static void DrawTools(ModelImportDriver driver, ModelImportViewState view, bool compact)
        {
            using (Gui.Card("##model_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool dirty = driver.HasPendingChanges || (driver.Draft.ExtractOnSave && driver.ExtractCount > 0);
                bool built = driver.Guid.Length > 0 && driver.BuildError is null && driver.Outputs.Count > 0;
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                int rows = compact ? 3 : 3;
                using var canvas = Gui.Canvas("##model_tool_buttons", new Vector2(width, step * rows));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool apply = ToggleButton.Draw(draw, "##apply", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    !dirty ? "No unsaved changes" : driver.Draft.ExtractOnSave && driver.ExtractCount > 0 ? "Extract the ticked materials and textures, then write the import settings and reimport"
                        : "Write the import settings and reimport", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, driver.HasPendingChanges, ToggleDot.None).Clicked();
                y += step;
                bool reimport = ToggleButton.Draw(draw, "##reimport", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Rotate, null, "Reimport", null,
                    "Build the model again from the file", false, true, ToggleDot.None).Clicked();
                bool archetype = ToggleButton.Draw(draw, "##archetype", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Blocks, Style.Color(StyleColor.IconWarning),
                    "Archetype", null, built ? "Create an archetype from this model (one Mesh Object per mesh)" : "Build the model first", false, built, ToggleDot.None).Clicked();
                y += step;
                bool reveal = false, open = false;
                if (compact)
                    open = ToggleButton.Draw(draw, "##open_editor", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Mesh, _meshColor, "Open in Model Editor", null,
                        "Edit the import in the Model Editor", false, true, ToggleDot.None).Clicked();
                else
                    reveal = ToggleButton.Draw(draw, "##reveal", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.FolderOpen, null, "Reveal", null,
                        "Show the file in the file browser", false, true, ToggleDot.None).Clicked();

                if (apply)
                    driver.Apply();
                else if (revert)
                    driver.Revert();
                else if (reimport)
                    driver.Reimport();
                else if (archetype)
                    AssetCreate.ArchetypeFromModel(driver.Path);
                else if (reveal && ProjectService.Assets is { } assets)
                    NavigatorPanel.RevealInExplorer(assets.FullPath(driver.Path));
                else if (open)
                    ModelEditorPanel.Open(driver.Path);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Contents (full layout, left column)
        // ------------------------------------------------------------
        private static void DrawContentsCard(ModelImportDriver driver, ModelImportViewState view)
        {
            using (Gui.Card("##model_contents", "Contents", Icon.Stack, null, Style.Color(StyleColor.Icon)))
            {
                IReadOnlyList<ModelDataTab> tabs = TabsOf(driver);
                List<(ModelDataTab Tab, string Label, int On, int Total, bool Later)> rows = new()
                {
                    (ModelDataTab.Meshes, "Meshes", driver.MeshesOn, driver.MeshNames.Count(), false),
                };
                if (driver.HasHierarchy)
                    rows.Add((ModelDataTab.Hierarchy, "Hierarchy", driver.Contents.NodeList.Count, driver.Contents.NodeList.Count, false));
                if (driver.HasSkeleton)
                    rows.Add((ModelDataTab.Hierarchy, "Skeleton", 0, driver.Contents.Bones, true));
                if (driver.Contents.Clips.Count > 0)
                    rows.Add((ModelDataTab.Animations, "Animations", 0, driver.Contents.Clips.Count, true));
                if (driver.Contents.Materials.Count > 0)
                    rows.Add((ModelDataTab.Materials, "Materials", driver.Contents.Materials.Count(m => driver.MaterialStatus(m.Name) == ModelExtractStatus.Extracted),
                        driver.Contents.Materials.Count, false));
                if (driver.Contents.TextureFiles.Count > 0)
                    rows.Add((ModelDataTab.Materials, "Textures", driver.Contents.TextureFiles.Count(t => driver.TextureStatus(t) is ModelExtractStatus.Extracted or ModelExtractStatus.InProject),
                        driver.Contents.TextureFiles.Count, false));
                if (driver.MeshNames.Any())
                    rows.Add((ModelDataTab.Collision, "Collision", MeshesWithCollision(driver), CollisionMeshes(driver).Count, false));
                if (driver.Contents.Cameras + driver.Contents.Lights > 0)
                    rows.Add((ModelDataTab.Settings, "Cameras and Lights", 0, driver.Contents.Cameras + driver.Contents.Lights, true));

                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                using var canvas = Gui.Canvas("##model_content_rows", new Vector2(width, rows.Count * RowHeight));
                Painter draw = canvas.Draw;
                float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
                for (int i = 0; i < rows.Count; i++)
                {
                    (ModelDataTab tab, string label, int on, int total, bool later) = rows[i];
                    float y = i * RowHeight;
                    Rect row = Rect.FromXYWH(0.0f, y, width, RowHeight);
                    int tabIndex = IndexOf(tabs, tab);
                    bool selected = tabIndex == view.Tab;
                    Result hit;
                    using (Gui.Id(i))
                        hit = Gui.HitArea("##content_row", Rect.FromXYWH(24.0f, y, width - 24.0f, RowHeight));
                    if (selected || hit.Hovered())
                        draw.RectFilled(row, new Color32(255, 255, 255, (byte)(selected ? 14 : 8)));
                    if (selected)
                        EditorStyle.SelectionBar(draw, 0.0f, RowHeight);
                    if (hit.Clicked() && tabIndex >= 0)
                        view.Tab = tabIndex;
                    CheckState state = later ? CheckState.Off : on == 0 ? CheckState.Off : on >= total ? CheckState.On : CheckState.Mixed;
                    Rect box = Rect.FromXYWH(6.0f, y + 4.0f, 14.0f, 14.0f);
                    bool canToggle = tab == ModelDataTab.Meshes;
                    using (Gui.Id(i))
                    {
                        Result check = canToggle ? Gui.HitArea("##content_check", box) : default;
                        DrawCheck(draw, box, state, canToggle);
                        if (canToggle)
                            Gui.Tooltip(state == CheckState.On ? "Turn every mesh off" : "Import every mesh");
                        if (check.Clicked())
                            foreach (string mesh in driver.MeshNames.ToList())
                                driver.SetMeshImported(mesh, state != CheckState.On);
                    }
                    draw.Text(new Vector2(26.0f, y + textY), Style.Color(later ? StyleColor.TextDim : StyleColor.Text), label);
                    string chip = later ? "later" : $"{on}/{total}";
                    Vector2 m = Gui.MeasureText(chip);
                    Rect chipRect = Rect.FromXYWH(width - m.x - 12.0f, y + 3.0f, m.x + 8.0f, RowHeight - 6.0f);
                    draw.RectFilled(chipRect, later ? new Color32(_laterColor.r, _laterColor.g, _laterColor.b, 40) : new Color32(255, 255, 255, 18), 3.0f);
                    draw.Text(new Vector2(chipRect.min.x + 4.0f, y + textY), later ? _laterColor : Style.Color(StyleColor.TextDim), chip);
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static int IndexOf(IReadOnlyList<ModelDataTab> tabs, ModelDataTab tab)
        {
            for (int i = 0; i < tabs.Count; i++)
                if (tabs[i] == tab)
                    return i;
            return -1;
        }

        private enum CheckState
        {
            Off,
            On,
            Mixed,
        }

        private static void DrawCheck(Painter draw, Rect box, CheckState state, bool enabled)
        {
            Color32 accent = Style.Color(StyleColor.Accent);
            if (!enabled)
                accent = new Color32(accent.r, accent.g, accent.b, 110);
            if (state == CheckState.Off)
            {
                draw.RectFilled(box, new Color32(20, 21, 24, 255), 2.0f);
                draw.Rect(box, new Color32(255, 255, 255, (byte)(enabled ? 60 : 30)), 2.0f, 1.0f);
                return;
            }
            draw.RectFilled(box, accent, 2.0f);
            Color32 mark = Style.Color(StyleColor.TextOnAccent);
            if (state == CheckState.Mixed)
            {
                draw.Line(new Vector2(box.min.x + 3.5f, box.Center.y), new Vector2(box.max.x - 3.5f, box.Center.y), mark, 2.0f);
                return;
            }
            draw.Line(new Vector2(box.min.x + 3.0f, box.Center.y), new Vector2(box.min.x + 6.0f, box.max.y - 3.5f), mark, 2.0f);
            draw.Line(new Vector2(box.min.x + 6.0f, box.max.y - 3.5f), new Vector2(box.max.x - 2.5f, box.min.y + 3.5f), mark, 2.0f);
        }

        private static void DrawTagsCard(ModelImportDriver driver, ModelImportViewState view)
        {
            if (ProjectService.Assets is not { } assets)
                return;
            using (Gui.Card("##model_tags_card", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                view.Tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
            Gui.Space(EditorStyle.BarGap);
        }

        // ------------------------------------------------------------
        // Side tabs and cards
        // ------------------------------------------------------------
        private static void DrawTabs(ModelImportDriver driver, ModelImportViewState view, TabEdge edge, float height)
        {
            IReadOnlyList<ModelDataTab> kinds = TabsOf(driver);
            List<SideTab> tabs = new(kinds.Count);
            for (int i = 0; i < kinds.Count; i++)
            {
                (string name, Icon icon) = TabInfo(kinds[i]);
                Color32? color = kinds[i] switch
                {
                    ModelDataTab.Meshes => _meshColor,
                    ModelDataTab.Materials => Style.Color(StyleColor.IconMaterial),
                    ModelDataTab.Collision => CollisionColor,
                    _ => null,
                };
                tabs.Add(new SideTab(kinds[i] == ModelDataTab.All ? "All data in the file" : name, icon, color)
                {
                    DividerBefore = i == 1 || kinds[i] == ModelDataTab.Settings,
                });
            }
            int selected = Math.Clamp(view.Tab, 0, kinds.Count - 1);
            SideTabs.Draw("##model_tabs", height, edge, tabs, ref selected);
            view.Tab = selected;
        }

        private static void DrawCards(ModelImportDriver driver, ModelImportViewState view)
        {
            IReadOnlyList<ModelDataTab> tabs = TabsOf(driver);
            view.Tab = Math.Clamp(view.Tab, 0, tabs.Count - 1);
            ModelDataTab tab = tabs[view.Tab];
            bool all = tab == ModelDataTab.All;
            if (all || tab == ModelDataTab.Meshes)
            {
                DrawMeshesCard(driver, view);
                DrawSelectionCard(driver, view);
            }
            if ((all || tab == ModelDataTab.Hierarchy) && (driver.HasHierarchy || driver.HasSkeleton))
                DrawHierarchyCard(driver, view);
            if ((all || tab == ModelDataTab.Animations) && driver.Contents.Clips.Count > 0)
                DrawAnimationsCard(driver);
            if ((all || tab == ModelDataTab.Materials) && (driver.Contents.Materials.Count > 0 || driver.Contents.TextureFiles.Count > 0))
                DrawMaterialsCard(driver, view);
            if ((all || tab == ModelDataTab.Collision) && driver.MeshNames.Any())
            {
                DrawCollisionCard(driver, view);
                DrawMeshCollisionCard(driver, view);
            }
            if (all || tab == ModelDataTab.Settings)
                DrawSettingsCard(driver);
        }

        private static void Later(string text)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                Vector2 m = Gui.MeasureText("later");
                using (var chip = Gui.Canvas("##later", new Vector2(m.x + 10.0f, RowHeight)))
                {
                    chip.Draw.RectFilled(Rect.FromXYWH(0.0f, 3.0f, m.x + 8.0f, RowHeight - 6.0f), new Color32(_laterColor.r, _laterColor.g, _laterColor.b, 40), 3.0f);
                    chip.Draw.Text(new Vector2(4.0f, (RowHeight - m.y) * 0.5f), _laterColor, "later");
                }
                Gui.Label(text);
            }
        }

        // The submesh rows as Mesh and Material table rows: the tick imports the whole mesh (rows of meshes that aren't
        // imported stay listed, unticked), the material is the submesh's starting material for new instances.
        private sealed class ModelSubmeshRows : ISubmeshMaterials
        {
            private readonly ModelImportDriver _driver;
            private readonly ModelImportViewState _view;

            public ModelSubmeshRows(ModelImportDriver driver, ModelImportViewState view)
            {
                _driver = driver;
                _view = view;
            }

            private AssetItem? Find(string submesh) => _driver.SubmeshItems.FirstOrDefault(i => string.Equals(i.Guid, submesh, StringComparison.OrdinalIgnoreCase));

            public string Model => _driver.Guid;
            public void SetModel(string modelGuid) { }
            public IReadOnlyList<AssetItem> Submeshes => _driver.SubmeshItems.ToList();
            public bool ShowModelPicker => false;
            public string IncludeVerb => "imported";
            public bool IsDrawn(string submesh) => Find(submesh) is AssetItem item && _driver.Draft.IsMeshImported(ModelSubmeshes.MeshOf(item));

            public void SetDrawn(string submesh, bool drawn)
            {
                if (Find(submesh) is AssetItem item)
                    _driver.SetMeshImported(ModelSubmeshes.MeshOf(item), drawn);
            }

            public string MaterialOf(string submesh)
            {
                AssetItem? item = Find(submesh);
                string? guid = _driver.Draft.Resolve(submesh, item is null ? string.Empty : ModelSubmeshes.NameOf(item), out string? pending);
                return guid ?? (pending is not null && _driver.Contents.Materials.Any(m => m.Name == pending) ? AssetPicker.PendingPrefix + pending : string.Empty);
            }

            public void SetMaterial(string submesh, string material)
            {
                if (material.StartsWith(AssetPicker.PendingPrefix, StringComparison.Ordinal))
                    _driver.SetPending(submesh, material[AssetPicker.PendingPrefix.Length..]);
                else if (material.Length == 0)
                    _driver.SetPending(submesh, string.Empty);
                else
                    _driver.SetMaterial(submesh, material);
            }

            public IReadOnlyList<AssetChoice> ExtraChoices =>
                _driver.Contents.Materials.Where(m => _driver.MaterialStatus(m.Name) != ModelExtractStatus.Extracted)
                    .Select(m => new AssetChoice(AssetPicker.PendingPrefix + m.Name, m.Name, m.Name)).ToList();

            public bool IsSelected(string submesh) =>
                Find(submesh) is AssetItem item && _view.SelectedMesh == ModelSubmeshes.MeshOf(item) && _view.SelectedSlot == ModelSubmeshes.NameOf(item);

            public void Select(string submesh)
            {
                if (Find(submesh) is not AssetItem item)
                    return;
                _view.SelectedMesh = ModelSubmeshes.MeshOf(item);
                _view.SelectedSlot = ModelSubmeshes.NameOf(item);
            }

            public bool IsMeshSelected(string mesh) => _view.SelectedMesh == mesh && _view.SelectedSlot is null;

            public void SelectMesh(string mesh)
            {
                _view.SelectedMesh = mesh;
                _view.SelectedSlot = null;
            }
        }

        // Mesh and Material: the shared table (no model picker; Edit Here mounts the Material Editor).
        private static void DrawMeshesCard(ModelImportDriver driver, ModelImportViewState view)
        {
            using (Gui.Card("##model_meshes", "Mesh and Material", Icon.Mesh, null, _meshColor))
            {
                if (!driver.MeshNames.Any())
                {
                    Gui.Label("The file has no mesh.");
                    return;
                }
                using (AssetPicker.Referrer(driver.Path))
                    view.Table.OnGUI(new ModelSubmeshRows(driver, view));
                Gui.Label("New Mesh Renderers and archetypes start with these materials.");
                Gui.Tooltip("Each keeps its own materials afterwards; changing them here doesn't update existing ones");
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // The selected mesh or submesh: details and its item tags.
        private static void DrawSelectionCard(ModelImportDriver driver, ModelImportViewState view)
        {
            if (view.SelectedMesh is not string mesh || !driver.MeshNames.Contains(mesh))
                return;
            FbxContents.Part? part = view.SelectedSlot is string slot ? driver.PartsOf(mesh).FirstOrDefault(p => p.Material == slot) : null;
            bool on = driver.Draft.IsMeshImported(mesh);
            string title = part is null ? mesh : $"{mesh} / {part.Material}";
            using (Gui.Card("##model_selection", title, part is null ? Icon.Mesh : Icon.Data, null, part is null ? _meshColor : Style.Color(StyleColor.IconMaterial)))
            {
                if (part is null)
                {
                    bool import = on;
                    if (Gui.Checkbox("Import", ref import))
                        driver.SetMeshImported(mesh, import);
                    List<FbxContents.Part> parts = driver.PartsOf(mesh).ToList();
                    Gui.PropertyLabel("Submeshes", parts.Count.ToString());
                    Gui.PropertyLabel("Triangles", parts.Sum(p => p.Triangles).ToString("N0"));
                    Gui.PropertyLabel("Vertices", parts.Sum(p => p.Vertices).ToString("N0"));
                    Gui.PropertyLabel("Skinned", driver.Contents.Skins > 0 ? "The file has skin data (later)" : "No");
                    if (!on)
                        Gui.Label("Turned off: its submesh items stay in the meta as missing and get their GUIDs back when it is imported again.");
                    return;
                }
                Gui.PropertyLabel("Triangles", part.Triangles.ToString("N0"));
                Gui.PropertyLabel("Vertices", part.Vertices.ToString("N0"));
                Gui.PropertyLabel("Channels", Channels(part.Channels));
                Gui.PropertyLabel("Bounds", $"{part.BoundsMax[0] - part.BoundsMin[0]:0.###} x {part.BoundsMax[1] - part.BoundsMin[1]:0.###} x {part.BoundsMax[2] - part.BoundsMin[2]:0.###}");
                AssetItem? item = driver.ItemOf(mesh, part.Material);
                if (item is not null && driver.Draft.MaterialOf(item.Guid) is string material)
                    Gui.PropertyLabel("Material", AssetBrowser.NameOf(material));
                Gui.Space(2.0f);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label("Item Tags");
                if (item is null || ProjectService.Assets is not { } assets)
                    Gui.Label("Build the model to tag this submesh.");
                else
                {
                    view.ItemTags.OnDraftItemGUI(assets.Tags, assets.Index, driver.Tags, item.Guid);
                    if (item.Missing)
                        Gui.Label("Not imported now; the item keeps its GUID and tags.");
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static void DrawHierarchyCard(ModelImportDriver driver, ModelImportViewState view)
        {
            using (Gui.Card("##model_hierarchy", "Hierarchy and Skeleton", Icon.Hierarchy, null, Style.Color(StyleColor.Icon)))
            {
                List<MeshAssets.RawNode> nodes = driver.Contents.NodeList;
                Gui.PropertyLabel("Nodes", nodes.Count.ToString());
                Gui.PropertyLabel("With a mesh", nodes.Count(n => n.Mesh >= 0).ToString());
                if (driver.HasSkeleton)
                    Later($"{driver.Contents.Bones} bones, {driver.Contents.Skins} skin(s): skeletons and skinning come later");
                int shown = Math.Min(nodes.Count, 40);
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                using var canvas = Gui.Canvas("##model_nodes", new Vector2(width, shown * 18.0f));
                Painter draw = canvas.Draw;
                int[] depth = new int[nodes.Count];
                for (int i = 0; i < nodes.Count; i++)
                    depth[i] = nodes[i].Parent >= 0 && nodes[i].Parent < i ? depth[nodes[i].Parent] + 1 : 0;
                float textY = (18.0f - Gui.MeasureText("A").y) * 0.5f;
                for (int i = 0; i < shown; i++)
                {
                    float x = 4.0f + depth[i] * 12.0f, y = i * 18.0f;
                    bool mesh = nodes[i].Mesh >= 0;
                    draw.Icon(mesh ? Icon.Mesh : Icon.Gizmo, new Vector2(x + 6.0f, y + 9.0f), 11.0f, mesh ? _meshColor : Style.Color(StyleColor.TextDim));
                    draw.Text(new Vector2(x + 16.0f, y + textY), Style.Color(StyleColor.Text), nodes[i].Name.Length > 0 ? nodes[i].Name : "(root)");
                }
                if (nodes.Count > shown)
                    Gui.Label($"... and {nodes.Count - shown} more");
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static void DrawAnimationsCard(ModelImportDriver driver)
        {
            using (Gui.Card("##model_animations", "Animations", Icon.Play, null, Style.Color(StyleColor.Icon)))
            {
                Later("Clips import into the model's data in a later slice");
                float fps = driver.Contents.FramesPerSecond > 0.0f ? driver.Contents.FramesPerSecond : 30.0f;
                foreach (FbxContents.Clip clip in driver.Contents.Clips)
                    Gui.PropertyLabel(clip.Name, $"{clip.End - clip.Start:0.##} s · {MathF.Round((float)(clip.End - clip.Start) * fps)} frames");
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private const float ItemHeight = 36.0f;

        // Materials and Textures: the FBX's materials and texture files as two flat lists, each item with an extract check,
        // its name, status and complete destination path (a folder button overrides it), then the default folders and the
        // tool-style Extract on Save toggle and Extract button.
        private static void DrawMaterialsCard(ModelImportDriver driver, ModelImportViewState view)
        {
            int toExtract = driver.ExtractCount;
            using (Gui.Card("##model_materials", "Materials and Textures", Icon.Material, null, Style.Color(StyleColor.IconMaterial)))
            {
                if (driver.Contents.Materials.Count > 0)
                {
                    SectionLabel(Icon.Material, "Materials");
                    using (ListWell well = new("##materials_well", driver.Contents.Materials.Count))
                        for (int i = 0; i < driver.Contents.Materials.Count; i++)
                            DrawMaterialItem(driver, view, driver.Contents.Materials[i], well, i);
                }
                if (driver.Contents.TextureFiles.Count > 0)
                {
                    Gui.Space(4.0f);
                    SectionLabel(Icon.Image, "Textures");
                    using (ListWell well = new("##textures_well", driver.Contents.TextureFiles.Count))
                        for (int i = 0; i < driver.Contents.TextureFiles.Count; i++)
                            DrawTextureItem(driver, view, driver.Contents.TextureFiles[i], well, i);
                }
                Gui.Space(4.0f);
                view.MaterialFolder.DefaultFolder = null;
                string materials = driver.DefaultMaterialFolder;
                if (view.MaterialFolder.Field("##materials_to", "Materials to", ref materials))
                    driver.SetDefaultFolder(false, materials);
                string textures = driver.DefaultTextureFolder;
                if (view.TextureFolder.Field("##textures_to", "Textures to", ref textures))
                    driver.SetDefaultFolder(true, textures);
                Gui.Space(2.0f);
                float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
                float half = width * 0.5f;
                using var canvas = Gui.Canvas("##extract_buttons", new Vector2(width, RowHeight));
                Painter draw = canvas.Draw;
                bool onSave = driver.Draft.ExtractOnSave;
                if (ToggleButton.Draw(draw, "##extract_on_save", Rect.FromXYWH(1.0f, 0.0f, half - 2.0f, RowHeight), Icon.Save, null, "Extract on Save", null,
                    "Extract the ticked materials and textures when the model is saved", onSave, true, ToggleDot.Check).Clicked())
                    driver.SetExtractOnSave(!onSave);
                string tip = toExtract == 0 ? "Nothing to extract" : $"Write {driver.MaterialsToExtract} material(s) and {driver.TexturesToExtract} texture(s) into the project";
                if (ToggleButton.Draw(draw, "##extract", Rect.FromXYWH(half + 1.0f, 0.0f, half - 2.0f, RowHeight), Icon.File, null,
                    toExtract == 0 ? "Extract" : $"Extract {toExtract}", null, tip, false, toExtract > 0, toExtract > 0 ? ToggleDot.Accent : ToggleDot.None).Clicked() && toExtract > 0)
                    driver.Extract();
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static void SectionLabel(Icon icon, string text)
        {
            using var canvas = Gui.Canvas("##section_" + text, new Vector2(MathF.Max(Gui.AvailableSize.x, 60.0f), 18.0f));
            Color32 dim = Style.Color(StyleColor.TextDim);
            canvas.Draw.Icon(icon, new Vector2(7.0f, 9.0f), 12.0f, dim);
            canvas.Draw.Text(new Vector2(18.0f, MathF.Round(9.0f - Gui.MeasureText(text).y * 0.5f)), dim, text);
        }

        private static (string Label, Color32 Fill, Color32 Text) StatusChip(ModelExtractStatus status) => status switch
        {
            ModelExtractStatus.ToExtract => ("to extract", new Color32(74, 58, 24, 255), new Color32(240, 196, 106, 255)),
            ModelExtractStatus.Extracted => ("extracted", new Color32(30, 58, 38, 255), new Color32(143, 209, 158, 255)),
            ModelExtractStatus.Embedded => ("embedded", new Color32(29, 49, 80, 255), new Color32(143, 184, 234, 255)),
            ModelExtractStatus.InProject => ("in project", new Color32(30, 58, 38, 255), new Color32(143, 209, 158, 255)),
            ModelExtractStatus.Missing => ("missing", new Color32(80, 34, 34, 255), new Color32(234, 150, 150, 255)),
            _ => ("skipped", new Color32(51, 51, 51, 255), new Color32(136, 136, 136, 255)),
        };

        private static float Chip(Painter draw, float x, float y, string text, Color32 fill, Color32 color)
        {
            Vector2 m = Gui.MeasureText(text);
            Rect rect = Rect.FromXYWH(x, y, m.x + 10.0f, m.y + 2.0f);
            draw.RectFilled(rect, fill, 3.0f);
            draw.Text(new Vector2(x + 5.0f, y + 1.0f), color, text);
            return rect.Width;
        }

        // One item: check, swatch or icon, name (+ chips), status chip, folder button; the complete path below in mono.
        // A list drawn as one canvas inside a dark inset well (like an input field), rows striped inside it, so the rows
        // stand apart from the card.
        private readonly ref struct ListWell
        {
            private readonly CanvasScope _canvas;

            public ListWell(string id, int rows)
            {
                Width = MathF.Max(Gui.AvailableSize.x, 160.0f);
                _canvas = Gui.Canvas(id, new Vector2(Width, MathF.Max(rows, 1) * ItemHeight + 2.0f));
                Draw = _canvas.Draw;
                Rect well = Rect.FromXYWH(0.0f, 0.0f, Width, MathF.Max(rows, 1) * ItemHeight + 2.0f);
                Draw.RectFilled(well, new Color32(24, 25, 28, 255), 3.0f);
                Draw.Line(new Vector2(3.0f, 0.5f), new Vector2(Width - 3.0f, 0.5f), new Color32(12, 12, 14, 255));
                Draw.Rect(well, new Color32(48, 50, 56, 255), 3.0f, 1.0f);
                for (int i = 1; i < rows; i += 2)
                    Draw.RectFilled(Rect.FromXYWH(1.0f, 1.0f + i * ItemHeight, Width - 2.0f, ItemHeight), new Color32(255, 255, 255, 12));
            }

            public float Width { get; }
            public Painter Draw { get; }
            public float RowTop(int row) => 1.0f + row * ItemHeight;

            public void Dispose() => _canvas.Dispose();
        }

        // One row of a ListWell: check, swatch or icon, name (+ chips), status chip, folder button; the complete path below in mono.
        private static void DrawItem(ModelImportDriver driver, ModelImportViewState view, bool texture, string name, string destination, ModelExtractStatus status,
            bool canTick, bool canMove, Action<Painter, Vector2> drawGlyph, IReadOnlyList<string> chips, ListWell well, int row)
        {
            float width = well.Width;
            float top = well.RowTop(row);
            Painter draw = well.Draw;
            string key = (texture ? "t:" : "m:") + name;
            using (Gui.Id(key))
            {
                bool ticked = canTick && driver.IsTicked(texture, name);
                Rect box = Rect.FromXYWH(6.0f, top + 5.0f, 14.0f, 14.0f);
                if (canTick)
                {
                    if (Gui.HitArea("##tick", Rect.FromXYWH(4.0f, top + 3.0f, 18.0f, 18.0f)).Clicked() && status != ModelExtractStatus.Extracted)
                        driver.SetExtract(texture, name, !ticked);
                    Gui.Tooltip(status == ModelExtractStatus.Extracted ? "Already extracted" : ticked ? "Extract it (click to skip)" : "Skipped (click to extract it)");
                }
                DrawCheck(draw, box, ticked || status == ModelExtractStatus.Extracted ? CheckState.On : CheckState.Off, canTick && status != ModelExtractStatus.Extracted);
                drawGlyph(draw, new Vector2(33.0f, top + 12.0f));
                float textY = top + MathF.Round(12.0f - Gui.MeasureText("A").y * 0.5f);
                Color32 text = Style.Color(status == ModelExtractStatus.Skipped ? StyleColor.TextDim : StyleColor.Text);
                draw.Text(new Vector2(44.0f, textY), text, name);
                float x = 44.0f + Gui.MeasureText(name).x + 6.0f;
                foreach (string chip in chips)
                    x += Chip(draw, x, textY - 1.0f, chip, new Color32(58, 38, 38, 255), new Color32(233, 163, 163, 255)) + 4.0f;
                (string label, Color32 fill, Color32 color) = StatusChip(status);
                float buttonX = width - 26.0f;
                float chipWidth = Gui.MeasureText(label).x + 10.0f;
                Chip(draw, buttonX - chipWidth - 6.0f, textY - 1.0f, label, fill, color);
                bool overridden = driver.IsOverridden(texture, name);
                using (Gui.Font(FontStyle.Mono))
                    draw.Text(new Vector2(44.0f, top + 20.0f), overridden ? new Color32(127, 179, 238, 255) : Style.Color(StyleColor.TextDim), destination);
                if (!canMove)
                    return;
                Rect button = Rect.FromXYWH(buttonX, top + 2.0f, 20.0f, 20.0f);
                Result hit = Gui.HitArea("##folder", button);
                Gui.Tooltip(overridden ? "Change the folder (overridden)" : "Change the folder");
                draw.RectFilled(button, Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button), 2.0f);
                draw.Icon(Icon.Folder, button.Center, 13.0f, overridden ? new Color32(127, 179, 238, 255) : Style.Color(StyleColor.Text));
                FolderField field = view.RowFolder(key);
                field.DefaultFolder = texture ? driver.DefaultTextureFolder : driver.DefaultMaterialFolder;
                string folder = destination.Contains('/') ? destination[..destination.LastIndexOf('/')] : AssetIndex.RootFolder;
                if (field.Popup("##row_folder", hit.Clicked(), new Vector2(MathF.Max(width - 260.0f, 0.0f), button.max.y + 2.0f), ref folder))
                    driver.SetFolder(texture, name, field.ChoseDefault ? null : folder);
            }
        }

        private static void DrawMaterialItem(ModelImportDriver driver, ModelImportViewState view, FbxContents.Material material, ListWell well, int row)
        {
            ModelExtractStatus status = driver.MaterialStatus(material.Name);
            Color32 swatch = new((byte)(Math.Clamp(material.BaseColor[0], 0.0f, 1.0f) * 255.0f), (byte)(Math.Clamp(material.BaseColor[1], 0.0f, 1.0f) * 255.0f),
                (byte)(Math.Clamp(material.BaseColor[2], 0.0f, 1.0f) * 255.0f), 255);
            DrawItem(driver, view, false, material.Name, driver.MaterialDestination(material.Name), status, true, status != ModelExtractStatus.Extracted,
                (draw, c) => draw.CircleFilled(c, 6.0f, swatch), Array.Empty<string>(), well, row);
        }

        private static void DrawTextureItem(ModelImportDriver driver, ModelImportViewState view, FbxContents.Texture texture, ListWell well, int row)
        {
            ModelExtractStatus status = driver.TextureStatus(texture);
            List<string> chips = driver.Contents.MaterialsUsing(texture).Select(m => m.Name).ToList();
            if (chips.Count == 0)
                chips.Add("no material");
            bool movable = status is ModelExtractStatus.Embedded or ModelExtractStatus.Skipped;
            string destination = status == ModelExtractStatus.Missing ? "Not in the file and not found under Assets/" : driver.TextureDestination(texture);
            DrawItem(driver, view, true, texture.Name, destination, status, movable, movable,
                (draw, c) => draw.Icon(Icon.Image, c, 13.0f, new Color32(127, 176, 224, 255)), chips, well, row);
        }

        private static readonly string[] _axes = { "Y up", "Z up" };
        private static readonly string[] _normals = { "Import", "Recalculate" };

        private static void DrawSettingsCard(ModelImportDriver driver)
        {
            using (Gui.Card("##model_settings", "Import Settings", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                ModelImportSettings draft = driver.Draft;
                float scale = draft.Scale;
                if (Gui.Field("Scale", ref scale, 0.01f) && scale > 0.0f)
                {
                    draft.Scale = scale;
                    driver.Changed();
                }
                int axis = draft.SourceZUp ? 1 : 0;
                if (Gui.Combo("Up Axis", ref axis, _axes))
                {
                    draft.UpAxis = axis == 1 ? "z" : "y";
                    driver.Changed();
                }
                int normals = draft.RecalculateNormals ? 1 : 0;
                if (Gui.Combo("Normals", ref normals, _normals))
                {
                    draft.Normals = normals == 1 ? "recalculate" : "import";
                    driver.Changed();
                }
                FbxContents contents = driver.Contents;
                Gui.PropertyLabel("File units", contents.UnitMeters > 0.0f ? $"{contents.UnitMeters:0.####} m per unit (converted to meters)" : "unknown");
                Gui.PropertyLabel("Frame rate", contents.FramesPerSecond > 0.0f ? $"{contents.FramesPerSecond:0.##} fps" : "none");
                if (contents.Cameras + contents.Lights > 0)
                    Later($"{contents.Cameras} camera(s), {contents.Lights} light(s) aren't imported yet");
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static readonly string[] _collisionModes = { "None", "Convex Hull", "Convex Hull and Triangle Mesh" };
        private static string _collisionStatsKey = string.Empty;
        private static long _collisionStatsTime;
        private static string _collisionStats = string.Empty;

        private static void DrawCollisionCard(ModelImportDriver driver, ModelImportViewState view)
        {
            ModelPreview preview = view.Preview;
            Gui.CardAction(preview.CollisionShowWhole ? Icon.Eye : Icon.EyeOff,
                preview.CollisionShowWhole ? "Hide the whole model's collision in the preview" : "Show the whole model's collision in the preview");
            using (Gui.Card("##model_collision", "Collision", Icon.Physics, null, CollisionColor))
            {
                ModelImportSettings draft = driver.Draft;
                int mode = Math.Max(Array.IndexOf(CollisionAssets.Modes, draft.Collision), 0);
                if (Gui.Combo("Mode", ref mode, _collisionModes))
                {
                    draft.Collision = CollisionAssets.Modes[mode];
                    driver.Changed();
                }
                Gui.Tooltip("Convex Hull: a hull any body can use. Convex Hull and Triangle Mesh: also the exact triangles, for static and kinematic bodies (dynamic ones use the hull).");
                if (mode != 0)
                {
                    int hull = draft.MaxHullVertices;
                    if (Gui.Slider("Max Hull Vertices", ref hull, 4, 255))
                    {
                        draft.MaxHullVertices = hull;
                        driver.Changed();
                    }
                }
                Gui.PropertyLabel("Built", CollisionStats(driver.Guid));
            }
            if (Gui.TakeCardAction())
            {
                preview.CollisionShowWhole = !preview.CollisionShowWhole;
                preview.CollisionOverlay = true;
            }
            Gui.Space(EditorStyle.BarGap);
        }

        // The combined item's counts from the built .xdc, re-read when the file changes.
        private static string CollisionStats(string guid)
        {
            if (ProjectService.Current is not { } project || guid.Length == 0)
                return "no collision data";
            string path = Path.Combine(project.Root, "Library", "Data", "Models", guid + CollisionAssets.ProcessedExtension);
            if (!File.Exists(path))
                return "no collision data";
            long time = File.GetLastWriteTimeUtc(path).Ticks;
            if (_collisionStatsKey == path && _collisionStatsTime == time)
                return _collisionStats;
            _collisionStatsKey = path;
            _collisionStatsTime = time;
            _collisionStats = CollisionAssets.ReadSummary(path) is not { } summary ? "unreadable collision data"
                : summary.HasMesh ? $"hull {summary.HullPoints} vertices, {summary.HullFaces} faces · mesh {summary.MeshTriangles} triangles · {summary.SubmeshItems} collision item(s)"
                : $"hull {summary.HullPoints} vertices, {summary.HullFaces} faces · {summary.SubmeshItems} collision item(s)";
            return _collisionStats;
        }

        private static void DrawPreviewCard(ModelImportDriver driver, ModelImportViewState view, float height)
        {
            using var card = Gui.Card("##model_preview_card", "Preview", Icon.Sphere, null, Style.Color(StyleColor.Icon), ref view.PreviewOpen);
            if (!card.IsOpen)
                return;
            float width = MathF.Max(Gui.AvailableSize.x, 64.0f);
            view.Preview.OnGUI(driver, view.SelectedMesh, view.SelectedSlot, new Vector2(width, MathF.Max(height, 80.0f)));
        }

        // ------------------------------------------------------------
        // Timeline and summary
        // ------------------------------------------------------------
        private static void DrawTimeline(ModelImportDriver driver, ModelImportViewState view)
        {
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                bool open = view.TimelineOpen;
                if (Gui.IconToggle("##timeline_toggle", Icon.Clock, ref open, Style.Color(StyleColor.Icon)))
                    view.TimelineOpen = open;
                Gui.Label("Timeline");
                Later(driver.Contents.Clips.Count > 0 ? $"{driver.Contents.Clips.Count} take(s) in the file; clip editing comes with animations" : "No takes in this file");
            }
            if (!view.TimelineOpen)
                return;
            using (Gui.Disabled(true))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
                int lanes = Math.Max(1, Math.Min(driver.Contents.Clips.Count, 3));
                using var canvas = Gui.Canvas("##timeline_lanes", new Vector2(width, lanes * 16.0f));
                double end = driver.Contents.Clips.Count > 0 ? driver.Contents.Clips.Max(c => c.End) : 1.0;
                for (int i = 0; i < lanes; i++)
                {
                    Rect lane = Rect.FromXYWH(0.0f, i * 16.0f + 1.0f, width, 14.0f);
                    canvas.Draw.RectFilled(lane, new Color32(255, 255, 255, 10), 2.0f);
                    if (i < driver.Contents.Clips.Count)
                    {
                        FbxContents.Clip clip = driver.Contents.Clips[i];
                        float x0 = (float)(clip.Start / end) * width, x1 = (float)(clip.End / end) * width;
                        canvas.Draw.RectFilled(Rect.FromXYWH(x0, lane.min.y, MathF.Max(x1 - x0, 2.0f), 14.0f), new Color32(90, 140, 200, 70), 2.0f);
                        canvas.Draw.Text(new Vector2(x0 + 4.0f, lane.min.y), Style.Color(StyleColor.TextDim), clip.Name);
                    }
                }
            }
        }

        private static void DrawSummary(ModelImportDriver driver)
        {
            using var area = Gui.ScrollArea("##model_summary", new Vector2(0.0f, SummaryHeight), ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            FillBackground();
            List<(string Value, string Label)> tiles = new()
            {
                ($"{driver.MeshesOn}/{driver.MeshNames.Count()}", "meshes on"),
                (FormatCount(driver.Contents.Parts.Where(p => driver.Draft.IsMeshImported(p.Mesh)).Sum(p => p.Triangles)), "triangles"),
            };
            if (driver.Contents.Materials.Count > 0)
                tiles.Add(($"{driver.MappedSubmeshes}/{driver.SubmeshItems.Count()}", "with material"));
            if (driver.ExtractCount > 0)
                tiles.Add((driver.ExtractCount.ToString(), "to extract"));
            if (driver.HasHierarchy)
                tiles.Add((driver.Contents.NodeList.Count.ToString(), "nodes"));
            if (driver.Contents.Clips.Count > 0)
                tiles.Add((driver.Contents.Clips.Count.ToString(), "clips"));
            float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
            float minTile = tiles.Max(t => MathF.Max(Gui.MeasureText(t.Label).x, Gui.MeasureText(t.Value).x)) + 14.0f;
            while (tiles.Count > 2 && tiles.Count * (minTile + 4.0f) - 4.0f > width)
                tiles.RemoveAt(tiles.Count - 1);
            float tileWidth = MathF.Min(MathF.Max((width - (tiles.Count - 1) * 4.0f) / tiles.Count, 40.0f), 120.0f);
            using (var canvas = Gui.Canvas("##model_tiles", new Vector2(width, 32.0f)))
            {
                Painter draw = canvas.Draw;
                for (int i = 0; i < tiles.Count; i++)
                {
                    Rect tile = Rect.FromXYWH(i * (tileWidth + 4.0f), 0.0f, tileWidth, 32.0f);
                    draw.RectFilled(tile, Style.Color(StyleColor.HeaderBg), 3.0f);
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(tile.min.x + 6.0f, tile.min.y + 2.0f), Style.Color(StyleColor.Text), tiles[i].Value);
                    draw.Text(new Vector2(tile.min.x + 6.0f, tile.min.y + 16.0f), Style.Color(StyleColor.TextDim), tiles[i].Label);
                }
            }
            string outputs = driver.Outputs.Count == 0 ? "not built" : string.Join(", ", driver.Outputs.Select(o => $"{o.Extension} {FormatSize(o.Size)}"));
            string line = $"FBX {driver.Contents.FileVersion} · {(driver.Draft.SourceZUp ? "Z up" : "Y up")} · scale {driver.Draft.Scale:0.###} · {outputs}";
            using (Gui.Font(FontStyle.Mono))
            {
                Vector2 m = Gui.MeasureText(line);
                using var text = Gui.Canvas("##model_outputs", new Vector2(width, m.y + 2.0f));
                text.Draw.Text(new Vector2(0.0f, 1.0f), Style.Color(StyleColor.TextDim), line);
            }
        }

        // ------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------
        private static string Channels(uint channels)
        {
            List<string> names = new() { "position" };
            if ((channels & MeshAssets.ChannelNormals) != 0)
                names.Add("normal");
            if ((channels & MeshAssets.ChannelTangents) != 0)
                names.Add("tangent");
            if ((channels & MeshAssets.ChannelUV0) != 0)
                names.Add("uv0");
            if ((channels & MeshAssets.ChannelColors) != 0)
                names.Add("color");
            return string.Join(", ", names);
        }

        private static string FormatCount(int count) => count >= 1000 ? $"{count / 1000.0f:0.#}k" : count.ToString();

        private static string FormatSize(long bytes) => bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.#} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} B";

        // XG_UI_TEST_MODEL_IMPORT=tab=<n>,select=<mesh>[/<slot>],<mesh>=off|on,preview=isolate|slots|uv|wire|normals|human|flat,
        // menu,extract,skip=<material or texture>,autoextract=on|off,itemtag=<tag>|-<tag> (on the selected submesh),save,editor: applied once, 60 frames after a driver first shows (editor opens the
        // Model Editor; the rest then applies there).
        private static class Test
        {
            private static readonly string? _spec = Environment.GetEnvironmentVariable("XG_UI_TEST_MODEL_IMPORT");
            private static int _frames;
            private static bool _done;
            private static bool _editorDone;

            private static void SetIn(HashSet<string> set, string key, bool on)
            {
                if (on)
                    set.Add(key);
                else
                    set.Remove(key);
            }

            public static void Apply(ModelImportDriver? driver, ModelImportViewState view, bool full)
            {
                if (_spec is null || driver is null || driver.Error is not null)
                    return;
                bool openEditor = _spec.Split(',').Contains("editor");
                if (openEditor && !full)
                {
                    if (!_editorDone && ++_frames == 60)
                    {
                        _editorDone = true;
                        _frames = 0;
                        ModelEditorPanel.Open(driver.Path);
                    }
                    return;
                }
                if (_done || ++_frames < 60)
                    return;
                _done = true;
                foreach (string part in _spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int eq = part.IndexOf('=');
                    string key = eq < 0 ? part : part[..eq];
                    string value = eq < 0 ? string.Empty : part[(eq + 1)..];
                    switch (key)
                    {
                        case "tab" when int.TryParse(value, out int tab):
                            view.Tab = tab;
                            break;
                        case "tab" when Enum.TryParse(value, true, out ModelDataTab named):
                            view.Tab = Math.Max(0, TabsOf(driver).ToList().IndexOf(named));
                            break;
                        case "layout":
                        {
                            string[] sizes = value.Split('/');
                            if (sizes.Length > 0 && float.TryParse(sizes[0], System.Globalization.CultureInfo.InvariantCulture, out float l))
                                view.LeftWidth = l;
                            if (sizes.Length > 1 && float.TryParse(sizes[1], System.Globalization.CultureInfo.InvariantCulture, out float r))
                                view.RightWidth = r;
                            if (sizes.Length > 2 && float.TryParse(sizes[2], System.Globalization.CultureInfo.InvariantCulture, out float t))
                            {
                                view.TimelineHeight = t;
                                view.TimelineOpen = true;
                            }
                            break;
                        }
                        case "collision":
                        {
                            string[] bits = value.Split(':');
                            ModelCollisionOverride entry = driver.Draft.CollisionOverrideOf(bits[0]);
                            if (bits.Length > 1)
                                entry.Mode = bits[1] == "default" ? string.Empty : bits[1];
                            if (bits.Length > 2 && int.TryParse(bits[2], out int hullLimit))
                                entry.MaxHullVertices = hullLimit;
                            driver.Draft.SetCollisionOverride(bits[0], entry);
                            driver.Changed();
                            view.SelectedCollisionMesh = bits[0];
                            view.SelectedCollisionSubmesh = null;
                            break;
                        }
                        case "eye":
                        {
                            bool off = value.EndsWith(":off", StringComparison.Ordinal);
                            string target = off ? value[..^4] : value;
                            if (target == "whole")
                                view.Preview.CollisionShowWhole = !off;
                            else if (target.Contains('/'))
                                SetIn(view.Preview.CollisionHiddenSubmeshes, target, off);
                            else
                                SetIn(view.Preview.CollisionHiddenMeshes, target, off);
                            view.Preview.CollisionOverlay = true;
                            break;
                        }
                        case "select":
                            int slash = value.IndexOf('/');
                            view.SelectedMesh = slash < 0 ? value : value[..slash];
                            view.SelectedSlot = slash < 0 ? null : value[(slash + 1)..];
                            break;
                        case "preview":
                            foreach (string option in value.Split('+'))
                                switch (option)
                                {
                                    case "isolate": view.Preview.Mode = ModelPreviewMode.Isolate; break;
                                    case "slots": view.Preview.Mode = ModelPreviewMode.Slots; break;
                                    case "uv": view.Preview.Mode = ModelPreviewMode.UVChecker; break;
                                    case "wire": view.Preview.Wireframe = true; break;
                                    case "normals": view.Preview.Normals = true; break;
                                    case "human": view.Preview.HumanReference = true; break;
                                    case "flat": view.Preview.Flat = true; break;
                                    case "collision": view.Preview.CollisionOverlay = true; break;
                                    case "triangles": view.Preview.CollisionTriangles = true; break;
                                }
                            break;
                        case "menu":
                            view.Preview.OpenMenu(20);
                            break;
                        case "extract":
                            driver.Extract();
                            break;
                        case "skip":
                            driver.SetExtract(driver.Contents.TextureFiles.Any(t => string.Equals(t.Name, value, StringComparison.OrdinalIgnoreCase)), value, false);
                            break;
                        case "autoextract":
                            driver.SetExtractOnSave(value != "off");
                            break;
                        case "apply":
                        case "save":
                            driver.Apply();
                            break;
                        case "itemtag" when view.SelectedMesh is string mesh && view.SelectedSlot is string slot &&
                            driver.ItemOf(mesh, slot) is AssetItem item && ProjectService.Assets is { } assets:
                            if (value.StartsWith('-'))
                                driver.Tags.Remove(value[1..], item.Guid);
                            else
                                driver.Tags.Add(value, item.Guid);
                            Debug.Log($"[Models] Item tags of {item.Path}: {string.Join(" ", driver.Tags.Get(item.Guid))}");
                            break;
                        case "editor":
                            break;
                        case var _ when value is "off" or "on":
                            driver.SetMeshImported(key, value == "on");
                            break;
                    }
                }
                Debug.Log($"[Models] Test {driver.Path}: {driver.MeshesOn} of {driver.MeshNames.Count()} meshes on, {driver.MappedSubmeshes} with material, " +
                    $"materials {string.Join(" ", driver.Contents.Materials.Select(m => $"{m.Name}:{driver.MaterialStatus(m.Name)}"))}, " +
                    $"textures {driver.Contents.Textures}/{driver.Contents.TextureFiles.Count} {string.Join(" ", driver.Contents.TextureFiles.Select(t => $"{t.Name}:{driver.TextureStatus(t)}"))}, " +
                    $"collision {string.Join(" ", CollisionMeshes(driver).Select(m => $"{m.Mesh}:{driver.Draft.CollisionModeOf(m.Mesh)}/{driver.Draft.MaxHullOf(m.Mesh)}"))}, " +
                    $"eyes whole={view.Preview.CollisionShowWhole} hidden=[{string.Join(" ", view.Preview.CollisionHiddenMeshes.Concat(view.Preview.CollisionHiddenSubmeshes))}], " +
                    $"items {string.Join(" ", driver.Items.Where(i => i.Kind == MeshAssets.SubmeshKind).Select(i => $"{i.Path}={i.Guid[..8]}{(i.Missing ? "(missing)" : string.Empty)}"))}");
            }
        }
    }
}
