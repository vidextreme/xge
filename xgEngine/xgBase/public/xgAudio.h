// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgSubsystem.h"
#include "xgSceneNode.h"
#include "xgResources.h"

namespace xg
{
    class AudioBackend;

    // What an audio backend does itself. A clip backend (miniaudio) plays sample data the engine hands it; an event
    // backend (FMOD, Wwise) plays events by name from its own banks and may own the mixer. The editor hides what doesn't apply.
    enum class AudioCaps : uint32_t
    {
        None = 0,
        PlaysClips = 1u << 0,
        PlaysEvents = 1u << 1,
        OwnsMixer = 1u << 2,
    };

    inline constexpr AudioCaps operator|(AudioCaps a, AudioCaps b) { return static_cast<AudioCaps>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b)); }
    inline constexpr bool HasCaps(AudioCaps value, AudioCaps caps) { return (static_cast<uint32_t>(value) & static_cast<uint32_t>(caps)) == static_cast<uint32_t>(caps); }

    enum class AudioSoundKind : uint32_t
    {
        // Sample data (Samples, FrameCount, Channels, SampleRate, Format).
        Clip = 0,
        // An event the backend finds by Name.
        Event = 1,
        // One play of a streamed clip: Samples points at the play's AudioStreamBuffer (Channels, SampleRate and Format
        // repeat its own), valid until DestroySound.
        Stream = 2,
    };

    enum class AudioSampleFormat : uint32_t
    {
        None = 0,
        Float32 = 1,
        Int16 = 2,
    };

    // A sound the engine can play. Name is the event name for Event sounds and a label for logs for Clip sounds.
    // AudioSystem::CreateSound copies the sample data; a backend gets the system's copy, valid until DestroySound.
    struct AudioSoundDesc
    {
        uint32_t Size;
        AudioSoundKind Kind;
        const char* Name;
        const void* Samples;
        uint64_t FrameCount;
        uint32_t Channels;
        uint32_t SampleRate;
        AudioSampleFormat Format;
        uint32_t Reserved;
    };

    enum class AudioPlayFlags : uint32_t
    {
        None = 0,
        Loop = 1u << 0,
        // Positioned in 3D: at the emitter actor, or at Position without one.
        Spatial = 1u << 1,
    };

    inline constexpr AudioPlayFlags operator|(AudioPlayFlags a, AudioPlayFlags b) { return static_cast<AudioPlayFlags>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b)); }
    inline constexpr bool HasFlag(AudioPlayFlags value, AudioPlayFlags flag) { return (static_cast<uint32_t>(value) & static_cast<uint32_t>(flag)) != 0; }

    // One play. Emitter is the actor the sound belongs to (0 = none: 2D sounds and one-shots at Position); a spatial play
    // with an emitter follows the actor's world position. Volume and Pitch multiply (1 = as authored). Min/MaxDistance
    // shape the distance attenuation (0 = the clip's event, else the backend's default).
    struct AudioPlayDesc
    {
        uint32_t Size;
        AudioPlayFlags Flags;
        ActorID Emitter;
        float Position[3];
        float Volume;
        float Pitch;
        float FadeInSeconds;
        float MinDistance;
        float MaxDistance;
    };

    // World space; Forward and Up are unit vectors.
    struct AudioListenerPose
    {
        float Position[3];
        float Forward[3];
        float Up[3];
        float Velocity[3];
    };

    namespace AudioEventFlags
    {
        inline constexpr uint32_t Loop = 1u << 0;
        inline constexpr uint32_t Spatial = 1u << 1;
        inline constexpr uint32_t ExcludeFromBuild = 1u << 2;
        // A clip's own event: only maps Name to the clip (its settings are in the clip).
        inline constexpr uint32_t ClipEvent = 1u << 8;
    }

    // One clip of an event with variations; the chance to be picked is Weight over the sum of the weights.
    struct AudioVariation
    {
        ResourceGUID Clip;
        float Weight;
        uint32_t Reserved;
    };

    // An event with variations: each play picks one clip by weight, and a volume and pitch in the ranges.
    struct AudioEventDesc
    {
        uint32_t Size;
        uint32_t Flags;
        const char* Name;
        float VolumeMin;
        float VolumeMax;
        float PitchMin;
        float PitchMax;
        float MinDistance;
        float MaxDistance;
        uint32_t MaxPlaying;
        uint32_t VariationCount;
        const AudioVariation* Variations;
    };

    // What a play is: its sound, the variation picked (-1 = not an event with variations) and the volume and pitch it got.
    struct AudioPlayInfo
    {
        uint32_t Size;
        int32_t Variation;
        uint32_t Sound;
        float Volume;
        float Pitch;
        uint32_t Reserved;
        ResourceGUID Event;
    };

    struct AudioStats
    {
        uint32_t Size;
        int32_t Sounds;
        int32_t Plays;
        int32_t Emitters;
        int32_t BackendVoices;
        float BackendLoad;
    };

    // The ring buffer of one streamed play. The audio system's refill jobs write frames and then advance WriteFrame; the
    // backend's audio thread reads them and then advances ReadFrame. Both are frame counts since the start of the play,
    // so WriteFrame - ReadFrame frames are buffered at Samples[(frame % CapacityFrames) * Channels]. The positions and
    // Underruns are shared between threads: access them only through std::atomic_ref (release after writing frames,
    // acquire before reading them). TotalFrames is how many frames the play delivers (UINT64_MAX while it loops); a
    // reader that finds no frames before that plays silence and adds the missing frames to Underruns.
    struct AudioStreamBuffer
    {
        uint32_t Size;
        uint32_t Channels;
        uint32_t SampleRate;
        AudioSampleFormat Format;
        void* Samples;
        uint64_t CapacityFrames;
        uint64_t TotalFrames;
        uint64_t WriteFrame;
        uint64_t ReadFrame;
        uint64_t Underruns;
    };

    struct AudioStreamStats
    {
        uint32_t Size;
        // Streamed plays now, and the bytes their buffers hold.
        int32_t Streams;
        uint64_t BufferedBytes;
        // Frames the backend found missing, refills and bytes read since the system started.
        uint64_t Underruns;
        uint64_t Refills;
        uint64_t BytesRead;
    };

    using AudioSoundID = uint32_t;
    using AudioPlayID = uint32_t;

    // The engine's audio: sounds, plays and emitters, played by the backend module named by EngineConfig.AudioModule.
    // Without a backend IsAvailable is false and every call does nothing (Play returns 0), so games still run. Handles
    // stay valid across backend changes: sounds are made again in the new backend, plays stop. Main thread only.
    class AudioSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(AudioSystem)

    public:
        virtual ~AudioSystem() = default;

        virtual bool IsAvailable() const = 0;
        // "" without a backend.
        virtual const char* GetBackendName() const = 0;
        virtual AudioCaps GetCapabilities() const = 0;

        // 0 for an invalid desc.
        virtual AudioSoundID CreateSound(const AudioSoundDesc* desc) = 0;
        // Stops its plays.
        virtual void DestroySound(AudioSoundID sound) = 0;

        // One handle per play, however many sounds the backend starts for it (an event may start several, or none).
        // 0 without a backend or for an unknown sound.
        virtual AudioPlayID Play(AudioSoundID sound, const AudioPlayDesc* desc) = 0;
        virtual void Stop(AudioPlayID play, float fadeSeconds) = 0;
        // Stops everything the actor plays.
        virtual void StopEmitter(ActorID emitter, float fadeSeconds) = 0;
        // False once the play finished, was stopped or stolen.
        virtual bool IsPlaying(AudioPlayID play) const = 0;
        // A named game parameter; play 0 sets it globally. Event backends map it to their own parameters.
        virtual void SetParameter(AudioPlayID play, const char* name, float value) = 0;

        virtual void SetListener(const AudioListenerPose* pose) = 0;
        virtual void SetPaused(bool paused) = 0;
        virtual void GetStats(AudioStats* stats) const = 0;

        // Plays through backend instead of a module (tests and embedding). The caller keeps ownership and keeps it alive
        // until another SetBackend call or shutdown; null detaches it.
        virtual void SetBackend(AudioBackend* backend) = 0;

        // Collects finished plays, moves the voices of emitters to their actors and advances the backend. The scene
        // driver calls it once a frame, after the transforms update.
        virtual void Update(float dt) = 0;

        // The sound of a built audio clip (asset GUID; its .xdu in the resource sources), loaded on first use and kept;
        // a rebuilt clip is loaded again. 0 when it can't be read.
        virtual AudioSoundID LoadClip(const ResourceGUID* asset) = 0;
        // Plays a clip as its own audio event: the event's volume and pitch multiply the desc's, its loop, 3D, distance
        // and max playing settings apply (3D needs an emitter, a position flag or Spatial in the desc).
        virtual AudioPlayID PlayClip(const ResourceGUID* asset, const AudioPlayDesc* desc) = 0;
        // Maps an Event ID to what plays it (null asset forgets it). The editor fills it from the clip metas, the player
        // from the built event table.
        virtual void SetEventName(const char* name, const ResourceGUID* asset) = 0;
        // Plays the event with this ID; an unknown ID logs one warning and plays nothing.
        virtual AudioPlayID PlayEvent(const char* name, const AudioPlayDesc* desc) = 0;
        // The asset an Event ID maps to; false when unknown.
        virtual bool FindEvent(const char* name, ResourceGUID* asset) const = 0;

        // Defines (or replaces) the event with this GUID; a null desc removes it. Copies everything. PlayClip and PlayEvent
        // then play it instead of a clip.
        virtual bool DefineEvent(const ResourceGUID* id, const AudioEventDesc* desc) = 0;
        // Makes a play of the clip play the target event instead (a clip that became a variation); null target removes it.
        virtual void SetRedirect(const ResourceGUID* clip, const ResourceGUID* target) = 0;
        // Loads a built event table (.xde: events, names and redirects), replacing the defined ones.
        virtual bool LoadEventTable(const void* data, uint64_t size) = 0;
        virtual bool GetPlayInfo(AudioPlayID play, AudioPlayInfo* info) const = 0;
        virtual void GetStreamStats(AudioStreamStats* stats) const = 0;
    };
}
