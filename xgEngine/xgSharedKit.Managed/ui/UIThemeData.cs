// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.ui
{
    // A named colour, number or font of a theme, used as "$Name".
    public sealed class UITokenData
    {
        public string Name = "Token";
        // Color, Number or Font.
        public UIValueKind Kind = UIValueKind.Color;
        public JsonNode Value = JsonValue.Create("#ffffff");
        public string Description = string.Empty;
        // Names it had, which documents may still use.
        public List<string> Former = new();
    }

    public sealed class UITransitionData
    {
        public float Seconds = 0.12f;
        public float Delay;
        public EaseType Ease = EaseType.OutCubic;

        public UITransitionData Clone() => (UITransitionData)MemberwiseClone();

        public JsonObject Write() => new() { ["seconds"] = JSONNumber.Write(Seconds), ["delay"] = JSONNumber.Write(Delay), ["ease"] = Ease.ToString() };

        public static UITransitionData? Read(JsonNode? node)
        {
            if (node is not JsonObject json)
                return null;
            UITransitionData transition = new();
            UICatalog.TryNumber(json["seconds"], out transition.Seconds);
            UICatalog.TryNumber(json["delay"], out transition.Delay);
            if (Enum.TryParse(UIDocumentData.Text(json, "ease"), true, out EaseType ease))
                transition.Ease = ease;
            transition.Seconds = Math.Clamp(transition.Seconds, 0.0f, 60.0f);
            transition.Delay = Math.Clamp(transition.Delay, 0.0f, 60.0f);
            return transition;
        }
    }

    public sealed class UIStyleData
    {
        public string Id = UIDocumentData.NewId();
        // "Button.Main": the part before the dot groups it in the editor.
        public string Name = "Style";
        // Another style of the theme it starts from; empty for none.
        public string BasedOn = string.Empty;
        // The element it is previewed with.
        public UIElementType Preview = UIElementType.Button;
        public JsonObject Values = new();
        public Dictionary<string, JsonObject> States = new();
        // How elements get from one state to another, and what a state does otherwise.
        public UITransitionData? Transition;
        public Dictionary<string, UITransitionData> StateTransitions = new();
        public List<string> Former = new();

        public JsonObject ValuesOf(string state)
        {
            if (state == nameof(UIState.Normal))
                return Values;
            if (!States.TryGetValue(state, out JsonObject? values))
                States[state] = values = new JsonObject();
            return values;
        }

        public JsonObject? FindValues(string state) => state == nameof(UIState.Normal) ? Values : States.GetValueOrDefault(state);
    }

    // A UI Theme (.xuw): tokens and styles, perhaps on top of another theme.
    public sealed class UIThemeData
    {
        public const int CurrentVersion = 1;

        public int Version = CurrentVersion;
        public JsonObject? Meta;
        // A .xuw's GUID, whose tokens and styles this one adds to or replaces; empty for none.
        public string BasedOn = string.Empty;
        public List<UITokenData> Tokens = new();
        public List<UIStyleData> Styles = new();
        public JsonObject Extra = new();

        public UITokenData? Token(string name) => Tokens.FirstOrDefault(t => t.Name == name) ?? Tokens.FirstOrDefault(t => t.Former.Contains(name));
        public UIStyleData? Style(string name) => Styles.FirstOrDefault(s => s.Name == name) ?? Styles.FirstOrDefault(s => s.Former.Contains(name));

        public UIThemeData Clone() => FromJSON(Write());

        // Every place of this theme that uses the token.
        public IEnumerable<(UIStyleData Style, string State, string Property)> UsesOfToken(string name)
        {
            string mark = UICatalog.TokenMark + name;
            foreach (UIStyleData style in Styles)
                foreach ((string state, JsonObject values) in style.States.Prepend(new(nameof(UIState.Normal), style.Values)))
                    foreach ((string property, JsonNode? value) in values)
                        if (value is JsonValue text && text.TryGetValue(out string? used) && used == mark)
                            yield return (style, state, property);
        }

        public void RenameToken(UITokenData token, string name)
        {
            foreach ((UIStyleData style, string state, string property) in UsesOfToken(token.Name).ToList())
                style.FindValues(state)![property] = UICatalog.TokenMark + name;
            Remember(token.Former, token.Name, name);
            token.Name = name;
        }

        public void RenameStyle(UIStyleData style, string name)
        {
            foreach (UIStyleData other in Styles)
                if (other.BasedOn == style.Name)
                    other.BasedOn = name;
            Remember(style.Former, style.Name, name);
            style.Name = name;
        }

        private static void Remember(List<string> former, string old, string now)
        {
            former.Remove(now);
            if (!former.Contains(old))
                former.Add(old);
        }

        public JsonObject Write(bool withMeta = true)
        {
            JsonObject json = new() { ["version"] = Version };
            if (withMeta && Meta is not null)
                json[UIDocumentData.MetaKey] = Meta.DeepClone();
            if (BasedOn.Length > 0)
                json["basedOn"] = BasedOn;
            json["tokens"] = new JsonArray(Tokens.Select(token =>
            {
                JsonObject saved = new() { ["name"] = token.Name, ["type"] = token.Kind.ToString(), ["value"] = token.Value.DeepClone() };
                if (token.Description.Length > 0)
                    saved["description"] = token.Description;
                if (token.Former.Count > 0)
                    saved["former"] = Names(token.Former);
                return (JsonNode?)saved;
            }).ToArray());
            json["styles"] = new JsonArray(Styles.Select(style =>
            {
                JsonObject saved = new() { ["id"] = style.Id, ["name"] = style.Name };
                if (style.BasedOn.Length > 0)
                    saved["basedOn"] = style.BasedOn;
                saved["preview"] = style.Preview.ToString();
                saved["values"] = style.Values.DeepClone();
                if (style.Transition is not null)
                    saved["transition"] = style.Transition.Write();
                JsonObject states = new();
                foreach (string state in style.States.Keys.Union(style.StateTransitions.Keys))
                {
                    JsonObject? values = style.States.GetValueOrDefault(state);
                    UITransitionData? transition = style.StateTransitions.GetValueOrDefault(state);
                    if (values is not { Count: > 0 } && transition is null)
                        continue;
                    JsonObject entry = new() { ["values"] = values?.DeepClone() ?? new JsonObject() };
                    if (transition is not null)
                        entry["transition"] = transition.Write();
                    states[state] = entry;
                }
                if (states.Count > 0)
                    saved["states"] = states;
                if (style.Former.Count > 0)
                    saved["former"] = Names(style.Former);
                return (JsonNode?)saved;
            }).ToArray());
            foreach ((string key, JsonNode? value) in Extra)
                json[key] = value?.DeepClone();
            return json;
        }

        private static JsonArray Names(IEnumerable<string> names) => new(names.Select(n => (JsonNode?)n).ToArray());
        private static List<string> Names(JsonNode? node) => (node as JsonArray)?.Select(n => n?.GetValue<string>() ?? string.Empty).Where(n => n.Length > 0).ToList() ?? new List<string>();

        public static UIThemeData Parse(string text) =>
            FromJSON(JsonNode.Parse(text.TrimStart('\ufeff'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException("A UI Theme is a JSON object"));

        public static UIThemeData FromJSON(JsonObject json)
        {
            UIThemeData theme = new()
            {
                Version = json["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = json[UIDocumentData.MetaKey]?.DeepClone() as JsonObject,
                BasedOn = UIDocumentData.Text(json, "basedOn"),
            };
            if (theme.Version > CurrentVersion)
                throw new InvalidDataException($"UI Theme version {theme.Version} is newer than {CurrentVersion}");
            foreach (JsonNode? node in json["tokens"] as JsonArray ?? new JsonArray())
                if (node is JsonObject token)
                {
                    if (!Enum.TryParse(UIDocumentData.Text(token, "type"), true, out UIValueKind kind) || kind is not (UIValueKind.Color or UIValueKind.Number or UIValueKind.Font))
                        throw new InvalidDataException($"The token {UIDocumentData.Text(token, "name")} is a Color, Number or Font");
                    theme.Tokens.Add(new UITokenData
                    {
                        Name = UIDocumentData.Text(token, "name"),
                        Kind = kind,
                        Value = token["value"]?.DeepClone() ?? DefaultOf(kind),
                        Description = UIDocumentData.Text(token, "description"),
                        Former = Names(token["former"]),
                    });
                }
            foreach (JsonNode? node in json["styles"] as JsonArray ?? new JsonArray())
                if (node is JsonObject saved)
                {
                    UIStyleData style = new()
                    {
                        Name = UIDocumentData.Text(saved, "name"),
                        BasedOn = UIDocumentData.Text(saved, "basedOn"),
                        Preview = UICatalog.TryType(UIDocumentData.Text(saved, "preview"), out UIElementType preview) ? preview : UIElementType.Button,
                        Values = saved["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
                        Transition = UITransitionData.Read(saved["transition"]),
                        Former = Names(saved["former"]),
                    };
                    if (UIDocumentData.Text(saved, "id") is { Length: > 0 } id)
                        style.Id = id;
                    foreach ((string state, JsonNode? entry) in saved["states"] as JsonObject ?? new JsonObject())
                        if (entry is JsonObject values)
                        {
                            style.States[state] = values["values"]?.DeepClone() as JsonObject ?? new JsonObject();
                            if (UITransitionData.Read(values["transition"]) is { } transition)
                                style.StateTransitions[state] = transition;
                        }
                    theme.Styles.Add(style);
                }
            foreach ((string key, JsonNode? value) in json)
                if (key is not ("version" or UIDocumentData.MetaKey or "name" or "basedOn" or "tokens" or "styles"))
                    theme.Extra[key] = value?.DeepClone();
            return theme;
        }

        public static JsonNode DefaultOf(UIValueKind kind) => kind switch
        {
            UIValueKind.Color => JsonValue.Create("#ffffff"),
            UIValueKind.Number => JsonValue.Create(10.0f),
            _ => JsonValue.Create(string.Empty),
        };

        // What a new theme starts with, and what is used while a project has none.
        public static UIThemeData CreateDefault()
        {
            UIThemeData theme = new();
            void Token(string name, UIValueKind kind, JsonNode value) => theme.Tokens.Add(new UITokenData { Name = name, Kind = kind, Value = value });
            Token("Accent", UIValueKind.Color, "#2f6fc4");
            Token("Danger", UIValueKind.Color, "#d9483b");
            Token("Success", UIValueKind.Color, "#4fb477");
            Token("Panel", UIValueKind.Color, "#101a28");
            Token("Text", UIValueKind.Color, "#ffffff");
            Token("Soft Text", UIValueKind.Color, "#dfe8f3");
            Token("Outline", UIValueKind.Color, "#5c7ea8");
            Token("Highlight", UIValueKind.Color, "#ffd37d");
            Token("Body Font", UIValueKind.Font, string.Empty);
            Token("Corner", UIValueKind.Number, 10.0f);
            Token("Body Size", UIValueKind.Number, 24.0f);

            UIStyleData Style(string name, UIElementType preview, string basedOn, params (string, JsonNode)[] values)
            {
                UIStyleData style = new() { Name = name, Preview = preview, BasedOn = basedOn };
                foreach ((string property, JsonNode value) in values)
                    style.Values[property] = value;
                theme.Styles.Add(style);
                return style;
            }
            void State(UIStyleData style, string state, params (string, JsonNode)[] values)
            {
                foreach ((string property, JsonNode value) in values)
                    style.ValuesOf(state)[property] = value;
            }

            Style("Panel.Glass", UIElementType.Canvas, "", ("Fill", "$Panel"), ("FillOpacity", 0.8f), ("Outline", "$Outline"), ("OutlineWidth", 2.0f), ("Corners", "$Corner"));
            Style("Panel.Slot", UIElementType.Canvas, "Panel.Glass", ("FillOpacity", 0.55f), ("OutlineWidth", 1.0f));
            Style("Text.Body", UIElementType.Text, "", ("Color", "$Text"), ("Font", "$Body Font"), ("FontSize", "$Body Size"));
            Style("Text.Title", UIElementType.Text, "Text.Body", ("FontSize", 48.0f), ("Bold", true));
            Style("Text.Accent", UIElementType.Text, "Text.Body", ("Color", "$Highlight"));
            UIStyleData main = Style("Button.Main", UIElementType.Button, "", ("Fill", "$Accent"), ("Color", "$Text"), ("Font", "$Body Font"), ("FontSize", "$Body Size"),
                ("Corners", "$Corner"), ("Outline", "$Highlight"), ("OutlineWidth", 0.0f), ("PaddingStart", 16.0f), ("PaddingEnd", 16.0f));
            main.Transition = new UITransitionData();
            State(main, "Hover", ("Fill", "#4585da"), ("Scale", 1.03f));
            State(main, "Pressed", ("Fill", "#245799"), ("Scale", 0.97f));
            State(main, "Focus", ("OutlineWidth", 3.0f));
            State(main, "Disabled", ("Opacity", 0.4f));
            UIStyleData quiet = Style("Button.Quiet", UIElementType.Button, "Button.Main", ("Fill", "$Panel"), ("FillOpacity", 0.6f), ("Color", "$Soft Text"));
            State(quiet, "Hover", ("Fill", "$Outline"));
            State(quiet, "Pressed", ("Fill", "$Panel"));
            UIStyleData danger = Style("Button.Danger", UIElementType.Button, "Button.Main", ("Fill", "$Danger"));
            State(danger, "Hover", ("Fill", "#ec6456"));
            State(danger, "Pressed", ("Fill", "#ad3126"));
            Style("Bar.Main", UIElementType.Progress, "", ("Fill", "$Panel"), ("FillOpacity", 0.8f), ("Color", "$Accent"), ("Corners", 6.0f));
            Style("Bar.Health", UIElementType.Progress, "Bar.Main", ("Color", "$Danger"));
            Style("Bar.Stamina", UIElementType.Progress, "Bar.Main", ("Color", "$Success"));
            UIStyleData control = Style("Control.Basic", UIElementType.Input, "", ("Fill", "$Panel"), ("FillOpacity", 0.8f), ("Color", "$Text"), ("Outline", "$Outline"),
                ("OutlineWidth", 1.0f), ("Corners", 6.0f), ("Font", "$Body Font"), ("FontSize", "$Body Size"));
            control.Transition = new UITransitionData();
            State(control, "Hover", ("Outline", "$Soft Text"));
            State(control, "Focus", ("Outline", "$Highlight"), ("OutlineWidth", 3.0f));
            State(control, "Disabled", ("Opacity", 0.4f));
            Style("Control.Key", UIElementType.InputIcon, "", ("Fill", "$Soft Text"), ("Color", "$Panel"), ("Corners", 6.0f), ("Bold", true), ("FontSize", 20.0f));
            return theme;
        }
    }
}
