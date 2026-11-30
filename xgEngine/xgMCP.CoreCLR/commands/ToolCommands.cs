// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // tool_list and tool_run: the editor's tools, buttons and toggles, the project's own included.
    internal static class ToolCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("tool_list",
                "The editor's tools, buttons and toggles, including those in the project's editor scripts (Assets/**/Editor), with whether they can run for the current selection.",
                CommandKind.Read, MCPTool.Arguments(
                    ("text", "string", "Only entries whose key, label or description contains this text."),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many at most (default 100, up to 500).")),
                List));
            host.Add(new MCPTool("tool_run",
                "Runs a button, sets a toggle or activates a tool by its key. Tools work on the selection: set it with scene_edit first. Takes a checkpoint of the scene. Entries that open a window or dialog are refused.",
                CommandKind.RunTool, MCPTool.Arguments(
                    ("key", "string", "The key from tool_list."),
                    ("on", "boolean", "Toggles: the state to set (default: the other one).")),
                Run) { Preview = Preview });
        }

        private static Tools System() => Subsystem.Get<Tools>() ?? throw new MCPException("The editor has no tools.");

        private static JsonNode List(MCPArguments arguments)
        {
            Selection.Validate();
            string? text = arguments.Text("text");
            List<JsonNode> rows = new();
            foreach (ToolCommand command in System().Commands())
            {
                if (text is not null && !$"{command.Key} {command.Label} {command.Description}".Contains(text, StringComparison.OrdinalIgnoreCase))
                    continue;
                JsonObject row = new()
                {
                    ["key"] = command.Key,
                    ["label"] = command.Label,
                    ["kind"] = command.Kind.ToString().ToLowerInvariant(),
                    ["where"] = $"{command.Category} > {command.Group}",
                    ["usable"] = command.Usability == ToolUsability.Usable,
                };
                if (command.Description.Length > 0)
                    row["description"] = command.Description;
                if (command.On is { } on)
                    row["on"] = on;
                if (command.OpensUI)
                    row["opensUI"] = true;
                rows.Add(row);
            }
            return MCPPage.Of("tools", rows, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 100, 1, 500));
        }

        private static ToolCommand Find(MCPArguments arguments)
        {
            string key = arguments.Text("key") ?? throw new MCPException("key is missing.");
            ToolCommand command = System().Commands().FirstOrDefault(c => c.Key == key) ?? throw new MCPException($"There is no tool {key}. Use tool_list.");
            if (command.OpensUI)
                throw new MCPException($"{command.Label} opens a window or dialog, which can't be answered from here. Use scene_edit or scene_file instead.");
            if (command.Usability != ToolUsability.Usable)
                throw new MCPException($"{command.Label} can't run for the current selection.");
            if (command.Kind != ToolCommandKind.Toggle && arguments.Node("on") is not null)
                throw new MCPException($"{command.Label} isn't a toggle.");
            return command;
        }

        private static string Preview(MCPArguments arguments)
        {
            Selection.Validate();
            ToolCommand command = Find(arguments);
            StringBuilder text = new();
            text.AppendLine(command.Kind switch
            {
                ToolCommandKind.Tool => $"Activate {command.Label}",
                ToolCommandKind.Toggle => $"Turn {command.Label} {(arguments.Flag("on", !(command.On ?? false)) ? "on" : "off")}",
                _ => $"Run {command.Label}",
            });
            text.AppendLine(command.Key);
            if (command.Description.Length > 0)
                text.AppendLine().AppendLine(command.Description);
            if (Selection.Count > 0)
                text.AppendLine().Append("Selected: ").AppendLine(string.Join(", ", Selection.Objects.Take(20).Select(o => o is ActorID a ? ActorTree.GetName(a) : o is AssetRef r ? r.Path : o.ToString())));
            return text.ToString();
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            Selection.Validate();
            ToolCommand command = Find(arguments);
            JsonObject result = new();
            if (!PlayMode.IsActive && SceneManager.Active is { } scene)
                result["checkpoint"] = SceneFileCommands.Checkpoint(scene);
            EditorLog.Drain();
            long before = EditorLog.Entries.Count > 0 ? EditorLog.Entries[^1].Sequence : 0;
            bool? on = arguments.Node("on") is null ? null : arguments.Flag("on");
            if (!System().TryRun(command.Key, on, out string error))
                throw new MCPException($"{command.Label} failed: {error}");
            foreach (EditorScene open in SceneManager.Scenes)
                SceneManager.Touch(open);
            result["ran"] = command.Label;
            if (System().Commands().FirstOrDefault(c => c.Key == command.Key)?.On is { } state)
                result["on"] = state;
            EditorLog.Drain();
            JsonArray log = new(EditorLog.Entries.Where(e => e.Sequence > before).TakeLast(30)
                .Select(e => (JsonNode)$"{e.Type}: {(e.Message.Length > 500 ? e.Message[..500] + "..." : e.Message)}").ToArray());
            if (log.Count > 0)
                result["log"] = log;
            return result;
        }
    }
}
