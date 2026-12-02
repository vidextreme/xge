// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg.editor;

namespace xg.mcp
{
    public enum ChatKind
    {
        User,
        Text,
        Tool,
        Notice,
        Error,
    }

    public enum ToolState
    {
        Running,
        Done,
        Failed,
        Stopped,
        // The user denied the call, or didn't answer in time.
        Denied,
        TimedOut,
        // Refused while Plan First was on.
        Planning,
    }

    public sealed class ChatEntry
    {
        public ChatKind Kind { get; init; }
        public string Text { get; set; } = string.Empty;
        public DateTime Time { get; init; } = DateTime.UtcNow;
        // Response text: message id and block, so streamed pieces join the right entry.
        public string Key { get; init; } = string.Empty;
        public string ToolId { get; init; } = string.Empty;
        public string ToolName { get; init; } = string.Empty;
        public string Input { get; init; } = string.Empty;
        public string Result { get; set; } = string.Empty;
        public ToolState State { get; set; }
        // Bumped on every change, for views that cache a layout per entry.
        public int Version { get; set; }
        // User messages: what was attached (chips and @ mentions).
        public IReadOnlyList<ContextItem> Context { get; init; } = [];
    }

    // One conversation with the agent: what was said, the tool calls and the session that resumes it.
    public sealed class Conversation
    {
        public const int MaxResult = 4000;
        public const int MaxTitle = 60;

        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = string.Empty;
        public DateTime Created { get; init; } = DateTime.UtcNow;
        public DateTime Updated { get; set; } = DateTime.UtcNow;
        public string Session { get; set; } = string.Empty;
        public double Cost { get; set; }
        public List<ChatEntry> Entries { get; } = new();
        public AgentPlan Plan { get; private set; } = new();
        // plan_update was called in the current turn; not saved.
        public bool PlanUpdatedInTurn { get; private set; }
        // A turn runs; not saved.
        public bool Busy { get; set; }
        public int Version { get; private set; }

        public string DisplayTitle => string.IsNullOrEmpty(Title) ? "New conversation" : Title;

        public void AddUser(string text, IReadOnlyList<ContextItem>? context = null)
        {
            if (string.IsNullOrEmpty(Title))
                Title = TitleOf(text);
            Add(new ChatEntry { Kind = ChatKind.User, Text = text, Context = context?.ToArray() ?? [] });
            Busy = true;
            PlanUpdatedInTurn = false;
        }

        public void AddNotice(string text, bool error = false) => Add(new ChatEntry { Kind = error ? ChatKind.Error : ChatKind.Notice, Text = text });

        // The entries since the last user message.
        public IEnumerable<ChatEntry> CurrentTurn()
        {
            int start = Entries.FindLastIndex(e => e.Kind == ChatKind.User);
            return Entries.Skip(start < 0 ? 0 : start + 1);
        }

        public void Apply(AgentEvent e)
        {
            switch (e.Kind)
            {
                case AgentEventKind.Started:
                    if (!string.IsNullOrEmpty(e.Session))
                        Session = e.Session;
                    break;
                case AgentEventKind.Text:
                    ApplyText(e);
                    break;
                case AgentEventKind.ToolUse:
                    Add(new ChatEntry { Kind = ChatKind.Tool, ToolId = e.ToolId, ToolName = e.ToolName, Input = e.Input, State = ToolState.Running });
                    if (AgentPlan.IsUpdate(e.ToolName) && Plan.ApplyUpdate(e.Input))
                    {
                        PlanUpdatedInTurn = true;
                        Version++;
                    }
                    break;
                case AgentEventKind.ToolResult:
                    if (Entries.FindLast(x => x.Kind == ChatKind.Tool && x.ToolId == e.ToolId) is { } tool)
                    {
                        tool.Result = Cut(e.Text, MaxResult);
                        if (tool.State is not (ToolState.Denied or ToolState.TimedOut))
                            tool.State = e.IsError ? ToolState.Failed : ToolState.Done;
                        Touch(tool);
                    }
                    break;
                case AgentEventKind.TurnEnded:
                    if (!string.IsNullOrEmpty(e.Session))
                        Session = e.Session;
                    Cost += e.Cost;
                    if (e.IsError)
                    {
                        if (CurrentTurn().LastOrDefault(x => x.Kind == ChatKind.Text && x.Text.Trim() == e.Text.Trim()) is { } same)
                            Entries.Remove(same);
                        AddNotice(string.IsNullOrWhiteSpace(e.Text) ? "The turn failed." : e.Text, true);
                    }
                    EndTurn(ToolState.Failed);
                    break;
                case AgentEventKind.Error:
                    AddNotice(e.Text, true);
                    break;
                case AgentEventKind.Exited:
                    if (Busy)
                    {
                        string detail = string.IsNullOrWhiteSpace(e.Text) ? string.Empty : "\n" + e.Text;
                        AddNotice($"The agent stopped (exit code {e.Code}).{detail}", true);
                        EndTurn(ToolState.Stopped);
                    }
                    break;
            }
        }

        public void SetToolState(ChatEntry tool, ToolState state)
        {
            if (tool.State == state)
                return;
            tool.State = state;
            Touch(tool);
        }

        // The plan from the numbered list of this turn's last reply, when the agent didn't report one with plan_update.
        public bool TakePlanFromReply()
        {
            if (PlanUpdatedInTurn || CurrentTurn().LastOrDefault(x => x.Kind == ChatKind.Text) is not { } reply || !Plan.ApplyText(reply.Text))
                return false;
            Plan.Approved = false;
            Version++;
            return true;
        }

        public void ApprovePlan()
        {
            if (Plan.IsEmpty || Plan.Approved)
                return;
            Plan.Approved = true;
            Plan.Touch();
            Version++;
        }

        public void ClearPlan()
        {
            Plan.Clear();
            Version++;
        }

        // Ends the turn: tools still running get state.
        public void EndTurn(ToolState state)
        {
            if (state == ToolState.Stopped)
                Plan.ResetRunning();
            foreach (ChatEntry tool in CurrentTurn().Where(x => x.Kind == ChatKind.Tool && x.State == ToolState.Running))
            {
                tool.State = state;
                Touch(tool);
            }
            Busy = false;
            Version++;
        }

        public JsonObject ToJSON()
        {
            JsonArray entries = new();
            foreach (ChatEntry entry in Entries)
            {
                JsonObject item = new() { ["kind"] = entry.Kind.ToString().ToLowerInvariant(), ["time"] = entry.Time.ToString("o", CultureInfo.InvariantCulture) };
                if (entry.Kind == ChatKind.Tool)
                {
                    item["id"] = entry.ToolId;
                    item["name"] = entry.ToolName;
                    item["input"] = entry.Input;
                    item["result"] = entry.Result;
                    item["state"] = entry.State.ToString().ToLowerInvariant();
                }
                else
                    item["text"] = entry.Text;
                if (entry.Context.Count > 0)
                    item["context"] = PromptContext.ToJSON(entry.Context);
                entries.Add(item);
            }
            JsonObject root = new()
            {
                ["version"] = 1,
                ["id"] = Id,
                ["title"] = Title,
                ["created"] = Created.ToString("o", CultureInfo.InvariantCulture),
                ["updated"] = Updated.ToString("o", CultureInfo.InvariantCulture),
                ["session"] = Session,
                ["cost"] = JSONNumberOf(Cost),
                ["entries"] = entries,
            };
            if (Plan.ToJSON() is { } plan)
                root.Insert(root.Count - 1, "plan", plan);
            return root;
        }

        public static Conversation FromJSON(JsonObject root)
        {
            Conversation conversation = new()
            {
                Id = JSONRPC.Text(root["id"]) ?? Guid.NewGuid().ToString("N"),
                Title = JSONRPC.Text(root["title"]) ?? string.Empty,
                Created = TimeOf(root["created"]),
                Updated = TimeOf(root["updated"]),
                Session = JSONRPC.Text(root["session"]) ?? string.Empty,
                Cost = root["cost"] is JsonValue cost && cost.TryGetValue(out double usd) ? usd : 0.0,
                Plan = AgentPlan.FromJSON(root["plan"] as JsonObject),
            };
            if (root["entries"] is JsonArray entries)
                foreach (JsonObject item in entries.OfType<JsonObject>())
                {
                    if (!Enum.TryParse(JSONRPC.Text(item["kind"]), true, out ChatKind kind))
                        continue;
                    ToolState state = Enum.TryParse(JSONRPC.Text(item["state"]), true, out ToolState s) ? s : ToolState.Done;
                    conversation.Entries.Add(new ChatEntry
                    {
                        Kind = kind,
                        Time = TimeOf(item["time"]),
                        Text = JSONRPC.Text(item["text"]) ?? string.Empty,
                        ToolId = JSONRPC.Text(item["id"]) ?? string.Empty,
                        ToolName = JSONRPC.Text(item["name"]) ?? string.Empty,
                        Input = JSONRPC.Text(item["input"]) ?? string.Empty,
                        Result = JSONRPC.Text(item["result"]) ?? string.Empty,
                        State = state == ToolState.Running ? ToolState.Stopped : state,
                        Context = PromptContext.FromJSON(item["context"]),
                    });
                }
            return conversation;
        }

        public static string TitleOf(string text)
        {
            string line = string.Join(' ', text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
            return Cut(line, MaxTitle);
        }

        // The tool name without the mcp__<server>__ prefix.
        public static string ShortToolName(string name)
        {
            if (!name.StartsWith("mcp__", StringComparison.Ordinal))
                return name;
            int split = name.IndexOf("__", 5, StringComparison.Ordinal);
            return split < 0 ? name : name[(split + 2)..];
        }

        private void ApplyText(AgentEvent e)
        {
            string key = $"{e.MessageId}#{e.Block}";
            if (!e.Final && Entries.Count > 0 && Entries[^1] is { Kind: ChatKind.Text } last && last.Key == key)
            {
                last.Text += e.Text;
                Touch(last);
                return;
            }
            if (e.Text.Length > 0)
                Add(new ChatEntry { Kind = ChatKind.Text, Key = key, Text = e.Text });
        }

        private void Add(ChatEntry entry)
        {
            Entries.Add(entry);
            Updated = DateTime.UtcNow;
            Version++;
        }

        private void Touch(ChatEntry entry)
        {
            entry.Version++;
            Updated = DateTime.UtcNow;
            Version++;
        }

        private static JsonNode? JSONNumberOf(double value) => double.IsFinite(value) ? JsonValue.Create(value) : JsonValue.Create(0.0);

        private static DateTime TimeOf(JsonNode? node) =>
            DateTime.TryParse(JSONRPC.Text(node), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time) ? time.ToUniversalTime() : DateTime.UtcNow;

        private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";
    }

    // UserSettings/Prompt/Conversations/<id>.json, one file per conversation.
    public sealed class ConversationStore
    {
        private readonly string _folder;
        private readonly Action<string> _warn;

        public ConversationStore(string folder, Action<string> warn)
        {
            _folder = folder;
            _warn = warn;
        }

        // Id, title and last change of every saved conversation, newest first.
        public List<(string Id, string Title, DateTime Updated)> List()
        {
            List<(string, string, DateTime)> result = new();
            if (!Directory.Exists(_folder))
                return result;
            foreach (string file in Directory.EnumerateFiles(_folder, "*.json"))
                if (Read(file) is { } conversation)
                    result.Add((conversation.Id, conversation.DisplayTitle, conversation.Updated));
            result.Sort((a, b) => b.Item3.CompareTo(a.Item3));
            return result;
        }

        public Conversation? Load(string id) => IsId(id) ? Read(PathOf(id)) : null;

        public void Save(Conversation conversation)
        {
            if (conversation.Entries.Count == 0 || !IsId(conversation.Id))
                return;
            try
            {
                JSONFile.Write(PathOf(conversation.Id), conversation.ToJSON());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn($"The conversation can't be saved: {e.Message}");
            }
        }

        public void Delete(string id)
        {
            if (!IsId(id))
                return;
            try
            {
                File.Delete(PathOf(id));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn($"The conversation can't be deleted: {e.Message}");
            }
        }

        // Deletes conversations not changed for days (0 keeps them all). Returns how many went.
        public int Prune(int days, DateTime now)
        {
            if (days <= 0 || !Directory.Exists(_folder))
                return 0;
            int removed = 0;
            foreach ((string id, _, DateTime updated) in List())
                if (now - updated > TimeSpan.FromDays(days))
                {
                    Delete(id);
                    removed++;
                }
            return removed;
        }

        private string PathOf(string id) => Path.Combine(_folder, id + ".json");

        private static bool IsId(string id) => id.Length is > 0 and <= 64 && id.All(char.IsAsciiLetterOrDigit);

        private Conversation? Read(string file)
        {
            try
            {
                return JsonNode.Parse(JSONFile.ReadShared(file)) is JsonObject root ? Conversation.FromJSON(root) : null;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                _warn($"{Path.GetFileName(file)} can't be read: {e.Message}");
                return null;
            }
        }
    }
}
