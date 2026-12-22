// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The scene and mixer half of the audio system: AudioSource and AudioListener components, the buses, and which plays
// are heard, and what the walls between them and the listener do. A clip backend gets at most the mixer's MaxVoices voices; the other plays are virtual: the system counts
// their time and starts a voice at the right frame when they are heard again.
#include "pch.h"
#include "AudioSystemImpl.h"
#include "xgComponentData.h"
#include "xgLog.h"
#include "xgRenderScene.h"
#include "xgSceneGraph.h"
#include "xgTransforms.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg
{
    namespace
    {
        constexpr uint64_t SourceLayoutHash = 0x6173'0001'0050ull;
        constexpr uint64_t ListenerLayoutHash = 0x616c'0001'0010ull;
        constexpr uint64_t ZoneLayoutHash = 0x727a'0001'0040ull;
        constexpr uint64_t PortalLayoutHash = 0x6170'0001'0010ull;
        // Echo falls off slower than the sound itself, so what is far away is heard mostly as echo.
        constexpr float MostReverbBoost = 4.0f;
        constexpr float ShortestDecay = 0.1f;
        constexpr float LongestDecay = 20.0f;
        constexpr float SilentLevel = 0.001f;
        constexpr float KeepVoiceBias = 1.25f;
        constexpr float VirtualFade = 0.01f;
        constexpr float ResumeFade = 0.02f;
        constexpr float StopFade = 0.03f;
        constexpr float AcousticSmoothing = 0.1f;
        constexpr float VelocitySmoothing = 0.1f;
        constexpr float TeleportSpeed = 200.0f;
        constexpr float DegreesToRadians = 0.01745329252f;

        float Dot(const float* a, const float* b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }

        void Rotate(const float* q, float x, float y, float z, float* out)
        {
            const float tx = 2.0f * (q[1] * z - q[2] * y);
            const float ty = 2.0f * (q[2] * x - q[0] * z);
            const float tz = 2.0f * (q[0] * y - q[1] * x);
            out[0] = x + q[3] * tx + (q[1] * tz - q[2] * ty);
            out[1] = y + q[3] * ty + (q[2] * tx - q[0] * tz);
            out[2] = z + q[3] * tz + (q[0] * ty - q[1] * tx);
        }

        void Follow(const float* from, const float* to, float dt, float* velocity)
        {
            float raw[3] = {};
            if (dt > 0.0f)
                for (int i = 0; i < 3; ++i)
                    raw[i] = (to[i] - from[i]) / dt;
            if (Dot(raw, raw) > TeleportSpeed * TeleportSpeed)
                raw[0] = raw[1] = raw[2] = 0.0f;
            const float blend = (std::min)(dt / VelocitySmoothing, 1.0f);
            for (int i = 0; i < 3; ++i)
            {
                velocity[i] += (raw[i] - velocity[i]) * blend;
                if (std::fabs(velocity[i]) < 0.01f)
                    velocity[i] = 0.0f;
            }
        }

        float ConeGain(const float* forward, const float* toListener, float distance, float inner, float outer, float outside)
        {
            if (outer <= 0.0f || inner >= 360.0f || distance < 1e-4f)
                return 1.0f;
            const float widest = (std::max)(outer, inner);
            const float angle = 2.0f * std::acos((std::clamp)(Dot(forward, toListener) / distance, -1.0f, 1.0f)) / DegreesToRadians;
            if (angle <= inner)
                return 1.0f;
            if (angle >= widest)
                return outside;
            return 1.0f + (outside - 1.0f) * (angle - inner) / (widest - inner);
        }
    }

    void AudioSystemImpl::SetComponentData(ComponentDataRegistry* data)
    {
        _data = data;
        if (!_data)
            return;
        const DataTypeDesc source = { AudioSourceDataKey, sizeof(AudioSourceData), alignof(AudioSourceData), SourceLayoutHash, DataTypeFlags::None };
        _sourceType = _data->RegisterType(_ownerModuleId, &source);
        const DataTypeDesc listener = { AudioListenerDataKey, sizeof(AudioListenerData), alignof(AudioListenerData), ListenerLayoutHash, DataTypeFlags::None };
        _listenerType = _data->RegisterType(_ownerModuleId, &listener);
        const DataTypeDesc zone = { ReverbZoneDataKey, sizeof(ReverbZoneData), alignof(ReverbZoneData), ZoneLayoutHash, DataTypeFlags::None };
        _zoneType = _data->RegisterType(_ownerModuleId, &zone);
        const DataTypeDesc portal = { AudioPortalDataKey, sizeof(AudioPortalData), alignof(AudioPortalData), PortalLayoutHash, DataTypeFlags::None };
        _portalType = _data->RegisterType(_ownerModuleId, &portal);
    }

    bool AudioSystemImpl::IsClipBackend() const
    {
        return _backend && HasCaps(_backend->GetCapabilities(), AudioCaps::PlaysClips);
    }

    bool AudioSystemImpl::IsHeld(const PlayState& state) const
    {
        return state.Paused || (_scene == AudioSceneState::Paused && !HasFlag(state.Flags, AudioPlayFlags::Preview));
    }

    // ---- Buses

    void AudioSystemImpl::SetDefaultMixer()
    {
        const AudioBusSettings buses[] = {
            { MasterAudioBus, "", 1.0f, 0, 0, AudioBusFull::StopOldest },
            { "Music", MasterAudioBus, 1.0f, 0, 0, AudioBusFull::StopOldest },
            { DefaultAudioBus, MasterAudioBus, 1.0f, 0, 0, AudioBusFull::StopOldest },
            { "Voice", MasterAudioBus, 1.0f, 0, 0, AudioBusFull::StopOldest },
            { "UI", MasterAudioBus, 1.0f, 0, 0, AudioBusFull::StopOldest },
        };
        AudioMixerSettings settings = { sizeof(AudioMixerSettings), DefaultMaxVoices, buses, static_cast<uint32_t>(std::size(buses)), DefaultOcclusionRays, ~0u, 0 };
        ApplyMixer(&settings);
    }

    bool AudioSystemImpl::ApplyMixer(const AudioMixerSettings* settings)
    {
        if (!settings || settings->Size < sizeof(AudioMixerSettings) || (settings->BusCount && !settings->Buses))
            return false;
        std::vector<Bus> buses(1);
        buses[0].Name = MasterAudioBus;
        for (uint32_t i = 0; i < settings->BusCount; ++i)
        {
            const AudioBusSettings& from = settings->Buses[i];
            if (!from.Name || !*from.Name)
                continue;
            const bool master = std::strcmp(from.Name, MasterAudioBus) == 0;
            if (!master && std::any_of(buses.begin(), buses.end(), [&](const Bus& b) { return b.Name == from.Name; }))
                continue;
            Bus& bus = master ? buses[0] : buses.emplace_back();
            bus.Name = from.Name;
            bus.Output = master || !from.Output ? "" : from.Output;
            bus.Volume = (std::max)(from.Volume, 0.0f);
            bus.Flags = from.Flags;
            bus.MaxVoices = from.MaxVoices;
            bus.WhenFull = from.WhenFull;
        }
        for (Bus& bus : buses)
            bus.GameVolume = GetBusVolume(bus.Name.c_str());
        for (size_t i = 1; i < buses.size(); ++i)
        {
            buses[i].Parent = 0;
            for (size_t p = 0; p < buses.size(); ++p)
                if (p != i && buses[p].Name == buses[i].Output)
                    buses[i].Parent = static_cast<int32_t>(p);
        }
        for (size_t i = 1; i < buses.size(); ++i)
        {
            size_t steps = 0;
            for (int32_t at = static_cast<int32_t>(i); at > 0 && steps <= buses.size(); at = buses[at].Parent)
                ++steps;
            if (steps > buses.size())
                buses[i].Parent = 0;
        }
        _buses = std::move(buses);
        _maxVoices = (std::max)(settings->MaxVoices, 1u);
        _raysPerFrame = (std::min)(settings->RaysPerFrame, 4096u);
        _occlusionLayers = settings->OcclusionLayers;
        const bool solo = std::any_of(_buses.begin() + 1, _buses.end(), [](const Bus& b) { return (b.Flags & AudioBusFlags::Solo) != 0; });
        for (size_t i = 0; i < _buses.size(); ++i)
        {
            _buses[i].Heard = !solo;
            for (int32_t at = static_cast<int32_t>(i); solo && at > 0; at = _buses[at].Parent)
                if (_buses[at].Flags & AudioBusFlags::Solo)
                    _buses[i].Heard = true;
        }
        for (auto& [id, state] : _plays)
            state.BusIndex = FindBus(state.Bus.c_str());
        SendBuses();
        return true;
    }

    void AudioSystemImpl::SendBuses()
    {
        if (!_backend)
            return;
        std::vector<AudioBusDesc> descs;
        for (const Bus& bus : _buses)
            descs.push_back({ bus.Name.c_str(), bus.Parent >= 0 ? _buses[bus.Parent].Name.c_str() : nullptr,
                              (bus.Flags & AudioBusFlags::Mute) ? 0.0f : bus.Volume * bus.GameVolume, 0 });
        _backend->SetBuses(descs.data(), static_cast<uint32_t>(descs.size()));
    }

    int32_t AudioSystemImpl::FindBus(const char* name) const
    {
        const char* wanted = name && *name ? name : DefaultAudioBus;
        for (size_t i = 0; i < _buses.size(); ++i)
            if (_buses[i].Name == wanted)
                return static_cast<int32_t>(i);
        return 0;
    }

    float AudioSystemImpl::BusGain(int32_t bus) const
    {
        float gain = _buses[bus].Heard ? 1.0f : 0.0f;
        for (int32_t at = bus; at >= 0; at = _buses[at].Parent)
            gain *= (_buses[at].Flags & AudioBusFlags::Mute) ? 0.0f : _buses[at].Volume * _buses[at].GameVolume;
        return gain;
    }

    bool AudioSystemImpl::SetBusVolume(const char* bus, float volume)
    {
        for (Bus& b : _buses)
        {
            if (!bus || b.Name != bus)
                continue;
            b.GameVolume = std::isfinite(volume) ? (std::clamp)(volume, 0.0f, 4.0f) : 1.0f;
            SendBuses();
            return true;
        }
        return false;
    }

    float AudioSystemImpl::GetBusVolume(const char* bus) const
    {
        for (const Bus& b : _buses)
            if (bus && b.Name == bus)
                return b.GameVolume;
        return 1.0f;
    }

    int32_t AudioSystemImpl::CountVoices(int32_t bus) const
    {
        int32_t count = 0;
        for (const auto& [id, state] : _plays)
        {
            if (!state.Voice || state.Stopping || HasFlag(state.Flags, AudioPlayFlags::Preview))
                continue;
            for (int32_t at = state.BusIndex; at >= 0; at = _buses[at].Parent)
                if (at == bus)
                    ++count;
        }
        return count;
    }

    int32_t AudioSystemImpl::GetBusStatus(AudioBusStatus* out, int32_t capacity)
    {
        const int32_t count = static_cast<int32_t>(_buses.size());
        if (!out)
            return count;
        std::vector<AudioBusLevel> levels(_buses.size());
        if (_backend)
            _backend->GetBusLevels(levels.data(), count);
        for (int32_t i = 0; i < (std::min)(count, capacity); ++i)
            out[i] = { CountVoices(i), levels[i].Left, levels[i].Right, 0 };
        return count;
    }

    int32_t AudioSystemImpl::GetVoices(AudioVoiceInfo* out, int32_t capacity) const
    {
        if (!out || capacity <= 0)
            return static_cast<int32_t>(_plays.size());
        std::vector<AudioVoiceInfo> all;
        all.reserve(_plays.size());
        for (const auto& [id, state] : _plays)
        {
            const float to[3] = { state.Position[0] - _listener.Position[0], state.Position[1] - _listener.Position[1], state.Position[2] - _listener.Position[2] };
            all.push_back({ ResourceGUID{ state.OwnerHi, state.OwnerLo }, state.Emitter, id, static_cast<uint32_t>(state.BusIndex), state.Priority,
                            state.Level, IsHeld(state) && state.Voice ? AudioPlayStatus::Paused : state.Status, state.ReverbSend,
                            HasFlag(state.Flags, AudioPlayFlags::Spatial) ? std::sqrt(Dot(to, to)) : -1.0f, state.DirectGain,
                            state.CutoffHz < AcousticSolver::OpenHz ? state.CutoffHz : 0.0f, state.PortalShare });
        }
        std::sort(all.begin(), all.end(), [](const AudioVoiceInfo& a, const AudioVoiceInfo& b)
            {
                const bool heardA = a.Status <= AudioPlayStatus::Paused, heardB = b.Status <= AudioPlayStatus::Paused;
                if (heardA != heardB)
                    return heardA;
                if (a.Priority != b.Priority)
                    return a.Priority < b.Priority;
                return a.Play < b.Play;
            });
        std::copy_n(all.begin(), (std::min)(all.size(), static_cast<size_t>(capacity)), out);
        return static_cast<int32_t>(all.size());
    }

    // ---- Voices

    float AudioSystemImpl::GainOf(const PlayState& state) const
    {
        if (!IsClipBackend())
            return 1.0f;
        if (!_buses[state.BusIndex].Heard)
            return 0.0f;
        if (!HasFlag(state.Flags, AudioPlayFlags::Spatial) || state.SpatialBlend <= 0.0f)
            return 1.0f;
        const float to[3] = { _listener.Position[0] - state.Position[0], _listener.Position[1] - state.Position[1], _listener.Position[2] - state.Position[2] };
        const float distance = std::sqrt(Dot(to, to));
        const float gain = AudioDistanceGain(distance, state.MinDistance, state.MaxDistance)
            * ConeGain(state.Forward, to, distance, state.ConeInner, state.ConeOuter, state.ConeVolume);
        return 1.0f + (gain - 1.0f) * (std::min)(state.SpatialBlend, 1.0f);
    }

    void AudioSystemImpl::ReadPose(PlayState& state, float dt, bool moving)
    {
        TransformData world = {};
        if (!state.Emitter || !_transforms || !HasFlag(state.Flags, AudioPlayFlags::Spatial) || !_transforms->GetWorld(state.Emitter, &world))
            return;
        if (moving)
            Follow(state.Position, world.Position, dt, state.Velocity);
        std::memcpy(state.Position, world.Position, sizeof(state.Position));
        Rotate(world.Rotation, 0.0f, 0.0f, 1.0f, state.Forward);
    }

    bool AudioSystemImpl::MakeRoom(int32_t bus)
    {
        for (int32_t at = bus; at >= 0; at = _buses[at].Parent)
        {
            const uint32_t most = _buses[at].MaxVoices;
            while (most && CountVoices(at) >= static_cast<int32_t>(most))
            {
                if (_buses[at].WhenFull == AudioBusFull::DontPlay)
                    return false;
                AudioPlayID victim = 0;
                float quietest = 0.0f;
                for (const auto& [id, state] : _plays)
                {
                    if (!state.Voice || state.Stopping || HasFlag(state.Flags, AudioPlayFlags::Preview))
                        continue;
                    bool inside = false;
                    for (int32_t k = state.BusIndex; k >= 0; k = _buses[k].Parent)
                        inside |= k == at;
                    if (!inside)
                        continue;
                    const bool better = _buses[at].WhenFull == AudioBusFull::StopQuietest
                        ? state.Level < quietest || (state.Level == quietest && id < victim)
                        : id < victim;
                    if (!victim || better)
                    {
                        victim = id;
                        quietest = state.Level;
                    }
                }
                if (!victim)
                    break;
                Stop(victim, _plays[victim].Fresh ? 0.0f : VirtualFade);
            }
        }
        return true;
    }

    void AudioSystemImpl::MakeVirtual(AudioPlayID id, PlayState& state, AudioPlayStatus why)
    {
        state.Status = why;
        if (!state.Voice)
            return;
        state.Frame = static_cast<double>(FrameOf(id, state));
        _backend->StopVoice(state.Voice, VirtualFade);
        _playOfVoice.erase(state.Voice);
        state.Voice = 0;
        RetireStream(id);
    }

    void AudioSystemImpl::SelectVoices(float dt)
    {
        std::vector<AudioPlayID> ended;
        _order.clear();
        for (auto& [id, state] : _plays)
        {
            state.Fresh = false;
            if (state.Voice && (state.Stopping || HasFlag(state.Flags, AudioPlayFlags::Preview)))
                continue;
            if (!state.Voice && !IsHeld(state))
            {
                state.Frame += static_cast<double>(dt) * state.Pitch * state.SampleRate;
                if (HasFlag(state.Flags, AudioPlayFlags::Loop))
                    state.Frame = state.FrameCount ? std::fmod(state.Frame, static_cast<double>(state.FrameCount)) : 0.0;
                else if (state.Frame >= static_cast<double>(state.FrameCount))
                {
                    ended.push_back(id);
                    continue;
                }
            }
            _order.push_back({ &state, id, state.Level * (state.Voice ? KeepVoiceBias : 1.0f) });
        }
        std::sort(_order.begin(), _order.end(), [](const Candidate& a, const Candidate& b)
            {
                if (a.State->Priority != b.State->Priority)
                    return a.State->Priority < b.State->Priority;
                return a.Level != b.Level ? a.Level > b.Level : a.Id < b.Id;
            });
        for (Bus& bus : _buses)
            bus.Voices = 0;
        uint32_t heard = 0;
        std::vector<AudioPlayID> starting;
        for (const Candidate& c : _order)
        {
            AudioPlayStatus status = AudioPlayStatus::Playing;
            if (c.State->Level <= SilentLevel)
                status = AudioPlayStatus::Silent;
            else if (heard >= _maxVoices)
                status = AudioPlayStatus::OverLimit;
            for (int32_t at = c.State->BusIndex; at >= 0 && status == AudioPlayStatus::Playing; at = _buses[at].Parent)
                if (_buses[at].MaxVoices && _buses[at].Voices >= _buses[at].MaxVoices)
                    status = AudioPlayStatus::BusFull;
            if (status != AudioPlayStatus::Playing)
            {
                MakeVirtual(c.Id, *c.State, status);
                continue;
            }
            ++heard;
            for (int32_t at = c.State->BusIndex; at >= 0; at = _buses[at].Parent)
                ++_buses[at].Voices;
            c.State->Status = status;
            if (!c.State->Voice)
                starting.push_back(c.Id);
        }
        for (AudioPlayID id : starting)
            if (!StartVoice(id, _plays[id], ResumeFade))
                ended.push_back(id);
        for (AudioPlayID id : ended)
            EndPlay(id);
    }

    void AudioSystemImpl::SetPlayPaused(AudioPlayID play, bool paused)
    {
        auto it = _plays.find(play);
        if (it == _plays.end() || it->second.Paused == paused)
            return;
        it->second.Paused = paused;
        if (_backend && it->second.Voice)
            _backend->SetVoicePaused(it->second.Voice, IsHeld(it->second));
    }

    // ---- Walls

    SceneGraph* AudioSystemImpl::FindGraph() const
    {
        return _registry ? _registry->GetEngine()->GetSubsystem<SceneGraph>(_ownerModuleId) : nullptr;
    }

    bool AudioSystemImpl::IsOccludable(const PlayState& state) const
    {
        return _raysPerFrame && _occlusionLayers && _scene != AudioSceneState::Stopped && !state.FixedWall && state.SpatialBlend > 0.0f
            && HasFlag(state.Flags, AudioPlayFlags::Spatial) && !HasFlag(state.Flags, AudioPlayFlags::NoOcclusion)
            && !HasFlag(state.Flags, AudioPlayFlags::Preview) && _solver.IsAvailable();
    }

    void AudioSystemImpl::TraceWalls(SceneGraph* graph, PlayState& state)
    {
        const AcousticQuery query = { _listener.Position, _listenerActor, state.Position, state.Emitter, state.SourceRadius,
                                      !HasFlag(state.Flags, AudioPlayFlags::NoTransmission), _occlusionLayers, state.MinDistance, state.MaxDistance };
        const int32_t rays = _solver.Trace(graph, query, _portals, state.Trace);
        _raysLeft -= rays;
        _raysCast += rays;
        state.Traced = true;
        state.Waited = 0;
    }

    void AudioSystemImpl::AimAcoustics(PlayState& state, float* shift) const
    {
        const float blend = (std::min)(state.SpatialBlend, 1.0f);
        const AcousticTrace& trace = state.Trace;
        float energy[3] = { trace.Energy[0], trace.Energy[1], trace.Energy[2] };
        shift[0] = shift[1] = shift[2] = 0.0f;
        state.PortalShare = 0.0f;
        if (trace.Portal)
        {
            const float to[3] = { trace.PortalPoint[0] - _listener.Position[0], trace.PortalPoint[1] - _listener.Position[1], trace.PortalPoint[2] - _listener.Position[2] };
            const float on[3] = { state.Position[0] - trace.PortalPoint[0], state.Position[1] - trace.PortalPoint[1], state.Position[2] - trace.PortalPoint[2] };
            const float direct[3] = { state.Position[0] - _listener.Position[0], state.Position[1] - _listener.Position[1], state.Position[2] - _listener.Position[2] };
            const float reach = std::sqrt(Dot(to, to));
            const float way = reach + std::sqrt(Dot(on, on));
            const float straight = AudioDistanceGain(std::sqrt(Dot(direct, direct)), state.MinDistance, state.MaxDistance);
            const float ratio = straight > 0.0f ? AudioDistanceGain(way, state.MinDistance, state.MaxDistance) / straight : 0.0f;
            const float passed = trace.PortalEnergy[0] * ratio * ratio;
            if (passed > 0.0f && reach > 1e-3f)
            {
                state.PortalShare = passed / (passed + energy[0]);
                for (int i = 0; i < 3; ++i)
                    shift[i] = (_listener.Position[i] + to[i] * (way / reach) - state.Position[i]) * state.PortalShare;
                for (int band = 0; band < 3; ++band)
                    energy[band] = (std::min)(energy[band] + trace.PortalEnergy[band] * ratio * ratio, 1.0f);
            }
        }
        for (float& band : energy)
            band = 1.0f + (band - 1.0f) * blend;
        AcousticSolver::ToFilter(energy, state.TargetGain, state.TargetHz);
    }

    void AudioSystemImpl::SnapAcoustics(PlayState& state) const
    {
        AimAcoustics(state, state.Shift);
        state.DirectGain = state.TargetGain;
        state.CutoffHz = state.TargetHz;
    }

    void AudioSystemImpl::CollectPortals()
    {
        _portals.clear();
        if (!_data || !_transforms || _scene == AudioSceneState::Stopped)
            return;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* portals = static_cast<const AudioPortalData*>(_data->GetDenseActive(_portalType, &owners, &count));
        for (uint32_t i = 0; i < count; ++i)
        {
            TransformData world = {};
            const float strength = (std::min)(portals[i].Strength, 1.0f);
            if (!(strength > 0.0f) || !_transforms->GetWorld(owners[i], &world))
                continue;
            AcousticPortal portal = {};
            portal.Actor = owners[i];
            portal.Strength = strength;
            std::memcpy(portal.Center, world.Position, sizeof(portal.Center));
            Rotate(world.Rotation, 1.0f, 0.0f, 0.0f, portal.Right);
            Rotate(world.Rotation, 0.0f, 1.0f, 0.0f, portal.Up);
            for (int axis = 0; axis < 2; ++axis)
                portal.HalfSize[axis] = std::fabs(portals[i].Size[axis] * world.Scale[axis]) * 0.5f;
            if (portal.HalfSize[0] > 0.0f && portal.HalfSize[1] > 0.0f)
                _portals.push_back(portal);
        }
    }

    // ---- Reverb

    void AudioSystemImpl::UpdateReverb(float dt)
    {
        float wet = 0.0f;
        float decay = _reverbDecay;
        _zones.clear();
        if (_data && _transforms && _scene != AudioSceneState::Stopped)
        {
            const ActorID* owners = nullptr;
            uint32_t count = 0;
            const auto* zones = static_cast<const ReverbZoneData*>(_data->GetDenseActive(_zoneType, &owners, &count));
            for (uint32_t i = 0; i < count; ++i)
                _zones.push_back({ &zones[i], owners[i] });
            std::stable_sort(_zones.begin(), _zones.end(), [](const ReverbZone& a, const ReverbZone& b) { return a.Data->Priority < b.Data->Priority; });
        }
        for (const ReverbZone& zone : _zones)
        {
            float outside = 0.0f;
            TransformData world = {};
            if (zone.Data->Shape != ReverbZoneShape::Global)
            {
                if (!_transforms->GetWorld(zone.Actor, &world))
                    continue;
                const float to[3] = { _listener.Position[0] - world.Position[0], _listener.Position[1] - world.Position[1], _listener.Position[2] - world.Position[2] };
                if (zone.Data->Shape == ReverbZoneShape::Sphere)
                {
                    const float scale = (std::max)({ std::fabs(world.Scale[0]), std::fabs(world.Scale[1]), std::fabs(world.Scale[2]) });
                    outside = (std::max)(std::sqrt(Dot(to, to)) - std::fabs(zone.Data->Size[0]) * 0.5f * scale, 0.0f);
                }
                else
                {
                    float squared = 0.0f;
                    for (int axis = 0; axis < 3; ++axis)
                    {
                        float direction[3];
                        Rotate(world.Rotation, axis == 0 ? 1.0f : 0.0f, axis == 1 ? 1.0f : 0.0f, axis == 2 ? 1.0f : 0.0f, direction);
                        const float past = (std::max)(std::fabs(Dot(to, direction)) - std::fabs(zone.Data->Size[axis] * world.Scale[axis]) * 0.5f, 0.0f);
                        squared += past * past;
                    }
                    outside = std::sqrt(squared);
                }
            }
            const float influence = outside <= 0.0f ? 1.0f : zone.Data->BlendDistance > 0.0f ? 1.0f - outside / zone.Data->BlendDistance : 0.0f;
            if (influence <= 0.0f)
                continue;
            const float zoneDecay = (std::clamp)(zone.Data->Decay, ShortestDecay, LongestDecay);
            decay = wet > 0.0f ? decay + (zoneDecay - decay) * influence : zoneDecay;
            wet += ((std::clamp)(zone.Data->Wet, 0.0f, 1.0f) - wet) * influence;
        }
        const float blend = 1.0f - std::exp(-dt / AcousticSmoothing);
        _reverbDecay = _reverbWet > 0.0f ? _reverbDecay + (decay - _reverbDecay) * blend : decay;
        _reverbWet += (wet - _reverbWet) * blend;
        if (std::fabs(wet - _reverbWet) < 0.0005f)
            _reverbWet = wet;
        if (std::fabs(_reverbDecay - _sentDecay) > 0.001f)
        {
            _sentDecay = _reverbDecay;
            const AudioReverbDesc desc = { sizeof(AudioReverbDesc), _reverbDecay };
            _backend->SetReverb(&desc);
        }
    }

    // Buses other than the master aren't between a voice and the reverb, so their volume is in the send.
    float AudioSystemImpl::ReverbSendOf(const PlayState& state) const
    {
        if (_reverbWet <= 0.0f || state.Gain <= 0.0f || HasFlag(state.Flags, AudioPlayFlags::Preview) || !HasFlag(state.Flags, AudioPlayFlags::Spatial))
            return 0.0f;
        const float boost = (std::min)(1.0f / std::sqrt(state.Gain), MostReverbBoost);
        float buses = 1.0f;
        for (int32_t at = state.BusIndex; at > 0 && IsClipBackend(); at = _buses[at].Parent)
            buses *= (_buses[at].Flags & AudioBusFlags::Mute) ? 0.0f : _buses[at].Volume * _buses[at].GameVolume;
        return _reverbWet * (std::min)(state.SpatialBlend, 1.0f) * boost * buses;
    }

    // Traces the plays that waited longest for their importance, as far as the frame's rays go, and eases every play to
    // its target. A play that was never traced takes its first result at once.
    void AudioSystemImpl::UpdateAcoustics(float dt)
    {
        _order.clear();
        for (auto& [id, state] : _plays)
        {
            if (IsOccludable(state))
            {
                if (state.Gain <= SilentLevel || IsHeld(state) || state.Stopping)
                    continue;
                ++state.Waited;
                const float importance = (0.1f + state.Gain) * static_cast<float>(256u - (std::min)(state.Priority, 255u));
                _order.push_back({ &state, id, state.Traced ? importance * static_cast<float>(state.Waited) : importance * 1e6f });
            }
            else if (!state.FixedWall)
            {
                state.Traced = false;
                state.TargetGain = 1.0f;
                state.TargetHz = AcousticSolver::OpenHz;
            }
        }
        std::sort(_order.begin(), _order.end(), [](const Candidate& a, const Candidate& b) { return a.Level != b.Level ? a.Level > b.Level : a.Id < b.Id; });
        SceneGraph* graph = _order.empty() ? nullptr : FindGraph();
        for (size_t i = 0; i < _order.size(); ++i)
        {
            PlayState& state = *_order[i].State;
            if (i > 0 && _raysLeft < AcousticSolver::CostOf(state.SourceRadius))
                break;
            const bool first = !state.Traced;
            TraceWalls(graph, state);
            if (first && state.Fresh)
                SnapAcoustics(state);
        }

        const float blend = 1.0f - std::exp(-dt / AcousticSmoothing);
        for (auto& [id, state] : _plays)
        {
            float shift[3] = {};
            if (state.Traced && !state.FixedWall)
                AimAcoustics(state, shift);
            else
                state.PortalShare = 0.0f;
            for (int i = 0; i < 3; ++i)
            {
                state.Shift[i] += (shift[i] - state.Shift[i]) * blend;
                if (std::fabs(shift[i] - state.Shift[i]) < 0.001f)
                    state.Shift[i] = shift[i];
            }
            if (state.DirectGain != state.TargetGain)
            {
                state.DirectGain += (state.TargetGain - state.DirectGain) * blend;
                if (std::fabs(state.TargetGain - state.DirectGain) < 0.0005f)
                    state.DirectGain = state.TargetGain;
            }
            if (state.CutoffHz != state.TargetHz)
            {
                state.CutoffHz *= std::pow(state.TargetHz / state.CutoffHz, blend);
                if (std::fabs(state.TargetHz / state.CutoffHz - 1.0f) < 0.005f)
                    state.CutoffHz = state.TargetHz;
            }
        }
    }

    void AudioSystemImpl::SetPlayTransmission(AudioPlayID play, const float* transmission)
    {
        auto it = _plays.find(play);
        if (it == _plays.end())
            return;
        PlayState& state = it->second;
        state.FixedWall = transmission != nullptr;
        if (!transmission)
            return;
        AcousticSolver::ToFilter(transmission, state.TargetGain, state.TargetHz);
        if (state.Fresh)
        {
            state.DirectGain = state.TargetGain;
            state.CutoffHz = state.TargetHz;
        }
    }

    bool AudioSystemImpl::GetAcoustics(AudioPlayID play, AudioAcoustics* out) const
    {
        auto it = _plays.find(play);
        if (it == _plays.end() || !it->second.Traced || !out || out->Size < sizeof(AudioAcoustics))
            return false;
        const PlayState& state = it->second;
        *out = {};
        out->Size = sizeof(AudioAcoustics);
        out->RayCount = static_cast<uint32_t>(state.Trace.RayCount);
        out->DirectGain = state.DirectGain;
        out->LowPassHz = state.CutoffHz < AcousticSolver::OpenHz ? state.CutoffHz : 0.0f;
        out->Walls = static_cast<uint32_t>(state.Trace.Walls);
        std::memcpy(out->Listener, state.Trace.Listener, sizeof(out->Listener));
        std::memcpy(out->RayEnds, state.Trace.RayEnds, sizeof(out->RayEnds));
        for (int32_t i = 0; i < state.Trace.RayCount; ++i)
            out->RayGains[i] = std::sqrt(state.Trace.RayEnergy[i][0]);
        out->Portal = state.PortalShare > 0.0f ? state.Trace.Portal : 0;
        std::memcpy(out->PortalPoint, state.Trace.PortalPoint, sizeof(out->PortalPoint));
        out->PortalShare = state.PortalShare;
        return true;
    }

    // ---- The scene

    namespace
    {
        constexpr AudioPlayFlags WallFlags = AudioPlayFlags::NoOcclusion | AudioPlayFlags::NoTransmission;

        AudioPlayFlags WallFlagsOf(const AudioSourceData& data)
        {
            const uint32_t flags = static_cast<uint32_t>(data.Flags);
            return (flags & static_cast<uint32_t>(AudioSourceFlags::Occlusion) ? AudioPlayFlags::None : AudioPlayFlags::NoOcclusion)
                | (flags & static_cast<uint32_t>(AudioSourceFlags::Transmission) ? AudioPlayFlags::None : AudioPlayFlags::NoTransmission);
        }
    }

    void AudioSystemImpl::SetSceneState(AudioSceneState state)
    {
        if (_scene == state)
            return;
        const AudioSceneState before = _scene;
        _scene = state;
        if (state == AudioSceneState::Stopped)
        {
            _sources.clear();
            std::vector<AudioPlayID> plays;
            for (const auto& [id, play] : _plays)
                if (!HasFlag(play.Flags, AudioPlayFlags::Preview))
                    plays.push_back(id);
            for (AudioPlayID id : plays)
                Stop(id, before == AudioSceneState::Paused ? 0.0f : StopFade);
            for (Bus& bus : _buses)
                bus.GameVolume = 1.0f;
            SendBuses();
            return;
        }
        if (!_backend)
            return;
        for (const auto& [id, play] : _plays)
            if (play.Voice && !play.Stopping && !HasFlag(play.Flags, AudioPlayFlags::Preview))
                _backend->SetVoicePaused(play.Voice, IsHeld(play));
    }

    AudioPlayID AudioSystemImpl::StartSource(ActorID actor, SourceState& source)
    {
        const AudioSourceData& data = source.Data;
        AudioPlayDesc desc = DefaultAudioPlay();
        const uint32_t flags = static_cast<uint32_t>(data.Flags);
        if (flags & static_cast<uint32_t>(AudioSourceFlags::Loop))
            desc.Flags = desc.Flags | AudioPlayFlags::Loop;
        if (!(flags & static_cast<uint32_t>(AudioSourceFlags::Doppler)))
            desc.Flags = desc.Flags | AudioPlayFlags::NoDoppler;
        desc.Flags = desc.Flags | WallFlagsOf(data);
        desc.SourceRadius = data.SourceRadius;
        desc.Emitter = actor;
        desc.Volume = data.Volume;
        desc.Pitch = data.Pitch > 0.0f ? data.Pitch : 1.0f;
        desc.Priority = data.Priority;
        desc.SpatialBlend = data.SpatialBlend;
        desc.MinDistance = data.MinDistance;
        desc.MaxDistance = data.MaxDistance;
        desc.ConeInner = data.ConeInnerAngle;
        desc.ConeOuter = data.ConeOuterAngle < 360.0f ? data.ConeOuterAngle : 0.0f;
        desc.ConeVolume = data.ConeOuterVolume;
        if (_plays.contains(source.Play))
            Stop(source.Play, StopFade);
        source.Play = PlayClip(&data.Event, &desc);
        return source.Play;
    }

    void AudioSystemImpl::ApplySource(const AudioSourceData& data, PlayState& state)
    {
        state.Volume = state.EventVolume * data.Volume;
        state.Pitch = state.EventPitch * (data.Pitch > 0.0f ? data.Pitch : 1.0f);
        state.Priority = data.Priority;
        state.SpatialBlend = data.SpatialBlend;
        state.MinDistance = data.MinDistance > 0.0f ? data.MinDistance : state.EventMinDistance;
        state.MaxDistance = data.MaxDistance > 0.0f ? data.MaxDistance : state.EventMaxDistance;
        state.ConeInner = data.ConeInnerAngle;
        state.ConeOuter = data.ConeOuterAngle < 360.0f ? data.ConeOuterAngle : 0.0f;
        state.ConeVolume = data.ConeOuterVolume;
        state.SourceRadius = data.SourceRadius;
        state.Flags = static_cast<AudioPlayFlags>(static_cast<uint32_t>(state.Flags) & ~static_cast<uint32_t>(WallFlags)) | WallFlagsOf(data);
    }

    AudioPlayID AudioSystemImpl::PlaySource(ActorID actor)
    {
        if (!_backend || !_data || _scene == AudioSceneState::Stopped)
            return 0;
        const auto* data = static_cast<const AudioSourceData*>(_data->Get(_sourceType, actor));
        if (!data || !_data->IsActorActive(actor))
            return 0;
        SourceState& source = _sources[actor];
        source.Started = true;
        source.Data = *data;
        return StartSource(actor, source);
    }

    void AudioSystemImpl::StopSource(ActorID actor, float fadeSeconds)
    {
        auto it = _sources.find(actor);
        if (it == _sources.end())
        {
            if (_scene != AudioSceneState::Stopped)
                _sources[actor].Started = true;
            return;
        }
        it->second.Started = true;
        Stop(it->second.Play, fadeSeconds);
        it->second.Play = 0;
    }

    AudioPlayID AudioSystemImpl::GetSourcePlay(ActorID actor) const
    {
        auto it = _sources.find(actor);
        return it != _sources.end() && _plays.contains(it->second.Play) ? it->second.Play : 0;
    }

    void AudioSystemImpl::UpdateSources()
    {
        if (!_data || _scene == AudioSceneState::Stopped)
            return;
        for (auto& [actor, source] : _sources)
            source.Seen = false;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* elements = static_cast<const AudioSourceData*>(_data->GetDenseActive(_sourceType, &owners, &count));
        for (uint32_t i = 0; i < count; ++i)
        {
            SourceState& source = _sources[owners[i]];
            const AudioSourceData old = source.Data;
            source.Seen = true;
            source.Data = elements[i];
            if (!source.Started && _scene == AudioSceneState::Playing)
            {
                source.Started = true;
                if (static_cast<uint32_t>(source.Data.Flags) & static_cast<uint32_t>(AudioSourceFlags::PlayOnStart))
                    StartSource(owners[i], source);
                continue;
            }
            auto play = _plays.find(source.Play);
            if (play == _plays.end() || std::memcmp(&old, &source.Data, sizeof(old)) == 0)
                continue;
            const uint32_t restart = static_cast<uint32_t>(AudioSourceFlags::Loop) | static_cast<uint32_t>(AudioSourceFlags::Doppler);
            if (old.Event.Hi != source.Data.Event.Hi || old.Event.Lo != source.Data.Event.Lo
                || ((static_cast<uint32_t>(old.Flags) ^ static_cast<uint32_t>(source.Data.Flags)) & restart))
                StartSource(owners[i], source);
            else
                ApplySource(source.Data, play->second);
        }
        for (auto it = _sources.begin(); it != _sources.end();)
        {
            if (it->second.Seen)
            {
                ++it;
                continue;
            }
            Stop(it->second.Play, StopFade);
            it = _sources.erase(it);
        }
    }

    void AudioSystemImpl::UpdateListener(float dt)
    {
        if (!_data || !_transforms || _scene == AudioSceneState::Stopped)
            return;
        ActorID best = 0;
        int32_t priority = 0;
        const ActorID* owners = nullptr;
        uint32_t count = 0;
        const auto* listeners = static_cast<const AudioListenerData*>(_data->GetDenseActive(_listenerType, &owners, &count));
        for (uint32_t i = 0; i < count; ++i)
            if (!best || listeners[i].Priority > priority)
            {
                best = owners[i];
                priority = listeners[i].Priority;
            }
        const DataTypeID cameraType = best ? 0 : _data->FindType(CameraDataKey);
        if (cameraType)
        {
            const auto* cameras = static_cast<const CameraData*>(_data->GetDenseActive(cameraType, &owners, &count));
            for (uint32_t i = 0; i < count; ++i)
            {
                if (!(static_cast<uint32_t>(cameras[i].Flags) & static_cast<uint32_t>(CameraFlags::Main)) || cameras[i].Target == CameraTarget::RenderTexture)
                    continue;
                if (!best || cameras[i].Priority > priority)
                {
                    best = owners[i];
                    priority = cameras[i].Priority;
                }
            }
        }
        TransformData world = {};
        if (!best || !_transforms->GetWorld(best, &world))
            return;
        AudioListenerPose pose = _listener;
        if (best == _listenerActor && _scene == AudioSceneState::Playing)
            Follow(_listener.Position, world.Position, dt, pose.Velocity);
        else
            pose.Velocity[0] = pose.Velocity[1] = pose.Velocity[2] = 0.0f;
        _listenerActor = best;
        std::memcpy(pose.Position, world.Position, sizeof(pose.Position));
        Rotate(world.Rotation, 0.0f, 0.0f, 1.0f, pose.Forward);
        Rotate(world.Rotation, 0.0f, 1.0f, 0.0f, pose.Up);
        if (std::memcmp(&pose, &_listener, sizeof(pose)) != 0)
            SetListener(&pose);
    }
}
