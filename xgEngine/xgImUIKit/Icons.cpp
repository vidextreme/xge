// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "ImUIInternal.h"
#include <cmath>

namespace xg::imui::detail
{
    void Arrow(ImDrawList* dl, ImVec2 from, ImVec2 to, ImU32 col, float head, float thickness)
    {
        dl->AddLine(from, to, col, thickness);
        float dx = to.x - from.x, dy = to.y - from.y;
        float len = sqrtf(dx * dx + dy * dy);
        if (len < 1e-3f)
            return;
        dx /= len; dy /= len;
        ImVec2 l(to.x - dx * head - dy * head * 0.6f, to.y - dy * head + dx * head * 0.6f);
        ImVec2 r(to.x - dx * head + dy * head * 0.6f, to.y - dy * head - dx * head * 0.6f);
        dl->AddTriangleFilled(to, l, r, col);
    }

    void BadgeText(ImDrawList* dl, ImVec2 c, const char* text)
    {
        ImVec2 ts = ImGui::CalcTextSize(text);
        dl->AddText(ImVec2(ImFloor(c.x - ts.x * 0.5f), ImFloor(c.y - ts.y * 0.5f)), IM_COL32(24, 24, 24, 255), text);
    }

    namespace
    {
        struct TagGlyph { char Ch; int Width; uint8_t Rows[5]; };

        constexpr TagGlyph _tagGlyphs[] = {
            { 'C', 3, { 3, 4, 4, 4, 3 } },
            { '#', 5, { 10, 31, 10, 31, 10 } },
            { 'H', 3, { 5, 5, 7, 5, 5 } },
            { 'L', 2, { 2, 2, 2, 2, 3 } },
            { 'S', 3, { 3, 4, 2, 1, 6 } },
            { 'M', 5, { 17, 27, 21, 17, 17 } },
            { 'D', 3, { 6, 5, 5, 5, 6 } },
        };

        struct PixelPage { int Size, Left, Right, Top, Bottom, Fold, TagTop, Pad, Line; };

        constexpr PixelPage _pixelPages[] = {
            { 16, 2, 12, 0, 15, 4, 6, 1, 3 },
            { 20, 2, 15, 1, 19, 5, 7, 2, 4 },
            { 24, 3, 18, 1, 22, 5, 9, 2, 5 },
        };

        constexpr ImU32 _tagInk = IM_COL32(20, 20, 20, 255);

        const TagGlyph* FindTagGlyph(char ch)
        {
            for (const TagGlyph& glyph : _tagGlyphs)
                if (glyph.Ch == ch)
                    return &glyph;
            return nullptr;
        }

        int TagTextWidth(const char* text)
        {
            int width = 0;
            for (const char* p = text; *p; ++p)
                if (const TagGlyph* glyph = FindTagGlyph(*p))
                    width += glyph->Width + (width > 0 ? 1 : 0);
            return width;
        }

        struct PixelCanvas
        {
            ImDrawList* List;
            float X, Y;
            int ClipX0, ClipY0, ClipX1, ClipY1;

            void Fill(int x, int y, int w, int h, ImU32 col) const
            {
                List->AddRectFilled(ImVec2(X + x, Y + y), ImVec2(X + x + w, Y + y + h), col);
            }

            void Run(int x, int y, int w, int h, ImU32 col) const
            {
                if (w <= 0 || h <= 0)
                    return;
                const bool crossesY = y < ClipY1 && y + h > ClipY0;
                const bool crossesX = x < ClipX1 && x + w > ClipX0;
                if (!crossesX || !crossesY)
                {
                    Fill(x, y, w, h, col);
                    return;
                }
                if (h == 1)
                {
                    Fill(x, y, ClipX0 - x, 1, col);
                    Fill(ClipX1, y, x + w - ClipX1, 1, col);
                }
                else
                {
                    Fill(x, y, 1, ClipY0 - y, col);
                    Fill(x, ClipY1, 1, y + h - ClipY1, col);
                }
            }
        };

        ImU32 ScaleAlpha(ImU32 c, ImU32 by)
        {
            const float a = static_cast<float>((c >> IM_COL32_A_SHIFT) & 0xFF) * static_cast<float>((by >> IM_COL32_A_SHIFT) & 0xFF) / (255.0f * 255.0f);
            return WithAlpha(c, a);
        }

        void PixelTaggedFile(ImDrawList* dl, ImVec2 c, float s, ImU32 tagCol, const char* tag)
        {
            const PixelPage& p = s < 18.0f ? _pixelPages[0] : s < 22.0f ? _pixelPages[1] : _pixelPages[2];
            const ImU32 page = ScaleAlpha(TextColor, tagCol);
            const ImU32 ink = ScaleAlpha(_tagInk, tagCol);
            const int textWidth = TagTextWidth(tag);
            const int tagW = textWidth + p.Pad * 2;
            const int tagH = 5 + p.Pad * 2;
            const int tagX = p.Size - tagW - (p.Size == 16 ? 1 : 0);
            const int tagY = p.TagTop;
            const PixelCanvas canvas{ dl, ImFloor(c.x) - p.Size / 2, ImFloor(c.y) - p.Size / 2, tagX - 1, tagY - 1, tagX + tagW + 1, tagY + tagH + 1 };

            canvas.Run(p.Left, p.Top, p.Right - p.Fold - p.Left + 1, 1, page);
            canvas.Run(p.Left, p.Top, 1, p.Bottom - p.Top + 1, page);
            canvas.Run(p.Left, p.Bottom, p.Right - p.Left + 1, 1, page);
            canvas.Run(p.Right, p.Top + p.Fold, 1, p.Bottom - p.Top - p.Fold + 1, page);
            for (int i = 0; i <= p.Fold; ++i)
                canvas.Fill(p.Right - p.Fold, p.Top + i, i + 1, 1, page);
            canvas.Run(p.Left + 2, p.Top + p.Line, (std::max)(2, p.Right - p.Fold - p.Left - 3), 1, page);

            canvas.Fill(tagX, tagY, tagW, tagH, tagCol);
            int x = tagX + p.Pad;
            for (const char* t = tag; *t; ++t)
            {
                const TagGlyph* glyph = FindTagGlyph(*t);
                if (!glyph)
                    continue;
                for (int row = 0; row < 5; ++row)
                {
                    int start = -1;
                    for (int bit = 0; bit <= glyph->Width; ++bit)
                    {
                        const bool on = bit < glyph->Width && ((glyph->Rows[row] >> (glyph->Width - 1 - bit)) & 1) != 0;
                        if (on && start < 0)
                            start = bit;
                        else if (!on && start >= 0)
                        {
                            canvas.Fill(x + start, tagY + p.Pad + row, bit - start, 1, ink);
                            start = -1;
                        }
                    }
                }
                x += glyph->Width + 1;
            }
        }

        void TaggedFile(ImDrawList* dl, ImVec2 c, float s, ImU32 tagCol, const char* tag)
        {
            if (s < 32.0f)
            {
                PixelTaggedFile(dl, c, s, tagCol, tag);
                return;
            }
            const float u = s / 24.0f;
            const ImVec2 o(ImFloor(c.x - 12.0f * u), ImFloor(c.y - 12.0f * u));
            const ImU32 page = ScaleAlpha(TextColor, tagCol);
            const float t = s < 48.0f ? 1.0f : ImFloor(s / 40.0f + 0.5f);
            const float gap = (std::max)(2.0f, ImFloor(u + 0.5f));
            auto px = [&](float units) { return ImFloor(units * u + 0.5f); };
            const float left = o.x + px(2.5f), right = o.x + px(19.0f), top = o.y + px(1.5f), bottom = o.y + px(22.5f), fold = px(3.5f);

            ImFont* font = ImGui::GetIO().Fonts->Fonts.Size > 2 ? ImGui::GetIO().Fonts->Fonts[2] : ImGui::GetFont();
            const float fontSize = ImClamp(ImFloor(s * 0.27f + 0.5f), 11.0f, 22.0f);
            const ImVec2 text = font->CalcTextSizeA(fontSize, FLT_MAX, 0.0f, tag);
            const float capHeight = ImFloor(fontSize * 0.72f + 0.5f);
            const float padX = ImFloor(fontSize * 0.3f + 0.5f);
            const float tagH = capHeight + 2.0f * (std::max)(2.0f, ImFloor(fontSize * 0.18f + 0.5f));
            const float tagW = ImCeil(text.x) + 2.0f * padX;
            const float lineX = left + px(3.0f);
            const float step = (std::max)(px(2.0f), t * 2.0f + 1.0f);
            const float firstLine = top + fold + (std::max)(2.0f, px(1.2f));
            const float tagRight = (std::min)(o.x + s, o.x + px(23.5f));
            const float tagTop = (std::min)(firstLine + step * 2.0f + t + gap, bottom - t - gap - tagH);
            const ImVec2 tagMin(tagRight - tagW, tagTop);
            const ImVec2 tagMax(tagRight, tagTop + tagH);
            const ImVec2 clipMin(tagMin.x - gap, tagMin.y - gap), clipMax(tagMax.x + gap, tagMax.y + gap);

            auto run = [&](float x0, float y0, float x1, float y1)
            {
                if (x1 <= x0 || y1 <= y0)
                    return;
                if (x1 <= clipMin.x || x0 >= clipMax.x || y1 <= clipMin.y || y0 >= clipMax.y)
                {
                    dl->AddRectFilled(ImVec2(x0, y0), ImVec2(x1, y1), page);
                    return;
                }
                if (x1 - x0 > y1 - y0)
                {
                    if (clipMin.x > x0)
                        dl->AddRectFilled(ImVec2(x0, y0), ImVec2(clipMin.x, y1), page);
                    if (clipMax.x < x1)
                        dl->AddRectFilled(ImVec2(clipMax.x, y0), ImVec2(x1, y1), page);
                }
                else
                {
                    if (clipMin.y > y0)
                        dl->AddRectFilled(ImVec2(x0, y0), ImVec2(x1, clipMin.y), page);
                    if (clipMax.y < y1)
                        dl->AddRectFilled(ImVec2(x0, clipMax.y), ImVec2(x1, y1), page);
                }
            };

            run(left, top, right - fold, top + t);
            run(left, top, left + t, bottom);
            run(left, bottom - t, right, bottom);
            run(right - t, top + fold, right, bottom);
            dl->PushClipRect(ImVec2(right - fold, top), ImVec2(right, top + fold), true);
            dl->AddTriangleFilled(ImVec2(right - fold, top), ImVec2(right - fold, top + fold), ImVec2(right, top + fold), page);
            dl->PopClipRect();

            const float lineEnds[] = { px(10.5f), px(15.5f), px(15.5f) };
            float lineY = firstLine;
            for (float end : lineEnds)
            {
                if (lineY + t <= clipMin.y)
                    run(lineX, lineY, o.x + end, lineY + t);
                lineY += step;
            }

            dl->AddRectFilled(tagMin, tagMax, tagCol, ImFloor(fontSize * 0.15f + 0.5f));
            const float baseline = tagMin.y + ImFloor((tagH + capHeight) * 0.5f + 0.5f);
            const float ascent = font->GetFontBaked(fontSize)->Ascent;
            const ImVec2 pos(ImFloor(tagMin.x + (tagW - text.x) * 0.5f + 0.5f), ImFloor(baseline - ascent + 0.5f));
            dl->AddText(font, fontSize, pos, ScaleAlpha(_tagInk, tagCol), tag);
        }
    }

    // A point of a 24 x 24 outline-icon grid (stroke icons drawn from their path data), centred on c, h = half size.
    ImVec2 OnGrid(ImVec2 c, float h, float x, float y)
    {
        return ImVec2(c.x + (x - 12.0f) / 12.0f * h, c.y + (y - 12.0f) / 12.0f * h);
    }

    // A filled jigsaw piece on the 24 x 24 grid: knobs out on the top and right, in on the bottom and left. Turned 15
    // degrees, or upright and scaled so the piece with its top knob fills the grid's height.
    void PuzzlePiece(ImDrawList* dl, ImVec2 c, float h, ImU32 col, bool upright)
    {
        const float turn = upright ? 0.0f : -15.0f * IM_PI / 180.0f;
        const float cs = ImCos(turn);
        const float sn = ImSin(turn);
        const float scale = upright ? 23.0f / 18.9f : 1.0f;
        const ImVec2 origin = upright ? ImVec2(12.5f, 10.55f) : ImVec2(12.5f, 10.5f);
        ImVec2 points[160];
        int count = 0;
        auto add = [&](float x, float y)
        {
            const float dx = (x - origin.x) * scale;
            const float dy = (y - origin.y) * scale;
            if (count < IM_ARRAYSIZE(points))
                points[count++] = OnGrid(c, h, 12.0f + dx * cs - dy * sn, 12.0f + dx * sn + dy * cs);
        };
        auto cubic = [&](ImVec2 p0, ImVec2 p1, ImVec2 p2, ImVec2 p3)
        {
            for (int i = 1; i <= 4; ++i)
            {
                const float t = i / 4.0f;
                const float u = 1.0f - t;
                add(u * u * u * p0.x + 3 * u * u * t * p1.x + 3 * u * t * t * p2.x + t * t * t * p3.x,
                    u * u * u * p0.y + 3 * u * u * t * p1.y + 3 * u * t * t * p2.y + t * t * t * p3.y);
            }
        };
        auto knob = [&](ImVec2 m, ImVec2 t, ImVec2 b)
        {
            auto at = [&](float u, float v) { return ImVec2(m.x + t.x * u + b.x * v, m.y + t.y * u + b.y * v); };
            constexpr float radius = 2.3f;
            constexpr float neck = 1.3f;
            constexpr float rise = 0.7f;
            const float centre = rise + ImSqrt(radius * radius - neck * neck);
            const ImVec2 start = at(-1.6f, 0.0f);
            add(start.x, start.y);
            cubic(start, at(-1.1f, 0.0f), at(-1.0f, 0.3f), at(-neck, rise));
            const float from = ImAtan2(rise - centre, -neck);
            const float to = ImAtan2(rise - centre, neck) - 2.0f * IM_PI;
            for (int i = 1; i < 16; ++i)
            {
                const float a = from + (to - from) * (i / 16.0f);
                const ImVec2 p = at(radius * ImCos(a), centre + radius * ImSin(a));
                add(p.x, p.y);
            }
            cubic(at(neck, rise), at(1.0f, 0.3f), at(1.1f, 0.0f), at(1.6f, 0.0f));
        };
        add(4.0f, 6.0f);
        knob(ImVec2(11.0f, 6.0f), ImVec2(1.0f, 0.0f), ImVec2(0.0f, -1.0f));
        add(18.0f, 6.0f);
        knob(ImVec2(18.0f, 13.0f), ImVec2(0.0f, 1.0f), ImVec2(1.0f, 0.0f));
        add(18.0f, 20.0f);
        knob(ImVec2(11.0f, 20.0f), ImVec2(-1.0f, 0.0f), ImVec2(0.0f, -1.0f));
        add(4.0f, 20.0f);
        knob(ImVec2(4.0f, 13.0f), ImVec2(0.0f, -1.0f), ImVec2(1.0f, 0.0f));
        dl->AddConcavePolyFilled(points, count, col);
    }

    void DrawIcon(ImDrawList* dl, Icon icon, ImVec2 c, float s, ImU32 col)
    {
        const float h = s * 0.5f;
        switch (icon)
        {
        case Icon::None:
            break;
        case Icon::Hierarchy:
            for (int i = 0; i < 3; ++i)
            {
                float y = c.y - h * 0.6f + i * h * 0.6f;
                float x = c.x - h * 0.7f + (i == 0 ? 0.0f : h * 0.35f);
                dl->AddRectFilled(ImVec2(x, y - 1.5f), ImVec2(x + 3.0f, y + 1.5f), col);
                dl->AddLine(ImVec2(x + 5.0f, y), ImVec2(c.x + h * 0.8f, y), col, 1.5f);
            }
            break;
        case Icon::SceneGrid:
            for (int i = -1; i <= 1; i += 2)
            {
                dl->AddLine(ImVec2(c.x + i * h * 0.3f, c.y - h * 0.8f), ImVec2(c.x + i * h * 0.3f, c.y + h * 0.8f), col, 1.3f);
                dl->AddLine(ImVec2(c.x - h * 0.8f, c.y + i * h * 0.3f), ImVec2(c.x + h * 0.8f, c.y + i * h * 0.3f), col, 1.3f);
            }
            break;
        case Icon::Game:
            dl->AddRect(ImVec2(c.x - h * 0.9f, c.y - h * 0.5f), ImVec2(c.x + h * 0.9f, c.y + h * 0.55f), col, h * 0.4f, 0, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.65f, c.y), ImVec2(c.x - h * 0.2f, c.y), col, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.42f, c.y - h * 0.23f), ImVec2(c.x - h * 0.42f, c.y + h * 0.23f), col, 1.3f);
            dl->AddCircleFilled(ImVec2(c.x + h * 0.3f, c.y + h * 0.05f), 1.4f, col);
            dl->AddCircleFilled(ImVec2(c.x + h * 0.55f, c.y - h * 0.15f), 1.4f, col);
            break;
        case Icon::Inspector:
        case Icon::Stats:
            dl->AddCircle(c, h * 0.82f, col, 16, 1.3f);
            dl->AddCircleFilled(ImVec2(c.x, c.y - h * 0.38f), 1.2f, col);
            dl->AddLine(ImVec2(c.x, c.y - h * 0.1f), ImVec2(c.x, c.y + h * 0.45f), col, 1.5f);
            break;
        case Icon::Project:
        case Icon::Folder:
            dl->AddRectFilled(ImVec2(c.x - h * 0.85f, c.y - h * 0.65f), ImVec2(c.x - h * 0.1f, c.y - h * 0.3f), col, 1.0f);
            dl->AddRectFilled(ImVec2(c.x - h * 0.85f, c.y - h * 0.45f), ImVec2(c.x + h * 0.85f, c.y + h * 0.65f), col, 1.5f);
            break;
        case Icon::FolderOpen:
        {
            dl->AddRectFilled(ImVec2(c.x - h * 0.85f, c.y - h * 0.65f), ImVec2(c.x - h * 0.1f, c.y - h * 0.3f), col, 1.0f);
            dl->AddRect(ImVec2(c.x - h * 0.85f, c.y - h * 0.45f), ImVec2(c.x + h * 0.7f, c.y + h * 0.65f), col, 1.5f, 0, 1.2f);
            const ImVec2 front[] = { ImVec2(c.x - h * 0.6f, c.y - h * 0.05f), ImVec2(c.x + h * 1.0f, c.y - h * 0.05f), ImVec2(c.x + h * 0.7f, c.y + h * 0.65f),
                ImVec2(c.x - h * 0.85f, c.y + h * 0.65f) };
            dl->AddConvexPolyFilled(front, 4, col);
            break;
        }
        case Icon::Link:
        {
            const ImVec2 u(0.7071f, -0.7071f);
            const float stroke = (std::max)(1.3f, h * 0.18f);
            const float r = h * 0.34f;
            const float half = h * 0.09f;
            auto along = [&](float t) { return ImVec2(c.x + u.x * h * t, c.y + u.y * h * t); };
            for (float side : { -1.0f, 1.0f })
            {
                const ImVec2 p = along(side * 0.45f);
                dl->PathArcTo(ImVec2(p.x + u.x * half, p.y + u.y * half), r, IM_PI * 0.25f, -IM_PI * 0.75f, 10);
                dl->PathArcTo(ImVec2(p.x - u.x * half, p.y - u.y * half), r, IM_PI * 1.25f, IM_PI * 0.25f, 10);
                dl->PathStroke(col, ImDrawFlags_Closed, stroke);
            }
            const ImVec4 base = ImGui::ColorConvertU32ToFloat4(col);
            const ImU32 bar = ImGui::ColorConvertFloat4ToU32(ImVec4(base.x * 0.82f, base.y * 0.82f, base.z * 0.82f, base.w));
            const ImVec2 from = along(-0.34f), to = along(0.34f);
            dl->AddLine(from, to, bar, stroke);
            dl->AddCircleFilled(from, stroke * 0.5f, bar, 8);
            dl->AddCircleFilled(to, stroke * 0.5f, bar, 8);
            break;
        }
        case Icon::Group:
        case Icon::GroupOpen:
        {
            const ImVec2 lo(ImFloor(c.x - h * 0.85f) + 0.5f, ImFloor(c.y - h * 0.85f) + 0.5f);
            const ImVec2 hi(ImFloor(c.x + h * 0.85f) + 0.5f, ImFloor(c.y + h * 0.85f) + 0.5f);
            const float arm = h * 0.5f;
            const ImVec2 corners[4][3] = {
                { ImVec2(lo.x, lo.y + arm), lo, ImVec2(lo.x + arm, lo.y) },
                { ImVec2(hi.x - arm, lo.y), ImVec2(hi.x, lo.y), ImVec2(hi.x, lo.y + arm) },
                { ImVec2(hi.x, hi.y - arm), hi, ImVec2(hi.x - arm, hi.y) },
                { ImVec2(lo.x + arm, hi.y), ImVec2(lo.x, hi.y), ImVec2(lo.x, hi.y - arm) },
            };
            for (const auto& corner : corners)
                dl->AddPolyline(corner, 3, col, ImDrawFlags_None, 1.4f);
            const float inner = h * 0.42f;
            if (icon == Icon::Group)
                dl->AddRectFilled(ImVec2(c.x - inner, c.y - inner), ImVec2(c.x + inner, c.y + inner), col, 1.5f);
            else
                dl->AddRect(ImVec2(c.x - inner, c.y - inner), ImVec2(c.x + inner, c.y + inner), col, 1.5f, 0, 1.2f);
            break;
        }
        case Icon::Console:
            dl->AddRect(ImVec2(c.x - h * 0.85f, c.y - h * 0.7f), ImVec2(c.x + h * 0.85f, c.y + h * 0.7f), col, 1.5f, 0, 1.2f);
            dl->AddLine(ImVec2(c.x - h * 0.5f, c.y - h * 0.3f), ImVec2(c.x - h * 0.15f, c.y), col, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.15f, c.y), ImVec2(c.x - h * 0.5f, c.y + h * 0.3f), col, 1.3f);
            dl->AddLine(ImVec2(c.x + h * 0.05f, c.y + h * 0.35f), ImVec2(c.x + h * 0.5f, c.y + h * 0.35f), col, 1.3f);
            break;
        case Icon::Lighting:
        case Icon::Light:
            dl->AddCircleFilled(c, h * 0.35f, col);
            for (int i = 0; i < 8; ++i)
            {
                float a = i * (IM_PI / 4.0f);
                dl->AddLine(ImVec2(c.x + cosf(a) * h * 0.55f, c.y + sinf(a) * h * 0.55f),
                            ImVec2(c.x + cosf(a) * h * 0.9f, c.y + sinf(a) * h * 0.9f), col, 1.2f);
            }
            break;
        case Icon::Plus:
            dl->AddLine(ImVec2(c.x - h * 0.7f, c.y), ImVec2(c.x + h * 0.7f, c.y), col, 1.5f);
            dl->AddLine(ImVec2(c.x, c.y - h * 0.7f), ImVec2(c.x, c.y + h * 0.7f), col, 1.5f);
            break;
        case Icon::Search:
            dl->AddCircle(ImVec2(c.x - h * 0.15f, c.y - h * 0.15f), h * 0.5f, col, 12, 1.5f);
            dl->AddLine(ImVec2(c.x + h * 0.2f, c.y + h * 0.2f), ImVec2(c.x + h * 0.75f, c.y + h * 0.75f), col, 2.0f);
            break;
        case Icon::Star:
        {
            ImVec2 pts[10];
            for (int i = 0; i < 10; ++i)
            {
                float a = -IM_PI * 0.5f + i * IM_PI / 5.0f;
                float r = (i % 2) ? h * 0.4f : h * 0.9f;
                pts[i] = ImVec2(c.x + cosf(a) * r, c.y + sinf(a) * r + h * 0.08f);
            }
            dl->AddPolyline(pts, 10, col, ImDrawFlags_Closed, 1.2f);
            break;
        }
        case Icon::Kebab:
            for (int i = -1; i <= 1; ++i)
                dl->AddCircleFilled(ImVec2(c.x, c.y + i * h * 0.55f), 1.3f, col);
            break;
        case Icon::Account:
            dl->AddCircle(c, h * 0.85f, col, 20, 1.2f);
            dl->AddCircleFilled(ImVec2(c.x, c.y - h * 0.22f), h * 0.28f, col);
            dl->PathArcTo(ImVec2(c.x, c.y + h * 0.62f), h * 0.48f, IM_PI * 1.15f, IM_PI * 1.85f, 10);
            dl->PathStroke(col, 0, 1.3f);
            break;
        case Icon::Cloud:
            dl->AddCircleFilled(ImVec2(c.x - h * 0.4f, c.y + h * 0.12f), h * 0.38f, col);
            dl->AddCircleFilled(ImVec2(c.x + h * 0.05f, c.y - h * 0.12f), h * 0.5f, col);
            dl->AddCircleFilled(ImVec2(c.x + h * 0.5f, c.y + h * 0.15f), h * 0.35f, col);
            dl->AddRectFilled(ImVec2(c.x - h * 0.4f, c.y + h * 0.1f), ImVec2(c.x + h * 0.5f, c.y + h * 0.5f), col);
            break;
        case Icon::Branch:
            dl->AddLine(ImVec2(c.x - h * 0.4f, c.y - h * 0.45f), ImVec2(c.x - h * 0.4f, c.y + h * 0.45f), col, 1.3f);
            dl->AddBezierQuadratic(ImVec2(c.x + h * 0.45f, c.y - h * 0.15f), ImVec2(c.x + h * 0.45f, c.y + h * 0.3f),
                                   ImVec2(c.x - h * 0.4f, c.y + h * 0.3f), col, 1.3f);
            dl->AddCircle(ImVec2(c.x - h * 0.4f, c.y - h * 0.62f), h * 0.18f, col, 8, 1.2f);
            dl->AddCircle(ImVec2(c.x - h * 0.4f, c.y + h * 0.62f), h * 0.18f, col, 8, 1.2f);
            dl->AddCircle(ImVec2(c.x + h * 0.45f, c.y - h * 0.32f), h * 0.18f, col, 8, 1.2f);
            break;
        case Icon::Play:
            dl->AddTriangleFilled(ImVec2(c.x - h * 0.5f, c.y - h * 0.7f), ImVec2(c.x + h * 0.7f, c.y), ImVec2(c.x - h * 0.5f, c.y + h * 0.7f), col);
            break;
        case Icon::Pause:
            dl->AddRectFilled(ImVec2(c.x - h * 0.55f, c.y - h * 0.65f), ImVec2(c.x - h * 0.15f, c.y + h * 0.65f), col);
            dl->AddRectFilled(ImVec2(c.x + h * 0.15f, c.y - h * 0.65f), ImVec2(c.x + h * 0.55f, c.y + h * 0.65f), col);
            break;
        case Icon::Step:
            dl->AddRectFilled(ImVec2(c.x + h * 0.4f, c.y - h * 0.65f), ImVec2(c.x + h * 0.65f, c.y + h * 0.65f), col);
            dl->AddTriangleFilled(ImVec2(c.x - h * 0.65f, c.y - h * 0.65f), ImVec2(c.x + h * 0.3f, c.y), ImVec2(c.x - h * 0.65f, c.y + h * 0.65f), col);
            break;
        case Icon::Hand:
            dl->AddRectFilled(ImVec2(c.x - h * 0.5f, c.y - h * 0.1f), ImVec2(c.x + h * 0.5f, c.y + h * 0.8f), col, h * 0.3f);
            for (int i = 0; i < 4; ++i)
            {
                float x = c.x - h * 0.375f + i * h * 0.25f;
                float top = c.y - h * ((i == 1 || i == 2) ? 0.85f : 0.65f);
                dl->AddLine(ImVec2(x, c.y), ImVec2(x, top), col, h * 0.2f);
            }
            dl->AddLine(ImVec2(c.x - h * 0.45f, c.y + h * 0.3f), ImVec2(c.x - h * 0.85f, c.y - h * 0.05f), col, h * 0.2f);
            break;
        case Icon::Move:
            Arrow(dl, c, ImVec2(c.x + h * 0.9f, c.y), col, h * 0.35f);
            Arrow(dl, c, ImVec2(c.x - h * 0.9f, c.y), col, h * 0.35f);
            Arrow(dl, c, ImVec2(c.x, c.y + h * 0.9f), col, h * 0.35f);
            Arrow(dl, c, ImVec2(c.x, c.y - h * 0.9f), col, h * 0.35f);
            break;
        case Icon::Rotate:
            dl->PathArcTo(c, h * 0.7f, IM_PI * 0.15f, IM_PI * 1.75f, 16);
            dl->PathStroke(col, 0, 1.6f);
            Arrow(dl, ImVec2(c.x + cosf(IM_PI * 1.6f) * h * 0.7f, c.y + sinf(IM_PI * 1.6f) * h * 0.7f),
                      ImVec2(c.x + cosf(IM_PI * 1.78f) * h * 0.72f, c.y + sinf(IM_PI * 1.78f) * h * 0.72f), col, h * 0.4f);
            break;
        case Icon::Scale:
            dl->AddRect(ImVec2(c.x - h * 0.85f, c.y - h * 0.2f), ImVec2(c.x + h * 0.2f, c.y + h * 0.85f), col, 1.0f, 0, 1.3f);
            Arrow(dl, ImVec2(c.x - h * 0.1f, c.y + h * 0.1f), ImVec2(c.x + h * 0.85f, c.y - h * 0.85f), col, h * 0.4f);
            break;
        case Icon::Rect:
        {
            ImVec2 a(c.x - h * 0.7f, c.y - h * 0.55f), b(c.x + h * 0.7f, c.y + h * 0.55f);
            dl->AddRect(a, b, col, 0.0f, 0, 1.2f);
            const ImVec2 corners[4] = { a, ImVec2(b.x, a.y), b, ImVec2(a.x, b.y) };
            for (const ImVec2& k : corners)
                dl->AddRectFilled(ImVec2(k.x - 1.5f, k.y - 1.5f), ImVec2(k.x + 1.5f, k.y + 1.5f), col);
            break;
        }
        case Icon::Transform:
            DrawIcon(dl, Icon::Move, c, s * 0.8f, col);
            dl->AddCircle(c, h * 0.95f, col, 16, 1.2f);
            break;
        case Icon::PivotCenter:
            dl->AddCircle(c, h * 0.62f, col, 16, 1.3f);
            dl->AddCircleFilled(c, h * 0.2f, col);
            for (int i = 0; i < 4; ++i)
            {
                float a = i * IM_PI * 0.5f;
                dl->AddLine(ImVec2(c.x + cosf(a) * h * 0.62f, c.y + sinf(a) * h * 0.62f),
                            ImVec2(c.x + cosf(a) * h * 0.95f, c.y + sinf(a) * h * 0.95f), col, 1.3f);
            }
            break;
        case Icon::PivotLocal:
        {
            ImVec2 o(c.x - h * 0.45f, c.y + h * 0.45f);
            Arrow(dl, o, ImVec2(o.x + h * 1.25f, o.y), col, h * 0.3f, 1.3f);
            Arrow(dl, o, ImVec2(o.x, o.y - h * 1.25f), col, h * 0.3f, 1.3f);
            dl->AddCircleFilled(o, h * 0.22f, col);
            break;
        }
        case Icon::Globe:
            dl->AddCircle(c, h * 0.8f, col, 16, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.8f, c.y), ImVec2(c.x + h * 0.8f, c.y), col, 1.0f);
            dl->AddEllipse(c, ImVec2(h * 0.35f, h * 0.8f), col, 0.0f, 16, 1.0f);
            break;
        case Icon::Magnet:
            dl->PathArcTo(ImVec2(c.x, c.y + h * 0.05f), h * 0.55f, 0.0f, IM_PI, 12);
            dl->PathStroke(col, 0, h * 0.32f);
            dl->AddLine(ImVec2(c.x - h * 0.55f, c.y + h * 0.05f), ImVec2(c.x - h * 0.55f, c.y - h * 0.75f), col, h * 0.32f);
            dl->AddLine(ImVec2(c.x + h * 0.55f, c.y + h * 0.05f), ImVec2(c.x + h * 0.55f, c.y - h * 0.75f), col, h * 0.32f);
            break;
        case Icon::Sphere:
            dl->AddCircleFilled(c, h * 0.78f, WithAlpha(col, 0.85f), 20);
            dl->AddCircleFilled(ImVec2(c.x - h * 0.25f, c.y - h * 0.25f), h * 0.25f, WithAlpha(IM_COL32_WHITE, 0.45f), 12);
            break;
        case Icon::Wire:
            dl->AddCircle(c, h * 0.75f, col, 16, 1.2f);
            dl->AddEllipse(c, ImVec2(h * 0.75f, h * 0.3f), col, 0.0f, 16, 1.0f);
            dl->AddEllipse(c, ImVec2(h * 0.3f, h * 0.75f), col, 0.0f, 16, 1.0f);
            break;
        case Icon::TwoD:
        {
            ImFont* bold = ImGui::GetIO().Fonts->Fonts.Size > 2 ? ImGui::GetIO().Fonts->Fonts[2] : ImGui::GetFont();
            const float size = 11.0f;
            ImVec2 ts = bold->CalcTextSizeA(size, FLT_MAX, 0.0f, "2D");
            dl->AddText(bold, size, ImVec2(ImFloor(c.x - ts.x * 0.5f), ImFloor(c.y - ts.y * 0.5f)), col, "2D");
            break;
        }
        case Icon::Audio:
            dl->AddRectFilled(ImVec2(c.x - h * 0.8f, c.y - h * 0.25f), ImVec2(c.x - h * 0.45f, c.y + h * 0.25f), col);
            dl->AddTriangleFilled(ImVec2(c.x - h * 0.5f, c.y - h * 0.25f), ImVec2(c.x + h * 0.05f, c.y - h * 0.7f), ImVec2(c.x + h * 0.05f, c.y + h * 0.7f), col);
            dl->AddTriangleFilled(ImVec2(c.x - h * 0.5f, c.y - h * 0.25f), ImVec2(c.x + h * 0.05f, c.y + h * 0.7f), ImVec2(c.x - h * 0.5f, c.y + h * 0.25f), col);
            dl->PathArcTo(ImVec2(c.x + h * 0.05f, c.y), h * 0.45f, -IM_PI * 0.3f, IM_PI * 0.3f, 6);
            dl->PathStroke(col, 0, 1.2f);
            dl->PathArcTo(ImVec2(c.x + h * 0.05f, c.y), h * 0.8f, -IM_PI * 0.3f, IM_PI * 0.3f, 8);
            dl->PathStroke(col, 0, 1.2f);
            break;
        case Icon::Effects:
        {
            auto sparkle = [&](ImVec2 p, float r)
            {
                dl->AddQuadFilled(ImVec2(p.x, p.y - r), ImVec2(p.x + r * 0.22f, p.y), ImVec2(p.x, p.y + r), ImVec2(p.x - r * 0.22f, p.y), col);
                dl->AddQuadFilled(ImVec2(p.x - r, p.y), ImVec2(p.x, p.y - r * 0.22f), ImVec2(p.x + r, p.y), ImVec2(p.x, p.y + r * 0.22f), col);
            };
            sparkle(ImVec2(c.x - h * 0.15f, c.y + h * 0.1f), h * 0.75f);
            sparkle(ImVec2(c.x + h * 0.6f, c.y - h * 0.55f), h * 0.35f);
            break;
        }
        case Icon::Eye:
            dl->PathArcTo(ImVec2(c.x, c.y + h * 0.75f), h * 1.05f, IM_PI * 1.22f, IM_PI * 1.78f, 12);
            dl->PathArcTo(ImVec2(c.x, c.y - h * 0.75f), h * 1.05f, IM_PI * 0.22f, IM_PI * 0.78f, 12);
            dl->PathStroke(col, ImDrawFlags_Closed, 1.2f);
            dl->AddCircleFilled(c, h * 0.3f, col);
            break;
        case Icon::EyeOff:
            dl->PathArcTo(ImVec2(c.x, c.y + h * 0.75f), h * 1.05f, IM_PI * 1.22f, IM_PI * 1.78f, 12);
            dl->PathArcTo(ImVec2(c.x, c.y - h * 0.75f), h * 1.05f, IM_PI * 0.22f, IM_PI * 0.78f, 12);
            dl->PathStroke(col, ImDrawFlags_Closed, 1.2f);
            dl->AddCircleFilled(c, h * 0.28f, col);
            dl->AddLine(ImVec2(c.x - h * 0.75f, c.y + h * 0.75f), ImVec2(c.x + h * 0.75f, c.y - h * 0.75f), col, 1.4f);
            break;
        case Icon::Gizmo:
        {
            ImVec2 o(c.x - h * 0.45f, c.y + h * 0.4f);
            Arrow(dl, o, ImVec2(o.x + h * 1.3f, o.y), col, h * 0.3f, 1.2f);
            Arrow(dl, o, ImVec2(o.x, o.y - h * 1.3f), col, h * 0.3f, 1.2f);
            Arrow(dl, o, ImVec2(o.x + h * 0.9f, o.y - h * 0.9f), col, h * 0.3f, 1.2f);
            break;
        }
        case Icon::Scene:
            dl->AddCircleFilled(ImVec2(c.x - h * 0.3f, c.y + h * 0.3f), h * 0.45f, col);
            dl->AddTriangleFilled(ImVec2(c.x + h * 0.3f, c.y - h * 0.85f), ImVec2(c.x - h * 0.2f, c.y), ImVec2(c.x + h * 0.85f, c.y), col);
            break;
        case Icon::Camera:
            dl->AddRectFilled(ImVec2(c.x - h * 0.85f, c.y - h * 0.45f), ImVec2(c.x + h * 0.3f, c.y + h * 0.45f), col, 1.5f);
            dl->AddTriangleFilled(ImVec2(c.x + h * 0.3f, c.y), ImVec2(c.x + h * 0.9f, c.y - h * 0.45f), ImVec2(c.x + h * 0.9f, c.y + h * 0.45f), col);
            break;
        case Icon::Mesh:
        {
            ImVec2 top(c.x, c.y - h * 0.9f), l(c.x - h * 0.8f, c.y - h * 0.45f), r(c.x + h * 0.8f, c.y - h * 0.45f);
            ImVec2 m(c.x, c.y), bl(c.x - h * 0.8f, c.y + h * 0.45f), br(c.x + h * 0.8f, c.y + h * 0.45f), b(c.x, c.y + h * 0.9f);
            dl->AddQuad(top, r, m, l, col, 1.2f);
            dl->AddQuad(l, m, b, bl, col, 1.2f);
            dl->AddQuad(m, r, br, b, col, 1.2f);
            break;
        }
        case Icon::Object:
            dl->AddRectFilled(ImVec2(c.x - h * 0.6f, c.y - h * 0.6f), ImVec2(c.x + h * 0.6f, c.y + h * 0.6f), col, 2.0f);
            break;
        case Icon::Actor:
        {
            const ImVec4 base = ImGui::ColorConvertU32ToFloat4(col);
            const ImU32 light = ImGui::ColorConvertFloat4ToU32(ImVec4(base.x + (1.0f - base.x) * 0.35f, base.y + (1.0f - base.y) * 0.35f, base.z + (1.0f - base.z) * 0.35f, base.w));
            const ImU32 dark = ImGui::ColorConvertFloat4ToU32(ImVec4(base.x * 0.68f, base.y * 0.68f, base.z * 0.68f, base.w));
            const ImVec2 top(c.x, c.y - h * 0.9f), l(c.x - h * 0.8f, c.y - h * 0.45f), r(c.x + h * 0.8f, c.y - h * 0.45f);
            const ImVec2 m(c.x, c.y), bl(c.x - h * 0.8f, c.y + h * 0.45f), br(c.x + h * 0.8f, c.y + h * 0.45f), b(c.x, c.y + h * 0.9f);
            dl->AddQuadFilled(top, r, m, l, light);
            dl->AddQuadFilled(l, m, b, bl, col);
            dl->AddQuadFilled(m, r, br, b, dark);
            break;
        }
        case Icon::Cursor:
        {
            const auto at = [&](float x, float y) { return ImVec2(c.x + h * x, c.y + h * y); };
            const ImVec2 tip = at(-0.5f, -0.9f);
            dl->AddTriangleFilled(tip, at(0.65f, 0.25f), at(-0.5f, 0.7f), col);
            dl->AddQuadFilled(at(-0.2f, 0.2f), at(0.1f, 0.08f), at(0.45f, 0.8f), at(0.15f, 0.93f), col);
            break;
        }
        case Icon::Message:
        {
            const ImVec2 points[] = {
                ImVec2(c.x - h * 0.85f, c.y - h * 0.7f), ImVec2(c.x + h * 0.85f, c.y - h * 0.7f), ImVec2(c.x + h * 0.85f, c.y + h * 0.4f),
                ImVec2(c.x - h * 0.1f, c.y + h * 0.4f), ImVec2(c.x - h * 0.45f, c.y + h * 0.85f), ImVec2(c.x - h * 0.45f, c.y + h * 0.4f),
                ImVec2(c.x - h * 0.85f, c.y + h * 0.4f) };
            dl->AddPolyline(points, 7, col, ImDrawFlags_Closed, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.5f, c.y - h * 0.32f), ImVec2(c.x + h * 0.5f, c.y - h * 0.32f), col, 1.2f);
            dl->AddLine(ImVec2(c.x - h * 0.5f, c.y + h * 0.02f), ImVec2(c.x + h * 0.15f, c.y + h * 0.02f), col, 1.2f);
            break;
        }
        case Icon::Dismount:
        case Icon::Mount:
        {
            const ImVec2 lo(ImFloor(c.x - h * 0.85f) + 0.5f, ImFloor(c.y - h * 0.45f) + 0.5f);
            const ImVec2 hi(ImFloor(c.x + h * 0.45f) + 0.5f, ImFloor(c.y + h * 0.85f) + 0.5f);
            dl->PathLineTo(ImVec2(c.x - h * 0.1f, lo.y));
            dl->PathLineTo(lo);
            dl->PathLineTo(ImVec2(lo.x, hi.y));
            dl->PathLineTo(hi);
            dl->PathLineTo(ImVec2(hi.x, c.y + h * 0.1f));
            dl->PathStroke(col, ImDrawFlags_None, 1.3f);
            const ImVec2 inner(c.x - h * 0.15f, c.y + h * 0.15f);
            const ImVec2 outer(c.x + h * 0.9f, c.y - h * 0.9f);
            if (icon == Icon::Dismount)
                Arrow(dl, inner, outer, col, h * 0.45f, 1.3f);
            else
                Arrow(dl, outer, inner, col, h * 0.45f, 1.3f);
            break;
        }
        case Icon::Compact:
        {
            static const float minimize[][4] = { {18, 10, 14, 10}, {14, 10, 14, 6}, {20, 4, 14, 10}, {6, 14, 10, 14}, {10, 14, 10, 18}, {10, 14, 4, 20} };
            for (const auto& l : minimize)
                dl->AddLine(OnGrid(c, h, l[0], l[1]), OnGrid(c, h, l[2], l[3]), col, 1.3f);
            break;
        }
        case Icon::Expand:
        {
            static const float maximize[][4] = { {16, 4, 20, 4}, {20, 4, 20, 8}, {14, 10, 20, 4}, {8, 20, 4, 20}, {4, 20, 4, 16}, {4, 20, 10, 14} };
            for (const auto& l : maximize)
                dl->AddLine(OnGrid(c, h, l[0], l[1]), OnGrid(c, h, l[2], l[3]), col, 1.3f);
            break;
        }
        case Icon::Pin:
        {
            const ImVec2 body[] = { OnGrid(c, h, 15, 4.5f), OnGrid(c, h, 11, 8.5f), OnGrid(c, h, 7, 10), OnGrid(c, h, 5.5f, 11.5f),
                OnGrid(c, h, 12.5f, 18.5f), OnGrid(c, h, 14, 17), OnGrid(c, h, 15.5f, 13), OnGrid(c, h, 19.5f, 9) };
            dl->AddPolyline(body, IM_ARRAYSIZE(body), col, ImDrawFlags_None, 1.3f);
            dl->AddLine(OnGrid(c, h, 14.5f, 4), OnGrid(c, h, 20, 9.5f), col, 1.3f);
            dl->AddLine(OnGrid(c, h, 9, 15), OnGrid(c, h, 4.5f, 19.5f), col, 1.3f);
            break;
        }
        case Icon::CSharpFile:
            TaggedFile(dl, c, s, col, "C#");
            break;
        case Icon::ShaderFile:
            TaggedFile(dl, c, s, col, "HLSL");
            break;
        case Icon::MarkdownFile:
            TaggedFile(dl, c, s, col, "MD");
            break;
        case Icon::Puzzle:
        case Icon::PuzzleUpright:
            PuzzlePiece(dl, c, h, col, icon == Icon::PuzzleUpright);
            break;
        case Icon::Prefab:
        {
            const float r = h * 0.25f;
            const ImU32 fill = (col & ~IM_COL32_A_MASK) | (static_cast<ImU32>(((col & IM_COL32_A_MASK) >> IM_COL32_A_SHIFT) * 0.25f) << IM_COL32_A_SHIFT);
            dl->AddRect(OnGrid(c, h, 6.75f, 2.25f), OnGrid(c, h, 21.75f, 17.25f), col, r, ImDrawFlags_None, 1.3f);
            dl->AddRectFilled(OnGrid(c, h, 2.25f, 6.75f), OnGrid(c, h, 17.25f, 21.75f), fill, r);
            dl->AddRect(OnGrid(c, h, 2.25f, 6.75f), OnGrid(c, h, 17.25f, 21.75f), col, r, ImDrawFlags_None, 1.3f);
            dl->AddCircleFilled(OnGrid(c, h, 9.75f, 14.25f), h * 0.2f, col, 12);
            break;
        }
        case Icon::Undo:
        case Icon::Redo:
        {
            const bool undo = icon == Icon::Undo;
            auto at = [&](float x, float y) { return OnGrid(c, h, undo ? x : 24.0f - x, y); };
            const float r = 5.5f / 12.0f * h;
            dl->PathLineTo(at(4.0f, 9.0f));
            dl->PathLineTo(at(14.5f, 9.0f));
            if (undo)
                dl->PathArcTo(at(14.5f, 14.5f), r, -IM_PI * 0.5f, IM_PI * 0.5f, 14);
            else
                dl->PathArcTo(at(14.5f, 14.5f), r, -IM_PI * 0.5f, -IM_PI * 1.5f, 14);
            dl->PathLineTo(at(10.0f, 20.0f));
            dl->PathStroke(col, ImDrawFlags_None, 1.5f);
            dl->PathLineTo(at(8.5f, 4.5f));
            dl->PathLineTo(at(4.0f, 9.0f));
            dl->PathLineTo(at(8.5f, 13.5f));
            dl->PathStroke(col, ImDrawFlags_None, 1.5f);
            break;
        }
        case Icon::Wave:
        {
            constexpr float heights[] = { 3.0f, 6.5f, 10.0f, 5.5f, 8.0f, 3.5f };
            for (int i = 0; i < 6; ++i)
            {
                const float x = 4.5f + i * 3.0f;
                dl->AddLine(OnGrid(c, h, x, 12.0f - heights[i]), OnGrid(c, h, x, 12.0f + heights[i]), col, 1.5f);
            }
            break;
        }
        case Icon::Note:
        {
            const float r = h * 0.3f;
            const ImVec2 a = OnGrid(c, h, 7.0f, 18.5f);
            const ImVec2 b = OnGrid(c, h, 17.5f, 16.0f);
            dl->AddCircleFilled(a, r, col, 12);
            dl->AddCircleFilled(b, r, col, 12);
            const ImVec2 ta(a.x + r - 0.5f, OnGrid(c, h, 0.0f, 6.0f).y);
            const ImVec2 tb(b.x + r - 0.5f, OnGrid(c, h, 0.0f, 3.5f).y);
            dl->AddLine(ImVec2(ta.x, a.y), ta, col, 1.5f);
            dl->AddLine(ImVec2(tb.x, b.y), tb, col, 1.5f);
            dl->AddLine(ta, tb, col, 2.5f);
            break;
        }
        case Icon::Split:
        {
            const ImVec2 lo(ImFloor(c.x - h * 0.85f) + 0.5f, ImFloor(c.y - h * 0.65f) + 0.5f);
            const ImVec2 hi(ImFloor(c.x + h * 0.85f) + 0.5f, ImFloor(c.y + h * 0.65f) + 0.5f);
            const float mid = ImFloor(c.x) + 0.5f;
            const ImU32 shade = (col & ~IM_COL32_A_MASK) | (static_cast<ImU32>(((col & IM_COL32_A_MASK) >> IM_COL32_A_SHIFT) * 0.55f) << IM_COL32_A_SHIFT);
            dl->AddRectFilled(ImVec2(lo.x + 1.0f, lo.y + 1.0f), ImVec2(mid, hi.y - 1.0f), shade);
            dl->AddRect(lo, hi, col, 1.5f, ImDrawFlags_None, 1.3f);
            dl->AddLine(ImVec2(mid, c.y - h), ImVec2(mid, c.y + h), col, 1.4f);
            break;
        }
        case Icon::Component:
            dl->AddLine(ImVec2(c.x - h * 0.7f, c.y + h * 0.7f), ImVec2(c.x + h * 0.3f, c.y - h * 0.3f), col, 3.0f);
            dl->AddCircle(ImVec2(c.x + h * 0.4f, c.y - h * 0.4f), h * 0.4f, col, 10, 2.0f);
            break;
        case Icon::Physics:
            dl->AddCircle(ImVec2(c.x, c.y - h * 0.2f), h * 0.45f, col, 12, 1.4f);
            Arrow(dl, ImVec2(c.x, c.y + h * 0.1f), ImVec2(c.x, c.y + h * 0.9f), col, h * 0.3f);
            break;
        case Icon::Data:
            dl->AddTriangle(ImVec2(c.x, c.y - h * 0.8f), ImVec2(c.x - h * 0.8f, c.y + h * 0.6f), ImVec2(c.x + h * 0.8f, c.y + h * 0.6f), col, 1.5f);
            break;
        case Icon::Material:
            dl->AddCircleFilled(c, h * 0.75f, col);
            dl->AddCircleFilled(ImVec2(c.x - h * 0.25f, c.y - h * 0.25f), h * 0.22f, WithAlpha(IM_COL32_WHITE, 0.6f));
            break;
        case Icon::Script:
            dl->AddLine(ImVec2(c.x - h * 0.35f, c.y - h * 0.5f), ImVec2(c.x - h * 0.85f, c.y), col, 1.4f);
            dl->AddLine(ImVec2(c.x - h * 0.85f, c.y), ImVec2(c.x - h * 0.35f, c.y + h * 0.5f), col, 1.4f);
            dl->AddLine(ImVec2(c.x + h * 0.35f, c.y - h * 0.5f), ImVec2(c.x + h * 0.85f, c.y), col, 1.4f);
            dl->AddLine(ImVec2(c.x + h * 0.85f, c.y), ImVec2(c.x + h * 0.35f, c.y + h * 0.5f), col, 1.4f);
            dl->AddLine(ImVec2(c.x + h * 0.15f, c.y - h * 0.7f), ImVec2(c.x - h * 0.15f, c.y + h * 0.7f), col, 1.2f);
            break;
        case Icon::Info:
            dl->AddCircleFilled(c, h * 0.85f, col, 16);
            BadgeText(dl, c, "i");
            break;
        case Icon::Warning:
            dl->AddTriangleFilled(ImVec2(c.x, c.y - h * 0.9f), ImVec2(c.x + h * 0.95f, c.y + h * 0.75f), ImVec2(c.x - h * 0.95f, c.y + h * 0.75f), col);
            BadgeText(dl, ImVec2(c.x, c.y + h * 0.1f), "!");
            break;
        case Icon::Error:
            dl->AddCircleFilled(c, h * 0.85f, col, 16);
            BadgeText(dl, c, "!");
            break;
        case Icon::WinMinimize:
            dl->AddLine(ImVec2(ImFloor(c.x - h) + 0.5f, ImFloor(c.y) + 0.5f), ImVec2(ImFloor(c.x + h) + 0.5f, ImFloor(c.y) + 0.5f), col, 1.0f);
            break;
        case Icon::WinMaximize:
            dl->AddRect(ImVec2(ImFloor(c.x - h) + 0.5f, ImFloor(c.y - h) + 0.5f), ImVec2(ImFloor(c.x + h) + 0.5f, ImFloor(c.y + h) + 0.5f), col, 1.0f, 0, 1.0f);
            break;
        case Icon::WinRestore:
        {
            const float o = ImFloor(h * 0.4f);
            ImVec2 a(ImFloor(c.x - h) + 0.5f, ImFloor(c.y - h + o) + 0.5f), b(ImFloor(c.x + h - o) + 0.5f, ImFloor(c.y + h) + 0.5f);
            dl->AddRect(a, b, col, 1.0f, 0, 1.0f);
            dl->AddLine(ImVec2(a.x + o, a.y), ImVec2(a.x + o, a.y - o), col, 1.0f);
            dl->AddLine(ImVec2(a.x + o, a.y - o), ImVec2(b.x + o, a.y - o), col, 1.0f);
            dl->AddLine(ImVec2(b.x + o, a.y - o), ImVec2(b.x + o, b.y - o), col, 1.0f);
            dl->AddLine(ImVec2(b.x + o, b.y - o), ImVec2(b.x, b.y - o), col, 1.0f);
            break;
        }
        case Icon::WinClose:
            dl->AddLine(ImVec2(c.x - h, c.y - h), ImVec2(c.x + h, c.y + h), col, 1.1f);
            dl->AddLine(ImVec2(c.x + h, c.y - h), ImVec2(c.x - h, c.y + h), col, 1.1f);
            break;
        case Icon::Image:
            dl->AddRect(ImVec2(c.x - h * 0.9f, c.y - h * 0.7f), ImVec2(c.x + h * 0.9f, c.y + h * 0.7f), col, 1.5f, 0, 1.3f);
            dl->AddCircleFilled(ImVec2(c.x + h * 0.4f, c.y - h * 0.3f), h * 0.16f, col);
            dl->AddTriangleFilled(ImVec2(c.x - h * 0.7f, c.y + h * 0.5f), ImVec2(c.x - h * 0.2f, c.y - h * 0.15f), ImVec2(c.x + h * 0.3f, c.y + h * 0.5f), col);
            dl->AddTriangleFilled(ImVec2(c.x, c.y + h * 0.5f), ImVec2(c.x + h * 0.35f, c.y + h * 0.1f), ImVec2(c.x + h * 0.7f, c.y + h * 0.5f), col);
            break;
        case Icon::Trash:
            dl->AddLine(ImVec2(c.x - h * 0.85f, c.y - h * 0.55f), ImVec2(c.x + h * 0.85f, c.y - h * 0.55f), col, 1.4f);
            dl->AddRectFilled(ImVec2(c.x - h * 0.3f, c.y - h * 0.85f), ImVec2(c.x + h * 0.3f, c.y - h * 0.6f), col, 1.0f);
            dl->AddQuad(ImVec2(c.x - h * 0.65f, c.y - h * 0.4f), ImVec2(c.x + h * 0.65f, c.y - h * 0.4f),
                ImVec2(c.x + h * 0.5f, c.y + h * 0.85f), ImVec2(c.x - h * 0.5f, c.y + h * 0.85f), col, 1.3f);
            dl->AddLine(ImVec2(c.x - h * 0.2f, c.y - h * 0.15f), ImVec2(c.x - h * 0.17f, c.y + h * 0.6f), col, 1.2f);
            dl->AddLine(ImVec2(c.x + h * 0.2f, c.y - h * 0.15f), ImVec2(c.x + h * 0.17f, c.y + h * 0.6f), col, 1.2f);
            break;
        case Icon::Cards:
        {
            const float row = ImMax(ImFloor(s * 0.27f), 3.0f);
            const float gap = ImMax(ImFloor(s * 0.13f), 1.0f);
            const float left = ImFloor(c.x - h * 0.9f) + 0.5f;
            const float right = ImFloor(c.x + h * 0.9f) + 0.5f;
            float top = ImFloor(c.y - (row * 3.0f + gap * 2.0f) * 0.5f) + 0.5f;
            for (int i = 0; i < 3; ++i)
            {
                dl->AddRect(ImVec2(left, top), ImVec2(right, top + row), col, 1.0f, 0, 1.0f);
                top += row + gap;
            }
            break;
        }
        case Icon::Tag:
        {
            const ImVec2 points[] = {
                ImVec2(c.x - h * 0.85f, c.y - h * 0.55f), ImVec2(c.x + h * 0.3f, c.y - h * 0.55f), ImVec2(c.x + h * 0.85f, c.y),
                ImVec2(c.x + h * 0.3f, c.y + h * 0.55f), ImVec2(c.x - h * 0.85f, c.y + h * 0.55f) };
            dl->AddPolyline(points, 5, col, ImDrawFlags_Closed, 1.2f);
            dl->AddCircleFilled(ImVec2(c.x - h * 0.45f, c.y), h * 0.14f, col);
            break;
        }
        case Icon::File:
        {
            const ImVec2 points[] = {
                ImVec2(c.x - h * 0.6f, c.y - h * 0.85f), ImVec2(c.x + h * 0.2f, c.y - h * 0.85f), ImVec2(c.x + h * 0.6f, c.y - h * 0.45f),
                ImVec2(c.x + h * 0.6f, c.y + h * 0.85f), ImVec2(c.x - h * 0.6f, c.y + h * 0.85f) };
            dl->AddPolyline(points, 5, col, ImDrawFlags_Closed, 1.2f);
            const ImVec2 fold[] = { ImVec2(c.x + h * 0.2f, c.y - h * 0.85f), ImVec2(c.x + h * 0.2f, c.y - h * 0.45f), ImVec2(c.x + h * 0.6f, c.y - h * 0.45f) };
            dl->AddPolyline(fold, 3, col, ImDrawFlags_None, 1.2f);
            break;
        }
        case Icon::Filter:
        {
            const ImVec2 points[] = {
                ImVec2(c.x - h * 0.85f, c.y - h * 0.7f), ImVec2(c.x + h * 0.85f, c.y - h * 0.7f), ImVec2(c.x + h * 0.15f, c.y + h * 0.05f),
                ImVec2(c.x + h * 0.15f, c.y + h * 0.75f), ImVec2(c.x - h * 0.15f, c.y + h * 0.55f), ImVec2(c.x - h * 0.15f, c.y + h * 0.05f) };
            dl->AddPolyline(points, 6, col, ImDrawFlags_Closed, 1.2f);
            break;
        }
        case Icon::Sort:
            Arrow(dl, ImVec2(c.x - h * 0.4f, c.y - h * 0.8f), ImVec2(c.x - h * 0.4f, c.y + h * 0.8f), col, h * 0.4f, 1.2f);
            Arrow(dl, ImVec2(c.x + h * 0.4f, c.y + h * 0.8f), ImVec2(c.x + h * 0.4f, c.y - h * 0.8f), col, h * 0.4f, 1.2f);
            break;
        case Icon::View:
        {
            const float cell = ImMax(ImFloor(h * 0.75f), 2.0f);
            const float gap = ImMax(ImFloor(h * 0.25f), 1.0f);
            const float x0 = ImFloor(c.x - cell - gap * 0.5f);
            const float y0 = ImFloor(c.y - cell - gap * 0.5f);
            for (int i = 0; i < 4; ++i)
            {
                const float x = x0 + (i % 2) * (cell + gap);
                const float y = y0 + (i / 2) * (cell + gap);
                dl->AddRectFilled(ImVec2(x, y), ImVec2(x + cell, y + cell), col, 1.0f);
            }
            break;
        }
        case Icon::Lock:
        case Icon::Unlock:
        {
            const bool open = icon == Icon::Unlock;
            const float halfWidth = h * 0.72f;
            const ImVec2 bodyMin(ImFloor(c.x - halfWidth), ImFloor(c.y - h * 0.05f));
            const ImVec2 bodyMax(ImFloor(c.x + halfWidth), ImFloor(c.y + h * 0.85f));
            dl->AddRectFilled(bodyMin, bodyMax, col, 1.5f);
            const float radius = h * 0.42f;
            const float cx = open ? c.x + h * 0.32f : c.x;
            const float cy = c.y - h * 0.42f;
            dl->PathArcTo(ImVec2(cx, cy), radius, IM_PI, IM_PI * 2.0f, 12);
            dl->PathStroke(col, ImDrawFlags_None, 1.4f);
            dl->AddLine(ImVec2(cx - radius, cy), ImVec2(cx - radius, open ? cy + radius * 0.35f : bodyMin.y), col, 1.4f);
            dl->AddLine(ImVec2(cx + radius, cy), ImVec2(cx + radius, bodyMin.y), col, 1.4f);
            break;
        }
        case Icon::Clock:
            dl->AddCircle(c, h * 0.85f, col, 20, 1.3f);
            dl->AddLine(c, ImVec2(c.x, c.y - h * 0.55f), col, 1.3f);
            dl->AddLine(c, ImVec2(c.x + h * 0.4f, c.y + h * 0.2f), col, 1.3f);
            break;
        case Icon::Blocks:
        {
            const float w = h * 0.86f;
            const float r = h * 0.13f;
            dl->AddRectFilled(ImVec2(c.x - h * 0.92f, c.y + h * 0.09f), ImVec2(c.x - h * 0.92f + w, c.y + h * 0.89f), col, r);
            dl->AddRectFilled(ImVec2(c.x + h * 0.06f, c.y + h * 0.09f), ImVec2(c.x + h * 0.06f + w, c.y + h * 0.89f), col, r);
            dl->AddRectFilled(ImVec2(c.x - w * 0.5f, c.y - h * 0.83f), ImVec2(c.x + w * 0.5f, c.y - h * 0.03f), col, r);
            break;
        }
        case Icon::Stack:
        {
            const ImVec2 top[] = { ImVec2(c.x, c.y - h * 0.85f), ImVec2(c.x + h * 0.9f, c.y - h * 0.4f), ImVec2(c.x, c.y + h * 0.05f), ImVec2(c.x - h * 0.9f, c.y - h * 0.4f) };
            dl->AddPolyline(top, 4, col, ImDrawFlags_Closed, 1.2f);
            const ImVec2 middle[] = { ImVec2(c.x - h * 0.9f, c.y + h * 0.05f), ImVec2(c.x, c.y + h * 0.5f), ImVec2(c.x + h * 0.9f, c.y + h * 0.05f) };
            dl->AddPolyline(middle, 3, col, ImDrawFlags_None, 1.2f);
            const ImVec2 bottom[] = { ImVec2(c.x - h * 0.9f, c.y + h * 0.45f), ImVec2(c.x, c.y + h * 0.9f), ImVec2(c.x + h * 0.9f, c.y + h * 0.45f) };
            dl->AddPolyline(bottom, 3, col, ImDrawFlags_None, 1.2f);
            break;
        }
        case Icon::PlayWindow:
        {
            const ImVec2 lo(ImFloor(c.x - h * 1.0f) + 0.5f, ImFloor(c.y - h * 0.82f) + 0.5f);
            const ImVec2 hi(ImFloor(c.x + h * 1.0f) + 0.5f, ImFloor(c.y + h * 0.82f) + 0.5f);
            dl->AddRect(lo, hi, col, h * 0.22f, 0, 1.3f);
            const float bar = lo.y + (hi.y - lo.y) * 0.26f;
            dl->AddLine(ImVec2(lo.x, bar), ImVec2(hi.x, bar), col, 1.2f);
            const float mid = (bar + hi.y) * 0.5f;
            const float s = (hi.y - bar) * 0.3f;
            dl->AddTriangleFilled(ImVec2(c.x - s * 0.8f, mid - s), ImVec2(c.x + s * 1.1f, mid), ImVec2(c.x - s * 0.8f, mid + s), col);
            break;
        }
        case Icon::Settings:
        {
            constexpr int Teeth = 8;
            for (int i = 0; i < Teeth; ++i)
            {
                const float a = IM_PI * 2.0f * static_cast<float>(i) / Teeth;
                const ImVec2 d(ImCos(a), ImSin(a));
                dl->AddLine(ImVec2(c.x + d.x * h * 0.55f, c.y + d.y * h * 0.55f), ImVec2(c.x + d.x * h * 0.92f, c.y + d.y * h * 0.92f), col, 2.2f);
            }
            dl->AddCircle(c, h * 0.6f, col, 16, 1.4f);
            dl->AddCircle(c, h * 0.22f, col, 10, 1.3f);
            break;
        }
        case Icon::Code:
        {
            const ImVec2 left[] = { ImVec2(c.x - h * 0.35f, c.y - h * 0.6f), ImVec2(c.x - h * 0.95f, c.y), ImVec2(c.x - h * 0.35f, c.y + h * 0.6f) };
            dl->AddPolyline(left, 3, col, ImDrawFlags_None, 1.4f);
            const ImVec2 right[] = { ImVec2(c.x + h * 0.35f, c.y - h * 0.6f), ImVec2(c.x + h * 0.95f, c.y), ImVec2(c.x + h * 0.35f, c.y + h * 0.6f) };
            dl->AddPolyline(right, 3, col, ImDrawFlags_None, 1.4f);
            dl->AddLine(ImVec2(c.x + h * 0.18f, c.y - h * 0.8f), ImVec2(c.x - h * 0.18f, c.y + h * 0.8f), col, 1.3f);
            break;
        }
        case Icon::Save:
        {
            const ImVec2 lo(ImFloor(c.x - h * 0.85f) + 0.5f, ImFloor(c.y - h * 0.85f) + 0.5f);
            const ImVec2 hi(ImFloor(c.x + h * 0.85f) + 0.5f, ImFloor(c.y + h * 0.85f) + 0.5f);
            const float cut = h * 0.4f;
            const ImVec2 outline[] = { lo, ImVec2(hi.x - cut, lo.y), ImVec2(hi.x, lo.y + cut), hi, ImVec2(lo.x, hi.y) };
            dl->AddPolyline(outline, 5, col, ImDrawFlags_Closed, 1.3f);
            dl->AddRectFilled(ImVec2(lo.x + h * 0.35f, lo.y), ImVec2(hi.x - h * 0.6f, lo.y + h * 0.55f), col);
            dl->AddRect(ImVec2(lo.x + h * 0.3f, c.y + h * 0.15f), ImVec2(hi.x - h * 0.3f, hi.y), col, 0.0f, 0, 1.2f);
            break;
        }
        }
    }
}
