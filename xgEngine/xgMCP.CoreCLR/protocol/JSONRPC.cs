// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    // JSON-RPC 2.0 messages (no batches).
    public static class JSONRPC
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;

        public static readonly JsonSerializerOptions Compact = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static JsonObject Result(JsonNode? id, JsonNode result) =>
            new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result };

        public static JsonObject Error(JsonNode? id, int code, string message) =>
            new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

        public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }

    // A failure the client should see as the tool's result (wrong argument, unknown actor). Anything else a handler
    // throws is reported as an internal error and logged.
    public sealed class MCPException : Exception
    {
        public MCPException(string message) : base(message)
        {
        }
    }
}
