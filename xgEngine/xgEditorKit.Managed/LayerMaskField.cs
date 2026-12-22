// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // A set of collision layers, one bit each: a picker row with a toggle per named layer (unnamed ones only while they
    // are left out). One instance per field.
    public sealed class LayerMaskField
    {
        private const float RowHeight = 22.0f;
        private const float PopupWidth = 220.0f;

        private Vector2 _popupPosition;
        private bool _open;

        public static string Describe(uint mask)
        {
            if (mask == ~0u)
                return "Everything";
            if (mask == 0u)
                return "Nothing";
            List<string> left = new();
            for (int i = 0; i < PhysicsProjectSettings.LayerCount; i++)
                if ((mask & (1u << i)) == 0)
                    left.Add(PhysicsProjectSettings.Active.LayerName(i));
            return "All but " + (left.Count <= 3 ? string.Join(", ", left) : $"{left.Count} layers");
        }

        public bool Draw(string id, string label, ref uint mask, string tooltip)
        {
            uint next = mask;
            using (Gui.Id(id))
            {
                Result row = Gui.PickerField(label, Describe(mask), Icon.None, Style.Color(StyleColor.Icon), null, null, _open);
                Gui.Tooltip(tooltip);
                if ((row & Result.Clicked) != 0)
                {
                    Rect item = Gui.ItemRect;
                    _popupPosition = new Vector2(MathF.Max(item.max.x - PopupWidth, item.min.x), item.max.y + 2.0f);
                    Gui.OpenPopup("##layers");
                }
                using var popup = Gui.Popup("##layers", _popupPosition, new Vector2(PopupWidth, 0.0f), 4.0f);
                _open = popup.IsOpen;
                if (!popup.IsOpen)
                    return false;
                PhysicsProjectSettings settings = PhysicsProjectSettings.Active;
                List<int> layers = new();
                for (int i = 0; i < PhysicsProjectSettings.LayerCount; i++)
                    if (i == 0 || settings.Layers[i].Length > 0 || (mask & (1u << i)) == 0)
                        layers.Add(i);
                float width = MathF.Max(Gui.AvailableSize.x, 100.0f);
                using var canvas = Gui.Canvas("##layer_rows", new Vector2(width, (layers.Count + 1) * (RowHeight + 2.0f)));
                if (ToggleButton.Draw(canvas.Draw, "##all", Rect.FromXYWH(0.0f, 0.0f, width, RowHeight), Icon.None, null, "Everything", null,
                        "Every layer, unnamed ones too", mask == ~0u, true, ToggleDot.Radio).Clicked())
                    next = ~0u;
                for (int i = 0; i < layers.Count; i++)
                {
                    uint bit = 1u << layers[i];
                    string name = settings.LayerName(layers[i]);
                    bool on = (mask & bit) != 0;
                    if (ToggleButton.Draw(canvas.Draw, "##layer" + layers[i], Rect.FromXYWH(0.0f, (i + 1) * (RowHeight + 2.0f), width, RowHeight), Icon.None, null, name, null,
                            on ? $"Leave out {name}" : $"Add {name}", on, true, ToggleDot.Check).Clicked())
                        next ^= bit;
                }
            }
            bool changed = next != mask;
            mask = next;
            return changed;
        }
    }
}
