// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // Number fields (float, double, integers, Vector2/3/4, Color) drawn by the kit's number row: [NotchTags] puts a tag in
    // front of each element, [Range] clamps and draws a range line per element, Color and [ColorField] add a swatch.
    public static class NumberFieldDrawing
    {
        public static NumberFieldStyle StyleOf(SerializedProperty property, NumberFieldFlags flags = NumberFieldFlags.None, string? defaultTags = null)
        {
            NumberFieldStyle style = new() { Flags = flags, NotchTags = property.GetAttribute<NotchTagsAttribute>()?.Tags ?? defaultTags };
            if (property.GetAttribute<RangeAttribute>() is RangeAttribute range && range.Max > range.Min)
            {
                style.Flags |= NumberFieldFlags.Range;
                style.Min = range.Min;
                style.Max = range.Max;
            }
            return style;
        }

        // Draws the property if it is a number type; returns false for other types.
        public static bool Draw(SerializedProperty property, string label)
        {
            Type type = property.FieldType;
            object? value = property.Value;
            Span<float> v = stackalloc float[4];
            if (type == typeof(float) || type == typeof(double))
            {
                v[0] = property.FloatValue;
                if (Gui.Field(label, v[..1], StyleOf(property)))
                    property.Value = type == typeof(double) ? (double)v[0] : v[0];
                return true;
            }
            if (type == typeof(int) || type == typeof(short) || type == typeof(byte) || type == typeof(uint))
            {
                v[0] = property.IntValue;
                if (Gui.Field(label, v[..1], StyleOf(property, NumberFieldFlags.Integer)))
                    property.Value = (int)MathF.Round(v[0]);
                return true;
            }
            if (value is Vector2 v2)
            {
                v[0] = v2.x; v[1] = v2.y;
                if (Gui.Field(label, v[..2], StyleOf(property)))
                    Set(property, v[..2], new Vector2(v[0], v[1]), [v2.x, v2.y]);
                return true;
            }
            if (value is Vector3 v3)
            {
                bool color = property.GetAttribute<ColorFieldAttribute>() is not null;
                v[0] = v3.x; v[1] = v3.y; v[2] = v3.z;
                if (Gui.Field(label, v[..3], color ? ColorStyle(property, "r,g,b") : StyleOf(property)))
                    Set(property, v[..3], new Vector3(v[0], v[1], v[2]), [v3.x, v3.y, v3.z]);
                return true;
            }
            if (value is Vector4 v4)
            {
                bool color = property.GetAttribute<ColorFieldAttribute>() is not null;
                v[0] = v4.x; v[1] = v4.y; v[2] = v4.z; v[3] = v4.w;
                if (Gui.Field(label, v, color ? ColorStyle(property, "r,g,b,a") : StyleOf(property)))
                    Set(property, v, new Vector4(v[0], v[1], v[2], v[3]), [v4.x, v4.y, v4.z, v4.w]);
                return true;
            }
            if (value is Color c)
            {
                v[0] = c.r; v[1] = c.g; v[2] = c.b; v[3] = c.a;
                if (Gui.Field(label, v, ColorStyle(property, "r,g,b,a")))
                    Set(property, v, new Color(v[0], v[1], v[2], v[3]), [c.r, c.g, c.b, c.a]);
                return true;
            }
            return false;
        }

        // A vector or colour edit: one target gets the whole value, several get only the elements that changed.
        private static void Set(SerializedProperty property, ReadOnlySpan<float> values, object whole, float[] before)
        {
            if (!property.HasMultipleTargets)
            {
                property.Value = whole;
                return;
            }
            uint mask = 0;
            for (int i = 0; i < values.Length; i++)
                if (!values[i].Equals(before[i]))
                    mask |= 1u << i;
            property.SetElements(values, mask);
        }

        private static NumberFieldStyle ColorStyle(SerializedProperty property, string tags)
        {
            NumberFieldStyle style = StyleOf(property, NumberFieldFlags.Color, tags);
            if ((style.Flags & NumberFieldFlags.Range) == 0)
            {
                style.Flags |= NumberFieldFlags.Range;
                style.Min = 0.0f;
                style.Max = 1.0f;
            }
            return style;
        }
    }

    [CustomPropertyDrawer(typeof(float))]
    [CustomPropertyDrawer(typeof(double))]
    [CustomPropertyDrawer(typeof(int))]
    [CustomPropertyDrawer(typeof(short))]
    [CustomPropertyDrawer(typeof(byte))]
    [CustomPropertyDrawer(typeof(uint))]
    [CustomPropertyDrawer(typeof(Vector2))]
    [CustomPropertyDrawer(typeof(Vector3))]
    [CustomPropertyDrawer(typeof(Vector4))]
    [CustomPropertyDrawer(typeof(Color))]
    public sealed class NumberDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            if (!NumberFieldDrawing.Draw(property, label))
                Gui.PropertyLabel(label, property.Value?.ToString() ?? "null");
        }
    }

    [CustomPropertyDrawer(typeof(bool))]
    public sealed class BoolDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            bool value = property.BoolValue;
            if (Gui.Checkbox(label, ref value))
                property.BoolValue = value;
        }
    }

    [CustomPropertyDrawer(typeof(string))]
    public sealed class StringDrawer : PropertyDrawer
    {
        private readonly TextBuffer _text = new(256);
        private string? _shown;

        public override void OnGUI(SerializedProperty property, string label)
        {
            string value = property.HasMultipleTargets && property.HasMixedValue ? string.Empty : property.StringValue;
            if (value != _shown)
            {
                _text.Text = value;
                _shown = value;
            }
            if (Gui.Field(label, _text))
            {
                _shown = _text.Text;
                property.StringValue = _shown;
            }
        }
    }

    // Enums: a combo, or for [Flags] enums a field listing the set flags whose popup toggles each one. With
    // several targets "(some)" marks flags that only some of them have, and a click changes only that flag in each.
    [CustomPropertyDrawer(typeof(Enum), true)]
    public sealed class EnumDrawer : PropertyDrawer
    {
        private readonly FlagsField _flags = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            if (property.FieldType.IsDefined(typeof(FlagsAttribute), false))
            {
                DrawFlags(property, label);
                return;
            }
            int index = property.EnumIndex;
            if (Gui.Combo(label, ref index, property.EnumLabels, EnumCards.Of(property.FieldType)))
                property.EnumIndex = index;
        }

        private void DrawFlags(SerializedProperty property, string label)
        {
            Type type = property.FieldType;
            (ulong value, ulong any) = property.FlagBits;
            List<(string Name, ulong Bit)> flags = new();
            string? noneName = null;
            foreach (string name in Enum.GetNames(type))
            {
                ulong bit = SerializedProperty.BitsOf(Enum.Parse(type, name));
                if (bit == 0)
                    noneName ??= SerializedProperty.Nicify(name);
                else if ((bit & (bit - 1)) == 0)
                    flags.Add((SerializedProperty.Nicify(name), bit));
            }
            _flags.Draw(property.Name, label, flags, noneName, value, any, property.SetFlagBits);
        }
    }

    // A field that lists the set flags and opens a popup that toggles each one.
    internal sealed class FlagsField
    {
        private const float PopupWidth = 220.0f;
        private const float RowHeight = 22.0f;
        private bool _open;
        private Vector2 _popupPosition;

        // value: the bits set in every target, any: in at least one.
        public void Draw(string id, string label, List<(string Name, ulong Bit)> flags, string? noneName, ulong value, ulong any, Action<ulong, bool> setBits, string? allName = null,
            Func<ulong, NodeLabelLook>? look = null)
        {
            List<string> set = flags.Where(f => (any & f.Bit) != 0).Select(f => (value & f.Bit) != 0 ? f.Name : $"{f.Name} (some)").ToList();
            ulong known = flags.Aggregate(0UL, (all, f) => all | f.Bit);
            if ((any & ~known) != 0)
                set.Add($"0x{any & ~known:X}");
            string text = set.Count == 0 ? noneName ?? "None" : allName is not null && (value & known) == known ? allName : string.Join(", ", set);
            string tooltip = set.Count == 0 ? "No flags set; click to pick" : string.Join("\n", set);
            using (Gui.Id(id))
            {
                Result row = Gui.PickerField(label, text, Icon.None, Style.Color(StyleColor.Icon), null, null, _open);
                Gui.Tooltip(tooltip);
                if ((row & Result.Clicked) != 0)
                {
                    Rect item = Gui.ItemRect;
                    _popupPosition = new Vector2(MathF.Max(item.max.x - PopupWidth, item.min.x), item.max.y + 2.0f);
                    Gui.OpenPopup("##flags");
                }
                using var popup = Gui.Popup("##flags", _popupPosition, new Vector2(PopupWidth, 0.0f), 4.0f);
                _open = popup.IsOpen;
                if (!popup.IsOpen)
                    return;
                int rows = flags.Count + 1;
                float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
                using (var canvas = Gui.Canvas("##flag_rows", new Vector2(width, rows * (RowHeight + 2.0f))))
                {
                    Painter draw = canvas.Draw;
                    if (ToggleButton.Draw(draw, "##none", Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Icon.None, null, noneName ?? "None", null,
                            "Clear every flag", any == 0, any != 0, ToggleDot.Radio).Clicked())
                        setBits(ulong.MaxValue, false);
                    for (int i = 0; i < flags.Count; i++)
                    {
                        (string name, ulong bit) = flags[i];
                        bool on = (value & bit) != 0;
                        bool some = !on && (any & bit) != 0;
                        Rect rect = Rect.FromXYWH(0.0f, (i + 1) * (RowHeight + 2.0f), width, RowHeight);
                        string what = on ? $"Clear {name}" : some ? $"Only some have {name}. Click to set it for all" : $"Set {name}";
                        ToggleDot dot = some ? ToggleDot.Mixed : ToggleDot.Check;
                        if (look is not null ? NodeLabelRow.Draw(draw, "##flag" + i, rect, look(bit), name, what, on, dot)
                                : ToggleButton.Draw(draw, "##flag" + i, rect, Icon.None, null, name, null, what, on, true, dot).Clicked())
                            setBits(bit, !on);
                    }
                }
            }
        }
    }

    // [Range(min, max)] on a number field (float, int, Vector2/3/4, Color): clamped, with a range line per element.
    [CustomPropertyDrawer(typeof(RangeAttribute))]
    public sealed class RangeDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            if (!NumberFieldDrawing.Draw(property, label))
                Gui.PropertyLabel(label, property.Value?.ToString() ?? "null");
        }
    }

    // [PhysicsLayer] on a uint: the 32 collision layers by name (unnamed ones as "Layer N").
    [CustomPropertyDrawer(typeof(PhysicsLayerAttribute))]
    public sealed class PhysicsLayerDrawer : PropertyDrawer
    {
        private readonly string[] _names = new string[PhysicsProjectSettings.LayerCount];

        public override void OnGUI(SerializedProperty property, string label)
        {
            LayerProjectSettings settings = LayerProjectSettings.Active;
            for (int i = 0; i < _names.Length; i++)
                _names[i] = $"{i}: {settings.Name(i)}";
            int index = Math.Clamp(property.IntValue, 0, _names.Length - 1);
            if (Gui.Combo(label, ref index, _names))
                property.Value = System.Convert.ChangeType((uint)index, property.FieldType);
            Gui.Tooltip("The collision layer; Project Settings > Layers names them and Physics says which collide");
        }
    }

    // [PhysicsLayers] on a uint: one bit per collision layer, named ones and those that are set.
    [CustomPropertyDrawer(typeof(PhysicsLayersAttribute))]
    public sealed class PhysicsLayersDrawer : PropertyDrawer
    {
        private readonly FlagsField _flags = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            LayerProjectSettings settings = LayerProjectSettings.Active;
            uint value = property.Value is uint bits ? bits : 0;
            List<(string, ulong)> layers = new();
            for (int i = 0; i < PhysicsProjectSettings.LayerCount; i++)
                if (settings.IsListed(i) || value != uint.MaxValue && (value & 1u << i) != 0)
                    layers.Add(($"{i}: {settings.Name(i)}", 1ul << i));
            _flags.Draw(property.Name, label, layers, "None", value, value, (bit, on) => property.Value = bit == ulong.MaxValue ? 0u : on ? value | (uint)bit : value & ~(uint)bit, "All",
                bit => NodeLabelLook.OfLayer(System.Numerics.BitOperations.TrailingZeroCount(bit)));
        }
    }

    // Nested structs: a foldout, then the struct's fields indented below it.
    public sealed class StructDrawer : PropertyDrawer
    {
        private bool _open = true;

        public override void OnGUI(SerializedProperty property, string label)
        {
            if (!Gui.Foldout(label, ref _open))
                return;
            using (Gui.Horizontal(0.0f))
            {
                Gui.Space(14.0f);
                using (Gui.Vertical())
                {
                    foreach (SerializedProperty child in property.Children)
                        if (child.IsShown)
                            EditorGUI.PropertyField(child);
                }
            }
        }
    }

    // Fallback for field types without a drawer: shows the value as text.
    public sealed class ValueLabelDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
            Gui.PropertyLabel(label, property.Value?.ToString() ?? "null");
        }
    }
}
