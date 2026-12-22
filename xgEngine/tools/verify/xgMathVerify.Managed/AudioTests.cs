// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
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
        Check(names == "Footstepdoor_slam", "names are packed");
    }
}
