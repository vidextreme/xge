// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The miniaudio backend (EngineConfig.AudioModule = "xgAudioMiniaudio"): one ma_engine on the default device, one ma_sound
// per voice over the engine's copy of the clip data, or over a streamed play's ring buffer. XG_AUDIO_RENDER=<file.wav> runs it without a device and writes the
// mix to that file instead, advanced by the frame time, so tests hear the same thing on every machine.
#include "miniaudio.h"
#include "xgAudioBackend.h"
#include "xgEnv.h"
#include "xgLog.h"
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <memory>
#include <string>
#include <unordered_map>
#include <vector>

namespace xg
{
    namespace
    {
        constexpr uint32_t RenderSampleRate = 48000;
        constexpr uint32_t RenderChannels = 2;

        // XGE is left-handed (Y up, Z forward) and miniaudio right-handed, so Z flips on the way in.
        ma_vec3f ToMiniaudio(const float* v)
        {
            return { v[0], v[1], -v[2] };
        }

        ma_format ToFormat(AudioSampleFormat format)
        {
            switch (format)
            {
            case AudioSampleFormat::Float32: return ma_format_f32;
            case AudioSampleFormat::Int16: return ma_format_s16;
            default: return ma_format_unknown;
            }
        }

        // Reads a streamed play's ring buffer on the audio thread: no locks, no allocation. Missing frames play as silence
        // and count as underruns; the end of the stream ends the sound.
        struct StreamSource
        {
            ma_data_source_base Base = {};
            AudioStreamBuffer* Buffer = nullptr;
            ma_format Format = ma_format_s16;
            uint64_t Cursor = 0;

            static ma_result Read(ma_data_source* source, void* out, ma_uint64 frameCount, ma_uint64* framesRead)
            {
                auto* self = static_cast<StreamSource*>(source);
                AudioStreamBuffer& b = *self->Buffer;
                std::atomic_ref<uint64_t> readFrame(b.ReadFrame);
                const uint64_t read = readFrame.load(std::memory_order_relaxed);
                const uint64_t write = std::atomic_ref<uint64_t>(b.WriteFrame).load(std::memory_order_acquire);
                const uint64_t left = b.TotalFrames - read;
                if (left == 0)
                {
                    if (framesRead)
                        *framesRead = 0;
                    return MA_AT_END;
                }
                const uint64_t wanted = (std::min)(static_cast<uint64_t>(frameCount), left);
                const uint64_t ready = (std::min)(wanted, write - read);
                const size_t frameBytes = static_cast<size_t>(b.Channels) * ma_get_bytes_per_sample(self->Format);
                auto* dst = static_cast<uint8_t*>(out);
                const auto* ring = static_cast<const uint8_t*>(b.Samples);
                uint64_t done = 0;
                while (done < ready)
                {
                    const uint64_t at = (read + done) % b.CapacityFrames;
                    const uint64_t run = (std::min)(ready - done, b.CapacityFrames - at);
                    std::memcpy(dst + done * frameBytes, ring + at * frameBytes, static_cast<size_t>(run * frameBytes));
                    done += run;
                }
                if (ready < wanted)
                {
                    std::memset(dst + ready * frameBytes, 0, static_cast<size_t>((wanted - ready) * frameBytes));
                    std::atomic_ref<uint64_t>(b.Underruns).fetch_add(wanted - ready, std::memory_order_relaxed);
                }
                readFrame.store(read + ready, std::memory_order_release);
                self->Cursor += wanted;
                if (framesRead)
                    *framesRead = wanted;
                return MA_SUCCESS;
            }

            static ma_result Seek(ma_data_source*, ma_uint64) { return MA_NOT_IMPLEMENTED; }

            static ma_result GetFormat(ma_data_source* source, ma_format* format, ma_uint32* channels, ma_uint32* rate, ma_channel* map, size_t mapCapacity)
            {
                auto* self = static_cast<StreamSource*>(source);
                *format = self->Format;
                *channels = self->Buffer->Channels;
                *rate = self->Buffer->SampleRate;
                ma_channel_map_init_standard(ma_standard_channel_map_default, map, mapCapacity, self->Buffer->Channels);
                return MA_SUCCESS;
            }

            static ma_result GetCursor(ma_data_source* source, ma_uint64* cursor)
            {
                *cursor = static_cast<StreamSource*>(source)->Cursor;
                return MA_SUCCESS;
            }

            static ma_result GetLength(ma_data_source*, ma_uint64* length)
            {
                *length = 0;
                return MA_NOT_IMPLEMENTED;
            }

            static constexpr ma_data_source_vtable VTable = { &Read, &Seek, &GetFormat, &GetCursor, &GetLength, nullptr, 0 };
        };

        struct Clip
        {
            AudioStreamBuffer* Stream = nullptr;
            const void* Samples = nullptr;
            uint64_t FrameCount = 0;
            uint32_t Channels = 0;
            uint32_t SampleRate = 0;
            ma_format Format = ma_format_unknown;
            std::string Name;
        };

        struct Voice
        {
            ma_audio_buffer Buffer = {};
            StreamSource Stream = {};
            bool Streamed = false;
            ma_sound Sound = {};
            uint32_t Clip = 0;
            uint64_t Emitter = 0;
            bool Stopping = false;
            bool Looping = false;
        };

        class MiniaudioBackend final : public AudioBackend
        {
        public:
            bool Init(const AudioBackendDesc* desc)
            {
                char renderPath[512] = {};
                _rendering = GetEnv("XG_AUDIO_RENDER", renderPath, sizeof(renderPath)) && renderPath[0];

                ma_engine_config config = ma_engine_config_init();
                if (desc && desc->SampleRate)
                    config.sampleRate = desc->SampleRate;
                if (desc && desc->Channels)
                    config.channels = desc->Channels;
                if (desc && desc->PeriodFrames)
                    config.periodSizeInFrames = desc->PeriodFrames;
                if (_rendering)
                {
                    config.noDevice = MA_TRUE;
                    config.sampleRate = RenderSampleRate;
                    config.channels = RenderChannels;
                }
                if (ma_engine_init(&config, &_engine) != MA_SUCCESS)
                {
                    xg::Log(MessageType::Error, "[Audio] miniaudio couldn't start the audio engine");
                    return false;
                }
                _engineReady = true;

                if (_rendering)
                {
                    ma_encoder_config encoder = ma_encoder_config_init(ma_encoding_format_wav, ma_format_s16, RenderChannels, RenderSampleRate);
                    if (ma_encoder_init_file(renderPath, &encoder, &_encoder) != MA_SUCCESS)
                    {
                        xg::Log(MessageType::Error, "[Audio] miniaudio can't write %s", renderPath);
                        return false;
                    }
                    _encoderReady = true;
                    _renderPath = renderPath;
                    xg::Log(MessageType::Info, "[Audio] miniaudio renders to %s (%u Hz, %u channels)", renderPath, RenderSampleRate, RenderChannels);
                }
                else
                {
                    ma_device* device = ma_engine_get_device(&_engine);
                    xg::Log(MessageType::Info, "[Audio] miniaudio on %s (%u Hz, %u channels)", device ? device->playback.name : "no device",
                            ma_engine_get_sample_rate(&_engine), ma_engine_get_channels(&_engine));
                }
                return true;
            }

            ~MiniaudioBackend() override
            {
                for (auto& [id, voice] : _voices)
                    Release(*voice);
                _voices.clear();
                if (_encoderReady)
                {
                    ma_encoder_uninit(&_encoder);
                    xg::Log(MessageType::Info, "[Audio] Rendered %llu frames to %s", static_cast<unsigned long long>(_renderedFrames), _renderPath.c_str());
                }
                if (_engineReady)
                    ma_engine_uninit(&_engine);
            }

            const char* GetName() const override { return "miniaudio"; }
            AudioCaps GetCapabilities() const override { return AudioCaps::PlaysClips; }

            uint32_t CreateSound(const AudioSoundDesc* desc) override
            {
                if (!desc || (desc->Kind != AudioSoundKind::Clip && desc->Kind != AudioSoundKind::Stream) || !desc->Samples || !desc->FrameCount || !desc->Channels || !desc->SampleRate)
                    return 0;
                ma_format format = ToFormat(desc->Format);
                if (format == ma_format_unknown)
                    return 0;
                uint32_t id = _nextClip++;
                Clip& clip = _clips[id];
                if (desc->Kind == AudioSoundKind::Stream)
                {
                    auto* stream = static_cast<AudioStreamBuffer*>(const_cast<void*>(desc->Samples));
                    if (stream->Size < sizeof(AudioStreamBuffer) || !stream->Samples || !stream->CapacityFrames)
                    {
                        _clips.erase(id);
                        return 0;
                    }
                    clip.Stream = stream;
                }
                clip.Samples = desc->Samples;
                clip.FrameCount = desc->FrameCount;
                clip.Channels = desc->Channels;
                clip.SampleRate = desc->SampleRate;
                clip.Format = format;
                clip.Name = desc->Name ? desc->Name : "";
                return id;
            }

            void DestroySound(uint32_t sound) override
            {
                for (auto it = _voices.begin(); it != _voices.end();)
                {
                    if (it->second->Clip == sound)
                    {
                        Release(*it->second);
                        it = _voices.erase(it);
                    }
                    else
                        ++it;
                }
                _clips.erase(sound);
            }

            uint32_t StartVoice(uint32_t sound, const AudioVoiceDesc* desc) override
            {
                auto clipIt = _clips.find(sound);
                if (clipIt == _clips.end() || !desc)
                    return 0;
                const Clip& clip = clipIt->second;
                auto voice = std::make_unique<Voice>();
                ma_data_source* source = nullptr;
                if (clip.Stream)
                {
                    for (const auto& [otherId, other] : _voices)
                        if (other->Clip == sound)
                            return 0;
                    ma_data_source_config sourceConfig = ma_data_source_config_init();
                    sourceConfig.vtable = &StreamSource::VTable;
                    if (ma_data_source_init(&sourceConfig, &voice->Stream.Base) != MA_SUCCESS)
                        return 0;
                    voice->Stream.Buffer = clip.Stream;
                    voice->Stream.Format = clip.Format;
                    voice->Streamed = true;
                    source = &voice->Stream.Base;
                }
                else
                {
                    ma_audio_buffer_config bufferConfig = ma_audio_buffer_config_init(clip.Format, clip.Channels, clip.FrameCount, clip.Samples, nullptr);
                    bufferConfig.sampleRate = clip.SampleRate;
                    if (ma_audio_buffer_init(&bufferConfig, &voice->Buffer) != MA_SUCCESS)
                        return 0;
                    source = &voice->Buffer;
                }
                ma_uint32 flags = HasFlag(desc->Flags, AudioPlayFlags::Spatial) ? 0 : MA_SOUND_FLAG_NO_SPATIALIZATION;
                if (ma_sound_init_from_data_source(&_engine, source, flags, nullptr, &voice->Sound) != MA_SUCCESS)
                {
                    if (voice->Streamed)
                        ma_data_source_uninit(&voice->Stream.Base);
                    else
                        ma_audio_buffer_uninit(&voice->Buffer);
                    return 0;
                }
                voice->Clip = sound;
                voice->Emitter = desc->Emitter;
                voice->Looping = !clip.Stream && HasFlag(desc->Flags, AudioPlayFlags::Loop);
                ma_sound_set_looping(&voice->Sound, voice->Looping ? MA_TRUE : MA_FALSE);
                ma_sound_set_volume(&voice->Sound, desc->Volume);
                ma_sound_set_pitch(&voice->Sound, desc->Pitch > 0.0f ? desc->Pitch : 1.0f);
                if (HasFlag(desc->Flags, AudioPlayFlags::Spatial))
                {
                    ma_vec3f position = ToMiniaudio(desc->Position);
                    ma_sound_set_position(&voice->Sound, position.x, position.y, position.z);
                }
                if (desc->FadeInSeconds > 0.0f)
                    ma_sound_set_fade_in_milliseconds(&voice->Sound, 0.0f, 1.0f, static_cast<ma_uint64>(desc->FadeInSeconds * 1000.0f));
                if (ma_sound_start(&voice->Sound) != MA_SUCCESS)
                {
                    Release(*voice);
                    return 0;
                }
                uint32_t id = _nextVoice++;
                if (_nextVoice == 0)
                    _nextVoice = 1;
                _voices.emplace(id, std::move(voice));
                return id;
            }

            void StopVoice(uint32_t voice, float fadeSeconds) override
            {
                auto it = _voices.find(voice);
                if (it == _voices.end())
                    return;
                if (fadeSeconds > 0.0f)
                {
                    ma_sound_stop_with_fade_in_milliseconds(&it->second->Sound, static_cast<ma_uint64>(fadeSeconds * 1000.0f));
                    it->second->Stopping = true;
                    return;
                }
                Finish(it);
            }

            void StopEmitter(uint64_t emitter, float fadeSeconds) override
            {
                std::vector<uint32_t> matching;
                for (const auto& [id, voice] : _voices)
                    if (voice->Emitter == emitter)
                        matching.push_back(id);
                for (uint32_t id : matching)
                    StopVoice(id, fadeSeconds);
            }

            void ReleaseEmitter(uint64_t emitter) override
            {
                StopEmitter(emitter, 0.0f);
            }

            void UpdateVoices(const AudioVoiceUpdate* updates, uint32_t count) override
            {
                for (uint32_t i = 0; i < count; ++i)
                {
                    auto it = _voices.find(updates[i].Voice);
                    if (it == _voices.end())
                        continue;
                    ma_sound* sound = &it->second->Sound;
                    const AcousticResult& acoustics = updates[i].Acoustics;
                    ma_vec3f position = ToMiniaudio((acoustics.Flags & AcousticFlags::ApparentPosition) ? acoustics.ApparentPosition : updates[i].Position);
                    ma_vec3f velocity = ToMiniaudio(updates[i].Velocity);
                    ma_sound_set_position(sound, position.x, position.y, position.z);
                    ma_sound_set_velocity(sound, velocity.x, velocity.y, velocity.z);
                    ma_sound_set_volume(sound, updates[i].Volume * acoustics.DirectGain);
                    ma_sound_set_pitch(sound, updates[i].Pitch > 0.0f ? updates[i].Pitch : 1.0f);
                }
            }

            int32_t DrainEvents(AudioVoiceEvent* out, int32_t capacity) override
            {
                int32_t count = (std::min)(capacity, static_cast<int32_t>(_events.size()));
                std::copy_n(_events.begin(), count, out);
                _events.erase(_events.begin(), _events.begin() + count);
                return count;
            }

            void SetListener(const AudioListenerPose* listener) override
            {
                if (!listener)
                    return;
                ma_vec3f position = ToMiniaudio(listener->Position);
                ma_vec3f forward = ToMiniaudio(listener->Forward);
                ma_vec3f up = ToMiniaudio(listener->Up);
                ma_vec3f velocity = ToMiniaudio(listener->Velocity);
                ma_engine_listener_set_position(&_engine, 0, position.x, position.y, position.z);
                ma_engine_listener_set_direction(&_engine, 0, forward.x, forward.y, forward.z);
                ma_engine_listener_set_world_up(&_engine, 0, up.x, up.y, up.z);
                ma_engine_listener_set_velocity(&_engine, 0, velocity.x, velocity.y, velocity.z);
            }

            void SetParameter(uint32_t, const char*, float) override {}
            void SetBuses(const AudioBusDesc*, uint32_t) override {}

            void SetPaused(bool paused) override
            {
                if (_paused == paused)
                    return;
                _paused = paused;
                if (_rendering)
                    return;
                if (paused)
                    ma_engine_stop(&_engine);
                else
                    ma_engine_start(&_engine);
            }

            void Update(float dt) override
            {
                for (auto it = _voices.begin(); it != _voices.end();)
                {
                    Voice& voice = *it->second;
                    bool ended = voice.Stopping ? !ma_sound_is_playing(&voice.Sound) : (!voice.Looping && ma_sound_at_end(&voice.Sound));
                    if (ended)
                    {
                        _events.push_back({ it->first, AudioVoiceEventType::Finished });
                        Release(voice);
                        it = _voices.erase(it);
                    }
                    else
                        ++it;
                }
                if (_rendering && !_paused && dt > 0.0f)
                    Render(dt);
            }

            void GetStats(AudioBackendStats* stats) const override
            {
                if (!stats)
                    return;
                stats->Voices = static_cast<int32_t>(_voices.size());
                stats->Sounds = static_cast<int32_t>(_clips.size());
                stats->Load = 0.0f;
            }

        private:
            void Release(Voice& voice)
            {
                ma_sound_uninit(&voice.Sound);
                if (voice.Streamed)
                    ma_data_source_uninit(&voice.Stream.Base);
                else
                    ma_audio_buffer_uninit(&voice.Buffer);
            }

            void Finish(std::unordered_map<uint32_t, std::unique_ptr<Voice>>::iterator it)
            {
                _events.push_back({ it->first, AudioVoiceEventType::Finished });
                Release(*it->second);
                _voices.erase(it);
            }

            void Render(float dt)
            {
                _renderDebt += static_cast<double>(dt) * RenderSampleRate;
                ma_uint64 frames = static_cast<ma_uint64>(_renderDebt);
                _renderDebt -= static_cast<double>(frames);
                float block[1024 * RenderChannels];
                int16_t pcm[1024 * RenderChannels];
                while (frames > 0)
                {
                    ma_uint64 chunk = (std::min)(frames, static_cast<ma_uint64>(1024));
                    ma_uint64 read = 0;
                    ma_engine_read_pcm_frames(&_engine, block, chunk, &read);
                    if (read < chunk)
                        std::memset(block + read * RenderChannels, 0, static_cast<size_t>(chunk - read) * RenderChannels * sizeof(float));
                    ma_pcm_f32_to_s16(pcm, block, chunk * RenderChannels, ma_dither_mode_none);
                    ma_encoder_write_pcm_frames(&_encoder, pcm, chunk, nullptr);
                    _renderedFrames += chunk;
                    frames -= chunk;
                }
            }

            ma_engine _engine = {};
            ma_encoder _encoder = {};
            bool _engineReady = false;
            bool _encoderReady = false;
            bool _rendering = false;
            bool _paused = false;
            double _renderDebt = 0.0;
            uint64_t _renderedFrames = 0;
            std::string _renderPath;
            std::unordered_map<uint32_t, Clip> _clips;
            std::unordered_map<uint32_t, std::unique_ptr<Voice>> _voices;
            std::vector<AudioVoiceEvent> _events;
            uint32_t _nextClip = 1;
            uint32_t _nextVoice = 1;
        };
    }
}

XG_MODULE_EXPORT void XG_AudioSetLogger(xg::Logger* logger)
{
    xg::SetLogger(logger);
    xg::SetLogModule("root");
}

XG_MODULE_EXPORT xg::AudioBackend* XG_CreateAudioBackend(const xg::AudioBackendDesc* desc)
{
    auto* backend = new xg::MiniaudioBackend();
    if (!backend->Init(desc))
    {
        delete backend;
        return nullptr;
    }
    return backend;
}

XG_MODULE_EXPORT void XG_DestroyAudioBackend(xg::AudioBackend* backend)
{
    delete backend;
}
