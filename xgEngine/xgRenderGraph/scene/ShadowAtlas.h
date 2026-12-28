// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The shadow maps of point and spot lights: square tiles of one large depth texture. This file has what the CPU decides
// about them (how large a light's tile is, where it lies, the light's view-projection, whether what it shows changed) and the
// texture itself.
#pragma once
#include <atomic>
#include <cstdint>
#include <map>
#include <string>
#include <vector>
#include "scene/ShadowBlocks.h"
#include "xgRenderer.h"
#include "rhi/xgRHI.h"
#include "scene/GpuScene.h"
#include "xgShaderTypes.h"

namespace xg::rg {

    inline constexpr uint32_t MinShadowTile = 128;
    inline constexpr uint32_t MaxShadowTile = 1024;
    // The texels a tile covers beyond its light's cone on every side, so that filtering never reads a neighbour.
    inline constexpr uint32_t ShadowTileBorder = 3;
    // Spots with a wider cone (outer half-angle above 60 degrees) don't fit one flat view and take cube tiles.
    inline constexpr float MinSpotShadowCosine = 0.4999f;

    struct ShadowTile
    {
        // A power of two; 0 when the light gets no tile.
        uint32_t Size = 0;
        uint32_t X = 0;
        uint32_t Y = 0;
        // Tiles with the same group (not 0) are next to each other in the list and always get the same size.
        uint32_t Group = 0;
        // The size of the place (X, Y) it had last frame (0: none). A tile that still has that size stays there.
        uint32_t HeldSize = 0;
    };

    // The tiles of a point light or a wide spot look along the world axes, 90 degrees each: +X, -X, +Y, -Y, +Z, -Z.
    inline constexpr uint32_t ShadowCubeFaces = 6;

    // The two curved tiles of a point light (Dual Paraboloid) look along +Y and -Y, a half sphere each. They have twice the
    // edge of cube tiles, which gives a texel the same angle.
    inline constexpr uint32_t ShadowCurvedHalves = 2;
    inline constexpr uint32_t CurvedShadowScale = 2;

    enum class ShadowProjectionKind : uint8_t { Flat = 0, Cube, Curved };

    // The tiles a casting light takes: one flat view, cube tiles (ShadowFacesOf) or two curved ones.
    ShadowProjectionKind ShadowProjectionOf(const SceneLight& light);

    // True for a point or spot light that casts shadows (SceneLight::Direction[3]).
    bool CastsLightShadow(const SceneLight& light);

    // The cube tiles a light needs, one bit per face: all for a point light, those its cone touches for a wide spot, 0 for a
    // spot that fits one flat view (BuildSpotShadow).
    uint32_t ShadowFacesOf(const SceneLight& light);

    // The sphere around everything a point or spot light reaches.
    void LightBounds(const SceneLight& light, float center[3], float& radius);

    // How many pixels of a view (height pixels high, orthographicSize 0 for a perspective one) the sphere spans; 0 when it
    // is outside the view, a large number when the camera is in it.
    float PixelsOnScreen(const RenderViewCamera& camera, float orthographicSize, const float* viewProjection, uint32_t height, const float center[3],
        float radius);

    // The tile edge for a light that spans pixels, with some slack around the size it had (0: none yet).
    uint32_t ShadowTileSize(float pixels, uint32_t previous);

    // Halves the largest tiles (whole groups) until all fit into an atlas of that edge, then places them: tiles stay where they were
    // (HeldSize), the others take free places, and only when there are none for them is everything placed again. Tiles that don't
    // fit even at the smallest size, from the last one on, get size 0.
    void PlaceShadowTiles(uint32_t atlas, std::vector<ShadowTile>& tiles);

    // The view-projection of a spot light's tile (row vectors, depth 0..1), and how far a surface has to be moved along its
    // normal per metre from the light so that it doesn't shadow itself. False for a light without a direction or range.
    bool BuildSpotShadow(const SceneLight& light, uint32_t size, float matrix[16], float& offset, uint32_t border = ShadowTileBorder);
    // The same for one cube tile.
    bool BuildCubeShadow(const SceneLight& light, uint32_t face, uint32_t size, float matrix[16], float& offset, uint32_t border = ShadowTileBorder);
    // The same for one curved tile (half 0: up, 1: down); the matrix is the one shadow.common.hlsli reads.
    bool BuildCurvedShadow(const SceneLight& light, uint32_t half, uint32_t size, float matrix[16], float& offset, uint32_t border = ShadowTileBorder);

    // The most texels the shadow of a light with a size is smoothed over to every side of a tile that large; its border is
    // SoftShadowMargin more.
    uint32_t SoftShadowReach(uint32_t size);
    inline constexpr uint32_t SoftShadowMargin = 3;
    // LightShadowTile::Soft of a tile, from the offset its Build function gave. The light's Position[3] is its radius.
    void SoftenLightShadow(const SceneLight& light, ShadowProjectionKind kind, uint32_t size, float offset, float soft[4]);

    // Whether a changed caster can show in a tile with these planes (BuildCullPlanes), which leaves out the casters hidden in the
    // editor or doesn't.
    bool TouchesShadow(const float planes[6][4], bool skipHidden, const CasterChange& change);

    // What a tile of the atlas holds: the casters seen through Matrix, at Place.
    struct HeldTile
    {
        ShadowTile Place;
        float Matrix[16] = {};
        // Drawn by the pass that was added last; it only holds that once the pass was recorded (ShadowAtlas::Recorded).
        bool Fresh = false;
    };

    // The atlas texture, made when it is first needed and freed after KeepFrames frames without use, and the tile sizes of
    // the last frame, and what its tiles hold. It is in ShaderRead between frames.
    class ShadowAtlas
    {
    public:
        ShadowAtlas(rhi::Device& device, uint32_t size) : _device(device), _size(size) {}
        ~ShadowAtlas();
        ShadowAtlas(const ShadowAtlas&) = delete;
        ShadowAtlas& operator=(const ShadowAtlas&) = delete;

        // The texture for this frame (created: a new one, in no state yet); empty when it can't be created, which is tried
        // once (created then too).
        rhi::TextureHandle Acquire(bool& created);
        uint32_t Size() const { return _size; }
        uint64_t Bytes() const { return (_texture ? static_cast<uint64_t>(_size) * _size * sizeof(float) : 0) + Blocks.Bytes; }
        void EndFrame();

        // Only made while a light with a size casts through a flat view.
        ShadowBlocks Blocks;

        // By a key of the light, for ShadowTileSize.
        std::map<uint64_t, uint32_t> LastSizes;

        // By the tile's key. TakeHeld hands them out and leaves none, without those whose pass was never recorded; Hold sets
        // this frame's. The pass that draws the fresh ones sets Recorded (on any thread).
        std::map<uint64_t, HeldTile> TakeHeld();
        void Hold(std::map<uint64_t, HeldTile> tiles) { _held = std::move(tiles); }
        std::atomic<bool> Recorded = false;
        // XG_RENDER_LIGHT_SHADOWS_KEEP=0: every tile is drawn again each frame.
        bool Keep = true;

        static constexpr uint64_t KeepFrames = 240;

    private:
        rhi::Device& _device;
        uint32_t _size;
        rhi::TextureHandle _texture;
        std::map<uint64_t, HeldTile> _held;
        uint64_t _unused = 0;
        bool _failed = false;
    };

}
