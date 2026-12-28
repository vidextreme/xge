// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIDocument.h"
#include "UILanguage.h"

namespace xg::ui
{
    namespace
    {
        constexpr float Degrees = 3.14159265358979f / 180.0f;
        constexpr float ScrollBarSize = 6.0f;

        void Multiply(const float* a, const float* b, float* result)
        {
            const float out[6] = { a[0] * b[0] + a[2] * b[1], a[1] * b[0] + a[3] * b[1], a[0] * b[2] + a[2] * b[3], a[1] * b[2] + a[3] * b[3],
                a[0] * b[4] + a[2] * b[5] + a[4], a[1] * b[4] + a[3] * b[5] + a[5] };
            std::memcpy(result, out, sizeof(out));
        }

        bool Invert(const float* m, float* result)
        {
            const float determinant = m[0] * m[3] - m[1] * m[2];
            if (std::abs(determinant) < 1e-12f)
                return false;
            const float d = 1.0f / determinant;
            result[0] = m[3] * d;
            result[1] = -m[1] * d;
            result[2] = -m[2] * d;
            result[3] = m[0] * d;
            result[4] = -(result[0] * m[4] + result[2] * m[5]);
            result[5] = -(result[1] * m[4] + result[3] * m[5]);
            return true;
        }

        uint32_t Pack(const float* color, float opacity)
        {
            const auto byte = [](float value) { return static_cast<uint32_t>(std::lround((std::clamp)(value, 0.0f, 1.0f) * 255.0f)); };
            return byte(color[0]) | byte(color[1]) << 8 | byte(color[2]) << 16 | byte(color[3] * opacity) << 24;
        }

        float SizeOf(const float* world) { return std::sqrt(world[0] * world[0] + world[1] * world[1]); }
        bool Straight(const float* world) { return std::abs(world[1]) < 1e-5f && std::abs(world[2]) < 1e-5f && world[0] > 0.0f && world[3] > 0.0f; }

        constexpr float Whole[4] = { 0.0f, 0.0f, 1.0f, 1.0f };
        constexpr float Clear[4] = {};

        bool IsFor(uint32_t types, UIElementType type) { return (types >> static_cast<uint32_t>(type) & 1u) != 0; }
    }

    void DrawTarget::Clear()
    {
        Primitives.clear();
        Transforms.clear();
        Clips.clear();
        Textures.clear();
    }

    uint32_t DrawTarget::TextureIndex(uint64_t id)
    {
        if (id == 0)
            return UINoIndex;
        for (size_t i = 0; i < Textures.size(); ++i)
            if (Textures[i] == id)
                return static_cast<uint32_t>(i);
        Textures.push_back(id);
        return static_cast<uint32_t>(Textures.size() - 1);
    }

    void Document::DrawBox(DrawTarget& target, const DrawState& state, uint32_t transform, float x, float y, float w, float h, const float* fill, float fillOpacity,
        const float* line, float lineWidth, float corner, uint32_t texture, const float* uv, const Look* gradient)
    {
        const uint32_t color = Pack(fill, fillOpacity);
        const int32_t blend = gradient ? gradient->Choice(UIProperty::Gradient) : 0;
        const uint32_t end = blend != 0 ? Pack(gradient->Color(UIProperty::FillEnd), fillOpacity) : 0u;
        const uint32_t outline = lineWidth > 0.0f ? Pack(line, 1.0f) : 0u;
        if ((color >> 24) == 0 && (end >> 24) == 0 && (outline >> 24) == 0)
            return;
        if (w <= 0.0f || h <= 0.0f)
            return;
        const float* world = state.World;
        if (state.Snap && Straight(world))
        {
            const auto snap = [](float value, float scale, float offset) { return (std::round(value * scale + offset) - offset) / scale; };
            const float left = snap(x, world[0], world[4]);
            const float top = snap(y, world[3], world[5]);
            w = (std::max)(snap(x + w, world[0], world[4]) - left, 1.0f / world[0]);
            h = (std::max)(snap(y + h, world[3], world[5]) - top, 1.0f / world[3]);
            x = left;
            y = top;
            if (lineWidth > 0.0f)
                lineWidth = (std::max)(std::round(lineWidth * world[0]), 1.0f) / world[0];
        }
        UIPrimitive primitive = {};
        primitive.Rect[0] = x;
        primitive.Rect[1] = y;
        primitive.Rect[2] = w;
        primitive.Rect[3] = h;
        std::memcpy(primitive.UV, uv ? uv : Whole, sizeof(primitive.UV));
        std::fill(primitive.Corners, primitive.Corners + 4, corner);
        primitive.Fill = color;
        primitive.Outline = outline;
        primitive.OutlineWidth = lineWidth;
        primitive.Texture = texture;
        primitive.Transform = transform;
        primitive.Clip = state.Clip;
        primitive.Kind = UIPrimitiveKind::Shape;
        if (blend != 0)
        {
            primitive.FillEnd = end;
            primitive.Gradient = static_cast<uint32_t>(blend);
            const float angle = (*gradient)[UIProperty::GradientAngle] * Degrees;
            const float across = std::cos(angle);
            const float down = std::sin(angle);
            const float way = (std::max)(std::abs(across) * w + std::abs(down) * h, 1e-6f);
            primitive.GradientX = across / way;
            primitive.GradientY = down / way;
        }
        target.Primitives.push_back(primitive);
    }

    void Document::DrawBack(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform)
    {
        const Look& look = element.Shown;
        const auto put = [&](UIPrimitiveKind kind, float x, float y, float w, float h, float corner, float softness, uint32_t fill)
        {
            if (w <= 0.0f || h <= 0.0f)
                return;
            UIPrimitive primitive = {};
            const float rect[4] = { x, y, w, h };
            const float box[4] = { 0.0f, 0.0f, element.W, element.H };
            std::memcpy(primitive.Rect, rect, sizeof(rect));
            std::memcpy(primitive.UV, box, sizeof(box));
            std::fill(primitive.Corners, primitive.Corners + 4, corner);
            if (kind == UIPrimitiveKind::Shadow)
                primitive.Corners[1] = look[UIProperty::Corners];
            primitive.Fill = fill;
            primitive.Texture = UINoIndex;
            primitive.Transform = transform;
            primitive.Clip = state.Clip;
            primitive.Kind = kind;
            primitive.Softness = softness;
            target.Primitives.push_back(primitive);
        };
        const uint32_t shadow = Pack(look.Color(UIProperty::Shadow), 1.0f);
        if ((shadow >> 24) != 0 && IsFor(GetUIPropertyInfo(static_cast<uint32_t>(UIProperty::Shadow))->Types, element.Type))
        {
            const float spread = look[UIProperty::ShadowSpread];
            const float corner = look[UIProperty::Corners];
            put(UIPrimitiveKind::Shadow, look[UIProperty::ShadowX] - spread, look[UIProperty::ShadowY] - spread, element.W + spread * 2.0f, element.H + spread * 2.0f,
                corner > 0.0f ? (std::max)(corner + spread, 0.0f) : 0.0f, look[UIProperty::ShadowBlur] * 0.5f, shadow);
        }
        if (look[UIProperty::BackgroundBlur] > 0.0f && IsFor(GetUIPropertyInfo(static_cast<uint32_t>(UIProperty::BackgroundBlur))->Types, element.Type))
            put(UIPrimitiveKind::Backdrop, 0.0f, 0.0f, element.W, element.H, look[UIProperty::Corners], look[UIProperty::BackgroundBlur], 0xFFFFFFFFu);
    }

    uint32_t Document::PushMask(DrawTarget& target, const Element& element, const DrawState& state)
    {
        const std::string& asset = element.Text(TextSlot::Mask);
        if (asset.empty() || element.W <= 0.0f || element.H <= 0.0f)
            return state.Clip;
        const ImageRef found = _host.FindImage(asset);
        if (found.Texture == 0 || found.Width <= 0.0f || found.Height <= 0.0f)
            return state.Clip;
        const uint32_t index = PushClip(target, state, 0.0f, 0.0f, element.W, element.H, 0.0f);
        if (index == state.Clip)
            return index;
        UIClip& clip = target.Clips[index];
        clip.Texture = target.TextureIndex(found.Texture);
        const auto fit = static_cast<UIImageFit>(element.Shown.Choice(UIProperty::MaskFit));
        const float across = element.W / found.Width;
        const float down = element.H / found.Height;
        const float scale = fit == UIImageFit::Contain ? (std::min)(across, down) : (std::max)(across, down);
        const float u = fit == UIImageFit::Stretch ? 0.5f : across / scale * 0.5f;
        const float v = fit == UIImageFit::Stretch ? 0.5f : down / scale * 0.5f;
        const float uv[4] = { 0.5f - u, 0.5f - v, 0.5f + u, 0.5f + v };
        std::memcpy(clip.UV, uv, sizeof(uv));
        return index;
    }

    uint32_t Document::PushClip(DrawTarget& target, const DrawState& state, float x, float y, float w, float h, float corner, float soft)
    {
        UIClip clip = {};
        if (!Invert(state.World, clip.Inverse))
            return state.Clip;
        clip.Parent = state.Clip;
        clip.Corner = corner;
        clip.Softness = soft;
        clip.Texture = UINoIndex;
        clip.Rect[0] = x;
        clip.Rect[1] = y;
        clip.Rect[2] = (std::max)(w, 0.0f);
        clip.Rect[3] = (std::max)(h, 0.0f);
        target.Clips.push_back(clip);
        return static_cast<uint32_t>(target.Clips.size() - 1);
    }

    void Document::DrawLines(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform, float x, float y, float width, int32_t align,
        const float* color, float opacity, const std::vector<TextLine>& lines)
    {
        const Look& look = element.Shown;
        const uint32_t fill = Pack(color, opacity);
        const uint32_t outline = look[UIProperty::TextOutlineWidth] > 0.0f ? Pack(look.Color(UIProperty::TextOutline), opacity) : 0u;
        const uint32_t shadow = Pack(look.Color(UIProperty::TextShadow), opacity);
        const bool effects = (outline >> 24) != 0 || (shadow >> 24) != 0;
        if ((fill >> 24) == 0 && !effects)
            return;
        TextSystem& fonts = _host.Fonts();
        const TextStyle& style = element.ShapedStyle;
        const float natural = element.Shaped.Height * style.Size;
        const float height = natural * style.LineHeight;
        const float* world = state.World;
        const float shown = SizeOf(world);
        const bool exact = Straight(world) && std::abs(shown - state.Size) < 1e-4f * shown;
        const float pixels = state.Size * style.Size;
        const float perPixel = 1.0f / state.Size;
        const bool fields = effects || Has(UIDocumentFlags::World) || pixels > 256.0f || shown > state.Size * 1.5f;

        ShapedText dots;
        std::vector<PlacedGlyph> placed;
        uint32_t flat = UINoIndex;
        if (Has(UIDocumentFlags::RightToLeft))
            align = align == 0 ? 2 : align == 2 ? 0 : align;

        const auto field = [&](const ShapedGlyph& glyph, float penX, float penY, uint32_t paint, float grow, float blur)
        {
            AtlasGlyph picture;
            if (!fonts.GetDistanceGlyph(glyph.Font, glyph.Glyph, style.Bold, picture))
                return;
            UIPrimitive primitive = {};
            primitive.Rect[0] = penX + picture.X * style.Size;
            primitive.Rect[1] = penY + picture.Y * style.Size;
            primitive.Rect[2] = picture.Width * style.Size;
            primitive.Rect[3] = picture.Height * style.Size;
            primitive.UV[0] = picture.U0;
            primitive.UV[1] = picture.V0;
            primitive.UV[2] = picture.U1;
            primitive.UV[3] = picture.V1;
            primitive.Fill = paint;
            primitive.Texture = target.TextureIndex(fonts.PageTexture(picture.Page));
            primitive.Transform = transform;
            primitive.Clip = state.Clip;
            primitive.Kind = UIPrimitiveKind::DistanceGlyph;
            primitive.Softness = picture.Span * style.Size;
            const float reach = primitive.Softness * 0.5f;
            primitive.Corners[1] = (std::min)(grow, reach * 0.9f);
            primitive.Corners[0] = (std::min)(blur, reach - primitive.Corners[1]);
            if (primitive.Texture != UINoIndex)
                target.Primitives.push_back(primitive);
        };

        const auto picture = [&](const ShapedGlyph& glyph, float penX, float penY)
        {
            float left = 0.0f;
            float top = 0.0f;
            uint32_t quarter = 0;
            if (exact)
            {
                left = penX * world[0] + world[4];
                top = std::round(penY * world[3] + world[5]);
                const float whole = std::floor(left + 0.125f);
                quarter = static_cast<uint32_t>((std::clamp)((left + 0.125f - whole) * 4.0f, 0.0f, 3.0f));
                left = whole;
            }
            AtlasGlyph picture;
            if (!fonts.GetGlyph(glyph.Font, glyph.Glyph, style.Bold, pixels, quarter, picture))
                return;
            UIPrimitive primitive = {};
            const float scale = picture.Scale * (exact ? 1.0f : perPixel);
            primitive.Rect[0] = (exact ? left : penX) + picture.X * scale;
            primitive.Rect[1] = (exact ? top : penY) + picture.Y * scale;
            primitive.Rect[2] = picture.Width * scale;
            primitive.Rect[3] = picture.Height * scale;
            primitive.UV[0] = picture.U0;
            primitive.UV[1] = picture.V0;
            primitive.UV[2] = picture.U1;
            primitive.UV[3] = picture.V1;
            primitive.Fill = fill;
            primitive.Texture = target.TextureIndex(fonts.PageTexture(picture.Page));
            primitive.Clip = state.Clip;
            primitive.Kind = UIPrimitiveKind::Glyph;
            if (exact)
            {
                if (flat == UINoIndex)
                {
                    flat = static_cast<uint32_t>(target.Transforms.size());
                    target.Transforms.push_back({ { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f }, state.Opacity, 0.0f });
                }
                primitive.Transform = flat;
            }
            else
                primitive.Transform = transform;
            if (primitive.Texture != UINoIndex)
                target.Primitives.push_back(primitive);
        };

        const auto letters = [&](auto&& put)
        {
            float baseline = y + (height - natural) * 0.5f + element.Shaped.Ascent * style.Size;
            for (const TextLine& line : lines)
            {
                const float start = x + (align == 1 ? (width - line.Width) * 0.5f : align == 2 ? width - line.Width : 0.0f);
                TextSystem::Place(element.Shaped, line, style, placed);
                for (const PlacedGlyph& at : placed)
                {
                    const ShapedGlyph& glyph = element.Shaped.Glyphs[at.Index];
                    if (!glyph.Space && !glyph.NewLine)
                        put(glyph, start + at.X + glyph.X * style.Size, baseline + glyph.Y * style.Size);
                }
                if (line.Ellipsis)
                {
                    if (dots.Glyphs.empty())
                        fonts.Shape("\xE2\x80\xA6", style, dots);
                    if (!dots.Glyphs.empty())
                        put(dots.Glyphs[0], line.RightToLeft ? start : start + line.Width - line.Dots, baseline);
                }
                baseline += height;
            }
        };

        const float grow = (outline >> 24) != 0 ? look[UIProperty::TextOutlineWidth] : 0.0f;
        if ((shadow >> 24) != 0)
            letters([&](const ShapedGlyph& glyph, float penX, float penY)
                { field(glyph, penX + look[UIProperty::TextShadowX], penY + look[UIProperty::TextShadowY], shadow, grow, look[UIProperty::TextShadowBlur]); });
        if ((outline >> 24) != 0)
            letters([&](const ShapedGlyph& glyph, float penX, float penY) { field(glyph, penX, penY, outline, grow, 0.0f); });
        if ((fill >> 24) != 0)
            letters([&](const ShapedGlyph& glyph, float penX, float penY)
                {
                    const LetterMode mode = fonts.ModeOf(glyph.Font);
                    if (mode == LetterMode::DistanceField || (effects || mode == LetterMode::Automatic) && fields)
                        field(glyph, penX, penY, fill, 0.0f, 0.0f);
                    else
                        picture(glyph, penX, penY);
                });
    }

    TextLine Document::InputLine(const Element& element) const
    {
        TextLine line = {};
        const std::vector<ShapedGlyph>& glyphs = element.Shaped.Glyphs;
        while (line.Count < glyphs.size() && !glyphs[line.Count].NewLine)
            line.Width += TextSystem::GlyphWidth(glyphs[line.Count++], element.ShapedStyle);
        line.RightToLeft = glyphs.empty() ? element.ShapedStyle.RightToLeft : glyphs[0].RightToLeft;
        return line;
    }

    float Document::InputStart(const Element& element, const TextLine& line, float& left, float& room) const
    {
        const Look& look = element.Shown;
        const bool mirrored = Has(UIDocumentFlags::RightToLeft);
        const float edge = look[UIProperty::OutlineWidth];
        left = look[mirrored ? UIProperty::PaddingEnd : UIProperty::PaddingStart] + edge;
        room = (std::max)(element.W - left - look[mirrored ? UIProperty::PaddingStart : UIProperty::PaddingEnd] - edge, 0.0f);
        if (line.Width >= room)
            return left - element.TextScroll;
        const int32_t align = look.Choice(UIProperty::TextAlign);
        return align == 1 ? left + (room - line.Width) * 0.5f : (align == 2) != mirrored ? left + room - line.Width : left;
    }

    float Document::CaretX(const Element& element, const TextLine& line, const std::vector<TextCluster>& clusters, size_t caret) const
    {
        size_t shown = caret;
        if (element.Shown.On(UIProperty::Password))
        {
            const std::string& text = element.Text(TextSlot::Text);
            size_t letters = 0;
            for (size_t at = 0; at < (std::min)(caret, text.size()); ++letters)
                NextCharacter(text, at);
            shown = letters * 3;
        }
        const TextCluster* last = nullptr;
        for (const TextCluster& cluster : clusters)
        {
            if (shown >= cluster.Start && shown < cluster.End)
            {
                const auto before = static_cast<float>(CountLetters(element.ShapedFrom, cluster.Start, shown));
                const auto all = static_cast<float>((std::max<size_t>)(CountLetters(element.ShapedFrom, cluster.Start, cluster.End), 1));
                const float share = before / all;
                return cluster.Left + (cluster.Right - cluster.Left) * (cluster.RightToLeft ? 1.0f - share : share);
            }
            if (!last || cluster.Start > last->Start)
                last = &cluster;
        }
        return !last ? 0.0f : last->RightToLeft ? last->Left : last->Right;
    }

    void Document::DrawInput(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform)
    {
        const Look& look = element.Shown;
        const float height = element.Shaped.Height * element.ShapedStyle.Size;
        const float top = (element.H - height * element.ShapedStyle.LineHeight) * 0.5f;
        const bool focused = element.Id == _focus && Enabled(element);
        const TextLine line = InputLine(element);
        std::vector<TextCluster> clusters;
        TextSystem::Clusters(element.Shaped, line, element.ShapedStyle, clusters);
        const float caret = CaretX(element, line, clusters, element.Caret);

        float left = 0.0f;
        float width = 0.0f;
        InputStart(element, line, left, width);
        element.TextScroll = (std::clamp)(element.TextScroll, (std::max)(caret - width, 0.0f), (std::max)(caret, 0.0f));
        element.TextScroll = (std::min)(element.TextScroll, (std::max)(line.Width - width, 0.0f));
        const float start = InputStart(element, line, left, width);
        DrawState inside = state;
        inside.Clip = PushClip(target, state, left - 1.0f, 0.0f, width + 2.0f, element.H, 0.0f);

        const float* color = look.Color(UIProperty::Color);
        if (element.Text(TextSlot::Text).empty())
        {
            if (!element.Text(TextSlot::Placeholder).empty())
            {
                Element hint;
                hint.ShapedStyle = element.ShapedStyle;
                _host.Fonts().Shape(element.Text(TextSlot::Placeholder), hint.ShapedStyle, hint.Shaped);
                _host.Fonts().BreakLines(hint.Shaped, hint.ShapedStyle, width, false, 1, true, hint.Lines);
                DrawLines(hint, target, inside, transform, left, top, width, look.Choice(UIProperty::TextAlign), color, 0.5f, hint.Lines);
            }
        }
        else
        {
            if (focused && element.Caret != element.Mark)
            {
                const size_t from = (std::min)(element.Caret, element.Mark);
                const size_t to = (std::max)(element.Caret, element.Mark);
                const bool secret = look.On(UIProperty::Password);
                const std::string& text = element.Text(TextSlot::Text);
                const auto shown = [&](size_t at)
                {
                    size_t letters = 0;
                    for (size_t i = 0; secret && i < (std::min)(at, text.size()); ++letters)
                        NextCharacter(text, i);
                    return secret ? letters * 3 : at;
                };
                const size_t first = shown(from);
                const size_t last = shown(to);
                float begin = 0.0f;
                float end = -1.0f;
                const auto flush = [&]
                {
                    if (end > begin)
                        DrawBox(target, inside, transform, start + begin, top, end - begin, height, color, 0.3f, Clear, 0.0f, 0.0f, UINoIndex, nullptr);
                };
                for (const TextCluster& cluster : clusters)
                {
                    if (cluster.End <= first || cluster.Start >= last)
                        continue;
                    const auto all = static_cast<float>((std::max<size_t>)(CountLetters(element.ShapedFrom, cluster.Start, cluster.End), 1));
                    const float size = cluster.Right - cluster.Left;
                    float a = size * static_cast<float>(CountLetters(element.ShapedFrom, cluster.Start, (std::max<size_t>)(first, cluster.Start))) / all;
                    float b = size * static_cast<float>(CountLetters(element.ShapedFrom, cluster.Start, (std::min<size_t>)(last, cluster.End))) / all;
                    if (cluster.RightToLeft)
                    {
                        a = size - a;
                        b = size - b;
                        std::swap(a, b);
                    }
                    if (end < begin || std::abs(cluster.Left + a - end) > 0.01f)
                    {
                        flush();
                        begin = cluster.Left + a;
                    }
                    end = cluster.Left + b;
                }
                flush();
            }
            DrawLines(element, target, inside, transform, start, top, line.Width, Has(UIDocumentFlags::RightToLeft) ? 2 : 0, color, 1.0f, { line });
        }
        if (focused && std::fmod(element.CaretTime, 1.0f) < 0.5f)
        {
            const float thick = (std::max)(element.ShapedStyle.Size / 14.0f, 1.0f);
            DrawBox(target, inside, transform, (std::min)(start + caret, left + width + 1.0f - thick), top, thick, height, color, 1.0f, Clear, 0.0f, 0.0f, UINoIndex, nullptr);
        }
    }

    void Document::DrawContent(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform)
    {
        const Look& look = element.Shown;
        const float* fill = look.Color(UIProperty::Fill);
        const float* color = look.Color(UIProperty::Color);
        const float* outline = look.Color(UIProperty::Outline);
        const float opacity = look[UIProperty::FillOpacity];
        const float lineWidth = look[UIProperty::OutlineWidth];
        const float corner = look[UIProperty::Corners];
        const float w = element.W;
        const float h = element.H;
        const float left = look[UIProperty::PaddingStart];
        const float textLeft = Has(UIDocumentFlags::RightToLeft) ? look[UIProperty::PaddingEnd] : left;
        const float line = element.Shaped.Height * element.ShapedStyle.Size;
        const Look* gradient = look.Choice(UIProperty::Gradient) != 0 ? &look : nullptr;

        const auto image = [&](const float* tint)
        {
            const std::string& asset = element.Text(TextSlot::Image);
            if (asset.empty())
                return;
            const ImageRef found = _host.FindImage(asset);
            if (found.Texture == 0 || found.Width <= 0.0f || found.Height <= 0.0f || w <= 0.0f || h <= 0.0f)
                return;
            float x = 0.0f;
            float y = 0.0f;
            float width = w;
            float height = h;
            float uv[4] = { 0.0f, 0.0f, 1.0f, 1.0f };
            const auto fit = static_cast<UIImageFit>(look.Choice(UIProperty::ImageFit));
            const float across = w / found.Width;
            const float down = h / found.Height;
            if (fit == UIImageFit::Contain)
            {
                const float scale = (std::min)(across, down);
                width = found.Width * scale;
                height = found.Height * scale;
                x = (w - width) * 0.5f;
                y = (h - height) * 0.5f;
            }
            else if (fit == UIImageFit::Cover)
            {
                const float scale = (std::max)(across, down);
                const float u = w / (found.Width * scale) * 0.5f;
                const float v = h / (found.Height * scale) * 0.5f;
                uv[0] = 0.5f - u;
                uv[1] = 0.5f - v;
                uv[2] = 0.5f + u;
                uv[3] = 0.5f + v;
            }
            DrawBox(target, state, transform, x, y, width, height, tint, 1.0f, Clear, 0.0f, corner, target.TextureIndex(found.Texture), uv);
        };

        switch (element.Type)
        {
        case UIElementType::Text:
        {
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr, gradient);
            const float inside = w - left - look[UIProperty::PaddingEnd];
            const float room = h - look[UIProperty::PaddingTop] - look[UIProperty::PaddingBottom];
            const float height = line * element.ShapedStyle.LineHeight * static_cast<float>(element.Lines.size());
            const int32_t vertical = look.Choice(UIProperty::TextVertical);
            const float top = look[UIProperty::PaddingTop] + (vertical == 1 ? (room - height) * 0.5f : vertical == 2 ? room - height : 0.0f);
            DrawState text = state;
            if (look.Choice(UIProperty::Overflow) == static_cast<int32_t>(UIOverflow::Clip))
                text.Clip = PushClip(target, state, 0.0f, 0.0f, w, h, 0.0f);
            DrawLines(element, target, text, transform, textLeft, top, inside, look.Choice(UIProperty::TextAlign), color, 1.0f, element.Lines);
            break;
        }
        case UIElementType::Image:
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, Clear, 0.0f, corner, UINoIndex, nullptr, gradient);
            image(color);
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, Clear, 0.0f, outline, lineWidth, corner, UINoIndex, nullptr);
            break;
        case UIElementType::Button:
        {
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr, gradient);
            constexpr float White[4] = { 1.0f, 1.0f, 1.0f, 1.0f };
            image(White);
            DrawState text = state;
            if (look.Choice(UIProperty::Overflow) == static_cast<int32_t>(UIOverflow::Clip))
                text.Clip = PushClip(target, state, 0.0f, 0.0f, w, h, corner);
            const float height = line * static_cast<float>(element.Lines.size());
            DrawLines(element, target, text, transform, textLeft, look[UIProperty::PaddingTop] + (h - look[UIProperty::PaddingTop] - look[UIProperty::PaddingBottom] - height) * 0.5f,
                w - left - look[UIProperty::PaddingEnd], look.Choice(UIProperty::TextAlign), color, 1.0f, element.Lines);
            break;
        }
        case UIElementType::Progress:
        {
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, Clear, 0.0f, corner, UINoIndex, nullptr, gradient);
            const float range = look[UIProperty::Maximum] - look[UIProperty::Minimum];
            const float share = range != 0.0f ? (std::clamp)((look[UIProperty::Value] - look[UIProperty::Minimum]) / range, 0.0f, 1.0f) : 0.0f;
            if (share > 0.0f)
            {
                DrawState inside = state;
                if (corner > 0.0f)
                    inside.Clip = PushClip(target, state, 0.0f, 0.0f, w, h, corner);
                const float x = Has(UIDocumentFlags::RightToLeft) ? w * (1.0f - share) : 0.0f;
                DrawBox(target, inside, transform, x, 0.0f, w * share, h, color, 1.0f, Clear, 0.0f, 0.0f, UINoIndex, nullptr);
            }
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, Clear, 0.0f, outline, lineWidth, corner, UINoIndex, nullptr);
            break;
        }
        case UIElementType::Slider:
        {
            const float range = look[UIProperty::Maximum] - look[UIProperty::Minimum];
            float share = range != 0.0f ? (std::clamp)((look[UIProperty::Value] - look[UIProperty::Minimum]) / range, 0.0f, 1.0f) : 0.0f;
            if (Has(UIDocumentFlags::RightToLeft))
                share = 1.0f - share;
            const float knob = (std::min)(h, w);
            const float track = h * 0.35f;
            const float top = (h - track) * 0.5f;
            const float x = (w - knob) * share;
            DrawBox(target, state, transform, 0.0f, top, w, track, fill, opacity, outline, lineWidth, track * 0.5f, UINoIndex, nullptr, gradient);
            const bool mirrored = Has(UIDocumentFlags::RightToLeft);
            DrawBox(target, state, transform, mirrored ? x + knob * 0.5f : 0.0f, top, mirrored ? w - x - knob * 0.5f : x + knob * 0.5f, track, color, 1.0f, Clear, 0.0f,
                track * 0.5f, UINoIndex, nullptr);
            DrawBox(target, state, transform, x, (h - knob) * 0.5f, knob, knob, color, 1.0f, outline, lineWidth, knob * 0.5f, UINoIndex, nullptr);
            break;
        }
        case UIElementType::Toggle:
        {
            const float size = (std::min)(line > 0.0f ? line : h, h);
            const float top = (h - size) * 0.5f;
            const bool mirrored = Has(UIDocumentFlags::RightToLeft);
            const float box = mirrored ? w - left - size : left;
            DrawBox(target, state, transform, box, top, size, size, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr, gradient);
            if (look[UIProperty::Value] > 0.5f)
            {
                const float inset = size * 0.24f;
                DrawBox(target, state, transform, box + inset, top + inset, size - inset * 2.0f, size - inset * 2.0f, color, 1.0f, Clear, 0.0f,
                    (std::max)(corner - inset, 0.0f), UINoIndex, nullptr);
            }
            const float text = size * 1.4f;
            DrawLines(element, target, state, transform, mirrored ? 0.0f : left + text, (h - line) * 0.5f, w - left - text, 0, color, 1.0f, element.Lines);
            break;
        }
        case UIElementType::Input:
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr, gradient);
            DrawInput(element, target, state, transform);
            break;
        case UIElementType::InputIcon:
        {
            const bool round = _host.Device() == UIDevice::Gamepad && element.Lines.size() == 1 && element.Lines[0].Count == 1;
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, round ? (std::min)(w, h) * 0.5f : corner, UINoIndex, nullptr, gradient);
            DrawLines(element, target, state, transform, 0.0f, (h - line) * 0.5f, w, 1, color, 1.0f, element.Lines);
            break;
        }
        default:
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr, gradient);
            break;
        }
    }

    void Document::DrawElement(Element& element, DrawTarget& target, const DrawState& parent, float x, float y)
    {
        element.Drawn = false;
        const Look& look = element.Shown;
        if (!look.On(UIProperty::Visible))
            return;
        const float left = x + look[UIProperty::OffsetX];
        const float top = y + look[UIProperty::OffsetY];
        const float scale = look[UIProperty::Scale];
        const float turn = look[UIProperty::Rotation] * Degrees;
        float local[6] = { 1.0f, 0.0f, 0.0f, 1.0f, left, top };
        if (scale != 1.0f || turn != 0.0f)
        {
            const float pivotX = element.W * (Has(UIDocumentFlags::RightToLeft) ? 1.0f - look[UIProperty::PivotX] : look[UIProperty::PivotX]);
            const float pivotY = element.H * look[UIProperty::PivotY];
            const float c = std::cos(turn) * scale;
            const float s = std::sin(turn) * scale;
            local[0] = c;
            local[1] = s;
            local[2] = -s;
            local[3] = c;
            local[4] = left + pivotX - c * pivotX + s * pivotY;
            local[5] = top + pivotY - s * pivotX - c * pivotY;
        }
        Multiply(parent.World, local, element.World);
        element.Drawn = true;

        DrawState state = parent;
        state.World = element.World;
        state.Opacity = parent.Opacity * look[UIProperty::Opacity];
        bool moving = false;
        bool growing = false;
        for (const Tween& tween : element.Tweens)
        {
            if (tween.Done)
                continue;
            growing |= tween.Property == UIProperty::Scale;
            moving |= tween.Property == UIProperty::Scale || tween.Property == UIProperty::OffsetX || tween.Property == UIProperty::OffsetY
                || tween.Property == UIProperty::Rotation;
        }
        state.Snap = parent.Snap && !moving;
        state.Size = parent.Size * (growing ? 1.0f : (std::max)(scale, 0.0f));
        if (state.Opacity <= 0.0f || scale <= 0.0f || state.Size <= 0.0f)
            return;

        const uint32_t transform = static_cast<uint32_t>(target.Transforms.size());
        UITransform record = {};
        std::memcpy(record.M, element.World, sizeof(record.M));
        record.Opacity = state.Opacity;
        target.Transforms.push_back(record);
        state.Clip = PushMask(target, element, state);
        DrawBack(element, target, state, transform);
        DrawContent(element, target, state, transform);

        const bool scrolls = element.Type == UIElementType::Scroll || element.Type == UIElementType::List;
        if (!element.Children.empty())
        {
            DrawState inside = state;
            if (scrolls || look.On(UIProperty::Clip))
                inside.Clip = PushClip(target, state, 0.0f, 0.0f, element.W, element.H, look[UIProperty::Corners], look[UIProperty::SoftEdge]);
            for (Element* child : element.Children)
            {
                const float childX = child->X - element.ScrollX;
                const float childY = child->Y - element.ScrollY;
                if (scrolls && (childX > element.W || childY > element.H || childX + child->W < 0.0f || childY + child->H < 0.0f))
                {
                    child->Drawn = false;
                    continue;
                }
                DrawElement(*child, target, inside, childX, childY);
            }
        }
        if (scrolls)
        {
            constexpr float Grey[4] = { 1.0f, 1.0f, 1.0f, 0.35f };
            if (element.ContentH > element.H + 0.5f)
            {
                const float size = (std::max)(element.H * element.H / element.ContentH, 24.0f);
                const float at = (element.H - size) * element.ScrollY / (element.ContentH - element.H);
                DrawBox(target, state, transform, element.W - ScrollBarSize - 2.0f, at, ScrollBarSize, size, Grey, 1.0f, Clear, 0.0f, ScrollBarSize * 0.5f, UINoIndex, nullptr);
            }
            if (element.ContentW > element.W + 0.5f)
            {
                const float size = (std::max)(element.W * element.W / element.ContentW, 24.0f);
                const float at = (element.W - size) * element.ScrollX / (element.ContentW - element.W);
                DrawBox(target, state, transform, at, element.H - ScrollBarSize - 2.0f, size, ScrollBarSize, Grey, 1.0f, Clear, 0.0f, ScrollBarSize * 0.5f, UINoIndex, nullptr);
            }
        }
    }

    void Document::Draw(DrawTarget& target)
    {
        _draw = false;
        const size_t before = target.Primitives.size();
        if (_root)
        {
            const float world[6] = { _scale, 0.0f, 0.0f, _scale, 0.0f, 0.0f };
            const DrawState state = { world, 1.0f, UINoIndex, _scale, true };
            DrawElement(*_root, target, state, 0.0f, 0.0f);
        }
        _primitives = static_cast<uint32_t>(target.Primitives.size() - before);
    }

    bool Document::ToLocal(const Element& element, float x, float y, float& localX, float& localY) const
    {
        float inverse[6];
        if (!element.Drawn || !Invert(element.World, inverse))
            return false;
        localX = inverse[0] * x + inverse[2] * y + inverse[4];
        localY = inverse[1] * x + inverse[3] * y + inverse[5];
        return true;
    }

    const Element* Document::HitElement(const Element& element, float x, float y, bool blocking) const
    {
        float localX = 0.0f;
        float localY = 0.0f;
        if (!ToLocal(element, x, y, localX, localY))
            return nullptr;
        const bool inside = localX >= 0.0f && localY >= 0.0f && localX < element.W && localY < element.H;
        const bool scrolls = element.Type == UIElementType::Scroll || element.Type == UIElementType::List;
        if (inside || (!scrolls && !element.Shown.On(UIProperty::Clip)))
            for (size_t i = element.Children.size(); i-- > 0;)
                if (const Element* hit = HitElement(*element.Children[i], x, y, blocking))
                    return hit;
        if (!inside)
            return nullptr;
        return !blocking || IsControl(element) || scrolls || element.Shown.On(UIProperty::BlockPointer) ? &element : nullptr;
    }

    Element* Document::HitTest(float x, float y, bool blocking) const
    {
        return _root ? const_cast<Element*>(HitElement(*_root, x, y, blocking)) : nullptr;
    }

    void Document::Info(const Element& element, UIElementInfo& info) const
    {
        info.Type = element.Type;
        info.Parent = element.Parent ? element.Parent->Id : 0;
        info.ChildCount = static_cast<uint32_t>(element.Children.size());
        info.X = 0.0f;
        info.Y = 0.0f;
        for (const Element* at = &element; at; at = at->Parent)
        {
            info.X += at->X - (at->Parent ? at->Parent->ScrollX : 0.0f);
            info.Y += at->Y - (at->Parent ? at->Parent->ScrollY : 0.0f);
        }
        info.Width = element.W;
        info.Height = element.H;
        const float* m = element.World;
        for (int i = 0; i < 4; ++i)
        {
            const float x = i == 1 || i == 2 ? element.W : 0.0f;
            const float y = i >= 2 ? element.H : 0.0f;
            info.Corners[i * 2] = (m[0] * x + m[2] * y + m[4]) / _scale;
            info.Corners[i * 2 + 1] = (m[1] * x + m[3] * y + m[5]) / _scale;
        }
        info.States = element.States;
        info.Shown = element.Drawn && IsShown(element) ? 1u : 0u;
        info.ScrollX = element.ScrollX;
        info.ScrollY = element.ScrollY;
        info.ContentWidth = element.ContentW;
        info.ContentHeight = element.ContentH;
        info.FirstItem = element.FirstItem;
        info.LastItem = element.LastItem;
    }
}
