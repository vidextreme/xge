// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // One variation of an event: the clip's asset GUID, its name as a hint for reviewers, and its weight.
    public sealed record AudioVariationEntry(string Clip, string Name, float Weight = 1.0f);

    // An audio event with variations: one ProjectSettings/AudioEvents/<Event ID>.xcu. Not an asset (no meta, never listed);
    // the Audio Events editor is the only place that edits it. The GUID inside is its identity; unknown keys are kept.
    public sealed class AudioEventFile
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xcu";
        public const string FolderName = "AudioEvents";

        public string Guid { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new();
        public float VolumeMin { get; set; } = 1.0f;
        public float VolumeMax { get; set; } = 1.0f;
        public float PitchMin { get; set; } = 1.0f;
        public float PitchMax { get; set; } = 1.0f;
        public bool Loop { get; set; }
        public bool Spatial { get; set; } = true;
        public float MinDistance { get; set; } = 1.0f;
        public float MaxDistance { get; set; } = 50.0f;
        public int MaxPlaying { get; set; }
        public string Bus { get; set; } = "Effects";
        public string Middleware { get; set; } = string.Empty;
        public bool ExcludeFromBuild { get; set; }
        public List<AudioVariationEntry> Variations { get; set; } = new();
        public JsonObject Extra { get; set; } = new();

        private static readonly string[] _known =
        {
            "version", "guid", "id", "tags", "volume", "pitch", "loop", "spatial", "minDistance", "maxDistance", "maxPlaying", "bus",
            "middleware", "excludeFromBuild", "variations",
        };

        public static string NewGuid() => System.Guid.NewGuid().ToString("N");

        public static AudioEventFile Create(string id) => new() { Guid = NewGuid(), Id = id, VolumeMin = 0.9f, PitchMin = 0.95f, PitchMax = 1.05f };

        // The file name an Event ID gets: characters a file name can't hold become '_'.
        public static string FileNameOf(string id)
        {
            StringBuilder name = new();
            foreach (char c in id.Trim())
                name.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 || c is '/' or '\\' or ':' ? '_' : c);
            return (name.Length == 0 ? "Event" : name.ToString()) + Extension;
        }

        public AudioEventFile Clone()
        {
            AudioEventFile copy = (AudioEventFile)MemberwiseClone();
            copy.Tags = new List<string>(Tags);
            copy.Variations = new List<AudioVariationEntry>(Variations);
            copy.Extra = (JsonObject)Extra.DeepClone();
            return copy;
        }

        public bool SameAs(AudioEventFile other) => ToJSON().ToJsonString() == other.ToJSON().ToJsonString();

        // A problem that blocks saving, or null.
        public string? Problem()
        {
            if (string.IsNullOrWhiteSpace(Id))
                return "The Event ID can't be empty";
            if (Id.Any(char.IsControl))
                return "The Event ID can't hold control characters";
            if (VolumeMin > VolumeMax || PitchMin > PitchMax)
                return "A range's first value must not be more than its second";
            if (MaxDistance <= MinDistance)
                return "The far distance must be more than the near one";
            if (Variations.Any(v => v.Weight < 0.0f))
                return "Weights can't be negative";
            return null;
        }

        // Each variation's share of plays (0..1); zero weights never play.
        public float[] Shares()
        {
            float total = Variations.Sum(v => Math.Max(v.Weight, 0.0f));
            return Variations.Select(v => total > 0.0f ? Math.Max(v.Weight, 0.0f) / total : 0.0f).ToArray();
        }

        public static AudioEventFile Parse(string text)
        {
            JsonObject root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Not a JSON object");
            int version = Int(root, "version", 0);
            if (version < 1 || version > CurrentVersion)
                throw new InvalidDataException($"Unsupported version {version}");
            string guid = Text(root, "guid");
            if (!AssetMeta.IsValidGuid(guid))
                throw new InvalidDataException("Missing or invalid guid");
            AudioEventFile file = new()
            {
                Guid = guid,
                Id = Text(root, "id").Trim(),
                Tags = root["tags"] is JsonArray tags ? tags.Select(t => t?.GetValue<string>() ?? string.Empty).Where(t => t.Length > 0).ToList() : new(),
                Loop = Bool(root, "loop", false),
                Spatial = Bool(root, "spatial", true),
                MinDistance = Float(root["minDistance"], 1.0f),
                MaxDistance = Float(root["maxDistance"], 50.0f),
                MaxPlaying = Math.Max(Int(root, "maxPlaying", 0), 0),
                Bus = root.ContainsKey("bus") ? Text(root, "bus") : "Effects",
                Middleware = Text(root, "middleware"),
                ExcludeFromBuild = Bool(root, "excludeFromBuild", false),
            };
            (file.VolumeMin, file.VolumeMax) = Range(root["volume"], 1.0f);
            (file.PitchMin, file.PitchMax) = Range(root["pitch"], 1.0f);
            if (root["variations"] is JsonArray variations)
                foreach (JsonNode? node in variations)
                {
                    if (node is not JsonObject v || !AssetMeta.IsValidGuid(Text(v, "clip")))
                        throw new InvalidDataException("A variation has no valid clip GUID");
                    file.Variations.Add(new AudioVariationEntry(Text(v, "clip"), Text(v, "name"), Float(v["weight"], 1.0f)));
                }
            foreach ((string key, JsonNode? value) in root)
                if (!_known.Contains(key))
                    file.Extra[key] = value?.DeepClone();
            return file;
        }

        public static AudioEventFile Read(string path) => Parse(JSONFile.ReadShared(path));

        public JsonObject ToJSON()
        {
            JsonObject root = new()
            {
                ["version"] = CurrentVersion,
                ["guid"] = Guid,
                ["id"] = Id,
                ["tags"] = new JsonArray(Tags.OrderBy(t => t, StringComparer.Ordinal).Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
                ["volume"] = new JsonArray(JSONNumber.Write(VolumeMin), JSONNumber.Write(VolumeMax)),
                ["pitch"] = new JsonArray(JSONNumber.Write(PitchMin), JSONNumber.Write(PitchMax)),
                ["loop"] = Loop,
                ["spatial"] = Spatial,
                ["minDistance"] = JSONNumber.Write(MinDistance),
                ["maxDistance"] = JSONNumber.Write(MaxDistance),
                ["maxPlaying"] = MaxPlaying,
                ["bus"] = Bus,
                ["middleware"] = Middleware,
                ["excludeFromBuild"] = ExcludeFromBuild,
                ["variations"] = new JsonArray(Variations.Select(v => (JsonNode?)new JsonObject
                {
                    ["clip"] = v.Clip,
                    ["name"] = v.Name,
                    ["weight"] = JSONNumber.Write(v.Weight),
                }).ToArray()),
            };
            foreach ((string key, JsonNode? value) in Extra)
                root[key] = value?.DeepClone();
            return root;
        }

        public string ToText() => ToJSON().ToJsonString(JSONFile.Options) + "\r\n";

        // Writes only when the text changes. Returns true when it wrote.
        public bool Write(string path) => JSONFile.WriteText(path, ToText());

        private static string Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s ?? string.Empty : string.Empty;
        private static bool Bool(JsonObject o, string key, bool fallback) => o[key] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;
        private static int Int(JsonObject o, string key, int fallback) => o[key] is JsonValue v && v.TryGetValue(out int i) ? i : fallback;

        private static float Float(JsonNode? node, float fallback)
        {
            if (node is null)
                return fallback;
            try
            {
                float value = JSONNumber.ReadSingle(node);
                return float.IsFinite(value) ? value : fallback;
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException)
            {
                return fallback;
            }
        }

        private static (float, float) Range(JsonNode? node, float fallback)
        {
            if (node is JsonArray { Count: 2 } pair)
                return (Float(pair[0], fallback), Float(pair[1], fallback));
            float single = Float(node, fallback);
            return (single, single);
        }
    }

    // A clip used as an event (Event or Both), for the table.
    public sealed record AudioClipEventEntry(string Guid, string Id, bool ExcludeFromBuild = false);

    // The built event table (Library/Data/AudioEvents.xde, read by the engine's AudioSystem::LoadEventTable): file-level
    // chunks AEHD (version 1, event, variation and redirect counts), AEEV 64-byte events (GUID, flags 1 loop | 2 3D |
    // 4 excluded | 256 clip event, volume and pitch ranges, near and far distance, max playing, first variation, variation
    // count, name offset and length), AEVR 24-byte variations (clip GUID, weight), AERD 32-byte redirects (clip, event)
    // AENM the UTF-8 names and AEBS 8 bytes per event (its bus's offset and length in AENM; length 0 = the clip's own). Events marked Exclude From Build are left out.
    public static class AudioEventTable
    {
        public const string FileName = "AudioEvents.xde";
        public static readonly uint Kind = ChunkTag.Make("XDE ");
        public static readonly uint HeaderChunk = ChunkTag.Make("AEHD");
        public static readonly uint EventsChunk = ChunkTag.Make("AEEV");
        public static readonly uint VariationsChunk = ChunkTag.Make("AEVR");
        public static readonly uint RedirectsChunk = ChunkTag.Make("AERD");
        public static readonly uint NamesChunk = ChunkTag.Make("AENM");
        public static readonly uint BusesChunk = ChunkTag.Make("AEBS");

        public static byte[] Build(IEnumerable<AudioEventFile> events, IEnumerable<AudioClipEventEntry> clips, IEnumerable<(string Clip, string Event)> redirects)
        {
            using MemoryStream eventStream = new(), variationStream = new(), redirectStream = new(), nameStream = new(), busStream = new();
            using BinaryWriter ev = new(eventStream), vr = new(variationStream), rd = new(redirectStream), bs = new(busStream);
            int eventCount = 0, variationCount = 0, redirectCount = 0;

            void Event(string guid, uint flags, float v0, float v1, float p0, float p1, float near, float far, int maxPlaying, int first, int count, string name, string bus)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(name);
                WriteGuid(ev, guid);
                ev.Write(flags);
                ev.Write(v0);
                ev.Write(v1);
                ev.Write(p0);
                ev.Write(p1);
                ev.Write(near);
                ev.Write(far);
                ev.Write((uint)Math.Max(maxPlaying, 0));
                ev.Write((uint)first);
                ev.Write((uint)count);
                ev.Write((uint)nameStream.Length);
                ev.Write((uint)bytes.Length);
                nameStream.Write(bytes);
                byte[] busBytes = Encoding.UTF8.GetBytes(bus);
                bs.Write((uint)nameStream.Length);
                bs.Write((uint)busBytes.Length);
                nameStream.Write(busBytes);
                eventCount++;
            }

            foreach (AudioEventFile e in events.Where(e => !e.ExcludeFromBuild).OrderBy(e => e.Id, StringComparer.Ordinal))
            {
                int first = variationCount;
                foreach (AudioVariationEntry v in e.Variations)
                {
                    WriteGuid(vr, v.Clip);
                    vr.Write(v.Weight);
                    vr.Write(0u);
                    variationCount++;
                }
                uint flags = (e.Loop ? 1u : 0u) | (e.Spatial ? 2u : 0u);
                Event(e.Guid, flags, e.VolumeMin, e.VolumeMax, e.PitchMin, e.PitchMax, e.MinDistance, e.MaxDistance, e.MaxPlaying, first, e.Variations.Count, e.Id, e.Bus);
            }
            foreach (AudioClipEventEntry c in clips.Where(c => !c.ExcludeFromBuild).OrderBy(c => c.Id, StringComparer.Ordinal))
                Event(c.Guid, 256u, 1.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.0f, 0, 0, 0, c.Id, string.Empty);
            foreach ((string clip, string target) in redirects.OrderBy(r => r.Clip, StringComparer.Ordinal))
            {
                WriteGuid(rd, clip);
                WriteGuid(rd, target);
                redirectCount++;
            }
            byte[] header = new byte[16];
            BitConverter.TryWriteBytes(header.AsSpan(0), 1u);
            BitConverter.TryWriteBytes(header.AsSpan(4), (uint)eventCount);
            BitConverter.TryWriteBytes(header.AsSpan(8), (uint)variationCount);
            BitConverter.TryWriteBytes(header.AsSpan(12), (uint)redirectCount);
            ev.Flush();
            vr.Flush();
            rd.Flush();
            bs.Flush();
            ChunkFile file = new()
            {
                Kind = Kind,
                FileGuid = "00000000000000000000000000000000",
                Chunks = new()
                {
                    new(HeaderChunk, header),
                    new(EventsChunk, eventStream.ToArray()),
                    new(VariationsChunk, variationStream.ToArray()),
                    new(RedirectsChunk, redirectStream.ToArray()),
                    new(NamesChunk, nameStream.ToArray()),
                    new(BusesChunk, busStream.ToArray()),
                },
            };
            return file.ToBytes();
        }

        private static void WriteGuid(BinaryWriter writer, string guid)
        {
            if (!AssetMeta.IsValidGuid(guid))
                throw new InvalidDataException($"Invalid GUID '{guid}'");
            writer.Write(ulong.Parse(guid.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            writer.Write(ulong.Parse(guid.AsSpan(16, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
    }
}
