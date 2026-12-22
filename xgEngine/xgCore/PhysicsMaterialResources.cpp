// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "PhysicsMaterialResources.h"
#include <cstring>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('P', 'M', 'H', 'D');
        constexpr uint32_t LayoutVersion = 2;
        constexpr uint64_t HeaderSize = 36;
        constexpr uint64_t FirstHeaderSize = 24;

        ResourceSystem* _resources = nullptr;

        uint32_t ReadU32(const uint8_t* data, uint64_t offset)
        {
            uint32_t value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        float ReadF32(const uint8_t* data, uint64_t offset)
        {
            float value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        PhysicsCombineMode ReadMode(uint32_t value)
        {
            return value <= static_cast<uint32_t>(PhysicsCombineMode::Maximum) ? static_cast<PhysicsCombineMode>(value) : PhysicsCombineMode::Average;
        }

        bool ReadMaterial(const uint8_t* data, uint64_t size, PhysicsMaterialInfo& info)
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
                    ChunkView child;
                    if (!chunkfile::ReadChunk(data, end, inner, child))
                        return false;
                    if (child.Type != TagHeader || child.Size < FirstHeaderSize)
                        continue;
                    const uint32_t version = ReadU32(data, child.Offset);
                    if (version != 1 && (version != LayoutVersion || child.Size < HeaderSize))
                        continue;
                    info = {};
                    info.Friction = (std::max)(ReadF32(data, child.Offset + 4), 0.0f);
                    info.Restitution = (std::max)(ReadF32(data, child.Offset + 8), 0.0f);
                    info.Density = ReadF32(data, child.Offset + 12);
                    info.FrictionCombine = ReadMode(ReadU32(data, child.Offset + 16));
                    info.RestitutionCombine = ReadMode(ReadU32(data, child.Offset + 20));
                    for (int band = 0; band < 3; ++band)
                        info.Transmission[band] = version == 1 ? GenericTransmission[band] : (std::clamp)(ReadF32(data, child.Offset + 24 + 4ull * band), 0.0f, 1.0f);
                    return true;
                }
                return false;
            }
            return false;
        }

        bool LoadMaterial(const ResourceID* id, void*, void** outData)
        {
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!_resources->ReadFile(&id->File, "xdf", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Physics] %s: no .xdf physics material in the resource sources", text);
                return false;
            }
            PhysicsMaterialInfo info = {};
            const auto* data = static_cast<const uint8_t*>(blob.Data);
            const bool valid = ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && ReadMaterial(data, blob.Size, info);
            _resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Physics] %s: not a valid physics material", text);
                return false;
            }
            *outData = new PhysicsMaterialInfo(info);
            return true;
        }

        void UnloadMaterial(void* data, void*)
        {
            delete static_cast<PhysicsMaterialInfo*>(data);
        }
    }

    ResourceTypeID RegisterPhysicsMaterialResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _resources = &resources;
        const ResourceTypeDesc desc{ PhysicsMaterialResourceType, &LoadMaterial, &UnloadMaterial, nullptr };
        return resources.RegisterType(moduleId, &desc);
    }
}
