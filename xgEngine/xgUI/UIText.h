// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgResources.h"
#include "xgUI.h"

struct FT_LibraryRec_;
struct FT_FaceRec_;
struct hb_font_t;

namespace xg
{
    class Renderer;
}

namespace xg::ui
{
    // One picture of a text: a glyph of a font, not a character, as scripts join, split and reorder those. They are kept in reading
    // order; TextSystem::Place says where they show.
    struct ShapedGlyph
    {
        uint32_t Font;
        uint32_t Glyph;
        // The first byte of the characters it stands for, and how many there are. Glyphs of the same characters share them.
        uint32_t Cluster;
        uint32_t Length;
        // For a font size of 1.
        float Advance;
        float X;
        float Y;
        bool Space;
        bool Break;
        bool NewLine;
        // Letter spacing goes after it.
        bool Loose;
        // Odd: right to left.
        uint8_t Level;
        // Which way its paragraph runs.
        bool RightToLeft;
    };

    struct TextLine
    {
        uint32_t First;
        uint32_t Count;
        float Width;
        // The dots after a line that was cut.
        bool Ellipsis;
        float Dots;
        // The spaces at its end, which Width leaves out.
        float Hang;
        bool RightToLeft;
    };

    struct PlacedGlyph
    {
        uint32_t Index;
        // From the left end of the line to the pen.
        float X;
    };

    // Characters that show as one, from left to right.
    struct TextCluster
    {
        uint32_t Start;
        uint32_t End;
        float Left;
        float Right;
        bool RightToLeft;
    };

    struct TextStyle
    {
        uint32_t Font = 0;
        float Size = 24.0f;
        float Spacing = 0.0f;
        float LineHeight = 1.0f;
        bool Bold = false;
        // The document is mirrored: text without a direction of its own runs from the right.
        bool RightToLeft = false;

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

    // How a font's letters are drawn (the font's asset settings).
    enum class LetterMode : uint32_t
    {
        // Pictures at the size shown; distance fields in the world, for very big or growing letters and for effects.
        Automatic = 0,
        // Distance fields only for effects.
        Bitmap = 1,
        DistanceField = 2,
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
        // A distance field: how far it reaches from one end to the other, for a font size of 1.
        float Span = 0.0f;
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
        static float GlyphWidth(const ShapedGlyph& glyph, const TextStyle& style) { return glyph.Advance * style.Size + (glyph.Loose ? style.Spacing : 0.0f); }
        // The glyphs of a line from left to right.
        static void Place(const ShapedText& text, const TextLine& line, const TextStyle& style, std::vector<PlacedGlyph>& placed);
        static void Clusters(const ShapedText& text, const TextLine& line, const TextStyle& style, std::vector<TextCluster>& clusters);

        // size in pixels, fraction of a pixel to the right in quarters. False for a glyph without a picture.
        bool GetGlyph(uint32_t font, uint32_t glyph, bool bold, float size, uint32_t quarter, AtlasGlyph& result);
        // A distance field; the result's position, size and span are for a font size of 1.
        bool GetDistanceGlyph(uint32_t font, uint32_t glyph, bool bold, AtlasGlyph& result);
        LetterMode ModeOf(uint32_t font);
        // The renderer's id of a page.
        uint64_t PageTexture(uint32_t page) const { return page < _pages.size() ? _pages[page].Texture : 0; }
        void Upload();

    private:
        static constexpr uint32_t RegularWeight = 400;
        static constexpr uint32_t BoldWeight = 700;

        struct Font
        {
            ResourceGUID Asset = {};
            ResourceGUID BoldAsset = {};
            // The weight asked of a variable font.
            uint32_t Weight = RegularWeight;
            // It has weights to choose from; its letters are bold as they are.
            bool Variable = false;
            bool Heavy = false;
            std::vector<uint8_t> Data;
            FT_FaceRec_* Face = nullptr;
            hb_font_t* Shaper = nullptr;
            uint32_t PixelSize = 0;
            LetterMode Mode = LetterMode::Automatic;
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

        uint32_t FontOf(const ResourceGUID& asset, uint32_t weight = RegularWeight);
        // The font for bold text: its bold file, or a variable font at that weight, or itself.
        uint32_t BoldOf(uint32_t font);
        Font* Load(uint32_t font);
        static void Free(Font& font);
        void Miss(uint32_t character);
        void ForgetMissing();
        // Puts a picture of alphas into the atlas; false when there is no room left.
        bool Store(const uint8_t* pixels, int32_t width, int32_t height, ptrdiff_t pitch, AtlasGlyph& glyph);
        bool Place(int32_t width, int32_t height, uint32_t& page, int32_t& x, int32_t& y);
        void Clear();

        ResourceSystem* _resources = nullptr;
        Renderer* _renderer = nullptr;
        FT_LibraryRec_* _library = nullptr;
        std::vector<std::unique_ptr<Font>> _fonts;
        std::vector<uint32_t> _fallbacks;
        // Characters no font has, one per script, and the frames until that is said: fallback fonts may still come.
        std::vector<uint32_t> _missing;
        size_t _missingSaid = 0;
        uint32_t _missingWait = 0;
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
