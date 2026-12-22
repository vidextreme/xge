// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace xg
{
    // What a play does when its bus already has its most voices.
    public enum AudioBusFull : uint
    {
        StopOldest = 0,
        StopQuietest = 1,
        DontPlay = 2,
    }

    // A mixer bus. It plays into Output, so the output's volume, mute and limit apply to it too.
    public sealed class AudioBus
    {
        public string Name = string.Empty;
        // Empty for the master bus.
        public string Output = AudioMixer.Master;
        // Linear: 1 = 0 dB.
        public float Volume = 1.0f;
        public bool Mute;
        // Only heard in the editor; never saved.
        public bool Solo;
        // Counts the buses that play into it; 0 = no limit of its own.
        public int MaxVoices;
        public AudioBusFull WhenFull;

        public AudioBus Clone() => (AudioBus)MemberwiseClone();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBusStatus
    {
        public int Voices;
        // The loudest sample per side since the last read.
        public float PeakLeft;
        public float PeakRight;
        private readonly uint _reserved;
    }

    public enum AudioPlayStatus : uint
    {
        Playing = 0,
        Paused = 1,
        // Virtual: too quiet to hear.
        Silent = 2,
        // Virtual: its bus has its most voices.
        BusFull = 3,
        // Virtual: more important plays use every voice.
        OverLimit = 4,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioVoiceInfo
    {
        public ResourceGUID Event;
        public ActorID Emitter;
        public uint Play;
        // Index in the applied mixer.
        public uint Bus;
        public uint Priority;
        public float Level;
        public AudioPlayStatus Status;
        // How much goes to the reverb.
        public float ReverbSend;
        // Metres to the listener in a straight line; negative for a 2D play.
        public float Distance;
        // What the walls leave (1 = clear), its low-pass cutoff (0 = off), and how much of it comes through a portal.
        public float DirectGain;
        public float LowPassHz;
        public float PortalShare;
    }

    // The mixer: buses and the voice limit. Games set bus volumes (an options menu); the editor applies the project's
    // ProjectSettings/Audio.json and the player the one in its game settings.
    public static unsafe partial class AudioMixer
    {
        public const string Master = "Master";
        public const string DefaultBus = "Effects";
        public const int DefaultMaxVoices = 64;
        public const int DefaultRaysPerFrame = 64;

        private static nint Engine => ScriptRuntime._enginePtr;

        // The game's own volume for a bus, linear, on top of the project's; back to 1 when play stops.
        public static bool SetVolume(string bus, float volume) => Engine != 0 && Native.SetBusVolume(Engine, ScriptRuntime.ModuleID, bus, volume) != 0;

        public static float GetVolume(string bus) => Engine != 0 ? Native.GetBusVolume(Engine, ScriptRuntime.ModuleID, bus) : 1.0f;

        // raysPerFrame look for walls between plays and the listener (0 = none); occlusionLayers has a bit per collision
        // layer whose colliders are walls.
        public static bool Apply(IReadOnlyList<AudioBus> buses, int maxVoices, int raysPerFrame = DefaultRaysPerFrame, uint occlusionLayers = ~0u)
        {
            if (Engine == 0)
                return false;
            List<nint> strings = new();
            BusAbi[] list = new BusAbi[Math.Max(buses.Count, 1)];
            try
            {
                for (int i = 0; i < buses.Count; i++)
                {
                    AudioBus bus = buses[i];
                    nint name = Marshal.StringToCoTaskMemUTF8(bus.Name);
                    strings.Add(name);
                    nint output = Marshal.StringToCoTaskMemUTF8(bus.Output);
                    strings.Add(output);
                    list[i] = new BusAbi
                    {
                        Name = name,
                        Output = output,
                        Volume = bus.Volume,
                        Flags = (bus.Mute ? 1u : 0u) | (bus.Solo ? 2u : 0u),
                        MaxVoices = (uint)Math.Max(bus.MaxVoices, 0),
                        WhenFull = (uint)bus.WhenFull,
                    };
                }
                fixed (BusAbi* data = list)
                {
                    MixerAbi mixer = new() { Size = (uint)sizeof(MixerAbi), MaxVoices = (uint)Math.Max(maxVoices, 1), Buses = data, BusCount = (uint)buses.Count, RaysPerFrame = (uint)Math.Max(raysPerFrame, 0), OcclusionLayers = occlusionLayers };
                    return Native.ApplyMixer(Engine, ScriptRuntime.ModuleID, &mixer) != 0;
                }
            }
            finally
            {
                foreach (nint text in strings)
                    Marshal.FreeCoTaskMem(text);
            }
        }

        // Fills status in mixer order and returns how many buses there are.
        public static int GetStatus(Span<AudioBusStatus> status)
        {
            if (Engine == 0)
                return 0;
            fixed (AudioBusStatus* data = status)
                return Native.GetBusStatus(Engine, ScriptRuntime.ModuleID, data, status.Length);
        }

        // Fills voices, heard and important ones first, and returns how many plays there are.
        public static int GetVoices(Span<AudioVoiceInfo> voices)
        {
            if (Engine == 0)
                return 0;
            fixed (AudioVoiceInfo* data = voices)
                return Native.GetVoices(Engine, ScriptRuntime.ModuleID, data, voices.Length);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BusAbi
        {
            public nint Name;
            public nint Output;
            public float Volume;
            public uint Flags;
            public uint MaxVoices;
            public uint WhenFull;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MixerAbi
        {
            public uint Size;
            public uint MaxVoices;
            public BusAbi* Buses;
            public uint BusCount;
            public uint RaysPerFrame;
            public uint OcclusionLayers;
            public uint Reserved;
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioApplyMixer")]
            public static partial int ApplyMixer(nint engine, uint moduleId, MixerAbi* settings);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioSetBusVolume", StringMarshalling = StringMarshalling.Utf8)]
            public static partial int SetBusVolume(nint engine, uint moduleId, string bus, float volume);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetBusVolume", StringMarshalling = StringMarshalling.Utf8)]
            public static partial float GetBusVolume(nint engine, uint moduleId, string bus);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetBusStatus")]
            public static partial int GetBusStatus(nint engine, uint moduleId, AudioBusStatus* status, int capacity);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_AudioGetVoices")]
            public static partial int GetVoices(nint engine, uint moduleId, AudioVoiceInfo* voices, int capacity);
        }
    }
}
