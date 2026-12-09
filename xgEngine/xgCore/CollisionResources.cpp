// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "CollisionResources.h"
#include <cstring>
#include <vector>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('C', 'L', 'H', 'D');
        constexpr uint32_t TagHullPoints = MakeChunkTag('H', 'P', 'T', 'S');
        constexpr uint32_t TagHullTriangles = MakeChunkTag('H', 'T', 'R', 'I');
        constexpr uint32_t TagMeshVertices = MakeChunkTag('M', 'V', 'T', 'X');
        constexpr uint32_t TagMeshIndices = MakeChunkTag('M', 'I', 'D', 'X');
        constexpr uint32_t LayoutVersion = 1;
        constexpr uint64_t HeaderSize = 48;

        ResourceSystem* _resources = nullptr;

        struct LoadedCollision
        {
            CollisionInfo Info = {};
            std::vector<float> HullPoints;
            std::vector<uint32_t> HullTriangles;
            std::vector<float> MeshVertices;
            std::vector<uint32_t> MeshIndices;
        };

        uint32_t ReadU32(const uint8_t* data, uint64_t offset)
        {
            uint32_t value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        template <typename T>
        void Copy(const uint8_t* data, const ChunkView& chunk, std::vector<T>& out)
        {
            out.resize(static_cast<size_t>(chunk.Size / sizeof(T)));
            if (!out.empty())
                std::memcpy(out.data(), data + chunk.Offset, out.size() * sizeof(T));
        }

        bool ReadItem(const uint8_t* data, uint64_t size, const ResourceGUID& chunkGuid, LoadedCollision& loaded)
        {
            const bool first = chunkGuid.Hi == 0 && chunkGuid.Lo == 0;
            uint64_t cursor = sizeof(ChunkFileHeader);
            while (cursor < size)
            {
                ChunkView item;
                if (!chunkfile::ReadChunk(data, size, cursor, item))
                    return false;
                if (item.Type != ChunkTagItem || item.Size < sizeof(ResourceGUID))
                    continue;
                ResourceGUID guid;
                std::memcpy(&guid, data + item.Offset, sizeof(guid));
                if (!first && (guid.Hi != chunkGuid.Hi || guid.Lo != chunkGuid.Lo))
                    continue;
                bool header = false;
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                while (inner < end)
                {
                    ChunkView child;
                    if (!chunkfile::ReadChunk(data, end, inner, child))
                        return false;
                    if (child.Type == TagHeader && child.Size >= HeaderSize && ReadU32(data, child.Offset) == LayoutVersion)
                    {
                        header = true;
                        loaded.Info.Mode = ReadU32(data, child.Offset + 4);
                        std::memcpy(loaded.Info.BoundsMin, data + child.Offset + 24, sizeof(loaded.Info.BoundsMin));
                        std::memcpy(loaded.Info.BoundsMax, data + child.Offset + 36, sizeof(loaded.Info.BoundsMax));
                    }
                    else if (child.Type == TagHullPoints)
                        Copy(data, child, loaded.HullPoints);
                    else if (child.Type == TagHullTriangles)
                        Copy(data, child, loaded.HullTriangles);
                    else if (child.Type == TagMeshVertices)
                        Copy(data, child, loaded.MeshVertices);
                    else if (child.Type == TagMeshIndices)
                        Copy(data, child, loaded.MeshIndices);
                }
                return header;
            }
            return false;
        }

        bool LoadCollision(const ResourceID* id, void*, void** outData)
        {
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!_resources->ReadFile(&id->File, "xdc", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Physics] %s: no .xdc collision data; turn on Collision in the model's import settings", text);
                return false;
            }
            auto* loaded = new LoadedCollision();
            const auto* data = static_cast<const uint8_t*>(blob.Data);
            const bool valid = ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && ReadItem(data, blob.Size, id->Chunk, *loaded);
            _resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Physics] %s: no such collision item", text);
                delete loaded;
                return false;
            }
            CollisionInfo& info = loaded->Info;
            info.HullPoints = loaded->HullPoints.empty() ? nullptr : loaded->HullPoints.data();
            info.HullTriangles = loaded->HullTriangles.empty() ? nullptr : loaded->HullTriangles.data();
            info.MeshVertices = loaded->MeshVertices.empty() ? nullptr : loaded->MeshVertices.data();
            info.MeshIndices = loaded->MeshIndices.empty() ? nullptr : loaded->MeshIndices.data();
            info.HullPointCount = static_cast<uint32_t>(loaded->HullPoints.size() / 3);
            info.HullTriangleCount = static_cast<uint32_t>(loaded->HullTriangles.size() / 3);
            info.MeshVertexCount = static_cast<uint32_t>(loaded->MeshVertices.size() / 3);
            info.MeshTriangleCount = static_cast<uint32_t>(loaded->MeshIndices.size() / 3);
            *outData = loaded;
            return true;
        }

        void UnloadCollision(void* data, void*)
        {
            delete static_cast<LoadedCollision*>(data);
        }
    }

    ResourceTypeID RegisterCollisionResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _resources = &resources;
        const ResourceTypeDesc desc{ CollisionResourceType, &LoadCollision, &UnloadCollision, nullptr };
        return resources.RegisterType(moduleId, &desc);
    }
}
