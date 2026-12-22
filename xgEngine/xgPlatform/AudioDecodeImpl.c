// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
// The decode-only miniaudio build, with stb_vorbis for Ogg Vorbis. No device, engine or encoder.
#define STB_VORBIS_HEADER_ONLY
#include "stb_vorbis.c"

#define MA_NO_DEVICE_IO
#define MA_NO_ENGINE
#define MA_NO_NODE_GRAPH
#define MA_NO_RESOURCE_MANAGER
#define MA_NO_GENERATION
#define MA_NO_ENCODING
#define MA_NO_THREADING
#define MINIAUDIO_IMPLEMENTATION
#include "miniaudio.h"

#undef STB_VORBIS_HEADER_ONLY
#include "stb_vorbis.c"

#include <stdlib.h>

int xg_decode_audio_s16(const void* data, size_t size, ma_uint32 channels, ma_uint32 sampleRate,
                        ma_uint32* outChannels, ma_uint32* outRate, ma_uint64* outFrames, short** outSamples)
{
    ma_decoder_config config = ma_decoder_config_init(ma_format_s16, channels, sampleRate);
    ma_decoder decoder;
    ma_uint64 capacity = 0;
    ma_uint64 frames = 0;
    short* samples;
    if (ma_decoder_init_memory(data, size, &config, &decoder) != MA_SUCCESS)
        return 0;
    if (ma_decoder_get_length_in_pcm_frames(&decoder, &capacity) != MA_SUCCESS || capacity == 0)
        capacity = decoder.outputSampleRate;
    samples = (short*)malloc((size_t)capacity * decoder.outputChannels * sizeof(short));
    while (samples)
    {
        ma_uint64 read = 0;
        ma_result result;
        if (frames == capacity)
        {
            short* grown = (short*)realloc(samples, (size_t)(capacity * 2) * decoder.outputChannels * sizeof(short));
            if (!grown)
            {
                free(samples);
                samples = NULL;
                break;
            }
            samples = grown;
            capacity *= 2;
        }
        result = ma_decoder_read_pcm_frames(&decoder, samples + frames * decoder.outputChannels, capacity - frames, &read);
        frames += read;
        if (result != MA_SUCCESS || read == 0)
            break;
    }
    *outChannels = decoder.outputChannels;
    *outRate = decoder.outputSampleRate;
    ma_decoder_uninit(&decoder);
    if (!samples || frames == 0)
    {
        free(samples);
        return 0;
    }
    *outFrames = frames;
    *outSamples = samples;
    return 1;
}
