// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstddef>
#include <cstdint>
#include "xgBase.h"

namespace xg {

    // Interleaved 16-bit samples.
    struct AudioPCM
    {
        uint32_t Channels;
        uint32_t SampleRate;
        uint64_t FrameCount;
        int16_t* Samples;
    };

    // Implemented in xgPlatform (a decode-only miniaudio with stb_vorbis): WAV, FLAC, MP3 and Ogg Vorbis from memory.
    // channels / sampleRate 0 keep the file's; otherwise the audio is mixed and resampled to them. Returns false and
    // leaves pcm empty on failure; free a filled pcm with FreeAudioPCM.
    XG_API bool DecodeAudio(const void* data, size_t size, uint32_t channels, uint32_t sampleRate, AudioPCM* pcm);
    XG_API void FreeAudioPCM(AudioPCM* pcm);

} // namespace xg
