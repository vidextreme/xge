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
        // Movement doesn't change the pitch.
        NoDoppler = 1u << 2,
        // An editor preview: outside the scene, so pausing or stopping it (SetSceneState) leaves the play alone, and the
        // voice limits never pick it.
        Preview = 1u << 3,
        // Walls between a spatial play and the listener don't change it.
        NoOcclusion = 1u << 4,
        // Walls stop it whole, whatever they are made of.
        NoTransmission = 1u << 5,
    };

    inline constexpr uint32_t DefaultAudioPriority = 128;
    inline constexpr uint32_t DefaultMaxVoices = 64;
    // Rays per frame that find the walls between plays and the listener.
    inline constexpr uint32_t DefaultOcclusionRays = 64;
    inline constexpr float DefaultMinDistance = 1.0f;
    inline constexpr float DefaultMaxDistance = 50.0f;

    // How loud a 3D sound is at a distance: 1 up to minDistance, then minDistance / distance, eased to exactly 0 at
    // maxDistance.
    inline constexpr float AudioDistanceGain(float distance, float minDistance, float maxDistance)
    {
        const float nearest = minDistance > 0.0f ? minDistance : DefaultMinDistance;
        const float furthest = maxDistance > nearest ? maxDistance : nearest + 0.01f;
        if (distance <= nearest)
            return 1.0f;
        if (distance >= furthest)
            return 0.0f;
        const float t = (distance - nearest) / (furthest - nearest);
        const float window = 1.0f - t * t;
        return nearest / distance * window * window;
    }

    inline constexpr AudioPlayFlags operator|(AudioPlayFlags a, AudioPlayFlags b) { return static_cast<AudioPlayFlags>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b)); }
    inline constexpr bool HasFlag(AudioPlayFlags value, AudioPlayFlags flag) { return (static_cast<uint32_t>(value) & static_cast<uint32_t>(flag)) != 0; }

    // One play. Emitter is the actor the sound belongs to (0 = none: 2D sounds and one-shots at Position); a spatial play
    // with an emitter follows the actor's world position. Volume and Pitch multiply (1 = as authored). Min/MaxDistance
    // shape the distance attenuation (0 = the clip's event, else the defaults). Priority is 0 (most important) to 255.
    // SpatialBlend mixes a spatial play from 2D (0) to 3D (1). Bus null = the event's, else Effects. The sound is at full
    // volume within ConeInner degrees around the emitter's forward, and at ConeVolume outside ConeOuter (0 = no cone).
    // SourceRadius is how big it is, for walls that hide only part of it (0 = a point).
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
        uint32_t Priority;
        float SpatialBlend;
        const char* Bus;
        float ConeInner;
        float ConeOuter;
        float ConeVolume;
        float SourceRadius;
    };

    inline constexpr AudioPlayDesc DefaultAudioPlay()
    {
        AudioPlayDesc desc = {};
        desc.Size = sizeof(AudioPlayDesc);
        desc.Volume = 1.0f;
        desc.Pitch = 1.0f;
        desc.Priority = DefaultAudioPriority;
        desc.SpatialBlend = 1.0f;
        return desc;
    }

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
        // Null or empty = Effects.
        const char* Bus;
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
        // Rays cast for walls and portals in the last update, and the mixer's budget.
        int32_t Rays;
        int32_t RaysPerFrame;
        // The reverb at the listener.
        float ReverbWet;
        float ReverbDecay;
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

    inline constexpr const char* MasterAudioBus = "Master";
    inline constexpr const char* DefaultAudioBus = "Effects";

    namespace AudioBusFlags
    {
        inline constexpr uint32_t Mute = 1u << 0;
        // While any bus is solo, only solo buses and what plays into them are heard.
        inline constexpr uint32_t Solo = 1u << 1;
    }

    // What a play does when its bus already has MaxVoices.
    enum class AudioBusFull : uint32_t
    {
        StopOldest = 0,
        StopQuietest = 1,
        DontPlay = 2,
    };

    // A mixer bus. It plays into Output, so the output's volume, mute and limit apply to it too; the master bus has none.
    // MaxVoices counts the buses that play into it (0 = no limit of its own).
    struct AudioBusSettings
    {
        const char* Name;
        const char* Output;
        float Volume;
        uint32_t Flags;
        uint32_t MaxVoices;
        AudioBusFull WhenFull;
    };

    // The project's mixer (the editor's ProjectSettings/Audio.json, the player's GameSettings.xgs). MaxVoices is how many
    // plays are heard at once; the least important others go virtual: they keep their place but make no sound.
    struct AudioMixerSettings
    {
        uint32_t Size;
        uint32_t MaxVoices;
        const AudioBusSettings* Buses;
        uint32_t BusCount;
        // Shared by the plays, the closest and most important first; 0 = walls never change the sound.
        uint32_t RaysPerFrame;
        // Collision layers whose colliders are walls, one bit each.
        uint32_t OcclusionLayers;
        uint32_t Reserved;
    };

    // How the walls change a play now, and the rays that found them (the first to its centre).
    struct AudioAcoustics
    {
        uint32_t Size;
        uint32_t RayCount;
        float DirectGain;
        // 0 = off.
        float LowPassHz;
        float Listener[3];
        // Colliders on the straight line.
        uint32_t Walls;
        float RayEnds[5][3];
        // 1 = clear, 0 = blocked.
        float RayGains[5];
        // The AudioPortal it is heard through (0 = none), where it passes it, and how much of what is heard comes that way.
        ActorID Portal;
        float PortalPoint[3];
        float PortalShare;
    };
    static_assert(sizeof(AudioAcoustics) == 136, "AudioAcoustics is mirrored in managed code");

    // What a bus does now: its voices (with the buses that play into it) and the loudest sample per side since the last
    // call, after its volume.
    struct AudioBusStatus
    {
        int32_t Voices;
        float PeakLeft;
        float PeakRight;
        uint32_t Reserved;
    };

    enum class AudioPlayStatus : uint32_t
    {
        Playing = 0,
        Paused = 1,
        // Virtual: too quiet to hear.
        Silent = 2,
        // Virtual: its bus has its most voices.
        BusFull = 3,
        // Virtual: more important plays use every voice.
        OverLimit = 4,
    };

    // One play as the mixer shows it. Bus is its index in the applied mixer; Level is its gain after distance and buses.
    struct AudioVoiceInfo
    {
        ResourceGUID Event;
        ActorID Emitter;
        uint32_t Play;
        uint32_t Bus;
        uint32_t Priority;
        float Level;
        AudioPlayStatus Status;
        // How much goes to the reverb.
        float ReverbSend;
        // Metres to the listener in a straight line; negative for a 2D play.
        float Distance;
        // What the walls leave (1 = clear), its low-pass cutoff (0 = off), and how much of it comes through a portal.
        float DirectGain;
        float LowPassHz;
        float PortalShare;
    };
    static_assert(sizeof(AudioVoiceInfo) == 64, "AudioVoiceInfo is mirrored in managed code");

    // Whether the scene's sounds run: the editor's edit mode is Stopped (AudioSource components are silent), and the
    // player is always Playing.
    enum class AudioSceneState : uint32_t
    {
        Stopped = 0,
        Playing = 1,
        Paused = 2,
    };

    XG_ENUM(flags)
    enum class AudioSourceFlags : uint32_t
    {
        None = 0,
        PlayOnStart = 1u << 0,
        Loop = 1u << 1,
        // Movement changes the pitch.
        Doppler = 1u << 2,
        // Walls between the source and the listener make it quieter.
        Occlusion = 1u << 3,
        // Sound gets through walls, by their material.
        Transmission = 1u << 4,
    };

    // Plays an audio event from its actor while the scene runs. Volume and Pitch multiply the event's. Lives in the
    // "xg.AudioSource" pool.
    XG_SERIALIZABLE(managed, key = "xg.AudioSource")
    struct AudioSourceData
    {
        XG_FIELD(type = AudioEvent)
        ResourceGUID Event;
        XG_FIELD(min = 0, max = 2, tooltip = "Multiplies the event's volume.")
        float Volume;
        XG_FIELD(min = 0.05, max = 4, tooltip = "Multiplies the event's pitch.")
        float Pitch;
        XG_FIELD(min = 0, max = 1, tooltip = "0 = 2D, 1 = fully 3D. An event that isn't 3D stays 2D.")
        float SpatialBlend;
        XG_FIELD(min = 0, max = 255, tooltip = "0 = most important, 255 = least. The least important go silent first when too many sounds play.")
        uint32_t Priority;
        XG_FIELD(min = 0, max = 10000, notch = "m", tooltip = "Full volume up to here. 0 = the event's.")
        float MinDistance;
        XG_FIELD(min = 0, max = 100000, notch = "m", tooltip = "Silent from here. 0 = the event's.")
        float MaxDistance;
        XG_FIELD(min = 0, max = 100, notch = "m", tooltip = "How big the source is, for walls that hide only part of it.")
        float SourceRadius;
        AudioSourceFlags Flags;
        XG_FIELD(min = 0, max = 360, notch = "°", tooltip = "Full volume within this angle around the actor's forward.")
        float ConeInnerAngle;
        XG_FIELD(min = 0, max = 360, notch = "°", tooltip = "Cone Outer Volume from this angle on. 360 = no cone.")
        float ConeOuterAngle;
        XG_FIELD(min = 0, max = 1)
        float ConeOuterVolume;
        XG_FIELD(hide)
        uint32_t Reserved[5];
    };
    static_assert(sizeof(AudioSourceData) == 80, "AudioSourceData is mirrored in managed code");

    inline constexpr const char* AudioSourceDataKey = "xg.AudioSource";

    // Where the scene is heard from: the listener with the highest Priority, else the main camera. Lives in the
    // "xg.AudioListener" pool.
    XG_SERIALIZABLE(managed, key = "xg.AudioListener")
    struct AudioListenerData
    {
        XG_FIELD(tooltip = "The listener with the highest priority is used.")
        int32_t Priority;
        XG_FIELD(hide)
        uint32_t Reserved[3];
    };
    static_assert(sizeof(AudioListenerData) == 16, "AudioListenerData is mirrored in managed code");

    inline constexpr const char* AudioListenerDataKey = "xg.AudioListener";

    XG_ENUM()
    enum class ReverbZoneShape : uint32_t
    {
        // Everywhere.
        Global = 0,
        // Size is the full extent on each axis, turned with the actor.
        Box = 1,
        // Size X is the diameter.
        Sphere = 2,
    };

    // A room's echo, for the listener inside it. Zones blend like physics zones: lowest Priority first, each by its
    // influence (1 inside, fading to 0 over BlendDistance outside). Lives in the "xg.ReverbZone" pool.
    XG_SERIALIZABLE(managed, key = "xg.ReverbZone")
    struct ReverbZoneData
    {
        ReverbZoneShape Shape;
        XG_FIELD(type = Vector3, notch = "x,y,z", tooltip = "Box: the full extent on each axis, in metres. Sphere: x is the diameter.")
        float Size[4];
        XG_FIELD(min = 0, max = 1000, notch = "m", tooltip = "How far outside the zone its reverb fades to nothing.")
        float BlendDistance;
        XG_FIELD(min = 0.1, max = 20, notch = "s", tooltip = "How long the echo takes to die away: about 0.3 in a closet, 2 to 4 in a hall.")
        float Decay;
        XG_FIELD(min = 0, max = 1, tooltip = "How much echo there is. 0 = none.")
        float Wet;
        XG_FIELD(tooltip = "Where zones overlap, the highest priority wins.")
        int32_t Priority;
        XG_FIELD(hide)
        uint32_t Reserved[7];
    };
    static_assert(sizeof(ReverbZoneData) == 64, "ReverbZoneData is mirrored in managed code");

    inline constexpr const char* ReverbZoneDataKey = "xg.ReverbZone";

    // An opening that sound passes when the straight line is blocked: a rectangle in the actor's XY plane. Lives in the
    // "xg.AudioPortal" pool.
    XG_SERIALIZABLE(managed, key = "xg.AudioPortal")
    struct AudioPortalData
    {
        XG_FIELD(type = Vector2, notch = "w,h", tooltip = "The opening's width and height, in metres.")
        float Size[2];
        XG_FIELD(min = 0, max = 1, tooltip = "How much of the sound passes when nothing is in the opening. 0 = off.")
        float Strength;
        XG_FIELD(hide)
        uint32_t Reserved;
    };
    static_assert(sizeof(AudioPortalData) == 16, "AudioPortalData is mirrored in managed code");

    inline constexpr const char* AudioPortalDataKey = "xg.AudioPortal";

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

        // Stopped ends the scene's plays (all but previews) and forgets its sources; Paused holds them where they are.
        // While Playing or Paused, an AudioListener or the main camera sets the listener each frame.
        virtual void SetSceneState(AudioSceneState state) = 0;
        // The actor's AudioSource: plays its event from the start (0 = nothing to play), stops it, or returns its play.
        virtual AudioPlayID PlaySource(ActorID actor) = 0;
        virtual void StopSource(ActorID actor, float fadeSeconds) = 0;
        virtual AudioPlayID GetSourcePlay(ActorID actor) const = 0;
        // Holds one play where it is.
        virtual void SetPlayPaused(AudioPlayID play, bool paused) = 0;
        // The distances an event plays with. False when it can't be found.
        virtual bool GetEventDistances(const ResourceGUID* asset, float* minDistance, float* maxDistance, bool* spatial) = 0;

        // Replaces the mixer. A bus with an unknown output (or one that would loop) plays into the master bus.
        virtual bool ApplyMixer(const AudioMixerSettings* settings) = 0;
        // The game's own volume for a bus (an options menu), on top of the mixer's; back to 1 when the scene stops.
        virtual bool SetBusVolume(const char* bus, float volume) = 0;
        // 1 for an unknown bus.
        virtual float GetBusVolume(const char* bus) const = 0;
        // Fills up to capacity buses in mixer order and returns how many there are.
        virtual int32_t GetBusStatus(AudioBusStatus* out, int32_t capacity) = 0;
        // Fills up to capacity plays, heard and important ones first, and returns how many there are.
        virtual int32_t GetVoices(AudioVoiceInfo* out, int32_t capacity) const = 0;

        // Plays through a wall that lets this share of the sound energy through (low, mid, high; 0..1) instead of the
        // scene's walls; null = the scene's again.
        virtual void SetPlayTransmission(AudioPlayID play, const float* transmission) = 0;
        // False while no wall was looked for: a 2D play, no physics, or occlusion off.
        virtual bool GetAcoustics(AudioPlayID play, AudioAcoustics* out) const = 0;
    };
}
