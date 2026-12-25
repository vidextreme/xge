// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // The prompt panel: tabs on its left edge for Chat, Plan, Activity (every call of every connection) and Settings.
    [PanelTool("Prompt", Icon = "Message", Unique = true, Priority = 60, Tooltip = "Talk to an agent that works in the editor, and see what connected clients do")]
    public sealed class PromptPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const int ChatTab = 0;
        private const int PlanTab = 1;
        private const int ActivityTab = 2;
        private const int SettingsTab = 3;

        private static ActivityLog? _log;
        private static AgentSession? _session;
        private static PromptPanel? _panel;

        private readonly List<SideTab> _tabs =
        [
            new SideTab("Chat", Icon.Message),
            new SideTab("Plan", Icon.Cards),
            new SideTab("Activity", Icon.Stack),
            new SideTab("Settings", Icon.Settings) { DividerBefore = true },
        ];
        private readonly ChatView _chat = new();
        private readonly PlanView _plan = new();
        private readonly ActivityView _activity = new();
        private readonly PromptSettingsView _settings = new();
        private int _tab;
        private int _waiting;
        private int _planReady;

        public PromptPanel()
        {
#if DEBUG
            _tab = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_TAB") switch
            {
                "plan" => PlanTab,
                "activity" => ActivityTab,
                "settings" => SettingsTab,
                _ => ChatTab,
            };
#endif
        }

        public override string Title => "Prompt";
        public override string? MenuPath => "General/Prompt";
        public override DockSlot Slot => Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_DOCK") == "center" ? DockSlot.Center : DockSlot.Right;
        public override Icon PanelIcon => Icon.Message;
        public override PanelFlags Flags => PanelFlags.StartClosed | PanelFlags.NoPadding | PanelFlags.NoScrollbar;
        public int InstanceIndex { get; set; }

        // Registers the panel closed, so a saved layout can open it.
        public static void Start(CommandHost host)
        {
            if (Subsystem.Get<Tools>() is not { } tools || ProjectService.Current is not { } project)
                return;
            _log = new ActivityLog();
            _log.Attach(host);
            _session = new AgentSession(project.Root, host);
            ApprovalPanel.Inline = _session.Ask;
            tools.RegisterAssembly(typeof(PromptPanel).Assembly);
            _panel = new PromptPanel();
            if (!_panel.Register())
                _panel = null;
        }

        public static void Update()
        {
            if (_session is null)
                return;
            _session.Update();
            int waiting = _session.Approvals?.Waiting.Count ?? 0;
            if (_panel is { } panel && waiting > panel._waiting)
            {
                panel._tab = ChatTab;
                panel.Open();
                panel.Focus();
            }
            if (_panel is not null)
                _panel._waiting = waiting;
            if (_panel is { } planPanel && _session.PlanReady != planPanel._planReady)
            {
                planPanel._planReady = _session.PlanReady;
                if (waiting == 0)
                {
                    planPanel._tab = PlanTab;
                    planPanel.Open();
                }
            }
        }

        // The panel stays registered: this module stops before the editor saves its layout, and the editor's own shutdown
        // unregisters every panel.
        public static void Stop()
        {
            ApprovalPanel.Inline = null;
            _session?.Shutdown();
            _session = null;
            _log?.Detach();
            _log = null;
            _panel = null;
        }

        // Takes the module's panels, tools and settings pages out of the editor. Does nothing when there are none.
        public static void Remove()
        {
            System.Reflection.Assembly module = typeof(PromptPanel).Assembly;
            foreach (Panel panel in ImUI.RegisteredPanels.Where(p => p.GetType().Assembly == module).ToArray())
                panel.Unregister();
            Subsystem.Get<Tools>()?.UnregisterAssembly(module);
        }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public JsonObject? SaveState()
        {
            JsonObject state = _activity.SaveState();
            state["tab"] = _tab;
            return state;
        }

        public void LoadState(JsonObject state)
        {
            _activity.LoadState(state);
            int tab = (int)LayoutState.Number(state, "tab", _tab);
            if (tab is >= ChatTab and <= SettingsTab)
                _tab = tab;
        }

        protected override void OnGUI()
        {
            _tabs[ChatTab].Dot = _waiting > 0 && _tab != ChatTab ? ChatView.Amber : null;
            _tabs[ChatTab].Tooltip = _waiting > 0 ? $"Chat ({_waiting} waiting for approval)" : "Chat";
            bool review = _session is { PlanFirst: true, Busy: false } s && s.Current.Plan is { IsEmpty: false, Status: PlanStatus.Draft };
            _tabs[PlanTab].Dot = review && _tab != PlanTab ? ChatView.PlanBlue : null;
            _tabs[PlanTab].Tooltip = review ? "Plan (waiting for Run Plan)" : "Plan";
            using (Gui.Horizontal(0.0f))
            {
                SideTabs.Draw("##prompt_tabs", 0.0f, TabEdge.Left, _tabs, ref _tab);
                using (Gui.Vertical())
                {
                    switch (_tab)
                    {
                        case ChatTab when _session is { } session:
                            _chat.OnGUI(session, () => _tab = SettingsTab);
                            break;
                        case PlanTab when _session is { } session:
                            _plan.OnGUI(session, () =>
                            {
                                _tab = ChatTab;
                                _chat.FocusInput();
                            });
                            break;
                        case ActivityTab when _log is { } log:
                            _activity.OnGUI(log);
                            break;
                        case SettingsTab when _session is { } session:
                            _settings.OnGUI(session);
                            break;
                    }
                }
            }
        }
    }
}
