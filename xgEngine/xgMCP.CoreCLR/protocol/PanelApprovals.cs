// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    // The prompt panel's edit policy. Read-only commands never ask either way; commands its profile denies stay denied.
    public enum EditPolicy
    {
        Ask,
        Allow,
    }

    public enum ApprovalAnswer
    {
        Allow,
        AllowForTurn,
        Deny,
    }

    // The approvals of the prompt panel's own caller: which calls wait for the user, the edit policy, the kinds allowed
    // until the turn ends, and the calls the user denied or let time out, so the chat can mark their rows.
    public sealed class PanelApprovals : IDisposable
    {
        public const int MaxRefusals = 32;

        private readonly CommandHost _host;
        private readonly List<MCPCall> _waiting = new();
        private readonly HashSet<CommandKind> _turn = new();
        private readonly List<MCPCall> _refused = new();
        private EditPolicy _policy;
        private bool _planGate;

        public PanelApprovals(CommandHost host)
        {
            _host = host;
            _host.Finished += OnFinished;
        }

        public const string PlanGateMessage =
            "Plan First is on: edits are refused until the user runs the plan. Finish planning, report the plan with plan_update and wait for the user.";

        public IReadOnlyList<MCPCall> Waiting => _waiting;
        public int Version { get; private set; }

        // Plan First: every call that needs approval is refused, whatever the policy. Turning it on refuses what waits.
        public bool PlanGate
        {
            get => _planGate;
            set
            {
                if (_planGate == value)
                    return;
                _planGate = value;
                Version++;
                if (value)
                    foreach (MCPCall call in _waiting.ToArray())
                    {
                        _waiting.Remove(call);
                        _host.Refuse(call.Id, CallRefusal.Plan, PlanGateMessage);
                    }
            }
        }

        // Switching to Allow allows what waits.
        public EditPolicy Policy
        {
            get => _policy;
            set
            {
                if (_policy == value)
                    return;
                _policy = value;
                Version++;
                if (value == EditPolicy.Allow)
                    foreach (MCPCall call in _waiting.ToArray())
                        Answer(call, ApprovalAnswer.Allow);
            }
        }

        public bool AllowedForTurn(CommandKind kind) => _turn.Contains(kind);

        // Takes a call that needs approval: refused while Plan First is on, allowed at once by the policy or an earlier Allow
        // for This Turn, else it waits.
        public void Ask(MCPCall call)
        {
            if (_planGate)
            {
                _host.Refuse(call.Id, CallRefusal.Plan, PlanGateMessage);
                return;
            }
            if (_policy == EditPolicy.Allow || _turn.Contains(call.Tool.Kind))
            {
                _host.Answer(call.Id, true);
                return;
            }
            _waiting.Add(call);
            Version++;
        }

        // Allow for This Turn also allows what waits of the same kind. False when the call no longer waits.
        public bool Answer(MCPCall call, ApprovalAnswer answer)
        {
            if (!_waiting.Remove(call))
                return false;
            Version++;
            if (answer == ApprovalAnswer.AllowForTurn)
            {
                _turn.Add(call.Tool.Kind);
                foreach (MCPCall other in _waiting.Where(c => c.Tool.Kind == call.Tool.Kind).ToArray())
                {
                    _waiting.Remove(other);
                    _host.Answer(other.Id, true);
                }
            }
            return _host.Answer(call.Id, answer != ApprovalAnswer.Deny);
        }

        // Drops calls that stopped waiting (canceled or timed out).
        public void Update()
        {
            if (_waiting.RemoveAll(c => c.State != CallState.WaitingForApproval) > 0)
                Version++;
        }

        public void EndTurn()
        {
            _turn.Clear();
            Version++;
        }

        // The waiting call that a tool row of the chat stands for.
        public MCPCall? WaitingFor(string toolName, string input) => _waiting.FirstOrDefault(c => Same(c, toolName, input));

        // The refusal of a call the user denied or let time out, once: the row it matches is marked, and the record goes.
        public CallRefusal TakeRefusal(string toolName, string input)
        {
            int index = _refused.FindIndex(c => Same(c, toolName, input));
            if (index < 0)
                return CallRefusal.None;
            CallRefusal refusal = _refused[index].Refusal;
            _refused.RemoveAt(index);
            return refusal;
        }

        public bool HasRefusals => _refused.Count > 0;

        // Same tool (the chat names it mcp__<server>__<tool>) and the same arguments.
        public static bool Same(MCPCall call, string toolName, string input)
        {
            if (Conversation.ShortToolName(toolName) != call.Tool.Name)
                return false;
            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(input.Length > 0 ? input : "{}");
            }
            catch (JsonException)
            {
                return false;
            }
            JsonObject arguments = call.Arguments ?? new JsonObject();
            return parsed is JsonObject given && JsonNode.DeepEquals(given, arguments);
        }

        public void Dispose()
        {
            _host.Finished -= OnFinished;
            _waiting.Clear();
            _refused.Clear();
        }

        private void OnFinished(MCPCall call, CallResult result)
        {
            if (_waiting.Remove(call))
                Version++;
            if (!call.Caller.IsPanel || call.Refusal is not (CallRefusal.User or CallRefusal.Timeout or CallRefusal.Plan))
                return;
            _refused.Add(call);
            if (_refused.Count > MaxRefusals)
                _refused.RemoveAt(0);
        }
    }
}
