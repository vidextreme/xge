// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "UIDocument.h"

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
        const float* line, float lineWidth, float corner, uint32_t texture, const float* uv)
    {
        const uint32_t color = Pack(fill, fillOpacity);
        const uint32_t outline = lineWidth > 0.0f ? Pack(line, 1.0f) : 0u;
        if ((color >> 24) == 0 && (outline >> 24) == 0)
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
        target.Primitives.push_back(primitive);
    }

    uint32_t Document::PushClip(DrawTarget& target, const DrawState& state, float x, float y, float w, float h, float corner)
    {
        UIClip clip = {};
        if (!Invert(state.World, clip.Inverse))
            return state.Clip;
        clip.Parent = state.Clip;
        clip.Corner = corner;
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
        const uint32_t fill = Pack(color, opacity);
        if ((fill >> 24) == 0)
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

        ShapedText dots;
        uint32_t flat = UINoIndex;
        if (Has(UIDocumentFlags::RightToLeft))
            align = align == 0 ? 2 : align == 2 ? 0 : align;

        const auto put = [&](const ShapedGlyph& glyph, float penX, float penY)
        {
            if (glyph.Space || glyph.NewLine)
                return;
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

        float baseline = y + (height - natural) * 0.5f + element.Shaped.Ascent * style.Size;
        for (const TextLine& line : lines)
        {
            float pen = x + (align == 1 ? (width - line.Width) * 0.5f : align == 2 ? width - line.Width : 0.0f);
            for (uint32_t i = 0; i < line.Count; ++i)
            {
                const ShapedGlyph& glyph = element.Shaped.Glyphs[line.First + i];
                put(glyph, pen + glyph.X * style.Size, baseline + glyph.Y * style.Size);
                pen += TextSystem::GlyphWidth(glyph, style);
            }
            if (line.Ellipsis)
            {
                if (dots.Glyphs.empty())
                    fonts.Shape("\xE2\x80\xA6", style, dots);
                if (!dots.Glyphs.empty())
                    put(dots.Glyphs[0], pen, baseline);
            }
            baseline += height;
        }
    }

    float Document::CaretX(const Element& element, size_t caret) const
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
        float x = 0.0f;
        for (const ShapedGlyph& glyph : element.Shaped.Glyphs)
        {
            if (glyph.Cluster >= shown)
                break;
            x += TextSystem::GlyphWidth(glyph, element.ShapedStyle);
        }
        return x;
    }

    void Document::DrawInput(Element& element, DrawTarget& target, const DrawState& state, uint32_t transform)
    {
        const Look& look = element.Shown;
        const float left = look[UIProperty::PaddingStart] + look[UIProperty::OutlineWidth];
        const float width = (std::max)(element.W - left - look[UIProperty::PaddingEnd] - look[UIProperty::OutlineWidth], 0.0f);
        const float line = element.Shaped.Height * element.ShapedStyle.Size;
        const float top = (element.H - line * element.ShapedStyle.LineHeight) * 0.5f;
        const bool focused = element.Id == _focus && Enabled(element);
        DrawState inside = state;
        inside.Clip = PushClip(target, state, left - 1.0f, 0.0f, width + 2.0f, element.H, 0.0f);

        const float caret = CaretX(element, element.Caret);
        const float length = CaretX(element, element.Text(TextSlot::Text).size());
        element.TextScroll = (std::clamp)(element.TextScroll, (std::max)(caret - width, 0.0f), caret);
        element.TextScroll = (std::min)(element.TextScroll, (std::max)(length - width, 0.0f));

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
            const int32_t align = length < width ? look.Choice(UIProperty::TextAlign) : 0;
            const float start = align == 0 ? left - element.TextScroll : left;
            if (focused && element.Caret != element.Mark && align == 0)
            {
                const float from = CaretX(element, (std::min)(element.Caret, element.Mark));
                const float to = CaretX(element, (std::max)(element.Caret, element.Mark));
                DrawBox(target, inside, transform, start + from, top, to - from, line, color, 0.3f, Clear, 0.0f, 0.0f, UINoIndex, nullptr);
            }
            DrawLines(element, target, inside, transform, start, top, width, align, color, 1.0f, element.Lines);
        }
        if (focused && std::fmod(element.CaretTime, 1.0f) < 0.5f)
        {
            const int32_t align = length < width ? look.Choice(UIProperty::TextAlign) : 0;
            const float start = align == 1 ? left + (width - length) * 0.5f : align == 2 ? left + width - length : left - element.TextScroll;
            DrawBox(target, inside, transform, start + caret, top, (std::max)(element.ShapedStyle.Size / 14.0f, 1.0f), line, color, 1.0f, Clear, 0.0f, 0.0f, UINoIndex, nullptr);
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
        const float line = element.Shaped.Height * element.ShapedStyle.Size;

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
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr);
            const float inside = w - left - look[UIProperty::PaddingEnd];
            const float room = h - look[UIProperty::PaddingTop] - look[UIProperty::PaddingBottom];
            const float height = line * element.ShapedStyle.LineHeight * static_cast<float>(element.Lines.size());
            const int32_t vertical = look.Choice(UIProperty::TextVertical);
            const float top = look[UIProperty::PaddingTop] + (vertical == 1 ? (room - height) * 0.5f : vertical == 2 ? room - height : 0.0f);
            DrawState text = state;
            if (look.Choice(UIProperty::Overflow) == static_cast<int32_t>(UIOverflow::Clip))
                text.Clip = PushClip(target, state, 0.0f, 0.0f, w, h, 0.0f);
            const float start = Has(UIDocumentFlags::RightToLeft) ? look[UIProperty::PaddingEnd] : left;
            DrawLines(element, target, text, transform, start, top, inside, look.Choice(UIProperty::TextAlign), color, 1.0f, element.Lines);
            break;
        }
        case UIElementType::Image:
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, Clear, 0.0f, corner, UINoIndex, nullptr);
            image(color);
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, Clear, 0.0f, outline, lineWidth, corner, UINoIndex, nullptr);
            break;
        case UIElementType::Button:
        {
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr);
            constexpr float White[4] = { 1.0f, 1.0f, 1.0f, 1.0f };
            image(White);
            DrawState text = state;
            if (look.Choice(UIProperty::Overflow) == static_cast<int32_t>(UIOverflow::Clip))
                text.Clip = PushClip(target, state, 0.0f, 0.0f, w, h, corner);
            const float height = line * static_cast<float>(element.Lines.size());
            DrawLines(element, target, text, transform, left, look[UIProperty::PaddingTop] + (h - look[UIProperty::PaddingTop] - look[UIProperty::PaddingBottom] - height) * 0.5f,
                w - left - look[UIProperty::PaddingEnd], look.Choice(UIProperty::TextAlign), color, 1.0f, element.Lines);
            break;
        }
        case UIElementType::Progress:
        {
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, Clear, 0.0f, corner, UINoIndex, nullptr);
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
            DrawBox(target, state, transform, 0.0f, top, w, track, fill, opacity, outline, lineWidth, track * 0.5f, UINoIndex, nullptr);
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
            DrawBox(target, state, transform, box, top, size, size, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr);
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
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr);
            DrawInput(element, target, state, transform);
            break;
        case UIElementType::InputIcon:
        {
            const bool round = _host.Device() == UIDevice::Gamepad && element.Lines.size() == 1 && element.Lines[0].Count == 1;
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, round ? (std::min)(w, h) * 0.5f : corner, UINoIndex, nullptr);
            DrawLines(element, target, state, transform, 0.0f, (h - line) * 0.5f, w, 1, color, 1.0f, element.Lines);
            break;
        }
        default:
            DrawBox(target, state, transform, 0.0f, 0.0f, w, h, fill, opacity, outline, lineWidth, corner, UINoIndex, nullptr);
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
        DrawContent(element, target, state, transform);

        const bool scrolls = element.Type == UIElementType::Scroll || element.Type == UIElementType::List;
        if (!element.Children.empty())
        {
            DrawState inside = state;
            if (scrolls || look.On(UIProperty::Clip))
                inside.Clip = PushClip(target, state, 0.0f, 0.0f, element.W, element.H, look[UIProperty::Corners]);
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
