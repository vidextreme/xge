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
