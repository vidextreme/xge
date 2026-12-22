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
