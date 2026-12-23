// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // File > Build Game...: a first, simple window over GameBuilder. It picks the folder, starts and cancels the build and
    // shows the result. Closing it leaves a running build going (it's also in the status bar's tasks).
    public static class BuildGameDialog
    {
        private const string PopupId = "Build Game##build_game";
        private const float Width = 560.0f;

        private static readonly TextBuffer _folder = new(1024);
        private static readonly object _lock = new();
        private static string? _browsed;
        private static string _folderProject = string.Empty;
        private static bool _open;
        private static bool _runAfter;
        private static int _hookFrames;
        private static string? _hook = Environment.GetEnvironmentVariable("XG_UI_TEST_BUILD_GAME");

        public static void Open()
        {
            if (ProjectService.Current is not { } project)
            {
                Debug.LogWarning("[Game] Open a project first");
                return;
            }
            if (_folderProject != project.Root)
            {
                _folderProject = project.Root;
                _folder.Text = LoadFolder(project);
            }
            _open = true;
        }

        public static void OnGUI()
        {
            UpdateHook();
            if (_open)
            {
                _open = false;
                if (!GameBuilder.IsBuilding)
                    GameBuilder.ClearResult();
                Gui.OpenPopup(PopupId);
            }
            using var modal = Gui.Modal(PopupId, "Build Game", new Vector2(Width, 0.0f));
            if (!modal.IsOpen)
                return;
            if (ProjectService.Current is not { } project)
            {
                Gui.ClosePopup();
                return;
            }
            lock (_lock)
            {
                if (_browsed is string browsed)
                    _folder.Text = browsed;
                _browsed = null;
            }

            bool building = GameBuilder.IsBuilding;
            GameProjectSettings game = GameSettingsPage.Load(project.Root);
            Gui.PropertyLabel("Game", game.WindowTitle.Length > 0 ? game.WindowTitle : project.Name);
            Gui.PropertyLabel("Start scene", ProjectService.Assets?.PathOf(game.StartScene) ?? "None (Project Settings > Game)");
            Gui.PropertyLabel("Platform", $"{GameBuilder.Platform} (a game is built for the system xge runs on)");
            Gui.Label("Folder");
            using (Gui.Disabled(building))
            using (Gui.Horizontal(4.0f))
            {
                Gui.TextField("##build_folder", _folder, "A new or empty folder, or an earlier build", 0.0f, TextFieldFlags.None);
                if (Gui.Button("Browse..."))
                    FileDialog.OpenFolder(path =>
                    {
                        if (path is null)
                            return;
                        lock (_lock)
                            _browsed = path;
                    }, Directory.Exists(_folder.Text) ? _folder.Text : project.Root);
            }

            Gui.Space(4.0f);
            if (building)
                Gui.Label($"Building... {GameBuilder.Stage}");
            else if (GameBuilder.LastResult is { Built: true } done)
                Gui.Label(done.Message);
            else if (GameBuilder.LastResult is { } failed)
                ModuleDialogUI.Message(failed.Message, false);

            using (Gui.Horizontal(4.0f))
            {
                if (building)
                {
                    if (Gui.Button("Cancel build"))
                        GameBuilder.Cancel();
                }
                else
                {
                    using (Gui.Disabled(_folder.Text.Trim().Length == 0))
                    {
                        if (Gui.Button("Build"))
                            Build(project, false);
                        if (Gui.Button("Build and Run"))
                            Build(project, true);
                    }
                    if (GameBuilder.LastResult is { Built: true } built)
                    {
                        if (Gui.Button("Run"))
                            GameBuilder.Run(built.Folder);
                        if (Gui.Button("Show Folder"))
                            FileManager.OpenFolder(built.Folder);
                    }
                }
                if (Gui.Button("Close") || Gui.KeyPressed(Key.Escape, false))
                    Gui.ClosePopup();
            }
        }

        private static void Build(ProjectInfo project, bool run)
        {
            string folder = Path.GetFullPath(_folder.Text.Trim().Trim('"'), project.Root);
            SaveFolder(project, folder);
            _runAfter = run;
            GameBuilder.Start(folder, built =>
            {
                if (built && _runAfter)
                    GameBuilder.Run(folder);
            });
        }

        // The folder of the last build, per user and project.
        private static string StatePath(ProjectInfo project) => Path.Combine(project.Root, "UserSettings", "BuildGame.json");

        private static string LoadFolder(ProjectInfo project)
        {
            try
            {
                if (File.Exists(StatePath(project)) && JsonNode.Parse(File.ReadAllText(StatePath(project)))?["folder"]?.GetValue<string>() is { Length: > 0 } folder)
                    return folder;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException)
            {
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "XGE Games", project.Name);
        }

        private static void SaveFolder(ProjectInfo project, string folder)
        {
            try
            {
                JSONFile.Write(StatePath(project), new JsonObject { ["folder"] = folder });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Game] Could not remember the build folder: {e.Message}");
            }
        }

        // XG_UI_TEST_BUILD_GAME=open|build=<folder>|run=<folder>: opens the window after 60 frames, and builds.
        private static void UpdateHook()
        {
            if (string.IsNullOrEmpty(_hook) || ++_hookFrames < 60)
                return;
            string hook = _hook;
            _hook = null;
            Open();
            int equals = hook.IndexOf('=');
            if (equals < 0 || ProjectService.Current is not { } project)
                return;
            _folder.Text = hook[(equals + 1)..];
            GameBuilder.ClearResult();
            _open = false;
            Gui.OpenPopup(PopupId);
            Build(project, hook.StartsWith("run=", StringComparison.Ordinal));
        }
    }
}
