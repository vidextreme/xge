// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ImageTGA.h"

#include <algorithm>
#include <cstdlib>
#include <cstring>

namespace xg::detail {

    namespace {

        constexpr int _headerSize = 18;
        constexpr int _maxDimension = 32768;

        enum TGAType : uint8_t
        {
            TGAColorMapped = 1,
            TGATrueColor = 2,
            TGAGrayscale = 3,
            TGARLEFlag = 8,
        };

        uint16_t ReadU16(const uint8_t* p)
        {
            return static_cast<uint16_t>(p[0] | (p[1] << 8));
        }

        uint8_t Expand5(uint32_t value)
        {
            return static_cast<uint8_t>((value << 3) | (value >> 2));
        }

        void ReadColor(const uint8_t* p, int bits, bool attributeAlpha, uint8_t* out)
        {
            switch (bits)
            {
            case 15:
            case 16:
            {
                const uint32_t v = ReadU16(p);
                out[0] = Expand5((v >> 10) & 31);
                out[1] = Expand5((v >> 5) & 31);
                out[2] = Expand5(v & 31);
                out[3] = (bits == 16 && attributeAlpha) ? ((v & 0x8000) ? 255 : 0) : 255;
                break;
            }
            case 24:
                out[0] = p[2];
                out[1] = p[1];
                out[2] = p[0];
                out[3] = 255;
                break;
            default:
                out[0] = p[2];
                out[1] = p[1];
                out[2] = p[0];
                out[3] = p[3];
                break;
            }
        }

        struct TGAReader
        {
            uint8_t Type = 0;
            int PixelBits = 0;
            int PixelBytes = 0;
            bool AttributeAlpha = false;
            const uint8_t* Palette = nullptr;
            int PaletteFirst = 0;
            int PaletteCount = 0;
            int PaletteBits = 0;
            int PaletteBytes = 0;

            bool Convert(const uint8_t* p, uint8_t* out) const
            {
                if (Type == TGAColorMapped)
                {
                    const int index = (PixelBytes == 1 ? p[0] : ReadU16(p)) - PaletteFirst;
                    if (index < 0 || index >= PaletteCount)
                        return false;
                    ReadColor(Palette + static_cast<size_t>(index) * PaletteBytes, PaletteBits, AttributeAlpha, out);
                    return true;
                }
                if (Type == TGAGrayscale)
                {
                    out[0] = out[1] = out[2] = p[0];
                    out[3] = PixelBytes == 2 ? p[1] : 255;
                    return true;
                }
                ReadColor(p, PixelBits, AttributeAlpha, out);
                return true;
            }
        };

        bool ValidDepth(uint8_t type, int bits)
        {
            switch (type)
            {
            case TGAColorMapped: return bits == 8 || bits == 16;
            case TGATrueColor: return bits == 15 || bits == 16 || bits == 24 || bits == 32;
            case TGAGrayscale: return bits == 8 || bits == 16;
            default: return false;
            }
        }

        bool ValidPaletteDepth(int bits)
        {
            return bits == 15 || bits == 16 || bits == 24 || bits == 32;
        }

    } // namespace

    bool DecodeTGA(const uint8_t* data, size_t size, ImageRGBA* image)
    {
        if (!image)
            return false;
        *image = {};
        if (!data || size < _headerSize)
            return false;

        const int idLength = data[0];
        const uint8_t mapType = data[1];
        const uint8_t imageType = data[2];
        const int mapFirst = ReadU16(data + 3);
        const int mapLength = ReadU16(data + 5);
        const int mapBits = data[7];
        const int width = ReadU16(data + 12);
        const int height = ReadU16(data + 14);
        const int pixelBits = data[16];
        const uint8_t descriptor = data[17];

        TGAReader reader;
        reader.Type = static_cast<uint8_t>(imageType & ~TGARLEFlag);
        const bool rle = (imageType & TGARLEFlag) != 0;
        if (mapType > 1 || !ValidDepth(reader.Type, pixelBits))
            return false;
        if (reader.Type == TGAColorMapped && mapType != 1)
            return false;
        if (width <= 0 || height <= 0 || width > _maxDimension || height > _maxDimension)
            return false;

        reader.PixelBits = pixelBits;
        reader.PixelBytes = (pixelBits + 7) / 8;
        reader.AttributeAlpha = (descriptor & 0x0F) != 0;

        size_t offset = _headerSize + static_cast<size_t>(idLength);
        if (mapType == 1)
        {
            if (!ValidPaletteDepth(mapBits))
                return false;
            const size_t paletteBytes = static_cast<size_t>((mapBits + 7) / 8) * mapLength;
            if (offset + paletteBytes > size)
                return false;
            reader.Palette = data + offset;
            reader.PaletteFirst = mapFirst;
            reader.PaletteCount = mapLength;
            reader.PaletteBits = mapBits;
            reader.PaletteBytes = (mapBits + 7) / 8;
            offset += paletteBytes;
        }
        if (offset > size)
            return false;

        const size_t pixelCount = static_cast<size_t>(width) * static_cast<size_t>(height);
        uint8_t* pixels = static_cast<uint8_t*>(std::malloc(pixelCount * 4));
        if (!pixels)
            return false;

        const bool topOrigin = (descriptor & 0x20) != 0;
        const bool rightToLeft = (descriptor & 0x10) != 0;
        const size_t pixelBytes = static_cast<size_t>(reader.PixelBytes);
        const uint8_t* cursor = data + offset;
        const uint8_t* end = data + size;

        auto store = [&](size_t index, const uint8_t* source) -> bool
        {
            const int x = static_cast<int>(index % static_cast<size_t>(width));
            const int y = static_cast<int>(index / static_cast<size_t>(width));
            const int dx = rightToLeft ? width - 1 - x : x;
            const int dy = topOrigin ? y : height - 1 - y;
            return reader.Convert(source, pixels + (static_cast<size_t>(dy) * width + dx) * 4);
        };

        bool ok = true;
        size_t index = 0;
        while (ok && index < pixelCount)
        {
            if (!rle)
            {
                if (static_cast<size_t>(end - cursor) < pixelBytes)
                {
                    ok = false;
                    break;
                }
                ok = store(index++, cursor);
                cursor += pixelBytes;
                continue;
            }

            if (cursor >= end)
            {
                ok = false;
                break;
            }
            const uint8_t packet = *cursor++;
            const size_t count = (std::min)(static_cast<size_t>((packet & 0x7F) + 1), pixelCount - index);
            if (packet & 0x80)
            {
                if (static_cast<size_t>(end - cursor) < pixelBytes)
                {
                    ok = false;
                    break;
                }
                for (size_t i = 0; ok && i < count; ++i)
                    ok = store(index++, cursor);
                cursor += pixelBytes;
            }
            else
            {
                if (static_cast<size_t>(end - cursor) < pixelBytes * count)
                {
                    ok = false;
                    break;
                }
                for (size_t i = 0; ok && i < count; ++i, cursor += pixelBytes)
                    ok = store(index++, cursor);
            }
        }

        if (!ok)
        {
            std::free(pixels);
            return false;
        }
        image->Width = width;
        image->Height = height;
        image->Pixels = pixels;
        return true;
    }

} // namespace xg::detail
