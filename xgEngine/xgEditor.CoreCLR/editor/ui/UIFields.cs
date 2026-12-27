// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // How elements look in the UI editors.
    internal static class UILook
    {
        public static readonly Color32 Slot = new(127, 185, 138, 255);
        public static readonly Color32 LayoutColor = new(224, 160, 90, 255);
        public static readonly Color32 BasicColor = new(120, 170, 230, 255);

        public static readonly UIElementType[] Containers = { UIElementType.Canvas, UIElementType.Row, UIElementType.Column, UIElementType.Grid, UIElementType.Stack, UIElementType.Scroll };

        // The palette, group by group.
        public static readonly (string Name, UIElementType[] Types)[] Groups =
        {
            ("Layout", new[] { UIElementType.Canvas, UIElementType.Row, UIElementType.Column, UIElementType.Grid, UIElementType.Stack, UIElementType.Scroll, UIElementType.List }),
            ("Basic", new[] { UIElementType.Text, UIElementType.Image, UIElementType.Button, UIElementType.Progress, UIElementType.Slider, UIElementType.Toggle, UIElementType.Input, UIElementType.InputIcon, UIElementType.Document }),
        };

        public static Icon IconOf(UIElementType type) => type switch
        {
            UIElementType.Canvas => Icon.UICanvas,
            UIElementType.Row => Icon.UIRow,
            UIElementType.Column => Icon.UIColumn,
            UIElementType.Grid => Icon.UIGrid,
            UIElementType.Stack => Icon.UIStack,
            UIElementType.Scroll => Icon.UIScroll,
            UIElementType.List => Icon.UIList,
            UIElementType.Text => Icon.UIText,
            UIElementType.Image => Icon.Image,
            UIElementType.Button => Icon.UIButton,
            UIElementType.Progress => Icon.UIProgress,
            UIElementType.Slider => Icon.UISlider,
            UIElementType.Toggle => Icon.UIToggle,
            UIElementType.Input => Icon.UIInput,
            UIElementType.InputIcon => Icon.Keyboard,
            _ => Icon.UIDocument,
        };

        public static Color32 ColorOf(UIElementType type) => type <= UIElementType.List ? LayoutColor : BasicColor;

        public static string NameOf(UIElementType type) => type switch
        {
            UIElementType.Input => "Text Input",
            UIElementType.InputIcon => "Input Icon",
            _ => type.ToString(),
        };

        // A state as its button shows it.
        public static string NameOf(string state) => state switch
        {
            "Pressed" => "Press",
            "Disabled" => "Off",
            _ => state,
        };

        public static Color32 ToColor32(in UIValue value)
        {
            static byte Part(float x) => (byte)Math.Clamp(MathF.Round(x * 255.0f), 0.0f, 255.0f);
            return new Color32(Part(value.X), Part(value.Y), Part(value.Z), Part(value.W));
        }
    }

    // Rows for the values of elements, styles and tokens, over the property drawers. One per panel.
    internal sealed class UIFields
    {
        private sealed class Limits(float minimum, float maximum) : ICustomAttributeProvider
        {
            private readonly object[] _attributes = { new RangeAttribute(minimum, maximum) };

            public object[] GetCustomAttributes(bool inherit) => _attributes;
            public object[] GetCustomAttributes(Type type, bool inherit) => _attributes.Where(type.IsInstanceOfType).ToArray();
            public bool IsDefined(Type type, bool inherit) => _attributes.Any(type.IsInstanceOfType);
        }

        private static readonly Limits _unit = new(0.0f, 1.0f);
        private readonly Dictionary<string, AssetPicker> _pickers = new();

        // An asset by GUID; true when another one was picked.
        public bool Asset(string id, string label, string kind, string guid, out string picked, Func<AssetChoice, bool>? filter = null)
        {
            if (!_pickers.TryGetValue(id, out AssetPicker? picker))
                _pickers[id] = picker = new AssetPicker { ThumbnailSize = 24.0f };
            picker.Filter = filter;
            picked = guid;
            return picker.Field(id, label, kind, ref picked);
        }

        // One value that isn't a token; true when the user changed it.
        public bool Value(string id, UIPropertyDef def, string label, JsonNode? value, out JsonNode? edited)
        {
            edited = null;
            UICatalog.TryRead(def, value, out UIValue read, out _);
            switch (def.Kind)
            {
                case UIValueKind.Color:
                    return Color(id, label, value, out edited);
                case UIValueKind.Bool:
                {
                    if (!Drawn(id, label, typeof(bool), null, read.X != 0.0f, out object? on))
                        return false;
                    edited = (bool)on!;
                    return true;
                }
                case UIValueKind.Choice:
                {
                    int at = (int)read.X;
                    bool changed;
                    if (def.Choices.Length <= 4)
                        changed = Radio(def.Name, label, at, def.Choices, def.Tooltip, out at);
                    else
                        using (EditorGUI.NamedRow(def.Name))
                            changed = ChoreoFields.Combo(label, at, def.Choices, out at);
                    if (changed)
                        edited = UICatalog.Write(def, UIValue.Of(at));
                    return changed;
                }
                case UIValueKind.Image:
                case UIValueKind.Font:
                    using (EditorGUI.NamedRow(def.Name))
                    {
                        if (!Asset(id, label, def.Kind == UIValueKind.Font ? "font" : "image", read.Text ?? string.Empty, out string guid))
                            return false;
                        edited = guid;
                        return true;
                    }
                case UIValueKind.Text:
                {
                    string text = value is JsonValue known && known.TryGetValue(out string? words) ? words : string.Empty;
                    using (EditorGUI.NamedRow(def.Name))
                    {
                        if (!ChoreoFields.Text(id, label, text, out string typed, 1024))
                            return false;
                        edited = typed;
                        return true;
                    }
                }
                default:
                    if (def.IsWhole)
                    {
                        if (!Drawn(id, label, typeof(int), null, (int)read.X, out object? whole))
                            return false;
                        edited = Math.Clamp((int)whole!, (int)def.Minimum, (int)def.Maximum);
                        return true;
                    }
                    if (!Drawn(id, label, typeof(float), def.Minimum == 0.0f && def.Maximum == 1.0f ? _unit : null, read.X, out object? number))
                        return false;
                    edited = UICatalog.Write(def, UIValue.Of(Math.Clamp((float)number!, def.Minimum, def.Maximum)));
                    return true;
            }
        }

        public bool Color(string id, string label, JsonNode? value, out JsonNode? edited)
        {
            edited = null;
            UICatalog.TryColor(value, out UIValue color);
            if (!Drawn(id, label, typeof(Color), null, new Color(color.X, color.Y, color.Z, color.W), out object? picked) || picked is not Color made)
                return false;
            edited = UICatalog.WriteColor(UIValue.Of(made.r, made.g, made.b, made.a));
            return true;
        }

        private static bool Drawn(string id, string label, Type type, ICustomAttributeProvider? attributes, object value, out object? edited)
        {
            ValueHolder holder = new() { Value = value };
            string name = id[(id.LastIndexOf('/') + 1)..];
            using (Gui.Id(id))
                EditorGUI.PropertyField(ValueProperty.Create(holder, name, type, attributes), label);
            edited = holder.Value;
            return !Equals(edited, value);
        }

        // A labelled row of buttons of which one is on.
        public static bool Radio(string field, string label, int current, IReadOnlyList<string> choices, string? tooltip, out int picked)
        {
            picked = current;
            float indent = EditorGUI.FieldIndent(field);
            using (EditorGUI.NamedRow(field))
            using (Gui.Id(field))
            {
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f), left = label.Length > 0 ? KitGui.LabelWidth(width + indent) - indent : 0.0f;
                using CanvasScope canvas = Gui.Canvas("##radio", new Vector2(width, 22.0f));
                Painter draw = canvas.Draw;
                draw.Text(new Vector2(0.0f, MathF.Round(11.0f - Gui.MeasureText("A").y * 0.5f)), Style.Color(StyleColor.Text), ChoreoGraphEditorPanel.Fit(label, left - 6.0f));
                picked = Radios(draw, Rect.FromXYWH(left, 0.0f, width - left, 22.0f), current, choices, tooltip);
            }
            return picked != current;
        }

        // The buttons alone, each as wide as its name needs.
        public static int Radios(Painter draw, Rect rect, int current, IReadOnlyList<string> choices, string? tooltip)
        {
            float[] widths = choices.Select(c => Gui.MeasureText(c).x + 22.0f).ToArray();
            float extra = (rect.Width - widths.Sum() - 2.0f * (choices.Count - 1)) / choices.Count, x = rect.min.x;
            int picked = current;
            for (int i = 0; i < choices.Count; i++)
            {
                float width = MathF.Floor(MathF.Max(widths[i] + extra, 14.0f));
                if (ToggleButton.Draw(draw, $"##{i}", Rect.FromXYWH(x, rect.min.y, width, rect.Height), Icon.None, null, ChoreoGraphEditorPanel.Fit(choices[i], width - 12.0f), null,
                        string.IsNullOrEmpty(tooltip) ? choices[i] : $"{choices[i]}\n{tooltip}", i == current, true, ToggleDot.Radio).Clicked())
                    picked = i;
                x += width + 2.0f;
            }
            return picked;
        }

        // A field that opens a menu or picker; true when clicked.
        public static bool Pick(string field, string label, string text, Icon icon, Color32 color, string tooltip, string? chip = null)
        {
            using (EditorGUI.NamedRow(field))
            using (Gui.Id(field))
            {
                Result row = Gui.PickerField(label, text, icon, color, chip: chip);
                Gui.Tooltip(tooltip);
                return row.Clicked();
            }
        }

        // The token a value names.
        public static bool Token(UIPropertyDef def, string label, string token, UITheme theme)
        {
            bool known = theme.TryRead(def, JsonValue.Create(UICatalog.TokenMark + token), out UIValue value, out string? error);
            (Icon icon, Color32 color) = !known ? (Icon.Warning, Style.Color(StyleColor.IconWarning)) : def.Kind == UIValueKind.Color ? (Icon.Sphere, UILook.ToColor32(value)) : (Icon.Tag, Style.Color(StyleColor.Icon));
            return Pick(def.Name, label, token, icon, color, known ? $"{def.Tooltip}\nThe token {token} of the theme. Click to use another" : error ?? "This token is missing", def.Kind == UIValueKind.Number && known ? value.X.ToString("0.##") : null);
        }

        // The tokens of a theme that fit a property.
        public static List<ContextMenu.ListItem> Tokens(UIPropertyDef def, UITheme theme, Action<JsonNode> set) => theme.Tokens.Where(t => t.Kind == def.Kind).Select(token =>
        {
            theme.TryRead(def, JsonValue.Create(UICatalog.TokenMark + token.Name), out UIValue value, out _);
            return new ContextMenu.ListItem(token.Name, def.Kind == UIValueKind.Color ? Icon.Sphere : Icon.Tag, () => set(JsonValue.Create(UICatalog.TokenMark + token.Name)),
                Tooltip: token.Description.Length > 0 ? token.Description : null, IconColor: def.Kind == UIValueKind.Color ? UILook.ToColor32(value) : null,
                Hint: def.Kind == UIValueKind.Number ? value.X.ToString("0.##") : null);
        }).ToList();

        // Runs draw with marks on its row.
        public static void Marked(ChoreoRowMarks marks, Action draw)
        {
            IPropertyRowDecorator? before = EditorGUI.RowDecorator;
            EditorGUI.RowDecorator = marks;
            try
            {
                draw();
            }
            finally
            {
                EditorGUI.RowDecorator = before;
            }
        }
    }
}
