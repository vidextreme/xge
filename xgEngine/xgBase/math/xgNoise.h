// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgNoise.h - Seedable coherent noise
// Value, Perlin (gradient), Simplex and Worley (cellular F1) noise in 2D and 3D, plus fBm,
// ridged fractal and domain warping. Lattice randomness comes from the stateless Hash in
// xgRandom.h, so results depend only on (seed, position): no tables, identical on every
// platform and in every module. Managed code calls these through XG_Noise* (NoiseInterop.cs).
// Value/Perlin/Simplex return roughly [-1, 1]; Worley returns the distance to the nearest
// feature point (0 at a feature point, about 1 at most).

#include <cstdint>
#include "xgMathCommon.h"
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgRandom.h"

// XG_ENUM lives in xgBase.h; keep the math headers free of that dependency
#ifndef XG_ENUM
#define XG_ENUM(...)
#endif

namespace xg
{
    XG_ENUM(inherit = byte)
    enum class NoiseType : uint8_t
    {
        Value,
        Perlin,
        Simplex,
        Worley,
    };

    namespace detail
    {
        constexpr float NoiseFade(float t) noexcept { return t * t * t * (t * (t * 6.0f - 15.0f) + 10.0f); }

        inline int NoiseFloor(float x) noexcept { return static_cast<int>(floorf(x)); }

        inline float LatticeValue(int x, int y, uint32_t seed) noexcept { return HashToFloat(Hash(x, y, seed)) * 2.0f - 1.0f; }
        inline float LatticeValue(int x, int y, int z, uint32_t seed) noexcept { return HashToFloat(Hash(x, y, z, seed)) * 2.0f - 1.0f; }

        inline float Grad2(uint32_t hash, float x, float y) noexcept
        {
            switch (hash & 7u)
            {
            case 0: return x + y;
            case 1: return -x + y;
            case 2: return x - y;
            case 3: return -x - y;
            case 4: return x;
            case 5: return -x;
            case 6: return y;
            default: return -y;
            }
        }

        inline float Grad3(uint32_t hash, float x, float y, float z) noexcept
        {
            switch (hash % 12u)
            {
            case 0: return x + y;
            case 1: return -x + y;
            case 2: return x - y;
            case 3: return -x - y;
            case 4: return x + z;
            case 5: return -x + z;
            case 6: return x - z;
            case 7: return -x - z;
            case 8: return y + z;
            case 9: return -y + z;
            case 10: return y - z;
            default: return -y - z;
            }
        }
    }

    //============================================================
    // Value noise
    //============================================================
    inline float ValueNoise(float x, float y, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y);
        float fx = x - static_cast<float>(ix), fy = y - static_cast<float>(iy);
        float u = detail::NoiseFade(fx), v = detail::NoiseFade(fy);
        float a = Lerp(detail::LatticeValue(ix, iy, seed), detail::LatticeValue(ix + 1, iy, seed), u);
        float b = Lerp(detail::LatticeValue(ix, iy + 1, seed), detail::LatticeValue(ix + 1, iy + 1, seed), u);
        return Lerp(a, b, v);
    }

    inline float ValueNoise(float x, float y, float z, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y), iz = detail::NoiseFloor(z);
        float fx = x - static_cast<float>(ix), fy = y - static_cast<float>(iy), fz = z - static_cast<float>(iz);
        float u = detail::NoiseFade(fx), v = detail::NoiseFade(fy), w = detail::NoiseFade(fz);
        float c[2];
        for (int k = 0; k < 2; ++k)
        {
            float a = Lerp(detail::LatticeValue(ix, iy, iz + k, seed), detail::LatticeValue(ix + 1, iy, iz + k, seed), u);
            float b = Lerp(detail::LatticeValue(ix, iy + 1, iz + k, seed), detail::LatticeValue(ix + 1, iy + 1, iz + k, seed), u);
            c[k] = Lerp(a, b, v);
        }
        return Lerp(c[0], c[1], w);
    }

    //============================================================
    // Perlin (gradient) noise
    //============================================================
    inline float PerlinNoise(float x, float y, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y);
        float fx = x - static_cast<float>(ix), fy = y - static_cast<float>(iy);
        float u = detail::NoiseFade(fx), v = detail::NoiseFade(fy);
        float n00 = detail::Grad2(Hash(ix, iy, seed), fx, fy);
        float n10 = detail::Grad2(Hash(ix + 1, iy, seed), fx - 1.0f, fy);
        float n01 = detail::Grad2(Hash(ix, iy + 1, seed), fx, fy - 1.0f);
        float n11 = detail::Grad2(Hash(ix + 1, iy + 1, seed), fx - 1.0f, fy - 1.0f);
        return Clamp(Lerp(Lerp(n00, n10, u), Lerp(n01, n11, u), v), -1.0f, 1.0f);
    }

    inline float PerlinNoise(float x, float y, float z, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y), iz = detail::NoiseFloor(z);
        float fx = x - static_cast<float>(ix), fy = y - static_cast<float>(iy), fz = z - static_cast<float>(iz);
        float u = detail::NoiseFade(fx), v = detail::NoiseFade(fy), w = detail::NoiseFade(fz);
        float c[2];
        for (int k = 0; k < 2; ++k)
        {
            float gz = fz - static_cast<float>(k);
            float n00 = detail::Grad3(Hash(ix, iy, iz + k, seed), fx, fy, gz);
            float n10 = detail::Grad3(Hash(ix + 1, iy, iz + k, seed), fx - 1.0f, fy, gz);
            float n01 = detail::Grad3(Hash(ix, iy + 1, iz + k, seed), fx, fy - 1.0f, gz);
            float n11 = detail::Grad3(Hash(ix + 1, iy + 1, iz + k, seed), fx - 1.0f, fy - 1.0f, gz);
            c[k] = Lerp(Lerp(n00, n10, u), Lerp(n01, n11, u), v);
        }
        return Clamp(Lerp(c[0], c[1], w), -1.0f, 1.0f);
    }

    //============================================================
    // Simplex noise (Gustavson)
    //============================================================
    inline float SimplexNoise(float x, float y, uint32_t seed = 0u) noexcept
    {
        constexpr float F2 = 0.366025403784f;  // (sqrt(3) - 1) / 2
        constexpr float G2 = 0.211324865405f;  // (3 - sqrt(3)) / 6
        float s = (x + y) * F2;
        int i = detail::NoiseFloor(x + s), j = detail::NoiseFloor(y + s);
        float t = static_cast<float>(i + j) * G2;
        float x0 = x - (static_cast<float>(i) - t), y0 = y - (static_cast<float>(j) - t);
        int i1 = x0 > y0 ? 1 : 0, j1 = x0 > y0 ? 0 : 1;
        float x1 = x0 - static_cast<float>(i1) + G2, y1 = y0 - static_cast<float>(j1) + G2;
        float x2 = x0 - 1.0f + 2.0f * G2, y2 = y0 - 1.0f + 2.0f * G2;
        float n = 0.0f;
        float t0 = 0.5f - x0 * x0 - y0 * y0;
        if (t0 > 0.0f) { t0 *= t0; n += t0 * t0 * detail::Grad2(Hash(i, j, seed), x0, y0); }
        float t1 = 0.5f - x1 * x1 - y1 * y1;
        if (t1 > 0.0f) { t1 *= t1; n += t1 * t1 * detail::Grad2(Hash(i + i1, j + j1, seed), x1, y1); }
        float t2 = 0.5f - x2 * x2 - y2 * y2;
        if (t2 > 0.0f) { t2 *= t2; n += t2 * t2 * detail::Grad2(Hash(i + 1, j + 1, seed), x2, y2); }
        return Clamp(70.0f * n, -1.0f, 1.0f);
    }

    inline float SimplexNoise(float x, float y, float z, uint32_t seed = 0u) noexcept
    {
        constexpr float F3 = 1.0f / 3.0f;
        constexpr float G3 = 1.0f / 6.0f;
        float s = (x + y + z) * F3;
        int i = detail::NoiseFloor(x + s), j = detail::NoiseFloor(y + s), k = detail::NoiseFloor(z + s);
        float t = static_cast<float>(i + j + k) * G3;
        float x0 = x - (static_cast<float>(i) - t), y0 = y - (static_cast<float>(j) - t), z0 = z - (static_cast<float>(k) - t);
        int i1, j1, k1, i2, j2, k2;
        if (x0 >= y0)
        {
            if (y0 >= z0)      { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
            else if (x0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 0; k2 = 1; }
            else               { i1 = 0; j1 = 0; k1 = 1; i2 = 1; j2 = 0; k2 = 1; }
        }
        else
        {
            if (y0 < z0)       { i1 = 0; j1 = 0; k1 = 1; i2 = 0; j2 = 1; k2 = 1; }
            else if (x0 < z0)  { i1 = 0; j1 = 1; k1 = 0; i2 = 0; j2 = 1; k2 = 1; }
            else               { i1 = 0; j1 = 1; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
        }
        float x1 = x0 - static_cast<float>(i1) + G3, y1 = y0 - static_cast<float>(j1) + G3, z1 = z0 - static_cast<float>(k1) + G3;
        float x2 = x0 - static_cast<float>(i2) + 2.0f * G3, y2 = y0 - static_cast<float>(j2) + 2.0f * G3, z2 = z0 - static_cast<float>(k2) + 2.0f * G3;
        float x3 = x0 - 1.0f + 3.0f * G3, y3 = y0 - 1.0f + 3.0f * G3, z3 = z0 - 1.0f + 3.0f * G3;
        float n = 0.0f;
        float t0 = 0.6f - x0 * x0 - y0 * y0 - z0 * z0;
        if (t0 > 0.0f) { t0 *= t0; n += t0 * t0 * detail::Grad3(Hash(i, j, k, seed), x0, y0, z0); }
        float t1 = 0.6f - x1 * x1 - y1 * y1 - z1 * z1;
        if (t1 > 0.0f) { t1 *= t1; n += t1 * t1 * detail::Grad3(Hash(i + i1, j + j1, k + k1, seed), x1, y1, z1); }
        float t2 = 0.6f - x2 * x2 - y2 * y2 - z2 * z2;
        if (t2 > 0.0f) { t2 *= t2; n += t2 * t2 * detail::Grad3(Hash(i + i2, j + j2, k + k2, seed), x2, y2, z2); }
        float t3 = 0.6f - x3 * x3 - y3 * y3 - z3 * z3;
        if (t3 > 0.0f) { t3 *= t3; n += t3 * t3 * detail::Grad3(Hash(i + 1, j + 1, k + 1, seed), x3, y3, z3); }
        return Clamp(32.0f * n, -1.0f, 1.0f);
    }

    //============================================================
    // Worley (cellular) noise, F1 distance
    //============================================================
    inline float WorleyNoise(float x, float y, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y);
        float best = 1e30f;
        for (int dy = -1; dy <= 1; ++dy)
            for (int dx = -1; dx <= 1; ++dx)
            {
                uint32_t h = Hash(ix + dx, iy + dy, seed);
                float px = static_cast<float>(ix + dx) + HashToFloat(h);
                float py = static_cast<float>(iy + dy) + HashToFloat(Hash32(h));
                float ddx = px - x, ddy = py - y;
                best = Min(best, ddx * ddx + ddy * ddy);
            }
        return sqrtf(best);
    }

    inline float WorleyNoise(float x, float y, float z, uint32_t seed = 0u) noexcept
    {
        int ix = detail::NoiseFloor(x), iy = detail::NoiseFloor(y), iz = detail::NoiseFloor(z);
        float best = 1e30f;
        for (int dz = -1; dz <= 1; ++dz)
            for (int dy = -1; dy <= 1; ++dy)
                for (int dx = -1; dx <= 1; ++dx)
                {
                    uint32_t h = Hash(ix + dx, iy + dy, iz + dz, seed);
                    uint32_t h2 = Hash32(h);
                    float px = static_cast<float>(ix + dx) + HashToFloat(h);
                    float py = static_cast<float>(iy + dy) + HashToFloat(h2);
                    float pz = static_cast<float>(iz + dz) + HashToFloat(Hash32(h2));
                    float ddx = px - x, ddy = py - y, ddz = pz - z;
                    best = Min(best, ddx * ddx + ddy * ddy + ddz * ddz);
                }
        return sqrtf(best);
    }

    //============================================================
    // Dispatch, fractals and warping
    //============================================================
    inline float Noise(NoiseType type, float x, float y, uint32_t seed = 0u) noexcept
    {
        switch (type)
        {
        case NoiseType::Value:   return ValueNoise(x, y, seed);
        case NoiseType::Perlin:  return PerlinNoise(x, y, seed);
        case NoiseType::Simplex: return SimplexNoise(x, y, seed);
        default:                 return WorleyNoise(x, y, seed);
        }
    }

    inline float Noise(NoiseType type, float x, float y, float z, uint32_t seed = 0u) noexcept
    {
        switch (type)
        {
        case NoiseType::Value:   return ValueNoise(x, y, z, seed);
        case NoiseType::Perlin:  return PerlinNoise(x, y, z, seed);
        case NoiseType::Simplex: return SimplexNoise(x, y, z, seed);
        default:                 return WorleyNoise(x, y, z, seed);
        }
    }

    // Fractal settings; octave i samples at frequency * lacunarity^i with amplitude gain^i and seed + i
    struct FractalSettings
    {
        int32_t octaves = 4;
        float frequency = 1.0f;
        float lacunarity = 2.0f;
        float gain = 0.5f;
    };

    static_assert(std::is_trivially_copyable_v<FractalSettings> && sizeof(FractalSettings) == 16, "FractalSettings layout");

    // Fractal Brownian motion, normalized by the amplitude sum (same range as the base noise)
    inline float Fbm(NoiseType type, float x, float y, uint32_t seed, const FractalSettings& f = {}) noexcept
    {
        float sum = 0.0f, amp = 1.0f, norm = 0.0f, freq = f.frequency;
        for (int i = 0; i < f.octaves; ++i)
        {
            sum += amp * Noise(type, x * freq, y * freq, seed + static_cast<uint32_t>(i));
            norm += amp;
            amp *= f.gain;
            freq *= f.lacunarity;
        }
        return norm > 0.0f ? sum / norm : 0.0f;
    }

    inline float Fbm(NoiseType type, float x, float y, float z, uint32_t seed, const FractalSettings& f = {}) noexcept
    {
        float sum = 0.0f, amp = 1.0f, norm = 0.0f, freq = f.frequency;
        for (int i = 0; i < f.octaves; ++i)
        {
            sum += amp * Noise(type, x * freq, y * freq, z * freq, seed + static_cast<uint32_t>(i));
            norm += amp;
            amp *= f.gain;
            freq *= f.lacunarity;
        }
        return norm > 0.0f ? sum / norm : 0.0f;
    }

    // Ridged fractal in [0, 1]: sharp crests where the base noise crosses zero (mountains, veins)
    inline float Ridged(NoiseType type, float x, float y, uint32_t seed, const FractalSettings& f = {}) noexcept
    {
        float sum = 0.0f, amp = 1.0f, norm = 0.0f, freq = f.frequency;
        for (int i = 0; i < f.octaves; ++i)
        {
            float n = 1.0f - Abs(Noise(type, x * freq, y * freq, seed + static_cast<uint32_t>(i)));
            sum += amp * n * n;
            norm += amp;
            amp *= f.gain;
            freq *= f.lacunarity;
        }
        return norm > 0.0f ? sum / norm : 0.0f;
    }

    inline float Ridged(NoiseType type, float x, float y, float z, uint32_t seed, const FractalSettings& f = {}) noexcept
    {
        float sum = 0.0f, amp = 1.0f, norm = 0.0f, freq = f.frequency;
        for (int i = 0; i < f.octaves; ++i)
        {
            float n = 1.0f - Abs(Noise(type, x * freq, y * freq, z * freq, seed + static_cast<uint32_t>(i)));
            sum += amp * n * n;
            norm += amp;
            amp *= f.gain;
            freq *= f.lacunarity;
        }
        return norm > 0.0f ? sum / norm : 0.0f;
    }

    // Offsets p by fBm noise (amplitude in input units); feed the result to another noise for organic shapes
    inline Vec2 DomainWarp(NoiseType type, const Vec2& p, uint32_t seed, float amplitude, const FractalSettings& f = {}) noexcept
    {
        float wx = Fbm(type, p.x, p.y, seed + 0x9e37u, f);
        float wy = Fbm(type, p.x + 5.2f, p.y + 1.3f, seed + 0x7f4au, f);
        return Vec2(p.x + wx * amplitude, p.y + wy * amplitude);
    }

    inline Vec3 DomainWarp(NoiseType type, const Vec3& p, uint32_t seed, float amplitude, const FractalSettings& f = {}) noexcept
    {
        float wx = Fbm(type, p.x, p.y, p.z, seed + 0x9e37u, f);
        float wy = Fbm(type, p.x + 5.2f, p.y + 1.3f, p.z + 2.8f, seed + 0x7f4au, f);
        float wz = Fbm(type, p.x + 9.1f, p.y + 4.7f, p.z + 7.3f, seed + 0x3c6eu, f);
        return Vec3(p.x + wx * amplitude, p.y + wy * amplitude, p.z + wz * amplitude);
    }

    // Fills a width x height grid (row-major) with fBm samples at origin + (i, j) * step
    inline void FillFbm(NoiseType type, uint32_t seed, const FractalSettings& f, float originX, float originY, float step,
        int width, int height, float* out) noexcept
    {
        for (int j = 0; j < height; ++j)
            for (int i = 0; i < width; ++i)
                out[j * width + i] = Fbm(type, originX + static_cast<float>(i) * step, originY + static_cast<float>(j) * step, seed, f);
    }
} // namespace xg
