// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests for the audio system: plays, emitters, buses, priorities and voice limits against a recording backend that
// acts as clip-based or event-based middleware, and the miniaudio backend rendered to a file whose levels are measured.

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <source_location>
#include <string>
#include <thread>
#include <tuple>
#include <unordered_map>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgAudio.h"
#include "xgAudioBackend.h"
#include "xgComponentData.h"
#include "xgJobs.h"
#include "xgLog.h"
#include "xgMoodZones.h"
#include "xgChunkFile.h"
#include "xgPhysics.h"
#include "xgRenderScene.h"
#include "xgResources.h"
#include "xgSceneDriver.h"

using namespace xg;
using verify::SceneRig;

namespace
{
    void Check(const char* style, const char* what, bool ok, std::source_location where = std::source_location::current())
    {
        verify::Report(ok, where.file_name(), static_cast<int>(where.line()), (std::string(style) + ": " + what).c_str());
    }

    class RecordingAudioBackend final : public AudioBackend
    {
    public:
        explicit RecordingAudioBackend(bool events) : _events(events) {}

        const char* GetName() const override { return _events ? "test.events" : "test.clips"; }
        AudioCaps GetCapabilities() const override { return _events ? AudioCaps::PlaysEvents | AudioCaps::OwnsMixer : AudioCaps::PlaysClips; }

        uint32_t CreateSound(const AudioSoundDesc* desc) override
        {
            ++Sounds;
            LastSoundName = desc->Name ? desc->Name : "";
            return _nextSound++;
        }
        void DestroySound(uint32_t) override { --Sounds; }

        uint32_t StartVoice(uint32_t, const AudioVoiceDesc* desc) override
        {
            ++Starts;
            LastStart = *desc;
            uint32_t voice = _nextVoice++;
            _parts[voice] = _events ? 2 : 1;
            return voice;
        }
        void StopVoice(uint32_t voice, float) override
        {
            ++Stops;
            Finish(voice);
        }
        void StopEmitter(uint64_t emitter, float) override { LastStoppedEmitter = emitter; }
        void ReleaseEmitter(uint64_t emitter) override
        {
            ++Releases;
            LastReleasedEmitter = emitter;
        }
        void UpdateVoices(const AudioVoiceUpdate* updates, uint32_t count) override
        {
            UpdateCalls += count;
            if (count)
                LastUpdate = updates[count - 1];
        }
        int32_t DrainEvents(AudioVoiceEvent* out, int32_t capacity) override
        {
            int32_t count = 0;
            while (count < capacity && !_pending.empty())
            {
                out[count++] = _pending.front();
                _pending.erase(_pending.begin());
            }
            return count;
        }
        void SetListener(const AudioListenerPose*) override { ++ListenerCalls; }
        void SetParameter(uint32_t voice, const char* name, float value) override
        {
            LastParameterVoice = voice;
            LastParameter = name ? name : "";
            LastParameterValue = value;
        }
        void SetBuses(const AudioBusDesc* buses, uint32_t count) override
        {
            Buses.clear();
            for (uint32_t i = 0; i < count; ++i)
                Buses[buses[i].Name] = buses[i].Volume;
        }
        void SetVoicePaused(uint32_t, bool paused) override { PausedVoices += paused ? 1 : -1; }
        uint64_t GetVoiceFrame(uint32_t) const override { return VoiceFrame; }
        int32_t GetBusLevels(AudioBusLevel*, int32_t) override { return 0; }
        void SetReverb(const AudioReverbDesc* reverb) override { Decay = reverb->DecaySeconds; }
        void SetPaused(bool) override {}
        void Update(float) override { ++Updates; }
        void GetStats(AudioBackendStats* stats) const override
        {
            stats->Voices = static_cast<int32_t>(_parts.size());
            stats->Sounds = Sounds;
            stats->Load = 0.0f;
        }

        // One of the sounds a voice started ends by itself; the voice finishes with its last sound.
        void EndPart(uint32_t voice)
        {
            auto it = _parts.find(voice);
            if (it != _parts.end() && --it->second <= 0)
                Finish(voice);
        }

        int32_t VoiceCount() const { return static_cast<int32_t>(_parts.size()); }

        std::unordered_map<std::string, float> Buses;
        float Decay = 0.0f;
        int32_t PausedVoices = 0;
        uint64_t VoiceFrame = 0;
        int32_t Sounds = 0;
        int32_t Starts = 0;
        int32_t Stops = 0;
        int32_t Releases = 0;
        int32_t Updates = 0;
        int32_t ListenerCalls = 0;
        uint32_t UpdateCalls = 0;
        uint64_t LastStoppedEmitter = 0;
        uint64_t LastReleasedEmitter = 0;
        uint32_t LastParameterVoice = 0;
        float LastParameterValue = 0.0f;
        std::string LastParameter;
        std::string LastSoundName;
        AudioVoiceDesc LastStart = {};
        AudioVoiceUpdate LastUpdate = {};

    private:
        void Finish(uint32_t voice)
        {
            if (_parts.erase(voice))
                _pending.push_back({ voice, AudioVoiceEventType::Finished });
        }

        bool _events = false;
        uint32_t _nextSound = 1;
        uint32_t _nextVoice = 100;
        std::unordered_map<uint32_t, int32_t> _parts;
        std::vector<AudioVoiceEvent> _pending;
    };

    bool Near(const float* a, float x, float y, float z)
    {
        return std::fabs(a[0] - x) < 1e-4f && std::fabs(a[1] - y) < 1e-4f && std::fabs(a[2] - z) < 1e-4f;
    }

    void RunStyle(SceneRig& rig, AudioSystem* audio, bool events)
    {
        const char* style = events ? "events" : "clips";
        RecordingAudioBackend backend(events);
        audio->SetBackend(&backend);
        Check(style, "available", audio->IsAvailable() && std::strcmp(audio->GetBackendName(), backend.GetName()) == 0);

        static const float samples[64] = {};
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        if (events)
        {
            desc.Kind = AudioSoundKind::Event;
            desc.Name = "door_open";
        }
        else
        {
            desc.Kind = AudioSoundKind::Clip;
            desc.Name = "step";
            desc.Samples = samples;
            desc.FrameCount = 64;
            desc.Channels = 1;
            desc.SampleRate = 48000;
            desc.Format = AudioSampleFormat::Float32;
        }
        AudioSoundID sound = audio->CreateSound(&desc);
        Check(style, "sound created in the backend", sound != 0 && backend.Sounds == 1 && backend.LastSoundName == desc.Name);

        AudioSoundDesc other = desc;
        other.Kind = events ? AudioSoundKind::Clip : AudioSoundKind::Event;
        other.Name = "other";
        other.Samples = samples;
        other.FrameCount = 64;
        other.Channels = 1;
        other.SampleRate = 48000;
        other.Format = AudioSampleFormat::Float32;
        AudioSoundID unsupported = audio->CreateSound(&other);
        Check(style, "the other style's sound is kept but not sent, and doesn't play", unsupported != 0 && backend.Sounds == 1 && audio->Play(unsupported, nullptr) == 0);
        audio->DestroySound(unsupported);

        HierarchyNode* actor = rig.CreateActor(1.0f, 2.0f, 3.0f);
        AudioPlayDesc play = DefaultAudioPlay();
        play.Flags = AudioPlayFlags::Spatial;
        play.Emitter = actor->Id;
        play.Volume = 0.5f;
        play.MinDistance = 1000.0f;
        play.MaxDistance = 2000.0f;
        AudioPlayID handle = audio->Play(sound, &play);
        Check(style, "play starts one voice with the emitter at the actor",
              handle != 0 && backend.Starts == 1 && backend.LastStart.Emitter == actor->Id && Near(backend.LastStart.Position, 1.0f, 2.0f, 3.0f) &&
                  backend.LastStart.Volume == 0.5f);

        AudioStats stats = {};
        stats.Size = sizeof(AudioStats);
        audio->GetStats(&stats);
        Check(style, "one handle per play", stats.Plays == 1 && stats.Emitters == 1 && audio->IsPlaying(handle));

        rig.MoveActor(actor->Id, 4.0f, 5.0f, 6.0f);
        audio->Update(0.5f);
        Check(style, "update follows the emitter",
              backend.UpdateCalls == 1 && backend.LastUpdate.Emitter == actor->Id && Near(backend.LastUpdate.Position, 4.0f, 5.0f, 6.0f) &&
                  Near(backend.LastUpdate.Velocity, 6.0f, 6.0f, 6.0f) && backend.Updates == 1);
        audio->Update(0.5f);
        Check(style, "the velocity goes back to 0 when the emitter stops", backend.UpdateCalls == 2 && Near(backend.LastUpdate.Velocity, 0.0f, 0.0f, 0.0f));
        audio->Update(0.5f);
        Check(style, "no update while the emitter stands still", backend.UpdateCalls == 2 && backend.Updates == 3);

        audio->SetParameter(handle, "speed", 3.0f);
        Check(style, "parameter goes to the play's voice", backend.LastParameterVoice == 100 && backend.LastParameter == "speed");

        audio->Stop(handle, 0.0f);
        audio->GetStats(&stats);
        Check(style, "stop", backend.Stops == 1 && !audio->IsPlaying(handle) && stats.Plays == 0 && stats.Emitters == 0);

        AudioPlayID ends = audio->Play(sound, &play);
        if (events)
        {
            backend.EndPart(101);
            audio->Update(0.0f);
            Check(style, "an event that started two sounds plays on after the first ends", audio->IsPlaying(ends));
            backend.EndPart(101);
            audio->Update(0.0f);
            Check(style, "and finishes with the second", !audio->IsPlaying(ends));
        }
        else
        {
            backend.EndPart(101);
            audio->Update(0.0f);
            Check(style, "a finished voice ends its play", !audio->IsPlaying(ends));
        }

        AudioPlayID first = audio->Play(sound, &play);
        AudioPlayID second = audio->Play(sound, &play);
        AudioPlayDesc flat = play;
        flat.Emitter = 0;
        flat.Flags = AudioPlayFlags::None;
        AudioPlayID unrelated = audio->Play(sound, &flat);
        Check(style, "a 2D play carries no emitter", backend.LastStart.Emitter == 0);
        rig.Graph().DestroyNode(actor);
        Check(style, "destroying the actor releases its emitter and ends its plays",
              backend.Releases == 1 && backend.LastReleasedEmitter == play.Emitter && !audio->IsPlaying(first) && !audio->IsPlaying(second) &&
                  audio->IsPlaying(unrelated));

        HierarchyNode* quiet = rig.CreateActor(0.0f, 0.0f, 0.0f);
        rig.Graph().DestroyNode(quiet);
        Check(style, "an actor that never played isn't released", backend.Releases == 1);

        audio->DestroySound(sound);
        audio->GetStats(&stats);
        Check(style, "destroying the sound stops its plays", !audio->IsPlaying(unrelated) && stats.Plays == 0 && stats.Sounds == 0 && backend.Sounds == 0);

        audio->SetBackend(nullptr);
        Check(style, "detached", !audio->IsAvailable() && audio->GetBackendName()[0] == 0);
    }

    int32_t VoicesOf(AudioSystem* audio, int32_t bus)
    {
        std::vector<AudioBusStatus> status(static_cast<size_t>(audio->GetBusStatus(nullptr, 0)));
        audio->GetBusStatus(status.data(), static_cast<int32_t>(status.size()));
        return status[bus].Voices;
    }

    AudioPlayStatus StatusOf(AudioSystem* audio, AudioPlayID play)
    {
        std::vector<AudioVoiceInfo> voices(static_cast<size_t>(audio->GetVoices(nullptr, 0)));
        audio->GetVoices(voices.data(), static_cast<int32_t>(voices.size()));
        for (const AudioVoiceInfo& voice : voices)
            if (voice.Play == play)
                return voice.Status;
        return AudioPlayStatus::OverLimit;
    }

    void ApplyBuses(AudioSystem* audio, uint32_t maxVoices, const std::vector<AudioBusSettings>& buses)
    {
        AudioMixerSettings settings = { sizeof(AudioMixerSettings), maxVoices, buses.data(), static_cast<uint32_t>(buses.size()), DefaultOcclusionRays, ~0u, 0 };
        audio->ApplyMixer(&settings);
    }

    void RunMixer(AudioSystem* audio)
    {
        const char* style = "mixer";
        RecordingAudioBackend backend(false);
        audio->SetBackend(&backend);
        static const float samples[48000] = {};
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        desc.Kind = AudioSoundKind::Clip;
        desc.Name = "tone";
        desc.Samples = samples;
        desc.FrameCount = 48000;
        desc.Channels = 1;
        desc.SampleRate = 48000;
        desc.Format = AudioSampleFormat::Float32;
        const AudioSoundID sound = audio->CreateSound(&desc);
        AudioPlayDesc loop = DefaultAudioPlay();
        loop.Flags = AudioPlayFlags::Loop;

        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 0.5f, 0, 0, AudioBusFull::StopOldest },
                                { "Steps", "Effects", 1.0f, 0, 2, AudioBusFull::StopOldest }, { "Voice", "Nowhere", 1.0f, 0, 0, AudioBusFull::StopOldest } });
        Check(style, "buses reach the backend", backend.Buses.size() == 4 && backend.Buses["Effects"] == 0.5f);
        audio->SetBusVolume("Effects", 0.5f);
        Check(style, "a game's bus volume multiplies the mixer's", backend.Buses["Effects"] == 0.25f && audio->GetBusVolume("Effects") == 0.5f);
        audio->SetBusVolume("Effects", 1.0f);

        std::vector<AudioPlayID> plays;
        bool within = true;
        for (int i = 0; i < 500; ++i)
        {
            plays.push_back(audio->Play(sound, &loop));
            within &= backend.VoiceCount() <= 64;
        }
        for (int i = 0; i < 10; ++i)
        {
            audio->Update(0.016f);
            within &= backend.VoiceCount() <= 64;
        }
        AudioStats stats = {};
        stats.Size = sizeof(AudioStats);
        audio->GetStats(&stats);
        Check(style, "500 plays stay within 64 voices", within && stats.Plays == 500 && backend.VoiceCount() == 64 && VoicesOf(audio, 0) == 64);
        const int32_t starts = backend.Starts;
        for (int i = 0; i < 10; ++i)
            audio->Update(0.016f);
        Check(style, "equal plays don't swap voices", backend.Starts == starts);

        AudioPlayDesc important = loop;
        important.Priority = 0;
        const AudioPlayID top = audio->Play(sound, &important);
        audio->Update(0.016f);
        Check(style, "an important play takes a voice", StatusOf(audio, top) == AudioPlayStatus::Playing && backend.VoiceCount() == 64);
        backend.VoiceFrame = 1000;
        important.Priority = 0;
        for (int i = 0; i < 64; ++i)
            plays.push_back(audio->Play(sound, &important));
        audio->Update(0.0f);
        audio->Update(0.5f);
        for (size_t i = 500; i < plays.size(); ++i)
            audio->Stop(plays[i], 0.0f);
        audio->Update(0.0f);
        Check(style, "a play heard again starts where it would be", backend.LastStart.StartFrame > 0);
        audio->Stop(top, 0.0f);
        for (AudioPlayID play : plays)
            audio->Stop(play, 0.0f);
        Check(style, "stopping them ends every voice", backend.VoiceCount() == 0);

        AudioPlayDesc once = DefaultAudioPlay();
        once.Volume = 0.0f;
        const AudioPlayID silent = audio->Play(sound, &once);
        audio->Update(0.0f);
        Check(style, "a silent play is virtual", StatusOf(audio, silent) == AudioPlayStatus::Silent && backend.VoiceCount() == 0);
        backend.VoiceFrame = 0;
        audio->Update(0.4f);
        const bool still = audio->IsPlaying(silent);
        audio->Update(0.7f);
        Check(style, "and ends in time", still && !audio->IsPlaying(silent));

        loop.Bus = "Steps";
        const AudioPlayID a = audio->Play(sound, &loop);
        loop.Volume = 0.5f;
        const AudioPlayID b = audio->Play(sound, &loop);
        loop.Volume = 1.0f;
        const AudioPlayID c = audio->Play(sound, &loop);
        audio->Update(0.0f);
        Check(style, "a full bus stops its oldest", !audio->IsPlaying(a) && audio->IsPlaying(b) && audio->IsPlaying(c) && VoicesOf(audio, 2) == 2 && VoicesOf(audio, 1) == 2);
        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest },
                                { "Steps", "Effects", 1.0f, 0, 2, AudioBusFull::DontPlay } });
        Check(style, "or refuses the new one", audio->Play(sound, &loop) == 0);
        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest },
                                { "Steps", "Effects", 1.0f, 0, 2, AudioBusFull::StopQuietest } });
        const AudioPlayID d = audio->Play(sound, &loop);
        audio->Update(0.0f);
        Check(style, "or stops its quietest", !audio->IsPlaying(b) && audio->IsPlaying(c) && audio->IsPlaying(d));

        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest },
                                { "Music", "Master", 1.0f, AudioBusFlags::Solo, 0, AudioBusFull::StopOldest } });
        audio->Update(0.0f);
        Check(style, "solo silences the other buses", StatusOf(audio, c) == AudioPlayStatus::Silent && backend.VoiceCount() == 0);
        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest } });
        audio->Update(0.0f);
        Check(style, "a play whose bus is gone uses Effects or Master", StatusOf(audio, c) == AudioPlayStatus::Playing && backend.VoiceCount() == 2);

        AudioPlayDesc preview = loop;
        preview.Bus = nullptr;
        preview.Flags = AudioPlayFlags::Loop | AudioPlayFlags::Preview;
        const AudioPlayID previewed = audio->Play(sound, &preview);
        audio->SetSceneState(AudioSceneState::Playing);
        audio->SetSceneState(AudioSceneState::Paused);
        Check(style, "pausing the scene holds its plays, not previews", backend.PausedVoices == 2 && StatusOf(audio, c) == AudioPlayStatus::Paused && StatusOf(audio, previewed) == AudioPlayStatus::Playing);
        audio->SetSceneState(AudioSceneState::Stopped);
        Check(style, "stopping it ends them, not previews", !audio->IsPlaying(c) && !audio->IsPlaying(d) && audio->IsPlaying(previewed));
        audio->SetSceneState(AudioSceneState::Playing);
        audio->DestroySound(sound);
        audio->SetBackend(nullptr);
    }

    // One second per step into the XG_AUDIO_RENDER file, through the miniaudio backend: a tone at the listener's left, right,
    // near, far, facing away with a cone, coming closer fast, held for its second half, on a quiet bus, and in 2D.
    void PlayRender(SceneRig& rig, AudioSystem* audio)
    {
        std::vector<float> tone(48000);
        for (size_t i = 0; i < tone.size(); ++i)
            tone[i] = 0.5f * std::sin(static_cast<float>(i) * 440.0f * 6.2831853f / 48000.0f);
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        desc.Kind = AudioSoundKind::Clip;
        desc.Name = "tone";
        desc.Samples = tone.data();
        desc.FrameCount = tone.size();
        desc.Channels = 1;
        desc.SampleRate = 48000;
        desc.Format = AudioSampleFormat::Float32;
        const AudioSoundID sound = audio->CreateSound(&desc);
        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest },
                                { "Quiet", "Effects", 0.25f, 0, 0, AudioBusFull::StopOldest } });
        AudioListenerPose pose = {};
        pose.Forward[2] = 1.0f;
        pose.Up[1] = 1.0f;
        audio->SetListener(&pose);
        static const float places[9][3] = { { -5, 0, 0 }, { 5, 0, 0 }, { 0, 0, 2 }, { 0, 0, 20 }, { 0, 0, 2 }, { 0, 0, 40 }, { 0, 0, 2 }, { 0, 0, 2 }, { -5, 0, 0 } };
        for (int step = 0; step < 9; ++step)
        {
            HierarchyNode* actor = rig.CreateActor(places[step][0], places[step][1], places[step][2]);
            AudioPlayDesc play = DefaultAudioPlay();
            play.Emitter = actor->Id;
            play.Flags = AudioPlayFlags::Loop | AudioPlayFlags::Spatial;
            play.MaxDistance = 100.0f;
            if (step == 4)
            {
                play.ConeInner = 60.0f;
                play.ConeOuter = 120.0f;
                play.ConeVolume = 0.1f;
            }
            if (step == 7)
                play.Bus = "Quiet";
            if (step == 8)
                play.SpatialBlend = 0.0f;
            const AudioPlayID id = audio->Play(sound, &play);
            for (int frame = 0; frame < 50; ++frame)
            {
                if (step == 5)
                    rig.MoveActor(actor->Id, 0.0f, 0.0f, 40.0f - 34.0f * static_cast<float>(frame) / 50.0f);
                if (step == 6 && frame == 25)
                    audio->SetPlayPaused(id, true);
                audio->Update(0.02f);
            }
            rig.Graph().DestroyNode(actor);
        }
        std::vector<AudioPlayID> many;
        AudioPlayDesc quiet = DefaultAudioPlay();
        quiet.Volume = 0.01f;
        quiet.Flags = AudioPlayFlags::Loop;
        for (int i = 0; i < 500; ++i)
            many.push_back(audio->Play(sound, &quiet));
        int32_t most = 0;
        for (int frame = 0; frame < 50; ++frame)
        {
            audio->Update(0.02f);
            AudioStats stats = {};
            stats.Size = sizeof(AudioStats);
            audio->GetStats(&stats);
            most = (std::max)(most, stats.BackendVoices);
        }
        Check("render", "500 sources stay within 64 backend voices", most == 64);
        audio->DestroySound(sound);
    }

    struct Rendered
    {
        std::vector<float> Left;
        std::vector<float> Right;

        // Loudness (RMS) of one side between two times in seconds.
        float Level(const std::vector<float>& side, float from, float to) const
        {
            double sum = 0.0;
            const size_t begin = static_cast<size_t>(from * 48000.0f);
            const size_t end = (std::min)(static_cast<size_t>(to * 48000.0f), side.size());
            for (size_t i = begin; i < end; ++i)
                sum += static_cast<double>(side[i]) * side[i];
            return end > begin ? static_cast<float>(std::sqrt(sum / static_cast<double>(end - begin))) : 0.0f;
        }

        float Hertz(float from, float to) const
        {
            int rises = 0;
            const size_t end = (std::min)(static_cast<size_t>(to * 48000.0f), Left.size());
            for (size_t i = static_cast<size_t>(from * 48000.0f) + 1; i < end; ++i)
                rises += Left[i - 1] < 0.0f && Left[i] >= 0.0f;
            return static_cast<float>(rises) / (to - from);
        }

        float LargestJump() const
        {
            float jump = 0.0f;
            for (size_t i = 1; i < Left.size(); ++i)
                jump = (std::max)({ jump, std::fabs(Left[i] - Left[i - 1]), std::fabs(Right[i] - Right[i - 1]) });
            return jump;
        }
    };

    // Reads the 16-bit stereo WAV the backend writes.
    bool ReadRendered(const std::filesystem::path& path, Rendered& out)
    {
        std::ifstream file(path, std::ios::binary);
        const std::vector<char> data((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
        for (size_t at = 12; at + 8 <= data.size();)
        {
            uint32_t size = 0;
            std::memcpy(&size, &data[at + 4], sizeof(size));
            if (std::memcmp(&data[at], "data", 4) == 0)
            {
                const size_t end = (std::min)(at + 8 + static_cast<size_t>(size), data.size());
                for (size_t i = at + 8; i + 4 <= end; i += 4)
                {
                    int16_t frame[2] = {};
                    std::memcpy(frame, &data[i], sizeof(frame));
                    out.Left.push_back(static_cast<float>(frame[0]) / 32768.0f);
                    out.Right.push_back(static_cast<float>(frame[1]) / 32768.0f);
                }
                return !out.Left.empty();
            }
            at += 8 + static_cast<size_t>(size) + (size & 1u);
        }
        return false;
    }

    void SetEnvironment(const char* name, const char* value)
    {
#if defined(_WIN32)
        _putenv_s(name, value);
#else
        setenv(name, value, 1);
#endif
    }

    void RunRender(SceneRig& rig, AudioSystem* audio)
    {
        SceneDriver* driver = rig.Get<SceneDriver>();
        const std::filesystem::path path = std::filesystem::temp_directory_path() / "xgVerify.audio.wav";
        SetEnvironment("XG_AUDIO_RENDER", path.string().c_str());
        const bool loaded = driver && driver->SetAudioBackend("xgAudioMiniaudio");
        Check("render", "the miniaudio backend loads", loaded && audio->IsAvailable());
        if (!loaded)
            return;
        PlayRender(rig, audio);
        driver->SetAudioBackend(nullptr);
        SetEnvironment("XG_AUDIO_RENDER", "");

        Rendered sound;
        const bool read = ReadRendered(path, sound);
        std::error_code ignored;
        std::filesystem::remove(path, ignored);
        Check("render", "the file has a sound", read);
        if (!read)
            return;
        const auto left = [&](int step, float from = 0.2f, float to = 0.8f) { return sound.Level(sound.Left, step + from, step + to); };
        const auto right = [&](int step, float from = 0.2f, float to = 0.8f) { return sound.Level(sound.Right, step + from, step + to); };
        Check("render", "a source on the left is louder on the left", left(0) > 3.0f * right(0));
        Check("render", "a source on the right is louder on the right", right(1) > 3.0f * left(1));
        Check("render", "both sides mirror each other", std::fabs(left(0) - right(1)) < 0.01f * left(0));
        Check("render", "ten times as far is a tenth as loud", std::fabs(left(3) / left(2) - 0.1f) < 0.02f);
        Check("render", "outside its cone a source keeps the cone volume", std::fabs(left(4) / left(2) - 0.1f) < 0.02f);
        const float hertz = sound.Hertz(5.3f, 5.9f);
        Check("render", "a source coming closer at 34 m/s sounds higher", hertz > 480.0f && hertz < 496.0f);
        Check("render", "a paused play is silent, and was heard before", left(6, 0.1f, 0.4f) > 0.01f && left(6, 0.7f, 0.95f) < 0.0005f);
        Check("render", "a bus at a quarter is a quarter as loud", std::fabs(left(7) / left(2) - 0.25f) < 0.02f);
        Check("render", "a 2D play ignores its position", std::fabs(left(8) - right(8)) < 0.001f && std::fabs(left(8) - 0.3536f) < 0.01f);
        Check("render", "nothing clicks", sound.LargestJump() < 0.1f);
    }

    AudioSoundID MakeSound(AudioSystem* audio, const std::vector<float>& samples)
    {
        AudioSoundDesc desc = {};
        desc.Size = sizeof(AudioSoundDesc);
        desc.Kind = AudioSoundKind::Clip;
        desc.Name = "walls";
        desc.Samples = samples.data();
        desc.FrameCount = samples.size();
        desc.Channels = 1;
        desc.SampleRate = 48000;
        desc.Format = AudioSampleFormat::Float32;
        return audio->CreateSound(&desc);
    }

    ActorID AddWall(SceneRig& rig, float x, float z, float width, uint32_t layer = 0)
    {
        const ActorID actor = rig.CreateActor(x, 0.0f, z)->Id;
        auto* wall = static_cast<ColliderShapeData*>(rig.Get<ComponentDataRegistry>()->Add(rig.Get<PhysicsSystem>()->GetColliderShapeType(), actor));
        *wall = {};
        wall->Shape = ColliderPrimitive::Box;
        wall->Size[0] = width;
        wall->Size[1] = 6.0f;
        wall->Size[2] = 0.2f;
        rig.Graph().SetLayer(actor, layer);
        return actor;
    }

    void Step(SceneRig& rig)
    {
        const FrameEvent step = { FramePhase::FixedStep, 1.0f / 60.0f, 0u, 0u, nullptr };
        rig.Get<SceneDriver>()->OnFrame(&step);
    }

    // Walls between a listener at 0 and a source 10 m ahead. Without materials each lets 0.1, 0.05 and 0.03 through.
    void RunWalls(SceneRig& rig, AudioSystem* audio)
    {
        const char* style = "walls";
        PhysicsSystem* physics = rig.Get<PhysicsSystem>();
        SceneDriver* driver = rig.Get<SceneDriver>();
        if (!XG_VERIFY("walls: the Jolt backend loads", physics && driver->SetPhysicsBackend("xgPhysicsJolt")))
            return;
        RecordingAudioBackend backend(false);
        audio->SetBackend(&backend);
        const AudioSoundID sound = MakeSound(audio, std::vector<float>(48000));
        AudioListenerPose pose = {};
        pose.Forward[2] = 1.0f;
        pose.Up[1] = 1.0f;
        audio->SetListener(&pose);
        HierarchyNode* source = rig.CreateActor(0.0f, 0.0f, 10.0f);
        AudioPlayDesc desc = DefaultAudioPlay();
        desc.Emitter = source->Id;
        desc.Flags = AudioPlayFlags::Loop | AudioPlayFlags::Spatial;
        desc.MaxDistance = 200.0f;
        const auto start = [&](AudioPlayFlags extra = AudioPlayFlags::None, float radius = 0.0f)
        {
            AudioPlayDesc play = desc;
            play.Flags = play.Flags | extra;
            play.SourceRadius = radius;
            return audio->Play(sound, &play);
        };
        const auto read = [&](AudioPlayID play)
        {
            AudioAcoustics acoustics = {};
            acoustics.Size = sizeof(AudioAcoustics);
            audio->GetAcoustics(play, &acoustics);
            return acoustics;
        };
        const auto near_ = [](float a, float b) { return std::fabs(a - b) <= 0.002f * (std::max)(1.0f, std::fabs(b)); };

        audio->Update(0.02f);
        const AudioPlayID play = start();
        AudioAcoustics clear = read(play);
        Check(style, "nothing in the way is clear", clear.RayCount == 1 && clear.DirectGain == 1.0f && clear.LowPassHz == 0.0f && clear.Walls == 0);

        const ActorID wall = AddWall(rig, 0.0f, 5.0f, 8.0f);
        Step(rig);
        audio->Update(0.02f);
        const float easing = read(play).DirectGain;
        for (int i = 0; i < 100; ++i)
            audio->Update(0.02f);
        const AudioAcoustics one = read(play);
        Check(style, "a wall that appears is eased in", easing < 0.95f && easing > 0.5f);
        Check(style, "it lets the square root of its low band through", one.Walls == 1 && near_(one.DirectGain, std::sqrt(0.1f)));
        Check(style, "and dulls by the drop to the high band", near_(one.LowPassHz, 20000.0f * std::sqrt(0.3f)));
        Check(style, "the backend gets it", near_(backend.LastUpdate.Acoustics.DirectGain, one.DirectGain) && near_(backend.LastUpdate.Acoustics.LowPassHz, one.LowPassHz));
        const uint32_t calls = backend.UpdateCalls;
        audio->Update(0.02f);
        Check(style, "a steady wall sends nothing", backend.UpdateCalls == calls);

        const AudioPlayID late = start();
        Check(style, "a play that starts behind it is quiet at once", near_(backend.LastStart.Acoustics.DirectGain, std::sqrt(0.1f)));
        audio->Stop(late, 0.0f);
        const AudioPlayID blocked = start(AudioPlayFlags::NoTransmission);
        const AudioPlayID open = start(AudioPlayFlags::NoOcclusion);
        audio->Update(0.02f);
        Check(style, "without transmission a wall blocks it all", read(blocked).DirectGain == 0.0f && StatusOf(audio, blocked) == AudioPlayStatus::Silent);
        Check(style, "without occlusion it changes nothing", read(open).RayCount == 0 && StatusOf(audio, open) == AudioPlayStatus::Playing);
        audio->Stop(blocked, 0.0f);
        audio->Stop(open, 0.0f);

        const ActorID second = AddWall(rig, 0.0f, 7.0f, 8.0f, 3);
        Step(rig);
        const AudioPlayID behindTwo = start();
        const AudioAcoustics two = read(behindTwo);
        Check(style, "two walls let less through than one", two.Walls == 2 && near_(two.DirectGain, 0.1f) && two.LowPassHz < one.LowPassHz);
        audio->Stop(behindTwo, 0.0f);
        const AudioBusSettings master = { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest };
        AudioMixerSettings mixer = { sizeof(AudioMixerSettings), 64, &master, 1, 64, ~(1u << 3), 0 };
        audio->ApplyMixer(&mixer);
        const AudioPlayID masked = start();
        Check(style, "a layer left out is no wall", read(masked).Walls == 1);
        audio->Stop(masked, 0.0f);

        rig.MoveActor(second, 100.0f, 0.0f, 0.0f);
        rig.MoveActor(wall, 4.0f, 0.0f, 5.0f);
        Step(rig);
        audio->Update(0.02f);
        const AudioPlayID point = start();
        const AudioPlayID wide = start(AudioPlayFlags::None, 2.0f);
        const AudioAcoustics edge = read(wide);
        Check(style, "a wide source at a wall's edge is heard in part", edge.RayCount == 5 && edge.DirectGain > read(point).DirectGain + 0.1f && edge.DirectGain < 0.99f);
        audio->Stop(point, 0.0f);
        audio->Stop(wide, 0.0f);

        rig.MoveActor(wall, 100.0f, 0.0f, 5.0f);
        const ActorID shell = AddWall(rig, 0.0f, 9.0f, 4.0f);
        auto* body = static_cast<RigidBodyData*>(rig.Get<ComponentDataRegistry>()->Add(physics->GetRigidBodyType(), shell));
        *body = {};
        body->MotionType = PhysicsMotionType::Kinematic;
        rig.Get<TransformSystem>()->SetParent(source->Id, shell, true);
        Step(rig);
        const AudioPlayID carried = start();
        Check(style, "the body that carries a source isn't in its way", read(carried).RayCount == 1 && read(carried).Walls == 0);
        audio->Stop(carried, 0.0f);
        rig.Get<TransformSystem>()->SetParent(source->Id, 0, true);
        const AudioPlayID apart = start();
        Check(style, "once apart it is", read(apart).Walls == 1);
        audio->Stop(apart, 0.0f);
        for (int i = 0; i < 100; ++i)
            audio->Update(0.02f);

        mixer.RaysPerFrame = 4;
        audio->ApplyMixer(&mixer);
        audio->Update(0.02f);
        std::vector<AudioPlayID> many;
        for (int i = 0; i < 20; ++i)
            many.push_back(start());
        const auto traced = [&] { return std::count_if(many.begin(), many.end(), [&](AudioPlayID id) { return read(id).RayCount > 0; }); };
        audio->Update(0.02f);
        const auto soon = traced();
        for (int i = 0; i < 6; ++i)
            audio->Update(0.02f);
        Check(style, "the ray budget is kept, and every play gets its turn", soon < 20 && traced() == 20);
        for (AudioPlayID id : many)
            audio->Stop(id, 0.0f);

        const float brick[3] = { 0.015f, 0.015f, 0.015f };
        audio->SetPlayTransmission(play, brick);
        for (int i = 0; i < 100; ++i)
            audio->Update(0.02f);
        Check(style, "a play can be given a wall of its own", near_(backend.LastUpdate.Acoustics.DirectGain, std::sqrt(0.015f)) && backend.LastUpdate.Acoustics.LowPassHz == 0.0f);
        const AudioPlayID fresh = start(AudioPlayFlags::NoOcclusion);
        audio->SetPlayTransmission(fresh, brick);
        audio->Stop(play, 0.0f);
        audio->Update(0.0f);
        Check(style, "at once when nothing of it was heard", near_(backend.LastUpdate.Acoustics.DirectGain, std::sqrt(0.015f)));
        audio->DestroySound(sound);
        audio->SetBackend(nullptr);
        for (ActorID actor : { wall, second, shell, source->Id })
            rig.Graph().DestroyNode(static_cast<HierarchyNode*>(rig.Graph().GetNode(actor)));
        driver->SetPhysicsBackend(nullptr);
        ApplyBuses(audio, 64, {});
    }

    // Two seconds each of noise through walls of other materials, then a tone behind a door that opens.
    void RunWallRender(SceneRig& rig, AudioSystem* audio)
    {
        SceneDriver* driver = rig.Get<SceneDriver>();
        const std::filesystem::path path = std::filesystem::temp_directory_path() / "xgVerify.walls.wav";
        SetEnvironment("XG_AUDIO_RENDER", path.string().c_str());
        if (!XG_VERIFY("walls: miniaudio renders", driver->SetAudioBackend("xgAudioMiniaudio")))
            return;
        std::vector<float> noise(48000);
        uint32_t seed = 1;
        for (float& sample : noise)
        {
            seed = seed * 1664525u + 1013904223u;
            sample = 0.4f * (static_cast<float>(seed >> 8) / 8388608.0f - 1.0f);
        }
        std::vector<float> tone(48000);
        for (size_t i = 0; i < tone.size(); ++i)
            tone[i] = 0.5f * std::sin(static_cast<float>(i) * 440.0f * 6.2831853f / 48000.0f);
        const AudioSoundID hiss = MakeSound(audio, noise);
        const AudioSoundID hum = MakeSound(audio, tone);
        AudioPlayDesc desc = DefaultAudioPlay();
        desc.Flags = AudioPlayFlags::Loop;
        static const float walls[4][3] = { { 1.0f, 1.0f, 1.0f }, { 0.056f, 0.056f, 0.004f }, { 0.015f, 0.002f, 0.001f }, { 0.000225f, 0.000004f, 0.000001f } };
        for (const float* wall : walls)
        {
            const AudioPlayID play = audio->Play(hiss, &desc);
            audio->SetPlayTransmission(play, wall);
            for (int frame = 0; frame < 100; ++frame)
                audio->Update(0.02f);
            audio->Stop(play, 0.0f);
        }
        const AudioPlayID door = audio->Play(hum, &desc);
        audio->SetPlayTransmission(door, walls[2]);
        for (int frame = 0; frame < 150; ++frame)
        {
            if (frame == 75)
                audio->SetPlayTransmission(door, nullptr);
            audio->Update(0.02f);
        }
        audio->DestroySound(hiss);
        audio->DestroySound(hum);
        driver->SetAudioBackend(nullptr);
        SetEnvironment("XG_AUDIO_RENDER", "");

        Rendered sound;
        const bool read = ReadRendered(path, sound);
        std::error_code ignored;
        std::filesystem::remove(path, ignored);
        if (!XG_VERIFY("walls: the file has a sound", read))
            return;
        float level[4] = {};
        float bright[4] = {};
        for (int i = 0; i < 4; ++i)
        {
            const float from = 2.0f * i + 1.2f;
            level[i] = sound.Level(sound.Left, from, from + 0.7f);
            bright[i] = sound.Hertz(from, from + 0.7f);
        }
        Check("walls", "each wall is quieter: none, plaster, concrete, two of concrete", level[0] > 2.0f * level[1] && level[1] > 1.5f * level[2] && level[2] > 3.0f * level[3] && level[3] > 0.0f);
        Check("walls", "and duller, by its drop from low to high", bright[0] > 1.1f * bright[1] && bright[1] > bright[2] && bright[2] > 1.1f * bright[3]);
        const float shut = sound.Level(sound.Left, 9.0f, 9.4f);
        const float opened = sound.Level(sound.Left, 10.5f, 10.9f);
        Check("walls", "opening a door clears it", opened > 6.0f * shut && std::fabs(opened - 0.3536f) < 0.01f);
        float jump = 0.0f;
        for (size_t i = static_cast<size_t>(9.0f * 48000.0f); i < static_cast<size_t>(10.9f * 48000.0f) && i < sound.Left.size(); ++i)
            jump = (std::max)(jump, std::fabs(sound.Left[i] - sound.Left[i - 1]));
        Check("walls", "without a click", jump < 0.035f);
    }

    AudioListenerPose ListenerAt(float x, float y, float z)
    {
        AudioListenerPose pose = {};
        pose.Position[0] = x;
        pose.Position[1] = y;
        pose.Position[2] = z;
        pose.Forward[2] = 1.0f;
        pose.Up[1] = 1.0f;
        return pose;
    }

    template<typename T>
    T* AddData(SceneRig& rig, ActorID actor, const char* key)
    {
        auto* data = rig.Get<ComponentDataRegistry>();
        return static_cast<T*>(data->Add(data->FindType(key), actor));
    }

    void Destroy(SceneRig& rig, std::initializer_list<ActorID> actors)
    {
        for (ActorID actor : actors)
            rig.Graph().DestroyNode(static_cast<HierarchyNode*>(rig.Graph().GetNode(actor)));
    }

    // Reverb moods for zones: each is a script mood that stands in for an asset GUID.
    struct TestRooms
    {
        SceneRig Rig{ { "system.component", "data.transform", "render.scene", "sim.audio", "scene.driver" } };
        RenderSceneSystem* Render = Rig.Get<RenderSceneSystem>();
        AudioSystem* Audio = Rig.Get<AudioSystem>();
        uint64_t Made = 0;

        ResourceGUID Mood(float wet, float decay)
        {
            const ResourceGUID guid = { 0x1200000000000000ull, ++Made };
            const uint64_t mood = Render->CreateScriptMood(Rig.ModuleId());
            const float wets[4] = { wet }, decays[4] = { decay };
            Render->SetScriptMoodValue(mood, "xg.Reverb", "Wet", wets);
            Render->SetScriptMoodValue(mood, "xg.Reverb", "Decay", decays);
            Render->SetMoodDraft(&guid, mood);
            return guid;
        }

        // Hands the zones to the audio, which takes one step of 20 ms.
        void Frame()
        {
            const FrameEvent event = { FramePhase::PreRender, 0.02f, 0u, 0u, nullptr };
            Rig.Get<SceneDriver>()->OnFrame(&event);
        }
    };

    // A hall 10 m wide with a closet at its end; the listener walks from one into the other.
    void RunReverb()
    {
        const char* style = "reverb";
        TestRooms rooms;
        SceneRig& rig = rooms.Rig;
        AudioSystem* audio = rooms.Audio;
        if (!XG_VERIFY("reverb: the systems exist", audio && rooms.Render))
            return;
        RecordingAudioBackend backend(false);
        audio->SetBackend(&backend);
        const AudioSoundID sound = MakeSound(audio, std::vector<float>(48000));
        const ActorID hall = rig.CreateActor(0.0f, 0.0f, 0.0f)->Id;
        const ActorID closet = rig.CreateActor(6.0f, 0.0f, 0.0f)->Id;
        *AddData<MoodZoneData>(rig, hall, MoodZoneDataKey) = { rooms.Mood(0.5f, 3.0f), MoodZoneShape::Box, 0, 1.0f, 2.0f, { 10.0f, 5.0f, 10.0f, 0.0f } };
        *AddData<MoodZoneData>(rig, closet, MoodZoneDataKey) = { rooms.Mood(0.1f, 0.3f), MoodZoneShape::Box, 1, 1.0f, 1.0f, { 2.0f, 3.0f, 2.0f, 0.0f } };
        rooms.Frame();
        AudioPlayDesc desc = DefaultAudioPlay();
        desc.Flags = AudioPlayFlags::Loop | AudioPlayFlags::Spatial;
        desc.MinDistance = 100.0f;
        desc.MaxDistance = 200.0f;
        audio->Play(sound, &desc);
        const auto stats = [&]
        {
            AudioStats now = {};
            now.Size = sizeof(AudioStats);
            audio->GetStats(&now);
            return now;
        };
        const auto stand = [&](float x)
        {
            const AudioListenerPose pose = ListenerAt(x, 0.0f, 0.0f);
            audio->SetListener(&pose);
            for (int i = 0; i < 200; ++i)
                audio->Update(0.02f);
        };
        stand(0.0f);
        Check(style, "inside a zone its reverb is heard", std::fabs(stats().ReverbWet - 0.5f) < 1e-3f && std::fabs(backend.Decay - 3.0f) < 1e-2f);
        Check(style, "each voice sends its share", std::fabs(backend.LastUpdate.Acoustics.ReverbSend - 0.5f) < 1e-3f);

        float largest = 0.0f;
        float before = stats().ReverbWet;
        float decayStep = 0.0f;
        float decayBefore = backend.Decay;
        for (int i = 0; i <= 200; ++i)
        {
            const AudioListenerPose pose = ListenerAt(6.0f * static_cast<float>(i) / 200.0f, 0.0f, 0.0f);
            audio->SetListener(&pose);
            audio->Update(0.02f);
            largest = (std::max)(largest, std::fabs(stats().ReverbWet - before));
            decayStep = (std::max)(decayStep, std::fabs(backend.Decay - decayBefore));
            before = stats().ReverbWet;
            decayBefore = backend.Decay;
        }
        stand(6.0f);
        Check(style, "the closet wins by its priority", std::fabs(stats().ReverbWet - 0.1f) < 1e-3f && std::fabs(backend.Decay - 0.3f) < 1e-2f);
        Check(style, "and the walk there changes it in small steps", largest < 0.02f && decayStep < 0.12f);
        stand(-6.0f);
        Check(style, "halfway out of a zone it is half", std::fabs(stats().ReverbWet - 0.25f) < 1e-3f);
        stand(-20.0f);
        Check(style, "outside there is none", stats().ReverbWet == 0.0f && backend.LastUpdate.Acoustics.ReverbSend == 0.0f);

        ApplyBuses(audio, 64, { { "Master", "", 1.0f, 0, 0, AudioBusFull::StopOldest }, { "Effects", "Master", 1.0f, 0, 0, AudioBusFull::StopOldest } });
        audio->DestroySound(sound);
        const AudioSoundID again = MakeSound(audio, std::vector<float>(48000));
        desc.Bus = "Effects";
        audio->Play(again, &desc);
        stand(0.0f);
        audio->SetBusVolume("Effects", 0.5f);
        audio->Update(0.02f);
        Check(style, "a bus at half sends half", std::fabs(backend.LastUpdate.Acoustics.ReverbSend - 0.25f) < 1e-3f);
        audio->SetBusVolume("Effects", 1.0f);
        desc.Flags = AudioPlayFlags::Loop;
        audio->Play(again, &desc);
        Check(style, "nor does a 2D play", backend.LastStart.Acoustics.ReverbSend == 0.0f);

        audio->DestroySound(again);
        audio->SetBackend(nullptr);
        Destroy(rig, { hall, closet });
    }

    // A built mood file (.xdl) of overrides.
    void WriteMood(const std::filesystem::path& folder, const char* name, const ResourceGUID& guid, std::initializer_list<std::tuple<const char*, const char*, float>> overrides)
    {
        std::string records, strings, item(reinterpret_cast<const char*>(&guid), sizeof(guid)), file;
        const auto put = [](std::string& to, const auto& value) { to.append(reinterpret_cast<const char*>(&value), sizeof(value)); };
        const auto text = [&](const char* value) {
            const uint32_t offset = static_cast<uint32_t>(strings.size());
            strings.append(value).push_back('\0');
            return offset;
        };
        for (const auto& [type, setting, value] : overrides)
        {
            put(records, text(type));
            put(records, text(setting));
            const float values[4] = { value, 0.0f, 0.0f, 0.0f };
            put(records, values);
        }
        const auto chunk = [&](std::string& to, uint32_t type, const std::string& payload) {
            put(to, ChunkHeader{ type, 0, payload.size(), 0 });
            to.append(payload).append((8 - payload.size() % 8) % 8, '\0');
        };
        std::string header;
        put(header, 1u);
        put(header, static_cast<uint32_t>(overrides.size()));
        chunk(item, MakeChunkTag('P', 'F', 'H', 'D'), header);
        chunk(item, MakeChunkTag('P', 'F', 'O', 'V'), records);
        chunk(item, MakeChunkTag('P', 'F', 'S', 'T'), strings);
        put(file, ChunkFileHeader{ ChunkFileMagic, ChunkFileVersion, MakeChunkTag('X', 'D', 'P', ' '), 0, guid });
        chunk(file, ChunkTagItem, item);
        std::ofstream(folder / (std::string(name) + ".xdl"), std::ios::binary).write(file.data(), static_cast<std::streamsize>(file.size()));
    }

    // Moods without a renderer: a zone's echo from a file, a script's over it, and a scene's under it.
    void RunMoodReverb()
    {
        const char* style = "mood reverb";
        SceneRig rig({ "system.component", "data.transform", "render.scene", "sim.audio", "scene.driver" });
        AudioSystem* audio = rig.Get<AudioSystem>();
        RenderSceneSystem* render = rig.Get<RenderSceneSystem>();
        ResourceSystem* resources = rig.Get<ResourceSystem>();
        if (!XG_VERIFY("mood reverb: the systems exist", audio && render && resources))
            return;
        const ResourceGUID cave = { 0x1100000000000000ull, 0x00000000000000c1ull }, look = { 0x1100000000000000ull, 0x00000000000000c2ull };
        const std::filesystem::path folder = std::filesystem::temp_directory_path() / "xgVerify.moods";
        std::filesystem::create_directories(folder);
        const auto name = [](const ResourceGUID& guid) {
            char text[ResourceIDTextCapacity] = {};
            const ResourceID id = { guid, {} };
            FormatResourceID(&id, text, ResourceIDTextCapacity);
            return std::string(text).substr(0, 32);
        };
        WriteMood(folder, name(cave).c_str(), cave, { { "xg.Reverb", "Wet", 0.8f }, { "xg.Reverb", "Decay", 4.0f } });
        WriteMood(folder, name(look).c_str(), look, { { "xg.Environment", "Exposure", 2.0f } });
        const uint32_t source = resources->AddDirectorySource(rig.ModuleId(), folder.string().c_str());

        RecordingAudioBackend backend(false);
        audio->SetBackend(&backend);
        const auto frames = [&](int count) {
            for (int i = 0; i < count; ++i)
            {
                const FrameEvent event = { FramePhase::PreRender, 0.02f, 0u, 0u, nullptr };
                rig.Get<SceneDriver>()->OnFrame(&event);
                rig.Get<JobSystem>()->PumpMain(0.0f);
                resources->Collect();
                std::this_thread::sleep_for(std::chrono::milliseconds(1));
            }
        };
        const auto wet = [&] {
            AudioStats now = {};
            now.Size = sizeof(AudioStats);
            audio->GetStats(&now);
            return now.ReverbWet;
        };
        const auto at = [&](float x) {
            MoodReverbInfo info = {};
            info.Size = sizeof(info);
            const float position[3] = { x, 0.0f, 0.0f };
            audio->GetMoodReverb(position, &info);
            return info;
        };
        const ActorID actor = rig.CreateActor(0.0f, 0.0f, 0.0f)->Id;
        auto* zone = AddData<MoodZoneData>(rig, actor, MoodZoneDataKey);
        zone->Mood = cave;
        zone->Shape = MoodZoneShape::Box;
        zone->Size[0] = zone->Size[1] = zone->Size[2] = 4.0f;
        zone->BlendDistance = 2.0f;
        zone->Weight = 1.0f;
        AudioListenerPose pose = ListenerAt(0.0f, 0.0f, 0.0f);
        audio->SetListener(&pose);
        frames(200);
        Check(style, "a zone's mood is heard without a renderer", std::fabs(wet() - 0.8f) < 0.01f && std::fabs(backend.Decay - 4.0f) < 0.05f);
        Check(style, "it fades over the blend distance", std::fabs(at(3.0f).Wet - 0.4f) < 1e-3f && at(3.0f).Decay == 4.0f && at(5.0f).Set == 0);
        Check(style, "and is named", at(0.0f).Mood.Lo == cave.Lo);
        MoodReverbInfo heard = {};
        heard.Size = sizeof(heard);
        const AudioListenerPose aside = ListenerAt(3.0f, 0.0f, 0.0f);
        audio->SetListener(&aside);
        audio->GetMoodReverb(nullptr, &heard);
        audio->SetListener(&pose);
        Check(style, "without a position it is the listener's", heard.Position[0] == 3.0f && std::fabs(heard.Wet - 0.4f) < 1e-3f);

        zone->Mood = look;
        frames(200);
        Check(style, "a mood without an audio part leaves the sound alone", at(0.0f).Set == 0 && wet() < 0.01f);

        SceneRenderSettings scene = {};
        scene.Mood = cave;
        render->SetSceneRenderSettings(rig.ModuleId(), &scene, 1);
        frames(100);
        Check(style, "and what is below it shows through", std::fabs(at(0.0f).Wet - 0.8f) < 1e-3f);

        const uint64_t made = render->CreateScriptMood(rig.ModuleId());
        const float dry[4] = {};
        render->SetScriptMoodValue(made, "xg.Reverb", "Wet", dry);
        const uint64_t pushed = render->PushMood(rig.ModuleId(), nullptr, made, 0.0f);
        frames(2);
        Check(style, "a script makes the place dry", at(0.0f).Set == 1 && at(0.0f).Wet == 0.0f && IsZero(at(0.0f).Mood));
        render->PopMood(pushed, 0.0f);
        frames(2);
        Check(style, "until it pops the mood", std::fabs(at(0.0f).Wet - 0.8f) < 1e-3f);

        zone->Mood = cave;
        scene.Mood = look;
        render->SetSceneRenderSettings(rig.ModuleId(), &scene, 1);
        frames(100);
        MoodStackEntry stack[4] = {};
        const float edge[3] = { 3.0f, 0.0f, 0.0f };
        const uint32_t listed = render->GetMoodStack(edge, stack, 4);
        Check(style, "the stack lists the scene and the zone with its weight", listed == 2 && stack[0].Layer == 1 && stack[0].Mood.Lo == look.Lo && stack[0].Weight == 1.0f
            && stack[1].Layer == 2 && stack[1].Actor == actor && std::fabs(stack[1].Weight - 0.5f) < 1e-3f);
        render->GetMoodStack(NoMoodZonesPosition, stack, 4);
        Check(style, "a view without zones gives them no weight", stack[0].Weight == 1.0f && stack[1].Weight == 0.0f);
        SceneRenderSettings loaded = {};
        Check(style, "the loaded scenes are listed", render->GetSceneRenderSettings(&loaded, 1) == 1 && loaded.Mood.Lo == look.Lo && loaded.Id == render->GetSceneInUse());

        const uint64_t draft = render->CreateScriptMood(rig.ModuleId());
        const float quiet[4] = { 0.25f, 0.0f, 0.0f, 0.0f };
        float read[4] = {};
        render->SetScriptMoodValue(draft, "xg.Reverb", "Wet", quiet);
        render->SetMoodDraft(&cave, draft);
        frames(2);
        Check(style, "a draft stands in for its asset", at(0.0f).Wet == 0.25f && at(0.0f).Mood.Lo == cave.Lo && render->GetScriptMoodValue(draft, "xg.Reverb", "Wet", read) && read[0] == 0.25f
            && !render->GetScriptMoodValue(draft, "xg.Reverb", "Decay", read));
        render->SetMoodDraft(&cave, 0);
        render->ReleaseScriptMood(draft);
        frames(2);
        Check(style, "until it is dropped", std::fabs(at(0.0f).Wet - 0.8f) < 1e-3f);

        MoodPreview preview = {};
        preview.Layer = 2;
        preview.Id = actor;
        preview.Weight = 0.5f;
        render->SetMoodPreview(&preview);
        frames(1);
        Check(style, "a zone's preview fades it in anywhere", std::fabs(at(100.0f).Wet - 0.4f) < 1e-3f);
        preview = {};
        preview.Layer = 1;
        preview.From = look;
        preview.To = cave;
        preview.Weight = 0.25f;
        render->SetMoodPreview(&preview);
        frames(1);
        Check(style, "a scene's preview fades from the other look", std::fabs(at(100.0f).Wet - 0.2f) < 1e-3f);
        preview = {};
        preview.Weight = 1.0f;
        render->SetMoodPreview(&preview);
        frames(1);
        Check(style, "the project's preview fades everything out", at(0.0f).Set == 0);
        render->SetMoodPreview(nullptr);
        frames(1);
        Check(style, "ending a preview changes nothing", std::fabs(at(0.0f).Wet - 0.8f) < 1e-3f && at(100.0f).Set == 0);

        render->ClearMoods(rig.ModuleId());
        audio->SetBackend(nullptr);
        Destroy(rig, { actor });
        resources->RemoveSource(rig.ModuleId(), source);
        std::error_code ignored;
        std::filesystem::remove_all(folder, ignored);
    }

    // Noise bursts without a zone, in a hall and in a closet, then a tone while the listener crosses into a zone.
    void RunReverbRender()
    {
        TestRooms made;
        SceneRig& rig = made.Rig;
        AudioSystem* audio = made.Audio;
        if (!XG_VERIFY("reverb: the systems exist", audio && made.Render))
            return;
        SceneDriver* driver = rig.Get<SceneDriver>();
        const std::filesystem::path path = std::filesystem::temp_directory_path() / "xgVerify.reverb.wav";
        SetEnvironment("XG_AUDIO_RENDER", path.string().c_str());
        if (!XG_VERIFY("reverb: miniaudio renders", driver->SetAudioBackend("xgAudioMiniaudio")))
            return;
        std::vector<float> noise(9600);
        uint32_t seed = 1;
        for (float& sample : noise)
        {
            seed = seed * 1664525u + 1013904223u;
            sample = 0.4f * (static_cast<float>(seed >> 8) / 8388608.0f - 1.0f);
        }
        std::vector<float> tone(48000);
        for (size_t i = 0; i < tone.size(); ++i)
            tone[i] = 0.3f * std::sin(static_cast<float>(i) * 440.0f * 6.2831853f / 48000.0f);
        const AudioSoundID burst = MakeSound(audio, noise);
        const AudioSoundID hum = MakeSound(audio, tone);
        const ActorID zone = rig.CreateActor(0.0f, 0.0f, 0.0f)->Id;
        auto* data = AddData<MoodZoneData>(rig, zone, MoodZoneDataKey);
        AudioPlayDesc desc = DefaultAudioPlay();
        desc.Flags = AudioPlayFlags::Spatial;
        desc.Position[2] = 1.0f;
        AudioListenerPose pose = ListenerAt(0.0f, 0.0f, 0.0f);
        audio->SetListener(&pose);
        const ResourceGUID rooms[3] = { made.Mood(0.0f, 1.0f), made.Mood(1.0f, 2.0f), made.Mood(1.0f, 0.4f) };
        const auto run = [&](int frames) { for (int i = 0; i < frames; ++i) audio->Update(0.02f); };
        for (const ResourceGUID& room : rooms)
        {
            *data = { room, MoodZoneShape::Global, 0, 1.0f, 0.0f, {} };
            made.Frame();
            run(49);
            audio->Play(burst, &desc);
            run(150);
        }
        *data = { made.Mood(1.0f, 1.5f), MoodZoneShape::Sphere, 0, 1.0f, 1.0f, { 4.0f } };
        pose = ListenerAt(0.0f, 0.0f, -10.0f);
        audio->SetListener(&pose);
        made.Frame();
        run(49);
        desc.Flags = AudioPlayFlags::Spatial | AudioPlayFlags::Loop;
        desc.Position[2] = 10.0f;
        desc.MinDistance = 100.0f;
        desc.MaxDistance = 200.0f;
        audio->Play(hum, &desc);
        for (int i = 0; i < 100; ++i)
        {
            pose = ListenerAt(0.0f, 0.0f, -10.0f + 0.1f * static_cast<float>(i));
            audio->SetListener(&pose);
            audio->Update(0.02f);
        }
        audio->DestroySound(burst);
        audio->DestroySound(hum);
        driver->SetAudioBackend(nullptr);
        SetEnvironment("XG_AUDIO_RENDER", "");
        Destroy(rig, { zone });

        Rendered sound;
        const bool read = ReadRendered(path, sound);
        std::error_code ignored;
        std::filesystem::remove(path, ignored);
        if (!XG_VERIFY("reverb: the file has a sound", read))
            return;
        const auto level = [&](int room, float from, float to) { return sound.Level(sound.Left, 4.0f * room + 1.0f + from, 4.0f * room + 1.0f + to); };
        const float direct = level(0, 0.05f, 0.15f);
        std::printf("reverb: direct %.4f, hall %.4f then %.4f and %.5f, closet %.4f then %.6f\n", direct, level(1, 0.05f, 0.15f), level(1, 0.4f, 0.6f),
                    level(1, 1.4f, 1.6f), level(2, 0.05f, 0.15f), level(2, 0.4f, 0.6f));
        Check("reverb", "without a zone a sound just ends", level(0, 0.4f, 0.6f) < 1e-4f);
        Check("reverb", "a hall rings on", level(1, 0.4f, 0.6f) > 0.05f * direct);
        const float slope = 20.0f * std::log10(level(1, 0.4f, 0.6f) / level(1, 1.4f, 1.6f));
        Check("reverb", "and dies by its decay: 60 dB in 2 s, the highs sooner", slope > 25.0f && slope < 45.0f);
        Check("reverb", "a closet is over much sooner", level(2, 0.4f, 0.6f) < 0.1f * level(1, 0.4f, 0.6f));
        Check("reverb", "the echo never grows past the sound", sound.Level(sound.Left, 5.05f, 5.15f) < 2.0f * direct);
        float jump = 0.0f;
        for (size_t i = static_cast<size_t>(13.1f * 48000.0f); i < sound.Left.size(); ++i)
            jump = (std::max)(jump, std::fabs(sound.Left[i] - sound.Left[i - 1]));
        Check("reverb", "walking into a zone doesn't click", jump > 0.0f && jump < 0.06f);
    }

    // Two walls with a doorway 2 m wide between them at z = 5, the listener in front, the source behind the right wall.
    void RunPortals(SceneRig& rig, AudioSystem* audio)
    {
        const char* style = "portals";
        PhysicsSystem* physics = rig.Get<PhysicsSystem>();
        SceneDriver* driver = rig.Get<SceneDriver>();
        if (!XG_VERIFY("portals: the Jolt backend loads", physics && driver->SetPhysicsBackend("xgPhysicsJolt")))
            return;
        RecordingAudioBackend backend(false);
        audio->SetBackend(&backend);
        const AudioSoundID sound = MakeSound(audio, std::vector<float>(48000));
        AudioListenerPose pose = ListenerAt(0.0f, 0.0f, 0.0f);
        audio->SetListener(&pose);
        const ActorID leftWall = AddWall(rig, -11.0f, 5.0f, 20.0f);
        const ActorID rightWall = AddWall(rig, 11.0f, 5.0f, 20.0f);
        const ActorID door = AddWall(rig, 100.0f, 5.0f, 2.0f);
        const ActorID source = rig.CreateActor(6.0f, 0.0f, 10.0f)->Id;
        const ActorID opening = rig.CreateActor(0.0f, 0.0f, 5.0f)->Id;
        auto* portal = AddData<AudioPortalData>(rig, opening, AudioPortalDataKey);
        *portal = { { 2.0f, 2.0f }, 0.0f, 0 };
        AudioPlayDesc desc = DefaultAudioPlay();
        desc.Emitter = source;
        desc.Flags = AudioPlayFlags::Loop | AudioPlayFlags::Spatial;
        desc.MinDistance = 1.0f;
        desc.MaxDistance = 100.0f;
        const auto read = [&](AudioPlayID play)
        {
            AudioAcoustics acoustics = {};
            acoustics.Size = sizeof(AudioAcoustics);
            audio->GetAcoustics(play, &acoustics);
            return acoustics;
        };
        const auto settle = [&]
        {
            Step(rig);
            for (int i = 0; i < 150; ++i)
                audio->Update(0.02f);
        };
        settle();
        const AudioPlayID play = audio->Play(sound, &desc);
        settle();
        const AudioAcoustics walled = read(play);
        Check(style, "a portal with no strength is none", walled.Portal == 0 && walled.Walls == 1 && backend.LastUpdate.Acoustics.Flags == 0);

        portal->Strength = 1.0f;
        audio->Update(0.02f);
        const float easing = read(play).DirectGain;
        settle();
        const AudioAcoustics open = read(play);
        const AcousticResult heard = backend.LastUpdate.Acoustics;
        const float* at = heard.ApparentPosition;
        const float way = std::sqrt(at[0] * at[0] + at[1] * at[1] + at[2] * at[2]);
        const float bent = std::sqrt(26.0f) + std::sqrt(50.0f);
        Check(style, "past an open doorway it is louder and clearer than through the wall", open.Portal == opening && open.DirectGain > 2.0f * walled.DirectGain && open.LowPassHz > 1.5f * walled.LowPassHz);
        Check(style, "eased in", easing < open.DirectGain - 0.05f);
        Check(style, "it comes from the doorway", (heard.Flags & AcousticFlags::ApparentPosition) && open.PortalShare > 0.85f && std::fabs(at[0] / at[2] - 0.2f) < 0.08f);
        Check(style, "from as far as the way around", std::fabs(way - bent) < 0.3f && std::fabs(open.PortalPoint[0] - 1.0f) < 1e-3f);

        for (const float shut : { 5.0f, 4.9f, 5.1f })
        {
            rig.MoveActor(door, 0.0f, 0.0f, shut);
            settle();
            const AudioAcoustics closed = read(play);
            Check(style, "closing the door muffles it, wherever in the opening it hangs", closed.DirectGain < 0.6f * open.DirectGain && closed.LowPassHz > 0.0f && closed.LowPassHz < 0.8f * (open.LowPassHz > 0.0f ? open.LowPassHz : 20000.0f));
        }
        const float closedGain = read(play).DirectGain;
        rig.MoveActor(door, 1.0f, 0.0f, 5.0f);
        settle();
        Check(style, "a half open door lets half in", read(play).DirectGain > closedGain + 0.05f && read(play).DirectGain < open.DirectGain - 0.05f);

        rig.MoveActor(door, 100.0f, 0.0f, 5.0f);
        rig.MoveActor(source, 0.0f, 0.0f, 10.0f);
        settle();
        Check(style, "in the open a source is where it is", read(play).Portal == 0 && read(play).DirectGain == 1.0f && backend.LastUpdate.Acoustics.Flags == 0);
        rig.MoveActor(source, 6.0f, 0.0f, 3.0f);
        rig.MoveActor(door, 3.0f, 0.0f, 1.5f);
        settle();
        Check(style, "a portal doesn't help on the same side of it", read(play).Portal == 0 && read(play).Walls == 1);

        AudioStats stats = {};
        stats.Size = sizeof(AudioStats);
        audio->GetStats(&stats);
        Check(style, "the rays are counted", stats.Rays == 1 && stats.RaysPerFrame == static_cast<int32_t>(DefaultOcclusionRays));

        audio->DestroySound(sound);
        audio->SetBackend(nullptr);
        Destroy(rig, { leftWall, rightWall, door, source, opening });
        driver->SetPhysicsBackend(nullptr);
    }

    void RunSilent(AudioSystem* audio)
    {
        AudioSoundDesc desc = { sizeof(AudioSoundDesc), AudioSoundKind::Event, "door_open" };
        const AudioSoundID sound = audio->CreateSound(&desc);
        Check("silent", "without a backend, sounds are kept and plays return 0", sound != 0 && !audio->IsAvailable() && audio->Play(sound, nullptr) == 0);
        audio->DestroySound(sound);
    }

    void RunAudio()
    {
        SceneRig rig({ "system.component", "data.transform", "sim.physics", "sim.audio", "scene.driver" });
        AudioSystem* audio = rig.Get<AudioSystem>();
        if (!XG_VERIFY("the scene systems exist", audio && rig.Get<TransformSystem>() && rig.Get<SceneGraph>()))
            return;
        RunSilent(audio);
        RunStyle(rig, audio, false);
        RunStyle(rig, audio, true);
        RunMixer(audio);
        RunRender(rig, audio);
        RunWalls(rig, audio);
        RunWallRender(rig, audio);
        RunReverb();
        RunReverbRender();
        RunPortals(rig, audio);
        RunMoodReverb();
    }

    verify::VerifyGroup _audio("audio", RunAudio);
}
