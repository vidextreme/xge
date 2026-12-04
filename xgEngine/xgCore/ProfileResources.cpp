// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ProfileResources.h"
#include <cstring>
#include <string>
#include <vector>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('P', 'F', 'H', 'D');
        constexpr uint32_t TagOverrides = MakeChunkTag('P', 'F', 'O', 'V');
        constexpr uint32_t TagStrings = MakeChunkTag('P', 'F', 'S', 'T');
        constexpr uint32_t LayoutVersion = 1;
        constexpr uint64_t OverrideRecordSize = 24;

        struct ProfileContext
        {
            ResourceSystem* Resources = nullptr;
            Renderer* Target = nullptr;
        };

        struct LoadedOverride
        {
            std::string Type;
            std::string Setting;
            float Value[4] = {};
        };

        ProfileContext _context;

        uint32_t ReadU32(const uint8_t* data, uint64_t offset)
        {
            uint32_t value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        bool ReadString(const uint8_t* data, const ChunkView& strings, uint32_t offset, std::string& out)
        {
            if (offset >= strings.Size)
                return false;
            const char* start = reinterpret_cast<const char*>(data + strings.Offset + offset);
            const size_t length = strnlen(start, static_cast<size_t>(strings.Size - offset));
            if (length == 0 || offset + length >= strings.Size)
                return false;
            out.assign(start, length);
            return true;
        }

        bool ReadProfile(const uint8_t* data, uint64_t size, std::vector<LoadedOverride>& overrides)
        {
            uint64_t cursor = sizeof(ChunkFileHeader);
            while (cursor < size)
            {
                ChunkView item;
                if (!chunkfile::ReadChunk(data, size, cursor, item))
                    return false;
                if (item.Type != ChunkTagItem)
                    continue;
                bool header = false;
                uint32_t count = 0;
                ChunkView records = {};
                ChunkView strings = {};
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                while (inner < end)
                {
                    ChunkView child;
                    if (!chunkfile::ReadChunk(data, end, inner, child))
                        return false;
                    if (child.Type == TagHeader && child.Size >= 8)
                    {
                        header = ReadU32(data, child.Offset) == LayoutVersion;
                        count = ReadU32(data, child.Offset + 4);
                    }
                    else if (child.Type == TagOverrides)
                        records = child;
                    else if (child.Type == TagStrings)
                        strings = child;
                }
                if (!header || records.Size < count * OverrideRecordSize)
                    return false;
                for (uint32_t i = 0; i < count; ++i)
                {
                    const uint64_t record = records.Offset + i * OverrideRecordSize;
                    LoadedOverride entry;
                    if (!ReadString(data, strings, ReadU32(data, record), entry.Type) || !ReadString(data, strings, ReadU32(data, record + 4), entry.Setting))
                        return false;
                    std::memcpy(entry.Value, data + record + 8, sizeof(entry.Value));
                    overrides.push_back(std::move(entry));
                }
                return true;
            }
            return false;
        }

        bool LoadProfile(const ResourceID* id, void* user, void** outData)
        {
            auto* context = static_cast<ProfileContext*>(user);
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!context->Resources->ReadFile(&id->File, "xdp", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Profiles] %s: no .xdp in the resource sources", text);
                return false;
            }
            auto* overrides = new std::vector<LoadedOverride>();
            const auto* data = static_cast<const uint8_t*>(blob.Data);
            const bool valid = ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && ReadProfile(data, blob.Size, *overrides);
            context->Resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Profiles] %s: not a valid settings profile", text);
                delete overrides;
                return false;
            }
            *outData = overrides;
            return true;
        }

        bool FinalizeProfile(void* data, void* user, void** outData)
        {
            auto* context = static_cast<ProfileContext*>(user);
            auto* overrides = static_cast<std::vector<LoadedOverride>*>(data);
            std::vector<RenderProfileOverride> records;
            records.reserve(overrides->size());
            for (const LoadedOverride& entry : *overrides)
            {
                RenderProfileOverride record = {};
                record.Type = entry.Type.c_str();
                record.Setting = entry.Setting.c_str();
                std::memcpy(record.Value, entry.Value, sizeof(record.Value));
                records.push_back(record);
            }
            RenderProfileDesc desc = {};
            desc.Size = sizeof(RenderProfileDesc);
            desc.OverrideCount = static_cast<uint32_t>(records.size());
            desc.Overrides = records.data();
            const uint64_t profile = context->Target->CreateRenderProfile(&desc);
            ProfileResourceInfo* info = nullptr;
            if (profile != 0)
                info = new ProfileResourceInfo{ profile, desc.OverrideCount, 0 };
            delete overrides;
            *outData = info;
            return info != nullptr;
        }

        void UnloadProfile(void* data, void* user)
        {
            auto* context = static_cast<ProfileContext*>(user);
            auto* info = static_cast<ProfileResourceInfo*>(data);
            if (context->Target && info->ProfileId != 0)
                context->Target->DestroyRenderProfile(info->ProfileId);
            delete info;
        }
    }

    ResourceTypeID RegisterProfileResources(ResourceSystem& resources, uint32_t moduleId, Renderer* renderer)
    {
        if (!renderer)
            return 0;
        _context.Resources = &resources;
        _context.Target = renderer;
        const ResourceTypeDesc desc{ ProfileResourceType, &LoadProfile, &UnloadProfile, &_context, &FinalizeProfile, ResourceTypeFlags::Async };
        return resources.RegisterType(moduleId, &desc);
    }
}
