// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    [System.Flags]
    public enum AudioCaps : uint
    {
        None = 0,
        PlaysClips = 1u << 0,
        PlaysEvents = 1u << 1,
        OwnsMixer = 1u << 2,
    }

    // A sound the engine can play: clip samples or a backend event name. 0 = none.
    public readonly struct AudioSound
    {
        public readonly uint Id;
        public AudioSound(uint id) { Id = id; }
        public bool IsValid => Id != 0;
        public override string ToString() => $"AudioSound({Id})";
    }

    // One play. 0 = nothing started (no backend, unknown sound).
    public readonly struct AudioPlay
    {
        public readonly uint Id;
        public AudioPlay(uint id) { Id = id; }
        public bool IsValid => Id != 0;
        public bool IsPlaying => Audio.IsPlaying(this);
        public void Stop(float fadeSeconds = 0.0f) => Audio.Stop(this, fadeSeconds);
        public void Pause() => Audio.SetPaused(this, true);
        public void Resume() => Audio.SetPaused(this, false);
        public override string ToString() => $"AudioPlay({Id})";
    }

    public struct AudioPlayOptions
    {
        // The actor the sound belongs to; a spatial play follows its world position, and destroying it ends the play.
        public ActorID Emitter;
        // Positioned in 3D (at Emitter, or at Position without one).
        public bool Spatial;
        public bool Loop;
        public Vector3 Position;
        public float Volume;
        public float Pitch;
        public float FadeInSeconds;
        // Distance attenuation; 0 = the event's.
        public float MinDistance;
        public float MaxDistance;
        // 0 (most important) to 255; the least important go silent first when too many sounds play.
        public int Priority;
        // 0 = 2D, 1 = fully 3D.
        public float SpatialBlend;
        // A mixer bus; null = the event's.
        public string? Bus;
        // Movement doesn't change the pitch.
        public bool NoDoppler;
        // An editor preview: play mode and the voice limits leave it alone.
        public bool Preview;
        // How big the source is, for walls that hide only part of it.
        public float SourceRadius;
        // Walls between a spatial play and the listener don't change it, or stop it whole whatever they are made of.
        public bool NoOcclusion;
        public bool NoTransmission;

        public static AudioPlayOptions EditorPreview => Default with { Preview = true };
        public static AudioPlayOptions Default => new() { Volume = 1.0f, Pitch = 1.0f, Priority = Audio.DefaultPriority, SpatialBlend = 1.0f };
        public static AudioPlayOptions At(Actor actor) => new() { Emitter = actor.ID, Spatial = true, Volume = 1.0f, Pitch = 1.0f, Priority = Audio.DefaultPriority, SpatialBlend = 1.0f };
        public static AudioPlayOptions At(Vector3 position) => new() { Position = position, Spatial = true, Volume = 1.0f, Pitch = 1.0f, Priority = Audio.DefaultPriority, SpatialBlend = 1.0f };
    }

    // What a play is: the variation picked (-1 = not an event with variations), the volume and pitch it got, and the event
    // or clip it belongs to.
    public struct AudioPlayInfo
    {
        public int Variation;
        public float Volume;
        public float Pitch;
        public AudioEvent Event;
    }

    // An event with variations, as the editor defines it from its .xcu (the player loads them from the built table).
    public sealed class AudioEventDefinition
    {
        public string Name = string.Empty;
        public bool Loop;
        public bool Spatial = true;
        public bool ExcludeFromBuild;
        public float VolumeMin = 1.0f;
        public float VolumeMax = 1.0f;
        public float PitchMin = 1.0f;
        public float PitchMax = 1.0f;
        public float MinDistance = 1.0f;
        public float MaxDistance = 50.0f;
        public int MaxPlaying;
        // Empty = Effects.
        public string Bus = string.Empty;
        public List<(ResourceGUID Clip, float Weight)> Variations = new();
    }

    // An audio event picked in the Inspector: the GUID of what plays it (a clip, or an event with variations). Zero = none.
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioEvent : IEquatable<AudioEvent>
    {
        public ResourceGUID Guid;

        public AudioEvent(ResourceGUID guid) => Guid = guid;

        public bool IsNone => Guid.IsZero;

        // From 32 hex digits; empty or invalid text gives None.
        public static AudioEvent FromText(string? text) =>
            ResourceID.TryParse(text, out ResourceID id) ? new AudioEvent(id.File) : default;

        public AudioPlay Play() => Audio.Play(this);
        public AudioPlay Play(Actor emitter) => Audio.Play(this, emitter);
        public AudioPlay PlayOneShot(Vector3 position) => Audio.PlayOneShot(this, position);

        public bool Equals(AudioEvent other) => Guid.Equals(other.Guid);
        public override bool Equals(object? obj) => obj is AudioEvent other && Equals(other);
        public override int GetHashCode() => Guid.GetHashCode();
        public override string ToString() => IsNone ? string.Empty : Guid.ToString();
    }

    public struct AudioStats
    {
        public int Sounds;
        public int Plays;
        public int Emitters;
        public int BackendVoices;
        // The share of the audio thread's time that mixing takes.
        public float BackendLoad;
        // Rays cast for walls and portals in the last frame, and the most there can be.
        public int Rays;
        public int RaysPerFrame;
        // The reverb at the listener.
        public float ReverbWet;
        public float ReverbDecay;
    }

    // Streamed plays now and the bytes their buffers hold; frames the backend found missing, refills and bytes read so far.
    public struct AudioStreamStats
    {
        public int Streams;
        public ulong BufferedBytes;
        public ulong Underruns;
        public ulong Refills;
        public ulong BytesRead;
    }

    // How the walls change a play now, and the rays from the listener that found them (the first to its centre).
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct AudioAcoustics
    {
        internal uint Size;
        public uint RayCount;
        public float DirectGain;
        // 0 = off.
        public float LowPassHz;
        private fixed float _listener[3];
        // Colliders on the straight line.
        public uint Walls;
        private fixed float _ends[15];
        private fixed float _gains[5];
        // The AudioPortal it is heard through (0 = none), and how much of what is heard comes that way.
        public ActorID Portal;
        private fixed float _portalPoint[3];
        public float PortalShare;

        // Where it passes the portal.
        public Vector3 PortalPoint => new(_portalPoint[0], _portalPoint[1], _portalPoint[2]);

        public Vector3 Listener => new(_listener[0], _listener[1], _listener[2]);

        public Vector3 RayEnd(int ray) => new(_ends[ray * 3], _ends[ray * 3 + 1], _ends[ray * 3 + 2]);

        // 1 = clear, 0 = blocked.
        public float RayGain(int ray) => _gains[ray];
    }

    // Whether the scene's sounds run; the editor's play mode sets it.
    public enum AudioSceneState : uint
    {
        Stopped = 0,
        Playing = 1,
        Paused = 2,
    }

    // The engine's audio (EngineConfig.AudioModule). Without a backend IsAvailable is false and plays return an invalid
    // AudioPlay, so games run silent. Main thread only.
    public static unsafe partial class Audio
    {
        public const int DefaultPriority = 128;

        public static bool IsAvailable => Engine != 0 && Native.IsAvailable(Engine, ScriptRuntime.ModuleID) != 0;

        public static string BackendName => Engine != 0 ? Marshal.PtrToStringUTF8(Native.BackendName(Engine, ScriptRuntime.ModuleID)) ?? string.Empty : string.Empty;

        public static AudioCaps Capabilities => Engine != 0 ? (AudioCaps)Native.GetCapabilities(Engine, ScriptRuntime.ModuleID) : AudioCaps.None;

        // Interleaved float samples; the engine copies them.
        public static AudioSound CreateClip(string name, ReadOnlySpan<float> samples, int channels, int sampleRate)
        {
            if (Engine == 0 || channels <= 0 || sampleRate <= 0 || samples.Length < channels)
                return default;
            byte[] nameBytes = Utf8(name);
            fixed (float* data = samples)
            fixed (byte* namePtr = nameBytes)
            {
                SoundDescAbi desc = new()
                {
                    Size = (uint)sizeof(SoundDescAbi),
                    Kind = 0,
                    Name = (nint)namePtr,
                    Samples = (nint)data,
                    FrameCount = (ulong)(samples.Length / channels),
                    Channels = (uint)channels,
                    SampleRate = (uint)sampleRate,
                    Format = 1,
                };
                return new AudioSound(Native.CreateSound(Engine, ScriptRuntime.ModuleID, &desc));
            }
        }

        // Interleaved 16-bit samples; the engine copies them.
        public static AudioSound CreateClip(string name, ReadOnlySpan<short> samples, int channels, int sampleRate)
        {
            if (Engine == 0 || channels <= 0 || sampleRate <= 0 || samples.Length < channels)
                return default;
            byte[] nameBytes = Utf8(name);
            fixed (short* data = samples)
            fixed (byte* namePtr = nameBytes)
            {
                SoundDescAbi desc = new()
                {
                    Size = (uint)sizeof(SoundDescAbi),
                    Kind = 0,
                    Name = (nint)namePtr,
                    Samples = (nint)data,
                    FrameCount = (ulong)(samples.Length / channels),
                    Channels = (uint)channels,
                    SampleRate = (uint)sampleRate,
                    Format = 2,
                };
                return new AudioSound(Native.CreateSound(Engine, ScriptRuntime.ModuleID, &desc));
            }
        }

        // An event the backend plays from its own banks (FMOD, Wwise).
        public static AudioSound CreateEvent(string name)
        {
            if (Engine == 0 || string.IsNullOrEmpty(name))
                return default;
            byte[] nameBytes = Utf8(name);
            fixed (byte* namePtr = nameBytes)
            {
                SoundDescAbi desc = new() { Size = (uint)sizeof(SoundDescAbi), Kind = 1, Name = (nint)namePtr };
                return new AudioSound(Native.CreateSound(Engine, ScriptRuntime.ModuleID, &desc));
            }
        }

        public static void Destroy(AudioSound sound)
        {
            if (Engine != 0 && sound.IsValid)
                Native.DestroySound(Engine, ScriptRuntime.ModuleID, sound.Id);
        }

        public static AudioPlay Play(AudioSound sound) => Play(sound, AudioPlayOptions.Default);

        public static AudioPlay Play(AudioSound sound, Actor emitter) => Play(sound, AudioPlayOptions.At(emitter));

        public static AudioPlay Play(AudioSound sound, in AudioPlayOptions options)
        {
            if (Engine == 0 || !sound.IsValid)
                return default;
            PlayDescAbi desc = Desc(options);
            fixed (byte* bus = BusName(options))
            {
                desc.Bus = bus;
                return new AudioPlay(Native.Play(Engine, ScriptRuntime.ModuleID, sound.Id, &desc));
            }
        }

        private static byte[]? BusName(in AudioPlayOptions options) => string.IsNullOrEmpty(options.Bus) ? null : Utf8(options.Bus);

        private static PlayDescAbi Desc(in AudioPlayOptions options) => new()
        {
            Size = (uint)sizeof(PlayDescAbi),
            Flags = (options.Loop ? 1u : 0u) | (options.Spatial ? 2u : 0u) | (options.NoDoppler ? 4u : 0u) | (options.Preview ? 8u : 0u) | (options.NoOcclusion ? 16u : 0u) | (options.NoTransmission ? 32u : 0u),
            Emitter = options.Emitter,
            X = options.Position.x,
            Y = options.Position.y,
            Z = options.Position.z,
            Volume = options.Volume,
            Pitch = options.Pitch,
            FadeInSeconds = options.FadeInSeconds,
            MinDistance = options.MinDistance,
            MaxDistance = options.MaxDistance,
            Priority = (uint)Math.Clamp(options.Priority, 0, 255),
            SpatialBlend = options.SpatialBlend,
            SourceRadius = options.SourceRadius,
        };

        // Loads the event's clip now instead of at its first play.
        public static AudioSound Load(AudioEvent audioEvent)
        {
            if (Engine == 0 || audioEvent.IsNone)
                return default;
            ResourceGUID guid = audioEvent.Guid;
            return new AudioSound(Native.LoadClip(Engine, ScriptRuntime.ModuleID, &guid));
        }

        public static AudioPlay Play(AudioEvent audioEvent) => Play(audioEvent, AudioPlayOptions.Default);

        public static AudioPlay Play(AudioEvent audioEvent, Actor emitter) => Play(audioEvent, AudioPlayOptions.At(emitter));

        // Plays with the event's own settings (its volume and pitch multiply the options').
        public static AudioPlay Play(AudioEvent audioEvent, in AudioPlayOptions options)
        {
            if (Engine == 0 || audioEvent.IsNone)
                return default;
            ResourceGUID guid = audioEvent.Guid;
            PlayDescAbi desc = Desc(options);
            fixed (byte* bus = BusName(options))
            {
                desc.Bus = bus;
                return new AudioPlay(Native.PlayClip(Engine, ScriptRuntime.ModuleID, &guid, &desc));
            }
        }

        // Fire and forget at a world position (3D when the event is; no emitter, so nothing follows an actor).
        public static AudioPlay PlayOneShot(AudioEvent audioEvent, Vector3 position) => Play(audioEvent, AudioPlayOptions.At(position));

        public static AudioPlay PlayOneShot(string eventId, Vector3 position) => Play(eventId, AudioPlayOptions.At(position));

        // Defines, replaces or (null) removes an event with variations. The editor calls it for every .xcu.
        public static bool DefineEvent(AudioEvent id, AudioEventDefinition? definition)
        {
            if (Engine == 0 || id.IsNone)
                return false;
            ResourceGUID guid = id.Guid;
            if (definition is null)
                return Native.DefineEvent(Engine, ScriptRuntime.ModuleID, &guid, null) != 0;
            int count = definition.Variations.Count;
            VariationAbi[] variations = new VariationAbi[Math.Max(count, 1)];
            for (int i = 0; i < count; i++)
                variations[i] = new VariationAbi { Clip = definition.Variations[i].Clip, Weight = definition.Variations[i].Weight };
            byte[] name = System.Text.Encoding.UTF8.GetBytes(definition.Name + "\0");
            byte[] bus = Utf8(definition.Bus);
            fixed (VariationAbi* list = variations)
            fixed (byte* namePtr = name)
            fixed (byte* busPtr = bus)
            {
                EventDescAbi desc = new()
                {
                    Size = (uint)sizeof(EventDescAbi),
                    Flags = (definition.Loop ? 1u : 0u) | (definition.Spatial ? 2u : 0u) | (definition.ExcludeFromBuild ? 4u : 0u),
                    Name = namePtr,
                    VolumeMin = definition.VolumeMin,
                    VolumeMax = definition.VolumeMax,
                    PitchMin = definition.PitchMin,
                    PitchMax = definition.PitchMax,
                    MinDistance = definition.MinDistance,
                    MaxDistance = definition.MaxDistance,
                    MaxPlaying = (uint)Math.Max(definition.MaxPlaying, 0),
                    VariationCount = (uint)count,
                    Variations = list,
                    Bus = busPtr,
                };
                return Native.DefineEvent(Engine, ScriptRuntime.ModuleID, &guid, &desc) != 0;
            }
        }

        // A play of the clip plays the target event instead (Old Uses Play); None removes it.
        public static void SetRedirect(AudioEvent clip, AudioEvent target)
        {
            if (Engine == 0 || clip.IsNone)
                return;
            ResourceGUID from = clip.Guid, to = target.Guid;
            Native.SetRedirect(Engine, ScriptRuntime.ModuleID, &from, target.IsNone ? null : &to);
        }

        // Loads a built event table (.xde), replacing the events, names and redirects.
        public static bool LoadEventTable(ReadOnlySpan<byte> data)
        {
            if (Engine == 0 || data.IsEmpty)
                return false;
            fixed (byte* bytes = data)
                return Native.LoadEventTable(Engine, ScriptRuntime.ModuleID, bytes, (ulong)data.Length) != 0;
        }

        public static AudioStreamStats StreamStats
        {
            get
            {
                StreamStatsAbi abi = new() { Size = (uint)sizeof(StreamStatsAbi) };
                if (Engine != 0)
                    Native.GetStreamStats(Engine, ScriptRuntime.ModuleID, &abi);
                return new AudioStreamStats { Streams = abi.Streams, BufferedBytes = abi.BufferedBytes, Underruns = abi.Underruns, Refills = abi.Refills, BytesRead = abi.BytesRead };
            }
        }

        public static bool TryGetPlayInfo(AudioPlay play, out AudioPlayInfo info)
        {
            info = default;
            if (Engine == 0 || !play.IsValid)
                return false;
            PlayInfoAbi abi = new() { Size = (uint)sizeof(PlayInfoAbi) };
            if (Native.GetPlayInfo(Engine, ScriptRuntime.ModuleID, play.Id, &abi) == 0)
                return false;
            info = new AudioPlayInfo { Variation = abi.Variation, Volume = abi.Volume, Pitch = abi.Pitch, Event = new AudioEvent(abi.Event) };
            return true;
        }

        // By Event ID ("Footstep"); an unknown ID logs one warning and plays nothing.
        public static AudioPlay Play(string eventId) => Play(eventId, AudioPlayOptions.Default);

        public static AudioPlay Play(string eventId, Actor emitter) => Play(eventId, AudioPlayOptions.At(emitter));

        public static AudioPlay Play(string eventId, in AudioPlayOptions options)
        {
            if (Engine == 0 || string.IsNullOrEmpty(eventId))
                return default;
            PlayDescAbi desc = Desc(options);
            fixed (byte* bus = BusName(options))
            {
                desc.Bus = bus;
                return new AudioPlay(Native.PlayEvent(Engine, ScriptRuntime.ModuleID, eventId, &desc));
            }
        }

        // The event an Event ID names, or None.
        public static AudioEvent Find(string eventId)
        {
            ResourceGUID guid = default;
            return Engine != 0 && !string.IsNullOrEmpty(eventId) && Native.FindEvent(Engine, ScriptRuntime.ModuleID, eventId, &guid) != 0 ? new AudioEvent(guid) : default;
        }

        // Maps an Event ID to an event (None forgets it). The editor and the player's event table call it.
        public static void SetEventName(string eventId, AudioEvent audioEvent)
        {
            if (Engine == 0 || string.IsNullOrEmpty(eventId))
                return;
            ResourceGUID guid = audioEvent.Guid;
            Native.SetEventName(Engine, ScriptRuntime.ModuleID, eventId, audioEvent.IsNone ? null : &guid);
        }

        // Decodes WAV, FLAC, MP3 or Ogg Vorbis bytes to interleaved 16-bit samples (channels / sampleRate 0 keep the
        // file's). Null when the data can't be decoded. Works without an engine or audio backend.
        public static short[]? Decode(ReadOnlySpan<byte> data, int channels, int sampleRate, out int outChannels, out int outSampleRate)
        {
            outChannels = 0;
            outSampleRate = 0;
            if (data.IsEmpty)
                return null;
            PcmAbi pcm = default;
            fixed (byte* bytes = data)
            {
                if (Native.Decode(bytes, (ulong)data.Length, (uint)Math.Max(channels, 0), (uint)Math.Max(sampleRate, 0), &pcm) == 0)
                    return null;
            }
            try
            {
                outChannels = (int)pcm.Channels;
                outSampleRate = (int)pcm.SampleRate;
                short[] samples = new short[checked((int)(pcm.FrameCount * pcm.Channels))];
                new ReadOnlySpan<short>((void*)pcm.Samples, samples.Length).CopyTo(samples);
                return samples;
            }
            finally
            {
                Native.FreePCM(&pcm);
            }
        }

        public static void Stop(AudioPlay play, float fadeSeconds = 0.0f)
        {
            if (Engine != 0 && play.IsValid)
                Native.Stop(Engine, ScriptRuntime.ModuleID, play.Id, fadeSeconds);
        }

        // Stops everything the actor plays.
        public static void Stop(Actor emitter, float fadeSeconds = 0.0f)
        {
            if (Engine != 0 && emitter != null)
                Native.StopEmitter(Engine, ScriptRuntime.ModuleID, emitter.ID, fadeSeconds);
        }

        public static bool IsPlaying(AudioPlay play) => Engine != 0 && play.IsValid && Native.IsPlaying(Engine, ScriptRuntime.ModuleID, play.Id) != 0;

        // A named game parameter; an invalid play sets it globally.
        public static void SetParameter(AudioPlay play, string name, float value)
        {
            if (Engine != 0 && !string.IsNullOrEmpty(name))
                Native.SetParameter(Engine, ScriptRuntime.ModuleID, play.Id, name, value);
        }

        public static void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity = default)
        {
            if (Engine == 0)
                return;
            float* pose = stackalloc float[12]
            {
                position.x, position.y, position.z, forward.x, forward.y, forward.z, up.x, up.y, up.z, velocity.x, velocity.y, velocity.z,
            };
            Native.SetListener(Engine, ScriptRuntime.ModuleID, pose);
        }

        public static void SetPaused(bool paused)
        {
            if (Engine != 0)
                Native.SetPaused(Engine, ScriptRuntime.ModuleID, paused ? 1 : 0);
        }

        // Holds one play where it is.
        public static void SetPaused(AudioPlay play, bool paused)
        {
            if (Engine != 0 && play.IsValid)
                Native.SetPlayPaused(Engine, ScriptRuntime.ModuleID, play.Id, paused ? 1 : 0);
        }

        // Stopped ends the scene's sounds and silences AudioSources (edit mode); previews play on.
        public static void SetSceneState(AudioSceneState state)
        {
            if (Engine != 0)
                Native.SetSceneState(Engine, ScriptRuntime.ModuleID, (uint)state);
        }

        // An actor's AudioSource; the component's Play and Stop call these.
        public static AudioPlay PlaySource(ActorID actor) => Engine != 0 ? new AudioPlay(Native.PlaySource(Engine, ScriptRuntime.ModuleID, actor)) : default;

        public static void StopSource(ActorID actor, float fadeSeconds = 0.0f)
        {
            if (Engine != 0)
                Native.StopSource(Engine, ScriptRuntime.ModuleID, actor, fadeSeconds);
        }

        public static AudioPlay SourcePlay(ActorID actor) => Engine != 0 ? new AudioPlay(Native.GetSourcePlay(Engine, ScriptRuntime.ModuleID, actor)) : default;

        // Plays through a wall that lets this share of the sound energy (0..1) through instead of the scene's walls.
        public static void SetTransmission(AudioPlay play, float low, float mid, float high)
        {
            float* bands = stackalloc float[3] { low, mid, high };
            if (Engine != 0 && play.IsValid)
                Native.SetPlayTransmission(Engine, ScriptRuntime.ModuleID, play.Id, bands);
        }

        // The scene's walls count again.
        public static void ClearTransmission(AudioPlay play)
        {
            if (Engine != 0 && play.IsValid)
                Native.SetPlayTransmission(Engine, ScriptRuntime.ModuleID, play.Id, null);
        }

        // False while no wall was looked for: a 2D play, no physics, or occlusion off.
        public static bool TryGetAcoustics(AudioPlay play, out AudioAcoustics acoustics)
        {
            AudioAcoustics found = new() { Size = (uint)sizeof(AudioAcoustics) };
            bool traced = Engine != 0 && play.IsValid && Native.GetAcoustics(Engine, ScriptRuntime.ModuleID, play.Id, &found) != 0;
            acoustics = traced ? found : default;
            return traced;
        }

        // The distances an event plays with, and whether it is 3D. Loads its clip when it isn't yet.
        public static bool TryGetDistances(AudioEvent audioEvent, out float min, out float max, out bool spatial)
        {
            min = max = 0.0f;
            spatial = false;
            if (Engine == 0 || audioEvent.IsNone)
                return false;
            ResourceGUID guid = audioEvent.Guid;
            float nearest = 0.0f, furthest = 0.0f;
            int is3D = 0;
            if (Native.GetEventDistances(Engine, ScriptRuntime.ModuleID, &guid, &nearest, &furthest, &is3D) == 0)
                return false;
            (min, max, spatial) = (nearest, furthest, is3D != 0);
            return true;
        }

        public static AudioStats Stats
        {
            get
            {
                StatsAbi stats = new() { Size = (uint)sizeof(StatsAbi) };
                if (Engine != 0)
                    Native.GetStats(Engine, ScriptRuntime.ModuleID, &stats);
                return new AudioStats
                {
                    Sounds = stats.Sounds,
                    Plays = stats.Plays,
                    Emitters = stats.Emitters,
                    BackendVoices = stats.BackendVoices,
                    BackendLoad = stats.BackendLoad,
                    Rays = stats.Rays,
                    RaysPerFrame = stats.RaysPerFrame,
                    ReverbWet = stats.ReverbWet,
                    ReverbDecay = stats.ReverbDecay,
                };
            }
        }

        // The reverb the moods give at position (null: at the listener), and the mood on top (a zero GUID for a mood made by a script);
        // null when no mood changes the reverb there.
        public static (float Wet, float Decay, ResourceGUID Mood)? MoodReverbAt(Vector3? position)
        {
            MoodReverbAbi reverb = new() { Size = (uint)sizeof(MoodReverbAbi) };
            Vector3 point = position ?? default;
            float* at = stackalloc float[3] { point.x, point.y, point.z };
            if (Engine != 0)
                Native.GetMoodReverb(Engine, ScriptRuntime.ModuleID, position is null ? null : at, &reverb);
            return reverb.Set != 0 ? (reverb.Wet, reverb.Decay, reverb.Mood) : null;
        }

        // Where the sound is heard from: the AudioListener with the highest priority, else the main camera.
        public static Vector3 ListenerPosition
        {
            get
            {
                MoodReverbAbi reverb = new() { Size = (uint)sizeof(MoodReverbAbi) };
                if (Engine != 0)
                    Native.GetMoodReverb(Engine, ScriptRuntime.ModuleID, null, &reverb);
                return new Vector3(reverb.X, reverb.Y, reverb.Z);
            }
        }

        private static nint Engine => ScriptRuntime._enginePtr;

        private static byte[] Utf8(string text)
        {
            int count = System.Text.Encoding.UTF8.GetByteCount(text ?? string.Empty);
            byte[] bytes = new byte[count + 1];
            System.Text.Encoding.UTF8.GetBytes(text ?? string.Empty, 0, (text ?? string.Empty).Length, bytes, 0);
            return bytes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SoundDescAbi
        {
            public uint Size;
            public uint Kind;
            public nint Name;
            public nint Samples;
            public ulong FrameCount;
            public uint Channels;
            public uint SampleRate;
            public uint Format;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PlayDescAbi
        {
            public uint Size;
            public uint Flags;
            public ulong Emitter;
            public float X, Y, Z;
            public float Volume;
            public float Pitch;
            public float FadeInSeconds;
            public float MinDistance;
            public float MaxDistance;
            public uint Priority;
            public float SpatialBlend;
            public byte* Bus;
            public float ConeInner;
            public float ConeOuter;
            public float ConeVolume;
            public float SourceRadius;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VariationAbi
        {
            public ResourceGUID Clip;
            public float Weight;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct EventDescAbi
        {
            public uint Size;
            public uint Flags;
            public byte* Name;
            public float VolumeMin;
            public float VolumeMax;
            public float PitchMin;
            public float PitchMax;
            public float MinDistance;
            public float MaxDistance;
            public uint MaxPlaying;
            public uint VariationCount;
            public VariationAbi* Variations;
            public byte* Bus;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PlayInfoAbi
        {
            public uint Size;
            public int Variation;
            public uint Sound;
            public float Volume;
            public float Pitch;
            public uint Reserved;
            public ResourceGUID Event;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PcmAbi
        {
            public uint Channels;
            public uint SampleRate;
            public ulong FrameCount;
            public nint Samples;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StreamStatsAbi
        {
            public uint Size;
            public int Streams;
            public ulong BufferedBytes;
            public ulong Underruns;
            public ulong Refills;
            public ulong BytesRead;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MoodReverbAbi
        {
            public uint Size;
            public uint Set;
            public float Wet;
            public float Decay;
            public ResourceGUID Mood;
            public float X;
            public float Y;
            public float Z;
            private readonly uint _reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StatsAbi
        {
            public uint Size;
            public int Sounds;
            public int Plays;
            public int Emitters;
            public int BackendVoices;
            public float BackendLoad;
            public int Rays;
            public int RaysPerFrame;
            public float ReverbWet;
            public float ReverbDecay;
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetPlayTransmission")]
            public static partial void SetPlayTransmission(nint engine, uint moduleId, uint play, float* transmission);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetAcoustics")]
            public static partial int GetAcoustics(nint engine, uint moduleId, uint play, AudioAcoustics* acoustics);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetPlayPaused")]
            public static partial void SetPlayPaused(nint engine, uint moduleId, uint play, int paused);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetSceneState")]
            public static partial void SetSceneState(nint engine, uint moduleId, uint state);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioPlaySource")]
            public static partial uint PlaySource(nint engine, uint moduleId, ulong actor);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioStopSource")]
            public static partial void StopSource(nint engine, uint moduleId, ulong actor, float fadeSeconds);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetSourcePlay")]
            public static partial uint GetSourcePlay(nint engine, uint moduleId, ulong actor);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetEventDistances")]
            public static partial int GetEventDistances(nint engine, uint moduleId, ResourceGUID* asset, float* minDistance, float* maxDistance, int* spatial);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioIsAvailable")]
            public static partial int IsAvailable(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioBackendName")]
            public static partial nint BackendName(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetCapabilities")]
            public static partial uint GetCapabilities(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioCreateSound")]
            public static partial uint CreateSound(nint engine, uint moduleId, SoundDescAbi* desc);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioDestroySound")]
            public static partial void DestroySound(nint engine, uint moduleId, uint sound);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioPlay")]
            public static partial uint Play(nint engine, uint moduleId, uint sound, PlayDescAbi* desc);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioStop")]
            public static partial void Stop(nint engine, uint moduleId, uint play, float fadeSeconds);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioStopEmitter")]
            public static partial void StopEmitter(nint engine, uint moduleId, ulong emitter, float fadeSeconds);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioIsPlaying")]
            public static partial int IsPlaying(nint engine, uint moduleId, uint play);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetParameter", StringMarshalling = StringMarshalling.Utf8)]
            public static partial void SetParameter(nint engine, uint moduleId, uint play, string name, float value);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetListener")]
            public static partial void SetListener(nint engine, uint moduleId, float* pose);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetPaused")]
            public static partial void SetPaused(nint engine, uint moduleId, int paused);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetMoodReverb")]
            public static partial void GetMoodReverb(nint engine, uint moduleId, float* position, MoodReverbAbi* reverb);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetStats")]
            public static partial void GetStats(nint engine, uint moduleId, StatsAbi* stats);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioLoadClip")]
            public static partial uint LoadClip(nint engine, uint moduleId, ResourceGUID* asset);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioPlayClip")]
            public static partial uint PlayClip(nint engine, uint moduleId, ResourceGUID* asset, PlayDescAbi* desc);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetEventName", StringMarshalling = StringMarshalling.Utf8)]
            public static partial void SetEventName(nint engine, uint moduleId, string name, ResourceGUID* asset);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioPlayEvent", StringMarshalling = StringMarshalling.Utf8)]
            public static partial uint PlayEvent(nint engine, uint moduleId, string name, PlayDescAbi* desc);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioFindEvent", StringMarshalling = StringMarshalling.Utf8)]
            public static partial int FindEvent(nint engine, uint moduleId, string name, ResourceGUID* asset);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioDecode")]
            public static partial int Decode(byte* data, ulong size, uint channels, uint sampleRate, PcmAbi* pcm);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioFreePCM")]
            public static partial void FreePCM(PcmAbi* pcm);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioDefineEvent")]
            public static partial int DefineEvent(nint engine, uint moduleId, ResourceGUID* id, EventDescAbi* desc);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetRedirect")]
            public static partial void SetRedirect(nint engine, uint moduleId, ResourceGUID* clip, ResourceGUID* target);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioLoadEventTable")]
            public static partial int LoadEventTable(nint engine, uint moduleId, byte* data, ulong size);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetPlayInfo")]
            public static partial int GetPlayInfo(nint engine, uint moduleId, uint play, PlayInfoAbi* info);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetStreamStats")]
            public static partial void GetStreamStats(nint engine, uint moduleId, StreamStatsAbi* stats);
        }
    }
}
