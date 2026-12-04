// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Pipeline Editor panel (Center slot, next to Scene and Game): hosts one PipelineEditorView for one .xrp at a
    // time. Open(path) opens and focuses it; switching to another pipeline while the current one has unsaved changes
    // asks to save, discard or cancel.
    [PanelTool("Pipeline Editor", Icon = "Effects", Unique = true, Priority = 5, Tooltip = "Edit .xrp render pipelines")]
    public sealed class PipelineEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const string SwitchModalId = "pipeline_switch";

        private readonly PipelineEditorView _view = new("pipeline_panel");
        private string? _pendingPath;
        private bool _openSwitch;

        public PipelineEditorPanel() => _view.SavedAs += path => Edit(path);

        public override string Title => "Pipeline Editor";
        public override string? MenuPath => "General/Pipeline Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Effects;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public PipelineEditorView View => _view;
        public PipelineToolDriver? Driver => _view.Driver;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // Opens a pipeline ("Assets/....xrp") in the Pipeline Editor panel and focuses it. A panel that wasn't open docks
        // into the Center slot, even when it was last left floating.
        public static PipelineEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<PipelineEditorPanel>().Any(p => p.IsOpen);
            PipelineEditorPanel panel = Open<PipelineEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        public System.Text.Json.Nodes.JsonObject? SaveState() =>
            Driver is { } driver
                ? new System.Text.Json.Nodes.JsonObject
                {
                    ["asset"] = driver.Path, ["tab"] = _view.Tab, ["preview"] = _view.PreviewOpen,
                    ["leftWidth"] = _view.LeftWidth, ["rightWidth"] = _view.RightWidth,
                }
                : null;

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            _view.Tab = LayoutState.Integer(state, "tab", _view.Tab);
            _view.PreviewOpen = LayoutState.Flag(state, "preview", _view.PreviewOpen);
            _view.LeftWidth = LayoutState.Number(state, "leftWidth", _view.LeftWidth);
            _view.RightWidth = LayoutState.Number(state, "rightWidth", _view.RightWidth);
        }

        public void Edit(string path)
        {
            if (Driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (Driver is { HasPendingChanges: true })
            {
                _pendingPath = path;
                _openSwitch = true;
                return;
            }
            Switch(path);
        }

        private void Switch(string path)
        {
            Driver?.Dispose();
            _view.Driver = new PipelineToolDriver(path);
            _view.Selected = null;
            _view.EditTier = null;
            Debug.Log($"[Pipelines] Editing {path}");
        }

        protected override void OnGUI()
        {
            if (Driver is { } driver && ProjectService.Assets is { } assets && assets.GuidOf(driver.Path) is null && !File.Exists(assets.FullPath(driver.Path)))
            {
                driver.Dispose();
                _view.Driver = null;
            }
            _view.OnGUI();
            DrawSwitchPrompt();
        }

        private void DrawSwitchPrompt()
        {
            if (_openSwitch)
            {
                _openSwitch = false;
                Gui.OpenPopup(SwitchModalId);
            }
            using var modal = Gui.Modal(SwitchModalId, "Unsaved pipeline", new Vector2(340.0f, 0.0f));
            if (!modal.IsOpen || _pendingPath is not string pending)
                return;
            Gui.Label($"{Driver?.Name} has unsaved changes.");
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
                if (Gui.Button("Save"))
                {
                    Driver?.Apply();
                    Switch(pending);
                    _pendingPath = null;
                    Gui.CloseModal();
                }
            }
        }

        protected override void OnDestroy()
        {
            Driver?.Dispose();
            _view.Dispose();
        }
    }

    // The selected .xrp in the Inspector: the Pipeline Editor view's compact layout (tools, Features tree, the selected
    // feature's cards behind side tabs, tags), editing the selection's driver. No preview: the Scene and Game panels show it.
    [InspectorTool("Pipeline", Icon = "Effects", Priority = 0, Tooltip = "The selected render pipeline")]
    public sealed class PipelineInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && PipelineAsset.IsPipeline(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new PipelineToolDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context) =>
            context.View.State<PipelineInspectorViewState>().View.OnCompactGUI(context.Driver as PipelineToolDriver, context.DrawLock);
    }

    // Per-Inspector state of the Pipeline tool: its own Pipeline Editor view (tree, tab, selection).
    public sealed class PipelineInspectorViewState : IDisposable
    {
        public readonly PipelineEditorView View = new("pipeline_inspector");

        public PipelineInspectorViewState()
        {
            View.SavedAs += path => Selection.Set(new AssetRef(path));
        }

        public void Dispose() => View.Dispose();
    }
}
