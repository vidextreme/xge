// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // What a game build needs, gathered and checked on the main thread before the build starts.
    internal sealed record GameBuildPlan(ProjectInfo Project, string Folder, string EngineFolder, string GameRoot, string Renderer, float RenderScale, string Physics, string Audio,
        IReadOnlyList<string> KitFiles, IReadOnlyList<(string Id, string File)> KitModules)
    {
        public static GameBuildPlan? Create(string folder, GameBuildReport report)
        {
            if (ProjectService.Current is not { } project)
                return Fail(report, "No project is open (xge --project <folder> --build-game <folder>)");
            if (!File.Exists(project.ScriptAssemblyPath) || ProjectService.ScriptsStaleReason(project) is not null)
                return Fail(report, "There is no build of the current scripts; fix the errors in the Console, or build them (Assets > Build Scripts)");
            if (FolderProblem(project, folder) is { } problem)
                return Fail(report, problem);
            if (!PlayerData.Prepare())
                return Fail(report, "The game has no usable Start Scene (Project Settings > Game)");
            ProjectFiles.Generate(project);

            string bin = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? AppContext.BaseDirectory;
            string gameRoot = Path.GetFullPath(Path.Combine(bin, ".."));
            string engine = Path.Combine(gameRoot, "player");
            if (!File.Exists(Path.Combine(engine, ModuleFile("xgCore"))))
            {
                engine = bin;
                report.Warning("There is no Release engine in gameroot/player; the game gets the editor's engine files. Build it with: cmake --build build --target xge_player_engine");
            }
            else if (File.GetLastWriteTimeUtc(Path.Combine(engine, ModuleFile("xgCore"))) < File.GetLastWriteTimeUtc(Path.Combine(bin, ModuleFile("xgCore"))))
            {
                report.Warning("The Release engine in gameroot/player is older than the editor's. Build it again with: cmake --build build --target xge_player_engine");
            }

            string renderer = PlayerData.Renderer;
            if (renderer.Length == 0)
                report.Warning("The editor runs without a renderer, so the game has none: it runs, but its window stays empty");
            else if (!File.Exists(Path.Combine(engine, ModuleFile(renderer))))
                return Fail(report, $"The engine files for games ({engine}) don't include the renderer {renderer}. Build them again with: cmake --build build --target xge_player_engine");
            else if (UncompiledShaders(Path.Combine(project.LibraryPath, "Data"), Path.Combine(gameRoot, "engine", "data")) is { Count: > 0 } shaders)
                return Fail(report, $"{shaders.Count} shader(s) have no compiled code, for example {shaders[0]}. Install the shader compiler (docs/xge-build-linux.md), then open the project again");

            foreach (string kit in KitService.ManagedModuleKits())
                report.Warning($"The kit {kit} is a C# script module, which a built game can't load; it is left out");
            List<(string, string)> modules = new();
            foreach ((string id, string file, string parent) in KitService.StandaloneModules())
            {
                if (parent == "game.kernel")
                    modules.Add((id, file));
                else
                    report.Warning($"The kit module {id} attaches under {parent}, which a game doesn't have; it is left out");
            }
            return new GameBuildPlan(project, folder, engine, gameRoot, renderer, PipelineRuntime.ProjectRenderScale, PlayerData.EngineDefault("PhysicsModule"), PlayerData.EngineDefault("AudioModule"),
                KitService.NativeRuntimeFiles().ToList(), modules);
        }

        // A native module's file name on this system.
        public static string ModuleFile(string name) => name + (OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so");

        private static GameBuildPlan? Fail(GameBuildReport report, string problem)
        {
            report.Error(problem);
            return null;
        }

        // The build replaces the folder, so it has to be new, empty or an earlier build.
        private static string? FolderProblem(ProjectInfo project, string folder)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Root)) + Path.DirectorySeparatorChar;
            if (root.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                return $"{folder} contains the project; choose another folder";
            if (full.StartsWith(Path.Combine(root, "Assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return $"{folder} is in the project's Assets; choose another folder";
            if (File.Exists(folder))
                return $"{folder} is a file";
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() && !IsBuiltGame(folder))
                return $"{folder} has other files in it; choose a new or empty folder";
            return null;
        }

        private static bool IsBuiltGame(string folder) =>
            File.Exists(Path.Combine(folder, "gameconfig.json")) && File.Exists(Path.Combine(folder, "data", GameSettingsFile.FileName));

        private static List<string> UncompiledShaders(params string[] dataFolders) =>
            dataFolders.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*" + ShaderAssets.ProcessedExtension + ".json", SearchOption.AllDirectories))
                .Where(f => File.ReadAllText(f).Contains(ShaderAssets.UncompiledTag, StringComparison.Ordinal))
                .Select(SourceOf).ToList();

        private static string SourceOf(string manifest)
        {
            try
            {
                return JsonNode.Parse(File.ReadAllText(manifest))?["source"]?.GetValue<string>() ?? Path.GetFileName(manifest);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return Path.GetFileName(manifest);
            }
        }
    }
}
