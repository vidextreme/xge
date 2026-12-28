// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/SunShadows.h"
#include <algorithm>
#include <cmath>

namespace xg::rg {

    namespace
    {
        // How far towards the sun casters count, in depth ranges of the cascade.
        constexpr float CasterReach = 1000.0f;
        // How far a cascade's sphere may move along the sun's direction before all of it is drawn again, in radiuses.
        constexpr float DepthSlack = 0.5f;

        float Dot(const float a[3], const float b[3])
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        void Cross(const float a[3], const float b[3], float out[3])
        {
            out[0] = a[1] * b[2] - a[2] * b[1];
            out[1] = a[2] * b[0] - a[0] * b[2];
            out[2] = a[0] * b[1] - a[1] * b[0];
        }

        bool Normalize(float v[3])
        {
            const float length = std::sqrt(Dot(v, v));
            if (!(length > 1e-6f))
                return false;
            for (int c = 0; c < 3; ++c)
                v[c] /= length;
            return true;
        }

        int32_t GridTexel(double place, float texel)
        {
            return static_cast<int32_t>(std::floor(std::clamp(place / texel, -1e9, 1e9)));
        }

        SunRect Intersect(const SunRect& a, const SunRect& b)
        {
            return { (std::max)(a.X0, b.X0), (std::max)(a.Y0, b.Y0), (std::min)(a.X1, b.X1), (std::min)(a.Y1, b.Y1) };
        }

        SunRect Unite(const SunRect& a, const SunRect& b)
        {
            return { (std::min)(a.X0, b.X0), (std::min)(a.Y0, b.Y0), (std::max)(a.X1, b.X1), (std::max)(a.Y1, b.Y1) };
        }

        int32_t TileOf(int32_t texel, int32_t size)
        {
            return texel >= 0 ? texel / size : -((size - 1 - texel) / size);
        }

        void FillMatrix(const SunAxes& axes, const float scale[3], const float offset[3], float matrix[16])
        {
            for (int row = 0; row < 3; ++row)
            {
                matrix[row * 4] = axes.Right[row] * scale[0];
                matrix[row * 4 + 1] = axes.Up[row] * scale[1];
                matrix[row * 4 + 2] = axes.Direction[row] * scale[2];
                matrix[row * 4 + 3] = 0.0f;
            }
            for (int column = 0; column < 3; ++column)
                matrix[12 + column] = offset[column];
            matrix[15] = 1.0f;
        }
    }

    SunRect SunCascade::Covered(uint32_t size) const
    {
        const int32_t half = static_cast<int32_t>(size / 2);
        return { X - half, Y - half, X + half, Y + half };
    }

    bool BuildSunAxes(const float direction[3], SunAxes& axes)
    {
        std::copy_n(direction, 3, axes.Direction);
        if (!Normalize(axes.Direction))
            return false;
        const bool steep = std::fabs(axes.Direction[1]) > 0.99f;
        const float up[3] = { 0.0f, steep ? 0.0f : 1.0f, steep ? 1.0f : 0.0f };
        Cross(up, axes.Direction, axes.Right);
        Normalize(axes.Right);
        Cross(axes.Direction, axes.Right, axes.Up);
        return true;
    }

    void BalancedSunSplits(uint32_t count, float splits[MaxSunCascades - 1])
    {
        constexpr float Start = 0.002f;
        const uint32_t used = std::clamp(count, 1u, MaxSunCascades);
        for (uint32_t i = 0; i < MaxSunCascades - 1; ++i)
        {
            const float share = static_cast<float>((std::min)(i + 1, used)) / static_cast<float>(used);
            splits[i] = share >= 1.0f ? 1.0f : 0.5f * (share + Start * std::pow(1.0f / Start, share));
        }
    }

    void SunCascadeEnds(uint32_t count, float distance, const float* splits, float ends[MaxSunCascades])
    {
        const uint32_t used = std::clamp(count, 1u, MaxSunCascades);
        float balanced[MaxSunCascades - 1];
        if (!splits || !(splits[0] > 0.0f))
        {
            BalancedSunSplits(used, balanced);
            splits = balanced;
        }
        float previous = 0.0f;
        for (uint32_t i = 0; i < MaxSunCascades; ++i)
        {
            if (i + 1 >= used)
            {
                ends[i] = distance;
                continue;
            }
            const float most = 1.0f - MinSunStep * static_cast<float>(used - 1 - i);
            previous = std::fmin(std::fmax(splits[i], previous + MinSunStep), most);
            ends[i] = distance * previous;
        }
    }

    void SunSphere(const float eye[3], const float forward[3], float tangentX, float tangentY, float reach, bool seen, float center[3], float& radius)
    {
        std::copy_n(eye, 3, center);
        radius = reach;
        if (!seen)
            return;
        const float cosine = 1.0f / std::sqrt(1.0f + tangentX * tangentX + tangentY * tangentY);
        const bool narrow = cosine * cosine > 0.5f;
        const float along = narrow ? reach / (2.0f * cosine) : reach * cosine;
        radius = narrow ? along : reach * std::sqrt(1.0f - cosine * cosine);
        for (int c = 0; c < 3; ++c)
            center[c] += forward[c] * along;
    }

    void AddSunRect(std::vector<SunRect>& rects, SunRect rect, size_t most)
    {
        if (rect.Empty())
            return;
        for (size_t i = 0; i < rects.size();)
        {
            const SunRect both = Unite(rects[i], rect);
            if (both.Area() > rects[i].Area() + rect.Area())
            {
                ++i;
                continue;
            }
            if (both == rects[i])
                return;
            rect = both;
            rects.erase(rects.begin() + static_cast<std::ptrdiff_t>(i));
            i = 0;
        }
        rects.push_back(rect);
        while (rects.size() > (std::max)(most, size_t(1)))
        {
            size_t best[2] = { 0, 1 };
            int64_t least = INT64_MAX;
            for (size_t a = 0; a < rects.size(); ++a)
                for (size_t b = a + 1; b < rects.size(); ++b)
                {
                    const int64_t waste = Unite(rects[a], rects[b]).Area() - rects[a].Area() - rects[b].Area();
                    if (waste >= least)
                        continue;
                    least = waste;
                    best[0] = a;
                    best[1] = b;
                }
            rects[best[0]] = Unite(rects[best[0]], rects[best[1]]);
            rects.erase(rects.begin() + static_cast<std::ptrdiff_t>(best[1]));
        }
    }

    void MoveSunCascade(SunCascade& cascade, const SunAxes& axes, const float center[3], float radius, uint32_t size, bool all, std::vector<SunRect>& parts,
        int32_t border, float reach)
    {
        const float texel = radius / static_cast<float>(static_cast<int32_t>(size / 2) - border);
        const float depth = Dot(center, axes.Direction);
        const int32_t x = GridTexel(Dot(center, axes.Right), texel);
        const int32_t y = GridTexel(-static_cast<double>(Dot(center, axes.Up)), texel);
        const SunRect before = cascade.Covered(size);
        const bool fresh = !cascade.Valid || cascade.Texel != texel || std::fabs(depth - cascade.Placed) > radius * DepthSlack;
        if (fresh)
        {
            cascade.Valid = true;
            cascade.Texel = texel;
            cascade.Placed = depth;
            cascade.DepthStart = depth - radius * (1.0f + DepthSlack) - reach;
            cascade.DepthRange = 2.0f * radius * (1.0f + DepthSlack) + reach;
        }
        cascade.X = x;
        cascade.Y = y;
        const SunRect now = cascade.Covered(size);
        const SunRect stays = Intersect(before, now);
        std::vector<SunRect> changes = std::move(cascade.Changes);
        cascade.Changes.clear();
        if (all || fresh || stays.Empty())
        {
            parts.push_back(now);
            return;
        }
        std::vector<SunRect> found;
        if (now.X0 != before.X0)
            found.push_back(now.X0 < before.X0 ? SunRect{ now.X0, now.Y0, stays.X0, now.Y1 } : SunRect{ stays.X1, now.Y0, now.X1, now.Y1 });
        if (now.Y0 != before.Y0)
            found.push_back(now.Y0 < before.Y0 ? SunRect{ stays.X0, now.Y0, stays.X1, stays.Y0 } : SunRect{ stays.X0, stays.Y1, stays.X1, now.Y1 });
        for (const SunRect& change : changes)
            if (const SunRect part = Intersect(change, stays); !part.Empty())
                found.push_back(part);
        int64_t area = 0;
        for (const SunRect& part : found)
            area += part.Area();
        if (area * 5 > now.Area() * 3)
            found.assign(1, now);
        parts.insert(parts.end(), found.begin(), found.end());
    }

    bool NoteSunChange(SunCascade& cascade, const SunAxes& axes, uint32_t size, const CasterChange& change, size_t most)
    {
        if (change.Unbounded)
            return false;
        float low[3];
        float high[3];
        const float* directions[3] = { axes.Right, axes.Up, axes.Direction };
        for (int axis = 0; axis < 3; ++axis)
        {
            low[axis] = high[axis] = 0.0f;
            for (int c = 0; c < 3; ++c)
            {
                const float a = directions[axis][c] * change.Min[c];
                const float b = directions[axis][c] * change.Max[c];
                low[axis] += (std::min)(a, b);
                high[axis] += (std::max)(a, b);
            }
        }
        if (!std::isfinite(low[0] + low[1] + low[2] + high[0] + high[1] + high[2]))
            return false;
        const float slack = cascade.DepthRange * 1e-3f;
        if (low[2] > cascade.DepthStart + cascade.DepthRange + slack)
            return true;
        const SunRect shown = { GridTexel(low[0], cascade.Texel) - 1, GridTexel(-static_cast<double>(high[1]), cascade.Texel) - 1,
            GridTexel(high[0], cascade.Texel) + 2, GridTexel(-static_cast<double>(low[1]), cascade.Texel) + 2 };
        AddSunRect(cascade.Changes, Intersect(shown, cascade.Covered(size)), most);
        return true;
    }

    void CutSunPart(const SunCascade& cascade, uint32_t size, const SunRect& part, int32_t x, int32_t y, std::vector<SunPiece>& pieces)
    {
        const int32_t edge = static_cast<int32_t>(size);
        const SunRect covered = cascade.Covered(size);
        for (int32_t row = TileOf(part.Y0, edge); row * edge < part.Y1; ++row)
            for (int32_t column = TileOf(part.X0, edge); column * edge < part.X1; ++column)
            {
                SunPiece piece;
                piece.Part = Intersect(part, { column * edge, row * edge, (column + 1) * edge, (row + 1) * edge });
                piece.X = x + piece.Part.X0 - column * edge;
                piece.Y = y + piece.Part.Y0 - row * edge;
                piece.ViewportX = x + covered.X0 - column * edge;
                piece.ViewportY = y + covered.Y0 - row * edge;
                pieces.push_back(piece);
            }
    }

    void SunMatrix(const SunCascade& cascade, const SunAxes& axes, uint32_t size, float matrix[16])
    {
        const float half = static_cast<float>(size / 2);
        const float across = 1.0f / (half * cascade.Texel);
        const float scale[3] = { across, across, 1.0f / cascade.DepthRange };
        const float offset[3] = { -static_cast<float>(cascade.X) / half, static_cast<float>(cascade.Y) / half, -cascade.DepthStart / cascade.DepthRange };
        FillMatrix(axes, scale, offset, matrix);
    }

    void SunCullMatrix(const SunCascade& cascade, const SunAxes& axes, const SunRect& part, float matrix[16])
    {
        const float width = static_cast<float>(part.X1 - part.X0 + 2);
        const float height = static_cast<float>(part.Y1 - part.Y0 + 2);
        const float depth = 1.0f / (CasterReach * cascade.DepthRange);
        const float scale[3] = { 2.0f / (width * cascade.Texel), 2.0f / (height * cascade.Texel), depth };
        const float offset[3] = { -static_cast<float>(part.X0 + part.X1) / width, static_cast<float>(part.Y0 + part.Y1) / height,
            1.0f - (cascade.DepthStart + cascade.DepthRange) * depth };
        FillMatrix(axes, scale, offset, matrix);
    }

    void SunView::Forget()
    {
        for (SunCascade& cascade : Cascades)
        {
            cascade.Valid = false;
            cascade.Changes.clear();
        }
    }

    SunShadows::~SunShadows()
    {
        for (const auto& entry : _views)
        {
            entry.second->Blocks.Release(_device);
            if (entry.second->Texture)
                _device.DestroyTexture(entry.second->Texture);
        }
    }

    SunView* SunShadows::Acquire(uint64_t id, uint32_t width, uint32_t height, bool& created)
    {
        created = false;
        xgUniquePtr<SunView>& entry = _views[id];
        if (!entry)
            entry = xgMakeUnique<SunView>();
        SunView& view = *entry;
        view.Unused = 0;
        if (view.Width != width || view.Height != height)
        {
            if (view.Texture)
                _device.DestroyTexture(view.Texture);
            view.Texture = {};
            view.Failed = false;
            view.Width = width;
            view.Height = height;
        }
        if (!view.Texture && !view.Failed)
        {
            rhi::TextureDesc desc;
            desc.Width = width;
            desc.Height = height;
            desc.Format = rhi::Format::D32Float;
            desc.Usage = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
            desc.DebugName = "Sun Shadow";
            view.Texture = _device.CreateTexture(desc);
            view.Failed = !view.Texture;
            view.Forget();
            created = true;
        }
        return view.Texture ? &view : nullptr;
    }

    void SunShadows::NoteChanges(uint64_t world, bool all, const std::vector<CasterChange>& changes)
    {
        const size_t most = changes.size() > 256 ? 2 : MaxSunChanges;
        for (const auto& entry : _views)
        {
            SunView& view = *entry.second;
            if (view.World != world)
                continue;
            if (all)
            {
                view.Forget();
                continue;
            }
            for (const CasterChange& change : changes)
            {
                if (view.SkipHidden ? change.Hidden && !change.OnlyHides : change.OnlyHides)
                    continue;
                for (SunCascade& cascade : view.Cascades)
                    if (cascade.Valid && !NoteSunChange(cascade, view.Axes, view.Size, change, most))
                        cascade.Valid = false;
            }
        }
    }

    void SunShadows::EndFrame()
    {
        for (auto entry = _views.begin(); entry != _views.end();)
        {
            entry->second->Blocks.EndFrame(_device);
            if (++entry->second->Unused <= KeepFrames)
            {
                ++entry;
                continue;
            }
            entry->second->Blocks.Release(_device);
            if (entry->second->Texture)
                _device.DestroyTexture(entry->second->Texture);
            entry = _views.erase(entry);
        }
    }

    uint64_t SunShadows::Bytes() const
    {
        uint64_t bytes = 0;
        for (const auto& entry : _views)
            bytes += (entry.second->Texture ? static_cast<uint64_t>(entry.second->Width) * entry.second->Height * sizeof(float) : 0) + entry.second->Blocks.Bytes;
        return bytes;
    }

}
