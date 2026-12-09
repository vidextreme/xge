// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Model Editor panel (Center slot): the full Model Import view for one model at a time. Open(path) opens and
    // focuses it; switching models with unapplied import settings asks to apply, discard or cancel.
    [PanelTool("Model Editor", Icon = "Mesh", Unique = true, Priority = 5, Tooltip = "Edit the import of models (.fbx)")]
    public sealed class ModelEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const string SwitchModalId = "model_switch";

        private readonly ModelImportViewState _view = new("##model_editor_preview");
        private ModelImportDriver? _driver;
        private string? _pendingPath;
        private bool _openSwitch;

        public override string Title => "Model Editor";
        public override string? MenuPath => "General/Model Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Mesh;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ModelImportDriver? Driver => _driver;
        public ModelImportViewState View => _view;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static bool IsModel(string path) => path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);

        // Opens a model ("Assets/....fbx") in the Model Editor and focuses it; a panel that wasn't open docks into Center.
        public static ModelEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<ModelEditorPanel>().Any(p => p.IsOpen);
            ModelEditorPanel panel = Open<ModelEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        // Selects the mesh (and slot) of a submesh item, or the Hierarchy tab for the hierarchy item.
        public void SelectItem(AssetItem item)
        {
            if (item.Kind == MeshAssets.SubmeshKind)
            {
                _view.SelectedMesh = ModelSubmeshes.MeshOf(item);
                _view.SelectedSlot = ModelSubmeshes.NameOf(item);
                _view.Tab = 1;
            }
            else if (_driver is not null)
                _view.Tab = Math.Max(0, ModelImportView.TabsOf(_driver).ToList().IndexOf(ModelDataTab.Hierarchy));
        }

        public System.Text.Json.Nodes.JsonObject? SaveState() => _driver is null ? null : new System.Text.Json.Nodes.JsonObject
        {
            ["asset"] = _driver.Path,
            ["tab"] = _view.Tab,
            ["preview"] = _view.Preview.Mode.ToString(),
            ["wireframe"] = _view.Preview.Wireframe,
            ["normals"] = _view.Preview.Normals,
            ["ground"] = _view.Preview.Ground,
            ["human"] = _view.Preview.HumanReference,
            ["flat"] = _view.Preview.Flat,
            ["timeline"] = _view.TimelineOpen,
            ["collision"] = _view.Preview.CollisionOverlay,
            ["collisionTriangles"] = _view.Preview.CollisionTriangles,
            ["leftWidth"] = Math.Round(_view.LeftWidth, 1),
            ["rightWidth"] = Math.Round(_view.RightWidth, 1),
            ["timelineHeight"] = Math.Round(_view.TimelineHeight, 1),
            ["collisionTreeWidth"] = Math.Round(_view.CollisionTreeWidth, 1),
        };

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            _view.Tab = LayoutState.Integer(state, "tab", _view.Tab);
            _view.Preview.Mode = LayoutState.Enum(state, "preview", _view.Preview.Mode);
            _view.Preview.Wireframe = LayoutState.Flag(state, "wireframe", _view.Preview.Wireframe);
            _view.Preview.Normals = LayoutState.Flag(state, "normals", _view.Preview.Normals);
            _view.Preview.Ground = LayoutState.Flag(state, "ground", _view.Preview.Ground);
            _view.Preview.HumanReference = LayoutState.Flag(state, "human", _view.Preview.HumanReference);
            _view.Preview.Flat = LayoutState.Flag(state, "flat", _view.Preview.Flat);
            _view.TimelineOpen = LayoutState.Flag(state, "timeline", _view.TimelineOpen);
            _view.Preview.CollisionOverlay = LayoutState.Flag(state, "collision", _view.Preview.CollisionOverlay);
            _view.Preview.CollisionTriangles = LayoutState.Flag(state, "collisionTriangles", _view.Preview.CollisionTriangles);
            _view.LeftWidth = LayoutState.Number(state, "leftWidth", _view.LeftWidth);
            _view.RightWidth = LayoutState.Number(state, "rightWidth", _view.RightWidth);
            _view.TimelineHeight = LayoutState.Number(state, "timelineHeight", _view.TimelineHeight);
            _view.CollisionTreeWidth = LayoutState.Number(state, "collisionTreeWidth", _view.CollisionTreeWidth);
        }

        public void Edit(string path)
        {
            if (_driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (_driver is { HasPendingChanges: true })
            {
                _pendingPath = path;
                _openSwitch = true;
                return;
            }
            Switch(path);
        }

        private void Switch(string path)
        {
            _driver?.Dispose();
            _driver = new ModelImportDriver(path);
            _view.SelectedMesh = null;
            _view.SelectedSlot = null;
            _view.Preview.Frame();
            Debug.Log($"[Models] Editing {path}");
        }

        protected override void OnGUI()
        {
            if (_driver is { } driver && ProjectService.Assets is { } assets && !File.Exists(assets.FullPath(driver.Path)))
            {
                driver.Dispose();
                _driver = null;
            }
            ModelImportView.OnFullGUI(_driver, _view);
            DrawSwitchPrompt();
        }

        private void DrawSwitchPrompt()
        {
            if (_openSwitch)
            {
                _openSwitch = false;
                Gui.OpenPopup(SwitchModalId);
            }
            using var modal = Gui.Modal(SwitchModalId, "Unapplied import settings", new Vector2(340.0f, 0.0f));
            if (!modal.IsOpen || _pendingPath is not string pending)
                return;
            Gui.Label($"{_driver?.Name} has unapplied import settings.");
            using (Gui.Horizontal())
            {
                Gui.FlexibleSpace();
                if (Gui.Button("Cancel"))
                {
                    _pendingPath = null;
                    Gui.CloseModal();
                }
                if (Gui.Button("Discard"))
                {
                    Switch(pending);
                    _pendingPath = null;
                    Gui.CloseModal();
                }
                if (Gui.Button("Apply"))
                {
                    _driver?.Apply();
                    Switch(pending);
                    _pendingPath = null;
                    Gui.CloseModal();
                }
            }
        }

        protected override void OnDestroy()
        {
            _driver?.Dispose();
            _view.Dispose();
        }
    }

    // The selected model's import (compact Model Import view) in the Inspector.
    [InspectorTool("Model Import", Icon = "Mesh", Priority = 0, Tooltip = "What the selected model holds and how it imports")]
    public sealed class ModelImportInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ModelEditorPanel.IsModel(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => (selection.ActiveObject as AssetRef?)?.Asset;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new ModelImportDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context)
        {
            ModelImportViewState view = context.View.State<ModelImportViewState>();
            if (context.Selection.ActiveObject is AssetRef { Item: string item } asset && item != view.ShownItem)
            {
                view.ShownItem = item;
                AssetItem? selected = ProjectService.Assets?.ItemsOf(asset.Path).FirstOrDefault(i => i.Guid == item);
                if (selected is { Kind: MeshAssets.SubmeshKind })
                {
                    view.SelectedMesh = ModelSubmeshes.MeshOf(selected);
                    view.SelectedSlot = ModelSubmeshes.NameOf(selected);
                    view.Tab = 1;
                }
            }
            ModelImportView.OnCompactGUI(context.Driver as ModelImportDriver, view, context.DrawLock);
        }
    }
}
