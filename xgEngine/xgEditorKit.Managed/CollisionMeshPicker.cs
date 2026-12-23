// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // The Collider Mesh target picker: one field that shows "model / mesh / submesh" and a popup that drills from the
    // models (Built-in, then the project by folder) into a model's meshes and a mesh's submeshes, with a breadcrumb to
    // jump back. Picking sets the model and the collision item together (item "" = the whole model). Search at the top
    // level also lists matching meshes and submeshes. One instance per drawn field.
    public sealed class CollisionMeshPicker
    {
        private const float PopupWidth = 340.0f;
        private const float ListMaxHeight = 300.0f;
        private static readonly string? _testOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_COLLISION_PICKER");
        private static long _testFirstDrawn;
        private static bool _testOpened;

        private enum RowKind
        {
            Header,
            Back,
            Choice,
        }

        // Pick: clicking the row picks Model + Item. DrillModel / DrillMesh: the arrow at its right end (or the whole row
        // when it can't be picked) opens that level. Large: a thumbnail row with Sub (the folder) under the name.
        private readonly record struct Row(RowKind Kind, string Label, Icon Icon, string? Chip, string Model, string Item, string? DrillModel, string? DrillMesh,
            string? Tooltip, bool Pick = true, bool Large = false, string? Sub = null);

                // Whether a model or mesh has more than one part to pick from: several meshes, or submeshes.
        private static bool HasParts(IEnumerable<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> items) =>
            items.Count(i => !i.Mesh.Contains('/')) > 1 || items.Any(i => i.Mesh.Contains('/'));

        private readonly TextBuffer _search = new(64);
        private readonly List<Row> _rows = new();
        private Vector2 _popupPosition;
        private bool _open;
        private string? _model;
        private string? _mesh;
        private string? _browsedFor;
        private string? _browsedModel;
        private string? _browsedMesh;
        private bool _scrollToCurrent;

        // Whether the target needs a triangle mesh (Collider Mesh mode TriangleMesh) instead of a hull.
        public bool Triangles { get; set; }

        private bool Fits(CollisionAssets.Summary summary) => Triangles ? summary.HasMesh : summary.HasHull;

        private static string ChipOf(CollisionAssets.Summary summary, bool triangles) =>
            triangles ? $"{summary.MeshTriangles} tris" : $"hull {summary.HullPoints} v";

        // model: a model GUID or empty; item: a collision item GUID or empty (the whole model). Returns true when picked.
        public bool Field(string id, string label, ref string model, ref string item)
        {
            string popupId = "collision_picker##" + id;
            bool changed = false;
            using (Gui.Id(id))
            {
                IAssetBrowser? browser = AssetBrowser.Current;
                bool empty = string.IsNullOrEmpty(model);
                string text = empty ? "None" : AssetBrowser.NameOf(model);
                string? itemPath = null;
                if (!empty && item.Length > 0 && browser is not null)
                {
                    string current = item;
                    itemPath = browser.CollisionItemsOf(model).FirstOrDefault(i => string.Equals(i.ItemGuid, current, StringComparison.OrdinalIgnoreCase)).Mesh;
                    text += itemPath is null ? " / missing mesh" : " / " + itemPath.Replace("/", " / ");
                }
                Texture? thumbnail = empty ? null : browser?.ThumbnailOf(model);
                Icon icon = empty ? Icon.None : browser?.IconOf("mesh") ?? Icon.Mesh;
                Color32 iconColor = browser?.IconColorOf("mesh") ?? Style.Color(StyleColor.Icon);
                Result field = Gui.PickerField(label, text, icon, iconColor, thumbnail, null, _open, AssetPicker.FieldThumbnail);
                if (AssetPicker.DropTarget(browser, label, "mesh", Gui.ItemRect) is string dropped)
                {
                    changed = dropped != model || item.Length > 0;
                    model = dropped;
                    item = string.Empty;
                }
                string? path = empty ? null : browser?.PathOf(model) ?? EngineAssets.PathOf(model);
                Gui.Tooltip(empty ? (Triangles ? "Click to pick a model, mesh or submesh with a triangle mesh" : "Click to pick a model, mesh or submesh with a hull")
                    : $"{path ?? model}{(itemPath is null ? " (whole model)" : $" > {itemPath}")}");
                bool testField = !string.IsNullOrEmpty(_testOpen) && !_testOpened;
                if (testField && _testFirstDrawn == 0)
                    _testFirstDrawn = Environment.TickCount64;
                int testDelay = testField && int.TryParse(_testOpen!.Split(':')[0], out int ms) && ms > 1 ? ms : 1500;
                bool testOpen = testField && Environment.TickCount64 - _testFirstDrawn > testDelay;
                _testOpened |= testOpen;
                if ((field & Result.Clicked) != 0 || testOpen)
                {
                    Rect rect = Gui.ItemRect;
                    _popupPosition = new Vector2(MathF.Max(rect.max.x - PopupWidth, rect.min.x), rect.max.y + 2.0f);
                    _search.Text = string.Empty;
                    _scrollToCurrent = true;
                    string key = model + "/" + item;
                    if (_browsedFor == key)
                    {
                        _model = _browsedModel;
                        _mesh = _browsedMesh;
                    }
                    else
                    {
                        _model = itemPath is null ? null : model;
                        _mesh = itemPath is { } p && p.Contains('/') ? p[..p.IndexOf('/')] : null;
                    }
                    _scrollToCurrent = true;
                    if (testOpen && _testOpen is { } spec && spec.Split(':') is { Length: > 1 } bits && model.Length > 0)
                    {
                        _model = model;
                        _mesh = bits[1].Length > 0 && bits[1] != "model" ? bits[1] : null;
                    }
                    Gui.OpenPopup(popupId);
                }
                bool wasOpen = _open;
                changed |= DrawPopup(popupId, ref model, ref item);
                if (wasOpen && !_open)
                {
                    _browsedFor = model + "/" + item;
                    _browsedModel = _model;
                    _browsedMesh = _mesh;
                }
            }
            return changed;
        }

        private void BuildRows(IAssetBrowser? browser, string filter)
        {
            _rows.Clear();
            if (_model is null)
            {
                _rows.Add(new Row(RowKind.Choice, "None", Icon.None, null, string.Empty, string.Empty, null, null, null));
                AddModels(browser, "Built-in", browser?.ListBuiltIn("mesh") ?? EngineAssets.List("mesh"), filter, false);
                if (browser is not null)
                    AddModels(browser, null, browser.List("mesh"), filter, true);
                if (filter.Length > 0 && browser is not null)
                {
                    bool first = true;
                    foreach (AssetChoice choice in (browser.ListBuiltIn("mesh")).Concat(browser.List("mesh")))
                        foreach ((string mesh, string guid, CollisionAssets.Summary summary) in browser.CollisionItemsOf(choice.Guid))
                        {
                            if (!Fits(summary) || !mesh.Contains(filter, StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (first)
                                _rows.Add(new Row(RowKind.Header, "Meshes and submeshes", Icon.None, null, string.Empty, string.Empty, null, null, null));
                            first = false;
                            _rows.Add(new Row(RowKind.Choice, $"{choice.Name} / {mesh.Replace("/", " / ")}", mesh.Contains('/') ? Icon.Submesh : Icon.Mesh,
                                ChipOf(summary, Triangles), choice.Guid, guid, null, null, choice.Path));
                        }
                }
                return;
            }
            string model = _model;
            string modelName = AssetBrowser.NameOf(model);
            List<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> items =
                browser?.CollisionItemsOf(model).Where(i => Fits(i.Summary)).ToList() ?? new();
            if (_mesh is null)
            {
                _rows.Add(new Row(RowKind.Back, "Back to Models", Icon.None, null, string.Empty, string.Empty, null, null, null));
                _rows.Add(new Row(RowKind.Header, $"{modelName} (model)", Icon.None, null, string.Empty, string.Empty, null, null, null));
                CollisionAssets.Summary? whole = browser?.CollisionOf(model);
                if (whole is { } w && Fits(w) || items.Count == 0)
                    _rows.Add(new Row(RowKind.Choice, "Whole Model", Icon.Blocks, whole is { } s ? ChipOf(s, Triangles) : null, model, string.Empty, null, null, "Every mesh of the model"));
                List<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> meshes = items.Where(i => !i.Mesh.Contains('/')).ToList();
                if (meshes.Count > 0)
                    _rows.Add(new Row(RowKind.Header, "Meshes", Icon.None, null, string.Empty, string.Empty, null, null, null));
                foreach ((string mesh, string guid, CollisionAssets.Summary summary) in meshes)
                {
                    if (filter.Length > 0 && !mesh.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool hasSubmeshes = items.Any(i => i.Mesh.StartsWith(mesh + "/", StringComparison.Ordinal));
                    _rows.Add(new Row(RowKind.Choice, mesh, Icon.Mesh, ChipOf(summary, Triangles), model, guid, null, hasSubmeshes ? mesh : null,
                        hasSubmeshes ? $"{mesh}: click to pick the whole mesh, or the arrow for its submeshes" : mesh));
                }
                return;
            }
            string meshName = _mesh;
            _rows.Add(new Row(RowKind.Back, $"Back to {modelName}", Icon.None, null, string.Empty, string.Empty, null, null, null));
            _rows.Add(new Row(RowKind.Header, $"{meshName} (mesh)", Icon.None, null, string.Empty, string.Empty, null, null, null));
            foreach ((string mesh, string guid, CollisionAssets.Summary summary) in items.Where(i => i.Mesh == meshName))
                _rows.Add(new Row(RowKind.Choice, $"Whole {meshName}", Icon.Mesh, ChipOf(summary, Triangles), model, guid, null, null, "Every submesh of the mesh"));
            bool header = false;
            foreach ((string mesh, string guid, CollisionAssets.Summary summary) in items.Where(i => i.Mesh.StartsWith(meshName + "/", StringComparison.Ordinal)))
            {
                string name = mesh[(meshName.Length + 1)..];
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!header)
                    _rows.Add(new Row(RowKind.Header, "Submeshes", Icon.None, null, string.Empty, string.Empty, null, null, null));
                header = true;
                _rows.Add(new Row(RowKind.Choice, name, Icon.Submesh, ChipOf(summary, Triangles), model, guid, null, null, mesh));
            }
        }

        // Models that have the collision the mode needs, under one header (built-in) or one header per folder (project).
        private void AddModels(IAssetBrowser? browser, string? header, IReadOnlyList<AssetChoice> choices, string filter, bool byFolder)
        {
            string? last = null;
            foreach (AssetChoice choice in choices.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (browser?.CollisionOf(choice.Guid) is not { } summary)
                    continue;
                List<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> items = browser.CollisionItemsOf(choice.Guid).Where(i => Fits(i.Summary)).ToList();
                bool whole = Fits(summary);
                bool drill = HasParts(items) || (!whole && items.Count > 0);
                if (!whole && !drill)
                    continue;
                if (filter.Length > 0 && !choice.Path.Contains(filter, StringComparison.OrdinalIgnoreCase) && !choice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                string group = byFolder ? (choice.Path.Contains('/') ? choice.Path[..choice.Path.LastIndexOf('/')] : choice.Path) : header ?? string.Empty;
                if (group != last)
                    _rows.Add(new Row(RowKind.Header, group, Icon.None, null, string.Empty, string.Empty, null, null, null));
                last = group;
                string folder = choice.Path.Contains('/') ? choice.Path[..choice.Path.LastIndexOf('/')] : string.Empty;
                _rows.Add(new Row(RowKind.Choice, choice.Name, Icon.Mesh, whole ? $"Whole Model · {ChipOf(summary, Triangles)}" : "pick a mesh", choice.Guid, string.Empty,
                    drill ? choice.Guid : null, null,
                    !whole ? $"{choice.Path}: the whole model has no {(Triangles ? "triangle mesh" : "hull")}; click for its meshes"
                        : drill ? $"{choice.Path}: click to pick the whole model, or the arrow for its meshes" : choice.Path,
                    Pick: whole, Large: true, Sub: folder));
            }
        }

        private bool DrawPopup(string popupId, ref string model, ref string item)
        {
            using var popup = Gui.Popup(popupId, _popupPosition, new Vector2(PopupWidth, 0.0f));
            _open = popup.IsOpen;
            if (!popup.IsOpen)
                return false;
            IAssetBrowser? browser = AssetBrowser.Current;
            Gui.Space(4.0f);
            using (Gui.Horizontal())
            {
                Gui.Space(2.0f);
                Gui.SearchField("##collision_search", _search, 0.0f);
                Gui.Space(2.0f);
            }
            DrawBreadcrumb();
            BuildRows(browser, _search.Text.Trim());

            string picked = item;
            string? pickedPath = picked.Length == 0 ? null : browser?.CollisionItemsOf(model)
                .FirstOrDefault(c => string.Equals(c.ItemGuid, picked, StringComparison.OrdinalIgnoreCase)).Mesh;
            List<DrillRow> rows = new(_rows.Count);
            foreach (Row row in _rows)
            {
                if (row.Kind != RowKind.Choice)
                {
                    rows.Add(new DrillRow(row.Kind == RowKind.Header ? DrillRowKind.Header : DrillRowKind.Back, row.Label));
                    continue;
                }
                bool drills = row.DrillModel is not null || row.DrillMesh is not null;
                bool current = row.Pick && row.Model == model && string.Equals(row.Item, item, StringComparison.OrdinalIgnoreCase);
                bool inPath = drills && row.Model == model && (row.DrillMesh is null ||
                    (pickedPath is string m && (m == row.DrillMesh || m.StartsWith(row.DrillMesh + "/", StringComparison.Ordinal))));
                rows.Add(new DrillRow(DrillRowKind.Choice, row.Label, row.Large ? browser?.IconOf("mesh") ?? Icon.Mesh : row.Icon,
                    row.Large ? browser?.IconColorOf("mesh") ?? default : default, row.Chip, row.Tooltip, row.Pick, drills,
                    row.DrillMesh is not null ? $"Submeshes of {row.DrillMesh}" : $"Meshes of {row.Label}", row.Large, row.Sub,
                    row.Large ? row.Model : null, current, inPath));
            }
            DrillResult result = AssetDrillPopup.DrawList("##collision_list", rows, PopupWidth, ListMaxHeight, ref _scrollToCurrent);
            bool changed = false;
            string? drillModel = null, drillMesh = null;
            bool back = result.Action == DrillAction.Back;
            if (result.Action == DrillAction.Drill)
            {
                drillModel = _rows[result.Row].DrillModel;
                drillMesh = drillModel is null ? _rows[result.Row].DrillMesh : null;
            }
            else if (result.Action == DrillAction.Pick)
            {
                Row row = _rows[result.Row];
                changed = row.Model != model || !string.Equals(row.Item, item, StringComparison.OrdinalIgnoreCase);
                model = row.Model;
                item = row.Item;
                Gui.ClosePopup();
            }
            if (back)
            {
                if (_mesh is not null)
                    _mesh = null;
                else
                    _model = null;
                _search.Text = string.Empty;
                _scrollToCurrent = true;
            }
            else if (drillModel is not null)
            {
                _model = drillModel;
                _mesh = null;
                _search.Text = string.Empty;
                _scrollToCurrent = true;
            }
            else if (drillMesh is not null)
            {
                _mesh = drillMesh;
                _search.Text = string.Empty;
                _scrollToCurrent = true;
            }
            return changed;
        }

        // "Models > bear > Body": every crumb but the last jumps back to that level.
        private void DrawBreadcrumb()
        {
            List<string> crumbs = new() { "Models" };
            if (_model is not null)
                crumbs.Add(AssetBrowser.NameOf(_model));
            if (_mesh is not null)
                crumbs.Add(_mesh);
            int jump = AssetDrillPopup.DrawBreadcrumb("##collision_crumbs", PopupWidth - 8.0f, crumbs, i => i == 0 ? "Back to every model" : $"Back to {crumbs[i]}");
            if (jump == 0)
            {
                _model = null;
                _mesh = null;
                _search.Text = string.Empty;
                _scrollToCurrent = true;
            }
            else if (jump == 1)
            {
                _mesh = null;
                _search.Text = string.Empty;
                _scrollToCurrent = true;
            }
        }
    }
}
