// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "NavmeshResources.h"
#include <cmath>
#include <cstring>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagNavmesh = MakeChunkTag('N', 'V', 'M', 'S');
        constexpr int32_t MaxCapacity = 1 << 20;

        ResourceSystem* _resources = nullptr;

        bool FindNavmesh(const uint8_t* data, uint64_t size, ChunkView& found)
        {
            uint64_t cursor = sizeof(ChunkFileHeader);
            while (cursor < size)
            {
                ChunkView item;
                if (!chunkfile::ReadChunk(data, size, cursor, item))
                    return false;
                if (item.Type != ChunkTagItem)
                    continue;
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                while (inner < end)
                {
                    if (!chunkfile::ReadChunk(data, end, inner, found))
                        return false;
                    if (found.Type == TagNavmesh)
                        return true;
                }
            }
            return false;
        }

        bool LoadNavmesh(const ResourceID* id, void*, void** outData)
        {
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!_resources->ReadFile(&id->File, "xdn", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Navigation] %s: no .xdn navmesh in the resource sources", text);
                return false;
            }
            const auto* data = static_cast<const uint8_t*>(blob.Data);
            ChunkView chunk = {};
            NavmeshFileHeader header = {};
            std::vector<std::pair<NavmeshFileTile, const uint8_t*>> tiles;
            const bool valid = ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && FindNavmesh(data, blob.Size, chunk)
                && ReadNavmeshFile(data + chunk.Offset, chunk.Size, header, tiles);
            if (valid)
                *outData = new std::vector<uint8_t>(data + chunk.Offset, data + chunk.Offset + chunk.Size);
            else
                xg::Log(xg::MessageType::Warning, "[Navigation] %s: not a valid navmesh. Bake it again", text);
            _resources->FreeBlob(&blob);
            return valid;
        }

        void UnloadNavmesh(void* data, void*)
        {
            delete static_cast<std::vector<uint8_t>*>(data);
        }
    }

    bool ReadNavmeshFile(const void* bytes, uint64_t size, NavmeshFileHeader& header, std::vector<std::pair<NavmeshFileTile, const uint8_t*>>& tiles)
    {
        tiles.clear();
        if (!bytes || size < sizeof(NavmeshFileHeader))
            return false;
        const auto* data = static_cast<const uint8_t*>(bytes);
        std::memcpy(&header, data, sizeof(header));
        const NavigationBuildSettings& settings = header.Settings;
        if (header.Magic != NavmeshFileMagic || header.Layout != NavmeshFileLayout || header.Plane > NavigationPlane::XY || settings.Size != sizeof(NavigationBuildSettings)
            || settings.TileCells == 0 || !(settings.CellSize > 0.0f) || !(settings.CellHeight > 0.0f) || !std::isfinite(settings.CellSize) || header.TileCount < 0
            || header.Capacity < header.TileCount || header.Capacity > MaxCapacity)
            return false;
        uint64_t cursor = sizeof(NavmeshFileHeader);
        for (int32_t i = 0; i < header.TileCount; ++i)
        {
            NavmeshFileTile tile = {};
            if (size - cursor < sizeof(tile))
                return false;
            std::memcpy(&tile, data + cursor, sizeof(tile));
            cursor += sizeof(tile);
            const uint64_t padded = (static_cast<uint64_t>((std::max)(tile.Size, 0)) + 7) & ~uint64_t(7);
            if (tile.Size <= 0 || size - cursor < padded)
                return false;
            tiles.emplace_back(tile, data + cursor);
            cursor += padded;
        }
        return true;
    }

    ResourceTypeID RegisterNavmeshResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _resources = &resources;
        const ResourceTypeDesc desc{ NavmeshResourceType, &LoadNavmesh, &UnloadNavmesh, nullptr };
        return resources.RegisterType(moduleId, &desc);
    }
}
