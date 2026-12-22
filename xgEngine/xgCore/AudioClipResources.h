// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include <string>
#include <vector>
#include "xgAudio.h"
#include "xgResources.h"

namespace xg
{
    inline constexpr const char* AudioClipResourceType = "audioclip";

    namespace AudioClipFlags
    {
        inline constexpr uint32_t Loop = 1u << 0;
        inline constexpr uint32_t Spatial = 1u << 1;
    }

    enum class AudioLoadType : uint32_t
    {
        Decompressed = 0,
        CompressedInMemory = 1,
        Streamed = 2,
    };

    // A built audio clip (.xdu): 16-bit PCM plus the clip's own audio event (Event ID and playback settings). A Streamed
    // clip leaves Samples empty: its frames stay in File's .xdu, SampleOffset bytes in, read by the audio system's
    // refill jobs.
    struct AudioClipInfo
    {
        uint32_t Channels = 0;
        uint32_t SampleRate = 0;
        uint64_t FrameCount = 0;
        AudioLoadType LoadType = AudioLoadType::Decompressed;
        uint32_t Flags = 0;
        float Volume = 1.0f;
        float Pitch = 1.0f;
        float MinDistance = 1.0f;
        float MaxDistance = 50.0f;
        uint32_t MaxPlaying = 0;
        uint32_t UseAs = 0;
        std::string EventId;
        // Empty = Effects.
        std::string Bus;
        std::vector<int16_t> Samples;
        ResourceGUID File = {};
        uint64_t SampleOffset = 0;
    };

    // Registers the "audioclip" resource type (synchronous): reads <file-guid>.xdu, its AUHD header (layout version,
    // channels, rate, format, frames, load type, event flags, volume, pitch, distances, max playing, use as), AUPC samples
    // AUID Event ID and AUBS bus name (optional), chunk by chunk with ranged reads, so a Streamed clip's samples aren't read. The data is an
    // AudioClipInfo.
    ResourceTypeID RegisterAudioClipResources(ResourceSystem& resources, uint32_t moduleId);
}
