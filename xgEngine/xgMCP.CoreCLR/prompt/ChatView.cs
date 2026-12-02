// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // The Chat tab: a header with the conversation picker, New, the status and Stop; the conversation; the input.
    internal sealed class ChatView
    {
        private const float BarHeight = 30.0f;
        private const float ButtonHeight = 22.0f;
        private const float Padding = 6.0f;
        private const float RowHeight = 24.0f;
        private const float StripeWidth = 3.0f;
        private const float InputMaxHeight = 140.0f;
        private const float PickerWidth = 300.0f;
        private const string PickerId = "##prompt_conversations";

        private static readonly Color32 _green = new(106, 154, 72, 255);
        private static readonly Color32 _red = new(196, 74, 74, 255);
        private static readonly Color32 _grey = new(110, 110, 110, 255);
        private static readonly Color32 _userBack = new(255, 255, 255, 14);
        private static readonly Color32 _errorBack = new(196, 74, 74, 34);
        private static readonly Color32 _noticeBack = new(255, 255, 255, 8);
        private static readonly Color32 _approvalBack = new(214, 160, 60, 30);
        private static readonly Color32 _denied = new(214, 104, 64, 255);
        private static readonly Color32 _timedOut = new(150, 132, 96, 255);

        public static readonly Color32 Amber = new(214, 160, 60, 255);

        private readonly TextBuffer _input = new(8192);
        private readonly Dictionary<ChatEntry, (int Version, RichText Text)> _texts = new();
        private readonly HashSet<ChatEntry> _expanded = new();
        private readonly Dictionary<long, RichText> _approvalTexts = new();
        private readonly RichText _setup = new();
        private List<(string Id, string Title, DateTime Updated)> _conversations = new();
        private int _conversationsVersion = -1;
        private string _conversationId = string.Empty;
        private Vector2 _pickerAt;

        public void OnGUI(AgentSession session, Action openSettings)
        {
            if (_conversationId != session.Current.Id)
            {
                _conversationId = session.Current.Id;
                _texts.Clear();
                _expanded.Clear();
            }
            DrawHeader(session);
            DrawPicker(session);
            string? notReady = session.NotReady;
            if (notReady is not null && session.Current.Entries.Count == 0)
                DrawSetup(notReady, openSettings);
            else
                DrawConversation(session);
            DrawInput(session, notReady);
        }

        private void DrawHeader(AgentSession session)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 1.0f);
            Rect bounds;
            using (CanvasScope canvas = Gui.Canvas("##prompt_header", new Vector2(width, BarHeight)))
            {
                bounds = canvas.Bounds;
                Painter draw = canvas.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, BarHeight), Style.Color(StyleColor.HeaderBg));
                bool busy = session.Busy;
                float right = width - Padding;
                if (busy)
                {
                    float w = ToggleButton.Measure("Stop", null, false);
                    if (ToggleButton.Draw(draw, "##prompt_stop", Rect.FromXYWH(right - w, 4.0f, w, ButtonHeight), Icon.WinClose, _red, "Stop", null,
                        "Stop the agent now; edits already made stay", false, true, ToggleDot.None).Clicked())
                        session.Stop();
                    right -= w + 4.0f;
                }
                bool narrow = width < 300.0f;
                float newWidth = narrow ? 28.0f : ToggleButton.Measure("New", null, false);
                if (ToggleButton.Draw(draw, "##prompt_new", Rect.FromXYWH(Padding, 4.0f, newWidth, ButtonHeight), Icon.Plus, null, narrow ? null : "New", null,
                    "Start a new conversation", false, !busy, ToggleDot.None).Clicked())
                    session.NewConversation();
                string status = session.Status;
                float statusWidth = width >= 360.0f ? Gui.MeasureText(status).x + 8.0f : 0.0f;
                if (statusWidth > 0.0f)
                {
                    float textY = MathF.Round((BarHeight - Gui.MeasureText("A").y) * 0.5f);
                    draw.Text(new Vector2(right - statusWidth + 4.0f, textY), busy ? Style.Color(StyleColor.Accent) : Style.Color(StyleColor.TextDim), status);
                    right -= statusWidth;
                }
                float x = Padding + newWidth + 4.0f;
                float pickerWidth = MathF.Max(right - x - 4.0f, 28.0f);
                string title = Fit(session.Current.DisplayTitle, pickerWidth - 40.0f);
                if (ToggleButton.Draw(draw, "##prompt_picker", Rect.FromXYWH(x, 4.0f, pickerWidth, ButtonHeight), Icon.Stack, null, title.Length > 0 ? title : null, null,
                    "Open another conversation", false, !busy, ToggleDot.None).Clicked())
                {
                    _pickerAt = new Vector2(x, BarHeight);
                    _conversationsVersion = -1;
                    Gui.OpenPopup(PickerId);
                }
            }
            _pickerAt = new Vector2(bounds.min.x + _pickerAt.x, bounds.min.y + BarHeight);
        }

        private void DrawPicker(AgentSession session)
        {
            using PopupScope popup = Gui.Popup(PickerId, _pickerAt, new Vector2(PickerWidth, 0.0f));
            if (!popup.IsOpen)
                return;
            if (_conversationsVersion != session.ListVersion)
            {
                _conversationsVersion = session.ListVersion;
                _conversations = session.Conversations();
            }
            int count = Math.Min(_conversations.Count, 14);
            float height = Math.Max(count, 1) * (ButtonHeight + 2.0f) + 8.0f;
            using CanvasScope canvas = Gui.Canvas("##prompt_conversation_rows", new Vector2(PickerWidth, height));
            Painter draw = canvas.Draw;
            if (count == 0)
            {
                draw.Text(new Vector2(8.0f, 7.0f), Style.Color(StyleColor.TextDim), "No saved conversations yet.");
                return;
            }
            float inner = PickerWidth - 8.0f;
            for (int i = 0; i < count; i++)
            {
                (string id, string title, DateTime updated) = _conversations[i];
                float y = 4.0f + i * (ButtonHeight + 2.0f);
                string when = updated.ToLocalTime().ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
                if (ToggleButton.Draw(draw, "##prompt_conversation" + i, Rect.FromXYWH(4.0f, y, inner - 26.0f, ButtonHeight), Icon.Message, null,
                    Fit(title, inner - 140.0f), when, null, id == session.Current.Id, true, ToggleDot.None).Clicked())
                {
                    session.Open(id);
                    Gui.ClosePopup();
                }
                if (ToggleButton.Draw(draw, "##prompt_delete" + i, Rect.FromXYWH(inner - 18.0f, y, 22.0f, ButtonHeight), Icon.Trash, null, null, null,
                    "Delete this conversation", false, !(session.Busy && id == session.Current.Id), ToggleDot.None).Clicked())
                {
                    session.Delete(id);
                    _conversationsVersion = -1;
                }
            }
        }

        private void DrawSetup(string message, Action openSettings)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##prompt_setup_area", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen)
                return;
            using CardScope card = Gui.Card("##prompt_setup", "Set Up the Agent", Icon.Message, null, Style.Color(StyleColor.Icon));
            if (!card.IsOpen)
                return;
            _setup.Text = message;
            _setup.OnGUI("##prompt_setup_text", out _);
            Gui.Space(4.0f);
            if (Gui.Button("Open Settings"))
                openSettings();
        }

        private void DrawConversation(AgentSession session)
        {
            using ScrollAreaScope area = Gui.ScrollArea("##prompt_chat", default, ScrollAreaFlags.Padded | ScrollAreaFlags.FollowBottom);
            if (!area.IsOpen)
                return;
            Conversation conversation = session.Current;
            PanelApprovals? approvals = session.Approvals;
            IReadOnlyList<MCPCall> waiting = approvals?.Waiting ?? [];
            HashSet<MCPCall>? shown = waiting.Count > 0 ? new HashSet<MCPCall>() : null;
            if (_approvalTexts.Count > waiting.Count)
                foreach (long id in _approvalTexts.Keys.Where(id => waiting.All(c => c.Id != id)).ToArray())
                    _approvalTexts.Remove(id);
            if (conversation.Entries.Count == 0)
            {
                Gui.Label("Ask about the project, the scene or the selection.");
                return;
            }
            int turnStart = conversation.Entries.FindLastIndex(e => e.Kind == ChatKind.User);
            for (int i = 0; i < conversation.Entries.Count; i++)
            {
                ChatEntry entry = conversation.Entries[i];
                using (Gui.Id(i))
                    switch (entry.Kind)
                    {
                        case ChatKind.User:
                            DrawBox(entry, _userBack, Style.Color(StyleColor.Accent));
                            break;
                        case ChatKind.Text:
                            DrawText(entry);
                            break;
                        case ChatKind.Tool:
                            MCPCall? asked = shown is not null && i > turnStart && entry.State == ToolState.Running
                                ? waiting.FirstOrDefault(c => !shown.Contains(c) && PanelApprovals.Same(c, entry.ToolName, entry.Input)) : null;
                            DrawTool(entry, asked is not null);
                            if (asked is not null)
                            {
                                shown!.Add(asked);
                                Gui.Space(4.0f);
                                DrawApproval(approvals!, asked);
                            }
                            break;
                        case ChatKind.Error:
                            DrawBox(entry, _errorBack, _red);
                            break;
                        default:
                            DrawBox(entry, _noticeBack, _grey);
                            break;
                    }
                Gui.Space(4.0f);
            }
            foreach (MCPCall call in waiting.Where(c => shown?.Contains(c) != true).ToArray())
            {
                using (Gui.Id("approval" + call.Id))
                    DrawApproval(approvals!, call);
                Gui.Space(4.0f);
            }
            if (session.Busy && conversation.Entries[^1].Kind != ChatKind.Text)
            {
                int dots = (int)(Environment.TickCount64 / 400 % 4);
                string label = waiting.Count > 0 ? "Waiting for your approval" : "Working" + new string('.', dots);
                using (CanvasScope working = Gui.Canvas("##prompt_working", new Vector2(MathF.Max(Gui.AvailableSize.x, 1.0f), RowHeight)))
                    working.Draw.Text(new Vector2(4.0f, 4.0f), waiting.Count > 0 ? Amber : Style.Color(StyleColor.TextDim), label);
            }
        }

        // The amber card under a call that waits: what it would change, a countdown to the denial, and the answers, which
        // wrap onto more rows when the panel is narrow.
        private void DrawApproval(PanelApprovals approvals, MCPCall call)
        {
            const float pad = 10.0f;
            const float header = 20.0f;
            const float gap = 4.0f;
            if (!_approvalTexts.TryGetValue(call.Id, out RichText? text))
            {
                text = new RichText { Text = call.Summary.TrimEnd() };
                _approvalTexts[call.Id] = text;
            }
            float width = MathF.Max(Gui.AvailableSize.x, 60.0f);
            float inner = MathF.Max(width - pad * 2.0f, 20.0f);
            string kind = KindLabel(call.Tool.Kind);
            (string Id, string Label, Icon Icon, string Tooltip, ApprovalAnswer Answer, bool Accent)[] buttons =
            [
                ("##approval_allow", "Allow", Icon.Unlock, "Allow this call", ApprovalAnswer.Allow, true),
                ("##approval_turn", "Allow for This Turn", Icon.Clock, $"Allow {kind.ToLowerInvariant()} without asking until this turn ends", ApprovalAnswer.AllowForTurn, false),
                ("##approval_deny", "Deny", Icon.WinClose, "Deny this call; the agent is told and goes on", ApprovalAnswer.Deny, false),
            ];
            Rect[] places = new Rect[buttons.Length];
            float x = 0.0f;
            float y = 0.0f;
            for (int i = 0; i < buttons.Length; i++)
            {
                float w = MathF.Min(ToggleButton.Measure(buttons[i].Label, null, false), inner);
                if (x > 0.0f && x + w > inner)
                {
                    x = 0.0f;
                    y += ButtonHeight + gap;
                }
                places[i] = Rect.FromXYWH(x, y, w, ButtonHeight);
                x += w + gap;
            }
            float buttonsHeight = y + ButtonHeight;
            float textHeight = MathF.Ceiling(text.Measure(inner));
            float height = pad + header + gap + textHeight + pad + buttonsHeight + pad;

            ApprovalAnswer? chosen = null;
            using (CanvasScope canvas = Gui.Canvas("##approval", new Vector2(width, height)))
            {
                Painter draw = canvas.Draw;
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), _approvalBack, 3.0f);
                draw.Rect(Rect.FromXYWH(0.0f, 0.0f, width, height), new Color32(Amber.r, Amber.g, Amber.b, 110), 3.0f);
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripeWidth, height), Amber);
                float textY = MathF.Round(pad + (header - Gui.MeasureText("A").y) * 0.5f);
                draw.Icon(Icon.Lock, new Vector2(pad + 7.0f, pad + header * 0.5f), 14.0f, Amber);
                TimeSpan left = (Commands.Host?.ApprovalTimeout ?? TimeSpan.FromMinutes(5)) - (DateTime.UtcNow - call.AskedAt);
                if (left < TimeSpan.Zero)
                    left = TimeSpan.Zero;
                string countdown = $"Denied in {(int)left.TotalMinutes}:{left.Seconds:00}";
                float countdownWidth = Gui.MeasureText(countdown).x;
                float titleRight = width - pad;
                if (width - pad * 2.0f - 22.0f > countdownWidth + 80.0f)
                {
                    draw.Text(new Vector2(width - pad - countdownWidth, textY), new Color32(Amber.r, Amber.g, Amber.b, 200), countdown);
                    titleRight -= countdownWidth + 8.0f;
                }
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(pad + 20.0f, textY), Style.Color(StyleColor.Text), Fit($"Allow {call.Tool.Name}?", titleRight - pad - 20.0f));
                using (Gui.Region("##approval_text", Rect.FromXYWH(pad, pad + header + gap, inner, textHeight), out _))
                    text.OnGUI("##text", out _, inner);
                float buttonsY = pad + header + gap + textHeight + pad;
                for (int i = 0; i < buttons.Length; i++)
                {
                    var b = buttons[i];
                    Rect r = places[i];
                    if (ToggleButton.Draw(draw, b.Id, Rect.FromXYWH(pad + r.min.x, buttonsY + r.min.y, r.Size.x, r.Size.y), b.Icon,
                        b.Answer == ApprovalAnswer.Deny ? _red : null, b.Label, null, b.Tooltip, b.Accent, true, ToggleDot.None).Clicked())
                        chosen = b.Answer;
                }
            }
            if (chosen is not { } answer)
                return;
            approvals.Answer(call, answer);
            Debug.Log($"[MCP] {call.Caller.Name}: {call.Tool.Name} {answer switch { ApprovalAnswer.Deny => "denied", ApprovalAnswer.AllowForTurn => "allowed for this turn", _ => "allowed" }}");
        }

        private static string KindLabel(CommandKind kind) =>
            (int)kind < MCPSettingsDraft.KindLabels.Length ? MCPSettingsDraft.KindLabels[(int)kind] : kind.ToString();

        private RichText TextOf(ChatEntry entry)
        {
            if (_texts.TryGetValue(entry, out var cached) && cached.Version == entry.Version)
                return cached.Text;
            RichText text = cached.Text ?? new RichText();
            text.Text = entry.Text;
            _texts[entry] = (entry.Version, text);
            return text;
        }

        private void DrawText(ChatEntry entry)
        {
            TextOf(entry).OnGUI("##text", out string? link);
            if (link is not null)
                Follow(link);
        }

        private void DrawBox(ChatEntry entry, Color32 back, Color32 bar)
        {
            RichText text = TextOf(entry);
            float width = MathF.Max(Gui.AvailableSize.x, 40.0f);
            float inner = width - 18.0f;
            float height = MathF.Ceiling(text.Measure(inner)) + 12.0f;
            using CanvasScope canvas = Gui.Canvas("##box", new Vector2(width, height));
            canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, height), back, 3.0f);
            canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, 2.0f, height), bar);
            string? link = null;
            using (Gui.Region("##box_text", Rect.FromXYWH(10.0f, 6.0f, inner, height - 12.0f), out _))
                text.OnGUI("##text", out link, inner);
            if (link is not null)
                Follow(link);
        }

        private void DrawTool(ChatEntry entry, bool waiting)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 40.0f);
            bool expanded = _expanded.Contains(entry);
            using (CanvasScope canvas = Gui.Canvas("##tool", new Vector2(width, RowHeight)))
            {
                Painter draw = canvas.Draw;
                bool hovered = canvas.Interaction.Hovered();
                if (canvas.Interaction.Clicked() && !_expanded.Remove(entry))
                    _expanded.Add(entry);
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), new Color32(255, 255, 255, (byte)(hovered ? 16 : 8)), 2.0f);
                Color32 stripe = waiting ? Amber : ColorOf(entry.State);
                draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, StripeWidth, RowHeight), stripe);
                float textY = MathF.Round((RowHeight - Gui.MeasureText("A").y) * 0.5f);
                float x = StripeWidth + 6.0f;
                string name = Conversation.ShortToolName(entry.ToolName);
                using (Gui.Font(FontStyle.Bold))
                {
                    name = Fit(name, width - x - Padding);
                    draw.Text(new Vector2(x, textY), Style.Color(StyleColor.Text), name);
                    x += Gui.MeasureText(name).x + 8.0f;
                }
                float right = width - Padding;
                if (entry.State != ToolState.Done)
                {
                    string state = waiting ? "Waiting" : StateLabel(entry.State);
                    float w = Gui.MeasureText(state).x;
                    if (right - w > x)
                    {
                        draw.Text(new Vector2(right - w, textY), stripe, state);
                        right -= w + 8.0f;
                    }
                }
                draw.Text(new Vector2(x, textY), Style.Color(StyleColor.TextDim), Fit(Summary(entry), right - x));
            }
            Gui.Tooltip(expanded ? "Hide the arguments and result" : "Show the arguments and result");
            if (!expanded)
                return;
            string detail = $"Arguments\n{Pretty(entry.Input)}\n\nResult\n{(entry.State == ToolState.Running ? "(running)" : entry.Result)}";
            int lines = Math.Clamp(detail.Count(c => c == '\n') + 1, 3, 12);
            using (Gui.Font(FontStyle.Mono))
                Gui.TextArea("##tool_detail", detail, new Vector2(0.0f, lines * (Gui.MeasureText("A").y + 2.0f) + 10.0f));
        }

        private void DrawInput(AgentSession session, string? notReady)
        {
            bool enabled = notReady is null && !session.Busy;
            Gui.Space(2.0f);
            using (Gui.Horizontal(4.0f))
            {
                Gui.Space(2.0f);
                Result typed = Gui.TextBox("##prompt_input", _input, notReady is not null ? "Set up the agent first" : "Message the agent",
                    new Vector2(0.0f, -InputMaxHeight), TextFieldFlags.SubmitOnEnter);
                if (session.Approvals is { } approvals)
                    DrawPolicy(approvals);
                bool send = (typed & Result.Submitted) != 0;
                using (Gui.Disabled(!enabled || _input.Text.Trim().Length == 0))
                    send |= Gui.IconButton("##prompt_send", Icon.Play, 22.0f, Style.Color(StyleColor.Accent));
                Gui.Tooltip("Send");
                Gui.Space(6.0f);
                if (send && enabled && _input.Text.Trim().Length > 0)
                {
                    session.Send(_input.Text);
                    _input.Text = string.Empty;
                }
            }
            Gui.Space(4.0f);
        }

        // Ask or Allow for the panel's edits; one lock button when the panel is narrow.
        private static void DrawPolicy(PanelApprovals approvals)
        {
            bool allow = approvals.Policy == EditPolicy.Allow;
            const string askTip = "Ask before each edit (read-only commands never ask)";
            const string allowTip = "Run edits without asking; commands the panel's profile denies stay denied";
            bool narrow = Gui.AvailableSize.x < 320.0f;
            float askWidth = ToggleButton.Measure("Ask", null, narrow);
            float allowWidth = ToggleButton.Measure("Allow", null, narrow);
            float width = narrow ? askWidth : askWidth + allowWidth + 2.0f;
            using CanvasScope canvas = Gui.Canvas("##prompt_policy", new Vector2(width, ButtonHeight));
            Painter draw = canvas.Draw;
            if (narrow)
            {
                if (ToggleButton.Draw(draw, "##policy_toggle", Rect.FromXYWH(0.0f, 0.0f, width, ButtonHeight), allow ? Icon.Unlock : Icon.Lock, allow ? Amber : null,
                    null, null, allow ? $"Edits: Allow. {allowTip}. Click to ask first." : $"Edits: Ask. {askTip}. Click to allow.", false, true, ToggleDot.None).Clicked())
                    approvals.Policy = allow ? EditPolicy.Ask : EditPolicy.Allow;
                return;
            }
            if (ToggleButton.Draw(draw, "##policy_ask", Rect.FromXYWH(0.0f, 0.0f, askWidth, ButtonHeight), Icon.Lock, null, "Ask", null, askTip, !allow, true, ToggleDot.None).Clicked())
                approvals.Policy = EditPolicy.Ask;
            if (ToggleButton.Draw(draw, "##policy_allow", Rect.FromXYWH(askWidth + 2.0f, 0.0f, allowWidth, ButtonHeight), Icon.Unlock, allow ? null : Amber, "Allow", null, allowTip, allow, true, ToggleDot.None).Clicked())
                approvals.Policy = EditPolicy.Allow;
        }

        private static void Follow(string link)
        {
            if (link.StartsWith("Assets/", StringComparison.Ordinal))
                Selection.Set(new AssetRef(link));
        }

        private static string Summary(ChatEntry entry)
        {
            if (entry.State is ToolState.Failed && entry.Result.Length > 0)
                return FirstLine(entry.Result);
            try
            {
                return ActivityLog.Summarize(JsonNode.Parse(entry.Input.Length > 0 ? entry.Input : "{}") as JsonObject);
            }
            catch (JsonException)
            {
                return FirstLine(entry.Input);
            }
        }

        private static string Pretty(string json)
        {
            if (json.Length == 0)
                return "(none)";
            try
            {
                return JsonNode.Parse(json)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json;
            }
            catch (JsonException)
            {
                return json;
            }
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(['\r', '\n']);
            return end < 0 ? text : text[..end];
        }

        private static Color32 ColorOf(ToolState state) => state switch
        {
            ToolState.Done => _green,
            ToolState.Running => Style.Color(StyleColor.Accent),
            ToolState.Stopped => _grey,
            ToolState.Denied => _denied,
            ToolState.TimedOut => _timedOut,
            _ => _red,
        };

        private static string StateLabel(ToolState state) => state == ToolState.TimedOut ? "Timed Out" : state.ToString();

        private static string Fit(string text, float width)
        {
            if (width <= 0.0f)
                return string.Empty;
            if (Gui.MeasureText(text).x <= width)
                return text;
            int low = 0;
            int high = text.Length;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (Gui.MeasureText(string.Concat(text.AsSpan(0, middle), "...")).x <= width)
                    low = middle;
                else
                    high = middle - 1;
            }
            return low == 0 ? string.Empty : string.Concat(text.AsSpan(0, low), "...");
        }
    }
}
