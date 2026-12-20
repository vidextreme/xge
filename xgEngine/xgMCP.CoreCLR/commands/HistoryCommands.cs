// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // history_get and history_edit: the editor's undo history.
    internal static class HistoryCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("history_get",
                "The editor's undo history, newest first: the user's actions and those of commands. Entries that aren't applied were undone and can be redone. Opening another scene clears it.",
                CommandKind.Read, MCPTool.Arguments(
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many entries at most (default 30, up to 200).")),
                List));
            host.Add(new MCPTool("history_edit",
                "Undoes or redoes actions in the editor, the user's too. undo reverses the entry and every one after it; redo repeats up to and including the entry. Saved, created, renamed and deleted assets aren't undone. Actor ids can change; sceneIds stay.",
                CommandKind.SceneEdit, MCPTool.Arguments(
                    ("action", "string", "undo or redo."),
                    ("entry", "integer", "The entry's id from history_get.")),
                Run) { Preview = Preview });
        }

        private static UndoSystem History => Subsystem.Get<UndoSystem>() ?? throw new MCPException("This editor has no undo history.");

        private static JsonNode List(MCPArguments arguments)
        {
            UndoSystem undo = History;
            undo.Sync();
            List<JsonNode> rows = new();
            for (int i = undo.Entries.Count - 1; i >= 0; i--)
            {
                UndoEntry entry = undo.Entries[i];
                rows.Add(new JsonObject
                {
                    ["id"] = entry.Id,
                    ["label"] = entry.Label,
                    ["scope"] = entry.Scope.Display,
                    ["time"] = entry.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    ["applied"] = i < undo.Cursor,
                });
            }
            return MCPPage.Of("entries", rows, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 30, 1, 200));
        }

        private static string Preview(MCPArguments arguments)
        {
            SceneFileCommands.RequireEditing();
            History.Sync();
            (bool redo, List<UndoEntry> entries, _) = Plan(arguments);
            StringBuilder text = new();
            text.Append(redo ? "Redo " : "Undo ").Append(entries.Count).AppendLine(entries.Count == 1 ? " action:" : " actions:");
            foreach (UndoEntry entry in entries)
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{entry.Label} ({entry.Scope.Display}, {entry.Time:HH:mm:ss})"));
            return text.ToString();
        }

        // The entries in the order they are undone or redone, and the cursor after it.
        private static (bool Redo, List<UndoEntry> Entries, int Cursor) Plan(MCPArguments arguments)
        {
            string action = arguments.Text("action") ?? string.Empty;
            if (action is not ("undo" or "redo"))
                throw new MCPException("Unknown action. Expected: undo or redo.");
            if (arguments.Node("entry") is null)
                throw new MCPException("entry is missing. Use the id from history_get.");
            UndoSystem undo = History;
            long id = arguments.Integer("entry", 0);
            int index = undo.Entries.ToList().FindIndex(e => e.Id == id);
            if (index < 0)
                throw new MCPException($"There is no entry {id}. It may have been replaced by a newer action; see history_get.");
            bool applied = index < undo.Cursor;
            if (action == "undo")
                return applied ? (false, undo.Entries.Skip(index).Take(undo.Cursor - index).Reverse().ToList(), index)
                    : throw new MCPException($"Entry {id} is already undone.");
            return applied ? throw new MCPException($"Entry {id} is already applied.")
                : (true, undo.Entries.Skip(undo.Cursor).Take(index + 1 - undo.Cursor).ToList(), index + 1);
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            string now = Preview(arguments);
            if (arguments.Approved is string approved && approved != now)
                throw new MCPException("The history changed after this was approved, so nothing was done. See history_get and ask again.");
            (bool redo, List<UndoEntry> entries, int cursor) = Plan(arguments);
            List<string> labels = entries.Select(e => e.Label).ToList();
            UndoSystem undo = History;
            if (!undo.JumpTo(cursor) || undo.Cursor != cursor)
                throw new MCPException("The history couldn't be changed. See console_read.");
            return new JsonObject
            {
                [redo ? "redone" : "undone"] = new JsonArray(labels.Select(l => (JsonNode)l).ToArray()),
                ["next"] = cursor > 0 ? undo.Entries[cursor - 1].Id : null,
                ["note"] = "Actor ids may have changed. Use sceneIds or scene_get.",
            };
        }
    }
}
