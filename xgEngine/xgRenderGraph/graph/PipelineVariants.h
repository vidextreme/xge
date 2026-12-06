// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Pipeline variants: every live pipeline counted by where it comes from, against a project budget, and the file that
// keeps the driver's pipeline cache between runs.
#pragma once
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <vector>

namespace xg::rg {

    enum class PipelineSource : uint32_t
    {
        // The renderer's own pipelines (lines, the lit fallback, filters, the output transform, UI).
        BuiltIn = 0,
        // A material shader's forward pipeline, its G-buffer output and its shadow caster.
        Surface,
        SurfaceGBuffer,
        SurfaceShadow,
        // Fullscreen pass shaders (one per target class) and compute pass shaders.
        Pass,
        Compute,
        Count,
    };

    inline const char* PipelineSourceName(PipelineSource source)
    {
        switch (source)
        {
        case PipelineSource::BuiltIn: return "built-in";
        case PipelineSource::Surface: return "surface";
        case PipelineSource::SurfaceGBuffer: return "G-buffer";
        case PipelineSource::SurfaceShadow: return "shadow";
        case PipelineSource::Pass: return "pass";
        case PipelineSource::Compute: return "compute";
        default: return "?";
        }
    }

    // Live pipeline counts by source. TakeCrossing reports once each time the total goes over the budget (0 = none).
    class PipelineVariants
    {
    public:
        void Add(PipelineSource source)
        {
            ++_counts[Index(source)];
            Check();
        }

        void Remove(PipelineSource source)
        {
            uint32_t& count = _counts[Index(source)];
            if (count > 0)
                --count;
            Check();
        }

        void SetBudget(uint32_t budget)
        {
            _budget = budget;
            Check();
        }

        uint32_t Budget() const { return _budget; }
        uint32_t Count(PipelineSource source) const { return _counts[Index(source)]; }
        bool OverBudget() const { return _over; }

        uint32_t Total() const
        {
            uint32_t total = 0;
            for (uint32_t count : _counts)
                total += count;
            return total;
        }

        bool TakeCrossing()
        {
            const bool crossed = _crossed;
            _crossed = false;
            return crossed;
        }

    private:
        static size_t Index(PipelineSource source)
        {
            const size_t index = static_cast<size_t>(source);
            return index < static_cast<size_t>(PipelineSource::Count) ? index : 0;
        }

        void Check()
        {
            const bool over = _budget != 0 && Total() > _budget;
            if (over && !_over)
                _crossed = true;
            if (!over)
                _crossed = false;
            _over = over;
        }

        uint32_t _counts[static_cast<size_t>(PipelineSource::Count)] = {};
        uint32_t _budget = 0;
        bool _over = false;
        bool _crossed = false;
    };

    // The pipeline cache file: a header naming the backend and adapter, the blob's size and hash, then the blob.
    struct PipelineCacheHeader
    {
        char Magic[4];
        uint32_t Version;
        char Name[64];
        uint64_t Size;
        uint64_t Hash;
    };
    static_assert(sizeof(PipelineCacheHeader) == 88, "the pipeline cache header is written to disk");

    inline constexpr uint32_t PipelineCacheVersion = 1;

    inline uint64_t PipelineCacheHash(const uint8_t* data, size_t size)
    {
        uint64_t hash = 0xCBF29CE484222325ull;
        for (size_t i = 0; i < size; ++i)
            hash = (hash ^ data[i]) * 0x100000001B3ull;
        return hash;
    }

    inline void PackPipelineCache(const char* name, const std::vector<uint8_t>& blob, std::vector<uint8_t>& file)
    {
        PipelineCacheHeader header = {};
        std::memcpy(header.Magic, "XGPC", 4);
        header.Version = PipelineCacheVersion;
        for (size_t i = 0; name && name[i] && i + 1 < sizeof(header.Name); ++i)
            header.Name[i] = name[i];
        header.Size = blob.size();
        header.Hash = PipelineCacheHash(blob.data(), blob.size());
        file.resize(sizeof(header) + blob.size());
        std::memcpy(file.data(), &header, sizeof(header));
        if (!blob.empty())
            std::memcpy(file.data() + sizeof(header), blob.data(), blob.size());
    }

    // The blob of a file PackPipelineCache wrote for name; false when it's for another name, version, cut short or
    // corrupt.
    inline bool UnpackPipelineCache(const char* name, const uint8_t* data, size_t size, const uint8_t*& blob, size_t& blobSize)
    {
        blob = nullptr;
        blobSize = 0;
        PipelineCacheHeader header;
        if (!data || size < sizeof(header))
            return false;
        std::memcpy(&header, data, sizeof(header));
        header.Name[sizeof(header.Name) - 1] = 0;
        if (std::memcmp(header.Magic, "XGPC", 4) != 0 || header.Version != PipelineCacheVersion || !name || std::strcmp(header.Name, name) != 0
            || header.Size != size - sizeof(header) || header.Size == 0)
            return false;
        if (PipelineCacheHash(data + sizeof(header), static_cast<size_t>(header.Size)) != header.Hash)
            return false;
        blob = data + sizeof(header);
        blobSize = static_cast<size_t>(header.Size);
        return true;
    }

}
