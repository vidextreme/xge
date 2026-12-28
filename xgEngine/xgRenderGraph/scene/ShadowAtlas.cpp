// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/ShadowAtlas.h"
#include "scene/GpuCulling.h"
#include "xgMat4x4.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg::rg {

    namespace
    {
        // Every second bit of a Morton code.
        uint32_t EvenBits(uint32_t code)
        {
            uint32_t value = 0;
            for (uint32_t bit = 0; bit < 16; ++bit)
                value |= (code >> (bit * 2) & 1u) << bit;
            return value;
        }

        uint32_t MortonCode(uint32_t x, uint32_t y)
        {
            uint32_t code = 0;
            for (uint32_t bit = 0; bit < 16; ++bit)
                code |= (x >> bit & 1u) << (bit * 2) | (y >> bit & 1u) << (bit * 2 + 1);
            return code;
        }

        // Takes a tile's cells (of the smallest size, in Morton order) when all are free.
        bool TakePlace(std::vector<bool>& taken, uint32_t first, uint32_t size)
        {
            const uint32_t cells = (size / MinShadowTile) * (size / MinShadowTile);
            if (first % cells != 0 || first + cells > taken.size())
                return false;
            const auto from = taken.begin() + first;
            if (std::find(from, from + cells, true) != from + cells)
                return false;
            std::fill(from, from + cells, true);
            return true;
        }

        // Places the tiles of order; those that stay where they are first, when keep.
        bool PlaceTiles(uint32_t atlas, std::vector<ShadowTile>& tiles, const std::vector<uint32_t>& order, bool keep)
        {
            const uint32_t edge = atlas / MinShadowTile;
            std::vector<bool> taken(static_cast<size_t>(edge) * edge);
            std::vector<uint32_t> moving;
            for (const uint32_t index : order)
            {
                const ShadowTile& tile = tiles[index];
                if (!keep || tile.HeldSize != tile.Size || tile.X + tile.Size > atlas || tile.Y + tile.Size > atlas
                    || !TakePlace(taken, MortonCode(tile.X / MinShadowTile, tile.Y / MinShadowTile), tile.Size))
                    moving.push_back(index);
            }
            for (const uint32_t index : moving)
            {
                ShadowTile& tile = tiles[index];
                const uint32_t cells = (tile.Size / MinShadowTile) * (tile.Size / MinShadowTile);
                uint32_t first = 0;
                while (first < taken.size() && !TakePlace(taken, first, tile.Size))
                    first += cells;
                if (first >= taken.size())
                    return false;
                tile.X = EvenBits(first) * MinShadowTile;
                tile.Y = EvenBits(first >> 1) * MinShadowTile;
            }
            return true;
        }

        Vec3 FaceAxis(uint32_t face)
        {
            const float sign = face % 2 == 0 ? 1.0f : -1.0f;
            return Vec3(face / 2 == 0 ? sign : 0.0f, face / 2 == 1 ? sign : 0.0f, face / 2 == 2 ? sign : 0.0f);
        }

        // The cosine of the angle between a unit direction and the nearest direction inside a face.
        float NearestInFace(const Vec3& direction, uint32_t face)
        {
            const float d[3] = { direction.x, direction.y, direction.z };
            const uint32_t axis = face / 2;
            const float along = face % 2 == 0 ? d[axis] : -d[axis];
            const float sides[2] = { d[(axis + 1) % 3], d[(axis + 2) % 3] };
            if (along >= std::fabs(sides[0]) && along >= std::fabs(sides[1]))
                return 1.0f;
            float nearest = -1.0f;
            for (uint32_t side = 0; side < 2; ++side)
                for (const float sign : { 1.0f, -1.0f })
                {
                    const float edge = (along + sides[side] * sign) * 0.70710678f;
                    const float across = sides[1 - side];
                    if (edge > 0.0f && std::fabs(across) <= edge * 0.70710678f)
                        nearest = (std::max)(nearest, std::sqrt(edge * edge + across * across));
                    nearest = (std::max)(nearest, (along + sides[side] * sign + std::fabs(across)) * 0.57735027f);
                }
            return nearest;
        }

        // The distance from the light at which its shadows start.
        float ShadowStart(const SceneLight& light)
        {
            return (std::min)((std::max)(0.05f, light.Range * 0.001f), light.Range * 0.5f);
        }

        // A square view along direction that covers tangent to every side, and the tile's border around it.
        bool BuildShadowView(const SceneLight& light, const Vec3& direction, const Vec3& up, float tangent, uint32_t size, float matrix[16], float& offset, uint32_t border)
        {
            if (light.Range <= 0.0f || size <= border * 2)
                return false;
            const Vec3 eye(light.Position[0], light.Position[1], light.Position[2]);
            const float covered = tangent * static_cast<float>(size) / static_cast<float>(size - border * 2);
            const Vec3 target(eye.x + direction.x, eye.y + direction.y, eye.z + direction.z);
            const Mat4x4 viewProjection = Mat4x4::LookAtLH(eye, target, up) * Mat4x4::PerspectiveFovLH(2.0f * std::atan(covered), 1.0f, ShadowStart(light), light.Range);
            std::memcpy(matrix, &viewProjection, sizeof(float) * 16);
            offset = 2.0f * covered / static_cast<float>(size) * 1.5f;
            return true;
        }
    }

    bool CastsLightShadow(const SceneLight& light)
    {
        return (light.Type == LightType::Point || light.Type == LightType::Spot) && light.Direction[3] > 0.5f && light.Range > 0.0f;
    }

    ShadowProjectionKind ShadowProjectionOf(const SceneLight& light)
    {
        if (light.Type == LightType::Point && light.Direction[3] > 1.5f)
            return ShadowProjectionKind::Curved;
        return ShadowFacesOf(light) != 0 ? ShadowProjectionKind::Cube : ShadowProjectionKind::Flat;
    }

    uint32_t ShadowFacesOf(const SceneLight& light)
    {
        if (light.Type == LightType::Point)
            return (1u << ShadowCubeFaces) - 1;
        if (light.SpotCosOuter >= MinSpotShadowCosine)
            return 0;
        constexpr float Margin = 0.1f;
        const float reach = std::cos((std::min)(std::acos((std::max)(light.SpotCosOuter, -1.0f)) + Margin, 3.1415927f));
        const Vec3 direction(light.Direction[0], light.Direction[1], light.Direction[2]);
        uint32_t faces = 0;
        for (uint32_t face = 0; face < ShadowCubeFaces; ++face)
            faces |= NearestInFace(direction, face) >= reach ? 1u << face : 0u;
        return faces;
    }

    void LightBounds(const SceneLight& light, float center[3], float& radius)
    {
        float along = 0.0f;
        radius = light.Range;
        if (light.Type == LightType::Spot && light.SpotCosOuter > 0.0f)
        {
            const float cosine = (std::min)(light.SpotCosOuter, 1.0f);
            const bool narrow = cosine * cosine > 0.5f;
            along = narrow ? light.Range / (2.0f * cosine) : light.Range * cosine;
            radius = narrow ? along : light.Range * std::sqrt(1.0f - cosine * cosine);
        }
        for (int c = 0; c < 3; ++c)
            center[c] = light.Position[c] + light.Direction[c] * along;
    }

    float PixelsOnScreen(const RenderViewCamera& camera, float orthographicSize, const float* viewProjection, uint32_t height, const float center[3],
        float radius)
    {
        float planes[6][4];
        BuildCullPlanes(viewProjection, planes);
        for (const float* plane : planes)
        {
            const float length = std::sqrt(plane[0] * plane[0] + plane[1] * plane[1] + plane[2] * plane[2]);
            if (plane[0] * center[0] + plane[1] * center[1] + plane[2] * center[2] + plane[3] < -radius * length)
                return 0.0f;
        }
        const float pixels = static_cast<float>(height);
        if (orthographicSize > 0.0f)
            return radius / orthographicSize * pixels;
        const float away[3] = { center[0] - camera.Eye.x, center[1] - camera.Eye.y, center[2] - camera.Eye.z };
        const float outside = away[0] * away[0] + away[1] * away[1] + away[2] * away[2] - radius * radius;
        const float tangent = std::tan((camera.FovY > 0.0f ? camera.FovY : 1.0471976f) * 0.5f);
        const float reach = std::sqrt((std::max)(outside, 0.0f)) * tangent;
        return reach > radius * 1e-3f ? radius / reach * pixels : pixels * 1e3f;
    }

    uint32_t ShadowTileSize(float pixels, uint32_t previous)
    {
        if (previous != 0 && pixels <= static_cast<float>(previous) * 1.15f && pixels > static_cast<float>(previous) * 0.425f)
            return previous;
        uint32_t size = MinShadowTile;
        while (size < MaxShadowTile && static_cast<float>(size) < pixels)
            size *= 2;
        return size;
    }

    void PlaceShadowTiles(uint32_t atlas, std::vector<ShadowTile>& tiles)
    {
        const uint64_t room = static_cast<uint64_t>(atlas) * atlas;
        uint64_t used = 0;
        for (ShadowTile& tile : tiles)
        {
            tile.Size = (std::min)(tile.Size, atlas);
            used += static_cast<uint64_t>(tile.Size) * tile.Size;
        }
        while (used > room)
        {
            size_t largest = 0;
            for (size_t i = 0; i < tiles.size(); ++i)
                if (tiles[i].Size >= tiles[largest].Size)
                    largest = i;
            const uint32_t size = tiles[largest].Size;
            const uint32_t group = tiles[largest].Group;
            const uint32_t smaller = size > MinShadowTile ? size / 2 : 0;
            for (size_t i = largest + 1; i-- > 0 && (i == largest || (group != 0 && tiles[i].Group == group));)
            {
                used -= static_cast<uint64_t>(size) * size - static_cast<uint64_t>(smaller) * smaller;
                tiles[i].Size = smaller;
            }
        }
        std::vector<uint32_t> order;
        for (uint32_t i = 0; i < tiles.size(); ++i)
            if (tiles[i].Size != 0)
                order.push_back(i);
        std::stable_sort(order.begin(), order.end(), [&](uint32_t a, uint32_t b) { return tiles[a].Size > tiles[b].Size; });
        if (!PlaceTiles(atlas, tiles, order, true))
            PlaceTiles(atlas, tiles, order, false);
    }

    bool TouchesShadow(const float planes[6][4], bool skipHidden, const CasterChange& change)
    {
        if (skipHidden ? change.Hidden && !change.OnlyHides : change.OnlyHides)
            return false;
        if (change.Unbounded)
            return true;
        for (int p = 0; p < 6; ++p)
        {
            const float* plane = planes[p];
            float reach = plane[3];
            float size = std::fabs(plane[3]);
            for (int axis = 0; axis < 3; ++axis)
            {
                const float along = plane[axis] * (plane[axis] >= 0.0f ? change.Max[axis] : change.Min[axis]);
                reach += along;
                size += std::fabs(along);
            }
            if (reach < size * -1e-5f)
                return false;
        }
        return true;
    }

    bool BuildSpotShadow(const SceneLight& light, uint32_t size, float matrix[16], float& offset, uint32_t border)
    {
        const Vec3 direction(light.Direction[0], light.Direction[1], light.Direction[2]);
        const float length = direction.x * direction.x + direction.y * direction.y + direction.z * direction.z;
        if (!(length > 0.5f) || light.SpotCosOuter <= 0.0f)
            return false;
        const float cosine = (std::min)(light.SpotCosOuter, 0.99999f);
        const Vec3 up = std::fabs(direction.y) > 0.99f ? Vec3(0.0f, 0.0f, 1.0f) : Vec3(0.0f, 1.0f, 0.0f);
        return BuildShadowView(light, direction, up, std::sqrt(1.0f - cosine * cosine) / cosine, size, matrix, offset, border);
    }

    bool BuildCubeShadow(const SceneLight& light, uint32_t face, uint32_t size, float matrix[16], float& offset, uint32_t border)
    {
        const Vec3 up = face / 2 == 1 ? Vec3(0.0f, 0.0f, 1.0f) : Vec3(0.0f, 1.0f, 0.0f);
        return face < ShadowCubeFaces && BuildShadowView(light, FaceAxis(face), up, 1.0f, size, matrix, offset, border);
    }

    bool BuildCurvedShadow(const SceneLight& light, uint32_t half, uint32_t size, float matrix[16], float& offset, uint32_t border)
    {
        if (half >= ShadowCurvedHalves || light.Range <= 0.0f || size <= border * 2)
            return false;
        const float share = static_cast<float>(size - border * 2) / static_cast<float>(size);
        const Vec3 eye(light.Position[0], light.Position[1], light.Position[2]);
        const Mat4x4 view = Mat4x4::LookAtLH(eye, Vec3(eye.x, eye.y + (half == 0 ? 1.0f : -1.0f), eye.z), Vec3(0.0f, 0.0f, 1.0f));
        std::memcpy(matrix, &view, sizeof(float) * 16);
        for (int row = 0; row < 4; ++row)
        {
            for (int column = 0; column < 3; ++column)
                matrix[row * 4 + column] /= light.Range;
            matrix[row * 4 + 3] = 0.0f;
        }
        matrix[3] = ShadowStart(light) / light.Range;
        matrix[15] = -share;
        offset = 4.0f / (share * static_cast<float>(size)) * 1.5f;
        return true;
    }

    uint32_t SoftShadowReach(uint32_t size)
    {
        return std::clamp(size / 64, 4u, 16u);
    }

    void SoftenLightShadow(const SceneLight& light, ShadowProjectionKind kind, uint32_t size, float offset, float soft[4])
    {
        const float texel = offset / 1.5f;
        const float start = ShadowStart(light);
        const bool curved = kind == ShadowProjectionKind::Curved;
        const float change = curved ? 0.0f : start * light.Range / (light.Range - start);
        soft[0] = light.Position[3] / (texel * (curved ? light.Range : change));
        soft[1] = static_cast<float>(SoftShadowReach(size));
        soft[2] = curved ? start / light.Range : 0.0f;
        soft[3] = change;
    }

    ShadowAtlas::~ShadowAtlas()
    {
        Blocks.Release(_device);
        if (_texture)
            _device.DestroyTexture(_texture);
    }

    std::map<uint64_t, HeldTile> ShadowAtlas::TakeHeld()
    {
        std::map<uint64_t, HeldTile> held = std::move(_held);
        _held.clear();
        if (!Recorded.exchange(false))
            std::erase_if(held, [](const auto& entry) { return entry.second.Fresh; });
        return held;
    }

    rhi::TextureHandle ShadowAtlas::Acquire(bool& created)
    {
        created = false;
        _unused = 0;
        if (_texture || _failed)
            return _texture;
        rhi::TextureDesc desc;
        desc.Width = _size;
        desc.Height = _size;
        desc.Format = rhi::Format::D32Float;
        desc.Usage = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
        desc.DebugName = "Light Shadows";
        _texture = _device.CreateTexture(desc);
        _failed = !_texture;
        created = true;
        return _texture;
    }

    void ShadowAtlas::EndFrame()
    {
        Blocks.EndFrame(_device);
        if (!_texture || ++_unused <= KeepFrames)
            return;
        _device.DestroyTexture(_texture);
        _texture = {};
        Blocks.Release(_device);
        LastSizes.clear();
        _held.clear();
    }

}
