// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // Asks the user about calls that need approval, one at a time: who calls, what it would do, Deny / Allow for Session /
    // Allow. It has no keyboard shortcuts, so typing elsewhere can't approve anything. Closing it denies everything waiting.
    internal sealed class ApprovalPanel : Panel
    {
        private const float ButtonHeight = 22.0f;

        private static CommandHost? _host;
        private static ApprovalPanel? _panel;
        private static readonly List<MCPCall> _waiting = new();
        private static readonly HashSet<(MCPCaller, CommandKind)> _allowed = new();
        private static bool _show;
        // Takes the prompt panel's own calls, which it asks about in its chat.
        public static Action<MCPCall>? Inline;
        private static int _shownFrames;

        public override string Title => "MCP Approval";
        public override Icon PanelIcon => Icon.Lock;
        public override PanelFlags Flags => PanelFlags.StartClosed | PanelFlags.NoScrollbar;
        public override Rect? InitialRect => Rect.FromXYWH(360.0f, 180.0f, 520.0f, 300.0f);

        public static void Start(CommandHost host)
        {
            _host = host;
            _panel = new ApprovalPanel();
            if (!_panel.Register())
            {
                _panel = null;
                return;
            }
            host.Approver = Ask;
        }

        public static void Stop()
        {
            if (_host is not null)
                _host.Approver = null;
            _waiting.Clear();
            _allowed.Clear();
            _panel?.Unregister();
            _panel = null;
            _host = null;
            Inline = null;
        }

        public static void Update()
        {
            if (_panel is null)
                return;
            _waiting.RemoveAll(c => c.State != CallState.WaitingForApproval);
            if (_show && _waiting.Count > 0)
            {
                _show = false;
                _panel.Open();
                _panel.Focus();
            }
            else if (_waiting.Count == 0 && _panel.IsOpen)
            {
                _panel.Close();
            }
        }

        protected override void OnDisable()
        {
            foreach (MCPCall call in _waiting.ToArray())
                _host?.Answer(call.Id, false);
            _waiting.Clear();
        }

        protected override void OnGUI()
        {
            if (_waiting.Count == 0)
                return;
            MCPCall call = _waiting[0];
            using (Gui.Font(FontStyle.Bold))
                Gui.Label($"{call.Caller.Name} wants to use {call.Tool.Name}");
            float height = MathF.Max(Gui.AvailableSize.y - ButtonHeight - 8.0f, 40.0f);
            Gui.TextArea("##mcp_summary", call.Summary, new Vector2(0.0f, height));

            float width = Gui.AvailableSize.x;
            using CanvasScope canvas = Gui.Canvas("##mcp_buttons", new Vector2(width, ButtonHeight));
            Painter draw = canvas.Draw;
            if (_waiting.Count > 1)
                draw.Text(new Vector2(0.0f, 3.0f), Style.Color(StyleColor.TextDim), $"{_waiting.Count - 1} more waiting");
            bool allow = Button(draw, "##allow", width - 80.0f, 80.0f, "Allow", true);
            bool session = Button(draw, "##session", width - 224.0f, 140.0f, "Allow for Session", false);
            bool deny = Button(draw, "##deny", width - 308.0f, 80.0f, "Deny", false);
#if DEBUG
            if (++_shownFrames == 40 && Environment.GetEnvironmentVariable("XG_UI_TEST_MCP_APPROVAL") is { Length: > 0 } answer)
            {
                allow |= answer == "allow";
                session |= answer == "session";
                deny |= answer == "deny";
            }
#endif
            if (!allow && !session && !deny)
                return;
            _waiting.RemoveAt(0);
            _shownFrames = 0;
            if (session)
                _allowed.Add((call.Caller, call.Tool.Kind));
            Debug.Log($"[MCP] {call.Caller.Name}: {call.Tool.Name} {(deny ? "denied" : session ? "allowed for this session" : "allowed")}");
            _host?.Answer(call.Id, !deny);
            if (session)
                foreach (MCPCall other in _waiting.Where(c => _allowed.Contains((c.Caller, c.Tool.Kind))).ToArray())
                {
                    _waiting.Remove(other);
                    _host?.Answer(other.Id, true);
                }
        }

        private static bool Button(Painter draw, string id, float x, float width, string label, bool accent) =>
            ToggleButton.Draw(draw, id, Rect.FromXYWH(x, 0.0f, width, ButtonHeight), Icon.None, null, label, null, null, accent, true, ToggleDot.None).Clicked();

        private static void Ask(MCPCall call)
        {
            if (call.Caller.IsPanel && Inline is { } inline)
            {
                inline(call);
                return;
            }
            if (_allowed.Contains((call.Caller, call.Tool.Kind)))
            {
                _host?.Answer(call.Id, true);
                return;
            }
            if (_waiting.Count == 0)
                _shownFrames = 0;
            _waiting.Add(call);
            _show = true;
        }
    }
}
