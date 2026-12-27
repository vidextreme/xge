// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgResources.h"
#include "xgUI.h"

struct FT_LibraryRec_;
struct FT_FaceRec_;

namespace xg
{
    class Renderer;
}

namespace xg::ui
{
    // One letter as it is drawn: a glyph of a font, not a character, so later scripts can join, split and reorder them.
    struct ShapedGlyph
    {
        uint32_t Font;
        uint32_t Glyph;
        // The first byte of the characters it stands for, and how many there are.
        uint32_t Cluster;
        uint32_t Length;
        // For a font size of 1.
        float Advance;
        float X;
        float Y;
        bool Space;
        bool Break;
        bool NewLine;
    };

    struct TextLine
    {
        uint32_t First;
        uint32_t Count;
        float Width;
        // The dots after a line that was cut.
        bool Ellipsis;
    };

    struct TextStyle
    {
        uint32_t Font = 0;
        float Size = 24.0f;
        float Spacing = 0.0f;
        float LineHeight = 1.0f;
        bool Bold = false;

        bool operator==(const TextStyle& other) const = default;
    };

    struct ShapedText
    {
        std::vector<ShapedGlyph> Glyphs;
        // For a font size of 1.
        float Ascent = 0.0f;
        float Descent = 0.0f;
        float Height = 0.0f;
    };

    struct AtlasGlyph
    {
        uint32_t Page = 0;
        // Pixels from the pen to the picture, and its size.
        float X = 0.0f;
        float Y = 0.0f;
        float Width = 0.0f;
        float Height = 0.0f;
        float U0 = 0.0f;
        float V0 = 0.0f;
        float U1 = 0.0f;
        float V1 = 0.0f;
        // What the picture's pixels are to the size asked for: big letters are drawn from a smaller picture.
        float Scale = 1.0f;
    };

    // Fonts, glyph pictures and the atlas pages they are in. A picture is found by font, glyph number, size and mode.
    class TextSystem
    {
    public:
        TextSystem();
        ~TextSystem();

        void SetResources(ResourceSystem* resources) { _resources = resources; }
        void SetRenderer(Renderer* renderer);
        void DropRenderer(bool destroy);

        // 0 is the default font. An id stays the same for one asset.
        uint32_t FindFont(std::string_view asset);
        void SetFallbacks(const ResourceGUID* fonts, uint32_t count);
        void Invalidate(const ResourceGUID& asset);
        // Goes up when text has to be measured again.
        uint32_t Version() const { return _version; }
        // Goes up when the atlas was emptied and everything has to be drawn again.
        uint32_t AtlasVersion() const { return _atlasVersion; }

        void Shape(std::string_view text, const TextStyle& style, ShapedText& result);
        // width < 0: only at line ends in the text. maxLines 0: any number.
        void BreakLines(const ShapedText& text, const TextStyle& style, float width, bool wrap, uint32_t maxLines, bool ellipsis, std::vector<TextLine>& lines);
        static float GlyphWidth(const ShapedGlyph& glyph, const TextStyle& style) { return glyph.Advance * style.Size + style.Spacing; }

        // size in pixels, fraction of a pixel to the right in quarters. False for a glyph without a picture.
        bool GetGlyph(uint32_t font, uint32_t glyph, bool bold, float size, uint32_t quarter, AtlasGlyph& result);
        // The renderer's id of a page.
        uint64_t PageTexture(uint32_t page) const { return page < _pages.size() ? _pages[page].Texture : 0; }
        void Upload();

    private:
        struct Font
        {
            ResourceGUID Asset = {};
            ResourceGUID BoldAsset = {};
            std::vector<uint8_t> Data;
            FT_FaceRec_* Face = nullptr;
            uint32_t PixelSize = 0;
            bool Tried = false;
        };

        struct Page
        {
            uint64_t Texture = 0;
            std::vector<uint32_t> Pixels;
            int32_t ShelfX = 0;
            int32_t ShelfY = 0;
            int32_t ShelfHeight = 0;
            int32_t DirtyTop = 0;
            int32_t DirtyBottom = 0;
        };

        struct GlyphKey
        {
            uint32_t Font;
            uint32_t Glyph;
            uint32_t Size;
            // Bits 0-1 the quarter, bit 2 made bold, bits 8-15 the mode (0 = a picture).
            uint32_t Kind;

            bool operator==(const GlyphKey& other) const = default;
        };

        struct GlyphHash
        {
            size_t operator()(const GlyphKey& key) const
            {
                uint64_t hash = (static_cast<uint64_t>(key.Font) << 32 | key.Glyph) * 0x9E3779B97F4A7C15ull;
                hash ^= (static_cast<uint64_t>(key.Size) << 32 | key.Kind) * 0xC2B2AE3D27D4EB4Full;
                return static_cast<size_t>(hash ^ (hash >> 29));
            }
        };

        struct CachedGlyph
        {
            AtlasGlyph Glyph;
            bool Empty = false;
        };

        uint32_t FontOf(const ResourceGUID& asset);
        Font* Load(uint32_t font);
        bool Place(int32_t width, int32_t height, uint32_t& page, int32_t& x, int32_t& y);
        void Clear();

        ResourceSystem* _resources = nullptr;
        Renderer* _renderer = nullptr;
        FT_LibraryRec_* _library = nullptr;
        std::vector<std::unique_ptr<Font>> _fonts;
        std::vector<uint32_t> _fallbacks;
        std::vector<Page> _pages;
        std::unordered_map<GlyphKey, CachedGlyph, GlyphHash> _glyphs;
        uint32_t _version = 1;
        uint32_t _atlasVersion = 1;
        bool _full = false;
    };

    // The character at a byte and where the next one is; broken text gives U+FFFD.
    uint32_t NextCharacter(std::string_view text, size_t& at);
    size_t PreviousCharacter(std::string_view text, size_t at);
}
