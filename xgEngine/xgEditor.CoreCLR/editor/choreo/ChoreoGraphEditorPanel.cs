// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Choreo Graph Editor (Center slot): one .xcg at a time. Opening another graph with unsaved changes asks first.
    [PanelTool("Choreo Graph Editor", Icon = "Graph", Unique = true, Priority = 7, Tooltip = "Edit .xcg Choreo Graphs")]
    public sealed class ChoreoGraphEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private static int _hookFrame;
        private readonly ChoreoGraphView _view;

        private readonly UIGraphHost _host;

        public ChoreoGraphEditorPanel()
        {
            _host = new UIGraphHost(this, () => _view?.Driver?.Guid ?? string.Empty);
            _view = new ChoreoGraphView(this, _host);
        }

        public override string Title => "Choreo Graph Editor";
        public override string? MenuPath => "General/Choreo Graph Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Graph;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public ChoreoGraphView View => _view;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;
        public JsonObject? SaveState() => _view.SaveState();
        public void LoadState(JsonObject state) => _view.LoadState(state);

        public static ChoreoGraphEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().Any(p => p.IsOpen);
            ChoreoGraphEditorPanel panel = Open<ChoreoGraphEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel._view.Edit(path);
            panel.Focus();
            return panel;
        }

        // A play stopped at a breakpoint: shows it, in its graph.
        public static void ShowBreak(int play, string node)
        {
            ChoreoGraphEditorPanel? panel = ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().FirstOrDefault();
            string shown = panel?._view.Driver?.Guid ?? string.Empty;
            string? guid = ChoreoUserState.Breakpoints().Select(b => b.Guid).Append(shown).FirstOrDefault(g => g.Length > 0 && ChoreoPlayView.List(g).Exists(p => p.Id == play));
            if (guid is null || ProjectService.Assets?.PathOf(guid) is not { } path)
                return;
            if (panel?._view.Driver is { HasPendingChanges: true, IsShared: false } && shown != guid)
            {
                Debug.Log($"[Choreo] Paused at a breakpoint in {path}");
                return;
            }
            Open(path)._view.ShowBreak(play, node);
        }

        protected override void OnGUI()
        {
            _view.OnGUI();
            _host.ReleaseDrag();
        }

        protected override void OnDestroy()
        {
            _view.Close();
            _host.Drop();
        }

        protected override void OnDisable()
        {
            _host.Hide();
            ChoreoGraphView.Hide();
        }

        // Hook: XG_UI_TEST_CHOREO=<step>,... (one step every 30 frames from frame 200): open:<path>, select:<title>, slot:<name>,
        // wire:<source title>[=<pin>], comment:<text>, nothing, search:<text>, asset:<title>=<path> (Save as Step Asset),
        // navigator:<path>, entry:<name>, page:<name>, tab:<n>, right:<n>, frame, zoom:<n>, driver:<actor name> (adds a Choreo Driver with this
        // graph to a new actor), fill:<slot>=<actor name>, set:<field>=<json>, link:<field>=<entry>, breakpoint:<title>, preview, next,
        // continue, stop, arrange:<style>, actor:<name>, component:<actor>=<type>, start (Play On Start), play, endplay (the
        // editor's), reload, menu[:<title>], script:<slot>, undo, redo, save, wait, log. Logs [Choreo].
        public static void UpdateHook()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CHOREO") is not { Length: > 0 } hook || ++_hookFrame < 200 || (_hookFrame - 200) % 30 != 0)
                return;
            string[] steps = hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int at = (_hookFrame - 200) / 30;
            if (at >= steps.Length)
                return;
            string[] parts = steps[at].Split(':', 2);
            string value = parts.Length > 1 ? parts[1] : string.Empty;
            RunStep(parts[0], value);
            Debug.Log($"[Choreo] Hook {steps[at]}");
        }

        internal static void RunStep(string step, string value)
        {
            if (step == "open")
                Open(value);
            else if (ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().FirstOrDefault() is { _view: { Driver: not null } view })
                view.RunStep(step, value);
        }
    }
}
