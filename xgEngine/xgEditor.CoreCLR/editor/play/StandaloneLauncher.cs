// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Play Standalone: runs the project's current script build in a separate xge process without the editor. Each
    // launch copies the build into its own folder under Library/Play/Standalone (so the running game never locks the
    // editor's build output) and writes a config there that loads only game.kernel and the scripts. The player's settings
    // (Start Scene, window, rendering, physics) come from Library/Data/GameSettings.xgs, as in a deployed build, so the
    // config only names the modules and the data folder.
    public static class StandaloneLauncher
    {
        private const string FolderPrefix = "run-";

        private static readonly List<Process> _running = new();

        // Standalone processes started from this editor that are still running.
        public static int RunningCount
        {
            get
            {
                _running.RemoveAll(p => HasExited(p));
                return _running.Count;
            }
        }

        public static bool CanLaunch => ProjectService.Current is { } project && File.Exists(project.ScriptAssemblyPath);

        public static Process? Launch()
        {
            ProjectInfo? project = ProjectService.Current;
            if (project is null || !File.Exists(project.ScriptAssemblyPath))
            {
                Debug.LogWarning("[Play] No script build to run standalone (build the scripts first)");
                return null;
            }
            PrepareData();
            string root = Path.Combine(project.LibraryPath, "Play", "Standalone");
            RemoveOldRuns(root);
            string folder = Path.Combine(root, FolderPrefix + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            try
            {
                Directory.CreateDirectory(folder);
                string build = Path.GetDirectoryName(project.ScriptAssemblyPath)!;
                foreach (string file in Directory.EnumerateFiles(build))
                {
                    string name = Path.GetFileName(file);
                    if (name.StartsWith(project.EditorAssemblyName, StringComparison.OrdinalIgnoreCase) || name is "inputs.txt" or "build-failed")
                        continue;
                    File.Copy(file, Path.Combine(folder, name), true);
                }
                foreach (string kitFile in KitService.RuntimeFiles())
                    File.Copy(kitFile, Path.Combine(folder, Path.GetFileName(kitFile)), true);
                foreach ((string _, string moduleFile, string _) in KitService.StandaloneModules())
                    File.Copy(moduleFile, Path.Combine(folder, Path.GetFileName(moduleFile)), true);
                string config = Path.Combine(folder, "standalone.config");
                JSONFile.Write(config, Config(project, Path.Combine(folder, Path.GetFileName(project.ScriptAssemblyPath))));

                string xge = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "xge.exe");
                ProcessStartInfo info = new(xge)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(xge)!,
                };
                info.ArgumentList.Add("--config");
                info.ArgumentList.Add(config);
                Process? process = Process.Start(info);
                if (process is null)
                {
                    Debug.LogError("[Play] Could not start the standalone player");
                    return null;
                }
                _running.Add(process);
                Debug.Log($"[Play] Standalone started (pid {process.Id}) from {folder}");
                return process;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Debug.LogError($"[Play] Could not start the standalone player: {e.Message}");
                return null;
            }
        }

        // Writes GameSettings.xgs and builds the Start Scene, so the player reads current data.
        private static void PrepareData()
        {
            GameSettingsData? settings = GameSettingsBuilder.Write();
            if (settings is null || ProjectService.Assets is not { } assets)
                return;
            if (settings.StartScene.Length == 0)
            {
                Debug.LogWarning("[Play] No Start Scene (Project Settings > Game); the standalone starts with an empty world");
                return;
            }
            if (assets.PathOf(settings.StartScene) is not { } path || !SceneAsset.IsScene(path))
            {
                Debug.LogWarning($"[Play] The Start Scene {settings.StartScene} is missing (Project Settings > Game)");
                return;
            }
            if (SceneManager.Scenes.FirstOrDefault(s => s.Guid == settings.StartScene) is { IsDirty: true })
                Debug.LogWarning($"[Play] {path} has unsaved changes; the standalone plays the saved version");
            assets.RequestBuild(path);
            assets.BuildAll();
            if (assets.Pipeline.FindFile(settings.StartScene, SceneDataAssets.ProcessedExtension) is null)
                Debug.LogError($"[Play] {path} didn't build; the standalone starts with an empty world");
        }

        private static JsonObject Config(ProjectInfo project, string scripts)
        {
            JsonObject engine = new()
            {
                ["RendererModule"] = DefaultEngineValue("RendererModule", "xgRendererDX12"),
                ["PhysicsModule"] = DefaultEngineValue("PhysicsModule", string.Empty),
                ["AudioModule"] = DefaultEngineValue("AudioModule", string.Empty),
                ["EditorUI"] = false,
                ["EditorMultiViewport"] = false,
                ["Splash"] = false,
                ["DataPath"] = Path.Combine(project.LibraryPath, "Data"),
            };
            JsonObject children = new() { [ProjectService.ProjectModuleId] = scripts };
            foreach ((string id, string file, string parent) in KitService.StandaloneModules())
            {
                if (parent == "game.kernel")
                    children[id] = Path.GetFileName(file);
                else
                    Debug.LogWarning($"[Play] The kit module {id} attaches under {parent}, which a standalone run doesn't have; it is left out");
            }
            JsonObject modules = new()
            {
                ["game.kernel"] = new JsonObject
                {
                    ["path"] = "xgGameKernel.dll",
                    ["group"] = "group.main",
                    ["children"] = children,
                },
            };
            return new JsonObject { ["EngineConfig"] = engine, ["ScriptModules"] = modules };
        }

        // An EngineConfig value of the default gameconfig.json next to xge.exe (fallback without one).
        private static string DefaultEngineValue(string key, string fallback)
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? string.Empty, "gameconfig.json");
                if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?["EngineConfig"]?[key] is JsonNode value)
                    return value.GetValue<string>();
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
            {
            }
            return fallback;
        }

        private static void RemoveOldRuns(string root)
        {
            if (!Directory.Exists(root))
                return;
            foreach (string folder in Directory.EnumerateDirectories(root, FolderPrefix + "*"))
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        private static bool HasExited(Process process)
        {
            try
            {
                return process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }
}
