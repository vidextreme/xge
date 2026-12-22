// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "AudioSystemImpl.h"
#include "xgModules.h"
#include "xgTransforms.h"
#include "xgActorRegistry.h"
#include "xgLog.h"
#include "AudioClipResources.h"
#include "xgChunkFile.h"
#include <cstring>
#include <algorithm>
#include <cstring>
#include <limits>

namespace xg
{
    namespace
    {
        constexpr int32_t EventBatch = 64;
        constexpr uint32_t StreamSeconds = 2;
        constexpr uint64_t StreamReadFrames = 16384;

        uint64_t LoadAcquire(uint64_t& value) { return std::atomic_ref<uint64_t>(value).load(std::memory_order_acquire); }
        void StoreRelease(uint64_t& value, uint64_t now) { std::atomic_ref<uint64_t>(value).store(now, std::memory_order_release); }
    }

    AudioSystemImpl::AudioSystemImpl(ActorRegistry* registry, TransformSystem* transforms, uint32_t ownerModuleId)
        : _registry(registry)
        , _transforms(transforms)
        , _ownerModuleId(ownerModuleId)
    {
        if (_registry)
            _registry->AddDestroyListener(_ownerModuleId, &AudioSystemImpl::ActorDestroyed, this);
        SetDefaultMixer();
    }

    AudioSystemImpl::~AudioSystemImpl()
    {
        Shutdown();
    }

    void AudioSystemImpl::Shutdown()
    {
        if (_registry)
            _registry->RemoveDestroyListener(_ownerModuleId, &AudioSystemImpl::ActorDestroyed, this);
        _registry = nullptr;
        Detach();
        UnloadModule();
        ReleaseClips();
        _sounds.clear();
        _sources.clear();
        _resources = nullptr;
        _transforms = nullptr;
        _data = nullptr;
    }

    void AudioSystemImpl::ActorDestroyed(void* user, ActorID id)
    {
        static_cast<AudioSystemImpl*>(user)->OnActorDestroyed(id);
    }

    bool AudioSystemImpl::SetBackendModule(const char* path)
    {
        Detach();
        UnloadModule();
        if (!path || !*path)
            return true;

        _module = LoadModule(path);
        if (!_module)
        {
            xg::Log(MessageType::Error, "[Audio] Can't load the audio module %s", path);
            return false;
        }
        if (auto setLogger = reinterpret_cast<XG_AudioSetLoggerFunc>(GetSymbol(_module, "XG_AudioSetLogger")))
            setLogger(xg::GetLogger());
        auto create = reinterpret_cast<XG_CreateAudioBackendFunc>(GetSymbol(_module, "XG_CreateAudioBackend"));
        _destroy = reinterpret_cast<XG_DestroyAudioBackendFunc>(GetSymbol(_module, "XG_DestroyAudioBackend"));
        if (!create || !_destroy)
        {
            xg::Log(MessageType::Error, "[Audio] %s has no XG_CreateAudioBackend/XG_DestroyAudioBackend export", path);
            UnloadModule();
            return false;
        }
        AudioBackendDesc desc = {};
        desc.Size = sizeof(AudioBackendDesc);
        AudioBackend* backend = create(&desc);
        if (!backend)
        {
            xg::Log(MessageType::Error, "[Audio] %s failed to create its backend", path);
            UnloadModule();
            return false;
        }
        Attach(backend);
        _ownsBackend = true;
        return true;
    }

    void AudioSystemImpl::SetBackend(AudioBackend* backend)
    {
        Detach();
        UnloadModule();
        if (backend)
            Attach(backend);
    }

    void AudioSystemImpl::Attach(AudioBackend* backend)
    {
        _backend = backend;
        _ownsBackend = false;
        _backendName = backend->GetName() ? backend->GetName() : "";
        for (auto& [id, sound] : _sounds)
            sound.BackendId = MakeBackendSound(sound);
        SendBuses();
        _backend->SetListener(&_listener);
        _backend->SetPaused(_paused);
        _sentDecay = 0.0f;
        xg::Log(MessageType::Info, "[Audio] Backend %s", _backendName.c_str());
    }

    void AudioSystemImpl::Detach()
    {
        if (!_backend)
            return;
        DropStreams();
        for (const auto& [id, play] : _plays)
            if (play.Voice)
                _backend->StopVoice(play.Voice, 0.0f);
        for (const auto& [emitter, count] : _emitters)
            _backend->ReleaseEmitter(emitter);
        for (auto& [id, sound] : _sounds)
        {
            if (sound.BackendId)
                _backend->DestroySound(sound.BackendId);
            sound.BackendId = 0;
        }
        _plays.clear();
        _playOfVoice.clear();
        _emitters.clear();
        if (_ownsBackend && _destroy)
            _destroy(_backend);
        _backend = nullptr;
        _ownsBackend = false;
        _backendName.clear();
    }

    void AudioSystemImpl::UnloadModule()
    {
        if (_module)
            xg::UnloadModule(_module);
        _module = nullptr;
        _destroy = nullptr;
    }

    uint32_t AudioSystemImpl::MakeBackendSound(const Sound& sound)
    {
        if (!_backend || sound.Streamed)
            return 0;
        AudioCaps caps = _backend->GetCapabilities();
        bool supported = sound.Desc.Kind == AudioSoundKind::Event ? HasCaps(caps, AudioCaps::PlaysEvents) : HasCaps(caps, AudioCaps::PlaysClips);
        if (!supported)
            return 0;
        AudioSoundDesc desc = sound.Desc;
        desc.Name = sound.Name.c_str();
        uint32_t id = _backend->CreateSound(&desc);
        if (!id)
            xg::Log(MessageType::Warning, "[Audio] %s couldn't create the sound %s", _backendName.c_str(), sound.Name.c_str());
        return id;
    }

    const char* AudioSystemImpl::GetBackendName() const
    {
        return _backendName.c_str();
    }

    AudioCaps AudioSystemImpl::GetCapabilities() const
    {
        return _backend ? _backend->GetCapabilities() : AudioCaps::None;
    }

    AudioSoundID AudioSystemImpl::CreateSound(const AudioSoundDesc* desc)
    {
        return AddSound(desc, true);
    }

    AudioSoundID AudioSystemImpl::AddSound(const AudioSoundDesc* desc, bool copySamples)
    {
        if (!desc || desc->Size < sizeof(AudioSoundDesc))
            return 0;
        if (desc->Kind == AudioSoundKind::Event && (!desc->Name || !*desc->Name))
            return 0;
        uint64_t bytes = 0;
        if (desc->Kind == AudioSoundKind::Clip)
        {
            uint32_t sampleSize = desc->Format == AudioSampleFormat::Float32 ? 4u : desc->Format == AudioSampleFormat::Int16 ? 2u : 0u;
            if (!desc->Samples || desc->FrameCount == 0 || desc->Channels == 0 || desc->SampleRate == 0 || sampleSize == 0)
                return 0;
            bytes = desc->FrameCount * desc->Channels * sampleSize;
        }
        AudioSoundID id = _nextSound++;
        Sound& sound = _sounds[id];
        sound.Desc = *desc;
        sound.Name = desc->Name ? desc->Name : "";
        sound.Desc.Name = nullptr;
        if (bytes && copySamples)
        {
            const auto* samples = static_cast<const uint8_t*>(desc->Samples);
            sound.Data.assign(samples, samples + bytes);
            sound.Desc.Samples = sound.Data.data();
        }
        sound.BackendId = MakeBackendSound(sound);
        return id;
    }

    void AudioSystemImpl::DestroySound(AudioSoundID sound)
    {
        auto it = _sounds.find(sound);
        if (it == _sounds.end())
            return;
        std::vector<AudioPlayID> ended;
        for (const auto& [id, play] : _plays)
            if (play.Sound == sound)
                ended.push_back(id);
        for (AudioPlayID id : ended)
        {
            if (_backend && _plays[id].Voice)
                _backend->StopVoice(_plays[id].Voice, 0.0f);
            EndPlay(id);
        }
        if (_backend && it->second.BackendId)
            _backend->DestroySound(it->second.BackendId);
        _sounds.erase(it);
    }

    AudioPlayID AudioSystemImpl::Play(AudioSoundID sound, const AudioPlayDesc* desc)
    {
        if (!_backend)
            return 0;
        auto it = _sounds.find(sound);
        if (it == _sounds.end() || (!it->second.BackendId && !it->second.Streamed) || (it->second.Streamed && !IsClipBackend()))
            return 0;
        const AudioPlayDesc play = desc && desc->Size >= sizeof(AudioPlayDesc) ? *desc : DefaultAudioPlay();
        const int32_t bus = FindBus(play.Bus);
        const bool limited = IsClipBackend() && !HasFlag(play.Flags, AudioPlayFlags::Preview);
        if (limited && !MakeRoom(bus))
            return 0;

        AudioPlayID id = _nextPlay++;
        if (_nextPlay == 0)
            _nextPlay = 1;
        PlayState& state = _plays[id];
        state.Sound = sound;
        state.Emitter = play.Emitter;
        state.Flags = play.Flags;
        state.Volume = state.EventVolume = play.Volume;
        state.Pitch = state.EventPitch = play.Pitch > 0.0f ? play.Pitch : 1.0f;
        std::memcpy(state.Position, play.Position, sizeof(state.Position));
        state.SpatialBlend = play.SpatialBlend;
        state.MinDistance = state.EventMinDistance = play.MinDistance;
        state.MaxDistance = state.EventMaxDistance = play.MaxDistance;
        state.ConeInner = play.ConeInner;
        state.ConeOuter = play.ConeOuter;
        state.ConeVolume = play.ConeVolume;
        state.SourceRadius = play.SourceRadius;
        state.Priority = (std::min)(play.Priority, 255u);
        state.Bus = play.Bus ? play.Bus : "";
        state.BusIndex = bus;
        state.FrameCount = it->second.Desc.FrameCount;
        state.SampleRate = it->second.Desc.SampleRate;
        if (play.Emitter)
            ++_emitters[play.Emitter];
        ReadPose(state, 0.0f, false);
        state.Gain = GainOf(state);
        if (IsOccludable(state) && _raysLeft >= AcousticSolver::CostOf(state.SourceRadius))
        {
            TraceWalls(FindGraph(), state);
            SnapAcoustics(state);
        }
        state.ReverbSend = ReverbSendOf(state);
        state.Level = state.Volume * state.Gain * state.DirectGain * BusGain(bus);
        if (limited && CountVoices(0) >= static_cast<int32_t>(_maxVoices))
        {
            state.Status = AudioPlayStatus::OverLimit;
            return id;
        }
        if (!StartVoice(id, state, play.FadeInSeconds))
        {
            EndPlay(id);
            return 0;
        }
        return id;
    }

    bool AudioSystemImpl::StartVoice(AudioPlayID id, PlayState& state, float fadeInSeconds)
    {
        auto it = _sounds.find(state.Sound);
        if (it == _sounds.end())
            return false;
        const uint64_t startFrame = static_cast<uint64_t>(state.Frame);
        const AudioVoiceUpdate now = UpdateOf(state);
        AudioVoiceDesc desc = {};
        desc.Size = sizeof(AudioVoiceDesc);
        desc.Flags = state.Flags;
        desc.Emitter = state.Emitter;
        std::memcpy(desc.Position, state.Position, sizeof(desc.Position));
        desc.Volume = now.Volume;
        desc.Pitch = now.Pitch;
        desc.FadeInSeconds = fadeInSeconds;
        desc.MinDistance = state.MinDistance;
        desc.MaxDistance = state.MaxDistance;
        desc.SpatialBlend = state.SpatialBlend;
        desc.Bus = _buses[state.BusIndex].Name.c_str();
        desc.Acoustics = now.Acoustics;
        uint32_t backendSound = it->second.BackendId;
        if (it->second.Streamed)
        {
            const bool loop = HasFlag(state.Flags, AudioPlayFlags::Loop);
            if (!OpenStream(id, it->second, loop, startFrame))
                return false;
            backendSound = _streams[id]->BackendSound;
            desc.Flags = static_cast<AudioPlayFlags>(static_cast<uint32_t>(desc.Flags) & ~static_cast<uint32_t>(AudioPlayFlags::Loop));
        }
        else
            desc.StartFrame = startFrame;
        const uint32_t voice = _backend->StartVoice(backendSound, &desc);
        if (!voice)
        {
            RetireStream(id);
            return false;
        }
        state.Voice = voice;
        state.Status = AudioPlayStatus::Playing;
        state.Sent = now;
        state.Sent.Voice = voice;
        _playOfVoice[voice] = id;
        if (IsHeld(state))
            _backend->SetVoicePaused(voice, true);
        return true;
    }

    uint64_t AudioSystemImpl::FrameOf(AudioPlayID id, const PlayState& state) const
    {
        auto it = _streams.find(id);
        uint64_t frame = 0;
        if (it != _streams.end())
            frame = it->second->StartFrame + LoadAcquire(it->second->Buffer.ReadFrame);
        else
            frame = _backend->GetVoiceFrame(state.Voice);
        return HasFlag(state.Flags, AudioPlayFlags::Loop) && state.FrameCount ? frame % state.FrameCount : frame;
    }

    AudioVoiceUpdate AudioSystemImpl::UpdateOf(const PlayState& state) const
    {
        AudioVoiceUpdate update = {};
        update.Voice = state.Voice;
        update.Emitter = state.Emitter;
        std::memcpy(update.Position, state.Position, sizeof(update.Position));
        std::memcpy(update.Velocity, state.Velocity, sizeof(update.Velocity));
        update.Volume = state.Volume * state.Gain;
        update.Pitch = state.Pitch;
        update.Acoustics = ClearAcoustics();
        update.Acoustics.DirectGain = state.DirectGain;
        update.Acoustics.LowPassHz = state.CutoffHz < AcousticSolver::OpenHz ? state.CutoffHz : 0.0f;
        update.Acoustics.ReverbSend = state.ReverbSend;
        if (state.Shift[0] != 0.0f || state.Shift[1] != 0.0f || state.Shift[2] != 0.0f)
        {
            update.Acoustics.Flags = AcousticFlags::ApparentPosition;
            for (int i = 0; i < 3; ++i)
                update.Acoustics.ApparentPosition[i] = state.Position[i] + state.Shift[i];
        }
        update.SpatialBlend = state.SpatialBlend;
        return update;
    }

    void AudioSystemImpl::Stop(AudioPlayID play, float fadeSeconds)
    {
        auto it = _plays.find(play);
        if (it == _plays.end() || !_backend)
            return;
        if (it->second.Voice)
            _backend->StopVoice(it->second.Voice, fadeSeconds);
        if (fadeSeconds <= 0.0f || !it->second.Voice)
            EndPlay(play);
        else
            it->second.Stopping = true;
    }

    void AudioSystemImpl::StopEmitter(ActorID emitter, float fadeSeconds)
    {
        if (!emitter || !_backend || !_emitters.contains(emitter))
            return;
        _backend->StopEmitter(emitter, fadeSeconds);
        std::vector<AudioPlayID> ended;
        for (auto& [id, state] : _plays)
        {
            if (state.Emitter != emitter)
                continue;
            if (fadeSeconds <= 0.0f || !state.Voice)
                ended.push_back(id);
            else
                state.Stopping = true;
        }
        for (AudioPlayID id : ended)
            EndPlay(id);
    }

    void AudioSystemImpl::OnActorDestroyed(ActorID actor)
    {
        _sources.erase(actor);
        if (!_backend || !_emitters.contains(actor))
            return;
        _backend->ReleaseEmitter(actor);
        std::vector<AudioPlayID> ended;
        for (const auto& [id, state] : _plays)
            if (state.Emitter == actor)
                ended.push_back(id);
        for (AudioPlayID id : ended)
            EndPlay(id);
        _emitters.erase(actor);
    }

    bool AudioSystemImpl::IsPlaying(AudioPlayID play) const
    {
        return _plays.contains(play);
    }

    void AudioSystemImpl::SetParameter(AudioPlayID play, const char* name, float value)
    {
        if (!_backend || !name || !*name)
            return;
        if (play == 0)
        {
            _backend->SetParameter(0, name, value);
            return;
        }
        auto it = _plays.find(play);
        if (it != _plays.end() && it->second.Voice)
            _backend->SetParameter(it->second.Voice, name, value);
    }

    void AudioSystemImpl::SetListener(const AudioListenerPose* pose)
    {
        if (!pose)
            return;
        _listener = *pose;
        if (_backend)
            _backend->SetListener(&_listener);
    }

    void AudioSystemImpl::SetPaused(bool paused)
    {
        _paused = paused;
        if (_backend)
            _backend->SetPaused(paused);
    }

    void AudioSystemImpl::GetStats(AudioStats* stats) const
    {
        if (!stats || stats->Size < sizeof(AudioStats))
            return;
        stats->Sounds = static_cast<int32_t>(_sounds.size());
        stats->Plays = static_cast<int32_t>(_plays.size());
        stats->Emitters = static_cast<int32_t>(_emitters.size());
        stats->BackendVoices = 0;
        stats->BackendLoad = 0.0f;
        stats->Rays = _raysLastFrame;
        stats->RaysPerFrame = static_cast<int32_t>(_raysPerFrame);
        stats->ReverbWet = _reverbWet;
        stats->ReverbDecay = _reverbDecay;
        if (_backend)
        {
            AudioBackendStats backend = {};
            backend.Size = sizeof(AudioBackendStats);
            _backend->GetStats(&backend);
            stats->BackendVoices = backend.Voices;
            stats->BackendLoad = backend.Load;
        }
    }

    void AudioSystemImpl::EndPlay(AudioPlayID play)
    {
        auto it = _plays.find(play);
        if (it == _plays.end())
            return;
        _playOfVoice.erase(it->second.Voice);
        ActorID emitter = it->second.Emitter;
        _plays.erase(it);
        RetireStream(play);
        ForgetEmitterIfUnused(emitter);
    }

    bool AudioSystemImpl::OpenStream(AudioPlayID id, const Sound& sound, bool loop, uint64_t startFrame)
    {
        if (!_resources || startFrame >= sound.Desc.FrameCount)
            return false;
        auto stream = std::make_unique<Stream>();
        stream->Resources = _resources;
        stream->BytesRead = &_streamBytesRead;
        stream->File = sound.File;
        stream->SampleOffset = sound.SampleOffset;
        stream->ClipFrames = sound.Desc.FrameCount;
        stream->StartFrame = startFrame;
        stream->Loop = loop;
        const uint64_t frames = sound.Desc.FrameCount - startFrame;
        const uint64_t capacity = (std::min)(static_cast<uint64_t>(sound.Desc.SampleRate) * StreamSeconds, stream->Loop ? UINT64_MAX : frames);
        stream->Samples.resize(static_cast<size_t>(capacity * sound.Desc.Channels));
        AudioStreamBuffer& buffer = stream->Buffer;
        buffer.Size = sizeof(AudioStreamBuffer);
        buffer.Channels = sound.Desc.Channels;
        buffer.SampleRate = sound.Desc.SampleRate;
        buffer.Format = AudioSampleFormat::Int16;
        buffer.Samples = stream->Samples.data();
        buffer.CapacityFrames = capacity;
        buffer.TotalFrames = stream->Loop ? UINT64_MAX : frames;
        Refill(*stream);
        if (stream->Failed || buffer.WriteFrame == 0)
        {
            xg::Log(MessageType::Warning, "[Audio] Can't read the stream of %s", sound.Name.c_str());
            return false;
        }
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        desc.Kind = AudioSoundKind::Stream;
        desc.Name = sound.Name.c_str();
        desc.Samples = &stream->Buffer;
        desc.FrameCount = buffer.TotalFrames;
        desc.Channels = buffer.Channels;
        desc.SampleRate = buffer.SampleRate;
        desc.Format = buffer.Format;
        stream->BackendSound = _backend->CreateSound(&desc);
        if (!stream->BackendSound)
        {
            xg::Log(MessageType::Warning, "[Audio] %s can't stream %s", _backendName.c_str(), sound.Name.c_str());
            return false;
        }
        _streams[id] = std::move(stream);
        return true;
    }

    void AudioSystemImpl::Refill(Stream& stream)
    {
        AudioStreamBuffer& buffer = stream.Buffer;
        const uint64_t frameBytes = static_cast<uint64_t>(buffer.Channels) * sizeof(int16_t);
        uint64_t write = buffer.WriteFrame;
        const uint64_t read = LoadAcquire(buffer.ReadFrame);
        uint64_t wanted = buffer.CapacityFrames - (write - read);
        if (!stream.Loop)
            wanted = (std::min)(wanted, buffer.TotalFrames - write);
        while (wanted > 0)
        {
            const uint64_t ringAt = write % buffer.CapacityFrames;
            const uint64_t at = stream.StartFrame + write;
            const uint64_t fileAt = stream.Loop ? at % stream.ClipFrames : at;
            const uint64_t frames = (std::min)({ wanted, buffer.CapacityFrames - ringAt, stream.ClipFrames - fileAt, StreamReadFrames });
            ResourceBlob blob = {};
            if (!stream.Resources->ReadFileRange(&stream.File, "xdu", stream.SampleOffset + fileAt * frameBytes, frames * frameBytes, &blob, nullptr))
            {
                stream.Failed = true;
                return;
            }
            const uint64_t got = blob.Size / frameBytes;
            std::memcpy(stream.Samples.data() + ringAt * buffer.Channels, blob.Data, static_cast<size_t>(got * frameBytes));
            stream.Resources->FreeBlob(&blob);
            stream.BytesRead->fetch_add(got * frameBytes, std::memory_order_relaxed);
            if (got == 0)
            {
                stream.Failed = true;
                return;
            }
            write += got;
            wanted -= got;
            StoreRelease(buffer.WriteFrame, write);
        }
    }

    void AudioSystemImpl::RefillJob(void* user)
    {
        auto* stream = static_cast<Stream*>(user);
        Refill(*stream);
        stream->Busy.store(false, std::memory_order_release);
    }

    void AudioSystemImpl::PumpStreams()
    {
        for (auto& [id, stream] : _streams)
        {
            if (stream->Failed || stream->Busy.load(std::memory_order_acquire))
                continue;
            AudioStreamBuffer& buffer = stream->Buffer;
            const uint64_t write = buffer.WriteFrame;
            const uint64_t buffered = write - LoadAcquire(buffer.ReadFrame);
            if (write >= buffer.TotalFrames || buffered > buffer.CapacityFrames / 2)
                continue;
            ++_streamRefills;
            if (!_jobs)
            {
                Refill(*stream);
                continue;
            }
            stream->Busy.store(true, std::memory_order_relaxed);
            JobDesc job = {};
            job.Run = &AudioSystemImpl::RefillJob;
            job.User = stream.get();
            job.Queue = JobQueue::Worker;
            job.Module = _ownerModuleId;
            stream->Job = _jobs->Schedule(&job);
        }
        for (auto it = _retired.begin(); it != _retired.end();)
        {
            if ((*it)->Busy.load(std::memory_order_acquire))
                ++it;
            else
                it = _retired.erase(it);
        }
    }

    void AudioSystemImpl::RetireStream(AudioPlayID play)
    {
        auto it = _streams.find(play);
        if (it == _streams.end())
            return;
        std::unique_ptr<Stream> stream = std::move(it->second);
        _streams.erase(it);
        if (_backend && stream->BackendSound)
            _backend->DestroySound(stream->BackendSound);
        stream->BackendSound = 0;
        _retiredUnderruns += LoadAcquire(stream->Buffer.Underruns);
        _retired.push_back(std::move(stream));
    }

    void AudioSystemImpl::DropStreams()
    {
        std::vector<AudioPlayID> plays;
        for (const auto& [id, stream] : _streams)
            plays.push_back(id);
        for (AudioPlayID id : plays)
            RetireStream(id);
        for (auto& stream : _retired)
            if (_jobs && stream->Busy.load(std::memory_order_acquire))
                _jobs->Wait(stream->Job);
        _retired.clear();
    }

    void AudioSystemImpl::GetStreamStats(AudioStreamStats* stats) const
    {
        if (!stats || stats->Size < sizeof(AudioStreamStats))
            return;
        stats->Streams = static_cast<int32_t>(_streams.size());
        stats->BufferedBytes = 0;
        stats->Underruns = _retiredUnderruns;
        for (const auto& [id, stream] : _streams)
        {
            stats->BufferedBytes += stream->Samples.size() * sizeof(int16_t);
            stats->Underruns += std::atomic_ref<uint64_t>(const_cast<uint64_t&>(stream->Buffer.Underruns)).load(std::memory_order_acquire);
        }
        stats->Refills = _streamRefills;
        stats->BytesRead = _streamBytesRead.load(std::memory_order_relaxed);
    }

    void AudioSystemImpl::ForgetEmitterIfUnused(ActorID emitter)
    {
        if (!emitter)
            return;
        auto it = _emitters.find(emitter);
        if (it != _emitters.end() && --it->second <= 0)
            _emitters.erase(it);
    }

    void AudioSystemImpl::Update(float dt)
    {
        if (!_backend)
            return;
        _events.resize(EventBatch);
        for (;;)
        {
            int32_t count = _backend->DrainEvents(_events.data(), EventBatch);
            for (int32_t i = 0; i < count; ++i)
            {
                const AudioVoiceEvent& event = _events[i];
                if (event.Type == AudioVoiceEventType::Looped)
                    continue;
                auto it = _playOfVoice.find(event.Voice);
                if (it != _playOfVoice.end())
                    EndPlay(it->second);
            }
            if (count < EventBatch)
                break;
        }

        _raysLeft = static_cast<int32_t>(_raysPerFrame);
        _raysCast = 0;
        UpdateListener(dt);
        CollectPortals();
        UpdateReverb(dt);
        UpdateSources();
        for (auto& [id, state] : _plays)
        {
            ReadPose(state, dt, !IsHeld(state));
            state.Gain = GainOf(state);
        }
        UpdateAcoustics(dt);
        _raysLastFrame = _raysCast;
        for (auto& [id, state] : _plays)
            state.ReverbSend = ReverbSendOf(state);
        for (auto& [id, state] : _plays)
            state.Level = state.Volume * state.Gain * state.DirectGain * BusGain(state.BusIndex);
        if (IsClipBackend())
            SelectVoices(dt);
        _updates.clear();
        for (auto& [id, state] : _plays)
        {
            if (!state.Voice)
                continue;
            const AudioVoiceUpdate update = UpdateOf(state);
            if (std::memcmp(&update, &state.Sent, sizeof(update)) == 0)
                continue;
            state.Sent = update;
            _updates.push_back(update);
        }
        if (!_updates.empty())
            _backend->UpdateVoices(_updates.data(), static_cast<uint32_t>(_updates.size()));
        PumpStreams();
        _backend->Update(dt);
    }

    void AudioSystemImpl::SetResources(ResourceSystem* resources, ResourceTypeID clipType)
    {
        ReleaseClips();
        _resources = resources;
        _clipType = resources ? clipType : 0;
    }

    void AudioSystemImpl::ReleaseClips()
    {
        for (auto& [key, clip] : _clips)
        {
            DestroySound(clip.Sound);
            if (_resources)
                _resources->Release(_ownerModuleId, clip.Handle);
        }
        _clips.clear();
    }

    AudioSoundID AudioSystemImpl::LoadClip(const ResourceGUID* asset)
    {
        if (!asset || (asset->Hi == 0 && asset->Lo == 0) || !_resources || !_clipType)
            return 0;
        GuidKey key{ asset->Hi, asset->Lo };
        auto it = _clips.find(key);
        if (it != _clips.end())
        {
            if (!_resources->IsStale(it->second.Handle))
                return it->second.Sound;
            DestroySound(it->second.Sound);
            _resources->Release(_ownerModuleId, it->second.Handle);
            _clips.erase(it);
        }
        ResourceID id = {};
        id.File = *asset;
        ResourceHandle handle = _resources->Acquire(_ownerModuleId, _clipType, &id);
        if (_resources->GetState(handle) == ResourceState::Pending)
            _resources->Wait(handle);
        const auto* info = static_cast<const AudioClipInfo*>(_resources->GetData(handle));
        if (!info)
        {
            _resources->Release(_ownerModuleId, handle);
            return 0;
        }
        if (info->LoadType == AudioLoadType::Streamed)
        {
            AudioSoundID streamed = _nextSound++;
            Sound& sound = _sounds[streamed];
            sound.Desc.Size = sizeof(AudioSoundDesc);
            sound.Desc.Kind = AudioSoundKind::Clip;
            sound.Desc.FrameCount = info->FrameCount;
            sound.Desc.Channels = info->Channels;
            sound.Desc.SampleRate = info->SampleRate;
            sound.Desc.Format = AudioSampleFormat::Int16;
            sound.Name = info->EventId;
            sound.Streamed = true;
            sound.File = info->File;
            sound.SampleOffset = info->SampleOffset;
            _clips[key] = { handle, streamed, info };
            return streamed;
        }
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        desc.Kind = AudioSoundKind::Clip;
        desc.Name = info->EventId.c_str();
        desc.Samples = info->Samples.data();
        desc.FrameCount = info->FrameCount;
        desc.Channels = info->Channels;
        desc.SampleRate = info->SampleRate;
        desc.Format = AudioSampleFormat::Int16;
        AudioSoundID sound = AddSound(&desc, false);
        if (!sound)
        {
            _resources->Release(_ownerModuleId, handle);
            return 0;
        }
        _clips[key] = { handle, sound, info };
        return sound;
    }

    AudioPlayID AudioSystemImpl::PlayClip(const ResourceGUID* asset, const AudioPlayDesc* desc)
    {
        return PlayGuid(asset, desc, 0);
    }

    AudioPlayID AudioSystemImpl::PlayGuid(const ResourceGUID* asset, const AudioPlayDesc* desc, int depth)
    {
        if (!asset || (asset->Hi == 0 && asset->Lo == 0) || depth > 4)
            return 0;
        GuidKey key{ asset->Hi, asset->Lo };
        auto defined = _defined.find(key);
        if (defined != _defined.end())
            return PlayDefined(key, defined->second, desc);
        auto redirect = _redirects.find(key);
        if (redirect != _redirects.end())
            return PlayGuid(&redirect->second, desc, depth + 1);
        AudioSoundID sound = LoadClip(asset);
        if (!sound)
            return 0;
        const AudioClipInfo* info = _clips[key].Info;
        AudioPlayDesc play = desc && desc->Size >= sizeof(AudioPlayDesc) ? *desc : DefaultAudioPlay();
        play.Volume *= info->Volume;
        play.Pitch *= info->Pitch;
        if (info->Flags & AudioClipFlags::Loop)
            play.Flags = play.Flags | AudioPlayFlags::Loop;
        if ((info->Flags & AudioClipFlags::Spatial) && play.Emitter)
            play.Flags = play.Flags | AudioPlayFlags::Spatial;
        if (play.MinDistance <= 0.0f)
            play.MinDistance = info->MinDistance;
        if (play.MaxDistance <= 0.0f)
            play.MaxDistance = info->MaxDistance;
        if (!play.Bus || !*play.Bus)
            play.Bus = info->Bus.c_str();
        LimitPlaying(key, info->MaxPlaying);
        AudioPlayID id = Play(sound, &play);
        if (auto it = _plays.find(id); it != _plays.end())
        {
            it->second.OwnerHi = key.Hi;
            it->second.OwnerLo = key.Lo;
            it->second.EventVolume = info->Volume;
            it->second.EventPitch = info->Pitch;
            it->second.EventMinDistance = info->MinDistance;
            it->second.EventMaxDistance = info->MaxDistance;
        }
        return id;
    }

    void AudioSystemImpl::LimitPlaying(const GuidKey& key, uint32_t maxPlaying)
    {
        if (maxPlaying == 0)
            return;
        std::vector<AudioPlayID> playing;
        for (const auto& [id, state] : _plays)
            if (state.OwnerHi == key.Hi && state.OwnerLo == key.Lo)
                playing.push_back(id);
        std::sort(playing.begin(), playing.end());
        for (size_t i = 0; i + maxPlaying <= playing.size(); ++i)
            Stop(playing[i], 0.0f);
    }

    float AudioSystemImpl::Uniform(float a, float b)
    {
        if (b < a)
            std::swap(a, b);
        if (b - a <= 1e-6f)
            return a;
        return std::uniform_real_distribution<float>(a, b)(_random);
    }

    AudioPlayID AudioSystemImpl::PlayDefined(const GuidKey& key, const EventDef& def, const AudioPlayDesc* desc)
    {
        float total = 0.0f;
        for (const AudioVariation& v : def.Variations)
            total += (std::max)(v.Weight, 0.0f);
        if (total <= 0.0f)
            return 0;
        float pick = Uniform(0.0f, total);
        size_t chosen = def.Variations.size() - 1;
        for (size_t i = 0; i < def.Variations.size(); ++i)
        {
            float w = (std::max)(def.Variations[i].Weight, 0.0f);
            if (w > 0.0f && pick < w)
            {
                chosen = i;
                break;
            }
            pick -= w;
        }
        AudioSoundID sound = 0;
        size_t count = def.Variations.size();
        for (size_t step = 0; step < count && !sound; ++step)
        {
            size_t index = (chosen + step) % count;
            if (def.Variations[index].Weight <= 0.0f)
                continue;
            sound = LoadClip(&def.Variations[index].Clip);
            if (sound)
                chosen = index;
        }
        if (!sound)
            return 0;
        AudioPlayDesc play = desc && desc->Size >= sizeof(AudioPlayDesc) ? *desc : DefaultAudioPlay();
        float volume = Uniform(def.VolumeMin, def.VolumeMax);
        float pitch = Uniform(def.PitchMin, def.PitchMax);
        play.Volume *= volume;
        play.Pitch *= pitch;
        if (def.Flags & AudioEventFlags::Loop)
            play.Flags = play.Flags | AudioPlayFlags::Loop;
        if ((def.Flags & AudioEventFlags::Spatial) && play.Emitter)
            play.Flags = play.Flags | AudioPlayFlags::Spatial;
        if (play.MinDistance <= 0.0f)
            play.MinDistance = def.MinDistance;
        if (play.MaxDistance <= 0.0f)
            play.MaxDistance = def.MaxDistance;
        if (!play.Bus || !*play.Bus)
            play.Bus = def.Bus.c_str();
        LimitPlaying(key, def.MaxPlaying);
        AudioPlayID id = Play(sound, &play);
        if (auto it = _plays.find(id); it != _plays.end())
        {
            it->second.OwnerHi = key.Hi;
            it->second.OwnerLo = key.Lo;
            it->second.Variation = static_cast<int32_t>(chosen);
            it->second.EventVolume = volume;
            it->second.EventPitch = pitch;
            it->second.EventMinDistance = def.MinDistance;
            it->second.EventMaxDistance = def.MaxDistance;
        }
        return id;
    }

    bool AudioSystemImpl::DefineEvent(const ResourceGUID* id, const AudioEventDesc* desc)
    {
        if (!id || (id->Hi == 0 && id->Lo == 0))
            return false;
        GuidKey key{ id->Hi, id->Lo };
        auto old = _defined.find(key);
        if (old != _defined.end())
        {
            auto name = _eventNames.find(old->second.Name);
            if (name != _eventNames.end() && name->second.Hi == id->Hi && name->second.Lo == id->Lo)
                _eventNames.erase(name);
            _defined.erase(old);
        }
        if (!desc)
            return true;
        if (desc->Size < sizeof(AudioEventDesc) || (desc->VariationCount && !desc->Variations))
            return false;
        if (desc->Flags & AudioEventFlags::ClipEvent)
        {
            SetEventName(desc->Name, id);
            return true;
        }
        EventDef def;
        def.Name = desc->Name ? desc->Name : "";
        def.Flags = desc->Flags;
        def.VolumeMin = desc->VolumeMin;
        def.VolumeMax = desc->VolumeMax;
        def.PitchMin = desc->PitchMin;
        def.PitchMax = desc->PitchMax;
        def.MinDistance = desc->MinDistance;
        def.MaxDistance = desc->MaxDistance;
        def.MaxPlaying = desc->MaxPlaying;
        def.Bus = desc->Bus ? desc->Bus : "";
        def.Variations.assign(desc->Variations, desc->Variations + desc->VariationCount);
        if (!def.Name.empty())
            SetEventName(def.Name.c_str(), id);
        _defined[key] = std::move(def);
        return true;
    }

    void AudioSystemImpl::SetRedirect(const ResourceGUID* clip, const ResourceGUID* target)
    {
        if (!clip)
            return;
        GuidKey key{ clip->Hi, clip->Lo };
        if (!target || (target->Hi == 0 && target->Lo == 0))
            _redirects.erase(key);
        else
            _redirects[key] = *target;
    }

    bool AudioSystemImpl::GetEventDistances(const ResourceGUID* asset, float* minDistance, float* maxDistance, bool* spatial)
    {
        if (!asset)
            return false;
        GuidKey key{ asset->Hi, asset->Lo };
        for (int depth = 0; depth < 4 && !_defined.contains(key) && _redirects.contains(key); ++depth)
            key = { _redirects[key].Hi, _redirects[key].Lo };
        float nearest = 0.0f, furthest = 0.0f;
        bool is3D = false;
        if (auto it = _defined.find(key); it != _defined.end())
        {
            nearest = it->second.MinDistance;
            furthest = it->second.MaxDistance;
            is3D = (it->second.Flags & AudioEventFlags::Spatial) != 0;
        }
        else
        {
            const ResourceGUID clip = { key.Hi, key.Lo };
            if (!LoadClip(&clip))
                return false;
            const AudioClipInfo* info = _clips[key].Info;
            nearest = info->MinDistance;
            furthest = info->MaxDistance;
            is3D = (info->Flags & AudioClipFlags::Spatial) != 0;
        }
        if (minDistance)
            *minDistance = nearest > 0.0f ? nearest : DefaultMinDistance;
        if (maxDistance)
            *maxDistance = furthest > 0.0f ? furthest : DefaultMaxDistance;
        if (spatial)
            *spatial = is3D;
        return true;
    }

    bool AudioSystemImpl::GetPlayInfo(AudioPlayID play, AudioPlayInfo* info) const
    {
        auto it = _plays.find(play);
        if (it == _plays.end() || !info || info->Size < sizeof(AudioPlayInfo))
            return false;
        info->Variation = it->second.Variation;
        info->Sound = it->second.Sound;
        info->Volume = it->second.Volume;
        info->Pitch = it->second.Pitch;
        info->Event = ResourceGUID{ it->second.OwnerHi, it->second.OwnerLo };
        return true;
    }

    namespace
    {
        constexpr uint32_t TagTableHeader = MakeChunkTag('A', 'E', 'H', 'D');
        constexpr uint32_t TagTableEvents = MakeChunkTag('A', 'E', 'E', 'V');
        constexpr uint32_t TagTableVariations = MakeChunkTag('A', 'E', 'V', 'R');
        constexpr uint32_t TagTableRedirects = MakeChunkTag('A', 'E', 'R', 'D');
        constexpr uint32_t TagTableNames = MakeChunkTag('A', 'E', 'N', 'M');
        constexpr uint32_t TagTableBuses = MakeChunkTag('A', 'E', 'B', 'S');
        constexpr uint32_t EventRecordSize = 64;
        constexpr uint32_t VariationRecordSize = 24;
        constexpr uint32_t RedirectRecordSize = 32;

        template <typename T>
        T ReadAt(const uint8_t* data, uint64_t offset)
        {
            T value;
            std::memcpy(&value, data + offset, sizeof(value));
            return value;
        }
    }

    bool AudioSystemImpl::LoadEventTable(const void* data, uint64_t size)
    {
        if (ValidateChunkFile(data, size) != ChunkFileStatus::Valid)
            return false;
        const auto* bytes = static_cast<const uint8_t*>(data);
        ChunkView header, events, variations, redirects, names;
        if (!FindChunk(data, size, nullptr, TagTableHeader, &header) || header.Size < 16 || ReadAt<uint32_t>(bytes, header.Offset) != 1)
            return false;
        const uint32_t eventCount = ReadAt<uint32_t>(bytes, header.Offset + 4);
        const uint32_t variationCount = ReadAt<uint32_t>(bytes, header.Offset + 8);
        const uint32_t redirectCount = ReadAt<uint32_t>(bytes, header.Offset + 12);
        const bool hasEvents = FindChunk(data, size, nullptr, TagTableEvents, &events) && events.Size >= uint64_t(eventCount) * EventRecordSize;
        const bool hasVariations = variationCount == 0 || (FindChunk(data, size, nullptr, TagTableVariations, &variations) && variations.Size >= uint64_t(variationCount) * VariationRecordSize);
        const bool hasRedirects = redirectCount == 0 || (FindChunk(data, size, nullptr, TagTableRedirects, &redirects) && redirects.Size >= uint64_t(redirectCount) * RedirectRecordSize);
        if ((eventCount && !hasEvents) || !hasVariations || !hasRedirects || !FindChunk(data, size, nullptr, TagTableNames, &names))
            return false;
        ChunkView buses;
        const bool hasBuses = FindChunk(data, size, nullptr, TagTableBuses, &buses) && buses.Size >= uint64_t(eventCount) * 8;
        std::vector<ResourceGUID> ids;
        for (const auto& [key, def] : _defined)
            ids.push_back(ResourceGUID{ key.Hi, key.Lo });
        for (const ResourceGUID& id : ids)
            DefineEvent(&id, nullptr);
        _redirects.clear();
        _eventNames.clear();
        _warnedEvents.clear();
        for (uint32_t i = 0; i < eventCount; ++i)
        {
            const uint64_t at = events.Offset + uint64_t(i) * EventRecordSize;
            ResourceGUID id = ReadAt<ResourceGUID>(bytes, at);
            const uint32_t first = ReadAt<uint32_t>(bytes, at + 48);
            const uint32_t count = ReadAt<uint32_t>(bytes, at + 52);
            const uint32_t nameOffset = ReadAt<uint32_t>(bytes, at + 56);
            const uint32_t nameLength = ReadAt<uint32_t>(bytes, at + 60);
            if (uint64_t(first) + count > variationCount || uint64_t(nameOffset) + nameLength > names.Size)
                return false;
            std::string name(reinterpret_cast<const char*>(bytes + names.Offset + nameOffset), nameLength);
            std::vector<AudioVariation> list(count);
            for (uint32_t v = 0; v < count; ++v)
            {
                const uint64_t vat = variations.Offset + uint64_t(first + v) * VariationRecordSize;
                list[v].Clip = ReadAt<ResourceGUID>(bytes, vat);
                list[v].Weight = ReadAt<float>(bytes, vat + 16);
            }
            std::string bus;
            if (hasBuses)
            {
                const uint32_t busOffset = ReadAt<uint32_t>(bytes, buses.Offset + uint64_t(i) * 8);
                const uint32_t busLength = ReadAt<uint32_t>(bytes, buses.Offset + uint64_t(i) * 8 + 4);
                if (uint64_t(busOffset) + busLength <= names.Size)
                    bus.assign(reinterpret_cast<const char*>(bytes + names.Offset + busOffset), busLength);
            }
            AudioEventDesc desc = {};
            desc.Size = sizeof(AudioEventDesc);
            desc.Flags = ReadAt<uint32_t>(bytes, at + 16);
            desc.Name = name.c_str();
            desc.VolumeMin = ReadAt<float>(bytes, at + 20);
            desc.VolumeMax = ReadAt<float>(bytes, at + 24);
            desc.PitchMin = ReadAt<float>(bytes, at + 28);
            desc.PitchMax = ReadAt<float>(bytes, at + 32);
            desc.MinDistance = ReadAt<float>(bytes, at + 36);
            desc.MaxDistance = ReadAt<float>(bytes, at + 40);
            desc.MaxPlaying = ReadAt<uint32_t>(bytes, at + 44);
            desc.VariationCount = count;
            desc.Variations = list.data();
            desc.Bus = bus.c_str();
            DefineEvent(&id, &desc);
        }
        for (uint32_t i = 0; i < redirectCount; ++i)
        {
            const uint64_t at = redirects.Offset + uint64_t(i) * RedirectRecordSize;
            ResourceGUID clip = ReadAt<ResourceGUID>(bytes, at);
            ResourceGUID target = ReadAt<ResourceGUID>(bytes, at + 16);
            SetRedirect(&clip, &target);
        }
        xg::Log(MessageType::Info, "[Audio] Loaded %u audio event(s), %u redirect(s)", eventCount, redirectCount);
        return true;
    }

    void AudioSystemImpl::SetEventName(const char* name, const ResourceGUID* asset)
    {
        if (!name || !*name)
            return;
        if (!asset || (asset->Hi == 0 && asset->Lo == 0))
            _eventNames.erase(name);
        else
            _eventNames[name] = *asset;
        _warnedEvents.erase(name);
    }

    bool AudioSystemImpl::FindEvent(const char* name, ResourceGUID* asset) const
    {
        if (!name)
            return false;
        auto it = _eventNames.find(name);
        if (it == _eventNames.end())
            return false;
        if (asset)
            *asset = it->second;
        return true;
    }

    AudioPlayID AudioSystemImpl::PlayEvent(const char* name, const AudioPlayDesc* desc)
    {
        ResourceGUID asset = {};
        if (!FindEvent(name, &asset))
        {
            if (name && _warnedEvents.insert(name).second)
                xg::Log(MessageType::Warning, "[Audio] No audio event with the ID '%s'", name);
            return 0;
        }
        return PlayClip(&asset, desc);
    }
}
