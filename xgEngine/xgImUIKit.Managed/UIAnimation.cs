// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.imui
{
    // What every animation of the editor's UI goes through, so that one user setting (Settings > Interface > Editor
    // Animations) switches them all: slides, growing panels, fades, blinks, spinners and camera glides. Off, they show
    // their end state at once.
    public static class UIAnimation
    {
        // A hitch, such as loading scripts, doesn't swallow an animation.
        public const float MaxStep = 1.0f / 30.0f;

        public static bool Enabled => Native.AreAnimationsEnabled() != 0;

        // Moves progress (0..1) toward 1 when on, else toward 0, over seconds; at once while animations are off.
        public static float Step(float progress, bool on, float seconds, float deltaTime)
        {
            if (!Enabled || seconds <= 0.0f)
                return on ? 1.0f : 0.0f;
            float step = Math.Min(deltaTime, MaxStep) / seconds;
            return Math.Clamp(progress + (on ? step : -step), 0.0f, 1.0f);
        }

        // Fast at the start, slow at the end.
        public static float EaseOut(float progress)
        {
            float left = 1.0f - Math.Clamp(progress, 0.0f, 1.0f);
            return 1.0f - left * left * left;
        }
    }
}
