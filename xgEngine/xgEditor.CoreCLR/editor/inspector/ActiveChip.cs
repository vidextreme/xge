// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Inspector header's Active control: a rounded chip with the state in words and a mini switch at its right end.
    // Green outline while active, grey while inactive, amber while the actor is active but a parent is not. Clicking it flips ActiveSelf.
    internal static class ActiveChip
    {
        public enum State { Active, Inactive, InactiveViaParent }

        public const float Height = 18.0f;
        private const float FontSize = 11.0f;
        private const float TrackWidth = 22.0f;
        private const float TrackHeight = 12.0f;
        private const float Knob = 8.0f;
        private const float PadText = 7.0f;
        private const float PadSwitch = 3.0f;
        private const float Gap = 5.0f;

        private readonly record struct Palette(Color32 Text, Color32 Border, Color32 Fill, Color32 FillHover, Color32 Track, Color32 TrackEdge, Color32 KnobColor, Color32 Stripe);

        private static readonly Palette _active = new(
            new(127, 208, 138, 255), new(61, 107, 68, 255), new(31, 51, 36, 255), new(41, 68, 48, 255),
            new(22, 36, 25, 255), new(61, 107, 68, 255), new(127, 208, 138, 255), new(79, 168, 92, 255));
        private static readonly Palette _inactive = new(
            new(160, 160, 160, 255), new(74, 74, 74, 255), new(42, 42, 42, 255), new(53, 53, 53, 255),
            new(26, 26, 26, 255), new(74, 74, 74, 255), new(128, 128, 128, 255), new(85, 85, 85, 255));
        private static readonly Palette _viaParent = new(
            new(232, 184, 96, 255), new(107, 84, 40, 255), new(51, 41, 26, 255), new(67, 53, 34, 255),
            new(122, 90, 30, 255), new(122, 90, 30, 255), new(240, 200, 120, 255), new(224, 168, 64, 255));

        public static State StateOf(ActorID actor) =>
            !ActorTree.IsActiveSelf(actor) ? State.Inactive : ActorTree.IsActiveInHierarchy(actor) ? State.Active : State.InactiveViaParent;

        public static Color32 Stripe(State state) => PaletteOf(state).Stripe;

        // Label 0 is the full text, 1 the short one, 2 none (the switch alone).
        public static float Width(State state, int label)
        {
            if (label >= 2)
                return PadSwitch + TrackWidth + PadSwitch;
            using (Gui.Font(FontStyle.Default, FontSize))
                return PadText + Gui.MeasureText(Label(state, label)).x + Gap + TrackWidth + PadSwitch;
        }

        // The longest label that fits in width.
        public static int Fit(State state, float width)
        {
            for (int label = 0; label < 2; label++)
                if (Width(state, label) <= width)
                    return label;
            return 2;
        }

        // Draws the chip with its top-left at position in the painter's space; true when it was clicked.
        public static bool Draw(Painter draw, Vector2 position, State state, int label, bool readOnly)
        {
            Palette palette = PaletteOf(state);
            Rect rect = Rect.FromXYWH(position.x, position.y, Width(state, label), Height);
            Result hit = Gui.HitArea("##active_chip", rect);
            bool hovered = !readOnly && hit.Hovered();
            float rounding = Height * 0.5f;
            draw.RectFilled(rect, hovered ? palette.FillHover : palette.Fill, rounding);
            draw.Rect(rect, hovered ? palette.Text : palette.Border, rounding);

            Rect track = Rect.FromXYWH(rect.max.x - PadSwitch - TrackWidth, rect.min.y + (Height - TrackHeight) * 0.5f, TrackWidth, TrackHeight);
            draw.RectFilled(track, palette.Track, TrackHeight * 0.5f);
            draw.Rect(track, palette.TrackEdge, TrackHeight * 0.5f);
            bool on = state != State.Inactive;
            float knobX = on ? track.max.x - 2.0f - Knob * 0.5f : track.min.x + 2.0f + Knob * 0.5f;
            draw.CircleFilled(new Vector2(knobX, track.Center.y), Knob * 0.5f, palette.KnobColor);

            if (label < 2)
            {
                using (Gui.Font(FontStyle.Default, FontSize))
                {
                    string text = Label(state, label);
                    Vector2 size = Gui.MeasureText(text);
                    draw.Text(new Vector2(rect.min.x + PadText, rect.min.y + (Height - size.y) * 0.5f), palette.Text, text);
                }
            }
            Gui.Tooltip(Tooltip(state, readOnly));
            return hit.Clicked();
        }

        private static Palette PaletteOf(State state) => state switch
        {
            State.Active => _active,
            State.Inactive => _inactive,
            _ => _viaParent,
        };

        private static string Label(State state, int label) => state switch
        {
            State.Active => "Active",
            State.Inactive => "Inactive",
            _ => label == 0 ? "Inactive via parent" : "Via parent",
        };

        private static string Tooltip(State state, bool readOnly)
        {
            string what = state switch
            {
                State.Active => "Active. An inactive actor and everything under it stop updating, drawing and simulating.",
                State.Inactive => "Inactive: this actor and everything under it don't update, draw or simulate.",
                _ => "Active, but a parent is inactive, so this actor is inactive in the hierarchy.",
            };
            return readOnly ? what + " The actor is locked." : what + (state == State.Inactive ? " Click to set it active." : " Click to set it inactive.");
        }
    }
}
