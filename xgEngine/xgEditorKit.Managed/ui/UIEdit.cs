// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.ui;

namespace xg.editor
{
    // Every edit of a UI Document, for the UI Designer and tools alike. Edits that can be refused return why, or null.
    public static class UIEdit
    {
        // Whether child (null for a new one) may go into parent.
        public static string? CanAdd(UIDocumentData document, UIElementData parent, UIElementData? child = null)
        {
            if (!UICatalog.HoldsChildren(parent.Type))
                return $"a {parent.Type} can't have children";
            if (child is null)
                return null;
            if (ReferenceEquals(child, document.Root))
                return "the root can't be moved";
            return child.All().Contains(parent) ? $"{child.Title} can't go inside itself" : null;
        }

        // A new element with its default style, the values that make it show, and a free name.
        public static UIElementData Create(UIDocumentData document, UIElementType type, string name = "")
        {
            UIElementData element = new() { Type = type, Name = document.FreeName(name.Length > 0 ? name : NameOf(type)), Style = UICatalog.DefaultStyle(type) };
            void Set(UIProperty property, JsonNode value) => element.Values[UICatalog.Get(property).Name] = value;
            switch (type)
            {
                case UIElementType.Text:
                    Set(UIProperty.Text, "Text");
                    Set(UIProperty.WidthMode, nameof(UISize.Fit));
                    Set(UIProperty.HeightMode, nameof(UISize.Fit));
                    break;
                case UIElementType.Button:
                    Set(UIProperty.Text, element.Name);
                    break;
                case UIElementType.Toggle:
                    Set(UIProperty.Text, element.Name);
                    Set(UIProperty.HeightMode, nameof(UISize.Fit));
                    break;
                case UIElementType.Image:
                    Set(UIProperty.Width, 100.0f);
                    Set(UIProperty.Height, 100.0f);
                    break;
                case UIElementType.Progress:
                    Set(UIProperty.Value, 0.5f);
                    Set(UIProperty.Height, 20.0f);
                    break;
                case UIElementType.Slider:
                    Set(UIProperty.Height, 30.0f);
                    break;
                case UIElementType.InputIcon:
                    Set(UIProperty.Control, "Submit");
                    Set(UIProperty.WidthMode, nameof(UISize.Fit));
                    Set(UIProperty.Height, 40.0f);
                    break;
                case UIElementType.Row or UIElementType.Column:
                    Set(UIProperty.WidthMode, nameof(UISize.Fit));
                    Set(UIProperty.HeightMode, nameof(UISize.Fit));
                    Set(UIProperty.Gap, 8.0f);
                    break;
                case UIElementType.Canvas or UIElementType.Grid or UIElementType.Stack or UIElementType.Scroll or UIElementType.List or UIElementType.Document:
                    Set(UIProperty.Width, 400.0f);
                    Set(UIProperty.Height, 300.0f);
                    break;
            }
            return element;
        }

        private static string NameOf(UIElementType type) => type == UIElementType.InputIcon ? "Input Icon" : type.ToString();

        // index -1 = last.
        public static string? Insert(UIDocumentData document, UIElementData parent, UIElementData element, int index = -1)
        {
            if (CanAdd(document, parent, element) is { } refused)
                return refused;
            parent.Children.Insert(index < 0 ? parent.Children.Count : Math.Min(index, parent.Children.Count), element);
            return null;
        }

        public static string? Remove(UIDocumentData document, UIElementData element)
        {
            if (document.ParentOf(element) is not { } parent)
                return ReferenceEquals(element, document.Root) ? "the root can't be removed" : $"{element.Title} isn't in the document";
            HashSet<string> gone = element.All().Select(e => e.Id).ToHashSet();
            parent.Children.Remove(element);
            foreach (UIElementData other in document.Elements)
                foreach (string name in UIDocumentData.ElementProperties)
                    if (other.Values[name] is JsonValue value && value.TryGetValue(out string? target) && gone.Contains(target))
                        other.Values.Remove(name);
            return null;
        }

        // index counts the parent's children without the moved one; -1 = last.
        public static string? Move(UIDocumentData document, UIElementData element, UIElementData parent, int index = -1)
        {
            if (CanAdd(document, parent, element) is { } refused)
                return refused;
            if (document.ParentOf(element) is not { } old)
                return $"{element.Title} isn't in the document";
            old.Children.Remove(element);
            parent.Children.Insert(index < 0 ? parent.Children.Count : Math.Min(index, parent.Children.Count), element);
            return null;
        }

        // Another type for a container keeps its children, its place and the values both types have.
        public static string? SetType(UIDocumentData document, UIElementData element, UIElementType type)
        {
            if (element.Children.Count > 0 && !UICatalog.HoldsChildren(type))
                return $"a {type} can't have children";
            string style = UICatalog.DefaultStyle(element.Type);
            element.Type = type;
            if (element.Style == style)
                element.Style = UICatalog.DefaultStyle(type);
            foreach (string name in element.Values.Select(v => v.Key).ToArray())
                if (UICatalog.Find(name)?.IsFor(type) != true)
                    element.Values.Remove(name);
            foreach (JsonObject values in element.States.Values)
                foreach (string name in values.Select(v => v.Key).ToArray())
                    if (UICatalog.Find(name)?.IsFor(type) != true)
                        values.Remove(name);
            foreach (string name in element.Bindings.Keys.ToArray())
                if (!name.StartsWith("State.", StringComparison.Ordinal) && (name == "Items" ? type != UIElementType.List : UICatalog.Find(name)?.IsFor(type) != true))
                    element.Bindings.Remove(name);
            foreach (string name in element.Events.Keys.ToArray())
                if (!UIView.EventsOf(type).Contains(name))
                    element.Events.Remove(name);
            return null;
        }

        // Puts neighbours into a new container, which takes the place of the first of them.
        public static string? Wrap(UIDocumentData document, IReadOnlyList<UIElementData> elements, UIElementType type, out UIElementData? wrapper)
        {
            wrapper = null;
            if (elements.Count == 0 || !UICatalog.HoldsChildren(type))
                return $"a {type} can't have children";
            if (document.ParentOf(elements[0]) is not { } parent || elements.Any(e => !parent.Children.Contains(e)))
                return ReferenceEquals(elements[0], document.Root) ? "the root can't be wrapped" : "only elements of the same container can be wrapped";
            UIElementData[] ordered = elements.OrderBy(parent.Children.IndexOf).ToArray();
            wrapper = Create(document, type);
            foreach (UIProperty property in _places)
                if (ordered[0].Values[UICatalog.Get(property).Name] is { } value)
                {
                    wrapper.Values[UICatalog.Get(property).Name] = value.DeepClone();
                    if (type != UIElementType.Canvas)
                        foreach (UIElementData element in ordered)
                            element.Values.Remove(UICatalog.Get(property).Name);
                }
            int index = parent.Children.IndexOf(ordered[0]);
            foreach (UIElementData element in ordered)
                parent.Children.Remove(element);
            wrapper.Children.AddRange(ordered);
            if (type == UIElementType.Canvas)
                foreach (UIProperty property in _places)
                    ordered[0].Values.Remove(UICatalog.Get(property).Name);
            parent.Children.Insert(index, wrapper);
            return null;
        }

        private static readonly UIProperty[] _places = { UIProperty.AnchorX, UIProperty.AnchorY, UIProperty.X, UIProperty.Y, UIProperty.EndX, UIProperty.EndY, UIProperty.SafeArea, UIProperty.AlignSelf, UIProperty.Grow };

        private static float Number(UIElementData element, UIProperty property) =>
            UICatalog.TryRead(UICatalog.Get(property), element.Values[UICatalog.Get(property).Name], out UIValue value, out _) ? value.X : UICatalog.DefaultOf(element.Type, property).X;

        private static void Put(UIElementData element, UIProperty property, float value) =>
            element.Values[UICatalog.Get(property).Name] = UICatalog.Write(UICatalog.Get(property), UIValue.Of(MathF.Round(value * 100.0f) / 100.0f));

        // Moves the start edge (left or top) by start and the other one by end, in UI pixels: the same for both moves it, else
        // it is resized. size is how big it shows now. Outside a Canvas only the size can change.
        public static void Drag(UIElementData element, bool inCanvas, bool vertical, float start, float end, float size)
        {
            UIAnchor anchor = inCanvas ? (UIAnchor)(int)Number(element, vertical ? UIProperty.AnchorY : UIProperty.AnchorX) : UIAnchor.Start;
            UIProperty place = vertical ? UIProperty.Y : UIProperty.X, far = vertical ? UIProperty.EndY : UIProperty.EndX;
            if (start != end && anchor != UIAnchor.Stretch)
            {
                Put(element, vertical ? UIProperty.HeightMode : UIProperty.WidthMode, (float)UISize.Fixed);
                Put(element, vertical ? UIProperty.Height : UIProperty.Width, MathF.Max(size - start + end, 1.0f));
            }
            if (!inCanvas)
                return;
            float from = Number(element, place);
            switch (anchor)
            {
                case UIAnchor.Start:
                    Put(element, place, from + start);
                    break;
                case UIAnchor.Center:
                    Put(element, place, from + (start + end) * 0.5f);
                    break;
                case UIAnchor.End:
                    Put(element, place, from - end);
                    break;
                default:
                    Put(element, place, from + start);
                    Put(element, far, Number(element, far) - end);
                    break;
            }
        }

        // Another anchor without moving it: at is its distance from the start of its Canvas, room the size of the Canvas.
        public static void SetAnchor(UIElementData element, bool vertical, UIAnchor anchor, float at, float size, float room)
        {
            UIAnchor old = (UIAnchor)(int)Number(element, vertical ? UIProperty.AnchorY : UIProperty.AnchorX);
            Put(element, vertical ? UIProperty.AnchorY : UIProperty.AnchorX, (float)anchor);
            Put(element, vertical ? UIProperty.Y : UIProperty.X, anchor switch
            {
                UIAnchor.Center => at + size * 0.5f - room * 0.5f,
                UIAnchor.End => room - at - size,
                _ => at,
            });
            string far = UICatalog.Get(vertical ? UIProperty.EndY : UIProperty.EndX).Name;
            if (anchor == UIAnchor.Stretch)
                Put(element, vertical ? UIProperty.EndY : UIProperty.EndX, room - at - size);
            else
                element.Values.Remove(far);
            if (old == UIAnchor.Stretch && anchor != UIAnchor.Stretch)
            {
                Put(element, vertical ? UIProperty.HeightMode : UIProperty.WidthMode, (float)UISize.Fixed);
                Put(element, vertical ? UIProperty.Height : UIProperty.Width, size);
            }
        }

        // A document that holds a copy of an element, with the slots it uses.
        public static UIDocumentData Extract(UIDocumentData document, UIElementData element)
        {
            UIDocumentData made = new() { Theme = document.Theme, Scaling = document.Scaling, RightToLeft = document.RightToLeft, Root = element.Clone() };
            foreach (UIProperty property in _places)
                made.Root.Values.Remove(UICatalog.Get(property).Name);
            made.Root.Follow = null;
            foreach (UISlotData slot in document.Slots.Where(s => !s.IsSelf && UsesOf(made, s) > 0))
                made.Slots.Add(new UISlotData { Name = slot.Name, Description = slot.Description, Type = slot.Type, Kind = slot.Kind, Required = slot.Required });
            made.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() };
            return made;
        }

        // Shows another document in place of what an element is now; its slots get the slots of the same names.
        public static string? UseDocument(UIDocumentData document, UIElementData element, string guid)
        {
            if (ReferenceEquals(element, document.Root))
                return "the root can't be a document";
            UIPropertyDef[] kept = _places.Concat(new[] { UIProperty.WidthMode, UIProperty.Width, UIProperty.HeightMode, UIProperty.Height }).Select(UICatalog.Get).ToArray();
            UIDocumentData inside = Extract(document, element);
            element.Children.Clear();
            element.States.Clear();
            element.Bindings.Clear();
            element.Events.Clear();
            foreach (string name in element.Values.Select(v => v.Key).Where(n => kept.All(k => k.Name != n)).ToArray())
                element.Values.Remove(name);
            element.Type = UIElementType.Document;
            element.Style = UICatalog.DefaultStyle(UIElementType.Document);
            element.Document = guid;
            element.Overrides.Clear();
            element.Slots = inside.Slots.Where(s => !s.IsSelf && !s.IsItem).ToDictionary(s => s.Name, s => s.Name);
            return null;
        }

        // A copy next to it, with ids of its own; references between the copied elements point at the copies.
        public static UIElementData? Duplicate(UIDocumentData document, UIElementData element)
        {
            if (document.ParentOf(element) is not { } parent)
                return null;
            UIElementData copy = CopyOf(document, element);
            parent.Children.Insert(parent.Children.IndexOf(element) + 1, copy);
            return copy;
        }

        public static UIElementData CopyOf(UIDocumentData document, UIElementData element)
        {
            UIElementData copy = element.Clone(true);
            HashSet<string> names = document.Elements.Select(e => e.Name).ToHashSet();
            foreach (UIElementData made in copy.All())
            {
                if (made.Name.Length == 0 || names.Add(made.Name))
                    continue;
                string start = made.Name.TrimEnd("0123456789".ToCharArray()).TrimEnd();
                for (int number = 2; ; number++)
                    if (names.Add($"{start} {number}"))
                    {
                        made.Name = $"{start} {number}";
                        break;
                    }
            }
            return copy;
        }

        public static string? Rename(UIDocumentData document, UIElementData element, string name)
        {
            name = name.Trim();
            if (name.Length == 0)
                return "a name can't be empty";
            if (document.Elements.Any(e => !ReferenceEquals(e, element) && e.Name == name))
                return $"another element is named {name}";
            element.Name = name;
            return null;
        }

        // Sets or (value null) clears one value; state "Normal" or empty for the plain one. The value is checked first.
        public static string? Set(UIDocumentData document, UIElementData element, string state, string property, JsonNode? value, UITheme? theme = null)
        {
            bool stated = state.Length > 0 && state != nameof(UIState.Normal);
            if (UICatalog.Find(property) is not { } def)
                return $"there is no property \"{property}\"";
            if (def.Has(UIPropertyFlags.Internal) || !def.IsFor(element.Type))
                return $"a {element.Type} has no {def.Name}";
            if (stated && !def.Has(UIPropertyFlags.Styled))
                return $"{def.Name} can't differ by state";
            JsonObject values = element.Values;
            if (stated && !element.States.TryGetValue(state, out values!))
            {
                if (value is null)
                    return null;
                values = new JsonObject();
            }
            if (value is null)
            {
                values.Remove(def.Name);
                if (stated && values.Count == 0)
                    element.States.Remove(state);
                return null;
            }
            JsonNode saved = value;
            if (def.Kind == UIValueKind.Element)
            {
                if (value is not JsonValue text || !text.TryGetValue(out string? key) || document.FindByIdOrName(key) is not { } target)
                    return $"{def.Name} needs the id or name of an element";
                saved = target.Id;
            }
            else
            {
                string? error;
                bool read = theme is not null ? theme.TryRead(def, value, out UIValue checkedValue, out error) : UICatalog.TryRead(def, value, out checkedValue, out error);
                if (!read && (theme is not null || UICatalog.TokenOf(def, value) is null))
                    return error;
                if (UICatalog.TokenOf(def, value) is null)
                    saved = UICatalog.Write(def, checkedValue);
            }
            values[def.Name] = saved.DeepClone();
            if (stated)
                element.States[state] = values;
            return null;
        }

        public static UISlotData AddSlot(UIDocumentData document, string name, string type = "", bool item = false)
        {
            UISlotData slot = new() { Name = FreeSlot(document, name), Type = type, Kind = item ? UISlotData.ItemKind : UISlotData.ActorKind };
            document.Slots.Add(slot);
            return slot;
        }

        public static string FreeSlot(UIDocumentData document, string wanted)
        {
            string name = wanted;
            for (int number = 2; document.Slot(name) is not null; number++)
                name = $"{wanted} {number}";
            return name;
        }

        public static string? SlotNameError(UIDocumentData document, string name, UISlotData? own = null) =>
            name.Trim().Length == 0 ? "a slot needs a name"
            : name.IndexOfAny(['>', '{', '}', '.']) >= 0 ? "a slot's name can't have > { } . in it"
            : document.Slot(name) is { } other && !ReferenceEquals(other, own) ? $"another slot is named {name}" : null;

        // Renames it wherever the document reads or calls it.
        public static string? RenameSlot(UIDocumentData document, UISlotData slot, string name)
        {
            name = name.Trim();
            if (slot.IsSelf)
                return "Self always has this name";
            if (SlotNameError(document, name, slot) is { } error)
                return error;
            string old = slot.Name;
            slot.Name = name;
            string Path(string text) => UIPath.TryParse(text, out UIPath? path) && path.Slot == old ? path.WithSlot(name).ToString() : text;
            foreach (UIElementData element in document.Elements)
            {
                foreach (UIBindingData binding in element.Bindings.Values)
                    binding.From = Path(binding.From);
                foreach (string key in element.Events.Keys.ToArray())
                    element.Events[key] = Path(element.Events[key]);
                foreach (string property in new[] { nameof(UIProperty.Text), nameof(UIProperty.Placeholder) })
                    if (element.Values[property] is JsonValue value && value.TryGetValue(out string? text))
                        element.Values[property] = UITemplate.RenameSlot(text, old, name);
                if (element.Follow is { } follow && follow.Slot == old)
                    follow.Slot = name;
                foreach (string inner in element.Slots.Keys.ToArray())
                    if (element.Slots[inner] == old)
                        element.Slots[inner] = name;
            }
            return null;
        }

        // How many places of the document use a slot.
        public static int UsesOf(UIDocumentData document, UISlotData slot)
        {
            int uses = 0;
            bool Is(string text) => UIPath.TryParse(text, out UIPath? path) && path.Slot == slot.Name;
            foreach (UIElementData element in document.Elements)
            {
                uses += element.Bindings.Values.Count(b => Is(b.From)) + element.Events.Values.Count(Is) + element.Slots.Values.Count(s => s == slot.Name);
                uses += element.Follow?.Slot == slot.Name ? 1 : 0;
                foreach (string property in new[] { nameof(UIProperty.Text), nameof(UIProperty.Placeholder) })
                    if (element.Values[property] is JsonValue value && value.TryGetValue(out string? text))
                        uses += UITemplate.Parse(text).Parts.Count(p => p.Path?.Slot == slot.Name);
            }
            return uses;
        }

        public static string? RemoveSlot(UIDocumentData document, UISlotData slot)
        {
            if (slot.IsSelf)
                return "Self can't be removed";
            document.Slots.Remove(slot);
            return null;
        }

        // Binds a property, "Items" of a List, or "State.<name>"; from empty removes the binding.
        public static string? Bind(UIDocumentData document, UIElementData element, string target, string from, JsonNode? fallback = null, JsonNode? preview = null, bool twoWay = false)
        {
            if (from.Length == 0)
                return element.Bindings.Remove(target) ? null : $"{target} isn't bound";
            if (target == "Items")
            {
                if (element.Type != UIElementType.List)
                    return "only a List has Items";
            }
            else if (target.StartsWith("State.", StringComparison.Ordinal))
            {
                if (target.Length == 6 || UICatalog.TryState(target[6..], out _))
                    return "a bound state needs a name of its own, such as State.Low";
            }
            else if (UICatalog.Find(target) is not { } def || !def.IsFor(element.Type) || def.Has(UIPropertyFlags.Internal) || def.Kind == UIValueKind.Element)
            {
                return $"a {element.Type} has no {target} to bind";
            }
            else
            {
                target = def.Name;
            }
            if (!UIPath.TryParse(from, out UIPath? path))
                return $"\"{from}\" isn't \"Slot > Component.Member\"";
            if (document.Slot(path.Slot) is null)
                return $"there is no slot \"{path.Slot}\"";
            element.Bindings[target] = new UIBindingData { From = path.ToString(), Fallback = fallback?.DeepClone(), Preview = preview?.DeepClone(), TwoWay = twoWay };
            return null;
        }

        // Another value for an element of the document that element shows, only there; value null goes back to that document's.
        public static string? Override(UIElementData element, UIDocumentData inside, string id, string property, JsonNode? value, UITheme? theme = null)
        {
            if (value is null)
            {
                if (element.Overrides.TryGetValue(id, out JsonObject? kept) && kept.Remove(property) && kept.Count == 0)
                    element.Overrides.Remove(id);
                return null;
            }
            if (inside.Find(id) is not { } target)
                return "that document no longer has the element";
            JsonNode saved = value;
            string name = property;
            if (property != "style")
            {
                UIElementData shown = target.Clone();
                if (Set(inside, shown, string.Empty, property, value, theme) is { } refused)
                    return refused;
                name = UICatalog.Find(property)!.Name;
                saved = shown.Values[name]!;
            }
            if (!element.Overrides.TryGetValue(id, out JsonObject? own))
                element.Overrides[id] = own = new JsonObject();
            own[name] = saved.DeepClone();
            return null;
        }

        // What an event calls, or the signal it sends ("signal:Play"); target empty removes it.
        public static string? Call(UIDocumentData document, UIElementData element, string name, string target)
        {
            if (!UIView.EventsOf(element.Type).Contains(name))
                return $"a {element.Type} has no event {name} ({string.Join(", ", UIView.EventsOf(element.Type))})";
            if (target.Length == 0)
            {
                element.Events.Remove(name);
                return null;
            }
            if (UISignal.TryParse(target, out string? signal))
            {
                if (document.Graph.Length == 0)
                    return "the document has no Choreo Graph to send a signal to";
                element.Events[name] = UISignal.Write(signal);
                return null;
            }
            if (!UIPath.TryParse(target, out UIPath? path))
                return $"\"{target}\" isn't \"Slot > Component.Method\" or \"signal:Name\"";
            if (document.Slot(path.Slot) is null)
                return $"there is no slot \"{path.Slot}\"";
            element.Events[name] = path.ToString();
            return null;
        }
    }

    // Every edit of a UI Theme.
    public static class UIThemeEdit
    {
        public static string? AddToken(UIThemeData theme, string name, UIValueKind kind, JsonNode? value, out UITokenData? token)
        {
            token = null;
            if (kind is not (UIValueKind.Color or UIValueKind.Number or UIValueKind.Font))
                return "a token is a Color, a Number or a Font";
            if (NameError(name, theme.Tokens.Select(t => t.Name)) is { } error)
                return error;
            UITokenData made = new() { Name = name.Trim(), Kind = kind, Value = UIThemeData.DefaultOf(kind) };
            if (value is not null && SetToken(made, value) is { } wrong)
                return wrong;
            theme.Tokens.Add(made);
            token = made;
            return null;
        }

        public static string? SetToken(UITokenData token, JsonNode value)
        {
            switch (token.Kind)
            {
                case UIValueKind.Color when UICatalog.TryColor(value, out UIValue color):
                    token.Value = UICatalog.WriteColor(color);
                    return null;
                case UIValueKind.Number when UICatalog.TryNumber(value, out float number):
                    token.Value = JSONNumber.Write(number);
                    return null;
                case UIValueKind.Font when value is JsonValue text && text.TryGetValue(out string? _):
                    token.Value = value.DeepClone();
                    return null;
                default:
                    return $"{token.Name} needs a {token.Kind}";
            }
        }

        public static string? RenameToken(UIThemeData theme, UITokenData token, string name)
        {
            if (NameError(name, theme.Tokens.Where(t => !ReferenceEquals(t, token)).Select(t => t.Name)) is { } error)
                return error;
            theme.RenameToken(token, name.Trim());
            return null;
        }

        public static string? AddStyle(UIThemeData theme, UITheme resolved, string name, string basedOn, UIElementType preview, out UIStyleData? style)
        {
            style = null;
            if (NameError(name, theme.Styles.Select(s => s.Name)) is { } error)
                return error;
            if (basedOn.Length > 0 && resolved.Style(basedOn) is null)
                return $"there is no style \"{basedOn}\" to be based on";
            style = new UIStyleData { Name = name.Trim(), BasedOn = basedOn, Preview = basedOn.Length > 0 ? resolved.Style(basedOn)!.Preview : preview };
            theme.Styles.Add(style);
            return null;
        }

        public static string? RenameStyle(UIThemeData theme, UIStyleData style, string name)
        {
            if (NameError(name, theme.Styles.Where(s => !ReferenceEquals(s, style)).Select(s => s.Name)) is { } error)
                return error;
            theme.RenameStyle(style, name.Trim());
            return null;
        }

        public static string? SetBasedOn(UITheme resolved, UIStyleData style, string basedOn)
        {
            if (basedOn.Length > 0)
            {
                if (resolved.Style(basedOn) is null)
                    return $"there is no style \"{basedOn}\"";
                if (basedOn == style.Name || resolved.StyleChain(basedOn).Any(s => s.Name == style.Name))
                    return $"{style.Name} would be based on itself";
            }
            style.BasedOn = basedOn;
            return null;
        }

        // value null clears it, so the style it is based on shows again.
        public static string? Set(UITheme resolved, UIStyleData style, string state, string property, JsonNode? value)
        {
            state = state.Length == 0 ? nameof(UIState.Normal) : state;
            if (UICatalog.Find(property) is not { } def || !def.Has(UIPropertyFlags.Styled))
                return $"a style has no \"{property}\"";
            if (value is null)
            {
                style.FindValues(state)?.Remove(def.Name);
                if (state != nameof(UIState.Normal) && style.FindValues(state) is { Count: 0 } && !style.StateTransitions.ContainsKey(state))
                    style.States.Remove(state);
                return null;
            }
            if (!resolved.TryRead(def, value, out UIValue read, out string? error))
                return error;
            style.ValuesOf(state)[def.Name] = UICatalog.TokenOf(def, value) is null ? UICatalog.Write(def, read) : value.DeepClone();
            return null;
        }

        private static string? NameError(string name, IEnumerable<string> taken) =>
            name.Trim().Length == 0 ? "a name can't be empty" : name.Trim()[0] == UICatalog.TokenMark ? "a name can't start with $"
            : taken.Contains(name.Trim()) ? $"{name.Trim()} already exists" : null;
    }
}
