// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "AudioTest.h"
#include "xgAudio.h"
#include "xgAudioBackend.h"
#include "xgScriptEngine.h"
#include "xgSceneDriver.h"
#include "xgSceneGraph.h"
#include "xgHierarchyNode.h"
#include "xgTransforms.h"
#include "xgEngineDef.h"
#include "xgLog.h"
#include <cmath>
#include <cstring>
#include <string>
#include <unordered_map>
#include <vector>

namespace xg
{
    namespace
    {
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
            void SetBuses(const AudioBusDesc*, uint32_t) override {}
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

        int _failures = 0;

        void Check(const char* style, const char* what, bool ok)
        {
            if (!ok)
                ++_failures;
            xg::Log(ok ? MessageType::Info : MessageType::Error, "[AudioTest] %s: %s %s", style, what, ok ? "ok" : "FAILED");
        }

        bool Near(const float* a, float x, float y, float z)
        {
            return std::fabs(a[0] - x) < 1e-4f && std::fabs(a[1] - y) < 1e-4f && std::fabs(a[2] - z) < 1e-4f;
        }

        HierarchyNode* CreateEmitterActor(SceneGraph& graph, TransformSystem* transforms, float x, float y, float z)
        {
            HierarchyNode* node = CreateNode<HierarchyNode>(graph);
            if (transforms && transforms->Add(node->Id))
            {
                TransformData local = { { x, y, z }, { 0.0f, 0.0f, 0.0f, 1.0f }, { 1.0f, 1.0f, 1.0f } };
                transforms->SetLocal(node->Id, &local);
            }
            return node;
        }

        void MoveActor(TransformSystem* transforms, ActorID actor, float x, float y, float z)
        {
            TransformData local = {};
            transforms->GetLocal(actor, &local);
            local.Position[0] = x;
            local.Position[1] = y;
            local.Position[2] = z;
            transforms->SetLocal(actor, &local);
        }

        void RunStyle(AudioSystem* audio, SceneGraph& graph, TransformSystem* transforms, bool events)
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

            HierarchyNode* actor = CreateEmitterActor(graph, transforms, 1.0f, 2.0f, 3.0f);
            AudioPlayDesc play = {};
            play.Size = sizeof(AudioPlayDesc);
            play.Flags = AudioPlayFlags::Spatial;
            play.Emitter = actor->Id;
            play.Volume = 0.5f;
            play.Pitch = 1.0f;
            AudioPlayID handle = audio->Play(sound, &play);
            Check(style, "play starts one voice with the emitter at the actor",
                  handle != 0 && backend.Starts == 1 && backend.LastStart.Emitter == actor->Id && Near(backend.LastStart.Position, 1.0f, 2.0f, 3.0f) &&
                      backend.LastStart.Volume == 0.5f);

            AudioStats stats = {};
            stats.Size = sizeof(AudioStats);
            audio->GetStats(&stats);
            Check(style, "one handle per play", stats.Plays == 1 && stats.Emitters == 1 && audio->IsPlaying(handle));

            MoveActor(transforms, actor->Id, 4.0f, 5.0f, 6.0f);
            audio->Update(0.5f);
            Check(style, "update follows the emitter",
                  backend.UpdateCalls == 1 && backend.LastUpdate.Emitter == actor->Id && Near(backend.LastUpdate.Position, 4.0f, 5.0f, 6.0f) &&
                      Near(backend.LastUpdate.Velocity, 6.0f, 6.0f, 6.0f) && backend.Updates == 1);
            audio->Update(0.5f);
            Check(style, "no update while the emitter stands still", backend.UpdateCalls == 1 && backend.Updates == 2);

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
            graph.DestroyNode(actor);
            Check(style, "destroying the actor releases its emitter and ends its plays",
                  backend.Releases == 1 && backend.LastReleasedEmitter == play.Emitter && !audio->IsPlaying(first) && !audio->IsPlaying(second) &&
                      audio->IsPlaying(unrelated));

            HierarchyNode* quiet = CreateEmitterActor(graph, transforms, 0.0f, 0.0f, 0.0f);
            graph.DestroyNode(quiet);
            Check(style, "an actor that never played isn't released", backend.Releases == 1);

            audio->DestroySound(sound);
            audio->GetStats(&stats);
            Check(style, "destroying the sound stops its plays", !audio->IsPlaying(unrelated) && stats.Plays == 0 && stats.Sounds == 0 && backend.Sounds == 0);

            audio->SetBackend(nullptr);
            Check(style, "detached", !audio->IsAvailable() && audio->GetBackendName()[0] == 0);
        }
    }

    void RunAudioTest(ScriptEngine* engine, uint32_t moduleId, const char* mode)
    {
        AudioSystem* audio = engine ? engine->GetSubsystem<AudioSystem>(moduleId) : nullptr;
        SceneGraph* graph = engine ? engine->GetSubsystem<SceneGraph>(moduleId) : nullptr;
        TransformSystem* transforms = engine ? engine->GetSubsystem<TransformSystem>(moduleId) : nullptr;
        if (!audio || !graph || !transforms)
        {
            xg::Log(MessageType::Error, "[AudioTest] no audio system, scene graph or transforms");
            return;
        }
        _failures = 0;
        const EngineConfig* config = engine->GetEngineConfig();
        const char* configured = config && config->AudioModule ? config->AudioModule : "";
        xg::Log(MessageType::Info, "[AudioTest] configured backend '%s': available=%d name='%s'", configured, audio->IsAvailable() ? 1 : 0,
                audio->GetBackendName());
        if (!audio->IsAvailable())
        {
            AudioSoundDesc desc = { sizeof(AudioSoundDesc), AudioSoundKind::Event, "door_open" };
            AudioSoundID sound = audio->CreateSound(&desc);
            Check("silent", "without a backend, sounds are kept and plays return 0", sound != 0 && audio->Play(sound, nullptr) == 0);
            audio->DestroySound(sound);
        }

        bool all = std::strcmp(mode, "all") == 0;
        if (all || std::strcmp(mode, "clips") == 0)
            RunStyle(audio, *graph, transforms, false);
        if (all || std::strcmp(mode, "events") == 0)
            RunStyle(audio, *graph, transforms, true);

        if (*configured)
            if (SceneDriver* driver = engine->GetSubsystem<SceneDriver>(moduleId))
                driver->SetAudioBackend(configured);
        xg::Log(_failures ? MessageType::Error : MessageType::Info, "[AudioTest] done: %d failure(s)", _failures);
    }
}
