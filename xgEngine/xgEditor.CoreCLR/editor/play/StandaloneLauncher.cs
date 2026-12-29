// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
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
    // config only names the modules and the data folder. They are the active build profile's.
    public static class StandaloneLauncher
    {
        private const string FolderPrefix = "run-";

        internal const string DebuggerWaitVariable = "XGE_WAIT_FOR_DEBUGGER";
        private const string WaitFileName = "waiting-for-debugger";

        private static readonly List<Process> _running = new();
        private static readonly Dictionary<Process, string> _folders = new();

        // Standalone processes started from this editor that are still running.
        public static int RunningCount
        {
            get
            {
                foreach (Process ended in _running.Where(HasExited).ToList())
                {
                    _running.Remove(ended);
                    _folders.Remove(ended);
                }
                return _running.Count;
            }
        }

        public static bool CanLaunch => ProjectService.Current is { } project && File.Exists(project.ScriptAssemblyPath);

        public static Process? Launch() => Launch(false, out _);

        // With wait, the game holds its scripts back until a debugger is attached; waitFile exists until then.
        internal static Process? Launch(bool wait, out string waitFile)
        {
            waitFile = string.Empty;
            ProjectInfo? project = ProjectService.Current;
            if (project is null || !File.Exists(project.ScriptAssemblyPath))
            {
                Debug.LogWarning("[Play] No script build to run standalone (build the scripts first)");
                return null;
            }
            if (GameSettingsBuilder.Write() is { } settings)
                PlayerData.Prepare(settings);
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
                File.WriteAllLines(Path.Combine(folder, RuntimeKits.ListFile), KitService.AssemblyNames(false));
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
                if (wait)
                {
                    waitFile = Path.Combine(folder, WaitFileName);
                    File.WriteAllText(waitFile, string.Empty);
                    info.Environment[DebuggerWaitVariable] = waitFile;
                }
                Process? process = Process.Start(info);
                if (process is null)
                {
                    Debug.LogError("[Play] Could not start the standalone player");
                    return null;
                }
                _running.Add(process);
                _folders[process] = folder;
                Debug.Log($"[Play] Standalone started (pid {process.Id}) from {folder}");
                return process;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Debug.LogError($"[Play] Could not start the standalone player: {e.Message}");
                return null;
            }
        }

        private static JsonObject Config(ProjectInfo project, string scripts)
        {
            BuildProfile profile = BuildProfiles.For(project).Active.Profile;
            JsonObject engine = new()
            {
                ["RendererModule"] = profile.System == BuildProfile.CurrentSystem ? BuildProfiles.RendererOf(profile) : PlayerData.Renderer,
                ["RenderScale"] = BuildProfiles.RenderScale(profile),
                ["PhysicsModule"] = PlayerData.EngineDefault("PhysicsModule"),
                ["AudioModule"] = PlayerData.EngineDefault("AudioModule"),
                ["NavigationModule"] = PlayerData.EngineDefault("NavigationModule"),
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

        private static void RemoveOldRuns(string root)
        {
            if (!Directory.Exists(root))
                return;
            HashSet<string> inUse = RunningCount > 0 ? new(_folders.Values, StringComparer.OrdinalIgnoreCase) : [];
            foreach (string folder in Directory.EnumerateDirectories(root, FolderPrefix + "*"))
            {
                if (inUse.Contains(folder))
                    continue;
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        internal static bool HasExited(Process process)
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
