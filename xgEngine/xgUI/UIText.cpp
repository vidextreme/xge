// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIText.h"
#include <ft2build.h>
#include FT_FREETYPE_H
#include FT_OUTLINE_H
#include "xgChunkFile.h"
#include "xgLog.h"
#include "xgRenderer.h"

namespace xg::ui
{
    namespace
    {
        constexpr uint32_t TagFontHeader = MakeChunkTag('F', 'N', 'H', 'D');
        constexpr uint32_t TagFontFile = MakeChunkTag('F', 'N', 'T', 'F');
        constexpr int32_t PageSize = 1024;
        constexpr uint32_t MaxPages = 8;
        constexpr float MaxGlyphPixels = 256.0f;
        constexpr uint32_t DefaultFont = 0;
        constexpr uint32_t DefaultBoldFont = 1;
        // gameroot/engine/assets/fonts/default.ttf and default.bold.ttf.
        constexpr ResourceGUID DefaultFontAsset = { 0xe0f0000000000000ull, 0x0000000000000f01ull };
        constexpr ResourceGUID DefaultBoldFontAsset = { 0xe0f0000000000000ull, 0x0000000000000f02ull };

        bool Same(const ResourceGUID& a, const ResourceGUID& b) { return a.Hi == b.Hi && a.Lo == b.Lo; }

        bool IsIdeograph(uint32_t c)
        {
            return (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF)
                || (c >= 0x20000 && c <= 0x3FFFF);
        }

        float From26(FT_Pos value) { return static_cast<float>(value) / 64.0f; }
    }

    uint32_t NextCharacter(std::string_view text, size_t& at)
    {
        const auto byte = [&](size_t i) { return static_cast<uint8_t>(text[i]); };
        const uint32_t first = byte(at++);
        if (first < 0x80)
            return first;
        const int more = first >= 0xF0 && first < 0xF8 ? 3 : first >= 0xE0 && first < 0xF0 ? 2 : first >= 0xC2 && first < 0xE0 ? 1 : 0;
        if (more == 0)
            return 0xFFFD;
        uint32_t c = first & (0x3Fu >> more);
        for (int i = 0; i < more; ++i)
        {
            if (at >= text.size() || (byte(at) & 0xC0) != 0x80)
                return 0xFFFD;
            c = c << 6 | (byte(at++) & 0x3Fu);
        }
        return c;
    }

    size_t PreviousCharacter(std::string_view text, size_t at)
    {
        at = (std::min)(at, text.size());
        if (at == 0)
            return 0;
        --at;
        while (at > 0 && (static_cast<uint8_t>(text[at]) & 0xC0) == 0x80)
            --at;
        return at;
    }

    TextSystem::TextSystem()
    {
        FT_Init_FreeType(&_library);
        _fonts.push_back(std::make_unique<Font>());
        _fonts.back()->Asset = DefaultFontAsset;
        _fonts.back()->BoldAsset = DefaultBoldFontAsset;
        _fonts.push_back(std::make_unique<Font>());
        _fonts.back()->Asset = DefaultBoldFontAsset;
    }

    TextSystem::~TextSystem()
    {
        for (auto& font : _fonts)
            if (font->Face)
                FT_Done_Face(font->Face);
        if (_library)
            FT_Done_FreeType(_library);
    }

    void TextSystem::SetRenderer(Renderer* renderer)
    {
        if (_renderer == renderer)
            return;
        DropRenderer(false);
        _renderer = renderer;
    }

    void TextSystem::DropRenderer(bool destroy)
    {
        if (destroy && _renderer)
            for (const Page& page : _pages)
                if (page.Texture)
                    _renderer->DestroyUITexture(page.Texture);
        _renderer = nullptr;
        _pages.clear();
        _glyphs.clear();
        ++_atlasVersion;
    }

    uint32_t TextSystem::FontOf(const ResourceGUID& asset)
    {
        for (size_t i = 0; i < _fonts.size(); ++i)
            if (Same(_fonts[i]->Asset, asset))
                return static_cast<uint32_t>(i);
        _fonts.push_back(std::make_unique<Font>());
        _fonts.back()->Asset = asset;
        return static_cast<uint32_t>(_fonts.size() - 1);
    }

    uint32_t TextSystem::FindFont(std::string_view asset)
    {
        if (asset.empty())
            return DefaultFont;
        ResourceID id = {};
        if (!ParseResourceID(std::string(asset).c_str(), &id))
            return DefaultFont;
        return FontOf(id.File);
    }

    void TextSystem::SetFallbacks(const ResourceGUID* fonts, uint32_t count)
    {
        std::vector<uint32_t> next;
        for (uint32_t i = 0; i < count; ++i)
            next.push_back(FontOf(fonts[i]));
        if (next == _fallbacks)
            return;
        _fallbacks = std::move(next);
        ++_version;
    }

    void TextSystem::Invalidate(const ResourceGUID& asset)
    {
        for (auto& font : _fonts)
        {
            if (!Same(font->Asset, asset))
                continue;
            if (font->Face)
                FT_Done_Face(font->Face);
            font->Face = nullptr;
            font->Data.clear();
            font->Tried = false;
            ++_version;
            Clear();
        }
    }

    TextSystem::Font* TextSystem::Load(uint32_t index)
    {
        if (index >= _fonts.size())
            return nullptr;
        Font& font = *_fonts[index];
        if (font.Tried || !_resources)
            return font.Face ? &font : nullptr;
        font.Tried = true;
        ResourceBlob blob = {};
        char text[ResourceIDTextCapacity] = {};
        const ResourceID id = { font.Asset, {} };
        FormatResourceID(&id, text, ResourceIDTextCapacity);
        if (!_resources->ReadFile(&font.Asset, "xde", &blob))
        {
            xg::Log(MessageType::Warning, "[UI] %s: no .xde font in the resource sources", text);
            return nullptr;
        }
        const auto* data = static_cast<const uint8_t*>(blob.Data);
        if (ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid)
        {
            uint64_t cursor = sizeof(ChunkFileHeader);
            ChunkView item;
            while (cursor < blob.Size && font.Data.empty() && chunkfile::ReadChunk(data, blob.Size, cursor, item))
            {
                if (item.Type != ChunkTagItem)
                    continue;
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                ChunkView child;
                while (inner < end && chunkfile::ReadChunk(data, end, inner, child))
                {
                    if (child.Type == TagFontHeader && child.Size >= 24)
                        std::memcpy(&font.BoldAsset, data + child.Offset + 8, sizeof(ResourceGUID));
                    else if (child.Type == TagFontFile && child.Size > 0)
                        font.Data.assign(data + child.Offset, data + child.Offset + child.Size);
                }
            }
        }
        _resources->FreeBlob(&blob);
        if (font.Data.empty() || FT_New_Memory_Face(_library, font.Data.data(), static_cast<FT_Long>(font.Data.size()), 0, &font.Face) != 0
            || !FT_IS_SCALABLE(font.Face))
        {
            if (font.Face)
                FT_Done_Face(font.Face);
            font.Face = nullptr;
            font.Data.clear();
            xg::Log(MessageType::Warning, "[UI] %s: not a font that can be used", text);
            return nullptr;
        }
        return &font;
    }

    void TextSystem::Shape(std::string_view text, const TextStyle& style, ShapedText& result)
    {
        result.Glyphs.clear();
        uint32_t chain[18];
        uint32_t chainCount = 0;
        const auto add = [&](uint32_t font)
        {
            if (chainCount < 16 && Load(font))
                chain[chainCount++] = font;
        };
        uint32_t main = style.Font;
        if (style.Bold && Load(main) && !IsZero(_fonts[main]->BoldAsset))
            main = FontOf(_fonts[main]->BoldAsset);
        add(main);
        if (main != style.Font)
            add(style.Font);
        for (uint32_t font : _fallbacks)
            add(font);
        add(style.Bold ? DefaultBoldFont : DefaultFont);
        add(DefaultFont);

        if (chainCount == 0)
        {
            result.Ascent = 0.8f;
            result.Descent = 0.2f;
            result.Height = 1.2f;
        }
        else
        {
            const FT_Face face = _fonts[chain[0]]->Face;
            const float units = 1.0f / static_cast<float>(face->units_per_EM);
            result.Ascent = static_cast<float>(face->ascender) * units;
            result.Descent = -static_cast<float>(face->descender) * units;
            result.Height = (std::max)(static_cast<float>(face->height) * units, result.Ascent + result.Descent);
        }

        uint32_t before = 0;
        uint32_t beforeGlyph = 0;
        uint32_t beforeFont = UINT32_MAX;
        size_t at = 0;
        while (at < text.size())
        {
            const size_t start = at;
            const uint32_t c = NextCharacter(text, at);
            if (c == '\r')
                continue;
            ShapedGlyph glyph = {};
            glyph.Cluster = static_cast<uint32_t>(start);
            glyph.Length = static_cast<uint32_t>(at - start);
            glyph.NewLine = c == '\n';
            glyph.Space = c == ' ' || c == '\t' || c == '\n' || c == 0x3000;
            glyph.Break = glyph.Space || c == '-' || c == 0x2013 || c == 0x2014 || c == 0x200B || IsIdeograph(c);
            if (IsIdeograph(c) && !result.Glyphs.empty() && !IsIdeograph(before))
                result.Glyphs.back().Break = true;
            const uint32_t shown = c == '\t' ? ' ' : c == 0x200B ? 0 : c;
            if (!glyph.NewLine && shown != 0 && chainCount != 0)
            {
                uint32_t font = chain[0];
                uint32_t index = 0;
                for (uint32_t i = 0; i < chainCount && index == 0; ++i)
                {
                    index = FT_Get_Char_Index(_fonts[chain[i]]->Face, shown);
                    if (index != 0)
                        font = chain[i];
                }
                const FT_Face face = _fonts[font]->Face;
                const float units = 1.0f / static_cast<float>(face->units_per_EM);
                glyph.Font = font;
                glyph.Glyph = index;
                if (FT_Load_Glyph(face, index, FT_LOAD_NO_SCALE) == 0)
                    glyph.Advance = static_cast<float>(face->glyph->metrics.horiAdvance) * units;
                if (font == beforeFont && FT_HAS_KERNING(face))
                {
                    FT_Vector kerning = {};
                    if (FT_Get_Kerning(face, beforeGlyph, index, FT_KERNING_UNSCALED, &kerning) == 0 && kerning.x != 0)
                        result.Glyphs.back().Advance += static_cast<float>(kerning.x) * units;
                }
                if (c == '\t')
                    glyph.Advance *= 4.0f;
                beforeFont = font;
                beforeGlyph = index;
            }
            else
                beforeFont = UINT32_MAX;
            before = c;
            result.Glyphs.push_back(glyph);
        }
    }

    void TextSystem::BreakLines(const ShapedText& text, const TextStyle& style, float width, bool wrap, uint32_t maxLines, bool ellipsis,
        std::vector<TextLine>& lines)
    {
        lines.clear();
        const auto& glyphs = text.Glyphs;
        const uint32_t count = static_cast<uint32_t>(glyphs.size());
        const auto widthOf = [&](uint32_t first, uint32_t end)
        {
            while (end > first && glyphs[end - 1].Space)
                --end;
            float sum = 0.0f;
            for (uint32_t i = first; i < end; ++i)
                sum += GlyphWidth(glyphs[i], style);
            return (std::max)(sum - (end > first ? style.Spacing : 0.0f), 0.0f);
        };
        constexpr float Slack = 0.01f;
        uint32_t first = 0;
        float x = 0.0f;
        uint32_t lastBreak = 0;
        for (uint32_t i = 0; i < count; ++i)
        {
            if (glyphs[i].NewLine)
            {
                lines.push_back({ first, i - first, widthOf(first, i), false });
                first = i + 1;
                lastBreak = first;
                x = 0.0f;
                continue;
            }
            const float advance = GlyphWidth(glyphs[i], style);
            if (wrap && width >= 0.0f && !glyphs[i].Space && i > first && x + advance - style.Spacing > width + Slack)
            {
                const uint32_t end = lastBreak > first ? lastBreak : i;
                lines.push_back({ first, end - first, widthOf(first, end), false });
                first = end;
                lastBreak = first;
                x = 0.0f;
                for (uint32_t j = first; j < i; ++j)
                    x += GlyphWidth(glyphs[j], style);
            }
            x += advance;
            if (glyphs[i].Break)
                lastBreak = i + 1;
        }
        lines.push_back({ first, count - first, widthOf(first, count), false });

        const bool cut = maxLines != 0 && lines.size() > maxLines;
        if (cut)
            lines.resize(maxLines);
        if (!ellipsis || width < 0.0f)
            return;
        ShapedText dots;
        Shape("\xE2\x80\xA6", style, dots);
        const float dotsWidth = dots.Glyphs.empty() ? 0.0f : GlyphWidth(dots.Glyphs[0], style);
        for (size_t i = 0; i < lines.size(); ++i)
        {
            TextLine& line = lines[i];
            if (line.Width <= width + Slack && !(cut && i + 1 == lines.size()))
                continue;
            while (line.Count > 0 && widthOf(line.First, line.First + line.Count) + dotsWidth > width)
                --line.Count;
            line.Width = widthOf(line.First, line.First + line.Count) + dotsWidth;
            line.Ellipsis = true;
        }
    }

    bool TextSystem::Place(int32_t width, int32_t height, uint32_t& page, int32_t& x, int32_t& y)
    {
        for (uint32_t i = 0; i <= _pages.size(); ++i)
        {
            if (i == _pages.size())
            {
                if (_pages.size() >= MaxPages)
                    return false;
                Page created;
                created.Pixels.assign(static_cast<size_t>(PageSize) * PageSize, 0x00FFFFFFu);
                created.Texture = _renderer ? _renderer->CreateUITexture(PageSize, PageSize, created.Pixels.data()) : 0;
                _pages.push_back(std::move(created));
            }
            Page& at = _pages[i];
            if (at.ShelfX + width > PageSize)
            {
                if (at.ShelfY + at.ShelfHeight + height > PageSize)
                    continue;
                at.ShelfY += at.ShelfHeight;
                at.ShelfX = 0;
                at.ShelfHeight = 0;
            }
            if (at.ShelfY + height > PageSize)
                continue;
            page = i;
            x = at.ShelfX;
            y = at.ShelfY;
            at.ShelfX += width;
            at.ShelfHeight = (std::max)(at.ShelfHeight, height);
            return true;
        }
        return false;
    }

    void TextSystem::Clear()
    {
        _glyphs.clear();
        for (Page& page : _pages)
        {
            std::fill(page.Pixels.begin(), page.Pixels.end(), 0x00FFFFFFu);
            page.ShelfX = 0;
            page.ShelfY = 0;
            page.ShelfHeight = 0;
            page.DirtyTop = 0;
            page.DirtyBottom = PageSize;
        }
        ++_atlasVersion;
    }

    bool TextSystem::GetGlyph(uint32_t fontIndex, uint32_t glyphIndex, bool bold, float size, uint32_t quarter, AtlasGlyph& result)
    {
        if (!(size > 0.5f))
            return false;
        const float drawn = (std::min)(size, MaxGlyphPixels);
        Font* font = Load(fontIndex);
        if (!font)
            return false;
        const bool embolden = bold && (font->Face->style_flags & FT_STYLE_FLAG_BOLD) == 0;
        const uint32_t pixels = static_cast<uint32_t>(std::lround(drawn * 64.0f));
        const GlyphKey key = { fontIndex, glyphIndex, pixels, quarter & 3u | (embolden ? 4u : 0u) };
        const auto found = _glyphs.find(key);
        if (found != _glyphs.end())
        {
            result = found->second.Glyph;
            result.Scale = size / drawn;
            return !found->second.Empty;
        }

        CachedGlyph cached;
        cached.Empty = true;
        const FT_Face face = font->Face;
        if (font->PixelSize != pixels)
        {
            FT_Set_Char_Size(face, 0, static_cast<FT_F26Dot6>(pixels), 72, 72);
            font->PixelSize = pixels;
        }
        if (FT_Load_Glyph(face, glyphIndex, FT_LOAD_NO_HINTING | FT_LOAD_NO_BITMAP) == 0 && face->glyph->format == FT_GLYPH_FORMAT_OUTLINE)
        {
            FT_Outline* outline = &face->glyph->outline;
            if (embolden)
                FT_Outline_Embolden(outline, static_cast<FT_Pos>(pixels / 24));
            FT_Outline_Translate(outline, static_cast<FT_Pos>((quarter & 3u) * 16u), 0);
            if (FT_Render_Glyph(face->glyph, FT_RENDER_MODE_NORMAL) == 0)
            {
                const FT_Bitmap& bitmap = face->glyph->bitmap;
                const int32_t width = static_cast<int32_t>(bitmap.width);
                const int32_t height = static_cast<int32_t>(bitmap.rows);
                uint32_t page = 0;
                int32_t x = 0;
                int32_t y = 0;
                if (width > 0 && height > 0)
                {
                    if (!Place(width + 2, height + 2, page, x, y))
                    {
                        _full = true;
                        return false;
                    }
                    Page& target = _pages[page];
                    for (int32_t row = 0; row < height; ++row)
                    {
                        const uint8_t* source = bitmap.buffer + static_cast<ptrdiff_t>(row) * bitmap.pitch;
                        uint32_t* out = target.Pixels.data() + static_cast<size_t>(y + 1 + row) * PageSize + x + 1;
                        for (int32_t column = 0; column < width; ++column)
                            out[column] = 0x00FFFFFFu | static_cast<uint32_t>(source[column]) << 24;
                    }
                    if (target.DirtyBottom <= target.DirtyTop)
                    {
                        target.DirtyTop = y;
                        target.DirtyBottom = y + height + 2;
                    }
                    else
                    {
                        target.DirtyTop = (std::min)(target.DirtyTop, y);
                        target.DirtyBottom = (std::max)(target.DirtyBottom, y + height + 2);
                    }
                    constexpr float Texel = 1.0f / static_cast<float>(PageSize);
                    cached.Glyph.Page = page;
                    cached.Glyph.X = static_cast<float>(face->glyph->bitmap_left);
                    cached.Glyph.Y = -static_cast<float>(face->glyph->bitmap_top);
                    cached.Glyph.Width = static_cast<float>(width);
                    cached.Glyph.Height = static_cast<float>(height);
                    cached.Glyph.U0 = static_cast<float>(x + 1) * Texel;
                    cached.Glyph.V0 = static_cast<float>(y + 1) * Texel;
                    cached.Glyph.U1 = static_cast<float>(x + 1 + width) * Texel;
                    cached.Glyph.V1 = static_cast<float>(y + 1 + height) * Texel;
                    cached.Empty = false;
                }
            }
        }
        _glyphs.emplace(key, cached);
        result = cached.Glyph;
        result.Scale = size / drawn;
        return !cached.Empty;
    }

    void TextSystem::Upload()
    {
        if (_full)
        {
            _full = false;
            Clear();
        }
        if (!_renderer)
            return;
        for (Page& page : _pages)
        {
            if (page.DirtyBottom <= page.DirtyTop)
                continue;
            if (page.Texture)
                _renderer->UpdateUITexture(page.Texture, 0, page.DirtyTop, PageSize, page.DirtyBottom - page.DirtyTop,
                    page.Pixels.data() + static_cast<size_t>(page.DirtyTop) * PageSize, PageSize * 4);
            page.DirtyTop = 0;
            page.DirtyBottom = 0;
        }
    }
}
