// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cmath>
#include <cstdint>

// What the game's UI hands the renderer: flat data the GPU reads as it is (game.ui.hlsl mirrors the three records).
namespace xg
{
    enum class UIPrimitiveKind : uint32_t
    {
        // A box: fill, outline and round corners, with a texture times the fill when it has one.
        Shape = 0,
        // A letter: the fill where the texture's alpha is.
        Glyph = 1,
        // A letter from a distance field: alpha 0.5 is its edge, Softness how many pixels of its transform the
        // field spans, Corners[0] how many its edge is blurred over and Corners[1] how many it grows by.
        DistanceGlyph = 2,
        // The shadow of a box: Rect and Corners[0] are the shadow's, UV (position, size) and Corners[1] the box's, which stays
        // clear. Softness is the sigma of its blur, in the pixels of its transform.
        Shadow = 3,
        // What lies behind a box, blurred by Softness pixels of its transform.
        Backdrop = 4,
    };

    constexpr uint32_t UINoIndex = 0xFFFFFFFFu;

    struct UIPrimitive
    {
        // Position and size in the pixels of its transform.
        float Rect[4];
        // Start and end texture coordinates.
        float UV[4];
        // Top left, top right, bottom right, bottom left.
        float Corners[4];
        // sRGB, red in the low byte.
        uint32_t Fill;
        uint32_t Outline;
        float OutlineWidth;
        // Index into UIRenderList::Textures, UINoIndex for none.
        uint32_t Texture;
        uint32_t Transform;
        uint32_t Clip;
        UIPrimitiveKind Kind;
        float Softness;
        // The colour the fill ends with, and how it gets there: 0 = no gradient, 1 = along GradientX/Y (the part of the way
        // per pixel, from the middle), 2 = from the middle to the edges.
        uint32_t FillEnd;
        uint32_t Gradient;
        float GradientX;
        float GradientY;
    };
    static_assert(sizeof(UIPrimitive) == 96, "UIPrimitive must match game.ui.hlsl");

    // Local pixels to view pixels: x' = M[0] x + M[2] y + M[4], y' = M[1] x + M[3] y + M[5].
    struct UITransform
    {
        float M[6];
        float Opacity;
        float Reserved;
    };
    static_assert(sizeof(UITransform) == 32, "UITransform must match game.ui.hlsl");

    // Only what is inside a round-cornered box is shown, as much as its picture lets through, and inside the clip it lies in.
    struct UIClip
    {
        // View pixels to the pixels of Rect.
        float Inverse[6];
        uint32_t Parent;
        float Corner;
        float Rect[4];
        // The texture coordinates of its picture at the start and end of Rect; nothing shows outside the picture.
        float UV[4];
        // Index into UIRenderList::Textures, UINoIndex for none: its alpha is what shows.
        uint32_t Texture;
        // How many pixels of Rect the content takes to fade out at its edges.
        float Softness;
        uint32_t Reserved[2];
    };
    static_assert(sizeof(UIClip) == 80, "UIClip must match game.ui.hlsl");

    struct UIRenderList
    {
        // Set by the caller (sizeof(UIRenderList)).
        uint32_t Size;
        uint32_t PrimitiveCount;
        uint32_t TransformCount;
        uint32_t ClipCount;
        uint32_t TextureCount;
        uint32_t Reserved;
        const UIPrimitive* Primitives;
        const UITransform* Transforms;
        const UIClip* Clips;
        // Texture ids of the renderer (textures, UI textures, render textures).
        const uint64_t* Textures;
        // View pixels to clip space, row vectors: a flat view, or a surface somewhere in the world.
        float ToClip[16];
    };

    enum class UISurfaceFlags : uint32_t
    {
        None = 0,
        // Also shows from behind, mirrored.
        DoubleSided = 1u << 0,
        // Not hidden by what is in front of it.
        AlwaysOnTop = 1u << 1,
        // Drawn before the post effects: bloom, fog and tone mapping change it.
        AffectedByPost = 1u << 2,
        // Turns around its middle to the eye of each view.
        FaceCamera = 1u << 3,
    };

    // Where a flat list of UI is in the scene.
    struct UISurfacePlace
    {
        // Set by the caller (sizeof(UISurfacePlace)).
        uint32_t Size;
        UISurfaceFlags Flags;
        // Its size in pixels.
        float Width;
        float Height;
        // Pixels (x to the right, y down) to the world, row vectors.
        float ToWorld[16];
        // The layer of its actor, 0 to 31: cameras can leave layers out.
        uint32_t Layer;
        uint32_t Reserved[3];
    };
    static_assert(sizeof(UISurfacePlace) == 96);

    // The surface turned around its middle so its front looks at an eye, its size kept.
    inline void FaceEye(const UISurfacePlace& place, const float* eye, float* toWorld)
    {
        const float* m = place.ToWorld;
        const auto length = [](const float* v) { return std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]); };
        float middle[3];
        float ahead[3];
        for (int i = 0; i < 3; ++i)
        {
            middle[i] = m[12 + i] + m[i] * place.Width * 0.5f + m[4 + i] * place.Height * 0.5f;
            ahead[i] = middle[i] - eye[i];
        }
        const float away = length(ahead);
        for (int i = 0; i < 16; ++i)
            toWorld[i] = m[i];
        if (away < 1e-4f)
            return;
        for (float& value : ahead)
            value /= away;
        float right[3] = { ahead[2], 0.0f, -ahead[0] };
        const float across = length(right);
        if (across < 1e-4f)
            return;
        right[0] /= across;
        right[2] /= across;
        const float down[3] = { -(ahead[1] * right[2]), -(ahead[2] * right[0] - ahead[0] * right[2]), ahead[1] * right[0] };
        const float x = length(m);
        const float y = length(m + 4);
        for (int i = 0; i < 3; ++i)
        {
            toWorld[i] = right[i] * x;
            toWorld[4 + i] = down[i] * y;
            toWorld[8 + i] = ahead[i];
            toWorld[12 + i] = middle[i] - toWorld[i] * place.Width * 0.5f - toWorld[4 + i] * place.Height * 0.5f;
        }
    }

    struct RenderViewSize
    {
        uint64_t Id;
        uint32_t Flags;
        int32_t Width;
        int32_t Height;
        uint32_t Reserved;
    };
    static_assert(sizeof(RenderViewSize) == 24);
}
