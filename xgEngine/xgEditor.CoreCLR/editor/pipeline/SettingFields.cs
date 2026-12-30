// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The property rows of render feature settings, shared by the Pipeline Editor and the mood cards.
    internal static class SettingFields
    {
        private static readonly string[] _tonemaps = Enum.GetNames<TonemapCurve>();

        // One setting's field for its type and range; true when the user changed values.
        public static bool Draw(RenderFeatureSettingInfo setting, string label, Span<float> slice)
        {
            int count = slice.Length;
            bool changed = false;
            switch (setting.Type)
            {
                case RenderSettingType.Asset:
                {
                    Gui.Label(label + ": asset");
                    break;
                }
                case RenderSettingType.Bool:
                {
                    bool on = slice[0] != 0.0f;
                    if (Gui.Checkbox(label, ref on))
                    {
                        slice[0] = on ? 1.0f : 0.0f;
                        changed = true;
                    }
                    break;
                }
                case RenderSettingType.Int when setting.Name == PipelineAsset.TonemapSetting:
                {
                    int index = Math.Clamp((int)MathF.Round(slice[0]), 0, _tonemaps.Length - 1);
                    if (Gui.Combo(label, ref index, _tonemaps, ColorGradingCards.ForTonemap))
                    {
                        slice[0] = index;
                        changed = true;
                    }
                    break;
                }
                case RenderSettingType.Int:
                {
                    NumberFieldStyle style = setting.Min < setting.Max ? NumberFieldStyle.Ranged(setting.Min, setting.Max) : default;
                    style.Flags |= NumberFieldFlags.Integer;
                    changed = Gui.Field(label, slice, style);
                    slice[0] = MathF.Round(slice[0]);
                    break;
                }
                case RenderSettingType.Color:
                {
                    NumberFieldStyle style = NumberFieldStyle.Ranged(0.0f, setting.Max > setting.Min ? setting.Max : 1.0f, "r,g,b,a");
                    style.Flags |= NumberFieldFlags.Color;
                    changed = Gui.Field(label, slice, style);
                    break;
                }
                default:
                {
                    string? tags = count switch { 2 => "x,y", 3 => "x,y,z", 4 when setting.Name is "Slope" or "Offset" or "Power" => "r,g,b,all", 4 => "x,y,z,w", _ => null };
                    NumberFieldStyle style = setting.Min < setting.Max ? NumberFieldStyle.Ranged(setting.Min, setting.Max, tags) : NumberFieldStyle.Tagged(tags);
                    if (setting.Name is "Slope" or "Offset" or "Power")
                        style.Flags |= NumberFieldFlags.Fine;
                    changed = Gui.Field(label, slice, style);
                    break;
                }
            }
            return changed;
        }

        // What the row says on hover: the setting's Info Card, or tooltip without one.
        public static void Hint(string type, RenderFeatureSettingInfo setting, string tooltip)
        {
            if (ColorGradingCards.For(type, setting.Name) is { } card)
                Gui.InfoCard(card);
            else
                Gui.Tooltip(tooltip);
        }

        public static float[] Default(RenderFeatureTypeInfo type, RenderFeatureSettingInfo setting) =>
            RenderFeatures.GetTypeDefault(type.Handle, setting) ?? new float[Math.Max((int)(setting.Size / 4), 1)];
    }

    // The mark on a setting moods may change, at the right end of its row's label: grey "In Mood", or gold with the name of
    // the mood that overrides it at the Scene view's camera (a click selects it). Just an icon where the text doesn't fit.
    internal readonly struct MoodBadge
    {
        private static readonly Color32 _gold = new(230, 184, 92, 255);

        private readonly Vector2 _start;
        private readonly float _width;

        private MoodBadge(Vector2 start, float width)
        {
            _start = start;
            _width = width;
        }

        public static MoodBadge Begin() => new(Gui.CursorPosition, Gui.AvailableSize.x);

        public void Draw(string type, RenderFeatureSettingInfo setting, string label)
        {
            if (!setting.InMood)
                return;
            Rect field = Gui.ItemRect;
            ResourceGUID? mood = Moods.At(type, setting.Name, MoodMap.SceneEye);
            bool made = mood is { IsZero: true };
            string? path = mood is { IsZero: false } asset ? ProjectService.Assets?.PathOf(asset.ToString()) : null;
            bool overridden = made || path is not null;
            string text = made ? "Script Mood" : path is null ? "In Mood" : AssetNames.DisplayName(path);
            Color32 color = !overridden ? Style.Color(StyleColor.TextDim) : _gold;
            float right = _start.x + KitGui.LabelWidth(_width) - 6.0f;
            float room = right - _start.x - Gui.MeasureText(label).x - 12.0f;
            float width = Gui.MeasureText(text).x + 10.0f;
            bool small = width > room;
            if (small)
                width = 14.0f;
            float cy = _start.y + (field.Height > 0.0f ? field.Height : 20.0f) * 0.5f;
            Rect rect = Rect.FromXYWH(right - width, cy - 8.0f, width, 16.0f);
            if (small)
                Gui.Draw.Icon(Icon.Lighting, rect.Center, 12.0f, color);
            else
                KitGui.Chip(Gui.Draw, text, rect.min.x, cy, false, overridden ? color : null);
            Result hit = Gui.HitArea("##mood_" + type + setting.Name, rect);
            Gui.Tooltip(made ? "A mood pushed by a script overrides this" : path is null ? "Moods can override this setting. Its value here is what runs without one"
                : $"{text} overrides this at the Scene view's camera. Click to select the mood");
            if (path is not null && hit.Clicked())
                xg.editor.Selection.Set(new AssetRef(path));
        }
    }
}
