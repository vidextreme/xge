// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.ui
{
    public enum UIScaling : byte
    {
        // Grows with the screen, so it always covers the same part of it.
        Scale,
        // One UI pixel is one screen pixel.
        FixedPixels,
    }

    // Something a document reads from and calls, filled by the UI Document component or by code.
    public sealed class UISlotData
    {
        public const string SelfName = "Self";
        public const string ActorKind = "actor";
        public const string ItemKind = "item";

        public string Id = UIDocumentData.NewId();
        public string Name = "Slot";
        public string Description = string.Empty;
        // A component type key ("Full.Name, Assembly"); empty for any actor.
        public string Type = string.Empty;
        // An actor, or the item of a List this document is shown for.
        public string Kind = ActorKind;
        public bool Required = true;

        public bool IsItem => Kind == ItemKind;
        public bool IsSelf => Name == SelfName;
    }

    public sealed class UIBindingData
    {
        // "Player > Health.Fraction"; for an item slot "Item > Name".
        public string From = string.Empty;
        // Used while the slot is empty.
        public JsonNode? Fallback;
        // Shown while editing.
        public JsonNode? Preview;
        // A Slider, Toggle or Input also writes what the player sets.
        public bool TwoWay;

        public UIBindingData Clone() => new() { From = From, Fallback = Fallback?.DeepClone(), Preview = Preview?.DeepClone(), TwoWay = TwoWay };
    }

    // Keeps a child of a Canvas at an actor's place on the screen.
    public sealed class UIFollowData
    {
        public string Slot = UISlotData.SelfName;
        public float OffsetX;
        public float OffsetY;
        public float OffsetZ;
        public bool HideBehind = true;

        public UIFollowData Clone() => (UIFollowData)MemberwiseClone();
    }

    public sealed class UIElementData
    {
        public string Id = UIDocumentData.NewId();
        public string Name = string.Empty;
        public UIElementType Type;
        // The name of a style of the theme; empty for none.
        public string Style = string.Empty;
        // Its own values by property name; "$Accent" is a token of the theme.
        public JsonObject Values = new();
        // Values that differ in a state (Hover, Pressed, ..., or a name of its own).
        public Dictionary<string, JsonObject> States = new();
        // By property name; "Items" fills a List, "State.<name>" turns a state on.
        public Dictionary<string, UIBindingData> Bindings = new();
        // By event name (Click, Changed, Submit): "Self > MainMenu.StartGame", or "signal:Play" for a signal to the
        // document's Choreo Graph.
        public Dictionary<string, string> Events = new();
        public UIFollowData? Follow;
        // Document: what it shows. List: what it shows per item. A .xui's GUID.
        public string Document = string.Empty;
        // Document: values of the elements in it that differ here, by element id.
        public Dictionary<string, JsonObject> Overrides = new();
        // Document: its slots that are filled by another slot of this one than the one of the same name.
        public Dictionary<string, string> Slots = new();
        public List<UIElementData> Children = new();
        public JsonObject Extra = new();

        public string Title => Name.Length > 0 ? Name : Type.ToString();

        public IEnumerable<UIElementData> All()
        {
            yield return this;
            foreach (UIElementData child in Children)
                foreach (UIElementData element in child.All())
                    yield return element;
        }

        // newIds: for a copy in the same document.
        public UIElementData Clone(bool newIds = false)
        {
            UIElementData copy = Read(Write());
            if (newIds)
            {
                Dictionary<string, string> ids = new();
                foreach (UIElementData element in copy.All())
                    element.Id = ids[element.Id] = UIDocumentData.NewId();
                foreach (UIElementData element in copy.All())
                    foreach (string name in UIDocumentData.ElementProperties)
                        if (element.Values[name] is JsonValue value && value.TryGetValue(out string? id) && ids.TryGetValue(id, out string? moved))
                            element.Values[name] = moved;
            }
            return copy;
        }

        public JsonObject Write()
        {
            JsonObject json = new() { ["id"] = Id };
            if (Name.Length > 0)
                json["name"] = Name;
            json["type"] = Type.ToString();
            if (Style.Length > 0)
                json["style"] = Style;
            if (Values.Count > 0)
                json["values"] = Values.DeepClone();
            if (States.Values.Any(s => s.Count > 0))
                json["states"] = Map(States.Where(s => s.Value.Count > 0), s => s.DeepClone());
            if (Bindings.Count > 0)
                json["bindings"] = Map(Bindings, binding =>
                {
                    JsonObject saved = new() { ["from"] = binding.From };
                    if (binding.Fallback is not null)
                        saved["fallback"] = binding.Fallback.DeepClone();
                    if (binding.Preview is not null)
                        saved["preview"] = binding.Preview.DeepClone();
                    if (binding.TwoWay)
                        saved["twoWay"] = true;
                    return saved;
                });
            if (Events.Count > 0)
                json["events"] = Map(Events, e => JsonValue.Create(e));
            if (Follow is { } follow)
                json["follow"] = new JsonObject
                {
                    ["slot"] = follow.Slot,
                    ["offset"] = new JsonArray(JSONNumber.Write(follow.OffsetX), JSONNumber.Write(follow.OffsetY), JSONNumber.Write(follow.OffsetZ)),
                    ["hideBehind"] = follow.HideBehind,
                };
            if (Document.Length > 0)
                json["document"] = Document;
            if (Overrides.Values.Any(o => o.Count > 0))
                json["overrides"] = Map(Overrides.Where(o => o.Value.Count > 0), o => o.DeepClone());
            if (Slots.Count > 0)
                json["slots"] = Map(Slots, s => JsonValue.Create(s));
            foreach ((string key, JsonNode? value) in Extra)
                json[key] = value?.DeepClone();
            if (Children.Count > 0)
                json["children"] = new JsonArray(Children.Select(c => (JsonNode?)c.Write()).ToArray());
            return json;
        }

        private static JsonObject Map<T>(IEnumerable<KeyValuePair<string, T>> from, Func<T, JsonNode?> write)
        {
            JsonObject json = new();
            foreach ((string key, T value) in from)
                json[key] = write(value);
            return json;
        }

        public static UIElementData Read(JsonObject json)
        {
            string name = UIDocumentData.Text(json, "type");
            if (!UICatalog.TryType(name, out UIElementType type))
                throw new InvalidDataException($"There is no UI element \"{name}\"");
            UIElementData element = new()
            {
                Type = type,
                Name = UIDocumentData.Text(json, "name"),
                Style = UIDocumentData.Text(json, "style"),
                Document = UIDocumentData.Text(json, "document"),
                Values = json["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
            };
            if (UIDocumentData.Text(json, "id") is { Length: > 0 } id)
                element.Id = id;
            foreach ((string state, JsonNode? values) in json["states"] as JsonObject ?? new JsonObject())
                if (values is JsonObject)
                    element.States[state] = values.DeepClone().AsObject();
            foreach ((string property, JsonNode? saved) in json["bindings"] as JsonObject ?? new JsonObject())
                if (saved is JsonObject binding)
                    element.Bindings[property] = new UIBindingData
                    {
                        From = UIDocumentData.Text(binding, "from"),
                        Fallback = binding["fallback"]?.DeepClone(),
                        Preview = binding["preview"]?.DeepClone(),
                        TwoWay = UIDocumentData.Flag(binding, "twoWay"),
                    };
            foreach ((string e, _) in json["events"] as JsonObject ?? new JsonObject())
                element.Events[e] = UIDocumentData.Text(json["events"]!.AsObject(), e);
            if (json["follow"] is JsonObject follow)
            {
                JsonArray offset = follow["offset"] as JsonArray ?? new JsonArray();
                float At(int i) => i < offset.Count && UICatalog.TryNumber(offset[i], out float number) ? number : 0.0f;
                element.Follow = new UIFollowData
                {
                    Slot = UIDocumentData.Text(follow, "slot"),
                    OffsetX = At(0),
                    OffsetY = At(1),
                    OffsetZ = At(2),
                    HideBehind = UIDocumentData.Flag(follow, "hideBehind", true),
                };
            }
            foreach ((string child, JsonNode? values) in json["overrides"] as JsonObject ?? new JsonObject())
                if (values is JsonObject)
                    element.Overrides[child] = values.DeepClone().AsObject();
            foreach ((string slot, _) in json["slots"] as JsonObject ?? new JsonObject())
                element.Slots[slot] = UIDocumentData.Text(json["slots"]!.AsObject(), slot);
            foreach (JsonNode? child in json["children"] as JsonArray ?? new JsonArray())
                element.Children.Add(Read(child as JsonObject ?? throw new InvalidDataException("A UI element is a JSON object")));
            foreach ((string key, JsonNode? value) in json)
                if (key is not ("id" or "name" or "type" or "style" or "values" or "states" or "bindings" or "events" or "follow" or "document" or "overrides" or "slots" or "children"))
                    element.Extra[key] = value?.DeepClone();
            return element;
        }
    }

    // A UI Document (.xui): one tree of elements with what it needs from the game. The same for the editor and the game.
    public sealed class UIDocumentData
    {
        public const int CurrentVersion = 1;
        public const string MetaKey = "meta";
        // Properties that name another element by its id.
        public static readonly string[] ElementProperties = { nameof(UIProperty.NavigateUp), nameof(UIProperty.NavigateDown), nameof(UIProperty.NavigateStart), nameof(UIProperty.NavigateEnd) };

        public int Version = CurrentVersion;
        public JsonObject? Meta;
        // A .xuw's GUID; empty for the project's theme.
        public string Theme = string.Empty;
        // A .xgg's GUID: the Choreo Graph that runs while the document is open; empty for none.
        public string Graph = string.Empty;
        // A .xck's GUID: its controls send the graph's signals of the same name; empty for none.
        public string Controls = string.Empty;
        public UIScaling Scaling;
        // The size it was made for; 0 for the project's.
        public float ReferenceWidth;
        public float ReferenceHeight;
        // What is below it gets no input.
        public bool Modal;
        // Wants the mouse while it is open.
        public bool Pointer;
        // Its transitions and animations follow Time.Scale.
        public bool GameTime;
        // Back closes it.
        public bool CloseOnBack;
        public bool RightToLeft;
        public List<UISlotData> Slots = new() { new UISlotData { Id = "self", Name = UISlotData.SelfName, Description = "The actor of the UI Document component" } };
        public UIElementData Root = new() { Name = "Root", Type = UIElementType.Canvas };
        public JsonObject Extra = new();

        public static string NewId() => Guid.NewGuid().ToString("N")[..8];

        public IEnumerable<UIElementData> Elements => Root.All();
        public UIElementData? Find(string id) => Elements.FirstOrDefault(e => e.Id == id);
        public UIElementData? ParentOf(UIElementData element) => Elements.FirstOrDefault(e => e.Children.Contains(element));
        public UISlotData? Slot(string name) => Slots.FirstOrDefault(s => s.Name == name);

        // By id, or by a name only one element has.
        public UIElementData? FindByIdOrName(string key)
        {
            if (Find(key) is { } found)
                return found;
            List<UIElementData> named = Elements.Where(e => e.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            return named.Count == 1 ? named[0] : null;
        }

        // A name nobody has: Button, Button 2, ...
        public string FreeName(string wanted)
        {
            HashSet<string> taken = Elements.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string name = wanted;
            for (int i = 2; taken.Contains(name); i++)
                name = $"{wanted} {i}";
            return name;
        }

        public UIDocumentData Clone() => FromJSON(Write());

        public JsonObject Write(bool withMeta = true)
        {
            JsonObject json = new() { ["version"] = Version };
            if (withMeta && Meta is not null)
                json[MetaKey] = Meta.DeepClone();
            if (Theme.Length > 0)
                json["theme"] = Theme;
            if (Graph.Length > 0)
                json["graph"] = Graph;
            if (Controls.Length > 0)
                json["controls"] = Controls;
            json["scaling"] = Scaling.ToString();
            if (ReferenceWidth > 0.0f && ReferenceHeight > 0.0f)
                json["reference"] = new JsonArray(JSONNumber.Write(ReferenceWidth), JSONNumber.Write(ReferenceHeight));
            if (Modal)
                json["modal"] = true;
            if (Pointer)
                json["pointer"] = true;
            if (GameTime)
                json["gameTime"] = true;
            if (CloseOnBack)
                json["closeOnBack"] = true;
            if (RightToLeft)
                json["rightToLeft"] = true;
            json["slots"] = new JsonArray(Slots.Select(slot =>
            {
                JsonObject saved = new() { ["id"] = slot.Id, ["name"] = slot.Name };
                if (slot.Description.Length > 0)
                    saved["description"] = slot.Description;
                if (slot.Type.Length > 0)
                    saved["type"] = slot.Type;
                if (slot.IsItem)
                    saved["kind"] = slot.Kind;
                if (!slot.Required)
                    saved["required"] = false;
                return (JsonNode?)saved;
            }).ToArray());
            json["root"] = Root.Write();
            foreach ((string key, JsonNode? value) in Extra)
                json[key] = value?.DeepClone();
            return json;
        }

        public static UIDocumentData Parse(string text) =>
            FromJSON(JsonNode.Parse(text.TrimStart('\ufeff'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException("A UI Document is a JSON object"));

        public static UIDocumentData FromJSON(JsonObject json)
        {
            UIDocumentData data = new()
            {
                Version = json["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = json[MetaKey]?.DeepClone() as JsonObject,
                Theme = Text(json, "theme"),
                Graph = Text(json, "graph"),
                Controls = Text(json, "controls"),
                Scaling = Enum.TryParse(Text(json, "scaling"), true, out UIScaling scaling) ? scaling : UIScaling.Scale,
                Modal = Flag(json, "modal"),
                Pointer = Flag(json, "pointer"),
                GameTime = Flag(json, "gameTime"),
                CloseOnBack = Flag(json, "closeOnBack"),
                RightToLeft = Flag(json, "rightToLeft"),
            };
            if (data.Version > CurrentVersion)
                throw new InvalidDataException($"UI Document version {data.Version} is newer than {CurrentVersion}");
            if (json["reference"] is JsonArray { Count: 2 } size)
            {
                UICatalog.TryNumber(size[0], out data.ReferenceWidth);
                UICatalog.TryNumber(size[1], out data.ReferenceHeight);
            }
            if (json["slots"] is JsonArray slots)
            {
                data.Slots.Clear();
                foreach (JsonNode? saved in slots)
                    if (saved is JsonObject slot)
                        data.Slots.Add(new UISlotData
                        {
                            Id = Text(slot, "id") is { Length: > 0 } id ? id : NewId(),
                            Name = Text(slot, "name"),
                            Description = Text(slot, "description"),
                            Type = Text(slot, "type"),
                            Kind = Text(slot, "kind") == UISlotData.ItemKind ? UISlotData.ItemKind : UISlotData.ActorKind,
                            Required = Flag(slot, "required", true),
                        });
            }
            data.Root = UIElementData.Read(json["root"] as JsonObject ?? throw new InvalidDataException("A UI Document needs a \"root\" element"));
            HashSet<string> ids = new();
            foreach (UIElementData element in data.Elements)
                if (!ids.Add(element.Id))
                    throw new InvalidDataException($"Two elements have the id {element.Id}");
            foreach ((string key, JsonNode? value) in json)
                if (key is not ("version" or MetaKey or "name" or "theme" or "graph" or "controls" or "scaling" or "reference" or "modal" or "pointer" or "gameTime" or "closeOnBack" or "rightToLeft" or "slots" or "root"))
                    data.Extra[key] = value?.DeepClone();
            return data;
        }

        internal static string Text(JsonObject json, string key) => json[key] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
        internal static bool Flag(JsonObject json, string key, bool fallback = false) => json[key] is JsonValue value && value.TryGetValue(out bool on) ? on : fallback;
    }
}
