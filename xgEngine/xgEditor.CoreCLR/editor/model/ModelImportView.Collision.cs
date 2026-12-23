// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Collision tab: the Whole Model card (the combined item) and the Mesh Collision card (a tree of meshes and their
    // submeshes, each with an eye for the preview's collision overlay, and the selected mesh's override, or the selected
    // submesh's read-only values, on the right).
    public static partial class ModelImportView
    {
        public static readonly Color32 CollisionColor = new(124, 196, 127, 255);
        private const float CollisionRowHeight = 22.0f;
        private const float EyeSize = 22.0f;
        private const float CollisionTwoColumnWidth = 400.0f;
        private static readonly string[] _overrideModes = { "Same as Whole Model", "None", "Convex Hull", "Convex Hull and Triangle Mesh" };
        private static readonly int[] _hullChoices = { 16, 32, 48, 64, 128, 255 };
        private static string _collisionItemsKey = string.Empty;
        private static long _collisionItemsTime;
        private static Dictionary<string, CollisionAssets.Summary> _collisionItems = new(StringComparer.OrdinalIgnoreCase);

        // The meshes of the file with their submesh items, in item order (imported meshes only).
        private static List<(string Mesh, List<AssetItem> Items)> CollisionMeshes(ModelImportDriver driver)
        {
            List<(string Mesh, List<AssetItem> Items)> meshes = new();
            foreach (AssetItem item in driver.SubmeshItems)
            {
                string mesh = ModelSubmeshes.MeshOf(item);
                if (!driver.Draft.IsMeshImported(mesh))
                    continue;
                int group = meshes.FindIndex(g => g.Mesh == mesh);
                if (group < 0)
                    meshes.Add((mesh, new List<AssetItem> { item }));
                else
                    meshes[group].Items.Add(item);
            }
            return meshes;
        }

        public static int MeshesWithCollision(ModelImportDriver driver) =>
            CollisionMeshes(driver).Count(m => driver.Draft.CollisionModeOf(m.Mesh) != "none");

        private static string ChipOf(ModelImportSettings draft, string mesh)
        {
            ModelCollisionOverride value = draft.CollisionOverrideOf(mesh);
            if (value.Mode.Length == 0)
                return "Default";
            return value.Mode switch { "none" => "None", "convex" => "Hull", _ => "Hull + Mesh" };
        }

        // The built summary of a mesh's collision item, matched through the meta's collision items.
        private static CollisionAssets.Summary? BuiltOf(ModelImportDriver driver, string mesh)
        {
            if (ProjectService.Current is not { } project || driver.Guid.Length == 0)
                return null;
            string path = Path.Combine(project.Root, "Library", "Data", "Models", driver.Guid + CollisionAssets.ProcessedExtension);
            long time = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            if (_collisionItemsKey != path || _collisionItemsTime != time)
            {
                _collisionItemsKey = path;
                _collisionItemsTime = time;
                _collisionItems = new Dictionary<string, CollisionAssets.Summary>(StringComparer.OrdinalIgnoreCase);
                foreach ((string guid, CollisionAssets.Summary summary) in CollisionAssets.ReadItems(path))
                    _collisionItems[guid] = summary;
            }
            AssetItem? item = driver.Items.FirstOrDefault(i => i.Kind == CollisionAssets.Kind && !i.Missing && i.Path == mesh);
            return item is not null && _collisionItems.TryGetValue(item.Guid, out CollisionAssets.Summary built) ? built : null;
        }

        private static string BuiltText(CollisionAssets.Summary? summary) => summary is not { } s ? "not built"
            : s.HasMesh ? $"hull {s.HullPoints} v · mesh {FormatCount(s.MeshTriangles)} tris" : $"hull {s.HullPoints} v";

        private static string Fit(string text, float width)
        {
            if (width <= 0.0f || Gui.MeasureText(text).x <= width)
                return text;
            int length = text.Length;
            while (length > 1 && Gui.MeasureText(text[..length] + "...").x > width)
                length--;
            return text[..length] + "...";
        }

        private static void DrawMeshCollisionCard(ModelImportDriver driver, ModelImportViewState view)
        {
            List<(string Mesh, List<AssetItem> Items)> meshes = CollisionMeshes(driver);
            using (Gui.Card("##model_mesh_collision", "Mesh Collision", Icon.Mesh, null, CollisionColor))
            {
                if (meshes.Count == 0)
                {
                    Gui.Label("No meshes are imported.");
                }
                else
                {
                    if (view.CollisionSynced != (view.SelectedMesh, view.SelectedSlot))
                    {
                        view.CollisionSynced = (view.SelectedMesh, view.SelectedSlot);
                        if (meshes.Any(m => m.Mesh == view.SelectedMesh))
                        {
                            view.SelectedCollisionMesh = view.SelectedMesh;
                            view.SelectedCollisionSubmesh = view.SelectedSlot;
                        }
                    }
                    if (view.SelectedCollisionMesh is null || !meshes.Any(m => m.Mesh == view.SelectedCollisionMesh))
                    {
                        view.SelectedCollisionMesh = meshes[0].Mesh;
                        view.SelectedCollisionSubmesh = null;
                    }
                    int rows = meshes.Sum(m => 1 + (view.CollisionFolded.Contains(m.Mesh) ? 0 : m.Items.Count));
                    float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
                    float treeHeight = MathF.Min(rows * CollisionRowHeight + 22.0f, 12 * CollisionRowHeight + 22.0f);
                    if (width >= CollisionTwoColumnWidth)
                    {
                        float tree = Math.Clamp(view.CollisionTreeWidth > 0.0f ? view.CollisionTreeWidth : width * 0.45f, 140.0f, width - 180.0f);
                        float height = MathF.Max(treeHeight, 4 * 28.0f + 30.0f);
                        using (var body = Gui.ScrollArea("##collision_body", new Vector2(width, height), ScrollAreaFlags.NoScrollbars))
                        using (Gui.Horizontal(0.0f))
                        {
                            if (!body.IsOpen)
                                return;
                            using (var left = Gui.ScrollArea("##collision_tree", new Vector2(tree, height)))
                                if (left.IsOpen)
                                    DrawCollisionTree(driver, view, meshes);
                            if (Gui.SplitterVertical("##collision_split", ref tree, 140.0f, width - 180.0f))
                                view.CollisionTreeWidth = tree;
                            Gui.Tooltip("Drag to resize the mesh list");
                            using (var right = Gui.ScrollArea("##collision_detail", new Vector2(0.0f, height), ScrollAreaFlags.Padded))
                                if (right.IsOpen)
                                    DrawCollisionDetail(driver, view, meshes);
                        }
                    }
                    else
                    {
                        using (var list = Gui.ScrollArea("##collision_tree", new Vector2(width, treeHeight)))
                            if (list.IsOpen)
                                DrawCollisionTree(driver, view, meshes);
                        Gui.Space(EditorStyle.BarGap);
                        DrawCollisionDetail(driver, view, meshes);
                    }
                }
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static void DrawCollisionTree(ModelImportDriver driver, ModelImportViewState view, List<(string Mesh, List<AssetItem> Items)> meshes)
        {
            ModelPreview preview = view.Preview;
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using (var header = Gui.Canvas("##collision_header", new Vector2(width, 20.0f)))
            {
                header.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 20.0f), Style.Color(StyleColor.PanelHeaderBg), 2.0f);
                float textY = MathF.Round(10.0f - Gui.MeasureText("A").y * 0.5f);
                header.Draw.Text(new Vector2(8.0f, textY), Style.Color(StyleColor.TextDim), "Mesh / Submesh");
                header.Draw.Icon(Icon.Eye, new Vector2(width - EyeSize * 0.5f, 10.0f), 11.0f, Style.Color(StyleColor.TextDim));
            }
            foreach ((string mesh, List<AssetItem> items) in meshes)
            {
                bool folded = view.CollisionFolded.Contains(mesh);
                bool shown = !preview.CollisionHiddenMeshes.Contains(mesh);
                bool selected = view.SelectedCollisionMesh == mesh && view.SelectedCollisionSubmesh is null;
                using (Gui.Id("cmesh_" + mesh))
                using (var canvas = Gui.Canvas("##row", new Vector2(width, CollisionRowHeight)))
                {
                    Painter draw = canvas.Draw;
                    float cy = CollisionRowHeight * 0.5f;
                    draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, CollisionRowHeight), new Color32(110, 150, 200, 22));
                    Result arrow = Gui.HitArea("##fold", Rect.FromXYWH(2.0f, 0.0f, 16.0f, CollisionRowHeight));
                    Gui.Tooltip(folded ? "Show the submeshes" : "Hide the submeshes");
                    Color32 arrowColor = Style.Color(arrow.Hovered() ? StyleColor.Text : StyleColor.TextDim);
                    if (folded)
                        draw.TriangleFilled(new Vector2(8.0f, cy - 4.0f), new Vector2(14.0f, cy), new Vector2(8.0f, cy + 4.0f), arrowColor);
                    else
                        draw.TriangleFilled(new Vector2(7.0f, cy - 3.0f), new Vector2(15.0f, cy - 3.0f), new Vector2(11.0f, cy + 3.0f), arrowColor);
                    if (arrow.Clicked() && !view.CollisionFolded.Remove(mesh))
                        view.CollisionFolded.Add(mesh);
                    if (Gui.HitArea("##select", Rect.FromXYWH(18.0f, 0.0f, width - 18.0f - EyeSize, CollisionRowHeight)).Clicked())
                        SelectCollision(view, mesh, null);
                    Gui.Tooltip(mesh);
                    if (selected)
                    {
                        draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, CollisionRowHeight), new Color32(255, 255, 255, 14));
                        EditorStyle.SelectionBar(draw, 0.0f, CollisionRowHeight);
                    }
                    draw.Icon(Icon.Mesh, new Vector2(27.0f, cy), 12.0f, _meshColor);
                    string chip = ChipOf(driver.Draft, mesh);
                    bool own = chip != "Default";
                    Vector2 chipSize = Gui.MeasureText(chip);
                    float chipX = width - EyeSize - chipSize.x - 14.0f;
                    using (Gui.Font(FontStyle.Bold))
                        draw.Text(new Vector2(36.0f, MathF.Round(cy - Gui.MeasureText(mesh).y * 0.5f)), Style.Color(StyleColor.Text), Fit(mesh, chipX - 42.0f));
                    Rect chipRect = Rect.FromXYWH(chipX, MathF.Round(cy - chipSize.y * 0.5f) - 1.0f, chipSize.x + 8.0f, chipSize.y + 2.0f);
                    bool on = driver.Draft.CollisionModeOf(mesh) != "none";
                    draw.RectFilled(chipRect, own && on ? new Color32(CollisionColor.r, CollisionColor.g, CollisionColor.b, 40) : new Color32(24, 25, 28, 255), 2.0f);
                    draw.Text(new Vector2(chipRect.min.x + 4.0f, chipRect.min.y + 1.0f), own && on ? CollisionColor : Style.Color(StyleColor.TextDim), chip);
                    if (DrawEye(draw, width, shown, true, shown ? $"Hide {mesh}'s collision in the preview" : $"Show {mesh}'s collision in the preview"))
                    {
                        if (shown)
                            preview.CollisionHiddenMeshes.Add(mesh);
                        else
                            preview.CollisionHiddenMeshes.Remove(mesh);
                        preview.CollisionOverlay = true;
                    }
                }
                if (folded)
                    continue;
                int stripe = 0;
                foreach (AssetItem item in items)
                {
                    string name = ModelSubmeshes.NameOf(item);
                    bool itemShown = !preview.CollisionHiddenSubmeshes.Contains(item.Path);
                    bool itemSelected = view.SelectedCollisionMesh == mesh && view.SelectedCollisionSubmesh == name;
                    string shows = items.Count > 1 ? "hull and triangles" : "triangles";
                    using (Gui.Id(item.Guid))
                    using (var canvas = Gui.Canvas("##sub", new Vector2(width, CollisionRowHeight)))
                    {
                        Painter draw = canvas.Draw;
                        float cy = CollisionRowHeight * 0.5f;
                        if ((stripe++ & 1) == 1)
                            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, CollisionRowHeight), new Color32(255, 255, 255, 6));
                        if (Gui.HitArea("##select", Rect.FromXYWH(0.0f, 0.0f, width - EyeSize, CollisionRowHeight)).Clicked())
                            SelectCollision(view, mesh, name);
                        Gui.Tooltip(items.Count > 1 && driver.Draft.CollisionModeOf(mesh) != "none"
                            ? $"{item.Path}: {BuiltText(BuiltOf(driver, item.Path))} (a Collider Mesh can pick this submesh)"
                            : item.Path);
                        if (itemSelected)
                        {
                            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, CollisionRowHeight), new Color32(255, 255, 255, 14));
                            EditorStyle.SelectionBar(draw, 0.0f, CollisionRowHeight);
                        }
                        Color32 textColor = Style.Color(itemSelected ? StyleColor.Text : StyleColor.TextDim);
                        draw.Icon(Icon.Submesh, new Vector2(40.0f, cy), 11.0f, textColor);
                        draw.Text(new Vector2(50.0f, MathF.Round(cy - Gui.MeasureText(name).y * 0.5f)), textColor, Fit(name, width - EyeSize - 56.0f));
                        if (DrawEye(draw, width, itemShown, shown, $"{(itemShown ? "Hide" : "Show")} this submesh's {shows} in the preview"))
                        {
                            if (itemShown)
                                preview.CollisionHiddenSubmeshes.Add(item.Path);
                            else
                                preview.CollisionHiddenSubmeshes.Remove(item.Path);
                            preview.CollisionOverlay = true;
                        }
                    }
                }
            }
        }

        // Selects a mesh, or one of its submeshes, in the collision tree and in the preview.
        private static void SelectCollision(ModelImportViewState view, string mesh, string? submesh)
        {
            view.SelectedCollisionMesh = mesh;
            view.SelectedCollisionSubmesh = submesh;
            view.SelectedMesh = mesh;
            view.SelectedSlot = submesh;
            view.CollisionSynced = (mesh, submesh);
        }

        // An eye cell at the right end of a row; returns whether it was clicked.
        private static bool DrawEye(Painter draw, float width, bool on, bool parentOn, string tooltip)
        {
            Rect cell = Rect.FromXYWH(width - EyeSize, 0.0f, EyeSize, CollisionRowHeight);
            Result hit = Gui.HitArea("##eye", cell);
            Gui.Tooltip(tooltip);
            Rect inner = Rect.FromXYWH(cell.min.x + 2.0f, 2.0f, EyeSize - 4.0f, CollisionRowHeight - 4.0f);
            byte alpha = (byte)(parentOn ? 255 : 110);
            if (on)
                draw.RectFilled(inner, new Color32(CollisionColor.r, CollisionColor.g, CollisionColor.b, (byte)(parentOn ? 40 : 18)), 3.0f);
            else if (hit.Hovered())
                draw.RectFilled(inner, new Color32(255, 255, 255, 14), 3.0f);
            Color32 color = on ? new Color32(CollisionColor.r, CollisionColor.g, CollisionColor.b, alpha) : Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim);
            draw.Icon(on ? Icon.Eye : Icon.EyeOff, inner.Center, 12.0f, color);
            return hit.Clicked();
        }

        private static void DrawCollisionDetail(ModelImportDriver driver, ModelImportViewState view, List<(string Mesh, List<AssetItem> Items)> meshes)
        {
            if (view.SelectedCollisionMesh is not string mesh || meshes.FindIndex(m => m.Mesh == mesh) is int index && index < 0)
                return;
            ModelImportSettings draft = driver.Draft;
            if (view.SelectedCollisionSubmesh is string submesh && meshes[index].Items.Find(i => ModelSubmeshes.NameOf(i) == submesh) is AssetItem item)
            {
                DrawSubmeshDetail(driver, view, mesh, item, meshes[index].Items.Count);
                return;
            }
            using (Gui.Horizontal())
            {
                using (var icon = Gui.Canvas("##detail_icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Mesh, new Vector2(8.0f, 9.0f), 13.0f, _meshColor);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(Fit(mesh, MathF.Max(Gui.AvailableSize.x - 90.0f, 40.0f)));
                Gui.FlexibleSpace();
                int count = meshes[index].Items.Count;
                Gui.Label(count == 1 ? "1 submesh" : $"{count} submeshes");
            }
            ModelCollisionOverride value = draft.CollisionOverrideOf(mesh);
            int mode = value.Mode.Length == 0 ? 0 : 1 + Math.Max(Array.IndexOf(CollisionAssets.Modes, value.Mode), 0);
            if (Gui.Combo("Mode", ref mode, _overrideModes))
            {
                value.Mode = mode == 0 ? string.Empty : CollisionAssets.Modes[mode - 1];
                draft.SetCollisionOverride(mesh, value);
                driver.Changed();
            }
            Gui.Tooltip($"Same as Whole Model follows the Collision card ({_collisionModes[Math.Max(Array.IndexOf(CollisionAssets.Modes, draft.Collision), 0)]}).");
            List<string> hullLabels = new() { $"Same as Whole Model ({draft.MaxHullVertices})" };
            List<int> hullValues = new() { 0 };
            foreach (int choice in _hullChoices)
            {
                hullLabels.Add(choice.ToString());
                hullValues.Add(choice);
            }
            if (value.MaxHullVertices > 0 && !hullValues.Contains(value.MaxHullVertices))
            {
                hullLabels.Add(value.MaxHullVertices.ToString());
                hullValues.Add(value.MaxHullVertices);
            }
            int hull = Math.Max(hullValues.IndexOf(value.MaxHullVertices), 0);
            using (Gui.Disabled(draft.CollisionModeOf(mesh) == "none"))
            {
                if (Gui.Combo("Max Hull Vertices", ref hull, hullLabels))
                {
                    value.MaxHullVertices = hullValues[hull];
                    draft.SetCollisionOverride(mesh, value);
                    driver.Changed();
                }
            }
            Gui.Tooltip("The most vertices this mesh's hull keeps.");
            Gui.PropertyLabel("Built", draft.CollisionModeOf(mesh) == "none" ? "no collision" : BuiltText(BuiltOf(driver, mesh)));
        }

        // A submesh has no settings of its own: its mesh's values, read-only, and what was built for it.
        private static void DrawSubmeshDetail(ModelImportDriver driver, ModelImportViewState view, string mesh, AssetItem item, int count)
        {
            ModelImportSettings draft = driver.Draft;
            string mode = draft.CollisionModeOf(mesh);
            using (Gui.Horizontal())
            {
                using (var icon = Gui.Canvas("##detail_icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Submesh, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.TextDim));
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(Fit(ModelSubmeshes.NameOf(item), MathF.Max(Gui.AvailableSize.x - 20.0f, 40.0f)));
            }
            Gui.PropertyLabel("Mode", _collisionModes[Math.Max(Array.IndexOf(CollisionAssets.Modes, mode), 0)]);
            Gui.Tooltip($"A submesh uses the settings of its mesh, {mesh}.");
            if (mode != "none")
            {
                Gui.PropertyLabel("Max Hull Vertices", draft.MaxHullOf(mesh).ToString());
                Gui.Tooltip($"A submesh uses the settings of its mesh, {mesh}.");
            }
            Gui.PropertyLabel("Built", mode == "none" ? "no collision" : count > 1 ? BuiltText(BuiltOf(driver, item.Path)) : $"same as {mesh}");
            Gui.Tooltip(count > 1 ? "The submesh's own collision; a Collider Mesh can pick it." : $"The only submesh of {mesh}, so it has no collision of its own.");
            if (Gui.Button($"Edit {Fit(mesh, MathF.Max(Gui.AvailableSize.x - 60.0f, 40.0f))}"))
                SelectCollision(view, mesh, null);
            Gui.Tooltip($"Select {mesh} to change the collision settings its submeshes use");
        }
    }
}
