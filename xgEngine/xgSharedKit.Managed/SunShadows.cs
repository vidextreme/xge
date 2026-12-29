// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The cascades of a directional light's shadow (Light.ShadowCascades, Light.ShadowCascadeSplits).
    public static class SunShadows
    {
        public const int MaxCascades = 4;
        public const float DefaultDistance = 50.0f;
        // The least a cascade takes of the Shadow Distance, as a share.
        public const float MinCascadeStep = 0.02f;
        // Spreads for Splits.
        public const float Even = 0.0f;
        public const float Balanced = 0.5f;
        public const float Near = 0.9f;

        // The ends of all cascades but the last as shares of the Shadow Distance: evenly spread for 0, growing by a constant
        // factor (small ones close to the camera) for 1. The ones after them are 1.
        public static Vector3 Splits(int count, float spread = Balanced)
        {
            const float start = 0.002f;
            count = Math.Clamp(count, 1, MaxCascades);
            Span<float> splits = [1.0f, 1.0f, 1.0f];
            for (int i = 0; i < count - 1; i++)
            {
                float share = (i + 1) / (float)count;
                splits[i] = share + (start * MathF.Pow(1.0f / start, share) - share) * Math.Clamp(spread, 0.0f, 1.0f);
            }
            return Splits(count, new Vector3(splits[0], splits[1], splits[2]));
        }

        // The splits as the renderer uses them: rising, MinCascadeStep apart, the balanced ones when the first is 0.
        public static Vector3 Splits(int count, Vector3 stored)
        {
            count = Math.Clamp(count, 1, MaxCascades);
            if (!(stored.x > 0.0f))
                return Splits(count);
            Span<float> splits = [stored.x, stored.y, stored.z];
            float previous = 0.0f;
            for (int i = 0; i < splits.Length; i++)
            {
                float most = 1.0f - MinCascadeStep * (count - 1 - i);
                splits[i] = previous = i < count - 1 ? MathF.Min(MathF.Max(float.IsNaN(splits[i]) ? 0.0f : splits[i], previous + MinCascadeStep), most) : 1.0f;
            }
            return new Vector3(splits[0], splits[1], splits[2]);
        }
    }
}
