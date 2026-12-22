// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "AudioClipResources.h"
#include <cstring>
#include "xgChunkFile.h"
#include "xgLog.h"

namespace xg
{
    namespace
    {
        constexpr uint32_t TagHeader = MakeChunkTag('A', 'U', 'H', 'D');
        constexpr uint32_t TagSamples = MakeChunkTag('A', 'U', 'P', 'C');
        constexpr uint32_t TagEventId = MakeChunkTag('A', 'U', 'I', 'D');
        constexpr uint32_t TagBus = MakeChunkTag('A', 'U', 'B', 'S');
        constexpr uint32_t LayoutVersion = 1;
        constexpr uint64_t HeaderSize = 56;
        constexpr uint32_t FormatInt16 = 2;

        ResourceSystem* _resources = nullptr;

        template <typename T>
        T Read(const uint8_t* data, uint64_t offset)
        {
            T value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }

        struct RangeReader
        {
            const ResourceGUID* File = nullptr;
            uint64_t FileSize = 0;

            bool Bytes(uint64_t offset, uint64_t size, std::vector<uint8_t>& out) const
            {
                ResourceBlob blob = {};
                if (!_resources->ReadFileRange(File, "xdu", offset, size, &blob, nullptr))
                    return false;
                const bool complete = blob.Size == size;
                const auto* data = static_cast<const uint8_t*>(blob.Data);
                out.assign(data, data + blob.Size);
                _resources->FreeBlob(&blob);
                return complete;
            }

            bool Chunk(uint64_t end, uint64_t& cursor, ChunkView& out) const
            {
                std::vector<uint8_t> bytes;
                if (cursor > end || end - cursor < sizeof(ChunkHeader) || !Bytes(cursor, sizeof(ChunkHeader), bytes))
                    return false;
                ChunkHeader header;
                std::memcpy(&header, bytes.data(), sizeof(header));
                const uint64_t payload = cursor + sizeof(ChunkHeader);
                const uint64_t padding = (8 - (header.Size % 8)) % 8;
                if (header.Size > end - payload || padding > end - payload - header.Size)
                    return false;
                out = { header.Type, header.Flags, header.Extra, payload, header.Size };
                cursor = payload + header.Size + padding;
                return true;
            }
        };

        bool ReadHeader(const std::vector<uint8_t>& bytes, AudioClipInfo& info)
        {
            const uint8_t* data = bytes.data();
            if (bytes.size() < HeaderSize || Read<uint32_t>(data, 0) != LayoutVersion || Read<uint32_t>(data, 12) != FormatInt16)
                return false;
            info.Channels = Read<uint32_t>(data, 4);
            info.SampleRate = Read<uint32_t>(data, 8);
            info.FrameCount = Read<uint64_t>(data, 16);
            info.LoadType = static_cast<AudioLoadType>(Read<uint32_t>(data, 24));
            info.Flags = Read<uint32_t>(data, 28);
            info.Volume = Read<float>(data, 32);
            info.Pitch = Read<float>(data, 36);
            info.MinDistance = Read<float>(data, 40);
            info.MaxDistance = Read<float>(data, 44);
            info.MaxPlaying = Read<uint32_t>(data, 48);
            info.UseAs = Read<uint32_t>(data, 52);
            return true;
        }

        bool ReadClip(const RangeReader& reader, AudioClipInfo& info)
        {
            std::vector<uint8_t> bytes;
            if (!reader.Bytes(0, sizeof(ChunkFileHeader), bytes))
                return false;
            ChunkFileHeader file;
            std::memcpy(&file, bytes.data(), sizeof(file));
            if (file.Magic != ChunkFileMagic || file.Version != ChunkFileVersion)
                return false;
            uint64_t cursor = sizeof(ChunkFileHeader);
            while (cursor < reader.FileSize)
            {
                ChunkView item;
                if (!reader.Chunk(reader.FileSize, cursor, item))
                    return false;
                if (item.Type != ChunkTagItem)
                    continue;
                bool header = false;
                uint64_t samplesAt = 0;
                uint64_t sampleBytes = 0;
                uint64_t inner = item.Offset + sizeof(ResourceGUID);
                const uint64_t end = item.Offset + item.Size;
                while (inner < end)
                {
                    ChunkView child;
                    if (!reader.Chunk(end, inner, child))
                        return false;
                    if (child.Type == TagHeader && child.Size >= HeaderSize)
                        header = reader.Bytes(child.Offset, HeaderSize, bytes) && ReadHeader(bytes, info);
                    else if (child.Type == TagSamples)
                    {
                        samplesAt = child.Offset;
                        sampleBytes = child.Size;
                    }
                    else if (child.Type == TagEventId && reader.Bytes(child.Offset, child.Size, bytes))
                        info.EventId.assign(reinterpret_cast<const char*>(bytes.data()), bytes.size());
                    else if (child.Type == TagBus && reader.Bytes(child.Offset, child.Size, bytes))
                        info.Bus.assign(reinterpret_cast<const char*>(bytes.data()), bytes.size());
                }
                if (!header || !samplesAt || info.Channels == 0 || info.SampleRate == 0 || info.FrameCount == 0)
                    return false;
                const uint64_t needed = info.FrameCount * info.Channels * sizeof(int16_t);
                if (sampleBytes < needed)
                    return false;
                info.File = *reader.File;
                info.SampleOffset = samplesAt;
                if (info.LoadType == AudioLoadType::Streamed)
                    return true;
                if (!reader.Bytes(samplesAt, needed, bytes))
                    return false;
                info.Samples.resize(static_cast<size_t>(info.FrameCount * info.Channels));
                std::memcpy(info.Samples.data(), bytes.data(), static_cast<size_t>(needed));
                return true;
            }
            return false;
        }

        bool LoadClip(const ResourceID* id, void*, void** outData)
        {
            char text[ResourceIDTextCapacity] = {};
            FormatResourceID(id, text, ResourceIDTextCapacity);
            RangeReader reader{ &id->File };
            ResourceBlob probe = {};
            if (!_resources->ReadFileRange(&id->File, "xdu", 0, 0, &probe, &reader.FileSize))
            {
                xg::Log(xg::MessageType::Warning, "[Audio] %s: no .xdu audio clip in the resource sources", text);
                return false;
            }
            _resources->FreeBlob(&probe);
            auto info = std::make_unique<AudioClipInfo>();
            if (!ReadClip(reader, *info))
            {
                xg::Log(xg::MessageType::Warning, "[Audio] %s: not a valid audio clip", text);
                return false;
            }
            *outData = info.release();
            return true;
        }

        void UnloadClip(void* data, void*)
        {
            delete static_cast<AudioClipInfo*>(data);
        }
    }

    ResourceTypeID RegisterAudioClipResources(ResourceSystem& resources, uint32_t moduleId)
    {
        _resources = &resources;
        const ResourceTypeDesc desc{ AudioClipResourceType, &LoadClip, &UnloadClip, nullptr };
        return resources.RegisterType(moduleId, &desc);
    }
}
