// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;

namespace xgEditor.CoreCLR
{
    // Which Modules tab a node added by the user belongs to. A node tagged "editor" (and everything under it) shows in the
    // Editor tab; every other node outside the editor's own branch shows in the Game tab. Tags come from the loaded
    // gameconfig ("tab": "editor" on a ScriptModules entry, ignored by xge) and from nodes added in the Editor tab; Save
    // Config writes them back.
    internal static class ModuleTabs
    {
        public const string Key = "tab";
        public const string EditorValue = "editor";

        private static readonly HashSet<string> _editor = new(StringComparer.Ordinal);
        private static bool _loaded;

        public static bool IsEditor(string id)
        {
            EnsureLoaded();
            return _editor.Contains(id);
        }

        public static void TagEditor(string id)
        {
            EnsureLoaded();
            _editor.Add(id);
        }

        public static void Untag(IEnumerable<string> ids)
        {
            EnsureLoaded();
            foreach (string id in ids)
                _editor.Remove(id);
        }

        private static void EnsureLoaded()
        {
            if (_loaded)
                return;
            _loaded = true;
            string path = ScriptModules.ConfigPath;
            if (path.Length == 0 || !File.Exists(path))
                return;
            try
            {
                JsonNode? document = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (document?["ScriptModules"] is JsonObject modules)
                    Collect(modules);
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Modules] Couldn't read the module tabs of {path}: {exception.Message}");
            }
        }

        private static void Collect(JsonObject entries)
        {
            foreach ((string id, JsonNode? value) in entries)
            {
                if (value is not JsonObject entry)
                    continue;
                if (entry[Key] is JsonValue tab && tab.TryGetValue(out string? text) && text == EditorValue)
                    _editor.Add(id);
                if (entry["children"] is JsonObject children)
                    Collect(children);
            }
        }
    }
}
