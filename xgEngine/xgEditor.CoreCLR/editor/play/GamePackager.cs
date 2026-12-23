// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Puts a built game's folder together: the engine's files, the game's module and data, the built-in assets, the licences
    // and the config.
    internal static class GamePackager
    {
        // Packs into a folder next to the target and swaps it in at the end, so a failed build leaves the old one.
        public static void Pack(GameBuildPlan plan, GameBuildReport report, CancellationToken cancel)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.Folder));
            string work = folder + ".building";
            if (Directory.Exists(work))
                Directory.Delete(work, true);
            try
            {
                Directory.CreateDirectory(work);
                CopyEngine(plan, work, report);
                cancel.ThrowIfCancellationRequested();
                CopyData(Path.Combine(plan.Project.LibraryPath, "Data"), Path.Combine(work, "data"), cancel);
                CopyData(Path.Combine(plan.GameRoot, "engine", "data"), Path.Combine(work, "engine", "data"), cancel);
                CopyLicenses(plan, work, report);
                JSONFile.Write(Path.Combine(work, "gameconfig.json"), Config(plan));
                if (OperatingSystem.IsLinux())
                    GameShortcut.Write(plan.Project, work, folder);
                cancel.ThrowIfCancellationRequested();
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
                Directory.Move(work, folder);
            }
            finally
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, true);
            }
        }

        private static void CopyEngine(GameBuildPlan plan, string work, GameBuildReport report)
        {
            string suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
            File.Copy(Path.Combine(plan.EngineFolder, "xge" + suffix), Path.Combine(work, plan.Project.Name + suffix));
            List<string> modules = new() { "xgCore", "xgPlatform", "xgGameKernel", "xgScriptNative", "xgImUIKit" };
            if (plan.Physics.Length > 0)
                modules.Add(plan.Physics);
            if (plan.Audio.Length > 0)
                modules.Add(plan.Audio);
            if (plan.Renderer.Length > 0)
                modules.Add(plan.Renderer);
            foreach (string module in modules)
                File.Copy(Path.Combine(plan.EngineFolder, GameBuildPlan.ModuleFile(module)), Path.Combine(work, GameBuildPlan.ModuleFile(module)));
            string scripts = GameBuildPlan.ModuleFile(plan.Project.PlayerModuleName);
            File.Copy(Path.Combine(plan.Project.PlayerBuildPath, scripts), Path.Combine(work, scripts));
            foreach (string file in plan.KitFiles.Concat(plan.KitModules.Select(m => m.File)).Distinct())
                File.Copy(file, Path.Combine(work, Path.GetFileName(file)), true);
            CopyPlatformLibrary(plan, work, report);
        }

        // Outside Windows SDL3 can be installed anywhere: the game gets the one this process runs with.
        private static void CopyPlatformLibrary(GameBuildPlan plan, string work, GameBuildReport report)
        {
            if (OperatingSystem.IsWindows())
            {
                File.Copy(Path.Combine(plan.EngineFolder, "SDL3.dll"), Path.Combine(work, "SDL3.dll"));
                return;
            }
            const string name = "libSDL3.so.0";
            string? loaded = OperatingSystem.IsLinux()
                ? File.ReadLines("/proc/self/maps").Select(l => l[(l.IndexOf('/') + 1)..]).Where(p => Path.GetFileName(p).StartsWith("libSDL3.so", StringComparison.Ordinal)).Select(p => "/" + p).FirstOrDefault()
                : null;
            if (loaded is null)
                report.Warning("SDL3 wasn't found; the game needs it installed");
            else
                File.Copy(loaded, Path.Combine(work, name));
        }

        // Built data without raw import results (.xr*) and the editor's records: manifests, thumbnails and unfinished files.
        private static void CopyData(string from, string to, CancellationToken cancel)
        {
            foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                cancel.ThrowIfCancellationRequested();
                if (Path.GetExtension(file).StartsWith(".xr", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".thumb.png", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".stamp", StringComparison.OrdinalIgnoreCase) || file.EndsWith('~'))
                    continue;
                string target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        // The engine's licence texts, and those of the .NET runtime compiled into the game. They're in the dotnet folder, four
        // levels above <dotnet>/shared/<framework>/<version>/System.Private.CoreLib.dll.
        private static void CopyLicenses(GameBuildPlan plan, string work, GameBuildReport report)
        {
            string to = Path.Combine(work, "licenses");
            string from = Path.Combine(plan.GameRoot, "sdk", "licenses");
            Directory.CreateDirectory(to);
            if (Directory.Exists(from))
                foreach (string file in Directory.EnumerateFiles(from))
                    File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            else
                report.Warning($"The licence texts are missing ({from}); build the engine again");
            string? dotnet = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(typeof(object).Assembly.Location))));
            foreach ((string source, string name) in new[] { ("LICENSE.txt", "dotnet.txt"), ("ThirdPartyNotices.txt", "dotnet-third-party.txt") })
                if (dotnet is not null && File.Exists(Path.Combine(dotnet, source)))
                    File.Copy(Path.Combine(dotnet, source), Path.Combine(to, name));
                else
                    report.Warning($".NET's {source} wasn't found; add it to {Path.GetFileName(to)}/ before you share the game");
        }

        // Window, start scene, physics settings and quality come from data/GameSettings.xgs.
        private static JsonObject Config(GameBuildPlan plan)
        {
            JsonObject engine = new()
            {
                ["RendererModule"] = plan.Renderer,
                ["RenderScale"] = plan.RenderScale,
                ["PhysicsModule"] = plan.Physics,
                ["AudioModule"] = plan.Audio,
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
