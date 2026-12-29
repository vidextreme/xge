// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIText.h"
#include "UILanguage.h"
#include <ft2build.h>
#include FT_FREETYPE_H
#include FT_OUTLINE_H
#include FT_MULTIPLE_MASTERS_H
#include <hb.h>
#include <hb-ot.h>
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

        bool IsSpace(uint32_t c) { return c == ' ' || c == '\t' || c == '\n' || c == 0x3000; }

        // Letters of these hold on to each other, so letter spacing would tear them apart.
        bool IsJoined(hb_script_t script)
        {
            return script == HB_SCRIPT_ARABIC || script == HB_SCRIPT_SYRIAC || script == HB_SCRIPT_NKO || script == HB_SCRIPT_MONGOLIAN;
        }

        // Characters [from, to) of a paragraph that starts at first, in one font, script and direction. shown holds the paragraph.
        void ShapeRun(const Characters& characters, const std::vector<uint32_t>& shown, size_t first, size_t from, size_t to, hb_font_t* font, hb_script_t script,
            bool spaced, const ShapedGlyph& common, const std::vector<uint8_t>& breaks, std::vector<ShapedGlyph>& glyphs)
        {
            const size_t start = glyphs.size();
            const bool rightToLeft = (common.Level & 1) != 0;
            const auto put = [&](size_t character)
            {
                ShapedGlyph glyph = common;
                glyph.Cluster = static_cast<uint32_t>(character);
                glyphs.push_back(glyph);
                return &glyphs.back();
            };
            if (!font)
            {
                for (size_t at = from; at < to; ++at)
                    put(at);
            }
            else
            {
                hb_buffer_t* buffer = hb_buffer_create();
                hb_buffer_add_codepoints(buffer, shown.data(), static_cast<int>(shown.size()), static_cast<unsigned>(from - first), static_cast<int>(to - from));
                hb_buffer_set_direction(buffer, rightToLeft ? HB_DIRECTION_RTL : HB_DIRECTION_LTR);
                hb_buffer_set_script(buffer, script);
                hb_buffer_set_language(buffer, hb_language_from_string("und", -1));
                const hb_feature_t apart[] = { { HB_TAG('l', 'i', 'g', 'a'), 0, 0, UINT32_MAX }, { HB_TAG('c', 'l', 'i', 'g'), 0, 0, UINT32_MAX } };
                hb_shape(font, buffer, apart, spaced && !IsJoined(script) ? 2 : 0);
                unsigned count = 0;
                const hb_glyph_info_t* infos = hb_buffer_get_glyph_infos(buffer, &count);
                const hb_glyph_position_t* places = hb_buffer_get_glyph_positions(buffer, &count);
                const float units = 1.0f / static_cast<float>(hb_face_get_upem(hb_font_get_face(font)));
                for (unsigned i = 0; i < count; ++i)
                {
                    const unsigned at = rightToLeft ? count - 1 - i : i;
                    ShapedGlyph& glyph = *put(first + infos[at].cluster);
                    glyph.Glyph = infos[at].codepoint;
                    glyph.Advance = static_cast<float>(places[at].x_advance) * units;
                    glyph.X = static_cast<float>(places[at].x_offset) * units;
                    glyph.Y = -static_cast<float>(places[at].y_offset) * units;
                }
                hb_buffer_destroy(buffer);
                if (count == 0)
                    put(from);
            }

            for (size_t i = start; i < glyphs.size();)
            {
                size_t end = i + 1;
                while (end < glyphs.size() && glyphs[end].Cluster == glyphs[i].Cluster)
                    ++end;
                const size_t begin = i == start ? from : glyphs[i].Cluster;
                const size_t stop = end < glyphs.size() ? glyphs[end].Cluster : to;
                const uint32_t c = characters.Codes[begin];
                for (size_t j = i; j < end; ++j)
                {
                    glyphs[j].Cluster = characters.Bytes[begin];
                    glyphs[j].Length = characters.Bytes[stop] - characters.Bytes[begin];
                    glyphs[j].Space = IsSpace(c);
                    if (c == '\t')
                        glyphs[j].Advance *= 4.0f;
                }
                glyphs[end - 1].Break = breaks[stop - 1] != 0;
                glyphs[rightToLeft ? i : end - 1].Loose = !IsJoined(script);
                i = end;
            }
        }

        // Distance fields: texels per font size, picture pixels per texel while they are made, and texels they reach.
        constexpr int32_t FieldSize = 64;
        constexpr int32_t FieldDetail = 2;
        constexpr int32_t FieldReach = 12;

        // The squared distance to the lowest of the parabolas over a line of values (Felzenszwalb and Huttenlocher).
        void Spread(float* values, int32_t count, int32_t step, std::vector<float>& line, std::vector<float>& bounds, std::vector<int32_t>& apex)
        {
            const auto cross = [&](int32_t q, int32_t v)
            {
                return ((line[q] + static_cast<float>(q * q)) - (line[v] + static_cast<float>(v * v))) / static_cast<float>(2 * q - 2 * v);
            };
            for (int32_t i = 0; i < count; ++i)
                line[i] = values[i * step];
            int32_t k = 0;
            apex[0] = 0;
            bounds[0] = -1e20f;
            bounds[1] = 1e20f;
            for (int32_t q = 1; q < count; ++q)
            {
                float s = cross(q, apex[k]);
                while (k > 0 && s <= bounds[k])
                    s = cross(q, apex[--k]);
                apex[++k] = q;
                bounds[k] = s;
                bounds[k + 1] = 1e20f;
            }
            k = 0;
            for (int32_t q = 0; q < count; ++q)
            {
                while (bounds[k + 1] < static_cast<float>(q))
                    ++k;
                const float away = static_cast<float>(q - apex[k]);
                values[q * step] = away * away + line[apex[k]];
            }
        }

        // A smooth picture of a letter to the distances from its edge: 0.5 on it, 1 inside, 0 outside, FieldReach texels away.
        std::vector<uint8_t> MakeField(const uint8_t* picture, int32_t pictureWidth, int32_t pictureHeight, int32_t pitch, int32_t& width, int32_t& height)
        {
            constexpr int32_t Edge = FieldReach * FieldDetail;
            constexpr float Far = 1e10f;
            width = (pictureWidth + FieldDetail - 1) / FieldDetail + FieldReach * 2;
            height = (pictureHeight + FieldDetail - 1) / FieldDetail + FieldReach * 2;
            const int32_t w = width * FieldDetail;
            const int32_t h = height * FieldDetail;
            std::vector<float> outside(static_cast<size_t>(w) * h, Far);
            std::vector<float> inside(static_cast<size_t>(w) * h, 0.0f);
            for (int32_t y = 0; y < pictureHeight; ++y)
                for (int32_t x = 0; x < pictureWidth; ++x)
                {
                    const float a = static_cast<float>(picture[static_cast<ptrdiff_t>(y) * pitch + x]) / 255.0f;
                    const size_t at = static_cast<size_t>(y + Edge) * w + x + Edge;
                    const float out = (std::max)(0.5f - a, 0.0f);
                    const float in = (std::max)(a - 0.5f, 0.0f);
                    outside[at] = a >= 1.0f ? 0.0f : a <= 0.0f ? Far : out * out;
                    inside[at] = a >= 1.0f ? Far : a <= 0.0f ? 0.0f : in * in;
                }
            const int32_t longest = (std::max)(w, h);
            std::vector<float> line(longest);
            std::vector<float> bounds(longest + 1);
            std::vector<int32_t> apex(longest);
            for (std::vector<float>* grid : { &outside, &inside })
            {
                for (int32_t x = 0; x < w; ++x)
                    Spread(grid->data() + x, h, w, line, bounds, apex);
                for (int32_t y = 0; y < h; ++y)
                    Spread(grid->data() + static_cast<size_t>(y) * w, w, 1, line, bounds, apex);
            }
            std::vector<uint8_t> field(static_cast<size_t>(width) * height);
            for (int32_t y = 0; y < height; ++y)
                for (int32_t x = 0; x < width; ++x)
                {
                    float sum = 0.0f;
                    for (int32_t j = 0; j < FieldDetail; ++j)
                        for (int32_t i = 0; i < FieldDetail; ++i)
                        {
                            const size_t at = static_cast<size_t>(y * FieldDetail + j) * w + x * FieldDetail + i;
                            sum += std::sqrt(outside[at]) - std::sqrt(inside[at]);
                        }
                    const float distance = sum / static_cast<float>(FieldDetail * FieldDetail * FieldDetail);
                    field[static_cast<size_t>(y) * width + x] =
                        static_cast<uint8_t>(std::lround((std::clamp)(0.5f - distance / static_cast<float>(FieldReach * 2), 0.0f, 1.0f) * 255.0f));
                }
            return field;
        }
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
            Free(*font);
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

    uint32_t TextSystem::FontOf(const ResourceGUID& asset, uint32_t weight)
    {
        for (size_t i = 0; i < _fonts.size(); ++i)
            if (Same(_fonts[i]->Asset, asset) && _fonts[i]->Weight == weight)
                return static_cast<uint32_t>(i);
        _fonts.push_back(std::make_unique<Font>());
        _fonts.back()->Asset = asset;
        _fonts.back()->Weight = weight;
        return static_cast<uint32_t>(_fonts.size() - 1);
    }

    uint32_t TextSystem::BoldOf(uint32_t font)
    {
        const Font* found = Load(font);
        if (!found)
            return font;
        if (!IsZero(found->BoldAsset))
            return FontOf(found->BoldAsset);
        return found->Variable ? FontOf(found->Asset, BoldWeight) : font;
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
        ForgetMissing();
        ++_version;
    }

    void TextSystem::Invalidate(const ResourceGUID& asset)
    {
        for (auto& font : _fonts)
        {
            if (!Same(font->Asset, asset))
                continue;
            Free(*font);
            font->Tried = false;
            ForgetMissing();
            ++_version;
            Clear();
        }
    }

    void TextSystem::Free(Font& font)
    {
        if (font.Shaper)
            hb_font_destroy(font.Shaper);
        if (font.Face)
            FT_Done_Face(font.Face);
        font.Shaper = nullptr;
        font.Face = nullptr;
        font.PixelSize = 0;
        font.Variable = false;
        font.Data.clear();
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
                    {
                        std::memcpy(&font.BoldAsset, data + child.Offset + 8, sizeof(ResourceGUID));
                        uint32_t mode = 0;
                        std::memcpy(&mode, data + child.Offset + 4, sizeof(mode));
                        font.Mode = mode <= static_cast<uint32_t>(LetterMode::DistanceField) ? static_cast<LetterMode>(mode) : LetterMode::Automatic;
                    }
                    else if (child.Type == TagFontFile && child.Size > 0)
                        font.Data.assign(data + child.Offset, data + child.Offset + child.Size);
                }
            }
        }
        _resources->FreeBlob(&blob);
        if (font.Data.empty() || FT_New_Memory_Face(_library, font.Data.data(), static_cast<FT_Long>(font.Data.size()), 0, &font.Face) != 0
            || !FT_IS_SCALABLE(font.Face))
        {
            Free(font);
            xg::Log(MessageType::Warning, "[UI] %s: not a font that can be used", text);
            return nullptr;
        }
        font.Heavy = (font.Face->style_flags & FT_STYLE_FLAG_BOLD) != 0;
        std::vector<hb_variation_t> variations;
        if (FT_MM_Var* axes = nullptr; FT_HAS_MULTIPLE_MASTERS(font.Face) && FT_Get_MM_Var(font.Face, &axes) == 0)
        {
            std::vector<FT_Fixed> place(axes->num_axis);
            for (FT_UInt i = 0; i < axes->num_axis; ++i)
            {
                const FT_Var_Axis& axis = axes->axis[i];
                place[i] = axis.def;
                if (axis.tag != FT_MAKE_TAG('w', 'g', 'h', 't'))
                    continue;
                place[i] = (std::clamp)(static_cast<FT_Fixed>(font.Weight) * 65536, axis.minimum, axis.maximum);
                font.Variable = axis.maximum >= static_cast<FT_Fixed>(BoldWeight) * 65536;
                font.Heavy = font.Weight >= BoldWeight;
                variations.push_back({ HB_TAG('w', 'g', 'h', 't'), static_cast<float>(place[i]) / 65536.0f });
            }
            FT_Set_Var_Design_Coordinates(font.Face, axes->num_axis, place.data());
            FT_Done_MM_Var(_library, axes);
        }
        hb_blob_t* file = hb_blob_create(reinterpret_cast<const char*>(font.Data.data()), static_cast<unsigned>(font.Data.size()), HB_MEMORY_MODE_READONLY, nullptr, nullptr);
        hb_face_t* face = hb_face_create(file, 0);
        font.Shaper = hb_font_create(face);
        if (!variations.empty())
            hb_font_set_variations(font.Shaper, variations.data(), static_cast<unsigned>(variations.size()));
        hb_face_destroy(face);
        hb_blob_destroy(file);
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
        const uint32_t main = style.Bold ? BoldOf(style.Font) : style.Font;
        add(main);
        if (main != style.Font)
            add(style.Font);
        for (uint32_t font : _fallbacks)
        {
            if (style.Bold)
                add(BoldOf(font));
            add(font);
        }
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

        const Characters characters = Decode(text);
        const std::vector<uint32_t>& codes = characters.Codes;
        const size_t count = codes.size();
        std::vector<uint8_t> breaks;
        ThaiBreaks(codes.data(), count, breaks);
        for (size_t i = 0; i < count; ++i)
        {
            const uint32_t c = codes[i];
            if (IsSpace(c) || c == '-' || c == 0x2013 || c == 0x2014 || c == 0x200B || IsIdeograph(c))
                breaks[i] = 1;
            if (i > 0 && IsIdeograph(c) && !IsIdeograph(codes[i - 1]))
                breaks[i - 1] = 1;
        }

        std::vector<uint8_t> levels(count);
        std::vector<uint32_t> fonts(count);
        std::vector<uint32_t> shown;
        std::vector<hb_script_t> scripts(count);
        hb_unicode_funcs_t* unicode = hb_unicode_funcs_get_default();
        for (size_t first = 0; first < count;)
        {
            size_t end = first;
            while (end < count && codes[end] != '\n')
                ++end;
            const bool rightToLeft = ParagraphLevels(codes.data() + first, end - first, style.RightToLeft, levels.data() + first);

            uint32_t font = chainCount != 0 ? chain[0] : 0;
            for (size_t at = first; at < end;)
            {
                const size_t next = at + LetterEnd(codes.data() + at, end - at, 0);
                uint32_t whole = UINT32_MAX;
                uint32_t base = UINT32_MAX;
                for (uint32_t i = 0; i < chainCount && whole == UINT32_MAX && !IsInvisible(codes[at]); ++i)
                {
                    const FT_Face face = _fonts[chain[i]]->Face;
                    const auto has = [&](uint32_t c) { return IsInvisible(c) || FT_Get_Char_Index(face, c == '\t' ? ' ' : c) != 0; };
                    if (!has(codes[at]))
                        continue;
                    if (base == UINT32_MAX)
                        base = chain[i];
                    if (std::all_of(codes.begin() + at, codes.begin() + next, has))
                        whole = chain[i];
                }
                if (chainCount != 0 && base == UINT32_MAX && codes[at] > 0x20 && !IsInvisible(codes[at]))
                    Miss(codes[at]);
                if (!IsInvisible(codes[at]) && chainCount != 0)
                    font = whole != UINT32_MAX ? whole : base != UINT32_MAX ? base : chain[0];
                for (; at < next; ++at)
                    fonts[at] = font;
            }

            const auto common = [](hb_script_t script) { return script == HB_SCRIPT_COMMON || script == HB_SCRIPT_INHERITED || script == HB_SCRIPT_UNKNOWN; };
            hb_script_t script = HB_SCRIPT_LATIN;
            for (size_t at = first; at < end; ++at)
            {
                scripts[at] = hb_unicode_script(unicode, codes[at]);
                if (!common(scripts[at]))
                {
                    script = scripts[at];
                    break;
                }
            }
            for (size_t at = first; at < end; ++at)
            {
                const hb_script_t own = hb_unicode_script(unicode, codes[at]);
                script = common(own) ? script : own;
                scripts[at] = script;
            }

            shown.assign(codes.begin() + first, codes.begin() + end);
            for (uint32_t& c : shown)
                c = c == '\t' ? ' ' : c == '\r' ? 0x200B : c;
            for (size_t at = first; at < end;)
            {
                size_t next = at + 1;
                while (next < end && levels[next] == levels[at] && fonts[next] == fonts[at] && scripts[next] == scripts[at])
                    ++next;
                ShapeRun(characters, shown, first, at, next, chainCount != 0 ? _fonts[fonts[at]]->Shaper : nullptr, scripts[at], style.Spacing != 0.0f,
                    { .Font = fonts[at], .Level = levels[at], .RightToLeft = rightToLeft }, breaks, result.Glyphs);
                at = next;
            }
            if (end < count)
            {
                ShapedGlyph line = {};
                line.Cluster = characters.Bytes[end];
                line.Length = 1;
                line.Space = true;
                line.Break = true;
                line.NewLine = true;
                line.Level = rightToLeft ? 1 : 0;
                line.RightToLeft = rightToLeft;
                result.Glyphs.push_back(line);
            }
            first = end + 1;
        }

        for (const ShapedGlyph& glyph : result.Glyphs)
        {
            if (chainCount == 0 || glyph.NewLine || glyph.Font == chain[0])
                continue;
            const FT_Face face = _fonts[glyph.Font]->Face;
            const float units = 1.0f / static_cast<float>(face->units_per_EM);
            result.Ascent = (std::max)(result.Ascent, static_cast<float>(face->ascender) * units);
            result.Descent = (std::max)(result.Descent, -static_cast<float>(face->descender) * units);
            result.Height = (std::max)(result.Height, result.Ascent + result.Descent);
        }
    }

    void TextSystem::Place(const ShapedText& text, const TextLine& line, const TextStyle& style, std::vector<PlacedGlyph>& placed)
    {
        placed.clear();
        placed.reserve(line.Count);
        const ShapedGlyph* glyphs = text.Glyphs.data() + line.First;
        uint8_t highest = 0;
        for (uint32_t i = 0; i < line.Count; ++i)
        {
            placed.push_back({ line.First + i, 0.0f });
            highest = (std::max)(highest, glyphs[i].Level);
        }
        if (highest > 0)
        {
            uint32_t ink = line.Count;
            while (ink > 0 && glyphs[ink - 1].Space)
                --ink;
            const auto levelOf = [&](const PlacedGlyph& at)
            {
                const uint32_t i = at.Index - line.First;
                return i >= ink ? static_cast<uint8_t>(line.RightToLeft ? 1 : 0) : glyphs[i].Level;
            };
            for (uint8_t level = highest; level > 0; --level)
                for (size_t i = 0; i < placed.size();)
                {
                    size_t end = i;
                    while (end < placed.size() && levelOf(placed[end]) >= level)
                        ++end;
                    std::reverse(placed.begin() + i, placed.begin() + end);
                    i = (std::max)(end, i + 1);
                }
        }
        float pen = line.RightToLeft ? line.Dots - line.Hang : 0.0f;
        for (PlacedGlyph& at : placed)
        {
            at.X = pen;
            pen += GlyphWidth(text.Glyphs[at.Index], style);
        }
    }

    void TextSystem::Clusters(const ShapedText& text, const TextLine& line, const TextStyle& style, std::vector<TextCluster>& clusters)
    {
        clusters.clear();
        std::vector<PlacedGlyph> placed;
        Place(text, line, style, placed);
        for (const PlacedGlyph& at : placed)
        {
            const ShapedGlyph& glyph = text.Glyphs[at.Index];
            const float right = at.X + GlyphWidth(glyph, style);
            if (!clusters.empty() && clusters.back().Start == glyph.Cluster)
                clusters.back().Right = right;
            else
                clusters.push_back({ glyph.Cluster, glyph.Cluster + glyph.Length, at.X, right, (glyph.Level & 1) != 0 });
        }
    }

    void TextSystem::BreakLines(const ShapedText& text, const TextStyle& style, float width, bool wrap, uint32_t maxLines, bool ellipsis,
        std::vector<TextLine>& lines)
    {
        lines.clear();
        const auto& glyphs = text.Glyphs;
        const uint32_t count = static_cast<uint32_t>(glyphs.size());
        const auto clusterStart = [&](uint32_t first, uint32_t at)
        {
            while (at > first && at < count && glyphs[at].Cluster == glyphs[at - 1].Cluster)
                --at;
            return at;
        };
        const auto widthOf = [&](uint32_t first, uint32_t end)
        {
            while (end > first && glyphs[end - 1].Space)
                --end;
            float sum = 0.0f;
            for (uint32_t i = first; i < end; ++i)
                sum += GlyphWidth(glyphs[i], style);
            bool loose = false;
            for (uint32_t i = end; i > first && glyphs[i - 1].Cluster == glyphs[end - 1].Cluster; --i)
                loose |= glyphs[i - 1].Loose;
            return (std::max)(sum - (loose ? style.Spacing : 0.0f), 0.0f);
        };
        const auto add = [&](uint32_t first, uint32_t end)
        {
            TextLine line = {};
            line.First = first;
            line.Count = end - first;
            line.Width = widthOf(first, end);
            for (uint32_t i = first; i < end; ++i)
                line.Hang += GlyphWidth(glyphs[i], style);
            line.Hang = (std::max)(line.Hang - line.Width, 0.0f);
            line.RightToLeft = first < count ? glyphs[first].RightToLeft : style.RightToLeft;
            lines.push_back(line);
        };
        constexpr float Slack = 0.01f;
        uint32_t first = 0;
        float x = 0.0f;
        uint32_t lastBreak = 0;
        for (uint32_t i = 0; i < count; ++i)
        {
            if (glyphs[i].NewLine)
            {
                add(first, i);
                first = i + 1;
                lastBreak = first;
                x = 0.0f;
                continue;
            }
            const float advance = GlyphWidth(glyphs[i], style);
            if (wrap && width >= 0.0f && !glyphs[i].Space && i > first && x + advance - (glyphs[i].Loose ? style.Spacing : 0.0f) > width + Slack)
            {
                const uint32_t end = lastBreak > first ? lastBreak : clusterStart(first, i);
                if (end > first)
                {
                    add(first, end);
                    first = end;
                    lastBreak = first;
                    x = 0.0f;
                    for (uint32_t j = first; j < i; ++j)
                        x += GlyphWidth(glyphs[j], style);
                }
            }
            x += advance;
            if (glyphs[i].Break)
                lastBreak = i + 1;
        }
        add(first, count);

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
            const uint32_t from = line.First;
            uint32_t end = from + line.Count;
            while (end > from && (glyphs[end - 1].Space || widthOf(from, end) + dotsWidth > width))
                end = clusterStart(from, end - 1);
            line.Count = end - from;
            line.Width = widthOf(from, end) + dotsWidth;
            line.Hang = 0.0f;
            line.Dots = dotsWidth;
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

    bool TextSystem::Store(const uint8_t* pixels, int32_t width, int32_t height, ptrdiff_t pitch, AtlasGlyph& glyph)
    {
        uint32_t page = 0;
        int32_t x = 0;
        int32_t y = 0;
        if (!Place(width + 2, height + 2, page, x, y))
        {
            _full = true;
            return false;
        }
        Page& target = _pages[page];
        for (int32_t row = 0; row < height; ++row)
        {
            const uint8_t* source = pixels + row * pitch;
            uint32_t* out = target.Pixels.data() + static_cast<size_t>(y + 1 + row) * PageSize + x + 1;
            for (int32_t column = 0; column < width; ++column)
                out[column] = 0x00FFFFFFu | static_cast<uint32_t>(source[column]) << 24;
        }
        const bool clean = target.DirtyBottom <= target.DirtyTop;
        target.DirtyTop = clean ? y : (std::min)(target.DirtyTop, y);
        target.DirtyBottom = clean ? y + height + 2 : (std::max)(target.DirtyBottom, y + height + 2);
        constexpr float Texel = 1.0f / static_cast<float>(PageSize);
        glyph.Page = page;
        glyph.U0 = static_cast<float>(x + 1) * Texel;
        glyph.V0 = static_cast<float>(y + 1) * Texel;
        glyph.U1 = static_cast<float>(x + 1 + width) * Texel;
        glyph.V1 = static_cast<float>(y + 1 + height) * Texel;
        return true;
    }

    LetterMode TextSystem::ModeOf(uint32_t font)
    {
        const Font* found = Load(font);
        return found ? found->Mode : LetterMode::Automatic;
    }

    bool TextSystem::GetDistanceGlyph(uint32_t fontIndex, uint32_t glyphIndex, bool bold, AtlasGlyph& result)
    {
        Font* font = Load(fontIndex);
        if (!font)
            return false;
        const FT_Face face = font->Face;
        const bool embolden = bold && !font->Heavy;
        const GlyphKey key = { fontIndex, glyphIndex, 0, (embolden ? 4u : 0u) | 1u << 8 };
        const auto found = _glyphs.find(key);
        if (found != _glyphs.end())
        {
            result = found->second.Glyph;
            return !found->second.Empty;
        }

        CachedGlyph cached;
        cached.Empty = true;
        constexpr uint32_t Pixels = FieldSize * FieldDetail * 64;
        if (font->PixelSize != Pixels)
        {
            FT_Set_Char_Size(face, 0, static_cast<FT_F26Dot6>(Pixels), 72, 72);
            font->PixelSize = Pixels;
        }
        if (FT_Load_Glyph(face, glyphIndex, FT_LOAD_NO_HINTING | FT_LOAD_NO_BITMAP) == 0 && face->glyph->format == FT_GLYPH_FORMAT_OUTLINE)
        {
            if (embolden)
                FT_Outline_Embolden(&face->glyph->outline, static_cast<FT_Pos>(Pixels / 24));
            if (FT_Render_Glyph(face->glyph, FT_RENDER_MODE_NORMAL) == 0 && face->glyph->bitmap.width > 0 && face->glyph->bitmap.rows > 0)
            {
                const FT_Bitmap& bitmap = face->glyph->bitmap;
                int32_t width = 0;
                int32_t height = 0;
                const std::vector<uint8_t> field = MakeField(bitmap.buffer, static_cast<int32_t>(bitmap.width), static_cast<int32_t>(bitmap.rows), bitmap.pitch, width, height);
                if (!Store(field.data(), width, height, width, cached.Glyph))
                    return false;
                constexpr float Texel = 1.0f / static_cast<float>(FieldSize);
                cached.Glyph.X = static_cast<float>(face->glyph->bitmap_left) / FieldDetail * Texel - FieldReach * Texel;
                cached.Glyph.Y = -static_cast<float>(face->glyph->bitmap_top) / FieldDetail * Texel - FieldReach * Texel;
                cached.Glyph.Width = static_cast<float>(width) * Texel;
                cached.Glyph.Height = static_cast<float>(height) * Texel;
                cached.Glyph.Span = FieldReach * 2.0f * Texel;
                cached.Empty = false;
            }
        }
        _glyphs.emplace(key, cached);
        result = cached.Glyph;
        return !cached.Empty;
    }

    bool TextSystem::GetGlyph(uint32_t fontIndex, uint32_t glyphIndex, bool bold, float size, uint32_t quarter, AtlasGlyph& result)
    {
        if (!(size > 0.5f))
            return false;
        const float drawn = (std::min)(size, MaxGlyphPixels);
        Font* font = Load(fontIndex);
        if (!font)
            return false;
        const bool embolden = bold && !font->Heavy;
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
                if (width > 0 && height > 0)
                {
                    if (!Store(bitmap.buffer, width, height, bitmap.pitch, cached.Glyph))
                        return false;
                    cached.Glyph.X = static_cast<float>(face->glyph->bitmap_left);
                    cached.Glyph.Y = -static_cast<float>(face->glyph->bitmap_top);
                    cached.Glyph.Width = static_cast<float>(width);
                    cached.Glyph.Height = static_cast<float>(height);
                    cached.Empty = false;
                }
            }
        }
        _glyphs.emplace(key, cached);
        result = cached.Glyph;
        result.Scale = size / drawn;
        return !cached.Empty;
    }

    void TextSystem::ForgetMissing()
    {
        _missing.clear();
        _missingSaid = 0;
    }

    void TextSystem::Miss(uint32_t character)
    {
        hb_unicode_funcs_t* unicode = hb_unicode_funcs_get_default();
        const hb_script_t script = hb_unicode_script(unicode, character);
        const bool shared = script == HB_SCRIPT_COMMON || script == HB_SCRIPT_INHERITED || script == HB_SCRIPT_UNKNOWN;
        for (uint32_t known : _missing)
            if (known == character || (!shared && hb_unicode_script(unicode, known) == script))
                return;
        if (_missing.size() >= 32)
            return;
        _missing.push_back(character);
        _missingWait = 120;
    }

    void TextSystem::Upload()
    {
        if (_missingSaid < _missing.size() && (_missingWait == 0 || --_missingWait == 0))
            for (; _missingSaid < _missing.size(); ++_missingSaid)
                xg::Log(MessageType::Warning, "[UI] No font has the letter U+%04X. Add a font that has it to the fallback fonts in Project Settings > UI", _missing[_missingSaid]);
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
