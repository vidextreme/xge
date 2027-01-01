// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // How the editor shows a trait or layer: its colour (a soft white without a tint), its icon, or a dot without one.
    public readonly struct NodeLabelLook
    {
        private static readonly Color32 _untinted = new(200, 200, 200, 255);
        private static readonly Color32 _navmesh = new(127, 208, 138, 255);

        public NodeLabelLook(ComponentIcon? icon, Color32 color, bool isTinted)
        {
            Icon = icon;
            Color = color;
            IsTinted = isTinted;
        }

        // Null = none: a dot or swatch in Color stands for it.
        public ComponentIcon? Icon { get; }
        public Color32 Color { get; }
        public bool IsTinted { get; }

        public static NodeLabelLook Navmesh => new(new ComponentIcon(xg.imui.Icon.SceneGrid, null, _navmesh), _navmesh, true);

        public static NodeLabelLook OfTrait(int index) => Of(TraitProjectSettings.Active.Labels[index], xg.imui.Icon.None);

        public static NodeLabelLook OfLayer(int index) => Of(LayerProjectSettings.Active.Labels[index], xg.imui.Icon.Stack);

        private static NodeLabelLook Of(NodeLabel label, Icon fallback)
        {
            Color32? tint = ComponentIcons.ParseColor(label.IconColor);
            bool tinted = tint is not null;
            Color32 color = tint ?? _untinted;
            if (label.Icon.Length == 0 && fallback == xg.imui.Icon.None)
                return new NodeLabelLook(null, color, tinted);
            ComponentIcon icon = ComponentIcons.Resolve(label.Icon, label.IconColor, fallback);
            return new NodeLabelLook(new ComponentIcon(icon.Icon, icon.Texture, color), color, tinted);
        }

        // tint replaces the icon's colour; an image keeps its own.
        public void Draw(Painter draw, Vector2 center, float size, Color32? tint = null)
        {
            if (Icon is { } icon)
                new ComponentIcon(icon.Icon, icon.Texture, tint ?? icon.Color).Draw(draw, center, size);
            else
                draw.CircleFilled(center, MathF.Round(size * 0.6f) * 0.5f, tint ?? Color);
        }

        // color with its lightness raised so that it reads as text on a dark capsule.
        public static Color32 Lighten(Color32 color)
        {
            const float least = 0.78f;
            float r = ToLinear(color.r), g = ToLinear(color.g), b = ToLinear(color.b);
            float l = MathF.Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
            float m = MathF.Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
            float s = MathF.Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
            float lightness = 0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s;
            if (lightness >= least)
                return color;
            float raise = least - lightness;
            l = (l + raise) * (l + raise) * (l + raise);
            m = (m + raise) * (m + raise) * (m + raise);
            s = (s + raise) * (s + raise) * (s + raise);
            return new Color32(ToByte(4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s),
                ToByte(-1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s), ToByte(-0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s), color.a);
        }

        public static Color32 Mix(Color32 color, Color32 with, float share) => new((byte)MathF.Round(with.r + (color.r - with.r) * share),
            (byte)MathF.Round(with.g + (color.g - with.g) * share), (byte)MathF.Round(with.b + (color.b - with.b) * share), 255);

        private static float ToLinear(byte value)
        {
            float v = value / 255.0f;
            return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        }

        private static byte ToByte(float value)
        {
            value = Math.Clamp(value, 0.0f, 1.0f);
            return (byte)MathF.Round(255.0f * (value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1.0f / 2.4f) - 0.055f));
        }
    }

    // A row of a trait or layer list: the standard toggle button with the label's icon, white while it is on.
    public static class NodeLabelRow
    {
        public const float Height = 22.0f;
        public const float Step = Height + 2.0f;

        public static bool Draw(Painter draw, string id, Rect rect, in NodeLabelLook look, string text, string? tooltip, bool on, ToggleDot dot)
        {
            Result hit = Gui.HitArea(id, rect);
            if (!string.IsNullOrEmpty(tooltip))
                Gui.Tooltip(tooltip);
            ToggleButton.Background(draw, rect, on, true, hit.Hovered(), (hit & Result.Active) != 0);
            ToggleButton.Colors(on, true, null, out _, out Color32 color);
            float middle = rect.min.y + rect.Height * 0.5f;
            look.Draw(draw, new Vector2(rect.min.x + 6.0f + ToggleButton.IconSize * 0.5f, middle), ToggleButton.IconSize, on ? color : null);
            draw.PushClip(new Rect(rect.min, new Vector2(rect.max.x - 10.0f, rect.max.y)));
            draw.Text(new Vector2(rect.min.x + ToggleButton.IconSize + 12.0f, MathF.Round(middle - Gui.MeasureText("A").y * 0.5f)), color, text);
            draw.PopClip();
            ToggleButton.Dot(draw, rect, dot, on, true);
            return hit.Clicked();
        }
    }

    // The traits a list offers and a picker row for a set of them: a toggle per project trait with a name, and per picked
    // one without. One instance per field.
    public sealed class TraitMaskField
    {
        private const float PopupWidth = 220.0f;
        private const float MaxHeight = 300.0f;

        private Vector2 _popupPosition;
        private bool _open;

        // The project traits that have a name, and those of mask that don't.
        public static List<int> Listed(NodeTraits mask)
        {
            TraitProjectSettings settings = TraitProjectSettings.Active;
            List<int> listed = new();
            for (int i = settings.First; i < NodeLabelSettings.Count; i++)
                if (settings.Labels[i].IsNamed || (mask & Bit(i)) != 0)
                    listed.Add(i);
            return listed;
        }

        public static NodeTraits Bit(int index) => (NodeTraits)(1u << index);

        public static string Describe(NodeTraits mask)
        {
            List<string> names = new();
            for (int i = TraitProjectSettings.Active.First; i < NodeLabelSettings.Count; i++)
                if ((mask & Bit(i)) != 0)
                    names.Add(TraitProjectSettings.Active.Name(i));
            return names.Count == 0 ? "None" : names.Count <= 3 ? string.Join(", ", names) : $"{names.Count} traits";
        }

        public bool Draw(string id, string label, ref NodeTraits mask, string tooltip)
        {
            NodeTraits next = mask;
            using (Gui.Id(id))
            {
                Result row = Gui.PickerField(label, Describe(mask), Icon.None, Style.Color(StyleColor.Icon), null, null, _open);
                Gui.Tooltip(tooltip);
                if ((row & Result.Clicked) != 0)
                {
                    Rect item = Gui.ItemRect;
                    _popupPosition = new Vector2(MathF.Max(item.max.x - PopupWidth, item.min.x), item.max.y + 2.0f);
                    Gui.OpenPopup("##traits");
                }
                using var popup = Gui.Popup("##traits", _popupPosition, new Vector2(PopupWidth, 0.0f), 4.0f);
                _open = popup.IsOpen;
                if (!popup.IsOpen)
                    return false;
                List<int> traits = Listed(mask);
                float width = MathF.Max(Gui.AvailableSize.x, 100.0f), height = (traits.Count + 1) * NodeLabelRow.Step;
                using var area = Gui.ScrollArea("##trait_area", new Vector2(width, MathF.Min(height, MaxHeight)));
                if (!area.IsOpen)
                    return false;
                width = MathF.Max(Gui.AvailableSize.x, 100.0f);
                using var canvas = Gui.Canvas("##trait_rows", new Vector2(width, height));
                if (ToggleButton.Draw(canvas.Draw, "##none", Rect.FromXYWH(0.0f, 0.0f, width, NodeLabelRow.Height), Icon.None, null, "None", null,
                        traits.Count == 0 ? "No project traits yet. Project Settings > Traits names them" : "Clear every trait", mask == NodeTraits.None, true, ToggleDot.Radio).Clicked())
                    next = NodeTraits.None;
                for (int i = 0; i < traits.Count; i++)
                {
                    string name = TraitProjectSettings.Active.Name(traits[i]);
                    bool on = (mask & Bit(traits[i])) != 0;
                    if (NodeLabelRow.Draw(canvas.Draw, "##trait" + traits[i], Rect.FromXYWH(0.0f, (i + 1) * NodeLabelRow.Step, width, NodeLabelRow.Height),
                            NodeLabelLook.OfTrait(traits[i]), name, on ? $"Leave out {name}" : $"Add {name}", on, ToggleDot.Check))
                        next ^= Bit(traits[i]);
                }
            }
            bool changed = next != mask;
            mask = next;
            return changed;
        }
    }
}
