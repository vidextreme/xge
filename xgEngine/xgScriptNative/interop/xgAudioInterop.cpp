// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Audio* C ABI for scripts, over the engine's AudioSystem. Without an audio backend every call is harmless: plays
// return 0 and nothing is heard.
#include "pch.h"
#include "xgAudio.h"
#include "xgAudioDecode.h"
#include "xgScriptEngine.h"

namespace
{
    xg::AudioSystem* AudioOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<xg::AudioSystem>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT int32_t XG_AudioIsAvailable(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->IsAvailable() ? 1 : 0;
}

XG_MODULE_EXPORT const char* XG_AudioBackendName(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->GetBackendName() : "";
}

XG_MODULE_EXPORT uint32_t XG_AudioGetCapabilities(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? static_cast<uint32_t>(audio->GetCapabilities()) : 0u;
}

XG_MODULE_EXPORT uint32_t XG_AudioCreateSound(xg::ScriptEngine* engine, uint32_t moduleId, const xg::AudioSoundDesc* desc)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->CreateSound(desc) : 0u;
}

XG_MODULE_EXPORT void XG_AudioDestroySound(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t sound)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->DestroySound(sound);
}

XG_MODULE_EXPORT uint32_t XG_AudioPlay(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t sound, const xg::AudioPlayDesc* desc)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->Play(sound, desc) : 0u;
}

XG_MODULE_EXPORT void XG_AudioStop(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, float fadeSeconds)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->Stop(play, fadeSeconds);
}

XG_MODULE_EXPORT void XG_AudioStopEmitter(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t emitter, float fadeSeconds)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->StopEmitter(emitter, fadeSeconds);
}

XG_MODULE_EXPORT int32_t XG_AudioIsPlaying(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->IsPlaying(play) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_AudioSetParameter(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, const char* name, float value)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetParameter(play, name, value);
}

XG_MODULE_EXPORT void XG_AudioSetListener(xg::ScriptEngine* engine, uint32_t moduleId, const xg::AudioListenerPose* pose)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetListener(pose);
}

XG_MODULE_EXPORT void XG_AudioSetPaused(xg::ScriptEngine* engine, uint32_t moduleId, int32_t paused)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetPaused(paused != 0);
}

XG_MODULE_EXPORT void XG_AudioGetStats(xg::ScriptEngine* engine, uint32_t moduleId, xg::AudioStats* stats)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->GetStats(stats);
}

XG_MODULE_EXPORT uint32_t XG_AudioLoadClip(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->LoadClip(asset) : 0u;
}

XG_MODULE_EXPORT uint32_t XG_AudioPlayClip(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset, const xg::AudioPlayDesc* desc)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->PlayClip(asset, desc) : 0u;
}

XG_MODULE_EXPORT void XG_AudioSetEventName(xg::ScriptEngine* engine, uint32_t moduleId, const char* name, const xg::ResourceGUID* asset)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetEventName(name, asset);
}

XG_MODULE_EXPORT uint32_t XG_AudioPlayEvent(xg::ScriptEngine* engine, uint32_t moduleId, const char* name, const xg::AudioPlayDesc* desc)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->PlayEvent(name, desc) : 0u;
}

XG_MODULE_EXPORT int32_t XG_AudioFindEvent(xg::ScriptEngine* engine, uint32_t moduleId, const char* name, xg::ResourceGUID* asset)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->FindEvent(name, asset) ? 1 : 0;
}

// Decodes WAV, FLAC, MP3 or Ogg Vorbis bytes to 16-bit PCM (channels / sampleRate 0 keep the file's). Free a filled pcm
// with XG_AudioFreePCM.
XG_MODULE_EXPORT int32_t XG_AudioDecode(const void* data, uint64_t size, uint32_t channels, uint32_t sampleRate, xg::AudioPCM* pcm)
{
    return xg::DecodeAudio(data, static_cast<size_t>(size), channels, sampleRate, pcm) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_AudioFreePCM(xg::AudioPCM* pcm)
{
    xg::FreeAudioPCM(pcm);
}

XG_MODULE_EXPORT int32_t XG_AudioDefineEvent(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* id, const xg::AudioEventDesc* desc)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->DefineEvent(id, desc) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_AudioSetRedirect(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* clip, const xg::ResourceGUID* target)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetRedirect(clip, target);
}

XG_MODULE_EXPORT int32_t XG_AudioLoadEventTable(xg::ScriptEngine* engine, uint32_t moduleId, const void* data, uint64_t size)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->LoadEventTable(data, size) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_AudioGetPlayInfo(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, xg::AudioPlayInfo* info)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->GetPlayInfo(play, info) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_AudioGetStreamStats(xg::ScriptEngine* engine, uint32_t moduleId, xg::AudioStreamStats* stats)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->GetStreamStats(stats);
}

XG_MODULE_EXPORT void XG_AudioSetSceneState(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t state)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetSceneState(static_cast<xg::AudioSceneState>(state));
}

XG_MODULE_EXPORT uint32_t XG_AudioPlaySource(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->PlaySource(actor) : 0u;
}

XG_MODULE_EXPORT void XG_AudioStopSource(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, float fadeSeconds)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->StopSource(actor, fadeSeconds);
}

XG_MODULE_EXPORT uint32_t XG_AudioGetSourcePlay(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->GetSourcePlay(actor) : 0u;
}

XG_MODULE_EXPORT void XG_AudioSetPlayPaused(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, int32_t paused)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetPlayPaused(play, paused != 0);
}

XG_MODULE_EXPORT int32_t XG_AudioGetEventDistances(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset, float* minDistance, float* maxDistance, int32_t* spatial)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    bool is3D = false;
    if (!audio || !audio->GetEventDistances(asset, minDistance, maxDistance, &is3D))
        return 0;
    if (spatial)
        *spatial = is3D ? 1 : 0;
    return 1;
}

XG_MODULE_EXPORT int32_t XG_AudioApplyMixer(xg::ScriptEngine* engine, uint32_t moduleId, const xg::AudioMixerSettings* settings)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->ApplyMixer(settings) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_AudioSetBusVolume(xg::ScriptEngine* engine, uint32_t moduleId, const char* bus, float volume)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->SetBusVolume(bus, volume) ? 1 : 0;
}

XG_MODULE_EXPORT float XG_AudioGetBusVolume(xg::ScriptEngine* engine, uint32_t moduleId, const char* bus)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->GetBusVolume(bus) : 1.0f;
}

XG_MODULE_EXPORT int32_t XG_AudioGetBusStatus(xg::ScriptEngine* engine, uint32_t moduleId, xg::AudioBusStatus* out, int32_t capacity)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->GetBusStatus(out, capacity) : 0;
}

XG_MODULE_EXPORT int32_t XG_AudioGetVoices(xg::ScriptEngine* engine, uint32_t moduleId, xg::AudioVoiceInfo* out, int32_t capacity)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio ? audio->GetVoices(out, capacity) : 0;
}

XG_MODULE_EXPORT void XG_AudioSetPlayTransmission(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, const float* transmission)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->SetPlayTransmission(play, transmission);
}

XG_MODULE_EXPORT int32_t XG_AudioGetAcoustics(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t play, xg::AudioAcoustics* out)
{
    xg::AudioSystem* audio = AudioOf(engine, moduleId);
    return audio && audio->GetAcoustics(play, out) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_AudioGetMoodReverb(xg::ScriptEngine* engine, uint32_t moduleId, const float* position, xg::MoodReverbInfo* out)
{
    if (xg::AudioSystem* audio = AudioOf(engine, moduleId))
        audio->GetMoodReverb(position, out);
}
