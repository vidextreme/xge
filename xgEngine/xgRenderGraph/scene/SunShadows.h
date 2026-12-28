// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The sun's shadow maps: up to four cascades around a view's camera, square tiles of one depth texture per view. This file has
// what the CPU decides about them (what each covers, which parts have to be drawn again) and the textures themselves.
//
// The texels of a cascade lie on a grid fixed to the sun's axes: x along Right, y against Up. A tile wraps around, texel t of the
// grid is stored at t modulo its size, so when the camera moves only the strips that came into range are drawn.
#pragma once
#include <atomic>
#include <cstdint>
#include <map>
#include <vector>
#include "xgPointers.h"
#include "rhi/xgRHI.h"
#include "scene/GpuScene.h"
#include "scene/ShadowBlocks.h"

namespace xg::rg {

    inline constexpr uint32_t MaxSunCascades = 4;
    inline constexpr uint32_t DefaultSunCascades = 4;
    // The least a cascade takes of the distance all of them cover.
    inline constexpr float MinSunStep = 0.02f;
    // The texels a cascade covers beyond its sphere, for filtering and the offset along the normal.
    inline constexpr int32_t SunBorder = 5;
    // The same for a sun with a size, whose shadows are smoothed over up to 16 texels to every side, and how much farther towards
    // the sun its cascades keep the height of casters.
    inline constexpr int32_t SoftSunBorder = 20;
    inline constexpr float SoftSunReach = 100.0f;
    // The most parts of a cascade that are drawn again on their own because casters changed; more are merged.
    inline constexpr size_t MaxSunChanges = 8;

    // A part of a cascade in texels of its grid, X1 and Y1 outside.
    struct SunRect
    {
        int32_t X0 = 0;
        int32_t Y0 = 0;
        int32_t X1 = 0;
        int32_t Y1 = 0;
        bool Empty() const { return X0 >= X1 || Y0 >= Y1; }
        int64_t Area() const { return Empty() ? 0 : static_cast<int64_t>(X1 - X0) * (Y1 - Y0); }
        bool operator==(const SunRect&) const = default;
    };

    struct SunAxes
    {
        float Right[3] = {};
        float Up[3] = {};
        float Direction[3] = {};
        bool operator==(const SunAxes&) const = default;
    };

    // What a cascade's tile holds.
    struct SunCascade
    {
        bool Valid = false;
        float Texel = 0.0f;
        // The grid texel in the middle.
        int32_t X = 0;
        int32_t Y = 0;
        // How far along the sun's direction it was placed, and the depths 0 and 1 of the tile.
        float Placed = 0.0f;
        float DepthStart = 0.0f;
        float DepthRange = 1.0f;
        // The parts where casters changed since it was drawn.
        std::vector<SunRect> Changes;

        SunRect Covered(uint32_t size) const;
    };

    // A part of a tile to draw: where it is in the texture, and the viewport's corner that puts the cascade there.
    struct SunPiece
    {
        SunRect Part;
        int32_t X = 0;
        int32_t Y = 0;
        int32_t ViewportX = 0;
        int32_t ViewportY = 0;
    };

    // False for a direction without length.
    bool BuildSunAxes(const float direction[3], SunAxes& axes);

    // The ends of all cascades but the last as shares of the distance: halfway between evenly spread and growing by a constant
    // factor. The ones after them are 1.
    void BalancedSunSplits(uint32_t count, float splits[MaxSunCascades - 1]);
    // How far from the camera each cascade reaches. The splits are kept rising and MinSunStep apart; null or a first one of 0
    // uses the balanced ones.
    void SunCascadeEnds(uint32_t count, float distance, const float* splits, float ends[MaxSunCascades]);

    // The sphere around the eye that holds everything within reach, or a smaller one around only the part a perspective camera
    // sees (seen). tangentX and tangentY are those of its half angles.
    void SunSphere(const float eye[3], const float forward[3], float tangentX, float tangentY, float reach, bool seen, float center[3], float& radius);

    // Adds rect to rects, merging the two that waste the least once there are more than most.
    void AddSunRect(std::vector<SunRect>& rects, SunRect rect, size_t most = MaxSunChanges);

    // Moves the cascade to a sphere and adds the parts of it that have to be drawn: strips that came into range, changes, or all
    // of it when it held nothing for this sphere (or all is set). border: SunBorder or more; reach: metres of depth added towards the sun.
    void MoveSunCascade(SunCascade& cascade, const SunAxes& axes, const float center[3], float radius, uint32_t size, bool all, std::vector<SunRect>& parts,
        int32_t border = SunBorder, float reach = 0.0f);

    // Notes where a changed caster shows. False when that can't be told and all has to be drawn.
    bool NoteSunChange(SunCascade& cascade, const SunAxes& axes, uint32_t size, const CasterChange& change, size_t most = MaxSunChanges);

    // Cuts a part where the tile wraps around, up to four pieces. x and y: the tile's corner in the texture.
    void CutSunPart(const SunCascade& cascade, uint32_t size, const SunRect& part, int32_t x, int32_t y, std::vector<SunPiece>& pieces);

    // World to the cascade's clip space (row vectors, depth 0..1).
    void SunMatrix(const SunCascade& cascade, const SunAxes& axes, uint32_t size, float matrix[16]);
    // The same for culling the casters of one part: reaches far towards the sun, since a caster nearer to it than the tile is
    // flattened onto the tile's near side.
    void SunCullMatrix(const SunCascade& cascade, const SunAxes& axes, const SunRect& part, float matrix[16]);

    // One view's texture and what it holds. It is in ShaderRead between frames.
    struct SunView
    {
        rhi::TextureHandle Texture;
        uint32_t Width = 0;
        uint32_t Height = 0;
        uint64_t World = 0;
        bool SkipHidden = false;
        uint32_t Count = 0;
        uint32_t Size = 0;
        SunAxes Axes;
        SunCascade Cascades[MaxSunCascades];
        // The last plan had parts to draw; the pass that drew them sets Recorded (on any thread).
        bool Planned = false;
        std::atomic<bool> Recorded = false;
        uint64_t Unused = 0;
        bool Failed = false;
        ShadowBlocks Blocks;

        void Forget();
    };

    class SunShadows
    {
    public:
        explicit SunShadows(rhi::Device& device) : _device(device) {}
        ~SunShadows();
        SunShadows(const SunShadows&) = delete;
        SunShadows& operator=(const SunShadows&) = delete;

        // The view's texture for this frame (created: a new one, in no state yet). Null when it can't be created, which is tried
        // once per size (created then too).
        SunView* Acquire(uint64_t view, uint32_t width, uint32_t height, bool& created);
        // Notes a frame's changed casters in every view that shows the world, whether it is drawn this frame or not.
        void NoteChanges(uint64_t world, bool all, const std::vector<CasterChange>& changes);
        // Frees the textures of views that had no sun shadow for KeepFrames frames.
        void EndFrame();
        uint64_t Bytes() const;

        // XG_RENDER_SUN_SHADOWS_KEEP=0: every cascade is drawn again each frame.
        bool Keep = true;

        static constexpr uint64_t KeepFrames = 240;

    private:
        rhi::Device& _device;
        std::map<uint64_t, xgUniquePtr<SunView>> _views;
    };

}
