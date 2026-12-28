// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xg.ui;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // UI Documents and UI Themes as asset_edit and asset_find take and show them. The changes themselves are UIEdit's and
    // UIThemeEdit's, the same ones the UI Designer and the UI Theme Editor make.
    internal static class UIEdits
    {
        private const int MaxElements = 400;

        private static readonly string[] _elementKeys = ["name", "style", "values", "states", "bindings", "events", "follow", "document", "overrides", "slots"];

        public static readonly Dictionary<string, string[]> Operations = new(StringComparer.Ordinal)
        {
            ["ui_document"] = ["path", "theme", "graph", "controls", "scaling", "reference", "modal", "pointer", "gameTime", "closeOnBack", "rightToLeft"],
            ["ui_element_add"] = ["path", "type", "parent", "index", "id", .. _elementKeys],
            ["ui_element_set"] = ["path", "element", .. _elementKeys],
            ["ui_element_move"] = ["path", "element", "parent", "index"],
            ["ui_element_remove"] = ["path", "element"],
            ["ui_slot"] = ["path", "slot", "name", "type", "kind", "required", "description", "remove"],
            ["ui_theme"] = ["path", "basedOn"],
            ["ui_token"] = ["path", "token", "name", "type", "value", "description", "remove"],
            ["ui_style"] = ["path", "style", "name", "basedOn", "preview", "values", "states", "transition", "remove"],
        };

        public const string Help =
            "ui_document {path, theme?: .xut or null for the project's, graph?: the .xcg that runs while it is open or null, controls?: a .xcc active while it is open or null, scaling?: Scale|FixedPixels, reference?: [width, height] or null for the project's, modal?: blocks what is below, pointer?: needs the mouse cursor, gameTime?: animations follow Time.Scale, closeOnBack?, rightToLeft?} settings of a UI Document (.xui). type_find with source ui lists the element types and their properties.\n" +
            "ui_element_add {path, type, parent?: element (default the root), index?, id?: 8 hex digits of your own for later operations, name?, style?, values?: {property: value}, states?: {Hover|Pressed|Focus|Checked|Disabled or a name of its own: {property: value}}, bindings?: {property, Items of a List or State.<name>: \"Slot > Component.Member\" or {from, fallback?, preview?, twoWay?}}, events?: {event: \"Slot > Component.Method\", or \"signal:Name\" to send a signal to the document's Choreo Graph}, follow?: {slot, offset?: [x,y,z], hideBehind?}, document?: the .xui a Document or a List's items show, overrides?: {id of an element in that document: {property: value}}, slots?: {slot of that document: slot of this one}} adds an element. A Canvas places its children by AnchorX/AnchorY, X, Y, EndX and EndY; Row, Column and Grid lay them out. null clears a value. Colors are \"#rrggbb\" or \"#rrggbbaa\"; \"$Accent\" is a token of the theme; Text can hold {Slot > Component.Member:format}.\n" +
            "ui_element_set {path, element: id or name, ...as ui_element_add} changes only what is given.\n" +
            "ui_element_move {path, element, parent?, index?}\n" +
            "ui_element_remove {path, element} with its children.\n" +
            "ui_slot {path, slot, name?, type?: component or empty for any actor, kind?: actor|item (the item of a List), required?, description?, remove?} adds or changes a slot, something the document reads from and calls. The slot Self is the actor of the UI Document component. Renaming keeps every use.\n" +
            "ui_theme {path, basedOn?: .xut or null} settings of a UI Theme (.xut).\n" +
            "ui_token {path, token, name?, type?: Color|Number|Font, value?, description?, remove?} adds or changes a token.\n" +
            "ui_style {path, style, name?, basedOn?: style or \"\", preview?: element type, values?, states?, transition?: {seconds, delay?, ease?} or null, remove?} adds or changes a style. Renaming a token or style keeps its uses. The ui_ operations also work while the game runs, which shows the change at once.";

        public static bool IsTheme(string op) => op is "ui_theme" or "ui_token" or "ui_style";

        public static List<string> Issues(IAssetDriver driver) => driver switch
        {
            UIDocumentDriver document => document.Issues().Select(i => i.ToString()).ToList(),
            UIThemeDriver theme => theme.Issues().Select(i => i.ToString()).ToList(),
            _ => [],
        };

        public static string Apply(string op, UIDocumentDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            DocumentEditing edit = new(driver, operation, reference);
            string text = op switch
            {
                "ui_document" => edit.Settings(),
                "ui_element_add" => edit.Add(),
                "ui_element_set" => edit.Set(),
                "ui_element_move" => edit.Move(),
                "ui_element_remove" => edit.Remove(),
                "ui_slot" => edit.Slot(),
                _ => throw new MCPException($"there is no operation {op}."),
            };
            driver.Changed();
            return $"{driver.Path}: {text}";
        }

        public static string Apply(string op, UIThemeDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            ThemeEditing edit = new(driver, operation, reference);
            string text = op switch
            {
                "ui_theme" => edit.Settings(),
                "ui_token" => edit.Token(),
                "ui_style" => edit.Style(),
                _ => throw new MCPException($"there is no operation {op}."),
            };
            driver.Changed();
            return $"{driver.Path}: {text}";
        }

        // ------------------------------------------------------------
        // Values
        // ------------------------------------------------------------
        private static void Must(string? refused)
        {
            if (refused is not null)
                throw new MCPException(refused.EndsWith('.') ? refused : refused + ".");
        }

        private static JsonObject Map(JsonObject operation, string key) => operation[key] switch
        {
            null => new JsonObject(),
            JsonObject map => map,
            _ => throw SceneEditCommands.Wrong(key, "an object"),
        };

        private static bool Flag(JsonObject operation, string key) =>
            operation[key] is JsonValue value && value.TryGetValue(out bool on) ? on : throw SceneEditCommands.Wrong(key, "true or false");

        private static string Shown(JsonNode? value) => value?.ToJsonString(JSONRPC.Compact) ?? "default";

        // Images and fonts are given as asset paths and saved as GUIDs.
        private static JsonNode? Saved(string property, JsonNode? value, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            if (value is null || UICatalog.Find(property) is not { Kind: UIValueKind.Image or UIValueKind.Font } def || UICatalog.TokenOf(def, value) is not null)
                return value;
            (string path, string guid) = reference(value, property);
            AssetKind wanted = def.Kind == UIValueKind.Font ? AssetKind.Font : AssetKind.Image;
            if (guid.Length > 0 && path.Length > 0 && AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) != wanted)
                throw new MCPException($"{path} isn't {(wanted == AssetKind.Font ? "a font" : "an image")}.");
            return guid;
        }

        private static JsonNode? Plain(string property, JsonNode? value)
        {
            if (UICatalog.Find(property) is not { Kind: UIValueKind.Image or UIValueKind.Font } || JSONRPC.Text(value) is not { Length: > 0 } guid)
                return value?.DeepClone();
            return NameOf(guid);
        }

        private static string NameOf(string guid) => ProjectService.Assets?.PathOf(guid) ?? EngineAssets.PathOf(guid) ?? guid;

        private static string AssetOf(JsonObject operation, string key, Func<string, bool> matches, string what, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            (string path, string guid) = reference(operation[key], key);
            return guid.Length == 0 || matches(path) ? guid : throw new MCPException($"{path} isn't {what}.");
        }

        // ------------------------------------------------------------
        // Documents
        // ------------------------------------------------------------
        private sealed class DocumentEditing(UIDocumentDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            private readonly UIDocumentData _document = driver.Data;
            private readonly List<string> _changes = new();

            private bool Removing => operation["remove"] is not null && Flag(operation, "remove");

            private string Changed(string title) => _changes.Count == 0 ? throw new MCPException("nothing to change.") : $"{title}: {string.Join(", ", _changes)}";

            private UIElementData Element(string key)
            {
                string text = SceneEditCommands.Plain(SceneEditCommands.Required(operation, key), key);
                if (_document.Find(text) is { } byId)
                    return byId;
                UIElementData[] named = _document.Elements.Where(e => e.Name == text).ToArray();
                return named.Length switch
                {
                    1 => named[0],
                    0 => throw new MCPException($"there is no element {text}. Elements: {string.Join(", ", _document.Elements.Take(50).Select(e => e.Title))}."),
                    _ => throw new MCPException($"{named.Length} elements are named {text}. Use the id from asset_find."),
                };
            }

            public string Settings()
            {
                if (operation.ContainsKey("theme"))
                {
                    _document.Theme = AssetOf(operation, "theme", UIAssetFiles.IsTheme, "a UI Theme", reference);
                    _changes.Add("theme = " + (_document.Theme.Length > 0 ? NameOf(_document.Theme) : "the project's"));
                }
                if (operation.ContainsKey("graph"))
                {
                    _document.Graph = AssetOf(operation, "graph", ChoreoGraphAsset.IsChoreoGraph, "a Choreo Graph", reference);
                    _changes.Add("Choreo Graph = " + (_document.Graph.Length > 0 ? NameOf(_document.Graph) : "none"));
                }
                if (operation.ContainsKey("controls"))
                {
                    _document.Controls = AssetOf(operation, "controls", ControlProfileAsset.IsControlProfile, "a Control Profile", reference);
                    _changes.Add("Control Profile = " + (_document.Controls.Length > 0 ? NameOf(_document.Controls) : "none"));
                }
                if (operation["scaling"] is not null)
                {
                    string name = SceneEditCommands.Required(operation, "scaling").Replace(" ", string.Empty);
                    if (!Enum.TryParse(name, true, out UIScaling scaling) || !Enum.IsDefined(scaling))
                        throw SceneEditCommands.Wrong("scaling", string.Join(" or ", Enum.GetNames<UIScaling>()));
                    _document.Scaling = scaling;
                    _changes.Add("scaling = " + scaling);
                }
                if (operation.ContainsKey("reference"))
                {
                    JsonArray? size = operation["reference"] as JsonArray;
                    if (operation["reference"] is not null && size is not { Count: 2 })
                        throw SceneEditCommands.Wrong("reference", "[width, height] or null");
                    float At(int i)
                    {
                        if (size is null)
                            return 0.0f;
                        float number = (float)SceneEditCommands.Finite(size[i], "reference");
                        return number >= 1.0f ? number : throw SceneEditCommands.Wrong("reference", "[width, height] of at least 1");
                    }
                    (_document.ReferenceWidth, _document.ReferenceHeight) = (At(0), At(1));
                    _changes.Add("reference = " + Shown(operation["reference"]));
                }
                void Toggle(string key, ref bool value)
                {
                    if (operation[key] is null)
                        return;
                    value = Flag(operation, key);
                    _changes.Add($"{key} = {(value ? "true" : "false")}");
                }
                Toggle("modal", ref _document.Modal);
                Toggle("pointer", ref _document.Pointer);
                Toggle("gameTime", ref _document.GameTime);
                Toggle("closeOnBack", ref _document.CloseOnBack);
                Toggle("rightToLeft", ref _document.RightToLeft);
                return Changed("document");
            }

            public string Add()
            {
                string name = SceneEditCommands.Required(operation, "type");
                if (!UICatalog.TryType(name.Replace(" ", string.Empty), out UIElementType type))
                    throw SceneEditCommands.Wrong("type", "one of " + string.Join(", ", UICatalog.Types));
                UIElementData parent = operation["parent"] is null ? _document.Root : Element("parent");
                if (_document.Elements.Count() >= MaxElements * 5)
                    throw new MCPException("the document has too many elements.");
                UIElementData element = UIEdit.Create(_document, type, operation["name"] is null ? string.Empty : SceneEditCommands.Name(operation));
                if (operation["name"] is not null && element.Name != SceneEditCommands.Name(operation))
                    throw new MCPException($"another element is named {SceneEditCommands.Name(operation)}.");
                if (operation["id"] is not null)
                {
                    string id = SceneEditCommands.Required(operation, "id").ToLowerInvariant();
                    if (id.Length != 8 || !id.All(char.IsAsciiHexDigitLower))
                        throw SceneEditCommands.Wrong("id", "8 hex digits");
                    if (_document.Find(id) is not null)
                        throw new MCPException($"an element already has the id {id}.");
                    element.Id = id;
                }
                Must(UIEdit.Insert(_document, parent, element, Index()));
                Values(element);
                return $"add the {type} {SceneEditCommands.Quote(element.Name)} ({element.Id}) to {parent.Title}" + (_changes.Count > 0 ? ": " + string.Join(", ", _changes) : string.Empty);
            }

            public string Set()
            {
                UIElementData element = Element("element");
                string title = element.Title;
                if (operation["name"] is not null)
                {
                    Must(UIEdit.Rename(_document, element, SceneEditCommands.Name(operation)));
                    _changes.Add("name = " + SceneEditCommands.Quote(element.Name));
                }
                Values(element);
                return Changed(title);
            }

            public string Move()
            {
                UIElementData element = Element("element");
                UIElementData parent = operation["parent"] is not null ? Element("parent") : _document.ParentOf(element) ?? throw new MCPException("the root can't be moved.");
                Must(UIEdit.Move(_document, element, parent, Index()));
                return $"move {element.Title} to {parent.Title}, place {parent.Children.IndexOf(element) + 1}";
            }

            public string Remove()
            {
                UIElementData element = Element("element");
                int below = element.All().Count() - 1;
                Must(UIEdit.Remove(_document, element));
                return $"remove {element.Title}{(below > 0 ? $" with {below} element(s) in it" : string.Empty)}";
            }

            private int Index()
            {
                if (operation["index"] is null)
                    return -1;
                double index = SceneEditCommands.Finite(operation["index"], "index");
                return index is >= 0 and < 100000 && index == Math.Floor(index) ? (int)index : throw SceneEditCommands.Wrong("index", "a whole number from 0");
            }

            private void Values(UIElementData element)
            {
                if (operation.ContainsKey("document"))
                {
                    if (element.Type is not (UIElementType.Document or UIElementType.List))
                        throw new MCPException($"a {element.Type} shows no document.");
                    string guid = AssetOf(operation, "document", UIAssetFiles.IsDocument, "a UI Document", reference);
                    if (guid.Length > 0 && guid == driver.Guid)
                        throw new MCPException("a document can't be placed in itself.");
                    element.Document = guid;
                    _changes.Add("document = " + (guid.Length > 0 ? NameOf(guid) : "none"));
                }
                if (operation.ContainsKey("style"))
                {
                    string style = JSONRPC.Text(operation["style"]) ?? string.Empty;
                    if (style.Length > 0 && driver.Theme.Style(style) is null)
                        throw new MCPException($"the theme has no style {SceneEditCommands.Plain(style, "style")}. Styles: {string.Join(", ", driver.Theme.Styles.Select(s => s.Name))}.");
                    element.Style = style;
                    _changes.Add("style = " + (style.Length > 0 ? style : "none"));
                }
                foreach ((string property, JsonNode? value) in Map(operation, "values"))
                    Set(element, string.Empty, property, value);
                foreach ((string state, JsonNode? values) in Map(operation, "states"))
                {
                    SceneEditCommands.Plain(state, "a state");
                    if (!driver.Theme.TryState(state, out _))
                        throw new MCPException($"there is no room for the state {state}: a theme can have {UITheme.MaximumStates} of its own.");
                    if (values is null)
                    {
                        element.States.Remove(state);
                        _changes.Add($"{state}: none");
                        continue;
                    }
                    foreach ((string property, JsonNode? value) in values as JsonObject ?? throw SceneEditCommands.Wrong(state, "an object with property values, or null"))
                        Set(element, state, property, value);
                }
                foreach ((string target, JsonNode? value) in Map(operation, "bindings"))
                {
                    JsonObject? full = value as JsonObject;
                    string from = full is not null ? SceneEditCommands.Required(full, "from") : JSONRPC.Text(value) ?? string.Empty;
                    if (value is not null && from.Length == 0)
                        throw SceneEditCommands.Wrong(target, "\"Slot > Component.Member\", an object with from, or null");
                    Must(UIEdit.Bind(_document, element, target, from, full?["fallback"], full?["preview"], full?["twoWay"] is not null && Flag(full, "twoWay")));
                    _changes.Add(from.Length > 0 ? $"{target} from {from}" : $"{target} not bound");
                }
                foreach ((string name, JsonNode? value) in Map(operation, "events"))
                {
                    string target = JSONRPC.Text(value) ?? (value is null ? string.Empty : throw SceneEditCommands.Wrong(name, "\"Slot > Component.Method\", \"signal:Name\" or null"));
                    Must(UIEdit.Call(_document, element, name, target));
                    _changes.Add(xg.ui.UISignal.TryParse(target, out string? signal) ? $"{name} sends {signal}" : target.Length > 0 ? $"{name} calls {target}" : $"{name} calls nothing");
                }
                if (operation.ContainsKey("follow"))
                    Follow(element);
                foreach ((string child, JsonNode? values) in Map(operation, "overrides"))
                    Override(element, child, values);
                foreach ((string inner, JsonNode? value) in Map(operation, "slots"))
                {
                    if (element.Type is not (UIElementType.Document or UIElementType.List))
                        throw new MCPException($"a {element.Type} has no slots.");
                    string? outer = JSONRPC.Text(value);
                    if (outer is null)
                        element.Slots.Remove(inner);
                    else if (_document.Slot(outer) is null)
                        throw new MCPException($"there is no slot {SceneEditCommands.Plain(outer, "a slot")}.");
                    else
                        element.Slots[inner] = outer;
                    _changes.Add($"slot {inner} = {outer ?? "the same name"}");
                }
            }

            private void Set(UIElementData element, string state, string property, JsonNode? value)
            {
                Must(UIEdit.Set(_document, element, state, property, Saved(property, value, reference), driver.Theme));
                _changes.Add($"{(state.Length > 0 ? state + " " : string.Empty)}{property} = {Shown(value)}");
            }

            private void Follow(UIElementData element)
            {
                if (operation["follow"] is null)
                {
                    element.Follow = null;
                    _changes.Add("follows nothing");
                    return;
                }
                if (_document.ParentOf(element) is not { Type: UIElementType.Canvas })
                    throw new MCPException("only a child of a Canvas can follow an actor.");
                JsonObject follow = Map(operation, "follow");
                UIFollowData data = element.Follow?.Clone() ?? new UIFollowData();
                if (follow["slot"] is not null)
                    data.Slot = SceneEditCommands.Required(follow, "slot");
                if (_document.Slot(data.Slot) is not { IsItem: false })
                    throw new MCPException($"there is no actor slot {SceneEditCommands.Plain(data.Slot, "slot")}.");
                if (follow["offset"] is not null)
                {
                    xg.math.Vector3 offset = SceneEditCommands.Vector(follow["offset"]!, "offset");
                    (data.OffsetX, data.OffsetY, data.OffsetZ) = (offset.x, offset.y, offset.z);
                }
                if (follow["hideBehind"] is not null)
                    data.HideBehind = Flag(follow, "hideBehind");
                element.Follow = data;
                _changes.Add("follows " + data.Slot);
            }

            private void Override(UIElementData element, string child, JsonNode? values)
            {
                if (element.Type != UIElementType.Document || UIAssetReader.Document(element.Document) is not { } inner)
                    throw new MCPException("overrides need a Document element with a document that can be read.");
                UIElementData target = inner.FindByIdOrName(child) ?? throw new MCPException($"that document has no element {SceneEditCommands.Plain(child, "an element")}.");
                if (values is null)
                {
                    element.Overrides.Remove(target.Id);
                    _changes.Add($"{target.Title}: no overrides");
                    return;
                }
                foreach ((string property, JsonNode? value) in values as JsonObject ?? throw SceneEditCommands.Wrong(child, "an object with property values, or null"))
                {
                    JsonNode? saved = Saved(property, value, reference);
                    string name = property == "style" ? property : UICatalog.Find(property)?.Name ?? throw new MCPException($"there is no property {SceneEditCommands.Plain(property, "a property")}.");
                    Must(UIEdit.Override(element, inner, target.Id, name, saved, driver.Theme));
                    _changes.Add($"{target.Title} {name} = {Shown(value)}");
                }
            }

            public string Slot()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(operation, "slot"), "slot");
                UISlotData? slot = _document.Slot(wanted);
                if (Removing)
                {
                    if (slot is null)
                        throw new MCPException($"there is no slot {wanted}.");
                    int uses = UIEdit.UsesOf(_document, slot);
                    Must(UIEdit.RemoveSlot(_document, slot));
                    return $"remove the slot {wanted}{(uses > 0 ? $"; {uses} place(s) still use it" : string.Empty)}";
                }
                bool added = slot is null;
                if (slot is null)
                {
                    Must(UIEdit.SlotNameError(_document, wanted));
                    slot = UIEdit.AddSlot(_document, wanted);
                }
                if (operation["name"] is not null)
                {
                    Must(UIEdit.RenameSlot(_document, slot, SceneEditCommands.Name(operation)));
                    _changes.Add("name = " + slot.Name);
                }
                if (operation["kind"] is not null)
                {
                    string kind = SceneEditCommands.Required(operation, "kind");
                    if (kind is not (UISlotData.ActorKind or UISlotData.ItemKind))
                        throw SceneEditCommands.Wrong("kind", "actor or item");
                    if (slot.IsSelf)
                        throw new MCPException("Self is always an actor.");
                    slot.Kind = kind;
                    _changes.Add("kind = " + kind);
                }
                if (operation.ContainsKey("type"))
                {
                    if (SceneEditCommands.IsEmpty(operation["type"]))
                        slot.Type = string.Empty;
                    else if (slot.IsItem)
                        slot.Type = UIScripts.HasType(SceneEditCommands.Required(operation, "type")) ? SceneEditCommands.Required(operation, "type") : throw new MCPException("there is no such type in the scripts. Use its full name.");
                    else
                        slot.Type = SceneEditCommands.TypeOf(new JsonObject { ["component"] = operation["type"]!.DeepClone() }).Key;
                    _changes.Add("type = " + (slot.Type.Length > 0 ? slot.Type.Split(',')[0] : "any actor"));
                }
                if (operation["required"] is not null)
                {
                    slot.Required = Flag(operation, "required");
                    _changes.Add($"required = {(slot.Required ? "true" : "false")}");
                }
                if (operation["description"] is not null)
                {
                    slot.Description = JSONRPC.Text(operation["description"]) ?? throw SceneEditCommands.Wrong("description", "a text");
                    _changes.Add("description");
                }
                return added ? $"add the slot {wanted}{(_changes.Count > 0 ? ": " + string.Join(", ", _changes) : string.Empty)}" : Changed($"slot {wanted}");
            }
        }

        // ------------------------------------------------------------
        // Themes
        // ------------------------------------------------------------
        private sealed class ThemeEditing(UIThemeDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            private readonly UIThemeData _theme = driver.Data;
            private readonly List<string> _changes = new();

            private bool Removing => operation["remove"] is not null && Flag(operation, "remove");

            private string Changed(string title, bool optional) =>
                _changes.Count > 0 ? $"{title}: {string.Join(", ", _changes)}" : optional ? title : throw new MCPException("nothing to change.");

            public string Settings()
            {
                if (!operation.ContainsKey("basedOn"))
                    throw new MCPException("nothing to change.");
                string guid = AssetOf(operation, "basedOn", UIAssetFiles.IsTheme, "a UI Theme", reference);
                HashSet<string> seen = new() { driver.Guid };
                for (string at = guid; at.Length > 0; at = UIAssetReader.Theme(at)?.BasedOn ?? string.Empty)
                    if (!seen.Add(at))
                        throw new MCPException("a theme can't be based on itself.");
                _theme.BasedOn = guid;
                return "based on " + (guid.Length > 0 ? NameOf(guid) : "nothing");
            }

            public string Token()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(operation, "token"), "token");
                UITokenData? token = _theme.Token(wanted);
                if (Removing)
                {
                    _theme.Tokens.Remove(token ?? throw new MCPException($"there is no token {wanted}."));
                    int uses = _theme.UsesOfToken(token.Name).Count();
                    return $"remove the token {token.Name}{(uses > 0 ? $"; {uses} style value(s) still use it" : string.Empty)}";
                }
                UIValueKind? kind = null;
                if (operation["type"] is not null)
                    kind = Enum.TryParse(SceneEditCommands.Required(operation, "type"), true, out UIValueKind parsed) && parsed is UIValueKind.Color or UIValueKind.Number or UIValueKind.Font
                        ? parsed : throw SceneEditCommands.Wrong("type", "Color, Number or Font");
                bool added = token is null;
                if (token is null)
                {
                    kind ??= operation["value"] is JsonValue value && value.TryGetValue(out double _) ? UIValueKind.Number : UIValueKind.Color;
                    Must(UIThemeEdit.AddToken(_theme, wanted, kind.Value, null, out token));
                }
                else if (kind is { } other && other != token.Kind)
                {
                    token.Kind = other;
                    token.Value = UIThemeData.DefaultOf(other);
                    _changes.Add("type = " + other);
                }
                if (operation["name"] is not null)
                {
                    Must(UIThemeEdit.RenameToken(_theme, token!, SceneEditCommands.Name(operation)));
                    _changes.Add("name = " + token!.Name);
                }
                if (operation["value"] is { } given)
                {
                    Must(UIThemeEdit.SetToken(token!, token!.Kind == UIValueKind.Font ? Saved(nameof(UIProperty.Font), given, reference)! : given));
                    _changes.Add("value = " + Shown(given));
                }
                if (operation["description"] is not null)
                {
                    token!.Description = JSONRPC.Text(operation["description"]) ?? throw SceneEditCommands.Wrong("description", "a text");
                    _changes.Add("description");
                }
                return Changed(added ? $"add the token {wanted}" : $"token {wanted}", added);
            }

            public string Style()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(operation, "style"), "style");
                UIStyleData? style = _theme.Style(wanted);
                if (Removing)
                {
                    _theme.Styles.Remove(style ?? throw new MCPException($"there is no style {wanted}."));
                    return $"remove the style {style.Name}";
                }
                UIElementType? preview = null;
                if (operation["preview"] is not null)
                    preview = UICatalog.TryType(SceneEditCommands.Required(operation, "preview").Replace(" ", string.Empty), out UIElementType type) ? type : throw SceneEditCommands.Wrong("preview", "an element type");
                string? basedOn = operation.ContainsKey("basedOn") ? JSONRPC.Text(operation["basedOn"]) ?? string.Empty : null;
                bool added = style is null;
                if (style is null)
                {
                    Must(UIThemeEdit.AddStyle(_theme, driver.Resolved, wanted, basedOn ?? string.Empty, preview ?? UIElementType.Button, out style));
                    driver.Changed();
                }
                else if (basedOn is not null)
                {
                    Must(UIThemeEdit.SetBasedOn(driver.Resolved, style, basedOn));
                    _changes.Add("based on " + (basedOn.Length > 0 ? basedOn : "nothing"));
                    driver.Changed();
                }
                if (preview is { } shown)
                    style!.Preview = shown;
                if (preview is not null && !added)
                    _changes.Add("preview = " + preview);
                if (operation["name"] is not null)
                {
                    Must(UIThemeEdit.RenameStyle(_theme, style!, SceneEditCommands.Name(operation)));
                    _changes.Add("name = " + style!.Name);
                }
                foreach ((string property, JsonNode? value) in Map(operation, "values"))
                    Set(style!, string.Empty, property, value);
                foreach ((string state, JsonNode? values) in Map(operation, "states"))
                {
                    SceneEditCommands.Plain(state, "a state");
                    if (!driver.Resolved.TryState(state, out _))
                        throw new MCPException($"there is no room for the state {state}: a theme can have {UITheme.MaximumStates} of its own.");
                    if (values is null)
                    {
                        style!.States.Remove(state);
                        _changes.Add($"{state}: none");
                        continue;
                    }
                    foreach ((string property, JsonNode? value) in values as JsonObject ?? throw SceneEditCommands.Wrong(state, "an object with property values, or null"))
                        Set(style!, state, property, value);
                }
                if (operation.ContainsKey("transition"))
                {
                    if (operation["transition"] is null)
                        style!.Transition = null;
                    else
                    {
                        JsonObject transition = Map(operation, "transition");
                        UITransitionData data = style!.Transition?.Clone() ?? new UITransitionData();
                        if (transition["seconds"] is not null)
                            data.Seconds = (float)Math.Clamp(SceneEditCommands.Finite(transition["seconds"], "seconds"), 0.0, 60.0);
                        if (transition["delay"] is not null)
                            data.Delay = (float)Math.Clamp(SceneEditCommands.Finite(transition["delay"], "delay"), 0.0, 60.0);
                        if (transition["ease"] is not null && (!Enum.TryParse(SceneEditCommands.Required(transition, "ease"), true, out data.Ease) || !Enum.IsDefined(data.Ease)))
                            throw SceneEditCommands.Wrong("ease", "one of " + string.Join(", ", Enum.GetNames<EaseType>()));
                        style.Transition = data;
                    }
                    _changes.Add("transition = " + Shown(operation["transition"]));
                }
                return Changed(added ? $"add the style {wanted}" : $"style {wanted}", added);
            }

            private void Set(UIStyleData style, string state, string property, JsonNode? value)
            {
                Must(UIThemeEdit.Set(driver.Resolved, style, state, property, Saved(property, value, reference)));
                _changes.Add($"{(state.Length > 0 ? state + " " : string.Empty)}{property} = {Shown(value)}");
            }
        }

        // ------------------------------------------------------------
        // Showing
        // ------------------------------------------------------------
        public static void Describe(JsonObject result, UIDocumentDriver driver)
        {
            UIDocumentData document = driver.Data;
            result["theme"] = document.Theme.Length > 0 ? NameOf(document.Theme) : null;
            result["graph"] = document.Graph.Length > 0 ? NameOf(document.Graph) : null;
            result["controls"] = document.Controls.Length > 0 ? NameOf(document.Controls) : null;
            result["scaling"] = document.Scaling.ToString();
            result["reference"] = document.ReferenceWidth > 0.0f ? new JsonArray(document.ReferenceWidth, document.ReferenceHeight) : null;
            foreach ((string key, bool on) in new[] { ("modal", document.Modal), ("pointer", document.Pointer), ("gameTime", document.GameTime), ("closeOnBack", document.CloseOnBack), ("rightToLeft", document.RightToLeft) })
                if (on)
                    result[key] = true;
            result["slots"] = new JsonArray(document.Slots.Select(s => (JsonNode?)new JsonObject
            {
                ["name"] = s.Name, ["type"] = s.Type.Length > 0 ? s.Type : null, ["kind"] = s.Kind, ["required"] = s.Required, ["description"] = s.Description, ["uses"] = UIEdit.UsesOf(document, s),
            }).ToArray());
            JsonArray elements = new();
            int total = 0;
            void Add(UIElementData element, string? parent)
            {
                if (++total <= MaxElements)
                {
                    JsonObject json = element.Write();
                    json.Remove("children");
                    json["parent"] = parent;
                    if (json["values"] is JsonObject values)
                        foreach (string property in values.Select(v => v.Key).ToArray())
                            values[property] = Plain(property, values[property]);
                    if (element.Document.Length > 0)
                        json["document"] = NameOf(element.Document);
                    elements.Add((JsonNode)json);
                }
                foreach (UIElementData child in element.Children)
                    Add(child, element.Id);
            }
            Add(document.Root, null);
            result["elements"] = elements;
            if (total > MaxElements)
                result["elementsTotal"] = total;
            AddIssues(result, driver);
        }

        public static void Describe(JsonObject result, UIThemeDriver driver)
        {
            UIThemeData theme = driver.Data;
            JsonObject written = theme.Write(false);
            result["basedOn"] = theme.BasedOn.Length > 0 ? NameOf(theme.BasedOn) : null;
            foreach (string key in new[] { "tokens", "styles" })
                result[key] = written[key]?.DeepClone();
            foreach (JsonNode? token in result["tokens"] as JsonArray ?? new JsonArray())
                if (token!["type"]?.GetValue<string>() == nameof(UIValueKind.Font))
                    token["value"] = Plain(nameof(UIProperty.Font), token["value"]);
            if (driver.Resolved.Chain.Count > 1)
                result["inherited"] = new JsonObject
                {
                    ["tokens"] = new JsonArray(driver.Resolved.Tokens.Where(t => !theme.Tokens.Contains(t)).Select(t => (JsonNode?)t.Name).ToArray()),
                    ["styles"] = new JsonArray(driver.Resolved.Styles.Where(s => !theme.Styles.Contains(s)).Select(s => (JsonNode?)s.Name).ToArray()),
                };
            AddIssues(result, driver);
        }

        private static void AddIssues(JsonObject result, IAssetDriver driver)
        {
            if (Issues(driver) is { Count: > 0 } issues)
                result["issues"] = new JsonArray(issues.Take(50).Select(i => (JsonNode?)i).ToArray());
        }

        // type_find with source ui and a type: what the bindings and events of a slot can name.
        public static JsonNode Bindable(string wanted)
        {
            string key = UIScripts.HasType(wanted) ? wanted : string.Empty;
            string[] matches = UIScripts.Members(string.Empty, false).Where(m => m.Path == wanted || m.Type.Split(',')[0] == wanted).Select(m => m.Type).Distinct().ToArray();
            if (key.Length == 0)
                key = matches.Length == 1 ? matches[0] : throw new MCPException(matches.Length == 0 ? $"No component or item type {SceneEditCommands.Plain(wanted, "type")}. type_find lists the components." : $"Several types match: {string.Join("; ", matches)}. Pass one of them.");
            string name = key.Split(',')[0].Split('.', '+')[^1];
            JsonArray List(bool methods) => new(UIScripts.Members(key, methods).Select(m => (JsonNode?)(methods ? m.Path : $"{m.Path}: {m.Type.Split(',')[0]}")).ToArray());
            return new JsonObject { ["type"] = key, ["binding"] = $"Slot > {name}.<value>", ["values"] = List(false), ["event"] = $"Slot > {name}.<method>", ["methods"] = List(true) };
        }

        // type_find with source ui: every element type, with what its properties are when a text names it.
        public static List<JsonNode> Catalog(string? text)
        {
            List<JsonNode> found = new();
            foreach (UIElementType type in UICatalog.Types)
            {
                if (text is not null && !type.ToString().Contains(text, StringComparison.OrdinalIgnoreCase))
                    continue;
                JsonNode properties = new JsonObject();
                if (text is null)
                    properties = new JsonArray(UICatalog.Properties.Where(p => p.IsFor(type) && !p.Has(UIPropertyFlags.Internal)).Select(p => (JsonNode?)p.Name).ToArray());
                foreach (UIPropertyDef def in text is null ? [] : UICatalog.Properties)
                {
                    if (!def.IsFor(type) || def.Has(UIPropertyFlags.Internal))
                        continue;
                    string kind = def.Kind switch
                    {
                        UIValueKind.Choice => string.Join("|", def.Choices),
                        UIValueKind.Number when def.Minimum > float.MinValue && def.Maximum < float.MaxValue => $"number {def.Minimum} to {def.Maximum}",
                        _ => def.Kind.ToString().ToLowerInvariant(),
                    };
                    JsonObject shown = new() { ["type"] = kind, ["does"] = def.Tooltip };
                    if (def.Kind is not (UIValueKind.Element or UIValueKind.Image or UIValueKind.Font or UIValueKind.Text))
                        shown["default"] = UICatalog.Write(def, UICatalog.DefaultOf(type, def.Id));
                    if (def.Has(UIPropertyFlags.Styled))
                        shown["styled"] = true;
                    if (def.Has(UIPropertyFlags.InCanvas))
                        shown["only"] = "in a Canvas";
                    else if (def.Has(UIPropertyFlags.InFlow))
                        shown["only"] = "in a Row, Column or Grid";
                    properties[def.Name] = shown;
                }
                JsonObject entry = new() { ["name"] = type.ToString(), ["is"] = "element", ["does"] = UICatalog.Describe(type), ["holdsChildren"] = UICatalog.HoldsChildren(type) };
                if (UIView.EventsOf(type) is { Length: > 0 } events)
                    entry["events"] = new JsonArray(events.Select(e => (JsonNode?)e).ToArray());
                entry["properties"] = properties;
                found.Add(entry);
            }
            return found;
        }
    }
}
