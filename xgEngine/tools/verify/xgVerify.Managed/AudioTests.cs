// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

internal static partial class Program
{
    private static void TestAudioEventFile()
    {
        AudioEventFile file = AudioEventFile.Create("Footstep");
        file.VolumeMin = 0.8f;
        file.PitchMin = 0.95f;
        file.PitchMax = 1.05f;
        file.MaxPlaying = 4;
        file.Tags.Add("steps");
        file.Variations.Add(new AudioVariationEntry("0123456789abcdef0123456789abcdef", "step_01", 1.0f));
        file.Variations.Add(new AudioVariationEntry("1123456789abcdef0123456789abcdef", "step_02", 1.0f));
        file.Variations.Add(new AudioVariationEntry("2123456789abcdef0123456789abcdef", "step_03", 0.5f));
        string text = file.ToText();
        AudioEventFile back = AudioEventFile.Parse(text);
        Check(back.SameAs(file), "an .xcu round-trips");
        Check(back.Variations.Count == 3 && back.Variations[2].Weight == 0.5f && back.Variations[0].Name == "step_01", "variations keep clip, name and weight");
        Check(back.VolumeMin == 0.8f && back.VolumeMax == 1.0f && back.PitchMax == 1.05f, "ranges round-trip");
        Check(text.EndsWith("\r\n") && text.Contains("\r\n  \"id\": \"Footstep\""), "written pretty-printed with CRLF");
        float[] shares = back.Shares();
        Check(Math.Abs(shares[0] - 0.4f) < 1e-5f && Math.Abs(shares[2] - 0.2f) < 1e-5f, "shares follow the weights");

        JsonObject withExtra = file.ToJSON();
        withExtra["reviewNote"] = "keep me";
        AudioEventFile extra = AudioEventFile.Parse(withExtra.ToJsonString());
        Check(extra.ToJSON()["reviewNote"]?.GetValue<string>() == "keep me", "unknown keys are kept");

        Check(AudioEventFile.FileNameOf("Sword: Hit/Heavy") == "Sword_ Hit_Heavy.xcu", "the file name drops characters files can't hold");
        file.PitchMin = 2.0f;
        Check(file.Problem() is not null, "an inverted range can't be saved");

        bool threw = false;
        try
        {
            AudioEventFile.Parse("<<<<<<< HEAD\n{}");
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "conflict markers are reported, not read");
    }

    private static void TestAudioEventTable()
    {
        AudioEventFile footstep = AudioEventFile.Create("Footstep");
        footstep.Variations.Add(new AudioVariationEntry("0123456789abcdef0123456789abcdef", "a", 2.0f));
        footstep.Variations.Add(new AudioVariationEntry("1123456789abcdef0123456789abcdef", "b", 1.0f));
        AudioEventFile hidden = AudioEventFile.Create("Hidden");
        hidden.ExcludeFromBuild = true;
        byte[] bytes = AudioEventTable.Build(new[] { footstep, hidden },
            new[] { new AudioClipEventEntry("3123456789abcdef0123456789abcdef", "door_slam") },
            new[] { ("1123456789abcdef0123456789abcdef", footstep.Guid) });
        ChunkFile file = ChunkFile.Parse(bytes);
        Check(file.Kind == AudioEventTable.Kind, "the table is an XDE chunk file");
        byte[] header = file.Chunks.First(c => c.Type == AudioEventTable.HeaderChunk).Data;
        Check(BitConverter.ToUInt32(header, 4) == 2 && BitConverter.ToUInt32(header, 8) == 2 && BitConverter.ToUInt32(header, 12) == 1,
            "two events (the excluded one left out), two variations and one redirect");
        byte[] events = file.Chunks.First(c => c.Type == AudioEventTable.EventsChunk).Data;
        Check(events.Length == 128, "events are 64-byte records");
        Check(BitConverter.ToUInt32(events, 64 + 16) == 256u, "a clip's own event is flagged as one");
        Check(BitConverter.ToUInt32(events, 52) == 2, "the event lists its variations");
        string names = System.Text.Encoding.UTF8.GetString(file.Chunks.First(c => c.Type == AudioEventTable.NamesChunk).Data);
        Check(names == "FootstepEffectsdoor_slam", "names and buses are packed");
        byte[] buses = file.Chunks.First(c => c.Type == AudioEventTable.BusesChunk).Data;
        Check(buses.Length == 16 && BitConverter.ToUInt32(buses, 0) == 8 && BitConverter.ToUInt32(buses, 4) == 7 && BitConverter.ToUInt32(buses, 12) == 0,
            "an event names its bus, a clip's own event leaves it to the clip");
    }

    private static void TestAudioProjectSettings()
    {
        Check(System.Runtime.CompilerServices.Unsafe.SizeOf<AudioAcoustics>() == 136, "AudioAcoustics matches the engine's");
        Check(System.Runtime.CompilerServices.Unsafe.SizeOf<AudioVoiceInfo>() == 64, "AudioVoiceInfo matches the engine's");
        Check(System.Runtime.CompilerServices.Unsafe.SizeOf<ReverbZoneData>() == 64, "ReverbZoneData matches the engine's");
        Check(System.Runtime.CompilerServices.Unsafe.SizeOf<AudioPortalData>() == 16, "AudioPortalData matches the engine's");
        AudioProjectSettings defaults = AudioProjectSettings.FromJSON(null);
        Check(defaults.MaxVoices == 64 && string.Join(",", defaults.Buses.Select(b => b.Name)) == "Master,Music,Effects,Voice,UI" && defaults.Buses[0].Output.Length == 0
            && defaults.Buses.Skip(1).All(b => b.Output == "Master"), "the built-in buses always exist");

        AudioProjectSettings mixer = AudioProjectSettings.FromJSON(null);
        Check(mixer.Create("Weapons", "Effects") is null && mixer.Create("Guns", "Weapons") is null, "buses can be nested");
        Check(mixer.Create("effects", "Master") is not null && mixer.Create("a/b", "Master") is not null && mixer.Create(" ", "Master") is not null, "bad and taken names are refused");
        Check(mixer.SetOutput("Effects", "Guns") is not null && mixer.Find("Effects")!.Output == "Master", "a bus can't play into itself");
        Check(mixer.Rename("Effects", "Sfx") is not null && mixer.Remove("Music") is not null, "built-in buses stay");
        mixer.MaxVoices = 32;
        mixer.RaysPerFrame = 16;
        mixer.OcclusionLayers = ~(1u << 31 | 1u << 4);
        AudioBus guns = mixer.Find("Guns")!;
        guns.Volume = 0.5f;
        guns.Mute = true;
        guns.Solo = true;
        guns.MaxVoices = 4;
        guns.WhenFull = AudioBusFull.DontPlay;
        JsonObject json = mixer.ToConfigTable();
        AudioProjectSettings back = AudioProjectSettings.FromJSON((JsonObject)JsonNode.Parse(json.ToJsonString())!);
        AudioBus read = back.Find("Guns")!;
        Check(back.MaxVoices == 32 && read.Output == "Weapons" && read.Volume == 0.5f && read.Mute && read.MaxVoices == 4 && read.WhenFull == AudioBusFull.DontPlay, "a bus round-trips");
        Check(defaults.RaysPerFrame == 64 && defaults.OcclusionLayers == ~0u && back.RaysPerFrame == 16 && back.OcclusionLayers == mixer.OcclusionLayers
            && json["ignoredLayers"]!.ToJsonString() == "[4,31]", "the rays and layers round-trip");
        Check(!read.Solo && !json.ToJsonString().Contains("solo", StringComparison.OrdinalIgnoreCase), "solo is never saved");
        Check(string.Join(",", back.Tree().Select(t => t.Bus.Name + t.Depth)) == "Master0,Music1,Effects1,Weapons2,Guns3,Voice1,UI1", "the tree goes parent first");

        mixer.ClearMoves();
        Check(mixer.Rename("Weapons", "Arms") is null && guns.Output == "Arms" && mixer.Resolve("Weapons") == "Arms", "renaming moves children and events");
        Check(mixer.Rename("Arms", "Weaponry") is null && mixer.Remove("Weaponry") is null && guns.Output == "Effects" && mixer.Resolve("Weapons") == "Effects",
            "removing a renamed bus sends its events to its output");
        Check(string.Join(",", mixer.Moves.Select(m => m.From + ">" + m.To).Order()) == "Arms>Effects,Weaponry>Effects,Weapons>Effects", "the moves to save");
        Check(mixer.Create("Weapons", "Master") is null && mixer.Resolve("Weapons") == "Weapons", "a new bus takes its own name back");
        Check(mixer.Resolve("Nowhere") == "Master" && mixer.Resolve(string.Empty) == "Effects", "a missing bus is the master");

        JsonObject broken = (JsonObject)JsonNode.Parse("{\"maxVoices\":9999,\"buses\":[{\"name\":\"A\",\"output\":\"B\"},{\"name\":\"B\",\"output\":\"A\"},{\"name\":\"C\",\"output\":\"Gone\",\"volume\":50},7]}")!;
        AudioProjectSettings repaired = AudioProjectSettings.FromJSON(broken);
        Check(repaired.MaxVoices == AudioProjectSettings.MostVoices && repaired.Find("C")!.Output == "Master" && repaired.Find("C")!.Volume == AudioProjectSettings.MaxVolume
            && repaired.Buses.All(b => repaired.IsUnder(b.Name, "Master")), "loops, missing outputs and wild numbers are repaired");

        Check(AudioProjectSettings.ToDecibels(1.0f) == "0.0" && AudioProjectSettings.ToDecibels(0.0f) == "-inf" && AudioProjectSettings.ToDecibels(0.5f) == "-6.0"
            && AudioProjectSettings.ToDecibels(1.5f) == "+3.5", "levels read in dB");
        Check(AudioProjectSettings.TryParseDecibels("-6 dB", out float half) && MathF.Abs(half - 0.5012f) < 0.001f && AudioProjectSettings.TryParseDecibels("-inf", out float none) && none == 0.0f
            && AudioProjectSettings.TryParseDecibels("+20", out float most) && MathF.Abs(most - 1.9953f) < 0.001f && !AudioProjectSettings.TryParseDecibels("loud", out _), "levels are typed in dB");
    }
}
