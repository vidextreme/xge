// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Puts a built game's folder together: the engine's files, the game's module and data, the built-in assets, the licences
    // and the config. Files of the last build's folder that no build wrote are kept (GameFolder).
    internal static class GamePackager
    {
        // Packs into a folder next to the target and swaps it in at the end, so a failed build leaves the old one. Returns the
        // game's files.
        public static List<BuildFileInfo> Pack(GameBuildPlan plan, GameBuildReport report, Action<GameBuildStep> step, CancellationToken cancel)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Folder));
            string work = folder + ".building";
            GameFolder.Recover(folder);
            if (Directory.Exists(work))
                Directory.Delete(work, true);
            try
            {
                Directory.CreateDirectory(work);
                PackedGame game = new(work);
                step(GameBuildStep.Engine);
                CopyEngine(plan, game, report);
                cancel.ThrowIfCancellationRequested();
                step(GameBuildStep.Textures);
                IReadOnlyDictionary<string, string> textures = GameTextures.Build(plan, report, cancel);
                step(GameBuildStep.Data);
                CopyData(Path.Combine(plan.Project.LibraryPath, "Data"), "data", game, textures, cancel);
                CopyData(Path.Combine(plan.GameRoot, "engine", "data"), "engine/data", game, null, cancel);
                step(GameBuildStep.Settings);
                File.WriteAllBytes(game.Add("data/" + GameSettingsFile.FileName, BuildFileKind.Data), GameSettingsFile.ToBytes(plan.Settings));
                CopyLicenses(plan, game, report);
                JSONFile.Write(game.Add("gameconfig.json", BuildFileKind.Data), Config(plan));
                if (OperatingSystem.IsLinux() && plan.Profile.Shortcut)
                    game.Add(GameShortcut.Write(plan, work, folder), BuildFileKind.Data);
                step(GameBuildStep.Finish);
                GameFolder.WriteList(work);
                game.Add(GameFolder.ListName, BuildFileKind.Data);
                List<BuildFileInfo> files = game.Measure();
                if (Directory.Exists(folder))
                    foreach (string file in GameFolder.KeepOthers(folder, work))
                        report.Warning($"{file} was replaced: the game has a file of its own there now");
                cancel.ThrowIfCancellationRequested();
                if (GameFolder.Swap(work, folder) is { } previous)
                    report.Warning($"The last build couldn't be deleted; it's in {previous}");
                if (OperatingSystem.IsWindows())
                    WindowsGameFile.ShowChanged(GameBuilder.ProgramOf(folder));
                return files;
            }
            finally
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, true);
            }
        }

        // Everything that is loaded goes into bin; the program finds it there (xgGameLauncher, or its search path on Linux).
        private static string Bin(string file) => GameFolder.BinName + "/" + file;

        private static void CopyEngine(GameBuildPlan plan, PackedGame game, GameBuildReport report)
        {
            string suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
            string program = plan.Project.Name + suffix;
            game.Copy(Path.Combine(plan.EngineFolder, GameBuildPlan.ProgramFile), program, BuildFileKind.Engine);
            if (OperatingSystem.IsWindows())
                game.Copy(Path.Combine(plan.EngineFolder, "xgGameMain.dll"), Bin("xgGameMain.dll"), BuildFileKind.Engine);
            if (OperatingSystem.IsWindows())
            {
                WindowsGameFile.SetVersion(game.PathOf(program), plan.Settings.WindowTitle, plan.Settings.Version, plan.Settings.BuildNumber);
                if (LoadIcon(plan, report, out int width, out int height) is { } icon)
                    WindowsGameFile.SetIcon(game.PathOf(program), icon, width, height);
                WindowsGameFile.SetConsole(game.PathOf(program), plan.Profile.Console);
            }
            else if (LoadIcon(plan, report, out int width, out int height) is { } icon &&
                !ImageFile.SavePNG(game.Add(GameShortcut.IconName, BuildFileKind.Data), GameIconImage.Square(icon, width, height, GameIconImage.Largest), GameIconImage.Largest, GameIconImage.Largest))
                throw new IOException($"{GameShortcut.IconName} can't be written");
            List<string> modules = new() { "xgCore", "xgPlatform", "xgGameKernel", "xgScriptNative", "xgImUIKit" };
            if (plan.Physics.Length > 0)
                modules.Add(plan.Physics);
            if (plan.Audio.Length > 0)
                modules.Add(plan.Audio);
            if (plan.Navigation.Length > 0)
                modules.Add(plan.Navigation);
            if (plan.Renderer.Length > 0)
                modules.Add(plan.Renderer);
            foreach (string module in modules)
                game.Copy(Path.Combine(plan.EngineFolder, GameBuildPlan.ModuleFile(module)), Bin(GameBuildPlan.ModuleFile(module)), BuildFileKind.Engine);
            string scripts = GameBuildPlan.ModuleFile(plan.Project.PlayerModuleName);
            game.Copy(Path.Combine(plan.ScriptsFolder, scripts), Bin(scripts), BuildFileKind.Scripts);
            string symbols = OperatingSystem.IsWindows() ? plan.Project.PlayerModuleName + ".pdb" : scripts + ".dbg";
            if (plan.Profile.Development && File.Exists(Path.Combine(plan.ScriptsFolder, symbols)))
                game.Copy(Path.Combine(plan.ScriptsFolder, symbols), Bin(symbols), BuildFileKind.Symbols);
            foreach (string file in plan.KitFiles.Concat(plan.KitModules.Select(m => m.File)).Distinct())
                game.Copy(file, Bin(Path.GetFileName(file)), BuildFileKind.Kits);
            CopyPlatformLibrary(plan, game, report);
            CopyRuntime(plan, game, report);
        }

        // The pixels of the icon's image, or null without one.
        private static byte[]? LoadIcon(GameBuildPlan plan, GameBuildReport report, out int width, out int height)
        {
            width = height = 0;
            if (plan.IconPath is null)
                return null;
            byte[]? pixels = ImageFile.LoadRGBA(plan.IconPath, out width, out height);
            if (pixels is null)
                report.Warning($"The icon {Path.GetFileName(plan.IconPath)} can't be read; the game has the system's default one");
            return pixels;
        }

        // The Visual C++ runtime a Release engine needs, which Windows doesn't come with.
        private static void CopyRuntime(GameBuildPlan plan, PackedGame game, GameBuildReport report)
        {
            if (!OperatingSystem.IsWindows() || !plan.ReleaseEngine)
                return;
            string from = Path.Combine(plan.EngineFolder, "vcruntime");
            string[] files = Directory.Exists(from) ? Directory.GetFiles(from, "*.dll") : Array.Empty<string>();
            if (files.Length == 0)
                report.Warning("The Visual C++ runtime isn't in gameroot/player, so players need to install it. Build xgPlayerEngine again");
            foreach (string file in files)
                game.Copy(file, Bin(Path.GetFileName(file)), BuildFileKind.Libraries);
        }

        // Outside Windows SDL3 can be installed anywhere: the game gets the one this process runs with.
        private static void CopyPlatformLibrary(GameBuildPlan plan, PackedGame game, GameBuildReport report)
        {
            if (OperatingSystem.IsWindows())
            {
                game.Copy(Path.Combine(plan.EngineFolder, "SDL3.dll"), Bin("SDL3.dll"), BuildFileKind.Libraries);
                return;
            }
            const string name = "libSDL3.so.0";
            string? loaded = OperatingSystem.IsLinux()
                ? File.ReadLines("/proc/self/maps").Select(l => l[(l.IndexOf('/') + 1)..]).Where(p => Path.GetFileName(p).StartsWith("libSDL3.so", StringComparison.Ordinal)).Select(p => "/" + p).FirstOrDefault()
                : null;
            if (loaded is null)
                report.Warning("SDL3 wasn't found; the game needs it installed");
            else
                game.Copy(loaded, Bin(name), BuildFileKind.Libraries);
        }

        // Built data without raw import results (.xr*) and the editor's records: manifests, thumbnails and unfinished files.
        // textures replace the project's by GUID; null for the built-in assets.
        private static void CopyData(string from, string to, PackedGame game, IReadOnlyDictionary<string, string>? textures, CancellationToken cancel)
        {
            bool builtIn = textures is null;
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                cancel.ThrowIfCancellationRequested();
                if (Path.GetExtension(file).StartsWith(".xr", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".thumb.png", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".stamp", StringComparison.OrdinalIgnoreCase) || file.EndsWith('~'))
                    continue;
                string name = Path.GetFileNameWithoutExtension(file);
                BuildFileKind kind = builtIn ? BuildFileKind.BuiltIn : file.EndsWith(TextureAssets.ProcessedExtension, StringComparison.OrdinalIgnoreCase) ? BuildFileKind.Textures : BuildFileKind.Data;
                game.Copy(kind == BuildFileKind.Textures && textures!.TryGetValue(name, out string? texture) ? texture : file, $"{to}/{Path.GetRelativePath(from, file)}", kind, !builtIn && AssetMeta.IsValidGuid(name) ? name : string.Empty);
            }
        }

        // The engine's licence texts, and those of the .NET runtime compiled into the game.
        private static void CopyLicenses(GameBuildPlan plan, PackedGame game, GameBuildReport report)
        {
            string from = Path.Combine(plan.GameRoot, "sdk", "licenses");
            if (Directory.Exists(from))
                foreach (string file in Directory.EnumerateFiles(from))
                    game.Copy(file, "licenses/" + Path.GetFileName(file), BuildFileKind.Libraries);
            else
                report.Warning($"The licence texts are missing ({from}); build the engine again");
            string? dotnet = DotnetFolders().FirstOrDefault(d => File.Exists(Path.Combine(d, "LICENSE.txt")));
            foreach ((string source, string name) in new[] { ("LICENSE.txt", "dotnet.txt"), ("ThirdPartyNotices.txt", "dotnet-third-party.txt") })
                if (dotnet is not null && File.Exists(Path.Combine(dotnet, source)))
                    game.Copy(Path.Combine(dotnet, source), "licenses/" + name, BuildFileKind.Libraries);
                else
                    report.Warning($".NET's {source} wasn't found; add it to licenses/ before you share the game");
        }

        // Where .NET can be installed: DOTNET_ROOT, the folder of the running runtime (four levels above
        // <dotnet>/shared/<framework>/<version>/System.Private.CoreLib.dll; on Windows that's the editor's bundled one, without
        // licences) and the folder of the dotnet command that compiles the scripts.
        private static IEnumerable<string> DotnetFolders()
        {
            if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root)
                yield return root;
            if (Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(typeof(object).Assembly.Location)))) is { } running)
                yield return running;
            string command = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                FileInfo file = new(Path.Combine(folder.Trim('"'), command));
                if (file.Exists && Path.GetDirectoryName(file.ResolveLinkTarget(true)?.FullName ?? file.FullName) is { } dotnet)
                    yield return dotnet;
            }
        }

        // Window, start scene, physics settings and quality come from data/GameSettings.xgs.
        private static JsonObject Config(GameBuildPlan plan)
        {
            JsonObject engine = new()
            {
                ["RendererModule"] = plan.Renderer,
                ["SoftwareRendering"] = plan.Profile.SoftwareRendering,
                ["RenderScale"] = plan.RenderScale,
                ["PhysicsModule"] = plan.Physics,
                ["AudioModule"] = plan.Audio,
                ["NavigationModule"] = plan.Navigation,
                ["EditorUI"] = false,
                ["EditorMultiViewport"] = false,
                ["Splash"] = false,
                ["DataPath"] = "data",
            };
            JsonObject children = new() { [ProjectService.ProjectModuleId] = plan.Project.PlayerModuleName + ".dll" };
            foreach ((string id, string file) in plan.KitModules)
                children[id] = Path.GetFileName(file);
            return new JsonObject
            {
                ["EngineConfig"] = engine,
                ["ScriptModules"] = new JsonObject { ["game.kernel"] = new JsonObject { ["path"] = "xgGameKernel.dll", ["group"] = "group.main", ["children"] = children } },
            };
        }
    }
}
