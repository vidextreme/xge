// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "MoodResources.h"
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

        struct MoodContext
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

        MoodContext _context;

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

        bool ReadMood(const uint8_t* data, uint64_t size, std::vector<LoadedOverride>& overrides)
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

        bool LoadMood(const ResourceID* id, void* user, void** outData)
        {
            auto* context = static_cast<MoodContext*>(user);
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            ResourceBlob blob = {};
            if (!context->Resources->ReadFile(&id->File, "xdl", &blob))
            {
                xg::Log(xg::MessageType::Warning, "[Moods] %s: no .xdl in the resource sources", text);
                return false;
            }
            auto* overrides = new std::vector<LoadedOverride>();
            const auto* data = static_cast<const uint8_t*>(blob.Data);
            const bool valid = ValidateChunkFile(data, blob.Size) == ChunkFileStatus::Valid && ReadMood(data, blob.Size, *overrides);
            context->Resources->FreeBlob(&blob);
            if (!valid)
            {
                xg::Log(xg::MessageType::Warning, "[Moods] %s: not a valid mood", text);
                delete overrides;
                return false;
            }
            *outData = overrides;
            return true;
        }

        bool FinalizeMood(void* data, void* user, void** outData)
        {
            auto* context = static_cast<MoodContext*>(user);
            auto* overrides = static_cast<std::vector<LoadedOverride>*>(data);
            std::vector<RenderMoodOverride> records;
            records.reserve(overrides->size());
            MoodReverb reverb;
            for (const LoadedOverride& entry : *overrides)
            {
                if (reverb.Read(entry.Type.c_str(), entry.Setting.c_str(), entry.Value[0]))
                    continue;
                RenderMoodOverride record = {};
                record.Type = entry.Type.c_str();
                record.Setting = entry.Setting.c_str();
                std::memcpy(record.Value, entry.Value, sizeof(record.Value));
                records.push_back(record);
            }
            RenderMoodDesc desc = {};
            desc.Size = sizeof(RenderMoodDesc);
            desc.OverrideCount = static_cast<uint32_t>(records.size());
            desc.Overrides = records.data();
            const uint64_t mood = context->Target ? context->Target->CreateRenderMood(&desc) : 0;
            MoodResourceInfo* info = nullptr;
            if (mood != 0 || !context->Target)
                info = new MoodResourceInfo{ mood, desc.OverrideCount, reverb };
            delete overrides;
            *outData = info;
            return info != nullptr;
        }

        void UnloadMood(void* data, void* user)
        {
            auto* context = static_cast<MoodContext*>(user);
            auto* info = static_cast<MoodResourceInfo*>(data);
            if (context->Target && info->MoodId != 0)
                context->Target->DestroyRenderMood(info->MoodId);
            delete info;
        }
    }

    ResourceTypeID RegisterMoodResources(ResourceSystem& resources, uint32_t moduleId, Renderer* renderer)
    {
        _context.Resources = &resources;
        _context.Target = renderer;
        const ResourceTypeDesc desc{ MoodResourceType, &LoadMood, &UnloadMood, &_context, &FinalizeMood, ResourceTypeFlags::Async };
        return resources.RegisterType(moduleId, &desc);
    }
}
