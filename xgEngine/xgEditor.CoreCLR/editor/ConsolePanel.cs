// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Editor Console panel: hosts a ConsoleView over the whole panel (every module, with the Module filter).
    [PanelTool("Console", Icon = "Console", Unique = true, Priority = 20, Tooltip = "Engine and script logs")]
    public sealed class ConsolePanel : Panel, IPanelTool, IPersistentPanel
    {
        private readonly ConsoleView _view = new();

        public override string Title => "Console";
        public int InstanceIndex { get; set; }
        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;
        public override string? MenuPath => "General/Console";
        public override DockSlot Slot => Environment.GetEnvironmentVariable("XG_UI_TEST_CONSOLE_DOCK")?.ToLowerInvariant() switch
        {
            "center" => DockSlot.Center,
            "right" => DockSlot.Right,
            "left" => DockSlot.Left,
            _ => DockSlot.Bottom,
        };
        public override Icon PanelIcon => Icon.Console;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int RowCount => _view.RowCount;

        public System.Text.Json.Nodes.JsonObject? SaveState() => _view.SaveState();
        public void LoadState(System.Text.Json.Nodes.JsonObject state) => _view.LoadState(state);
        public void SelectLatestError() => _view.SelectLatestError();
        public void Refresh() => _view.Refresh();
        public void SetCollapse(bool collapse) => _view.SetCollapse(collapse);
        public void SetLevelVisible(MessageType type, bool visible) => _view.SetLevelVisible(type, visible);
        public void OpenSourceFilter(int delayFrames = 30) => _view.OpenSourceFilter(delayFrames);
        public void OpenModuleFilter(int delayFrames = 30) => _view.OpenModuleFilter(delayFrames);
        public void ShowOnlyModules(IEnumerable<string>? modules) => _view.ShowOnlyModules(modules);

        internal static void LevelVisual(MessageType type, out Icon icon, out StyleColor color) => ConsoleView.LevelVisual(type, out icon, out color);

        protected override void OnGUI() => _view.OnGUI();
    }
}
