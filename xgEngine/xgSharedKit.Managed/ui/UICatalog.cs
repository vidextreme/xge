// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;

namespace xg.ui
{
    // A property an element can have, as the engine lists it (xgUIProperties.cpp).
    public sealed record UIPropertyDef
    {
        public UIProperty Id { get; init; }
        public UIValueKind Kind { get; init; }
        public UIPropertyCard Card { get; init; }
        public UIPropertyFlags Flags { get; init; }
        public uint Types { get; init; }
        public float Minimum { get; init; }
        public float Maximum { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public string Tooltip { get; init; } = string.Empty;
        public string[] Choices { get; init; } = Array.Empty<string>();

        public bool Has(UIPropertyFlags flag) => (Flags & flag) != 0;
        public bool IsFor(UIElementType type) => (Types & (1u << (int)type)) != 0;
        public bool IsText => Kind is UIValueKind.Text or UIValueKind.Image or UIValueKind.Font;
        public bool IsWhole => Id is UIProperty.Columns or UIProperty.MaxLines or UIProperty.MaxLength;
    }

    // The value of a property as the engine takes it: numbers, or a text.
    public struct UIValue : IEquatable<UIValue>
    {
        public float X;
        public float Y;
        public float Z;
        public float W;
        public string? Text;

        public static UIValue Of(float x) => new() { X = x };
        public static UIValue Of(bool on) => new() { X = on ? 1.0f : 0.0f };
        public static UIValue Of(string text) => new() { Text = text };
        public static UIValue Of(float r, float g, float b, float a) => new() { X = r, Y = g, Z = b, W = a };

        public readonly bool Equals(UIValue other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W) && Text == other.Text;
        public override readonly bool Equals(object? obj) => obj is UIValue other && Equals(other);
        public override readonly int GetHashCode() => HashCode.Combine(X, Y, Z, W, Text);
    }

    // The element types and properties, and how their values are written in files.
    public static unsafe class UICatalog
    {
        public const char TokenMark = '$';

        private static UIPropertyDef[]? _properties;
        private static Dictionary<string, UIPropertyDef>? _byName;

        public static IReadOnlyList<UIPropertyDef> Properties => _properties ??= Read();

        public static IEnumerable<UIElementType> Types => Enum.GetValues<UIElementType>().Where(t => t != UIElementType.Count);

        public static UIPropertyDef Get(UIProperty property) => Properties[(int)property];

        public static UIPropertyDef? Find(string name)
        {
            _byName ??= Properties.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            return _byName.GetValueOrDefault(name);
        }

        public static bool TryType(string? name, out UIElementType type) => Enum.TryParse(name, true, out type) && type < UIElementType.Count && !char.IsDigit(name![0]);

        // Normal, Hover, ... or None for a state a style or document names itself.
        public static bool TryState(string? name, out UIState state)
        {
            state = UIState.Normal;
            if (string.IsNullOrEmpty(name) || char.IsDigit(name[0]))
                return false;
            if (name.Equals("Off", StringComparison.OrdinalIgnoreCase))
                name = nameof(UIState.Disabled);
            return Enum.TryParse(name, true, out state) && state is UIState.Normal or UIState.Checked or UIState.Focus or UIState.Hover or UIState.Pressed or UIState.Disabled;
        }

        public static readonly string[] BuiltInStates = { "Hover", "Pressed", "Focus", "Checked", "Disabled" };

        // Elements that have children in the file.
        public static bool HoldsChildren(UIElementType type) => type is UIElementType.Canvas or UIElementType.Row or UIElementType.Column
            or UIElementType.Grid or UIElementType.Stack or UIElementType.Scroll or UIElementType.Button;

        public static string Describe(UIElementType type) => type switch
        {
            UIElementType.Canvas => "Places its children freely, by their anchors",
            UIElementType.Row => "Children side by side",
            UIElementType.Column => "Children below each other",
            UIElementType.Grid => "Equal columns, rows as high as their highest child",
            UIElementType.Stack => "Children on top of each other",
            UIElementType.Scroll => "Children that are longer than what is shown of them",
            UIElementType.List => "One document per item of a list, only the visible ones",
            UIElementType.Text => "A text",
            UIElementType.Image => "A picture",
            UIElementType.Button => "Can be clicked; shows a text, or its children",
            UIElementType.Progress => "A bar filled up to a value",
            UIElementType.Slider => "A value set by dragging",
            UIElementType.Toggle => "On or off",
            UIElementType.Input => "A line to type in",
            UIElementType.InputIcon => "The key or button of a control, for the device used last",
            UIElementType.Document => "Another UI Document inside this one",
            _ => string.Empty,
        };

        // The style a new element of the type gets, when the theme has it.
        public static string DefaultStyle(UIElementType type) => type switch
        {
            UIElementType.Button => "Button.Main",
            UIElementType.Text => "Text.Body",
            UIElementType.Progress => "Bar.Main",
            UIElementType.Slider or UIElementType.Toggle or UIElementType.Input => "Control.Basic",
            UIElementType.InputIcon => "Control.Key",
            _ => string.Empty,
        };

        public static UIValue DefaultOf(UIElementType type, UIProperty property)
        {
            if (Get(property).IsText)
                return UIValue.Of(string.Empty);
            float* value = stackalloc float[4];
            UINative.XG_UIGetPropertyDefault(type, property, value);
            return UIValue.Of(value[0], value[1], value[2], value[3]);
        }

        // The token a saved value stands for, or null for a literal. Texts can't be tokens.
        public static string? TokenOf(UIPropertyDef property, JsonNode? node) =>
            property.Kind is not (UIValueKind.Text or UIValueKind.Element) && node is JsonValue value && value.TryGetValue(out string? text) && text.Length > 1 && text[0] == TokenMark ? text[1..] : null;

        // Reads a literal. Element references give the element's id as text. error says what is wrong with it.
        public static bool TryRead(UIPropertyDef property, JsonNode? node, out UIValue value, out string? error)
        {
            value = default;
            error = null;
            switch (property.Kind)
            {
                case UIValueKind.Number:
                    if (!TryNumber(node, out value.X))
                        error = $"{property.Name} needs a number";
                    else if (value.X < property.Minimum || value.X > property.Maximum)
                        error = $"{property.Name} must be between {Short(property.Minimum)} and {Short(property.Maximum)}";
                    break;
                case UIValueKind.Bool:
                    if (node is JsonValue flag && flag.TryGetValue(out bool on))
                        value = UIValue.Of(on);
                    else
                        error = $"{property.Name} needs true or false";
                    break;
                case UIValueKind.Choice:
                    int index = node is JsonValue choice && choice.TryGetValue(out string? name) ? ChoiceOf(property, name) : -1;
                    value.X = index;
                    if (index < 0)
                        error = $"{property.Name} is one of {string.Join(", ", property.Choices)}";
                    break;
                case UIValueKind.Color:
                    if (!TryColor(node, out value))
                        error = $"{property.Name} needs a colour: \"#rrggbb\", \"#rrggbbaa\" or [r, g, b, a]";
                    break;
                default:
                    if (node is JsonValue text && text.TryGetValue(out string? content))
                        value.Text = content;
                    else
                        error = $"{property.Name} needs a text";
                    break;
            }
            return error is null;
        }

        public static int ChoiceOf(UIPropertyDef property, string name)
        {
            string plain = name.Replace(" ", string.Empty);
            return Array.FindIndex(property.Choices, c => c.Replace(" ", string.Empty).Equals(plain, StringComparison.OrdinalIgnoreCase));
        }

        public static JsonNode Write(UIPropertyDef property, in UIValue value) => property.Kind switch
        {
            UIValueKind.Number => JSONNumber.Write(value.X),
            UIValueKind.Bool => JsonValue.Create(value.X != 0.0f),
            UIValueKind.Choice => JsonValue.Create(property.Choices.Length > 0 ? property.Choices[Math.Clamp((int)value.X, 0, property.Choices.Length - 1)] : string.Empty),
            UIValueKind.Color => WriteColor(value),
            _ => JsonValue.Create(value.Text ?? string.Empty),
        };

        // "#rrggbb[aa]" when that is exact, else [r, g, b, a].
        public static JsonNode WriteColor(in UIValue color)
        {
            Span<float> parts = stackalloc float[] { color.X, color.Y, color.Z, color.W };
            string text = "#";
            for (int i = 0; i < 4; i++)
            {
                float whole = MathF.Round(parts[i] * 255.0f);
                if (whole < 0.0f || whole > 255.0f || MathF.Abs(whole / 255.0f - parts[i]) > 0.0002f)
                    return new JsonArray(JSONNumber.Write(color.X), JSONNumber.Write(color.Y), JSONNumber.Write(color.Z), JSONNumber.Write(color.W));
                if (i < 3 || whole < 255.0f)
                    text += ((int)whole).ToString("x2");
            }
            return JsonValue.Create(text);
        }

        public static bool TryColor(JsonNode? node, out UIValue color)
        {
            color = default;
            if (node is JsonArray { Count: 3 or 4 } list)
            {
                float[] parts = { 0.0f, 0.0f, 0.0f, 1.0f };
                for (int i = 0; i < list.Count; i++)
                    if (!TryNumber(list[i], out parts[i]))
                        return false;
                color = UIValue.Of(parts[0], parts[1], parts[2], parts[3]);
                return true;
            }
            if (node is not JsonValue value || !value.TryGetValue(out string? text) || text.Length is not (7 or 9) || text[0] != '#'
                || !uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits))
                return false;
            if (text.Length == 7)
                bits = bits << 8 | 0xffu;
            color = UIValue.Of((bits >> 24) / 255.0f, (bits >> 16 & 0xff) / 255.0f, (bits >> 8 & 0xff) / 255.0f, (bits & 0xff) / 255.0f);
            return true;
        }

        public static bool TryNumber(JsonNode? node, out float number)
        {
            if (node is JsonValue flag && flag.TryGetValue(out bool on))
            {
                number = on ? 1 : 0;
                return true;
            }
            number = 0.0f;
            if (node is not JsonValue value || value.GetValueKind() != System.Text.Json.JsonValueKind.Number)
                return false;
            number = JSONNumber.ReadSingle(node);
            return float.IsFinite(number);
        }

        private static string Short(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static UIPropertyDef[] Read()
        {
            UIPropertyDef[] properties = new UIPropertyDef[(int)UIProperty.Count];
            for (int i = 0; i < properties.Length; i++)
            {
                UINative.PropertyInfoAbi* info = UINative.XG_UIGetPropertyInfo((uint)i);
                string choices = Marshal.PtrToStringUTF8(info->Choices) ?? string.Empty;
                properties[i] = new UIPropertyDef
                {
                    Id = info->Id,
                    Kind = info->Kind,
                    Card = info->Card,
                    Flags = info->Flags,
                    Types = info->Types,
                    Minimum = info->Minimum,
                    Maximum = info->Maximum,
                    Name = Marshal.PtrToStringUTF8(info->Name) ?? string.Empty,
                    Label = Marshal.PtrToStringUTF8(info->Label) ?? string.Empty,
                    Tooltip = Marshal.PtrToStringUTF8(info->Tooltip) ?? string.Empty,
                    Choices = choices.Length > 0 ? choices.Split('|') : Array.Empty<string>(),
                };
            }
            return properties;
        }
    }
}
