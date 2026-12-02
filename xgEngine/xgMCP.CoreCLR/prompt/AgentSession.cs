// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // UserSettings/Prompt/settings.json: the agent program and how long conversations are kept. Never shared, never read
    // or written by MCP commands.
    internal sealed class PromptSettings
    {
        public string Program = string.Empty;
        public string Arguments = AgentCommandLine.DefaultArguments;
        public string ResumeArguments = AgentCommandLine.DefaultResumeArguments;
        public string PlanArguments = AgentCommandLine.DefaultPlanArguments;
        public int KeepDays = 30;

        public PromptSettings Clone() => (PromptSettings)MemberwiseClone();

        public bool SameAs(PromptSettings other) =>
            Program == other.Program && Arguments == other.Arguments && ResumeArguments == other.ResumeArguments && PlanArguments == other.PlanArguments
            && KeepDays == other.KeepDays;

        // A missing file gives the defaults; an unreadable one too, and readable is false so it's never overwritten.
        public static PromptSettings Load(string path, out bool readable)
        {
            readable = true;
            PromptSettings settings = new();
            if (!File.Exists(path))
                return settings;
            try
            {
                if (JsonNode.Parse(JSONFile.ReadShared(path)) is not JsonObject root)
                    throw new JsonException("not an object");
                settings.Program = JSONRPC.Text(root["program"]) ?? string.Empty;
                settings.Arguments = JSONRPC.Text(root["arguments"]) ?? settings.Arguments;
                settings.ResumeArguments = JSONRPC.Text(root["resumeArguments"]) ?? settings.ResumeArguments;
                settings.PlanArguments = JSONRPC.Text(root["planArguments"]) ?? settings.PlanArguments;
                if (root["keepDays"] is JsonValue days && days.TryGetValue(out int keep))
                    settings.KeepDays = Math.Clamp(keep, 0, 3650);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                readable = false;
                Commands.Warn($"Prompt/settings.json can't be read and was left as it is: {e.Message}");
            }
            return settings;
        }

        public bool Save(string path)
        {
            try
            {
                JSONFile.Write(path, new JsonObject
                {
                    ["version"] = 1,
                    ["program"] = Program,
                    ["arguments"] = Arguments,
                    ["resumeArguments"] = ResumeArguments,
                    ["planArguments"] = PlanArguments,
                    ["keepDays"] = KeepDays,
                });
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Commands.Warn($"Prompt/settings.json can't be written: {e.Message}");
                return false;
            }
        }
    }

    // Runs the agent for the current conversation: starts the program with its own session connection to the server,
    // sends the user's messages and applies the events on the main thread. The program signs in with its own account.
    internal sealed class AgentSession
    {
        private const string ServerName = "xge";
        public const string RunPlanMessage = "Run the plan. Report each step with plan_update as it starts and finishes.";

        private readonly string _folder;
        private readonly ConversationStore _store;
        private readonly List<AgentEvent> _events = new();
        private IAgent? _agent;
        private MCPCaller? _caller;
        private string? _agentConversation;
        private bool _agentPlanning;
        private bool _planFirst;
        private int _planVersion = -1;
        private bool _settingsReadable;
        private int _listVersion;
#if DEBUG
        private readonly string? _replay = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_REPLAY");
        private readonly bool _replayCalls = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_REPLAY_CALLS") == "1";
        private readonly string? _testAnswer = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_APPROVAL");
        private readonly List<(MCPCall Call, string ToolId)> _simulated = new();
        private ReplayAgent? _replayAgent;
        private int _testWaiting;
        private string? _testSend = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_SEND");
        private int _testStop = int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_STOP"), out int stop) ? stop : -1;
        private int _testFrames;
        private readonly string? _testPlan = Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_PLAN");
        private int _testPlanFrames = -1;
#endif

        public AgentSession(string projectRoot, CommandHost? host)
        {
            if (host is not null)
                Approvals = new PanelApprovals(host);
#if DEBUG
            if (host is not null && double.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_APPROVAL_TIMEOUT"), System.Globalization.CultureInfo.InvariantCulture, out double seconds))
                host.ApprovalTimeout = TimeSpan.FromSeconds(seconds);
            if (Approvals is not null && Environment.GetEnvironmentVariable("XG_UI_TEST_PROMPT_POLICY") == "allow")
                Approvals.Policy = EditPolicy.Allow;
            if (_testPlan is not null)
                PlanFirst = true;
#endif
            _folder = Path.Combine(projectRoot, "UserSettings", "Prompt");
            _store = new ConversationStore(Path.Combine(_folder, "Conversations"), Commands.Warn);
            Settings = PromptSettings.Load(SettingsPath, out _settingsReadable);
            int pruned = _store.Prune(Settings.KeepDays, DateTime.UtcNow);
            if (pruned > 0)
                Debug.Log($"[MCP] Deleted {pruned} conversation(s) older than {Settings.KeepDays} days");
            Current = _store.List() is { Count: > 0 } saved && _store.Load(saved[0].Id) is { } last ? last : new Conversation();
        }

        public PromptSettings Settings { get; private set; }
        // Null without a command host.
        public PanelApprovals? Approvals { get; }
        public bool SettingsReadable => _settingsReadable;
        public Conversation Current { get; private set; }
        public bool Busy => Current.Busy;
        // Bumped when conversations are added or removed.
        public int ListVersion => _listVersion;
        public string SettingsPath => Path.Combine(_folder, "settings.json");
        // Bumped when a planning turn ends with a plan to review.
        public int PlanReady { get; private set; }

        // Plan First: the agent starts in its planning mode (the planning arguments) and the editor refuses edits until Run
        // Plan. Not saved; a change takes effect with the next message.
        public bool PlanFirst
        {
            get => _planFirst;
            set
            {
                _planFirst = value;
                if (Approvals is not null)
                    Approvals.PlanGate = value;
            }
        }

        // Run Plan: allowed once a planning turn left a plan and no turn runs.
        public bool CanRunPlan => PlanFirst && !Busy && !Current.Plan.IsEmpty && NotReady is null;

        // Why the panel can't start the agent, or null.
        public string? NotReady
        {
            get
            {
#if DEBUG
                if (_replay is not null)
                    return null;
#endif
                if (string.IsNullOrWhiteSpace(Settings.Program))
                    return "Choose the agent program in the settings tab. It signs in with its own account; the panel stores no credentials.";
                if (Commands.ListeningPort == 0)
                    return "The editor's server isn't listening. Set a port in UserSettings/MCP.json (run.ps1 writes one).";
                return null;
            }
        }

        public string Status => _agent is null ? "Ready" : Busy ? "Working" : "Idle";

        public List<(string Id, string Title, DateTime Updated)> Conversations() => _store.List();

        public bool ApplySettings(PromptSettings settings)
        {
            if (!_settingsReadable && File.Exists(SettingsPath))
            {
                Commands.Warn("Prompt/settings.json wasn't changed, because it couldn't be read. Fix or delete it first.");
                return false;
            }
            if (!settings.Save(SettingsPath))
                return false;
            _settingsReadable = true;
            bool restart = settings.Program != Settings.Program || settings.Arguments != Settings.Arguments || settings.ResumeArguments != Settings.ResumeArguments
                || settings.PlanArguments != Settings.PlanArguments;
            Settings = settings.Clone();
            if (restart && !Busy)
                StopAgent();
            return true;
        }

        public void NewConversation()
        {
            if (Busy)
                return;
            _store.Save(Current);
            StopAgent();
            Current = new Conversation();
            _listVersion++;
        }

        public void Open(string id)
        {
            if (Busy || id == Current.Id || _store.Load(id) is not { } conversation)
                return;
            _store.Save(Current);
            StopAgent();
            Current = conversation;
        }

        public void Delete(string id)
        {
            if (Busy && id == Current.Id)
                return;
            _store.Delete(id);
            if (id == Current.Id)
            {
                StopAgent();
                Current = new Conversation();
            }
            _listVersion++;
        }

        // context: what the user attached; the agent gets it after the text, the chat shows it as chips.
        public void Send(string text, IReadOnlyList<ContextItem>? context = null)
        {
            text = text.Trim();
            if (text.Length == 0 || Busy || NotReady is not null)
                return;
            bool first = Current.Entries.Count == 0;
            if (PlanFirst && Current.Plan.Status != PlanStatus.Draft)
                Current.ClearPlan();
            try
            {
                EnsureAgent();
                Current.AddUser(text, context);
                _agent!.Send(PromptContext.Compose(text, context));
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                if (Current.Busy)
                    Current.EndTurn(ToolState.Stopped);
                Current.AddNotice($"The agent couldn't be started: {e.Message}", true);
                StopAgent();
            }
            if (first)
                _listVersion++;
        }

        // Turns Plan First off, so the agent restarts without its planning mode and edits are allowed, and asks it to run
        // the plan.
        public void RunPlan()
        {
            if (!CanRunPlan)
                return;
            PlanFirst = false;
            Current.ApprovePlan();
            Send(RunPlanMessage);
            Debug.Log($"[MCP] Plan run: {Current.Plan.Steps.Count} step(s)");
        }

        // Ends the turn now and says which edits were already made, since there is no undo yet.
        public void Stop()
        {
            if (!Busy)
                return;
            List<string> edits = Current.CurrentTurn()
                .Where(e => e.Kind == ChatKind.Tool && e.State == ToolState.Done && IsEdit(e.ToolName))
                .Select(e => Conversation.ShortToolName(e.ToolName)).ToList();
            if (_caller is not null)
                Commands.Host?.Cancel(_caller, "The prompt was stopped.");
            Approvals?.EndTurn();
            Current.EndTurn(ToolState.Stopped);
            Current.AddNotice(edits.Count == 0 ? "Stopped. Nothing was changed in this turn."
                : $"Stopped. {edits.Count} edit(s) were already made and stay: {string.Join(", ", edits)}.");
            StopAgent();
            _store.Save(Current);
        }

        // A call of this panel's caller that needs approval (the approval window hands them over).
        public void Ask(MCPCall call)
        {
            if (Approvals is null || call.Caller != _caller)
            {
                Commands.Host?.Answer(call.Id, false);
                return;
            }
            Approvals.Ask(call);
        }

        public void Update()
        {
            RunTest();
            Approvals?.Update();
            if (_agent is null)
            {
                MarkRefusals();
                return;
            }
            _events.Clear();
            _agent.Poll(_events);
            bool save = false;
            foreach (AgentEvent e in _events)
            {
                if (_agentConversation == Current.Id)
                    Current.Apply(e);
                Simulate(e);
                save |= e.Kind is AgentEventKind.TurnEnded or AgentEventKind.Exited;
                if (e.Kind is AgentEventKind.TurnEnded or AgentEventKind.Exited)
                    Approvals?.EndTurn();
                if (e.Kind == AgentEventKind.TurnEnded && _agentConversation == Current.Id && _agentPlanning && !e.IsError)
                {
                    Current.TakePlanFromReply();
                    if (!Current.Plan.IsEmpty && Current.Plan.Status == PlanStatus.Draft)
                        PlanReady++;
                }
                if (e.Kind == AgentEventKind.Exited)
                {
                    StopAgent();
                    break;
                }
            }
            FinishSimulated();
            MarkRefusals();
            LogPlan();
            if (save)
                _store.Save(Current);
        }

        private void LogPlan()
        {
            AgentPlan plan = Current.Plan;
            if (plan.Version == _planVersion)
                return;
            bool first = _planVersion < 0;
            _planVersion = plan.Version;
            if (first || plan.IsEmpty)
                return;
            Debug.Log($"[MCP] Plan {plan.Status}: {plan.DoneCount} of {plan.Steps.Count} done{(plan.FromText ? " (from the reply)" : string.Empty)}");
        }

        public void Shutdown()
        {
            if (Busy)
                Current.EndTurn(ToolState.Stopped);
            StopAgent();
            Approvals?.Dispose();
            _store.Save(Current);
        }

        // Tool rows of this turn whose call the user denied or let time out.
        private void MarkRefusals()
        {
            if (Approvals is not { HasRefusals: true } approvals)
                return;
            foreach (ChatEntry tool in Current.CurrentTurn().Where(x => x.Kind == ChatKind.Tool && x.State is ToolState.Running or ToolState.Failed).Reverse().ToArray())
            {
                CallRefusal refusal = approvals.TakeRefusal(tool.ToolName, tool.Input);
                if (refusal != CallRefusal.None)
                    Current.SetToolState(tool, refusal switch
                    {
                        CallRefusal.Timeout => ToolState.TimedOut,
                        CallRefusal.Plan => ToolState.Planning,
                        _ => ToolState.Denied,
                    });
            }
        }

        public static bool IsEdit(string toolName) =>
            Commands.Host?.Find(Conversation.ShortToolName(toolName)) is { } tool && tool.Kind != CommandKind.Read;

        private void EnsureAgent()
        {
#if DEBUG
            if (_agent is ReplayAgent { IsRunning: true } && _agentConversation == Current.Id)
            {
                _agentPlanning = PlanFirst;
                return;
            }
#endif
            if (_agent is { IsRunning: true } && _agentConversation == Current.Id && _agentPlanning == PlanFirst)
                return;
            StopAgent();
            bool planning = PlanFirst;
            IAgent agent = CreateAgent(planning);
            agent.Start();
            _agent = agent;
            _agentConversation = Current.Id;
            _agentPlanning = planning;
        }

        private IAgent CreateAgent(bool planning)
        {
#if DEBUG
            if (_replay is not null)
            {
                ReplayAgent replay = new(File.ReadAllLines(_replay));
                if (_replayCalls && Commands.Connections is { } testConnections)
                {
                    _caller = testConnections.AddCaller("Prompt panel", MCPProfiles.BuiltIn(MCPProfiles.Default)!, out _);
                    replay.HoldOn = e => e.Kind == AgentEventKind.ToolUse && IsEdit(e.ToolName);
                }
                _replayAgent = replay;
                return replay;
            }
#endif
            if (Commands.Connections is not { } connections || ProjectService.Current is not { } project)
                throw new InvalidOperationException("The server isn't running.");
            _caller = connections.AddCaller("Prompt panel", MCPProfiles.BuiltIn(MCPProfiles.Default)!, out string token);
            string config = Path.Combine(_folder, "agent-mcp.json");
            JSONFile.Write(config, new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    [ServerName] = new JsonObject
                    {
                        ["type"] = "http",
                        ["url"] = $"http://127.0.0.1:{Commands.ListeningPort}/mcp",
                        ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + token },
                    },
                },
            });
            Dictionary<string, string> values = new(StringComparer.Ordinal)
            {
                ["mcpConfig"] = config,
                ["session"] = Current.Session,
                ["project"] = project.Root,
            };
            return new StdioAgent(new AgentLaunch
            {
                Program = Settings.Program.Trim().Trim('"'),
                Arguments = AgentCommandLine.Build(Settings.Arguments, Settings.ResumeArguments, values, planning ? Settings.PlanArguments : null),
                WorkingDirectory = project.Root,
            });
        }

        private void StopAgent()
        {
#if DEBUG
            _simulated.Clear();
            _replayAgent = null;
#endif
            _agent?.Dispose();
            _agent = null;
            _agentConversation = null;
            _agentPlanning = false;
            if (_caller is not null)
            {
                Commands.Connections?.RemoveCaller(_caller);
                _caller = null;
            }
            string config = Path.Combine(_folder, "agent-mcp.json");
            try
            {
                if (File.Exists(config))
                    File.Delete(config);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        // XG_UI_TEST_PROMPT_REPLAY_CALLS=1: the replay's edit tool calls are made for real as the panel's caller (record them
        // without a tool_result); playing waits until they finish and their outcome becomes the result.
        private void Simulate(AgentEvent e)
        {
#if DEBUG
            if (_replayAgent?.HoldOn is null || _caller is null || e.Kind != AgentEventKind.ToolUse || !IsEdit(e.ToolName))
                return;
            if (Commands.Host is not { } host || host.Find(Conversation.ShortToolName(e.ToolName)) is not { } tool)
                return;
            JsonObject? arguments = e.Input.Length > 0 ? JsonNode.Parse(e.Input) as JsonObject : null;
            _simulated.Add((host.Submit(_caller, tool, arguments), e.ToolId));
#endif
        }

        private void FinishSimulated()
        {
#if DEBUG
            if (_replayAgent is null || _simulated.Count == 0)
                return;
            foreach ((MCPCall call, string toolId) in _simulated.ToArray())
            {
                if (!call.Result.IsCompleted)
                    continue;
                _simulated.Remove((call, toolId));
                CallResult result = call.Result.Result;
                Current.Apply(new AgentEvent { Kind = AgentEventKind.ToolResult, ToolId = toolId, Text = result.Text, IsError = result.IsError });
            }
            if (_simulated.Count == 0)
                _replayAgent.Held = false;
#endif
        }

        // XG_UI_TEST_PROMPT_SEND=<text>: sends it 60 updates after start (with XG_UI_TEST_PROMPT_REPLAY=<file> to play recorded
        // output instead of a program); XG_UI_TEST_PROMPT_STOP=<n> presses Stop n updates after that.
        // XG_UI_TEST_PROMPT_PLAN=first|run: starts with Plan First on; run also presses Run Plan 60 updates after a plan is ready.
        private void RunTest()
        {
#if DEBUG
            if (_testPlan == "run" && PlanReady > 0 && _testPlanFrames < 0)
                _testPlanFrames = 0;
            if (_testPlanFrames >= 0 && ++_testPlanFrames == 60)
                RunPlan();
            if (_testSend is null && _testStop >= 0 && ++_testFrames >= 60 + _testStop)
            {
                _testStop = -1;
                Stop();
                Debug.Log($"[MCP] Prompt test stopped: {Current.Entries[^1].Text}");
            }
            if (_testAnswer is not null && Approvals?.Waiting is { Count: > 0 } waiting && ++_testWaiting >= 40)
            {
                _testWaiting = 0;
                MCPCall call = waiting[0];
                ApprovalAnswer answer = _testAnswer switch { "allow" => ApprovalAnswer.Allow, "turn" => ApprovalAnswer.AllowForTurn, _ => ApprovalAnswer.Deny };
                if (_testAnswer != "none")
                {
                    Approvals.Answer(call, answer);
                    Debug.Log($"[MCP] Prompt test answered {call.Tool.Name}: {answer}");
                }
            }
            if (_testSend is null || ++_testFrames < 60)
                return;
            string text = _testSend;
            _testSend = null;
            if (Current.Entries.Count > 0)
                NewConversation();
            Send(text);
#endif
        }
    }
}
