// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgAudioDecode.h"
#include <cstdlib>

extern "C" int xg_decode_audio_s16(const void* data, size_t size, uint32_t channels, uint32_t sampleRate,
                                   uint32_t* outChannels, uint32_t* outRate, uint64_t* outFrames, short** outSamples);

namespace xg {

    bool DecodeAudio(const void* data, size_t size, uint32_t channels, uint32_t sampleRate, AudioPCM* pcm)
    {
        if (!pcm)
            return false;
        *pcm = {};
        if (!data || size == 0)
            return false;
        short* samples = nullptr;
        if (!xg_decode_audio_s16(data, size, channels, sampleRate, &pcm->Channels, &pcm->SampleRate, &pcm->FrameCount, &samples))
        {
            *pcm = {};
            return false;
        }
        pcm->Samples = samples;
        return true;
    }

    void FreeAudioPCM(AudioPCM* pcm)
    {
        if (!pcm)
            return;
        std::free(pcm->Samples);
        *pcm = {};
    }

} // namespace xg
