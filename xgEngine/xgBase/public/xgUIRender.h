// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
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
        // A letter from a distance field: alpha 0.5 is its edge, Softness the texels the field spans.
        DistanceGlyph = 2,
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
    };
    static_assert(sizeof(UIPrimitive) == 80, "UIPrimitive must match game.ui.hlsl");

    // Local pixels to view pixels: x' = M[0] x + M[2] y + M[4], y' = M[1] x + M[3] y + M[5].
    struct UITransform
    {
        float M[6];
        float Opacity;
        float Reserved;
    };
    static_assert(sizeof(UITransform) == 32, "UITransform must match game.ui.hlsl");

    // Only what is inside a round-cornered box is shown, and inside the clip it lies in.
    struct UIClip
    {
        // View pixels to the pixels of Rect.
        float Inverse[6];
        uint32_t Parent;
        float Corner;
        float Rect[4];
    };
    static_assert(sizeof(UIClip) == 48, "UIClip must match game.ui.hlsl");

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
