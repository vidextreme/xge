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
#include <chrono>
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
        constexpr uint32_t VolumeSmoothFrames = 480;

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

        // Passes a bus's sound through and keeps its loudest sample per side.
        struct MeterNode
        {
            ma_node_base Base = {};
            uint32_t Channels = 0;
            std::atomic<float> Left = 0.0f;
            std::atomic<float> Right = 0.0f;

            static void Raise(std::atomic<float>& peak, float value)
            {
                float old = peak.load(std::memory_order_relaxed);
                while (value > old && !peak.compare_exchange_weak(old, value, std::memory_order_relaxed))
                {
                }
            }

            static void Process(ma_node* node, const float** in, ma_uint32*, float** out, ma_uint32* frameCount)
            {
                auto* self = static_cast<MeterNode*>(node);
                const uint32_t channels = self->Channels;
                float left = 0.0f;
                float right = 0.0f;
                for (ma_uint32 i = 0; i < *frameCount; ++i)
                {
                    left = (std::max)(left, std::fabs(in[0][i * channels]));
                    right = (std::max)(right, std::fabs(in[0][i * channels + (channels > 1 ? 1 : 0)]));
                }
                std::memcpy(out[0], in[0], static_cast<size_t>(*frameCount) * channels * sizeof(float));
                Raise(self->Left, left);
                Raise(self->Right, right);
            }

            static constexpr ma_node_vtable VTable = { &Process, nullptr, 1, 1, 0 };
        };

        // The room's echo: eight delay lines that feed each other, after a few allpasses that smear the attacks. Highs die
        // away faster than lows. Its input is what the voices send; it makes only the echo. Decay is set by the game and the
        // audio thread slides to it.
        struct ReverbNode
        {
            static constexpr int Lines = 8;
            static constexpr int Smears = 4;
            static constexpr float Seconds[Lines] = { 0.0297f, 0.0371f, 0.0411f, 0.0437f, 0.0533f, 0.0617f, 0.0683f, 0.0791f };
            static constexpr float SmearSeconds[Smears] = { 0.0047f, 0.0036f, 0.0127f, 0.0093f };
            static constexpr float SmearGain = 0.6f;
            // How much faster the highs die, and the level that makes a 1 second echo about as loud as its source.
            static constexpr float HighDecay = 0.45f;
            static constexpr float HighHertz = 4000.0f;
            static constexpr float Level = 0.35f;
            static constexpr float Inaudible = 1e-6f;

            struct Delay
            {
                std::vector<float> Samples;
                size_t At = 0;

                float Read() const { return Samples[At]; }
                void Write(float value)
                {
                    Samples[At] = value;
                    if (++At == Samples.size())
                        At = 0;
                }
            };

            ma_node_base Base = {};
            uint32_t Channels = 0;
            float SampleRate = 48000.0f;
            std::atomic<float> Decay = 1.0f;
            float Current = 1.0f;
            float DampCoefficient = 1.0f;
            Delay Line[Lines];
            Delay Smear[2][Smears];
            float Damp[Lines] = {};
            float LowGain[Lines] = {};
            float HighGain[Lines] = {};
            uint32_t QuietFrames = 0;
            uint32_t LongestFrames = 0;

            void Init(uint32_t channels, uint32_t sampleRate)
            {
                Channels = channels;
                SampleRate = static_cast<float>(sampleRate);
                DampCoefficient = 1.0f - std::exp(-6.2831853f * HighHertz / SampleRate);
                for (int i = 0; i < Lines; ++i)
                    Line[i].Samples.assign(static_cast<size_t>(Seconds[i] * SampleRate), 0.0f);
                for (int side = 0; side < 2; ++side)
                    for (int i = 0; i < Smears; ++i)
                        Smear[side][i].Samples.assign(static_cast<size_t>(SmearSeconds[i] * SampleRate) + static_cast<size_t>(side * 23), 0.0f);
                LongestFrames = static_cast<uint32_t>(Line[Lines - 1].Samples.size());
                QuietFrames = LongestFrames;
                SetGains();
            }

            void SetGains()
            {
                for (int i = 0; i < Lines; ++i)
                {
                    const float seconds = static_cast<float>(Line[i].Samples.size()) / SampleRate;
                    LowGain[i] = std::pow(10.0f, -3.0f * seconds / Current);
                    HighGain[i] = std::pow(10.0f, -3.0f * seconds / (Current * HighDecay));
                }
            }

            float Smooth(int side, float value)
            {
                for (Delay& delay : Smear[side])
                {
                    const float old = delay.Read();
                    const float in = value - SmearGain * old;
                    delay.Write(in);
                    value = old + SmearGain * in;
                }
                return value;
            }

            static void Process(ma_node* node, const float** in, ma_uint32*, float** out, ma_uint32* frameCount)
            {
                auto* self = static_cast<ReverbNode*>(node);
                const uint32_t channels = self->Channels;
                const ma_uint32 frames = *frameCount;
                const size_t bytes = static_cast<size_t>(frames) * channels * sizeof(float);
                const float* source = in ? in[0] : nullptr;
                float loudest = 0.0f;
                for (size_t i = 0; source && i < static_cast<size_t>(frames) * channels; ++i)
                    loudest = (std::max)(loudest, std::fabs(source[i]));
                std::memset(out[0], 0, bytes);
                if (loudest < Inaudible && self->QuietFrames >= self->LongestFrames)
                {
                    self->Current = self->Decay.load(std::memory_order_relaxed);
                    self->SetGains();
                    return;
                }
                const float target = self->Decay.load(std::memory_order_relaxed);
                if (self->Current != target)
                {
                    self->Current += (target - self->Current) * 0.2f;
                    if (std::fabs(target - self->Current) < 0.001f)
                        self->Current = target;
                    self->SetGains();
                }
                float peak = 0.0f;
                for (ma_uint32 f = 0; f < frames; ++f)
                {
                    const float left = self->Smooth(0, source ? source[f * channels] : 0.0f);
                    const float right = self->Smooth(1, source ? source[f * channels + (channels > 1 ? 1 : 0)] : 0.0f);
                    float value[Lines];
                    float sum = 0.0f;
                    for (int i = 0; i < Lines; ++i)
                    {
                        const float read = self->Line[i].Read();
                        self->Damp[i] += self->DampCoefficient * (read - self->Damp[i]);
                        value[i] = self->HighGain[i] * read + (self->LowGain[i] - self->HighGain[i]) * self->Damp[i];
                        sum += value[i];
                    }
                    float side[2] = {};
                    for (int i = 0; i < Lines; ++i)
                    {
                        self->Line[i].Write(value[i] - sum * (2.0f / Lines) + ((i & 1) ? right : left) + 1e-20f);
                        side[i & 1] += (i & 2) ? -value[i] : value[i];
                        peak = (std::max)(peak, std::fabs(value[i]));
                    }
                    if (channels == 1)
                        out[0][f] = (side[0] + side[1]) * 0.5f * Level;
                    else
                    {
                        out[0][f * channels] = side[0] * Level;
                        out[0][f * channels + 1] = side[1] * Level;
                    }
                }
                self->QuietFrames = loudest < Inaudible && peak < Inaudible ? (std::min)(self->QuietFrames + frames, self->LongestFrames) : 0;
            }

            static constexpr ma_node_vtable VTable = { &Process, nullptr, 1, 1, MA_NODE_FLAG_CONTINUOUS_PROCESSING | MA_NODE_FLAG_ALLOW_NULL_INPUT };
        };

        // A voice's low-pass filter (two poles), and its send: the first output is the filtered sound, the second the share
        // of it for the reverb. The game sets the targets; the audio thread slides to them over a block, so moving them never
        // clicks. A coefficient of 1 lets everything through.
        struct LowPassNode
        {
            ma_node_base Base = {};
            uint32_t Channels = 0;
            std::atomic<float> Target = 1.0f;
            float Current = 1.0f;
            std::atomic<float> SendTarget = 0.0f;
            float Send = 0.0f;
            float Stage[2][MA_MAX_CHANNELS] = {};

            static float Coefficient(float hertz, uint32_t sampleRate)
            {
                return hertz > 0.0f ? 1.0f - std::exp(-6.2831853f * hertz / static_cast<float>(sampleRate)) : 1.0f;
            }

            static void Process(ma_node* node, const float** in, ma_uint32*, float** out, ma_uint32* frameCount)
            {
                auto* self = static_cast<LowPassNode*>(node);
                const uint32_t channels = self->Channels;
                const ma_uint32 frames = *frameCount;
                const float target = self->Target.load(std::memory_order_relaxed);
                if (frames == 0)
                    return;
                Filter(self, in[0], out[0], frames, target);
                const float send = self->SendTarget.load(std::memory_order_relaxed);
                const float step = (send - self->Send) / static_cast<float>(frames);
                for (ma_uint32 i = 0; i < frames; ++i)
                {
                    const float share = i + 1 == frames ? send : self->Send + step * static_cast<float>(i + 1);
                    for (uint32_t c = 0; c < channels; ++c)
                        out[1][i * channels + c] = out[0][i * channels + c] * share;
                }
                self->Send = send;
            }

            static void Filter(LowPassNode* self, const float* in, float* out, ma_uint32 frames, float target)
            {
                const uint32_t channels = self->Channels;
                if (self->Current == 1.0f && target == 1.0f)
                {
                    std::memcpy(out, in, static_cast<size_t>(frames) * channels * sizeof(float));
                    for (uint32_t c = 0; c < channels; ++c)
                        self->Stage[0][c] = self->Stage[1][c] = in[(frames - 1) * channels + c];
                    return;
                }
                const float step = (target - self->Current) / static_cast<float>(frames);
                for (ma_uint32 i = 0; i < frames; ++i)
                {
                    const float a = i + 1 == frames ? target : self->Current + step * static_cast<float>(i + 1);
                    for (uint32_t c = 0; c < channels; ++c)
                    {
                        self->Stage[0][c] += a * (in[i * channels + c] - self->Stage[0][c]);
                        self->Stage[1][c] += a * (self->Stage[0][c] - self->Stage[1][c]);
                        out[i * channels + c] = self->Stage[1][c];
                    }
                }
                self->Current = target;
            }

            static constexpr ma_node_vtable VTable = { &Process, nullptr, 1, 2, 0 };
        };

        // A bus: a sound group (its volume), then its meter, then the parent's group.
        struct BusNode
        {
            std::string Name;
            std::string Parent;
            ma_sound_group Group = {};
            MeterNode Meter;
            bool GroupReady = false;
            bool MeterReady = false;
        };

        struct Voice
        {
            std::string Bus;
            bool Paused = false;
            ma_audio_buffer Buffer = {};
            StreamSource Stream = {};
            bool Streamed = false;
            ma_sound Sound = {};
            LowPassNode Filter;
            bool FilterReady = false;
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
                config.defaultVolumeSmoothTimeInPCMFrames = VolumeSmoothFrames;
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
                config.dataCallback = &DeviceCallback;
                config.pProcessUserData = this;
                if (ma_engine_init(&config, &_engine) != MA_SUCCESS)
                {
                    xg::Log(MessageType::Error, "[Audio] miniaudio couldn't start the audio engine");
                    return false;
                }
                _engineReady = true;
                AddReverb();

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
                ReleaseBuses(_buses);
                if (_reverbReady)
                    ma_node_uninit(&_reverb, nullptr);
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
                    if (desc->StartFrame)
                        ma_audio_buffer_seek_to_pcm_frame(&voice->Buffer, desc->StartFrame % clip.FrameCount);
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
                ma_sound_set_volume(&voice->Sound, desc->Volume * desc->Acoustics.DirectGain);
                ma_sound_set_pitch(&voice->Sound, desc->Pitch > 0.0f ? desc->Pitch : 1.0f);
                if (HasFlag(desc->Flags, AudioPlayFlags::Spatial))
                {
                    ma_vec3f position = ToMiniaudio(desc->Position);
                    ma_sound_set_position(&voice->Sound, position.x, position.y, position.z);
                    ma_sound_set_rolloff(&voice->Sound, 0.0f);
                    ma_sound_set_directional_attenuation_factor(&voice->Sound, (std::clamp)(desc->SpatialBlend, 0.0f, 1.0f));
                    ma_sound_set_doppler_factor(&voice->Sound, HasFlag(desc->Flags, AudioPlayFlags::NoDoppler) ? 0.0f : 1.0f);
                }
                AddFilter(*voice, desc->Acoustics);
                voice->Bus = desc->Bus ? desc->Bus : "";
                AttachToBus(*voice);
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
                    it->second->Filter.Target.store(LowPassNode::Coefficient(acoustics.LowPassHz, ma_engine_get_sample_rate(&_engine)), std::memory_order_relaxed);
                    it->second->Filter.SendTarget.store(acoustics.ReverbSend, std::memory_order_relaxed);
                    ma_sound_set_pitch(sound, updates[i].Pitch > 0.0f ? updates[i].Pitch : 1.0f);
                    ma_sound_set_directional_attenuation_factor(sound, (std::clamp)(updates[i].SpatialBlend, 0.0f, 1.0f));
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

            void SetBuses(const AudioBusDesc* buses, uint32_t count) override
            {
                bool same = count == _buses.size();
                for (uint32_t i = 0; same && i < count; ++i)
                    same = _buses[i]->Name == buses[i].Name && _buses[i]->Parent == (buses[i].Parent ? buses[i].Parent : "");
                if (!same)
                    BuildBuses(buses, count);
                for (uint32_t i = 0; i < count && i < _buses.size(); ++i)
                    if (_buses[i]->GroupReady)
                        ma_sound_group_set_volume(&_buses[i]->Group, buses[i].Volume);
            }

            void SetVoicePaused(uint32_t voice, bool paused) override
            {
                auto it = _voices.find(voice);
                if (it == _voices.end() || it->second->Paused == paused || it->second->Stopping)
                    return;
                it->second->Paused = paused;
                if (paused)
                    ma_sound_stop(&it->second->Sound);
                else
                    ma_sound_start(&it->second->Sound);
            }

            uint64_t GetVoiceFrame(uint32_t voice) const override
            {
                auto it = _voices.find(voice);
                ma_uint64 cursor = 0;
                if (it == _voices.end() || ma_sound_get_cursor_in_pcm_frames(&it->second->Sound, &cursor) != MA_SUCCESS)
                    return 0;
                return cursor;
            }

            int32_t GetBusLevels(AudioBusLevel* out, int32_t capacity) override
            {
                const int32_t count = static_cast<int32_t>(_buses.size());
                for (int32_t i = 0; out && i < (std::min)(count, capacity); ++i)
                    out[i] = { _buses[i]->Meter.Left.exchange(0.0f, std::memory_order_relaxed), _buses[i]->Meter.Right.exchange(0.0f, std::memory_order_relaxed) };
                return count;
            }

            void SetReverb(const AudioReverbDesc* reverb) override
            {
                if (reverb && reverb->Size >= sizeof(AudioReverbDesc) && reverb->DecaySeconds > 0.0f)
                    _reverb.Decay.store(reverb->DecaySeconds, std::memory_order_relaxed);
            }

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
                stats->Load = _load.load(std::memory_order_relaxed);
            }

        private:
            using BusList = std::vector<std::unique_ptr<BusNode>>;

            static void DeviceCallback(ma_device* device, void* out, const void*, ma_uint32 frames)
            {
                auto* engine = static_cast<ma_engine*>(device->pUserData);
                static_cast<MiniaudioBackend*>(engine->pProcessUserData)->Mix(out, frames, nullptr);
            }

            // Mixes and keeps the share of the block's time it took, slowly falling.
            void Mix(void* out, ma_uint64 frames, ma_uint64* read)
            {
                const auto start = std::chrono::steady_clock::now();
                ma_engine_read_pcm_frames(&_engine, out, frames, read);
                const float seconds = std::chrono::duration<float>(std::chrono::steady_clock::now() - start).count();
                const float load = frames ? seconds * static_cast<float>(ma_engine_get_sample_rate(&_engine)) / static_cast<float>(frames) : 0.0f;
                const float old = _load.load(std::memory_order_relaxed);
                _load.store(old + ((std::min)(load, 1.0f) - old) * (load > old ? 0.5f : 0.05f), std::memory_order_relaxed);
            }

            void AddReverb()
            {
                const ma_uint32 channels = ma_engine_get_channels(&_engine);
                _reverb.Init(channels, ma_engine_get_sample_rate(&_engine));
                ma_node_config config = ma_node_config_init();
                config.vtable = &ReverbNode::VTable;
                config.pInputChannels = &channels;
                config.pOutputChannels = &channels;
                _reverbReady = ma_node_init(ma_engine_get_node_graph(&_engine), &config, nullptr, &_reverb) == MA_SUCCESS;
            }

            // The echo joins the master bus. Without buses there is none: the voices play straight into the end.
            void AttachReverb()
            {
                if (!_reverbReady)
                    return;
                for (const auto& bus : _buses)
                    if (bus->GroupReady && bus->Parent.empty())
                    {
                        ma_node_attach_output_bus(&_reverb, 0, &bus->Group, 0);
                        return;
                    }
                ma_node_detach_output_bus(&_reverb, 0);
            }

            void AddFilter(Voice& voice, const AcousticResult& acoustics)
            {
                const ma_uint32 channels[2] = { ma_engine_get_channels(&_engine), ma_engine_get_channels(&_engine) };
                ma_node_config config = ma_node_config_init();
                config.vtable = &LowPassNode::VTable;
                config.pInputChannels = channels;
                config.pOutputChannels = channels;
                voice.Filter.Channels = channels[0];
                voice.Filter.Send = acoustics.ReverbSend;
                voice.Filter.SendTarget.store(acoustics.ReverbSend, std::memory_order_relaxed);
                voice.Filter.Current = LowPassNode::Coefficient(acoustics.LowPassHz, ma_engine_get_sample_rate(&_engine));
                voice.Filter.Target.store(voice.Filter.Current, std::memory_order_relaxed);
                voice.FilterReady = ma_node_init(ma_engine_get_node_graph(&_engine), &config, nullptr, &voice.Filter) == MA_SUCCESS;
                if (voice.FilterReady)
                    ma_node_attach_output_bus(&voice.Sound, 0, &voice.Filter, 0);
            }

            void AttachToBus(Voice& voice)
            {
                ma_node* target = ma_engine_get_endpoint(&_engine);
                bool onBus = false;
                for (const auto& bus : _buses)
                    if (bus->GroupReady && bus->Name == voice.Bus)
                    {
                        target = &bus->Group;
                        onBus = true;
                    }
                if (voice.FilterReady && _reverbReady && onBus)
                    ma_node_attach_output_bus(&voice.Filter, 1, &_reverb, 0);
                else if (voice.FilterReady)
                    ma_node_detach_output_bus(&voice.Filter, 1);
                ma_node_attach_output_bus(voice.FilterReady ? static_cast<ma_node*>(&voice.Filter) : &voice.Sound, 0, target, 0);
            }

            void BuildBuses(const AudioBusDesc* buses, uint32_t count)
            {
                BusList old = std::move(_buses);
                _buses.clear();
                const ma_uint32 channels = ma_engine_get_channels(&_engine);
                for (uint32_t i = 0; i < count; ++i)
                {
                    auto bus = std::make_unique<BusNode>();
                    bus->Name = buses[i].Name;
                    bus->Parent = buses[i].Parent ? buses[i].Parent : "";
                    ma_sound_group_config group = ma_sound_group_config_init_2(&_engine);
                    group.flags = MA_SOUND_FLAG_NO_SPATIALIZATION | MA_SOUND_FLAG_NO_PITCH | MA_SOUND_FLAG_NO_DEFAULT_ATTACHMENT;
                    bus->GroupReady = ma_sound_group_init_ex(&_engine, &group, &bus->Group) == MA_SUCCESS;
                    ma_node_config meter = ma_node_config_init();
                    meter.vtable = &MeterNode::VTable;
                    meter.pInputChannels = &channels;
                    meter.pOutputChannels = &channels;
                    bus->Meter.Channels = channels;
                    bus->MeterReady = ma_node_init(ma_engine_get_node_graph(&_engine), &meter, nullptr, &bus->Meter) == MA_SUCCESS;
                    if (!bus->GroupReady || !bus->MeterReady)
                        xg::Log(MessageType::Error, "[Audio] miniaudio can't make the bus %s", buses[i].Name);
                    else
                    {
                        ma_sound_group_set_volume(&bus->Group, buses[i].Volume);
                        ma_node_attach_output_bus(&bus->Group, 0, &bus->Meter, 0);
                    }
                    _buses.push_back(std::move(bus));
                }
                for (const auto& bus : _buses)
                {
                    if (!bus->MeterReady)
                        continue;
                    ma_node* target = ma_engine_get_endpoint(&_engine);
                    for (const auto& parent : _buses)
                        if (parent->GroupReady && parent->Name == bus->Parent)
                            target = &parent->Group;
                    ma_node_attach_output_bus(&bus->Meter, 0, target, 0);
                }
                AttachReverb();
                for (auto& [id, voice] : _voices)
                    AttachToBus(*voice);
                ReleaseBuses(old);
            }

            static void ReleaseBuses(BusList& buses)
            {
                for (const auto& bus : buses)
                {
                    if (bus->GroupReady)
                        ma_sound_group_uninit(&bus->Group);
                    if (bus->MeterReady)
                        ma_node_uninit(&bus->Meter, nullptr);
                }
                buses.clear();
            }

            void Release(Voice& voice)
            {
                ma_sound_uninit(&voice.Sound);
                if (voice.FilterReady)
                    ma_node_uninit(&voice.Filter, nullptr);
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
                    Mix(block, chunk, &read);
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
            BusList _buses;
            ReverbNode _reverb;
            bool _reverbReady = false;
            std::atomic<float> _load{ 0.0f };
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
