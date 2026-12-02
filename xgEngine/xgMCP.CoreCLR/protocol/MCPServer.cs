// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    // The MCP methods over a CommandHost: initialize, ping, tools/list and tools/call. Stateless: every message stands
    // on its own.
    public sealed class MCPServer
    {
        public static readonly string[] Versions = ["2025-11-25", "2025-06-18", "2025-03-26"];

        private readonly CommandHost _host;
        private readonly string _version;
        private readonly Func<string> _instructions;

        public MCPServer(CommandHost host, string version, Func<string> instructions)
        {
            _host = host;
            _version = version;
            _instructions = instructions;
        }

        public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(30);

        // The response to one message, or null when it needs none (a notification or a response).
        public async Task<JsonObject?> Handle(MCPCaller caller, string text)
        {
            JsonNode? message;
            try
            {
                message = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return JSONRPC.Error(null, JSONRPC.ParseError, "The message isn't valid JSON.");
            }
            if (message is not JsonObject request || JSONRPC.Text(request["jsonrpc"]) != "2.0")
                return JSONRPC.Error(null, JSONRPC.InvalidRequest, "Expected one JSON-RPC 2.0 message.");
            string? method = JSONRPC.Text(request["method"]);
            bool hasId = request.ContainsKey("id");
            if (method is null)
                return request.ContainsKey("result") || request.ContainsKey("error")
                    ? null
                    : JSONRPC.Error(hasId ? request["id"] : null, JSONRPC.InvalidRequest, "The message has no method.");
            if (!hasId)
                return null;

            JsonNode? id = request["id"];
            JsonObject? parameters = request["params"] as JsonObject;
            try
            {
                return method switch
                {
                    "initialize" => JSONRPC.Result(id, Initialize(caller, parameters)),
                    "ping" => JSONRPC.Result(id, new JsonObject()),
                    "tools/list" => JSONRPC.Result(id, new JsonObject { ["tools"] = new JsonArray(_host.Tools.Select(t => (JsonNode)t.Describe()).ToArray()) }),
                    "tools/call" => await Call(caller, id, parameters).ConfigureAwait(false),
                    _ => JSONRPC.Error(id, JSONRPC.MethodNotFound, $"Unknown method {method}."),
                };
            }
            catch (Exception e)
            {
                _host.Log?.Invoke($"{method} failed: {e}");
                return JSONRPC.Error(id, JSONRPC.InternalError, "The server failed to handle the message.");
            }
        }

        private JsonObject Initialize(MCPCaller caller, JsonObject? parameters)
        {
            if (parameters?["clientInfo"] is JsonObject client)
                caller.Client = Clean($"{JSONRPC.Text(client["name"])} {JSONRPC.Text(client["version"])}");
            string? requested = JSONRPC.Text(parameters?["protocolVersion"]);
            return new JsonObject
            {
                ["protocolVersion"] = requested is not null && Versions.Contains(requested) ? requested : Versions[0],
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                ["serverInfo"] = new JsonObject { ["name"] = "xge", ["version"] = _version },
                ["instructions"] = _instructions(),
            };
        }

        private async Task<JsonObject> Call(MCPCaller caller, JsonNode? id, JsonObject? parameters)
        {
            string? name = JSONRPC.Text(parameters?["name"]);
            if (name is null || _host.Find(name) is not { } tool)
                return JSONRPC.Error(id, JSONRPC.InvalidParams, $"Unknown tool {name}.");
            if (parameters!["arguments"] is not (null or JsonObject))
                return JSONRPC.Error(id, JSONRPC.InvalidParams, "The arguments must be an object.");

            CallResult result;
            try
            {
                MCPCall call = _host.Submit(caller, tool, parameters["arguments"]?.DeepClone() as JsonObject);
                if (await Task.WhenAny(call.Result, Task.Delay(CallTimeout)).ConfigureAwait(false) != call.Result)
                {
                    if (_host.Abandon(call) && !call.Result.IsCompleted)
                        return Content(id, new CallResult(false, new JsonObject
                        {
                            ["job"] = call.Id,
                            ["state"] = "waiting for the user's approval in the editor",
                            ["next"] = "Call job_status with this job to get the result. Don't repeat the call.",
                        }.ToJsonString(JSONRPC.Compact)));
                }
                result = call.Result.IsCompleted
                    ? await call.Result.ConfigureAwait(false)
                    : new CallResult(true, "The editor is still working on this call. It didn't answer in time.");
            }
            catch (MCPException e)
            {
                result = new CallResult(true, e.Message);
            }
            return Content(id, result);
        }

        private static JsonObject Content(JsonNode? id, CallResult result) => JSONRPC.Result(id, new JsonObject
            {
                ["content"] = Blocks(result),
                ["isError"] = result.IsError,
            });

        private static JsonArray Blocks(CallResult result)
        {
            JsonArray blocks = new(new JsonObject { ["type"] = "text", ["text"] = result.Text });
            if (result.Image is { } image)
                blocks.Add((JsonNode)new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(image), ["mimeType"] = "image/png" });
            return blocks;
        }

        private static string Clean(string text)
        {
            string printable = new(text.Where(c => !char.IsControl(c)).Take(80).ToArray());
            return printable.Trim();
        }
    }
}
