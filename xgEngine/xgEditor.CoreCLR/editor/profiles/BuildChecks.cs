// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Sorted worst first.
    internal enum CheckLevel
    {
        Error,
        Warning,
        Ok,
    }

    // The pages of a profile's settings.
    internal enum ProfilePage
    {
        All,
        Target,
        Content,
        Graphics,
        Textures,
        Scripts,
        Player,
        After,
    }

    // One line of a profile's Checks. An error keeps the game from being built. Page is where the setting is; Fix does
    // something else about it.
    internal sealed record BuildCheck(CheckLevel Level, string Text, ProfilePage? Page = null, string? FixLabel = null, Action? Fix = null);

    // Everything that can keep a profile's game from being built, or that its author should know about.
    internal static class BuildChecks
    {
        private const long StateMilliseconds = 2000;

        // What every profile shares, looked up at most every two seconds.
        private sealed record ProjectState(string Root, long Time, string? ScriptsProblem, HashSet<string> ScriptReferences, string EngineFolder, bool ReleaseEngine, bool OldEngine,
            IReadOnlyList<string> UncompiledShaders);

        private static readonly Dictionary<string, (DateTime Time, bool Uncompiled)> _shaders = new();
        private static ProjectState? _state;

        private static string EngineCommand => OperatingSystem.IsWindows() ? "the project xgPlayerEngine in XGE.slnx" : "cmake --build build --target xge_player_engine";

        public static string GameRoot => Path.GetFullPath(Path.Combine(BinFolder, ".."));
        private static string BinFolder => Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? AppContext.BaseDirectory;

        // The engine files a game gets, and whether they are the Release ones made for games.
        public static (string Folder, bool Release) Engine(ProjectInfo project)
        {
            ProjectState state = State(project);
            return (state.EngineFolder, state.ReleaseEngine);
        }

        // Looks everything up again.
        public static void Forget() => _state = null;

        public static List<BuildCheck> Run(ProjectInfo project, BuildProfile profile, string folder)
        {
            List<BuildCheck> checks = new();
            void Add(CheckLevel level, string text, ProfilePage? page = null, string? fixLabel = null, Action? fix = null) => checks.Add(new BuildCheck(level, text, page, fixLabel, fix));

            ProjectState state = State(project);
            if (profile.System != BuildProfile.CurrentSystem)
                Add(CheckLevel.Error, $"{BuildProfile.SystemName(profile.System)} games can only be built on {BuildProfile.SystemName(profile.System)}. This computer runs {BuildProfile.SystemName(BuildProfile.CurrentSystem)}", ProfilePage.Target);

            string scene = profile.OwnText(BuildProfile.StartSceneKey) ?? GameSettingsPage.Load(project.Root).StartScene;
            string? scenePath = scene.Length > 0 ? ProjectService.Assets?.PathOf(scene) : null;
            if (scene.Length == 0)
                Add(CheckLevel.Error, "No Start Scene. Choose one here, or for the whole project in Project Settings > Game", ProfilePage.Content);
            else if (scenePath is null || !SceneAsset.IsScene(scenePath))
                Add(CheckLevel.Error, "The Start Scene is missing", ProfilePage.Content);
            else
                Add(CheckLevel.Ok, $"Start Scene: {AssetNames.DisplayName(scenePath)}");

            if (state.ScriptsProblem is { } scripts)
                Add(CheckLevel.Error, scripts, null, "Console", () => xg.imui.Panel.Open<ConsolePanel>().Focus());
            else
                Add(CheckLevel.Ok, "The scripts compile");

            string renderer = BuildProfiles.RendererOf(profile);
            if (renderer.Length == 0)
                Add(CheckLevel.Warning, "The editor runs without a renderer, so with Automatic the game has none: it runs, but its window stays empty", ProfilePage.Graphics);
            else if (profile.System == BuildProfile.CurrentSystem && !File.Exists(Path.Combine(state.EngineFolder, GameBuildPlan.ModuleFile(renderer))))
                Add(CheckLevel.Error, $"The engine files for games ({state.EngineFolder}) don't include the renderer {renderer}. Build {EngineCommand}", ProfilePage.Graphics);
            else if (state.UncompiledShaders.Count > 0)
                Add(CheckLevel.Error, $"{state.UncompiledShaders.Count} shader(s) have no compiled code, for example {state.UncompiledShaders[0]}. Install the shader compiler (docs/xge-build-linux.md), then open the project again");
            else
                Add(CheckLevel.Ok, "The shaders are compiled");

            if (!profile.SoftwareRendering)
                Add(CheckLevel.Warning, "The game won't start on computers without a graphics card", ProfilePage.Graphics);
            else if (profile is { System: BuildSystem.Windows, RendererModule: "xgRendererVulkan" })
                Add(CheckLevel.Warning, "Windows has no CPU driver for Vulkan, so without a graphics card the game needs one installed. DX12 has its own", ProfilePage.Graphics);
            if (profile.Compression == ProfileCompression.Uncompressed)
                Add(CheckLevel.Warning, "Textures are uncompressed: the game gets larger and needs more graphics memory", ProfilePage.Textures);

            if (!state.ReleaseEngine)
                Add(CheckLevel.Warning, $"There is no Release engine in gameroot/player; the game gets the editor's engine files, which may not run on other computers. Build {EngineCommand}");
            else if (state.OldEngine)
                Add(CheckLevel.Warning, $"The Release engine in gameroot/player is older than the editor's. Build {EngineCommand}");

            Kits(checks, profile, state);

            if (profile.Version.Trim().Length == 0)
                Add(CheckLevel.Error, "No version", ProfilePage.Player);
            if (profile.BuildNumber < 1)
                Add(CheckLevel.Error, "No build number", ProfilePage.Player);
            else if (profile.BuildNumber > ushort.MaxValue && profile.System == BuildSystem.Windows)
                Add(CheckLevel.Error, $"Windows allows build numbers up to {ushort.MaxValue}", ProfilePage.Player);

            if (GameIcon.Problem(profile.OwnText(BuildProfile.IconKey) ?? GameSettingsPage.Load(project.Root).Icon) is { } icon)
                Add(CheckLevel.Warning, icon, ProfilePage.Player, "Icon");

            if (FolderProblem(project, folder) is { } problem)
                Add(CheckLevel.Error, problem, ProfilePage.Target);
            else
                Add(CheckLevel.Ok, $"Folder: {folder}");
            if (BuildProfiles.For(project) is var store && store.Entries.FirstOrDefault(e => e.Profile.Guid != profile.Guid && SameFolder(project, store.FolderOf(e), folder)) is { } other)
                Add(CheckLevel.Warning, $"{other.Profile.Name} builds into the same folder, so each build replaces the other's", ProfilePage.Target);
            return checks.OrderBy(c => c.Level).ToList();
        }

        private static void Kits(List<BuildCheck> checks, BuildProfile profile, ProjectState state)
        {
            void Add(CheckLevel level, string text) => checks.Add(new BuildCheck(level, text, ProfilePage.Scripts));
            IReadOnlyList<string> excluded = profile.ExcludedKits;
            bool IsExcluded(Kit kit) => excluded.Contains(kit.Id, StringComparer.OrdinalIgnoreCase);
            foreach (Kit kit in KitService.GameKits.Where(IsExcluded))
            {
                if (KitService.KitsUsing(kit).FirstOrDefault(k => !IsExcluded(k)) is { } user)
                    Add(CheckLevel.Error, $"The kit {user.Name} needs {kit.Name}, which this profile leaves out");
                if (kit.Assemblies.Any(a => state.ScriptReferences.Contains(a.Assembly.Name)))
                    Add(CheckLevel.Warning, $"The scripts use the kit {kit.Name}, which this profile leaves out. They won't compile unless #if keeps that code out too");
            }
            foreach (string kit in KitService.ManagedModuleKits(excluded))
                Add(CheckLevel.Warning, $"The kit {kit} is a C# script module, which a built game can't load; it is left out");
            foreach ((string id, string _, string parent) in KitService.StandaloneModules(excluded).Where(m => m.Parent != "game.kernel"))
                Add(CheckLevel.Warning, $"The kit module {id} attaches under {parent}, which a game doesn't have; it is left out");
        }

        // The build replaces the folder's game, so it has to be new, empty or an earlier build.
        private static string? FolderProblem(ProjectInfo project, string folder)
        {
            if (folder.Trim().Length == 0)
                return "No folder to build into";
            try
            {
                string full = Slashed(Path.GetFullPath(folder, project.Root));
                string root = Slashed(project.Root);
                if (root.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                    return $"{folder} contains the project; choose another folder";
                if (full.StartsWith(Path.Combine(root, "Assets") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return $"{folder} is in the project's Assets; choose another folder";
                if (File.Exists(folder))
                    return $"{folder} is a file";
                if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any() && !GameFolder.IsBuilt(full))
                    return $"{folder} has other files in it; choose a new or empty folder";
                return null;
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return $"{folder}: {e.Message}";
            }
        }

        private static bool SameFolder(ProjectInfo project, string a, string b)
        {
            try
            {
                return string.Equals(Slashed(Path.GetFullPath(a, project.Root)), Slashed(Path.GetFullPath(b, project.Root)), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
            {
                return false;
            }
        }

        private static string Slashed(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;

        // ------------------------------------------------------------
        // The project
        // ------------------------------------------------------------

        private static ProjectState State(ProjectInfo project)
        {
            if (_state is { } state && state.Root == project.Root && Environment.TickCount64 - state.Time < StateMilliseconds)
                return state;
            string bin = BinFolder;
            string engine = Path.Combine(GameRoot, "player");
            string stamp = Path.Combine(engine, "engine.stamp");
            string core = GameBuildPlan.ModuleFile("xgCore");
            bool release = File.Exists(stamp) && File.Exists(Path.Combine(engine, core)) && File.Exists(Path.Combine(engine, GameBuildPlan.ProgramFile));
            string? scripts = ProjectService.IsBuilding ? "The scripts are being built"
                : !File.Exists(project.ScriptAssemblyPath) || ProjectService.ScriptsStaleReason(project) is not null
                    ? "There is no build of the current scripts; fix the errors in the Console, or build them (Assets > Build Scripts)" : null;
            return _state = new ProjectState(project.Root, Environment.TickCount64, scripts, ReferencesOf(project.ScriptAssemblyPath), release ? engine : bin, release,
                release && File.GetLastWriteTimeUtc(stamp) < File.GetLastWriteTimeUtc(Path.Combine(bin, core)),
                UncompiledShaders(Path.Combine(project.LibraryPath, "Data"), Path.Combine(GameRoot, "engine", "data")));
        }

        // The names of the assemblies an assembly uses.
        private static HashSet<string> ReferencesOf(string path)
        {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using PEReader reader = new(stream);
                MetadataReader metadata = reader.GetMetadataReader();
                foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
                    names.Add(metadata.GetString(metadata.GetAssemblyReference(handle).Name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
            {
            }
            return names;
        }

        private static List<string> UncompiledShaders(params string[] dataFolders)
        {
            List<string> uncompiled = new();
            foreach (FileInfo file in dataFolders.Where(Directory.Exists).SelectMany(d => new DirectoryInfo(d).EnumerateFiles("*" + ShaderAssets.ProcessedExtension + ".json", SearchOption.AllDirectories)))
            {
                if (!_shaders.TryGetValue(file.FullName, out var known) || known.Time != file.LastWriteTimeUtc)
                    _shaders[file.FullName] = known = (file.LastWriteTimeUtc, JSONFile.ReadShared(file.FullName).Contains(ShaderAssets.UncompiledTag, StringComparison.Ordinal));
                if (known.Uncompiled)
                    uncompiled.Add(SourceOf(file.FullName));
            }
            return uncompiled;
        }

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
