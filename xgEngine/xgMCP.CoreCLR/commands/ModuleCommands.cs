// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using xg;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // hsm_edit and message_send.
    internal static unsafe partial class ModuleCommands
    {
        private const int MaxPayload = 256 * 1024;
        private const int MaxReplies = 20;
        private const int MaxReplyText = 2000;

        // Files this module added, by module id: a DLL has one set of static state, so it can't be loaded twice.
        private static readonly Dictionary<string, string> _added = new(StringComparer.Ordinal);
        private static List<(string Type, string Payload)>? _replies;

        public static void Register(CommandHost host)
        {
            _added.Clear();
            host.Add(new MCPTool("hsm_edit",
                "Changes the script module tree (HSM). The modules the server runs in and game.project are refused. Added and changed modules last until the editor closes.",
                CommandKind.ModuleChange, MCPTool.Arguments(
                    ("action", "string",
                        "pause, resume: stops or continues the updates of a module and everything below it. " +
                        "step: runs a paused module for one frame of 1/60 s. " +
                        "add: loads a module DLL from gameroot/bin. Managed modules have .CoreCLR. in their file name. " +
                        "remove: shuts a module down with everything below it."),
                    ("module", "string", "The module's id; for add, the new id."),
                    ("file", "string", "add: the DLL's file name."),
                    ("parent", "string", "add: the parent's id (default game.kernel)."),
                    ("confirm", "boolean", "remove: must be true.")),
                MCPWork (arguments) => new Change(arguments)) { Preview = Preview });
            host.Add(new MCPTool("message_send",
                "Sends a message to script modules and returns what they sent back to this module while they handled it. Paused modules receive messages too. Generated project scripts ignore messages.",
                CommandKind.ModuleChange, MCPTool.Arguments(
                    ("type", "string", "The message's type name."),
                    ("payload", "object", "The payload, sent as JSON (default {})."),
                    ("route", "string", "direct, children (the module and everything below it), parents, siblings or all (default direct)."),
                    ("module", "string", "The module the route starts from. Not for all.")),
                Send) { Preview = PreviewSend });
        }

        public static ModuleTree Tree() => new(EngineCommands.Rows(), EngineCommands.Rows().First(r => r.Number == Commands.ModuleID).Id);

        // A message for this module.
        public static void Received(string type, string payload)
        {
            if (_replies is { Count: < MaxReplies } replies)
                replies.Add((type, payload));
        }

        private static string Preview(MCPArguments arguments)
        {
            ModuleTree tree = Tree();
            string? id = arguments.Text("module");
            switch (arguments.Text("action"))
            {
                case "pause":
                    ModuleRow running = tree.Changeable(id);
                    if (running.Paused)
                        throw new MCPException($"{id} is already paused.");
                    return $"Pause {Names(tree, running)}.";
                case "resume":
                case "step":
                    ModuleRow paused = tree.Changeable(id);
                    if (!paused.Paused)
                        throw new MCPException($"{id} isn't paused.");
                    return arguments.Text("action") == "step" ? $"Run {Names(tree, paused)} for one frame." : $"Resume {Names(tree, paused)}.";
                case "add":
                    ModuleRow parent = tree.ParentFor(id ?? throw new MCPException("module is missing."), arguments.Text("parent"));
                    string file = ModuleTree.FileName(arguments.Text("file"));
                    if (!File.Exists(Path.Combine(AppFolder(), file)))
                        throw new MCPException($"There is no {file} in gameroot/bin.");
                    if (_added.FirstOrDefault(a => tree.Find(a.Key) is not null && a.Value.Equals(file, StringComparison.OrdinalIgnoreCase)).Key is { } other)
                        throw new MCPException($"{file} is already loaded as {other}.");
                    RefuseInPlay();
                    return $"Load {file} as the module {id} below {parent.Id}. Its code runs in the editor.";
                case "remove":
                    ModuleRow removed = tree.Changeable(id);
                    if (!arguments.Flag("confirm"))
                        throw new MCPException($"This removes {Names(tree, removed)}. Call again with confirm true.");
                    RefuseInPlay();
                    return $"Remove {Names(tree, removed)}.";
                default:
                    throw new MCPException("Unknown action. Expected: pause, resume, step, add or remove.");
            }
        }

        private static void RefuseInPlay()
        {
            if (PlayMode.IsActive)
                throw new MCPException("Modules can't be added or removed during play.");
        }

        private static string Names(ModuleTree tree, ModuleRow row) => string.Join(", ", tree.Subtree(row.Id).Select(r => r.Id));

        private static string AppFolder() => Path.GetDirectoryName(Environment.ProcessPath)!;

        // Adding and removing happens between frames, so the answer comes after it.
        private sealed class Change : MCPWork
        {
            private readonly MCPArguments _arguments;
            private CallResult? _result;
            private Exception? _failure;
            private bool _disposed;

            public Change(MCPArguments arguments)
            {
                _arguments = arguments;
                Preview(arguments);
                string id = arguments.Text("module")!;
                switch (arguments.Text("action"))
                {
                    case "pause":
                        Finish(ScriptRuntime.SetModulePaused(id, true), id, "paused");
                        break;
                    case "resume":
                        Finish(ScriptRuntime.SetModulePaused(id, false), id, "resumed");
                        break;
                    case "step":
                        Finish(ScriptRuntime.StepModule(id), id, "stepped");
                        break;
                    default:
                        ScriptRuntime.RunBetweenFrames(Run);
                        break;
                }
            }

            public override CallResult? Poll() => _failure is { } failure ? throw failure : _result;

            public override void Dispose() => _disposed = true;

            private void Run()
            {
                if (_disposed)
                    return;
                try
                {
                    Preview(_arguments);
                    string id = _arguments.Text("module")!;
                    if (_arguments.Text("action") == "add")
                        Add(id);
                    else
                        Remove(id);
                }
                catch (Exception e)
                {
                    _failure = e;
                }
            }

            private void Add(string id)
            {
                string file = ModuleTree.FileName(_arguments.Text("file"));
                ModuleRow parent = Tree().ParentFor(id, _arguments.Text("parent"));
                EditorLog.Drain();
                long before = EditorLog.Entries.Count > 0 ? EditorLog.Entries[^1].Sequence : 0;
                bool loaded = XG_MCPAddModule(Commands.Engine, id, file, parent.Id) != 0;
                EditorLog.Drain();
                if (!loaded)
                {
                    string[] errors = EditorLog.Entries.Where(e => e.Sequence > before && e.Type is MessageType.Error or MessageType.Critical)
                        .TakeLast(5).Select(e => e.Message).ToArray();
                    throw new MCPException($"{file} couldn't be loaded as {id}. {string.Join(" ", errors)}".TrimEnd());
                }
                _added[id] = file;
                Finish(true, id, "added");
            }

            private void Remove(string id)
            {
                string[] gone = Tree().Subtree(id).Select(r => r.Id).ToArray();
                if (!ScriptRuntime.RemoveScriptModule(id))
                    throw new MCPException($"{id} couldn't be removed.");
                foreach (string one in gone)
                    _added.Remove(one);
                JsonObject result = new() { ["removed"] = new JsonArray(gone.Select(g => (JsonNode)g).ToArray()) };
                _result = new CallResult(false, result.ToJsonString(JSONRPC.Compact));
            }

            private void Finish(bool done, string id, string what) => _result = done
                ? new CallResult(false, new JsonObject { ["module"] = id, ["done"] = what }.ToJsonString(JSONRPC.Compact))
                : throw new MCPException($"{id} couldn't be {what}.");
        }

        private static (string Type, string Payload, List<ModuleRow> To) Message(MCPArguments arguments)
        {
            string type = arguments.Text("type") ?? throw new MCPException("type is missing.");
            if (type.Length > 128 || type.Any(char.IsControl))
                throw new MCPException("type must be at most 128 printable characters.");
            if (ScriptRuntime.PayloadMode != PayloadMode.JSON)
                throw new MCPException("The engine runs with binary payloads, so JSON can't be sent.");
            string payload = (arguments.Node("payload") ?? new JsonObject()).ToJsonString(JSONRPC.Compact);
            if (Encoding.UTF8.GetByteCount(payload) > MaxPayload)
                throw new MCPException($"The payload is larger than the limit of {MaxPayload} bytes.");
            string route = arguments.Text("route") ?? "direct";
            string? module = arguments.Text("module");
            List<ModuleRow> to = Tree().Recipients(route, module);
            if (to.Count == 0)
                throw new MCPException("The route has no module that can receive the message.");
            return (type, payload, to);
        }

        private static string PreviewSend(MCPArguments arguments)
        {
            (string type, string payload, List<ModuleRow> to) = Message(arguments);
            return $"Send {type} to {string.Join(", ", to.Select(r => r.Id))}:\n{(payload.Length > 2000 ? payload[..2000] + "..." : payload)}";
        }

        private static JsonNode Send(MCPArguments arguments)
        {
            (string type, string payload, List<ModuleRow> to) = Message(arguments);
            byte[] name = Encoding.UTF8.GetBytes(type + "\0");
            byte[] data = Encoding.UTF8.GetBytes(payload + "\0");
            uint[] ids = to.Select(r => r.Number).ToArray();
            uint delivered;
            _replies = new List<(string, string)>();
            List<(string Type, string Payload)> replies = _replies;
            try
            {
                fixed (byte* n = name, p = data)
                fixed (uint* i = ids)
                    delivered = XG_MCPSendMessage(Commands.Engine, Commands.ModuleID, n, p, data.Length - 1, i, (uint)ids.Length);
            }
            finally
            {
                _replies = null;
            }
            JsonObject result = new()
            {
                ["sent"] = type,
                ["to"] = new JsonArray(to.Select(r => (JsonNode)r.Id).ToArray()),
                ["delivered"] = delivered,
            };
            if (replies.Count > 0)
                result["replies"] = new JsonArray(replies.Select(r => (JsonNode)new JsonObject
                {
                    ["type"] = Cut(r.Type),
                    ["payload"] = Cut(r.Payload),
                }).ToArray());
            return result;
        }

        private static string Cut(string text) => text.Length > MaxReplyText ? text[..MaxReplyText] + "..." : text;

        [LibraryImport("xgMCP.Native", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int XG_MCPAddModule(nint engine, string id, string path, string parent);

        [LibraryImport("xgMCP.Native")]
        private static partial uint XG_MCPSendMessage(nint engine, uint sourceID, byte* type, byte* payload, int size, uint* recipients, uint count);
    }
}
