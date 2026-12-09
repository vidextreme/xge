// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

#pragma once

// xgPack.h - Compact encodings for vertex data, G-buffers, textures and network state
// Half floats (IEEE binary16, round to nearest even), SNORM/UNORM quantization, octahedral
// unit vectors, R11G11B10F, RGBE and 32-bit smallest-three quaternions.
// Bit layouts match the DXGI/Vulkan formats of the same name. PackInterop.cs mirrors every function.

#include <bit>
#include <cstdint>
#include "xgMathCommon.h"
#include "xgVec2.h"
#include "xgVec3.h"
#include "xgVec4.h"
#include "xgQuat.h"

namespace xg
{
    //============================================================
    // Half (float16)
    //============================================================
    inline uint16_t FloatToHalf(float value) noexcept
    {
        uint32_t u = std::bit_cast<uint32_t>(value);
        uint32_t sign = u & 0x80000000u;
        u ^= sign;
        uint32_t o;
        if (u >= (143u << 23))
        {
            o = (u > (255u << 23)) ? 0x7e00u : 0x7c00u;
        }
        else if (u < (113u << 23))
        {
            float f = std::bit_cast<float>(u) + std::bit_cast<float>(126u << 23);
            o = std::bit_cast<uint32_t>(f) - (126u << 23);
        }
        else
        {
            uint32_t mantOdd = (u >> 13) & 1u;
            u += (static_cast<uint32_t>(15 - 127) << 23) + 0xfffu;
            u += mantOdd;
            o = u >> 13;
        }
        return static_cast<uint16_t>(o | (sign >> 16));
    }

    inline float HalfToFloat(uint16_t half) noexcept
    {
        constexpr uint32_t shiftedExp = 0x7c00u << 13;
        uint32_t o = (static_cast<uint32_t>(half) & 0x7fffu) << 13;
        uint32_t exp = shiftedExp & o;
        o += static_cast<uint32_t>(127 - 15) << 23;
        if (exp == shiftedExp)
        {
            o += static_cast<uint32_t>(128 - 16) << 23;
        }
        else if (exp == 0)
        {
            o += 1u << 23;
            o = std::bit_cast<uint32_t>(std::bit_cast<float>(o) - std::bit_cast<float>(113u << 23));
        }
        o |= (static_cast<uint32_t>(half) & 0x8000u) << 16;
        return std::bit_cast<float>(o);
    }

    //============================================================
    // SNORM / UNORM
    //============================================================
    inline uint8_t PackUnorm8(float v) noexcept { return static_cast<uint8_t>(roundf(Clamp(v, 0.0f, 1.0f) * 255.0f)); }
    inline float UnpackUnorm8(uint8_t v) noexcept { return static_cast<float>(v) * (1.0f / 255.0f); }
    inline int8_t PackSnorm8(float v) noexcept { return static_cast<int8_t>(roundf(Clamp(v, -1.0f, 1.0f) * 127.0f)); }
    inline float UnpackSnorm8(int8_t v) noexcept { return Max(static_cast<float>(v) * (1.0f / 127.0f), -1.0f); }
    inline uint16_t PackUnorm16(float v) noexcept { return static_cast<uint16_t>(roundf(Clamp(v, 0.0f, 1.0f) * 65535.0f)); }
    inline float UnpackUnorm16(uint16_t v) noexcept { return static_cast<float>(v) * (1.0f / 65535.0f); }
    inline int16_t PackSnorm16(float v) noexcept { return static_cast<int16_t>(roundf(Clamp(v, -1.0f, 1.0f) * 32767.0f)); }
    inline float UnpackSnorm16(int16_t v) noexcept { return Max(static_cast<float>(v) * (1.0f / 32767.0f), -1.0f); }

    // x in the low byte
    inline uint32_t PackUnorm4x8(const Vec4& v) noexcept
    {
        return static_cast<uint32_t>(PackUnorm8(v.x)) | (static_cast<uint32_t>(PackUnorm8(v.y)) << 8) |
               (static_cast<uint32_t>(PackUnorm8(v.z)) << 16) | (static_cast<uint32_t>(PackUnorm8(v.w)) << 24);
    }

    inline Vec4 UnpackUnorm4x8(uint32_t p) noexcept
    {
        return Vec4(UnpackUnorm8(static_cast<uint8_t>(p)), UnpackUnorm8(static_cast<uint8_t>(p >> 8)),
                    UnpackUnorm8(static_cast<uint8_t>(p >> 16)), UnpackUnorm8(static_cast<uint8_t>(p >> 24)));
    }

    inline uint32_t PackSnorm4x8(const Vec4& v) noexcept
    {
        return static_cast<uint32_t>(static_cast<uint8_t>(PackSnorm8(v.x))) | (static_cast<uint32_t>(static_cast<uint8_t>(PackSnorm8(v.y))) << 8) |
               (static_cast<uint32_t>(static_cast<uint8_t>(PackSnorm8(v.z))) << 16) | (static_cast<uint32_t>(static_cast<uint8_t>(PackSnorm8(v.w))) << 24);
    }

    inline Vec4 UnpackSnorm4x8(uint32_t p) noexcept
    {
        return Vec4(UnpackSnorm8(static_cast<int8_t>(p)), UnpackSnorm8(static_cast<int8_t>(p >> 8)),
                    UnpackSnorm8(static_cast<int8_t>(p >> 16)), UnpackSnorm8(static_cast<int8_t>(p >> 24)));
    }

    inline uint32_t PackUnorm2x16(const Vec2& v) noexcept
    {
        return static_cast<uint32_t>(PackUnorm16(v.x)) | (static_cast<uint32_t>(PackUnorm16(v.y)) << 16);
    }

    inline Vec2 UnpackUnorm2x16(uint32_t p) noexcept
    {
        return Vec2(UnpackUnorm16(static_cast<uint16_t>(p)), UnpackUnorm16(static_cast<uint16_t>(p >> 16)));
    }

    inline uint32_t PackSnorm2x16(const Vec2& v) noexcept
    {
        return static_cast<uint32_t>(static_cast<uint16_t>(PackSnorm16(v.x))) | (static_cast<uint32_t>(static_cast<uint16_t>(PackSnorm16(v.y))) << 16);
    }

    inline Vec2 UnpackSnorm2x16(uint32_t p) noexcept
    {
        return Vec2(UnpackSnorm16(static_cast<int16_t>(p)), UnpackSnorm16(static_cast<int16_t>(p >> 16)));
    }

    inline uint32_t PackHalf2x16(const Vec2& v) noexcept
    {
        return static_cast<uint32_t>(FloatToHalf(v.x)) | (static_cast<uint32_t>(FloatToHalf(v.y)) << 16);
    }

    inline Vec2 UnpackHalf2x16(uint32_t p) noexcept
    {
        return Vec2(HalfToFloat(static_cast<uint16_t>(p)), HalfToFloat(static_cast<uint16_t>(p >> 16)));
    }

    //============================================================
    // Octahedral unit vectors (Cigolle et al. 2014)
    //============================================================
    inline Vec2 OctEncode(const Vec3& n) noexcept
    {
        float l1 = fabsf(n.x) + fabsf(n.y) + fabsf(n.z);
        if (l1 <= 0.0f)
            return Vec2(0.0f, 0.0f);
        float px = n.x / l1, py = n.y / l1;
        if (n.z < 0.0f)
        {
            float ox = (1.0f - fabsf(py)) * (px >= 0.0f ? 1.0f : -1.0f);
            float oy = (1.0f - fabsf(px)) * (py >= 0.0f ? 1.0f : -1.0f);
            px = ox;
            py = oy;
        }
        return Vec2(px, py);
    }

    inline Vec3 OctDecode(const Vec2& e) noexcept
    {
        Vec3 v(e.x, e.y, 1.0f - fabsf(e.x) - fabsf(e.y));
        if (v.z < 0.0f)
        {
            float ox = (1.0f - fabsf(v.y)) * (v.x >= 0.0f ? 1.0f : -1.0f);
            float oy = (1.0f - fabsf(v.x)) * (v.y >= 0.0f ? 1.0f : -1.0f);
            v.x = ox;
            v.y = oy;
        }
        return v.Normalized();
    }

    // Two SNORM16 components
    inline uint32_t PackOct32(const Vec3& n) noexcept { return PackSnorm2x16(OctEncode(n)); }
    inline Vec3 UnpackOct32(uint32_t p) noexcept { return OctDecode(UnpackSnorm2x16(p)); }

    // Two SNORM8 components
    inline uint16_t PackOct16(const Vec3& n) noexcept
    {
        Vec2 e = OctEncode(n);
        return static_cast<uint16_t>(static_cast<uint8_t>(PackSnorm8(e.x)) | (static_cast<uint16_t>(static_cast<uint8_t>(PackSnorm8(e.y))) << 8));
    }

    inline Vec3 UnpackOct16(uint16_t p) noexcept
    {
        return OctDecode(Vec2(UnpackSnorm8(static_cast<int8_t>(p)), UnpackSnorm8(static_cast<int8_t>(p >> 8))));
    }

    //============================================================
    // R11G11B10F (unsigned small floats; negatives and NaN become 0, overflow saturates)
    //============================================================
    namespace detail
    {
        inline uint32_t FloatToSmallFloat(float v, uint32_t dropBits, uint32_t maxFinite) noexcept
        {
            if (!(v > 0.0f))
                return 0u;
            uint32_t bits = FloatToHalf(v) & 0x7fffu;
            if (bits >= 0x7c00u)
                return maxFinite;
            uint32_t r = (bits + ((1u << (dropBits - 1u)) - 1u) + ((bits >> dropBits) & 1u)) >> dropBits;
            return Min(r, maxFinite);
        }
    }

    inline uint32_t PackR11G11B10F(const Vec3& rgb) noexcept
    {
        return detail::FloatToSmallFloat(rgb.x, 4u, 0x7bfu) | (detail::FloatToSmallFloat(rgb.y, 4u, 0x7bfu) << 11) |
               (detail::FloatToSmallFloat(rgb.z, 5u, 0x3dfu) << 22);
    }

    inline Vec3 UnpackR11G11B10F(uint32_t p) noexcept
    {
        return Vec3(HalfToFloat(static_cast<uint16_t>((p & 0x7ffu) << 4)),
                    HalfToFloat(static_cast<uint16_t>(((p >> 11) & 0x7ffu) << 4)),
                    HalfToFloat(static_cast<uint16_t>(((p >> 22) & 0x3ffu) << 5)));
    }

    //============================================================
    // RGBE (Radiance HDR): R | G << 8 | B << 16 | E << 24
    //============================================================
    inline uint32_t PackRGBE(const Vec3& rgb) noexcept
    {
        float r = Max(rgb.x, 0.0f), g = Max(rgb.y, 0.0f), b = Max(rgb.z, 0.0f);
        float v = Max(r, Max(g, b));
        if (!(v >= 1e-32f) || !IsFinite(v))
            return 0u;
        int e = ilogbf(v) + 1;
        float scale = ldexpf(256.0f, -e);
        uint32_t r8 = Min(static_cast<uint32_t>(r * scale), 255u);
        uint32_t g8 = Min(static_cast<uint32_t>(g * scale), 255u);
        uint32_t b8 = Min(static_cast<uint32_t>(b * scale), 255u);
        return r8 | (g8 << 8) | (b8 << 16) | (static_cast<uint32_t>(e + 128) << 24);
    }

    inline Vec3 UnpackRGBE(uint32_t p) noexcept
    {
        uint32_t e = p >> 24;
        if (e == 0u)
            return Vec3(0.0f, 0.0f, 0.0f);
        float f = ldexpf(1.0f, static_cast<int>(e) - (128 + 8));
        return Vec3((static_cast<float>(p & 0xffu) + 0.5f) * f,
                    (static_cast<float>((p >> 8) & 0xffu) + 0.5f) * f,
                    (static_cast<float>((p >> 16) & 0xffu) + 0.5f) * f);
    }

    //============================================================
    // Smallest-three quaternion: index of the dropped largest component in bits 30-31,
    // the other three (in x, y, z, w order) as 10-bit values in bits 20-29, 10-19 and 0-9
    //============================================================
    inline uint32_t PackQuatSmallest3(const Quat& rotation) noexcept
    {
        Quat q = rotation.Normalized();
        int largest = 0;
        float best = fabsf(q.x);
        for (int i = 1; i < 4; ++i)
        {
            if (fabsf(q[i]) > best)
            {
                best = fabsf(q[i]);
                largest = i;
            }
        }
        float sign = q[largest] < 0.0f ? -1.0f : 1.0f;
        uint32_t packed = static_cast<uint32_t>(largest) << 30;
        int shift = 20;
        for (int i = 0; i < 4; ++i)
        {
            if (i == largest)
                continue;
            float c = Clamp(q[i] * sign * constants::SQRT_2, -1.0f, 1.0f);
            uint32_t v = static_cast<uint32_t>(roundf((c * 0.5f + 0.5f) * 1023.0f));
            packed |= v << shift;
            shift -= 10;
        }
        return packed;
    }

    inline Quat UnpackQuatSmallest3(uint32_t packed) noexcept
    {
        int largest = static_cast<int>(packed >> 30);
        Quat q(0.0f, 0.0f, 0.0f, 0.0f);
        float sumSq = 0.0f;
        int shift = 20;
        for (int i = 0; i < 4; ++i)
        {
            if (i == largest)
                continue;
            float c = (static_cast<float>((packed >> shift) & 0x3ffu) / 1023.0f * 2.0f - 1.0f) * constants::INV_SQRT_2;
            q[i] = c;
            sumSq += c * c;
            shift -= 10;
        }
        q[largest] = sqrtf(Max(0.0f, 1.0f - sumSq));
        return q.Normalized();
    }
} // namespace xg
