// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // What a game build needs, gathered and checked on the main thread before the build starts. Profile is a copy, so edits
    // during the build change nothing.
    internal sealed record GameBuildPlan(ProjectInfo Project, BuildProfile Profile, string Folder, string EngineFolder, bool ReleaseEngine, string GameRoot, string Renderer, float RenderScale,
        string Physics, string Audio, string Navigation, GameSettingsData Settings, string? IconPath, IReadOnlyList<string> KitFiles, IReadOnlyList<(string Id, string File)> KitModules,
        IReadOnlyList<AssetBuildRequest> Textures)
    {
        // Where the profile's scripts are compiled to.
        public string ScriptsFolder => Path.Combine(Project.PlayerBuildPath, Profile.ScriptKey);

        public static GameBuildPlan? Create(ProjectInfo project, BuildProfile profile, string folder, GameBuildReport report)
        {
            BuildChecks.Forget();
            List<BuildCheck> checks = BuildChecks.Run(project, profile, folder);
            foreach (BuildCheck check in checks.Where(c => c.Level == CheckLevel.Error))
                report.Error(check.Text);
            if (report.Problem is not null)
                return null;
            foreach (BuildCheck check in checks.Where(c => c.Level == CheckLevel.Warning))
                report.Warning(check.Text);
            GameSettingsData settings = GameSettingsBuilder.Collect(project, profile);
            if (!PlayerData.Prepare(settings))
            {
                report.Error("The Start Scene didn't build; see the Console");
                return null;
            }
            ProjectFiles.GeneratePlayer(project);
            (string engine, bool release) = BuildChecks.Engine(project);
            return new GameBuildPlan(project, profile.Clone(), Path.GetFullPath(folder, project.Root), engine, release, BuildChecks.GameRoot, BuildProfiles.RendererOf(profile), BuildProfiles.RenderScale(profile),
                PlayerData.EngineDefault("PhysicsModule"), PlayerData.EngineDefault("AudioModule"), PlayerData.EngineDefault("NavigationModule"), settings, GameIcon.PathOf(settings.Icon), KitService.NativeRuntimeFiles(profile.ExcludedKits).ToList(),
                KitService.StandaloneModules(profile.ExcludedKits).Where(m => m.Parent == "game.kernel").Select(m => (m.Id, m.File)).ToList(),
                ProjectService.Assets?.TextureBuildsFor(profile) ?? Array.Empty<AssetBuildRequest>());
        }

        // The engine's file that becomes the game's program.
        public static string ProgramFile => OperatingSystem.IsWindows() ? "xgGameLauncher.exe" : "xge";

        // A native module's file name on this system.
        public static string ModuleFile(string name) => name + (OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so");
    }
}
