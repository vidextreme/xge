// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json.Nodes;

namespace xg.editor
{
    public enum AudioLoadType
    {
        Decompressed = 0,
        CompressedInMemory = 1,
        Streamed = 2,
    }

    public enum AudioUseAs
    {
        Event = 0,
        Variation = 1,
        Both = 2,
    }

    // How an audio clip is imported (the meta's importer.import): load type, mono and resampling (0 = keep the file's rate).
    public sealed record AudioImportSettings(AudioLoadType LoadType = AudioLoadType.Decompressed, bool ForceMono = false, int SampleRate = 0)
    {
        public static AudioImportSettings From(JsonObject import) => new(
            ReadLoadType(import["loadType"]),
            import["forceMono"] is JsonValue mono && mono.TryGetValue(out bool forceMono) && forceMono,
            import["sampleRate"] is JsonValue rate && rate.TryGetValue(out int sampleRate) ? Math.Clamp(sampleRate, 0, 192000) : 0);

        public void WriteTo(JsonObject import)
        {
            import["loadType"] = LoadTypeName(LoadType);
            import["forceMono"] = ForceMono;
            import["sampleRate"] = SampleRate;
        }

        public static string LoadTypeName(AudioLoadType type) => type switch
        {
            AudioLoadType.CompressedInMemory => "compressed",
            AudioLoadType.Streamed => "streamed",
            _ => "decompressed",
        };

        private static AudioLoadType ReadLoadType(JsonNode? node) =>
            (node is JsonValue value && value.TryGetValue(out string? text) ? text : null)?.ToLowerInvariant() switch
            {
                "compressed" => AudioLoadType.CompressedInMemory,
                "streamed" => AudioLoadType.Streamed,
                _ => AudioLoadType.Decompressed,
            };
    }

    // The clip's own audio event (the meta's importer.process.event): Event ID, Use As and playback settings. Settings hidden
    // by Use As stay stored, so switching back restores them.
    public sealed record AudioEventSettings(string Id, AudioUseAs UseAs = AudioUseAs.Event, float Volume = 1.0f, float Pitch = 1.0f, bool Loop = false,
        bool Spatial = true, float MinDistance = 1.0f, float MaxDistance = 50.0f, int MaxPlaying = 0, string OldUsesPlay = "", bool ExcludeFromBuild = false, string Bus = AudioEventSettings.DefaultBus)
    {
        public const string Key = "event";
        public const string DefaultBus = "Effects";

        public static string DefaultId(string sourcePath) => Path.GetFileNameWithoutExtension(sourcePath);

        public static AudioEventSettings From(JsonObject process, string sourcePath)
        {
            JsonObject? e = process[Key] as JsonObject;
            if (e is null)
                return new AudioEventSettings(DefaultId(sourcePath));
            string id = e["id"] is JsonValue idValue && idValue.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : DefaultId(sourcePath);
            return new AudioEventSettings(id,
                (e["useAs"] is JsonValue use && use.TryGetValue(out string? useText) ? useText : null)?.ToLowerInvariant() switch
                {
                    "variation" => AudioUseAs.Variation,
                    "both" => AudioUseAs.Both,
                    _ => AudioUseAs.Event,
                },
                Number(e, "volume", 1.0f, 0.0f, 4.0f),
                Number(e, "pitch", 1.0f, 0.05f, 4.0f),
                Flag(e, "loop", false),
                Flag(e, "spatial", true),
                Number(e, "minDistance", 1.0f, 0.01f, 10000.0f),
                Number(e, "maxDistance", 50.0f, 0.01f, 100000.0f),
                (int)Number(e, "maxPlaying", 0.0f, 0.0f, 256.0f),
                e["oldUsesPlay"] is JsonValue old && old.TryGetValue(out string? oldText) && AssetMeta.IsValidGuid(oldText) ? oldText! : string.Empty,
                Flag(e, "excludeFromBuild", false),
                e["bus"] is JsonValue bus && bus.TryGetValue(out string? busText) && !string.IsNullOrWhiteSpace(busText) ? busText.Trim() : DefaultBus);
        }

        public void WriteTo(JsonObject process)
        {
            process[Key] = new JsonObject
            {
                ["id"] = Id,
                ["useAs"] = UseAs.ToString().ToLowerInvariant(),
                ["volume"] = JSONNumber.Write(Volume),
                ["pitch"] = JSONNumber.Write(Pitch),
                ["loop"] = Loop,
                ["spatial"] = Spatial,
                ["minDistance"] = JSONNumber.Write(MinDistance),
                ["maxDistance"] = JSONNumber.Write(MaxDistance),
                ["maxPlaying"] = MaxPlaying,
            };
            if (OldUsesPlay.Length > 0)
                process[Key]!["oldUsesPlay"] = OldUsesPlay;
            if (ExcludeFromBuild)
                process[Key]!["excludeFromBuild"] = true;
            if (Bus != DefaultBus)
                process[Key]!["bus"] = Bus;
        }

        // A problem that blocks saving, or null.
        public string? Problem()
        {
            if (string.IsNullOrWhiteSpace(Id))
                return "The Event ID can't be empty";
            if (Id.Any(c => char.IsControl(c)))
                return "The Event ID can't hold control characters";
            if (MaxDistance <= MinDistance)
                return "The far distance must be more than the near one";
            return null;
        }

        private static float Number(JsonObject e, string key, float fallback, float min, float max)
        {
            if (e[key] is not JsonNode node)
                return fallback;
            try
            {
                float value = JSONNumber.ReadSingle(node);
                return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException)
            {
                return fallback;
            }
        }

        private static bool Flag(JsonObject e, string key, bool fallback) =>
            e[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;
    }

    // Decoded 16-bit PCM of a clip.
    public sealed record AudioPCM(short[] Samples, int Channels, int SampleRate)
    {
        public long FrameCount => Channels > 0 ? Samples.Length / Channels : 0;
        public double Seconds => SampleRate > 0 ? (double)FrameCount / SampleRate : 0.0;
    }

    // Builds .wav, .flac, .mp3 and .ogg assets into Library/Data/Audio/<guid>.xdu: one "audioclip" item with AUHD (layout
    // version, channels, rate, format 2 = 16-bit, frames, load type, event flags (1 loop, 2 3D), volume, pitch, near and
    // far distance, max playing, use as), AUPC (interleaved samples), AUID (the Event ID) and AUBS (its bus, unless Effects), read by the engine's
    // "audioclip" resource type. The import decodes (raw .xru); the processor adds the event settings, so editing them
    // never decodes again.
    public static class AudioClipAssets
    {
        public const string ItemKind = "audioclip";
        public const string RawExtension = ".xru";
        public const string ProcessedExtension = ".xdu";
        public const int LayoutVersion = 1;
        public const int HeaderSize = 56;
        public const int FormatInt16 = 2;
        public static readonly uint RawKind = ChunkTag.Make("XRU ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDU ");
        public static readonly uint HeaderChunk = ChunkTag.Make("AUHD");
        public static readonly uint SamplesChunk = ChunkTag.Make("AUPC");
        public static readonly uint EventIdChunk = ChunkTag.Make("AUID");
        public static readonly uint BusChunk = ChunkTag.Make("AUBS");
        public static readonly string[] Extensions = { ".wav", ".flac", ".mp3", ".ogg" };

        public delegate AudioPCM? DecodeFunc(byte[] data, int channels, int sampleRate);

        public static bool IsAudioClip(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public static void Register(AssetPipeline pipeline, DecodeFunc decode)
        {
            pipeline.Register(new Importer(decode));
            pipeline.Register(new Processor());
        }

        public static byte[] Header(int channels, int sampleRate, long frames, AudioLoadType loadType, AudioEventSettings? e)
        {
            byte[] header = new byte[HeaderSize];
            Span<byte> span = header;
            BitConverter.TryWriteBytes(span[0..], LayoutVersion);
            BitConverter.TryWriteBytes(span[4..], channels);
            BitConverter.TryWriteBytes(span[8..], sampleRate);
            BitConverter.TryWriteBytes(span[12..], FormatInt16);
            BitConverter.TryWriteBytes(span[16..], frames);
            BitConverter.TryWriteBytes(span[24..], (uint)loadType);
            e ??= new AudioEventSettings(string.Empty);
            BitConverter.TryWriteBytes(span[28..], (e.Loop ? 1u : 0u) | (e.Spatial ? 2u : 0u));
            BitConverter.TryWriteBytes(span[32..], e.Volume);
            BitConverter.TryWriteBytes(span[36..], e.Pitch);
            BitConverter.TryWriteBytes(span[40..], e.MinDistance);
            BitConverter.TryWriteBytes(span[44..], e.MaxDistance);
            BitConverter.TryWriteBytes(span[48..], (uint)e.MaxPlaying);
            BitConverter.TryWriteBytes(span[52..], (uint)e.UseAs);
            return header;
        }

        public static byte[] SampleBytes(short[] samples)
        {
            byte[] bytes = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        // The automatic read-only tags of a built clip.
        public static List<string> ImportTags(int channels, int sampleRate, double seconds, AudioLoadType loadType, AudioEventSettings e)
        {
            List<string> tags = new()
            {
                channels == 1 ? "@audio:mono" : channels == 2 ? "@audio:stereo" : $"@audio:{channels}ch",
                $"@audio:{sampleRate}hz",
                seconds < 2.0 ? "@audio:short" : seconds < 30.0 ? "@audio:medium" : "@audio:long",
                "@load:" + AudioImportSettings.LoadTypeName(loadType),
                "@kind:" + e.UseAs.ToString().ToLowerInvariant(),
                e.Spatial ? "@audio:3d" : "@audio:2d",
            };
            if (e.Loop)
                tags.Add("@audio:loop");
            return tags;
        }

        private sealed class Importer : IAssetImporter
        {
            private readonly DecodeFunc _decode;

            public Importer(DecodeFunc decode) => _decode = decode;

            public string Id => "audio.clip";
            public int Version => 1;
            public string DataFolder => "Audio";
            public string DataExtension => ProcessedExtension;
            public bool Accepts(string extension) => Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

            public void WriteDefaultSettings(JsonObject import, JsonObject process) => new AudioImportSettings().WriteTo(import);

            public void WriteDefaultSettings(string sourcePath, JsonObject import, JsonObject process)
            {
                new AudioImportSettings().WriteTo(import);
                new AudioEventSettings(AudioEventSettings.DefaultId(sourcePath)).WriteTo(process);
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                AudioImportSettings import = AudioImportSettings.From(settings);
                AudioPCM pcm = _decode(File.ReadAllBytes(sourcePath), import.ForceMono ? 1 : 0, import.SampleRate)
                    ?? throw new InvalidDataException("The audio can't be decoded (WAV, FLAC, MP3 or Ogg Vorbis)");
                List<ChunkData> chunks = new()
                {
                    new(HeaderChunk, Header(pcm.Channels, pcm.SampleRate, pcm.FrameCount, import.LoadType, null)),
                    new(SamplesChunk, SampleBytes(pcm.Samples)),
                };
                AssetDataItem item = new(ItemKind, string.Empty, chunks);
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor, IAssetPathProcessor
        {
            public string Id => "audio.pack";
            public int Version => 1;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings) => Process(raw, settings, string.Empty);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings, string sourcePath)
            {
                AudioEventSettings e = AudioEventSettings.From(settings, sourcePath);
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    byte[] header = item.Chunks.First(c => c.Type == HeaderChunk).Data;
                    int channels = BitConverter.ToInt32(header, 4);
                    int rate = BitConverter.ToInt32(header, 8);
                    long frames = BitConverter.ToInt64(header, 16);
                    AudioLoadType loadType = (AudioLoadType)BitConverter.ToUInt32(header, 24);
                    List<ChunkData> chunks = new()
                    {
                        new(HeaderChunk, Header(channels, rate, frames, loadType, e)),
                        item.Chunks.First(c => c.Type == SamplesChunk),
                        new(EventIdChunk, Encoding.UTF8.GetBytes(e.Id)),
                    };
                    if (e.Bus != AudioEventSettings.DefaultBus)
                        chunks.Add(new ChunkData(BusChunk, Encoding.UTF8.GetBytes(e.Bus)));
                    items.Add(new AssetDataItem(item.Kind, item.Path, chunks));
                    tags.AddRange(ImportTags(channels, rate, rate > 0 ? (double)frames / rate : 0.0, loadType, e));
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
