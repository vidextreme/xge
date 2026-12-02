// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // plan_update. It changes nothing in the editor: the prompt panel reads the plan from its agent's tool calls, so the call
    // only checks the steps and says how many there are.
    internal static class PlanCommands
    {
        public static void Register(CommandHost host)
        {
            JsonObject step = new()
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["text"] = new JsonObject { ["type"] = "string", ["description"] = "What the step does, in one line." },
                    ["state"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("pending", "running", "done", "skipped"),
                        ["description"] = "Default pending.",
                    },
                },
                ["required"] = new JsonArray("text"),
                ["additionalProperties"] = false,
            };
            JsonObject schema = new()
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["title"] = new JsonObject { ["type"] = "string", ["description"] = "A short name for the plan." },
                    ["steps"] = new JsonObject { ["type"] = "array", ["items"] = step, ["description"] = $"Every step, in order (at most {AgentPlan.MaxSteps})." },
                },
                ["required"] = new JsonArray("steps"),
                ["additionalProperties"] = false,
            };
            host.Add(new MCPTool(AgentPlan.ToolName,
                "Shows your plan to the user as steps with their states. Call it when you have a plan, and again whenever a step starts, finishes or is skipped, " +
                "always with the whole list. When the user asked for a plan first, stop after reporting it: edits are refused until the user runs it.",
                CommandKind.Read, schema, Run));
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            (string _, List<PlanStep> steps) = AgentPlan.ParseUpdate(new JsonObject
            {
                ["title"] = arguments.Node("title")?.DeepClone(),
                ["steps"] = arguments.Node("steps")?.DeepClone(),
            });
            return new JsonObject
            {
                ["steps"] = steps.Count,
                ["done"] = steps.Count(s => s.State is PlanStepState.Done or PlanStepState.Skipped),
            };
        }
    }
}
