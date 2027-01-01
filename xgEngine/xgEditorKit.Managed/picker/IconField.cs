// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // The inset well of a text or picker field (xgImUIKit's FieldBg and field edges), for fields drawn by hand.
    public static class FieldFrame
    {
        public static void Draw(Painter draw, Rect rect, bool hovered, bool active = false)
        {
            draw.RectFilled(rect, new Color32(26, 26, 26, 255), 2.0f);
            if (active)
            {
                draw.Rect(rect, Style.Color(StyleColor.Accent), 2.0f);
                return;
            }
            draw.Rect(rect, hovered ? new Color32(52, 52, 52, 255) : new Color32(20, 20, 20, 255), 2.0f);
            draw.Line(new Vector2(rect.min.x + 2.0f, rect.min.y + 0.5f), new Vector2(rect.max.x - 2.0f, rect.min.y + 0.5f), hovered ? new Color32(52, 52, 52, 255) : new Color32(16, 16, 16, 255));
            draw.Line(new Vector2(rect.min.x + 1.0f, rect.min.y + 1.5f), new Vector2(rect.max.x - 1.0f, rect.min.y + 1.5f), new Color32(0, 0, 0, 55));
        }
    }

    // The standard field for choosing an icon: it shows the icon and opens the icon picker. Button is the small square
    // for a settings or list row, Field the full-width one with the icon's name. One IconField serves any number of rows:
    // draw them with Button or Field, then call OnGUI() once at the end of the panel, page or dialog. apply receives the
    // choice (null = Reset to Default); undo belongs to the caller.
    public sealed class IconField
    {
        public const float ButtonWidth = 26.0f;
        public const float ButtonHeight = 20.0f;

        private const float ButtonIconSize = 14.0f;
        private const float DotRadius = 4.0f;

        private readonly IconPicker _picker;
        private string _openId = string.Empty;

        // tint: see IconTint. With Always the button's border also shows the picked tint.
        public IconField(string id, IconTint tint = IconTint.BuiltIn)
        {
            _picker = new IconPicker(id, tint);
            Tint = tint;
        }

        public IconTint Tint { get; }
        public bool IsOpen => _picker.IsOpen;

        // defaultIcon is shown while no icon is chosen; Icon.None shows a dot in the tint. untinted is the colour without
        // a tint (null = the normal icon colour).
        public void Button(string id, EditorIcon? current, Icon defaultIcon, Action<EditorIcon?> apply, string tooltip = "Choose the icon",
            bool enabled = true, Color32? untinted = null)
        {
            using var canvas = Gui.Canvas(id, new Vector2(ButtonWidth, ButtonHeight));
            Painter draw = canvas.Draw;
            Rect box = Rect.FromXYWH(0.0f, 0.0f, ButtonWidth, ButtonHeight);
            Result hit = Gui.HitArea("##pick", box);
            Gui.Tooltip(tooltip);
            bool open = _picker.IsOpen && _openId == id;
            FieldFrame.Draw(draw, box, enabled && hit.Hovered(), open);

            byte alpha = enabled ? (byte)255 : (byte)80;
            Color32? tint = ComponentIcons.ParseColor(current?.Color);
            if (Tint == IconTint.Always && enabled && tint is { } border)
                draw.Rect(box, Mix(border, new Color32(26, 26, 26, 255), 0.8f), 2.0f);
            Color32 color = WithAlpha(tint ?? untinted ?? Style.Color(StyleColor.Icon), alpha);
            if (defaultIcon == Icon.None && current is not { Name.Length: > 0 })
                draw.CircleFilled(box.Center, DotRadius, color);
            else
            {
                ComponentIcon icon = ComponentIcons.Resolve(current?.Name, null, defaultIcon);
                new ComponentIcon(icon.Icon, icon.Texture, color).Draw(draw, box.Center, ButtonIconSize);
            }
            if (enabled && hit.Clicked())
                Open(id, current, defaultIcon, apply);
        }

        public void Field(string id, float width, float height, EditorIcon? current, Icon defaultIcon, Action<EditorIcon?> apply,
            string tooltip = "Choose the icon", Color32? untinted = null)
        {
            using var canvas = Gui.Canvas(id, new Vector2(width, height));
            Field(canvas.Draw, Rect.FromXYWH(0.0f, 0.0f, width, height), id, current, defaultIcon, apply, tooltip, untinted);
        }

        // Inside the caller's canvas, at rect.
        public void Field(Painter draw, Rect rect, string id, EditorIcon? current, Icon defaultIcon, Action<EditorIcon?> apply,
            string tooltip = "Choose the icon", Color32? untinted = null)
        {
            Result hit = Gui.HitArea("##pick", rect);
            Gui.Tooltip(tooltip);
            FieldFrame.Draw(draw, rect, hit.Hovered() || (_picker.IsOpen && _openId == id));

            float cy = rect.min.y + rect.Height * 0.5f;
            Color32 dim = Style.Color(StyleColor.TextDim);
            float right = rect.max.x - 22.0f;
            if (current is null)
            {
                const string chip = "default";
                Vector2 size = Gui.MeasureText(chip);
                Rect pill = Rect.FromXYWH(right - size.x - 12.0f, cy - 8.0f, size.x + 12.0f, 16.0f);
                draw.RectFilled(pill, Style.Color(StyleColor.SegmentBg), 8.0f);
                draw.Text(new Vector2(pill.min.x + 6.0f, MathF.Round(cy - size.y * 0.5f)), dim, chip);
                right = pill.min.x - 4.0f;
            }
            string name = current is { Name.Length: > 0 } chosen ? AssetNames.DisplayName(chosen.Name) : defaultIcon.ToString();
            draw.PushClip(Rect.FromXYWH(rect.min.x + 2.0f, rect.min.y, MathF.Max(right - rect.min.x - 2.0f, 0.0f), rect.Height));
            draw.Text(new Vector2(rect.min.x + 22.0f, MathF.Round(cy - Gui.MeasureText(name).y * 0.5f)), Style.Color(StyleColor.Text), name);
            draw.PopClip();
            float ax = rect.max.x - 11.0f;
            draw.TriangleFilled(new Vector2(ax - 4.0f, cy - 2.0f), new Vector2(ax + 4.0f, cy - 2.0f), new Vector2(ax, cy + 3.0f), dim);

            ComponentIcon icon = current is null
                ? new ComponentIcon(defaultIcon, null, untinted ?? Style.Color(StyleColor.Icon))
                : ComponentIcons.Resolve(current.Value.Name, current.Value.Color, defaultIcon);
            icon.Draw(draw, new Vector2(rect.min.x + 12.0f, cy), ButtonIconSize);
            if (hit.Clicked())
                Open(id, current, defaultIcon, apply);
        }

        // Opens the picker without a button (a menu item, a test hook). position: OnGUI's draw space, else the mouse cursor.
        public void Open(string id, EditorIcon? current, Icon defaultIcon, Action<EditorIcon?> apply, Vector2? position = null)
        {
            _openId = id;
            _picker.Open(current, defaultIcon, apply, position);
        }

        public void Hook(string? search, string? pick) => _picker.Hook(search, pick);

        public void OnGUI() => _picker.OnGUI();

        // For rows that are drawn apart from each other: call it after each row, and the picker draws with the one it is for.
        public void OnGUI(string id)
        {
            if (_openId == id)
                _picker.OnGUI();
        }

        private static Color32 WithAlpha(Color32 color, byte alpha) => new(color.r, color.g, color.b, (byte)(color.a * alpha / 255));

        private static Color32 Mix(Color32 a, Color32 b, float amount) => new(
            (byte)(a.r * amount + b.r * (1.0f - amount)), (byte)(a.g * amount + b.g * (1.0f - amount)),
            (byte)(a.b * amount + b.b * (1.0f - amount)), 255);
    }
}
