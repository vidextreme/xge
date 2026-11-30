// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // job_status.
    internal static class JobCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("job_status",
                "The state and result of a script build, or of a call that had to wait for the user's approval. Wait a few seconds between checks.",
                CommandKind.Read, MCPTool.Arguments(
                    ("job", "integer", "The job number the call returned."),
                    ("cancel", "boolean", "Withdraw the call while it still waits, or stop the build (default false).")),
                arguments => Status(host, arguments)));
        }

        private static JsonNode Status(CommandHost host, MCPArguments arguments)
        {
            long id = arguments.Integer("job", 0);
            if (arguments.Caller is { } owner && ScriptCommands.Status(owner, id, arguments.Flag("cancel")) is { } build)
                return build;
            if (arguments.Caller is not { } caller || host.Job(caller, id) is not { } call)
                throw new MCPException($"There is no job {id}.");
            if (arguments.Flag("cancel"))
                host.Withdraw(call);
            JsonObject result = new() { ["job"] = id, ["tool"] = call.Tool.Name, ["state"] = call.State.ToString() };
            if (CommandHost.OutcomeOf(call) is { } outcome)
            {
                result["failed"] = outcome.IsError;
                result["result"] = outcome.Text;
            }
            return result;
        }
    }
}
