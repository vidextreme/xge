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
                "The UI of the running game (outside play mode: as the Game view shows it, with preview values). Without document: the open UI Documents, topmost first, with their space (Screen, World in the scene, Texture in a render texture), the device used last, the focus and what the pointer is over. With document: its elements with their place in UI pixels, states, texts and values.",
                CommandKind.Read, MCPTool.Arguments(
                    ("document", "string", "The id of an open document, or the .xui it shows."),
                    ("ray", "object", "World and Texture documents: {origin: [x, y, z], direction: [x, y, z], maxDistance?} in the scene, or {screen: [x, y]} from 0 to 1 through the main camera. Answers what it meets there."),
                    ("settings", "boolean", "The project's UI settings instead: default theme, reference size and the fallback fonts, tried in order for letters a text's own font lacks."),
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
                    ("ray", "object", "World and Texture documents: {origin: [x, y, z], direction: [x, y, z], maxDistance?} in the scene, or {screen: [x, y]} from 0 to 1 through the main camera. press: clicks what it meets, in place of element; says when it is too far or something solid is before it."),
                    ("to", "array", "scroll: how far it is scrolled then, in UI pixels, [x, y]."),
                    ("text", "string", "text: what to type.")),
                Send) { Preview = Preview });
            host.Add(new MCPTool("ui_settings_edit",
                "Changes the project's UI settings (ProjectSettings/UI.json, shared with the team). Arabic, Hebrew, Thai, Hindi and other scripts need a font that has their letters among fallbackFonts; mirrored pages also need rightToLeft on the document. Only what is given changes.",
                CommandKind.AssetEdit, MCPTool.Arguments(
                    ("theme", "string", "The UI Theme (.xut) of documents without one; empty for the engine's own look."),
                    ("reference", "array", "The screen size documents are made for, [width, height], at least 320 x 200."),
                    ("fallbackFonts", "array", "Fonts (.ttf) in the order they are tried, up to 6. Replaces the list.")),
                EditSettings) { Preview = arguments => ChangeSettings(arguments).Text });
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

        private static float[] Point(JsonNode? node, string key, int count) => node is JsonArray array && array.Count == count
            ? array.Select(v => (float)SceneEditCommands.Finite(v, key)).ToArray() : throw SceneEditCommands.Wrong(key, count == 2 ? "[x, y]" : "[x, y, z]");

        // What the ray of a call meets, or null without one.
        private static JsonObject? Ray(MCPArguments arguments)
        {
            if (arguments.Node("ray") is not { } node)
                return null;
            if (node is not JsonObject ray || ray.Any(p => p.Key is not ("origin" or "direction" or "maxDistance" or "screen")))
                throw SceneEditCommands.Wrong("ray", "{origin, direction, maxDistance?} or {screen: [x, y]}");
            float reach = ray["maxDistance"] is { } far ? (float)SceneEditCommands.Finite(far, "maxDistance") : 0.0f;
            if (ray["screen"] is { } screen)
                return UIScripts.Raycast([.. Point(screen, "screen", 2), 0.0f], new float[3], reach) ?? new JsonObject { ["document"] = null };
            float[] direction = Point(ray["direction"], "direction", 3);
            if (direction.All(v => v == 0.0f))
                throw new MCPException("direction can't be zero.");
            return UIScripts.Raycast(Point(ray["origin"], "origin", 3), direction, reach) ?? new JsonObject { ["document"] = null };
        }

        private static UIProjectSettings LoadSettings() => UIProjectSettings.Load(ProjectService.Current?.Root ?? throw new MCPException("No project is open."));

        private static string AssetName(string guid) => guid.Length == 0 ? "none" : ProjectService.Assets?.PathOf(ResourceID.TryParse(guid, out ResourceID id) ? id.File.ToString() : guid) ?? guid + " (missing)";

        private static JsonObject Settings(UIProjectSettings settings) => new()
        {
            ["theme"] = settings.Theme.Length > 0 ? AssetName(settings.Theme) : null,
            ["reference"] = new JsonArray(settings.ReferenceWidth, settings.ReferenceHeight),
            ["fallbackFonts"] = new JsonArray(settings.FallbackFonts.Select(f => (JsonNode)AssetName(f)).ToArray()),
        };

        private static (UIProjectSettings Settings, string Text) ChangeSettings(MCPArguments arguments)
        {
            if (PlayMode.IsActive)
                throw new MCPException("The editor is in play mode. Settings can only be changed after it stops.");
            UIProjectSettings old = LoadSettings(), now = old;
            if (arguments.Node("theme") is { } theme)
            {
                string guid = string.Empty;
                if (!SceneEditCommands.IsEmpty(theme))
                {
                    (string path, guid) = SceneEditCommands.AssetGuid(JSONRPC.Text(theme) ?? throw SceneEditCommands.Wrong("theme", "a UI Theme (.xut)"));
                    if (!UIAssetFiles.IsTheme(path))
                        throw new MCPException($"{path} isn't a UI Theme (.xut).");
                }
                now = now with { Theme = guid };
            }
            if (arguments.Node("reference") is { } reference)
            {
                if (reference is not JsonArray { Count: 2 } size)
                    throw SceneEditCommands.Wrong("reference", "[width, height]");
                now = now with { ReferenceWidth = SceneEditCommands.Whole(size[0]!, "reference width", 320, 16384), ReferenceHeight = SceneEditCommands.Whole(size[1]!, "reference height", 200, 16384) };
            }
            if (arguments.Node("fallbackFonts") is { } fonts)
            {
                if (fonts is not JsonArray list || list.Count > UIProjectSettings.MaxFonts)
                    throw SceneEditCommands.Wrong("fallbackFonts", $"a list of up to {UIProjectSettings.MaxFonts} fonts (.ttf)");
                List<string> guids = new();
                foreach (JsonNode? item in list)
                {
                    (string path, string guid) = SceneEditCommands.AssetGuid(JSONRPC.Text(item) ?? throw SceneEditCommands.Wrong("fallbackFonts", "fonts (.ttf)"));
                    if (!FontAssets.IsFont(path))
                        throw new MCPException($"{path} isn't a font (.ttf).");
                    if (guids.Contains(guid))
                        throw new MCPException($"{path} is in the list twice.");
                    guids.Add(guid);
                }
                now = now with { FallbackFonts = guids.ToArray() };
            }
            List<string> lines = new() { "UI settings of the project:" };
            void Changed(string name, string before, string after)
            {
                if (before != after)
                    lines.Add($"{name}: {before} to {after}");
            }
            string Fonts(UIProjectSettings settings) => settings.FallbackFonts.Length == 0 ? "none" : string.Join(", ", settings.FallbackFonts.Select(AssetName));
            Changed("theme", AssetName(old.Theme), AssetName(now.Theme));
            Changed("reference", $"{old.ReferenceWidth} x {old.ReferenceHeight}", $"{now.ReferenceWidth} x {now.ReferenceHeight}");
            Changed("fallbackFonts", Fonts(old), Fonts(now));
            return lines.Count > 1 ? (now, string.Join('\n', lines)) : throw new MCPException("nothing to change. ui_get with settings shows the values.");
        }

        private static JsonNode EditSettings(MCPArguments arguments)
        {
            UIProjectSettings now = ChangeSettings(arguments).Settings;
            try
            {
                UIProjectSettings.Save(ProjectService.Current!.Root, arguments.Node("theme") is null ? null : now.Theme, arguments.Node("reference") is null ? null : now.ReferenceWidth,
                    arguments.Node("reference") is null ? null : now.ReferenceHeight, arguments.Node("fallbackFonts") is null ? null : now.FallbackFonts);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new MCPException($"ProjectSettings/UI.json couldn't be written: {e.Message}");
            }
            return Settings(LoadSettings());
        }

        private static JsonNode Get(MCPArguments arguments)
        {
            if (arguments.Flag("settings"))
                return Settings(LoadSettings());
            if (Ray(arguments) is { } met)
            {
                if (met["document"] is { } open)
                    met["asset"] = NameOf(UIScripts.Documents().First(d => d!["id"]!.GetValue<uint>() == open.GetValue<uint>())!);
                return met;
            }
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
            if (arguments.Node("ray") is not null)
                return action == "press" ? "Press what the ray meets." : throw new MCPException("ray goes with press.");
            if (action == "press" && arguments.Text("element") is null)
                throw new MCPException("press needs an element or a ray.");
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
            if (Ray(arguments) is { } met)
            {
                if (met["document"] is not { } open)
                    throw new MCPException("The ray meets no document.");
                if (met["blockedBy"] is { } blocker)
                    throw new MCPException($"{blocker} is before the document.");
                if (met["tooFar"] is not null)
                    throw new MCPException("The document is farther away than its Max Distance.");
                string problem = UIScripts.Click(open.GetValue<uint>(), met["position"]![0]!.GetValue<float>(), met["position"]![1]!.GetValue<float>());
                return problem.Length > 0 ? throw new MCPException(problem + ".") : new JsonObject { ["sent"] = "press", ["document"] = open.DeepClone(), ["element"] = met["path"]?.DeepClone() };
            }
            (uint id, string name) = Document(arguments.Text("document"));
            string text = arguments.Text("action") == "scroll" && arguments.Node("to") is JsonArray to
                ? string.Join(',', to.Select(v => ((float)SceneEditCommands.Finite(v, "to")).ToString(System.Globalization.CultureInfo.InvariantCulture)))
                : JSONRPC.Text(arguments.Node("text")) ?? string.Empty;
            string wrong = UIScripts.Send(id, arguments.Text("action")!, arguments.Text("element") ?? string.Empty, text);
            return wrong.Length > 0 ? throw new MCPException(wrong + ".") : new JsonObject { ["sent"] = arguments.Text("action"), ["document"] = id, ["asset"] = name };
        }
    }
}
