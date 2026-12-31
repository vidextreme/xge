// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "ImUIInternal.h"
#include <algorithm>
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

    namespace
    {
        // Draws on a 16-unit grid centred on O, a whole pixel. Edge and Mid put a coordinate on a pixel edge or centre, the
        // same distance on both sides, so straight lines stay sharp and icons stay centred at every size.
        struct Pen
        {
            ImDrawList* List;
            ImVec2 O;
            float K;
            float T;
            ImU32 Col;

            float Edge(float v) const { const float a = ImFloor(ImFabs(v) * K + 0.5f); return v < 0.0f ? -a : a; }
            float Mid(float v) const { const float a = (std::max)(ImFloor(ImFabs(v) * K), 0.0f) + 0.5f; return v < 0.0f ? -a : a; }
            ImVec2 At(float x, float y) const { return ImVec2(O.x + x * K, O.y + y * K); }
            ImVec2 On(float x, float y) const { return ImVec2(O.x + Mid(x), O.y + Mid(y)); }

            void Path(std::initializer_list<ImVec2> points, bool closed = false, float width = 0.0f) const
            {
                List->AddPolyline(points.begin(), static_cast<int>(points.size()), Col, closed ? ImDrawFlags_Closed : ImDrawFlags_None, width > 0.0f ? width : T);
            }
            void Shape(std::initializer_list<ImVec2> points, ImU32 col = 0) const
            {
                ImVec2 p[16];
                int n = 0;
                for (const ImVec2& v : points)
                    p[n++] = v;
                float area = 0.0f;
                for (int i = 0; i < n; ++i)
                    area += p[i].x * p[(i + 1) % n].y - p[(i + 1) % n].x * p[i].y;
                if (area < 0.0f)
                    std::reverse(p, p + n);
                List->AddConcavePolyFilled(p, n, col ? col : Col);
            }
            void Fill(float x0, float y0, float x1, float y1, float r = 0.0f, ImU32 col = 0) const
            {
                List->AddRectFilled(ImVec2(O.x + Edge(x0), O.y + Edge(y0)), ImVec2(O.x + Edge(x1), O.y + Edge(y1)), col ? col : Col, r * K);
            }
            void Box(float x0, float y0, float x1, float y1, float r = 0.0f) const
            {
                const ImVec2 a = On(x0, y0), b = On(x1, y1);
                List->AddRect(ImVec2(a.x - 0.5f, a.y - 0.5f), ImVec2(b.x + 0.5f, b.y + 0.5f), Col, r * K, 0, T);
            }
            void Ring(float x, float y, float r, float width = 0.0f) const { List->AddCircle(At(x, y), r * K + 0.5f, Col, 0, width > 0.0f ? width : T); }
            void Dot(float x, float y, float r, ImU32 col = 0) const { List->AddCircleFilled(At(x, y), r * K, col ? col : Col); }
            void Arc(float x, float y, float r, float from, float to, float width = 0.0f) const
            {
                List->PathArcTo(At(x, y), r * K, from * IM_PI, to * IM_PI, 20);
                List->PathStroke(Col, ImDrawFlags_None, width > 0.0f ? width : T);
            }
            // The shaft stops inside the head, so the tip stays sharp and both share one axis.
            void Pointer(ImVec2 from, ImVec2 to, float head, float half, ImU32 col = 0) const
            {
                const float dx = to.x - from.x, dy = to.y - from.y;
                const float length = sqrtf(dx * dx + dy * dy);
                const ImVec2 d(dx / length, dy / length);
                const float reach = head * K, side = half * K;
                const ImVec2 base(to.x - d.x * reach, to.y - d.y * reach);
                const ImVec2 shaft[] = { from, ImVec2(base.x + d.x * 0.5f, base.y + d.y * 0.5f) };
                List->AddPolyline(shaft, 2, col ? col : Col, ImDrawFlags_None, T);
                Shape({ to, ImVec2(base.x - d.y * side, base.y + d.x * side), ImVec2(base.x + d.y * side, base.y - d.x * side) }, col);
            }
        };

        ImU32 Shade(ImU32 col, float by)
        {
            ImVec4 v = ImGui::ColorConvertU32ToFloat4(col);
            auto mix = [by](float x) { return by >= 0.0f ? x + (1.0f - x) * by : x * (1.0f + by); };
            return ImGui::ColorConvertFloat4ToU32(ImVec4(mix(v.x), mix(v.y), mix(v.z), v.w));
        }
    }

    bool _iconTints = true;

    namespace
    {
        // The colour an icon takes when it is drawn in the plain IconColor: things you look for by type and states have
        // one, commands and tools stay grey (0). Any other colour from the caller wins.
        constexpr ImU32 IconTint(Icon icon)
        {
            switch (icon)
            {
            case Icon::Project:
            case Icon::Folder:
            case Icon::FolderOpen:
            case Icon::Actor:
                return IconObject;
            case Icon::Scene:
            case Icon::Blocks:
            case Icon::Lock:
            case Icon::Warning:
                return IconWarning;
            case Icon::Image:
            case Icon::Material:
                return IconMaterial;
            case Icon::Mesh:
            case Icon::Submesh:
            case Icon::Component:
            case Icon::Script:
                return IconComponent;
            case Icon::Data:
            case Icon::CSharpFile:
                return IconData;
            case Icon::Light:
            case Icon::PointLight:
            case Icon::SpotLight:
            case Icon::DirectionalLight:
            case Icon::Star:
                return IM_COL32(242, 201, 76, 255);
            case Icon::Lighting:
                return IM_COL32(127, 209, 168, 255);
            case Icon::UIDocument:
            case Icon::UICanvas:
            case Icon::UIRow:
            case Icon::UIColumn:
            case Icon::UIGrid:
            case Icon::UIStack:
            case Icon::UIScroll:
            case Icon::UIList:
            case Icon::UIText:
            case Icon::UIButton:
            case Icon::UIProgress:
            case Icon::UISlider:
            case Icon::UIToggle:
            case Icon::UIInput:
                return IM_COL32(96, 176, 240, 255);
            case Icon::UITheme:
                return IM_COL32(240, 170, 110, 255);
            case Icon::Font:
                return IM_COL32(206, 206, 150, 255);
            case Icon::Audio:
            case Icon::Wave:
            case Icon::Note:
                return IM_COL32(118, 196, 126, 255);
            case Icon::Prefab:
                return IM_COL32(232, 100, 154, 255);
            case Icon::Effects:
                return IM_COL32(110, 196, 226, 255);
            case Icon::Physics:
                return IM_COL32(224, 121, 74, 255);
            case Icon::Game:
                return IM_COL32(214, 150, 226, 255);
            case Icon::ShaderFile:
                return IM_COL32(224, 123, 90, 255);
            case Icon::MarkdownFile:
                return IM_COL32(167, 128, 224, 255);
            case Icon::Puzzle:
            case Icon::PuzzleUpright:
                return IM_COL32(80, 196, 182, 255);
            case Icon::Camera:
                return IM_COL32(111, 179, 232, 255);
            case Icon::Globe:
                return IM_COL32(79, 163, 224, 255);
            case Icon::Sphere:
                return IM_COL32(160, 120, 220, 255);
            case Icon::Info:
                return IM_COL32(95, 155, 225, 255);
            case Icon::Error:
                return IM_COL32(224, 92, 80, 255);
            case Icon::Play:
                return IM_COL32(91, 194, 122, 255);
            case Icon::Magnet:
                return IM_COL32(216, 96, 88, 255);
            default:
                return 0;
            }
        }
    }

    void DrawIcon(ImDrawList* dl, Icon icon, ImVec2 c, float s, ImU32 col)
    {
        const bool plain = _iconTints && (col & ~IM_COL32_A_MASK) == (IconColor & ~IM_COL32_A_MASK);
        const auto tinted = [alpha = col & IM_COL32_A_MASK](ImU32 tint) { return (tint & ~IM_COL32_A_MASK) | alpha; };
        const ImU32 axisX = plain ? tinted(AxisX) : col, axisY = plain ? tinted(AxisY) : col, axisZ = plain ? tinted(AxisZ) : col;
        if (const ImU32 tint = IconTint(icon); plain && tint)
            col = tinted(tint);
        const float h = s * 0.5f;
        const Pen p{ dl, ImVec2(ImFloor(c.x + 0.5f), ImFloor(c.y + 0.5f)), s / 16.0f, s <= 20.0f ? 1.25f : s / 16.0f, col };
        const Pen even{ dl, p.O, p.K, (std::max)(2.0f, ImFloor(p.K * 0.65f + 0.5f) * 2.0f), col };
        const ImU32 ink = IM_COL32(24, 24, 24, col >> IM_COL32_A_SHIFT);
        switch (icon)
        {
        case Icon::None:
            break;
        case Icon::Hierarchy:
            p.Fill(-7, -7, -3, -3, 0.5f);
            p.Fill(1, -2, 7, 2, 0.5f);
            p.Fill(1, 4, 7, 7.9f, 0.5f);
            p.Path({ ImVec2(p.O.x + p.Mid(-5), p.O.y + p.Edge(-3)), p.On(-5, 6), ImVec2(p.O.x + p.Edge(1), p.O.y + p.Mid(6)) });
            p.Path({ p.On(-5, 0.1f), ImVec2(p.O.x + p.Edge(1), p.O.y + p.Mid(0.1f)) });
            break;
        case Icon::SceneGrid:
            p.Path({ p.At(-3.6f, -4.6f), p.At(3.6f, -4.6f), p.At(7.4f, 5.4f), p.At(-7.4f, 5.4f) }, true);
            p.Path({ p.At(-1.2f, -4.6f), p.At(-2.5f, 5.4f) });
            p.Path({ p.At(1.2f, -4.6f), p.At(2.5f, 5.4f) });
            p.Path({ ImVec2(p.At(-5.0f, 0).x, p.O.y + p.Mid(-1.0f)), ImVec2(p.At(5.0f, 0).x, p.O.y + p.Mid(-1.0f)) });
            break;
        case Icon::Game:
            p.Shape({ p.At(-4.5f, -4), p.At(4.5f, -4), p.At(6.5f, -2.8f), p.At(7.8f, 3), p.At(7, 5), p.At(5.4f, 5), p.At(3, 2.4f), p.At(-3, 2.4f),
                p.At(-5.4f, 5), p.At(-7, 5), p.At(-7.8f, 3), p.At(-6.5f, -2.8f) });
            p.Fill(-5.2f, -1.4f, -1.4f, -0.1f, 0, ink);
            p.Fill(-4, -2.7f, -2.6f, 1.2f, 0, ink);
            p.Dot(2.4f, 0.1f, 1.0f, ink);
            p.Dot(4.6f, -1.6f, 1.0f, ink);
            break;
        case Icon::Inspector:
            p.Ring(0, 0, 6.8f);
            p.Fill(-1, -4, 1, -2);
            p.Fill(-1, -0.8f, 1, 4);
            break;
        case Icon::Stats:
            p.Fill(-7, 1, -3, 7, 0.4f);
            p.Fill(-2, -3, 2, 7, 0.4f);
            p.Fill(3, -7, 7, 7, 0.4f);
            break;
        case Icon::Folder:
        case Icon::Project:
            p.Shape({ p.At(-7, -5.6f), p.At(-1.6f, -5.6f), p.At(0.2f, -3.6f), p.At(7, -3.6f), p.At(7, 5.8f), p.At(-7, 5.8f) });
            break;
        case Icon::FolderOpen:
            p.Shape({ p.At(-7, -5.6f), p.At(-1.8f, -5.6f), p.At(0, -3.6f), p.At(5.4f, -3.6f), p.At(5.4f, -1.6f), p.At(-4.4f, -1.6f), p.At(-7, 4.4f) }, Shade(col, -0.3f));
            p.Shape({ p.At(-3.8f, -0.6f), p.At(7.8f, -0.6f), p.At(5.2f, 5.8f), p.At(-6.6f, 5.8f) });
            break;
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
            const ImVec2 a = p.On(-6.8f, -6.8f), b = p.On(6.8f, 6.8f);
            const float arm = ImFloor(3.6f * p.K);
            p.Path({ ImVec2(a.x, a.y + arm), a, ImVec2(a.x + arm, a.y) });
            p.Path({ ImVec2(b.x - arm, a.y), ImVec2(b.x, a.y), ImVec2(b.x, a.y + arm) });
            p.Path({ ImVec2(b.x, b.y - arm), b, ImVec2(b.x - arm, b.y) });
            p.Path({ ImVec2(a.x + arm, b.y), ImVec2(a.x, b.y), ImVec2(a.x, b.y - arm) });
            if (icon == Icon::Group)
                p.Fill(-3.6f, -3.6f, 3.6f, 3.6f, 0.6f);
            else
                p.Box(-3.2f, -3.2f, 3.2f, 3.2f, 0.6f);
            break;
        }
        case Icon::Console:
            p.Box(-7, -6, 7, 6, 1.2f);
            p.Path({ p.At(-4.4f, -2.8f), p.At(-1.6f, 0), p.At(-4.4f, 2.8f) });
            p.Path({ p.On(0.3f, 2.8f), p.On(4.4f, 2.8f) });
            break;
        case Icon::Lighting:
            p.Ring(0, 0, 3.6f);
            dl->PathArcTo(p.At(0, 0), 3.6f * p.K, IM_PI * 0.5f, IM_PI * 1.5f, 16);
            dl->PathFillConvex(col);
            for (int i = 0; i < 8; ++i)
            {
                const float a = i * IM_PI * 0.25f, x = cosf(a), y = sinf(a);
                even.Path({ p.At(x * 5.5f, y * 5.5f), p.At(x * 7.4f, y * 7.4f) });
            }
            break;
        case Icon::Light:
            p.Dot(0, 0, 3.1f);
            for (int i = 0; i < 8; ++i)
            {
                const float a = i * IM_PI * 0.25f, x = cosf(a), y = sinf(a);
                even.Path({ p.At(x * 4.6f, y * 4.6f), p.At(x * 7.2f, y * 7.2f) });
            }
            break;
        case Icon::Plus:
            p.Fill(-6, -1, 6, 1);
            p.Fill(-1, -6, 1, 6);
            break;
        case Icon::Search:
            dl->AddCircle(ImVec2(c.x - h * 0.15f, c.y - h * 0.15f), h * 0.5f, col, 12, 1.5f);
            dl->AddLine(ImVec2(c.x + h * 0.2f, c.y + h * 0.2f), ImVec2(c.x + h * 0.75f, c.y + h * 0.75f), col, 2.0f);
            break;
        case Icon::Star:
        {
            ImVec2 points[10];
            for (int i = 0; i < 10; ++i)
            {
                const float a = IM_PI * (i * 0.2f - 0.5f), r = i % 2 ? 3.1f : 7.0f;
                points[i] = p.At(cosf(a) * r, sinf(a) * r + 0.6f);
            }
            dl->AddPolyline(points, 10, col, ImDrawFlags_Closed, p.T);
            break;
        }
        case Icon::Kebab:
            for (float y : { -5.0f, 0.0f, 5.0f })
                p.Fill(-1.2f, y - 1.2f, 1.2f, y + 1.2f, 0.8f);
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
            p.Path({ p.At(-4, -3), p.At(-4, 3) });
            p.Arc(-0.5f, -1.5f, 4.5f, 0, 0.5f);
            p.Path({ p.At(-0.5f, 3), p.At(-4, 3.6f) });
            p.Dot(-4, -5, 2.2f);
            p.Dot(-4, 5, 2.2f);
            p.Dot(4, -3.4f, 2.2f);
            break;
        case Icon::Play:
            p.Shape({ p.At(-4.6f, -6.4f), p.At(6.6f, 0), p.At(-4.6f, 6.4f) });
            break;
        case Icon::Pause:
            p.Fill(-5, -6, -1.4f, 6, 0.5f);
            p.Fill(1.4f, -6, 5, 6, 0.5f);
            break;
        case Icon::Step:
            p.Shape({ p.At(-6, -6), p.At(2.8f, 0), p.At(-6, 6) });
            p.Fill(3.4f, -6, 6, 6);
            break;
        case Icon::Hand:
        {
            const float w = 2.0f * p.K;
            const float tops[] = { -4.6f, -6.6f, -6.2f, -4.0f };
            for (int i = 0; i < 4; ++i)
            {
                const float x = -2.6f + i * 2.5f;
                const ImVec2 a = p.At(x, 1), b = p.At(x, tops[i]);
                dl->AddRectFilled(ImVec2(b.x - w * 0.5f, b.y), ImVec2(a.x + w * 0.5f, a.y), col, w * 0.5f, ImDrawFlags_RoundCornersTop);
            }
            p.Shape({ p.At(-3.6f, 0), p.At(5.9f, 0), p.At(5.9f, 3.4f), p.At(4.6f, 6.2f), p.At(2.8f, 7.4f), p.At(-0.6f, 7.4f), p.At(-2.6f, 6), p.At(-6.9f, 1.4f),
                p.At(-6.3f, 0.2f), p.At(-5.2f, 0.2f), p.At(-3.6f, 1.7f) });
            break;
        }
        case Icon::Move:
        case Icon::Transform:
        {
            const bool ring = icon == Icon::Transform;
            const float reach = ring ? 5.4f : 7.8f, head = ring ? 2.4f : 2.9f, half = ring ? 1.9f : 2.3f;
            for (int i = 0; i < 4; ++i)
            {
                const float x = i == 0 ? 1.0f : i == 1 ? -1.0f : 0.0f, y = i == 2 ? 1.0f : i == 3 ? -1.0f : 0.0f;
                even.Pointer(p.At(0, 0), p.At(x * reach, y * reach), head, half);
            }
            if (ring)
                p.Ring(0, 0, 7.3f);
            break;
        }
        case Icon::Rotate:
            p.Arc(0, 0.4f, 5.8f, -0.02f, 1.62f, (std::max)(1.4f, p.K * 1.4f));
            p.Shape({ p.At(1.6f, -8), p.At(6.4f, -4.4f), p.At(1.0f, -2.2f) });
            break;
        case Icon::Scale:
            p.Box(-7, -0.6f, 0.6f, 7, 0.5f);
            p.Pointer(p.At(-3, 3), p.At(7.2f, -7.2f), 3.8f, 2.4f);
            break;
        case Icon::Rect:
            p.Box(-5.5f, -4.5f, 5.5f, 4.5f);
            for (float x : { -5.5f, 5.5f })
                for (float y : { -4.5f, 4.5f })
                {
                    const ImVec2 k = p.On(x, y);
                    const float r = (std::max)(1.5f, ImFloor(1.5f * p.K) + 0.5f);
                    dl->AddRectFilled(ImVec2(k.x - r, k.y - r), ImVec2(k.x + r, k.y + r), col);
                }
            break;
        case Icon::PivotCenter:
            p.Ring(0, 0, 4.8f);
            p.Dot(0, 0, 1.6f);
            for (int i = 0; i < 4; ++i)
            {
                const float x = i == 0 ? 1.0f : i == 1 ? -1.0f : 0.0f, y = i == 2 ? 1.0f : i == 3 ? -1.0f : 0.0f;
                even.Path({ p.At(x * 4.8f, y * 4.8f), p.At(x * 7.7f, y * 7.7f) });
            }
            break;
        case Icon::PivotLocal:
        {
            const ImVec2 o = p.On(-4.5f, 4.5f);
            p.Pointer(o, ImVec2(p.At(7.4f, 0).x, o.y), 3.4f, 2.4f, axisX);
            p.Pointer(o, ImVec2(o.x, p.At(0, -7.4f).y), 3.4f, 2.4f, axisY);
            dl->AddCircleFilled(o, 1.9f * p.K, col);
            break;
        }
        case Icon::Globe:
        case Icon::Wire:
        {
            const float r = 6.7f, thin = (std::max)(1.0f, p.K);
            p.Ring(0, 0, r);
            dl->AddEllipse(p.At(0, 0), ImVec2(2.9f * p.K, r * p.K), col, 0.0f, 24, thin);
            if (icon == Icon::Wire)
                dl->AddEllipse(p.At(0, 0), ImVec2(r * p.K, 2.9f * p.K), col, 0.0f, 24, thin);
            else
                for (float y : { -2.4f, 2.4f })
                    p.Path({ ImVec2(p.At(-6.2f, 0).x, p.O.y + p.Mid(y)), ImVec2(p.At(6.2f, 0).x, p.O.y + p.Mid(y)) }, false, thin);
            break;
        }
        case Icon::Magnet:
        {
            const float w = 3.4f * p.K;
            const ImU32 pole = Shade(col, 0.6f);
            dl->PathLineTo(p.At(-4.6f, -2.4f));
            dl->PathArcTo(p.At(0, 1.6f), 4.6f * p.K, IM_PI, 0.0f, 20);
            dl->PathLineTo(p.At(4.6f, -2.4f));
            dl->PathStroke(col, ImDrawFlags_None, w);
            p.Fill(-6.3f, -6.8f, -2.9f, -3.5f, 0, pole);
            p.Fill(2.9f, -6.8f, 6.3f, -3.5f, 0, pole);
            break;
        }
        case Icon::Sphere:
            dl->AddCircleFilled(c, h * 0.78f, WithAlpha(col, 0.85f), 20);
            dl->AddCircleFilled(ImVec2(c.x - h * 0.25f, c.y - h * 0.25f), h * 0.25f, WithAlpha(IM_COL32_WHITE, 0.45f), 12);
            break;
        case Icon::TwoD:
        {
            ImFont* bold = FontSlot(2);
            const float size = ImFloor((std::max)(s * 0.95f, 11.0f));
            const ImVec2 extent = bold->CalcTextSizeA(size, FLT_MAX, 0.0f, "2D");
            dl->AddText(bold, size, ImVec2(ImFloor(p.O.x - extent.x * 0.5f + 0.5f), ImFloor(p.O.y - extent.y * 0.5f)), col, "2D");
            break;
        }
        case Icon::Audio:
            p.Shape({ p.At(-7, -2.4f), p.At(-4.2f, -2.4f), p.At(-0.2f, -6), p.At(-0.2f, 6), p.At(-4.2f, 2.4f), p.At(-7, 2.4f) });
            p.Arc(-0.6f, 0, 3.7f, -0.27f, 0.27f);
            p.Arc(-0.6f, 0, 7.2f, -0.27f, 0.27f);
            break;
        case Icon::Effects:
            for (const ImVec4& star : { ImVec4(-1.6f, 1.2f, 6.2f, 1.7f), ImVec4(5.0f, -5.0f, 2.9f, 0.9f) })
            {
                const float r = star.z, w = star.w;
                p.Shape({ p.At(star.x, star.y - r), p.At(star.x + w, star.y - w), p.At(star.x + r, star.y), p.At(star.x + w, star.y + w), p.At(star.x, star.y + r),
                    p.At(star.x - w, star.y + w), p.At(star.x - r, star.y), p.At(star.x - w, star.y - w) });
            }
            break;
        case Icon::Eye:
        case Icon::EyeOff:
        {
            const float r = 8.6f, d = 4.0f, a = asinf(6.9f / r) / IM_PI;
            const float reach = sqrtf(r * r - 6.9f * 6.9f);
            dl->PathArcTo(p.At(0, reach), r * p.K, IM_PI * (1.5f - a), IM_PI * (1.5f + a), 16);
            dl->PathArcTo(p.At(0, -reach), r * p.K, IM_PI * (0.5f - a), IM_PI * (0.5f + a), 16);
            dl->PathStroke(col, ImDrawFlags_Closed, p.T);
            p.Dot(0, 0, d * 0.58f);
            if (icon == Icon::EyeOff)
                p.Path({ p.At(-6.2f, 6.2f), p.At(6.2f, -6.2f) }, false, (std::max)(1.6f, 1.6f * p.K));
            break;
        }
        case Icon::Gizmo:
        {
            const ImVec2 o = p.On(-4.5f, 4.5f);
            p.Pointer(o, p.At(4.6f, -4.6f), 3.2f, 2.0f, axisZ);
            p.Pointer(o, ImVec2(p.At(7.4f, 0).x, o.y), 3.2f, 2.2f, axisX);
            p.Pointer(o, ImVec2(o.x, p.At(0, -7.4f).y), 3.2f, 2.2f, axisY);
            break;
        }
        case Icon::Scene:
            p.Shape({ p.At(2.6f, -7), p.At(7.6f, 1.4f), p.At(0.6f, 1.4f), p.At(-0.6f, 0), p.At(-1.2f, -0.7f) });
            p.Dot(-3.3f, 3.3f, 3.8f);
            break;
        case Icon::Camera:
            p.Fill(-7.4f, -4.4f, 2.4f, 4.4f, 1.2f);
            p.Shape({ p.At(3.2f, -1), p.At(7.4f, -3.8f), p.At(7.4f, 3.8f), p.At(3.2f, 1) });
            break;
        case Icon::Mesh:
            p.Path({ p.At(0, -7.2f), p.At(6.4f, -3.6f), p.At(6.4f, 3.6f), p.At(0, 7.2f), p.At(-6.4f, 3.6f), p.At(-6.4f, -3.6f) }, true);
            p.Path({ p.At(-6.4f, -3.6f), p.At(0, 0), p.At(6.4f, -3.6f) });
            p.Path({ p.At(0, 0), p.At(0, 7.2f) });
            break;
        case Icon::Object:
            p.Fill(-7, -6, 7, -2.6f, 0.6f);
            p.Shape({ p.At(-6, -1.4f), p.At(6, -1.4f), p.At(6, 6.4f), p.At(-6, 6.4f) });
            p.Fill(-2, 0.6f, 2, 2.4f, 0, ink);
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
            const ImVec2 a = p.On(-7, -6.4f), b = p.On(7, 3.4f);
            p.Path({ a, ImVec2(b.x, a.y), b, ImVec2(p.At(-0.2f, 0).x, b.y), p.At(-3.8f, 6.8f), ImVec2(p.At(-3.8f, 0).x, b.y), ImVec2(a.x, b.y) }, true);
            p.Path({ p.On(-4.2f, -3.2f), p.On(4.2f, -3.2f) });
            p.Path({ p.On(-4.2f, 0.1f), p.On(1.4f, 0.1f) });
            break;
        }
        case Icon::Dismount:
        case Icon::Mount:
        {
            const ImVec2 a = p.On(-6.8f, -3.8f), b = p.On(3.8f, 6.8f);
            p.Path({ ImVec2(p.At(-1.4f, 0).x, a.y), a, ImVec2(a.x, b.y), b, ImVec2(b.x, p.At(0, 1.4f).y) });
            if (icon == Icon::Dismount)
                p.Pointer(p.At(-1.8f, 1.8f), p.At(7.2f, -7.2f), 4.2f, 2.7f);
            else
                p.Pointer(p.At(7.2f, -7.2f), p.At(-1.8f, 1.8f), 4.2f, 2.7f);
            break;
        }
        case Icon::Compact:
        case Icon::Expand:
            for (float m : { -1.0f, 1.0f })
            {
                const ImVec2 in = p.At(m * 1.2f, -m * 1.2f), out = p.At(m * 7.0f, -m * 7.0f);
                p.Pointer(icon == Icon::Compact ? out : in, icon == Icon::Compact ? in : out, 4.0f, 2.8f);
            }
            break;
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
            const ImVec2 a = p.On(-3.4f, -7), b = p.On(7, 3.4f);
            p.Path({ ImVec2(a.x, p.At(0, -5.0f).y), a, ImVec2(b.x, a.y), b, ImVec2(p.At(5.0f, 0).x, b.y) });
            p.Box(-7, -3.4f, 3.4f, 7, 1.0f);
            p.Dot(-1.8f, 1.8f, 2.2f);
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
            constexpr float heights[] = { 2.0f, 4.6f, 7.0f, 3.8f, 5.6f, 2.4f };
            const float step = (std::max)(ImFloor(2.5f * p.K + 0.25f), 2.0f), width = (std::max)(ImFloor(step * 0.6f + 0.1f), 1.0f);
            const float left = p.O.x - ImFloor((step * 5.0f + width) * 0.5f + 0.5f);
            for (int i = 0; i < 6; ++i)
            {
                const float r = p.Edge(heights[i]);
                dl->AddRectFilled(ImVec2(left + i * step, p.O.y - r), ImVec2(left + i * step + width, p.O.y + r), col);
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
            p.Fill(-6.4f, -5, 0, 5, 0, WithAlpha(col, 0.5f));
            p.Box(-7, -5.4f, 7, 5.4f, 0.8f);
            p.Path({ ImVec2(p.O.x + 0.5f, p.At(0, -7.6f).y), ImVec2(p.O.x + 0.5f, p.At(0, 7.6f).y) });
            break;
        case Icon::Component:
            p.Path({ p.At(-5.6f, 5.6f), p.At(1.2f, -1.2f) }, false, 3.2f * p.K);
            p.Dot(-5.6f, 5.6f, 1.6f);
            p.Arc(3, -3, 3.4f, 0.0f, 1.5f, 2.3f * p.K);
            break;
        case Icon::Physics:
            p.Shape({ p.At(-7, -1.6f), p.At(7, 6.8f), p.At(-7, 6.8f) });
            p.Dot(2.4f, -2.0f, 4.0f);
            break;
        case Icon::Data:
            dl->AddEllipseFilled(p.At(0, -4.6f), ImVec2(6 * p.K, 2.4f * p.K), col, 0.0f, 24);
            for (float y : { -1.6f, 1.6f, 4.8f })
            {
                dl->PathEllipticalArcTo(p.At(0, y), ImVec2(5.6f * p.K, 2.2f * p.K), 0.0f, 0.0f, IM_PI, 16);
                dl->PathStroke(col, ImDrawFlags_None, p.T);
            }
            for (float x : { -5.6f, 5.6f })
                p.Path({ p.At(x, -4.4f), p.At(x, 4.8f) });
            break;
        case Icon::Material:
            p.Dot(0, 0, 6.8f, Shade(col, -0.42f));
            p.Dot(-1.0f, -1.0f, 5.4f);
            p.Dot(-2.6f, -2.8f, 1.7f, Shade(col, 0.65f));
            break;
        case Icon::Script:
            for (float m : { -1.0f, 1.0f })
                p.Path({ p.At(m * 2.2f, -6.4f), p.At(m * 4.2f, -6.0f), p.At(m * 4.6f, -4.8f), p.At(m * 4.6f, -1.8f), p.At(m * 5.2f, -0.5f), p.At(m * 6.4f, 0),
                    p.At(m * 5.2f, 0.5f), p.At(m * 4.6f, 1.8f), p.At(m * 4.6f, 4.8f), p.At(m * 4.2f, 6.0f), p.At(m * 2.2f, 6.4f) });
            p.Fill(-2.4f, -1, -0.4f, 1);
            p.Fill(0.6f, -1, 2.6f, 1);
            break;
        case Icon::Info:
            p.Dot(0, 0, 7);
            p.Fill(-1, -4.4f, 1, -2.4f, 0, ink);
            p.Fill(-1, -1.2f, 1, 4.4f, 0, ink);
            break;
        case Icon::Warning:
            p.Shape({ p.At(0, -7), p.At(7.6f, 6.4f), p.At(-7.6f, 6.4f) });
            p.Fill(-1, -2.6f, 1, 2.0f, 0, ink);
            p.Fill(-1, 3.0f, 1, 5.0f, 0, ink);
            break;
        case Icon::Error:
            p.Dot(0, 0, 7);
            p.Fill(-1, -4.4f, 1, 1.2f, 0, ink);
            p.Fill(-1, 2.4f, 1, 4.4f, 0, ink);
            break;
        case Icon::WinMinimize:
            p.Path({ ImVec2(p.O.x - s * 0.5f, p.O.y + 0.5f), ImVec2(p.O.x + s * 0.5f, p.O.y + 0.5f) }, false, 1.0f);
            break;
        case Icon::WinMaximize:
            dl->AddRect(ImVec2(p.O.x - ImFloor(s * 0.5f), p.O.y - ImFloor(s * 0.5f)), ImVec2(p.O.x + ImFloor(s * 0.5f), p.O.y + ImFloor(s * 0.5f)), col, 1.0f, 0, 1.0f);
            break;
        case Icon::WinRestore:
        {
            const float e = ImFloor(s * 0.5f), o = (std::max)(ImFloor(s * 0.2f), 2.0f);
            dl->AddRect(ImVec2(p.O.x - e, p.O.y - e + o), ImVec2(p.O.x + e - o, p.O.y + e), col, 1.0f, 0, 1.0f);
            p.Path({ ImVec2(p.O.x - e + o + 0.5f, p.O.y - e + o), ImVec2(p.O.x - e + o + 0.5f, p.O.y - e + 0.5f), ImVec2(p.O.x + e - 0.5f, p.O.y - e + 0.5f),
                ImVec2(p.O.x + e - 0.5f, p.O.y + e - o - 0.5f), ImVec2(p.O.x + e - o, p.O.y + e - o - 0.5f) }, false, 1.0f);
            break;
        }
        case Icon::WinClose:
            p.Path({ p.At(-7.4f, -7.4f), p.At(7.4f, 7.4f) }, false, 1.1f);
            p.Path({ p.At(7.4f, -7.4f), p.At(-7.4f, 7.4f) }, false, 1.1f);
            break;
        case Icon::Image:
            p.Box(-7, -6, 7, 6, 0.8f);
            p.Dot(3.4f, -2.6f, 1.5f);
            p.Shape({ p.At(-5.4f, 4.4f), p.At(-1.8f, -1.6f), p.At(1, 2.4f), p.At(2.8f, 0.4f), p.At(5.4f, 4.4f) });
            break;
        case Icon::Trash:
            p.Fill(-6.6f, -5.2f, 6.6f, -3.6f);
            p.Fill(-2.4f, -7, 2.4f, -5);
            p.Shape({ p.At(-5.2f, -2.4f), p.At(5.2f, -2.4f), p.At(4.4f, 7), p.At(-4.4f, 7) });
            for (float x : { -1.7f, 1.7f })
            {
                const float mid = p.O.x + p.Mid(x), half = (std::max)(0.5f, ImFloor(0.6f * p.K + 0.5f) * 0.5f);
                dl->AddRectFilled(ImVec2(mid - half, p.O.y + p.Edge(-0.6f)), ImVec2(mid + half, p.O.y + p.Edge(5.4f)), ink);
            }
            break;
        case Icon::Cards:
            for (float y : { -5.0f, 0.0f, 5.0f })
            {
                const float half = (std::max)(1.5f, ImFloor(3.4f * p.K) * 0.5f);
                const float mid = p.O.y + ImFloor(y * p.K + 0.5f);
                dl->AddRectFilled(ImVec2(p.O.x + p.Edge(-7), mid - ImFloor(half)), ImVec2(p.O.x + p.Edge(7), mid - ImFloor(half) + half * 2.0f), col, 0.8f * p.K);
            }
            break;
        case Icon::Tag:
        {
            const ImVec2 a = p.On(-7, -4.6f), b = p.On(2.6f, 4.6f);
            p.Path({ a, ImVec2(b.x, a.y), ImVec2(p.At(7.2f, 0).x, p.O.y), b, ImVec2(a.x, b.y) }, true);
            p.Dot(-3.6f, 0, 1.4f);
            break;
        }
        case Icon::File:
        {
            const ImVec2 a = p.On(-5, -7), b = p.On(5, 7);
            const float fold = ImFloor(3.6f * p.K + 0.5f);
            p.Path({ a, ImVec2(b.x - fold, a.y), ImVec2(b.x, a.y + fold), b, ImVec2(a.x, b.y) }, true);
            p.Path({ ImVec2(b.x - fold, a.y), ImVec2(b.x - fold, a.y + fold), ImVec2(b.x, a.y + fold) });
            break;
        }
        case Icon::Filter:
            p.Shape({ p.At(-7, -6.4f), p.At(7, -6.4f), p.At(7, -4.8f), p.At(1.7f, 0.8f), p.At(1.7f, 5), p.At(-1.7f, 7), p.At(-1.7f, 0.8f), p.At(-7, -4.8f) });
            break;
        case Icon::Sort:
        {
            const float x = p.Mid(3.4f);
            p.Pointer(ImVec2(p.O.x - x, p.At(0, -6.8f).y), ImVec2(p.O.x - x, p.At(0, 7).y), 3.6f, 2.8f);
            p.Pointer(ImVec2(p.O.x + x, p.At(0, 6.8f).y), ImVec2(p.O.x + x, p.At(0, -7).y), 3.6f, 2.8f);
            break;
        }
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
            const float width = (std::max)(1.5f, 1.6f * p.K);
            p.Fill(-6, -0.6f, 6, 7, 1.0f);
            dl->PathLineTo(p.At(-3.4f, open ? -2.6f : 0));
            dl->PathArcTo(p.At(0, -3.4f), 3.4f * p.K, IM_PI, IM_PI * 2.0f, 16);
            dl->PathLineTo(p.At(3.4f, 0));
            dl->PathStroke(col, ImDrawFlags_None, width);
            p.Fill(-1, 1.6f, 1, 4.6f, 0.4f, ink);
            break;
        }
        case Icon::Clock:
            p.Ring(0, 0, 6.8f);
            p.Path({ p.At(0, -4.6f), p.At(0, 0.3f), p.At(3.2f, 2.2f) }, false, (std::max)(1.4f, p.K * 1.4f));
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
            p.Shape({ p.At(0, -7), p.At(7.2f, -3.4f), p.At(0, 0.2f), p.At(-7.2f, -3.4f) });
            p.Path({ p.At(-7, 0.4f), p.At(0, 3.8f), p.At(7, 0.4f) });
            p.Path({ p.At(-7, 3.6f), p.At(0, 7.0f), p.At(7, 3.6f) });
            break;
        case Icon::PlayWindow:
            p.Box(-7.4f, -6.4f, 7.4f, 6.4f, 1.2f);
            p.Fill(-7.4f, -6.4f, 7.4f, -3.4f);
            p.Shape({ p.At(-2.2f, -1.8f), p.At(3.4f, 1.4f), p.At(-2.2f, 4.6f) });
            break;
        case Icon::Settings:
            for (int i = 0; i < 8; ++i)
            {
                const float a = i * IM_PI * 0.25f, x = cosf(a), y = sinf(a);
                p.Path({ p.At(x * 4.6f, y * 4.6f), p.At(x * 7.5f, y * 7.5f) }, false, 2.5f * p.K);
            }
            p.Ring(0, 0, 4.0f, 2.8f * p.K);
            break;
        case Icon::Code:
            for (float m : { -1.0f, 1.0f })
                p.Path({ p.At(m * 3.6f, -4.4f), p.At(m * 7.0f, 0), p.At(m * 3.6f, 4.4f) }, false, (std::max)(1.4f, p.K * 1.4f));
            p.Path({ p.At(1.4f, -6.2f), p.At(-1.4f, 6.2f) });
            break;
        case Icon::Save:
        {
            const ImVec2 a = p.On(-6.8f, -6.8f), b = p.On(6.8f, 6.8f);
            const float cut = 3.0f * p.K;
            p.Path({ a, ImVec2(b.x - cut, a.y), ImVec2(b.x, a.y + cut), b, ImVec2(a.x, b.y) }, true);
            p.Fill(-3.6f, -6.8f, 2.6f, -2.6f);
            p.Fill(-4.4f, 1.2f, 4.4f, 6.8f);
            break;
        }
        case Icon::Copy:
        case Icon::Duplicate:
        {
            const ImVec2 a = p.On(-6.4f, -7), b = p.On(2.6f, 3.4f);
            p.Path({ ImVec2(p.At(-3.8f, 0).x, b.y), ImVec2(a.x, b.y), a, ImVec2(b.x, a.y), ImVec2(b.x, p.At(0, -4.6f).y) });
            p.Fill(-2.6f, -3.4f, 6.6f, 7, 0.6f);
            if (icon == Icon::Duplicate)
            {
                const float x = p.O.x + p.Edge(2.0f), y = p.O.y + p.Edge(2.0f), arm = ImFloor(2.8f * p.K + 0.5f), half = even.T * 0.5f;
                dl->AddRectFilled(ImVec2(x - arm, y - half), ImVec2(x + arm, y + half), ink);
                dl->AddRectFilled(ImVec2(x - half, y - arm), ImVec2(x + half, y + arm), ink);
            }
            break;
        }
        case Icon::Paste:
            p.Box(-5.6f, -5.6f, 5.6f, 7, 0.6f);
            p.Fill(-3, -7.2f, 3, -3.6f, 0.6f);
            p.Path({ p.On(-2.8f, 0.1f), p.On(2.8f, 0.1f) });
            p.Path({ p.On(-2.8f, 3.4f), p.On(2.8f, 3.4f) });
            break;
        case Icon::Keyboard:
            p.Box(-7.4f, -4.8f, 7.4f, 4.8f, 1.0f);
            for (float x : { -4.6f, -1.6f, 1.6f, 4.6f })
                p.Fill(x - 0.8f, -2.6f, x + 0.8f, -0.8f);
            p.Fill(-4, 1.2f, 4, 2.6f);
            break;
        case Icon::Graph:
            p.Box(-7.4f, -2.4f, -2.6f, 2.4f, 1.6f);
            p.Box(2.6f, -7, 7.4f, -2.2f, 1.6f);
            p.Box(2.6f, 2.2f, 7.4f, 7, 1.6f);
            p.Path({ p.At(-2.6f, 0), p.At(0, 0), p.At(0, -4.6f), p.At(2.6f, -4.6f) });
            p.Path({ p.At(0, 0), p.At(0, 4.6f), p.At(2.6f, 4.6f) });
            break;
        case Icon::StepAsset:
            p.Box(-7.2f, -4.6f, 7.2f, 4.6f, 2.4f);
            p.Shape({ p.At(-2.0f, -2.6f), p.At(2.8f, 0), p.At(-2.0f, 2.6f) });
            break;
        case Icon::Bookmark:
            p.Shape({ p.At(-4.8f, -7), p.At(4.8f, -7), p.At(4.8f, 3.0f), p.At(-4.8f, 3.0f) });
            p.Shape({ p.At(-4.8f, 2.6f), p.At(0, 2.6f), p.At(-4.8f, 7) });
            p.Shape({ p.At(0, 2.6f), p.At(4.8f, 2.6f), p.At(4.8f, 7) });
            break;
        case Icon::Sequence:
            for (float y : { -5.0f, 0.0f, 5.0f })
            {
                p.Dot(-5.4f, y, 1.5f);
                p.Path({ p.On(-1.8f, y), p.On(6.8f, y) });
            }
            break;
        case Icon::Selector:
            p.Path({ p.At(-6.8f, 0), p.At(-1.6f, 0), p.At(2.0f, -4.8f), p.At(6.8f, -4.8f) });
            p.Path({ p.At(1.6f, 4.8f), p.At(6.8f, 4.8f) }, false, 1.0f);
            p.Dot(-6.0f, 0, 1.8f);
            p.Shape({ p.At(4.4f, -7.4f), p.At(7.6f, -4.8f), p.At(4.4f, -2.2f) });
            break;
        case Icon::Pick:
            p.Box(-6.6f, -6.6f, 6.6f, 6.6f, 2.0f);
            p.Dot(-3, -3, 1.5f);
            p.Dot(0, 0, 1.5f);
            p.Dot(3, 3, 1.5f);
            break;
        case Icon::Parallel:
            for (float y : { -4.8f, 0.0f, 4.8f })
            {
                p.Path({ p.On(-6.8f, y), p.On(4.4f, y) });
                p.Shape({ p.At(3.8f, y - 2.0f), p.At(7.4f, y), p.At(3.8f, y + 2.0f) });
            }
            break;
        case Icon::Repeat:
            p.Arc(0, 0, 5.8f, -0.15f, 1.35f);
            p.Shape({ p.At(1.8f, -8.0f), p.At(6.0f, -4.6f), p.At(1.2f, -2.4f) });
            break;
        case Icon::Join:
            p.Path({ p.At(-7, -5), p.At(-1.4f, -5), p.At(-1.4f, 5), p.At(-7, 5) });
            p.Path({ p.At(-1.4f, 0), p.At(4.4f, 0) });
            p.Shape({ p.At(3.8f, -2.4f), p.At(7.6f, 0), p.At(3.8f, 2.4f) });
            break;
        case Icon::Subpage:
            p.Path({ p.On(4.6f, -6.6f), p.On(-6.6f, -6.6f), p.On(-6.6f, 4.6f) });
            p.Box(-3.6f, -3.6f, 7, 7, 1.0f);
            p.Shape({ p.At(0.2f, -0.6f), p.At(4.2f, 1.7f), p.At(0.2f, 4.0f) });
            break;
        case Icon::Signal:
            p.Shape({ p.At(1.8f, -7.4f), p.At(-5.0f, 1.2f), p.At(-0.2f, 1.2f) });
            p.Shape({ p.At(-1.8f, 7.4f), p.At(5.0f, -1.2f), p.At(0.2f, -1.2f) });
            break;
        case Icon::PointLight:
            p.Dot(0, -2.4f, 5.0f);
            p.Shape({ p.At(-2.6f, 1.0f), p.At(2.6f, 1.0f), p.At(2.0f, 3.8f), p.At(-2.0f, 3.8f) });
            p.Fill(-2.2f, 4.8f, 2.2f, 5.9f);
            p.Fill(-1.2f, 6.8f, 1.2f, 7.8f);
            break;
        case Icon::SpotLight:
            p.Shape({ p.At(-1.8f, -7.4f), p.At(1.8f, -7.4f), p.At(4.0f, -1.8f), p.At(-4.0f, -1.8f) });
            p.Path({ p.At(-3.8f, 0.4f), p.At(-7.0f, 7.0f) });
            p.Path({ p.On(0, 0.4f), p.On(0, 7.0f) });
            p.Path({ p.At(3.8f, 0.4f), p.At(7.0f, 7.0f) });
            break;
        case Icon::DirectionalLight:
            p.Dot(-3.6f, -3.6f, 3.6f);
            p.Path({ p.At(1.8f, -4.4f), p.At(7.2f, 1.0f) });
            p.Path({ p.At(0.8f, 0.8f), p.At(7.0f, 7.0f) });
            p.Path({ p.At(-4.4f, 1.8f), p.At(1.0f, 7.2f) });
            break;
        case Icon::Submesh:
            p.Path({ p.At(0, -6.6f), p.At(7.2f, 5.8f), p.At(-7.2f, 5.8f) }, true);
            p.Shape({ p.At(-3.6f, -0.4f), p.At(3.6f, -0.4f), p.At(0, 5.8f) });
            break;
        case Icon::UIDocument:
            p.Box(-7, -5.6f, 7, 5.6f, 1.4f);
            p.Fill(-4.6f, -3.4f, 0.6f, -1.6f);
            p.Fill(-4.6f, 0.4f, -1.2f, 3.4f, 0.6f);
            p.Fill(1.2f, 0.4f, 4.8f, 3.4f, 0.6f);
            break;
        case Icon::UITheme:
            p.Ring(0, 0, 6.4f);
            p.Dot(-2.8f, -2.2f, 1.5f);
            p.Dot(1.6f, -3.2f, 1.5f);
            p.Dot(-2.8f, 2.4f, 1.5f);
            p.Dot(3.0f, 2.2f, 2.4f);
            break;
        case Icon::Font:
            p.Path({ p.At(-6.6f, 6.0f), p.At(-1.6f, -6.4f), p.At(3.4f, 6.0f) });
            p.Path({ p.On(-4.8f, 2.0f), p.On(1.6f, 2.0f) });
            p.Ring(5.0f, 3.8f, 2.0f);
            break;
        case Icon::UICanvas:
            p.Box(-6.6f, -6.6f, 6.6f, 6.6f, 1.0f);
            p.Fill(-4.4f, -4.4f, -0.4f, -1.4f);
            p.Fill(1.2f, 1.6f, 4.4f, 4.4f);
            break;
        case Icon::UIRow:
            p.Box(-7.2f, -4.6f, -3.0f, 4.6f, 0.8f);
            p.Box(-1.6f, -4.6f, 1.6f, 4.6f, 0.8f);
            p.Box(3.0f, -4.6f, 7.2f, 4.6f, 0.8f);
            break;
        case Icon::UIColumn:
            p.Box(-4.6f, -7.2f, 4.6f, -3.0f, 0.8f);
            p.Box(-4.6f, -1.6f, 4.6f, 1.6f, 0.8f);
            p.Box(-4.6f, 3.0f, 4.6f, 7.2f, 0.8f);
            break;
        case Icon::UIGrid:
            for (float x : { -6.6f, 1.2f })
                for (float y : { -6.6f, 1.2f })
                    p.Box(x, y, x + 5.4f, y + 5.4f, 0.8f);
            break;
        case Icon::UIStack:
            p.Box(-6.6f, -6.6f, 3.0f, 3.0f, 1.0f);
            p.Fill(-2.4f, -2.4f, 6.8f, 6.8f, 1.0f);
            break;
        case Icon::UIScroll:
            p.Box(-6.6f, -6.6f, 2.8f, 6.6f, 1.0f);
            p.Path({ p.On(6.2f, -6.6f), p.On(6.2f, 6.6f) });
            p.Fill(4.8f, -4.6f, 7.6f, 1.0f, 1.2f);
            break;
        case Icon::UIList:
            for (float y : { -5.0f, 0.0f, 5.0f })
            {
                p.Fill(-7.0f, y - 1.4f, -4.0f, y + 1.4f, 0.6f);
                p.Path({ p.On(-1.8f, y), p.On(7.0f, y) });
            }
            break;
        case Icon::UIText:
            p.Fill(-6.0f, -6.4f, 6.0f, -4.2f);
            p.Fill(-1.2f, -4.4f, 1.2f, 6.6f);
            break;
        case Icon::UIButton:
            p.Box(-7.2f, -4.2f, 7.2f, 4.2f, 2.6f);
            p.Path({ p.On(-3.4f, 0), p.On(3.4f, 0) });
            break;
        case Icon::UIProgress:
            p.Box(-7.2f, -2.8f, 7.2f, 2.8f, 1.4f);
            p.Fill(-5.4f, -1.0f, 1.0f, 1.2f, 0.6f);
            break;
        case Icon::UISlider:
            p.Path({ p.On(-7.2f, 0), p.On(7.2f, 0) });
            p.Dot(1.8f, 0, 3.4f);
            break;
        case Icon::UIToggle:
            p.Box(-7.2f, -4.0f, 7.2f, 4.0f, 4.0f);
            p.Dot(3.2f, 0, 2.4f);
            break;
        case Icon::UIInput:
            p.Box(-7.2f, -4.4f, 7.2f, 4.4f, 1.0f);
            p.Path({ p.On(-4.0f, -2.2f), p.On(-4.0f, 2.4f) });
            break;
        case Icon::Fullscreen:
            for (float x : { -1.0f, 1.0f })
                for (float y : { -1.0f, 1.0f })
                    p.Path({ p.On(x * 6.6f, y * 2.4f), p.On(x * 6.6f, y * 6.6f), p.On(x * 2.4f, y * 6.6f) });
            break;
        case Icon::Unpin:
            p.Path({ p.On(-6.5f, 0.0f), p.On(-1.5f, 0.0f) });
            p.Path({ p.On(-1.5f, -5.0f), p.On(-1.5f, 5.0f) });
            p.Path({ p.On(-1.5f, -3.2f), p.On(5.5f, -3.2f) });
            p.Path({ p.On(-1.5f, 3.2f), p.On(5.5f, 3.2f) });
            p.Path({ p.On(5.5f, -4.6f), p.On(5.5f, 4.6f) });
            break;
        case Icon::FullscreenExit:
            for (float x : { -1.0f, 1.0f })
                for (float y : { -1.0f, 1.0f })
                    p.Path({ p.On(x * 2.4f, y * 6.6f), p.On(x * 2.4f, y * 2.4f), p.On(x * 6.6f, y * 2.4f) });
            break;
        }
    }
}
