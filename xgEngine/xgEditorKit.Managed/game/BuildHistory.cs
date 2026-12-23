// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;

namespace xg.editor
{
    // What a file in a built game is.
    public enum BuildFileKind
    {
        Textures,
        Data,
        Scripts,
        Kits,
        Engine,
        BuiltIn,
        Libraries,
        Symbols,
    }

    public sealed class BuildFileInfo
    {
        // Relative to the game's folder, with '/'.
        public string File { get; set; } = string.Empty;
        // The project asset it was made from, or empty.
        public string From { get; set; } = string.Empty;
        public BuildFileKind Kind { get; set; }
        public long Size { get; set; }
    }

    // One finished build, good or failed.
    public sealed class BuildRecord
    {
        public string Profile { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public int BuildNumber { get; set; }
        public bool Development { get; set; }
        public DateTime Time { get; set; }
        public double Seconds { get; set; }
        // How long the scripts took, for the progress of the next build.
        public double ScriptSeconds { get; set; }
        public bool Built { get; set; }
        // What went wrong, for a failed build.
        public string Problem { get; set; } = string.Empty;
        public string Folder { get; set; } = string.Empty;
        public long Size { get; set; }
        public Dictionary<BuildFileKind, long> Sizes { get; set; } = new();
        // Only the newest good build keeps its files.
        public List<BuildFileInfo> LargestFiles { get; set; } = new();

        public void Measure(IReadOnlyList<BuildFileInfo> files, int largest = 12)
        {
            Size = files.Sum(f => f.Size);
            Sizes = files.GroupBy(f => f.Kind).OrderByDescending(g => g.Sum(f => f.Size)).ToDictionary(g => g.Key, g => g.Sum(f => f.Size));
            LargestFiles = files.OrderByDescending(f => f.Size).ThenBy(f => f.File, StringComparer.Ordinal).Take(largest).ToList();
        }
    }

    // The builds of one profile, newest first: Library/Builds/<guid>.json. The file is only a record, so one that can't be
    // read counts as empty.
    public static class BuildHistory
    {
        public const int MostKept = 30;

        private static readonly JsonSerializerOptions _options = new(JSONFile.Options)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        private sealed class HistoryFile
        {
            public List<BuildRecord> Builds { get; set; } = new();
        }

        public static string FolderOf(string libraryPath) => Path.Combine(libraryPath, "Builds");

        public static string PathOf(string libraryPath, string guid) => Path.Combine(FolderOf(libraryPath), guid + ".json");

        public static List<BuildRecord> Load(string path)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<HistoryFile>(JSONFile.ReadShared(path), _options)?.Builds ?? new List<BuildRecord>() : new List<BuildRecord>();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return new List<BuildRecord>();
            }
        }

        public static void Add(string path, BuildRecord record)
        {
            List<BuildRecord> builds = Load(path);
            if (record.Built)
                foreach (BuildRecord old in builds)
                    old.LargestFiles.Clear();
            builds.Insert(0, record);
            JSONFile.WriteText(path, JsonSerializer.Serialize(new HistoryFile { Builds = builds.Take(MostKept).ToList() }, _options) + "\r\n");
        }
    }
}
