// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // A property row of buttons, one of them on.
    public static class SegmentRow
    {
        public const float Height = 22.0f;
        private const float LabelWidth = 92.0f;

        // Returns the segment clicked, -1 for none (also for the one that is on). selected < 0 shows none on.
        public static int Draw(string label, IReadOnlyList<string> names, int selected, IReadOnlyList<string>? tooltips = null)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            float left = MathF.Round(MathF.Max(LabelWidth, width * 0.4f));
            using var id = Gui.Id("segments_" + label);
            using var canvas = Gui.Canvas("##row", new Vector2(width, Height + 2.0f));
            Painter draw = canvas.Draw;
            draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, left, Height + 2.0f));
            draw.Text(new Vector2(0.0f, MathF.Round((Height - Gui.MeasureText("A").y) * 0.5f) + 1.0f), Style.Color(StyleColor.TextDim), label);
            draw.PopClip();
            draw.RectFilled(Rect.FromXYWH(left, 0.0f, width - left, Height + 2.0f), Style.Color(StyleColor.SegmentBg), 3.0f);
            float cell = (width - left) / names.Count;
            float texts = names.Sum(name => Gui.MeasureText(name).x);
            float padding = names.Any(name => Gui.MeasureText(name).x > cell - 8.0f) ? (width - left - texts) / names.Count : -1.0f;
            float at = left;
            int clicked = -1;
            for (int i = 0; i < names.Count; i++)
            {
                float x = MathF.Round(at);
                at += padding < 0.0f ? cell : Gui.MeasureText(names[i]).x + padding;
                Rect rect = new(new Vector2(x + 1.0f, 1.0f), new Vector2(MathF.Round(at) - 1.0f, Height + 1.0f));
                if (ToggleButton.Draw(draw, "##option" + i, rect, Icon.None, null, names[i], null, tooltips?[i], i == selected, true, ToggleDot.None).Clicked() && i != selected)
                    clicked = i;
            }
            return clicked;
        }
    }

    [CustomPropertyDrawer(typeof(SegmentsAttribute))]
    public sealed class SegmentsDrawer : PropertyDrawer
    {
        private List<int> _values = [];
        private string[] _names = [];

        public override void OnGUI(SerializedProperty property, string label)
        {
            int[] offered = (Attribute as SegmentsAttribute)?.Values ?? [];
            int value = property.IntValue;
            Gui.MixedValue(0);
            bool other = !offered.Contains(value);
            if (_values.Count != offered.Length + (other ? 1 : 0) || !_values.Contains(value))
            {
                _values = other ? [value, .. offered] : [.. offered];
                _names = _values.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray();
            }
            int clicked = SegmentRow.Draw(label, _names, property.HasMixedValue ? -1 : _values.IndexOf(value));
            if (clicked >= 0)
                property.Value = _values[clicked];
        }
    }

    [CustomPropertyDrawer(typeof(ShadowCascadesAttribute))]
    public sealed class ShadowCascadesDrawer : PropertyDrawer
    {
        private static readonly string[] _counts = Enumerable.Range(1, EnvironmentData.MaxShadowCascades).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();

        public override void OnGUI(SerializedProperty property, string label)
        {
            Gui.MixedValue(0);
            int clicked = SegmentRow.Draw(label, _counts, property.HasMixedValue ? -1 : CountOf(property) - 1);
            if (clicked < 0)
                return;
            property.Value = clicked + 1;
            if (property.Sibling(nameof(EnvironmentData.ShadowCascadeSplits)) is { } splits)
                splits.Value = EnvironmentData.CascadeSplits(clicked + 1);
        }

        public static int CountOf(SerializedProperty property) =>
            property.IntValue == 0 ? EnvironmentData.MaxShadowCascades : Math.Clamp(property.IntValue, 1, EnvironmentData.MaxShadowCascades);
    }

    // The sun's cascades: a bar whose dividers set where each one ends, a row per cascade with its end and the size of its
    // texels, and presets.
    [CustomPropertyDrawer(typeof(ShadowCascadeSplitsAttribute))]
    public sealed class ShadowCascadeSplitsDrawer : PropertyDrawer
    {
        private const float BarHeight = 34.0f;
        private const float DividerWidth = 4.0f;
        private const float GrabWidth = 10.0f;
        private const float DefaultDistance = 50.0f;
        private const int DefaultResolution = 2048;
        private static readonly Color32[] _colors = { new(127, 179, 122, 255), new(127, 159, 208, 255), new(217, 196, 106, 255), new(207, 130, 114, 255) };
        private static readonly Color32 _barText = new(24, 24, 24, 255);
        private static readonly string[] _units = { "Meters", "Percent" };
        private static readonly string[] _presets = { "Even", "Balanced", "Near" };
        private static readonly string[] _presetTips =
        {
            "Every cascade covers the same distance",
            "Small cascades close to the camera, without very large ones far away",
            "The first cascades stay very close to the camera: the sharpest shadows there, the coarsest far away",
        };
        private static readonly float[] _presetSpreads = { EnvironmentData.EvenCascades, EnvironmentData.BalancedCascades, EnvironmentData.NearCascades };
        private static bool _percent;
        private float _grab;
        private int _dragged = -1;

        public override void OnGUI(SerializedProperty property, string label)
        {
            uint mixed = property.MixedMask;
            Gui.MixedValue(0);
            if (property.Sibling(nameof(EnvironmentData.ShadowCascades)) is not { } countField)
                return;
            if (countField.HasMixedValue)
            {
                Gui.PropertyLabel("Cascade Splits", "Different Shadow Cascades");
                return;
            }
            int count = ShadowCascadesDrawer.CountOf(countField);
            float distance = property.Sibling(nameof(EnvironmentData.ShadowDistance))?.FloatValue ?? 0.0f;
            if (!(distance > 0.0f))
                distance = DefaultDistance;
            int resolution = Resolution(property.Sibling(nameof(EnvironmentData.ShadowResolution))?.IntValue ?? 0);
            int tile = count == 1 ? resolution : resolution / 2;

            int unit = SegmentRow.Draw("Unit", _units, _percent ? 1 : 0);
            if (unit >= 0)
                _percent = unit == 1;

            Vector3 stored = property.Vector3Value;
            Vector3 used = EnvironmentData.CascadeSplits(count, stored);
            Span<float> ends = [used.x, used.y, used.z, 1.0f];
            uint changed = Bar(ends, count, distance);
            for (int i = 0; i < count; i++)
                if (Row(ends, i, count, distance, tile, (mixed & (1u << i)) != 0))
                    changed |= 1u << i;
            if (changed != 0)
                property.SetElements(ends[..3], stored.x > 0.0f ? changed : 7u);

            if (count > 1)
            {
                int preset = SegmentRow.Draw("Presets", _presets, mixed == 0 ? PresetOf(used, count) : -1, _presetTips);
                if (preset >= 0)
                    property.Value = EnvironmentData.CascadeSplits(count, _presetSpreads[preset]);
            }
            using (Gui.Disabled(true))
                Gui.Label(MemoryText(count, resolution));
        }

        // What the renderer makes of a Shadow Resolution.
        public static int Resolution(int stored) =>
            1 << System.Numerics.BitOperations.Log2((uint)Math.Clamp(stored <= 0 ? DefaultResolution : stored, 256, 4096));

        // Centimetres per texel of a cascade that ends at end, in a tile of this many texels a side.
        public static float TexelSize(float end, int tile) => 200.0f * end / (tile - 10);

        public static string MemoryText(int count, int resolution)
        {
            int tile = count == 1 ? resolution : resolution / 2;
            double megabytes = resolution * (double)(count == 2 ? tile : resolution) * 4.0 / (1024.0 * 1024.0);
            return string.Create(CultureInfo.InvariantCulture, $"{count} x {tile} {(count == 1 ? "map" : "maps")}, {megabytes:0.##} MB per view");
        }

        // Moves the end of a cascade, a share of the distance, between its neighbours.
        public static float ClampEnd(ReadOnlySpan<float> ends, int index, float end) =>
            Math.Clamp(end, Lowest(ends, index), MathF.Max(Highest(ends, index), Lowest(ends, index)));

        private static float Lowest(ReadOnlySpan<float> ends, int index) => (index > 0 ? ends[index - 1] : 0.0f) + EnvironmentData.MinCascadeStep;

        private static float Highest(ReadOnlySpan<float> ends, int index) => ends[index + 1] - EnvironmentData.MinCascadeStep;

        private static int PresetOf(Vector3 splits, int count)
        {
            for (int i = 0; i < _presetSpreads.Length; i++)
            {
                Vector3 preset = EnvironmentData.CascadeSplits(count, _presetSpreads[i]);
                if (MathF.Abs(preset.x - splits.x) < 0.0005f && MathF.Abs(preset.y - splits.y) < 0.0005f && MathF.Abs(preset.z - splits.z) < 0.0005f)
                    return i;
            }
            return -1;
        }

        private static string Size(float share, float distance) => _percent
            ? string.Create(CultureInfo.InvariantCulture, $"{share * 100.0f:0.#} %")
            : string.Create(CultureInfo.InvariantCulture, $"{share * distance:0.##} m");

        private uint Bar(Span<float> ends, int count, float distance)
        {
            uint changed = 0;
            float width = MathF.Max(Gui.AvailableSize.x, 160.0f);
            using var canvas = Gui.Canvas("##cascades", new Vector2(width, BarHeight + 4.0f));
            Painter draw = canvas.Draw;
            bool held = false;
            for (int i = 0; i < count - 1; i++)
            {
                float x = ends[i] * width;
                Result hit = Gui.HitArea("##divider" + i, Rect.FromXYWH(x - GrabWidth * 0.5f, 2.0f, GrabWidth, BarHeight));
                Gui.Tooltip($"End of cascade {i + 1}: drag to move it");
                bool active = (hit & Result.Active) != 0;
                if (active || hit.Hovered())
                    Gui.SetMouseCursor(MouseCursor.ResizeHorizontal);
                if (!active)
                    continue;
                float mouse = Gui.MousePosition.x;
                if (_dragged != i)
                    (_dragged, _grab) = (i, mouse - x);
                held = true;
                float end = ClampEnd(ends, i, (mouse - _grab) / width);
                if (MathF.Abs(end - ends[i]) * width < 0.25f)
                    continue;
                ends[i] = end;
                changed |= 1u << i;
            }
            if (!held)
                _dragged = -1;

            float line = Gui.MeasureText("A").y;
            float left = 0.0f;
            for (int i = 0; i < count; i++)
            {
                float right = i == count - 1 ? width : MathF.Round(ends[i] * width);
                Rect segment = new(new Vector2(left, 2.0f), new Vector2(right, 2.0f + BarHeight));
                draw.RectFilled(segment, _colors[i]);
                string name = (i + 1).ToString(CultureInfo.InvariantCulture);
                string size = Size(ends[i] - (i > 0 ? ends[i - 1] : 0.0f), distance);
                float room = segment.Width - DividerWidth - 4.0f;
                bool sized = Gui.MeasureText(size).x <= room;
                if (Gui.MeasureText(name).x <= room)
                    Centered(draw, segment, sized ? 2.0f + BarHeight * 0.5f - line : 2.0f + (BarHeight - line) * 0.5f, name);
                if (sized)
                    Centered(draw, segment, 2.0f + BarHeight * 0.5f, size);
                left = right;
            }
            for (int i = 0; i < count - 1; i++)
                draw.RectFilled(Rect.FromXYWH(MathF.Round(ends[i] * width) - DividerWidth * 0.5f, 2.0f, DividerWidth, BarHeight), new Color32(255, 255, 255, 255));
            return changed;
        }

        private static void Centered(Painter draw, Rect rect, float y, string text) =>
            draw.Text(new Vector2(MathF.Round(rect.min.x + (rect.Width - Gui.MeasureText(text).x) * 0.5f), MathF.Round(y)), _barText, text);

        private static bool Row(Span<float> ends, int index, int count, float distance, int tile, bool mixed)
        {
            bool last = index == count - 1;
            float scale = _percent ? 100.0f : distance;
            Span<float> values = [ends[index] * scale, TexelSize(ends[index] * distance, tile)];
            float field = (Gui.AvailableSize.x * 0.6f - 4.0f) * 0.5f;
            string texel = field > Gui.MeasureText("cm / texel 00.0").x + 20.0f ? "cm / texel" : "cm";
            NumberFieldStyle style = new() { NotchTags = (_percent ? "%, " : "m, ") + texel, ReadOnlyMask = last ? 3u : 2u };
            Vector2 start = Gui.CursorPosition;
            Gui.MixedValue(mixed && !last ? 3u : 0u);
            bool edited = Gui.Field($"     Cascade {index + 1} End", values, style, scale / 400.0f);
            Gui.MixedValue(0);
            float height = Gui.ItemRect.Height;
            Gui.Draw.RectFilled(Rect.FromXYWH(start.x + 1.0f, start.y + MathF.Round((height - 10.0f) * 0.5f), 10.0f, 10.0f), _colors[index], 2.0f);
            Gui.Tooltip(last ? "The last cascade ends at the Shadow Distance" : "How far from the camera this cascade reaches, and how large one of its texels is on the ground");
            if (!edited || last)
                return false;
            ends[index] = ClampEnd(ends, index, values[0] / scale);
            return true;
        }
    }
}
