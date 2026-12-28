// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.ui
{
    // Something wrong with a document or theme. An error stops it from being built.
    public readonly record struct UIIssue(string Where, string Message, bool Error = false)
    {
        public override string ToString() => Where.Length > 0 ? $"{Where}: {Message}" : Message;
    }

    // What the checks need to know from outside the file. Anything left null isn't checked.
    public sealed class UICheckContext
    {
        public UITheme? Theme;
        // A document placed in this one, by GUID text.
        public Func<string, UIDocumentData?>? Document;
        // The error of a path ("Player > Health.Fraction") for a slot, or null: slot, path, whether it is a method.
        public Func<UISlotData, UIPath, bool, string?>? Path;
        // Whether a component type key exists.
        public Func<string, bool>? Type;
        // Whether an image or font asset exists.
        public Func<string, bool>? Asset;
        // The signals of a Choreo Graph by its GUID text; null when they aren't known.
        public Func<string, IReadOnlyCollection<string>?>? Signals;
    }

    // The one list of what can be wrong, for the editors, the build and tools.
    public static class UICheck
    {
        public static List<UIIssue> Issues(UIDocumentData data, UICheckContext? context = null)
        {
            context ??= new UICheckContext();
            List<UIIssue> issues = new();
            HashSet<string> slotNames = new();
            foreach (UISlotData slot in data.Slots)
            {
                if (slot.Name.Length == 0 || slot.Name.IndexOfAny(['>', '{', '}', '.']) >= 0)
                    issues.Add(new UIIssue($"Slot {slot.Name}", "the name can't be empty or have > { } . in it", true));
                if (!slotNames.Add(slot.Name))
                    issues.Add(new UIIssue($"Slot {slot.Name}", "two slots have this name", true));
                if (slot.Type.Length > 0 && context.Type?.Invoke(slot.Type) == false)
                    issues.Add(new UIIssue($"Slot {slot.Name}", $"the component {slot.Type.Split(',')[0]} no longer exists"));
            }

            List<string> states = new();
            void Values(string where, UIElementData element, JsonObject values, bool state)
            {
                foreach ((string name, JsonNode? node) in values)
                {
                    if (name == "style" && !state)
                        continue;
                    if (UICatalog.Find(name) is not { } property)
                        issues.Add(new UIIssue(where, $"there is no property \"{name}\""));
                    else if (!property.IsFor(element.Type))
                        issues.Add(new UIIssue(where, $"a {element.Type} has no {name}"));
                    else if (state && !property.Has(UIPropertyFlags.Styled))
                        issues.Add(new UIIssue(where, $"{name} can't differ by state"));
                    else if (property.Kind == UIValueKind.Element)
                    {
                        if (node is not JsonValue id || !id.TryGetValue(out string? target) || data.Find(target) is null)
                            issues.Add(new UIIssue(where, $"{name} names an element that isn't here"));
                    }
                    else
                    {
                        string? error;
                        UIValue value;
                        if (context.Theme is { } theme)
                            theme.TryRead(property, node, out value, out error);
                        else if (UICatalog.TokenOf(property, node) is not null)
                            continue;
                        else
                            UICatalog.TryRead(property, node, out value, out error);
                        if (error is not null)
                            issues.Add(new UIIssue(where, error));
                        else if (property.Kind is UIValueKind.Image or UIValueKind.Font && value.Text is { Length: > 0 } asset && context.Asset?.Invoke(asset.Split('/')[0]) == false)
                            issues.Add(new UIIssue(where, $"the {(property.Kind == UIValueKind.Font ? "font" : "image")} of {name} is missing"));
                        else if (property.Id is UIProperty.Text or UIProperty.Placeholder && !state)
                            foreach (UITemplate.Part part in UITemplate.Parse(value.Text ?? string.Empty).Parts)
                                if (part.Path is not null)
                                    Path(where, part.Path, false);
                    }
                }
            }
            if (data.Graph.Length > 0 && context.Asset?.Invoke(data.Graph) == false)
                issues.Add(new UIIssue(string.Empty, "its Choreo Graph is missing"));
            if (data.Controls.Length > 0 && context.Asset?.Invoke(data.Controls) == false)
                issues.Add(new UIIssue(string.Empty, "its Control Profile is missing"));
            void Path(string where, UIPath path, bool method)
            {
                if (data.Slot(path.Slot) is not { } slot)
                    issues.Add(new UIIssue(where, $"there is no slot \"{path.Slot}\""));
                else if (context.Path?.Invoke(slot, path, method) is { } error)
                    issues.Add(new UIIssue(where, $"{path}: {error}"));
            }
            void State(string where, string name)
            {
                if (name.Length == 0)
                    issues.Add(new UIIssue(where, "a state has no name", true));
                else if (!UICatalog.TryState(name, out _) && !states.Contains(name))
                    states.Add(name);
            }

            foreach (UIElementData element in data.Elements)
            {
                string where = $"{element.Title} ({element.Id})";
                if (element.Children.Count > 0 && !UICatalog.HoldsChildren(element.Type))
                    issues.Add(new UIIssue(where, $"a {element.Type} can't have children", true));
                Values(where, element, element.Values, false);
                foreach ((string state, JsonObject values) in element.States)
                {
                    State(where, state);
                    Values($"{where} {state}", element, values, true);
                }
                if (element.Style.Length > 0 && context.Theme is { } theme && theme.Style(element.Style) is null)
                    issues.Add(new UIIssue(where, $"there is no style \"{element.Style}\" in the theme"));
                foreach ((string name, UIBindingData binding) in element.Bindings)
                {
                    if (name.StartsWith("State.", StringComparison.Ordinal))
                    {
                        State(where, name[6..]);
                        if (UICatalog.TryState(name[6..], out _))
                            issues.Add(new UIIssue(where, $"{name[6..]} is turned on by the input, not by a value"));
                    }
                    else if (name == "Items" ? element.Type != UIElementType.List : UICatalog.Find(name) is not { } property || !property.IsFor(element.Type))
                        issues.Add(new UIIssue(where, $"a {element.Type} has no {name} to bind"));
                    if (UIPath.TryParse(binding.From, out UIPath? path))
                        Path(where, path, false);
                    else
                        issues.Add(new UIIssue(where, $"{name} is bound to \"{binding.From}\", which isn't \"Slot > Component.Member\""));
                }
                foreach ((string name, string target) in element.Events)
                {
                    if (!UIView.EventsOf(element.Type).Contains(name))
                        issues.Add(new UIIssue(where, $"a {element.Type} has no event {name}"));
                    if (UISignal.TryParse(target, out string? signal))
                    {
                        if (data.Graph.Length == 0)
                            issues.Add(new UIIssue(where, $"{name} sends {signal}, but the document has no Choreo Graph"));
                        else if (context.Signals?.Invoke(data.Graph) is { } known && !known.Contains(signal))
                            issues.Add(new UIIssue(where, $"{name} sends {signal}, which isn't a signal of its Choreo Graph"));
                    }
                    else if (UIPath.TryParse(target, out UIPath? path))
                        Path(where, path, true);
                    else
                        issues.Add(new UIIssue(where, $"{name} calls \"{target}\", which isn't \"Slot > Component.Method\""));
                }
                if (element.Follow is { } follow)
                {
                    if (data.Slot(follow.Slot) is null)
                        issues.Add(new UIIssue(where, $"follows \"{follow.Slot}\", which isn't a slot"));
                    if (data.ParentOf(element)?.Type != UIElementType.Canvas)
                        issues.Add(new UIIssue(where, "only a child of a Canvas can follow an actor"));
                }
                if (element.Type is UIElementType.Document or UIElementType.List)
                {
                    if (element.Document.Length == 0)
                        issues.Add(new UIIssue(where, element.Type == UIElementType.List ? "no document is picked for its items" : "no document is picked"));
                    else if (context.Document is { } find)
                    {
                        UIDocumentData? inner = find(element.Document);
                        if (inner is null)
                            issues.Add(new UIIssue(where, "its document is missing"));
                        else
                            foreach ((string id, JsonObject values) in element.Overrides)
                                if (inner.Find(id) is not { } target)
                                    issues.Add(new UIIssue(where, $"changes the element {id}, which its document no longer has"));
                                else
                                    Values($"{where} / {target.Title}", target, values, false);
                    }
                }
                else if (element.Document.Length > 0)
                    issues.Add(new UIIssue(where, $"a {element.Type} doesn't show a document"));
            }
            if (states.Count > UITheme.MaximumStates)
                issues.Add(new UIIssue(string.Empty, $"{states.Count} states of its own, at most {UITheme.MaximumStates} work", true));
            return issues;
        }

        // theme: the theme with those it is based on, for tokens and styles that come from there.
        public static List<UIIssue> Issues(UIThemeData data, UITheme? theme = null, Func<string, bool>? asset = null)
        {
            theme ??= UITheme.Create(data);
            List<UIIssue> issues = new();
            HashSet<string> names = new();
            foreach (UITokenData token in data.Tokens)
            {
                string where = $"Token {token.Name}";
                if (token.Name.Length == 0 || token.Name[0] == UICatalog.TokenMark)
                    issues.Add(new UIIssue(where, "needs a name that doesn't start with $", true));
                if (!names.Add(token.Name))
                    issues.Add(new UIIssue(where, "two tokens have this name", true));
                bool fits = token.Kind switch
                {
                    UIValueKind.Color => UICatalog.TryColor(token.Value, out _),
                    UIValueKind.Number => UICatalog.TryNumber(token.Value, out _),
                    _ => token.Value is JsonValue text && text.TryGetValue(out string? font) && (font.Length == 0 || asset?.Invoke(font) != false),
                };
                if (!fits)
                    issues.Add(new UIIssue(where, token.Kind == UIValueKind.Font ? "its font is missing" : $"its value isn't a {token.Kind}"));
            }
            names.Clear();
            HashSet<string> states = new();
            foreach (UIStyleData style in data.Styles)
            {
                string where = $"Style {style.Name}";
                if (style.Name.Length == 0)
                    issues.Add(new UIIssue(where, "needs a name", true));
                if (!names.Add(style.Name))
                    issues.Add(new UIIssue(where, "two styles have this name", true));
                if (style.BasedOn.Length > 0 && theme.Style(style.BasedOn) is null)
                    issues.Add(new UIIssue(where, $"is based on \"{style.BasedOn}\", which doesn't exist"));
                List<UIStyleData> chain = theme.StyleChain(style.Name);
                if (chain.Count > 0 && chain[^1].BasedOn.Length > 0 && theme.Style(chain[^1].BasedOn) is not null)
                    issues.Add(new UIIssue(where, "is based on itself", true));
                foreach ((string state, JsonObject values) in style.States.Prepend(new(nameof(UIState.Normal), style.Values)))
                {
                    if (!UICatalog.TryState(state, out _))
                        states.Add(state);
                    foreach ((string name, JsonNode? node) in values)
                        if (UICatalog.Find(name) is not { } property || !property.Has(UIPropertyFlags.Styled))
                            issues.Add(new UIIssue($"{where} {state}", $"a style has no \"{name}\""));
                        else if (!theme.TryRead(property, node, out UIValue value, out string? error))
                            issues.Add(new UIIssue($"{where} {state}", error!));
                        else if (property.Kind is UIValueKind.Image or UIValueKind.Font && value.Text is { Length: > 0 } used && asset?.Invoke(used.Split('/')[0]) == false)
                            issues.Add(new UIIssue($"{where} {state}", $"the asset of {name} is missing"));
                }
            }
            if (states.Count > UITheme.MaximumStates)
                issues.Add(new UIIssue(string.Empty, $"{states.Count} states of its own, at most {UITheme.MaximumStates} work", true));
            return issues;
        }
    }
}
