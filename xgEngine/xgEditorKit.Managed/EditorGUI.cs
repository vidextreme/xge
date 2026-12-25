// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // Draws over a property row after its drawer ran (row = the row's rect in the current draw space). Returns true when
    // it handled the row's right-click.
    public interface IPropertyRowDecorator
    {
        bool Decorate(SerializedProperty property, Rect row, bool rightClicked);

        // Room kept before the row's label for marks (the label moves right; values stay in their column).
        float LabelIndent(SerializedProperty property) => 0.0f;

        // Rows an editor draws itself (a data editor's checkbox, picker or table row), named by their field.
        bool DecorateField(string field, Rect row, bool rightClicked) => false;

        float FieldIndent(string field) => 0.0f;
    }

    // A row drawn by an editor's own code that the row decorator marks as one field: from EditorGUI.NamedRow until
    // disposed. The label is indented like PropertyField's.
    public readonly struct NamedRowScope : IDisposable
    {
        private readonly string? _field;
        private readonly Vector2 _start;
        private readonly float _width;

        internal NamedRowScope(string field, Vector2 start, float width)
        {
            _field = field;
            _start = start;
            _width = width;
        }

        public void Dispose()
        {
            if (_field is null || EditorGUI.RowDecorator is not { } decorator)
                return;
            bool rightClicked = Gui.TakeRowRightClick();
            float bottom = MathF.Max(Gui.CursorPosition.y - 2.0f, _start.y + 4.0f);
            decorator.DecorateField(_field, new Rect(_start, new Vector2(_start.x + _width, bottom)), rightClicked);
        }
    }

    // Inspector drawing on top of xg.imui.Gui: PropertyField picks the field's drawer and adds [Header] and [Tooltip].
    public static class EditorGUI
    {
        private static readonly HashSet<string> _reported = new();

        // Called with a field's label and value text when its row is right-clicked (a read-only Inspector offers Copy
        // value); null ignores right-clicks.
        public static Action<string, string>? RowContext { get; set; }

        // Marks rows after they are drawn (prefab override strips); null draws plain rows.
        public static IPropertyRowDecorator? RowDecorator { get; set; }

        // Marks the rows drawn until the scope ends as one field (data editors call it around their own rows).
        public static NamedRowScope NamedRow(string field)
        {
            if (RowDecorator is not { } decorator)
                return default;
            Vector2 start = Gui.CursorPosition;
            float width = Gui.AvailableSize.x;
            Gui.TakeRowRightClick();
            if (decorator.FieldIndent(field) is float indent and > 0.0f)
                Gui.SetCursorX(start.x + indent);
            return new NamedRowScope(field, start, width);
        }

        // For rows laid out by hand (table rows): the room to keep at the row's left, then the marks over its rect.
        public static float FieldIndent(string? field) => field is not null && RowDecorator is { } decorator ? decorator.FieldIndent(field) : 0.0f;

        public static bool DecorateField(string? field, Rect row, bool rightClicked) =>
            field is not null && RowDecorator is { } decorator && decorator.DecorateField(field, row, rightClicked);

        public static void PropertyField(SerializedProperty property, string? label = null)
        {
            foreach (object attribute in property.FieldInfo.GetCustomAttributes(typeof(HeaderAttribute), true))
            {
                Gui.Space(4.0f);
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(((HeaderAttribute)attribute).Header);
            }

            string text = label ?? property.DisplayName;
            IPropertyRowDecorator? decorator = RowDecorator;
            Vector2 start = decorator is not null ? Gui.CursorPosition : default;
            float width = decorator is not null ? Gui.AvailableSize.x : 0.0f;
            using (Gui.Id(property.PropertyPath))
            {
                try
                {
                    Gui.TakeRowRightClick();
                    if (property.HasMultipleTargets)
                        Gui.MixedValue(property.MixedMask);
                    if (decorator is not null && decorator.LabelIndent(property) is float indent and > 0.0f)
                        Gui.SetCursorX(start.x + indent);
                    DrawerRegistry.GetDrawer(property).OnGUI(property, text);
                    if (property.HasMultipleTargets)
                        Gui.MixedValue(0);
                    bool rightClicked = Gui.TakeRowRightClick();
                    if (decorator is not null)
                    {
                        float bottom = MathF.Max(Gui.CursorPosition.y - 2.0f, start.y + 4.0f);
                        if (decorator.Decorate(property, new Rect(start, new Vector2(start.x + width, bottom)), rightClicked))
                            rightClicked = false;
                    }
                    if (rightClicked && RowContext is { } context)
                        context(text, ValueText(property.Value));
                }
                catch (Exception e)
                {
                    Gui.PropertyLabel(text, $"<{e.GetType().Name}>");
                    if (_reported.Add(property.PropertyPath + e.GetType().FullName))
                        Debug.LogError($"[Inspector] Drawing {property.PropertyPath} threw (reported once): {e}");
                }
            }

            if (property.GetAttribute<TooltipAttribute>() is TooltipAttribute tooltip)
                Gui.Tooltip(tooltip.Tooltip);
        }

        // A value as copied text: numbers with up to 4 decimals, vectors and colours comma-separated, else ToString.
        public static string ValueText(object? value) => value switch
        {
            null => string.Empty,
            float f => f.ToString("0.####", CultureInfo.InvariantCulture),
            double d => d.ToString("0.####", CultureInfo.InvariantCulture),
            Vector2 v => Join(v.x, v.y),
            Vector3 v => Join(v.x, v.y, v.z),
            Vector4 v => Join(v.x, v.y, v.z, v.w),
            Color c => Join(c.r, c.g, c.b, c.a),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        public static string Join(params float[] values) => string.Join(", ", values.Select(v => v.ToString("0.####", CultureInfo.InvariantCulture)));

        // Draws every visible field of the object.
        public static void ObjectFields(SerializedObject target)
        {
            foreach (SerializedProperty property in target.Properties)
                if (property.IsShown)
                    PropertyField(property);
        }
    }
}
