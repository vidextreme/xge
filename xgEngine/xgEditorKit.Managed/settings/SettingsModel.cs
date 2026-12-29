// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Where a settings card is stored: Shared = ProjectSettings/ (committed with the project), Personal = UserSettings/
    // (this machine and user only, ignored by git), Global = the user's own UserSettings folder outside any project
    // (SettingsPageContext.GlobalFolder), used by every project.
    public enum SettingsScope
    {
        Shared,
        Personal,
        Global,
    }

    // A settings file as a JSON object draft. Unknown keys are kept, an unreadable file is never overwritten, and Apply
    // writes only when the text changed. A missing file starts empty and is created by the first Apply with values.
    public sealed class SettingsFile
    {
        private JsonObject _saved = new();
        private string _savedText = string.Empty;
        private DateTime _stamp;

        public SettingsFile(string path)
        {
            Path = path;
            Reload();
        }

        public string Path { get; }
        public JsonObject Draft { get; private set; } = new();
        // Why the file couldn't be read, or null. While set, Apply refuses to write.
        public string? Error { get; private set; }
        public bool Exists { get; private set; }

        public bool HasChanges => Error is null && Text(Draft) != _savedText;

        // Takes over changes another writer made to the file since it was read; keys edited in the draft keep the draft's
        // value. A file that can't be read is left for later. Returns whether anything was taken over.
        public bool Refresh()
        {
            DateTime stamp = StampOf(Path);
            if (stamp == _stamp)
                return false;
            SettingsFile now = new(Path);
            if (now.Error is not null)
                return false;
            _stamp = stamp;
            Error = null;
            Exists = now.Exists;
            if (now._savedText == _savedText)
                return false;
            JsonObject draft = (JsonObject)now._saved.DeepClone();
            foreach (string key in Draft.Select(p => p.Key).Union(_saved.Select(p => p.Key)).ToArray())
            {
                if (JsonNode.DeepEquals(Draft[key], _saved[key]) && Draft.ContainsKey(key) == _saved.ContainsKey(key))
                    continue;
                if (Draft.ContainsKey(key))
                    draft[key] = Draft[key]?.DeepClone();
                else
                    draft.Remove(key);
            }
            _saved = now._saved;
            _savedText = now._savedText;
            Draft = draft;
            return true;
        }

        private static DateTime StampOf(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;

        public void Reload()
        {
            Error = null;
            _stamp = StampOf(Path);
            Exists = File.Exists(Path);
            _saved = new JsonObject();
            if (Exists)
            {
                try
                {
                    string content = JSONFile.ReadShared(Path);
                    _saved = string.IsNullOrWhiteSpace(content) ? new JsonObject() : JsonNode.Parse(content, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                        ?? throw new JsonException("The file doesn't hold a JSON object.");
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    Error = e.Message;
                    _saved = new JsonObject();
                }
            }
            _savedText = Text(_saved);
            Draft = (JsonObject)_saved.DeepClone();
        }

        public void Revert() => Draft = (JsonObject)_saved.DeepClone();

        // Replaces the draft (undo); nothing is written.
        public void Restore(JsonObject draft) => Draft = (JsonObject)draft.DeepClone();

        // Writes the draft. Returns false when nothing was written (no changes, or the file is unreadable).
        public bool Apply()
        {
            if (!HasChanges)
                return false;
            JSONFile.WriteText(Path, JSONFile.Serialize(Draft));
            _saved = (JsonObject)Draft.DeepClone();
            _savedText = Text(Draft);
            _stamp = StampOf(Path);
            Exists = true;
            return true;
        }

        public string GetString(string key, string fallback = "") => Draft[key] is JsonValue value && value.TryGetValue(out string? text) ? text : fallback;

        public bool GetBool(string key, bool fallback = false) => Draft[key] is JsonValue value && value.TryGetValue(out bool on) ? on : fallback;

        public int GetInt(string key, int fallback = 0) => Draft[key] is JsonValue value && value.TryGetValue(out int number) ? number : fallback;

        public float GetFloat(string key, float fallback = 0.0f) => Draft[key] is JsonValue value && value.TryGetValue(out double number) ? (float)number : fallback;

        public void Set(string key, string value) => Draft[key] = value;

        public void Set(string key, bool value) => Draft[key] = value;

        public void Set(string key, int value) => Draft[key] = value;

        public void Set(string key, float value) => Draft[key] = JsonValue.Create((double)value);

        public void Remove(string key) => Draft.Remove(key);

        public static string Text(JsonObject root) => root.Count == 0 ? string.Empty : JSONFile.Serialize(root);
    }

    // Search over settings: every whitespace-separated term must appear (ignoring case) in one of the texts.
    public static class SettingsSearch
    {
        public static string[] Terms(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        public static bool Matches(string[] terms, params string?[] texts)
        {
            if (terms.Length == 0)
                return false;
            foreach (string term in terms)
            {
                bool found = false;
                foreach (string? text in texts)
                    if (text is not null && text.Contains(term, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        break;
                    }
                if (!found)
                    return false;
            }
            return true;
        }

        // The ranges of text to highlight: the first match of each term, merged where they overlap, in order.
        public static List<(int Start, int Length)> Highlights(string[] terms, string text)
        {
            List<(int Start, int Length)> ranges = new();
            foreach (string term in terms)
            {
                int at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                    ranges.Add((at, term.Length));
            }
            ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
            List<(int Start, int Length)> merged = new();
            foreach ((int start, int length) in ranges)
            {
                if (merged.Count > 0 && start <= merged[^1].Start + merged[^1].Length)
                {
                    (int s, int l) = merged[^1];
                    merged[^1] = (s, Math.Max(s + l, start + length) - s);
                }
                else
                {
                    merged.Add((start, length));
                }
            }
            return merged;
        }
    }
}
