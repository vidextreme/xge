// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.Loader;
using xg;
using xg.editor;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // One assembly of a kit: a folder kit's .xgk, or a DLL of a DLL kit.
    public sealed class KitAssemblyInfo
    {
        public required KitAssembly Assembly { get; init; }
        // Folder kits: the .xgk file. DLL kits: the DLL in the kit's store folder.
        public required string File { get; init; }
        // Folder kits: the include folder. DLL kits: where its assets are extracted.
        public required string IncludeFull { get; init; }
        // Project-relative ("Kits/Weather/Runtime").
        public required string IncludeRel { get; init; }
        public KitDllInfo? Dll { get; init; }
        // The built or imported DLL: Library/Kits/<kit>/<name>.dll.
        public required string Output { get; init; }
        public bool Native => Dll is { Managed: false };
        public bool ScriptModule => Dll?.ScriptModule ?? false;
    }

    // Active (loaded), Paused (disabled), Error (can't load or its build failed), Future (Git kits, not supported yet).
    public enum KitState { Active, Paused, Error, Future }

    // A kit as the editor sees it: its registry entry, manifest and assemblies, plus problems found while reading them.
    public sealed class Kit
    {
        public required KitEntry Entry { get; init; }
        public required KitInfo Manifest { get; init; }
        public List<KitAssemblyInfo> Assemblies { get; } = new();
        public List<string> Warnings { get; } = new();
        public string? Error { get; set; }
        // Its files clash by GUID with an earlier kit, so it isn't activated.
        public string? Blocked { get; set; }

        // The user's own kit (their settings folder), not one of the project's.
        public bool User { get; init; }
        // User kits: switched off in this project.
        public bool OffHere { get; set; }

        public string Id => Entry.Id;
        public string Name => Manifest.Name.Length > 0 ? Manifest.Name : Entry.Id;
        public string Version => Manifest.Version.Length > 0 ? Manifest.Version : Entry.Version;
        public bool IsFolder => Entry.Type == KitType.Folder;
        public bool IsDll => Entry.Type == KitType.Dll;
        public bool Enabled => User ? !OffHere : Entry.Enabled;
        public bool Active => Enabled && Error is null && Blocked is null;
        public bool IsGit => Entry.Type == KitType.Git;
        public bool IsScriptModule => IsDll && (Entry.ScriptModule is not null || Assemblies.Any(a => a.ScriptModule));
        public KitPlatform Platform => Assemblies.Count > 0 ? KitRules.PlatformOf(Assemblies.Select(a => a.Assembly.Platform)) : Manifest.Platform;
        public KitState State => IsGit ? KitState.Future : !Enabled ? KitState.Paused
            : Error is not null || Blocked is not null || KitService.BuildErrorsOf(this).Count > 0 ? KitState.Error : KitState.Active;
        public string StateText => State switch
        {
            KitState.Paused => User ? $"Off in {ProjectService.Current?.Name}" : "Paused",
            KitState.Future => "Not supported yet",
            KitState.Error => Error ?? (Blocked is not null ? "Not activated" : "Build error"),
            _ => "Active",
        };
        public string TypeLabel => Entry.Type switch { KitType.Dll => "DLL", KitType.Git => "Git", _ => "Folder" };
        // Root in the index ("Kits/Weather").
        public required string RelRoot { get; init; }
        // Where the root's files are: the kit folder (anywhere on disk), or Library/DataKits/<id>/src for DLL kits.
        public required string RootFull { get; init; }
        // DLL kits: the imported files (Library/Kits/<id>/).
        public string StoreFull { get; init; } = string.Empty;
    }

    // A file of a kit: kit-relative path, file, GUID and hash.
    public sealed record KitAssetEntry(string Path, string Full, string Guid, string? Hash);

    // The open project's kits (ProjectSettings/Kits.json) and the user's own (UserRegistryPath, in every project): resolves them, gives the asset index their roots, writes the
    // kit projects the script build compiles, loads their assemblies and script modules, extracts DLL kits' assets and
    // copies kit files into Assets.
    public static class KitService
    {
        private const string ProjectsName = "_Projects";
        private const string ExportName = "_Export";

        private static ProjectInfo? _project;
        private static KitRegistry _registry = new();
        private static KitRegistry _userRegistry = new();
        private static KitSwitches _switches = new();
        private static readonly List<Kit> _kits = new();
        private static readonly Dictionary<string, LoadedScriptModule?> _managedModules = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _nativeModules = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (long Stamp, List<KitAssetEntry> Files)> _files = new(StringComparer.OrdinalIgnoreCase);
        private static (int Version, int Assets, List<KitConflict> List) _conflicts = (-1, -1, new());
        private static (int Version, int Assets, Dictionary<string, string> KitToAssets, Dictionary<string, string> AssetsToKit) _overrides = (-1, -1, new(), new());
        private static volatile BuildRecord? _build;
        private static int _version;
        private static int _buildCount;
        private static int _batch;
        private static bool _batchChanged;
        private static bool _batchRebuild;

        private sealed record BuildRecord(IReadOnlyList<(string File, string Message)> Errors, bool Succeeded, double Seconds, DateTime Time);

        public static IReadOnlyList<Kit> Kits => _kits;
        public static string? RegistryError { get; private set; }
        // Changes whenever the kit list or a kit changes.
        public static int Version => _version + Volatile.Read(ref _buildCount);
        public static bool IsOpen => _project is not null;
        public static string RegistryPath => Path.Combine(_project?.Root ?? string.Empty, "ProjectSettings", KitRegistry.FileName);
        public static string UserRegistryPath => Path.Combine(SettingsPageContext.GlobalFolder, KitRegistry.FileName);
        private static string SwitchesPath => Path.Combine(_project?.Root ?? string.Empty, "UserSettings", KitRegistry.FileName);
        private static string EditorFolder => Path.GetDirectoryName(Environment.ProcessPath) ?? Environment.CurrentDirectory;
        // Copies of the user's DLL kits, for every project.
        private static string UserStorePath(string id) => Path.Combine(Path.GetDirectoryName(SettingsPageContext.GlobalFolder)!, "Kits", id);
        public static string LibraryKits => Path.Combine(_project?.LibraryPath ?? string.Empty, "Kits");
        public static string ProjectsFolder => Path.Combine(LibraryKits, ProjectsName);
        public static string OutputFolder(string kitId) => Path.Combine(LibraryKits, kitId);

        public static Kit? Find(string id) => _kits.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));

        // Before the asset database is created, so the first scan already has the kits.
        public static void Open(ProjectInfo project)
        {
            _project = project;
            AssetIndex.RootProvider = Roots;
            AssetScope.Resolver = ResolveEditorOnly;
            ScriptLoadContext.Probe = LocateAssembly;
            Load();
            foreach (Kit kit in _kits.Where(k => k.IsDll && k.Enabled))
                Extract(kit, false);
            CopyNativeFiles();
            if (_kits.Count > 0)
                Debug.Log($"[Kits] {_kits.Count} kit(s): {string.Join(", ", _kits.Select(k => k.Id + (k.Active ? string.Empty : " (inactive)")))}");
        }

        public static void Load()
        {
            _kits.Clear();
            _files.Clear();
            RegistryError = null;
            if (_project is null)
                return;
            try
            {
                _registry = KitRegistry.Read(RegistryPath);
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                RegistryError = $"Can't read {KitRegistry.FileName}: {e.Message}";
                Debug.LogError($"[Kits] {RegistryError}");
                _registry = new KitRegistry();
            }
            bool dropped = false;
            foreach (KitEntry entry in _registry.Kits)
            {
                foreach (string path in entry.Copies.Where(c => !AssetExists(c.Value.Target)).Select(c => c.Key).ToList())
                {
                    entry.Copies.Remove(path);
                    dropped = true;
                    Debug.Log($"[Kits] The copy of {entry.Id}/{path} was deleted; the kit file is used again");
                }
                _kits.Add(Resolve(entry, false));
            }
            LoadUserKits();
            if (dropped)
                Save();
            FindBlocked();
            _version++;
        }

        private static void LoadUserKits()
        {
            try
            {
                _userRegistry = KitRegistry.Read(UserRegistryPath);
                _switches = KitSwitches.Read(SwitchesPath);
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Kits] Can't read your own kits: {e.Message}");
                _userRegistry = new KitRegistry();
                return;
            }
            foreach (KitEntry entry in _userRegistry.Kits)
            {
                if (_registry.Find(entry.Id) is not null)
                {
                    Debug.Log($"[Kits] The project has its own {entry.Id}, so yours isn't used here");
                    continue;
                }
                Kit kit = Resolve(entry, true);
                if (kit.Error is null)
                    kit.Error = KitRules.ValidateUserKit(kit.Assemblies.Select(a => a.Assembly.Platform));
                _kits.Add(kit);
            }
        }

        // Changes the user's list as it is on disk now, because another editor may have changed it.
        private static string? EditUserKits(Action<KitRegistry> change)
        {
            try
            {
                KitRegistry fresh = KitRegistry.Read(UserRegistryPath);
                change(fresh);
                fresh.Write(UserRegistryPath);
                _userRegistry = fresh;
                return null;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Kits] Can't change {UserRegistryPath}: {e.Message}");
                return e.Message;
            }
        }

        private static void Save(Kit kit)
        {
            if (!kit.User)
            {
                Save();
                return;
            }
            EditUserKits(registry =>
            {
                int index = registry.Kits.FindIndex(k => string.Equals(k.Id, kit.Id, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                    registry.Kits[index] = kit.Entry;
            });
        }

        private static void SaveSwitch(string id, bool on)
        {
            try
            {
                KitSwitches fresh = KitSwitches.Read(SwitchesPath);
                fresh.Set(id, on);
                if (fresh.Off.Count > 0 || File.Exists(SwitchesPath))
                    fresh.Write(SwitchesPath);
                _switches = fresh;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Kits] Can't change {SwitchesPath}: {e.Message}");
            }
        }

        private static Kit Resolve(KitEntry entry, bool user)
        {
            ProjectInfo project = _project!;
            if (entry.Type == KitType.Folder)
            {
                string full = FullPathOf(entry.Source);
                string rel = AssetIndex.KitsFolder + "/" + entry.Id;
                if (!Directory.Exists(full))
                    return new Kit { User = user, OffHere = user && _switches.IsOff(entry.Id), Entry = entry, Manifest = new KitInfo { Name = entry.Id }, RelRoot = rel, RootFull = full, Error = $"The kit folder {full} is missing" };
                List<string> files = FindAssemblyFiles(full);
                List<(string, KitAssembly)> read = new();
                List<string> problems = new();
                foreach (string xgk in files)
                {
                    try
                    {
                        read.Add((Path.GetRelativePath(full, xgk).Replace('\\', '/'), KitAssembly.Read(xgk)));
                    }
                    catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
                    {
                        problems.Add($"Can't read {Path.GetFileName(xgk)}: {e.Message}");
                    }
                }
                Kit kit = new() { User = user, OffHere = user && _switches.IsOff(entry.Id), Entry = entry, Manifest = KitInfo.From(entry.Id, read), RelRoot = rel, RootFull = full };
                kit.Warnings.AddRange(problems);
                if (files.Count == 0)
                    kit.Error = $"No {KitAssembly.Extension} files in {full}";
                foreach ((string relFile, KitAssembly assembly) in read)
                {
                    string xgk = Path.Combine(full, relFile.Replace('/', Path.DirectorySeparatorChar));
                    string include = KitRules.NormalizeFolder(Path.GetDirectoryName(relFile) ?? string.Empty);
                    assembly.IncludeFolder = include;
                    kit.Assemblies.Add(new KitAssemblyInfo
                    {
                        Assembly = assembly,
                        File = xgk,
                        IncludeFull = Path.GetDirectoryName(xgk)!,
                        IncludeRel = include.Length > 0 ? rel + "/" + include : rel,
                        Output = Path.Combine(OutputFolder(entry.Id), assembly.Name + ".dll"),
                    });
                }
                foreach (string problem in KitRules.ValidateAssemblies(kit.Assemblies.Select(a => a.Assembly).ToList()))
                    kit.Warnings.Add(problem);
                return kit;
            }

            if (entry.Type == KitType.Dll)
            {
                string store = !user ? StorePath(entry.Id) : entry.InPlace == true ? Path.GetDirectoryName(KitSource.Resolve(entry.Source, EditorFolder))! : UserStorePath(entry.Id);
                Kit kit = new()
                {
                    User = user,
                    OffHere = user && _switches.IsOff(entry.Id),
                    Entry = entry,
                    Manifest = new KitInfo { Name = entry.Id, Version = entry.Version, Platform = entry.Platform },
                    RelRoot = AssetIndex.KitsFolder + "/" + entry.Id,
                    RootFull = Path.Combine(project.LibraryPath, "DataKits", entry.Id, "src"),
                    StoreFull = store,
                };
                KitInfo? manifest = null;
                foreach (KitFile file in entry.Files)
                {
                    string path = Path.Combine(store, file.Name);
                    if (!File.Exists(path))
                    {
                        kit.Error = user ? $"{path.Replace('\\', '/')} is missing" : $"Library/Kits/{entry.Id}/{file.Name} is missing; import the DLL again";
                        continue;
                    }
                    KitDllInfo info = KitDetect.Inspect(path);
                    if (info.Error is not null)
                    {
                        kit.Error = $"{file.Name}: {info.Error}";
                        continue;
                    }
                    string hash = KitGuids.HashFile(path) ?? string.Empty;
                    if (file.Hash.Length > 0 && !string.Equals(file.Hash, hash, StringComparison.OrdinalIgnoreCase))
                        kit.Warnings.Add($"{file.Name} differs from the one recorded in {KitRegistry.FileName} (another version?)");
                    manifest ??= info.Manifest;
                    if (info.Warning is not null)
                        kit.Warnings.Add(info.Warning);
                    if (file.Platform == KitPlatform.Runtime && info.Managed && KitDetect.PlatformFromReferences(info.References) == KitPlatform.Editor)
                        kit.Warnings.Add($"{file.Name} is marked Runtime but references the editor API; it can't run in a player");
                    string asmName = info.AssemblyName.Length > 0 ? info.AssemblyName : Path.GetFileNameWithoutExtension(file.Name);
                    kit.Assemblies.Add(new KitAssemblyInfo
                    {
                        Assembly = new KitAssembly { Name = asmName, Platform = file.Platform, IncludeFolder = asmName, EmbedAssets = info.Assets is not null },
                        File = path,
                        IncludeFull = Path.Combine(kit.RootFull, asmName),
                        IncludeRel = kit.RelRoot + "/" + asmName,
                        Dll = info,
                        Output = path,
                    });
                }
                if (manifest is not null)
                {
                    kit.Manifest.Version = manifest.Version.Length > 0 ? manifest.Version : entry.Version;
                    kit.Manifest.Description = manifest.Description;
                }
                return kit;
            }

            return new Kit
            {
                User = user,
                OffHere = user && _switches.IsOff(entry.Id),
                Entry = entry,
                Manifest = new KitInfo { Name = entry.Id, Version = entry.Version },
                RelRoot = AssetIndex.KitsFolder + "/" + entry.Id,
                RootFull = Path.Combine(project.LibraryPath, "KitSources", entry.Id),
                Error = "Git kits aren't supported yet",
            };
        }

        // A registry source as a full path: absolute, or relative to the project.
        public static string FullPathOf(string source) =>
            Path.GetFullPath(Path.IsPathRooted(source) ? source : Path.Combine(_project?.Root ?? string.Empty, source.Replace('/', Path.DirectorySeparatorChar)));

        // How a folder is stored as a registry source: relative to the project on the same drive, otherwise absolute.
        public static string SourceFor(string full)
        {
            full = Path.GetFullPath(full);
            string root = Path.GetFullPath(_project?.Root ?? string.Empty);
            string source = string.Equals(Path.GetPathRoot(full), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(root, full) : full;
            return source.Replace('\\', '/');
        }

        // The .xgk files under a kit folder, skipping bin, obj and hidden folders.
        public static List<string> FindAssemblyFiles(string folder)
        {
            List<string> found = new();
            if (!Directory.Exists(folder))
                return found;
            found.AddRange(Directory.EnumerateFiles(folder, "*" + KitAssembly.Extension));
            foreach (string child in Directory.EnumerateDirectories(folder))
            {
                string name = Path.GetFileName(child);
                if (name is "bin" or "obj" || name.StartsWith('.'))
                    continue;
                found.AddRange(FindAssemblyFiles(child));
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        // Whether path is the project folder or inside it.
        public static bool IsInsideProject(string path)
        {
            if (_project is null)
                return false;
            string root = Path.GetFullPath(_project.Root).TrimEnd(Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        // The folders of the enabled folder kits, for the script watcher.
        public static IReadOnlyList<string> KitFolders() =>
            _kits.Where(k => k.IsFolder && k.Enabled && Directory.Exists(k.RootFull)).Select(k => k.RootFull).ToList();

        public static string StorePath(string id) => OutputFolder(id);

        private static string? LocateAssembly(string name)
        {
            foreach (Kit kit in _kits.Where(k => k.Active))
                foreach (KitAssemblyInfo assembly in kit.Assemblies)
                    if (!assembly.Native && string.Equals(assembly.Assembly.Name, name, StringComparison.OrdinalIgnoreCase))
                        return assembly.Output;
            return null;
        }

        private static void FindBlocked()
        {
            Dictionary<string, (string Kit, string Path)> seen = new(StringComparer.OrdinalIgnoreCase);
            foreach (Kit kit in _kits.Where(k => k.Enabled && k.Error is null))
            {
                foreach (KitAssetEntry file in FilesOf(kit))
                {
                    if (seen.TryGetValue(file.Guid, out var first) && !string.Equals(first.Kit, kit.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        kit.Blocked = $"{file.Path} has the GUID of {first.Kit}/{first.Path}";
                        Debug.LogError($"[Kits] {kit.Id} isn't activated: {kit.Blocked}");
                        break;
                    }
                    seen[file.Guid] = (kit.Id, file.Path);
                }
            }
        }

        private static void Save()
        {
            if (_project is null || RegistryError is not null)
                return;
            _registry.Write(RegistryPath);
        }

        // ------------------------------------------------------------
        // Asset index and the editor-only rule
        // ------------------------------------------------------------

        private static IReadOnlyList<AssetRoot> Roots() => _kits.Where(k => k.Active && !k.User)
            .Select(k => new AssetRoot(k.RelRoot, k.RootFull, k.Id, k.IsDll, path => OverriddenBy(k, path))).ToList();

        public static Kit? KitOf(string relPath)
        {
            string path = AssetIndex.Normalize(relPath);
            return _kits.Where(k => k.Active && (path.Equals(k.RelRoot, StringComparison.OrdinalIgnoreCase) || path.StartsWith(k.RelRoot + "/", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(k => k.RelRoot.Length).FirstOrDefault();
        }

        public static KitAssemblyInfo? AssemblyOf(Kit kit, string relPath)
        {
            string path = AssetIndex.Normalize(relPath);
            return kit.Assemblies.Where(a => path.Equals(a.IncludeRel, StringComparison.OrdinalIgnoreCase) || path.StartsWith(a.IncludeRel + "/", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.IncludeRel.Length).FirstOrDefault();
        }

        private static bool? ResolveEditorOnly(string path)
        {
            if (!path.StartsWith(AssetIndex.KitsFolder + "/", StringComparison.OrdinalIgnoreCase) || KitOf(path) is not Kit kit)
                return null;
            if (AssemblyOf(kit, path) is KitAssemblyInfo assembly)
                return assembly.Assembly.IsEditor ? true : null;
            return kit.Platform == KitPlatform.Editor ? true : null;
        }

        // The kit's files on disk (not the copies in Assets), with their GUIDs: from their metas, else derived. None for
        // a user kit: the project's assets must not refer to something only one person has.
        public static IReadOnlyList<KitAssetEntry> FilesOf(Kit kit)
        {
            if (kit.User || !Directory.Exists(kit.RootFull))
                return Array.Empty<KitAssetEntry>();
            long stamp = Directory.GetLastWriteTimeUtc(kit.RootFull).Ticks;
            foreach (string dir in Directory.EnumerateDirectories(kit.RootFull, "*", SearchOption.AllDirectories))
                stamp = Math.Max(stamp, Directory.GetLastWriteTimeUtc(dir).Ticks);
            if (_files.TryGetValue(kit.Id, out var cached) && cached.Stamp == stamp)
                return cached.Files;
            List<KitAssetEntry> files = new();
            foreach (string full in Directory.EnumerateFiles(kit.RootFull, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(kit.RootFull, full).Replace('\\', '/');
                string name = Path.GetFileName(full);
                if (AssetMeta.IsMetaPath(name) || name.StartsWith('.') || name.EndsWith('~') || rel.Split('/').Any(p => p is "obj" or "bin" || p.StartsWith('.'))
                    || full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                string guid = AssetMetaStore.TryRead(full, out AssetMeta? meta) && meta is not null && AssetMeta.IsValidGuid(meta.Guid)
                    ? meta.Guid : KitGuids.Derive(kit.Id, rel);
                files.Add(new KitAssetEntry(rel, full, guid, null));
            }
            files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            _files[kit.Id] = (stamp, files);
            return files;
        }

        // ------------------------------------------------------------
        // Builds: kit projects and the project's references to them
        // ------------------------------------------------------------

        private static IEnumerable<(Kit Kit, KitAssemblyInfo Assembly)> FolderAssemblies() =>
            _kits.Where(k => k.Active && k.IsFolder).SelectMany(k => k.Assemblies.Select(a => (k, a)));

        private static IEnumerable<(Kit Kit, KitAssemblyInfo Assembly)> ManagedDllAssemblies() =>
            _kits.Where(k => k.Active && k.IsDll).SelectMany(k => k.Assemblies.Where(a => a.Dll is { Managed: true, ScriptModule: false }).Select(a => (k, a)));

        public static string ProjectPathOf(KitAssembly assembly) => Path.Combine(ProjectsFolder, assembly.Name + ".csproj");

        // Kit assemblies the editor loads next to its own scripts, and the runtime ones game.project loads.
        public static IReadOnlyList<string> AssemblyNames(bool editor) =>
            FolderAssemblies().Concat(ManagedDllAssemblies()).Where(p => p.Assembly.Assembly.IsEditor == editor).Select(p => p.Assembly.Assembly.Name).ToList();

        public static bool HasEditorAssemblies => AssemblyNames(true).Count > 0;

        // The <ItemGroup> the generated project csproj (editor = the editor scripts' csproj) adds for its kits.
        // User kits are built with the project but never referenced by its scripts.
        // A player build (xge.Player.targets) compiles the scripts against the kits the editor has built.
        public static string CsprojItems(bool editor)
        {
            List<(string, bool)> projects = FolderAssemblies().Where(p => p.Assembly.Assembly.IsEditor == editor)
                .Select(p => (ProjectPathOf(p.Assembly.Assembly), p.Assembly.Assembly.AutoReferenced && !p.Kit.User)).ToList();
            List<string> dlls = ManagedDllAssemblies().Where(p => !p.Kit.User && p.Assembly.Assembly.IsEditor == editor).Select(p => p.Assembly.File).ToList();
            if (editor)
            {
                projects.AddRange(FolderAssemblies().Where(p => !p.Assembly.Assembly.IsEditor).Select(p => (ProjectPathOf(p.Assembly.Assembly), p.Assembly.Assembly.AutoReferenced)));
                dlls.AddRange(ManagedDllAssemblies().Where(p => !p.Assembly.Assembly.IsEditor).Select(p => p.Assembly.File));
            }
            if (editor)
                return KitProjects.ProjectItems(projects, dlls);
            return KitProjects.ProjectItems(projects, dlls, "'$(XgeEditorBuild)' != 'false'")
                + PlayerItems(true, (kit, built) => KitProjects.ProjectItems(Array.Empty<(string, bool)>(), built, $"'$(XgeEditorBuild)' == 'false' And {KitProjects.IncludedCondition(kit)}"));
        }

        // Managed runtime assemblies compiled into a built game. The editor builds folder kits into Output.
        private static IEnumerable<(Kit Kit, KitAssemblyInfo Assembly, string File)> PlayerAssemblies() =>
            FolderAssemblies().Where(p => !p.Assembly.Assembly.IsEditor).Select(p => (p.Kit, p.Assembly, p.Assembly.Output))
                .Concat(ManagedDllAssemblies().Where(p => !p.Assembly.Assembly.IsEditor).Select(p => (p.Kit, p.Assembly, p.Assembly.File)));

        public static string PlayerCsprojItems() => PlayerItems(false, (kit, files) => KitProjects.PlayerItems(files, KitProjects.IncludedCondition(kit)));

        // Each kit's items on their own, so a build profile can leave the kit out.
        private static string PlayerItems(bool referencedOnly, Func<string, IReadOnlyList<string>, string> items) =>
            string.Concat(PlayerAssemblies().Where(p => !referencedOnly || p.Assembly.Dll is not null || p.Assembly.Assembly.AutoReferenced)
                .GroupBy(p => p.Kit.Id).Select(g => items(g.Key, g.Select(p => p.File).ToList())));

        // The kits a game can have, whether or not a build profile leaves them out.
        public static IEnumerable<Kit> GameKits => _kits.Where(k => k.Active && k.Platform != KitPlatform.Editor && k.Assemblies.Any(a => !a.Assembly.IsEditor));

        // The active kits that refer to one of this kit's assemblies.
        public static IEnumerable<Kit> KitsUsing(Kit kit) =>
            GameKits.Where(k => k != kit && k.Assemblies.Any(a => a.Assembly.References.Any(r => kit.Assemblies.Any(o => string.Equals(o.Assembly.Name, r, StringComparison.OrdinalIgnoreCase)))));

        // Writes every enabled folder kit's assembly projects and asset manifests. Returns the number written.
        public static int GenerateProjects(ProjectInfo project)
        {
            List<(Kit Kit, KitAssemblyInfo Assembly)> all = FolderAssemblies().ToList();
            if (all.Count == 0)
                return 0;
            Dictionary<string, IReadOnlyList<string>> references = all.ToDictionary(p => p.Assembly.Assembly.Name, p => (IReadOnlyList<string>)p.Assembly.Assembly.References,
                StringComparer.OrdinalIgnoreCase);
            if (KitProjects.Order(references, out List<string> cycle) is null)
                Debug.LogError($"[Kits] The kit assemblies reference each other in a loop: {string.Join(" -> ", cycle)}");
            int written = 0;
            foreach ((Kit kit, KitAssemblyInfo info) in all)
            {
                KitAssembly assembly = info.Assembly;
                List<string> excluded = kit.Assemblies.Where(o => o != info && o.IncludeFull.StartsWith(info.IncludeFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    .Select(o => o.IncludeFull).ToList();
                string? assetManifest = null;
                if (assembly.EmbedAssets)
                {
                    assetManifest = Path.Combine(ProjectsFolder, assembly.Name + ".kit-assets.json");
                    written += JSONFile.WriteText(assetManifest, AssetManifest(kit, info, excluded).ToJSON()) ? 1 : 0;
                }
                List<string> projectReferences = assembly.References
                    .Select(r => all.FirstOrDefault(p => string.Equals(p.Assembly.Assembly.Name, r, StringComparison.OrdinalIgnoreCase)))
                    .Where(p => p.Assembly is not null).Select(p => ProjectPathOf(p.Assembly.Assembly)).ToList();
                string csproj = KitProjects.Csproj(new KitProjectSpec
                {
                    Assembly = assembly,
                    SourceFolder = info.IncludeFull,
                    ExcludedFolders = excluded,
                    OutputPath = OutputFolder(kit.Id),
                    IntermediatePath = Path.Combine(project.LibraryPath, "obj", "Kits", assembly.Name),
                    SdkDirectory = ProjectFiles.SdkDirectory,
                    ProjectReferences = projectReferences,
                    AssetManifestPath = assetManifest,
                });
                written += JSONFile.WriteText(ProjectPathOf(assembly), csproj) ? 1 : 0;
            }
            return written;
        }

        private static KitAssetManifest AssetManifest(Kit kit, KitAssemblyInfo info, IReadOnlyList<string> excluded)
        {
            KitAssetManifest manifest = new() { Kit = kit.Name, Version = kit.Version, Assembly = info.Assembly.Name, Platform = info.Assembly.Platform };
            if (!Directory.Exists(info.IncludeFull))
                return manifest;
            foreach (string full in Directory.EnumerateFiles(info.IncludeFull, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(full);
                string rel = Path.GetRelativePath(info.IncludeFull, full).Replace('\\', '/');
                if (excluded.Any(e => full.StartsWith(e + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    || AssetMeta.IsMetaPath(name) || name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(KitAssembly.Extension, StringComparison.OrdinalIgnoreCase)
                    || rel.Split('/').Any(p => p is "obj" or "bin" || p.StartsWith('.')))
                    continue;
                string assetRel = info.IncludeRel + "/" + rel;
                string guid = ProjectService.Assets?.GuidOf(assetRel)
                    ?? (AssetMetaStore.TryRead(full, out AssetMeta? meta) && meta is not null ? meta.Guid : KitGuids.Derive(kit.Id, info.Assembly.Name + "/" + rel));
                manifest.Files.Add(new KitAssetFile { Path = rel, Guid = guid, Hash = KitGuids.HashFile(full) ?? string.Empty });
            }
            manifest.Files.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
            return manifest;
        }

        // The files whose changes need a script build: kit scripts, .xgk files, asset manifests, imported DLLs and the registry.
        public static IEnumerable<string> ScriptInputs()
        {
            if (_project is null)
                yield break;
            yield return RegistryPath;
            foreach (Kit kit in _kits.Where(k => k.Active))
            {
                if (kit.IsFolder)
                {
                    foreach (KitAssemblyInfo assembly in kit.Assemblies)
                    {
                        yield return assembly.File;
                        if (assembly.Assembly.EmbedAssets)
                            yield return Path.Combine(ProjectsFolder, assembly.Assembly.Name + ".kit-assets.json");
                        if (Directory.Exists(assembly.IncludeFull))
                            foreach (string script in Directory.EnumerateFiles(assembly.IncludeFull, "*.cs", SearchOption.AllDirectories))
                                yield return script;
                    }
                }
                else if (!kit.User)
                {
                    foreach (KitAssemblyInfo assembly in kit.Assemblies)
                        yield return assembly.File;
                }
            }
        }

        // ------------------------------------------------------------
        // Loading: runtime kit assemblies into game.project, editor ones next to the editor scripts
        // ------------------------------------------------------------

        public static void LoadRuntime(AssemblyLoadContext context)
        {
            foreach (string name in AssemblyNames(false))
            {
                try
                {
                    context.LoadFromAssemblyName(new AssemblyName(name));
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    Debug.LogWarning($"[Kits] Could not load the runtime kit assembly {name}: {e.Message}");
                }
            }
        }

        public static List<Assembly> LoadEditor(AssemblyLoadContext context)
        {
            List<Assembly> loaded = new();
            foreach (string name in AssemblyNames(true))
            {
                try
                {
                    loaded.Add(context.LoadFromAssemblyName(new AssemblyName(name)));
                }
                catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    Debug.LogWarning($"[Kits] Could not load the editor kit assembly {name}: {e.Message}");
                }
            }
            return loaded;
        }

        // Native DLLs of runtime kits that aren't script modules go next to the build, where the kit's code finds them.
        private static void CopyNativeFiles()
        {
            if (_project is null)
                return;
            string build = Path.GetDirectoryName(_project.ScriptAssemblyPath)!;
            foreach (Kit kit in _kits.Where(k => k.Active && k.IsDll))
            {
                foreach (KitAssemblyInfo assembly in kit.Assemblies.Where(a => a.Native && !a.ScriptModule))
                {
                    try
                    {
                        Directory.CreateDirectory(build);
                        string target = Path.Combine(build, Path.GetFileName(assembly.File));
                        if (!File.Exists(target) || File.GetLastWriteTimeUtc(target) != File.GetLastWriteTimeUtc(assembly.File))
                            File.Copy(assembly.File, target, true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Debug.LogWarning($"[Kits] Could not copy {Path.GetFileName(assembly.File)} next to the build: {e.Message}");
                    }
                }
            }
        }

        // The runtime kit files a standalone run needs next to the project's build: managed runtime assemblies (with
        // their PDBs) and native DLLs that aren't script modules. Editor kits are never copied.
        public static IEnumerable<string> RuntimeFiles()
        {
            foreach (Kit kit in _kits.Where(k => k.Active))
                foreach (KitAssemblyInfo assembly in kit.Assemblies.Where(a => !a.Assembly.IsEditor && !a.ScriptModule))
                {
                    if (File.Exists(assembly.Output))
                        yield return assembly.Output;
                    string pdb = Path.ChangeExtension(assembly.Output, ".pdb");
                    if (!assembly.Native && File.Exists(pdb))
                        yield return pdb;
                }
        }

        // Native DLLs of runtime kits that scripts call, without the ones that are modules of their own.
        public static IEnumerable<string> NativeRuntimeFiles(IReadOnlyCollection<string>? excluded = null) =>
            _kits.Where(k => k.Active && k.IsDll && k.Platform != KitPlatform.Editor && !IsExcluded(k, excluded)).SelectMany(k => k.Assemblies)
                .Where(a => a.Native && !a.ScriptModule && File.Exists(a.File)).Select(a => a.File);

        // Runtime kits that are C# script modules: each needs a .NET runtime of its own, so a NativeAOT game can't load them.
        public static IEnumerable<string> ManagedModuleKits(IReadOnlyCollection<string>? excluded = null) =>
            _kits.Where(k => k.Active && k.IsDll && !IsExcluded(k, excluded) && k.Platform != KitPlatform.Editor && k.Assemblies.Any(a => a.ScriptModule && !a.Native)).Select(k => k.Id);

        private static bool IsExcluded(Kit kit, IReadOnlyCollection<string>? excluded) => excluded is not null && excluded.Contains(kit.Id, StringComparer.OrdinalIgnoreCase);

        public static IEnumerable<(string Id, string File, string Parent)> StandaloneModules(IReadOnlyCollection<string>? excluded = null) =>
            _kits.Where(k => k.Active && k.IsDll && !IsExcluded(k, excluded) && k.Entry.ScriptModule is { Attach: true } && k.Platform != KitPlatform.Editor)
                .SelectMany(k => k.Assemblies.Where(a => a.Native && a.ScriptModule).Select(a => (k.Entry.ScriptModule!.Id, a.File, k.Entry.ScriptModule.Parent)));

        // ------------------------------------------------------------
        // Script-module kits
        // ------------------------------------------------------------

        public static bool IsModuleRunning(Kit kit) => kit.Entry.ScriptModule is { } m && (_nativeModules.Contains(m.Id) || _managedModules.ContainsKey(m.Id));

        public static void StartModules()
        {
            foreach (Kit kit in _kits.Where(k => k.Active && k.IsDll && k.Entry.ScriptModule is { Attach: true }))
                StartModule(kit);
        }

        private static void StartModule(Kit kit)
        {
            KitScriptModule module = kit.Entry.ScriptModule!;
            KitAssemblyInfo? assembly = kit.Assemblies.FirstOrDefault(a => a.ScriptModule && (module.File.Length == 0 || string.Equals(Path.GetFileName(a.File), module.File, StringComparison.OrdinalIgnoreCase)));
            if (assembly is null)
                return;
            string id = module.Id.Length > 0 ? module.Id : "kit." + kit.Id;
            string? group = string.IsNullOrEmpty(module.Group) ? null : module.Group;
            ScriptRuntime.RunBetweenFrames(() =>
            {
                if (_nativeModules.Contains(id) || _managedModules.ContainsKey(id))
                    return;
                if (assembly.Native)
                {
                    if (ScriptRuntime.AddScriptModule(id, assembly.File, module.Parent, group))
                    {
                        _nativeModules.Add(id);
                        Debug.Log($"[Kits] Started the script module {id} ({kit.Id}) under {module.Parent}");
                    }
                    else
                        Debug.LogError($"[Kits] Could not start the script module {id} from {assembly.File}");
                }
                else
                {
                    LoadedScriptModule? loaded = ScriptModuleLoader.Load(id, assembly.File, null, module.Parent, group, fallbackFolder: EditorFolder);
                    if (loaded is not null)
                    {
                        _managedModules[id] = loaded;
                        Debug.Log($"[Kits] Started the script module {id} ({kit.Id}) under {module.Parent}");
                    }
                }
            });
        }

        private static void StopModule(KitScriptModule module)
        {
            string id = module.Id;
            ScriptRuntime.RunBetweenFrames(() =>
            {
                if (_nativeModules.Remove(id))
                    ScriptRuntime.RemoveScriptModule(id);
                if (_managedModules.Remove(id, out LoadedScriptModule? loaded))
                    ScriptModuleLoader.Unload(ref loaded, false);
                Debug.Log($"[Kits] Stopped the script module {id}");
            });
        }

        // ------------------------------------------------------------
        // Changes: create, import, enable, remove, export
        // ------------------------------------------------------------

        public static string? ValidateNewId(string id)
        {
            if (KitRules.ValidateKitName(id) is string error)
                return error;
            if (_registry.Find(id) is not null || _userRegistry.Find(id) is not null)
                return $"A kit named {id} is already installed";
            return null;
        }

        // Creates <destination>/<name>/ (destination: a folder outside the project) with each include folder and its .xgk,
        // then links the kit in place, for the project or (user) for this person. Returns null on success, otherwise the reason.
        public static string? CreateFolderKit(string name, IReadOnlyList<KitAssembly> assemblies, string destination, string? mount = null, bool user = false)
        {
            if (_project is null)
                return "No project is open";
            if (user && KitRules.ValidateUserKit(assemblies.Select(a => a.Platform)) is string runtime)
                return runtime;
            if (ValidateNewId(name) is string error)
                return error;
            if (ValidateDestination(destination, name) is string problem)
                return problem;
            string full = Path.Combine(Path.GetFullPath(destination), name);
            try
            {
                Directory.CreateDirectory(full);
                foreach (KitAssembly assembly in assemblies)
                {
                    string include = Path.Combine(full, KitRules.NormalizeFolder(assembly.IncludeFolder).Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(include);
                    assembly.Write(Path.Combine(include, assembly.Name + KitAssembly.Extension));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            string? failed = Add(user, new KitEntry
            {
                Id = name,
                Type = KitType.Folder,
                Source = user ? KitSource.Store(full, EditorFolder) : SourceFor(full),
                Version = assemblies.Select(a => a.Version).FirstOrDefault(v => v.Length > 0) ?? string.Empty,
                Platform = KitRules.PlatformOf(assemblies),
                Mount = !user && mount is { Length: > 0 } ? mount : null,
            });
            if (failed is not null)
                return failed;
            Debug.LogSuccess($"[Kits] Created the folder kit {name} in {full}");
            Changed(true);
            return null;
        }

        private static string? Add(bool user, KitEntry entry)
        {
            if (user)
                return EditUserKits(registry => registry.Kits.Add(entry));
            _registry.Kits.Add(entry);
            Save();
            return null;
        }

        // Why a new kit can't be created as <destination>/<name>, or null.
        public static string? ValidateDestination(string destination, string name)
        {
            if (destination.Trim().Length == 0)
                return "Choose where to create the kit";
            if (!Path.IsPathRooted(destination))
                return "Choose a full folder path";
            if (!Directory.Exists(destination))
                return "The folder doesn't exist";
            if (IsInsideProject(destination))
                return "Choose a folder outside the project";
            string full = Path.Combine(Path.GetFullPath(destination), name);
            if (name.Length > 0 && Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
                return $"That folder already exists in {destination}";
            return null;
        }

        // What From Folder... would add: the folder as a kit named after it, linked in place with the .xgk files found
        // under it. Error is set when it can't be added.
        public sealed class FolderKitInfo
        {
            public required string Folder { get; init; }
            public KitInfo? Manifest { get; init; }
            public List<(string Path, KitAssembly Assembly)> Assemblies { get; init; } = new();
            public List<string> Unreadable { get; init; } = new();
            public string? Error { get; init; }
        }

        public static FolderKitInfo InspectFolder(string folder)
        {
            folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (_project is null)
                return new FolderKitInfo { Folder = folder, Error = "No project is open" };
            if (!Directory.Exists(folder))
                return new FolderKitInfo { Folder = folder, Error = "The folder doesn't exist" };
            List<(string, KitAssembly)> assemblies = new();
            List<string> unreadable = new();
            foreach (string xgk in FindAssemblyFiles(folder))
            {
                string rel = Path.GetRelativePath(folder, xgk).Replace('\\', '/');
                try
                {
                    assemblies.Add((rel, KitAssembly.Read(xgk)));
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
                {
                    unreadable.Add($"{rel}: {e.Message}");
                }
            }
            string name = Path.GetFileName(folder);
            KitInfo info = KitInfo.From(name, assemblies);
            string? error = null;
            if (IsInsideProject(folder))
                error = "Choose a folder outside the project";
            else if (assemblies.Count == 0)
                error = $"No {KitAssembly.Extension} files in this folder";
            else if (_kits.Any(k => k.IsFolder && string.Equals(k.RootFull.TrimEnd(Path.DirectorySeparatorChar), folder, StringComparison.OrdinalIgnoreCase)))
                error = "This folder is already added";
            else
                error = ValidateNewId(name);
            return new FolderKitInfo { Folder = folder, Manifest = info, Assemblies = assemblies, Unreadable = unreadable, Error = error };
        }

        // Links the folder kit InspectFolder described, in place. Returns null on success, otherwise the reason.
        public static string? AddFolderKit(FolderKitInfo info, bool user = false)
        {
            if (_project is null)
                return "No project is open";
            if (info.Error is not null || info.Manifest is null)
                return info.Error ?? "The folder isn't a kit";
            if (user && KitRules.ValidateUserKit(info.Assemblies.Select(a => a.Assembly.Platform)) is string runtime)
                return runtime;
            string? failed = Add(user, new KitEntry
            {
                Id = info.Manifest.Name,
                Type = KitType.Folder,
                Source = user ? KitSource.Store(info.Folder, EditorFolder) : SourceFor(info.Folder),
                Version = info.Manifest.Version,
                Platform = info.Manifest.Platform,
            });
            if (failed is not null)
                return failed;
            Debug.LogSuccess($"[Kits] Added the folder kit {info.Manifest.Name} from {info.Folder}");
            Changed(true);
            return null;
        }

        // Copies a DLL (and its PDB, plus a native DLL's .xgk) into Library/Kits/<id>/ and installs or updates the kit.
        // user: into the user's list, with the copy in their own kit folder, or no copy at all (inPlace).
        public static string? ImportDll(KitDllInfo info, KitPlatform platform, bool attachModule, string parent, string? id = null, bool user = false, bool inPlace = false)
        {
            if (_project is null)
                return "No project is open";
            if (info.Error is not null)
                return info.Error;
            id ??= KitIdFor(info);
            if (KitRules.ValidateKitName(id) is string invalid)
                return invalid;
            if (user && KitRules.ValidateUserKit(new[] { platform }) is string runtime)
                return runtime;
            if ((user ? _registry : _userRegistry).Find(id) is not null)
                return user ? $"The project already has {id}" : $"{id} is already one of your own kits";
            KitEntry? entry = (user ? _userRegistry : _registry).Find(id);
            if (entry is not null && entry.Type != KitType.Dll)
                return $"{id} is already installed as a {entry.Type.ToString().ToLowerInvariant()} kit";
            if (entry is not null && user && (inPlace || entry.InPlace == true))
                return "This kit is already added";
            inPlace &= user;
            string store = user ? UserStorePath(id) : StorePath(id);
            string name = Path.GetFileName(info.Path);
            try
            {
                if (!inPlace)
                    CopyDll(info, store, name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            bool added = entry is null;
            entry ??= new KitEntry { Id = id, Type = KitType.Dll };
            entry.Source = user ? KitSource.Store(info.Path, EditorFolder) : info.Path;
            entry.InPlace = inPlace ? true : null;
            entry.Version = info.Manifest?.Version ?? info.AssemblyVersion;
            entry.Files.RemoveAll(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            entry.Files.Add(new KitFile { Name = name, Hash = inPlace ? string.Empty : KitGuids.HashFile(Path.Combine(store, name)) ?? string.Empty, Platform = platform, Native = !info.Managed });
            entry.Platform = KitRules.PlatformOf(entry.Files.Select(f => f.Platform));
            if (info.ScriptModule)
                entry.ScriptModule = new KitScriptModule { Attach = attachModule, Id = "kit." + id, Parent = parent, File = name };
            if (user)
            {
                string? failed = EditUserKits(registry =>
                {
                    registry.Kits.RemoveAll(k => string.Equals(k.Id, id, StringComparison.OrdinalIgnoreCase));
                    registry.Kits.Add(entry);
                });
                if (failed is not null)
                    return failed;
            }
            else
            {
                if (added)
                    _registry.Kits.Add(entry);
                Save();
            }
            Load();
            if (Find(id) is Kit kit)
                Extract(kit, true);
            Debug.LogSuccess($"[Kits] {(added ? "Imported" : "Updated")} the DLL kit {id} from {info.Path} ({platform}{(info.ScriptModule ? ", script module" : string.Empty)}{(user ? ", for every project" : string.Empty)})");
            Changed(!user || !info.ScriptModule);
            StartModules();
            return null;
        }

        private static void CopyDll(KitDllInfo info, string store, string name)
        {
            Directory.CreateDirectory(store);
            File.Copy(info.Path, Path.Combine(store, name), true);
            string pdb = Path.ChangeExtension(info.Path, ".pdb");
            if (File.Exists(pdb))
                File.Copy(pdb, Path.Combine(store, Path.GetFileName(pdb)), true);
            string sidecar = KitDetect.SidecarOf(info.Path);
            if (!info.Managed && File.Exists(sidecar))
                File.Copy(sidecar, Path.Combine(store, Path.GetFileName(sidecar)), true);
            if (info.Managed && File.Exists(Path.ChangeExtension(info.Path, ".runtimeconfig.json")))
                File.Copy(Path.ChangeExtension(info.Path, ".runtimeconfig.json"), Path.Combine(store, Path.GetFileName(Path.ChangeExtension(info.Path, ".runtimeconfig.json"))), true);
        }

        public static string KitIdFor(KitDllInfo info)
        {
            string name = info.Manifest?.Name ?? info.Assets?.Kit ?? info.AssemblyName;
            if (name.EndsWith(".Editor", StringComparison.OrdinalIgnoreCase))
                name = name[..^".Editor".Length];
            return new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '.').ToArray()).Trim('.');
        }

        public static void SetEnabled(Kit kit, bool enabled)
        {
            if (kit.Enabled == enabled)
                return;
            if (kit.User)
                kit.OffHere = !enabled;
            else
                kit.Entry.Enabled = enabled;
            if (!enabled && kit.Entry.ScriptModule is { } module && IsModuleRunning(kit))
                StopModule(module);
            if (kit.User)
                SaveSwitch(kit.Id, enabled);
            else
                Save();
            Debug.Log($"[Kits] {(enabled ? "Enabled" : "Disabled")} {kit.Id}{(kit.User ? " in this project" : string.Empty)}");
            Changed(!kit.User || !kit.IsScriptModule);
            if (enabled && Find(kit.Id) is Kit fresh && fresh.IsDll)
            {
                Extract(fresh, false);
                StartModules();
            }
        }

        public static void SetModuleAttached(Kit kit, bool attach)
        {
            if (kit.Entry.ScriptModule is not { } module || module.Attach == attach)
                return;
            module.Attach = attach;
            Save(kit);
            if (attach && kit.Active)
                StartModule(kit);
            else if (!attach && IsModuleRunning(kit))
                StopModule(module);
            _version++;
        }

        // DLL kits: the platform chosen in the Kits panel (it overrides what was detected).
        public static void SetPlatform(Kit kit, KitPlatform platform)
        {
            if (!kit.IsDll || kit.User || kit.Entry.Platform == platform)
                return;
            kit.Entry.Platform = platform;
            foreach (KitFile file in kit.Entry.Files.Where(f => !f.Native))
                file.Platform = platform;
            Save();
            Debug.Log($"[Kits] {kit.Id} is now a {platform.ToString().ToLowerInvariant()} kit");
            Changed(true);
        }

        public static void SetModuleParent(Kit kit, string parent)
        {
            if (kit.Entry.ScriptModule is not { } module || module.Parent == parent)
                return;
            bool running = IsModuleRunning(kit);
            if (running)
                StopModule(module);
            module.Parent = parent;
            Save(kit);
            if (running && module.Attach && kit.Active)
                StartModule(kit);
            _version++;
        }

        // Unregisters the kit, a user kit from every project. A DLL kit's files and extracted assets are deleted, but not a
        // DLL used in place; a folder kit's folder stays.
        public static void Remove(Kit kit)
        {
            if (kit.Entry.ScriptModule is { } module && IsModuleRunning(kit))
                StopModule(module);
            if (kit.User)
            {
                if (EditUserKits(registry => registry.Kits.RemoveAll(k => string.Equals(k.Id, kit.Id, StringComparison.OrdinalIgnoreCase))) is not null)
                    return;
                SaveSwitch(kit.Id, true);
                if (kit.IsDll && kit.Entry.InPlace != true)
                    TryDelete(UserStorePath(kit.Id));
            }
            else
            {
                _registry.Kits.RemoveAll(k => string.Equals(k.Id, kit.Id, StringComparison.OrdinalIgnoreCase));
                Save();
            }
            if (kit.IsDll && !kit.User)
                TryDelete(Path.GetDirectoryName(kit.RootFull)!);
            TryDelete(OutputFolder(kit.Id));
            Debug.Log($"[Kits] Removed {kit.Id}{(kit.IsFolder ? $" (its folder {kit.RootFull} stays)" : string.Empty)}");
            Changed(!kit.User || !kit.IsScriptModule);
        }

        // Copies a folder kit's built assemblies (with everything embedded) to Library/Kits/_Export/<name>/.
        public static string? ExportDlls(Kit kit, out string folder)
        {
            folder = Path.Combine(LibraryKits, ExportName, kit.Name);
            if (_project is null || !kit.IsFolder)
                return "Only folder kits export DLLs";
            string build = OutputFolder(kit.Id);
            List<string> missing = kit.Assemblies.Select(a => a.Assembly.Name).Where(n => !File.Exists(Path.Combine(build, n + ".dll"))).ToList();
            if (missing.Count > 0)
                return $"Build the scripts first ({string.Join(", ", missing)} not built)";
            try
            {
                Directory.CreateDirectory(folder);
                foreach (KitAssemblyInfo assembly in kit.Assemblies)
                    foreach (string ext in new[] { ".dll", ".pdb" })
                    {
                        string file = Path.Combine(build, assembly.Assembly.Name + ext);
                        if (File.Exists(file))
                            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
                    }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            Debug.LogSuccess($"[Kits] Exported {kit.Name} to {folder}");
            return null;
        }

        private static void TryDelete(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Kits] Could not delete {folder}: {e.Message}");
            }
        }

        // Reloads the kits, rescans the assets and, when scripts may change, regenerates the projects and rebuilds.
        // Rereads the registry, manifests and .xgk files; rebuild also regenerates the kit projects and builds the scripts.
        public static void Reload(bool rebuild) => Changed(rebuild);

        // Runs body with one reload (and at most one script build) at the end instead of one per change.
        public static void Batch(Action body)
        {
            _batch++;
            try
            {
                body();
            }
            finally
            {
                if (--_batch == 0 && _batchChanged)
                {
                    _batchChanged = false;
                    bool rebuild = _batchRebuild;
                    _batchRebuild = false;
                    Changed(rebuild);
                }
            }
        }

        private static void Changed(bool rebuild)
        {
            if (_batch > 0)
            {
                _batchChanged = true;
                _batchRebuild |= rebuild;
                return;
            }
            Load();
            CopyNativeFiles();
            ProjectService.Assets?.Refresh();
            if (rebuild && _project is not null)
            {
                ProjectFiles.Generate(_project);
                _ = ProjectService.BuildScripts();
            }
        }

        // ------------------------------------------------------------
        // DLL kit assets: extraction into Library/DataKits/<id>/src
        // ------------------------------------------------------------

        // Writes each managed DLL's embedded assets (with their metas; files without one get a derived GUID) under the
        // kit's root, one folder per assembly. Skipped when the DLLs haven't changed since the last extraction.
        public static void Extract(Kit kit, bool force)
        {
            if (!kit.IsDll || kit.User)
                return;
            string stampPath = Path.Combine(Path.GetDirectoryName(kit.RootFull)!, "extracted.txt");
            string stamp = string.Join("\n", kit.Entry.Files.Select(f => f.Name + "|" + (KitGuids.HashFile(Path.Combine(kit.StoreFull, f.Name)) ?? string.Empty)));
            if (!force && File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp && Directory.Exists(kit.RootFull))
                return;
            int files = 0;
            try
            {
                if (Directory.Exists(kit.RootFull))
                    Directory.Delete(kit.RootFull, true);
                foreach (KitAssemblyInfo assembly in kit.Assemblies.Where(a => a.Dll is { Managed: true }))
                {
                    List<(string Name, byte[] Data)> resources = KitDetect.ReadResources(assembly.File, KitProjects.AssetResourcePrefix);
                    HashSet<string> metas = new(resources.Where(r => AssetMeta.IsMetaPath(r.Name)).Select(r => Normalize(r.Name)), StringComparer.OrdinalIgnoreCase);
                    foreach ((string name, byte[] data) in resources)
                    {
                        string rel = Normalize(name);
                        if (rel.Split('/').Any(p => p is ".." or "."))
                            continue;
                        string full = Path.Combine(assembly.IncludeFull, rel.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                        File.WriteAllBytes(full, data);
                        if (AssetMeta.IsMetaPath(rel))
                            continue;
                        files++;
                        if (!metas.Contains(AssetMeta.PathFor(rel)) && !AssetMetaStore.IsEmbedded(rel))
                        {
                            string guid = assembly.Dll!.Assets?.Files.FirstOrDefault(f => string.Equals(f.Path, rel, StringComparison.OrdinalIgnoreCase))?.Guid
                                ?? KitGuids.Derive(kit.Id, assembly.Assembly.Name + "/" + rel);
                            AssetMeta meta = AssetMeta.Create();
                            meta.Guid = guid;
                            meta.Write(AssetMeta.PathFor(full));
                        }
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(stampPath)!);
                File.WriteAllText(stampPath, stamp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                Debug.LogError($"[Kits] Could not extract the assets of {kit.Id}: {e.Message}");
                return;
            }
            _files.Remove(kit.Id);
            Debug.Log($"[Kits] Extracted {files} asset(s) of {kit.Id} into {Path.GetRelativePath(_project!.Root, kit.RootFull).Replace('\\', '/')}");
        }

        private static string Normalize(string name) => name.Replace('\\', '/').TrimStart('/');

        // ------------------------------------------------------------
        // Copies in Assets
        // ------------------------------------------------------------

        private static bool AssetExists(string relPath) =>
            _project is not null && File.Exists(Path.Combine(_project.Root, relPath.Replace('/', Path.DirectorySeparatorChar)));

        // The Assets file used instead of a kit file (its copy, or a file at the kit's mount path), or null.
        public static string? OverriddenBy(Kit kit, string kitPath)
        {
            if (kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy))
                return AssetExists(copy.Target) ? copy.Target : null;
            if (kit.Entry.Mount is { Length: > 0 })
            {
                string target = KitCopies.TargetOf(kit.Name, kit.Entry.Mount, kitPath);
                return AssetExists(target) ? target : null;
            }
            return null;
        }

        // The kit (name) and kit-relative path an Assets file overrides, or null.
        public static (string Kit, string Path)? OverrideOf(string assetsPath)
        {
            RefreshOverrides();
            return _overrides.AssetsToKit.TryGetValue(assetsPath, out string? value) && value.IndexOf('|') is int bar and > 0
                ? (value[..bar], value[(bar + 1)..]) : null;
        }

        private static void RefreshOverrides()
        {
            int assetsVersion = ProjectService.Assets?.Index.Version ?? -1;
            if (_overrides.Version == Version && _overrides.Assets == assetsVersion)
                return;
            Dictionary<string, string> kitToAssets = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> assetsToKit = new(StringComparer.OrdinalIgnoreCase);
            foreach (Kit kit in _kits.Where(k => k.Active))
                foreach (KitAssetEntry file in FilesOf(kit))
                    if (OverriddenBy(kit, file.Path) is string target)
                    {
                        kitToAssets[kit.RelRoot + "/" + file.Path] = target;
                        assetsToKit[target] = kit.Name + "|" + file.Path;
                    }
            _overrides = (Version, assetsVersion, kitToAssets, assetsToKit);
        }

        // Path conflicts of a kit: its files an Assets file is used instead of (copies aside), minus the ignored ones.
        public static IReadOnlyList<(string KitPath, string UsedInstead)> ConflictRows(Kit kit)
        {
            if (!kit.Active)
                return Array.Empty<(string, string)>();
            List<(string, string)> rows = new();
            foreach (KitAssetEntry file in FilesOf(kit))
                if (!kit.Entry.Copies.ContainsKey(file.Path) && OverriddenBy(kit, file.Path) is string target
                    && !(kit.Entry.IgnoredConflicts?.Contains(file.Path, StringComparer.OrdinalIgnoreCase) ?? false))
                    rows.Add((file.Path, target));
            foreach (KitConflict conflict in Conflicts().Where(c => c.Kit == kit.Id && c.Kind != KitConflictKind.PathTaken))
                rows.Add((conflict.Path, conflict.Other));
            return rows;
        }

        public static int ConflictCount => _kits.Sum(k => ConflictRows(k).Count);

        public static void IgnoreConflict(Kit kit, string kitPath)
        {
            kit.Entry.IgnoredConflicts ??= new List<string>();
            if (!kit.Entry.IgnoredConflicts.Contains(kitPath, StringComparer.OrdinalIgnoreCase))
                kit.Entry.IgnoredConflicts.Add(kitPath);
            Save();
            _version++;
        }

        // ------------------------------------------------------------
        // Build results: which kit (and file) a compile error belongs to
        // ------------------------------------------------------------

        // Called by the script build (on its thread) with every error it reported.
        public static void RecordBuild(IReadOnlyList<(string File, string Message)> errors, bool succeeded, double seconds)
        {
            _build = new BuildRecord(errors, succeeded, seconds, DateTime.Now);
            Interlocked.Increment(ref _buildCount);
        }

        public static IReadOnlyList<string> BuildErrorsOf(Kit kit)
        {
            BuildRecord? build = _build;
            if (build is null || !kit.IsFolder || kit.RootFull.Length == 0)
                return Array.Empty<string>();
            string root = kit.RootFull + Path.DirectorySeparatorChar;
            return build.Errors.Where(e => e.File.StartsWith(root, StringComparison.OrdinalIgnoreCase)).Select(e => e.Message).ToList();
        }

        public static bool HasBuildError(string fullPath) =>
            _build is { } build && build.Errors.Any(e => string.Equals(Path.GetFullPath(e.File), fullPath, StringComparison.OrdinalIgnoreCase));

        // "Failed", or when the assembly's DLL was built ("0.8 s" for the last build, else its time), or null if never.
        public static (bool Ok, string Text) BuildStatusOf(KitAssemblyInfo assembly)
        {
            BuildRecord? build = _build;
            string folder = assembly.IncludeFull + Path.DirectorySeparatorChar;
            if (build is not null && build.Errors.Any(e => e.File.StartsWith(folder, StringComparison.OrdinalIgnoreCase)))
                return (false, "Failed");
            if (!File.Exists(assembly.Output))
                return (false, build is { Succeeded: false } ? "Not built" : "Not built yet");
            DateTime built = File.GetLastWriteTime(assembly.Output);
            if (build is not null && Math.Abs((build.Time - built).TotalSeconds) < build.Seconds + 5.0)
                return (true, $"{build.Seconds:F1} s");
            return (true, built.ToString("HH:mm"));
        }

        public static string CopyTargetOf(Kit kit, string kitPath) =>
            kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy) ? copy.Target : KitCopies.TargetOf(kit.Name, kit.Entry.Mount, kitPath);

        // Null = read-only (no copy).
        public static KitCopyStatus? CopyStatus(Kit kit, string kitPath)
        {
            if (!kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy) || _project is null)
                return null;
            string target = Path.Combine(_project.Root, copy.Target.Replace('/', Path.DirectorySeparatorChar));
            return KitCopies.Evaluate(copy.Hash, File.Exists(target) ? KitGuids.HashFile(target) : null, KitGuids.HashFile(Path.Combine(kit.RootFull, kitPath.Replace('/', Path.DirectorySeparatorChar))));
        }

        // Copies a DLL kit's file into Assets with its GUID (so every reference follows it) and an origin block in its
        // meta: {kit, version, path, hash}. Folder kit files are edited in place.
        public static string? Copy(Kit kit, string kitPath)
        {
            if (_project is null)
                return "No project is open";
            if (!kit.IsDll)
                return "Folder kit files are edited in place";
            string source = Path.Combine(kit.RootFull, kitPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(source))
                return $"{kitPath} isn't in {kit.Name}";
            string target = KitCopies.TargetOf(kit.Name, kit.Entry.Mount, kitPath);
            string targetFull = Path.Combine(_project.Root, target.Replace('/', Path.DirectorySeparatorChar));
            bool again = kit.Entry.Copies.ContainsKey(kitPath);
            if (File.Exists(targetFull) && !again)
                return $"{target} already exists; Assets wins";
            string hash = KitGuids.HashFile(source) ?? string.Empty;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetFull)!);
                File.Copy(source, targetFull, true);
                if (File.Exists(AssetMeta.PathFor(source)))
                    File.Copy(AssetMeta.PathFor(source), AssetMeta.PathFor(targetFull), true);
                AssetMeta meta = File.Exists(AssetMeta.PathFor(targetFull)) || AssetMetaStore.IsEmbedded(targetFull) ? AssetMetaStore.Read(targetFull) : AssetMeta.Create();
                if (!AssetMeta.IsValidGuid(meta.Guid))
                    meta.Guid = KitGuids.Derive(kit.Id, kitPath);
                meta.Extra ??= new Dictionary<string, System.Text.Json.JsonElement>();
                meta.Extra["origin"] = System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, string>
                {
                    ["kit"] = kit.Name,
                    ["version"] = kit.Version,
                    ["path"] = kitPath,
                    ["hash"] = hash,
                });
                AssetMetaStore.Write(targetFull, meta);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return e.Message;
            }
            kit.Entry.Copies[kitPath] = new KitCopy { Target = target, Version = kit.Version, Hash = KitGuids.HashFile(targetFull) ?? hash };
            Save();
            ProjectService.Assets?.Refresh();
            _version++;
            Debug.Log($"[Kits] Copied {kit.Name}/{kitPath} to {target}");
            return null;
        }

        // Replaces an unchanged copy with the kit's new version (Update Copy, or Take Kit's from Compare).
        public static string? UpdateCopy(Kit kit, string kitPath) => Copy(kit, kitPath);

        // Compare > Keep Mine: the copy stays as it is and no longer counts the kit's new version as pending.
        public static void KeepMine(Kit kit, string kitPath)
        {
            if (!kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy))
                return;
            string source = Path.Combine(kit.RootFull, kitPath.Replace('/', Path.DirectorySeparatorChar));
            copy.Hash = KitGuids.HashFile(source) ?? copy.Hash;
            copy.Version = kit.Version;
            Save();
            _version++;
            Debug.Log($"[Kits] Kept the edited copy {copy.Target} over {kit.Name} {kit.Version}");
        }

        // Switch to Read-only for an unchanged copy, or Discard My Copy: deletes the copy so the kit file is used again.
        public static string? Discard(Kit kit, string kitPath)
        {
            if (!kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy) || _project is null)
                return null;
            string targetFull = Path.Combine(_project.Root, copy.Target.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(targetFull))
                    File.Delete(targetFull);
                if (File.Exists(AssetMeta.PathFor(targetFull)))
                    File.Delete(AssetMeta.PathFor(targetFull));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
            kit.Entry.Copies.Remove(kitPath);
            Save();
            ProjectService.Assets?.Refresh();
            _version++;
            Debug.Log($"[Kits] Removed the copy {copy.Target}; {kit.Name}/{kitPath} is used again");
            return null;
        }

        // Keep as My Asset: the copy gets a new GUID and no origin; references stay on the kit's file.
        public static string? KeepAsMine(Kit kit, string kitPath)
        {
            if (!kit.Entry.Copies.TryGetValue(kitPath, out KitCopy? copy) || _project is null)
                return "It isn't a copy";
            string targetFull = Path.Combine(_project.Root, copy.Target.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(targetFull))
            {
                try
                {
                    AssetMeta meta = AssetMetaStore.Read(targetFull);
                    meta.Guid = AssetMeta.NewGuid();
                    meta.Extra?.Remove("origin");
                    AssetMetaStore.Write(targetFull, meta);
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    return e.Message;
                }
            }
            kit.Entry.Copies.Remove(kitPath);
            Save();
            ProjectService.Assets?.Refresh();
            _version++;
            Debug.Log($"[Kits] {copy.Target} is now a project asset with a new GUID; {kit.Name}/{kitPath} is read-only again");
            return null;
        }

        public static void CopyAll(Kit kit)
        {
            foreach (KitAssetEntry file in FilesOf(kit))
                if (!kit.Entry.Copies.ContainsKey(file.Path) && Copy(kit, file.Path) is string error)
                    Debug.LogWarning($"[Kits] {kit.Name}/{file.Path}: {error}");
        }

        // Every unchanged copy goes back to read-only; edited copies are kept (returned count), to be switched one at a
        // time so the user chooses what happens to the changes.
        public static int AllReadOnly(Kit kit)
        {
            int kept = 0;
            foreach (string path in kit.Entry.Copies.Keys.ToList())
            {
                if (CopyStatus(kit, path) is KitCopyStatus.Edited or KitCopyStatus.BothChanged)
                    kept++;
                else if (Discard(kit, path) is string error)
                    Debug.LogWarning($"[Kits] Could not remove the copy of {path}: {error}");
            }
            return kept;
        }

        // ------------------------------------------------------------
        // Conflicts
        // ------------------------------------------------------------

        public static IReadOnlyList<KitConflict> Conflicts()
        {
            AssetDatabase? assets = ProjectService.Assets;
            int assetsVersion = assets?.Version ?? -1;
            if (_conflicts.Version == Version && _conflicts.Assets == assetsVersion)
                return _conflicts.List;
            List<(string, string, string, string)> files = new();
            foreach (Kit kit in _kits.Where(k => k.Enabled && k.Error is null))
                foreach (KitAssetEntry file in FilesOf(kit))
                    files.Add((kit.Id, file.Path, file.Guid, KitCopies.TargetOf(kit.Name, kit.Entry.Mount, file.Path)));
            List<KitConflict> list = KitConflicts.Find(files,
                guid => assets?.PathOf(guid) is string path && path.StartsWith(AssetIndex.RootFolder + "/", StringComparison.OrdinalIgnoreCase) ? path : null,
                path => _project is not null && File.Exists(Path.Combine(_project.Root, path.Replace('/', Path.DirectorySeparatorChar))),
                (kit, path) => Find(kit)?.Entry.Copies.ContainsKey(path) ?? false);
            _conflicts = (Version, assetsVersion, list);
            return list;
        }
    }
}
