// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include <memory>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <random>
#include <vector>
#include "xgAudio.h"
#include "xgAudioBackend.h"
#include "xgJobs.h"
#include "AcousticSolver.h"
#include "MoodReverb.h"

namespace xg
{
    class TransformSystem;
    class ComponentDataRegistry;
    class ActorRegistry;
    struct AudioClipInfo;

    class AudioSystemImpl : public AudioSystem
    {
        XG_DECLARE_SUBSYSTEM(AudioSystemImpl, AudioSystem)
    public:
        AudioSystemImpl(ActorRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId);
        ~AudioSystemImpl() override;

        void Shutdown() override;

        // The resource system and the "audioclip" type that LoadClip reads (null detaches).
        void SetResources(ResourceSystem* resources, ResourceTypeID clipType);
        // The stack of moods as of this frame (the scene driver sets it before Update).
        void SetMoods(const std::vector<MoodEntry>& moods) { _moods = moods; }
        void GetMoodReverb(const float* position, MoodReverbInfo* out) const override;
        // Registers the AudioSource, AudioListener and AudioPortal pools.
        void SetComponentData(ComponentDataRegistry* data);
        // Where streamed plays schedule their refills (null refills on the main thread, in Update).
        void SetJobs(JobSystem* jobs) { _jobs = jobs; }

        // Whose colliders are walls (null = nothing is in the way).
        void SetPhysics(PhysicsSystem* physics) { _solver.SetPhysics(physics, _data); }

        // Loads the backend module (a null or empty path unloads it). False when it can't be loaded or created.
        bool SetBackendModule(const char* path);
        // Drains the backend's events, moves the voices of emitters to their actors and advances the backend. Once a
        // frame, after the transforms update.
        void Update(float dt) override;
        // The actor was destroyed: releases its emitter and ends its plays.
        void OnActorDestroyed(ActorID actor);

        bool IsAvailable() const override { return _backend != nullptr; }
        const char* GetBackendName() const override;
        AudioCaps GetCapabilities() const override;
        AudioSoundID CreateSound(const AudioSoundDesc* desc) override;
        void DestroySound(AudioSoundID sound) override;
        AudioPlayID Play(AudioSoundID sound, const AudioPlayDesc* desc) override;
        void Stop(AudioPlayID play, float fadeSeconds) override;
        void StopEmitter(ActorID emitter, float fadeSeconds) override;
        bool IsPlaying(AudioPlayID play) const override;
        void SetParameter(AudioPlayID play, const char* name, float value) override;
        void SetListener(const AudioListenerPose* pose) override;
        void SetPaused(bool paused) override;
        void GetStats(AudioStats* stats) const override;
        void SetBackend(AudioBackend* backend) override;
        AudioSoundID LoadClip(const ResourceGUID* asset) override;
        AudioPlayID PlayClip(const ResourceGUID* asset, const AudioPlayDesc* desc) override;
        void SetEventName(const char* name, const ResourceGUID* asset) override;
        AudioPlayID PlayEvent(const char* name, const AudioPlayDesc* desc) override;
        bool FindEvent(const char* name, ResourceGUID* asset) const override;
        bool DefineEvent(const ResourceGUID* id, const AudioEventDesc* desc) override;
        void SetRedirect(const ResourceGUID* clip, const ResourceGUID* target) override;
        bool LoadEventTable(const void* data, uint64_t size) override;
        bool GetPlayInfo(AudioPlayID play, AudioPlayInfo* info) const override;
        void GetStreamStats(AudioStreamStats* stats) const override;
        void SetSceneState(AudioSceneState state) override;
        AudioPlayID PlaySource(ActorID actor) override;
        void StopSource(ActorID actor, float fadeSeconds) override;
        AudioPlayID GetSourcePlay(ActorID actor) const override;
        void SetPlayPaused(AudioPlayID play, bool paused) override;
        bool GetEventDistances(const ResourceGUID* asset, float* minDistance, float* maxDistance, bool* spatial) override;
        bool ApplyMixer(const AudioMixerSettings* settings) override;
        bool SetBusVolume(const char* bus, float volume) override;
        float GetBusVolume(const char* bus) const override;
        int32_t GetBusStatus(AudioBusStatus* out, int32_t capacity) override;
        int32_t GetVoices(AudioVoiceInfo* out, int32_t capacity) const override;
        void SetPlayTransmission(AudioPlayID play, const float* transmission) override;
        bool GetAcoustics(AudioPlayID play, AudioAcoustics* out) const override;

    private:
        struct Sound
        {
            AudioSoundDesc Desc = {};
            std::string Name;
            std::vector<uint8_t> Data;
            uint32_t BackendId = 0;
            bool Streamed = false;
            ResourceGUID File = {};
            uint64_t SampleOffset = 0;
        };

        // One play of a streamed clip: its ring buffer and the backend sound that reads it. While Busy, a refill job
        // owns the write side; the stream is freed only once it isn't busy.
        struct Stream
        {
            ResourceSystem* Resources = nullptr;
            std::atomic<uint64_t>* BytesRead = nullptr;
            AudioStreamBuffer Buffer = {};
            std::vector<int16_t> Samples;
            ResourceGUID File = {};
            uint64_t SampleOffset = 0;
            uint64_t ClipFrames = 0;
            uint64_t StartFrame = 0;
            bool Loop = false;
            bool Failed = false;
            std::atomic<bool> Busy{ false };
            JobHandle Job = {};
            uint32_t BackendSound = 0;
        };

        // One play. Without a Voice (clip backends) it is virtual: Frame counts where it would be.
        struct PlayState
        {
            AudioSoundID Sound = 0;
            uint32_t Voice = 0;
            ActorID Emitter = 0;
            AudioPlayFlags Flags = AudioPlayFlags::None;
            float Volume = 1.0f;
            float Pitch = 1.0f;
            float EventVolume = 1.0f;
            float EventPitch = 1.0f;
            float Position[3] = {};
            float Velocity[3] = {};
            float Forward[3] = { 0.0f, 0.0f, 1.0f };
            float SpatialBlend = 1.0f;
            float MinDistance = 0.0f;
            float MaxDistance = 0.0f;
            float EventMinDistance = 0.0f;
            float EventMaxDistance = 0.0f;
            float ConeInner = 0.0f;
            float ConeOuter = 0.0f;
            float ConeVolume = 0.0f;
            float SourceRadius = 0.0f;
            // What walls do now, easing to the targets. Traced once Trace is this play's.
            float DirectGain = 1.0f;
            float CutoffHz = AcousticSolver::OpenHz;
            float TargetGain = 1.0f;
            float TargetHz = AcousticSolver::OpenHz;
            bool Traced = false;
            bool FixedWall = false;
            // Where it seems to be, from Position, easing to a portal's direction.
            float Shift[3] = {};
            float PortalShare = 0.0f;
            float ReverbSend = 0.0f;
            uint32_t Waited = 0;
            AcousticTrace Trace = {};
            // Distance, cone and solo; and the whole gain with the buses.
            float Gain = 1.0f;
            float Level = 0.0f;
            uint32_t Priority = DefaultAudioPriority;
            std::string Bus;
            int32_t BusIndex = 0;
            AudioPlayStatus Status = AudioPlayStatus::Playing;
            bool Paused = false;
            bool Stopping = false;
            // Started since the last update: nothing of it was heard yet.
            bool Fresh = true;
            double Frame = 0.0;
            uint64_t FrameCount = 0;
            uint32_t SampleRate = 0;
            AudioVoiceUpdate Sent = {};
            uint64_t OwnerHi = 0;
            uint64_t OwnerLo = 0;
            int32_t Variation = -1;
        };

        struct Bus
        {
            std::string Name;
            std::string Output;
            float Volume = 1.0f;
            float GameVolume = 1.0f;
            uint32_t Flags = 0;
            uint32_t MaxVoices = 0;
            AudioBusFull WhenFull = AudioBusFull::StopOldest;
            int32_t Parent = -1;
            bool Heard = true;
            uint32_t Voices = 0;
        };

        struct SourceState
        {
            AudioSourceData Data = {};
            AudioPlayID Play = 0;
            bool Started = false;
            bool Seen = false;
        };

        struct Candidate
        {
            PlayState* State;
            AudioPlayID Id;
            float Level;
        };

        static void ActorDestroyed(void* user, ActorID id);
        struct GuidKey
        {
            uint64_t Hi = 0;
            uint64_t Lo = 0;
            bool operator==(const GuidKey&) const = default;
        };

        struct GuidHash
        {
            size_t operator()(const GuidKey& key) const { return std::hash<uint64_t>()(key.Hi ^ (key.Lo * 0x9E3779B97F4A7C15ull)); }
        };

        struct Clip
        {
            ResourceHandle Handle = {};
            AudioSoundID Sound = 0;
            const AudioClipInfo* Info = nullptr;
        };

        struct EventDef
        {
            std::string Name;
            uint32_t Flags = 0;
            float VolumeMin = 1.0f;
            float VolumeMax = 1.0f;
            float PitchMin = 1.0f;
            float PitchMax = 1.0f;
            float MinDistance = 0.0f;
            float MaxDistance = 0.0f;
            uint32_t MaxPlaying = 0;
            std::string Bus;
            std::vector<AudioVariation> Variations;
        };

        AudioSoundID AddSound(const AudioSoundDesc* desc, bool copySamples);
        AudioPlayID PlayGuid(const ResourceGUID* asset, const AudioPlayDesc* desc, int depth);
        AudioPlayID PlayDefined(const GuidKey& key, const EventDef& def, const AudioPlayDesc* desc);
        void LimitPlaying(const GuidKey& key, uint32_t maxPlaying);
        float Uniform(float a, float b);
        void ReleaseClips();
        void Attach(AudioBackend* backend);
        void Detach();
        void UnloadModule();
        uint32_t MakeBackendSound(const Sound& sound);
        void EndPlay(AudioPlayID play);
        void ForgetEmitterIfUnused(ActorID emitter);
        bool IsClipBackend() const;
        bool IsHeld(const PlayState& state) const;
        void SetDefaultMixer();
        void SendBuses();
        int32_t FindBus(const char* name) const;
        float BusGain(int32_t bus) const;
        int32_t CountVoices(int32_t bus) const;
        float GainOf(const PlayState& state) const;
        void ReadPose(PlayState& state, float dt, bool moving);
        bool MakeRoom(int32_t bus);
        void MakeVirtual(AudioPlayID id, PlayState& state, AudioPlayStatus why);
        void SelectVoices(float dt);
        bool IsOccludable(const PlayState& state) const;
        SceneGraph* FindGraph() const;
        void TraceWalls(SceneGraph* graph, PlayState& state);
        // What gets through the walls and a portal together, as the filter's targets; shift = the way to where it seems to be.
        void AimAcoustics(PlayState& state, float* shift) const;
        void SnapAcoustics(PlayState& state) const;
        void CollectPortals();
        void UpdateReverb(float dt);
        float ReverbSendOf(const PlayState& state) const;
        void UpdateAcoustics(float dt);
        bool StartVoice(AudioPlayID id, PlayState& state, float fadeInSeconds);
        uint64_t FrameOf(AudioPlayID id, const PlayState& state) const;
        AudioVoiceUpdate UpdateOf(const PlayState& state) const;
        AudioPlayID StartSource(ActorID actor, SourceState& source);
        static void ApplySource(const AudioSourceData& data, PlayState& state);
        void UpdateSources();
        void UpdateListener(float dt);
        bool OpenStream(AudioPlayID id, const Sound& sound, bool loop, uint64_t startFrame);
        void RetireStream(AudioPlayID play);
        void PumpStreams();
        void DropStreams();
        static void Refill(Stream& stream);
        static void RefillJob(void* user);

        ActorRegistry* _registry = nullptr;
        TransformSystem* _transforms = nullptr;
        uint32_t _ownerModuleId = 0;

        void* _module = nullptr;
        AudioBackend* _backend = nullptr;
        bool _ownsBackend = false;
        XG_DestroyAudioBackendFunc _destroy = nullptr;
        std::string _backendName;

        std::unordered_map<AudioSoundID, Sound> _sounds;
        std::unordered_map<AudioPlayID, PlayState> _plays;
        std::unordered_map<uint32_t, AudioPlayID> _playOfVoice;
        std::unordered_map<ActorID, int32_t> _emitters;
        std::vector<AudioVoiceUpdate> _updates;
        std::vector<AudioVoiceEvent> _events;
        AudioSoundID _nextSound = 1;
        AudioPlayID _nextPlay = 1;
        ResourceSystem* _resources = nullptr;
        ResourceTypeID _clipType = 0;
        std::unordered_map<GuidKey, Clip, GuidHash> _clips;
        std::unordered_map<std::string, ResourceGUID> _eventNames;
        std::unordered_set<std::string> _warnedEvents;
        std::unordered_map<GuidKey, EventDef, GuidHash> _defined;
        std::unordered_map<GuidKey, ResourceGUID, GuidHash> _redirects;
        std::mt19937 _random{ 0x5A17u };
        JobSystem* _jobs = nullptr;
        std::unordered_map<AudioPlayID, std::unique_ptr<Stream>> _streams;
        std::vector<std::unique_ptr<Stream>> _retired;
        std::atomic<uint64_t> _streamBytesRead{ 0 };
        uint64_t _streamRefills = 0;
        uint64_t _retiredUnderruns = 0;
        AudioListenerPose _listener = { { 0.0f, 0.0f, 0.0f }, { 0.0f, 0.0f, 1.0f }, { 0.0f, 1.0f, 0.0f }, { 0.0f, 0.0f, 0.0f } };
        bool _paused = false;

        ComponentDataRegistry* _data = nullptr;
        uint32_t _sourceType = 0;
        uint32_t _listenerType = 0;
        AudioSceneState _scene = AudioSceneState::Playing;
        std::unordered_map<ActorID, SourceState> _sources;
        ActorID _listenerActor = 0;
        std::vector<Bus> _buses;
        uint32_t _maxVoices = DefaultMaxVoices;
        std::vector<Candidate> _order;
        AcousticSolver _solver;
        uint32_t _raysPerFrame = DefaultOcclusionRays;
        uint32_t _occlusionLayers = ~0u;
        int32_t _raysLeft = 0;
        int32_t _raysCast = 0;
        int32_t _raysLastFrame = 0;
        uint32_t _portalType = 0;
        std::vector<AcousticPortal> _portals;
        std::vector<MoodEntry> _moods;
        float _reverbWet = 0.0f;
        float _reverbDecay = 1.0f;
        float _sentDecay = 0.0f;
    };
}
