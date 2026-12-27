// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // ui_get and ui_input: the game's UI as it is now, and input for it.
    internal static class UIRunCommands
    {
        private static readonly string[] _actions = ["press", "focus", "scroll", "text", "submit", "back", "up", "down", "left", "right", "next", "previous"];

        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("ui_get",
                "The UI of the running game (outside play mode: as the Game view shows it, with preview values). Without document: the open UI Documents, topmost first, with the device used last, the focus and what the pointer is over. With document: its elements with their place in UI pixels, states, texts and values.",
                CommandKind.Read, MCPTool.Arguments(
                    ("document", "string", "The id of an open document, or the .xui it shows."),
                    ("filter", "string", "With document: only elements whose path or type contains this text."),
                    ("at", "array", "With document: the element at this point in UI pixels, [x, y]."),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many elements at most (default 200, up to 500).")),
                Get));
            host.Add(new MCPTool("ui_input",
                "Sends input to an open UI Document in play mode, as the player would. press moves the pointer to the element and clicks it, and says when something covers it. The game reacts in its next frame: look with ui_get afterwards.",
                CommandKind.RunTool, MCPTool.Arguments(
                    ("document", "string", "The id of an open document, or the .xui it shows (default the topmost)."),
                    ("action", "string", string.Join(", ", _actions) + "."),
                    ("element", "string", "Its id or name. Needed for press and scroll; the others give it the focus first."),
                    ("to", "array", "scroll: how far it is scrolled then, in UI pixels, [x, y]."),
                    ("text", "string", "text: what to type.")),
                Send) { Preview = Preview });
        }

        private static (uint Id, string Name) Document(string? key)
        {
            JsonArray open = UIScripts.Documents();
            if (open.Count == 0)
                throw new MCPException("No UI Document is open.");
            if (key is null)
                return (open[0]!["id"]!.GetValue<uint>(), NameOf(open[0]!));
            string guid = uint.TryParse(key, out uint id) ? string.Empty : SceneEditCommands.AssetGuid(key).Guid;
            JsonNode[] found = open.Where(d => guid.Length > 0 ? SameGuid(d!["asset"]!.GetValue<string>(), guid) : d!["id"]!.GetValue<uint>() == id).Select(d => d!).ToArray();
            return found.Length switch
            {
                1 => (found[0]["id"]!.GetValue<uint>(), NameOf(found[0])),
                0 => throw new MCPException($"{SceneEditCommands.Plain(key, "document")} isn't open. Open: {string.Join(", ", open.Select(d => $"{d!["id"]} ({NameOf(d)})"))}."),
                _ => throw new MCPException($"{found.Length} open documents show it. Use an id: {string.Join(", ", found.Select(d => d["id"]))}."),
            };
        }

        private static bool SameGuid(string a, string b) => ResourceID.TryParse(a, out ResourceID left) && ResourceID.TryParse(b, out ResourceID right) && left.File.Equals(right.File);

        private static string NameOf(JsonNode document)
        {
            string guid = document["asset"]!.GetValue<string>();
            return ProjectService.Assets?.PathOf(ResourceID.TryParse(guid, out ResourceID id) ? id.File.ToString() : guid) ?? "made by code";
        }

        private static JsonNode Get(MCPArguments arguments)
        {
            if (arguments.Text("document") is not string key)
            {
                JsonObject result = UIScripts.Status();
                result["play"] = PlayMode.State.ToString();
                result["timeScale"] = JSONNumber.Write(Time.Scale);
                JsonArray open = UIScripts.Documents();
                foreach (JsonNode? document in open)
                    document!["asset"] = NameOf(document);
                result["open"] = open;
                return result;
            }
            (uint id, string name) = Document(key);
            if (arguments.Node("at") is JsonArray at)
            {
                if (at.Count != 2)
                    throw SceneEditCommands.Wrong("at", "[x, y]");
                string element = UIScripts.ElementAt(id, (float)SceneEditCommands.Finite(at[0], "at"), (float)SceneEditCommands.Finite(at[1], "at"));
                return new JsonObject { ["document"] = id, ["element"] = element.Length > 0 ? element : null };
            }
            string filter = arguments.Text("filter") ?? string.Empty;
            JsonArray all = JsonNode.Parse(UIScripts.Elements(id) ?? throw new MCPException("The document was just closed."))!.AsArray();
            List<JsonNode> elements = all.Select(e => e!).Where(e => filter.Length == 0 || e["path"]!.GetValue<string>().Contains(filter, StringComparison.OrdinalIgnoreCase)
                || e["type"]!.GetValue<string>().Equals(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            JsonObject page = MCPPage.Of("elements", elements, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 200, 1, 500));
            page["document"] = id;
            page["asset"] = name;
            return page;
        }

        private static string Preview(MCPArguments arguments)
        {
            string action = arguments.Text("action") ?? string.Empty;
            if (!_actions.Contains(action))
                throw new MCPException($"Unknown action. Expected: {string.Join(", ", _actions)}.");
            if (PlayMode.State != PlayState.Playing)
                throw new MCPException("The game isn't running. Start it with play.");
            if (action == "press" && arguments.Text("element") is null)
                throw new MCPException("press needs an element.");
            if (action == "scroll" && (arguments.Text("element") is null || arguments.Node("to") is not JsonArray { Count: 2 }))
                throw new MCPException("scroll needs an element and to: [x, y].");
            if (action == "text" && JSONRPC.Text(arguments.Node("text")) is null)
                throw new MCPException("text needs a text.");
            string name = Document(arguments.Text("document")).Name;
            string element = arguments.Text("element") is string target ? " " + SceneEditCommands.Plain(target, "element") : string.Empty;
            return action == "text" ? $"Type {SceneEditCommands.Quote(JSONRPC.Text(arguments.Node("text"))!)} into{(element.Length > 0 ? element : " the focused element")} of {name}." : $"Send {action}{element} to {name}.";
        }

        private static JsonNode Send(MCPArguments arguments)
        {
            Preview(arguments);
            (uint id, string name) = Document(arguments.Text("document"));
            string text = arguments.Text("action") == "scroll" && arguments.Node("to") is JsonArray to
                ? string.Join(',', to.Select(v => ((float)SceneEditCommands.Finite(v, "to")).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                : JSONRPC.Text(arguments.Node("text")) ?? string.Empty;
            string wrong = UIScripts.Send(id, arguments.Text("action")!, arguments.Text("element") ?? string.Empty, text);
            return wrong.Length > 0 ? throw new MCPException(wrong + ".") : new JsonObject { ["sent"] = arguments.Text("action"), ["document"] = id, ["asset"] = name };
        }
    }
}
