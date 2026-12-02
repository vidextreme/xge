// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace xg.mcp
{
    public enum PlanStepState
    {
        Pending,
        Running,
        Done,
        Skipped,
    }

    public enum PlanStatus
    {
        // The agent is still planning, or the plan waits for Run Plan.
        Draft,
        // Run Plan was pressed: the agent works through the steps.
        Running,
        // Every step is done or skipped.
        Finished,
    }

    public sealed record PlanStep(string Text, PlanStepState State);

    // The agent's plan in one conversation: what it reported with plan_update (or, failing that, the numbered list in its
    // reply), and whether the user ran it.
    public sealed partial class AgentPlan
    {
        public const string ToolName = "plan_update";
        public const int MaxSteps = 50;
        public const int MaxStepText = 400;
        public const int MaxTitle = 120;

        public string Title { get; private set; } = string.Empty;
        public List<PlanStep> Steps { get; } = new();
        // True when the steps came from the reply text, not from plan_update.
        public bool FromText { get; private set; }
        public bool Approved { get; set; }
        public int Version { get; private set; }

        public bool IsEmpty => Steps.Count == 0;
        public int DoneCount => Steps.Count(s => s.State is PlanStepState.Done or PlanStepState.Skipped);

        public PlanStatus Status =>
            Steps.Count > 0 && Steps.All(s => s.State is PlanStepState.Done or PlanStepState.Skipped) ? PlanStatus.Finished
            : Approved ? PlanStatus.Running : PlanStatus.Draft;

        public static bool IsUpdate(string toolName) => Conversation.ShortToolName(toolName) == ToolName;

        // The arguments of a plan_update call: { "title"?, "steps": [ { "text", "state"? } ] }. Throws a message for the
        // agent when they don't fit.
        public static (string Title, List<PlanStep> Steps) ParseUpdate(JsonObject? arguments)
        {
            if (arguments?["steps"] is not JsonArray items)
                throw new MCPException("steps must be an array of { text, state }.");
            if (items.Count > MaxSteps)
                throw new MCPException($"A plan has at most {MaxSteps} steps.");
            List<PlanStep> steps = new();
            for (int i = 0; i < items.Count; i++)
            {
                JsonNode? item = items[i];
                string? text = item is JsonObject o ? JSONRPC.Text(o["text"]) : JSONRPC.Text(item);
                if (string.IsNullOrWhiteSpace(text))
                    throw new MCPException($"Step {i + 1} has no text.");
                string? state = item is JsonObject withState ? JSONRPC.Text(withState["state"]) : null;
                if (!TryState(state, out PlanStepState parsed))
                    throw new MCPException($"Step {i + 1} has the state \"{state}\". Use pending, running, done or skipped.");
                steps.Add(new PlanStep(Cut(OneLine(text), MaxStepText), parsed));
            }
            if (steps.Count == 0)
                throw new MCPException("A plan needs at least one step.");
            string title = Cut(OneLine(JSONRPC.Text(arguments["title"]) ?? string.Empty), MaxTitle);
            return (title, steps);
        }

        // Takes the steps of a plan_update call. False when its arguments don't fit (the call itself failed then).
        public bool ApplyUpdate(string input)
        {
            (string Title, List<PlanStep> Steps) update;
            try
            {
                update = ParseUpdate(JsonNode.Parse(input.Length > 0 ? input : "{}") as JsonObject);
            }
            catch (Exception e) when (e is JsonException or MCPException)
            {
                return false;
            }
            if (update.Title.Length > 0 || Steps.Count == 0)
                Title = update.Title;
            Set(update.Steps, false);
            return true;
        }

        // The top-level numbered list of a reply ("1. ...", "2) ..."), when the agent didn't call plan_update. False when the
        // text has fewer than two such items.
        public bool ApplyText(string text)
        {
            List<PlanStep> steps = StepsOf(text);
            if (steps.Count < 2)
                return false;
            Title = string.Empty;
            Set(steps, true);
            return true;
        }

        public static List<PlanStep> StepsOf(string text)
        {
            List<PlanStep> steps = new();
            bool inCode = false;
            int expected = 1;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    inCode = !inCode;
                    continue;
                }
                if (inCode)
                    continue;
                Match match = NumberedLine().Match(line);
                if (!match.Success || int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) != expected)
                    continue;
                string step = StripMarkup(match.Groups[2].Value);
                if (step.Length == 0)
                    continue;
                steps.Add(new PlanStep(Cut(step, MaxStepText), PlanStepState.Pending));
                expected++;
                if (steps.Count == MaxSteps)
                    break;
            }
            return steps;
        }

        public void Clear()
        {
            if (Steps.Count == 0 && Title.Length == 0 && !Approved)
                return;
            Steps.Clear();
            Title = string.Empty;
            FromText = false;
            Approved = false;
            Version++;
        }

        // Steps not finished when a run ends early (stopped or failed) go back to pending.
        public void ResetRunning()
        {
            bool changed = false;
            for (int i = 0; i < Steps.Count; i++)
                if (Steps[i].State == PlanStepState.Running)
                {
                    Steps[i] = Steps[i] with { State = PlanStepState.Pending };
                    changed = true;
                }
            if (changed)
                Version++;
        }

        public void Touch() => Version++;

        public JsonObject? ToJSON()
        {
            if (Steps.Count == 0)
                return null;
            JsonArray steps = new();
            foreach (PlanStep step in Steps)
                steps.Add(new JsonObject { ["text"] = step.Text, ["state"] = StateName(step.State) });
            JsonObject root = new() { ["steps"] = steps };
            if (Title.Length > 0)
                root["title"] = Title;
            if (FromText)
                root["fromText"] = true;
            if (Approved)
                root["approved"] = true;
            return root;
        }

        public static AgentPlan FromJSON(JsonObject? root)
        {
            AgentPlan plan = new();
            if (root?["steps"] is not JsonArray steps)
                return plan;
            foreach (JsonObject item in steps.OfType<JsonObject>())
                if (JSONRPC.Text(item["text"]) is { Length: > 0 } text)
                    plan.Steps.Add(new PlanStep(Cut(text, MaxStepText), TryState(JSONRPC.Text(item["state"]), out PlanStepState state) ? state : PlanStepState.Pending));
            plan.Title = JSONRPC.Text(root["title"]) ?? string.Empty;
            plan.FromText = root["fromText"] is JsonValue fromText && fromText.TryGetValue(out bool b) && b;
            plan.Approved = root["approved"] is JsonValue approved && approved.TryGetValue(out bool a) && a;
            return plan;
        }

        public static string StateName(PlanStepState state) => state.ToString().ToLowerInvariant();

        private void Set(List<PlanStep> steps, bool fromText)
        {
            Steps.Clear();
            Steps.AddRange(steps);
            FromText = fromText;
            Version++;
        }

        private static bool TryState(string? text, out PlanStepState state)
        {
            state = PlanStepState.Pending;
            switch (text?.Trim().ToLowerInvariant())
            {
                case null or "" or "pending" or "todo":
                    return true;
                case "running" or "in_progress" or "in progress" or "active":
                    state = PlanStepState.Running;
                    return true;
                case "done" or "completed" or "complete":
                    state = PlanStepState.Done;
                    return true;
                case "skipped" or "skip":
                    state = PlanStepState.Skipped;
                    return true;
                default:
                    return false;
            }
        }

        private static string StripMarkup(string text)
        {
            text = text.Trim();
            if (text.StartsWith("**", StringComparison.Ordinal))
            {
                int end = text.IndexOf("**", 2, StringComparison.Ordinal);
                if (end > 2)
                {
                    string head = text[2..end].Trim().TrimEnd(':');
                    string rest = text[(end + 2)..].Trim().TrimStart(':', '-', ' ').Trim();
                    text = rest.Length == 0 ? head : $"{head}: {rest}";
                }
            }
            return text;
        }

        private static string OneLine(string text) => string.Join(' ', text.Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();

        private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 3)] + "...";

        [GeneratedRegex(@"^\s{0,3}(\d{1,2})[.)]\s+(.+)$")]
        private static partial Regex NumberedLine();
    }
}
