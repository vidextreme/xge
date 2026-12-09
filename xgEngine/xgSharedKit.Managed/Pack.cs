// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Compact encodings for GPU, mesh and network data (xgBase/math/xgPack.h), pure C# and
// bit-identical to the native versions.

namespace xg.math
{
    public static class Pack
    {
        // ------------------------------------------------------------
        // Half (float16), round to nearest even
        // ------------------------------------------------------------
        public static ushort FloatToHalf(float value)
        {
            uint u = BitConverter.SingleToUInt32Bits(value);
            uint sign = u & 0x80000000u;
            u ^= sign;
            uint o;
            if (u >= (143u << 23))
                o = u > (255u << 23) ? 0x7e00u : 0x7c00u;
            else if (u < (113u << 23))
            {
                float f = BitConverter.UInt32BitsToSingle(u) + BitConverter.UInt32BitsToSingle(126u << 23);
                o = BitConverter.SingleToUInt32Bits(f) - (126u << 23);
            }
            else
            {
                uint mantOdd = (u >> 13) & 1u;
                u += unchecked((uint)((15 - 127) << 23)) + 0xfffu;
                u += mantOdd;
                o = u >> 13;
            }
            return (ushort)(o | (sign >> 16));
        }

        public static float HalfToFloat(ushort half)
        {
            const uint shiftedExp = 0x7c00u << 13;
            uint o = ((uint)half & 0x7fffu) << 13;
            uint exp = shiftedExp & o;
            o += (uint)(127 - 15) << 23;
            if (exp == shiftedExp)
                o += (uint)(128 - 16) << 23;
            else if (exp == 0)
            {
                o += 1u << 23;
                o = BitConverter.SingleToUInt32Bits(BitConverter.UInt32BitsToSingle(o) - BitConverter.UInt32BitsToSingle(113u << 23));
            }
            o |= ((uint)half & 0x8000u) << 16;
            return BitConverter.UInt32BitsToSingle(o);
        }

        // ------------------------------------------------------------
        // SNORM / UNORM
        // ------------------------------------------------------------
        private static float RoundAway(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);

        public static byte PackUnorm8(float v) => (byte)RoundAway(MathX.Clamp(v, 0f, 1f) * 255f);
        public static float UnpackUnorm8(byte v) => v * (1f / 255f);
        public static sbyte PackSnorm8(float v) => (sbyte)RoundAway(MathX.Clamp(v, -1f, 1f) * 127f);
        public static float UnpackSnorm8(sbyte v) => MathF.Max(v * (1f / 127f), -1f);
        public static ushort PackUnorm16(float v) => (ushort)RoundAway(MathX.Clamp(v, 0f, 1f) * 65535f);
        public static float UnpackUnorm16(ushort v) => v * (1f / 65535f);
        public static short PackSnorm16(float v) => (short)RoundAway(MathX.Clamp(v, -1f, 1f) * 32767f);
        public static float UnpackSnorm16(short v) => MathF.Max(v * (1f / 32767f), -1f);

        // x in the low byte
        public static uint PackUnorm4x8(Vector4 v)
            => PackUnorm8(v.x) | ((uint)PackUnorm8(v.y) << 8) | ((uint)PackUnorm8(v.z) << 16) | ((uint)PackUnorm8(v.w) << 24);

        public static Vector4 UnpackUnorm4x8(uint p)
            => new(UnpackUnorm8((byte)p), UnpackUnorm8((byte)(p >> 8)), UnpackUnorm8((byte)(p >> 16)), UnpackUnorm8((byte)(p >> 24)));

        public static uint PackSnorm4x8(Vector4 v)
            => (byte)PackSnorm8(v.x) | ((uint)(byte)PackSnorm8(v.y) << 8) | ((uint)(byte)PackSnorm8(v.z) << 16) | ((uint)(byte)PackSnorm8(v.w) << 24);

        public static Vector4 UnpackSnorm4x8(uint p)
            => new(UnpackSnorm8((sbyte)p), UnpackSnorm8((sbyte)(p >> 8)), UnpackSnorm8((sbyte)(p >> 16)), UnpackSnorm8((sbyte)(p >> 24)));

        public static uint PackUnorm2x16(Vector2 v) => PackUnorm16(v.x) | ((uint)PackUnorm16(v.y) << 16);
        public static Vector2 UnpackUnorm2x16(uint p) => new(UnpackUnorm16((ushort)p), UnpackUnorm16((ushort)(p >> 16)));
        public static uint PackSnorm2x16(Vector2 v) => (ushort)PackSnorm16(v.x) | ((uint)(ushort)PackSnorm16(v.y) << 16);
        public static Vector2 UnpackSnorm2x16(uint p) => new(UnpackSnorm16((short)p), UnpackSnorm16((short)(p >> 16)));
        public static uint PackHalf2x16(Vector2 v) => FloatToHalf(v.x) | ((uint)FloatToHalf(v.y) << 16);
        public static Vector2 UnpackHalf2x16(uint p) => new(HalfToFloat((ushort)p), HalfToFloat((ushort)(p >> 16)));

        // ------------------------------------------------------------
        // Octahedral unit vectors (Cigolle et al. 2014)
        // ------------------------------------------------------------
        public static Vector2 OctEncode(Vector3 n)
        {
            float l1 = MathF.Abs(n.x) + MathF.Abs(n.y) + MathF.Abs(n.z);
            if (l1 <= 0f)
                return new Vector2(0f, 0f);
            float px = n.x / l1, py = n.y / l1;
            if (n.z < 0f)
            {
                float ox = (1f - MathF.Abs(py)) * (px >= 0f ? 1f : -1f);
                float oy = (1f - MathF.Abs(px)) * (py >= 0f ? 1f : -1f);
                px = ox;
                py = oy;
            }
            return new Vector2(px, py);
        }

        public static Vector3 OctDecode(Vector2 e)
        {
            Vector3 v = new(e.x, e.y, 1f - MathF.Abs(e.x) - MathF.Abs(e.y));
            if (v.z < 0f)
            {
                float ox = (1f - MathF.Abs(v.y)) * (v.x >= 0f ? 1f : -1f);
                float oy = (1f - MathF.Abs(v.x)) * (v.y >= 0f ? 1f : -1f);
                v.x = ox;
                v.y = oy;
            }
            return v.Normalized();
        }

        // Two SNORM16 components
        public static uint PackOct32(Vector3 n) => PackSnorm2x16(OctEncode(n));
        public static Vector3 UnpackOct32(uint p) => OctDecode(UnpackSnorm2x16(p));

        // Two SNORM8 components
        public static ushort PackOct16(Vector3 n)
        {
            Vector2 e = OctEncode(n);
            return (ushort)((byte)PackSnorm8(e.x) | ((byte)PackSnorm8(e.y) << 8));
        }

        public static Vector3 UnpackOct16(ushort p) => OctDecode(new Vector2(UnpackSnorm8((sbyte)p), UnpackSnorm8((sbyte)(p >> 8))));

        // ------------------------------------------------------------
        // R11G11B10F (negatives and NaN become 0, overflow saturates)
        // ------------------------------------------------------------
        private static uint FloatToSmallFloat(float v, int dropBits, uint maxFinite)
        {
            if (!(v > 0f))
                return 0u;
            uint bits = FloatToHalf(v) & 0x7fffu;
            if (bits >= 0x7c00u)
                return maxFinite;
            uint r = (bits + ((1u << (dropBits - 1)) - 1u) + ((bits >> dropBits) & 1u)) >> dropBits;
            return Math.Min(r, maxFinite);
        }

        public static uint PackR11G11B10F(Vector3 rgb)
            => FloatToSmallFloat(rgb.x, 4, 0x7bfu) | (FloatToSmallFloat(rgb.y, 4, 0x7bfu) << 11) | (FloatToSmallFloat(rgb.z, 5, 0x3dfu) << 22);

        public static Vector3 UnpackR11G11B10F(uint p) => new(
            HalfToFloat((ushort)((p & 0x7ffu) << 4)),
            HalfToFloat((ushort)(((p >> 11) & 0x7ffu) << 4)),
            HalfToFloat((ushort)(((p >> 22) & 0x3ffu) << 5)));

        // ------------------------------------------------------------
        // RGBE (Radiance HDR): R | G << 8 | B << 16 | E << 24
        // ------------------------------------------------------------
        public static uint PackRGBE(Vector3 rgb)
        {
            float r = MathF.Max(rgb.x, 0f), g = MathF.Max(rgb.y, 0f), b = MathF.Max(rgb.z, 0f);
            float v = MathF.Max(r, MathF.Max(g, b));
            if (!(v >= 1e-32f) || !float.IsFinite(v))
                return 0u;
            int e = MathF.ILogB(v) + 1;
            float scale = MathF.ScaleB(256f, -e);
            uint r8 = Math.Min((uint)(r * scale), 255u);
            uint g8 = Math.Min((uint)(g * scale), 255u);
            uint b8 = Math.Min((uint)(b * scale), 255u);
            return r8 | (g8 << 8) | (b8 << 16) | ((uint)(e + 128) << 24);
        }

        public static Vector3 UnpackRGBE(uint p)
        {
            uint e = p >> 24;
            if (e == 0u)
                return new Vector3(0f, 0f, 0f);
            float f = MathF.ScaleB(1f, (int)e - (128 + 8));
            return new Vector3(((p & 0xffu) + 0.5f) * f, (((p >> 8) & 0xffu) + 0.5f) * f, (((p >> 16) & 0xffu) + 0.5f) * f);
        }

        // ------------------------------------------------------------
        // Smallest-three quaternion: dropped component index in bits 30-31, the other three
        // (x, y, z, w order) as 10-bit values in bits 20-29, 10-19 and 0-9
        // ------------------------------------------------------------
        public static uint PackQuatSmallest3(Quaternion rotation)
        {
            Quaternion q = rotation.Normalized();
            int largest = 0;
            float best = MathF.Abs(q.x);
            for (int i = 1; i < 4; ++i)
            {
                if (MathF.Abs(q[i]) > best)
                {
                    best = MathF.Abs(q[i]);
                    largest = i;
                }
            }
            float sign = q[largest] < 0f ? -1f : 1f;
            uint packed = (uint)largest << 30;
            int shift = 20;
            for (int i = 0; i < 4; ++i)
            {
                if (i == largest)
                    continue;
                float c = MathX.Clamp(q[i] * sign * MathX.Sqrt2, -1f, 1f);
                packed |= (uint)RoundAway((c * 0.5f + 0.5f) * 1023f) << shift;
                shift -= 10;
            }
            return packed;
        }

        public static Quaternion UnpackQuatSmallest3(uint packed)
        {
            int largest = (int)(packed >> 30);
            Quaternion q = new(0f, 0f, 0f, 0f);
            float sumSq = 0f;
            int shift = 20;
            for (int i = 0; i < 4; ++i)
            {
                if (i == largest)
                    continue;
                float c = (((packed >> shift) & 0x3ffu) / 1023f * 2f - 1f) * MathX.InvSqrt2;
                q[i] = c;
                sumSq += c * c;
                shift -= 10;
            }
            q[largest] = MathF.Sqrt(MathF.Max(0f, 1f - sumSq));
            return q.Normalized();
        }
    }
}
