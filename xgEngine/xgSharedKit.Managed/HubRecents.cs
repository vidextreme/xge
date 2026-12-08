// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace xg
{
    public sealed class HubConfigEntry
    {
        [JsonPropertyName("path")]
        public string Path { get; set; } = string.Empty;

        [JsonPropertyName("lastRun")]
        public DateTime? LastRun { get; set; }
    }

    // The Project Hub's recent gameconfig list ("configs" in %USERPROFILE%\ExtremeFocusGames\XGE\hub.json), shared by
    // the hub and the editor. Every call re-reads the file and keeps its other keys.
    public static class HubRecents
    {
        public const int MaxConfigs = 20;

        public static string Directory { get; } = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ExtremeFocusGames", "XGE");

        public static string FilePath { get; } = System.IO.Path.Combine(Directory, "hub.json");

        // Default folder for configs saved from the editor.
        public static string ConfigsDirectory { get; } = System.IO.Path.Combine(Directory, "configs");

        public static List<HubConfigEntry> ReadConfigs()
        {
            JsonObject? root = ReadRoot();
            if (root?["configs"] is not JsonArray array)
                return new List<HubConfigEntry>();
            try
            {
                return array.Deserialize<List<HubConfigEntry>>()?.Where(c => !string.IsNullOrWhiteSpace(c.Path)).ToList()
                    ?? new List<HubConfigEntry>();
            }
            catch (JsonException)
            {
                return new List<HubConfigEntry>();
            }
        }

        // Moves the config to the top of the list (adding it when new) and stamps it.
        public static void TouchConfig(string path)
        {
            string full = System.IO.Path.GetFullPath(path);
            List<HubConfigEntry> configs = ReadConfigs();
            configs.RemoveAll(c => SamePath(c.Path, full));
            configs.Insert(0, new HubConfigEntry { Path = full, LastRun = DateTime.UtcNow });
            if (configs.Count > MaxConfigs)
                configs.RemoveRange(MaxConfigs, configs.Count - MaxConfigs);
            WriteConfigs(configs);
        }

        public static void RemoveConfig(string path)
        {
            List<HubConfigEntry> configs = ReadConfigs();
            if (configs.RemoveAll(c => SamePath(c.Path, path)) > 0)
                WriteConfigs(configs);
        }

        public static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(a)), System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(b)),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        private static JsonObject? ReadRoot()
        {
            try
            {
                return File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static void WriteConfigs(List<HubConfigEntry> configs)
        {
            try
            {
                JsonObject root = ReadRoot() ?? new JsonObject();
                root["configs"] = JsonSerializer.SerializeToNode(configs);
                System.IO.Directory.CreateDirectory(Directory);
                File.WriteAllText(FilePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Hub] Cannot write {FilePath}: {e.Message}");
            }
        }
    }
}
