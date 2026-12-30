// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Control Profile Editor panel (Center slot): one ControlProfileEditorView for one .xck at a time. Switching
    // to another profile with unsaved changes asks to save, discard or cancel. Scripts reloading re-syncs the profile.
    [PanelTool("Control Profile Editor", Icon = "Game", Unique = true, Priority = 6, Tooltip = "Edit .xck control profiles")]
    public sealed class ControlProfileEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const string SwitchModalId = "controls_switch";

        private readonly ControlProfileEditorView _view = new("controls_panel");
        private string? _pendingPath;
        private bool _openSwitch;
        private int _enumsSeen = -1;

        public ControlProfileEditorPanel() => _view.SavedAs += path => Debug.Log($"[Controls] Editing {path}");

        public override string Title => "Control Profile Editor";
        public override string? MenuPath => "General/Control Profile Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Game;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ControlProfileEditorView View => _view;
        public ControlProfileDriver? Driver => _view.Driver;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static ControlProfileEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<ControlProfileEditorPanel>().Any(p => p.IsOpen);
            ControlProfileEditorPanel panel = Open<ControlProfileEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        public JsonObject? SaveState() => Driver is { } driver
            ? new JsonObject { ["asset"] = driver.Path, ["tab"] = _view.Tab, ["leftWidth"] = _view.LeftWidth, ["rightWidth"] = _view.RightWidth }
            : null;

        public void LoadState(JsonObject state)
        {
            _view.LeftWidth = LayoutState.Number(state, "leftWidth", ControlProfileEditorView.DefaultLeftWidth);
            _view.RightWidth = LayoutState.Number(state, "rightWidth", ControlProfileEditorView.DefaultRightWidth);
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            _view.Tab = LayoutState.Integer(state, "tab", _view.Tab);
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
            _view.Driver = new ControlProfileDriver(path);
            Debug.Log($"[Controls] Editing {path}");
        }

        protected override void OnGUI()
        {
            if (Driver is { } driver && ProjectService.Assets is { } assets && assets.GuidOf(driver.Path) is null && !File.Exists(assets.FullPath(driver.Path)))
            {
                driver.Dispose();
                _view.Driver = null;
            }
            if (Driver is { } shown && ControlEnums.Version != _enumsSeen)
            {
                if (_enumsSeen >= 0)
                {
                    shown.SyncWithEnum();
                    UndoDrafts.Settle(shown);
                }
                _enumsSeen = ControlEnums.Version;
            }
            _view.KeysEnabled = ImUI.FocusedPanel == this;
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
            using var modal = Gui.Modal(SwitchModalId, "Unsaved control profile", new Vector2(340.0f, 0.0f));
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

        protected override void OnDestroy() => Driver?.Dispose();
    }

    // The selected .xck in the Inspector: the editor view's compact layout, editing the selection's driver.
    [InspectorTool("Control Profile", Icon = "Game", Priority = 0, Tooltip = "The selected control profile")]
    public sealed class ControlProfileInspectorTool : IInspectorTool
    {
        public ToolUsability OnSelectItems(object[] selection) =>
            selection.LastOrDefault() is AssetRef asset && ControlProfileAsset.IsControlProfile(asset.Path) ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public object? DriverKey(ToolSelection selection) => selection.ActiveObject as AssetRef?;

        public IToolDriver? CreateDriver(ToolSelection selection) =>
            selection.ActiveObject is AssetRef asset ? new ControlProfileDriver(asset.Path) : null;

        public void OnInspectorGUI(InspectorToolContext context) =>
            context.View.State<ControlProfileInspectorViewState>().View.OnCompactGUI(context.Driver as ControlProfileDriver, context.DrawLock);
    }

    public sealed class ControlProfileInspectorViewState
    {
        public readonly ControlProfileEditorView View = new("controls_inspector");

        public ControlProfileInspectorViewState()
        {
            View.SavedAs += path => Selection.Set(new AssetRef(path));
        }
    }
}
