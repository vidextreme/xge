// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgAudio.h"

namespace xg
{
    class Logger;

    // What the world does to one voice: occlusion, transmission, reverb and portals. The backend ramps to these values
    // on its own thread. Plain values, so a clip backend applies them as gain and filters and an event backend maps them
    // to its occlusion inputs.
    struct AcousticResult
    {
        // 1 = clear.
        float DirectGain;
        // 0 = off.
        float LowPassHz;
        // How much of the voice, after its volume and filter, goes to the reverb (SetReverb).
        float ReverbSend;
        // AcousticFlags.
        uint32_t Flags;
        // Where the sound seems to come from (a portal), when Flags has ApparentPosition.
        float ApparentPosition[3];
        uint32_t Reserved;
    };

    namespace AcousticFlags
    {
        inline constexpr uint32_t ApparentPosition = 1u << 0;
    }

    inline constexpr AcousticResult ClearAcoustics() { return { 1.0f, 0.0f, 0.0f, 0u, { 0.0f, 0.0f, 0.0f }, 0u }; }

    // How a voice starts. Emitter is the actor's ID (0 = none); event backends register an emitter on first use.
    struct AudioVoiceDesc
    {
        uint32_t Size;
        AudioPlayFlags Flags;
        uint64_t Emitter;
        float Position[3];
        float Volume;
        float Pitch;
        float FadeInSeconds;
        // The distance curve of an event backend. A clip backend gets it in Volume instead.
        float MinDistance;
        float MaxDistance;
        // 0 = 2D, 1 = fully 3D.
        float SpatialBlend;
        uint32_t Reserved;
        // Where a clip starts (a virtual voice that is heard again), in its own frames. 0 for streams.
        uint64_t StartFrame;
        // A name from SetBuses.
        const char* Bus;
        // How it is heard from its first sample on.
        AcousticResult Acoustics;
    };

    // Sent each frame for the voices whose emitter, volume or world changed. For a clip backend, Volume already has the
    // distance and cone attenuation: it only pans, mixes and shifts the pitch.
    struct AudioVoiceUpdate
    {
        uint32_t Voice;
        uint32_t Reserved;
        uint64_t Emitter;
        float Position[3];
        float Velocity[3];
        float Volume;
        float Pitch;
        AcousticResult Acoustics;
        float SpatialBlend;
        uint32_t Reserved2;
    };

    struct AudioBusLevel
    {
        float Left;
        float Right;
    };

    enum class AudioVoiceEventType : uint32_t
    {
        // The voice ended by itself or after StopVoice / StopEmitter / ReleaseEmitter.
        Finished = 0,
        // A looping voice started over.
        Looped = 1,
        // The backend dropped the voice to stay in its limits.
        Stolen = 2,
    };

    struct AudioVoiceEvent
    {
        uint32_t Voice;
        AudioVoiceEventType Type;
    };

    struct AudioBusDesc
    {
        const char* Name;
        // Null for the master bus.
        const char* Parent;
        // 0 while muted.
        float Volume;
        uint32_t Reserved;
    };

    struct AudioBackendStats
    {
        uint32_t Size;
        int32_t Voices;
        int32_t Sounds;
        // Share of the audio thread's time budget, 0..1.
        float Load;
    };

    struct AudioBackendDesc
    {
        uint32_t Size;
        // 0 = the device's.
        uint32_t SampleRate;
        uint32_t Channels;
        // Frames per audio-thread block; 0 = the backend's choice.
        uint32_t PeriodFrames;
    };

    // The echo of the room the listener is in. The backend slides to it.
    struct AudioReverbDesc
    {
        uint32_t Size;
        // Until it is 60 dB quieter.
        float DecaySeconds;
    };

    // What an audio backend module (EngineConfig.AudioModule, e.g. xgAudioMiniaudio) implements for the engine's
    // AudioSystem. Only C types cross. A voice id is one play, not one sound: an event may start several sounds and its
    // voice finishes once all of them end. Called on the main thread only; the backend mixes on its own thread. New
    // virtuals are appended.
    class AudioBackend
    {
    public:
        virtual ~AudioBackend() = default;

        virtual const char* GetName() const = 0;
        virtual AudioCaps GetCapabilities() const = 0;

        // Sample data, or an event name. Returns a backend sound id (0 = failed).
        virtual uint32_t CreateSound(const AudioSoundDesc* desc) = 0;
        virtual void DestroySound(uint32_t sound) = 0;

        // Returns a voice id (0 = nothing started, e.g. an unknown event).
        virtual uint32_t StartVoice(uint32_t sound, const AudioVoiceDesc* desc) = 0;
        virtual void StopVoice(uint32_t voice, float fadeSeconds) = 0;
        virtual void StopEmitter(uint64_t emitter, float fadeSeconds) = 0;
        // The actor is gone: stop what it still plays and forget it.
        virtual void ReleaseEmitter(uint64_t emitter) = 0;
        virtual void UpdateVoices(const AudioVoiceUpdate* updates, uint32_t count) = 0;
        // Moves the events raised since the last call into out (up to capacity, the rest stay) and returns how many.
        virtual int32_t DrainEvents(AudioVoiceEvent* out, int32_t capacity) = 0;

        virtual void SetListener(const AudioListenerPose* listener) = 0;
        // voice 0 = global.
        virtual void SetParameter(uint32_t voice, const char* name, float value) = 0;
        virtual void SetBuses(const AudioBusDesc* buses, uint32_t count) = 0;

        virtual void SetPaused(bool paused) = 0;
        virtual void Update(float dt) = 0;
        virtual void GetStats(AudioBackendStats* stats) const = 0;

        // Holds a voice where it is.
        virtual void SetVoicePaused(uint32_t voice, bool paused) = 0;
        // The clip frame a voice is at; 0 when unknown.
        virtual uint64_t GetVoiceFrame(uint32_t voice) const = 0;
        // The loudest sample of each bus since the last call, in SetBuses order, after its volume. Returns how many.
        virtual int32_t GetBusLevels(AudioBusLevel* out, int32_t capacity) = 0;
        virtual void SetReverb(const AudioReverbDesc* reverb) = 0;
    };

    XG_DECLARE_MODULE_FUNCTION(XG_CreateAudioBackend, AudioBackend*, const AudioBackendDesc*);
    XG_DECLARE_MODULE_FUNCTION(XG_DestroyAudioBackend, void, AudioBackend*);
    // Optional: backend modules link their own xgBase, so the engine hands them its logger before XG_CreateAudioBackend.
    XG_DECLARE_MODULE_FUNCTION(XG_AudioSetLogger, void, Logger*);
}
