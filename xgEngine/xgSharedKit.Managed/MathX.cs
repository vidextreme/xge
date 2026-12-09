// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Numerics;
using System.Runtime.CompilerServices;

// Scalar math, the managed counterpart of the free functions in xgBase/math/xgMathCommon.h and
// xgMotion.h. Angles are in radians unless a name says Degrees.

namespace xg.math
{
    public static class MathX
    {
        public const float PI = 3.14159265358979323846f;
        public const float TwoPI = 2.0f * PI;
        public const float HalfPI = PI * 0.5f;
        public const float Tau = TwoPI;
        public const float Deg2Rad = PI / 180.0f;
        public const float Rad2Deg = 180.0f / PI;
        public const float Epsilon = 1e-6f;
        public const float Sqrt2 = 1.4142135623730951f;
        public const float InvSqrt2 = 0.7071067811865475f;

        // ------------------------------------------------------------
        // Clamping and interpolation
        // ------------------------------------------------------------
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp(float x, float min, float max) => x < min ? min : (x > max ? max : x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Clamp(int x, int min, int max) => x < min ? min : (x > max ? max : x);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp01(float x) => x < 0.0f ? 0.0f : (x > 1.0f ? 1.0f : x);

        public static float Saturate(float x) => Clamp01(x);

        // Unclamped, like xg::Lerp
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LerpClamped(float a, float b, float t) => a + (b - a) * Clamp01(t);

        // t such that Lerp(a, b, t) == value
        public static float InverseLerp(float a, float b, float value) => a != b ? (value - a) / (b - a) : 0.0f;

        public static float Remap(float value, float inMin, float inMax, float outMin, float outMax)
            => Lerp(outMin, outMax, InverseLerp(inMin, inMax, value));

        public static float RemapClamped(float value, float inMin, float inMax, float outMin, float outMax)
            => Lerp(outMin, outMax, Clamp01(InverseLerp(inMin, inMax, value)));

        public static float SmoothStep(float t)
        {
            t = Clamp01(t);
            return t * t * (3.0f - 2.0f * t);
        }

        // Hermite step between edge0 and edge1 (GLSL smoothstep)
        public static float SmoothStep(float edge0, float edge1, float x) => SmoothStep(InverseLerp(edge0, edge1, x));

        public static float SmootherStep(float t)
        {
            t = Clamp01(t);
            return t * t * t * (t * (t * 6.0f - 15.0f) + 10.0f);
        }

        public static float MoveTowards(float current, float target, float maxDelta)
        {
            float delta = target - current;
            return MathF.Abs(delta) <= maxDelta ? target : current + MathF.Sign(delta) * maxDelta;
        }

        // ------------------------------------------------------------
        // Wrapping
        // ------------------------------------------------------------

        // Loops t into [0, length]
        public static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0.0f, length);

        // Bounces t between 0 and length
        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2.0f);
            return length - MathF.Abs(t - length);
        }

        // x wrapped into [min, max)
        public static float Wrap(float x, float min, float max)
        {
            float range = max - min;
            return range <= 0.0f ? min : x - range * MathF.Floor((x - min) / range);
        }

        public static int Wrap(int x, int min, int max)
        {
            int range = max - min;
            return range <= 0 ? min : min + Mod(x - min, range);
        }

        // Modulo with the sign of the divisor
        public static int Mod(int x, int m)
        {
            int r = x % m;
            return r < 0 ? r + m : r;
        }

        public static float Mod(float x, float m)
        {
            float r = x % m;
            return r < 0.0f ? r + m : r;
        }

        // ------------------------------------------------------------
        // Angles (radians)
        // ------------------------------------------------------------
        public static float WrapAngle(float radians) => radians - TwoPI * MathF.Floor((radians + PI) / TwoPI);
        public static float DeltaAngle(float current, float target) => WrapAngle(target - current);
        public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * t;

        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            float delta = DeltaAngle(current, target);
            return MathF.Abs(delta) <= maxDelta ? current + delta : current + MathF.Sign(delta) * maxDelta;
        }

        public static float DegreesToRadians(float degrees) => degrees * Deg2Rad;
        public static float RadiansToDegrees(float radians) => radians * Rad2Deg;

        // ------------------------------------------------------------
        // Comparison and safety
        // ------------------------------------------------------------

        // True when a and b differ by at most absEpsilon, or by at most relEpsilon of the larger magnitude
        public static bool Approximately(float a, float b, float absEpsilon = 1e-6f, float relEpsilon = 1e-5f)
        {
            float d = MathF.Abs(a - b);
            return d <= absEpsilon || d <= relEpsilon * MathF.Max(MathF.Abs(a), MathF.Abs(b));
        }

        public static bool IsZero(float x, float epsilon = Epsilon) => x > -epsilon && x < epsilon;
        public static bool IsFinite(float x) => float.IsFinite(x);
        public static float SafeDivide(float a, float b, float fallback = 0.0f) => b != 0.0f ? a / b : fallback;
        public static float Sign(float x) => x > 0.0f ? 1.0f : (x < 0.0f ? -1.0f : 0.0f);
        public static float Cbrt(float x) => MathF.Cbrt(x);

        // ------------------------------------------------------------
        // Rounding
        // ------------------------------------------------------------
        public static int FloorToInt(float x) => (int)MathF.Floor(x);
        public static int CeilToInt(float x) => (int)MathF.Ceiling(x);
        public static int RoundToInt(float x) => (int)MathF.Round(x, MidpointRounding.AwayFromZero);

        // Rounds to the nearest multiple of step
        public static float Snap(float x, float step) => step > 0.0f ? MathF.Round(x / step, MidpointRounding.AwayFromZero) * step : x;

        // ------------------------------------------------------------
        // Powers of two
        // ------------------------------------------------------------
        public static bool IsPowerOfTwo(uint x) => x != 0u && (x & (x - 1u)) == 0u;
        public static uint NextPowerOfTwo(uint x) => x == 0u ? 0u : BitOperations.RoundUpToPowerOf2(x);
        public static uint PrevPowerOfTwo(uint x) => x == 0u ? 0u : 1u << BitOperations.Log2(x);

        // ------------------------------------------------------------
        // Color space
        // ------------------------------------------------------------
        public static float LinearToGamma(float linear)
            => linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1.0f / 2.4f) - 0.055f;

        public static float GammaToLinear(float gamma)
            => gamma <= 0.04045f ? gamma / 12.92f : MathF.Pow((gamma + 0.055f) / 1.055f, 2.4f);
    }
}
