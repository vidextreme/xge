// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Master bus's level in the status bar: one bar split at the centre, left channel to the left and right channel to
    // the right, each ending in a red area for levels over 0 dB. A click opens the Audio Mixer.
    // Hook XG_UI_TEST_LEVEL_METER=<left dB>,<right dB> shows those levels instead of the engine's.
    internal static class LevelMeter
    {
        private const float Side = 78.0f;
        private const float Centre = 4.0f;
        private const float BarHeight = 5.0f;
        private const float LineHeight = 11.0f;
        private const float Letter = 13.0f;
        private const float MinDecibels = -60.0f;
        private const float WarnDecibels = -6.0f;
        private const float MaxDecibels = 6.0f;
        private const float LoudAt = 0.82f;
        private const long LoudMilliseconds = 2000;

        public const float BarWidth = Side * 2.0f + Centre + Letter * 2.0f;
        public const float NumberWidth = 56.0f;

        private static readonly Color32 _trough = new(0x30, 0x30, 0x30, 0xFF);
        private static readonly Color32 _good = new(0x5F, 0x9A, 0x58, 0xFF);
        private static readonly Color32 _warn = new(0xD6, 0xAA, 0x3C, 0xFF);
        private static readonly Color32 _loud = new(0xFF, 0x6A, 0x5C, 0xFF);
        private static readonly Color32 _loudLit = new(0xDE, 0x5C, 0x50, 0xFF);
        private static readonly Color32 _loudDark = new(0x5A, 0x2A, 0x26, 0xFF);
        private static readonly Color32 _peak = new(0xC4, 0xC4, 0xC4, 0xFF);
        private static readonly Color32 _centre = new(0x8A, 0x8A, 0x8A, 0xFF);
        private static readonly float[]? _test = ReadTest();
        private static long _leftLoudUntil;
        private static long _rightLoudUntil;

        // Draws the meter ending at right and returns its left edge.
        public static float Draw(Painter draw, float right, float height, bool showNumber)
        {
            AudioMeters.Update();
            AudioMeters.Meter master = AudioMeters.Of(AudioMixer.Master);
            float left = _test is null ? Decibels(master.Left) : _test[0];
            float rightLevel = _test is null ? Decibels(master.Right) : _test[1];
            float holdLeft = _test is null ? Decibels(master.HoldLeft) : _test[0];
            float holdRight = _test is null ? Decibels(master.HoldRight) : _test[1];
            long now = Environment.TickCount64;
            if (left > 0.0f)
                _leftLoudUntil = now + LoudMilliseconds;
            if (rightLevel > 0.0f)
                _rightLoudUntil = now + LoudMilliseconds;
            bool leftLoud = now < _leftLoudUntil;
            bool rightLoud = now < _rightLoudUntil;

            float end = right;
            if (showNumber)
            {
                float peak = MathF.Max(holdLeft, holdRight);
                string text = peak <= MinDecibels ? "-inf" : peak.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + " dB";
                draw.Text(new Vector2(right - Gui.MeasureText(text).x, 0.0f), leftLoud || rightLoud ? _loud : Style.Color(StyleColor.TextDim), text);
                end -= NumberWidth;
            }
            float start = end - BarWidth;
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Text(new Vector2(start, 0.0f), dim, "L");
            draw.Text(new Vector2(end - Gui.MeasureText("R").x, 0.0f), dim, "R");
            float middle = MathF.Round(start + BarWidth * 0.5f);
            float cy = MathF.Round(height * 0.5f);
            Half(draw, middle - Centre * 0.5f, -1.0f, cy, left, holdLeft, leftLoud);
            Half(draw, middle + Centre * 0.5f, 1.0f, cy, rightLevel, holdRight, rightLoud);
            draw.RectFilled(Rect.FromXYWH(middle - 1.0f, cy - LineHeight * 0.5f, 2.0f, LineHeight), _centre);

            if (Gui.HitArea("##shell_level", Rect.FromXYWH(start, 0.0f, right - start, height)).Clicked())
                Panel.Open<AudioMixerPanel>().Focus();
            Gui.Tooltip("Master volume, left and right. Click to open the Audio Mixer.");
            return start;
        }

        private static void Half(Painter draw, float from, float direction, float cy, float level, float hold, bool loud)
        {
            float value = Position(level);
            float warn = Position(WarnDecibels);
            Part(draw, from, direction, cy, 0.0f, 1.0f, _trough);
            Part(draw, from, direction, cy, LoudAt, 1.0f, loud ? _loudLit : _loudDark);
            Part(draw, from, direction, cy, 0.0f, MathF.Min(value, warn), _good);
            Part(draw, from, direction, cy, warn, MathF.Min(value, LoudAt), _warn);
            Part(draw, from, direction, cy, LoudAt, value, _loud);
            float peak = Position(hold);
            if (peak > 0.0f)
                Part(draw, from, direction, cy, MathF.Max(peak - 1.0f / Side, 0.0f), peak, _peak);
        }

        private static void Part(Painter draw, float from, float direction, float cy, float start, float end, Color32 color)
        {
            if (end <= start)
                return;
            float a = from + direction * start * Side;
            float b = from + direction * end * Side;
            draw.RectFilled(Rect.FromXYWH(MathF.Min(a, b), cy - BarHeight * 0.5f, MathF.Abs(b - a), BarHeight), color);
        }

        // 0 dB sits at LoudAt, so the red area is wide enough to see.
        private static float Position(float decibels) => decibels <= 0.0f
            ? Math.Clamp((decibels - MinDecibels) / -MinDecibels, 0.0f, 1.0f) * LoudAt
            : LoudAt + MathF.Min(decibels / MaxDecibels, 1.0f) * (1.0f - LoudAt);

        private static float Decibels(float gain) => gain <= 0.001f ? MinDecibels : 20.0f * MathF.Log10(gain);

        private static float[]? ReadTest()
        {
            string[]? parts = Environment.GetEnvironmentVariable("XG_UI_TEST_LEVEL_METER")?.Split(',');
            return parts is { Length: 2 } && float.TryParse(parts[0], CultureInfo.InvariantCulture, out float left) && float.TryParse(parts[1], CultureInfo.InvariantCulture, out float right)
                ? new[] { left, right }
                : null;
        }
    }
}
