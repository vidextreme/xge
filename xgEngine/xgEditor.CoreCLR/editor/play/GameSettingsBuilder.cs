// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Encodes the project's player-facing settings (Game, Physics, Audio, Rendering, UI) into Library/Data/GameSettings.xgs, the
    // file a standalone or deployed player reads from its data folder instead of its config. A build profile's own values
    // take the project's place; the file in Library/Data has the active profile's.
    public static class GameSettingsBuilder
    {
        public static string PathOf(ProjectInfo project) => Path.Combine(project.LibraryPath, "Data", GameSettingsFile.FileName);

        public static GameSettingsData Collect(ProjectInfo project, BuildProfile profile) => profile.Apply(Collect(project));

        // The project's own settings.
        public static GameSettingsData Collect(ProjectInfo project)
        {
            GameProjectSettings game = GameSettingsPage.Load(project.Root);
            return new GameSettingsData
            {
                StartScene = game.StartScene,
                WindowTitle = game.WindowTitle.Length > 0 ? game.WindowTitle : project.Name,
                Icon = game.Icon,
                WindowWidth = game.WindowWidth,
                WindowHeight = game.WindowHeight,
                StartsAs = game.StartsAs,
                RenderTier = PipelineRuntime.ProjectTier.ToString().ToLowerInvariant(),
                RenderPipeline = PipelineRuntime.ProjectGamePipeline,
                LightShadowAtlas = PipelineRuntime.ProjectLightShadowAtlas,
                ShadowResolution = PipelineRuntime.ProjectShadowResolution,
                SoftShadows = PipelineRuntime.ProjectSoftShadows,
                AntiAliasing = PipelineRuntime.ProjectAntiAliasing,
                RenderMood = PipelineRuntime.ProjectMood,
                PhysicsJSON = PhysicsRuntime.Current.ToConfigTable().ToJsonString(),
                AudioJSON = AudioProjectSettings.Active.ToConfigTable().ToJsonString(),
                NavigationJSON = NavigationProjectSettings.Active.ToConfigTable().ToJsonString(),
                DispatchJSON = DispatchGraphs.Default.Length > 0 ? new System.Text.Json.Nodes.JsonObject { [DispatchProjectSettings.GraphKey] = DispatchGraphs.Default }.ToJsonString() : string.Empty,
                UIJSON = UISettingsPage.Load(project.Root).ToJSON(),
            };
        }

        // Writes the file when its bytes change. Returns the settings written, or null without a project or on failure.
        public static GameSettingsData? Write()
        {
            if (ProjectService.Current is not { } project)
                return null;
            string path = PathOf(project);
            GameSettingsData settings = Collect(project, BuildProfiles.For(project).Active.Profile);
            byte[] bytes = GameSettingsFile.ToBytes(settings);
            try
            {
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                    return settings;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".build~";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Settings] Could not write {GameSettingsFile.FileName}: {e.Message}");
                return null;
            }
            string scene = settings.StartScene.Length == 0 ? "none" : ProjectService.Assets?.PathOf(settings.StartScene) ?? settings.StartScene;
            Debug.Log($"[Settings] Wrote {GameSettingsFile.FileName} (start scene {scene})");
            return settings;
        }
    }
}
