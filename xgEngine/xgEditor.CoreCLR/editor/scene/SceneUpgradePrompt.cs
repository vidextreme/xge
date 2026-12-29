// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Asks to convert a project's files with a Scene Environment or a Reverb Zone when it opens (SceneUpgrade does the work).
    // The last scene waits for the answer.
    public static class SceneUpgradePrompt
    {
        private static ConfirmRequest? _request;

        public static bool IsAsking => _request is not null;

        public static void Check()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            List<string> old = new();
            foreach (AssetEntry entry in assets.Index.Entries.Where(e => SceneUpgrade.Handles(e.RelPath)))
            {
                if (!SceneUpgrade.IsOld(Read(entry.FullPath)))
                    continue;
                if (assets.Index.IsReadOnly(entry.RelPath))
                    Debug.LogWarning($"[Scenes] {entry.RelPath} has a Scene Environment or a Reverb Zone, which no longer exist; its kit needs an update");
                else
                    old.Add(entry.RelPath);
            }
            if (old.Count == 0)
                return;
            Debug.LogWarning($"[Scenes] {old.Count} file(s) still have a Scene Environment or a Reverb Zone: {string.Join(", ", old)}");
            if (ScriptRuntime.BuildGame || ModulesPanel.Standalone)
                return;
            _request = new ConfirmRequest
            {
                Title = "Convert Scenes",
                Message = $"Convert {old.Count} file(s) to Moods?",
                Detail = "Moods replace Scene Environment and Reverb Zone.\nThe sun's shadow settings move to its light.\n\n"
                    + "This changes the files (the Console lists them),\nso keep a copy or commit first.\n\n"
                    + "Until then their look and echo are missing, and\nsaving a scene loses them.",
                YesLabel = "Convert",
                NoLabel = "Not Now",
                Confirm = () =>
                {
                    _request = null;
                    Convert(assets, old);
                },
                Refuse = () => _request = null,
            };
        }

        // Per frame once the editor has settled: shows the question, again if something closed it unanswered.
        public static void Update()
        {
            if (_request is not null && ConfirmDialog.Current is null)
                ConfirmDialog.Open(_request);
        }

        private static void Convert(AssetDatabase assets, List<string> paths)
        {
            SceneUpgrade upgrade = new(guid => assets.PathOf(guid) is { } mood ? MoodAsset.Read(assets.FullPath(mood)) : null, path => File.Exists(assets.FullPath(path)));
            List<(string Path, string Text)> files = new();
            foreach (string path in paths)
            {
                try
                {
                    if (upgrade.Convert(path, Read(assets.FullPath(path)), assets.Index.RootOf(path)?.RelPath ?? AssetIndex.RootFolder) is { } text)
                        files.Add((path, text));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or FormatException)
                {
                    Debug.LogError($"[Scenes] Could not convert {path}: {e.Message}");
                }
            }
            try
            {
                foreach ((string path, MoodAsset mood) in upgrade.Moods)
                    mood.Write(assets.FullPath(path));
                foreach ((string path, string text) in files)
                    JSONFile.WriteText(assets.FullPath(path), text);
                KeepShadowResolution(assets, upgrade.ShadowResolution);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Scenes] Converting stopped: {e.Message}");
            }
            assets.Refresh();
            foreach (string note in upgrade.Notes)
                Debug.LogWarning($"[Scenes] {note}");
            Debug.Log($"[Scenes] Converted {files.Count} file(s) and made {upgrade.Moods.Count} mood(s)");
        }

        // The project's own value wins; without one it takes the largest of the scenes.
        private static void KeepShadowResolution(AssetDatabase assets, int size)
        {
            if (size == 0 || size == GameSettingsFile.DefaultShadowResolution)
                return;
            SettingsFile file = new(PipelineRuntime.SettingsPath(assets.Index.ProjectRoot));
            if (file.GetInt(PipelineRuntime.ShadowResolutionKey) != 0)
                return;
            file.Set(PipelineRuntime.ShadowResolutionKey, size);
            if (file.Apply())
                Debug.Log($"[Scenes] Shadow Resolution is {size} for the whole project now, the largest a scene had (Project Settings > Rendering)");
        }

        private static string Read(string path)
        {
            try
            {
                return JSONFile.ReadShared(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return string.Empty;
            }
        }
    }
}
