// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;

// Seedable procedural noise (xgBase/math/xgNoise.h), evaluated natively. Value, Perlin and
// Simplex return about [-1, 1]; Worley returns the F1 cell distance (about [0, 1]).

namespace xg.math
{
    // Octave i samples at frequency * lacunarity^i with amplitude gain^i and seed + i (16 bytes, matches C++)
    [StructLayout(LayoutKind.Sequential)]
    public struct FractalSettings
    {
        public int octaves;
        public float frequency;
        public float lacunarity;
        public float gain;

        public FractalSettings(int octaves = 4, float frequency = 1f, float lacunarity = 2f, float gain = 0.5f)
        {
            this.octaves = octaves;
            this.frequency = frequency;
            this.lacunarity = lacunarity;
            this.gain = gain;
        }

        public static FractalSettings Default => new(4, 1f, 2f, 0.5f);
    }

    public static class Noise
    {
        public static float Sample(NoiseType type, float x, float y, uint seed = 0u) => NativeMathExt.Noise2D((int)type, x, y, seed);
        public static float Sample(NoiseType type, float x, float y, float z, uint seed = 0u) => NativeMathExt.Noise3D((int)type, x, y, z, seed);
        public static float Sample(NoiseType type, Vector2 p, uint seed = 0u) => Sample(type, p.x, p.y, seed);
        public static float Sample(NoiseType type, Vector3 p, uint seed = 0u) => Sample(type, p.x, p.y, p.z, seed);

        public static float Value(float x, float y, uint seed = 0u) => Sample(NoiseType.Value, x, y, seed);
        public static float Value(float x, float y, float z, uint seed = 0u) => Sample(NoiseType.Value, x, y, z, seed);
        public static float Perlin(float x, float y, uint seed = 0u) => Sample(NoiseType.Perlin, x, y, seed);
        public static float Perlin(float x, float y, float z, uint seed = 0u) => Sample(NoiseType.Perlin, x, y, z, seed);
        public static float Simplex(float x, float y, uint seed = 0u) => Sample(NoiseType.Simplex, x, y, seed);
        public static float Simplex(float x, float y, float z, uint seed = 0u) => Sample(NoiseType.Simplex, x, y, z, seed);
        public static float Worley(float x, float y, uint seed = 0u) => Sample(NoiseType.Worley, x, y, seed);
        public static float Worley(float x, float y, float z, uint seed = 0u) => Sample(NoiseType.Worley, x, y, z, seed);

        // Fractal Brownian motion, normalized by the amplitude sum
        public static float Fbm(NoiseType type, float x, float y, uint seed, in FractalSettings settings)
            => NativeMathExt.Fbm2D((int)type, x, y, seed, settings);

        public static float Fbm(NoiseType type, float x, float y, float z, uint seed, in FractalSettings settings)
            => NativeMathExt.Fbm3D((int)type, x, y, z, seed, settings);

        public static float Fbm(NoiseType type, float x, float y, uint seed = 0u) => Fbm(type, x, y, seed, FractalSettings.Default);
        public static float Fbm(NoiseType type, float x, float y, float z, uint seed = 0u) => Fbm(type, x, y, z, seed, FractalSettings.Default);

        // Ridged multifractal in [0, 1]
        public static float Ridged(NoiseType type, float x, float y, uint seed, in FractalSettings settings)
            => NativeMathExt.Ridged2D((int)type, x, y, seed, settings);

        public static float Ridged(NoiseType type, float x, float y, float z, uint seed, in FractalSettings settings)
            => NativeMathExt.Ridged3D((int)type, x, y, z, seed, settings);

        // Offsets p by fBm noise scaled by amplitude
        public static Vector2 DomainWarp(NoiseType type, Vector2 p, uint seed, float amplitude, in FractalSettings settings)
        {
            NativeMathExt.DomainWarp2D((int)type, p, seed, amplitude, settings, out Vector2 r);
            return r;
        }

        public static Vector3 DomainWarp(NoiseType type, Vector3 p, uint seed, float amplitude, in FractalSettings settings)
        {
            NativeMathExt.DomainWarp3D((int)type, p, seed, amplitude, settings, out Vector3 r);
            return r;
        }

        // Fills a width x height grid (row-major) with fBm sampled at origin + (x, y) * step
        public static void FillFbm(NoiseType type, uint seed, in FractalSettings settings,
            float originX, float originY, float step, int width, int height, Span<float> output)
        {
            if (width < 0 || height < 0 || output.Length < width * height)
                throw new ArgumentException("output is smaller than width * height", nameof(output));
            unsafe
            {
                fixed (float* p = output)
                    NativeMathExt.FillFbm((int)type, seed, settings, originX, originY, step, width, height, p);
            }
        }
    }
}
